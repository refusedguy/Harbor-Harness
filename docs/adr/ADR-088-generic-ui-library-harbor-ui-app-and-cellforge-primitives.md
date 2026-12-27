# ADR-088: Generic UI library, Harbor UI app layer, CellForge primitives and replaceable renderers

> **Status (2026-12-27):** accepted for Phase 0 guardrails. Dated record for the baseline
> `origin/dev` `39a79c6e`, which includes the merged UI-debug work from PR #4416. No product
> behavior changes in Phase 0. Latest existing ADR was 087; 088 is the next free number.

## Status

Accepted for the Phase 0 architecture and guardrails. Product moves start in Phase 1 and
later phases listed below. The owner clarifications from 2026-12-27 choose the recommended
defaults; the remaining owner callouts are recorded at the end and do not block Phase 0.

## Context

`Harbor.Ui.Framework*` is advertised as a reusable renderer-agnostic UI library, but the
current code mixes generic primitives with Harbor domain code. On baseline `39a79c6e` the
family has 204 `.cs` files in 8 projects, 32,310 lines. 122 files and 202 top-level types
are Harbor-specific or carry a Harbor domain-assembly reference; the whole
`Harbor.Ui.Framework.Projection` and `Harbor.Ui.Framework.Sessions` projects are
Harbor-specific. `Harbor.Ui.Framework.Rendering` also carries Harbor chat widgets
(`StatusViewModel`, `MascotPhases`, `ApprovalGateView`, `QuestionFormState`,
`QuestionFormView`) beside generic cell, input, diff and markdown primitives. The
packable projects ship stale `InternalsVisibleTo` entries for moved desktop apps and
contrib renderers.

`Harbor.Tui.CellForge` owns both TUI rendering and semantic UI state in `Chat/Widgets`
(settings, pickers, provider auth, shell chrome, overlays, palettes, toasts and welcome
state). `UiDebug` is a 18-file folder inside the shipping renderer and in the CLI closure.
`apps/Harbor.App.Cli/Repl` has two bootstrap paths: local mode wires `IAgent` and
`ISessionStore` directly, while remote attach uses `AttachRunner`, `AttachClientRuntime`
and a second `CellForgeReplRunner`. `IHarborClient` lacks approvals, questions, steering,
session paging and settings/auth operations. `ProviderAuthStateMachine` and
`OnboardingFlow` still hold raw key fields.

The owner asked to move the needed UI work into a TEA/UI layer without polluting the
reusable library. The four planning inputs and the synthesis are reconciled in this ADR.
ADR-014 already records that `Harbor.Ui.Framework.Sessions` cannot move to
`Harbor.Application` because it is Presentation code; this ADR moves it to the new
Presentation app layer instead. ADR-015 records the shared string catalogue home; product
strings move with the app layer in Phase 2 F1.

## Decision

### 1. Library scope: Option A, strict generic

`Harbor.Ui.Framework*` is the generic, Harbor-domain-free reusable UI library.
Harbor chat, agent, session, settings, panel, string, command and palette UI moves to the
new `Harbor.Ui.App` project. Option B (declare `Harbor.Ui.Framework` Harbor's own UI
framework) is rejected because package metadata and READMEs promise a reusable
renderer-agnostic package and the generic primitives already form a coherent subset.

### 2. Target project graph, layers and references

