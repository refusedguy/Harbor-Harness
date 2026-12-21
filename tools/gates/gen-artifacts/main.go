// Package genartifacts is the unified --write generator for the repository's
// derived artifacts: the seam graph, the plugin inventory, the architecture
// rule-tier ledger and the IPC union-point snapshot.
//
// # WHY IT EXISTS
//
// Four artifacts are derived from the tree and four files carry them. Each
// one used to have its own command, and the rule-tier ledger had no writer
// at all: a fresh count meant editing JSON by hand and waiting for the C#
// freshness test to say whether the edit was right. One command,
//
//	harbor-gates gen-artifacts --write
//
// regenerates every artifact from the tree; --check fails when a committed
// artifact differs from what the tree produces, and --self-test proves the
// checker fails on a stale file, a mutated union tag and a stale ledger count.
package genartifacts

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"

	genplugininventory "harbor.local/gates/gen-plugin-inventory"
	genseamgraph "harbor.local/gates/gen-seam-graph"
	"harbor.local/gates/internal/gate"
)

const (
	seamPath      = "docs/SEAM_GRAPH.md"
	pluginPath    = "docs/PLUGIN_INVENTORY.json"
	ruleTiersPath = "tests/Harbor.Architecture.Tests/rule-tiers.json"
	ipcPath       = "docs/IPC_UNION_POINTS.json"
)

// Run is the gate entry point.
func Run(args []string) int {
	repo := ""
	write := false
	check := false
	selfTest := false
	minUnions := 0
	minTags := 0

	for i := 0; i < len(args); i++ {
		switch args[i] {
		case "--repo":
			if i+1 >= len(args) {
				fmt.Fprintln(os.Stderr, "--repo needs a path")
				return gate.Broken
			}
			i++
			repo = args[i]
		case "--write":
			write = true
		case "--check":
			check = true
		case "--self-test":
			selfTest = true
		case "--min-unions":
			n, ok := nextInt(args, &i)
			if !ok {
				fmt.Fprintln(os.Stderr, "--min-unions needs a number")
				return gate.Broken
			}
			minUnions = n
		case "--min-tags":
			n, ok := nextInt(args, &i)
			if !ok {
				fmt.Fprintln(os.Stderr, "--min-tags needs a number")
				return gate.Broken
			}
			minTags = n
		case "--help", "-h":
			fmt.Println("usage: harbor-gates gen-artifacts [--check | --write | --self-test]")
			fmt.Println("       [--repo PATH] [--min-unions N] [--min-tags N]")
			return gate.Green
		default:
			fmt.Fprintf(os.Stderr, "unknown argument: %s\n", args[i])
			return gate.Broken
		}
	}

	if selfTest {
		return selfTestRun()
	}
	if repo == "" {
		found, err := gate.RepoRoot()
		if err != nil {
			fmt.Fprintln(os.Stderr, err)
			return gate.Broken
		}
		repo = found
	}
	repo, err := filepath.Abs(repo)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return gate.Broken
	}
	switch {
	case write:
		return writeAll(repo)
	case check:
		return checkAll(repo, minUnions, minTags)
	default:
		fmt.Println("usage: harbor-gates gen-artifacts [--check | --write | --self-test]")
		fmt.Println("       [--repo PATH] [--min-unions N] [--min-tags N]")
		return gate.Broken
	}
}

func nextInt(args []string, i *int) (int, bool) {
	if *i+1 >= len(args) {
		return 0, false
	}
	*i++
	n, err := strconv.Atoi(args[*i])
	if err != nil || n < 0 {
		return 0, false
	}
	return n, true
}

type artifact struct {
	path string
	text string
}

func generate(repo string) ([]artifact, []ruleSuggestion, []string, error) {
	seam := genseamgraph.Render(repo)
	plugins := genplugininventory.Render(repo)
	tiers, tierSuggestions, tierProblems := renderRuleTiers(repo)
	ipc, ipcProblems, err := renderIPCUnions(repo)
	if err != nil {
		return nil, nil, nil, err
	}
	var problems []string
	problems = append(problems, tierProblems...)
	problems = append(problems, ipcProblems...)
	arts := []artifact{
		{seamPath, seam},
		{pluginPath, plugins},
		{ruleTiersPath, tiers},
		{ipcPath, ipc},
	}
	return arts, tierSuggestions, problems, nil
}

