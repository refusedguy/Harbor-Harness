package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func cleanGraph() *Graph {
	projects := []Project{
		{Name: "App", Path: "src/App/App.csproj", Dir: "src/App", References: []string{"Core"}, FanIn: 1, FanOut: 1},
		{Name: "App.Tests", Path: "tests/App.Tests/App.Tests.csproj", Dir: "tests/App.Tests", References: []string{"App"}, IsTest: true, FanIn: 0, FanOut: 1},
		{Name: "Core", Path: "src/Core/Core.csproj", Dir: "src/Core", References: []string{"Util"}, FanIn: 2, FanOut: 1},
		{Name: "Core.Tests", Path: "tests/Core.Tests/Core.Tests.csproj", Dir: "tests/Core.Tests", References: []string{"Core"}, IsTest: true, FanIn: 0, FanOut: 1},
		{Name: "CycA", Path: "src/CycA/CycA.csproj", Dir: "src/CycA", References: []string{"CycB"}, FanIn: 1, FanOut: 1},
		{Name: "CycATests", Path: "tests/CycATests/CycATests.csproj", Dir: "tests/CycATests", References: []string{"CycA"}, IsTest: true, FanIn: 0, FanOut: 1},
		{Name: "CycB", Path: "src/CycB/CycB.csproj", Dir: "src/CycB", References: []string{"CycA"}, FanIn: 1, FanOut: 1},
		{Name: "Tile", Path: "src/Core/Tile/Tile.csproj", Dir: "src/Core/Tile", References: []string{"Core"}, FanIn: 1, FanOut: 1},
		{Name: "Util", Path: "src/Util/Util.csproj", Dir: "src/Util", References: []string{}, FanIn: 1, FanOut: 0},
	}
	tests := []TestProject{
		{Name: "App.Tests", Path: "tests/App.Tests/App.Tests.csproj", References: []string{"App"}},
		{Name: "Core.Tests", Path: "tests/Core.Tests/Core.Tests.csproj", References: []string{"Core"}},
		{Name: "CycATests", Path: "tests/CycATests/CycATests.csproj", References: []string{"CycA"}},
	}
	return &Graph{
		Version:       1,
		GeneratedFrom: "abcdef1234567890",
		Projects:      projects,
		Tests:         tests,
		Stats:         GraphStats{SolutionProjects: 9, Projects: 9, Tests: 3},
		Unresolved:    []UnresolvedReference{},
		Conditional:   []ConditionalReference{},
	}
}

func affectedNames(r AffectedResult) string {
	names := make([]string, 0, len(r.AffectedProjects))
	for _, p := range r.AffectedProjects {
		names = append(names, p.Name)
	}
	return strings.Join(names, ",")
}

func testNames(r AffectedResult) string {
	names := make([]string, 0, len(r.AffectedTests))
	for _, t := range r.AffectedTests {
		names = append(names, t.Name)
	}
	return strings.Join(names, ",")
}

func TestAffectedPathMappingAndClosure(t *testing.T) {
	g := cleanGraph()
	r := ComputeAffected(g, []string{"./src/Core/Sub/File.cs"})
	if r.Fallback {
		t.Fatalf("unexpected fallback: %s", r.FallbackReason)
	}
	if len(r.Files) != 1 || r.Files[0].Project != "Core" || r.Files[0].Path != "src/Core/Core.csproj" {
		t.Fatalf("unexpected file mapping: %+v", r.Files)
	}
	if got := affectedNames(r); got != "App,App.Tests,Core,Core.Tests,Tile" {
		t.Errorf("affected projects = %s", got)
	}
	if got := testNames(r); got != "App.Tests,Core.Tests" {
		t.Errorf("affected tests = %s", got)
	}
	for _, p := range r.AffectedProjects {
		if p.Name == "Core" && !strings.Contains(p.Reason, "changed file") {
			t.Errorf("owner reason = %q", p.Reason)
		}
		if p.Name == "App" && !strings.Contains(p.Reason, "Core") {
			t.Errorf("transitive reason = %q", p.Reason)
		}
		if p.Dir == "" || p.Path == "" {
			t.Errorf("missing path/dir on %+v", p)
		}
	}
}

func TestAffectedLongestPrefixWins(t *testing.T) {
	g := cleanGraph()
	r := ComputeAffected(g, []string{"src/Core/Tile/Nested/File.cs"})
	if r.Fallback {
		t.Fatalf("unexpected fallback: %s", r.FallbackReason)
	}
	if len(r.Files) != 1 || r.Files[0].Project != "Tile" {
		t.Fatalf("expected Tile owner, got %+v", r.Files)
	}
	if got := affectedNames(r); got != "Tile" {
		t.Errorf("affected projects = %s, want Tile", got)
	}
	if len(r.AffectedTests) != 0 {
		t.Errorf("affected tests = %s, want none", testNames(r))
	}
}

