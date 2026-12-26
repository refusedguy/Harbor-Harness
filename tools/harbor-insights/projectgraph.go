package main

import (
	"encoding/json"
	"fmt"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
)

const supportedGraphVersion = 1

type GraphProject struct {
	Name       string   `json:"name"`
	Path       string   `json:"path"`
	Dir        string   `json:"dir"`
	References []string `json:"references"`
	IsTest     bool     `json:"isTest"`
	FanIn      int      `json:"fanIn"`
	FanOut     int      `json:"fanOut"`
}

type GraphTest struct {
	Name       string   `json:"name"`
	Path       string   `json:"path"`
	References []string `json:"references"`
}

type ProjectGraph struct {
	Version       int               `json:"version"`
	GeneratedFrom string            `json:"generatedFrom"`
	Projects      []GraphProject    `json:"projects"`
	Tests         []GraphTest       `json:"tests"`
	Conservative  bool              `json:"conservative"`
	Unresolved    []json.RawMessage `json:"unresolved"`
	Conditional   []json.RawMessage `json:"conditional"`
}

type FileMapping struct {
	File    string `json:"file"`
	Project string `json:"project,omitempty"`
	Path    string `json:"path,omitempty"`
	Dir     string `json:"dir,omitempty"`
	Reason  string `json:"reason"`
}

type AffectedProject struct {
	Name   string `json:"name"`
	Path   string `json:"path,omitempty"`
	Dir    string `json:"dir,omitempty"`
	IsTest bool   `json:"isTest"`
	Reason string `json:"reason,omitempty"`
}

type AffectedTest struct {
	Name       string   `json:"name"`
	Path       string   `json:"path,omitempty"`
	References []string `json:"references"`
	Reason     string   `json:"reason,omitempty"`
}

type AffectedCounts struct {
	InputFiles int `json:"inputFiles"`
	Projects   int `json:"projects"`
	Tests      int `json:"tests"`
}

type AffectedResult struct {
	Graph                 string            `json:"graph"`
	Version               int               `json:"version"`
	GeneratedFrom         string            `json:"generatedFrom,omitempty"`
	Fallback              bool              `json:"fallback"`
	FallbackReason        string            `json:"fallbackReason,omitempty"`
	Files                 []FileMapping     `json:"files"`
	AffectedProjects      []AffectedProject `json:"affectedProjects"`
	AffectedTests         []AffectedTest    `json:"affectedTests"`
	AffectedProjectsTotal int               `json:"affectedProjectsTotal"`
	AffectedTestsTotal    int               `json:"affectedTestsTotal"`
	FilesTotal            int               `json:"filesTotal"`
	Truncated             bool              `json:"truncated,omitempty"`
	HasMore               bool              `json:"hasMore,omitempty"`
	Counts                AffectedCounts    `json:"counts"`
	Notes                 []string          `json:"notes,omitempty"`
}

func defaultProjectGraphPath() string {
	dir, err := os.UserCacheDir()
	if err != nil || dir == "" {
		dir = filepath.Join(".cache")
	}
	return filepath.Join(dir, "harbor-insights", "project-graph.json")
}

// resolveGraphPath follows tool argument, CLI flag, HARBOR_PROJECT_GRAPH, then
// the default cache path.
func resolveGraphPath(toolArg, cliFlag string) string {
	if strings.TrimSpace(toolArg) != "" {
		return expandHome(strings.TrimSpace(toolArg))
	}
	if strings.TrimSpace(cliFlag) != "" {
		return expandHome(strings.TrimSpace(cliFlag))
	}
	if env := strings.TrimSpace(os.Getenv("HARBOR_PROJECT_GRAPH")); env != "" {
		return expandHome(env)
	}
	return defaultProjectGraphPath()
}

func expandHome(p string) string {
	if p == "~" || strings.HasPrefix(p, "~/") {
		if home, err := os.UserHomeDir(); err == nil && home != "" {
			if p == "~" {
				return home
			}
			return filepath.Join(home, p[2:])
		}
	}
	return p
}

