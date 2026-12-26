package main

import (
	"context"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func sampleSessionRows() []SessionRow {
	return []SessionRow{
		{
			ID: "root", Title: "Root", Agent: "build", Model: "m",
			Cost: 1.25, TokensInput: 100, TokensOutput: 50, TokensReasoning: 10,
			TokensCacheRead: 1000, TokensCacheWrite: 20,
			TimeCreated: 1000, TimeUpdated: 5000, Messages: 5,
		},
		{
			ID: "child", ParentID: "root", Title: "Child", Agent: "general",
			Cost: 0.5, TokensInput: 10, TokensOutput: 5, TokensReasoning: 1,
			TokensCacheRead: 100, TimeCreated: 2000, TimeUpdated: 4000, Messages: 2,
		},
		{
			ID: "grandchild", ParentID: "child", Title: "Grandchild",
			Cost: 0.25, TokensInput: 1, TokensOutput: 1,
			TimeCreated: 3000, TimeUpdated: 4500, Messages: 1,
		},
		{
			ID: "other", Title: "Other", Cost: 2,
			TokensInput: 20, TokensOutput: 10,
			TimeCreated: 100, TimeUpdated: 200, Messages: 4,
		},
	}
}

func TestComputeSessionsAggregatesChildren(t *testing.T) {
	rows := sampleSessionRows()
	res := computeSessionsStats(rows, SessionStatsOptions{
		Limit: 10, AggregateChildren: true, DBPath: "/tmp/test.db",
	})
	if len(res.Sessions) != 2 {
		t.Fatalf("expected 2 roots, got %d", len(res.Sessions))
	}
	root := res.Sessions[0]
	if root.SessionID != "root" {
		t.Fatalf("expected root first, got %s", root.SessionID)
	}
	if root.ChildCount != 2 {
		t.Fatalf("expected 2 children, got %d", root.ChildCount)
	}
	if root.CostUSD != 2.0 {
		t.Fatalf("expected cost 2.0, got %v", root.CostUSD)
	}
	wantTokens := TokenCounts{Input: 111, Output: 56, Reasoning: 11, CacheRead: 1100, CacheWrite: 20, Total: 1298}
	if root.Tokens != wantTokens {
		t.Fatalf("tokens mismatch: got %+v want %+v", root.Tokens, wantTokens)
	}
	if root.Messages != 8 {
		t.Fatalf("expected messages 8, got %d", root.Messages)
	}
	if root.DurationMs != 4000 || root.OwnDurationMs != 4000 {
		t.Fatalf("expected span duration 4000, got %d own %d", root.DurationMs, root.OwnDurationMs)
	}
	if len(root.Children) != 2 || root.Children[0].SessionID != "child" {
		t.Fatalf("unexpected child breakdown: %+v", root.Children)
	}
	if res.Totals.Roots != 2 || res.Totals.Sessions != 4 || res.Totals.CostUSD != 4.0 {
		t.Fatalf("unexpected totals: %+v", res.Totals)
	}
	if res.Notes == nil || len(res.Notes) != 0 {
		// computeSessionsStats itself does not add message notes; loader does.
	}
	if res.Table != "" {
		t.Fatalf("table should be filled by loader, got %q", res.Table)
	}
}

func TestComputeSessionsSinceAndLimitAndSessionID(t *testing.T) {
	rows := sampleSessionRows()
	// A session tree is included when any member was updated in the window.
	res := computeSessionsStats(rows, SessionStatsOptions{
		SinceMs: 4200, Limit: 10, AggregateChildren: true,
	})
	if len(res.Sessions) != 1 || res.Sessions[0].SessionID != "root" {
		t.Fatalf("expected only root tree since 4200, got %+v", res.Sessions)
	}
	res = computeSessionsStats(rows, SessionStatsOptions{Limit: 1, AggregateChildren: true})
	if len(res.Sessions) != 1 || !res.Truncated || res.Matched != 2 {
		t.Fatalf("expected limit=1 truncated with matched=2, got len=%d truncated=%v matched=%d", len(res.Sessions), res.Truncated, res.Matched)
	}
	res = computeSessionsStats(rows, SessionStatsOptions{
		SessionID: "child", Limit: 10, AggregateChildren: true,
	})
	if len(res.Sessions) != 1 || res.Sessions[0].SessionID != "root" {
		t.Fatalf("child sessionId should return its root tree, got %+v", res.Sessions)
	}
	res = computeSessionsStats(rows, SessionStatsOptions{
		SessionID: "other", Limit: 10, AggregateChildren: false,
	})
	if len(res.Sessions) != 1 || res.Sessions[0].SessionID != "other" {
		t.Fatalf("aggregateChildren=false should return exact session, got %+v", res.Sessions)
	}
}

func TestComputeSessionsNoAggregate(t *testing.T) {
	rows := sampleSessionRows()
	res := computeSessionsStats(rows, SessionStatsOptions{Limit: 10, AggregateChildren: false, SinceMs: 1500})
	if len(res.Sessions) != 3 {
		t.Fatalf("expected root, child, grandchild since 1500, got %d", len(res.Sessions))
	}
	for _, s := range res.Sessions {
		if s.ChildCount != 0 || len(s.Children) != 0 {
			t.Fatalf("no-aggregate entry should have no children: %+v", s)
		}
	}
}

func TestComputeSessionsChildrenCapped(t *testing.T) {
	rows := []SessionRow{{ID: "root", Title: "Root", TimeCreated: 1, TimeUpdated: 1000}}
	for i := 0; i < maxChildrenDetail+5; i++ {
		rows = append(rows, SessionRow{
			ID: "c" + string(rune('a'+i)), ParentID: "root", Cost: float64(i),
			TimeCreated: int64(10 + i), TimeUpdated: int64(20 + i),
		})
	}
	res := computeSessionsStats(rows, SessionStatsOptions{Limit: 1, AggregateChildren: true})
	if len(res.Sessions) != 1 {
		t.Fatalf("expected root")
	}
	root := res.Sessions[0]
	if root.ChildCount != maxChildrenDetail+5 {
		t.Fatalf("childCount should include all children: %d", root.ChildCount)
	}
	if len(root.Children) != maxChildrenDetail || !root.ChildrenTruncated {
		t.Fatalf("children should be capped at %d with truncated flag, got %d %v", maxChildrenDetail, len(root.Children), root.ChildrenTruncated)
	}
}

func TestParseSince(t *testing.T) {
	now := time.Date(2026, 12, 26, 12, 0, 0, 0, time.UTC)
	cases := []struct {
		in   string
		want int64
	}{
		{"", 0},
		{"2026-12-26", time.Date(2026, 12, 26, 0, 0, 0, 0, time.UTC).UnixMilli()},
		{"2026-12-26T10:00:00Z", time.Date(2026, 12, 26, 10, 0, 0, 0, time.UTC).UnixMilli()},
		{"24h", now.Add(-24 * time.Hour).UnixMilli()},
		{"7d", now.Add(-7 * 24 * time.Hour).UnixMilli()},
		{"2w", now.Add(-14 * 24 * time.Hour).UnixMilli()},
		{"1798296720", 1798296720000},
		{"1798296720939", 1798296720939},
	}
	for _, c := range cases {
		got, err := parseSince(c.in, now)
		if err != nil {
			t.Fatalf("parseSince(%q): %v", c.in, err)
		}
		if got != c.want {
			t.Fatalf("parseSince(%q) = %d want %d", c.in, got, c.want)
		}
	}
	if _, err := parseSince("not-a-time", now); err == nil {
		t.Fatalf("expected error for invalid since")
	}
}

func writeSQLiteFixture(t *testing.T, dbPath, sql string) {
	t.Helper()
	cmd := exec.Command("sqlite3", dbPath)
	cmd.Stdin = strings.NewReader(sql)
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("sqlite3 fixture failed: %v: %s", err, out)
	}
}