| Project | Layer | Packaging | Owns | Must not reference |
|---|---|---|---|---|
| `Harbor.Ui.Framework` meta, `.Abstractions`, `.State`, `.Services`, `.ViewModels`, `.Rendering` | Domain for `.Abstractions`, Presentation for the rest | Meta and `.Rendering` packable; others ship through meta | Generic TEA store and state primitives, generic input, key, diff, markdown, cell, screen and widget primitives, generic view-models, service contracts and helpers | Harbor domain/product types; `Harbor.Tui.*`, `Harbor.Terminal.*`, `Harbor.Ui.App*`, `Harbor.Application`, `Harbor.AgentRuntime`, `Harbor.PolicyConfig`, `Harbor.SessionContext`, `Harbor.Hosting`, storage, providers, tools, IPC implementations, GUI toolkits |
| `Harbor.Ui.Framework.Projection`, `.Sessions` | Presentation | Non-packable today | Retire after F2/F3 move their contents | No new code after this ADR |
| `Harbor.Ui.App` (new, single project) | Presentation | Non-packable, AOT-clean | Harbor UI state, reducers, effects, projections, view-models, sessions, services, palettes, panel contracts, strings, commands, ports, `HarborUiState`/`HarborAppMsg`/`HarborEffect`/`HarborUiStore`, and later `HarborClientHost` and controllers from `Repl` | Any `Harbor.Tui.*`, `Harbor.Terminal.*`, `Harbor.Application`, `Harbor.AgentRuntime`, `Harbor.PolicyConfig`, `Harbor.SessionContext`, `Harbor.Hosting`, `Harbor.Storage.*`, `Harbor.Providers.*`, `Harbor.Tools.*`, `Harbor.Ipc.Client/Server/InProcess`, Avalonia, WPF, MAUI, Blazor, renderer cell, `ScreenBuffer`, `Rect` or block types |
| `Harbor.Tui.CellForge` (+ existing Engine, Syntax, Prompts, Primitives, Effects, Raster) | Presentation | Existing packaging | TUI primitive/widget library (Engine, Generic, Chat blocks, overlays, panels, welcome, mascot), CellForge store adapter/projector, and screen composition | Harbor domain state ownership, storage/providers/daemon internals, `UiDebug` project |
| `Harbor.Tui.CellForge.Widgets` (optional, non-packable) | Presentation | Non-packable | Only if AnsiPlain later shares the Harbor cell widgets; not a renderer-neutral generic package | App state ownership, daemon/storage/network |
| `Harbor.Tui.CellForge.Host` (new, non-packable) | Presentation | Non-packable | TUI client host and loop moved from `Repl` | Business logic, daemon clients, storage/providers |
| `Harbor.Tui.CellForge.UiDebug` (new, non-packable) | Dev/test harness | Non-packable | Scenario runner, step executor, snapshots, frame capture and gallery tooling moved out of the shipping renderer | Production shipping path, ownership of app state |
| Future `Harbor.App.Avalonia` / `Wpf` | Composition root + native adapter | Not in this solution | Native controls and input over `Harbor.Ui.App` state, messages and the same `IHarborClient` contracts | `Harbor.Tui.*`, CellForge, terminal types |
| Daemon and core (`Harbor.Hosting`, `Application`, `AgentRuntime`, `PolicyConfig`, `Ipc.*`, storage, providers, tools) | Unchanged | Unchanged | Canonical sessions, agent loop, tools, permissions, approvals, providers, MCP/LSP, IPC server | UI or renderer types |

The default for the Harbor cell-widget layer is to live inside `Harbor.Tui.CellForge` as a
coherent primitive/widget layer. `StatusViewModel`, `MascotPhases`, `ApprovalGateView` and
`QuestionFormView` move out of generic `Harbor.Ui.Framework.Rendering` into that layer;
`QuestionFormState` moves to `Harbor.Ui.App`. A separate non-packable
`Harbor.Tui.CellForge.Widgets` assembly is allowed later only if `AnsiPlain` shares those
widgets; it is not a generic renderer-neutral package.

CellForge owns a store adapter/projector. `Harbor.Tui.CellForge` converts `HarborUiState`
snapshots into its own screen and view models (`ScreenModel` and snapshot types) and
composes screens from primitives. Primitives receive projected props plus semantic
callbacks or messages. They never read the store, domain, IPC or daemon directly. Input
and effects return through the client host as semantic messages or commands.

`Harbor.Tui.CellForge.Host` moves the TUI client host and loop out of `Repl`.
`Harbor.Tui.CellForge.UiDebug` is the dev harness project. CellForge must not reference
UiDebug. The seam is an explicit `InternalsVisibleTo` allowlist first, with a narrow probe
contract considered later. UiDebug is excluded from AOT and shipping publish through a
conditional build while the dev CLI verb (`ui-debug`) stays available in normal developer
builds.

Daemon and core stay unchanged. `Harbor.Hosting` wires the UI as the composition root.
`Application`, `AgentRuntime`, `PolicyConfig`, `Ipc.*`, storage, providers and tools never
reference UI.

### 3. Generic TEA store and state composition

`Harbor.Ui.Framework.State` owns:

- `UiStore<TState, TMsg, TEffect>` with one state snapshot, a revision owned by the store
  and delivered in change event args, lock-free compare-and-swap dispatch and subscriber
  fan-out.
- `IUiReducer<TState, TMsg, TEffect>`, `IReducerPlugin<TState, TMsg, TEffect>`,
  `ReduceResult<TState, TEffect>` and `IEffectRunner<in TEffect>`.
- `FrameworkUiState` for generic input, focus, scroll, viewports and panel layout.

Revision lives in the store and event args, not in mutable stamping on state records.
`Harbor.Ui.App` composes `HarborUiState` from `FrameworkUiState Ui`, `ChatDomainState Chat`
and the new Harbor UI slices. `HarborUiStore` is the single root store. Reducers are pure
functions over immutable records; effects own I/O and async work. A slice has one owner.
Old fields, files and types are deleted in the same PR that moves them. No second store,
no compatibility facades, no type forwarders and no dual-state transition period.