func graphDownloadInstructions(graphPath string) string {
	return fmt.Sprintf(`Project graph artifact not found at %s.

The graph is produced by the agent-map workflow on dev and uploaded as the
project-graph artifact. Download the latest successful dev artifact:

  gh run list --repo refusedguy/Harbor-Harness --workflow agent-map.yml --branch dev --status success --limit 1 --json databaseId,headSha,createdAt
  gh run download <databaseId> --repo refusedguy/Harbor-Harness --name project-graph --dir ~/.cache/harbor-insights
  export HARBOR_PROJECT_GRAPH=$HOME/.cache/harbor-insights/project-graph.json

Alternatively pass a path with the graph argument or --graph, or set
HARBOR_PROJECT_GRAPH. Expected schema: version, generatedFrom, projects[]
(name, path, dir, references, isTest, fanIn, fanOut), tests[]
(name, path, references).`, graphPath)
}

func loadProjectGraph(graphPath string) (*ProjectGraph, error) {
	data, err := os.ReadFile(graphPath)
	if err != nil {
		if os.IsNotExist(err) {
			return nil, fmt.Errorf("%s", graphDownloadInstructions(graphPath))
		}
		return nil, fmt.Errorf("read project graph %s: %w", graphPath, err)
	}
	var g ProjectGraph
	if err := json.Unmarshal(data, &g); err != nil {
		return nil, fmt.Errorf("decode project graph %s: %w", graphPath, err)
	}
	return &g, nil
}

func normalizeRelPath(p string) string {
	s := strings.TrimSpace(strings.ReplaceAll(p, "\\", "/"))
	if s == "" {
		return ""
	}
	s = path.Clean(s)
	for strings.HasPrefix(s, "./") {
		s = strings.TrimPrefix(s, "./")
	}
	if s == "." {
		return ""
	}
	return s
}

func normalizeInputFiles(files []string) []string {
	seen := map[string]bool{}
	out := make([]string, 0, len(files))
	for _, f := range files {
		f = strings.TrimSpace(f)
		if f == "" {
			continue
		}
		norm := strings.ReplaceAll(f, "\\", "/")
		norm = path.Clean(norm)
		if norm == "." || norm == "" {
			continue
		}
		if !strings.HasPrefix(norm, "/") {
			for strings.HasPrefix(norm, "./") {
				norm = strings.TrimPrefix(norm, "./")
			}
		}
		if seen[norm] {
			continue
		}
		seen[norm] = true
		out = append(out, norm)
	}
	sort.Strings(out)
	return out
}

// mapFileToProject picks the project with the longest matching directory.
// Absolute paths are matched by directory suffix as well, so copied paths work.
func mapFileToProject(file string, projects []GraphProject) (GraphProject, bool) {
	bestName := ""
	bestLen := -1
	var best GraphProject
	for _, p := range projects {
		dir := normalizeRelPath(p.Dir)
		if dir == "" {
			dir = normalizeRelPath(path.Dir(normalizeRelPath(p.Path)))
		}
		if dir == "" {
			continue
		}
		match := false
		if file == dir || strings.HasPrefix(file, dir+"/") {
			match = true
		} else if strings.HasPrefix(file, "/") {
			if strings.HasSuffix(file, "/"+dir) || strings.Contains(file, "/"+dir+"/") {
				match = true
			}
		}
		if !match {
			continue
		}
		if len(dir) > bestLen || (len(dir) == bestLen && (bestName == "" || p.Name < bestName)) {
			bestLen = len(dir)
			bestName = p.Name
			best = p
		}
	}
	if bestName == "" {
		return GraphProject{}, false
	}
	return best, true
}

func projectAliasIndex(projects []GraphProject) map[string]string {
	index := map[string]string{}
	for _, p := range projects {
		if p.Name != "" {
			index[strings.ToLower(p.Name)] = p.Name
		}
		if p.Path != "" {
			norm := normalizeRelPath(p.Path)
			index[strings.ToLower(norm)] = p.Name
			index[strings.ToLower(path.Base(norm))] = p.Name
			index[strings.ToLower(strings.TrimSuffix(path.Base(norm), path.Ext(norm)))] = p.Name
		}
		if p.Dir != "" {
			norm := normalizeRelPath(p.Dir)
			index[strings.ToLower(norm)] = p.Name
			index[strings.ToLower(path.Base(norm))] = p.Name
		}
	}
	return index
}

