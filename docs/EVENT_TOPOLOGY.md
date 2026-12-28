# Event topology — live in-process contract

> Status: normative for the current implementation. Every guarantee below is
> cited by a `file::Symbol` anchor against `origin/dev`. If code and doc
> disagree, code wins and the doc must be updated in the same PR.
>
> Citation rule: a `file::Symbol` here is a **fence**, not a hint.
> `tools/check-doc-cites.py` fails the build when the file is gone, when the
> anchored identifier is absent from the file, or when a backticked type is
> declared but constructed by nothing. The anchor replaced the old `file:line`
> citation so moving lines inside a file no longer makes a true sentence red.
>
> The fence is not enough for §1's tables, where the method anchor is the
> CONTENT of a row rather than a pointer to a place. §1.1 states the criterion
> those rows follow, and
> `tools/bin/harbor-gates-linux-x64 check-event-topology` enforces it: it
> resolves every anchor to the method body and compares the publish and
> subscribe call sites inside those bodies with the document, in both
> directions.
>
> Related: #27 (CellForge TUI epic — the renderer that consumes most of this),
> #33 (`Ui.Framework` into reusable layers — the reducer/TEA refactor §2
> describes), #44 (dispatcher topology), #47 (mandatory/optional sinks).

## 1. Actual topology

There is **no `Channel<AgentEvent>` in the core bus and no single
consumer/dispatcher thread**. The issue's "producers → channel → single
consumer/dispatcher → fan-out" sketch does not match the implementation:
`InMemoryEventBus.PublishAsync` fans out **synchronously and sequentially to a
snapshot of subscribers in the publisher's own call stack**.

```
producers (await PublishAsync directly)
  AgentLoop ..................... src/Harbor.AgentRuntime/Agents/AgentLoop.cs::RunCoreAsync
  ToolDispatcher ................ src/Harbor.AgentRuntime/Agents/ToolDispatcher.cs::AbandonLeftoverAsync,ExecuteSingleAsync,ReportProgressCore
  ToolCallGate .................. src/Harbor.AgentRuntime/Agents/ToolCallGate.cs::RefuseHook
  CompactionBehavior ............ src/Harbor.AgentRuntime/Agents/Pipeline/CompactionBehavior.cs::CompactAndPublishAsync,PublishFailureEventAsync
  SandboxedPluginTool ........... src/Harbor.Plugins.Registration/SandboxedPluginTool.cs::BlockAsync
  TurnRunner .................... src/Harbor.AgentRuntime/Agents/TurnRunner.cs::RunTurnAsync,FinishTurnAsync,CloseUnansweredCallsAsync
  TurnStreamExecutor ............ src/Harbor.AgentRuntime/Agents/TurnStreamExecutor.cs::ConsumeTurnStreamAsync,PublishUpdateAsync
  ToolRetryPolicy ............... src/Harbor.AgentRuntime/Agents/ToolRetryPolicy.cs::ValidateArgumentsAsync,CheckPermissionAsync,ExecuteWithRetryAsync
  UpdateCoalescer ............... src/Harbor.AgentRuntime/Agents/UpdateCoalescer.cs::FlushPendingAsync
  DefaultSessionContext ......... src/Harbor.AgentRuntime/Agents/DefaultSessionContext.cs::UpdateStatsAsync
        │ await _eventBus.PublishAsync(evt, ct)
        ▼
InMemoryEventBus.PublishAsync ... src/Harbor.Registries/Events/InMemoryEventBus.cs::PublishAsync
  0. fast path .................. src/Harbor.Registries/Events/InMemoryEventBus.cs::FastPathEligible
     (zero subscribers + no mandatory sink + ring unarmed ⇒ returns before
      touching a collection; falls through to the slow path otherwise)
  1. middleware pipeline (registration order; drop/throw ⇒ event dies here)
     ............................ src/Harbor.Registries/Events/InMemoryEventBus.cs::RunMiddlewareAsync (+899-905)
  2. scrollback ring append ...... src/Harbor.Registries/Events/InMemoryEventBus.cs::PublishSlowAsync (+src/Harbor.Registries/Events/EventBusScrollbackStore.cs::Append)
  3. lock-free snapshot .......... src/Harbor.Registries/Events/InMemoryEventBus.cs::PublishSlowAsync
  4. sequential awaited fan-out .. src/Harbor.Registries/Events/InMemoryEventBus.cs::PublishSlowAsync (+918-1012)
        │ same event reference to every subscriber in the snapshot, in subscription order
        ▼
subscribers (all in-process, each owns its IDisposable — see §6)
  DefaultAgent listeners (per caller) ....... src/Harbor.AgentRuntime/Agents/DefaultAgent.cs::Subscribe
  DiagnosticsAggregator (tool/agent errors) . src/Harbor.Application/Diagnostics/DiagnosticsAggregator.cs::DiagnosticsAggregator
  EventBroadcaster → IPC clients ............ src/Harbor.Ipc.Server/Protocol/EventBroadcaster.cs::Start
  InProcessHarborClient ..................... src/Harbor.Ipc.InProcess/InProcessHarborClient.cs::InProcessHarborClient
  CellForge REPL event pump ................. src/Harbor.Tui.CellForge.Host/ReplLifecycle.cs::RunAsync
  ReplRunner renderer #1 (live REPL) ........ apps/Harbor.App.Cli/Repl/ReplRunner.cs::RunInteractiveAsync
  ReplRunner renderer #2 (live REPL) ........ apps/Harbor.App.Cli/Repl/ReplRunner.cs::RunAskAsync
  DemoCommand renderer (demo scene) ......... apps/Harbor.App.Cli/Commands/DemoCommand.cs::RunScenesAsync
  CellForge bridges (one owned handle) ...... src/Harbor.Tui.CellForge/Chat/Streaming/EventSubscription.cs::EventSubscription
  DemoCellForgeScreen (demo scene) .......... apps/Harbor.App.Cli/Demo/DemoCellForgeScreen.cs::RecordTurnAsync
  TurnChangeOracle (turn summary) ........... src/Harbor.Application/Observability/TurnChangeOracle.cs::TurnChangeOracle
```

