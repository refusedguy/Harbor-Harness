# CI and gates

How Harbor's CI is put together, what each gate checks, and where the
boundary between generated text and hand-written workflow files sits.

The frozen gate table is [CI gates](./CI_GATES.md). It lists every gate,
the workflow and job that run it, and the exact floor arguments CI passes.
This file explains the shape. The table is the contract. When they
disagree, the table wins and this file gets fixed.

## Two languages, two jobs

Rules over pure text, files, and shapes are Go gates under `tools/gates/`.
CI builds one binary, `tools/bin/harbor-gates-linux-x64`, and runs it in
the cheap lanes that need no .NET SDK. The tree runner runs the whole list
in one command, so a docs-only pull request gets the same verdict as a
code pull request for every text rule.

Rules over meaning are C#. A rule that asks whether a type is constructed,
whether a layer references another layer, or whether a call site exists
needs the compiler's view of the tree. Those rules live in the architecture
test suite and in Roslyn analyzers. Text matching cannot answer them, and a
spelling match that survives a semantic change is worse than no rule.

The split is mechanical. Pick the lane by what the rule reads. A Go gate
that grows a second parser for C# syntax is a C# rule in the wrong lane.
A C# test that reads markdown as bytes is a Go gate in the wrong lane.

## The docs lane runs every gate that needs only the tree

The docs workflow exists because the main workflow ignores markdown paths.
A gate in a workflow that cannot trigger on the change it polices looks
green forever. The docs lane runs the link checker, the markdown linter,
the citation fence, the gate policy checker, and the tree runner on every
pull request, with no path filter. Every pull request publishes all six
required contexts. A filtered trigger would leave a required check
unreported on a pull request that touches none of its paths, and the
ruleset would block a green change on a check that never ran.

Each checker also runs against planted broken fixtures in the self-test
job. A checker edited until it matches nothing still exits green on a
clean tree. The self-test is the proof that the failure path still fires.

## Floors are set at the measured tree

Every gate that scans the tree carries a floor: a minimum file count, a
minimum reference count, a minimum line count. The floor is set at the
measured value, not below it. A floor with slack cannot tell "the tree
got smaller" from "the matcher stopped matching". When a change legitimately
removes documents or rows, the floors move down in the same diff, in every
mirror at once: the workflow file, the Go runner table in
`tools/gates/all/gates.go`, the benchmark set in `bench/gates/tools.tsv`,
and the gate table in [CI gates](./CI_GATES.md). The gate policy checker
compares all four and fails when they disagree.

## Workflow files are mostly hand-written, by measurement

One workflow file is generated from a Go model. The model lives under
`tools/gates/gen-workflows/workflows/`. A gate refuses a committed file
the model does not produce. The pilot file was the JIT and AOT measurement
workflow: two jobs, byte-identical to its model, green on CI.

The rest stay hand-written. The measurements behind that verdict, taken
on the tree at the time (about 9,700 lines across 17 files, 62 jobs):

- The fallout job model expresses 4 of 62 jobs. The rest need per-job
  permissions, matrices, reusable-workflow calls, and step shapes the model
  does not carry.
- The minimum YAML that cannot move anywhere is about 1,425 lines: trigger
  blocks, file headers, job headers, and one line per step call. That is
  about 15 percent of the corpus, and it stays YAML under every option.
- Generating everything would shrink the files by about 16 percent, not
  80 percent, and would change behavior in about 16 places: SDK selection,
  a second NuGet cache, an extra tool restore. The required check name
  `gate` does not come out of the built-in model at all.
- Converting all 17 files removes at most 52 of 213 historical conflicts,
  about 24 percent. It does not touch the 161 conflicts in tables, the
  manifest, and the gate binary.

Verdict per file, by size: the two hot files (`ci.yml`, about 3,520 lines,
and `docs.yml`, about 1,765 lines) are candidates for the owner to consider
later, not first. The other 15 files have zero or one conflict in their
history and stay hand-written. The generation decision stays with the
repository owner. The pilot and the verdict are delivered. Translating the
hot files changes CI behavior and needs its own reviewed diff.