func resolveRef(ref string, index map[string]string, names map[string]bool) (string, bool) {
	r := strings.TrimSpace(ref)
	if r == "" {
		return "", false
	}
	if names[r] {
		return r, true
	}
	if name, ok := index[strings.ToLower(r)]; ok {
		return name, true
	}
	norm := normalizeRelPath(r)
	if name, ok := index[strings.ToLower(norm)]; ok {
		return name, true
	}
	if name, ok := index[strings.ToLower(strings.TrimSuffix(path.Base(norm), path.Ext(norm)))]; ok {
		return name, true
	}
	return "", false
}

const (
	defaultAffectedLimit = 50
	maxAffectedLimit     = 500
)

func capAffectedResult(res AffectedResult, limit int) AffectedResult {
	if limit <= 0 {
		limit = defaultAffectedLimit
	}
	if limit > maxAffectedLimit {
		limit = maxAffectedLimit
	}
	res.FilesTotal = len(res.Files)
	res.AffectedProjectsTotal = len(res.AffectedProjects)
	res.AffectedTestsTotal = len(res.AffectedTests)
	truncated := false
	if len(res.Files) > limit {
		res.Files = res.Files[:limit]
		truncated = true
	}
	if len(res.AffectedProjects) > limit {
		res.AffectedProjects = res.AffectedProjects[:limit]
		truncated = true
	}
	if len(res.AffectedTests) > limit {
		res.AffectedTests = res.AffectedTests[:limit]
		truncated = true
	}
	res.Truncated = truncated
	res.HasMore = truncated
	if truncated {
		res.Notes = append(res.Notes, fmt.Sprintf("result lists capped at %d items; raise limit for more", limit))
	}
	return res
}

