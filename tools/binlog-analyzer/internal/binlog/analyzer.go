package binlog

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

// Report is the complete structured result emitted by the analyzer.
type Report struct {
	File          string             `json:"file"`
	Build         BuildInfo          `json:"build"`
	Stats         Stats              `json:"stats"`
	CoreCompile   []CoreCompileEntry `json:"core_compile"`
	TargetSkipped TargetSkippedInfo  `json:"target_skipped"`
	Incremental   IncrementalInfo    `json:"incremental"`
	Refint        RefintInfo         `json:"refint"`
	Timing        TimingInfo         `json:"timing"`
	Parser        Diagnostics        `json:"parser"`
}

type BuildInfo struct {
	Started    bool    `json:"started"`
	Finished   bool    `json:"finished"`
	Succeeded  bool    `json:"succeeded"`
	DurationMs float64 `json:"duration_ms"`
	StartTicks int64   `json:"start_ticks,omitempty"`
	EndTicks   int64   `json:"end_ticks,omitempty"`
}

type Stats struct {
	ProjectsStarted  int           `json:"projects_started"`
	ProjectsFinished int           `json:"projects_finished"`
	UniqueProjects   int           `json:"unique_projects"`
	TargetsStarted   int           `json:"targets_started"`
	TargetsFinished  int           `json:"targets_finished"`
	TasksStarted     int           `json:"tasks_started"`
	TasksFinished    int           `json:"tasks_finished"`
	Messages         int           `json:"messages"`
	Warnings         int           `json:"warnings"`
	Errors           int           `json:"errors"`
	Evaluations      int           `json:"evaluations"`
	ProjectStats     []ProjectStat `json:"project_stats"`
	TargetStats      []TargetStat  `json:"target_stats"`
	TaskStats        []TaskStat    `json:"task_stats"`
}

type ProjectStat struct {
	Project   string  `json:"project"`
	Name      string  `json:"name"`
	Count     int     `json:"count"`
	TotalMs   float64 `json:"total_ms"`
	MaxMs     float64 `json:"max_ms"`
	AvgMs     float64 `json:"avg_ms"`
	Succeeded int     `json:"succeeded"`
	Failed    int     `json:"failed"`
}

type TargetStat struct {
	Target  string  `json:"target"`
	Count   int     `json:"count"`
	Skipped int     `json:"skipped"`
	TotalMs float64 `json:"total_ms"`
	MaxMs   float64 `json:"max_ms"`
	AvgMs   float64 `json:"avg_ms"`
}

type TaskStat struct {
	Task    string  `json:"task"`
	Count   int     `json:"count"`
	TotalMs float64 `json:"total_ms"`
	MaxMs   float64 `json:"max_ms"`
	AvgMs   float64 `json:"avg_ms"`
}

type CoreCompileEntry struct {
	Project                  string   `json:"project"`
	Name                     string   `json:"name"`
	TargetFramework          string   `json:"target_framework,omitempty"`
	Configuration            string   `json:"configuration,omitempty"`
	ProduceReferenceAssembly string   `json:"produce_reference_assembly,omitempty"`
	DurationMs               float64  `json:"duration_ms"`
	StartOffsetMs            float64  `json:"start_offset_ms"`
	Succeeded                bool     `json:"succeeded"`
	BuildReason              string   `json:"build_reason,omitempty"`
	ReferenceOut             string   `json:"reference_out,omitempty"`
	Output                   string   `json:"output,omitempty"`
	AnalyzerCount            int      `json:"analyzer_count"`
	Analyzers                []string `json:"analyzers,omitempty"`
	Reasons                  []string `json:"reasons,omitempty"`
}

type TargetSkippedInfo struct {
	Total             int                  `json:"total"`
	ByReason          map[string]int       `json:"by_reason"`
	ByTarget          map[string]int       `json:"by_target"`
	ByTargetAndReason map[string]int       `json:"by_target_and_reason"`
	KeyTargets        []SkippedTargetEntry `json:"key_targets"`
}

type SkippedTargetEntry struct {
	Project            string `json:"project"`
	Target             string `json:"target"`
	SkipReason         string `json:"skip_reason"`
	BuildReason        string `json:"build_reason,omitempty"`
	ParentTarget       string `json:"parent_target,omitempty"`
	Condition          string `json:"condition,omitempty"`
	EvaluatedCondition string `json:"evaluated_condition,omitempty"`
	Message            string `json:"message,omitempty"`
}

type IncrementalInfo struct {
	BuildingTargets  []BuildingTarget  `json:"building_targets"`
	NewerInputs      []NewerInput      `json:"newer_inputs"`
	MissingOutputs   []MissingOutput   `json:"missing_outputs"`
	SkippingMessages []SkippingMessage `json:"skipping_messages,omitempty"`
}

type BuildingTarget struct {
	Project string   `json:"project"`
	Target  string   `json:"target"`
	Mode    string   `json:"mode"`
	Reasons []string `json:"reasons,omitempty"`
}

type NewerInput struct {
	Project string `json:"project"`
	Target  string `json:"target"`
	Input   string `json:"input"`
	Output  string `json:"output"`
	Refint  bool   `json:"refint"`
}

type MissingOutput struct {
	Project string `json:"project"`
	Target  string `json:"target"`
	Output  string `json:"output"`
	Refint  bool   `json:"refint"`
}

type SkippingMessage struct {
	Project string `json:"project"`
	Target  string `json:"target"`
	Reason  string `json:"reason"`
}

