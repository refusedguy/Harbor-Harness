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
      "note": null,
      "tests": 1,
      "file_lines": 7,
      "subject": "Fixture guard.",
      "checks": "Fixture check.",
      "defect_signal": "Fixture defect.",
      "refactor_signal": "Fixture refactor.",
      "false_positive_cost": 1,
      "tier": "B",
      "evidence": [
        "fixture"
      ],
      "semantic_candidate": false,
      "semantic_kind": null,
      "already_semantic": false,
      "estimated_lines_saved": 0
    }
  ],
  "removals": []
}
`

const fixtureIpcSource = `namespace Harbor.Ipc.Protocol;

[MessagePackObject]
[UnionTag(typeof(DemoRequest), 0)]
[UnionTag<DemoOtherRequest>(1)]
public abstract record HarborRequest;

[MessagePackObject]
public sealed record DemoRequest : HarborRequest;

[MessagePackObject]
public sealed record DemoOtherRequest : HarborRequest;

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

	// A stale per-entry mechanical field must be refreshed from the tree too.
	data, err = os.ReadFile(ledgerPath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the generated ledger: %v", err))
	}
	staleLines := strings.Replace(string(data), `"file_lines": 7`, `"file_lines": 999`, 1)
	if err := os.WriteFile(ledgerPath, []byte(staleLines), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot write the stale file_lines ledger: %v", err))
	}
	if code := checkAll(root, 1, 1); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--check on a stale file_lines returned %d, expected 1", code))
	}
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write did not repair the stale file_lines (code %d)", code))
	}
	data, err = os.ReadFile(ledgerPath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the repaired ledger: %v", err))
	} else if !strings.Contains(string(data), `"file_lines": 7`) {
		problems = append(problems, "the repaired ledger did not refresh CounterRule file_lines to 7")
	}

	// A mutated union tag must make the committed IPC snapshot stale.
	ipcSourcePath := filepath.Join(root, "src", "Harbor.Ipc.Abstractions", "Protocol", "HarborRequest.cs")
	source, err := os.ReadFile(ipcSourcePath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the IPC fixture: %v", err))
	}
	if err := os.WriteFile(ipcSourcePath, []byte(strings.Replace(string(source), "[UnionTag(typeof(DemoRequest), 0)]", "[UnionTag(typeof(DemoRequest), 2)]", 1)), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot mutate the IPC fixture: %v", err))
	}
	if code := checkAll(root, 1, 2); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--check on a mutated IPC union returned %d, expected 1", code))
	}

	// A duplicate tag is a generator finding, not a silent overwrite.
	if err := os.WriteFile(ipcSourcePath, []byte(strings.Replace(string(source), "[UnionTag(typeof(DemoRequest), 0)]", "[UnionTag(typeof(DemoRequest), 0)]\n[UnionTag(typeof(DemoRequest), 0)]", 1)), 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot plant the duplicate tag: %v", err))
	}
	if code := writeAll(root); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--write on a duplicate IPC tag returned %d, expected 1", code))
	}
	if err := os.WriteFile(ipcSourcePath, source, 0o644); err != nil {
		problems = append(problems, fmt.Sprintf("cannot restore the IPC fixture: %v", err))
	}
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write after restoring the IPC fixture returned %d, expected 0", code))
	}

	// A new test-bearing class gets an inferred ledger row on --write, and
	// --check reports the committed ledger stale until that row is written.
	if err := writeTestFile(root, "tests/Harbor.Architecture.Tests/NewRule.cs", `// NewRule.cs — the guard for the fixture story.
namespace Demo.Tests;

/// <summary>The fixture guard checks its own example.</summary>
public sealed class NewRule
{
    [Test]
    public void Works() { }

    [Test]
    public async Task AlsoWorks() { }
}
`); err != nil {
		problems = append(problems, fmt.Sprintf("cannot plant a new guard: %v", err))
	}
	if code := checkAll(root, 1, 1); code != gate.Red {
		problems = append(problems, fmt.Sprintf("--check on an unledgered rule returned %d, expected 1", code))
	}
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write on a new guard returned %d, expected 0", code))
	}
	data, err = os.ReadFile(ledgerPath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the ledger after inference: %v", err))
	} else {
		text := string(data)
		for _, want := range []string{
			`"id": "NewRule"`,
			`"kind": "guard"`,
			`"tier": "B"`,
			`"false_positive_cost": 1`,
			`"tests": 2`,
			`"subject": "The fixture guard checks its own example."`,
			`"checks": "Auto-suggested from the [Test] methods: Works, AlsoWorks."`,
		} {
			if !strings.Contains(text, want) {
				problems = append(problems, fmt.Sprintf("the inferred NewRule entry is missing %s", want))
			}
		}
	}
	if code := checkAll(root, 1, 1); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--check after writing the inferred guard returned %d, expected 0", code))
	}

	// Instrument self-tests get their own kind and the cheapest tier.
	if err := writeTestFile(root, "tests/Harbor.Architecture.Tests/NewInstrumentEquivalenceTests.cs",
		"// NewInstrumentEquivalenceTests.cs — the fixture instrument self-test.\nnamespace Demo.Tests;\n\npublic sealed class NewInstrumentEquivalenceTests\n{\n    [Test]\n    public void Matches() { }\n}\n"); err != nil {
		problems = append(problems, fmt.Sprintf("cannot plant a new instrument test: %v", err))
	}
	if code := writeAll(root); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--write on a new instrument test returned %d, expected 0", code))
	}
	data, err = os.ReadFile(ledgerPath)
	if err != nil {
		problems = append(problems, fmt.Sprintf("cannot read the ledger after instrument inference: %v", err))
	} else {
		text := string(data)
		for _, want := range []string{
			`"id": "NewInstrumentEquivalenceTests"`,
			`"kind": "instrument-self-test"`,
			`"tier": "A"`,
			`"false_positive_cost": 0`,
		} {
			if !strings.Contains(text, want) {
				problems = append(problems, fmt.Sprintf("the inferred instrument entry is missing %s", want))
			}
		}
	}
	if code := checkAll(root, 1, 1); code != gate.Green {
		problems = append(problems, fmt.Sprintf("--check after writing the inferred instrument test returned %d, expected 0", code))
	}

	if len(problems) > 0 {
		for _, problem := range problems {
			fmt.Println("FAIL:", problem)
		}
		return gate.Red
	}
	fmt.Println("OK: the unified generator writes all four artifacts, fails on a stale ledger, a stale file_lines, a mutated IPC union tag and a duplicate tag, and infers ledger metadata for new guard and instrument test classes")
	return gate.Green
}