Renderers keep paint, cell buffers, layout and hit boxes, animation, spring, Kitty, DSL,
wordmark and renderer caches. The app owns semantic state: focus, selection, query, drafts,
phase, overlays, shell flags and similar behavior-driving state.

### 4. State ownership and moves

Phase 2 moves Harbor `Ui.Framework.Abstractions` ports, strings, slash commands, overlay
ids and panel/plugin contracts to `Harbor.Ui.App` (F1, F5c). `Services` palettes,
file-tree, git, status and string registration and the entire `.Sessions` project move in
F2. The entire `.Projection` project moves in F3 and the project retires. Generic
`StoreSubscriberViewModel<TState>`, diff, query and palette view-models are genericized
and Harbor view-models move in F4.

F5 creates the generic store and `FrameworkUiState`, moves Harbor state and reducers into
`Harbor.Ui.App`, renames `TuiEffect`/`TuiEffectHost` to `HarborEffect`/`HarborEffectHost`,
moves Harbor workspace fields out of generic state and retargets plugin panel contracts.
F5 deletes the old types instead of keeping aliases. F6 creates the CellForge
primitive/widget layer and moves the Harbor cell widgets. F7 cleans package metadata,
READMEs and `InternalsVisibleTo` lists.

Phase 3 moves settings, pickers, provider auth, shell chrome, composer, dialogs,
approvals, toasts, palette, welcome, panels, panel data and streaming trackers into
`Harbor.Ui.App` with their reducers and controllers. Each slice deletes its renderer-local
owner in the same PR.

### 5. Secrets

Raw provider or onboarding keys never enter `HarborUiState`, slice records, snapshots,
JSON, manifests, logs, traces, diagnostics or `ToString()` output. State stores only the
masked summary: `KeyLength`, masked field length, `ProviderKeyFingerprint`, phase,
selection, error and notice. A host secret buffer or auth service owns the raw key. An
effect carries an opaque secret token or reference, never the key text.

Phase 0 adds the structural secret-field rule and a shrink-only allowlist for the current
raw-key debt in `ProviderAuthStateMachine`, `ProviderAuthModels` and `OnboardingFlow`. The
S5 slice replaces that debt and adds sentinel tests across state snapshots, gallery
manifest and frames, trace records, logs and diagnostics.

### 6. Daemon and client interaction

`IHarborClient` stays the facade and splits into role interfaces in
`Harbor.Ipc.Abstractions`: `IHarborConnection`, `IHarborRunClient`,
`IHarborSessionClient`, `IHarborCatalogClient`, `IHarborInteractionClient`,
`IHarborSettingsClient` and `IHarborPanelDataClient`. New DTOs live in
`Harbor.Ipc.Abstractions`, not in frozen `Harbor.Abstractions`.

The daemon owns canonical state. The client owns TEA state and view projections. Local
mode runs the full local daemon host with `InProcessHarborClient`. Remote mode uses
`IpcHarborClient` and `ReconnectingHarborClient`, which moves into `Harbor.Ipc.Client`.
Both paths use one `HarborClientHost` in `Harbor.Ui.App`. A parity test drives both clients
with the same scripted operations and requires identical messages and state transitions.

The server `InteractionBroker` registers the asker and presenter with `PermissionService`
and `UserQuestionService`, routes `InteractionRequested` to the session owner and validates
the 4-tuple identity on `RespondApprovalAsync` and `RespondQuestionAsync`. Timeout,
disconnect and abort fail closed as `Deny` or `Unavailable`. This fixes the current remote
attach behavior that silently denies approvals and returns `Unavailable` questions.

`HarborRequest` and `HarborEvent` union tags stay append-only. Adding a variant updates the
union census, formatters, codecs, handler coverage, V3 compatibility fixtures and the
handshake version and capabilities together.

### 7. Settings split

Daemon-owned settings, auth status, catalog, plugins and skills pass through
`IHarborSettingsClient`. Client-local preferences (theme, shell, sidebar, panels, mascot,
welcome, vim, hints) pass through `IClientPreferencesStore`, implemented in the
composition root. Existing config keys stay readable by one parser, and the settings slice
adds an old/new round-trip test.

### 8. Panels, commands and plugin contracts

