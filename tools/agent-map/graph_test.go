package main

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeTree(t *testing.T, files map[string]string) string {
	t.Helper()
	root := t.TempDir()
	for rel, body := range files {
		full := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatalf("mkdir %s: %v", rel, err)
		}
		if err := os.WriteFile(full, []byte(body), 0o644); err != nil {
			t.Fatalf("write %s: %v", rel, err)
		}
	}
	return root
}

func fixtureRoot(t *testing.T) string {
	t.Helper()
	return writeTree(t, map[string]string{
		"Harbor.slnx": `<Solution>
  <Folder Name="/src/">
    <Project Path="src/A/A.csproj"/>
    <Project Path="src/B/B.csproj"/>
    <Project Path="src/C/C.csproj"/>
  </Folder>
  <Folder Name="/tests/">
    <Project Path="tests/A.Tests/A.Tests.csproj"/>
    <Project Path="tests/Helpers/Helpers.csproj"/>
  </Folder>
  <Folder Name="/tools/">
    <Project Path="tools/Tool/Tool.csproj"/>
    <Project Path="tools/TestTool/TestTool.csproj"/>
  </Folder>
</Solution>
`,
		"src/Directory.Build.props": `<Project>
  <ItemGroup>
    <ProjectReference Include="$(MSBuildThisFileDirectory)../src/Gen/Gen.csproj"
                      Condition="'$(MSBuildProjectName)' != 'Gen'" />
  </ItemGroup>
</Project>
`,
		"src/A/A.csproj": `<Project Sdk="Microsoft.NET.Sdk">
  <!-- <ProjectReference Include="../Ghost/Ghost.csproj" /> -->
</Project>
`,
		"src/B/B.csproj": `<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\A\A.csproj"/>
    <ProjectReference Include="..\C\C.csproj"/>
    <ProjectReference Include="..\Missing\Missing.csproj"/>
  </ItemGroup>
</Project>
`,
		"src/C/C.csproj": `<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\B\B.csproj"/>
    <ProjectReference Include="$(UnknownMacro)/X/X.csproj"/>
  </ItemGroup>
</Project>
`,
		"src/Gen/Gen.csproj":             `<Project Sdk="Microsoft.NET.Sdk"></Project>`,
		"tests/A.Tests/A.Tests.csproj":   `<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="..\..\src\A\A.csproj"/></ItemGroup></Project>`,
		"tests/Helpers/Helpers.csproj":   `<Project Sdk="Microsoft.NET.Sdk"></Project>`,
		"tools/Tool/Tool.csproj":         `<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="..\..\src\A\A.csproj"/></ItemGroup></Project>`,
		"tools/TestTool/TestTool.csproj": `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="..\..\src\A\A.csproj"/></ItemGroup></Project>`,
	})
}

