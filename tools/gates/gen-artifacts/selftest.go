package genartifacts

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"harbor.local/gates/internal/gate"
)

func writeTestFile(root, rel, text string) error {
	full := filepath.Join(root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		return err
	}
	return os.WriteFile(full, []byte(text), 0o644)
}

const fixtureRuleSource = `namespace Demo.Tests;

public sealed class CounterRule
{
    [Test]
    public void Counts() { }
}
`

const fixtureLedger = `{
  "schema": "harbor.arch-rule-tiers/1",
  "generated_at": "2026-12-19",
  "issue": 1725,
  "population": {
    "tree": "tests/Harbor.Architecture.Tests",
    "cs_files": 999,
    "top_level_classes": 999,
    "classes_with_tests": 999,
    "guards": 999,
    "instrument_self_tests": 0,
    "engine_or_probe": 0,
    "helper_classes_without_tests": 0,
    "test_attributes": 999,
    "tree_lines": 999,
    "ticket_claim_110": {}
  },
  "tiers": {
    "A": "a",
    "B": "b",
    "C": "c"
  },
  "cost_legend": {
    "0": "0",
    "1": "1",
    "2": "2"
  },
  "future_gate": {
    "note": "fixture"
  },
  "tier_counts_scope": "guard entries only",
  "tier_counts": {
    "A": 0,
    "B": 0,
    "C": 0
  },
  "all_entry_tier_counts": {
    "A": 0,
    "B": 0,
    "C": 0
  },
  "false_positive_cost_counts": {
    "0": 0,
    "1": 0,
    "2": 0
  },
  "semantic_candidates": {},
  "rules": [
    {
      "id": "CounterRule",
      "file": "tests/Harbor.Architecture.Tests/CounterRule.cs",
      "kind": "guard",
      "tier": "B",
      "false_positive_cost": 1
    }
  ],
  "removals": []
}
`

const fixtureIpcSource = `namespace Harbor.Ipc.Protocol;

[MessagePackObject]
[Union(0, typeof(DemoRequest))]
public abstract record HarborRequest;

[MessagePackObject]
public sealed record DemoRequest : HarborRequest;

public enum HarborEventKind
{
    DemoRequestKind = 0,
}
`

func writeFixture(root string) error {
	files := []struct{ rel, text string }{
		{"tests/Harbor.Architecture.Tests/CounterRule.cs", fixtureRuleSource},
		{"tests/Harbor.Architecture.Tests/rule-tiers.json", fixtureLedger},
		{"src/Harbor.Ipc.Abstractions/Protocol/HarborRequest.cs", fixtureIpcSource},
	}
	for _, f := range files {
		if err := writeTestFile(root, f.rel, f.text); err != nil {
			return err
		}
	}
	return nil
}

func selfTestRun() int {
	root, err := os.MkdirTemp("", "gen-artifacts-selftest-")
	if err != nil {
		fmt.Println("FAIL:", err)
		return gate.Broken
	}
	defer os.RemoveAll(root)
	if err := writeFixture(root); err != nil {
		fmt.Println("FAIL:", err)
		return gate.Broken
	}

	var problems []string
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write on a clean fixture returned %d, expected 0", code))
	}
	if code := checkAll(root, 1, 1); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--check after --write returned %d, expected 0", code))
	}

	// A stale ledger count must fail. The file the generator wrote is edited
	// directly; the count no longer equals the tree.
	ledgerPath := filepath.Join(root, filepath.FromSlash(ruleTiersPath))
	data, err := os.ReadFile(ledgerPath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the generated ledger: %v", err))
	}
	staleLedger := strings.Replace(string(data), `"cs_files": 1`, `"cs_files": 2`, 1)
	if err := os.WriteFile(ledgerPath, []byte(staleLedger), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot write the stale ledger: %v", err))
	}
	if code := checkAll(root, 1, 1); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--check on a stale ledger returned %d, expected 1", code))
	}
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write did not repair the stale ledger (code %d)", code))
	}

	// A mutated union tag must make the committed IPC snapshot stale.
	ipcSourcePath := filepath.Join(root, "src", "Harbor.Ipc.Abstractions", "Protocol", "HarborRequest.cs")
	source, err := os.ReadFile(ipcSourcePath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the IPC fixture: %v", err))
	}
	if err := os.WriteFile(ipcSourcePath, []byte(strings.Replace(string(source), "[Union(0,", "[Union(1,", 1)), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot mutate the IPC fixture: %v", err))
	}
	if code := checkAll(root, 1, 1); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--check on a mutated IPC union returned %d, expected 1", code))
	}

	// A duplicate tag is a generator finding, not a silent overwrite.
	if err := os.WriteFile(ipcSourcePath, []byte(strings.Replace(string(source), "[Union(0, typeof(DemoRequest))]", "[Union(0, typeof(DemoRequest))]\n[Union(0, typeof(DemoRequest))]", 1)), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot plant the duplicate tag: %v", err))
	}
	if code := writeAll(root); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--write on a duplicate IPC tag returned %d, expected 1", code))
	}

	// A test-bearing class with no ledger entry is reported, not silently
	// dropped: the generator is not allowed to invent a tier.
	if err := os.WriteFile(ipcSourcePath, source, 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot restore the IPC fixture: %v", err))
	}
	if err := writeTestFile(root, "tests/Harbor.Architecture.Tests/NewRule.cs",
		"namespace Demo.Tests;\npublic sealed class NewRule\n{\n    [Test]\n    public void Works() { }\n}\n"); err != nil {
		problems = append(problems, fmt.Sprintf("cannot plant a new rule: %v", err))
	}
	if code := writeAll(root); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--write on an unledgered rule returned %d, expected 1", code))
	}

	if len(problems) > 0 {
		for _, problem := range problems {
			fmt.Println("FAIL:", problem)
		}
		return gate.Red
	}
	fmt.Println("OK: the unified generator writes all four artifacts, fails on a stale ledger, on a mutated IPC union tag, on a duplicate tag and on an unledgered rule")
	return gate.Green
}