func printRuleSuggestions(suggestions []ruleSuggestion, action string) {
	for _, s := range suggestions {
		fmt.Printf("suggested rule-tier metadata for %s: file=%s kind=%s tier=%s false_positive_cost=%d tests=%d file_lines=%d (%s)\n",
			s.ID, s.File, s.Kind, s.Tier, s.FalsePositiveCost, s.Tests, s.FileLines, action)
	}
}

func writeAll(repo string) int {
	arts, suggestions, problems, err := generate(repo)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return gate.Broken
	}
	if len(problems) > 0 {
		for _, p := range problems {
			fmt.Println("FAIL:", p)
		}
		return gate.Red
	}
	printRuleSuggestions(suggestions, "added; edit the generated entry to refine tier and prose")
	for _, a := range arts {
		full := filepath.Join(repo, filepath.FromSlash(a.path))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			fmt.Fprintln(os.Stderr, err)
			return gate.Broken
		}
		if err := os.WriteFile(full, []byte(a.text), 0o644); err != nil {
			fmt.Fprintln(os.Stderr, err)
			return gate.Broken
		}
		fmt.Println("wrote", a.path)
	}
	return gate.Green
}

func checkAll(repo string, minUnions, minTags int) int {
	arts, suggestions, problems, err := generate(repo)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return gate.Broken
	}
	if len(problems) > 0 {
		for _, p := range problems {
			fmt.Println("FAIL:", p)
		}
	}
	printRuleSuggestions(suggestions, "run gen-artifacts --write to add it")
	stale := false
	for _, a := range arts {
		full := filepath.Join(repo, filepath.FromSlash(a.path))
		data, err := os.ReadFile(full)
		if err != nil {
			fmt.Printf("FAIL: %s does not exist; run gen-artifacts --write\n", a.path)
			stale = true
			continue
		}
		if string(data) == a.text {
			continue
		}
		stale = true
		fmt.Printf("FAIL: %s is stale: the tree changed since it was generated.\n", a.path)
		printFirstDifference(string(data), a.text)
	}
	unions, tags, ipcErr := countIPCUnions(repo)
	if ipcErr != nil {
		fmt.Fprintln(os.Stderr, ipcErr)
		return gate.Broken
	}
	if minUnions > 0 && unions < minUnions {
		fmt.Printf("FAIL: only %d IPC union(s) were read, floor is %d. A scanner that stopped matching the tags would produce a file that agrees with itself and says nothing.\n", unions, minUnions)
		stale = true
	}
	if minTags > 0 && tags < minTags {
		fmt.Printf("FAIL: only %d IPC union tag(s) were read, floor is %d. A scanner that stopped matching the tags would produce a file that agrees with itself and says nothing.\n", tags, minTags)
		stale = true
	}
	if stale || len(problems) > 0 {
		return gate.Red
	}
	fmt.Printf("OK: all four derived artifacts match the tree (%d IPC unions, %d tags)\n", unions, tags)
	return gate.Green
}

func printFirstDifference(committed, generated string) {
	expLines := strings.Split(generated, "\n")
	actLines := strings.Split(committed, "\n")
	for i := 0; i < len(expLines) && i < len(actLines); i++ {
		if expLines[i] != actLines[i] {
			fmt.Printf("  first difference at line %d:\n", i+1)
			fmt.Printf("    committed: %s\n", actLines[i])
			fmt.Printf("    generated: %s\n", expLines[i])
			return
		}
	}
	fmt.Printf("  line count differs: committed %d, generated %d\n", len(actLines), len(expLines))
}

// ---------------------------------------------------------------------------
// rule-tiers.json
// ---------------------------------------------------------------------------

type ruleTiersPopulation struct {
	Tree                     string          `json:"tree"`
	CSFiles                  int             `json:"cs_files"`
	TopLevelClasses          int             `json:"top_level_classes"`
	ClassesWithTests         int             `json:"classes_with_tests"`
	Guards                   int             `json:"guards"`
	InstrumentSelfTests      int             `json:"instrument_self_tests"`
	EngineOrProbe            int             `json:"engine_or_probe"`
	HelperClassesWithoutTest int             `json:"helper_classes_without_tests"`
	TestAttributes           int             `json:"test_attributes"`
	TreeLines                int             `json:"tree_lines"`
	TicketClaim110           json.RawMessage `json:"ticket_claim_110"`
}