type RefintInfo struct {
	ProduceReferenceAssemblyCounts map[string]int  `json:"produce_reference_assembly_counts"`
	CoreCompileWithRefOut          int             `json:"core_compile_with_refout"`
	RefOutPaths                    []string        `json:"refout_paths"`
	ProjectsWithRefintNewerInput   []string        `json:"projects_with_refint_newer_input"`
	NewerInputsRefint              []NewerInput    `json:"newer_inputs_refint"`
	MissingOutputsRefint           []MissingOutput `json:"missing_outputs_refint"`
}

type TimingInfo struct {
	CscTotalMs                      float64        `json:"csc_total_ms"`
	CscCount                        int            `json:"csc_count"`
	ResolveAssemblyReferenceTotalMs float64        `json:"resolve_assembly_reference_total_ms"`
	ResolveAssemblyReferenceCount   int            `json:"resolve_assembly_reference_count"`
	Csc                             []CscTiming    `json:"csc"`
	ResolveAssemblyReference        []TaskTiming   `json:"resolve_assembly_reference"`
	TaskStats                       []TaskStat     `json:"task_stats"`
	AnalyzerStats                   []AnalyzerStat `json:"analyzer_stats"`
}

type CscTiming struct {
	Project       string   `json:"project"`
	Name          string   `json:"name"`
	DurationMs    float64  `json:"duration_ms"`
	Succeeded     bool     `json:"succeeded"`
	AnalyzerCount int      `json:"analyzer_count"`
	Analyzers     []string `json:"analyzers,omitempty"`
	Output        string   `json:"output,omitempty"`
	ReferenceOut  string   `json:"reference_out,omitempty"`
}

type TaskTiming struct {
	Project    string  `json:"project"`
	Name       string  `json:"name"`
	DurationMs float64 `json:"duration_ms"`
	Succeeded  bool    `json:"succeeded"`
}

type AnalyzerStat struct {
	Path     string  `json:"path"`
	Projects int     `json:"projects"`
	CscMs    float64 `json:"csc_ms"`
}

type ctxKey struct {
	Node           int
	ProjectContext int
}

type targetKey struct {
	Node           int
	ProjectContext int
	Target         int
}

type taskKey struct {
	Node           int
	ProjectContext int
	Target         int
	Task           int
}

type projectState struct {
	ProjectFile string
	Props       map[string]string
}

type projectStart struct {
	ProjectFile string
	Ticks       int64
	HasTicks    bool
}

type targetStart struct {
	ProjectFile  string
	TargetName   string
	ParentTarget string
	BuildReason  int
	Ticks        int64
	HasTicks     bool
}

type taskStart struct {
	ProjectFile string
	TaskName    string
	Ticks       int64
	HasTicks    bool
}

type commandLineInfo struct {
	Project           string
	CommandLine       string
	TaskName          string
	Output            string
	ReferenceOut      string
	GeneratedFilesOut string
	Analyzers         []string
	RefOnly           bool
}

type coreCompileRaw struct {
	ProjectFile  string
	DurationMs   float64
	StartTicks   int64
	HasStart     bool
	Succeeded    bool
	TargetKey    targetKey
	BuildReason  int
	HasTimestamp bool
}

var wantedProjectProperties = map[string]bool{
	"ProduceReferenceAssembly":         true,
	"TargetFramework":                  true,
	"Configuration":                    true,
	"AssemblyName":                     true,
	"IntermediateOutputPath":           true,
	"OutputPath":                       true,
	"EmitCompilerGeneratedFiles":       true,
	"CompilerGeneratedFilesOutputPath": true,
	"RunAnalyzers":                     true,
	"Deterministic":                    true,
	"DebugType":                        true,
	"Optimize":                         true,
	"HarborReferenceTrimmer":           true,
	"Version":                          true,
	"AssemblyVersion":                  true,
	"ContinuousIntegrationBuild":       true,
}

var skipReasonNames = []string{
	"None",
	"PreviouslyBuiltSuccessfully",
	"PreviouslyBuiltUnsuccessfully",
	"OutputsUpToDate",
	"ConditionWasFalse",
}

var buildReasonNames = []string{
	"None",
	"BeforeTargets",
	"DependsOn",
	"AfterTargets",
	"InitialTargets",
	"DefaultTargets",
	"EntryTargets",
}

func skipReasonName(v int) string {
	if v >= 0 && v < len(skipReasonNames) {
		return skipReasonNames[v]
	}
	return fmt.Sprintf("Unknown(%d)", v)
}

func buildReasonName(v int) string {
	if v >= 0 && v < len(buildReasonNames) {
		return buildReasonNames[v]
	}
	return fmt.Sprintf("Unknown(%d)", v)
}

var (
	reBuildingTarget = regexp.MustCompile(`^Building target "(.+)" (completely|partially)\.?$`)
	reNewerInput     = regexp.MustCompile(`^Input file "(.+)" is newer than output file "(.+)"\.?$`)
	reMissingOutput  = regexp.MustCompile(`^Output file "(.+)" does not exist\.?$`)
	reSkippingTarget = regexp.MustCompile(`^Skipping target "(.+)" because (.+)$`)
)

var compileRelatedTargets = map[string]bool{
	"CoreCompile":                          true,
	"Compile":                              true,
	"CoreGenerateAssemblyInfo":             true,
	"GenerateAssemblyInfo":                 true,
	"ResolveAssemblyReference":             true,
	"ResolveAssemblyReferences":            true,
	"ResolveReferences":                    true,
	"ResolveProjectReferences":             true,
	"GenerateBuildDependencyFile":          true,
	"GenerateMSBuildEditorConfigFileCore":  true,
	"FindReferenceAssembliesForReferences": true,
	"CopyFilesToOutputDirectory":           true,
	"IncrementalClean":                     true,
}

type mutableAgg struct {
	count int
	total float64
	max   float64
}

func (a *mutableAgg) add(ms float64) {
	a.count++
	a.total += ms
	if ms > a.max {
		a.max = ms
	}
}