func TestGenerateFixture(t *testing.T) {
	root := fixtureRoot(t)
	g, err := Generate(root)
	if err != nil {
		t.Fatalf("Generate: %v", err)
	}
	if g.Version != 1 {
		t.Fatalf("version = %d, want 1", g.Version)
	}
	if g.Stats.SolutionProjects != 7 {
		t.Errorf("solution projects = %d, want 7", g.Stats.SolutionProjects)
	}
	if len(g.Projects) != 8 {
		t.Fatalf("projects = %d, want 8 (7 solution rows + referenced Gen): %+v", len(g.Projects), g.Projects)
	}
	// The solution rows are sorted again after the reference closure adds Gen.
	if g.Stats.Projects != 8 {
		t.Errorf("stats projects = %d, want 8", g.Stats.Projects)
	}
	if len(g.Tests) != 3 {
		t.Fatalf("tests = %d, want 3 (A.Tests, Helpers, TestTool): %+v", len(g.Tests), g.Tests)
	}
	if !g.Conservative {
		t.Errorf("Conservative = false, want true because of unresolved references")
	}
	if len(g.Unresolved) != 2 {
		t.Fatalf("unresolved = %d, want 2: %+v", len(g.Unresolved), g.Unresolved)
	}
	if len(g.Conditional) != 4 {
		t.Fatalf("conditional = %d, want 4: %+v", len(g.Conditional), g.Conditional)
	}

	byName := map[string]Project{}
	for _, p := range g.Projects {
		if _, dup := byName[p.Name]; dup {
			t.Errorf("duplicate project %s", p.Name)
		}
		byName[p.Name] = p
	}
	for i := 1; i < len(g.Projects); i++ {
		if g.Projects[i-1].Name > g.Projects[i].Name {
			t.Errorf("projects not sorted: %s before %s", g.Projects[i-1].Name, g.Projects[i].Name)
		}
	}
	for _, p := range g.Projects {
		if !sortedStrings(p.References) {
			t.Errorf("%s references not sorted: %v", p.Name, p.References)
		}
		if p.FanOut != len(p.References) {
			t.Errorf("%s fanOut = %d, want %d", p.Name, p.FanOut, len(p.References))
		}
	}
	checkRefs := func(name string, want ...string) {
		t.Helper()
		got := byName[name].References
		if strings.Join(got, ",") != strings.Join(want, ",") {
			t.Errorf("%s references = %v, want %v", name, got, want)
		}
	}
	checkRefs("A", "Gen")
	checkRefs("B", "A", "C", "Gen")
	checkRefs("C", "B", "Gen")
	checkRefs("Gen")
	checkRefs("A.Tests", "A")
	checkRefs("TestTool", "A")
	if got := byName["A"].FanIn; got != 4 {
		t.Errorf("A fanIn = %d, want 4 (B, A.Tests, Tool, TestTool)", got)
	}
	if got := byName["Gen"].FanIn; got != 3 {
		t.Errorf("Gen fanIn = %d, want 3 (A, B, C)", got)
	}
	if !byName["A.Tests"].IsTest || !byName["Helpers"].IsTest || !byName["TestTool"].IsTest {
		t.Errorf("expected tests classified by tests/ path or IsTestProject=true")
	}
	if byName["Tool"].IsTest {
		t.Errorf("Tool should not be a test project")
	}
	if _, exists := byName["Ghost"]; exists {
		t.Errorf("commented-out ProjectReference was parsed")
	}

	// Deterministic output: regenerate and compare both files byte for byte.
	out1 := filepath.Join(t.TempDir(), "out1")
	out2 := filepath.Join(t.TempDir(), "out2")
	g2, err := Generate(root)
	if err != nil {
		t.Fatalf("Generate second time: %v", err)
	}
	if err := WriteOutputs(g, out1); err != nil {
		t.Fatalf("WriteOutputs 1: %v", err)
	}
	if err := WriteOutputs(g2, out2); err != nil {
		t.Fatalf("WriteOutputs 2: %v", err)
	}
	for _, name := range []string{"project-graph.json", "test-projects.json"} {
		a, err := os.ReadFile(filepath.Join(out1, name))
		if err != nil {
			t.Fatalf("read %s 1: %v", name, err)
		}
		b, err := os.ReadFile(filepath.Join(out2, name))
		if err != nil {
			t.Fatalf("read %s 2: %v", name, err)
		}
		if !bytes.Equal(a, b) {
			t.Errorf("%s is not deterministic", name)
		}
	}
	data, err := os.ReadFile(filepath.Join(out1, "project-graph.json"))
	if err != nil {
		t.Fatalf("read project-graph.json: %v", err)
	}
	var decoded Graph
	if err := json.Unmarshal(data, &decoded); err != nil {
		t.Fatalf("decode project-graph.json: %v", err)
	}
	if decoded.Stats.SolutionProjects != 7 || decoded.Stats.Projects != 8 || decoded.Stats.Tests != 3 {
		t.Errorf("unexpected decoded stats: %+v", decoded.Stats)
	}
	testsData, err := os.ReadFile(filepath.Join(out1, "test-projects.json"))
	if err != nil {
		t.Fatalf("read test-projects.json: %v", err)
	}
	var td TestProjectsDoc
	if err := json.Unmarshal(testsData, &td); err != nil {
		t.Fatalf("decode test-projects.json: %v", err)
	}
	if td.Version != 1 || len(td.Tests) != 3 {
		t.Errorf("unexpected test-projects.json: %+v", td)
	}
}

