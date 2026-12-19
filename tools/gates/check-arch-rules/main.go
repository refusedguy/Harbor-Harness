// Package archrules is the Go home of the pure-text architecture rules. It
// runs the four heavy text-scanning guards that replaced
// PanelKeyRouteReachabilityRule, TokenCellSingleHomeRules,
// ApprovalGateWaiterRaceRules and ProcessEnvIsolationRule, plus the JSON
// table rules in rules.json.
//
// One Snapshot walks src/, apps/ and tests/ once per process and reads each
// file once. The heavy rules share that Snapshot, the comment/literal
// strippers and the ScanRule control/discovery harness; the table rules run
// the same single pass over the Snapshot's cached file views.
package archrules

import (
	"fmt"
	"os"
	"strconv"

	"harbor.local/gates/internal/archscan"
	"harbor.local/gates/internal/gate"
)

func parseCount(value string) (int, bool) {
	n, err := strconv.Atoi(value)
	if err != nil || n < 0 {
		return 0, false
	}
	return n, true
}

// Run is the gate entry point.
func Run(args []string) int {
	minFiles := 0
	selfTest := false
	for i := 0; i < len(args); i++ {
		switch args[i] {
		case "--min-files":
			if i+1 >= len(args) {
				fmt.Fprintln(os.Stderr, "--min-files needs a number")
				return gate.Broken
			}
			i++
			n, ok := parseCount(args[i])
			if !ok {
				fmt.Fprintln(os.Stderr, "--min-files needs a number")
				return gate.Broken
			}
			minFiles = n
		case "--self-test":
			selfTest = true
		case "--help", "-h":
			fmt.Println("usage: harbor-gates check-arch-rules [--min-files N] [--self-test]")
			return gate.Green
		default:
			fmt.Fprintf(os.Stderr, "unknown argument: %s\n", args[i])
			return gate.Broken
		}
	}

	tableRules, err := loadTableRules()
	if err != nil {
		fmt.Fprintln(os.Stderr, "cannot load arch rule table:", err)
		return gate.Broken
	}

	if selfTest {
		return selfTestRun(tableRules)
	}

	root, err := gate.RepoRoot()
	if err != nil {
		fmt.Fprintln(os.Stderr, "cannot determine the repository root:", err)
		return gate.Broken
	}

	snap := archscan.NewSnapshot(root)
	checks := []func(*archscan.Snapshot) ([]string, error){
		evaluatePanelKey,
		evaluateTokenCell,
		evaluateApprovalWaiter,
		evaluateProcessEnv,
	}

	var findings []string
	for _, check := range checks {
		ruleFindings, err := check(snap)
		if err != nil {
			fmt.Fprintln(os.Stderr, "cannot run check-arch-rules:", err)
			return gate.Broken
		}
		findings = append(findings, ruleFindings...)
	}
	for _, rule := range tableRules {
		ruleFindings, err := tableRuleFindings(snap, rule)
		if err != nil {
			fmt.Fprintln(os.Stderr, "cannot run check-arch-rules:", err)
			return gate.Broken
		}
		findings = append(findings, ruleFindings...)
	}

	if minFiles > 0 && snap.LoadedCount() < minFiles {
		findings = append(findings, fmt.Sprintf(
			"[arch-rules] FLOOR: scanned %d file(s), floor is %d — the scan narrowed",
			snap.LoadedCount(), minFiles))
	}

	totalRules := len(checks) + len(tableRules)
	fmt.Printf("check-arch-rules: %d rule(s), %d file(s) read\n", totalRules, snap.LoadedCount())
	if len(findings) > 0 {
		for _, finding := range findings {
			fmt.Println(finding)
		}
		fmt.Printf("\nFAIL: %d architecture finding(s)\n", len(findings))
		return gate.Red
	}
	fmt.Printf("\nOK: all %d architecture rules passed.\n", totalRules)
	return gate.Green
}
