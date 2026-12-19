// Package archrules is the Phase 1 Go port of the pure-text architecture
// rules. It runs the four largest text-scanning architecture guards in shadow
// mode beside the C# originals: PanelKeyRouteReachabilityRule,
// TokenCellSingleHomeRules, ApprovalGateWaiterRaceRules and
// ProcessEnvIsolationRule.
//
// One Snapshot walks src/, apps/ and tests/ once per process and reads each
// file once. All four rules share that Snapshot, the comment/literal strippers
// and the ScanRule control/discovery harness.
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

	if selfTest {
		return selfTestRun()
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

	if minFiles > 0 && snap.LoadedCount() < minFiles {
		findings = append(findings, fmt.Sprintf(
			"[arch-rules] FLOOR: scanned %d file(s), floor is %d — the scan narrowed",
			snap.LoadedCount(), minFiles))
	}

	fmt.Printf("check-arch-rules: 4 shadow rule(s), %d file(s) read\n", snap.LoadedCount())
	if len(findings) > 0 {
		for _, finding := range findings {
			fmt.Println(finding)
		}
		fmt.Printf("\nFAIL: %d architecture finding(s)\n", len(findings))
		return gate.Red
	}
	fmt.Println("\nOK: all four shadow architecture rules passed.")
	return gate.Green
}
