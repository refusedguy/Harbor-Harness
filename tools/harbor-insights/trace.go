package main

import (
	"context"
	"encoding/json"
	"fmt"
	"math"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"
)

const (
	defaultTraceMaxEvents    = 40
	maxTraceMaxEvents        = 1000
	defaultTraceMaxTextChars = 200
	maxTraceMaxTextChars     = 2000
	defaultTraceLimit        = 20
	maxTraceLimit            = 200
	maxTracePartRows         = 5000
	maxTraceSyntheticRows    = 5000
	maxTraceLegacyMessage    = 5000
	maxTraceTopN             = 5
	maxTraceRepeats          = 10
	maxTraceFlagsDetail      = 200
	hugeOutputChars          = 20000
	longWaitMs               = 5 * 60 * 1000
	maxIndexedNoteBytes      = 1 << 20
)

type TraceFilter struct {
	SessionID            string `json:"sessionId,omitempty"`
	ParentID             string `json:"parentId,omitempty"`
	Since                string `json:"since,omitempty"`
	SinceMs              int64  `json:"sinceMs,omitempty"`
	Limit                int    `json:"limit"`
	MaxEvents            int    `json:"maxEvents"`
	MaxTextChars         int    `json:"maxTextChars"`
	IncludeOutputPreview bool   `json:"includeOutputPreview"`
}

type TraceCandidate struct {
	SessionID     string `json:"sessionId"`
	ParentID      string `json:"parentId,omitempty"`
	Title         string `json:"title,omitempty"`
	UpdatedAt     string `json:"updatedAt,omitempty"`
	TimeUpdatedMs int64  `json:"timeUpdatedMs"`
}

type TraceSelection struct {
	Mode       string           `json:"mode"`
	Matched    int              `json:"matched"`
	Candidates []TraceCandidate `json:"candidates,omitempty"`
}

type TraceToolStat struct {
	Name            string `json:"name"`
	Count           int    `json:"count"`
	TotalDurationMs int64  `json:"totalDurationMs"`
	AvgDurationMs   int64  `json:"avgDurationMs"`
	MaxDurationMs   int64  `json:"maxDurationMs"`
	OutputChars     int    `json:"outputChars"`
}

type TraceShellCategories struct {
	PythonEdits int `json:"pythonEdits"`
	Git         int `json:"git"`
	GH          int `json:"gh"`
	Gates       int `json:"gates"`
	Dotnet      int `json:"dotnet"`
	WatchSleep  int `json:"watchSleep"`
	ReadSearch  int `json:"readSearch"`
	Other       int `json:"other"`
}

type TraceOutputSizeBuckets struct {
	Empty  int `json:"empty"`
	Small  int `json:"small"`
	Medium int `json:"medium"`
	Large  int `json:"large"`
	Huge   int `json:"huge"`
}

type TracePhase struct {
	Phase      string  `json:"phase"`
	WallMs     int64   `json:"wallMs"`
	Pct        float64 `json:"pct"`
	EventCount int     `json:"eventCount"`
}

type TraceMilestone struct {
	At             string  `json:"at,omitempty"`
	ElapsedMs      int64   `json:"elapsedMs"`
	ElapsedMinutes float64 `json:"elapsedMinutes"`
}

type TraceMilestones struct {
	FirstEdit   *TraceMilestone `json:"firstEdit,omitempty"`
	FirstTest   *TraceMilestone `json:"firstTest,omitempty"`
	FirstCommit *TraceMilestone `json:"firstCommit,omitempty"`
	FirstPR     *TraceMilestone `json:"firstPR,omitempty"`
	FirstMerge  *TraceMilestone `json:"firstMerge,omitempty"`
}

type TraceCIMetrics struct {
	RedCycles              int     `json:"redCycles"`
	WatchCycles            int     `json:"watchCycles"`
	Reruns                 int     `json:"reruns"`
	RebaseCount            int     `json:"rebaseCount"`
	ForcePushCount         int     `json:"forcePushCount"`
	ConflictCount          int     `json:"conflictCount"`
	PushCount              int     `json:"pushCount"`
	RawLogCalls            int     `json:"rawLogCalls"`
	TrimmedCICalls         int     `json:"trimmedCiCalls"`
	MCPToolCalls           int     `json:"mcpToolCalls"`
	MCPCIToolCalls         int     `json:"mcpCiToolCalls"`
	CLIObservabilityCalls  int     `json:"cliObservabilityCalls"`
	ObservabilityToolCalls int     `json:"observabilityToolCalls"`
	FailedRunIDs           []int64 `json:"failedRunIds,omitempty"`
}

type TracePREvent struct {
	Kind           string  `json:"kind"`
	At             string  `json:"at,omitempty"`
	ElapsedMs      int64   `json:"elapsedMs"`
	ElapsedMinutes float64 `json:"elapsedMinutes"`
	PR             int     `json:"pr,omitempty"`
	Summary        string  `json:"summary,omitempty"`
}

type TracePRMetrics struct {
	Events                []TracePREvent `json:"events"`
	MergeEvents           int            `json:"mergeEvents"`
	SelfMerge             bool           `json:"selfMerge"`
	SelfMergeCount        int            `json:"selfMergeCount"`
	AdminMergeCount       int            `json:"adminMergeCount"`
	CleanupCount          int            `json:"cleanupCount"`
	PrematureCleanupCount int            `json:"prematureCleanupCount"`
	CleanupBeforeMerge    bool           `json:"cleanupBeforeMerge"`
}

type TraceRepeat struct {
	Key   string `json:"key"`
	Count int    `json:"count"`
}

type TraceFlag struct {
	Code   string `json:"code"`
	Detail string `json:"detail"`
}

type TraceSummary struct {
	SessionID             string                 `json:"sessionId"`
	ParentID              string                 `json:"parentId,omitempty"`
	Title                 string                 `json:"title,omitempty"`
	Directory             string                 `json:"directory,omitempty"`
	Worktree              string                 `json:"worktree,omitempty"`
	Agent                 string                 `json:"agent,omitempty"`
	Model                 string                 `json:"model,omitempty"`
	StartedAt             string                 `json:"startedAt,omitempty"`
	EndedAt               string                 `json:"endedAt,omitempty"`
	TimeCreatedMs         int64                  `json:"timeCreatedMs"`
	TimeUpdatedMs         int64                  `json:"timeUpdatedMs"`
	WallMs                int64                  `json:"wallMs"`
	WallMinutes           float64                `json:"wallMinutes"`
	CostUSD               float64                `json:"costUsd"`
	Tokens                TokenCounts            `json:"tokens"`
	CacheReadRatio        float64                `json:"cacheReadRatio"`
	CostPerMinute         float64                `json:"costPerMinute"`
	CostPerToolCall       float64                `json:"costPerToolCall"`
	Messages              int64                  `json:"messages"`
	MessageRows           int64                  `json:"messageRows"`
	MessageCounts         map[string]int64       `json:"messageCounts,omitempty"`
	TotalToolCalls        int                    `json:"totalToolCalls"`
	ToolStats             []TraceToolStat        `json:"toolStats"`
	ShellCalls            int                    `json:"shellCalls"`
	ShellCategories       TraceShellCategories   `json:"shellCategories"`
	EditWriteToolCalls    int                    `json:"editWriteToolCalls"`
	ShellPythonEditCalls  int                    `json:"shellPythonEditCalls"`
	ReadSearchOutputChars int                    `json:"readSearchOutputChars"`
	DirectReadOutputChars int                    `json:"directReadOutputChars"`
	ShellReadOutputChars  int                    `json:"shellReadOutputChars"`
	TotalToolOutputChars  int                    `json:"totalToolOutputChars"`
	ApproxOutputTokens    int                    `json:"approxOutputTokens"`
	OutputSizeBuckets     TraceOutputSizeBuckets `json:"outputSizeBuckets"`
	OutputsOver20k        int                    `json:"outputsOver20k"`
	SuspectedFailures     int                    `json:"suspectedFailures"`
	WaitWallMs            int64                  `json:"waitWallMs"`
	WaitWallMinutes       float64                `json:"waitWallMinutes"`
	WaitCalls             int                    `json:"waitCalls"`
	LongestWaitMs         int64                  `json:"longestWaitMs"`
	LongestWaitTool       string                 `json:"longestWaitTool,omitempty"`
	LongestWaitSummary    string                 `json:"longestWaitSummary,omitempty"`
	AttributedWallMs      int64                  `json:"attributedWallMs"`
	PhaseBreakdown        []TracePhase           `json:"phaseBreakdown"`
	Milestones            TraceMilestones        `json:"milestones"`
	CommitCount           int                    `json:"commitCount"`
	DirtyPhaseMs          int64                  `json:"dirtyPhaseMs"`
	DirtyPhaseMinutes     float64                `json:"dirtyPhaseMinutes"`
	CI                    TraceCIMetrics         `json:"ci"`
	PR                    TracePRMetrics         `json:"pr"`
	RepeatedCommands      []TraceRepeat          `json:"repeatedCommands"`
	RepeatedFileReads     []TraceRepeat          `json:"repeatedFileReads"`
}

type TraceEvent struct {
	Seq              int     `json:"seq"`
	At               string  `json:"at,omitempty"`
	ElapsedMs        int64   `json:"elapsedMs"`
	ElapsedMinutes   float64 `json:"elapsedMinutes"`
	DurationMs       int64   `json:"durationMs"`
	WaitMs           int64   `json:"waitMs,omitempty"`
	Tool             string  `json:"tool"`
	Phase            string  `json:"phase"`
	Status           string  `json:"status,omitempty"`
	ExitCode         *int    `json:"exitCode,omitempty"`
	Async            bool    `json:"async,omitempty"`
	InputSummary     string  `json:"inputSummary,omitempty"`
	OutputChars      int     `json:"outputChars"`
	OutputTokens     int     `json:"outputApproxTokens"`
	Truncated        bool    `json:"truncated,omitempty"`
	SuspectedFailure bool    `json:"suspectedFailure,omitempty"`
	FailureReason    string  `json:"failureReason,omitempty"`
	FailureSummary   string  `json:"failureSummary,omitempty"`
	OutputPreview    string  `json:"outputPreview,omitempty"`
}

type TraceTopOutput struct {
	Seq            int     `json:"seq"`
	At             string  `json:"at,omitempty"`
	ElapsedMinutes float64 `json:"elapsedMinutes"`
	Tool           string  `json:"tool"`
	Phase          string  `json:"phase"`
	InputSummary   string  `json:"inputSummary,omitempty"`
	OutputChars    int     `json:"outputChars"`
	ApproxTokens   int     `json:"approxOutputTokens"`
	Truncated      bool    `json:"truncated,omitempty"`
	OutputPreview  string  `json:"outputPreview,omitempty"`
}

type TraceSlowTool struct {
	Seq            int     `json:"seq"`
	At             string  `json:"at,omitempty"`
	ElapsedMinutes float64 `json:"elapsedMinutes"`
	Tool           string  `json:"tool"`
	Phase          string  `json:"phase"`
	Status         string  `json:"status,omitempty"`
	DurationMs     int64   `json:"durationMs"`
	WaitMs         int64   `json:"waitMs,omitempty"`
	InputSummary   string  `json:"inputSummary,omitempty"`
}

