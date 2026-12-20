package archrules

import (
	"fmt"
	"regexp"
	"sort"
	"strings"
	"unicode"

	"harbor.local/gates/internal/archscan"
)

const (
	panelSeamMember       = "OnKey"
	panelMaxEnclosingWalk = 400
)

var (
	panelHandOffSite = regexp.MustCompile(
		`(?P<recv>[A-Za-z_]\w*)\s*\.\s*OnKey\s*\(`)
	panelMemberDeclaration = regexp.MustCompile(
		`\b(?:public|internal|private|protected)\s+(?:static\s+|sealed\s+|override\s+|virtual\s+|async\s+|new\s+|partial\s+)*[A-Za-z_][A-Za-z0-9_<>\[\],.? \t]*?\s+(?P<name>[A-Za-z_]\w*)\s*\(`)
	panelCallSite = regexp.MustCompile(
		`(?P<name>[A-Za-z_]\w*)\s*\(`)
	panelTypeQualifiedCall = regexp.MustCompile(
		`(?P<type>[A-Z][A-Za-z_0-9]*)\s*\.\s*(?P<name>[A-Za-z_]\w*)\s*\(`)
	panelTypeDeclaration = regexp.MustCompile(
		`^[ \t]*(?:public|internal|private|protected)?[ \t]*(?:sealed\s+|static\s+|abstract\s+|partial\s+|readonly\s+|record\s+)*(?:class|struct|interface|enum|record)\s+(?P<name>[A-Za-z_]\w*)`)
)

type keyHandOff struct {
	File      string
	Line      int
	Receiver  string
	Performer string
}

type productMethod struct {
	File string
	Name string
}

func (m productMethod) String() string {
	return m.File + ":" + m.Name
}

type orphanHandOff struct {
	HandOff keyHandOff
	Verdict string
	Chain   []string
}

type keyRouteReport struct {
	FilesScanned int
	HandOffs     []keyHandOff
	Orphans      []orphanHandOff
}

type acknowledgedDebt struct {
	File    string
	Name    string
	OwnedBy string
}

var panelLedger = []acknowledgedDebt{
	{
		File:    "src/Harbor.Tui.CellForge.Primitives/Chat/Rendering/OverlayStack.cs",
		Name:    "RouteKey",
		OwnedBy: "#812 — the chat's host-routing API (#436 moved it out of the engine with the chat-owned rendering); the two live layers are reached directly by ReplInputLoop",
	},
	{
		File:    "src/Harbor.Tui.CellForge/Chat/Panels/CellForgePanelAdapter.cs",
		Name:    "RouteKey",
		OwnedBy: "#857 — the panel key route; wire it or delete IPanelProvider.OnKey",
	},
}

type panelFile struct {
	Rel   string
	Lines []string
}

func panelProductFiles(snap *archscan.Snapshot) ([]panelFile, error) {
	paths, err := snap.ProductCsFiles()
	if err != nil {
		return nil, err
	}
	return panelFilesFromPaths(snap, paths), nil
}

func panelTestFiles(snap *archscan.Snapshot) ([]panelFile, error) {
	paths, err := snap.TestCsFiles()
	if err != nil {
		return nil, err
	}
	return panelFilesFromPaths(snap, paths), nil
}

func panelFilesFromPaths(snap *archscan.Snapshot, paths []string) []panelFile {
	out := make([]panelFile, 0, len(paths))
	for _, rel := range paths {
		view, ok := snap.File(rel)
		if !ok {
			continue
		}
		out = append(out, panelFile{Rel: rel, Lines: view.StrippedNewlineLines()})
	}
	return out
}

func panelTypeMatch(line string) (string, bool) {
	match := panelTypeDeclaration.FindStringSubmatch(line)
	if match == nil {
		return "", false
	}
	name := match[1]
	return name, name != ""
}

func panelMemberMatch(line string) (string, bool) {
	match := panelMemberDeclaration.FindStringSubmatch(line)
	if match == nil {
		return "", false
	}
	name := match[1]
	return name, name != ""
}

func panelEnclosingMethod(lines []string, index int) (string, bool) {
	floor := index - panelMaxEnclosingWalk
	if floor < 0 {
		floor = 0
	}
	for i := index; i >= floor; i-- {
		if name, ok := panelMemberMatch(lines[i]); ok {
			return name, true
		}
	}
	return "", false
}

func panelBuildTypeOwner(sources []panelFile) map[string][]string {
	owner := map[string][]string{}
	for _, source := range sources {
		for _, line := range source.Lines {
			name, ok := panelTypeMatch(line)
			if !ok {
				continue
			}
			owners := owner[name]
			found := false
			for _, existing := range owners {
				if existing == source.Rel {
					found = true
					break
				}
			}
			if !found {
				owner[name] = append(owners, source.Rel)
			}
		}
	}
	return owner
}

