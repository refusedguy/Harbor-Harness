package main

import (
	"context"
	"encoding/json"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
	"unicode/utf8"
)

func TestComputeSubagentActivityFiltersAndFields(t *testing.T) {
	now := time.Date(2026, 12, 26, 12, 0, 0, 0, time.UTC)
	nowMs := now.UnixMilli()
	rows := []SessionRow{
		{
			ID: "root", ParentID: "", Title: "Root", TimeCreated: nowMs - 20*60*1000,
			TimeUpdated: nowMs - 30*1000, Messages: 9,
		},
		{
			ID: "c1", ParentID: "root", Title: "Child active", Directory: "/repo",
			Path: "/repo-wt/c1", Agent: "general", Model: "provider/model",
			Cost: 0.5, TokensInput: 10, TokensOutput: 5,
			TimeCreated: nowMs - 10*60*1000, TimeUpdated: nowMs - 60*1000,
		},
		{
			ID: "c2", ParentID: "root", Title: "Child old", Agent: "general",
			Cost: 1.25, TimeCreated: nowMs - 3*60*60*1000, TimeUpdated: nowMs - 2*60*60*1000,
		},
		{
			ID: "c3", ParentID: "root", Title: "Child archived", Archived: true,
			TimeCreated: nowMs - 5*60*1000, TimeUpdated: nowMs - 10*1000,
		},
		{
			ID: "c4", ParentID: "other-parent", Title: "Other active",
			TimeCreated: nowMs - 5*60*1000, TimeUpdated: nowMs - 20*1000,
		},
		{
			ID: "c5", ParentID: "c1", Title: "Grandchild active",
			TimeCreated: nowMs - 4*60*1000, TimeUpdated: nowMs - 15*1000,
		},
	}
	messages := map[string]subagentMessageInfo{
		"c1": {Messages: 4, LastAssistantMs: nowMs - 2*60*1000},
		"c2": {Messages: 2, LastAssistantMs: nowMs - 90*60*1000},
	}
	tools := map[string]subagentToolInfo{
		"c1": {
			Name:    "shell",
			Summary: "git status --short token=supersecretvalue",
			Status:  "completed",
			AtMs:    nowMs - 90*1000,
		},
		"c4": {Name: "read", Summary: "/repo/file.go", Status: "completed", AtMs: nowMs - 25*1000},
	}
	opts := SubagentOptions{Limit: 10, DBPath: "test.db"}
	res := computeSubagentActivity(rows, messages, tools, opts, now)
	if res.Count != 5 || res.Matched != 5 || len(res.Subagents) != 5 {
		t.Fatalf("expected 5 child sessions, got count=%d matched=%d len=%d", res.Count, res.Matched, len(res.Subagents))
	}
	if res.Subagents[0].SessionID != "c3" {
		t.Fatalf("expected newest c3 first, got %+v", res.Subagents[0])
	}
	var c1 SubagentActivity
	for _, s := range res.Subagents {
		if s.SessionID == "c1" {
			c1 = s
		}
		if s.SessionID == "root" {
			t.Fatalf("root session must be excluded")
		}
	}
	if c1.ParentID != "root" || c1.Title != "Child active" || c1.Directory != "/repo" || c1.Worktree != "/repo-wt/c1" {
		t.Fatalf("unexpected c1 metadata: %+v", c1)
	}
	if c1.Agent != "general" || c1.Model != "provider/model" || c1.Messages != 4 {
		t.Fatalf("unexpected c1 agent/model/messages: %+v", c1)
	}
	if c1.Tokens.Total != 15 || c1.CostUSD != 0.5 {
		t.Fatalf("unexpected c1 tokens/cost: %+v", c1)
	}
	if !c1.Active || c1.Archived {
		t.Fatalf("c1 should be active: %+v", c1)
	}
	if c1.LastAssistantAt != msToRFC3339(nowMs-2*60*1000) {
		t.Fatalf("lastAssistantAt mismatch: %q", c1.LastAssistantAt)
	}
	if c1.LastToolName != "shell" || c1.LastToolStatus != "completed" || c1.LastToolAt != msToRFC3339(nowMs-90*1000) {
		t.Fatalf("last tool metadata mismatch: %+v", c1)
	}
	if strings.Contains(c1.LastToolSummary, "supersecretvalue") || !strings.Contains(c1.LastToolSummary, "***") {
		t.Fatalf("tool summary not redacted: %q", c1.LastToolSummary)
	}
	if c1.DurationMs != 9*60*1000 {
		t.Fatalf("duration mismatch: %d", c1.DurationMs)
	}
	if res.Totals.Subagents != 5 || res.Totals.Messages != 6 {
		t.Fatalf("unexpected totals: %+v", res.Totals)
	}

	active := computeSubagentActivity(rows, messages, tools, SubagentOptions{Limit: 10, ActiveOnly: true}, now)
	if active.Count != 3 {
		t.Fatalf("activeOnly expected c1,c4,c5, got %d: %+v", active.Count, active.Subagents)
	}
	for _, s := range active.Subagents {
		if !s.Active || s.Archived {
			t.Fatalf("activeOnly returned inactive/archived: %+v", s)
		}
	}
	parent := computeSubagentActivity(rows, messages, tools, SubagentOptions{Limit: 10, ParentID: "root"}, now)
	if parent.Count != 3 {
		t.Fatalf("parentId=root expected direct children c1,c2,c3, got %d", parent.Count)
	}
	for _, s := range parent.Subagents {
		if s.ParentID != "root" {
			t.Fatalf("parentId filter leaked %+v", s)
		}
	}
	one := computeSubagentActivity(rows, messages, tools, SubagentOptions{Limit: 10, SessionID: "c2"}, now)
	if one.Count != 1 || one.Subagents[0].SessionID != "c2" || one.Subagents[0].Active {
		t.Fatalf("sessionId filter failed: %+v", one)
	}
	since := computeSubagentActivity(rows, messages, tools, SubagentOptions{Limit: 10, SinceMs: nowMs - 30*60*1000}, now)
	if since.Count != 4 {
		t.Fatalf("since filter expected 4 recent rows, got %d", since.Count)
	}
	limited := computeSubagentActivity(rows, messages, tools, SubagentOptions{Limit: 1}, now)
	if limited.Count != 1 || limited.Matched != 5 || !limited.Truncated {
		t.Fatalf("limit/truncated mismatch: count=%d matched=%d truncated=%v", limited.Count, limited.Matched, limited.Truncated)
	}
	data, err := json.Marshal(res)
	if err != nil {
		t.Fatal(err)
	}
	for _, forbidden := range []string{"supersecretvalue", "PROSE_SHOULD_NOT_LEAK"} {
		if strings.Contains(string(data), forbidden) {
			t.Fatalf("forbidden text leaked in subagent result: %s", data)
		}
	}
	for _, key := range []string{"sessionId", "parentId", "lastToolName", "lastAssistantAt", "tokens", "costUsd", "messages"} {
		if !strings.Contains(string(data), `"`+key+`"`) {
			t.Fatalf("missing expected key %q in %s", key, data)
		}
	}
}