type SubagentTraceResult struct {
	DBPath            string           `json:"dbPath"`
	SessionTable      string           `json:"sessionTable"`
	MessageSource     string           `json:"messageSource,omitempty"`
	PartsSource       string           `json:"partsSource,omitempty"`
	Filter            TraceFilter      `json:"filter"`
	Selection         TraceSelection   `json:"selection"`
	Summary           TraceSummary     `json:"summary"`
	Timeline          []TraceEvent     `json:"timeline"`
	TimelineTotal     int              `json:"timelineTotal"`
	TimelineTruncated bool             `json:"timelineTruncated"`
	TopOutputs        []TraceTopOutput `json:"topOutputs"`
	TopSlowTools      []TraceSlowTool  `json:"topSlowTools"`
	Flags             []TraceFlag      `json:"flags"`
	Notes             []string         `json:"notes,omitempty"`
	GeneratedAt       string           `json:"generatedAt"`
}

type TraceOptions struct {
	SessionID            string
	ParentID             string
	SinceMs              int64
	SinceLabel           string
	Limit                int
	MaxEvents            int
	MaxTextChars         int
	IncludeOutputPreview bool
	DBPath               string
	Now                  time.Time
}

type traceSynthetic struct {
	AtMs         int64
	ShellID      string
	State        string
	HasExit      bool
	Exit         int
	Truncated    bool
	OutputLength int
}

type traceEventInternal struct {
	order            int
	atMs             int64
	endMs            int64
	durationMs       int64
	waitMs           int64
	name             string
	status           string
	metaStatus       string
	hasExit          bool
	exitCode         int
	async            bool
	truncated        bool
	inputSummary     string
	outputText       string
	outputChars      int
	outputPreview    string
	command          string
	isShell          bool
	shellID          string
	phase            string
	isFileEdit       bool
	isEditPhase      bool
	isPythonEdit     bool
	isWatch          bool
	isReadSearch     bool
	isCICommand      bool
	isCIPhase        bool
	isReviewCommand  bool
	isTestCommand    bool
	categories       []string
	repeatKey        string
	fileRefs         []string
	suspected        bool
	failureReason    string
	failureSummary   string
	ciRedEvidence    bool
	failedRunID      int64
	prEventKinds     []string
	prNumber         int
	cleanup          bool
	commitCommand    bool
	rebaseStart      bool
	rebaseConflict   bool
	forcePush        bool
	push             bool
	rerun            bool
	rawLog           bool
	trimmedCI        bool
	mcpTool          bool
	mcpCITool        bool
	cliObservability bool
	ghPRCreate       bool
	ghPRMerge        bool
	adminMerge       bool
	gitCommit        bool
}

var (
	traceWatchSleepRE   = regexp.MustCompile(`(?i)(\bgh\s+pr\s+checks\b[^\n;|&]*--watch\b|\bgh\s+run\s+watch\b|\bwatch\s+[^\s]|\bsleep\s+[0-9]+(?:\.[0-9]+)?s?\b)`)
	tracePythonRE       = regexp.MustCompile(`(?i)\bpython[0-9.]*\b`)
	traceHeredocRE      = regexp.MustCompile(`(?:<<\s*['"]?[A-Za-z_][A-Za-z0-9_]*['"]?|\s-c\s)`)
	tracePythonWriteRE  = regexp.MustCompile(`(?i)(?:write_text\s*\(|write_bytes\s*\(|\.write\s*\(|open\s*\([^)]*['"][wax]|os\.replace\s*\(|shutil\.|fileinput\.)`)
	traceGitRE          = regexp.MustCompile(`(?i)\bgit\b`)
	traceGHRE           = regexp.MustCompile(`(?i)\bgh\b`)
	traceGatesRE        = regexp.MustCompile(`(?i)(harbor-gates|harbor_gates|verify-all)`)
	traceDotnetRE       = regexp.MustCompile(`(?i)\bdotnet\b`)
	traceReadSearchRE   = regexp.MustCompile(`(?i)(?:^|[;&|]\s*|\s)(rg|grep|egrep|fgrep|sed|cat|head|tail|ls|find|wc|awk|nl|less|more)\b`)
	traceTestRE         = regexp.MustCompile(`(?i)(harbor-gates|harbor_gates|verify-all|\bdotnet\s+(?:test|build)\b|\bgo\s+test\b|\bpytest\b|\bnpm\s+test\b|\byarn\s+test\b|py_compile|--self-test|ui_artifacts\.py\s+--self-test|\bpython[0-9.]*\s+-m\s+(?:pytest|py_compile)\b)`)
	traceEditRE         = regexp.MustCompile(`(?i)(\bsed\s+-i\b|\bperl\s+-i\b|\bgit\s+apply\b|\bcat\s*>[^&]|\btee\s+\S|\bpython[0-9.]*\b[^\n]*write_text|\bpython[0-9.]*\b[^\n]*write_bytes)`)
	traceGitStateEditRE = regexp.MustCompile(`(?i)\bgit(?:\s+-C\s+\S+)?\s+(?:add|commit|rebase|merge|worktree\s+add|checkout\s+-B|switch\s+-c|reset|restore)\b`)
	traceFileRedirectRE = regexp.MustCompile(`(?i)\bcat\s*>\s*([^\s;&|]+)|\btee\s+(?:-a\s+)?([^\s;&|]+)`)
	traceCodeExtRE      = regexp.MustCompile(`(?i)\.(?:cs|md|go|py|json|yml|yaml|csproj|sln|sh|toml|props|targets|txt)$`)
	traceCIPhaseRE      = regexp.MustCompile(`(?i)(\bgh\s+(?:run|workflow|api)\b|\bgh\s+pr\s+(?:checks|create|merge)\b|\bgit(?:\s+-C\s+\S+)?\s+push\b)`)
	traceReviewPhaseRE  = regexp.MustCompile(`(?i)(\bgh\s+pr\s+(?:view|diff|review)\b|\bgh\s+pr\s+list\b)`)
	traceCIFailureCmdRE = regexp.MustCompile(`(?i)(\bgh\s+run\s+view\b|\bgh\s+pr\s+checks\b|\bharbor_ci_failures\b|\bharbor_ci_cycle\b|\bharbor_prs\b)`)
	traceRawLogRE       = regexp.MustCompile(`(?i)(\bgh\s+run\s+view\b[^\n;|&]*--log(?:-failed)?\b|\bgh\s+api\b[^\n;|&]*(?:/logs\b|/actions/jobs/[^/\s]+/logs))`)
	traceTrimmedCIRE    = regexp.MustCompile(`(?i)(\bharbor_ci_failures\b|\bharbor_ci_cycle\b|\bharbor_prs\b|\bharbor-insights\s+(?:ci-failures|ci-runs|prs)\b)`)
	traceAgentMapGoRE   = regexp.MustCompile(`(?i)\bgo\b[^\n;|&]*\brun\b[^\n;|&]*tools/agent-map|\bgo\b[^\n;|&]*tools/agent-map\b[^\n;|&]*\brun\b`)
	traceGitRunRE       = regexp.MustCompile(`(?i)\bgit\b(?:\s+-C\s+\S+)?\s+([a-z-]+)`)
	tracePRNumberRE     = regexp.MustCompile(`(?i)\bgh\s+pr\s+[a-z]+\s+(\d+)\b`)
	tracePRURLRE        = regexp.MustCompile(`pull/(\d+)`)
	traceRunViewIDRE    = regexp.MustCompile(`(?i)\bgh\s+run\s+view\s+(\d+)\b`)
	traceSleepRE        = regexp.MustCompile(`(?i)\bsleep\s+([0-9]+(?:\.[0-9]+)?)s?\b`)
	traceStrongFailRE   = regexp.MustCompile(`(?i)(##\[error\]|process completed with exit code|test run summary:\s*failed|verdict missing|^\s*failed:\s*[1-9]\d*\b|^\s*FAILED\b|^\s*fail:\s|\[fail\]|\bfatal:|^\s*panic:|unhandled exception|segmentation fault|core dumped|build FAILED)`)
	traceFileTokenRE    = regexp.MustCompile(`(?:^|[\s'"=(:;|&])((?:\./)?(?:[A-Za-z0-9_.-]+/)+[A-Za-z0-9_.-]+\.(?:cs|md|py|go|json|yml|yaml|csproj|sln|sh|toml|props|targets|txt))`)
	tracePRMergeStateRE = regexp.MustCompile(`(?i)"state"\s*:\s*"MERGED"|merged pull request|state:\s*MERGED\b|mergeCommit`)
	traceConflictRE     = regexp.MustCompile(`(?i)(git\s+rebase\s+--(?:continue|skip|abort)|diff-filter=U|^(?:<<<<<<<|=======|>>>>>>>)\s*$|<<<<<<<|>>>>>>>)`)
	traceCaretANSIBody  = regexp.MustCompile(`\^\[\[[0-9;?]*[ -/]*[@-~]`)
)

func roundTrace(v float64, places int) float64 {
	p := math.Pow(10, float64(places))
	return math.Round(v*p) / p
}

func traceMinutes(ms int64) float64 {
	return roundTrace(float64(ms)/60000.0, 3)
}

func traceApproxTokens(chars int) int {
	if chars <= 0 {
		return 0
	}
	return (chars + 3) / 4
}

func sanitizeTraceText(raw string) string {
	s := ansiRE.ReplaceAllString(raw, "")
	s = traceCaretANSIBody.ReplaceAllString(s, "")
	s = ctrlRE.ReplaceAllString(s, " ")
	s = summarySpaceRE.ReplaceAllString(s, " ")
	s = strings.TrimSpace(s)
	if s == "" {
		return ""
	}
	return redactTraceSecrets(s)
}

func boundedTraceText(raw string, max int) string {
	if max <= 0 {
		max = defaultTraceMaxTextChars
	}
	return truncateRunes(sanitizeTraceText(raw), max)
}

func redactTraceSecrets(s string) string {
	s = notePrivateKeyRE.ReplaceAllString(s, "***")
	s = redactExtendedSecrets(s)
	return s
}

func summarizeShellCommand(cmd string, max int) string {
	if max <= 0 {
		max = defaultTraceMaxTextChars
	}
	if strings.TrimSpace(cmd) == "" {
		return ""
	}
	raw := strings.ReplaceAll(cmd, "\r\n", "\n")
	lines := strings.Split(raw, "\n")
	first := ""
	firstIdx := 0
	for i, line := range lines {
		if strings.TrimSpace(line) == "" {
			continue
		}
		first = sanitizeTraceText(line)
		firstIdx = i
		break
	}
	if first == "" {
		return ""
	}
	restLines := 0
	for _, line := range lines[firstIdx+1:] {
		if strings.TrimSpace(line) != "" {
			restLines++
		}
	}
	if restLines > 0 {
		marker := fmt.Sprintf(" [+%d lines omitted]", restLines)
		markerRunes := utf8.RuneCountInString(marker)
		firstRunes := utf8.RuneCountInString(first)
		if firstRunes+markerRunes <= max {
			return first + marker
		}
		if avail := max - markerRunes; avail >= 2 {
			return truncateRunes(first, avail-1) + marker
		}
	}
	return truncateRunes(first, max)
}

