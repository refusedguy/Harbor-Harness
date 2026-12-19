# Quality and guards

What Harbor forbids, what its guards prove, and the patterns it actually
uses. The rule catalog itself lives in [Architecture rules](./ARCH_RULES.md).
This file is the readable layer over it: the design law, the guard
measurements, and the folded pattern catalog.

## The anti-overengineering law

This is the rule reviewers apply first, so it is stated here and in
[Development](./DEVELOPMENT.md).

- Zero new interfaces unless two real implementations exist today. A seam
  with one implementation is a class, not an interface. Add the interface
  in the change that adds the second implementation.
- No middleware or decorator chains over every event in the event bus.
  Sinks are named, enumerated, and justified one by one. A chain that
  touches every event pays per event and hides which sink matters.
- Patterns, SOLID, and GoF shapes only where real multiple implementations
  or a hot-path contract exists. A pattern applied to a single call path
  is machinery with no second caller.
- Prefer tiny, obvious, readable, allocation-free code. Allocation
  budgets in CI are strict. Wall-time budgets carry headroom only. See
  [Development](./DEVELOPMENT.md) for why the two currencies differ.
- Build the smallest lever that does or proves the job. A script, a
  table, or a test beats a framework.

A pull request that introduces an interface, a chain, or a pattern needs
to name the second implementation or the contract it serves. "Future
flexibility" is not a reason this repository accepts.

## Semantic guards: ask the compiler, not the text

Some architecture rules were rewritten from text matching to semantic
checks that resolve types through the compiler. Three worked examples
carried the epic:

- The HTTP client reuse rule now resolves the created type instead of
  matching its spelling. A using alias or a same-named local type no
  longer fools it.
- The process-environment isolation rule kept a hand-written parser where
  the semantic version bought nothing. The lesson is recorded plainly:
  semantic is not automatically cheaper. Measure the lines both ways.
- The exhaustive union switch rule is half-semantic. It resolves the
  union type, then checks the switch arms against it. The text half
  remains because the compiler has no query for arm coverage.

The subsystem rule behind all three: a rule that asks about types belongs
in the compilation. A rule that asks about bytes belongs in a text gate.
See [CI and gates](./CI_AND_GATES.md) for the lane split and
[Reference](./REFERENCE.md) for analyzer authoring.

## Can each guard fail

A guard that cannot fail is worse than no guard. It reports green and is
believed. The vacuity sweep asked every guard in scope one question: can
you fail, proven by a planted violation or a self-test that ran?

Every guard's self-test was executed on the merged tree and its verdict
recorded, not read from comments. Most guards carry a positive control: a
fixture that must turn red. A small set declared neither a control nor a
floor at first sweep. Follow-up passes closed most of that set: the
residue shrank from eight declared-neither guards to two, then to zero in
the last addendum, with a positive control added where one was missing.

The standing rules from the sweep:

- A new guard ships with its failure proof. The self-test is part of the
  change, not a follow-up.
- A floor counts what the guard examined. A guard over zero files is a
  defect, not a pass. This is why CI floors sit at measured values.
- A guard that declares neither control nor floor is listed where other
  agents can find it. Silence is how vacuity hides.

The sweep is a dated record. Its tables name the tree they measured.
Rerun the self-tests to re-derive the verdicts today.

## What guard firings meant

A second measurement classified what the architecture guards caught over
one month of CI runs: real defects, style nagging, and noise from shape
changes. The classification of each rule lives beside the triage tool
that produced it, in `tools/guard-triage-classes.json`.

The short answer from that window: a small number of rules caught real
defects, repeatedly, with file and line. A larger set fired once each on
noise (renames, moves, formatting). Ten rules produced one firing each
and no defect. The defects clustered where a rule had been text-based
and a rename walked past it, which is the same lesson the semantic
rewrite taught from the other side.

The ratchet that came out of it: shrinking the guard set is a decision
taken from firing data, never from taste. A rule that only nags still
costs review attention on every firing. A rule that caught a defect
earns its keep in the record. The window is dated. The tool and the
classes file are the live artifacts. Rerun the triage on fresh CI logs
before citing the old percentages as current.