func TestAffectedMultipleFilesUnion(t *testing.T) {
	g := cleanGraph()
	r := ComputeAffected(g, []string{"src/Core/Core.cs", "src/App/Program.cs", "src/Core/Core.cs"})
	if r.Fallback {
		t.Fatalf("unexpected fallback: %s", r.FallbackReason)
	}
	if len(r.Files) != 2 {
		t.Errorf("files = %+v, want 2 unique", r.Files)
	}
	if got := affectedNames(r); got != "App,App.Tests,Core,Core.Tests,Tile" {
		t.Errorf("affected projects = %s", got)
	}
}

func TestAffectedCyclesTerminate(t *testing.T) {
	g := cleanGraph()
	r := ComputeAffected(g, []string{"src/CycA/File.cs"})
	if r.Fallback {
		t.Fatalf("unexpected fallback: %s", r.FallbackReason)
	}
	if got := affectedNames(r); got != "CycA,CycATests,CycB" {
		t.Errorf("cycle affected projects = %s", got)
	}
	if got := testNames(r); got != "CycATests" {
		t.Errorf("cycle affected tests = %s", got)
	}
}

func TestAffectedFallbackUnknownFile(t *testing.T) {
	g := cleanGraph()
	r := ComputeAffected(g, []string{"src/Core/Core.cs", "docs/UNKNOWN.md"})
	if !r.Fallback {
		t.Fatalf("expected fallback")
	}
	if !strings.Contains(r.FallbackReason, "unknown-file: docs/UNKNOWN.md") {
		t.Errorf("fallback reason = %q", r.FallbackReason)
	}
	if len(r.AffectedProjects) != len(g.Projects) {
		t.Errorf("fallback projects = %d, want %d", len(r.AffectedProjects), len(g.Projects))
	}
	if len(r.AffectedTests) != len(g.Tests) {
		t.Errorf("fallback tests = %d, want %d", len(r.AffectedTests), len(g.Tests))
	}
	if r.AffectedProjects[0].Reason != "fallback: "+r.FallbackReason {
		t.Errorf("fallback entry reason = %q", r.AffectedProjects[0].Reason)
	}
}

func TestAffectedFallbackEmptyAndUnresolved(t *testing.T) {
	g := cleanGraph()
	empty := ComputeAffected(g, nil)
	if !empty.Fallback || empty.FallbackReason != "no-files" {
		t.Errorf("empty files result = fallback %v, reason %q", empty.Fallback, empty.FallbackReason)
	}
	if len(empty.AffectedProjects) != len(g.Projects) {
		t.Errorf("empty fallback projects = %d, want %d", len(empty.AffectedProjects), len(g.Projects))
	}

	unresolved := cleanGraph()
	unresolved.Unresolved = []UnresolvedReference{{Project: "Core", Reference: "../Missing/Missing.csproj", Reason: "target not found"}}
	r := ComputeAffected(unresolved, []string{"src/Core/Core.cs"})
	if !r.Fallback || r.FallbackReason != "graph-has-unresolved-references" {
		t.Errorf("unresolved fallback = %v %q", r.Fallback, r.FallbackReason)
	}
	conservative := cleanGraph()
	conservative.Conservative = true
	r = ComputeAffected(conservative, []string{"src/Core/Core.cs"})
	if !r.Fallback || r.FallbackReason != "graph-has-unresolved-references" {
		t.Errorf("conservative fallback = %v %q", r.Fallback, r.FallbackReason)
	}
}

func TestAffectedMalformedGraphUsesRepoFallback(t *testing.T) {
	root := fixtureRoot(t)
	bad := filepath.Join(t.TempDir(), "project-graph.json")
	if err := os.WriteFile(bad, []byte("{not json"), 0o644); err != nil {
		t.Fatalf("write bad graph: %v", err)
	}
	r, err := RunAffected(bad, root, []string{"src/A/File.cs"})
	if err != nil {
		t.Fatalf("RunAffected: %v", err)
	}
	if !r.Fallback || !strings.Contains(r.FallbackReason, "graph-unparseable") {
		t.Errorf("malformed graph fallback = %v %q", r.Fallback, r.FallbackReason)
	}
	if len(r.AffectedProjects) != 8 {
		t.Errorf("fallback projects = %d, want 8", len(r.AffectedProjects))
	}
	if len(r.AffectedTests) != 3 {
		t.Errorf("fallback tests = %d, want 3", len(r.AffectedTests))
	}
}

func TestWriteStatsSummary(t *testing.T) {
	g := cleanGraph()
	var buf strings.Builder
	WriteStats(&buf, g, 3)
	out := buf.String()
	for _, want := range []string{
		"Projects: 9 (solution rows: 9)",
		"Tests: 3",
		"Top fan-in",
		"Top fan-out",
		"Test mapping:",
		"Core.Tests -> Core",
		"App.Tests -> App",
	} {
		if !strings.Contains(out, want) {
			t.Errorf("stats output missing %q:\n%s", want, out)
		}
	}
}