### 1.1 The rows' criterion

**Producer rows.** A producer row names a file and one method anchor (or a
comma-separated list of anchors) for every method in that file whose body
calls `IEventBus.PublishAsync`; no method is left out and none is invented.
The producer list is exhaustive over `src/` and `apps/`: every file in those
two trees that calls `IEventBus.PublishAsync` has a row, and no row names a
file that does not.

Three things are not call sites, and a row that lists one of them is wrong:

- the declaration of the method. `src/Harbor.Abstractions/Events/IEventBus.cs::PublishAsync`
  declares it, `src/Harbor.Registries/Events/InMemoryEventBus.cs::PublishAsync` and
  `src/Harbor.Plugins.Host/NullEventBus.cs::PublishAsync` implement it. The bus row of the
  diagram cites the declaration, not a call site, and the gate checks it as the
  declaration it is.
- a call on a receiver that is not an `IEventBus`.
- a helper whose name ends in `PublishAsync` but which does not call the bus.
  `CompactionBehavior.CompactAndPublishAsync` is such a helper; its row cites
  the method anchors that actually call the bus, not the helper's declaration.

**Subscriber rows.** A subscriber row names a method anchor for every method
whose body calls `IEventBus.Subscribe`. The list is exhaustive over `src/` and
`apps/`, and every anchor must resolve to a method whose body holds a
`Subscribe` call.

**Why this is written down.** `tools/check-doc-cites.py` asks whether a
symbol anchor names an identifier in the file, which is the right question for
a linear citation and the wrong one for this table. Here the method anchor is
the content of the row, not a pointer to a place, so a row that names one
method where the file has seven publishing methods passes the anchor fence.
The rule the fence cannot see is the one above: the row and the file must
agree on the set of call sites, in both directions.

`tools/bin/harbor-gates-linux-x64 check-event-topology` enforces what can be
decided from the text. For the producer rows it resolves each anchor to the
method body and compares the covered `PublishAsync` call sites with the file's
real sites, in both directions, and it reports a producer file that has no
row. For the subscriber rows it checks that every anchored method body holds a
`Subscribe` call.

