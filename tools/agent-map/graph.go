package main

import (
	"bytes"
	"encoding/json"
	"encoding/xml"
	"fmt"
	"os"
	"os/exec"
	"path"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

const graphVersion = 1

type Project struct {
	Name       string   `json:"name"`
	Path       string   `json:"path"`
	Dir        string   `json:"dir"`
	References []string `json:"references"`
	IsTest     bool     `json:"isTest"`
	FanIn      int      `json:"fanIn"`
	FanOut     int      `json:"fanOut"`
}

type TestProject struct {
	Name       string   `json:"name"`
	Path       string   `json:"path"`
	References []string `json:"references"`
}

type UnresolvedReference struct {
	Project   string `json:"project"`
	Reference string `json:"reference"`
	Source    string `json:"source,omitempty"`
	Reason    string `json:"reason"`
}

type ConditionalReference struct {
	Project   string `json:"project"`
	Reference string `json:"reference"`
	Source    string `json:"source,omitempty"`
	Condition string `json:"condition"`
	Included  bool   `json:"included"`
}

type SkippedReference struct {
	Project   string `json:"project"`
	Reference string `json:"reference"`
	Source    string `json:"source,omitempty"`
	Condition string `json:"condition,omitempty"`
	Reason    string `json:"reason"`
}

type GraphStats struct {
	SolutionProjects int `json:"solutionProjects"`
	Projects         int `json:"projects"`
	Tests            int `json:"tests"`
	Unresolved       int `json:"unresolved"`
	Conditional      int `json:"conditional"`
}

type Graph struct {
	Version        int                    `json:"version"`
	GeneratedFrom  string                 `json:"generatedFrom"`
	Projects       []Project              `json:"projects"`
	Tests          []TestProject          `json:"tests"`
	Stats          GraphStats             `json:"stats"`
	Conservative   bool                   `json:"conservative"`
	Unresolved     []UnresolvedReference  `json:"unresolved"`
	Conditional    []ConditionalReference `json:"conditional"`
	SkippedContrib []SkippedReference     `json:"skippedContrib"`
}

type TestProjectsDoc struct {
	Version       int           `json:"version"`
	GeneratedFrom string        `json:"generatedFrom"`
	Tests         []TestProject `json:"tests"`
}

type xmlNode struct {
	XMLName  xml.Name
	Attrs    []xml.Attr `xml:",any,attr"`
	Children []xmlNode  `xml:",any"`
	Text     string     `xml:",chardata"`
}

type rawRef struct {
	Include   string
	Condition string
	Source    string
}

type xmlFile struct {
	Refs          []rawRef
	Imports       []string
	IsTestProject *bool
}

type parsedProject struct {
	Path        string
	Dir         string
	Name        string
	IsTest      bool
	Refs        map[string]bool
	TargetPaths map[string]string
}

type generator struct {
	rootAbs        string
	xmlCache       map[string]*xmlFile
	unresolved     map[string]UnresolvedReference
	conditional    map[string]ConditionalReference
	skippedContrib map[string]SkippedReference
}

var (
	macroRe = regexp.MustCompile(`\$\(([^)]+)\)`)
	condCmp = regexp.MustCompile(`^\s*'([^']*)'\s*(==|!=)\s*'([^']*)'\s*$`)
)

func Generate(repo string) (*Graph, error) {
	rootAbs, err := filepath.Abs(repo)
	if err != nil {
		return nil, fmt.Errorf("resolve repo path: %w", err)
	}
	rootAbs = filepath.Clean(rootAbs)
	info, err := os.Stat(rootAbs)
	if err != nil {
		return nil, fmt.Errorf("stat repo %s: %w", repo, err)
	}
	if !info.IsDir() {
		return nil, fmt.Errorf("repo %s is not a directory", repo)
	}
	g := &generator{
		rootAbs:        rootAbs,
		xmlCache:       map[string]*xmlFile{},
		unresolved:     map[string]UnresolvedReference{},
		conditional:    map[string]ConditionalReference{},
		skippedContrib: map[string]SkippedReference{},
	}
	solutionPaths, err := parseSolution(filepath.Join(rootAbs, "Harbor.slnx"))
	if err != nil {
		return nil, err
	}
	if len(solutionPaths) == 0 {
		return nil, fmt.Errorf("Harbor.slnx lists no projects")
	}

	queue := make([]string, 0, len(solutionPaths))
	universe := map[string]bool{}
	for _, p := range solutionPaths {
		if !universe[p] {
			universe[p] = true
			queue = append(queue, p)
		}
	}
	parsed := map[string]*parsedProject{}
	for i := 0; i < len(queue); i++ {
		p := queue[i]
		if _, ok := parsed[p]; ok {
			continue
		}
		pp, err := g.parseProject(p)
		if err != nil {
			return nil, fmt.Errorf("parse %s: %w", p, err)
		}
		parsed[p] = pp
		targets := make([]string, 0, len(pp.TargetPaths))
		for target := range pp.TargetPaths {
			targets = append(targets, target)
		}
		sort.Strings(targets)
		for _, target := range targets {
			if !universe[target] {
				universe[target] = true
				queue = append(queue, target)
			}
		}
	}

	names := make([]string, 0, len(parsed))
	for p := range parsed {
		names = append(names, p)
	}
	sort.Slice(names, func(i, j int) bool {
		pi, pj := parsed[names[i]], parsed[names[j]]
		if pi.Name != pj.Name {
			return pi.Name < pj.Name
		}
		return pi.Path < pj.Path
	})

	projects := make([]Project, 0, len(names))
	fanIn := map[string]int{}
	for _, p := range names {
		pp := parsed[p]
		refs := sortedKeys(pp.Refs)
		for _, r := range refs {
			fanIn[r]++
		}
		projects = append(projects, Project{
			Name:       pp.Name,
			Path:       pp.Path,
			Dir:        pp.Dir,
			References: refs,
			IsTest:     pp.IsTest,
			FanOut:     len(refs),
		})
	}
	for i := range projects {
		projects[i].FanIn = fanIn[projects[i].Name]
	}

	tests := make([]TestProject, 0)
	for _, p := range projects {
		if !p.IsTest {
			continue
		}
		refs := append([]string(nil), p.References...)
		tests = append(tests, TestProject{Name: p.Name, Path: p.Path, References: refs})
	}
	sort.Slice(tests, func(i, j int) bool { return tests[i].Name < tests[j].Name })

	unresolved := mapValuesUnresolved(g.unresolved)
	conditional := mapValuesConditional(g.conditional)
	skipped := mapValuesSkipped(g.skippedContrib)
	graph := &Graph{
		Version:       graphVersion,
		GeneratedFrom: gitHead(rootAbs),
		Projects:      projects,
		Tests:         tests,
		Stats: GraphStats{
			SolutionProjects: len(solutionPaths),
			Projects:         len(projects),
			Tests:            len(tests),
			Unresolved:       len(unresolved),
			Conditional:      len(conditional),
		},
		Conservative:   len(unresolved) > 0,
		Unresolved:     unresolved,
		Conditional:    conditional,
		SkippedContrib: skipped,
	}
	return graph, nil
}

func parseSolution(slnxPath string) ([]string, error) {
	data, err := os.ReadFile(slnxPath)
	if err != nil {
		return nil, fmt.Errorf("read Harbor.slnx: %w", err)
	}
	var root xmlNode
	if err := xml.Unmarshal(data, &root); err != nil {
		return nil, fmt.Errorf("parse Harbor.slnx: %w", err)
	}
	seen := map[string]bool{}
	var paths []string
	var walk func(xmlNode)
	walk = func(n xmlNode) {
		if n.XMLName.Local == "Project" {
			if raw := attr(n, "Path"); raw != "" {
				p := normalizeRel(raw)
				if p != "" && !seen[p] {
					seen[p] = true
					paths = append(paths, p)
				}
			}
		}
		for _, child := range n.Children {
			walk(child)
		}
	}
	walk(root)
	sort.Strings(paths)
	return paths, nil
}

func (g *generator) parseXMLFile(relPath string) (*xmlFile, error) {
	if xf, ok := g.xmlCache[relPath]; ok {
		return xf, nil
	}
	data, err := os.ReadFile(filepath.Join(g.rootAbs, filepath.FromSlash(relPath)))
	if err != nil {
		return nil, err
	}
	var root xmlNode
	if err := xml.Unmarshal(data, &root); err != nil {
		return nil, fmt.Errorf("parse XML: %w", err)
	}
	xf := &xmlFile{}
	var walk func(xmlNode, string)
	walk = func(n xmlNode, inherited string) {
		effective := combineConditions(inherited, attr(n, "Condition"))
		switch n.XMLName.Local {
		case "ProjectReference":
			if inc := attr(n, "Include"); inc != "" {
				xf.Refs = append(xf.Refs, rawRef{Include: inc, Condition: effective, Source: relPath})
			}
		case "Import":
			if p := attr(n, "Project"); p != "" {
				xf.Imports = append(xf.Imports, p)
			}
		case "IsTestProject":
			val := strings.TrimSpace(n.Text)
			if strings.EqualFold(val, "true") && strings.TrimSpace(effective) == "" {
				b := true
				xf.IsTestProject = &b
			}
		}
		for _, child := range n.Children {
			walk(child, effective)
		}
	}
	walk(root, "")
	g.xmlCache[relPath] = xf
	return xf, nil
}

func (g *generator) parseProject(relPath string) (*parsedProject, error) {
	absProj := filepath.Join(g.rootAbs, filepath.FromSlash(relPath))
	info, err := os.Stat(absProj)
	if err != nil {
		return nil, err
	}
	if info.IsDir() {
		return nil, fmt.Errorf("is a directory")
	}
	name := strings.TrimSuffix(path.Base(relPath), ".csproj")
	dir := path.Dir(relPath)
	if dir == "." {
		dir = ""
	}
	pp := &parsedProject{
		Path:        relPath,
		Dir:         dir,
		Name:        name,
		Refs:        map[string]bool{},
		TargetPaths: map[string]string{},
	}

	files, err := g.configChain(relPath)
	if err != nil {
		return nil, err
	}
	for _, file := range files {
		xf, err := g.parseXMLFile(file)
		if err != nil {
			return nil, fmt.Errorf("parse %s: %w", file, err)
		}
		if xf.IsTestProject != nil && *xf.IsTestProject {
			pp.IsTest = true
		}
	}
	if strings.HasPrefix(relPath, "tests/") {
		pp.IsTest = true
	}

	vars := g.projectVars(relPath)
	for _, file := range files {
		xf, err := g.parseXMLFile(file)
		if err != nil {
			return nil, err
		}
		for _, raw := range xf.Refs {
			g.applyReference(pp, raw, vars)
		}
	}
	return pp, nil
}

func (g *generator) configChain(projectPath string) ([]string, error) {
	seen := map[string]bool{}
	var out []string
	var add func(string) error
	add = func(rel string) error {
		rel = normalizeRel(rel)
		if rel == "" || seen[rel] {
			return nil
		}
		if _, err := os.Stat(filepath.Join(g.rootAbs, filepath.FromSlash(rel))); err != nil {
			return nil
		}
		seen[rel] = true
		out = append(out, rel)
		xf, err := g.parseXMLFile(rel)
		if err != nil {
			return err
		}
		for _, imp := range xf.Imports {
			impVars := map[string]string{
				"msbuildthisfiledirectory": filepath.ToSlash(filepath.Join(g.rootAbs, filepath.FromSlash(path.Dir(rel)))) + "/",
				"msbuildthisfile":          filepath.ToSlash(filepath.Join(g.rootAbs, filepath.FromSlash(rel))),
			}
			expanded, missing := expandMacros(imp, impVars)
			if len(missing) > 0 {
				continue
			}
			expanded = strings.ReplaceAll(expanded, "\\", "/")
			var target string
			if filepath.IsAbs(expanded) {
				relTarget, err := filepath.Rel(g.rootAbs, expanded)
				if err != nil {
					continue
				}
				target = normalizeRel(filepath.ToSlash(relTarget))
			} else {
				target = normalizeRel(path.Join(path.Dir(rel), expanded))
			}
			if err := add(target); err != nil {
				return err
			}
		}
		return nil
	}
	if err := add(projectPath); err != nil {
		return nil, err
	}
	if props := g.nearestBuildFile(projectPath, "Directory.Build.props"); props != "" {
		if err := add(props); err != nil {
			return nil, err
		}
	}
	if targets := g.nearestBuildFile(projectPath, "Directory.Build.targets"); targets != "" {
		if err := add(targets); err != nil {
			return nil, err
		}
	}
	return out, nil
}

func (g *generator) nearestBuildFile(projectPath, name string) string {
	dir := path.Dir(projectPath)
	if dir == "." {
		dir = ""
	}
	for {
		candidate := name
		if dir != "" {
			candidate = dir + "/" + name
		}
		if info, err := os.Stat(filepath.Join(g.rootAbs, filepath.FromSlash(candidate))); err == nil && !info.IsDir() {
			return candidate
		}
		if dir == "" {
			return ""
		}
		dir = path.Dir(dir)
		if dir == "." {
			dir = ""
		}
	}
}

func (g *generator) projectVars(projectPath string) map[string]string {
	projAbs := filepath.Join(g.rootAbs, filepath.FromSlash(projectPath))
	projDirAbs := filepath.Dir(projAbs)
	return map[string]string{
		"msbuildprojectname":      strings.TrimSuffix(path.Base(projectPath), ".csproj"),
		"msbuildprojectfile":      path.Base(projectPath),
		"msbuildprojectdirectory": filepath.ToSlash(projDirAbs) + "/",
		"msbuildprojectfullpath":  filepath.ToSlash(projAbs),
	}
}

func (g *generator) applyReference(pp *parsedProject, raw rawRef, baseVars map[string]string) {
	vars := make(map[string]string, len(baseVars)+4)
	for k, v := range baseVars {
		vars[k] = v
	}
	srcAbs := filepath.Join(g.rootAbs, filepath.FromSlash(raw.Source))
	vars["msbuildthisfiledirectory"] = filepath.ToSlash(filepath.Dir(srcAbs)) + "/"
	vars["msbuildthisfile"] = filepath.ToSlash(srcAbs)
	vars["msbuildthisfilename"] = path.Base(raw.Source)
	vars["msbuildthisfilefullpath"] = filepath.ToSlash(srcAbs)

	cond := strings.TrimSpace(raw.Condition)
	included := true
	if cond != "" {
		expandedCond, missing := expandMacros(cond, vars)
		if len(missing) == 0 {
			if val, known := evalSimpleCondition(expandedCond); known {
				included = val
			}
		}
	}

	parts := splitIncludes(raw.Include)
	for _, part := range parts {
		expanded, missingMacros := expandMacros(part, vars)
		base := filepath.Join(g.rootAbs, filepath.FromSlash(path.Dir(pp.Path)))
		if strings.Contains(strings.ToLower(part), "$(msbuildthisfiledirectory)") {
			base = filepath.Dir(srcAbs)
		}
		var targetAbs string
		if len(missingMacros) == 0 {
			expandedSlash := strings.ReplaceAll(expanded, "\\", "/")
			if filepath.IsAbs(expandedSlash) {
				targetAbs = filepath.Clean(expandedSlash)
			} else {
				targetAbs = filepath.Clean(filepath.Join(base, filepath.FromSlash(expandedSlash)))
			}
		}

		rawSlash := strings.ReplaceAll(part, "\\", "/")
		fallbackName := strings.TrimSuffix(path.Base(rawSlash), ".csproj")
		if len(missingMacros) > 0 {
			if cond != "" {
				g.recordConditional(pp.Name, fallbackName, raw.Source, cond, included)
			}
			if included {
				g.recordUnresolved(pp.Name, part, raw.Source, "unresolved macro: $("+strings.Join(missingMacros, "), $(")+")")
			}
			continue
		}

		relTarget, err := filepath.Rel(g.rootAbs, targetAbs)
		if err != nil {
			if included {
				g.recordUnresolved(pp.Name, part, raw.Source, "path outside repository")
			}
			continue
		}
		relTarget = normalizeRel(filepath.ToSlash(relTarget))
		if strings.HasPrefix(relTarget, "../") || relTarget == ".." {
			if included {
				g.recordUnresolved(pp.Name, part, raw.Source, "path outside repository")
			}
			continue
		}
		if !strings.HasSuffix(relTarget, ".csproj") {
			if included {
				g.recordUnresolved(pp.Name, part, raw.Source, "not a .csproj path")
			}
			continue
		}
		targetName := strings.TrimSuffix(path.Base(relTarget), ".csproj")
		info, err := os.Stat(targetAbs)
		exists := err == nil && !info.IsDir()
		if strings.HasPrefix(relTarget, "contrib/") {
			if exists && included {
				g.recordSkipped(pp.Name, targetName, raw.Source, cond, "contrib project skipped: "+relTarget)
			}
			continue
		}
		if cond != "" {
			g.recordConditional(pp.Name, targetName, raw.Source, cond, included)
		}
		if !included {
			continue
		}
		if !exists {
			g.recordUnresolved(pp.Name, part, raw.Source, "target not found: "+relTarget)
			continue
		}
		if relTarget == pp.Path || targetName == pp.Name {
			continue
		}
		pp.Refs[targetName] = true
		pp.TargetPaths[relTarget] = targetName
	}
}

func (g *generator) recordUnresolved(project, reference, source, reason string) {
	key := project + "\x00" + reference + "\x00" + source + "\x00" + reason
	g.unresolved[key] = UnresolvedReference{
		Project:   project,
		Reference: reference,
		Source:    source,
		Reason:    reason,
	}
}

func (g *generator) recordConditional(project, reference, source, condition string, included bool) {
	key := fmt.Sprintf("%s\x00%s\x00%s\x00%s\x00%t", project, reference, source, condition, included)
	g.conditional[key] = ConditionalReference{
		Project:   project,
		Reference: reference,
		Source:    source,
		Condition: condition,
		Included:  included,
	}
}

func (g *generator) recordSkipped(project, reference, source, condition, reason string) {
	key := project + "\x00" + reference + "\x00" + source + "\x00" + reason
	g.skippedContrib[key] = SkippedReference{
		Project:   project,
		Reference: reference,
		Source:    source,
		Condition: condition,
		Reason:    reason,
	}
}

func splitIncludes(raw string) []string {
	parts := strings.Split(raw, ";")
	out := make([]string, 0, len(parts))
	for _, p := range parts {
		p = strings.TrimSpace(p)
		if p != "" {
			out = append(out, p)
		}
	}
	return out
}

func expandMacros(s string, vars map[string]string) (string, []string) {
	missingSet := map[string]bool{}
	var missing []string
	for i := 0; i < 10; i++ {
		replaced := false
		s = macroRe.ReplaceAllStringFunc(s, func(m string) string {
			name := strings.TrimSpace(m[2 : len(m)-1])
			if v, ok := vars[strings.ToLower(name)]; ok {
				replaced = true
				return v
			}
			if !missingSet[name] {
				missingSet[name] = true
				missing = append(missing, name)
			}
			return m
		})
		if !replaced {
			break
		}
	}
	sort.Strings(missing)
	return s, missing
}

func evalSimpleCondition(s string) (bool, bool) {
	low := strings.ToLower(strings.TrimSpace(s))
	if strings.Contains(low, " and ") || strings.Contains(low, " or ") {
		return false, false
	}
	m := condCmp.FindStringSubmatch(s)
	if m == nil {
		return false, false
	}
	equal := strings.EqualFold(m[1], m[3])
	if m[2] == "==" {
		return equal, true
	}
	return !equal, true
}

func combineConditions(a, b string) string {
	a = strings.TrimSpace(a)
	b = strings.TrimSpace(b)
	if a == "" {
		return b
	}
	if b == "" || a == b {
		return a
	}
	return a + " AND " + b
}

func attr(n xmlNode, name string) string {
	for _, a := range n.Attrs {
		if strings.EqualFold(a.Name.Local, name) {
			return a.Value
		}
	}
	return ""
}

func normalizeRel(p string) string {
	p = strings.ReplaceAll(strings.TrimSpace(p), "\\", "/")
	p = path.Clean(p)
	p = strings.TrimPrefix(p, "./")
	if p == "." {
		return ""
	}
	return p
}

func sortedKeys(m map[string]bool) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	return keys
}