Panel provider, plugin, context and service contracts move from
`Harbor.Ui.Framework.Panels` to `Harbor.Ui.App.Panels`. The file-scoped plugin layer
exceptions and `PluginAssemblyReferences` allowlist retarget to `Harbor.Ui.App`. The
`Harbor.Terminal.Abstractions` meta-package carrier edge is updated or removed when the
panel contracts move. `S1` creates one `Harbor.Ui.App.Commands` registry and metadata table
that resolves help, palette and slash-command duplication; TUI-only commands register in
the TUI adapter.

### 9. Packaging, versioning and compatibility

Removing Harbor types from the packable `Harbor.Ui.Framework` and `Harbor.Ui.Framework.Rendering`
packages is a breaking package change. The release plan records the major or minor version
bump and migration note before the F7 package cleanup lands. `Harbor.Ui.App`,
`Harbor.Tui.CellForge.Widgets` (if created), `Harbor.Tui.CellForge.Host` and
`Harbor.Tui.CellForge.UiDebug` stay non-packable. Any newly packable or materially changed
package gets a PublicAPI baseline. `contrib/desktop-avalonia` is updated or documented as
excluded in the same release plan. READMEs, package descriptions and tags describe the
generic scope after F7.

### 10. No thin facades

Namespaces rename to `Harbor.Ui.App.*`. Callers migrate and old types, files and shims
are deleted in the same PR. No forwarding methods, aliases or dual-state transitions are
kept.

### 11. Phase 0 guardrails

The Phase 0 PR adds only architecture guardrails and the trigger coverage they require:

- `UiFrameworkPollutionRules` freezes 122 Harbor-specific files and 202 top-level types in
  `UiFrameworkPollutionLedger` with a reason per file, fails on any new unlisted
  Harbor-specific file or type, fails on stale ledger rows, and freezes project references,
  package references and `InternalsVisibleTo` friend lists for every
  `src/Harbor.Ui.Framework*` project.
- `UiAppLayerBoundaryRules` discovers `src/Harbor.Ui.App*` when it exists and forbids
  renderer, terminal, GUI, application and infrastructure references, renderer cell,
  `ScreenBuffer` and `Rect` types, packable output and indirect TUI/GUI closure edges.
  Synthetic graphs prove each rule fires while today's tree stays green.
- `StateSecretRules` scans future `Harbor.Ui.App*`, UiDebug snapshot files and the auth
  debt files for raw secret-shaped fields, freezes the five existing raw-key debt rows in
  a shrink-only allowlist and supplies `SecretSentinel` plus planted-artifact controls.
- `UiRendererOwnershipRules` freezes the `Harbor.Tui.CellForge` `InternalsVisibleTo`
  allowlist, forbids shipping references to a future UiDebug project and activates the
  non-packable and extraction-leftover checks when that project exists.
- `UiWorkflowFilterCoverageTests` parses `ci.yml` filters, `demo.yml` push paths and
  `tools/ci-project-lists.json`, requires `ui`, `ui_artifacts`, `aot` and demo coverage for
  UI/TUI projects, test projects and the CLI closure, and proves a planted unupdated
  `Harbor.Ui.App` project would be reported. The same PR adds the four missing CLI-closure
  entries (`Harbor.Intelligence`, `Harbor.Logging`, `Harbor.Tui.CellForge.CodeGen`,
  `Harbor.Tui.CellForge.Primitives`) to the `aot` filter and `src/Harbor.Ui*/**` to the
  demo push paths.

`docs/ARCHITECTURE_LAYERS.md` gains a short pointer to this ADR without adding fake matrix
rows. `rule-tiers.json` is regenerated with `harbor-gates gen-artifacts --write`.

### 12. Phased roadmap summary

| Phase | Scope | PRs |
|---|---|---:|
| 0 | ADR-088, shrink-only ledgers, future-project rules, workflow filter coverage | 1 |
| 1 | Extract `Harbor.Tui.CellForge.UiDebug` out of the shipping renderer; seam allowlist; non-packable and conditional AOT/shipping exclusion | 1-2 |
| Parallel I | `Harbor.Ipc.Abstractions` role contracts and DTOs (I1); daemon ops, clients and reconnect move (I2); `InteractionBroker` fail-closed approvals/questions (I3) | 3 |
| 2 (F1-F7) | Create `Harbor.Ui.App` and move Abstractions, Services, Sessions, Projection, ViewModels, generic store, Harbor state, panel contracts, CellForge widgets and package cleanup | 10-11 |
| 3 (S1-S14) | Commands, settings, model picker, session picker, provider auth and onboarding secrets, client host core, composer, dialogs/approvals, shell chrome/sidebar, overlays/toasts, palette, welcome/projections, panels/panel data, streaming trackers | 14-18 |
| 4 (H/B) | `Harbor.Tui.CellForge.Host`; shared `AddHarborClient`; local full host plus `InProcessHarborClient`; remote reconnect; delete attach duplicates | 4 |
| 5 | Final cleanup, headless replacement proof without CellForge, full gallery/golden/perf/AOT/pack verification | 1-2 |
| Follow-ups | Panel rows from registry, single command metadata registry, shell cache, explicit shell presets, typed hit testing, plain/AnsiPlain decision | separate |