type panelCall struct {
	name  string
	start int
	end   int
}

func panelCalls(line string) []panelCall {
	matches := panelCallSite.FindAllStringSubmatchIndex(line, -1)
	out := make([]panelCall, 0, len(matches))
	for _, match := range matches {
		start := match[0]
		if start > 0 {
			prev := line[start-1]
			if (prev >= 'A' && prev <= 'Z') ||
				(prev >= 'a' && prev <= 'z') ||
				(prev >= '0' && prev <= '9') ||
				prev == '_' {
				continue
			}
		}
		out = append(out, panelCall{
			name:  line[match[2]:match[3]],
			start: start,
			end:   match[1],
		})
	}
	return out
}

func panelQualifiedOwner(line, memberName string, typeOwner map[string][]string) (string, bool) {
	for _, match := range panelTypeQualifiedCall.FindAllStringSubmatch(line, -1) {
		if match[2] != memberName {
			continue
		}
		if match[1] == "" {
			continue
		}
		if owners, ok := typeOwner[match[1]]; ok && len(owners) > 0 {
			return owners[0], true
		}
	}
	return "", false
}

func panelCallers(sources []panelFile, target productMethod, typeOwner map[string][]string) ([]productMethod, bool) {
	found := map[productMethod]bool{}
	unattributed := false

	for _, source := range sources {
		for i, line := range source.Lines {
			if !strings.Contains(line, target.Name) {
				continue
			}
			declaredName, isDeclaration := panelMemberMatch(line)
			isDeclaration = isDeclaration && declaredName == target.Name

			for _, call := range panelCalls(line) {
				if call.name != target.Name || isDeclaration {
					continue
				}
				qualified, hasQualified := panelQualifiedOwner(line, target.Name, typeOwner)
				var owner string
				if hasQualified {
					if qualified != target.File {
						continue
					}
					owner = qualified
				} else if source.Rel == target.File {
					owner = source.Rel
				} else {
					unattributed = true
					continue
				}

				enclosing, ok := panelEnclosingMethod(source.Lines, i)
				if !ok || enclosing == target.Name {
					unattributed = true
					continue
				}
				found[productMethod{File: owner, Name: enclosing}] = true
			}
		}
	}

	ordered := make([]productMethod, 0, len(found))
	for method := range found {
		ordered = append(ordered, method)
	}
	sort.Slice(ordered, func(i, j int) bool {
		return ordered[i].String() < ordered[j].String()
	})
	return ordered, unattributed
}

func panelScan(sources []panelFile) keyRouteReport {
	typeOwner := panelBuildTypeOwner(sources)
	var handOffs []keyHandOff
	for _, source := range sources {
		for i, line := range source.Lines {
			for _, match := range panelHandOffSite.FindAllStringSubmatch(line, -1) {
				performer, ok := panelEnclosingMethod(source.Lines, i)
				if !ok {
					continue
				}
				handOffs = append(handOffs, keyHandOff{
					File:      source.Rel,
					Line:      i + 1,
					Receiver:  match[1],
					Performer: performer,
				})
			}
		}
	}

	performers := map[productMethod]bool{}
	for _, handOff := range handOffs {
		performers[productMethod{File: handOff.File, Name: handOff.Performer}] = true
	}

	var orphans []orphanHandOff
	for _, handOff := range handOffs {
		performer := productMethod{File: handOff.File, Name: handOff.Performer}
		callers, unattributed := panelCallers(sources, performer, typeOwner)
		if unattributed {
			continue
		}

		var wayIn []productMethod
		for _, caller := range callers {
			if !performers[caller] {
				wayIn = append(wayIn, caller)
			}
		}
		if len(wayIn) == 0 {
			orphans = append(orphans, orphanHandOff{
				HandOff: handOff,
				Verdict: "no product method outside the hand-off chain calls the method that performs it",
				Chain:   []string{handOff.Performer},
			})
			continue
		}

		entered := false
		for _, caller := range wayIn {
			second, secondUnattributed := panelCallers(sources, caller, typeOwner)
			if secondUnattributed || len(second) > 0 {
				entered = true
				break
			}
		}
		if entered {
			continue
		}

		names := make([]string, 0, len(wayIn))
		for _, caller := range wayIn {
			names = append(names, caller.Name)
		}
		sort.Strings(names)
		chain := append([]string{handOff.Performer}, names...)
		orphans = append(orphans, orphanHandOff{
			HandOff: handOff,
			Verdict: "the only product callers of the method that performs it are called by nothing " +
				"themselves — the chain never reaches a host",
			Chain: chain,
		})
	}

	return keyRouteReport{
		FilesScanned: len(sources),
		HandOffs:     handOffs,
		Orphans:      orphans,
	}
}