func summarizeTraceInput(name string, input map[string]any, max int) string {
	if len(input) == 0 {
		return ""
	}
	if max <= 0 {
		max = defaultTraceMaxTextChars
	}
	switch strings.ToLower(strings.TrimSpace(name)) {
	case "shell", "bash", "command", "terminal":
		if cmd := safeToolArg(input, "command"); strings.TrimSpace(cmd) != "" {
			return summarizeShellCommand(cmd, max)
		}
		return boundedTraceText(safeToolArg(input, "workdir", "path"), max)
	case "read", "edit", "write", "notebook":
		return boundedTraceText(safeToolArg(input, "path", "filePath", "file"), max)
	case "grep", "glob":
		pattern := safeToolArg(input, "pattern")
		path := safeToolArg(input, "path")
		combined := strings.TrimSpace(pattern)
		if path != "" {
			if combined != "" {
				combined += " in " + path
			} else {
				combined = path
			}
		}
		return boundedTraceText(combined, max)
	case "webfetch":
		return boundedTraceText(safeToolArg(input, "url"), max)
	case "websearch":
		return boundedTraceText(safeToolArg(input, "query"), max)
	case "skill":
		return boundedTraceText(safeToolArg(input, "id", "name"), max)
	case "subagent":
		agent := safeToolArg(input, "agent")
		sid := safeToolArg(input, "sessionID", "sessionId")
		parts := make([]string, 0, 2)
		if agent != "" {
			parts = append(parts, "agent="+agent)
		}
		if sid != "" {
			parts = append(parts, "session="+sid)
		}
		return boundedTraceText(strings.Join(parts, " "), max)
	case "execute":
		return ""
	default:
		return boundedTraceText(safeToolArg(input, "path", "filePath", "file", "pattern", "query", "url", "command", "id"), max)
	}
}

func isShellToolName(name string) bool {
	switch strings.ToLower(strings.TrimSpace(name)) {
	case "shell", "bash", "command", "terminal":
		return true
	default:
		return false
	}
}

func isDirectEditTool(name string) bool {
	switch strings.ToLower(strings.TrimSpace(name)) {
	case "edit", "write", "apply_patch", "patch", "multiedit", "str_replace_editor":
		return true
	default:
		return false
	}
}

func isHarborInsightsMCPTool(name string) bool {
	switch strings.TrimSpace(name) {
	case "session_notes", "subagent_activity", "subagent_trace", "sessions_stats", "worktree_status",
		"pr_status", "ci_run_status", "ci_failure_findings", "project_affected", "notes_search":
		return true
	default:
		return false
	}
}

func isHarborInsightsCIMCPTool(name string) bool {
	switch strings.TrimSpace(name) {
	case "ci_run_status", "ci_failure_findings", "pr_status":
		return true
	default:
		return false
	}
}

func anyValueInt64(v any) (int64, bool) {
	switch t := v.(type) {
	case json.Number:
		if i, err := t.Int64(); err == nil {
			return i, true
		}
		if f, err := t.Float64(); err == nil {
			return int64(f), true
		}
	case float64:
		return int64(t), true
	case int:
		return int64(t), true
	case int64:
		return t, true
	case string:
		s := strings.TrimSpace(t)
		if s == "" {
			return 0, false
		}
		if i, err := strconv.ParseInt(s, 10, 64); err == nil {
			return i, true
		}
		if f, err := strconv.ParseFloat(s, 64); err == nil {
			return int64(f), true
		}
	}
	return 0, false
}

func anyValueBool(v any) bool {
	switch t := v.(type) {
	case bool:
		return t
	case string:
		b, err := strconv.ParseBool(strings.TrimSpace(t))
		return err == nil && b
	case float64:
		return t != 0
	case json.Number:
		if i, err := t.Int64(); err == nil {
			return i != 0
		}
	}
	return false
}

func parseTraceMetadataExit(meta map[string]any) (int, bool) {
	if meta == nil {
		return 0, false
	}
	v, ok := meta["exit"]
	if !ok || v == nil {
		return 0, false
	}
	if n, ok := anyValueInt64(v); ok {
		return int(n), true
	}
	return 0, false
}

func rawJSONText(raw json.RawMessage) string {
	if len(raw) == 0 {
		return ""
	}
	var s string
	if json.Unmarshal(raw, &s) == nil {
		return strings.TrimSpace(s)
	}
	var obj map[string]any
	if json.Unmarshal(raw, &obj) == nil {
		return strings.TrimSpace(safeToolArg(obj, "message", "error", "name", "value"))
	}
	return ""
}

func extractTraceOutput(raw json.RawMessage, content []json.RawMessage) (string, int) {
	if len(raw) > 0 {
		var s string
		if json.Unmarshal(raw, &s) == nil && s != "" {
			return s, utf8.RuneCountInString(s)
		}
	}
	var b strings.Builder
	for _, item := range content {
		var block struct {
			Type string `json:"type"`
			Text string `json:"text"`
		}
		if json.Unmarshal(item, &block) != nil || block.Type != "text" || block.Text == "" {
			continue
		}
		if b.Len() > 0 {
			b.WriteByte('\n')
		}
		b.WriteString(block.Text)
	}
	text := b.String()
	return text, utf8.RuneCountInString(text)
}

func loadTraceSessions(ctx context.Context, db string) (map[string]SessionRow, []SessionRow, string, []string, error) {
	if db == "" {
		db = defaultOpenCodeDB()
	}
	tablesJSON, err := runSQLiteJSON(ctx, db, `SELECT name FROM sqlite_master WHERE type IN ('table','view') ORDER BY name`)
	if err != nil {
		return nil, nil, "", nil, err
	}
	available := map[string]bool{}
	for _, name := range stringsFromRows(tablesJSON, "name") {
		available[strings.ToLower(name)] = true
	}
	table := ""
	var notes []string
	switch {
	case available["session_v2"]:
		table = "session_v2"
	case available["session"]:
		table = "session"
		notes = append(notes, "using legacy session table; session_v2 is absent")
	default:
		return nil, nil, "", nil, fmt.Errorf("no session_v2 or session table in %s", db)
	}
	cols, err := tableColumns(ctx, db, table)
	if err != nil {
		return nil, nil, table, notes, err
	}
	if !cols["id"] {
		return nil, nil, table, notes, fmt.Errorf("table %s has no id column", table)
	}
	textCols := []string{"id", "parent_id", "title", "directory", "path", "agent", "model"}
	intCols := []string{
		"tokens_input", "tokens_output", "tokens_reasoning",
		"tokens_cache_read", "tokens_cache_write",
		"time_created", "time_updated", "time_archived",
	}
	selects := make([]string, 0, len(textCols)+len(intCols)+1)
	for _, c := range textCols {
		if cols[c] {
			selects = append(selects, fmt.Sprintf(`COALESCE("%s",'') AS "%s"`, c, c))
		} else {
			selects = append(selects, fmt.Sprintf(`'' AS "%s"`, c))
		}
	}
	if cols["cost"] {
		selects = append(selects, `COALESCE("cost",0) AS "cost"`)
	} else {
		selects = append(selects, `0 AS "cost"`)
	}
	for _, c := range intCols {
		if cols[c] {
			selects = append(selects, fmt.Sprintf(`COALESCE("%s",0) AS "%s"`, c, c))
		} else {
			selects = append(selects, fmt.Sprintf(`0 AS "%s"`, c))
		}
	}
	query := fmt.Sprintf(`SELECT %s FROM "%s"`, strings.Join(selects, ", "), table)
	rawRows, err := runSQLiteJSON(ctx, db, query)
	if err != nil {
		return nil, nil, table, notes, err
	}
	byID := make(map[string]SessionRow, len(rawRows))
	rows := make([]SessionRow, 0, len(rawRows))
	for _, r := range rawRows {
		row := SessionRow{
			ID:               strings.TrimSpace(anyString(r, "id")),
			ParentID:         strings.TrimSpace(anyString(r, "parent_id")),
			Title:            truncateText(anyString(r, "title"), 200),
			Directory:        truncateRunes(strings.TrimSpace(anyString(r, "directory")), maxSubagentPathRunes),
			Path:             truncateRunes(strings.TrimSpace(anyString(r, "path")), maxSubagentPathRunes),
			Agent:            strings.TrimSpace(anyString(r, "agent")),
			Model:            simplifyModel(anyString(r, "model")),
			Cost:             anyFloat64(r, "cost"),
			TokensInput:      anyInt64(r, "tokens_input"),
			TokensOutput:     anyInt64(r, "tokens_output"),
			TokensReasoning:  anyInt64(r, "tokens_reasoning"),
			TokensCacheRead:  anyInt64(r, "tokens_cache_read"),
			TokensCacheWrite: anyInt64(r, "tokens_cache_write"),
			TimeCreated:      anyInt64(r, "time_created"),
			TimeUpdated:      anyInt64(r, "time_updated"),
			Archived:         anyInt64(r, "time_archived") > 0,
		}
		if row.ID == "" {
			continue
		}
		if row.ParentID == row.ID {
			row.ParentID = ""
		}
		byID[row.ID] = row
		rows = append(rows, row)
	}
	return byID, rows, table, notes, nil
}

func traceAWSAvailable(ctx context.Context, db string) (map[string]bool, error) {
	rows, err := runSQLiteJSON(ctx, db, `SELECT name FROM sqlite_master WHERE type IN ('table','view') ORDER BY name`)
	if err != nil {
		return nil, err
	}
	available := map[string]bool{}
	for _, name := range stringsFromRows(rows, "name") {
		available[strings.ToLower(name)] = true
	}
	return available, nil
}