func (a *mutableAgg) avg() float64 {
	if a.count == 0 {
		return 0
	}
	return a.total / float64(a.count)
}

type mutableProjectAgg struct {
	count     int
	total     float64
	max       float64
	succeeded int
	failed    int
}

type analyzer struct {
	report Report

	projectInfo    map[ctxKey]*projectState
	projectStarts  map[ctxKey]*projectStart
	evalProps      map[string]map[string]string
	targetStarts   map[targetKey]*targetStart
	taskStarts     map[taskKey]*taskStart
	skippedTargets map[targetKey]bool

	projectAgg    map[string]*mutableProjectAgg
	targetAgg     map[string]*mutableAgg
	targetSkipAgg map[string]int
	taskAgg       map[string]*mutableAgg

	coreCompileRaw []coreCompileRaw
	cscTasks       []TaskTiming
	rarTasks       []TaskTiming
	commandLines   map[string][]commandLineInfo

	skippedEntries     []SkippedTargetEntry
	skipByReason       map[string]int
	skipByTarget       map[string]int
	skipByTargetReason map[string]int

	building       []BuildingTarget
	buildingByKey  map[targetKey]int
	newerInputs    []NewerInput
	missingOutputs []MissingOutput
	skippingMsgs   []SkippingMessage

	counters struct {
		projectsStarted  int
		projectsFinished int
		targetsStarted   int
		targetsFinished  int
		tasksStarted     int
		tasksFinished    int
		messages         int
		evaluations      int
		targetSkipped    int
	}

	buildStarted   bool
	buildFinished  bool
	buildSucceeded bool
	startTicks     int64
	endTicks       int64
}

// AnalyzeFile opens and analyzes a gzip MSBuild .binlog file.
func AnalyzeFile(path string) (*Report, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	return Analyze(f, path)
}

// Analyze decodes a gzip MSBuild .binlog stream and builds the report.
func Analyze(r io.Reader, name string) (*Report, error) {
	reader, err := NewReader(r)
	if err != nil {
		return nil, err
	}
	a := newAnalyzer(name)
	for {
		rec, err := reader.Next()
		if err == io.EOF {
			break
		}
		if err != nil {
			return nil, err
		}
		if rec.Kind == 0 {
			break
		}
		pr := &payloadReader{data: rec.Data}
		a.recordCount(rec.Kind)
		if err := a.consume(reader, rec.Kind, pr); err != nil {
			kindName := recordKindName(rec.Kind)
			reader.addParseError(kindName, err)
			continue
		}
	}
	a.finalize(reader.Diagnostics())
	return &a.report, nil
}

func newAnalyzer(name string) *analyzer {
	a := &analyzer{
		report: Report{
			File: name,
			Parser: Diagnostics{
				RecordCounts: map[string]int64{},
				ParseErrors:  map[string]int{},
			},
		},
		projectInfo:        map[ctxKey]*projectState{},
		projectStarts:      map[ctxKey]*projectStart{},
		evalProps:          map[string]map[string]string{},
		targetStarts:       map[targetKey]*targetStart{},
		taskStarts:         map[taskKey]*taskStart{},
		skippedTargets:     map[targetKey]bool{},
		projectAgg:         map[string]*mutableProjectAgg{},
		targetAgg:          map[string]*mutableAgg{},
		targetSkipAgg:      map[string]int{},
		taskAgg:            map[string]*mutableAgg{},
		commandLines:       map[string][]commandLineInfo{},
		skipByReason:       map[string]int{},
		skipByTarget:       map[string]int{},
		skipByTargetReason: map[string]int{},
		buildingByKey:      map[targetKey]int{},
	}
	return a
}

func (a *analyzer) recordCount(kind int) {
	name := recordKindName(kind)
	a.report.Parser.RecordCounts[name]++
	switch kind {
	case KindMessage, KindCriticalBuildMessage:
		a.counters.messages++
	case KindWarning:
		a.report.Stats.Warnings++
	case KindError:
		a.report.Stats.Errors++
	case KindProjectEvaluationFinished:
		a.counters.evaluations++
	}
}