func panelPartitionDebt(report keyRouteReport) ([]orphanHandOff, []acknowledgedDebt) {
	acknowledged := map[productMethod]bool{}
	for _, entry := range panelLedger {
		acknowledged[productMethod{File: entry.File, Name: entry.Name}] = true
	}

	var undeclared []orphanHandOff
	for _, orphan := range report.Orphans {
		if !acknowledged[productMethod{File: orphan.HandOff.File, Name: orphan.HandOff.Performer}] {
			undeclared = append(undeclared, orphan)
		}
	}

	orphanMethods := map[productMethod]bool{}
	for _, orphan := range report.Orphans {
		orphanMethods[productMethod{File: orphan.HandOff.File, Name: orphan.HandOff.Performer}] = true
	}
	var stale []acknowledgedDebt
	for _, entry := range panelLedger {
		if !orphanMethods[productMethod{File: entry.File, Name: entry.Name}] {
			stale = append(stale, entry)
		}
	}
	return undeclared, stale
}

func panelInvokes(line, name string) bool {
	if !strings.Contains(line, name) {
		return false
	}
	for _, call := range panelCalls(line) {
		if call.name == name {
			return true
		}
	}
	return false
}

func panelTestsThatDriveOnlyDeadRoutes(report keyRouteReport, testSources []panelFile) []string {
	deadSet := map[string]bool{}
	for _, orphan := range report.Orphans {
		for _, name := range orphan.Chain {
			deadSet[name] = true
		}
	}
	dead := make([]string, 0, len(deadSet))
	for name := range deadSet {
		dead = append(dead, name)
	}
	sort.Strings(dead)

	orphanedNames := map[string]bool{}
	for _, orphan := range report.Orphans {
		orphanedNames[orphan.HandOff.Performer] = true
	}
	sharedWithLive := map[string]bool{}
	for _, handOff := range report.HandOffs {
		if !orphanedNames[handOff.Performer] {
			sharedWithLive[handOff.Performer] = true
		}
	}

	hits := map[string]bool{}
	for _, source := range testSources {
		current := ""
		armed := false
		for _, line := range source.Lines {
			trimmed := strings.TrimLeftFunc(line, unicode.IsSpace)
			if strings.HasPrefix(trimmed, "[") {
				armed = true
				continue
			}
			if name, ok := panelMemberMatch(line); ok {
				if armed {
					current = name
				} else {
					current = ""
				}
				armed = false
				continue
			}
			if current == "" {
				continue
			}
			for _, name := range dead {
				if sharedWithLive[name] || !panelInvokes(line, name) {
					continue
				}
				hits[fmt.Sprintf("%s::%s → %s()", source.Rel, current, name)] = true
			}
		}
	}

	for _, name := range dead {
		if sharedWithLive[name] {
			hits[fmt.Sprintf(
				"(not attributed: '%s' is also carried by a hand-off the product CAN reach, so a test calling it by that name cannot be told apart)",
				name)] = true
		}
	}

	result := make([]string, 0, len(hits))
	for hit := range hits {
		result = append(result, hit)
	}
	sort.Strings(result)
	return result
}

func evaluatePanelKey(snap *archscan.Snapshot) ([]string, error) {
	product, err := panelProductFiles(snap)
	if err != nil {
		return nil, err
	}
	report := panelScan(product)
	undeclared, stale := panelPartitionDebt(report)

	var findings []string
	for _, orphan := range undeclared {
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] %s:%d — %s.%s() inside %s: %s",
			orphan.HandOff.File, orphan.HandOff.Line, orphan.HandOff.Receiver,
			panelSeamMember, orphan.HandOff.Performer, orphan.Verdict))
	}
	for _, entry := range stale {
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] stale ledger entry %s:%s (owned by %s)",
			entry.File, entry.Name, entry.OwnedBy))
	}

	if report.FilesScanned <= 500 {
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] non-vacuity: read %d product files, floor is > 500 — the walk is broken",
			report.FilesScanned))
	}
	if len(report.HandOffs) < 2 {
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] non-vacuity: found %d OnKey hand-off(s), floor is 2 — the seam scan is broken",
			len(report.HandOffs)))
	}

	tests, err := panelTestFiles(snap)
	if err != nil {
		return nil, err
	}
	if len(tests) <= 500 {
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] non-vacuity: read %d test files, floor is > 500 — the test-tree walk is broken",
			len(tests)))
	}
	hits := panelTestsThatDriveOnlyDeadRoutes(report, tests)
	if len(hits) < 12 {
		detail := "(none)"
		if len(hits) > 0 {
			detail = strings.Join(hits, " | ")
		}
		findings = append(findings, fmt.Sprintf(
			"[panel-key-route] non-vacuity: %d test(s) drive an unreachable router, floor is 12; named: %s",
			len(hits), detail))
	}

	return findings, nil
}