Estimated scope: 33-38 PRs, about 300-450 file touches, 20-30k lines moved or refactored.
Top risks are state rename churn on hot paths, plugin panel exception retargets,
golden/gallery churn, secret leakage during auth moves, local/remote divergence, wire
protocol skew, missing CI filters for new projects and conflicts with active PRs. The
Phase 0 ledgers, stacked small PRs, one owner per slice, same-PR deletion, deterministic
replay and sentinel gates, and never weakening a gate floor mitigate these risks.

## Open owner decisions and callouts

The owner clarifications of 2026-12-27 adopt the recommended defaults for items 1-7 and
9 of the synthesis list. Phase 0 proceeds on those defaults. The following callouts stay
open for the phase that needs them; none blocks Phase 0:

1. **Multi-client interaction routing and reconnect policy.** Owner-only approvals and
   questions, owner handoff on reconnect, steering queue semantics, panel-data locality
   (client or daemon machine) and reconnect/resync retention including `LastSequence`
   persistence need an explicit policy before Phase 3 S6 and I3.
2. **Package breaking-change version and release plan.** Confirm the version bump and
   migration note for `Harbor.Ui.Framework` and `Harbor.Ui.Framework.Rendering`, and whether
   `contrib/desktop-avalonia` is updated or explicitly left out of compatibility.
3. **Plain and AnsiPlain decision.** Keep the plain pipe adapter over the client host or
   retire it when Phase 4 unifies TUI bootstrap.
4. **CellForge widget assembly split.** Default is inside `Harbor.Tui.CellForge`; revisit a
   non-packable `Harbor.Tui.CellForge.Widgets` only if `AnsiPlain` needs the same Harbor
   widgets.
5. **UiDebug shipping policy confirmation.** Default is conditional exclusion from AOT and
   shipping publish while the normal CLI dev verb stays; confirm if any release needs the
   debug verb in the shipped binary.
6. **Settings schema versioning.** Confirm whether `UserSettings`/`UiSettings` JSON keys
   are stable across releases and whether an explicit schema version is needed before S2.
7. **Contrib scope.** Confirm `contrib/desktop-avalonia` and contrib TUI projects are
   updated on a best-effort basis or excluded from source compatibility in the package
   version plan.

## Consequences

- Phase 0 adds architecture tests, two small workflow trigger tightenings and docs, with
  no product behavior change and no new project.
- The generic library has a measurable freeze: any new Harbor-specific file, type, domain
  reference, forbidden project or package edge, or `InternalsVisibleTo` friend fails the
  architecture suite. Removing or moving debt requires deleting its ledger row in the same
  PR.
- The future `Harbor.Ui.App` and `UiDebug` projects activate their boundary rules by
  directory discovery; synthetic controls prove the rules can fail before the projects
  exist.
- Adding a new UI project without updating CI path filters, the AOT closure, the shard
  source or demo triggers fails `UiWorkflowFilterCoverageTests` in the same PR.
- The migration proceeds in the roadmap order, with Phase 1 UiDebug extraction first and
  the IPC contract track allowed to run in parallel where files are disjoint.

## References

- [ADR-014](ADR-014-sessions-stays-in-ui-framework.md): sessions stay in Presentation.
- [ADR-015](ADR-015-i18n-string-catalogue-home.md): shared string catalogue home.
- ADR-009 in [DECISIONS.md](DECISIONS.md): `ICommonConfigModelRefReader` seam.
- [ARCHITECTURE_LAYERS.md](../ARCHITECTURE_LAYERS.md), [UI_DEBUG.md](../UI_DEBUG.md),
  [UI_AND_DESIGN.md](../UI_AND_DESIGN.md), [CI_GATES.md](../CI_GATES.md),
  [DEMO_GIFS.md](../DEMO_GIFS.md).
- Guardrails in `tests/Harbor.Architecture.Tests/`:
  `UiFrameworkPollutionRules`, `UiFrameworkPollutionLedger`, `UiAppLayerBoundaryRules`,
  `StateSecretRules`, `UiRendererOwnershipRules`, `UiWorkflowFilterCoverageTests`,
  `UiArchitectureProjectFacts`.
- [DECISIONS.md](DECISIONS.md).