func (a *analyzer) consume(r *Reader, kind int, p *payloadReader) error {
	switch kind {
	case KindBuildStarted:
		f := p.fields(r, false)
		_ = p.int7() // environment dictionary index
		if p.err != nil {
			return p.err
		}
		a.buildStarted = true
		if f.HasTimestamp {
			a.startTicks = f.TimestampTicks
		}
	case KindBuildFinished:
		f := p.fields(r, false)
		succeeded := p.bool()
		if p.err != nil {
			return p.err
		}
		a.buildFinished = true
		a.buildSucceeded = succeeded
		if f.HasTimestamp {
			a.endTicks = f.TimestampTicks
		}
	case KindProjectEvaluationFinished:
		f := p.fields(r, false)
		projectFile := p.sref(r)
		_ = p.int7() // global properties dictionary index
		propsIndex := p.int7()
		if p.err != nil {
			return p.err
		}
		props, err := r.dictLookup(propsIndex, wantedProjectProperties)
		if err != nil {
			return err
		}
		if projectFile != "" && len(props) > 0 {
			a.evalProps[projectFile] = props
		}
		if state := a.projectInfo[ctxKey{f.Context.NodeID, f.Context.ProjectContextID}]; state != nil && projectFile != "" && state.ProjectFile == "" {
			state.ProjectFile = projectFile
		}
	case KindProjectStarted:
		f := p.fields(r, false)
		hasParent := p.bool()
		if hasParent {
			p.skipContext()
		}
		projectFile := p.sref(r)
		_ = p.int7()  // project id
		_ = p.sref(r) // target names
		_ = p.sref(r) // tools version
		_ = p.int7()  // global properties dictionary index
		propsIndex := p.int7()
		if p.err != nil {
			return p.err
		}
		props, err := r.dictLookup(propsIndex, wantedProjectProperties)
		if err != nil {
			return err
		}
		key := ctxKey{f.Context.NodeID, f.Context.ProjectContextID}
		a.projectInfo[key] = &projectState{ProjectFile: projectFile, Props: props}
		a.projectStarts[key] = &projectStart{ProjectFile: projectFile, Ticks: f.TimestampTicks, HasTicks: f.HasTimestamp}
		a.counters.projectsStarted++
	case KindProjectFinished:
		f := p.fields(r, false)
		projectFile := p.sref(r)
		succeeded := p.bool()
		if p.err != nil {
			return p.err
		}
		key := ctxKey{f.Context.NodeID, f.Context.ProjectContextID}
		start := a.projectStarts[key]
		if start != nil && start.ProjectFile != "" {
			projectFile = start.ProjectFile
		}
		if projectFile == "" {
			if state := a.projectInfo[key]; state != nil {
				projectFile = state.ProjectFile
			}
		}
		a.counters.projectsFinished++
		if projectFile != "" {
			agg := a.projectAgg[projectFile]
			if agg == nil {
				agg = &mutableProjectAgg{}
				a.projectAgg[projectFile] = agg
			}
			agg.count++
			if succeeded {
				agg.succeeded++
			} else {
				agg.failed++
			}
			if start != nil && start.HasTicks && f.HasTimestamp {
				ms := ticksToMs(f.TimestampTicks - start.Ticks)
				if ms < 0 {
					ms = 0
				}
				agg.total += ms
				if ms > agg.max {
					agg.max = ms
				}
			}
		}
		delete(a.projectStarts, key)
	case KindTargetStarted:
		f := p.fields(r, false)
		targetName := p.sref(r)
		projectFile := p.sref(r)
		_ = p.sref(r) // target file
		parentTarget := p.sref(r)
		buildReason := p.int7()
		if p.err != nil {
			return p.err
		}
		key := targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}
		if projectFile == "" {
			if state := a.projectInfo[ctxKey{key.Node, key.ProjectContext}]; state != nil {
				projectFile = state.ProjectFile
			}
		}
		a.targetStarts[key] = &targetStart{
			ProjectFile: projectFile, TargetName: targetName, ParentTarget: parentTarget,
			BuildReason: buildReason, Ticks: f.TimestampTicks, HasTicks: f.HasTimestamp,
		}
		a.counters.targetsStarted++
	case KindTargetFinished:
		f := p.fields(r, false)
		succeeded := p.bool()
		projectFile := p.sref(r)
		_ = p.sref(r) // target file
		targetName := p.sref(r)
		if p.err != nil {
			return p.err
		}
		key := targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}
		start := a.targetStarts[key]
		if projectFile == "" && start != nil {
			projectFile = start.ProjectFile
		}
		if targetName == "" && start != nil {
			targetName = start.TargetName
		}
		if projectFile == "" {
			if state := a.projectInfo[ctxKey{key.Node, key.ProjectContext}]; state != nil {
				projectFile = state.ProjectFile
			}
		}
		var durationMs float64
		if start != nil && start.HasTicks && f.HasTimestamp {
			durationMs = ticksToMs(f.TimestampTicks - start.Ticks)
			if durationMs < 0 {
				durationMs = 0
			}
		}
		a.counters.targetsFinished++
		if !a.skippedTargets[key] {
			if targetName != "" {
				agg := a.targetAgg[targetName]
				if agg == nil {
					agg = &mutableAgg{}
					a.targetAgg[targetName] = agg
				}
				agg.add(durationMs)
			}
			if targetName == "CoreCompile" {
				raw := coreCompileRaw{
					ProjectFile: projectFile, DurationMs: durationMs, Succeeded: succeeded,
					TargetKey: key, HasTimestamp: f.HasTimestamp,
				}
				if start != nil {
					raw.StartTicks = start.Ticks
					raw.HasStart = start.HasTicks
					raw.BuildReason = start.BuildReason
				}
				a.coreCompileRaw = append(a.coreCompileRaw, raw)
			}
		}
		if start != nil {
			delete(a.targetStarts, key)
		}
	case KindTaskStarted:
		f := p.fields(r, false)
		taskName := p.sref(r)
		projectFile := p.sref(r)
		_ = p.sref(r) // task file
		_ = p.sref(r) // task assembly location
		if p.err != nil {
			return p.err
		}
		key := taskKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID, f.Context.TaskID}
		if projectFile == "" {
			if state := a.projectInfo[ctxKey{key.Node, key.ProjectContext}]; state != nil {
				projectFile = state.ProjectFile
			}
		}
		a.taskStarts[key] = &taskStart{ProjectFile: projectFile, TaskName: taskName, Ticks: f.TimestampTicks, HasTicks: f.HasTimestamp}
		a.counters.tasksStarted++
	case KindTaskFinished:
		f := p.fields(r, false)
		succeeded := p.bool()
		taskName := p.sref(r)
		projectFile := p.sref(r)
		_ = p.sref(r) // task file
		if p.err != nil {
			return p.err
		}
		key := taskKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID, f.Context.TaskID}
		start := a.taskStarts[key]
		if taskName == "" && start != nil {
			taskName = start.TaskName
		}
		if projectFile == "" && start != nil {
			projectFile = start.ProjectFile
		}
		if projectFile == "" {
			if state := a.projectInfo[ctxKey{key.Node, key.ProjectContext}]; state != nil {
				projectFile = state.ProjectFile
			}
		}
		var durationMs float64
		if start != nil && start.HasTicks && f.HasTimestamp {
			durationMs = ticksToMs(f.TimestampTicks - start.Ticks)
			if durationMs < 0 {
				durationMs = 0
			}
		}
		a.counters.tasksFinished++
		if taskName != "" {
			agg := a.taskAgg[taskName]
			if agg == nil {
				agg = &mutableAgg{}
				a.taskAgg[taskName] = agg
			}
			agg.add(durationMs)
		}
		switch taskName {
		case "Csc":
			a.cscTasks = append(a.cscTasks, TaskTiming{Project: projectFile, Name: taskName, DurationMs: durationMs, Succeeded: succeeded})
		case "ResolveAssemblyReference":
			a.rarTasks = append(a.rarTasks, TaskTiming{Project: projectFile, Name: taskName, DurationMs: durationMs, Succeeded: succeeded})
		}
		if start != nil {
			delete(a.taskStarts, key)
		}
	case KindTaskCommandLine:
		f := p.fields(r, true)
		commandLine := p.sref(r)
		taskName := p.sref(r)
		if p.err != nil {
			return p.err
		}
		info := parseCommandLine(commandLine, taskName)
		project := f.ProjectFile
		if project == "" {
			key := ctxKey{f.Context.NodeID, f.Context.ProjectContextID}
			if state := a.projectInfo[key]; state != nil {
				project = state.ProjectFile
			}
			if project == "" {
				tkey := targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}
				if start := a.targetStarts[tkey]; start != nil {
					project = start.ProjectFile
				}
			}
		}
		info.Project = project
		if project != "" {
			a.commandLines[project] = append(a.commandLines[project], info)
		}
	case KindMessage, KindCriticalBuildMessage:
		f := p.fields(r, true)
		if p.err != nil {
			return p.err
		}
		msg := formatMessage(f.Message, f.Arguments)
		a.consumeMessage(f, msg)
	case KindTargetSkipped:
		f := p.fields(r, false)
		_ = p.sref(r) // target file
		targetName := p.sref(r)
		parentTarget := p.sref(r)
		condition := p.sref(r)
		evaluatedCondition := p.sref(r)
		_ = p.bool() // originally succeeded
		buildReason := p.int7()
		skipReason := p.int7()
		if p.err != nil {
			return p.err
		}
		projectFile := f.ProjectFile
		key := ctxKey{f.Context.NodeID, f.Context.ProjectContextID}
		if state := a.projectInfo[key]; state != nil {
			projectFile = state.ProjectFile
		}
		if projectFile == "" {
			tkey := targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}
			if start := a.targetStarts[tkey]; start != nil {
				projectFile = start.ProjectFile
			}
		}
		reason := skipReasonName(skipReason)
		if f.Context.TargetID >= 0 {
			a.skippedTargets[targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}] = true
		}
		a.counters.targetSkipped++
		a.skipByReason[reason]++
		a.skipByTarget[targetName]++
		a.skipByTargetReason[targetName+"|"+reason]++
		a.targetSkipAgg[targetName]++
		if compileRelatedTargets[targetName] || skipReason == 3 || targetName == "CoreCompile" {
			msg := formatMessage(f.Message, f.Arguments)
			a.skippedEntries = append(a.skippedEntries, SkippedTargetEntry{
				Project: projectFile, Target: targetName, SkipReason: reason,
				BuildReason: buildReasonName(buildReason), ParentTarget: parentTarget,
				Condition: condition, EvaluatedCondition: evaluatedCondition, Message: msg,
			})
		}
	default:
		_ = p
	}
	return p.err
}