func loadTraceMessages(ctx context.Context, db string, available map[string]bool, sessionID string) (map[string]int64, []traceSynthetic, string, []string) {
	counts := map[string]int64{}
	var synthetics []traceSynthetic
	var notes []string
	quotedID := sqliteQuote(sessionID)
	if available["session_message"] {
		cols, err := tableColumns(ctx, db, "session_message")
		if err == nil && cols["session_id"] {
			if cols["type"] {
				rows, err := runSQLiteJSON(ctx, db, fmt.Sprintf(`SELECT COALESCE("type",'') AS type, COUNT(*) AS n FROM "session_message" WHERE "session_id"=%s GROUP BY "type"`, quotedID))
				if err == nil {
					for _, r := range rows {
						typ := strings.TrimSpace(anyString(r, "type"))
						if typ == "" {
							typ = "unknown"
						}
						counts[typ] += anyInt64(r, "n")
					}
				} else {
					notes = append(notes, "session_message count query failed; message counts unavailable")
				}
			} else {
				rows, err := runSQLiteJSON(ctx, db, fmt.Sprintf(`SELECT COUNT(*) AS n FROM "session_message" WHERE "session_id"=%s`, quotedID))
				if err == nil && len(rows) > 0 {
					counts["unknown"] = anyInt64(rows[0], "n")
					notes = append(notes, "session_message type column unavailable; message types are unknown")
				}
			}
			if cols["type"] && cols["data"] {
				timeExpr := "0"
				switch {
				case cols["time_created"] && cols["time_updated"]:
					timeExpr = `COALESCE("time_created", "time_updated", 0)`
				case cols["time_created"]:
					timeExpr = `COALESCE("time_created",0)`
				case cols["time_updated"]:
					timeExpr = `COALESCE("time_updated",0)`
				}
				query := fmt.Sprintf(`SELECT COALESCE("id",'') AS id, %s AS ts, "data" AS data FROM "session_message" WHERE "session_id"=%s AND "type"='synthetic' ORDER BY ts LIMIT %d`,
					timeExpr, quotedID, maxTraceSyntheticRows)
				rows, err := runSQLiteJSON(ctx, db, query)
				if err == nil {
					for _, r := range rows {
						var raw struct {
							Metadata map[string]any `json:"metadata"`
						}
						if json.Unmarshal([]byte(anyString(r, "data")), &raw) != nil || raw.Metadata == nil {
							continue
						}
						syn := traceSynthetic{
							AtMs:         anyInt64(r, "ts"),
							ShellID:      strings.TrimSpace(safeToolArg(raw.Metadata, "shellID", "jobID")),
							State:        strings.TrimSpace(safeToolArg(raw.Metadata, "state")),
							Truncated:    anyValueBool(raw.Metadata["truncated"]),
							OutputLength: int(anyInt64Map(raw.Metadata, "outputLength")),
						}
						if n, ok := anyValueInt64(raw.Metadata["exit"]); ok {
							syn.HasExit = true
							syn.Exit = int(n)
						}
						if syn.ShellID != "" {
							synthetics = append(synthetics, syn)
						}
					}
				}
			}
			return counts, synthetics, "session_message", notes
		}
	}
	if available["message"] {
		cols, err := tableColumns(ctx, db, "message")
		if err == nil && cols["session_id"] {
			if cols["data"] {
				query := fmt.Sprintf(`SELECT "data" AS data FROM "message" WHERE "session_id"=%s LIMIT %d`, quotedID, maxTraceLegacyMessage+1)
				rows, err := runSQLiteJSON(ctx, db, query)
				if err == nil {
					capped := len(rows) > maxTraceLegacyMessage
					if capped {
						rows = rows[:maxTraceLegacyMessage]
						notes = append(notes, fmt.Sprintf("legacy message scan capped at %d rows", maxTraceLegacyMessage))
					}
					for _, r := range rows {
						var raw struct {
							Role string `json:"role"`
							Type string `json:"type"`
						}
						typ := "message"
						if json.Unmarshal([]byte(anyString(r, "data")), &raw) == nil {
							if s := strings.TrimSpace(raw.Role); s != "" {
								typ = s
							} else if s := strings.TrimSpace(raw.Type); s != "" {
								typ = s
							}
						}
						counts[typ]++
					}
					notes = append(notes, "message types parsed from legacy message table")
					return counts, nil, "message", notes
				}
			}
			rows, err := runSQLiteJSON(ctx, db, fmt.Sprintf(`SELECT COUNT(*) AS n FROM "message" WHERE "session_id"=%s`, quotedID))
			if err == nil && len(rows) > 0 {
				counts["message"] = anyInt64(rows[0], "n")
				notes = append(notes, "messages count rows in legacy message table")
				return counts, nil, "message", notes
			}
		}
	}
	return counts, synthetics, "", append(notes, "message tables unavailable; message counts are 0")
}

func anyInt64Map(m map[string]any, key string) int64 {
	if m == nil {
		return 0
	}
	if n, ok := anyValueInt64(m[key]); ok {
		return n
	}
	return 0
}

func loadTraceToolParts(ctx context.Context, db string, available map[string]bool, sessionID string) ([]map[string]any, string, []string) {
	quotedID := sqliteQuote(sessionID)
	var notes []string
	for _, candidate := range []string{"session_part", "part"} {
		if !available[candidate] {
			continue
		}
		cols, err := tableColumns(ctx, db, candidate)
		if err != nil || !cols["session_id"] || !cols["data"] {
			notes = append(notes, fmt.Sprintf("table %s lacks session_id/data; skipping", candidate))
			continue
		}
		createdExpr := "0"
		updatedExpr := "0"
		if cols["time_created"] {
			createdExpr = `COALESCE("time_created",0)`
		}
		if cols["time_updated"] {
			updatedExpr = `COALESCE("time_updated",0)`
		}
		orderCols := []string{}
		if cols["message_id"] {
			orderCols = append(orderCols, `"message_id"`)
		}
		if cols["ordinal"] {
			orderCols = append(orderCols, `"ordinal"`)
		}
		orderBy := fmt.Sprintf(`COALESCE(NULLIF(%s,0), NULLIF(%s,0), 0)`, updatedExpr, createdExpr)
		if len(orderCols) > 0 {
			orderBy += ", " + strings.Join(orderCols, ", ")
		}
		where := fmt.Sprintf(`"session_id"=%s`, quotedID)
		if cols["type"] {
			where += ` AND "type"='tool'`
		}
		query := fmt.Sprintf(`SELECT %s AS created_ts, %s AS updated_ts, "data" AS data FROM "%s" WHERE %s ORDER BY %s LIMIT %d`,
			createdExpr, updatedExpr, candidate, where, orderBy, maxTracePartRows+1)
		rows, err := runSQLiteJSON(ctx, db, query)
		if err != nil {
			notes = append(notes, fmt.Sprintf("tool part query failed on %s; trying fallback if available", candidate))
			continue
		}
		if len(rows) > maxTracePartRows {
			rows = rows[:maxTracePartRows]
			notes = append(notes, fmt.Sprintf("tool part scan capped at %d rows on %s", maxTracePartRows, candidate))
		}
		return rows, candidate, notes
	}
	return nil, "", append(notes, "tool part tables unavailable; action trace has no tool events")
}

func traceShellSegments(cmd string) []string {
	if strings.TrimSpace(cmd) == "" {
		return nil
	}
	parse := cmd
	if strings.Contains(cmd, "\n") {
		lines := strings.SplitN(cmd, "\n", 2)
		if strings.Contains(lines[0], "<<") {
			parse = lines[0]
		}
	}
	// Split on shell command separators, including pipeline/&&/||/; and newlines.
	re := regexp.MustCompile(`(?:&&|\|\||[;|\n])`)
	parts := re.Split(parse, -1)
	out := make([]string, 0, len(parts))
	for _, part := range parts {
		if s := strings.TrimSpace(part); s != "" {
			out = append(out, s)
		}
	}
	return out
}

func isTraceEnvAssignment(tok string) bool {
	idx := strings.Index(tok, "=")
	if idx <= 0 {
		return false
	}
	for i, r := range tok[:idx] {
		if (r >= 'a' && r <= 'z') || (r >= 'A' && r <= 'Z') || r == '_' || (i > 0 && r >= '0' && r <= '9') {
			continue
		}
		return false
	}
	return true
}

func traceSegmentExecBase(seg string) (string, string) {
	s := strings.TrimSpace(seg)
	s = strings.TrimLeft(s, "({")
	for {
		fields := strings.Fields(s)
		if len(fields) == 0 {
			return "", ""
		}
		first := fields[0]
		if isTraceEnvAssignment(first) {
			s = strings.TrimSpace(strings.TrimPrefix(s, first))
			continue
		}
		switch first {
		case "command", "exec", "time", "nohup", "env":
			s = strings.TrimSpace(strings.TrimPrefix(s, first))
			continue
		}
		first = strings.Trim(first, `"'`)
		if first == "" || strings.HasPrefix(first, ">") || strings.HasPrefix(first, "<") || strings.HasPrefix(first, "2>") || strings.HasPrefix(first, "1>") {
			return "", ""
		}
		base := first
		if idx := strings.LastIndex(base, "/"); idx >= 0 {
			base = base[idx+1:]
		}
		return first, strings.ToLower(base)
	}
}

func traceSegmentAddKind(ev *traceEventInternal, kind string) {
	for _, k := range ev.prEventKinds {
		if k == kind {
			return
		}
	}
	ev.prEventKinds = append(ev.prEventKinds, kind)
}

func classifyShellCommand(command string, ev *traceEventInternal, cats *TraceShellCategories) {
	if strings.TrimSpace(command) == "" {
		cats.Other++
		return
	}
	matched := false
	if tracePythonRE.MatchString(command) && traceHeredocRE.MatchString(command) && tracePythonWriteRE.MatchString(command) {
		cats.PythonEdits++
		ev.isPythonEdit = true
		ev.isFileEdit = true
		matched = true
	}
	var hasGit, hasGH, hasGates, hasDotnet, hasWatch, hasRead bool
	for _, seg := range traceShellSegments(command) {
		_, base := traceSegmentExecBase(seg)
		if base == "" {
			continue
		}
		segLower := strings.ToLower(seg)
		switch base {
		case "git":
			hasGit = true
		case "gh":
			hasGH = true
		case "rg", "grep", "egrep", "fgrep", "sed", "cat", "head", "tail", "ls", "find", "wc", "awk", "nl", "less", "more":
			hasRead = true
		case "dotnet":
			hasDotnet = true
		}
		if base == "watch" || base == "sleep" ||
			(base == "gh" && (strings.Contains(segLower, "pr checks") && strings.Contains(segLower, "--watch") || strings.Contains(segLower, "run watch"))) {
			hasWatch = true
		}
		if strings.Contains(base, "harbor-gates") || strings.Contains(base, "harbor_gates") || strings.Contains(base, "verify-all") {
			hasGates = true
		}
	}
	if hasGit {
		cats.Git++
		matched = true
	}
	if hasGH {
		cats.GH++
		matched = true
	}
	if hasGates {
		cats.Gates++
		matched = true
	}
	if hasDotnet {
		cats.Dotnet++
		matched = true
	}
	if hasRead {
		cats.ReadSearch++
		ev.isReadSearch = true
		matched = true
	}
	if hasWatch {
		cats.WatchSleep++
		ev.isWatch = true
		matched = true
	}
	if !matched {
		cats.Other++
	}
}

func traceFileRedirectIsEdit(command string) bool {
	for _, m := range traceFileRedirectRE.FindAllStringSubmatch(command, -1) {
		target := ""
		for i := 1; i < len(m); i++ {
			if strings.TrimSpace(m[i]) != "" {
				target = m[i]
				break
			}
		}
		if target == "" {
			continue
		}
		if strings.Contains(target, "/opencode/projects/") {
			continue
		}
		if traceCodeExtRE.MatchString(target) {
			return true
		}
	}
	return false
}