func mapValuesUnresolved(m map[string]UnresolvedReference) []UnresolvedReference {
	out := make([]UnresolvedReference, 0, len(m))
	for _, v := range m {
		out = append(out, v)
	}
	sort.Slice(out, func(i, j int) bool {
		a, b := out[i], out[j]
		if a.Project != b.Project {
			return a.Project < b.Project
		}
		if a.Reference != b.Reference {
			return a.Reference < b.Reference
		}
		if a.Source != b.Source {
			return a.Source < b.Source
		}
		return a.Reason < b.Reason
	})
	return out
}

func mapValuesSkipped(m map[string]SkippedReference) []SkippedReference {
	out := make([]SkippedReference, 0, len(m))
	for _, v := range m {
		out = append(out, v)
	}
	sort.Slice(out, func(i, j int) bool {
		a, b := out[i], out[j]
		if a.Project != b.Project {
			return a.Project < b.Project
		}
		if a.Reference != b.Reference {
			return a.Reference < b.Reference
		}
		if a.Source != b.Source {
			return a.Source < b.Source
		}
		return a.Reason < b.Reason
	})
	return out
}

func mapValuesConditional(m map[string]ConditionalReference) []ConditionalReference {
	out := make([]ConditionalReference, 0, len(m))
	for _, v := range m {
		out = append(out, v)
	}
	sort.Slice(out, func(i, j int) bool {
		a, b := out[i], out[j]
		if a.Project != b.Project {
			return a.Project < b.Project
		}
		if a.Reference != b.Reference {
			return a.Reference < b.Reference
		}
		if a.Source != b.Source {
			return a.Source < b.Source
		}
		if a.Condition != b.Condition {
			return a.Condition < b.Condition
		}
		return !a.Included && b.Included
	})
	return out
}

