package archrules

import (
	_ "embed"
	"encoding/json"
	"fmt"
	"path/filepath"
	"regexp"
	"sort"
	"strings"

	"harbor.local/gates/internal/archscan"
)

//go:embed rules.json
var ruleTableJSON []byte

type tableFile struct {
	Rules []tableRule `json:"rules"`
}

type tableRule struct {
	ID                string           `json:"id"`
	Description       string           `json:"description"`
	Shape             string           `json:"shape"`
	Dirs              []string         `json:"dirs,omitempty"`
	PathPrefixes      []string         `json:"pathPrefixes,omitempty"`
	Files             []string         `json:"files,omitempty"`
	Extensions        []string         `json:"extensions,omitempty"`
	Pattern           string           `json:"pattern,omitempty"`
	AllowLinePatterns []string         `json:"allowLinePatterns,omitempty"`
	AllowFiles        []tableAllowFile `json:"allowFiles,omitempty"`
	MinFiles          int              `json:"minFiles,omitempty"`
	MustContain       []string         `json:"mustContain,omitempty"`
	Message           string           `json:"message,omitempty"`
	Selftest          tableSelftest    `json:"selftest"`
}

type tableAllowFile struct {
	Path   string `json:"path"`
	Reason string `json:"reason"`
}

type tableSelftest struct {
	Good []tableSnippet `json:"good"`
	Bad  []tableSnippet `json:"bad"`
}

type tableSnippet struct {
	Name   string `json:"name"`
	Path   string `json:"path,omitempty"`
	Source string `json:"source"`
}

type compiledTableRule struct {
	tableRule
	pattern    *regexp.Regexp
	allowLine  []*regexp.Regexp
	allowFiles map[string]tableAllowFile
}

type tableHit struct {
	line int
	text string
}

func loadTableRules() ([]compiledTableRule, error) {
	var file tableFile
	if err := json.Unmarshal(ruleTableJSON, &file); err != nil {
		return nil, fmt.Errorf("rules.json: %w", err)
	}
	if len(file.Rules) == 0 {
		return nil, fmt.Errorf("rules.json holds no rules")
	}
	seen := map[string]bool{}
	rules := make([]compiledTableRule, 0, len(file.Rules))
	for _, rule := range file.Rules {
		if rule.ID == "" {
			return nil, fmt.Errorf("rules.json: rule without an id")
		}
		if seen[rule.ID] {
			return nil, fmt.Errorf("rules.json: duplicate rule id %s", rule.ID)
		}
		seen[rule.ID] = true
		if rule.Shape != "forbid-line" {
			return nil, fmt.Errorf("rules.json: %s has unsupported shape %q", rule.ID, rule.Shape)
		}
		if rule.Pattern == "" {
			return nil, fmt.Errorf("rules.json: %s has no pattern", rule.ID)
		}
		if rule.Message == "" {
			return nil, fmt.Errorf("rules.json: %s has no message", rule.ID)
		}
		pattern, err := regexp.Compile(rule.Pattern)
		if err != nil {
			return nil, fmt.Errorf("rules.json: %s pattern: %w", rule.ID, err)
		}
		compiled := compiledTableRule{
			tableRule:  rule,
			pattern:    pattern,
			allowFiles: map[string]tableAllowFile{},
		}
		for _, text := range rule.AllowLinePatterns {
			regex, err := regexp.Compile(text)
			if err != nil {
				return nil, fmt.Errorf("rules.json: %s allowLinePatterns %q: %w", rule.ID, text, err)
			}
			compiled.allowLine = append(compiled.allowLine, regex)
		}
		for _, allow := range rule.AllowFiles {
			if allow.Path == "" || allow.Reason == "" {
				return nil, fmt.Errorf("rules.json: %s has an allowFiles row without path or reason", rule.ID)
			}
			path := filepath.ToSlash(allow.Path)
			compiled.allowFiles[path] = allow
		}
		if len(rule.Selftest.Bad) == 0 || len(rule.Selftest.Good) == 0 {
			return nil, fmt.Errorf("rules.json: %s needs both planted bad and planted good selftest snippets", rule.ID)
		}
		rules = append(rules, compiled)
	}
	return rules, nil
}

func (r compiledTableRule) scopeFiles(snap *archscan.Snapshot) ([]string, []string, error) {
	if len(r.Files) > 0 {
		var existing []string
		var missing []string
		for _, raw := range r.Files {
			rel := filepath.ToSlash(raw)
			if _, ok := snap.File(rel); ok {
				existing = append(existing, rel)
			} else {
				missing = append(missing, rel)
			}
		}
		sort.Strings(existing)
		return existing, missing, nil
	}

	all, err := snap.AllFiles()
	if err != nil {
		return nil, nil, err
	}
	dirs := r.Dirs
	if len(dirs) == 0 && len(r.PathPrefixes) == 0 {
		dirs = []string{"src", "apps"}
	}
	extensions := r.Extensions
	if len(extensions) == 0 {
		extensions = []string{".cs"}
	}

	var files []string
	for _, rel := range all {
		if !hasExtension(rel, extensions) {
			continue
		}
		if inScope(rel, dirs, r.PathPrefixes) {
			files = append(files, rel)
		}
	}
	sort.Strings(files)
	return files, nil, nil
}