One thing the gate does **not** decide, and why: whether a `.Subscribe(` call
is a bus subscription or an `IAgent` subscription. Both interfaces have a
`Subscribe` method, and the two are told apart by the TYPE OF THE RECEIVER,
which no line of text states. `src/Harbor.Telemetry.Core/TracingAgentProxy.cs::Subscribe`
is the live example: `inner.Subscribe(listener)` forwards to `IAgent.Subscribe`,
not to the bus, so it stays out of the list above. The exhaustiveness of the
subscriber list is therefore a claim a reader checks by reading, and the gate
checks the rows it can check.

Every entry in that subscriber list is a live `IEventBus.Subscribe` on a shipped
code path, and the list is exhaustive for `src/` + `apps/`. It was not
exhaustive until #2119: it named eight subscribers while the tree had eleven
bus subscriptions, because `TurnRunner`, `ToolRetryPolicy`,
`UpdateCoalescer` and `DefaultSessionContext` were publishing with no row
above, and `TurnChangeOracle` was subscribing with no row here. The list was
exhaustive without exception before that: until #664 it was not —
`EventBusAppStoreDispatcher` was listed here while no composition root
constructed it, and a type nothing builds is not topology. #594 then deleted
that branch (with the `AppStore` / `Harbor.Ui.Framework.Reducers` it fed), so
the list is now complete because there is nothing left off it.

`Channel<T>` exists **only at the edges**, never in the core bus:

| Channel | Location | Role |
|---|---|---|
| Per-client outbound queue, bounded 4096, `SingleReader = true` | `src/Harbor.Ipc.Server/Protocol/EventBroadcaster.cs::ClientRegistration` | replay-before-live per client; writer never silently drops |
| RPC client frame queue, bounded 4096, `DropOldest` | `src/Harbor.Ipc.Client/Protocol/MessagePackRpcClient.cs::BoundedChannelOptions` | wire frames arriving from the server; not a bus subscriber |
| In-process client queue, bounded 1024, `DropOldest` | `src/Harbor.Ipc.InProcess/InProcessHarborClient.cs::IsConnected` | latest-events-visible TUI semantics |
| CellForge REPL event pump, unbounded, `SingleReader = true` | declared `src/Harbor.Tui.CellForge.Host/CellForgeReplRunner.cs::UnboundedChannelOptions`, written `src/Harbor.Tui.CellForge.Host/ReplLifecycle.cs::RunAsync`, drained `src/Harbor.Tui.CellForge.Host/ReplLifecycle.cs::LoopAsync` | marshals bus events onto the frame-loop thread. The only `Channel<AgentEvent>` in the repo, and it is **downstream of** `Subscribe`, not inside the bus |
| Steering queues (agent control, **not** events) | `src/Harbor.AgentRuntime/Agents/AgentSteeringQueue.cs::AgentSteeringQueue` (held by `DefaultAgent.cs::AgentSteeringQueue`), `src/Harbor.AgentRuntime/Agents/SubAgentRunner.cs::SubAgentRunner` | agent steering messages, unrelated to the bus |
| Provider LLM stream channels | `src/Harbor.Providers.*/…LlmClient.cs` | raw LLM deltas before they become `MessageUpdateEvent`s |

## 2. Who updates the store

The bus **never writes a store itself**. What a subscriber does with the event
is the subscriber's business, and the live branches are:

- **TUI / CLI** — the renderer is the subscriber. `ReplRunner.cs::RunInteractiveAsync,RunAskAsync` and
  `DemoCommand.cs::RunScenesAsync` hand every event to `ITuiRenderer.RenderAsync`, and the
  renderer dispatches into a `UiStore`
  (`src/Harbor.Tui.AnsiPlain/AnsiPlainTuiRenderer.cs::RenderAsync`,
  `src/Harbor.Tui.CellForge/Chat/CellForgeTuiRenderer.cs::PumpProjection`), which reduces it
  through `HarborChatReducer` (`src/Harbor.Ui.App/State/HarborChatReducer.cs::HarborChatReducer`) via the
  generic `UiStore` (`src/Harbor.Ui.Framework.State/State/UiStore.cs::UiStore`).
  The CellForge REPL takes the same route via its `_events` pump
  (`ReplLifecycle.cs::LoopAsync`).
- **Avalonia desktop (moved to contrib)** — the desktop event router moved with
  the application to `contrib/desktop-avalonia`, outside the product tree this
  document fences.