func detectTraceEventFlags(ev *traceEventInternal) {
	name := strings.ToLower(strings.TrimSpace(ev.name))
	if isDirectEditTool(ev.name) {
		ev.isFileEdit = true
	}
	if ev.isShell {
		if ev.isPythonEdit {
			ev.isFileEdit = true
		}
		if !ev.isPythonEdit && traceFileRedirectIsEdit(ev.command) {
			ev.isFileEdit = true
		}
		if ev.isWatch {
			ev.phase = "wait"
		} else if ev.isCIPhase || ev.isCICommand {
			ev.phase = "ci"
		} else if ev.isReviewCommand {
			ev.phase = "review"
		} else if ev.isTestCommand {
			ev.phase = "test"
		} else if ev.isFileEdit || ev.isPythonEdit || ev.isEditPhase {
			ev.phase = "edit"
		} else {
			ev.phase = "research"
		}
	} else {
		switch name {
		case "edit", "write", "apply_patch", "patch", "multiedit", "str_replace_editor":
			ev.phase = "edit"
		case "ci_run_status", "ci_failure_findings":
			ev.phase = "ci"
		case "subagent":
			ev.phase = "review"
		default:
			ev.phase = "research"
		}
	}
	if ev.isWatch || ev.waitMs > 0 {
		ev.phase = "wait"
	}
	if isHarborInsightsMCPTool(ev.name) {
		ev.mcpTool = true
		if isHarborInsightsCIMCPTool(ev.name) {
			ev.mcpCITool = true
		}
	}
}

func hasTraceFlag(seg string, flags ...string) bool {
	fields := strings.Fields(seg)
	for _, field := range fields {
		f := strings.Trim(field, `"'`)
		for _, want := range flags {
			if f == want || strings.HasPrefix(f, want+"=") {
				return true
			}
		}
	}
	return false
}

func isTraceCLIObservabilitySegment(seg, base string) bool {
	switch base {
	case "harbor-insights", "agent-map":
		return true
	case "go":
		return traceAgentMapGoRE.MatchString(seg)
	}
	return false
}

func detectTraceCommandSignals(ev *traceEventInternal) {
	if !ev.isShell {
		return
	}
	prSubRE := regexp.MustCompile(`(?i)^git(?:\s+-C\s+\S+)?\s+([a-z-]+)\b(.*)$`)
	for _, seg := range traceShellSegments(ev.command) {
		_, base := traceSegmentExecBase(seg)
		if base == "" {
			continue
		}
		if isTraceCLIObservabilitySegment(seg, base) {
			ev.cliObservability = true
		}
		segLower := strings.ToLower(seg)
		switch base {
		case "gh":
			// Extract PR number from gh pr <cmd> <n>.
			if m := tracePRNumberRE.FindStringSubmatch(seg); len(m) == 2 {
				if n, err := strconv.Atoi(m[1]); err == nil {
					ev.prNumber = n
				}
			}
			switch {
			case regexp.MustCompile(`(?i)\bgh\s+pr\s+create\b`).MatchString(seg):
				ev.isCIPhase = true
				ev.ghPRCreate = true
				traceSegmentAddKind(ev, "pr_create")
			case regexp.MustCompile(`(?i)\bgh\s+pr\s+checks\b`).MatchString(seg):
				ev.isCIPhase = true
				ev.isCICommand = true
				traceSegmentAddKind(ev, "pr_checks")
				if strings.Contains(segLower, "--watch") {
					ev.isWatch = true
				}
			case regexp.MustCompile(`(?i)\bgh\s+pr\s+merge\b`).MatchString(seg):
				ev.isCIPhase = true
				ev.ghPRMerge = true
				traceSegmentAddKind(ev, "pr_merge")
				if regexp.MustCompile(`(?i)\bgh\s+pr\s+merge\b[^\n;|&]*(?:--admin|--force)\b`).MatchString(seg) {
					ev.adminMerge = true
				}
			case regexp.MustCompile(`(?i)\bgh\s+pr\s+(?:view|diff|review|list)\b`).MatchString(seg):
				ev.isReviewCommand = true
				if regexp.MustCompile(`(?i)\bgh\s+pr\s+view\b`).MatchString(seg) {
					traceSegmentAddKind(ev, "pr_view")
				}
			}
			if regexp.MustCompile(`(?i)\bgh\s+(?:run|workflow|api)\b`).MatchString(seg) {
				ev.isCIPhase = true
				if regexp.MustCompile(`(?i)\bgh\s+run\s+view\b|\bgh\s+run\s+watch\b|\bgh\s+pr\s+checks\b`).MatchString(seg) {
					ev.isCICommand = true
				}
				if regexp.MustCompile(`(?i)\bgh\s+run\s+watch\b`).MatchString(seg) {
					ev.isWatch = true
				}
				if regexp.MustCompile(`(?i)\bgh\s+run\s+rerun\b|\bgh\s+workflow\s+run\b`).MatchString(seg) {
					ev.rerun = true
				}
			}
			if m := traceRunViewIDRE.FindStringSubmatch(seg); len(m) == 2 {
				if id, err := strconv.ParseInt(m[1], 10, 64); err == nil {
					ev.failedRunID = id
				}
			}
			if traceRawLogRE.MatchString(seg) {
				ev.rawLog = true
			}
		case "git":
			m := prSubRE.FindStringSubmatch(strings.TrimSpace(seg))
			if len(m) < 2 {
				break
			}
			sub := strings.ToLower(m[1])
			rest := seg
			if len(m) >= 3 {
				rest = m[2]
			}
			switch sub {
			case "commit":
				ev.gitCommit = true
				ev.commitCommand = true
				ev.isEditPhase = true
			case "rebase":
				ev.isEditPhase = true
				lowerRest := strings.ToLower(rest)
				if strings.Contains(lowerRest, "--continue") || strings.Contains(lowerRest, "--skip") || strings.Contains(lowerRest, "--abort") {
					ev.rebaseConflict = true
				} else {
					ev.rebaseStart = true
				}
			case "push":
				ev.push = true
				ev.isCIPhase = true
				if hasTraceFlag(rest, "-f", "--force", "--force-with-lease") || strings.Contains(strings.ToLower(rest), "--force-with-lease") {
					ev.forcePush = true
				}
			case "worktree":
				lowerRest := strings.ToLower(rest)
				if strings.Contains(lowerRest, " remove") || strings.HasPrefix(strings.TrimSpace(lowerRest), "remove") {
					ev.cleanup = true
				}
				if strings.Contains(lowerRest, " add") || strings.HasPrefix(strings.TrimSpace(lowerRest), "add") {
					ev.isEditPhase = true
				}
			case "branch":
				if hasTraceFlag(rest, "-d", "-D", "--delete") {
					ev.cleanup = true
				}
			case "apply":
				ev.isFileEdit = true
				ev.isEditPhase = true
			case "add", "merge", "reset", "restore", "checkout", "switch":
				ev.isEditPhase = true
			}
		case "sed", "perl":
			if hasTraceFlag(seg, "-i") || hasTraceFlag(seg, "-i.bak") || strings.Contains(seg, "-i'") {
				ev.isFileEdit = true
			}
		}
		if strings.Contains(base, "harbor_ci_failures") || strings.Contains(base, "harbor_ci_cycle") ||
			strings.Contains(base, "harbor_prs") || base == "harbor-insights" {
			if base != "harbor-insights" || regexp.MustCompile(`(?i)\bharbor-insights\s+(?:ci-failures|ci-runs|prs)\b`).MatchString(seg) {
				ev.trimmedCI = true
				ev.isCICommand = true
				ev.isCIPhase = true
			}
		}
		if base != "rg" && base != "grep" && base != "egrep" && base != "fgrep" && base != "sed" &&
			base != "cat" && base != "head" && base != "tail" && base != "find" && base != "ls" {
			if traceTestRE.MatchString(seg) {
				ev.isTestCommand = true
			}
		}
	}
	if ev.isPythonEdit && (strings.Contains(ev.command, "<<<<<<<") || strings.Contains(ev.command, ">>>>>>>")) {
		ev.rebaseConflict = true
	}
	if ev.isReadSearch {
		seen := map[string]bool{}
		for _, match := range traceFileTokenRE.FindAllStringSubmatch(ev.command, -1) {
			if len(match) < 2 {
				continue
			}
			p := strings.TrimPrefix(match[1], "./")
			if strings.HasPrefix(strings.ToLower(p), "http") || seen[p] {
				continue
			}
			seen[p] = true
			ev.fileRefs = append(ev.fileRefs, p)
			if len(ev.fileRefs) >= 8 {
				break
			}
		}
	}
}

func extractTraceStrongFailureLine(output string) (string, bool) {
	if strings.TrimSpace(output) == "" {
		return "", false
	}
	// Bound scan to avoid pathological outputs.
	lines := strings.Split(strings.ReplaceAll(output, "\r\n", "\n"), "\n")
	if len(lines) > 4000 {
		lines = lines[:4000]
	}
	for _, line := range lines {
		clean := sanitizeTraceText(line)
		if clean == "" {
			continue
		}
		// Strip common CI log timestamp prefixes before marker matching.
		if traceStrongFailRE.MatchString(clean) {
			return clean, true
		}
	}
	return "", false
}

func classifyTraceFailure(ev *traceEventInternal, maxTextChars int) {
	ev.suspected = false
	ev.failureReason = ""
	ev.failureSummary = ""
	statusLower := strings.ToLower(strings.TrimSpace(ev.status))
	if statusLower == "error" || statusLower == "failed" || statusLower == "failure" {
		ev.suspected = true
		ev.failureReason = "status=" + ev.status
	}
	if ev.suspected {
		ev.failureSummary = boundedTraceText(ev.status, maxTextChars)
		return
	}
	if ev.hasExit && ev.exitCode != 0 {
		isSearchNoMatch := false
		if ev.isShell && ev.exitCode == 1 {
			outTrim := strings.TrimSpace(ev.outputText)
			noOutput := outTrim == "" || outTrim == "(no output)"
			allReadSearch := len(traceShellSegments(ev.command)) > 0
			hasSearch := false
			for _, seg := range traceShellSegments(ev.command) {
				_, base := traceSegmentExecBase(seg)
				if base == "rg" || base == "grep" || base == "egrep" || base == "fgrep" {
					hasSearch = true
				}
				if base == "" || strings.Contains(base, "harbor_ci") || strings.Contains(base, "harbor_prs") {
					allReadSearch = false
					break
				}
				switch base {
				case "rg", "grep", "egrep", "fgrep", "sed", "cat", "head", "tail", "ls", "find", "wc", "awk", "nl", "less", "more", "cd":
				default:
					allReadSearch = false
				}
			}
			isSearchNoMatch = (hasSearch && noOutput) || allReadSearch
		}
		if !isSearchNoMatch {
			ev.suspected = true
			ev.failureReason = fmt.Sprintf("exit %d", ev.exitCode)
			summary := strings.TrimSpace(ev.failureReason)
			if line, ok := extractTraceStrongFailureLine(ev.outputText); ok {
				summary = summary + ": " + line
			} else if first := firstNonEmptyLine(ev.outputText); first != "" {
				summary += ": " + first
			}
			ev.failureSummary = boundedTraceText(summary, maxTextChars)
			return
		}
	}
	// Output marker scanning only for CI/test commands; read/search/grep output
	// often contains source code words like "error" or "failed".
	if ev.isShell && (ev.phase == "ci" || ev.phase == "test" || ev.isCICommand || ev.isTestCommand) {
		if line, ok := extractTraceStrongFailureLine(ev.outputText); ok {
			ev.suspected = true
			ev.failureReason = "output marker"
			ev.failureSummary = boundedTraceText(line, maxTextChars)
			return
		}
	}
}

