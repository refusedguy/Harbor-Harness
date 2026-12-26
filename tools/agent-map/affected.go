package main

import (
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strings"
)

type FileMapping struct {
	File    string `json:"file"`
	Project string `json:"project"`
	Path    string `json:"path"`
	Reason  string `json:"reason"`
}

type AffectedProject struct {
	Name   string `json:"name"`
	Path   string `json:"path"`
	Dir    string `json:"dir"`
	IsTest bool   `json:"isTest"`
	Reason string `json:"reason"`
}

type AffectedTest struct {
	Name       string   `json:"name"`
	Path       string   `json:"path"`
	References []string `json:"references"`
	Reason     string   `json:"reason"`
}

type AffectedResult struct {
	Version          int               `json:"version"`
	GeneratedFrom    string            `json:"generatedFrom"`
	Fallback         bool              `json:"fallback"`
	FallbackReason   string            `json:"fallbackReason,omitempty"`
	Files            []FileMapping     `json:"files"`
	AffectedProjects []AffectedProject `json:"affectedProjects"`
	AffectedTests    []AffectedTest    `json:"affectedTests"`
}

func LoadGraph(path string) (*Graph, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("read graph: %w", err)
	}
	var g Graph
	if err := json.Unmarshal(data, &g); err != nil {
		return nil, fmt.Errorf("decode graph JSON: %w", err)
	}
	return &g, nil
}

func ComputeAffected(g *Graph, files []string) AffectedResult {
	normalized := normalizeFiles(files)
	if len(normalized) == 0 {
		return fallbackAll(g, "no-files", nil)
	}
	if g.Version != graphVersion {
		return fallbackAll(g, fmt.Sprintf("unsupported-graph-version:%d", g.Version), normalized)
	}
	if len(g.Unresolved) > 0 || g.Conservative {
		return fallbackAll(g, "graph-has-unresolved-references", normalized)
	}
	if len(g.Projects) == 0 {
		return fallbackAll(g, "graph-has-no-projects", normalized)
	}
	invalid := false
	for _, p := range g.Projects {
		if p.Name == "" || p.Path == "" || p.Dir == "" {
			invalid = true
			break
		}
	}
	if invalid {
		return fallbackAll(g, "graph-has-invalid-project", normalized)
	}

	byName := map[string]Project{}
	for _, p := range g.Projects {
		byName[p.Name] = p
	}

	mappings := make([]FileMapping, 0, len(normalized))
	ownerFiles := map[string][]string{}
	var unknown []string
	for _, file := range normalized {
		owner, ok := mapFileToProject(file, g.Projects)
		if !ok {
			unknown = append(unknown, file)
			mappings = append(mappings, FileMapping{File: file, Reason: "unknown-file"})
			continue
		}
		p := byName[owner]
		ownerFiles[owner] = append(ownerFiles[owner], file)
		mappings = append(mappings, FileMapping{
			File:    file,
			Project: p.Name,
			Path:    p.Path,
			Reason:  "owner",
		})
	}
	if len(unknown) > 0 {
		reason := "unknown-file: " + strings.Join(unknown, ", ")
		return fallbackAllWithFiles(g, reason, mappings)
	}

	referrers := map[string][]string{}
	for _, p := range g.Projects {
		for _, ref := range p.References {
			referrers[ref] = append(referrers[ref], p.Name)
		}
	}
	for name := range referrers {
		sort.Strings(referrers[name])
	}

	type found struct {
		reason string
		origin string
	}
	affected := map[string]found{}
	var queue []string
	owners := make([]string, 0, len(ownerFiles))
	for owner := range ownerFiles {
		owners = append(owners, owner)
	}
	sort.Strings(owners)
	for _, owner := range owners {
		filesForOwner := ownerFiles[owner]
		sort.Strings(filesForOwner)
		affected[owner] = found{
			reason: "changed file: " + strings.Join(filesForOwner, ", "),
			origin: owner,
		}
		queue = append(queue, owner)
	}
	for head := 0; head < len(queue); head++ {
		current := queue[head]
		curIndeed := affected[current]
		for _, dep := range referrers[current] {
			if _, ok := affected[dep]; ok {
				continue
			}
			reason := "references " + current
			if curIndeed.origin != current {
				reason = "transitively references " + curIndeed.origin + " via " + current
			}
			affected[dep] = found{reason: reason, origin: curIndeed.origin}
			queue = append(queue, dep)
		}
	}

	projectNames := make([]string, 0, len(affected))
	for name := range affected {
		projectNames = append(projectNames, name)
	}
	sort.Strings(projectNames)
	out := AffectedResult{
		Version:          g.Version,
		GeneratedFrom:    g.GeneratedFrom,
		Fallback:         false,
		Files:            mappings,
		AffectedProjects: make([]AffectedProject, 0, len(projectNames)),
		AffectedTests:    make([]AffectedTest, 0),
	}
	for _, name := range projectNames {
		p, ok := byName[name]
		if !ok {
			continue
		}
		out.AffectedProjects = append(out.AffectedProjects, AffectedProject{
			Name:   p.Name,
			Path:   p.Path,
			Dir:    p.Dir,
			IsTest: p.IsTest,
			Reason: affected[name].reason,
		})
	}
	for _, t := range g.Tests {
		entry, ok := affected[t.Name]
		if !ok {
			continue
		}
		refs := append([]string(nil), t.References...)
		out.AffectedTests = append(out.AffectedTests, AffectedTest{
			Name:       t.Name,
			Path:       t.Path,
			References: refs,
			Reason:     entry.reason,
		})
	}
	sort.Slice(out.AffectedProjects, func(i, j int) bool {
		return out.AffectedProjects[i].Name < out.AffectedProjects[j].Name
	})
	sort.Slice(out.AffectedTests, func(i, j int) bool {
		return out.AffectedTests[i].Name < out.AffectedTests[j].Name
	})
	return out
}