type ruleTiersDoc struct {
	Schema                  string              `json:"schema"`
	GeneratedAt             string              `json:"generated_at"`
	Issue                   int                 `json:"issue"`
	Population              ruleTiersPopulation `json:"population"`
	Tiers                   json.RawMessage     `json:"tiers"`
	CostLegend              json.RawMessage     `json:"cost_legend"`
	FutureGate              json.RawMessage     `json:"future_gate"`
	TierCountsScope         string              `json:"tier_counts_scope"`
	TierCounts              map[string]int      `json:"tier_counts"`
	AllEntryTierCounts      map[string]int      `json:"all_entry_tier_counts"`
	FalsePositiveCostCounts map[string]int      `json:"false_positive_cost_counts"`
	SemanticCandidates      json.RawMessage     `json:"semantic_candidates"`
	Rules                   []json.RawMessage   `json:"rules"`
	Removals                json.RawMessage     `json:"removals"`
}

type ruleTiersEntry struct {
	ID                  string   `json:"id"`
	File                string   `json:"file"`
	Kind                string   `json:"kind"`
	Note                *string  `json:"note"`
	Tests               int      `json:"tests"`
	FileLines           int      `json:"file_lines"`
	Subject             string   `json:"subject"`
	Checks              string   `json:"checks"`
	DefectSignal        string   `json:"defect_signal"`
	RefactorSignal      string   `json:"refactor_signal"`
	FalsePositiveCost   int      `json:"false_positive_cost"`
	Tier                string   `json:"tier"`
	Evidence            []string `json:"evidence"`
	SemanticCandidate   bool     `json:"semantic_candidate"`
	SemanticKind        *string  `json:"semantic_kind"`
	AlreadySemantic     bool     `json:"already_semantic"`
	EstimatedLinesSaved int      `json:"estimated_lines_saved"`
}

type ruleSuggestion struct {
	ID                string
	File              string
	Kind              string
	Tier              string
	FalsePositiveCost int
	Tests             int
	FileLines         int
}

type ruleClassFact struct {
	Name      string
	File      string
	Tests     int
	FileLines int
	Source    string
}

type ruleCensus struct {
	CSFiles          int
	TopClasses       int
	ClassesWithTests int
	TestAttributes   int
	TreeLines        int
	Classes          map[string]*ruleClassFact
	Tested           map[string]*ruleClassFact
}

var (
	ruleClassRe = regexp.MustCompile(
		`^(?:public|internal|private|protected)[A-Za-z ]*(class|record|struct|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)`)
	ruleTestRe = regexp.MustCompile(`^\s*\[Test`)
	ruleTagRe  = regexp.MustCompile(`<[^>]+>`)
)

func ruleTiersCensus(repo string) (ruleCensus, error) {
	census := ruleCensus{
		Classes: map[string]*ruleClassFact{},
		Tested:  map[string]*ruleClassFact{},
	}
	tree := filepath.Join(repo, "tests", "Harbor.Architecture.Tests")
	var files []string
	err := filepath.WalkDir(tree, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			name := d.Name()
			if name == "bin" || name == "obj" {
				return filepath.SkipDir
			}
			return nil
		}
		if strings.HasSuffix(d.Name(), ".cs") {
			files = append(files, path)
		}
		return nil
	})
	if err != nil {
		return census, err
	}
	sort.Strings(files)
	classNames := map[string]bool{}
	testCounts := map[string]int{}
	for _, path := range files {
		data, err := os.ReadFile(path)
		if err != nil {
			return census, err
		}
		text := string(data)
		fileLines := strings.Count(text, "\n")
		census.TreeLines += fileLines
		rel, err := filepath.Rel(repo, path)
		if err != nil {
			return census, err
		}
		rel = filepath.ToSlash(rel)
		current := ""
		for _, line := range splitLikeReadLine(text) {
			if m := ruleClassRe.FindStringSubmatch(line); m != nil {
				current = m[2]
				if m[1] == "class" {
					classNames[current] = true
					if _, ok := census.Classes[current]; !ok {
						census.Classes[current] = &ruleClassFact{
							Name:      current,
							File:      rel,
							FileLines: fileLines,
							Source:    text,
						}
					}
				}
			}
			if ruleTestRe.MatchString(line) {
				census.TestAttributes++
				if current != "" && classNames[current] {
					testCounts[current]++
				}
			}
		}
	}
	census.CSFiles = len(files)
	census.TopClasses = len(classNames)
	for name, fact := range census.Classes {
		fact.Tests = testCounts[name]
		if fact.Tests > 0 {
			census.Tested[name] = fact
		}
	}
	census.ClassesWithTests = len(census.Tested)
	return census, nil
}