func firstNonEmptyLine(s string) string {
	for _, line := range strings.Split(strings.ReplaceAll(s, "\r\n", "\n"), "\n") {
		if clean := sanitizeTraceText(line); clean != "" {
			return clean
		}
	}
	return ""
}

func pickTraceSelection(rows []SessionRow, opts TraceOptions) (SessionRow, []TraceCandidate, int, bool) {
	limit := normalizeTraceLimit(opts.Limit)
	parentID := strings.TrimSpace(opts.ParentID)
	candidates := make([]SessionRow, 0)
	for _, r := range rows {
		if r.ParentID == "" || r.ParentID == r.ID {
			continue
		}
		if parentID != "" && r.ParentID != parentID {
			continue
		}
		if opts.SinceMs > 0 && r.TimeUpdated < opts.SinceMs {
			continue
		}
		candidates = append(candidates, r)
	}
	sort.Slice(candidates, func(i, j int) bool {
		if candidates[i].TimeUpdated != candidates[j].TimeUpdated {
			return candidates[i].TimeUpdated > candidates[j].TimeUpdated
		}
		return candidates[i].ID < candidates[j].ID
	})
	matched := len(candidates)
	if matched == 0 {
		return SessionRow{}, nil, 0, false
	}
	if len(candidates) > limit {
		candidates = candidates[:limit]
	}
	out := make([]TraceCandidate, 0, len(candidates))
	for _, r := range candidates {
		out = append(out, TraceCandidate{
			SessionID:     r.ID,
			ParentID:      r.ParentID,
			Title:         r.Title,
			UpdatedAt:     msToRFC3339(r.TimeUpdated),
			TimeUpdatedMs: r.TimeUpdated,
		})
	}
	return candidates[0], out, matched, true
}

func normalizeTraceLimit(v int) int {
	if v <= 0 {
		return defaultTraceLimit
	}
	if v > maxTraceLimit {
		return maxTraceLimit
	}
	return v
}

func normalizeTraceMaxEvents(v int) int {
	if v <= 0 {
		return defaultTraceMaxEvents
	}
	if v > maxTraceMaxEvents {
		return maxTraceMaxEvents
	}
	return v
}

func normalizeTraceMaxTextChars(v int) int {
	if v <= 0 {
		return defaultTraceMaxTextChars
	}
	if v > maxTraceMaxTextChars {
		return maxTraceMaxTextChars
	}
	return v
}