func (a *analyzer) consumeMessage(f Fields, msg string) {
	key := ctxKey{f.Context.NodeID, f.Context.ProjectContextID}
	tkey := targetKey{f.Context.NodeID, f.Context.ProjectContextID, f.Context.TargetID}
	project := f.ProjectFile
	if state := a.projectInfo[key]; state != nil {
		project = state.ProjectFile
	}
	targetName := ""
	if start := a.targetStarts[tkey]; start != nil {
		targetName = start.TargetName
		if project == "" {
			project = start.ProjectFile
		}
	}
	if m := reBuildingTarget.FindStringSubmatch(msg); m != nil {
		entry := BuildingTarget{Project: project, Target: m[1], Mode: m[2]}
		a.building = append(a.building, entry)
		a.buildingByKey[tkey] = len(a.building) - 1
		return
	}
	if m := reNewerInput.FindStringSubmatch(msg); m != nil {
		input, output := m[1], m[2]
		entry := NewerInput{Project: project, Target: targetName, Input: input, Output: output, Refint: isRefintPath(input) || isRefintPath(output)}
		a.newerInputs = append(a.newerInputs, entry)
		a.attachReason(tkey, msg)
		return
	}
	if m := reMissingOutput.FindStringSubmatch(msg); m != nil {
		output := m[1]
		entry := MissingOutput{Project: project, Target: targetName, Output: output, Refint: isRefintPath(output)}
		a.missingOutputs = append(a.missingOutputs, entry)
		a.attachReason(tkey, msg)
		return
	}
	if m := reSkippingTarget.FindStringSubmatch(msg); m != nil {
		a.skippingMsgs = append(a.skippingMsgs, SkippingMessage{Project: project, Target: m[1], Reason: m[2]})
	}
}

func (a *analyzer) attachReason(key targetKey, reason string) {
	if idx, ok := a.buildingByKey[key]; ok {
		a.building[idx].Reasons = append(a.building[idx].Reasons, reason)
	}
}