func splitLikeReadLine(text string) []string {
	if text == "" {
		return nil
	}
	var out []string
	start := 0
	for i := 0; i < len(text); i++ {
		c := text[i]
		if c == '\r' {
			out = append(out, text[start:i])
			if i+1 < len(text) && text[i+1] == '\n' {
				i++
			}
			start = i + 1
			continue
		}
		if c == '\n' {
			out = append(out, text[start:i])
			start = i + 1
		}
	}
	if start < len(text) {
		out = append(out, text[start:])
	}
	return out
}

func inferRuleKind(name string) string {
	lower := strings.ToLower(name)
	switch {
	case lower == "scanruletests",
		strings.HasSuffix(lower, "equivalencetests"),
		strings.HasSuffix(lower, "paritytests"),
		strings.HasSuffix(lower, "instrumentationtests"),
		strings.HasSuffix(lower, "positivecontroltests"),
		strings.HasSuffix(lower, "controltests"),
		strings.HasSuffix(lower, "freshnesstests"),
		strings.HasSuffix(lower, "snapshottests"),
		strings.HasSuffix(lower, "strippertests"),
		strings.HasSuffix(lower, "sweepmeasurement"):
		return "instrument-self-test"
	default:
		return "guard"
	}
}

func inferRuleTierCost(kind string) (string, int) {
	if kind == "instrument-self-test" {
		return "A", 0
	}
	return "B", 1
}

func inferSemanticKind(source string) *string {
	lower := strings.ToLower(source)
	if strings.Contains(lower, "getreferencedassemblies") ||
		strings.Contains(lower, "assembly.load") ||
		strings.Contains(lower, "gettypes(") ||
		strings.Contains(lower, "getproperties(") ||
		strings.Contains(lower, "getfields(") ||
		strings.Contains(lower, "mono.cecil") ||
		strings.Contains(lower, "system.reflection") {
		kind := "il-probe"
		return &kind
	}
	return nil
}

func ruleSummaryForClass(text, name string) string {
	lines := splitLikeReadLine(text)
	index := -1
	for i, line := range lines {
		if m := ruleClassRe.FindStringSubmatch(line); m != nil && m[1] == "class" && m[2] == name {
			index = i
			break
		}
	}
	if index < 0 {
		return ""
	}
	var doc []string
	for i := index - 1; i >= 0; i-- {
		trimmed := strings.TrimSpace(lines[i])
		if strings.HasPrefix(trimmed, "///") {
			doc = append([]string{trimmed}, doc...)
			continue
		}
		if trimmed == "" || strings.HasPrefix(trimmed, "[") {
			continue
		}
		break
	}
	if len(doc) == 0 {
		return ""
	}
	joined := strings.Join(doc, "\n")
	start := strings.Index(joined, "<summary>")
	end := strings.Index(joined, "</summary>")
	if start < 0 || end <= start {
		return ""
	}
	raw := joined[start+len("<summary>") : end]
	raw = strings.ReplaceAll(raw, "///", " ")
	raw = ruleTagRe.ReplaceAllString(raw, " ")
	return strings.Join(strings.Fields(raw), " ")
}

func ruleHeaderLead(text string) string {
	for _, line := range splitLikeReadLine(text) {
		trimmed := strings.TrimSpace(line)
		if trimmed == "" {
			continue
		}
		if !strings.HasPrefix(trimmed, "//") {
			return ""
		}
		lead := strings.TrimSpace(strings.TrimPrefix(trimmed, "//"))
		if i := strings.Index(lead, " — "); i >= 0 {
			lead = strings.TrimSpace(lead[i+len(" — "):])
		} else if i := strings.Index(lead, " - "); i >= 0 {
			lead = strings.TrimSpace(lead[i+len(" - "):])
		}
		return lead
	}
	return ""
}

