package main

import (
	"bytes"
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeSampleGraphFile(t *testing.T) string {
	t.Helper()
	dir := t.TempDir()
	path := filepath.Join(dir, "project-graph.json")
	data := `{
		"version": 1,
		"generatedFrom": "abc123",
		"projects": [
			{"name":"A","path":"src/A/A.csproj","dir":"src/A","references":[],"isTest":false,"fanIn":1,"fanOut":0},
			{"name":"B","path":"src/B/B.csproj","dir":"src/B","references":["A"],"isTest":false,"fanIn":0,"fanOut":1}
		],
		"tests": [
			{"name":"B.Tests","path":"tests/B.Tests/B.Tests.csproj","references":["B"]}
		]
	}`
	if err := os.WriteFile(path, []byte(data), 0o644); err != nil {
		t.Fatal(err)
	}
	return path
}

func rpcLine(t *testing.T, method string, id any, params any) string {
	t.Helper()
	req := map[string]any{"jsonrpc": "2.0", "method": method}
	if id != nil {
		req["id"] = id
	}
	if params != nil {
		req["params"] = params
	}
	data, err := json.Marshal(req)
	if err != nil {
		t.Fatal(err)
	}
	return string(data) + "\n"
}

func parseResponses(t *testing.T, out string) []map[string]any {
	t.Helper()
	lines := strings.Split(strings.TrimSpace(out), "\n")
	resp := make([]map[string]any, 0, len(lines))
	for _, line := range lines {
		if strings.TrimSpace(line) == "" {
			continue
		}
		var m map[string]any
		if err := json.Unmarshal([]byte(line), &m); err != nil {
			t.Fatalf("bad response line %q: %v", line, err)
		}
		resp = append(resp, m)
	}
	return resp
}

func TestMCPInitializeListAndCall(t *testing.T) {
	graphPath := writeSampleGraphFile(t)
	input := strings.Join([]string{
		rpcLine(t, "initialize", 1, map[string]any{"protocolVersion": "2025-06-18"}),
		rpcLine(t, "notifications/initialized", nil, nil),
		rpcLine(t, "tools/list", 2, nil),
		rpcLine(t, "tools/call", 3, map[string]any{"name": "project_affected", "arguments": map[string]any{"files": []string{"src/A/A.cs"}}}),
		rpcLine(t, "ping", 4, nil),
	}, "")
	var out bytes.Buffer
	env := EnvConfig{GraphPath: graphPath}
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, env); err != nil {
		t.Fatalf("serveMCP: %v", err)
	}
	responses := parseResponses(t, out.String())
	if len(responses) != 4 {
		t.Fatalf("expected 4 responses (notification ignored), got %d: %s", len(responses), out.String())
	}
	init := responses[0]
	if init["id"].(float64) != 1 {
		t.Fatalf("init id: %v", init["id"])
	}
	result := init["result"].(map[string]any)
	if result["protocolVersion"] != "2025-06-18" {
		t.Fatalf("protocolVersion: %v", result["protocolVersion"])
	}
	info := result["serverInfo"].(map[string]any)
	if info["name"] != serverName {
		t.Fatalf("serverInfo: %v", info)
	}

	listResult := responses[1]["result"].(map[string]any)
	tools := listResult["tools"].([]any)
	names := map[string]bool{}
	for _, raw := range tools {
		names[raw.(map[string]any)["name"].(string)] = true
	}
	for _, want := range []string{"session_notes", "notes_search", "subagent_activity", "subagent_trace", "worktree_status", "pr_status", "sessions_stats", "ci_run_status", "ci_failure_findings", "project_affected"} {
		if !names[want] {
			t.Fatalf("tools/list missing %s: %v", want, names)
		}
	}

	callResult := responses[2]["result"].(map[string]any)
	if _, isErr := callResult["isError"]; isErr {
		t.Fatalf("project_affected returned isError: %v", callResult)
	}
	content := callResult["content"].([]any)[0].(map[string]any)
	if content["type"] != "text" {
		t.Fatalf("content type: %v", content)
	}
	var affected AffectedResult
	if err := json.Unmarshal([]byte(content["text"].(string)), &affected); err != nil {
		t.Fatalf("decode affected result: %v", err)
	}
	if affected.Fallback || len(affected.AffectedProjects) != 3 || len(affected.AffectedTests) != 1 {
		t.Fatalf("unexpected affected result: %+v", affected)
	}
	if affected.AffectedProjects[2].Name != "B.Tests" || !affected.AffectedProjects[2].IsTest {
		t.Fatalf("expected B.Tests marked isTest in affectedProjects: %+v", affected.AffectedProjects)
	}
	if affected.AffectedTests[0].Name != "B.Tests" {
		t.Fatalf("unexpected affected tests: %+v", affected.AffectedTests)
	}
}