func TestSanitizeToolSummaryAndInputs(t *testing.T) {
	long := strings.Repeat("x", 400)
	raw := "\x1b[31mecho\x1b[0m  token=supersecretvalue\ncurl 'https://example/x?access_token=secret2&ok=1' --token topsecret " + long
	got := sanitizeToolSummary(raw)
	for _, leak := range []string{"supersecretvalue", "secret2", "topsecret", "\x1b", "\n"} {
		if strings.Contains(got, leak) {
			t.Fatalf("summary leaked %q: %q", leak, got)
		}
	}
	if !utf8.ValidString(got) {
		t.Fatalf("summary is not valid UTF-8: %q", got)
	}
	if utf8.RuneCountInString(strings.TrimSuffix(got, "…")) > maxToolSummaryRunes {
		t.Fatalf("summary exceeds cap: %d runes", utf8.RuneCountInString(got))
	}
	if !strings.Contains(got, "***") {
		t.Fatalf("expected redaction marker: %q", got)
	}

	cases := []struct {
		name  string
		input map[string]any
		want  string
	}{
		{"shell", map[string]any{"command": "git status --short"}, "git status --short"},
		{"read", map[string]any{"path": "/repo/a.go"}, "/repo/a.go"},
		{"grep", map[string]any{"pattern": "foo", "path": "/repo"}, "foo in /repo"},
		{"webfetch", map[string]any{"url": "https://example/x?token=abc"}, "***"},
		{"subagent", map[string]any{"agent": "general", "sessionID": "ses_1", "prompt": "SECRET PROMPT"}, "agent=general session=ses_1"},
		{"execute", map[string]any{"code": "print('SECRET PROSE')"}, ""},
		{"unknown", map[string]any{"prompt": "prose", "content": "body"}, ""},
	}
	for _, c := range cases {
		got := summarizeToolInput(c.name, c.input)
		if c.name == "webfetch" {
			if strings.Contains(got, "abc") || !strings.Contains(got, "***") {
				t.Fatalf("webfetch summary not redacted: %q", got)
			}
			continue
		}
		if got != c.want {
			t.Fatalf("summarizeToolInput(%s) = %q want %q", c.name, got, c.want)
		}
	}
}

