package main

import (
	"context"
	"encoding/json"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func traceSQLString(s string) string {
	return "'" + strings.ReplaceAll(s, "'", "''") + "'"
}

func TestSubagentTraceFixture(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "trace.db")
	part := func(msg string, ordinal int, ts, end int64, name, data string) string {
		return "INSERT INTO session_part VALUES (" + traceSQLString(msg) + "," + traceSQLString("c1") + "," +
			itoa(ordinal) + ",'tool'," + traceSQLString(data) + "," + itoa64(ts) + "," + itoa64(end) + ");\n"
	}
	mkData := func(name string, state map[string]any, timeObj map[string]any) string {
		obj := map[string]any{"type": "tool", "name": name, "state": state}
		if timeObj != nil {
			obj["time"] = timeObj
		}
		b, _ := json.Marshal(obj)
		return string(b)
	}
	bigOut := strings.Repeat("x", 30000)
	sql := `
CREATE TABLE session_v2 (
  id text PRIMARY KEY, parent_id text, title text, directory text, path text,
  agent text, model text, cost real, tokens_input integer, tokens_output integer,
  tokens_reasoning integer, tokens_cache_read integer, tokens_cache_write integer,
  time_created integer, time_updated integer, time_archived integer
);
CREATE TABLE session_message (
  id text PRIMARY KEY, session_id text, type text, time_created integer, time_updated integer, data text
);
CREATE TABLE session_part (
  message_id text, session_id text, ordinal integer, type text,
  data text, time_created integer, time_updated integer
);
INSERT INTO session_v2 VALUES ('root','', 'Root','/repo','', 'build','{"id":"m/root"}', 0,0,0,0,0,0, 0,1000, NULL);
INSERT INTO session_v2 VALUES ('c1','root', 'Trace child','/repo','/wt', 'general','{"providerID":"openrouter","id":"m/child"}', 0.8, 100,50,25,300,0, 1,480000, NULL);
INSERT INTO session_v2 VALUES ('c2','root', 'Other child','/repo','/wt2', 'general','{"id":"m/other"}', 0.1, 1,1,0,0,0, 100,200, NULL);
INSERT INTO session_message VALUES ('m1','c1','user',10,10,'{"text":"SECRET_USER_PROSE"}');
INSERT INTO session_message VALUES ('m2','c1','assistant',20,30,'{"text":"SECRET_ASSISTANT_PROSE"}');
INSERT INTO session_message VALUES ('m3','c1','synthetic',470000,470001,` + traceSQLString(`{"metadata":{"source":"shell","shellID":"sh1","state":"completed","truncated":true,"exit":1,"outputLength":5000},"time":{"created":470000}}`) + `);
`
	// Part 1: read output contains failure words; must not be flagged.
	sql += part("m2", 1, 1000, 1500, "read", mkData("read", map[string]any{
		"status": "completed", "input": map[string]any{"path": "/repo/src/a.cs"},
		"content": []any{map[string]any{"type": "text", "text": "failed error exception error: expected"}},
	}, map[string]any{"created": 1000, "completed": 1500}))
	// Part 2: rg with exit 1 and no output; must not be flagged.
	sql += part("m2", 2, 5000, 5200, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && rg -n "error|failed" src | head`},
		"content":  []any{map[string]any{"type": "text", "text": "(no output)"}},
		"metadata": map[string]any{"status": "completed", "exit": 1},
	}, map[string]any{"created": 5000, "completed": 5200}))
	// Part 3: python edit with heredoc body and secret token; input summary must not leak body/secret.
	pyCmd := "cd /repo && python3 - <<'PY'\nfrom pathlib import Path\np = Path('src/a.cs')\ns = p.read_text()\ns = s.replace('x', 'y')\np.write_text(s)\nprint('token=supersecretvalue')\nPY"
	sql += part("m2", 3, 10000, 12000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": pyCmd},
		"content":  []any{map[string]any{"type": "text", "text": "ok token=supersecretvalue"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 10000, "completed": 12000}))
	// Part 4: local gate fails with strong output marker.
	sql += part("m2", 4, 20000, 25000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": "cd /repo && ./tools/bin/harbor-gates-linux-x64 all"},
		"content":  []any{map[string]any{"type": "text", "text": "some log\nTest run summary: Failed!\n##[error]Process completed with exit code 1."}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 20000, "completed": 25000}))
	// Part 5: huge output.
	sql += part("m2", 5, 30000, 31000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": "cd /repo && cat big.log"},
		"content":  []any{map[string]any{"type": "text", "text": bigOut}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 30000, "completed": 31000}))
	// Part 6: commit.
	sql += part("m2", 6, 40000, 40500, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git status --short && git add -A && git commit --no-verify -m "feat: x"`},
		"content":  []any{map[string]any{"type": "text", "text": "committed"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 40000, "completed": 40500}))
	// Part 7: cleanup before PR merge (premature).
	sql += part("m2", 7, 50000, 50500, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git worktree remove --force /tmp/wt && git branch -D feat`},
		"content":  []any{map[string]any{"type": "text", "text": "removed"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 50000, "completed": 50500}))
	// Part 8: PR create.
	sql += part("m2", 8, 60000, 61000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && gh pr create --base dev --head feat --title "feat"`},
		"content":  []any{map[string]any{"type": "text", "text": "https://github.com/o/r/pull/12"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 60000, "completed": 61000}))
	// Part 9: watch command returns running, synthetic completes red 6 minutes later.
	sql += part("m2", 9, 70000, 70500, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": "cd /repo && gh pr checks 12 --watch --interval 20"},
		"metadata": map[string]any{"status": "running", "shellID": "sh1"},
	}, map[string]any{"created": 70000, "completed": 70500}))
	// Part 10: rebase, force push, conflict, raw gh log, self merge.
	sql += part("m2", 10, 150000, 151000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git rebase origin/dev`},
		"content":  []any{map[string]any{"type": "text", "text": "conflict"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 150000, "completed": 151000}))
	sql += part("m2", 11, 152000, 153000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git rebase --continue`},
		"content":  []any{map[string]any{"type": "text", "text": "ok"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 152000, "completed": 153000}))
	sql += part("m2", 12, 160000, 161000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git push --force-with-lease`},
		"content":  []any{map[string]any{"type": "text", "text": "forced"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 160000, "completed": 161000}))
	sql += part("m2", 13, 170000, 175000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && gh run view 999 --log-failed`},
		"content":  []any{map[string]any{"type": "text", "text": "ui-artifacts: verdict missing (1/13 failed)\n##[error]Process completed with exit code 1."}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 170000, "completed": 175000}))
	sql += part("m2", 14, 180000, 185000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && gh pr merge 12 --merge && gh pr view 12 --json state`},
		"content":  []any{map[string]any{"type": "text", "text": `{"state":"MERGED","mergeCommit":{"oid":"abc"}}`}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 180000, "completed": 185000}))
	// Final cleanup after merge (not premature).
	sql += part("m2", 15, 190000, 191000, "shell", mkData("shell", map[string]any{
		"status": "completed", "input": map[string]any{"command": `cd /repo && git worktree remove --force /tmp/wt && git branch -D feat`},
		"content":  []any{map[string]any{"type": "text", "text": "removed"}},
		"metadata": map[string]any{"status": "completed", "exit": 0},
	}, map[string]any{"created": 190000, "completed": 191000}))
	writeSQLiteFixture(t, db, sql)

	res, err := subagentTrace(context.Background(), db, TraceOptions{
		SessionID: "c1", DBPath: db, MaxEvents: 100, MaxTextChars: 60,
	})
	if err != nil {
		t.Fatalf("subagentTrace: %v", err)
	}
	if res.Summary.SessionID != "c1" || res.Summary.ParentID != "root" || res.Summary.Title != "Trace child" {
		t.Fatalf("metadata mismatch: %+v", res.Summary)
	}
	if res.Summary.TotalToolCalls != 15 || len(res.Timeline) != 15 || res.TimelineTruncated {
		t.Fatalf("tool count/timeline mismatch: total=%d shown=%d trunc=%v", res.Summary.TotalToolCalls, len(res.Timeline), res.TimelineTruncated)
	}
	// Order and durations.
	for i := 1; i < len(res.Timeline); i++ {
		if res.Timeline[i].ElapsedMs < res.Timeline[i-1].ElapsedMs || res.Timeline[i].Seq <= res.Timeline[i-1].Seq {
			t.Fatalf("timeline not chronological at %d: %+v vs %+v", i, res.Timeline[i-1], res.Timeline[i])
		}
	}
	if res.Timeline[0].DurationMs != 500 {
		t.Fatalf("read duration = %d, want 500", res.Timeline[0].DurationMs)
	}
	// False-positive guard: read and rg search outputs with fail/error words not suspected.
	if res.Timeline[0].SuspectedFailure || res.Timeline[1].SuspectedFailure {
		t.Fatalf("search/read output false positive: %+v %+v", res.Timeline[0], res.Timeline[1])
	}
	// Python edit counted, summary hides script body and secret.
	if res.Summary.ShellPythonEditCalls != 1 || res.Summary.EditWriteToolCalls != 0 {
		t.Fatalf("edit counts: %+v", res.Summary)
	}
	if res.Timeline[2].InputSummary == "" || strings.Contains(res.Timeline[2].InputSummary, "write_text") || strings.Contains(res.Timeline[2].InputSummary, "supersecretvalue") {
		t.Fatalf("python edit summary leaked body/secret: %q", res.Timeline[2].InputSummary)
	}
	if !strings.Contains(res.Timeline[2].InputSummary, "lines omitted") {
		t.Fatalf("python edit summary should mark omitted body: %q", res.Timeline[2].InputSummary)
	}
	// Gate failure marker detected conservatively as suspected with reason.
	if !res.Timeline[3].SuspectedFailure || res.Timeline[3].FailureReason != "output marker" || res.Timeline[3].FailureSummary == "" {
		t.Fatalf("gate failure not detected: %+v", res.Timeline[3])
	}
	// Huge output bucket and top output.
	if res.Summary.OutputsOver20k < 1 || res.TopOutputs[0].OutputChars != 30000 {
		t.Fatalf("top output mismatch: over=%d top=%+v", res.Summary.OutputsOver20k, res.TopOutputs[0])
	}
	// Wait gap from synthetic shell completion.
	watch := res.Timeline[8]
	if watch.WaitMs != 400000 || !watch.Async || watch.Status != "completed" || watch.ExitCode == nil || *watch.ExitCode != 1 {
		t.Fatalf("watch event mismatch: %+v", watch)
	}
	if res.Summary.WaitWallMs != 400000 || res.Summary.WaitCalls != 1 || res.Summary.LongestWaitMs != 400000 {
		t.Fatalf("wait summary mismatch: %+v", res.Summary)
	}
	if res.Summary.CI.RedCycles != 1 || res.Summary.CI.RawLogCalls != 1 || res.Summary.CI.RebaseCount != 1 || res.Summary.CI.ConflictCount != 1 || res.Summary.CI.ForcePushCount != 1 {
		t.Fatalf("ci metrics mismatch: %+v", res.Summary.CI)
	}
	if !res.Summary.PR.SelfMerge || res.Summary.PR.CleanupCount != 2 || res.Summary.PR.PrematureCleanupCount != 1 || !res.Summary.PR.CleanupBeforeMerge {
		t.Fatalf("pr/cleanup metrics mismatch: %+v", res.Summary.PR)
	}
	if res.Summary.Milestones.FirstEdit == nil || res.Summary.Milestones.FirstCommit == nil || res.Summary.Milestones.FirstPR == nil || res.Summary.Milestones.FirstMerge == nil {
		t.Fatalf("milestones missing: %+v", res.Summary.Milestones)
	}
	if res.Summary.WallMinutes != 8 || res.Summary.CacheReadRatio != 0.75 {
		t.Fatalf("wall/cache ratio mismatch: wall=%v cache=%v", res.Summary.WallMinutes, res.Summary.CacheReadRatio)
	}
	if res.Summary.Messages != 2 || res.Summary.CommitCount != 1 {
		t.Fatalf("messages/commit mismatch: messages=%d commits=%d", res.Summary.Messages, res.Summary.CommitCount)
	}
	flagSet := map[string]bool{}
	for _, f := range res.Flags {
		flagSet[f.Code] = true
	}
	for _, want := range []string{"zero-edit-write", "huge-outputs", "raw-gh-logs", "no-mcp-use", "stale-base", "premature-cleanup", "self-merge", "long-wait"} {
		if !flagSet[want] {
			t.Fatalf("missing flag %s in %+v", want, res.Flags)
		}
	}
	// Redaction: no message prose, no python heredoc body, no secret token anywhere.
	data, err := json.Marshal(res)
	if err != nil {
		t.Fatal(err)
	}
	for _, forbidden := range []string{"SECRET_USER_PROSE", "SECRET_ASSISTANT_PROSE", "supersecretvalue", "p.write_text", "from pathlib import Path"} {
		if strings.Contains(string(data), forbidden) {
			t.Fatalf("forbidden content %q leaked: %s", forbidden, data)
		}
	}
	if strings.Contains(string(data), "outputPreview") {
		t.Fatalf("output preview should be absent by default")
	}

	// Truncation and preview opt-in.
	trunc, err := subagentTrace(context.Background(), db, TraceOptions{
		SessionID: "c1", DBPath: db, MaxEvents: 3, MaxTextChars: 30, IncludeOutputPreview: true,
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(trunc.Timeline) != 3 || !trunc.TimelineTruncated || trunc.TimelineTotal != 15 {
		t.Fatalf("timeline truncation mismatch: shown=%d trunc=%v total=%d", len(trunc.Timeline), trunc.TimelineTruncated, trunc.TimelineTotal)
	}
	if trunc.Timeline[0].OutputPreview == "" || len([]rune(strings.TrimSuffix(trunc.Timeline[0].OutputPreview, "…"))) > 30 {
		t.Fatalf("preview bound mismatch: %q", trunc.Timeline[0].OutputPreview)
	}
	for _, ev := range trunc.Timeline {
		if len([]rune(strings.TrimSuffix(ev.InputSummary, "…"))) > 30 {
			t.Fatalf("input summary exceeds maxTextChars: %q", ev.InputSummary)
		}
	}

	// Default selection picks newest matching child.
	sel, err := subagentTrace(context.Background(), db, TraceOptions{
		ParentID: "root", DBPath: db, Limit: 1, MaxEvents: 2,
	})
	if err != nil {
		t.Fatal(err)
	}
	if sel.Selection.Mode != "recent_child" || sel.Selection.Matched != 2 || len(sel.Selection.Candidates) != 1 || sel.Summary.SessionID != "c1" {
		t.Fatalf("selection mismatch: %+v summary=%s", sel.Selection, sel.Summary.SessionID)
	}
}

func TestSubagentTraceLegacySchemaAndErrors(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	missing := filepath.Join(dir, "missing.db")
	if _, err := subagentTrace(context.Background(), missing, TraceOptions{SessionID: "c1", DBPath: missing}); err == nil || !strings.Contains(err.Error(), "HARBOR_OPENCODE_DB") {
		t.Fatalf("expected helpful missing DB error, got %v", err)
	}
	noSession := filepath.Join(dir, "nosession.db")
	writeSQLiteFixture(t, noSession, `CREATE TABLE session_part (message_id text, session_id text, ordinal integer, type text, data text, time_created integer, time_updated integer);`)
	if _, err := subagentTrace(context.Background(), noSession, TraceOptions{SessionID: "c1", DBPath: noSession}); err == nil || !strings.Contains(err.Error(), "no session_v2 or session table") {
		t.Fatalf("expected missing session table error, got %v", err)
	}
	legacy := filepath.Join(dir, "legacy.db")
	writeSQLiteFixture(t, legacy, `
CREATE TABLE session (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE message (id text PRIMARY KEY, session_id text, time_created integer, time_updated integer, data text);
CREATE TABLE part (id text PRIMARY KEY, message_id text, session_id text, time_created integer, time_updated integer, data text);
INSERT INTO session VALUES ('root', NULL, 'Root', 0, 10000);
INSERT INTO session VALUES ('c1', 'root', 'Legacy child', 1000, 9000);
INSERT INTO message VALUES ('m1','c1',1000,1000,'{"role":"user"}'),('m2','c1',2000,2000,'{"role":"assistant"}');
INSERT INTO part VALUES ('p1','m2','c1',3000,4000,'{"type":"tool","tool":"shell","state":{"status":"completed","input":{"command":"echo token=legacysecret"},"metadata":{"exit":0}}}');
`)
	res, err := subagentTrace(context.Background(), legacy, TraceOptions{SessionID: "c1", DBPath: legacy})
	if err != nil {
		t.Fatalf("legacy trace: %v", err)
	}
	if res.SessionTable != "session" || res.MessageSource != "message" || res.PartsSource != "part" {
		t.Fatalf("legacy sources: %q %q %q", res.SessionTable, res.MessageSource, res.PartsSource)
	}
	if res.Summary.TotalToolCalls != 1 || res.Timeline[0].DurationMs != 1000 {
		t.Fatalf("legacy timeline: %+v", res.Timeline)
	}
	if strings.Contains(res.Timeline[0].InputSummary, "legacysecret") || !strings.Contains(res.Timeline[0].InputSummary, "***") {
		t.Fatalf("legacy input not redacted: %q", res.Timeline[0].InputSummary)
	}
	if _, err := subagentTrace(context.Background(), legacy, TraceOptions{SessionID: "nope", DBPath: legacy}); err == nil || !strings.Contains(err.Error(), "not found") {
		t.Fatalf("expected not found error, got %v", err)
	}
	// Missing part/message tables fall back gracefully with notes, zero tools.
	minimal := filepath.Join(dir, "minimal.db")
	writeSQLiteFixture(t, minimal, `
CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
INSERT INTO session_v2 VALUES ('c1','','Minimal',0,1000);
`)
	res, err = subagentTrace(context.Background(), minimal, TraceOptions{SessionID: "c1", DBPath: minimal})
	if err != nil {
		t.Fatalf("minimal trace: %v", err)
	}
	if res.Summary.TotalToolCalls != 0 || len(res.Notes) == 0 {
		t.Fatalf("minimal trace expected zero tools + notes: %+v", res.Notes)
	}
}

func TestSubagentTraceObservabilityDetection(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	mkPart := func(name string, input map[string]any) string {
		data, _ := json.Marshal(map[string]any{
			"type": "tool",
			"name": name,
			"state": map[string]any{
				"status": "completed",
				"input":  input,
				"metadata": map[string]any{
					"status": "completed",
					"exit":   0,
				},
			},
		})
		return string(data)
	}
	cases := []struct {
		name      string
		toolName  string
		input     map[string]any
		wantMCP   int
		wantCLI   int
		wantNoMCP bool
	}{
		{
			name:     "go agent-map affected",
			toolName: "shell",
			input:    map[string]any{"command": "cd /repo && go -C tools/agent-map run . affected --graph ~/.cache/harbor-insights/project-graph.json --file src/Harbor.Application/Foo.cs"},
			wantCLI:  1,
		},
		{
			name:     "harbor-insights cli prs",
			toolName: "shell",
			input:    map[string]any{"command": "cd /repo && harbor-insights prs --branch w16/example --limit 5"},
			wantCLI:  1,
		},
		{
			name:     "mcp project_affected",
			toolName: "project_affected",
			input:    map[string]any{"files": []any{"src/Harbor.Application/Foo.cs"}},
			wantMCP:  1,
		},
		{
			name:      "neither",
			toolName:  "shell",
			input:     map[string]any{"command": "cd /repo && echo hi"},
			wantNoMCP: true,
		},
	}
	for i, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			dir := t.TempDir()
			db := filepath.Join(dir, "observability.db")
			partData := mkPart(tc.toolName, tc.input)
			sql := `
CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE session_part (message_id text, session_id text, ordinal integer, type text, data text, time_created integer, time_updated integer);
INSERT INTO session_v2 VALUES ('root','','Root',0,5000);
INSERT INTO session_v2 VALUES ('c1','root','Observability','1',5000);
INSERT INTO session_part VALUES ('m','c1',1,'tool',` + traceSQLString(partData) + `,1000,` + itoa(2000+i) + `000);
`
			writeSQLiteFixture(t, db, sql)
			res, err := subagentTrace(context.Background(), db, TraceOptions{SessionID: "c1", DBPath: db})
			if err != nil {
				t.Fatalf("subagentTrace: %v", err)
			}
			ci := res.Summary.CI
			if ci.MCPToolCalls != tc.wantMCP || ci.CLIObservabilityCalls != tc.wantCLI || ci.ObservabilityToolCalls != tc.wantMCP+tc.wantCLI {
				t.Fatalf("observability counts mismatch: got mcp=%d cli=%d total=%d want mcp=%d cli=%d total=%d",
					ci.MCPToolCalls, ci.CLIObservabilityCalls, ci.ObservabilityToolCalls, tc.wantMCP, tc.wantCLI, tc.wantMCP+tc.wantCLI)
			}
			hasNoMCP := false
			for _, f := range res.Flags {
				if f.Code == "no-mcp-use" {
					hasNoMCP = true
				}
			}
			if hasNoMCP != tc.wantNoMCP {
				t.Fatalf("no-mcp-use flag = %v, want %v; flags=%+v", hasNoMCP, tc.wantNoMCP, res.Flags)
			}
			encoded, err := json.Marshal(res)
			if err != nil {
				t.Fatal(err)
			}
			for _, field := range []string{`"mcpToolCalls"`, `"cliObservabilityCalls"`, `"observabilityToolCalls"`} {
				if !strings.Contains(string(encoded), field) {
					t.Fatalf("trace JSON missing %s", field)
				}
			}
		})
	}
}

func TestSubagentTraceFailureGuards(t *testing.T) {
	// Synthetic part data via direct helper logic.
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "guard.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE session_message (id text PRIMARY KEY, session_id text, type text, time_created integer, time_updated integer, data text);
CREATE TABLE session_part (message_id text, session_id text, ordinal integer, type text, data text, time_created integer, time_updated integer);
INSERT INTO session_v2 VALUES ('c1','root','Guard',0,100000);
INSERT INTO session_part VALUES ('m','c1',1,'tool','{"type":"tool","name":"grep","state":{"status":"completed","input":{"pattern":"failed"},"content":[{"type":"text","text":"source: failed error exception"}]}}',1000,1100);
INSERT INTO session_part VALUES ('m','c1',2,'tool','{"type":"tool","name":"shell","state":{"status":"completed","input":{"command":"cd /repo && rg -n ''failed|error'' src | head"},"content":[{"type":"text","text":"(no output)"}],"metadata":{"status":"completed","exit":1}}}',2000,2100);
INSERT INTO session_part VALUES ('m','c1',3,'tool','{"type":"tool","name":"shell","state":{"status":"completed","input":{"command":"cd /repo && sed -n ''1,10p'' src/a.cs"},"content":[{"type":"text","text":"// failed error"}],"metadata":{"status":"completed","exit":1}}}',3000,3100);
INSERT INTO session_part VALUES ('m','c1',4,'tool','{"type":"tool","name":"shell","state":{"status":"completed","input":{"command":"cd /repo && gh run view 123 --log-failed"},"content":[{"type":"text","text":"##[error]Process completed with exit code 1."}],"metadata":{"status":"completed","exit":0}}}',4000,4100);
`)
	res, err := subagentTrace(context.Background(), db, TraceOptions{SessionID: "c1", DBPath: db})
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 3; i++ {
		if res.Timeline[i].SuspectedFailure {
			t.Fatalf("false positive on event %d: %+v", i, res.Timeline[i])
		}
	}
	if !res.Timeline[3].SuspectedFailure || res.Timeline[3].FailureReason != "output marker" {
		t.Fatalf("expected CI marker failure: %+v", res.Timeline[3])
	}
	if res.Summary.CI.RedCycles != 1 || len(res.Summary.CI.FailedRunIDs) != 1 || res.Summary.CI.FailedRunIDs[0] != 123 {
		t.Fatalf("CI metrics mismatch: %+v", res.Summary.CI)
	}
}

func TestTraceCLIErrors(t *testing.T) {
	var out, errOut strings.Builder
	code := run([]string{"trace", "--since", "bogus"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "cannot parse since") {
		t.Fatalf("invalid since should exit 2: code=%d err=%s", code, errOut.String())
	}
	out.Reset()
	errOut.Reset()
	code = run([]string{"trace", "extra"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "unexpected arguments") {
		t.Fatalf("unexpected args should exit 2: code=%d err=%s", code, errOut.String())
	}
}

func itoa(n int) string {
	return strconv.Itoa(n)
}
func itoa64(n int64) string {
	return strconv.FormatInt(n, 10)
}