func hasExtension(rel string, extensions []string) bool {
	for _, extension := range extensions {
		if strings.HasSuffix(rel, extension) {
			return true
		}
	}
	return false
}

func inScope(rel string, dirs, prefixes []string) bool {
	for _, dir := range dirs {
		clean := strings.TrimSuffix(filepath.ToSlash(dir), "/")
		if rel == clean || strings.HasPrefix(rel, clean+"/") {
			return true
		}
	}
	for _, prefix := range prefixes {
		if strings.HasPrefix(rel, filepath.ToSlash(prefix)) {
			return true
		}
	}
	return false
}

func (r compiledTableRule) matchSource(raw string) []tableHit {
	stripped := archscan.BlankComments(raw)
	lines := strings.Split(stripped, "\n")
	var hits []tableHit
	for i, line := range lines {
		if !r.pattern.MatchString(line) {
			continue
		}
		allowed := false
		for _, allow := range r.allowLine {
			if allow.MatchString(line) {
				allowed = true
				break
			}
		}
		if allowed {
			continue
		}
		hits = append(hits, tableHit{line: i + 1, text: line})
	}
	return hits
}

func (r compiledTableRule) selftestHits(path, raw string) []tableHit {
	if _, excused := r.allowFiles[path]; excused {
		return nil
	}
	return r.matchSource(raw)
}

func tableRuleFindings(snap *archscan.Snapshot, rule compiledTableRule) ([]string, error) {
	files, missing, err := rule.scopeFiles(snap)
	if err != nil {
		return nil, err
	}
	var findings []string
	for _, rel := range missing {
		findings = append(findings, fmt.Sprintf(
			"[%s] missing scoped file %s — a renamed file would silently stop being guarded",
			rule.ID, rel))
	}
	if rule.MinFiles > 0 && len(files) < rule.MinFiles {
		findings = append(findings, fmt.Sprintf(
			"[%s] non-vacuity: scope has %d file(s), floor is %d — the walk narrowed",
			rule.ID, len(files), rule.MinFiles))
	}
	present := make(map[string]bool, len(files))
	for _, rel := range files {
		present[rel] = true
	}
	for _, required := range rule.MustContain {
		if !present[required] {
			findings = append(findings, fmt.Sprintf(
				"[%s] scope is missing required file %s", rule.ID, required))
		}
	}

	exceptionUsed := map[string]bool{}
	for _, rel := range files {
		view, ok := snap.File(rel)
		if !ok {
			findings = append(findings, fmt.Sprintf("[%s] cannot read %s", rule.ID, rel))
			continue
		}
		hits := rule.matchSource(view.Text())
		if len(hits) == 0 {
			continue
		}
		if _, excused := rule.allowFiles[rel]; excused {
			exceptionUsed[rel] = true
			continue
		}
		for _, hit := range hits {
			findings = append(findings, fmt.Sprintf(
				"%s:%d  [%s]  %s — %s",
				rel, hit.line, rule.ID, strings.TrimSpace(hit.text), rule.Message))
		}
	}
	for _, allow := range rule.AllowFiles {
		path := filepath.ToSlash(allow.Path)
		if !exceptionUsed[path] {
			findings = append(findings, fmt.Sprintf(
				"[%s] stale exception %s — no match behind it any more (%s)",
				rule.ID, path, allow.Reason))
		}
	}
	return findings, nil
}

func tableRuleSelfTestFailures(rule compiledTableRule) []string {
	var failures []string
	for _, snippet := range rule.Selftest.Bad {
		path := snippet.Path
		if path == "" {
			path = "selftest/" + strings.ReplaceAll(rule.ID, ".", "_") + ".cs"
		}
		if len(rule.selftestHits(path, snippet.Source)) == 0 {
			failures = append(failures, fmt.Sprintf("%s bad snippet %q did not fire", rule.ID, snippet.Name))
		}
	}
	for _, snippet := range rule.Selftest.Good {
		path := snippet.Path
		if path == "" {
			path = "selftest/" + strings.ReplaceAll(rule.ID, ".", "_") + ".cs"
		}
		if hits := rule.selftestHits(path, snippet.Source); len(hits) > 0 {
			failures = append(failures, fmt.Sprintf(
				"%s good snippet %q fired %d time(s): %s",
				rule.ID, snippet.Name, len(hits), strings.TrimSpace(hits[0].text)))
		}
	}
	return failures
}
