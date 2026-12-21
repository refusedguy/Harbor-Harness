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

func generate(repo string) ([]artifact, []string, error) {
	seam := genseamgraph.Render(repo)
	plugins := genplugininventory.Render(repo)
	tiers, tierProblems := renderRuleTiers(repo)
	ipc, ipcProblems, err := renderIPCUnions(repo)
	if err != nil {
		return nil, nil, err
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
	return arts, problems, nil
}

func writeAll(repo string) int {
	arts, problems, err := generate(repo)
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
	arts, problems, err := generate(repo)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return gate.Broken
	}
	if len(problems) > 0 {
		for _, p := range problems {
			fmt.Println("FAIL:", p)
		}
	}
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
	ID                string `json:"id"`
	File              string `json:"file"`
	Kind              string `json:"kind"`
	Tier              string `json:"tier"`
	FalsePositiveCost int    `json:"false_positive_cost"`
}

var (
	ruleClassRe = regexp.MustCompile(
		`^(?:public|internal|private|protected)[A-Za-z ]*(class|record|struct|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)`)
	ruleTestRe = regexp.MustCompile(`^\s*\[Test`)
)

func ruleTiersCensus(repo string) (int, int, int, int, int, map[string]bool, error) {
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
		return 0, 0, 0, 0, 0, nil, err
	}
	sort.Strings(files)
	classNames := map[string]bool{}
	tested := map[string]bool{}
	treeLines := 0
	testAttributes := 0
	for _, path := range files {
		data, err := os.ReadFile(path)
		if err != nil {
			return 0, 0, 0, 0, 0, nil, err
		}
		text := string(data)
		treeLines += strings.Count(text, "\n")
		current := ""
		for _, line := range splitLikeReadLine(text) {
			if m := ruleClassRe.FindStringSubmatch(line); m != nil {
				current = m[2]
				if m[1] == "class" {
					classNames[current] = true
				}
			}
			if ruleTestRe.MatchString(line) {
				testAttributes++
				if current != "" && classNames[current] {
					tested[current] = true
				}
			}
		}
	}
	return len(files), len(classNames), len(tested), testAttributes, treeLines, tested, nil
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

func renderRuleTiers(repo string) (string, []string) {
	data, err := os.ReadFile(filepath.Join(repo, filepath.FromSlash(ruleTiersPath)))
	if err != nil {
		return "", []string{fmt.Sprintf("rule-tiers: cannot read %s: %v", ruleTiersPath, err)}
	}
	var doc ruleTiersDoc
	if err := json.Unmarshal(data, &doc); err != nil {
		return "", []string{fmt.Sprintf("rule-tiers: cannot parse %s: %v", ruleTiersPath, err)}
	}
	csFiles, topClasses, withTests, testAttrs, treeLines, testedNames, err := ruleTiersCensus(repo)
	if err != nil {
		return "", []string{fmt.Sprintf("rule-tiers: cannot walk the architecture tree: %v", err)}
	}

	var problems []string
	ids := map[string]bool{}

	guardTiers := map[string]int{}
	allTiers := map[string]int{}
	guardCosts := map[string]int{}
	guards := 0
	instrumentSelfTests := 0
	engineOrProbe := 0
	for _, raw := range doc.Rules {
		var entry ruleTiersEntry
		if err := json.Unmarshal(raw, &entry); err != nil {
			problems = append(problems, fmt.Sprintf("rule-tiers: malformed rule entry: %v", err))
			continue
		}
		if ids[entry.ID] {
			problems = append(problems, fmt.Sprintf("rule-tiers: duplicate id %q", entry.ID))
		}
		ids[entry.ID] = true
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
		if entry.Kind != "engine" && entry.Kind != "probe" && !testedNames[entry.ID] {
			problems = append(problems, fmt.Sprintf("rule-tiers: entry %s does not name a live test-bearing class", entry.ID))
		}
	}
	var missing []string
	for name := range testedNames {
		if !ids[name] {
			missing = append(missing, name)
		}
	}
	sort.Strings(missing)
	for _, name := range missing {
		problems = append(problems, fmt.Sprintf("rule-tiers: test-bearing class %s has no ledger entry", name))
	}

	doc.Population.CSFiles = csFiles
	doc.Population.TopLevelClasses = topClasses
	doc.Population.ClassesWithTests = withTests
	doc.Population.HelperClassesWithoutTest = topClasses - withTests
	doc.Population.TestAttributes = testAttrs
	doc.Population.TreeLines = treeLines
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
		return "", []string{fmt.Sprintf("rule-tiers: cannot encode: %v", err)}
	}
	return buf.String(), problems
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
		`(?s)((?:\[Union\(\s*-?\d+\s*,\s*typeof\(\s*[A-Za-z_][A-Za-z0-9_.]*\s*\)\s*\)\s*\]\s*)+)` +
			`(?:(?:public|internal|private|protected|sealed|abstract|partial|static)\s+)*` +
			`(?:record|class|struct)\s+([A-Za-z_][A-Za-z0-9_]*)`)
	ipcUnionTagRe = regexp.MustCompile(
		`\[Union\(\s*(-?\d+)\s*,\s*typeof\(\s*([A-Za-z_][A-Za-z0-9_.]*)\s*\)\s*\)\s*\]`)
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
				tag, err := strconv.Atoi(tm[1])
				if err != nil {
					continue
				}
				member := tm[2]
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