func TestSessionsStatsSQLiteIntegration(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "opencode.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session_v2 (
  id text PRIMARY KEY, parent_id text, title text, agent text, model text,
  cost real, tokens_input integer, tokens_output integer, tokens_reasoning integer,
  tokens_cache_read integer, tokens_cache_write integer,
  time_created integer, time_updated integer
);
CREATE TABLE session_message (
  id text PRIMARY KEY, session_id text, type text, time_created integer, data text
);
INSERT INTO session_v2 VALUES ('p','', 'Parent','build','{"id":"model/x"}', 1.5, 100,50,10,1000,20, 1000,5000);
INSERT INTO session_v2 VALUES ('c','p', 'Child','general','model/y', 0.25, 10,5,0,0,0, 2000,3000);
INSERT INTO session_message VALUES ('m1','p','user',1,'{}');
INSERT INTO session_message VALUES ('m2','p','assistant',2,'{}');
INSERT INTO session_message VALUES ('m3','p','idle',3,'{}');
INSERT INTO session_message VALUES ('m4','c','user',1,'{}');
`)
	res, err := sessionsStats(context.Background(), db, SessionStatsOptions{
		Limit: 5, AggregateChildren: true, DBPath: db,
	})
	if err != nil {
		t.Fatalf("sessionsStats: %v", err)
	}
	if res.Table != "session_v2" {
		t.Fatalf("expected session_v2, got %q", res.Table)
	}
	if len(res.Sessions) != 1 {
		t.Fatalf("expected one root session, got %d", len(res.Sessions))
	}
	root := res.Sessions[0]
	if root.Model != "model/x" {
		t.Fatalf("expected model id parsed from JSON, got %q", root.Model)
	}
	if root.Messages != 3 {
		t.Fatalf("expected user+assistant messages 3, got %d", root.Messages)
	}
	if root.CostUSD != 1.75 || root.ChildCount != 1 {
		t.Fatalf("unexpected aggregate: cost=%v children=%d", root.CostUSD, root.ChildCount)
	}
	if !strings.Contains(strings.Join(res.Notes, " "), "user and assistant") {
		t.Fatalf("expected message semantics note, got %v", res.Notes)
	}
}

func TestSessionsStatsTolerantMinimalSchema(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := filepath.Join(dir, "legacy.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session (id text PRIMARY KEY, parent_id text, title text, time_created integer, time_updated integer);
CREATE TABLE message (id text PRIMARY KEY, session_id text, time_created integer);
INSERT INTO session VALUES ('s1', NULL, 'Legacy', 1000, 4000);
INSERT INTO message VALUES ('m1','s1',1000),('m2','s1',2000);
`)
	res, err := sessionsStats(context.Background(), db, SessionStatsOptions{Limit: 5, AggregateChildren: true, DBPath: db})
	if err != nil {
		t.Fatalf("sessionsStats minimal schema: %v", err)
	}
	if res.Table != "session" {
		t.Fatalf("expected legacy table, got %q", res.Table)
	}
	if len(res.Sessions) != 1 || res.Sessions[0].Messages != 2 || res.Sessions[0].DurationMs != 3000 {
		t.Fatalf("unexpected legacy result: %+v", res.Sessions)
	}
}

