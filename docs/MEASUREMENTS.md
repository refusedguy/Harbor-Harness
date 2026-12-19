# Measurements

Measured records behind Harbor's performance and gate decisions. The main
benchmark book is [Benchmarks](./BENCHMARKS.md). It stays as it is. This
file summarizes the measurement records that used to sit beside it, and
links the ones that stay on disk.

## How to read a number here

Allocated bytes are deterministic on a CI runner, so allocation budgets
are strict gates. Wall time is not deterministic on a shared runner, so
wall-time numbers carry headroom and a date. Every number in this file
names the tree and the date it was measured on. A number without a tree
and a date is not a measurement. It is a claim. The philosophy and the
gate shape are in [Development](./DEVELOPMENT.md) and
[CI and gates](./CI_AND_GATES.md).

## Renderer performance contracts

Every renderer backend declares three ceilings in the rendering
performance contracts: minimum streamed events per second over a synthetic
1000-event stream on a 24 by 80 surface, p99 render latency per event,
and allocated megabytes per 1000 streamed events at steady state. A new
backend without a passing contract does not merge. The renderer perf
gate runs the perf test project in CI.

Baselines measured on the dev branch, 2026-08-28, Release, Linux x64.
Reproduce with the perf report variable set, per the perf test project.

| Backend | Events | Throughput (ev/s) | p99 latency (ms) | Allocated (MB/1k ev) |
|---|---|---|---|---|
| ansi | 1000 | 693,193 | 0.002 | 0.374 |
| plain | 1000 | 635,728 | 0.006 | 0.355 |
| cellforge | 1000 | 549,179 | 0.007 | 0.347 |

The retired markup backend row is gone with the renderer. It measured
154,010 ev/s, 0.014 ms p99, and 2.971 MB per 1000 events: the slowest of
the four and by far the hungriest. The machine-readable baseline lives in
the perf test project. Its strict mode enforces a 5 percent regression
rule and belongs on dedicated perf hardware. Shared runners are too noisy
for strict wall-time mode.

Two later facts changed the memory picture. The streaming backends moved
to a 1.0 MB per 1000 events ceiling when every render began folding the
event into the shared UI store for cross-renderer swap restore. The fold
alone costs about 0.55 MB per 1000 events. That is the honest price of a
feature, stated in the contract, not a regression hidden by a raised
floor.

Differential rendering changes the bandwidth math. A full redraw ships
every cell: about 90 to 120 KB per frame on a 24 by 80 screen. A
cell-diff batch for one changed cell is about 42 bytes plus a 25 byte
header, roughly a 2000-fold reduction. One changed status row is about
1.1 KB. Backends that consume batches pay for damage, not for screen
size.

Markdown rendering carries its own contract. Re-render cost depends on
the number of unfinished blocks, not on document size. Frozen blocks
restore from a bounded LRU cache as immutable snapshots. Measured
budgets: frozen-block restore under 1 ms per block, a 100-block document
with tail-only re-render under 2 ms total, and a 10,000-token stream
into one tail block under 300 ms total. Golden frames per backend pin
the visual side in the renderer tests.

## Observed instrumentation

Hand-written telemetry decorators cover the streaming seams today. The
observed contract adds a source generator path: an attribute in the
contracts assembly marks a seam, and a generator in the codegen assembly
emits a plain decorator for it. No product seam is marked yet. The
mechanism is live, the generator discharges, and the fixture seams in the
telemetry tests exercise it. Product behavior has not changed.

The contract rules that matter:

- Policy order is fixed. The generated decorator applies the same
  redaction and bounds as the hand-written ones, in the same order.
- Names follow the seam. The generated type name derives from the marked
  interface, so the hand-written and generated decorators read alike in a
  stack trace.
- Off means off. With observability disabled, the call path is the
  undecorated call. No allocation for a record nobody reads.
- Deliberately not instrumented: per-token streaming internals and
  per-frame rendering. Those paths are measured by benchmarks, not by
  telemetry records.

The attribute lives in the contracts assembly because plugins and hosts
both need to name it without referencing product code. A guard proves
the marked seams get their generated decorator. The full contract,
including the emitter rules and the plan for marking product seams, was
folded here as a summary. The generator and its tests are the source of
truth now.

## Citation drift in test prose

A file-and-line citation in a test comment can point at a real line that
holds the wrong code. The mechanical fence (file exists, line in range,
line not blank) catches only a small share of wrong citations. History
catches the rest: compare the cited line at the commit that wrote the
citation against the same line today.

