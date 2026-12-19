package archrules

import (
	"fmt"
	"path/filepath"
	"regexp"
	"strings"
	"unicode"
	"unicode/utf8"

	"harbor.local/gates/internal/archscan"
)

const approvalSelfFileName = "ApprovalGateWaiterRaceRules.cs"

var approvalMethodHeader = regexp.MustCompile(
	`\b(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?[A-Za-z0-9_<>\[\],.?]+[ \t]+(?P<name>\w+)[ \t]*\(`)

var approvalParkedWaiter = regexp.MustCompile(
	`(?:var|[A-Za-z0-9_<>\[\].]+)\s+(?P<waiter>\w+)\s*=\s*[^;]*?WaitForDecisionAsync\s*\(`)

var approvalWaiterCall = regexp.MustCompile(`WaitForDecisionAsync\s*\(`)

var approvalAwaitWaiter = regexp.MustCompile(`\bawait\s+(?P<waiter>\w+)\b`)

var approvalTerminalDisposition = regexp.MustCompile(
	`ApprovalDecisionDisposition\.(?P<disposition>AlreadyDecided|AlreadyCancelled)\b`)

type waiterRace struct {
	Line        int
	Method      string
	Waiter      string
	Disposition string
}

type approvalFileRace struct {
	File string
	Race waiterRace
}

func approvalIsExcluded(file string) bool {
	forward := strings.ReplaceAll(file, "\\", "/")
	native := strings.ReplaceAll(forward, "/", "\\")
	for _, path := range []string{forward, native} {
		if strings.Contains(path, "/obj/") ||
			strings.Contains(path, "/bin/") ||
			strings.Contains(path, "/.worktrees/") {
			return true
		}
	}
	return filepath.Base(forward) == approvalSelfFileName
}

func approvalFindRaces(source string) []waiterRace {
	return approvalFindRacesInStrippedCode(archscan.BlankComments(source))
}

func approvalFindRacesInStrippedCode(code string) []waiterRace {
	if !strings.Contains(code, "WaitForDecisionAsync") {
		return nil
	}
	return approvalFindRacesInStrippedCodeUnskipped(code)
}

func approvalFindRacesInStrippedCodeUnskipped(code string) []waiterRace {
	var races []waiterRace
	blanked := approvalBlankOutLiterals(code)

	for _, body := range approvalMethodBodies(blanked) {
		method := body.Name
		bodyText := blanked[body.Start:body.End]

		type span struct{ start, end int }
		var covered []span

		for _, match := range approvalParkedWaiter.FindAllStringSubmatchIndex(bodyText, -1) {
			waiter := bodyText[match[2]:match[3]]
			afterPark := match[1]
			covered = append(covered, span{match[0], match[1]})

			tail := bodyText[afterPark:]
			awaitedAt := -1
			for _, await := range approvalAwaitWaiter.FindAllStringSubmatchIndex(tail, -1) {
				if tail[await[2]:await[3]] == waiter {
					awaitedAt = await[0]
					break
				}
			}
			windowEnd := len(bodyText)
			if awaitedAt >= 0 {
				windowEnd = afterPark + awaitedAt
			}
			approvalAddRaces(&races, code, body.Start, bodyText, method, waiter, afterPark, windowEnd)
		}

		for _, call := range approvalWaiterCall.FindAllStringSubmatchIndex(bodyText, -1) {
			alreadyCovered := false
			for _, c := range covered {
				if call[0] >= c.start && call[0] < c.end {
					alreadyCovered = true
					break
				}
			}
			if alreadyCovered {
				continue
			}
			approvalAddRaces(&races, code, body.Start, bodyText, method, "<unnamed>", call[1], len(bodyText))
		}
	}

	return races
}

type approvalMethodBody struct {
	Name  string
	Start int
	End   int
}

func approvalMethodBodies(code string) []approvalMethodBody {
	var bodies []approvalMethodBody
	for _, header := range approvalMethodHeader.FindAllStringSubmatchIndex(code, -1) {
		name := code[header[2]:header[3]]
		open := header[1] - 1
		if open < 0 || open >= len(code) || code[open] != '(' {
			continue
		}
		close := approvalBalancedClose(code, open, '(', ')')
		if close < 0 {
			continue
		}
		brace := approvalSkipSpace(code, close+1)
		if brace >= len(code) || code[brace] != '{' {
			continue
		}
		end := approvalBalancedClose(code, brace, '{', '}')
		if end < 0 {
			continue
		}
		bodies = append(bodies, approvalMethodBody{Name: name, Start: brace, End: end})
	}
	return bodies
}

func approvalBalancedClose(code string, open int, openChar, closeChar byte) int {
	depth := 0
	for i := open; i < len(code); i++ {
		if code[i] == openChar {
			depth++
		} else if code[i] == closeChar {
			depth--
			if depth == 0 {
				return i
			}
		}
	}
	return -1
}