func TestSessionsStatsMissingDB(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	missing := filepath.Join(t.TempDir(), "missing.db")
	_, err := sessionsStats(context.Background(), missing, SessionStatsOptions{Limit: 1, AggregateChildren: true, DBPath: missing})
	if err == nil || !strings.Contains(err.Error(), "HARBOR_OPENCODE_DB") {
		t.Fatalf("expected helpful missing DB error, got %v", err)
	}
}

func TestSessionsJSONUsesExpectedFields(t *testing.T) {
	rows := sampleSessionRows()
	res := computeSessionsStats(rows, SessionStatsOptions{Limit: 1, AggregateChildren: true})
	data, err := json.Marshal(res)
	if err != nil {
		t.Fatal(err)
	}
	var decoded map[string]any
	if err := json.Unmarshal(data, &decoded); err != nil {
		t.Fatal(err)
	}
	for _, key := range []string{"dbPath", "filter", "totals", "sessions"} {
		if _, ok := decoded[key]; !ok {
			t.Fatalf("missing key %q in %s", key, string(data))
		}
	}
}

func TestDefaultOpenCodeDBEnvOverride(t *testing.T) {
	t.Setenv("HARBOR_OPENCODE_DB", "/tmp/custom-opencode.db")
	if got := defaultOpenCodeDB(); got != "/tmp/custom-opencode.db" {
		t.Fatalf("expected env override, got %q", got)
	}
	os.Unsetenv("HARBOR_OPENCODE_DB")
}