func ruleTestMethodNames(text string) []string {
	lines := splitLikeReadLine(text)
	var names []string
	pending := false
	for _, line := range lines {
		if ruleTestRe.MatchString(line) {
			pending = true
			continue
		}
		if !pending {
			continue
		}
		trimmed := strings.TrimSpace(line)
		if trimmed == "" || strings.HasPrefix(trimmed, "[") || strings.HasPrefix(trimmed, "//") {
			continue
		}
		pending = false
		open := strings.Index(trimmed, "(")
		if open <= 0 {
			continue
		}
		fields := strings.Fields(trimmed[:open])
		if len(fields) == 0 {
			continue
		}
		name := fields[len(fields)-1]
		valid := name != ""
		for i := 0; i < len(name); i++ {
			c := name[i]
			if !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || (i > 0 && c >= '0' && c <= '9')) {
				valid = false
				break
			}
		}
		if valid {
			names = append(names, name)
		}
	}
	return names
}

func inferRuleEntry(fact *ruleClassFact) ruleTiersEntry {
	kind := inferRuleKind(fact.Name)
	tier, cost := inferRuleTierCost(kind)
	summary := ruleSummaryForClass(fact.Source, fact.Name)
	lead := ruleHeaderLead(fact.Source)
	subject := summary
	if subject == "" {
		subject = lead
	}
	if subject == "" {
		subject = fmt.Sprintf("Auto-suggested subject for %s; confirm from the test file.", fact.Name)
	}
	testNames := ruleTestMethodNames(fact.Source)
	checks := "Auto-suggested: confirm what this test class checks."
	if len(testNames) > 0 {
		shown := testNames
		extra := 0
		if len(shown) > 8 {
			extra = len(shown) - 8
			shown = shown[:8]
		}
		checks = "Auto-suggested from the [Test] methods: " + strings.Join(shown, ", ")
		if extra > 0 {
			checks += fmt.Sprintf(" and %d more", extra)
		}
		checks += "."
	}
	evidence := "auto-suggested by gen-artifacts from the tree; confirm tier, subject and checks"
	if lead != "" {
		evidence = "auto-suggested by gen-artifacts; file header: " + lead
	}
	semanticKind := inferSemanticKind(fact.Source)
	return ruleTiersEntry{
		ID:                  fact.Name,
		File:                fact.File,
		Kind:                kind,
		Note:                nil,
		Tests:               fact.Tests,
		FileLines:           fact.FileLines,
		Subject:             subject,
		Checks:              checks,
		DefectSignal:        "Auto-suggested by gen-artifacts; confirm the defect this rule catches.",
		RefactorSignal:      "Auto-suggested by gen-artifacts; confirm whether an innocent change needs a manual edit.",
		FalsePositiveCost:   cost,
		Tier:                tier,
		Evidence:            []string{evidence},
		SemanticCandidate:   false,
		SemanticKind:        semanticKind,
		AlreadySemantic:     semanticKind != nil,
		EstimatedLinesSaved: 0,
	}
}

func marshalRuleEntry(entry ruleTiersEntry) (json.RawMessage, error) {
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(entry); err != nil {
		return nil, err
	}
	return json.RawMessage(bytes.TrimSpace(buf.Bytes())), nil
}