- **The flat-`AppState` branch no longer exists.** This document used to carry a
  "dead branch, do not follow it" entry here describing
  `EventBusAppStoreDispatcher` → `AppStore` → `Harbor.Ui.Framework.Reducers.AppReducer`
  as the second UI-state projection, with a note that no composition root
  constructed any of it. That note is gone because the code is: #594 deleted
  all three, and with them the whole `src/Harbor.Ui.Framework.Reducers`
  project. #597 then deleted the records the branch used to fold into, so
  `AppState` / `ChatViewState` / `ChromeViewState` / `SessionsViewState` are
  gone too, and no subscriber list here names them. `SessionInfo` moved to its
  own file rather than away — it is live, and `ChatDomainState.Sessions` holds
  it.
  The caveat is not lost, it is enforced —
  `tests/Harbor.Architecture.Tests/LegacyFlatTeaBranchRule.cs` fails the build
  if any of it returns, and fails it in the same assertion block that requires
  `State/HarborChatReducer.cs` (in `Harbor.Ui.App`) + `State/UiStore.cs` (in `Harbor.Ui.Framework.State`) to still be present, so the
  rule cannot be satisfied by deleting the *live* fold instead. It also fails on
  the two view-model *shadows* `ChatViewState.cs` used to declare, matched by
  (name, namespace) so the live `Harbor.Ui.App.ViewModels` copies are
  never condemned.
- **Session persistence** is a separate claim: `ISessionStore` implementations
  (Jsonl/Memory/Sqlite) are written on the agent path, **not** via bus
  subscription — there is no atomicity between "event published" and "message
  persisted" (the dual-write gap from the issue is real: a crash between the two
  leaves them inconsistent).
- **Mandatory vs optional projections:** subscribers are **not** classified by the
  fan-out loop (§4) — but the *sink* side is. #47/S3 added
  `IEventBusMiddleware.SinkKind` (mandatory/optional, declared per sink, computed
  once at composition time) and the exhaustive verdict table lives in
  [`docs/EVENT_BUS_SINKS.md`](./EVENT_BUS_SINKS.md). "Mandatory projection never
  silently skipped" is now enforced for sinks — a bus with a mandatory sink
  always runs the full path, and optional sinks on the fast path are drained and
  counted rather than dropped. Subscriber-side mandatoryity stays implicit: the
  fast path requires **zero** subscribers, so a subscriber's presence is already
  a disqualifier (§7.5).

## 3. Ordering guarantees

- **G1 — per-producer sequential order.** A single producer that `await`s each
  `PublishAsync` before the next publish is observed in publish order by every
  subscriber that stays attached: the fan-out loop awaits handlers in snapshot
  order per event (`InMemoryEventBus.cs::PublishSlowAsync,DispatchToSubscribersAsync`), and sequential awaits
  serialize publishes. Tested: `EventTopologySemanticsTests.SingleProducer_OrderPreserved`.
- **G2 — single observed sequence per publish.** All subscribers in one
  publish's snapshot receive the **same event reference in the same position**
  of their stream (snapshot taken once at `InMemoryEventBus.cs::PublishSlowAsync`). Tested:
  `EventTopologySemanticsTests.SingleObservedSequence_AllSubscribersSeeSameOrder`.
- **G3 — NO wall-clock / cross-producer total order.** Concurrent publishers
  interleave arbitrarily; "channel-acceptance order" is just whichever
  `PublishAsync` body runs first — there is no sequence number on `AgentEvent`
  (contrast `EventEnvelope.Sequence` at the IPC edge,
  `EventBroadcaster.cs::Sequence`). Subscribers attached mid-flight may miss earlier
  events of a concurrent burst.
- **G4 — no order across parallel callbacks, by construction.** Callbacks run
  sequentially in subscription order, but a slow subscriber is orphaned after
  its budget (§5) and continues concurrently — its completion order relative
  to later events is undefined.

## 4. Accepted vs processed, crash/shutdown losses