func (a *analyzer) finalize(diag Diagnostics) {
	report := &a.report
	report.Parser = diag
	report.Build = BuildInfo{
		Started: a.buildStarted, Finished: a.buildFinished, Succeeded: a.buildSucceeded,
		StartTicks: a.startTicks, EndTicks: a.endTicks,
	}
	if a.buildStarted && a.buildFinished && a.startTicks != 0 && a.endTicks != 0 {
		report.Build.DurationMs = ticksToMs(a.endTicks - a.startTicks)
	}

	buildStart := a.startTicks
	core := make([]CoreCompileEntry, 0, len(a.coreCompileRaw))
	for _, raw := range a.coreCompileRaw {
		state := a.projectInfo[ctxKey{raw.TargetKey.Node, raw.TargetKey.ProjectContext}]
		props := map[string]string{}
		if state != nil && len(state.Props) > 0 {
			props = state.Props
		}
		if eval := a.evalProps[raw.ProjectFile]; len(eval) > 0 {
			if props == nil {
				props = map[string]string{}
			}
			// Evaluation properties are the complete set; fill gaps from
			// ProjectStarted properties if both are present.
			for k, v := range eval {
				props[k] = v
			}
		}
		cmd := a.commandForProject(raw.ProjectFile)
		analyzers := []string(nil)
		refOut := ""
		output := ""
		if cmd != nil {
			analyzers = append(analyzers, cmd.Analyzers...)
			refOut = cmd.ReferenceOut
			output = cmd.Output
		}
		entry := CoreCompileEntry{
			Project:                  raw.ProjectFile,
			Name:                     projectName(raw.ProjectFile),
			TargetFramework:          props["TargetFramework"],
			Configuration:            props["Configuration"],
			ProduceReferenceAssembly: props["ProduceReferenceAssembly"],
			DurationMs:               raw.DurationMs,
			Succeeded:                raw.Succeeded,
			BuildReason:              buildReasonName(raw.BuildReason),
			ReferenceOut:             refOut,
			Output:                   output,
			AnalyzerCount:            len(analyzers),
			Analyzers:                analyzers,
		}
		if raw.HasStart && buildStart != 0 {
			entry.StartOffsetMs = ticksToMs(raw.StartTicks - buildStart)
		}
		if idx, ok := a.buildingByKey[raw.TargetKey]; ok && len(a.building[idx].Reasons) > 0 {
			entry.Reasons = append(entry.Reasons, a.building[idx].Reasons...)
		}
		core = append(core, entry)
	}
	sort.SliceStable(core, func(i, j int) bool {
		if core[i].DurationMs != core[j].DurationMs {
			return core[i].DurationMs > core[j].DurationMs
		}
		return core[i].Project < core[j].Project
	})
	report.CoreCompile = core

	report.TargetSkipped = TargetSkippedInfo{
		Total:             a.counters.targetSkipped,
		ByReason:          nonNilMap(a.skipByReason),
		ByTarget:          nonNilMap(a.skipByTarget),
		ByTargetAndReason: nonNilMap(a.skipByTargetReason),
		KeyTargets:        nonNilSkipped(a.skippedEntries),
	}
	report.Incremental = IncrementalInfo{
		BuildingTargets:  nonNilBuilding(a.building),
		NewerInputs:      nonNilNewer(a.newerInputs),
		MissingOutputs:   nonNilMissing(a.missingOutputs),
		SkippingMessages: nonNilSkipping(a.skippingMsgs),
	}

	// Refint clues.
	produceCounts := map[string]int{}
	refOutPathsSet := map[string]bool{}
	for _, cc := range core {
		val := cc.ProduceReferenceAssembly
		if val == "" {
			val = "unset"
		}
		produceCounts[val]++
		if cc.ReferenceOut != "" {
			refOutPathsSet[cc.ReferenceOut] = true
		}
	}
	refOutPaths := make([]string, 0, len(refOutPathsSet))
	for path := range refOutPathsSet {
		refOutPaths = append(refOutPaths, path)
	}
	sort.Strings(refOutPaths)
	refintNewer := make([]NewerInput, 0)
	refintProjectsSet := map[string]bool{}
	for _, n := range a.newerInputs {
		if n.Refint {
			refintNewer = append(refintNewer, n)
			if n.Project != "" {
				refintProjectsSet[n.Project] = true
			}
		}
	}
	refintProjects := make([]string, 0, len(refintProjectsSet))
	for p := range refintProjectsSet {
		refintProjects = append(refintProjects, p)
	}
	sort.Strings(refintProjects)
	refintMissing := make([]MissingOutput, 0)
	for _, m := range a.missingOutputs {
		if m.Refint {
			refintMissing = append(refintMissing, m)
		}
	}
	if refintNewer == nil {
		refintNewer = []NewerInput{}
	}
	if refintProjects == nil {
		refintProjects = []string{}
	}
	if refintMissing == nil {
		refintMissing = []MissingOutput{}
	}
	if refOutPaths == nil {
		refOutPaths = []string{}
	}
	withRefOut := 0
	for _, cc := range core {
		if cc.ReferenceOut != "" {
			withRefOut++
		}
	}
	report.Refint = RefintInfo{
		ProduceReferenceAssemblyCounts: produceCounts,
		CoreCompileWithRefOut:          withRefOut,
		RefOutPaths:                    refOutPaths,
		ProjectsWithRefintNewerInput:   refintProjects,
		NewerInputsRefint:              refintNewer,
		MissingOutputsRefint:           refintMissing,
	}

	// Timing and analyzer stats.
	cscTotal := 0.0
	cscEntries := make([]CscTiming, 0, len(a.cscTasks))
	analyzerProjects := map[string]map[string]bool{}
	analyzerCscMs := map[string]float64{}
	for _, t := range a.cscTasks {
		cscTotal += t.DurationMs
		cmd := a.commandForProject(t.Project)
		entry := CscTiming{
			Project: t.Project, Name: projectName(t.Project), DurationMs: t.DurationMs,
			Succeeded: t.Succeeded,
		}
		if cmd != nil {
			entry.AnalyzerCount = len(cmd.Analyzers)
			entry.Analyzers = append([]string(nil), cmd.Analyzers...)
			entry.Output = cmd.Output
			entry.ReferenceOut = cmd.ReferenceOut
			for _, an := range cmd.Analyzers {
				if analyzerProjects[an] == nil {
					analyzerProjects[an] = map[string]bool{}
				}
				analyzerProjects[an][t.Project] = true
				analyzerCscMs[an] += t.DurationMs
			}
		}
		cscEntries = append(cscEntries, entry)
	}
	sort.SliceStable(cscEntries, func(i, j int) bool {
		if cscEntries[i].DurationMs != cscEntries[j].DurationMs {
			return cscEntries[i].DurationMs > cscEntries[j].DurationMs
		}
		return cscEntries[i].Project < cscEntries[j].Project
	})
	rarTotal := 0.0
	for _, t := range a.rarTasks {
		rarTotal += t.DurationMs
	}
	rarEntries := append([]TaskTiming(nil), a.rarTasks...)
	sort.SliceStable(rarEntries, func(i, j int) bool {
		if rarEntries[i].DurationMs != rarEntries[j].DurationMs {
			return rarEntries[i].DurationMs > rarEntries[j].DurationMs
		}
		return rarEntries[i].Project < rarEntries[j].Project
	})
	analyzerStats := make([]AnalyzerStat, 0, len(analyzerProjects))
	for path, projects := range analyzerProjects {
		analyzerStats = append(analyzerStats, AnalyzerStat{
			Path: path, Projects: len(projects), CscMs: analyzerCscMs[path],
		})
	}
	sort.SliceStable(analyzerStats, func(i, j int) bool {
		if analyzerStats[i].Projects != analyzerStats[j].Projects {
			return analyzerStats[i].Projects > analyzerStats[j].Projects
		}
		if analyzerStats[i].CscMs != analyzerStats[j].CscMs {
			return analyzerStats[i].CscMs > analyzerStats[j].CscMs
		}
		return analyzerStats[i].Path < analyzerStats[j].Path
	})
	report.Timing = TimingInfo{
		CscTotalMs:                      cscTotal,
		CscCount:                        len(a.cscTasks),
		ResolveAssemblyReferenceTotalMs: rarTotal,
		ResolveAssemblyReferenceCount:   len(a.rarTasks),
		Csc:                             nonNilCsc(cscEntries),
		ResolveAssemblyReference:        nonNilTaskTiming(rarEntries),
		TaskStats:                       nonNilTaskStats(buildTaskStats(a.taskAgg)),
		AnalyzerStats:                   nonNilAnalyzerStats(analyzerStats),
	}

	// Stats.
	warnings := report.Stats.Warnings
	errors := report.Stats.Errors
	report.Stats = Stats{
		ProjectsStarted:  a.counters.projectsStarted,
		ProjectsFinished: a.counters.projectsFinished,
		UniqueProjects:   len(a.projectAgg),
		TargetsStarted:   a.counters.targetsStarted,
		TargetsFinished:  a.counters.targetsFinished,
		TasksStarted:     a.counters.tasksStarted,
		TasksFinished:    a.counters.tasksFinished,
		Messages:         a.counters.messages,
		Warnings:         warnings,
		Errors:           errors,
		Evaluations:      a.counters.evaluations,
		ProjectStats:     buildProjectStats(a.projectAgg),
		TargetStats:      buildTargetStats(a.targetAgg, a.targetSkipAgg),
		TaskStats:        buildTaskStats(a.taskAgg),
	}
	// Record parser diagnostics after all error accounting.
	report.Parser = diag
	// BuildInfo duration if timestamps absent fallback.
	if report.Build.DurationMs == 0 && a.buildStarted && a.buildFinished {
		report.Build.DurationMs = 0
	}
}