func renderRuleTiers(repo string) (string, []ruleSuggestion, []string) {
	data, err := os.ReadFile(filepath.Join(repo, filepath.FromSlash(ruleTiersPath)))
	if err != nil {
		return "", nil, []string{fmt.Sprintf("rule-tiers: cannot read %s: %v", ruleTiersPath, err)}
	}
	var doc ruleTiersDoc
	if err := json.Unmarshal(data, &doc); err != nil {
		return "", nil, []string{fmt.Sprintf("rule-tiers: cannot parse %s: %v", ruleTiersPath, err)}
	}
	census, err := ruleTiersCensus(repo)
	if err != nil {
		return "", nil, []string{fmt.Sprintf("rule-tiers: cannot walk the architecture tree: %v", err)}
	}

	var problems []string
	type ruleRow struct {
		raw     json.RawMessage
		entry   ruleTiersEntry
		changed bool
	}
	var rows []ruleRow
	ids := map[string]bool{}
	for _, raw := range doc.Rules {
		var entry ruleTiersEntry
		if err := json.Unmarshal(raw, &entry); err != nil {
			problems = append(problems, fmt.Sprintf("rule-tiers: malformed rule entry: %v", err))
			continue
		}
		changed := false
		if fact, ok := census.Classes[entry.ID]; ok {
			if entry.File != fact.File {
				entry.File = fact.File
				changed = true
			}
			if entry.Tests != fact.Tests {
				entry.Tests = fact.Tests
				changed = true
			}
			if entry.FileLines != fact.FileLines {
				entry.FileLines = fact.FileLines
				changed = true
			}
		}
		ids[entry.ID] = true
		rows = append(rows, ruleRow{raw: raw, entry: entry, changed: changed})
	}

	var missing []string
	for name := range census.Tested {
		if !ids[name] {
			missing = append(missing, name)
		}
	}
	sort.Strings(missing)
	var suggestions []ruleSuggestion
	for _, name := range missing {
		fact := census.Tested[name]
		entry := inferRuleEntry(fact)
		suggestions = append(suggestions, ruleSuggestion{
			ID:                entry.ID,
			File:              entry.File,
			Kind:              entry.Kind,
			Tier:              entry.Tier,
			FalsePositiveCost: entry.FalsePositiveCost,
			Tests:             entry.Tests,
			FileLines:         entry.FileLines,
		})
		rows = append(rows, ruleRow{entry: entry, changed: true})
	}
	sort.SliceStable(rows, func(i, j int) bool {
		return rows[i].entry.ID < rows[j].entry.ID
	})

	encoded := make([]json.RawMessage, len(rows))
	for i, row := range rows {
		if !row.changed && row.raw != nil {
			encoded[i] = row.raw
			continue
		}
		raw, err := marshalRuleEntry(row.entry)
		if err != nil {
			return "", suggestions, []string{fmt.Sprintf("rule-tiers: cannot encode entry %s: %v", row.entry.ID, err)}
		}
		encoded[i] = raw
	}
	doc.Rules = encoded

	guardTiers := map[string]int{}
	allTiers := map[string]int{}
	guardCosts := map[string]int{}
	guards := 0
	instrumentSelfTests := 0
	engineOrProbe := 0
	seen := map[string]bool{}
	for _, row := range rows {
		entry := row.entry
		if seen[entry.ID] {
			problems = append(problems, fmt.Sprintf("rule-tiers: duplicate id %q", entry.ID))
		}
		seen[entry.ID] = true
		if entry.Tier != "A" && entry.Tier != "B" && entry.Tier != "C" {
			problems = append(problems, fmt.Sprintf("rule-tiers: %s has invalid tier %q", entry.ID, entry.Tier))
		}
		if entry.FalsePositiveCost < 0 || entry.FalsePositiveCost > 2 {
			problems = append(problems, fmt.Sprintf("rule-tiers: %s has invalid false_positive_cost %d", entry.ID, entry.FalsePositiveCost))
		}
		if entry.Tier == "A" && entry.FalsePositiveCost != 0 {
			problems = append(problems, fmt.Sprintf("rule-tiers: tier-A entry %s must have false_positive_cost 0", entry.ID))
		}
		switch entry.Kind {
		case "guard":
			guards++
			guardTiers[entry.Tier]++
			guardCosts[strconv.Itoa(entry.FalsePositiveCost)]++
		case "instrument-self-test":
			instrumentSelfTests++
		case "engine", "probe":
			engineOrProbe++
		}
		allTiers[entry.Tier]++
		if _, err := os.Stat(filepath.Join(repo, filepath.FromSlash(entry.File))); err != nil {
			problems = append(problems, fmt.Sprintf("rule-tiers: entry %s names missing file %s", entry.ID, entry.File))
		}
		if entry.Kind != "engine" && entry.Kind != "probe" && census.Tested[entry.ID] == nil {
			problems = append(problems, fmt.Sprintf("rule-tiers: entry %s does not name a live test-bearing class", entry.ID))
		}
	}

	doc.Population.CSFiles = census.CSFiles
	doc.Population.TopLevelClasses = census.TopClasses
	doc.Population.ClassesWithTests = census.ClassesWithTests
	doc.Population.HelperClassesWithoutTest = census.TopClasses - census.ClassesWithTests
	doc.Population.TestAttributes = census.TestAttributes
	doc.Population.TreeLines = census.TreeLines
	doc.Population.Guards = guards
	doc.Population.InstrumentSelfTests = instrumentSelfTests
	doc.Population.EngineOrProbe = engineOrProbe
	doc.TierCounts = map[string]int{
		"A": guardTiers["A"], "B": guardTiers["B"], "C": guardTiers["C"],
	}
	doc.AllEntryTierCounts = map[string]int{
		"A": allTiers["A"], "B": allTiers["B"], "C": allTiers["C"],
	}
	doc.FalsePositiveCostCounts = map[string]int{
		"0": guardCosts["0"], "1": guardCosts["1"], "2": guardCosts["2"],
	}

	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	if err := enc.Encode(doc); err != nil {
		return "", suggestions, []string{fmt.Sprintf("rule-tiers: cannot encode: %v", err)}
	}
	return buf.String(), suggestions, problems
}