func gitHead(root string) string {
	cmd := exec.Command("git", "-C", root, "rev-parse", "HEAD")
	out, err := cmd.Output()
	if err != nil {
		return ""
	}
	return strings.TrimSpace(string(out))
}

func WriteOutputs(g *Graph, outDir string) error {
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return fmt.Errorf("create output directory: %w", err)
	}
	graphData, err := marshalJSON(g)
	if err != nil {
		return err
	}
	if err := os.WriteFile(filepath.Join(outDir, "project-graph.json"), graphData, 0o644); err != nil {
		return fmt.Errorf("write project-graph.json: %w", err)
	}
	testsDoc := TestProjectsDoc{
		Version:       g.Version,
		GeneratedFrom: g.GeneratedFrom,
		Tests:         g.Tests,
	}
	testsData, err := marshalJSON(testsDoc)
	if err != nil {
		return err
	}
	if err := os.WriteFile(filepath.Join(outDir, "test-projects.json"), testsData, 0o644); err != nil {
		return fmt.Errorf("write test-projects.json: %w", err)
	}
	return nil
}

func marshalJSON(v any) ([]byte, error) {
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetIndent("", "  ")
	enc.SetEscapeHTML(false)
	if err := enc.Encode(v); err != nil {
		return nil, fmt.Errorf("encode JSON: %w", err)
	}
	return buf.Bytes(), nil
}
