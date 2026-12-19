package archscan

import (
	"fmt"
	"regexp"
	"strings"
)

// Hit is one located match: which sub-rule, where, and the matched text.
type Hit struct {
	RuleID string
	File   string
	Line   int
	Text   string
}

// Report renders a hit in the shape ScanHit.Report uses.
func (h Hit) Report() string {
	return fmt.Sprintf("%s:%d  [%s]  %s", h.File, h.Line, h.RuleID, h.Text)
}

// Forbidden is one banned shape. Pattern is used when Match is nil; Match is
// the hook for .NET lookahead/lookbehind forms Go's RE2 does not parse.
type Forbidden struct {
	SubID   string
	Pattern *regexp.Regexp
	Match   func(line string) (string, bool)
	Instead string
}

// Find returns the matching text and whether the line matched.
func (f Forbidden) Find(line string) (string, bool) {
	if f.Match != nil {
		return f.Match(line)
	}
	if f.Pattern == nil {
		return "", false
	}
	value := f.Pattern.FindString(line)
	return value, value != ""
}

// Baseline is one tolerated violation, exact or prefix keyed.
type Baseline struct {
	Key      string
	IsPrefix bool
	Reason   string
}

// Covers reports whether the baseline excuses a hit.
func (b Baseline) Covers(hit Hit) bool {
	if b.IsPrefix {
		return strings.HasPrefix(hit.File, b.Key)
	}
	return hit.RuleID+" "+hit.File == b.Key
}

// Control is one planted positive or negative control source.
type Control struct {
	File, Source, ExpectSubID string
}

// Source is one in-memory or on-disk source handed to the scanner.
type Source struct {
	DisplayPath string
	Raw         string
}

// ScanRule is the Go equivalent of the C# ScanRule data record.
type ScanRule struct {
	ID          string
	Trees       []string
	Glob        string
	InScope     func(path string) bool
	Forbidden   []Forbidden
	Baseline    []Baseline
	Controls    []Control
	MinHits     int
	MustContain []string
	CustomParse func(displayPath, rawSource string) []Hit
}

// ScopeFiles lists the repository-relative product files in the rule's scope.
func (s *Snapshot) ScopeFiles(rule ScanRule) ([]string, error) {
	var files []string
	var err error
	if rule.Glob == "*.axaml" {
		files, err = s.ProductXamlFiles()
	} else {
		files, err = s.ProductCsFiles()
	}
	if err != nil {
		return nil, err
	}
	if rule.InScope == nil {
		return files, nil
	}
	out := make([]string, 0, len(files))
	for _, file := range files {
		if rule.InScope(file) {
			out = append(out, file)
		}
	}
	return out, nil
}

// ReadSources reads the raw text of the named files.
func (s *Snapshot) ReadSources(paths []string) []Source {
	out := make([]Source, 0, len(paths))
	for _, rel := range paths {
		if view, ok := s.File(rel); ok {
			out = append(out, Source{DisplayPath: rel, Raw: view.Text()})
		}
	}
	return out
}

// Collect returns every hit over the given sources, baseline included.
func Collect(rule ScanRule, sources []Source) []Hit {
	var hits []Hit
	for _, source := range sources {
		if rule.CustomParse != nil {
			hits = append(hits, rule.CustomParse(source.DisplayPath, source.Raw)...)
			continue
		}
		stripped := BlankComments(source.Raw)
		if rule.Glob == "*.axaml" {
			stripped = BlankMarkupComments(source.Raw)
		}
		lines := strings.Split(stripped, "\n")
		for _, forbidden := range rule.Forbidden {
			for index, line := range lines {
				if value, ok := forbidden.Find(line); ok {
					hits = append(hits, Hit{
						RuleID: forbidden.SubID,
						File:   source.DisplayPath,
						Line:   index + 1,
						Text:   strings.TrimSpace(value),
					})
				}
			}
		}
	}
	return hits
}

// Evaluate runs the rule over sources and removes baseline-covered hits.
func Evaluate(rule ScanRule, sources []Source) []Hit {
	var out []Hit
	for _, hit := range Collect(rule, sources) {
		excused := false
		for _, row := range rule.Baseline {
			if row.Covers(hit) {
				excused = true
				break
			}
		}
		if !excused {
			out = append(out, hit)
		}
	}
	return out
}

// EvaluateOnDisk evaluates a rule over its live product-tree scope.
func (s *Snapshot) EvaluateOnDisk(rule ScanRule) ([]Hit, error) {
	files, err := s.ScopeFiles(rule)
	if err != nil {
		return nil, err
	}
	return Evaluate(rule, s.ReadSources(files)), nil
}

// CheckControls drives every planted control through the real classifier.
func CheckControls(rule ScanRule) []string {
	var failures []string
	for _, control := range rule.Controls {
		var reported []string
		for _, hit := range Collect(rule, []Source{{DisplayPath: control.File, Raw: control.Source}}) {
			excused := false
			for _, row := range rule.Baseline {
				if row.Covers(hit) {
					excused = true
					break
				}
			}
			if !excused {
				reported = append(reported, hit.RuleID)
			}
		}
		if control.ExpectSubID == "" {
			if len(reported) != 0 {
				failures = append(failures, fmt.Sprintf(
					"%s must stay silent, reported [%s]", control.File, strings.Join(reported, ", ")))
			}
		} else if len(reported) != 1 || reported[0] != control.ExpectSubID {
			failures = append(failures, fmt.Sprintf(
				"%s must report [%s], reported [%s]",
				control.File, control.ExpectSubID, strings.Join(reported, ", ")))
		}
	}
	return failures
}

// CheckDiscovery checks the scope's file floor and required files.
func (s *Snapshot) CheckDiscovery(rule ScanRule) []string {
	files, err := s.ScopeFiles(rule)
	if err != nil {
		return []string{fmt.Sprintf("scope could not be enumerated: %v", err)}
	}
	var failures []string
	if len(files) < rule.MinHits {
		failures = append(failures, fmt.Sprintf(
			"scope yields %d file(s), floor is %d — the walk is broken rather than the code clean",
			len(files), rule.MinHits))
	}
	seen := make(map[string]bool, len(files))
	for _, file := range files {
		seen[file] = true
	}
	for _, expected := range rule.MustContain {
		if !seen[expected] {
			failures = append(failures, fmt.Sprintf(
				"%s is in this rule's scope and the scope stopped seeing it", expected))
		}
	}
	return failures
}