- **G5 — awaited publish ⇒ delivered to attached fast subscribers.**
  `PublishAsync` returns only after every subscriber in the snapshot has been
  awaited (or orphaned/evicted, §5). There is no queue behind the call: when
  the returned `Task` completes, fast subscribers have processed the event.
  Tested: `EventTopologySemanticsTests.AwaitedPublish_MeansDelivered`.
  (This is stronger than "accepted ≠ processed": for the common case they
  coincide; they diverge only for over-budget slow subscribers, whose orphaned
  task stays observed via a fault-logging continuation,
  `InMemoryEventBus.cs::DispatchToOneAsync`.)
- **No durability in the bus.** Crash loses everything not yet in
  `ISessionStore`: the scrollback ring is memory-only, and there is no
  graceful-shutdown drain API — `IEventBus` declares no `Dispose`/`Complete`
  (`src/Harbor.Abstractions/Events/IEventBus.cs::IEventBus`) and `InMemoryEventBus`
  implements neither. Shutdown hygiene lives in subscribers:
  `EventBroadcaster.DisposeAsync` unsubscribes and stops per-client writers
  (`EventBroadcaster.cs::DisposeAsync`), `InProcessHarborClient` unsubscribes and
  completes its channel (`InProcessHarborClient.cs::SubscribeToEventsAsync`). In-flight
  `PublishAsync` calls honour the caller's `CancellationToken` — cancellation
  abandons the remaining fan-out (tail loss by design).
- **Late subscribers get future events only.** `Subscribe` never replays
  (`InMemoryEventBus.cs::Subscribe`); history is available only as an explicit
  pull via `GetScrollback` (repeatable point-in-time copy,
  `src/Harbor.Registries/Events/EventBusScrollbackStore.cs::GetScrollback`). Tested:
  `EventTopologySemanticsTests.LateSubscriber_SeesFutureOnly_ScrollbackIsSnapshot`.
  Cross-process reconnect replay exists **only** at the IPC edge via
  `lastSequence` cursor against the 1000-envelope server ring
  (`EventBroadcaster.cs::MaxReplayEnvelopes`); a gap older than the ring
  requires full resync (no in-bus cursor/dedup primitive).