func computeAffected(g *ProjectGraph, graphPath string, files []string) AffectedResult {
	normalized := normalizeInputFiles(files)
	if g == nil {
		return AffectedResult{Graph: graphPath, Fallback: true, FallbackReason: "graph-missing", Files: []FileMapping{}, AffectedProjects: []AffectedProject{}, AffectedTests: []AffectedTest{}}
	}
	if len(normalized) == 0 {
		return fallbackAllAffected(g, graphPath, "no-files", nil)
	}
	if g.Version != 0 && g.Version != supportedGraphVersion {
		return fallbackAllAffected(g, graphPath, fmt.Sprintf("unsupported-graph-version:%d", g.Version), normalized)
	}
	if g.Conservative || len(g.Unresolved) > 0 {
		return fallbackAllAffected(g, graphPath, "graph-has-unresolved-references", normalized)
	}
	if len(g.Projects) == 0 && len(g.Tests) == 0 {
		return fallbackAllAffected(g, graphPath, "graph-has-no-projects", normalized)
	}

	nodeNames := map[string]bool{}
	nodePath := map[string]string{}
	nodeDir := map[string]string{}
	isTest := map[string]bool{}
	refsByNode := map[string][]string{}
	var invalid string
	for _, p := range g.Projects {
		if p.Name == "" || (p.Dir == "" && p.Path == "") {
			invalid = "graph-has-invalid-project"
			break
		}
		if nodeNames[p.Name] {
			invalid = "graph-has-duplicate-project:" + p.Name
			break
		}
		nodeNames[p.Name] = true
		nodePath[p.Name] = p.Path
		nodeDir[p.Name] = p.Dir
		isTest[p.Name] = p.IsTest
		refsByNode[p.Name] = append([]string(nil), p.References...)
	}
	if invalid != "" {
		return fallbackAllAffected(g, graphPath, invalid, normalized)
	}
	for _, t := range g.Tests {
		if t.Name == "" || (t.Path == "" && nodePath[t.Name] == "") {
			invalid = "graph-has-invalid-test"
			break
		}
		if existing, ok := refsByNode[t.Name]; ok {
			if len(existing) == 0 {
				refsByNode[t.Name] = append([]string(nil), t.References...)
			}
			if len(t.References) > len(existing) {
				refsByNode[t.Name] = append([]string(nil), t.References...)
			}
		} else {
			nodeNames[t.Name] = true
			nodePath[t.Name] = t.Path
			nodeDir[t.Name] = normalizeRelPath(path.Dir(normalizeRelPath(t.Path)))
			refsByNode[t.Name] = append([]string(nil), t.References...)
		}
		if nodePath[t.Name] == "" {
			nodePath[t.Name] = t.Path
		}
		isTest[t.Name] = true
	}
	if invalid != "" {
		return fallbackAllAffected(g, graphPath, invalid, normalized)
	}

	index := projectAliasIndex(g.Projects)
	// Add test aliases too, so test references that use paths resolve.
	for _, t := range g.Tests {
		if t.Path == "" {
			continue
		}
		norm := normalizeRelPath(t.Path)
		lower := strings.ToLower(norm)
		if _, ok := index[lower]; !ok {
			index[lower] = t.Name
		}
		base := strings.ToLower(path.Base(norm))
		if _, ok := index[base]; !ok {
			index[base] = t.Name
		}
	}
	resolvedRefs := map[string][]string{}
	for name, refs := range refsByNode {
		for _, ref := range refs {
			if strings.TrimSpace(ref) == "" {
				continue
			}
			target, ok := resolveRef(ref, index, nodeNames)
			if !ok {
				return fallbackAllAffected(g, graphPath, fmt.Sprintf("graph-has-unknown-reference:%s->%s", name, ref), normalized)
			}
			if target == name {
				continue
			}
			resolvedRefs[name] = append(resolvedRefs[name], target)
		}
	}

	mappings := make([]FileMapping, 0, len(normalized))
	ownerFiles := map[string][]string{}
	var unknown []string
	for _, file := range normalized {
		p, ok := mapFileToProject(file, g.Projects)
		if !ok {
			// A test project listed only in tests[] can still own files.
			bestName := ""
			bestLen := -1
			for name, dir := range nodeDir {
				if dir == "" || !isTest[name] {
					continue
				}
				if file == dir || strings.HasPrefix(file, dir+"/") {
					if len(dir) > bestLen || (len(dir) == bestLen && name < bestName) {
						bestLen = len(dir)
						bestName = name
					}
				}
			}
			if bestName != "" {
				ownerFiles[bestName] = append(ownerFiles[bestName], file)
				mappings = append(mappings, FileMapping{File: file, Project: bestName, Path: nodePath[bestName], Dir: nodeDir[bestName], Reason: "owner"})
				continue
			}
			unknown = append(unknown, file)
			mappings = append(mappings, FileMapping{File: file, Reason: "unknown-file"})
			continue
		}
		ownerFiles[p.Name] = append(ownerFiles[p.Name], file)
		mappings = append(mappings, FileMapping{File: file, Project: p.Name, Path: p.Path, Dir: p.Dir, Reason: "owner"})
	}
	if len(unknown) > 0 {
		return fallbackAllAffectedWithMappings(g, graphPath, "unknown-file: "+strings.Join(unknown, ", "), mappings)
	}

	referrers := map[string][]string{}
	for name, refs := range resolvedRefs {
		for _, target := range refs {
			referrers[target] = append(referrers[target], name)
		}
	}
	for target := range referrers {
		sort.Strings(referrers[target])
	}

	type found struct {
		reason string
		origin string
	}
	affected := map[string]found{}
	queue := make([]string, 0, len(ownerFiles))
	owners := make([]string, 0, len(ownerFiles))
	for owner := range ownerFiles {
		owners = append(owners, owner)
	}
	sort.Strings(owners)
	for _, owner := range owners {
		filesForOwner := append([]string(nil), ownerFiles[owner]...)
		sort.Strings(filesForOwner)
		affected[owner] = found{reason: "changed file: " + strings.Join(filesForOwner, ", "), origin: owner}
		queue = append(queue, owner)
	}
	for head := 0; head < len(queue); head++ {
		current := queue[head]
		cur := affected[current]
		for _, dep := range referrers[current] {
			if _, ok := affected[dep]; ok {
				continue
			}
			reason := "references " + current
			if cur.origin != current {
				reason = "transitively references " + cur.origin + " via " + current
			}
			affected[dep] = found{reason: reason, origin: cur.origin}
			queue = append(queue, dep)
		}
	}

	names := make([]string, 0, len(affected))
	for name := range affected {
		names = append(names, name)
	}
	sort.Strings(names)
	out := AffectedResult{
		Graph:            graphPath,
		Version:          g.Version,
		GeneratedFrom:    g.GeneratedFrom,
		Fallback:         false,
		Files:            mappings,
		AffectedProjects: make([]AffectedProject, 0, len(names)),
		AffectedTests:    make([]AffectedTest, 0),
	}
	for _, name := range names {
		out.AffectedProjects = append(out.AffectedProjects, AffectedProject{
			Name:   name,
			Path:   nodePath[name],
			Dir:    nodeDir[name],
			IsTest: isTest[name],
			Reason: affected[name].reason,
		})
	}
	for _, t := range g.Tests {
		entry, ok := affected[t.Name]
		if !ok {
			continue
		}
		refs := append([]string{}, t.References...)
		out.AffectedTests = append(out.AffectedTests, AffectedTest{
			Name:       t.Name,
			Path:       t.Path,
			References: refs,
			Reason:     entry.reason,
		})
	}
	// A test discovered through projects[].isTest but absent from tests[] is
	// still a test project; include it so callers never miss a test.
	seenTests := map[string]bool{}
	for _, t := range out.AffectedTests {
		seenTests[t.Name] = true
	}
	for _, name := range names {
		if !isTest[name] || seenTests[name] {
			continue
		}
		out.AffectedTests = append(out.AffectedTests, AffectedTest{
			Name:       name,
			Path:       nodePath[name],
			References: append([]string{}, refsByNode[name]...),
			Reason:     affected[name].reason,
		})
	}
	sort.Slice(out.AffectedTests, func(i, j int) bool { return out.AffectedTests[i].Name < out.AffectedTests[j].Name })
	out.Counts = AffectedCounts{InputFiles: len(normalized), Projects: len(out.AffectedProjects), Tests: len(out.AffectedTests)}
	return out
}