func TestSubagentActivitySQLiteIntegration(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "opencode.db")
	shellPart := `{"type":"tool","id":"p1","name":"shell","executed":true,"state":{"status":"completed","input":{"command":"git status --short token=supersecretvalue"},"content":[{"type":"text","text":"TOOL_OUTPUT_PROSE_SHOULD_NOT_LEAK"}]},"time":{"created":2600,"completed":2700}}`
	writeSQLiteFixture(t, db, `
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
INSERT INTO session_v2 VALUES ('root','', 'Root','/repo','', 'build','{"id":"model/root"}', 9, 100,100,0,0,0, 1000,6000, NULL);
INSERT INTO session_v2 VALUES ('c1','root', 'Child task','/repo','/repo-wt', 'general','{"providerID":"openrouter","id":"deepseek/flash"}', 0.25, 10,5,1,2,3, 1000,5000, NULL);
INSERT INTO session_message VALUES ('m1','c1','user',1100,1200,'{"text":"USER_PROSE_SHOULD_NOT_LEAK"}');
INSERT INTO session_message VALUES ('m2','c1','assistant',1500,2000,'{"text":"ASSISTANT_PROSE_SHOULD_NOT_LEAK"}');
INSERT INTO session_message VALUES ('m3','c1','assistant',2100,2200,'{"text":"ASSISTANT_PROSE_SHOULD_NOT_LEAK"}');
INSERT INTO session_message VALUES ('m4','c1','idle',2300,2300,'{}');
INSERT INTO session_part VALUES ('m2','c1',1,'text','{"type":"text","text":"TEXT_PART_PROSE_SHOULD_NOT_LEAK"}',2400,2400);
INSERT INTO session_part VALUES ('m2','c1',2,'reasoning','{"type":"reasoning","text":"REASONING_PROSE_SHOULD_NOT_LEAK"}',2500,2500);
INSERT INTO session_part VALUES ('m2','c1',3,'tool','`+shellPart+`',2600,2700);
INSERT INTO session_part VALUES ('m2','c1',4,'tool','{"type":"tool","name":"read","state":{"status":"completed","input":{"path":"/safe/file.go"}}}',2000,2000);
INSERT INTO session_part VALUES ('m2','c1',5,'text','{"type":"text","text":"LATE_TEXT_PROSE_SHOULD_NOT_LEAK"}',2800,2800);
`)
	now := time.UnixMilli(10000).UTC()
	res, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 10, DBPath: db, Now: now,
	})
	if err != nil {
		t.Fatalf("subagentActivity: %v", err)
	}
	if res.SessionTable != "session_v2" || res.MessageSource != "session_message" || res.PartsSource != "session_part" {
		t.Fatalf("unexpected sources: table=%q message=%q parts=%q", res.SessionTable, res.MessageSource, res.PartsSource)
	}
	if res.Count != 1 || res.Subagents[0].SessionID != "c1" {
		t.Fatalf("expected only child c1, got %+v", res.Subagents)
	}
	s := res.Subagents[0]
	if s.ParentID != "root" || s.Title != "Child task" || s.Directory != "/repo" || s.Worktree != "/repo-wt" {
		t.Fatalf("metadata mismatch: %+v", s)
	}
	if s.Agent != "general" || s.Model != "deepseek/flash" {
		t.Fatalf("agent/model mismatch: %+v", s)
	}
	if s.Messages != 3 {
		t.Fatalf("expected 3 user+assistant messages, got %d", s.Messages)
	}
	if s.DurationMs != 4000 || s.Tokens.Total != 21 || s.CostUSD != 0.25 {
		t.Fatalf("duration/tokens/cost mismatch: %+v", s)
	}
	if s.LastAssistantAt != msToRFC3339(2200) {
		t.Fatalf("last assistant mismatch: %q", s.LastAssistantAt)
	}
	if s.LastToolName != "shell" || s.LastToolStatus != "completed" || s.LastToolAt != msToRFC3339(2700) {
		t.Fatalf("last tool mismatch: %+v", s)
	}
	if !strings.Contains(s.LastToolSummary, "git status --short") || strings.Contains(s.LastToolSummary, "supersecretvalue") {
		t.Fatalf("tool summary mismatch: %q", s.LastToolSummary)
	}
	data, err := json.Marshal(res)
	if err != nil {
		t.Fatal(err)
	}
	for _, forbidden := range []string{
		"PROSE_SHOULD_NOT_LEAK", "supersecretvalue", "TOOL_OUTPUT_PROSE",
	} {
		if strings.Contains(string(data), forbidden) {
			t.Fatalf("forbidden text %q leaked: %s", forbidden, data)
		}
	}

	parentRes, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 10, DBPath: db, Now: now, ParentID: "root",
	})
	if err != nil || parentRes.Count != 1 {
		t.Fatalf("parentId filter: err=%v res=%+v", err, parentRes)
	}
	wrongParent, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 10, DBPath: db, Now: now, ParentID: "nope",
	})
	if err != nil || wrongParent.Count != 0 {
		t.Fatalf("wrong parent filter: err=%v count=%d", err, wrongParent.Count)
	}
	inactive, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 10, DBPath: db, Now: time.UnixMilli(10000 + activeWindowMs + 10000).UTC(), ActiveOnly: true,
	})
	if err != nil || inactive.Count != 0 {
		t.Fatalf("activeOnly should drop stale session: err=%v count=%d", err, inactive.Count)
	}
}