No ready-made library survived the corpus test. Five candidates the owner
named were run against the real workflow files. One hard-failed on 11 of
17 files and silently dropped path filters and manual dispatch inputs on
6 more. One had full syntax coverage and zero downloads, with no regenerate
or verify mode. The GitHub schema for workflow files passes the corpus at
100 percent and catches no duplicate keys. One candidate had one star, no
license, and renamed jobs, which breaks eight required checks. One had zero
stars and a commit fifteen months old. The project keeps its own model
for the one generated file and the duplicate-key gate for the rest.

## Where the conflicts actually are

One night of parallel agent work produced 61 conflict episodes in workflow
files, in 2 of 17 files. The other 15 files never conflicted in the
repository's history. About 84 percent of conflicting hunks were one job's
step list, and about half the episodes were the self-test job in
`docs.yml`.

Translating workflow files into code does not remove those episodes. Two
agents editing the same workflow conflict in YAML. The same two agents
editing the same Go model conflict in Go. The conflict moves. It does not
shrink.

Four cheap fixes remove 59 of the 61 episodes, about 97 percent, for an
estimated 6 to 10 agent-hours: stop hand-editing the generated self-test
step list (it comes from `tools/ci-gate-selftests.json`), collapse the
x64 and arm64 report twins into one composite action, keep shard lists in
their one JSON source, and keep gate floors in their four mirrors edited
in one place per pull request. The arch-twin gate watches the twin
collapse. The self-test list gate refuses a hand-edited list.

Decision rule for future automation: measure where episodes occur first.
Automate the file with episodes, in the cheapest shape that removes them.
Leave a conflict-free file alone, however large it looks.

## Generated files carry a gate

A generated file ships with the gate that refuses a committed copy the
model does not produce. The seam graph, the workflow pilot, and the
self-test step list all follow the shape: generator writes, gate compares,
self-test plants a stale file and a missing file and requires red. A
generated file without the comparing gate drifts silently and reads as
hand-maintained truth.

## Reference trimmer: unused references, measured once

The unused-reference sweep runs inside the main build. The
ReferenceTrimmer analyzer reports project references the compiler never
loads. The compiled gate reads the findings out of the build log and
compares them against its baseline in
`tools/reference-trimmer-baseline.txt`. CI does not compile the tree a
second time for this rule. The finding count is small and the baseline is
the ratchet: a new unused reference turns the lane red until a human
removes the reference or records why it stays. Cost is one analyzer pass
inside the compile CI already pays for.

## Shrink contract for UI-sequence failures

A flaky UI sequence shrinks mechanically before a human bisects it. The
contract lives in `tests/Harbor.Tui.E2E.Tests/Shrink/` and its tests assert
every clause.

- Fixed lists first. The default reduction tries the fixed cancel, approve,
  and commit list in that order. The randomized generator is an opt-in
  overlay, not the starting point.
- Determinism gate. The full sequence replays twice under the same
  schedule before any reduction. A sequence that does not replay identical
  does not shrink.
- Budgets. Reduction runs under a step budget and a time box. The shrinker
  stops at the budget and reports the best sequence it reached.
- Exhaustion. When no single element can be removed without changing the
  failure, the shrinker stops and reports the minimal sequence.
- Artifact. Every run writes the shrunk sequence, the seed, and the
  generator version beside the failure.
- Schedule control. The replay schedule pins input timing, so a shrink
  result reproduces on a second machine.
- Residual risk. A time-boxed shrink can stop above the true minimum. The
  artifact says so instead of claiming minimality it did not prove.

The shrinker only shrinks. Runner integration is a separate piece: the
runner drives it, the shrinker reduces. Nothing in the shrink path touches
the product.

## Required checks and workflow integrity

The duplicate-key gate runs in the docs lane, not in `ci.yml`, on purpose.
A workflow file with a duplicate key runs zero jobs and closes as a silent
failure. A gate inside the broken file disappears with it. The same
reasoning keeps the generated-file comparisons in the docs lane.

Required check names are not verified by any gate today. That gap is
recorded here so a rename of a job reads as a deliberate act in review,
not as a formatting change. The eight required checks on the dev ruleset
are the contract. Renaming one blocks every merge until the ruleset
changes with it.