func fallbackAllAffected(g *ProjectGraph, graphPath, reason string, files []string) AffectedResult {
	mappings := make([]FileMapping, 0, len(files))
	for _, f := range files {
		mappings = append(mappings, FileMapping{File: f, Reason: "fallback"})
	}
	return fallbackAllAffectedWithMappings(g, graphPath, reason, mappings)
}

func fallbackAllAffectedWithMappings(g *ProjectGraph, graphPath, reason string, mappings []FileMapping) AffectedResult {
	out := AffectedResult{
		Graph:            graphPath,
		Version:          g.Version,
		GeneratedFrom:    g.GeneratedFrom,
		Fallback:         true,
		FallbackReason:   reason,
		Files:            mappings,
		AffectedProjects: make([]AffectedProject, 0, len(g.Projects)),
		AffectedTests:    make([]AffectedTest, 0, len(g.Tests)),
	}
	seen := map[string]bool{}
	for _, p := range g.Projects {
		if p.Name == "" || seen[p.Name] {
			continue
		}
		seen[p.Name] = true
		out.AffectedProjects = append(out.AffectedProjects, AffectedProject{
			Name: p.Name, Path: p.Path, Dir: p.Dir, IsTest: p.IsTest, Reason: "fallback: " + reason,
		})
	}
	for _, t := range g.Tests {
		if t.Name != "" && !seen[t.Name] {
			seen[t.Name] = true
			out.AffectedProjects = append(out.AffectedProjects, AffectedProject{
				Name: t.Name, Path: t.Path, Dir: normalizeRelPath(path.Dir(t.Path)), IsTest: true, Reason: "fallback: " + reason,
			})
		}
		out.AffectedTests = append(out.AffectedTests, AffectedTest{
			Name: t.Name, Path: t.Path, References: append([]string{}, t.References...), Reason: "fallback: " + reason,
		})
	}
	// Tests that exist only as projects[].isTest also belong in affectedTests.
	listed := map[string]bool{}
	for _, t := range g.Tests {
		listed[t.Name] = true
	}
	for _, p := range g.Projects {
		if p.IsTest && !listed[p.Name] {
			out.AffectedTests = append(out.AffectedTests, AffectedTest{
				Name: p.Name, Path: p.Path, References: append([]string{}, p.References...), Reason: "fallback: " + reason,
			})
		}
	}
	sort.Slice(out.AffectedProjects, func(i, j int) bool { return out.AffectedProjects[i].Name < out.AffectedProjects[j].Name })
	sort.Slice(out.AffectedTests, func(i, j int) bool { return out.AffectedTests[i].Name < out.AffectedTests[j].Name })
	out.Counts = AffectedCounts{InputFiles: len(mappings), Projects: len(out.AffectedProjects), Tests: len(out.AffectedTests)}
	return out
}