func TestSubagentActivityLegacySchema(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "legacy.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE message (id text PRIMARY KEY, session_id text, time_created integer, time_updated integer, data text);
CREATE TABLE part (id text PRIMARY KEY, message_id text, session_id text, time_created integer, time_updated integer, data text);
INSERT INTO session VALUES ('root', NULL, 'Root', 100, 5000);
INSERT INTO session VALUES ('c1', 'root', 'Legacy child', 1000, 4000);
INSERT INTO message VALUES ('m1','c1',1100,1100,'{"role":"user"}');
INSERT INTO message VALUES ('m2','c1',1200,1300,'{"role":"assistant","time":{"created":1200}}');
INSERT INTO part VALUES ('p1','m2','c1',1400,1500,'{"type":"tool","tool":"shell","state":{"status":"completed","input":{"command":"echo token=legacysecret"}}}');
`)
	res, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 5, DBPath: db, Now: time.UnixMilli(5000).UTC(),
	})
	if err != nil {
		t.Fatalf("legacy subagentActivity: %v", err)
	}
	if res.SessionTable != "session" || res.MessageSource != "message" || res.PartsSource != "part" {
		t.Fatalf("legacy source mismatch: table=%q message=%q parts=%q", res.SessionTable, res.MessageSource, res.PartsSource)
	}
	if res.Count != 1 {
		t.Fatalf("expected 1 legacy child, got %+v", res.Subagents)
	}
	s := res.Subagents[0]
	if s.SessionID != "c1" || s.Messages != 2 || s.LastAssistantAt != msToRFC3339(1300) {
		t.Fatalf("legacy message info mismatch: %+v", s)
	}
	if s.LastToolName != "shell" || strings.Contains(s.LastToolSummary, "legacysecret") || !strings.Contains(s.LastToolSummary, "***") {
		t.Fatalf("legacy tool summary mismatch: %+v", s)
	}
}

func TestSubagentActivityMinimalLegacySchema(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "minimal.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE message (id text PRIMARY KEY, session_id text, time_created integer);
INSERT INTO session VALUES ('root', NULL, 'Root', 100, 5000);
INSERT INTO session VALUES ('c1', 'root', 'Minimal', 1000, 4000);
INSERT INTO message VALUES ('m1','c1',1100),('m2','c1',1200);
`)
	res, err := subagentActivity(context.Background(), db, SubagentOptions{
		Limit: 5, DBPath: db, Now: time.UnixMilli(5000).UTC(),
	})
	if err != nil {
		t.Fatalf("minimal schema failed: %v", err)
	}
	if res.Count != 1 || res.Subagents[0].Messages != 2 {
		t.Fatalf("minimal schema count/messages mismatch: %+v", res.Subagents)
	}
	if res.Subagents[0].LastAssistantAt != "" || res.Subagents[0].LastToolName != "" {
		t.Fatalf("minimal schema should omit unavailable activity: %+v", res.Subagents[0])
	}
	if len(res.Notes) == 0 {
		t.Fatalf("expected fallback notes for minimal schema")
	}
}

func TestSubagentsCLIErrors(t *testing.T) {
	var out, errOut strings.Builder
	code := run([]string{"subagents", "--since", "bogus"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "cannot parse since") {
		t.Fatalf("invalid since should exit 2: code=%d err=%s", code, errOut.String())
	}
	out.Reset()
	errOut.Reset()
	code = run([]string{"subagents", "extra"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "unexpected arguments") {
		t.Fatalf("unexpected args should exit 2: code=%d err=%s", code, errOut.String())
	}
}