func nonNilMap(m map[string]int) map[string]int {
	if m == nil {
		return map[string]int{}
	}
	return m
}

func nonNilSkipped(s []SkippedTargetEntry) []SkippedTargetEntry {
	if s == nil {
		return []SkippedTargetEntry{}
	}
	return s
}

func nonNilBuilding(s []BuildingTarget) []BuildingTarget {
	if s == nil {
		return []BuildingTarget{}
	}
	return s
}

func nonNilNewer(s []NewerInput) []NewerInput {
	if s == nil {
		return []NewerInput{}
	}
	return s
}

func nonNilMissing(s []MissingOutput) []MissingOutput {
	if s == nil {
		return []MissingOutput{}
	}
	return s
}

func nonNilSkipping(s []SkippingMessage) []SkippingMessage {
	if s == nil {
		return []SkippingMessage{}
	}
	return s
}

func nonNilCsc(s []CscTiming) []CscTiming {
	if s == nil {
		return []CscTiming{}
	}
	return s
}

func nonNilTaskTiming(s []TaskTiming) []TaskTiming {
	if s == nil {
		return []TaskTiming{}
	}
	return s
}

func nonNilTaskStats(s []TaskStat) []TaskStat {
	if s == nil {
		return []TaskStat{}
	}
	return s
}

func nonNilAnalyzerStats(s []AnalyzerStat) []AnalyzerStat {
	if s == nil {
		return []AnalyzerStat{}
	}
	return s
}

func (a *analyzer) commandForProject(project string) *commandLineInfo {
	items := a.commandLines[project]
	if len(items) == 0 {
		return nil
	}
	for i := range items {
		if items[i].Output != "" || items[i].ReferenceOut != "" || len(items[i].Analyzers) > 0 {
			return &items[i]
		}
	}
	return &items[0]
}