- **The scrollback ring is armed by its first reader (#518).** The topology
  answer to "is retention part of the bus contract?" is *yes* — the pull above is
  a declared in-process guarantee, and `IEventBus` is public in the
  zero-dependency `Harbor.Abstractions` assembly that every plugin references
  (`IPluginLoadHost.EventBus` hands a live bus to out-of-tree plugin code,
  `src/Harbor.Plugins.Abstractions/IPluginLoadHost.cs::EventBus`; the desktop app, now
  in `contrib/desktop-avalonia`, declares `[Exposes(typeof(IEventBus))]` on its
  AppHost as a validated DI capability).
  "No production callers" is therefore **not a provable claim**
  here, and the ring was not deleted. What *was* wrong is the cost: arming
  retention by capacity made a ring nobody read cost a slot write under a lock
  on every publish **and** silently disqualified the fast path for every shipped
  preset (0/200 qualifying publishes on CLI and desktop, 200/200 only headless;
  the preset is `EventBusScrollback = 1000`,
  `src/Harbor.Hosting/HarborComposeOptions.cs::TelemetryExportPath`).
  Retention is now armed by the first `GetScrollback` call
  (`src/Harbor.Registries/Events/EventBusScrollbackStore.cs::GetScrollback`), so:
  - an unread ring costs nothing, and the fast path is reachable for the
    shipped presets;
  - history is complete **from the first read onward**. Events published
    strictly before the first read were not retained, and a publish racing the
    arming may be missed — an accepted gap for a diagnostic pull;
  - arming is one-way and permanent, and a disabled ring (`maxScrollback <= 0`)
    can never be armed (`src/Harbor.Registries/Events/EventBusScrollbackStore.cs::Append`).
  Tested: `EventBusRetentionArmingGuardTests` (both halves — the ring stays free
  while unread and is genuinely maintained once read, so the fast path can never
  be won by silently dropping history), and the shipped-preset regression row
  `EventBusSinkCompositionTests.DesktopPreset_ZeroSubscribers_Qualifies`.

## 5. Subscriber-error and backpressure policy

- **Throwing subscriber is evicted, others continue** — an exception in one
  handler marks it dead and removes it after the publish
  (`InMemoryEventBus.cs::DispatchToOneAsync`), never halting the renderer or other
  subscribers. Pre-existing test: `EventBusTests.FailingSubscriber_DoesNotBlockOthers`.
- **An agent listener that throws is logged and KEPT** — `IAgent.Subscribe` wraps
  the caller's callback so the exception never reaches the bus
  (`DefaultAgent.cs::WrapListener`); the bus would otherwise evict the subscriber, which
  would silently unsubscribe a listener that had one bad day. The agent's
  listeners are the one place where the bus's eviction rule does not apply.
  Tested: `AgentListenerFanOutTests.ThrowingListener_IsLoggedAndSkipped_AndStaysSubscribed`.
- **Middleware failure drops the event for everyone** — a `false` return or a
  throw anywhere in the pipeline returns before scrollback and fan-out
  (`InMemoryEventBus.cs::RunMiddlewareAsync`). Middleware is therefore a mandatory
  filter, not an optional listener.
- **Slow-subscriber budget (A4):** each handler gets `DefaultHandlerBudget`
  (250 ms, `InMemoryEventBus.cs::TimeSpan`); an over-budget handler is left behind
  (orphaned but observed), accrues a strike, and is evicted after
  `MaxSlowStrikes` (3, `InMemoryEventBus.cs::MaxSlowStrikes`) consecutive strikes
  (`InMemoryEventBus.cs::RecordSlowStrikeAsync`). `TimeSpan.Zero` disables the budget
  (legacy blocking semantics). Pre-existing tests:
  `EventBusBackpressureTests` (all three cases).
- **Scrollback eviction (drop-oldest):** at capacity the oldest slot is
  overwritten in place, head advances (`src/Harbor.Registries/Events/EventBusScrollbackStore.cs::Append`).
  Tested: `EventTopologySemanticsTests.Scrollback_EvictsOldest_NoLossBelowCapacity`.

## 6. Subscription lifecycle

- Every `Subscribe` returns an `IDisposable`; disposal CAS-removes that exact
  `Subscription` record (`InMemoryEventBus.cs::Subscribe`). Disposal is
  idempotent (`_action = null` after first invoke,
  `InMemoryEventBus.cs::Unsubscriber`).
- Holders responsible for disposal: `EventBroadcaster.DisposeAsync`,
  `InProcessHarborClient`, the CellForge REPL pump (`using var busPump`,
  `ReplLifecycle.cs::RunAsync`), CellForge bridges
  (`Subscription` property, `ChatScreenBridge.cs::StatusViewModel`),
  `DiagnosticsAggregator`, and the REPL runners / `DemoCommand`
  (process-lifetime, never disposed — acceptable, bus is process-lifetime too).
- `DefaultAgent` holds no bus subscription of its own (#1561). `IAgent.Subscribe`
  hands the caller a bus subscription, so the CALLER owns its disposal
  (`DefaultAgent.cs::Subscribe`); disposing the agent stops delivery without
  touching the bus — the listener wrapper checks the agent's disposed flag
  before it calls the callback (`DefaultAgent.cs::Dispose`).
- Unsubscribing mid-publish does not affect the in-flight snapshot (the
  publisher iterates its own `ImmutableArray` copy). Tested:
  `EventTopologySemanticsTests.Unsubscribe_StopsFutureEvents_IdempotentDispose`.
- References are strong: handlers are rooted by the bus until disposed. There
  is no weak-subscription mode; forgetting to dispose a short-lived subscriber
  on a process-lifetime bus leaks it (documented, not tested — static by
  inspection).

## 7. Explicitly NOT guaranteed (open questions for reviewer)

1. Session separation / stale-generation filtering / "accounting may still
   update usage" live above the bus (agent/store layers) — no bus primitive
   covers them; semantic tests deferred until those layers declare contracts.
2. IPC reconnect snapshot+tail with cursor dedup and lost-window resync is an
   `EventBroadcaster` behavior, covered by `tests/Harbor.Ipc.Tests` — not
   duplicated here.
3. "Projections never execute domain commands as a replay side effect" is a
   design rule with no enforcement point; needs a harness-level (not bus-level)
   test.
4. Whether the dual-write gap (§2) needs an outbox/atomic-commit mechanism is
   a #27 migration decision, not a bus guarantee.
5. Whether subscribers need mandatory/optional kinds (§2) is **decided for
   sinks** in #47/S3 — see `docs/EVENT_BUS_SINKS.md`. A *subscriber*-side kind
   is still redundant while the fast path requires zero subscribers, and becomes
   necessary only if a future topology ever fans out to a partial set.
6. `IEventBus.PublishAsync` stays `Task` — **decided in #47/S4**, against the
   measurement rather than by preference (the issue's own criterion #1 offered
   `Task` as an answer; criterion #2 forbade the redesign without an allocation
   sample first). Three findings, in the order they matter:
   - **There is no state machine to unbox.** `InMemoryEventBus.PublishAsync`
     (`InMemoryEventBus.cs::PublishAsync`) is not an `async` method — it is a plain method
     with three returns. A state machine must exist before it can be boxed.
   - **Nothing on the synchronous path suspends.** A subscriber that returns an
     already-completed `ValueTask` — the common case, and the one
     `PublishAsync_1Sub` measures — takes `DispatchToOneAsync`'s
     `IsCompletedSuccessfully` branch (`InMemoryEventBus.cs::DispatchToOneAsync`) and returns
     without a real suspension, so the `async Task` helpers beneath it stay
     structs on the stack and hand back the builder's cached completed task.
   - **The bytes that remain are not the interface's.** 200 B/publish on the
     one-subscriber path, attributed exhaustively in `docs/BENCHMARKS.md` §5.4.3:
     80 B (`Task<(bool, AgentEvent)>` from `RunMiddlewareAsync`), 80 B **per
     subscriber** (`Task<(DispatchOutcome, Task?)>` from `DispatchToOneAsync`),
     40 B (the fan-out method's own `Task`). All three are `private` results. A
     `ValueTask` on the *interface* cannot reach any of them; re-shaping those
     three *private* signatures can, and needs no interface change.

   The two neighbouring seams are already `ValueTask` and stay that way —
   `Subscribe(Func<…, ValueTask>)` and `IEventBusMiddleware.ProcessAsync`
   (`IEventBusMiddleware.cs`) — so the shape here is not an inconsistency: it
   follows what each seam's own allocations demand.

   What this decision costs, recorded so it is not rediscovered as a fresh idea:
   the 200 B is still there. Removing it is a **separate, private, three-signature
   change** (`RunMiddlewareAsync`, `DispatchToOneAsync`,
   `DispatchToSubscribersAsync`), gated on its own allocation measurement — not a
   public interface edit smuggled in under a performance heading.

   Blast radius, searched rather than recalled (issue criterion #3), measured on
   `origin/dev` at `259d0a5d`: **392** `PublishAsync` call sites repo-wide, of
   which **39 are product code** (`src/Harbor.AgentRuntime` 38,
   `src/Harbor.Plugins.Registration` 1) and the rest are tests and benchmarks
   (`tests/` 353); **8 implementors** of `IEventBus` (`InMemoryEventBus`,
   `NullEventBus`, and six test doubles: `CancelHonoringBus`,
   `CancelOnTurnStartBus`, `ThrowingUpdateBus`, `FakeEventBus`,
   `RecordingEventBus`, `BenchEventBus`); `contrib/` has **zero** call sites,
   which is also why an interface change there would have gone unverified, CI
   does not compile it. Of the 393 sites, 362 are awaited, 26 hand the `Task`
   to a caller that awaits it (25 of them in `tests/`, and one product site,
   `src/Harbor.AgentRuntime/Agents/TurnStreamExecutor.cs::PublishUpdateAsync`, an expression-bodied
   helper whose callers all await), and 5 are sync-waited in the benchmarks. All
   40 product sites await exactly once, so the `Task`→`ValueTask` single-await
   hazard would not have broken anything today, and would still be a hazard,
   silently, at the seam 39 call sites would be re-pointed at.

   Enforced by `tests/Harbor.Registries.Tests/EventBusPublishShapeTests.cs`,
   which pins the shared-instance property on the fast path and on the
   synchronous fan-out (plus G5 delivery, so "one cached task" can never be bought
   by skipping a subscriber) and carries the positive control that makes those two
   assertions falsifiable: a genuinely suspending subscriber *must* return a
   per-call task.