func approvalSkipSpace(code string, index int) int {
	i := index
	for i < len(code) {
		r, size := utf8.DecodeRuneInString(code[i:])
		if !unicode.IsSpace(r) {
			break
		}
		i += size
	}
	return i
}

func approvalBlankOutLiterals(source string) string {
	blanked := []byte(source)
	i := 0
	for i < len(source) {
		quote := source[i]
		if quote != '"' && quote != '\'' {
			i++
			continue
		}

		i++
		for i < len(source) && source[i] != quote {
			if source[i] == '\\' && i+1 < len(source) {
				blanked[i] = ' '
				blanked[i+1] = ' '
				i += 2
				continue
			}
			if source[i] == '\n' {
				break
			}
			blanked[i] = ' '
			i++
		}
		i++
	}
	return string(blanked)
}

func approvalAddRaces(
	races *[]waiterRace,
	code string,
	bodyStart int,
	body string,
	method string,
	waiter string,
	windowStart int,
	windowEnd int,
) {
	if windowStart > windowEnd || windowStart < 0 || windowEnd > len(body) {
		return
	}
	window := body[windowStart:windowEnd]
	for _, match := range approvalTerminalDisposition.FindAllStringSubmatchIndex(window, -1) {
		absolute := bodyStart + windowStart + match[0]
		line := strings.Count(code[:absolute], "\n") + 1
		what := window[match[2]:match[3]]

		duplicate := false
		for _, race := range *races {
			if race.Line == line && race.Method == method && race.Disposition == what {
				duplicate = true
				break
			}
		}
		if duplicate {
			continue
		}
		*races = append(*races, waiterRace{
			Line:        line,
			Method:      method,
			Waiter:      waiter,
			Disposition: what,
		})
	}
}

func approvalScanTestTree(snap *archscan.Snapshot) ([]approvalFileRace, int, error) {
	paths, err := snap.TestCsFiles()
	if err != nil {
		return nil, 0, err
	}
	var inScope []string
	for _, rel := range paths {
		if approvalIsExcluded(rel) {
			continue
		}
		inScope = append(inScope, rel)
	}

	var found []approvalFileRace
	for _, rel := range inScope {
		view, ok := snap.File(rel)
		if !ok {
			continue
		}
		for _, race := range approvalFindRacesInStrippedCode(view.StrippedText()) {
			found = append(found, approvalFileRace{File: rel, Race: race})
		}
	}
	return found, len(inScope), nil
}

func evaluateApprovalWaiter(snap *archscan.Snapshot) ([]string, error) {
	var findings []string
	races, scopeCount, err := approvalScanTestTree(snap)
	if err != nil {
		return nil, err
	}
	for _, found := range races {
		findings = append(findings, fmt.Sprintf(
			"[approval-gate-waiter] %s:%d — `%s` asserts ApprovalDecisionDisposition.%s while a `WaitForDecisionAsync` waiter (%s) is still parked on the gate's TCS",
			found.File, found.Race.Line, found.Race.Method, found.Race.Disposition, found.Race.Waiter))
	}

	if scopeCount <= 400 {
		findings = append(findings, fmt.Sprintf(
			"[approval-gate-waiter] non-vacuity: test tree scan found %d files, floor is > 400",
			scopeCount))
	}

	required := []string{
		"tests/Harbor.Application.Tests/ApprovalCoordinatorTests.cs",
		"tests/Harbor.Application.Tests/ApprovalCoordinatorTupleTests.cs",
		"tests/Harbor.App.Cli.Tests/ApprovalGateRouterTupleTests.cs",
	}
	scopeNames := map[string]bool{}
	for _, rel := range mustTestFileNames(snap) {
		scopeNames[rel] = true
	}
	for _, rel := range required {
		if _, ok := snap.File(rel); !ok {
			findings = append(findings, fmt.Sprintf(
				"[approval-gate-waiter] required file %s does not exist", rel))
		}
		if !scopeNames[filepath.Base(rel)] {
			findings = append(findings, fmt.Sprintf(
				"[approval-gate-waiter] required file %s is not in scan scope", rel))
		}
	}

	selfPath := "tests/Harbor.Architecture.Tests/" + approvalSelfFileName
	if _, ok := snap.File(selfPath); !ok {
		findings = append(findings, fmt.Sprintf(
			"[approval-gate-waiter] self-exclusion file %s does not exist", selfPath))
	}
	if scopeNames[approvalSelfFileName] {
		findings = append(findings, fmt.Sprintf(
			"[approval-gate-waiter] %s must stay excluded from its own scan", approvalSelfFileName))
	}
	return findings, nil
}

func mustTestFileNames(snap *archscan.Snapshot) []string {
	paths, err := snap.TestCsFiles()
	if err != nil {
		return nil
	}
	var names []string
	for _, rel := range paths {
		if approvalIsExcluded(rel) {
			continue
		}
		names = append(names, filepath.Base(rel))
	}
	return names
}