func mapFileToProject(file string, projects []Project) (string, bool) {
	bestName := ""
	bestLen := -1
	for _, p := range projects {
		dir := normalizeRel(p.Dir)
		if dir == "" {
			continue
		}
		if file == dir || strings.HasPrefix(file, dir+"/") {
			if len(dir) > bestLen || (len(dir) == bestLen && p.Name < bestName) {
				bestLen = len(dir)
				bestName = p.Name
			}
		}
	}
	if bestName == "" {
		return "", false
	}
	return bestName, true
}

func normalizeFiles(files []string) []string {
	seen := map[string]bool{}
	var out []string
	for _, f := range files {
		f = strings.TrimSpace(f)
		if f == "" {
			continue
		}
		norm := normalizeRel(f)
		if norm == "" || seen[norm] {
			continue
		}
		seen[norm] = true
		out = append(out, norm)
	}
	sort.Strings(out)
	return out
}

func fallbackAll(g *Graph, reason string, files []string) AffectedResult {
	mappings := make([]FileMapping, 0, len(files))
	for _, f := range files {
		mappings = append(mappings, FileMapping{File: f, Reason: "fallback"})
	}
	return fallbackAllWithFiles(g, reason, mappings)
}

func fallbackAllWithFiles(g *Graph, reason string, mappings []FileMapping) AffectedResult {
	out := AffectedResult{
		Version:          g.Version,
		GeneratedFrom:    g.GeneratedFrom,
		Fallback:         true,
		FallbackReason:   reason,
		Files:            mappings,
		AffectedProjects: make([]AffectedProject, 0, len(g.Projects)),
		AffectedTests:    make([]AffectedTest, 0, len(g.Tests)),
	}
	if out.Files == nil {
		out.Files = []FileMapping{}
	}
	if out.Version == 0 {
		out.Version = graphVersion
	}
	projects := append([]Project(nil), g.Projects...)
	sort.Slice(projects, func(i, j int) bool { return projects[i].Name < projects[j].Name })
	for _, p := range projects {
		out.AffectedProjects = append(out.AffectedProjects, AffectedProject{
			Name:   p.Name,
			Path:   p.Path,
			Dir:    p.Dir,
			IsTest: p.IsTest,
			Reason: "fallback: " + reason,
		})
	}
	tests := append([]TestProject(nil), g.Tests...)
	sort.Slice(tests, func(i, j int) bool { return tests[i].Name < tests[j].Name })
	for _, t := range tests {
		refs := append([]string(nil), t.References...)
		out.AffectedTests = append(out.AffectedTests, AffectedTest{
			Name:       t.Name,
			Path:       t.Path,
			References: refs,
			Reason:     "fallback: " + reason,
		})
	}
	return out
}

func RunAffected(graphPath, repo string, files []string) (AffectedResult, error) {
	g, err := LoadGraph(graphPath)
	if err != nil {
		if repo != "" {
			if rg, gerr := Generate(repo); gerr == nil {
				return fallbackAll(rg, "graph-unparseable: "+err.Error(), normalizeFiles(files)), nil
			}
		}
		return AffectedResult{}, fmt.Errorf("load graph %s: %w", graphPath, err)
	}
	if g.Version != graphVersion {
		if repo != "" {
			if rg, gerr := Generate(repo); gerr == nil {
				return fallbackAll(rg, fmt.Sprintf("unsupported-graph-version:%d", g.Version), normalizeFiles(files)), nil
			}
		}
		return ComputeAffected(g, files), nil
	}
	if len(g.Projects) == 0 || graphHasInvalidProject(g) {
		if repo != "" {
			if rg, gerr := Generate(repo); gerr == nil {
				return fallbackAll(rg, "graph-unparseable: missing project fields", normalizeFiles(files)), nil
			}
		}
	}
	return ComputeAffected(g, files), nil
}

func graphHasInvalidProject(g *Graph) bool {
	for _, p := range g.Projects {
		if p.Name == "" || p.Path == "" || p.Dir == "" {
			return true
		}
	}
	return false
}

func WriteAffectedJSON(w *os.File, result AffectedResult) error {
	data, err := marshalJSON(result)
	if err != nil {
		return err
	}
	_, err = w.Write(data)
	return err
}