Measured on the tree at the time: 66 citations in test prose were
provably wrong by that comparison. The mechanical fence reported 22
findings in total and caught 4 of the 66. The anchored rule records each
known drift beside its citation, with a reason and a fingerprint of what
the cited line reads today. A record whose site stops drifting turns red
until the record is deleted, so records cannot become permanent excuses.

Two operational facts came out of the measurement. First, the anchor must
be the citing line, not the citing file: blame moves when lines are
inserted. Second, a shallow clone makes the rule blind while reporting
fewer findings, which reads as good news. The gate refuses to run on a
truncated clone and says the anchored findings are absent, not zero. The
docs workflow checks out full history for this reason.

The repair profile matters more than the count. Most drifted citations
named a symbol that moved, not a line that vanished. Replacing citations
with symbol names removes the class. Until that sweep finishes, the
recorded-drift disjunction keeps the gate honest: agree, or recorded
with a reason, or red.

## The contrib boundary

Connecting the quarantined `contrib/` tree to CI was measured before it
was attempted. The snapshot found many contrib projects in mixed states:
some build against current product code, some reference moved assemblies,
some carry their own stale copies. No single common cause explains the
breakage. The dominant causes are the same drift the product tree
absorbs every week, accumulated without a builder.

The decision stands: contrib stays out of the product build and out of
the solution. The boundary is guarded in the other direction. Product
code may not reference contrib unconditionally, no solution row may
appear, and no product source may link into contrib. A measurement-only
census rule that enumerated contrib names was removed later. Its
disposition is in the architecture rule tiers ledger. The product
boundary guard is the live rule. The cost estimate for connecting contrib
to CI remains what the snapshot measured: a project-by-project repair,
not a one-line solution edit.

## XML documentation audit

A point-in-time sweep over the product source recorded which members
carried XML documentation, by project and by priority. The full dated
table stays on disk as [the XML doc audit](./XML_DOC_AUDIT.md). It is a
record of one sweep, not a statement about today's tree. Its file and
line columns name where a member was on the sweep date. 672 of its 2,842
rows no longer resolve. Grep it by member name to learn whether that
member had a doc on the sweep date. Grep the source tree to learn where
the member lives now.

The sweep's own lesson is now a gate: a document that states a total
over a table it contains must agree with its rows, or declare the gap
with a reason. The audit states 2,861 and ships 2,842 rows. The 19-row
gap decomposes into two commits that deleted documented rows and left
the count. That is the class the count rule exists to catch, and the
audit file carries the declared waiver for its own historical figure.

## Spectre renderer deep dive

The Spectre-based terminal renderer lives in contrib. It is not the
default shell and does not enter the normal CLI build. Behind its build
flag, six backend factories stay closed, and the renderer ids fall back
to plain. CI never sets the flag. The deep dive mapped its layered
architecture: layout tree, chat projection facade, scroll window,
append-only transcript cache, message formatting, inline markdown, chrome
view, and key dispatch, plus a panel system and a TEA compliance pass.

The durable findings, stated without the renderer:

- A panel plugin returns rows, not renderer widgets. The one renderer
  with a live panel path consumes strings and string lists.
  Anything else prints as a class name. The contract is rows.
- The panel seam is the live one. The loader discovers the panel plugin
  interface, calls its registration method through an adapter, and the
  host stores providers in a host-owned registry that the shipped
  renderer reads. The closed view seam collects and never paints.
- Feature recipes from other harnesses (diff view, slash completion,
  file tree, diagnostics, token breakdown) enter through state and a
  reducer first. The deep dive's per-feature checklists assumed that
  order. Most of its Spectre-specific layout advice died with the
  renderer leaving the product.

The panel sample below is the contract in code. It registers panels,
returns string rows, and handles no keys. Keep it compiling against the
shipped contracts.

```csharp
using Harbor.Abstractions.Plugins;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

public sealed class ClockPanelPlugin : ITuiPanelPlugin
{
    public string Name => "clock";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Adds a live clock panel";

    public void Initialize(PluginContext context) { }

    public void RegisterPanels(IPanelRegistry registry)
    {
        registry.Register(new ClockPanel());
    }

    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class ClockPanel : IPanelProvider
{
    public string Id => "clock";
    public string Title => "Clock";
    public TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Top;
    public int DefaultSize => 1;

    public object? Build(PanelContext ctx)
    {
        return [$"[cyan]{DateTime.Now:HH:mm:ss}[/]"];
    }

    public bool OnKey(UiKey key, PanelContext ctx) => false;
}
```