func buildProjectStats(m map[string]*mutableProjectAgg) []ProjectStat {
	out := make([]ProjectStat, 0, len(m))
	for project, agg := range m {
		avg := 0.0
		if agg.count > 0 {
			avg = agg.total / float64(agg.count)
		}
		out = append(out, ProjectStat{
			Project: project, Name: projectName(project), Count: agg.count,
			TotalMs: agg.total, MaxMs: agg.max, AvgMs: avg,
			Succeeded: agg.succeeded, Failed: agg.failed,
		})
	}
	sort.SliceStable(out, func(i, j int) bool {
		if out[i].TotalMs != out[j].TotalMs {
			return out[i].TotalMs > out[j].TotalMs
		}
		return out[i].Project < out[j].Project
	})
	return out
}

func buildTargetStats(m map[string]*mutableAgg, skipped map[string]int) []TargetStat {
	out := make([]TargetStat, 0, len(m)+len(skipped))
	seen := map[string]bool{}
	for name, agg := range m {
		seen[name] = true
		out = append(out, TargetStat{
			Target: name, Count: agg.count, Skipped: skipped[name],
			TotalMs: agg.total, MaxMs: agg.max, AvgMs: agg.avg(),
		})
	}
	for name, n := range skipped {
		if seen[name] {
			continue
		}
		out = append(out, TargetStat{Target: name, Skipped: n})
	}
	sort.SliceStable(out, func(i, j int) bool {
		if out[i].TotalMs != out[j].TotalMs {
			return out[i].TotalMs > out[j].TotalMs
		}
		if out[i].Target != out[j].Target {
			return out[i].Target < out[j].Target
		}
		return false
	})
	return out
}

func buildTaskStats(m map[string]*mutableAgg) []TaskStat {
	out := make([]TaskStat, 0, len(m))
	for name, agg := range m {
		out = append(out, TaskStat{
			Task: name, Count: agg.count, TotalMs: agg.total,
			MaxMs: agg.max, AvgMs: agg.avg(),
		})
	}
	sort.SliceStable(out, func(i, j int) bool {
		if out[i].TotalMs != out[j].TotalMs {
			return out[i].TotalMs > out[j].TotalMs
		}
		return out[i].Task < out[j].Task
	})
	return out
}

func ticksToMs(delta int64) float64 {
	return float64(delta) / 10000.0
}

func projectName(path string) string {
	base := filepath.Base(path)
	return strings.TrimSuffix(base, filepath.Ext(base))
}

func isRefintPath(s string) bool {
	lower := strings.ToLower(s)
	return strings.Contains(lower, "refint") || strings.Contains(lower, "referenceassembly")
}

func formatMessage(msg string, args []string) string {
	if msg == "" {
		return ""
	}
	out := msg
	for i, arg := range args {
		out = strings.ReplaceAll(out, "{"+fmt.Sprint(i)+"}", arg)
	}
	return out
}

func commandLineFirstToken(cmd string) string {
	trimmed := strings.TrimSpace(cmd)
	if trimmed == "" {
		return ""
	}
	if strings.HasPrefix(trimmed, `"`) {
		if end := strings.Index(trimmed[1:], `"`); end >= 0 {
			return trimmed[1 : end+1]
		}
		return trimmed
	}
	if idx := strings.IndexAny(trimmed, " \t"); idx >= 0 {
		return trimmed[:idx]
	}
	return trimmed
}

func splitCommandLine(cmd string) []string {
	var args []string
	var cur strings.Builder
	inQuote := false
	flush := func() {
		if cur.Len() > 0 {
			args = append(args, cur.String())
			cur.Reset()
		}
	}
	for i := 0; i < len(cmd); i++ {
		c := cmd[i]
		switch {
		case c == '"':
			inQuote = !inQuote
		case (c == ' ' || c == '\t' || c == '\n' || c == '\r') && !inQuote:
			flush()
		default:
			cur.WriteByte(c)
		}
	}
	flush()
	return args
}

func parseCommandLine(commandLine, taskName string) commandLineInfo {
	info := commandLineInfo{CommandLine: commandLine, TaskName: taskName}
	for _, arg := range splitCommandLine(commandLine) {
		lower := strings.ToLower(arg)
		valueAfter := func(prefix string) (string, bool) {
			if strings.HasPrefix(lower, prefix) {
				return arg[len(prefix):], true
			}
			return "", false
		}
		if v, ok := valueAfter("/out:"); ok {
			info.Output = trimQuotes(v)
		} else if v, ok := valueAfter("-out:"); ok {
			info.Output = trimQuotes(v)
		} else if v, ok := valueAfter("/refout:"); ok {
			info.ReferenceOut = trimQuotes(v)
		} else if v, ok := valueAfter("-refout:"); ok {
			info.ReferenceOut = trimQuotes(v)
		} else if v, ok := valueAfter("/generatedfilesout:"); ok {
			info.GeneratedFilesOut = trimQuotes(v)
		} else if v, ok := valueAfter("-generatedfilesout:"); ok {
			info.GeneratedFilesOut = trimQuotes(v)
		} else if v, ok := valueAfter("/analyzer:"); ok {
			for _, a := range splitAnalyzerValue(v) {
				info.Analyzers = append(info.Analyzers, a)
			}
		} else if v, ok := valueAfter("-analyzer:"); ok {
			for _, a := range splitAnalyzerValue(v) {
				info.Analyzers = append(info.Analyzers, a)
			}
		} else if lower == "/refonly" || lower == "-refonly" {
			info.RefOnly = true
		}
	}
	return info
}

func splitAnalyzerValue(v string) []string {
	v = trimQuotes(v)
	if v == "" {
		return nil
	}
	return []string{v}
}

func trimQuotes(s string) string {
	return strings.Trim(s, `"`)
}