// ---------------------------------------------------------------------------
// docs/IPC_UNION_POINTS.json
// ---------------------------------------------------------------------------

type ipcTag struct {
	Tag    int    `json:"tag"`
	Member string `json:"member"`
}

type ipcUnion struct {
	Name        string   `json:"name"`
	Declaration string   `json:"declaration"`
	Source      string   `json:"source"`
	Tags        []ipcTag `json:"tags"`
}

type ipcKindMember struct {
	Name  string `json:"name"`
	Value int    `json:"value"`
}

type ipcKindEnum struct {
	Name    string          `json:"name"`
	Source  string          `json:"source"`
	Members []ipcKindMember `json:"members"`
}

type ipcDocument struct {
	SchemaVersion int           `json:"schemaVersion"`
	Unions        []ipcUnion    `json:"unions"`
	KindEnums     []ipcKindEnum `json:"kindEnums"`
}

var (
	ipcNamespaceRe  = regexp.MustCompile(`(?m)^[ \t]*namespace[ \t]+([A-Za-z_][A-Za-z0-9_.]*)`)
	ipcUnionGroupRe = regexp.MustCompile(
		`(?s)((?:` +
			`\[(?:global::)?(?:MessagePack\.)?UnionTag\(\s*typeof\(\s*(?:global::)?[A-Za-z_][A-Za-z0-9_.]*\s*\)\s*,\s*-?\d+\s*\)\s*\]\s*` +
			`|\[(?:global::)?(?:MessagePack\.)?UnionTag<\s*(?:global::)?[A-Za-z_][A-Za-z0-9_.]*\s*>\s*\(\s*-?\d+\s*\)\s*\]\s*` +
			`)+)` +
			`(?:(?:public|internal|private|protected|sealed|abstract|partial|static)\s+)*` +
			`(?:record|class|struct)\s+([A-Za-z_][A-Za-z0-9_]*)`)
	ipcUnionTagRe = regexp.MustCompile(
		`\[(?:global::)?(?:MessagePack\.)?UnionTag\(\s*typeof\(\s*((?:global::)?[A-Za-z_][A-Za-z0-9_.]*)\s*\)\s*,\s*(-?\d+)\s*\)\s*\]` +
			`|\[(?:global::)?(?:MessagePack\.)?UnionTag<\s*((?:global::)?[A-Za-z_][A-Za-z0-9_.]*)\s*>\s*\(\s*(-?\d+)\s*\)\s*\]`)
	ipcKindEnumRe   = regexp.MustCompile(`(?s)enum\s+HarborEventKind\s*\{(.*?)\}`)
	ipcKindMemberRe = regexp.MustCompile(`([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(-?\d+)`)
)