## Verified change workflow

One command drives a change end to end through a fail-closed state
machine: pin the contract, materialize a worktree, run the agent inside
it, freeze the change set, run the checks, then report. Accept and
reject are explicit states with named modes.

- The frozen change set is the diff the checks judged. Nothing enters
  after freezing without re-running the chain.
- Exit codes name the failing stage. A red check, a missing freeze, and
  a reject are different codes with different next actions.
- The report is one artifact per run: stage outcomes, check results, and
  the frozen set hash.
- What the workflow cannot undo is stated, not implied. File edits in
  the worktree are the agent's responsibility. The pipeline guarantees
  the chain ran in order, over the set it froze. It does not roll back a
  worktree an agent dirtied outside the freeze.

## Antipatterns: what Harbor forbids

Thirty-plus forbidden shapes, grouped. Each entry in the original catalog
carried a wrong example and the right shape. The catalog is folded here
as the list. The examples live in git history and in the guard messages
that quote them.

OOP and SOLID:

- God objects and utility classes that hide a missing domain type.
- Anemic models with behavior parked in services.
- Inheritance where composition was asked for, and a base class added to
  share two lines.
- An interface per class with no second implementation. See the law
  above.
- Mutable shared state handed to renderers, workers, or plugins.

Functional shapes:

- Exceptions for expected failures. Return the result type.
- Null as a "not found" answer that callers forget to check.
- Side effects inside mapping and projection steps. Project pure, apply
  effects at the edge.
- Discarding the failure arm of a result. A dropped error is a silent
  wrong answer.

Railway-oriented programming:

- Checking success and then unwrapping without a guard. The failure arm
  throws by design. Check first, every time.
- Happy-path chains with no failure rail. A bind chain that cannot fail
  is a function call with ceremony.
- Error text parsed back into a code. Branch on the structured code.

Performance:

- Fresh string builders and interpolations on streaming paths.
- LINQ over hot collections where an indexed loop reads the same.
- A JSON document parsed per line on a streaming path. Use the reader.
- Allocating to measure. A benchmark that allocates its own harness
  numbers belongs in the harness budget, stated plainly.

Concurrency:

- Fire-and-forget without observing the fault.
- Blocking on async with `.Result` or `.Wait()`.
- Shared mutable collections across threads without a stated owner.
- A cancellation token dropped at a boundary. Tokens propagate.

NativeAOT:

- Reflection over dictionaries in place of a source-generated context.
- Reflection emit, dynamic code, or assembly loading in product code.
  The plugin loader is the one designed exception.
- A package whose core path needs reflection at startup. The publish
  gate inventories this. See [Development](./DEVELOPMENT.md).

Testing:

- Asserting internals instead of observable behavior.
- A test that passes when the feature is deleted.
- Snapshot assertions over whole trees where a row-level assertion
  names the behavior.
- A slow test in the fast lane with no category and no timeout.

## Code principles audit, folded

A dated audit scored the tree against OOP, SOLID, GoF, functional,
railway, performance, concurrency, and AOT principles, with each finding
marked in code at the time. Its resolution summary closed the sprint-one
and sprint-two findings by movement and by rule: the layering findings
became architecture rules, the result findings became the result-type
convention, and the allocation findings became budget gates. The audit
is history now. The live carriers are the architecture rules, the
guards above, and the antipattern list on this page. The per-file
violation map was not folded. It pointed at a tree that no longer exists,
and every finding it named now has a rule, a fix, or a row in the rule
ledger.

## See also

- [PATTERNS.md](./PATTERNS.md) — the normative pattern catalog with file:line citations. It stays a separate file because architecture guards read it by path.
- [ARCH_RULES.md](./ARCH_RULES.md) — the tiered guard ledger.
- [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) — the layering matrix.
- [EVENT_BUS_SINKS.md](./EVENT_BUS_SINKS.md) — the normative sink-verdict table.