func subagentTrace(ctx context.Context, db string, opts TraceOptions) (SubagentTraceResult, error) {
	if opts.DBPath == "" {
		opts.DBPath = db
	}
	if opts.DBPath == "" {
		opts.DBPath = defaultOpenCodeDB()
	}
	now := opts.Now
	if now.IsZero() {
		now = time.Now().UTC()
	}
	sessionByID, rows, sessionTable, notes, err := loadTraceSessions(ctx, opts.DBPath)
	if err != nil {
		return SubagentTraceResult{}, err
	}
	selection := TraceSelection{Mode: "explicit"}
	target, ok := sessionByID[strings.TrimSpace(opts.SessionID)]
	if strings.TrimSpace(opts.SessionID) == "" {
		selection.Mode = "recent_child"
		var candidates []TraceCandidate
		var matched int
		target, candidates, matched, ok = pickTraceSelection(rows, opts)
		selection.Matched = matched
		selection.Candidates = candidates
		if !ok {
			return SubagentTraceResult{}, fmt.Errorf("no matching child sessions for parentId/since; pass sessionId")
		}
	} else {
		if !ok {
			return SubagentTraceResult{}, fmt.Errorf("session %q not found in %s", opts.SessionID, opts.DBPath)
		}
		selection.Matched = 1
		if target.ParentID != "" && target.ParentID != target.ID {
			notes = append(notes, fmt.Sprintf("session %s is a child of %s", target.ID, target.ParentID))
		}
	}
	maxEvents := normalizeTraceMaxEvents(opts.MaxEvents)
	maxTextChars := normalizeTraceMaxTextChars(opts.MaxTextChars)
	limit := normalizeTraceLimit(opts.Limit)
	filter := TraceFilter{
		SessionID:            strings.TrimSpace(opts.SessionID),
		ParentID:             strings.TrimSpace(opts.ParentID),
		Since:                opts.SinceLabel,
		SinceMs:              opts.SinceMs,
		Limit:                limit,
		MaxEvents:            maxEvents,
		MaxTextChars:         maxTextChars,
		IncludeOutputPreview: opts.IncludeOutputPreview,
	}
	available, err := traceAWSAvailable(ctx, opts.DBPath)
	if err != nil {
		return SubagentTraceResult{}, err
	}
	msgCounts, synthetics, messageSource, msgNotes := loadTraceMessages(ctx, opts.DBPath, available, target.ID)
	notes = append(notes, msgNotes...)
	partRows, partsSource, partNotes := loadTraceToolParts(ctx, opts.DBPath, available, target.ID)
	notes = append(notes, partNotes...)

	synthByShell := map[string]traceSynthetic{}
	for _, syn := range synthetics {
		if syn.ShellID == "" {
			continue
		}
		if prev, exists := synthByShell[syn.ShellID]; !exists || syn.AtMs >= prev.AtMs {
			synthByShell[syn.ShellID] = syn
		}
	}

	events := make([]traceEventInternal, 0, len(partRows))
	malformedParts := 0
	for i, row := range partRows {
		dataStr := anyString(row, "data")
		var raw struct {
			Type  string          `json:"type"`
			Name  string          `json:"name"`
			Tool  string          `json:"tool"`
			State json.RawMessage `json:"state"`
			Time  struct {
				Created   int64 `json:"created"`
				Ran       int64 `json:"ran"`
				Completed int64 `json:"completed"`
			} `json:"time"`
		}
		if json.Unmarshal([]byte(dataStr), &raw) != nil {
			malformedParts++
			continue
		}
		if raw.Type != "" && raw.Type != "tool" {
			continue
		}
		name := strings.TrimSpace(raw.Name)
		if name == "" {
			name = strings.TrimSpace(raw.Tool)
		}
		if name == "" {
			continue
		}
		var state struct {
			Status   string            `json:"status"`
			Input    map[string]any    `json:"input"`
			Content  []json.RawMessage `json:"content"`
			Output   json.RawMessage   `json:"output"`
			Metadata map[string]any    `json:"metadata"`
			Error    json.RawMessage   `json:"error"`
		}
		if len(raw.State) > 0 {
			if err := json.Unmarshal(raw.State, &state); err != nil {
				var statusOnly struct {
					Status string `json:"status"`
				}
				if json.Unmarshal(raw.State, &statusOnly) == nil {
					state.Status = statusOnly.Status
				}
			}
		}
		status := strings.TrimSpace(state.Status)
		metaStatus := strings.TrimSpace(safeToolArg(state.Metadata, "status"))
		if status == "" {
			status = metaStatus
		}
		atMs := raw.Time.Created
		partCreated := anyInt64(row, "created_ts")
		partUpdated := anyInt64(row, "updated_ts")
		if atMs == 0 {
			atMs = partCreated
		}
		if atMs == 0 {
			atMs = raw.Time.Completed
		}
		if atMs == 0 {
			atMs = partUpdated
		}
		endMs := raw.Time.Completed
		if endMs == 0 {
			endMs = partUpdated
		}
		if endMs < atMs {
			endMs = atMs
		}
		outputText, outputChars := extractTraceOutput(state.Output, state.Content)
		exitCode, hasExit := parseTraceMetadataExit(state.Metadata)
		shellID := strings.TrimSpace(safeToolArg(state.Metadata, "shellID"))
		ev := traceEventInternal{
			order:       i,
			atMs:        atMs,
			endMs:       endMs,
			durationMs:  maxInt64(0, endMs-atMs),
			name:        truncateRunes(name, maxToolNameRunes),
			status:      status,
			metaStatus:  metaStatus,
			hasExit:     hasExit,
			exitCode:    exitCode,
			truncated:   anyValueBool(state.Metadata["truncated"]),
			outputText:  outputText,
			outputChars: outputChars,
			isShell:     isShellToolName(name),
			shellID:     shellID,
		}
		if ev.isShell {
			ev.command = safeToolArg(state.Input, "command")
		}
		if shellID != "" {
			if syn, ok := synthByShell[shellID]; ok && syn.AtMs >= atMs {
				if syn.AtMs > atMs {
					ev.waitMs = syn.AtMs - atMs
					ev.async = true
				}
				if syn.State != "" {
					ev.status = syn.State
				}
				if syn.HasExit {
					ev.hasExit = true
					ev.exitCode = syn.Exit
				}
				if syn.Truncated {
					ev.truncated = true
				}
				if syn.OutputLength > ev.outputChars {
					ev.outputChars = syn.OutputLength
				}
			} else if metaStatus == "running" {
				ev.status = "running"
				ev.async = true
			}
		}
		ev.inputSummary = summarizeTraceInput(ev.name, state.Input, maxTextChars)
		if ev.isShell && ev.command != "" {
			ev.repeatKey = regexp.MustCompile(`\s+`).ReplaceAllString(strings.TrimSpace(ev.command), " ")
		} else if !ev.isShell {
			ev.repeatKey = ev.inputSummary
		}
		events = append(events, ev)
	}
	if malformedParts > 0 {
		notes = append(notes, fmt.Sprintf("skipped %d malformed tool part rows", malformedParts))
	}
	sort.SliceStable(events, func(i, j int) bool {
		if events[i].atMs != events[j].atMs {
			return events[i].atMs < events[j].atMs
		}
		return events[i].order < events[j].order
	})
	startMs := target.TimeCreated
	if startMs == 0 && len(events) > 0 {
		startMs = events[0].atMs
	}
	endMs := target.TimeUpdated
	if endMs < startMs {
		endMs = startMs
	}

	// Classify shell categories, phases, and per-event signals.
	var shellCats TraceShellCategories
	for i := range events {
		ev := &events[i]
		ev.order = i
		if ev.isShell {
			classifyShellCommand(ev.command, ev, &shellCats)
		}
		detectTraceCommandSignals(ev)
		detectTraceEventFlags(ev)
		classifyTraceFailure(ev, maxTextChars)
	}

	summary := TraceSummary{
		SessionID:         target.ID,
		ParentID:          target.ParentID,
		Title:             target.Title,
		Directory:         target.Directory,
		Worktree:          target.Path,
		Agent:             target.Agent,
		Model:             target.Model,
		StartedAt:         msToRFC3339(startMs),
		EndedAt:           msToRFC3339(endMs),
		TimeCreatedMs:     target.TimeCreated,
		TimeUpdatedMs:     target.TimeUpdated,
		WallMs:            maxInt64(0, endMs-startMs),
		Tokens:            target.Tokens(),
		CostUSD:           roundCost(target.Cost),
		MessageCounts:     msgCounts,
		ToolStats:         []TraceToolStat{},
		ShellCategories:   shellCats,
		PhaseBreakdown:    []TracePhase{},
		PR:                TracePRMetrics{Events: []TracePREvent{}},
		RepeatedCommands:  []TraceRepeat{},
		RepeatedFileReads: []TraceRepeat{},
	}
	summary.WallMinutes = traceMinutes(summary.WallMs)
	if summary.Tokens.Input+summary.Tokens.CacheRead > 0 {
		summary.CacheReadRatio = roundTrace(float64(summary.Tokens.CacheRead)/float64(summary.Tokens.Input+summary.Tokens.CacheRead), 4)
	}
	if summary.WallMinutes > 0 {
		summary.CostPerMinute = roundTrace(summary.CostUSD/summary.WallMinutes, 6)
	}
	totalTools := len(events)
	summary.TotalToolCalls = totalTools
	if totalTools > 0 {
		summary.CostPerToolCall = roundTrace(summary.CostUSD/float64(totalTools), 8)
	}
	var messageRows int64
	for k, v := range msgCounts {
		messageRows += v
		if k == "user" || k == "assistant" {
			summary.Messages += v
		}
	}
	if summary.Messages == 0 && messageRows > 0 {
		summary.Messages = messageRows
	}
	summary.MessageRows = messageRows

	toolStatMap := map[string]*TraceToolStat{}
	phaseWall := map[string]int64{"research": 0, "edit": 0, "test": 0, "ci": 0, "review": 0, "wait": 0}
	phaseEvents := map[string]int{}
	repeatCmdCounts := map[string]int{}
	repeatCmdDisplay := map[string]string{}
	repeatFileCounts := map[string]int{}
	firstEditMs := int64(0)
	firstTestMs := int64(0)
	firstCommitMs := int64(0)
	firstPRMs := int64(0)
	firstMergeMs := int64(0)
	prCreatedAt := int64(0)
	mergeAt := int64(0)
	cleanupTimes := make([]int64, 0)
	failedWatchCount := 0
	ciFailedRuns := map[int64]bool{}
	attributedWall := int64(0)
	addFailedRun := func(id int64) {
		if id > 0 {
			ciFailedRuns[id] = true
		}
	}

	for i := range events {
		ev := &events[i]
		ev.order = i + 1
		elapsedMs := maxInt64(0, ev.atMs-startMs)
		if ev.name != "" {
			if ev.isShell {
				summary.ShellCalls++
			}
			if isDirectEditTool(ev.name) {
				summary.EditWriteToolCalls++
			}
			if ev.mcpTool {
				summary.CI.MCPToolCalls++
			}
			if ev.mcpCITool {
				summary.CI.MCPCIToolCalls++
			}
			if ev.cliObservability {
				summary.CI.CLIObservabilityCalls++
			}
		}
		if ev.isPythonEdit {
			summary.ShellPythonEditCalls++
		}
		// Tool stats.
		if ev.name != "" {
			stat := toolStatMap[ev.name]
			if stat == nil {
				stat = &TraceToolStat{Name: ev.name}
				toolStatMap[ev.name] = stat
			}
			stat.Count++
			stat.TotalDurationMs += ev.durationMs
			if ev.durationMs > stat.MaxDurationMs {
				stat.MaxDurationMs = ev.durationMs
			}
			stat.OutputChars += ev.outputChars
		}
		// Output sizes.
		summary.TotalToolOutputChars += ev.outputChars
		switch {
		case ev.outputChars == 0:
			summary.OutputSizeBuckets.Empty++
		case ev.outputChars <= 2000:
			summary.OutputSizeBuckets.Small++
		case ev.outputChars <= hugeOutputChars:
			summary.OutputSizeBuckets.Medium++
		case ev.outputChars <= 100000:
			summary.OutputSizeBuckets.Large++
		default:
			summary.OutputSizeBuckets.Huge++
		}
		if ev.outputChars > hugeOutputChars {
			summary.OutputsOver20k++
		}
		if ev.suspected {
			summary.SuspectedFailures++
		}
		if ev.isShell && ev.isReadSearch {
			summary.ShellReadOutputChars += ev.outputChars
			summary.ReadSearchOutputChars += ev.outputChars
		} else if !ev.isShell && isReadSearchToolName(ev.name) {
			summary.DirectReadOutputChars += ev.outputChars
			summary.ReadSearchOutputChars += ev.outputChars
		}
		if ev.waitMs > 0 {
			summary.WaitWallMs += ev.waitMs
			summary.WaitCalls++
			if ev.waitMs > summary.LongestWaitMs {
				summary.LongestWaitMs = ev.waitMs
				summary.LongestWaitTool = ev.name
				summary.LongestWaitSummary = ev.inputSummary
			}
		}
		// Phase attribution.
		phase := ev.phase
		if phase == "" {
			phase = "research"
		}
		phaseWall[phase] += ev.durationMs + ev.waitMs
		phaseEvents[phase]++
		attributedWall += ev.durationMs + ev.waitMs
		// Milestones.
		if (ev.isFileEdit || isDirectEditTool(ev.name)) && firstEditMs == 0 {
			firstEditMs = ev.atMs
		}
		if phase == "test" && firstTestMs == 0 {
			firstTestMs = ev.atMs
		}
		if ev.gitCommit {
			if firstCommitMs == 0 {
				firstCommitMs = ev.atMs
			}
			summary.CommitCount++
		}
		if ev.ghPRCreate && firstPRMs == 0 {
			firstPRMs = ev.atMs
		}
		if ev.isShell && strings.Contains(strings.ToLower(ev.command), "gh pr create") && prCreatedAt == 0 {
			prCreatedAt = ev.atMs
		}
		// CI and git process signals.
		if ev.isWatch {
			summary.CI.WatchCycles++
			if ev.suspected && ev.hasExit && ev.exitCode != 0 {
				failedWatchCount++
			}
		}
		if ev.isShell && ev.isCICommand && ev.suspected {
			if ev.failedRunID > 0 {
				addFailedRun(ev.failedRunID)
			}
		}
		if ev.rawLog {
			summary.CI.RawLogCalls++
		}
		if ev.trimmedCI {
			summary.CI.TrimmedCICalls++
		}
		if ev.rebaseStart {
			summary.CI.RebaseCount++
		}
		if ev.rebaseConflict {
			summary.CI.ConflictCount++
		}
		if ev.forcePush {
			summary.CI.ForcePushCount++
		}
		if ev.push {
			summary.CI.PushCount++
		}
		if ev.rerun {
			summary.CI.Reruns++
		}
		if ev.cleanup {
			cleanupTimes = append(cleanupTimes, ev.atMs)
		}
		// PR and merge events.
		mergeDetected := false
		if ev.isShell {
			lowerCmd := strings.ToLower(ev.command)
			mergeState := strings.Contains(lowerCmd, "gh pr") && tracePRMergeStateRE.MatchString(ev.outputText)
			if ev.ghPRMerge {
				summary.PR.SelfMerge = true
				summary.PR.SelfMergeCount++
				if ev.adminMerge {
					summary.PR.AdminMergeCount++
				}
				mergeDetected = true
				prNumber := ev.prNumber
				if prNumber == 0 {
					if m := tracePRURLRE.FindStringSubmatch(ev.outputText); len(m) == 2 {
						prNumber, _ = strconv.Atoi(m[1])
					}
				}
				summary.PR.Events = append(summary.PR.Events, TracePREvent{
					Kind: "pr_merge", At: msToRFC3339(ev.atMs), ElapsedMs: elapsedMs,
					ElapsedMinutes: traceMinutes(elapsedMs), PR: prNumber, Summary: ev.inputSummary,
				})
			} else if mergeState {
				mergeDetected = true
				prNumber := ev.prNumber
				if prNumber == 0 {
					if m := tracePRURLRE.FindStringSubmatch(ev.outputText); len(m) == 2 {
						prNumber, _ = strconv.Atoi(m[1])
					}
				}
				summary.PR.Events = append(summary.PR.Events, TracePREvent{
					Kind: "merge_observed", At: msToRFC3339(ev.atMs), ElapsedMs: elapsedMs,
					ElapsedMinutes: traceMinutes(elapsedMs), PR: prNumber, Summary: ev.inputSummary,
				})
			}
			if ev.ghPRCreate {
				summary.PR.Events = append(summary.PR.Events, TracePREvent{
					Kind: "pr_create", At: msToRFC3339(ev.atMs), ElapsedMs: elapsedMs,
					ElapsedMinutes: traceMinutes(elapsedMs), PR: ev.prNumber, Summary: ev.inputSummary,
				})
			}
			for _, kind := range ev.prEventKinds {
				if kind == "pr_create" || kind == "pr_merge" || kind == "pr_view" && mergeState {
					continue
				}
				if kind == "pr_checks" || kind == "pr_view" {
					summary.PR.Events = append(summary.PR.Events, TracePREvent{
						Kind: kind, At: msToRFC3339(ev.atMs), ElapsedMs: elapsedMs,
						ElapsedMinutes: traceMinutes(elapsedMs), PR: ev.prNumber, Summary: ev.inputSummary,
					})
				}
			}
		}
		if mergeDetected {
			summary.PR.MergeEvents++
			if mergeAt == 0 {
				mergeAt = ev.atMs
			}
			if firstMergeMs == 0 {
				firstMergeMs = ev.atMs
			}
		}
		// Repeated commands (shell) and file reads.
		if ev.isShell && ev.repeatKey != "" {
			repeatCmdCounts[ev.repeatKey]++
			if _, ok := repeatCmdDisplay[ev.repeatKey]; !ok {
				repeatCmdDisplay[ev.repeatKey] = ev.inputSummary
			}
		}
		if ev.isShell && ev.isReadSearch {
			for _, ref := range ev.fileRefs {
				key := boundedTraceText(ref, maxTextChars)
				if key != "" {
					repeatFileCounts[key]++
				}
			}
		} else if !ev.isShell && strings.EqualFold(ev.name, "read") && ev.inputSummary != "" {
			repeatFileCounts[ev.inputSummary]++
		}
	}
	if firstMergeMs > 0 {
		// mergeAt already set to first merge.
	}
	premature := 0
	for _, t := range cleanupTimes {
		if mergeAt > 0 {
			if t < mergeAt {
				premature++
			}
		} else if prCreatedAt > 0 && t > prCreatedAt {
			premature++
		}
	}
	summary.PR.CleanupCount = len(cleanupTimes)
	summary.PR.PrematureCleanupCount = premature
	summary.PR.CleanupBeforeMerge = premature > 0
	// CI red cycles and failed run IDs.
	summary.CI.ObservabilityToolCalls = summary.CI.MCPToolCalls + summary.CI.CLIObservabilityCalls
	summary.CI.TrimmedCICalls += summary.CI.MCPCIToolCalls
	summary.CI.FailedRunIDs = make([]int64, 0, len(ciFailedRuns))
	for id := range ciFailedRuns {
		summary.CI.FailedRunIDs = append(summary.CI.FailedRunIDs, id)
	}
	sort.Slice(summary.CI.FailedRunIDs, func(i, j int) bool { return summary.CI.FailedRunIDs[i] < summary.CI.FailedRunIDs[j] })
	if failedWatchCount > 0 {
		summary.CI.RedCycles = failedWatchCount
	} else {
		summary.CI.RedCycles = len(ciFailedRuns)
	}
	summary.AttributedWallMs = attributedWall
	summary.WaitWallMinutes = traceMinutes(summary.WaitWallMs)
	summary.ApproxOutputTokens = traceApproxTokens(summary.TotalToolOutputChars)
	summary.DirtyPhaseMs = 0
	if firstEditMs > 0 {
		dirtyEnd := firstCommitMs
		if dirtyEnd == 0 {
			dirtyEnd = endMs
		}
		if dirtyEnd < firstEditMs {
			dirtyEnd = firstEditMs
		}
		summary.DirtyPhaseMs = dirtyEnd - firstEditMs
		summary.DirtyPhaseMinutes = traceMinutes(summary.DirtyPhaseMs)
	}
	summary.Milestones = TraceMilestones{
		FirstEdit:   traceMilestone(firstEditMs, startMs),
		FirstTest:   traceMilestone(firstTestMs, startMs),
		FirstCommit: traceMilestone(firstCommitMs, startMs),
		FirstPR:     traceMilestone(firstPRMs, startMs),
		FirstMerge:  traceMilestone(firstMergeMs, startMs),
	}
	// Tool stats slice.
	for _, stat := range toolStatMap {
		if stat.Count > 0 {
			stat.AvgDurationMs = stat.TotalDurationMs / int64(stat.Count)
		}
		summary.ToolStats = append(summary.ToolStats, *stat)
	}
	sort.Slice(summary.ToolStats, func(i, j int) bool {
		if summary.ToolStats[i].Count != summary.ToolStats[j].Count {
			return summary.ToolStats[i].Count > summary.ToolStats[j].Count
		}
		return summary.ToolStats[i].Name < summary.ToolStats[j].Name
	})
	// Phase breakdown fixed order.
	for _, phase := range []string{"research", "edit", "test", "ci", "review", "wait"} {
		wall := phaseWall[phase]
		pct := 0.0
		if attributedWall > 0 {
			pct = roundTrace(float64(wall)*100/float64(attributedWall), 1)
		}
		summary.PhaseBreakdown = append(summary.PhaseBreakdown, TracePhase{
			Phase: phase, WallMs: wall, Pct: pct, EventCount: phaseEvents[phase],
		})
	}
	// Repeated commands and reads.
	summary.RepeatedCommands = topTraceRepeats(repeatCmdCounts, repeatCmdDisplay)
	summary.RepeatedFileReads = topTraceRepeats(repeatFileCounts, nil)

	// Timeline bounded to maxEvents.
	timeline := make([]TraceEvent, 0, minInt(totalTools, maxEvents))
	for i := range events {
		if len(timeline) >= maxEvents {
			break
		}
		ev := &events[i]
		elapsedMs := maxInt64(0, ev.atMs-startMs)
		item := TraceEvent{
			Seq:              ev.order,
			At:               msToRFC3339(ev.atMs),
			ElapsedMs:        elapsedMs,
			ElapsedMinutes:   traceMinutes(elapsedMs),
			DurationMs:       ev.durationMs,
			WaitMs:           ev.waitMs,
			Tool:             ev.name,
			Phase:            ev.phase,
			Status:           ev.status,
			Async:            ev.async,
			InputSummary:     ev.inputSummary,
			OutputChars:      ev.outputChars,
			OutputTokens:     traceApproxTokens(ev.outputChars),
			Truncated:        ev.truncated,
			SuspectedFailure: ev.suspected,
			FailureReason:    redactTraceSecrets(ev.failureReason),
			FailureSummary:   ev.failureSummary,
		}
		if ev.hasExit {
			exit := ev.exitCode
			item.ExitCode = &exit
		}
		if opts.IncludeOutputPreview {
			item.OutputPreview = boundedTraceText(ev.outputText, maxTextChars)
		}
		timeline = append(timeline, item)
	}
	topOutputs := make([]TraceTopOutput, 0, maxTraceTopN)
	outputIdx := make([]int, 0, len(events))
	for i := range events {
		if events[i].outputChars > 0 {
			outputIdx = append(outputIdx, i)
		}
	}
	sort.Slice(outputIdx, func(i, j int) bool {
		a, b := events[outputIdx[i]], events[outputIdx[j]]
		if a.outputChars != b.outputChars {
			return a.outputChars > b.outputChars
		}
		return a.order < b.order
	})
	for _, idx := range outputIdx {
		if len(topOutputs) >= maxTraceTopN {
			break
		}
		ev := &events[idx]
		elapsedMs := maxInt64(0, ev.atMs-startMs)
		item := TraceTopOutput{
			Seq:            ev.order,
			At:             msToRFC3339(ev.atMs),
			ElapsedMinutes: traceMinutes(elapsedMs),
			Tool:           ev.name,
			Phase:          ev.phase,
			InputSummary:   ev.inputSummary,
			OutputChars:    ev.outputChars,
			ApproxTokens:   traceApproxTokens(ev.outputChars),
			Truncated:      ev.truncated,
		}
		if opts.IncludeOutputPreview {
			item.OutputPreview = boundedTraceText(ev.outputText, maxTextChars)
		}
		topOutputs = append(topOutputs, item)
	}
	topSlow := make([]TraceSlowTool, 0, maxTraceTopN)
	slowIdx := make([]int, 0, len(events))
	for i := range events {
		if events[i].durationMs > 0 {
			slowIdx = append(slowIdx, i)
		}
	}
	sort.Slice(slowIdx, func(i, j int) bool {
		a, b := events[slowIdx[i]], events[slowIdx[j]]
		if a.durationMs != b.durationMs {
			return a.durationMs > b.durationMs
		}
		return a.order < b.order
	})
	for _, idx := range slowIdx {
		if len(topSlow) >= maxTraceTopN {
			break
		}
		ev := &events[idx]
		elapsedMs := maxInt64(0, ev.atMs-startMs)
		topSlow = append(topSlow, TraceSlowTool{
			Seq:            ev.order,
			At:             msToRFC3339(ev.atMs),
			ElapsedMinutes: traceMinutes(elapsedMs),
			Tool:           ev.name,
			Phase:          ev.phase,
			Status:         ev.status,
			DurationMs:     ev.durationMs,
			WaitMs:         ev.waitMs,
			InputSummary:   ev.inputSummary,
		})
	}
	flags := make([]TraceFlag, 0)
	addFlag := func(code, detail string) {
		flags = append(flags, TraceFlag{Code: code, Detail: boundedTraceText(detail, maxTraceFlagsDetail)})
	}
	if summary.TotalToolCalls > 0 && summary.EditWriteToolCalls == 0 {
		addFlag("zero-edit-write", fmt.Sprintf("0 direct edit/write tool calls; %d shell/python edit calls", summary.ShellPythonEditCalls))
	}
	if summary.OutputsOver20k > 0 {
		addFlag("huge-outputs", fmt.Sprintf("%d tool outputs over %d chars", summary.OutputsOver20k, hugeOutputChars))
	}
	if summary.CI.RawLogCalls > 0 {
		addFlag("raw-gh-logs", fmt.Sprintf("%d raw gh log calls; %d trimmed/MCP CI calls", summary.CI.RawLogCalls, summary.CI.TrimmedCICalls))
	}
	if summary.TotalToolCalls > 0 && summary.CI.ObservabilityToolCalls == 0 {
		addFlag("no-mcp-use", fmt.Sprintf("0 harbor-insights MCP or CLI observability calls across %d tool calls", summary.TotalToolCalls))
	}
	if summary.CI.RebaseCount > 0 || summary.CI.ForcePushCount > 0 || summary.CI.ConflictCount > 0 {
		addFlag("stale-base", fmt.Sprintf("rebase=%d conflicts=%d forcePushes=%d", summary.CI.RebaseCount, summary.CI.ConflictCount, summary.CI.ForcePushCount))
	}
	if summary.PR.CleanupBeforeMerge {
		addFlag("premature-cleanup", fmt.Sprintf("%d cleanup command(s) before merge observed", summary.PR.PrematureCleanupCount))
	}
	if summary.PR.SelfMerge {
		detail := fmt.Sprintf("%d gh pr merge command(s)", summary.PR.SelfMergeCount)
		if summary.PR.AdminMergeCount > 0 {
			detail += fmt.Sprintf("; %d admin/force", summary.PR.AdminMergeCount)
		}
		addFlag("self-merge", detail)
	}
	if summary.LongestWaitMs >= longWaitMs {
		addFlag("long-wait", fmt.Sprintf("longest async wait %s on %s (total wait %s)", formatTraceDuration(summary.LongestWaitMs), summary.LongestWaitTool, formatTraceDuration(summary.WaitWallMs)))
	}
	if summary.ShellCalls >= 100 || (summary.TotalToolCalls >= 20 && float64(summary.ShellCalls)/float64(summary.TotalToolCalls) >= 0.8) {
		addFlag("many-shell-calls", fmt.Sprintf("%d/%d tool calls are shell", summary.ShellCalls, summary.TotalToolCalls))
	}
	result := SubagentTraceResult{
		DBPath:            opts.DBPath,
		SessionTable:      sessionTable,
		MessageSource:     messageSource,
		PartsSource:       partsSource,
		Filter:            filter,
		Selection:         selection,
		Summary:           summary,
		Timeline:          timeline,
		TimelineTotal:     totalTools,
		TimelineTruncated: totalTools > maxEvents,
		TopOutputs:        topOutputs,
		TopSlowTools:      topSlow,
		Flags:             flags,
		Notes:             notes,
		GeneratedAt:       now.UTC().Format(time.RFC3339),
	}
	return result, nil
}