func TestMCPWorktreeStatusCall(t *testing.T) {
	repo, _, _, _ := createWorktreeFixture(t)
	input := strings.Join([]string{
		rpcLine(t, "tools/call", 1, map[string]any{"name": "worktree_status", "arguments": map[string]any{"repo": repo}}),
	}, "")
	var out bytes.Buffer
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, EnvConfig{}); err != nil {
		t.Fatalf("serveMCP: %v", err)
	}
	responses := parseResponses(t, out.String())
	if len(responses) != 1 {
		t.Fatalf("expected 1 response, got %d", len(responses))
	}
	callResult := responses[0]["result"].(map[string]any)
	if _, isErr := callResult["isError"]; isErr {
		t.Fatalf("worktree_status MCP call returned isError: %v", callResult)
	}
	content := callResult["content"].([]any)[0].(map[string]any)
	var res WorktreeStatusResult
	if err := json.Unmarshal([]byte(content["text"].(string)), &res); err != nil {
		t.Fatalf("decode worktree_status: %v", err)
	}
	if !samePath(res.RepoRoot, repo) || res.Count != 3 {
		t.Fatalf("unexpected MCP worktree result: %+v", res)
	}
}

func TestMCPToolErrorsAndProtocolErrors(t *testing.T) {
	input := strings.Join([]string{
		"{not json\n",
		rpcLine(t, "tools/call", 1, map[string]any{"name": "no_such_tool", "arguments": map[string]any{}}),
		rpcLine(t, "tools/call", 2, map[string]any{"name": "sessions_stats", "arguments": map[string]any{"since": "bogus"}}),
		rpcLine(t, "tools/call", 3, map[string]any{"name": "project_affected", "arguments": map[string]any{"files": []string{"src/A/A.cs"}}}),
		rpcLine(t, "no/such/method", 4, nil),
	}, "")
	var out bytes.Buffer
	env := EnvConfig{GraphPath: filepath.Join(t.TempDir(), "missing.json")}
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, env); err != nil {
		t.Fatalf("serveMCP: %v", err)
	}
	responses := parseResponses(t, out.String())
	if len(responses) != 5 {
		t.Fatalf("expected 5 responses, got %d: %s", len(responses), out.String())
	}
	if responses[0]["error"].(map[string]any)["code"].(float64) != -32700 {
		t.Fatalf("expected parse error, got %v", responses[0])
	}
	if responses[1]["error"].(map[string]any)["code"].(float64) != -32602 {
		t.Fatalf("expected unknown tool error, got %v", responses[1])
	}
	// Tool execution errors are tool results with isError=true.
	res2 := responses[2]["result"].(map[string]any)
	if res2["isError"] != true {
		t.Fatalf("invalid since should return isError tool result: %v", res2)
	}
	res3 := responses[3]["result"].(map[string]any)
	if res3["isError"] != true {
		t.Fatalf("missing graph should return isError tool result: %v", res3)
	}
	text := res3["content"].([]any)[0].(map[string]any)["text"].(string)
	if !strings.Contains(text, "gh run download") {
		t.Fatalf("missing graph instructions should include gh run download: %s", text)
	}
	if responses[4]["error"].(map[string]any)["code"].(float64) != -32601 {
		t.Fatalf("expected method not found, got %v", responses[4])
	}
}

func TestMCPNoTrailingNewlineStillProcessed(t *testing.T) {
	input := rpcLine(t, "ping", 1, nil)
	input = strings.TrimSuffix(input, "\n")
	var out bytes.Buffer
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, EnvConfig{}); err != nil {
		t.Fatalf("serveMCP: %v", err)
	}
	responses := parseResponses(t, out.String())
	if len(responses) != 1 || responses[0]["id"].(float64) != 1 {
		t.Fatalf("unexpected responses: %s", out.String())
	}
}

func TestMainListToolsAndHelp(t *testing.T) {
	var out, errOut bytes.Buffer
	if code := run([]string{"--list-tools"}, strings.NewReader(""), &out, &errOut); code != 0 {
		t.Fatalf("list-tools exit %d: %s", code, errOut.String())
	}
	for _, want := range []string{"session_notes", "notes_search", "subagent_activity", "subagent_trace", "worktree_status", "pr_status", "sessions_stats", "ci_run_status", "ci_failure_findings", "project_affected"} {
		if !strings.Contains(out.String(), want) {
			t.Fatalf("list-tools missing %s: %s", want, out.String())
		}
	}
	out.Reset()
	errOut.Reset()
	if code := run([]string{"--help"}, strings.NewReader(""), &out, &errOut); code != 0 {
		t.Fatalf("help exit %d", code)
	}
	for _, want := range []string{"harbor-insights notes", "harbor-insights notes-search", "harbor-insights subagents", "harbor-insights trace", "harbor-insights worktrees", "harbor-insights prs", "HARBOR_REPO_ROOT"} {
		if !strings.Contains(out.String(), want) {
			t.Fatalf("help missing %q: %s", want, out.String())
		}
	}
	out.Reset()
	errOut.Reset()
	if code := run([]string{"--version"}, strings.NewReader(""), &out, &errOut); code != 0 || !strings.Contains(out.String(), "harbor-insights") {
		t.Fatalf("version failed: %d %s", code, out.String())
	}
	out.Reset()
	errOut.Reset()
	if code := run([]string{"affected", "--graph", filepath.Join(t.TempDir(), "none.json"), "--file", "x"}, strings.NewReader(""), &out, &errOut); code != 2 || !strings.Contains(errOut.String(), "HARBOR_PROJECT_GRAPH") {
		t.Fatalf("affected missing graph should exit 2 with instructions: code=%d err=%s", code, errOut.String())
	}
}