func ipcFiles(repo string) ([]string, error) {
	root := filepath.Join(repo, "src")
	var files []string
	err := filepath.WalkDir(root, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			if os.IsNotExist(err) {
				return nil
			}
			return err
		}
		if d.IsDir() {
			if d.Name() == "bin" || d.Name() == "obj" {
				return filepath.SkipDir
			}
			return nil
		}
		if strings.HasSuffix(d.Name(), ".cs") {
			files = append(files, path)
		}
		return nil
	})
	if err != nil {
		return nil, err
	}
	sort.Strings(files)
	return files, nil
}

func scanIPCUnions(repo string) (ipcDocument, []string, error) {
	files, err := ipcFiles(repo)
	if err != nil {
		return ipcDocument{}, nil, err
	}
	doc := ipcDocument{SchemaVersion: 1, Unions: []ipcUnion{}, KindEnums: []ipcKindEnum{}}
	var problems []string
	for _, path := range files {
		data, err := os.ReadFile(path)
		if err != nil {
			return doc, nil, err
		}
		text := string(data)
		rel, err := filepath.Rel(repo, path)
		if err != nil {
			return doc, nil, err
		}
		rel = filepath.ToSlash(rel)
		namespace := ""
		if m := ipcNamespaceRe.FindStringSubmatch(text); m != nil {
			namespace = m[1]
		}
		for _, m := range ipcUnionGroupRe.FindAllStringSubmatch(text, -1) {
			declaration := m[2]
			name := declaration
			if namespace != "" {
				name = namespace + "." + declaration
			}
			union := ipcUnion{Name: name, Declaration: declaration, Source: rel, Tags: []ipcTag{}}
			seenTag := map[int]bool{}
			seenMember := map[string]bool{}
			for _, tm := range ipcUnionTagRe.FindAllStringSubmatch(m[1], -1) {
				member := tm[1]
				tagText := tm[2]
				if member == "" {
					member = tm[3]
					tagText = tm[4]
				}
				tag, err := strconv.Atoi(tagText)
				if err != nil {
					continue
				}
				if idx := strings.LastIndex(member, "."); idx >= 0 {
					member = member[idx+1:]
				}
				if seenTag[tag] {
					problems = append(problems, fmt.Sprintf("ipc-unions: %s repeats union tag %d", name, tag))
				}
				if seenMember[member] {
					problems = append(problems, fmt.Sprintf("ipc-unions: %s repeats member %s", name, member))
				}
				seenTag[tag] = true
				seenMember[member] = true
				union.Tags = append(union.Tags, ipcTag{Tag: tag, Member: member})
			}
			doc.Unions = append(doc.Unions, union)
		}
		for _, em := range ipcKindEnumRe.FindAllStringSubmatch(text, -1) {
			enum := ipcKindEnum{Name: "HarborEventKind", Source: rel, Members: []ipcKindMember{}}
			if namespace != "" {
				enum.Name = namespace + ".HarborEventKind"
			}
			for _, mm := range ipcKindMemberRe.FindAllStringSubmatch(em[1], -1) {
				value, err := strconv.Atoi(mm[2])
				if err != nil {
					continue
				}
				enum.Members = append(enum.Members, ipcKindMember{Name: mm[1], Value: value})
			}
			doc.KindEnums = append(doc.KindEnums, enum)
		}
	}
	sort.Slice(doc.Unions, func(i, j int) bool {
		if doc.Unions[i].Source != doc.Unions[j].Source {
			return doc.Unions[i].Source < doc.Unions[j].Source
		}
		return doc.Unions[i].Name < doc.Unions[j].Name
	})
	sort.Slice(doc.KindEnums, func(i, j int) bool {
		return doc.KindEnums[i].Name < doc.KindEnums[j].Name
	})
	return doc, problems, nil
}

func renderIPCUnions(repo string) (string, []string, error) {
	doc, problems, err := scanIPCUnions(repo)
	if err != nil {
		return "", nil, err
	}
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	if err := enc.Encode(doc); err != nil {
		return "", nil, err
	}
	return buf.String(), problems, nil
}

func countIPCUnions(repo string) (int, int, error) {
	doc, _, err := scanIPCUnions(repo)
	if err != nil {
		return 0, 0, err
	}
	tags := 0
	for _, u := range doc.Unions {
		tags += len(u.Tags)
	}
	return len(doc.Unions), tags, nil
}