func isReadSearchToolName(name string) bool {
	switch strings.ToLower(strings.TrimSpace(name)) {
	case "read", "grep", "glob":
		return true
	default:
		return false
	}
}

func traceMilestone(ms, startMs int64) *TraceMilestone {
	if ms <= 0 {
		return nil
	}
	elapsed := maxInt64(0, ms-startMs)
	return &TraceMilestone{
		At:             msToRFC3339(ms),
		ElapsedMs:      elapsed,
		ElapsedMinutes: traceMinutes(elapsed),
	}
}

func formatTraceDuration(ms int64) string {
	if ms <= 0 {
		return "0s"
	}
	if ms < 1000 {
		return fmt.Sprintf("%dms", ms)
	}
	sec := float64(ms) / 1000
	if sec < 60 {
		return fmt.Sprintf("%.1fs", sec)
	}
	return fmt.Sprintf("%.1fm", sec/60)
}

func topTraceRepeats(counts map[string]int, display map[string]string) []TraceRepeat {
	items := make([]TraceRepeat, 0)
	for key, count := range counts {
		if count < 2 {
			continue
		}
		label := key
		if display != nil {
			if v := display[key]; v != "" {
				label = v
			}
		}
		items = append(items, TraceRepeat{Key: label, Count: count})
	}
	sort.Slice(items, func(i, j int) bool {
		if items[i].Count != items[j].Count {
			return items[i].Count > items[j].Count
		}
		return items[i].Key < items[j].Key
	})
	if len(items) > maxTraceRepeats {
		items = items[:maxTraceRepeats]
	}
	return items
}

func minInt(a, b int) int {
	if a < b {
		return a
	}
	return b
}