func TestGenerateSkipsContribWithoutForcingFallback(t *testing.T) {
	root := writeTree(t, map[string]string{
		"Harbor.slnx": `<Solution>
  <Project Path="src/A/A.csproj"/>
  <Project Path="tests/A.Tests/A.Tests.csproj"/>
</Solution>
`,
		"src/A/A.csproj": `<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup Condition="'$(HarborWithSpectreTui)' == 'true'">
    <ProjectReference Include="..\..\contrib\tui\Spectre\Spectre.csproj"/>
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Core\Core.csproj"/>
  </ItemGroup>
</Project>
`,
		"src/Core/Core.csproj":               `<Project Sdk="Microsoft.NET.Sdk"></Project>`,
		"contrib/tui/Spectre/Spectre.csproj": `<Project Sdk="Microsoft.NET.Sdk"></Project>`,
		"tests/A.Tests/A.Tests.csproj":       `<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="..\..\src\A\A.csproj"/></ItemGroup></Project>`,
	})
	g, err := Generate(root)
	if err != nil {
		t.Fatalf("Generate: %v", err)
	}
	if len(g.Projects) != 3 {
		t.Fatalf("projects = %d, want 3 (A, Core, A.Tests)", len(g.Projects))
	}
	if len(g.Unresolved) != 0 || g.Conservative {
		t.Errorf("contrib skip should not be unresolved: %+v conservative=%v", g.Unresolved, g.Conservative)
	}
	if len(g.SkippedContrib) != 1 || g.SkippedContrib[0].Project != "A" || g.SkippedContrib[0].Condition == "" {
		t.Errorf("skippedContrib = %+v", g.SkippedContrib)
	}
	r := ComputeAffected(g, []string{"src/A/File.cs"})
	if r.Fallback {
		t.Fatalf("unexpected fallback: %s", r.FallbackReason)
	}
	if got := affectedNames(r); got != "A,A.Tests" {
		t.Errorf("affected = %s, want A,A.Tests", got)
	}
}

func TestMacroExpansionAndCondition(t *testing.T) {
	got, missing := expandMacros("$(MSBuildThisFileDirectory)../src/$(Name)/A.csproj", map[string]string{
		"msbuildthisfiledirectory": "/repo/src/",
		"name":                     "A",
	})
	if len(missing) != 0 || got != "/repo/src/../src/A/A.csproj" {
		t.Errorf("expandMacros = %q, missing %v", got, missing)
	}
	_, missing = expandMacros("$(Unknown)/A.csproj", map[string]string{})
	if len(missing) != 1 || missing[0] != "Unknown" {
		t.Errorf("missing macros = %v, want [Unknown]", missing)
	}
	if val, ok := evalSimpleCondition("'A' != 'B'"); !ok || !val {
		t.Errorf("evalSimpleCondition != failed: %v %v", val, ok)
	}
	if val, ok := evalSimpleCondition("'A' == 'B'"); !ok || val {
		t.Errorf("evalSimpleCondition == failed: %v %v", val, ok)
	}
	if _, ok := evalSimpleCondition("$(X.StartsWith('A'))"); ok {
		t.Errorf("unsupported condition should be unknown")
	}
}

func sortedStrings(in []string) bool {
	for i := 1; i < len(in); i++ {
		if in[i-1] > in[i] {
			return false
		}
	}
	return true
}
