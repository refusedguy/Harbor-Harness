package main

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func sampleGraph() *ProjectGraph {
	return &ProjectGraph{
		Version:       1,
		GeneratedFrom: "deadbeef",
		Projects: []GraphProject{
			{Name: "Harbor.Core", Path: "src/Harbor.Core/Harbor.Core.csproj", Dir: "src/Harbor.Core", References: []string{"Harbor.Abstractions"}},
			{Name: "Harbor.Abstractions", Path: "src/Harbor.Abstractions/Harbor.Abstractions.csproj", Dir: "src/Harbor.Abstractions"},
			{Name: "Harbor.App", Path: "apps/Harbor.App/Harbor.App.csproj", Dir: "apps/Harbor.App", References: []string{"Harbor.Core"}},
			{Name: "Harbor.Core.Tests", Path: "tests/Harbor.Core.Tests/Harbor.Core.Tests.csproj", Dir: "tests/Harbor.Core.Tests", References: []string{"Harbor.Core", "Harbor.Abstractions"}, IsTest: true},
		},
		Tests: []GraphTest{
			{Name: "Harbor.Core.Tests", Path: "tests/Harbor.Core.Tests/Harbor.Core.Tests.csproj", References: []string{"Harbor.Core", "Harbor.Abstractions"}},
			{Name: "Harbor.App.Tests", Path: "tests/Harbor.App.Tests/Harbor.App.Tests.csproj", References: []string{"Harbor.App"}},
		},
	}
}

func affectedNames(res AffectedResult) ([]string, []string) {
	projects := make([]string, 0, len(res.AffectedProjects))
	for _, p := range res.AffectedProjects {
		projects = append(projects, p.Name)
	}
	tests := make([]string, 0, len(res.AffectedTests))
	for _, t := range res.AffectedTests {
		tests = append(tests, t.Name)
	}
	return projects, tests
}

func TestComputeAffectedReverseClosure(t *testing.T) {
	g := sampleGraph()
	res := computeAffected(g, "graph.json", []string{"src/Harbor.Abstractions/Abstractions.cs"})
	if res.Fallback {
		t.Fatalf("unexpected fallback: %s", res.FallbackReason)
	}
	projects, tests := affectedNames(res)
	wantProjects := "Harbor.Abstractions,Harbor.App,Harbor.App.Tests,Harbor.Core,Harbor.Core.Tests"
	if strings.Join(projects, ",") != wantProjects {
		t.Fatalf("projects = %v want %s", projects, wantProjects)
	}
	if strings.Join(tests, ",") != "Harbor.App.Tests,Harbor.Core.Tests" {
		t.Fatalf("tests = %v want Harbor.App.Tests,Harbor.Core.Tests", tests)
	}
	for _, p := range res.AffectedProjects {
		if p.Name == "Harbor.Abstractions" && !strings.Contains(p.Reason, "changed file") {
			t.Fatalf("owner reason missing: %+v", p)
		}
		if p.Name == "Harbor.App" && !strings.Contains(p.Reason, "references") {
			t.Fatalf("dependent reason missing: %+v", p)
		}
	}
	if res.Counts.Projects != 5 || res.Counts.Tests != 2 || res.Counts.InputFiles != 1 {
		t.Fatalf("unexpected counts: %+v", res.Counts)
	}

	// A change in Harbor.App affects Harbor.App and its test project.
	res = computeAffected(g, "graph.json", []string{"apps/Harbor.App/Program.cs"})
	projects, tests = affectedNames(res)
	if strings.Join(projects, ",") != "Harbor.App,Harbor.App.Tests" {
		t.Fatalf("App change affected %v", projects)
	}
	if strings.Join(tests, ",") != "Harbor.App.Tests" {
		t.Fatalf("App tests = %v", tests)
	}
}

func TestComputeAffectedUnknownFileFallsBackToAll(t *testing.T) {
	g := sampleGraph()
	res := computeAffected(g, "graph.json", []string{"Directory.Build.props"})
	if !res.Fallback || !strings.Contains(res.FallbackReason, "unknown-file") {
		t.Fatalf("expected unknown-file fallback, got %+v", res)
	}
	projects, tests := affectedNames(res)
	if len(projects) != 5 { // 4 projects + App.Tests node from tests[]
		t.Fatalf("expected all 5 project nodes in fallback, got %v", projects)
	}
	if strings.Join(tests, ",") != "Harbor.App.Tests,Harbor.Core.Tests" {
		t.Fatalf("expected all tests in fallback, got %v", tests)
	}
}

func TestComputeAffectedFallbackCases(t *testing.T) {
	g := sampleGraph()
	res := computeAffected(g, "graph.json", nil)
	if !res.Fallback || res.FallbackReason != "no-files" {
		t.Fatalf("empty input should fallback: %+v", res)
	}
	res = computeAffected(g, "graph.json", []string{"  "})
	if !res.Fallback || res.FallbackReason != "no-files" {
		t.Fatalf("blank input should fallback: %+v", res)
	}
	g2 := sampleGraph()
	g2.Version = 99
	res = computeAffected(g2, "graph.json", []string{"src/Harbor.Core/X.cs"})
	if !res.Fallback || !strings.Contains(res.FallbackReason, "unsupported-graph-version") {
		t.Fatalf("unsupported version should fallback: %+v", res)
	}
	g3 := sampleGraph()
	g3.Conservative = true
	res = computeAffected(g3, "graph.json", []string{"src/Harbor.Core/X.cs"})
	if !res.Fallback || res.FallbackReason != "graph-has-unresolved-references" {
		t.Fatalf("conservative graph should fallback: %+v", res)
	}
	g4 := sampleGraph()
	g4.Unresolved = []json.RawMessage{json.RawMessage(`{"project":"x","reference":"y"}`)}
	res = computeAffected(g4, "graph.json", []string{"src/Harbor.Core/X.cs"})
	if !res.Fallback {
		t.Fatalf("unresolved graph should fallback")
	}
	g5 := sampleGraph()
	g5.Projects[0].References = []string{"No.Such.Project"}
	res = computeAffected(g5, "graph.json", []string{"src/Harbor.Core/X.cs"})
	if !res.Fallback || !strings.Contains(res.FallbackReason, "unknown-reference") {
		t.Fatalf("unknown reference should fallback: %+v", res)
	}
}

func TestComputeAffectedNestedDirAndAbsolutePath(t *testing.T) {
	g := &ProjectGraph{
		Version: 1,
		Projects: []GraphProject{
			{Name: "Outer", Path: "src/Outer/Outer.csproj", Dir: "src/Outer"},
			{Name: "Inner", Path: "src/Outer/Inner/Inner.csproj", Dir: "src/Outer/Inner", References: []string{"Outer"}},
			{Name: "Top", Path: "src/Top/Top.csproj", Dir: "src/Top", References: []string{"Inner"}},
		},
	}
	res := computeAffected(g, "graph.json", []string{"src/Outer/Inner/Inner.cs"})
	if res.Fallback || len(res.AffectedProjects) != 2 {
		t.Fatalf("nested mapping failed: %+v", res)
	}
	if res.Files[0].Project != "Inner" {
		t.Fatalf("expected longest directory match Inner, got %q", res.Files[0].Project)
	}
	projects, _ := affectedNames(res)
	if strings.Join(projects, ",") != "Inner,Top" {
		t.Fatalf("expected Inner and Top (not dependency Outer), got %v", projects)
	}
	res = computeAffected(g, "graph.json", []string{"/work/repo/src/Outer/Inner/File.cs"})
	if res.Fallback || res.Files[0].Project != "Inner" {
		t.Fatalf("absolute path mapping failed: %+v", res)
	}
}

func TestComputeAffectedReferencesByPathAndTestsOnlyNode(t *testing.T) {
	g := &ProjectGraph{
		Version: 1,
		Projects: []GraphProject{
			{Name: "A", Path: "src/A/A.csproj", Dir: "src/A"},
			{Name: "B", Path: "src/B/B.csproj", Dir: "src/B", References: []string{"A.csproj"}},
		},
		Tests: []GraphTest{
			{Name: "B.Tests", Path: "tests/B.Tests/B.Tests.csproj", References: []string{"src/B/B.csproj"}},
		},
	}
	res := computeAffected(g, "graph.json", []string{"src/A/A.cs"})
	if res.Fallback {
		t.Fatalf("path reference should resolve: %s", res.FallbackReason)
	}
	projects, tests := affectedNames(res)
	if strings.Join(projects, ",") != "A,B,B.Tests" {
		t.Fatalf("projects %v", projects)
	}
	if strings.Join(tests, ",") != "B.Tests" {
		t.Fatalf("tests %v", tests)
	}
}

func TestLoadProjectGraphMissingGivesInstructions(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "project-graph.json")
	_, err := loadProjectGraph(missing)
	if err == nil {
		t.Fatal("expected missing graph error")
	}
	for _, want := range []string{"gh run download", "project-graph", "HARBOR_PROJECT_GRAPH", "agent-map.yml"} {
		if !strings.Contains(err.Error(), want) {
			t.Fatalf("missing instruction %q in error: %s", want, err)
		}
	}
}

func TestResolveGraphPathPrecedence(t *testing.T) {
	t.Setenv("HARBOR_PROJECT_GRAPH", "/tmp/from-env.json")
	if got := resolveGraphPath("", ""); got != "/tmp/from-env.json" {
		t.Fatalf("env graph path: %q", got)
	}
	if got := resolveGraphPath("/tmp/from-flag.json", ""); got != "/tmp/from-flag.json" {
		t.Fatalf("flag should beat env: %q", got)
	}
	if got := resolveGraphPath("/tmp/from-arg.json", "/tmp/from-flag.json"); got != "/tmp/from-arg.json" {
		t.Fatalf("tool arg should beat flag: %q", got)
	}
	t.Setenv("HARBOR_PROJECT_GRAPH", "")
	if got := resolveGraphPath("", ""); !strings.HasSuffix(got, filepath.Join("harbor-insights", "project-graph.json")) {
		t.Fatalf("default cache path: %q", got)
	}
}

func TestLoadProjectGraphToleratesExtraFields(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "project-graph.json")
	data := `{
		"version": 1,
		"generatedFrom": "abc",
		"stats": {"projects": 1},
		"conservative": false,
		"unresolved": [],
		"conditional": [{"project":"A","reference":"B","included":false}],
		"projects": [{"name":"A","path":"src/A/A.csproj","dir":"src/A","references":[],"isTest":false,"fanIn":0,"fanOut":0}],
		"tests": []
	}`
	if err := os.WriteFile(path, []byte(data), 0o644); err != nil {
		t.Fatal(err)
	}
	g, err := loadProjectGraph(path)
	if err != nil {
		t.Fatalf("loadProjectGraph: %v", err)
	}
	res := computeAffected(g, path, []string{"src/A/Program.cs"})
	if res.Fallback || len(res.AffectedProjects) != 1 || res.AffectedProjects[0].Name != "A" {
		t.Fatalf("unexpected result: %+v", res)
	}
}
