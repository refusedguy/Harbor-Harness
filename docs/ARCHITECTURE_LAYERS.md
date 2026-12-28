# Architecture Layers — Canonical Reference

> **This is the canonical reference for project layering in Harbor.**
> Every `<ProjectReference>` added to a `.csproj` MUST be checked against this document.
> See [ARCHITECTURE.md](./ARCHITECTURE.md) for the high-level design and
> [Quality and guards](./QUALITY_AND_GUARDS.md) §ARCH-001+ for the audit trail.
>
> **Связанные документы:**
> - [ARCHITECTURE.md](./ARCHITECTURE.md) — high-level design + principles summary.
> - [CLAUDE.md](../CLAUDE.md) §Layering rules — short version + checklist.
> - [Quality and guards](./QUALITY_AND_GUARDS.md) §ARCH-001..NNN — violations found and fixed.

---

## 1. The layering model

Harbor follows **Clean / Hexagonal / Onion Architecture** (call it whatever you want — the
user said *"слои должны быть по чистой архитектуре, гексогональная луковая называй как хочешь
но это надо"*). The dependency direction is **inward only**: an outer layer may reference an
inner layer, never the other way around. The innermost layer (Domain/Abstractions) references
**nothing** except the BCL and a small set of framework packages.

```
┌─────────────────────────────────────────────────────────────────┐
│  PRESENTATION (UI / CLI — composition roots)                    │
│  - apps/Harbor.App.Cli                                          │
│  - contrib/desktop-avalonia (the moved desktop GUI and the      │
│    moved desktop projects; see the update note below)           │
│  - contrib/apps/: Harbor.App.Wpf / App.Maui / App.Blazor        │
│  - Harbor.Ui.App (Harbor UI application layer — ports, strings, │
│    slash commands, overlay ids, palettes, Harbor services,      │
│    session orchestration, projection, state/effects and panels;  │
│    non-packable)                                                │
│  - In-solution TUI renderers: Tui.AnsiPlain (unified ANSI +     │
│    plain) / Tui.CellForge (+ .Engine/.Syntax/.Prompts/         │
│    .Primitives) / Harbor.Tui.CellForge.Effects /                │
│    Harbor.Tui.CellForge.Raster / Harbor.Tui.CellForge.Host /    │
│    Harbor.Tui.CellForge.UiDebug                                 │
│  - Optional contrib/tui renderers: Spectre / .Fullscreen /      │
│    SpectreTui / TerminalGui / Termina / RazorConsole / Sixel /  │
│    Tui.NickConsoleEx (SharpConsoleUI — moved out of the         │
│    product, ADR-019)                                            │
│  - Harbor.Terminal.Abstractions (TUI interfaces, ITuiPlugin)    │
│  - Harbor.DesignSystem (HDS v1 token catalog — zero Harbor      │
│    references; RgbColor, the cell-style primitives and the      │
│    animation tokens/easings live here)                          │
│  Depends on: Application + Ui.Framework + Abstractions          │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ uses
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  UI FRAMEWORK (TEA + reusable VMs + components)                 │
│  - Harbor.Ui.Framework (+ split projects Abstractions/, State/, │
│    ViewModels/, Rendering/, Services/; shell csproj is a meta-  │
│    package)                                                     │
│    State/      (UiStore<TState,TMsg,TEffect>, FrameworkUiState, │
│                IStateSource<TState>, generic reducer/effect     │
│                contracts — TEA engine; TuiPanel vocabulary)     │
│    ViewModels/ (generic StoreSubscriberViewModel<TState>, diff, │
│                query history, command-palette policies)         │
│    Rendering/  (generic cell/screen/input/diff/markdown/cell   │
│                 widgets; Harbor cell widgets -> CellForge)      │
│    Services/   (generic contracts/helpers: IDispatcherAdapter,  │
│                 IThemeService, IToastService, OverlayController,│
│                 PaletteSelectController, PanelFuzzy)            │
│    Harbor product UI code (session orchestration, palettes,     │
│    file-tree/git/status services, strings, commands, the        │
│    projection layer, Harbor view-models, state/reducers/effects │
│    and panel provider/plugin/context contracts) lives in        │
│    Harbor.Ui.App after ADR-088 F1-F5c.                          │
│  Depends on: Abstractions + Ui.Framework siblings               │
│              (circular-dep workaround: #453, ADR-009)           │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ uses
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  APPLICATION (use cases, orchestration)                         │
│  APPLICATION (use cases, orchestration)                         │
│  - Harbor.Application (permissions, resources, skills,          │
│                       filesystem probes)                        │
│  - Harbor.Intelligence (git probes, ProviderHealthCheck,        │
│    DefaultFileTreePolicy, SkillFreshnessSeeder, image           │
│    attachments; #1626)                                          │
│  - Harbor.AgentRuntime (agent loop: AgentLoop, TurnRunner,      │
│    ToolDispatcher, pipeline behaviors; #1623 extraction)        │
│  - Harbor.SessionContext (compaction, prompt assembly, token    │
│    tracker, workspace probes, session fork; #1624 extraction)   │
│  - Harbor.ChangeTracking (verified-change pipeline, #1616)      │
│  - Harbor.Hooks (user-hook runner, #1613 extraction)            │
│  - Harbor.Permissions (PermissionService, ApprovalCoordinator,  │
│    path policies; seam IPermissionConfigStore over config.json) │
│  - Harbor.Onboarding (first-run wizard + setup-checklist        │
│    detection, #1614 one-way leaf → rides PolicyConfig)          │
│  - Harbor.PolicyConfig (configuration family: HarborConfig,     │
│    config store, auth store, provider presets; #1625)           │
│  - Harbor.Registries                                            │
│  - Harbor.Plugins.Abstractions (the plugin contract surface)    │
│  - contrib/scripting: Harbor.Scripting.* (ScriptHost, Bridge)   │
│  Depends on: Domain ONLY (Harbor.Abstractions +                 │
│              Harbor.Abstractions.Contracts); Harbor.            │
│              Onboarding rides PolicyConfig too (#1614 + #1625,  │
│              1-way); AgentRuntime + SessionContext +            │
│              ChangeTracking ride Application (#1623, #1624,     │
│              #1616: the split, ADR-018).                        │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ implements
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  INFRASTRUCTURE (adapters, I/O, external services)              │
│  - Harbor.Storage.Jsonl / Memory / Sqlite                       │
│  - Harbor.Providers.OpenAiCompatible / Anthropic / OpenAI /     │
│    Ollama (+ Shared — linked-source, без .csproj)               │
│  - Harbor.Tools.Builtin — все builtin tools в одном проекте,    │
│    каталог Tools/ (25 tools — см. docs/TOOLS_CATALOG.md;        │
│    MCP-клиент в подкаталоге Mcp/)                               │
│  - Harbor.Ipc.{Client, InProcess, Operations, Server} — RPC     │
│    (MessagePack over named pipes / in-process)                  │
│  - Harbor.Logging (Serilog per-run timestamped files; kept as    │
│    the observability/tracing seed — no main-solution app         │
│    references it after the Avalonia move, only the architecture  │
│    suite loads it to keep it in the solution closure)            │
│  - Harbor.Plugins.{Runtime, Hosting, Registration,              │
│    Instantiation, Compilation, Storage} — plugin machinery      │
│  Depends on: Domain ONLY                                        │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ declares
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  DOMAIN / ABSTRACTIONS (the hexagon core)                       │
│  - Harbor.Abstractions (interfaces, events, value objs,         │
│    Plugins/IPlugin, PermissionRuleset, Identifiers, …)          │
│  - Harbor.Abstractions.Contracts (Models: Session, ContentPart, │
│    ToolResult, Usage, Pricing etc.; namespace                   │
│    `Harbor.Abstractions.Models`. Бывший `Harbor.Domain.dll` —   │
│    переименован в F1 decoupling (ADR-007, commit fa8d3ae).      │
│  - Harbor.Ipc.Abstractions (IPC contracts)                      │
│  - Harbor.Ui.Framework.Abstractions (generic diagnostics,      │
│    shell navigation, locale and tool-call contracts)            │
│  - Harbor.Diagnostics.Abstractions, Harbor.Extensions (leaves)  │
│  Depends on: Harbor.Abstractions.Contracts ONLY, plus BCL +     │
│              CSharpFunctionalExtensions +                       │
│              Microsoft.Extensions.Logging.Abstractions — no     │
│              Application / Infrastructure / Presentation.       │
└─────────────────────────────────────────────────────────────────┘
```

> **Update 2026-10-21: the Application box now shows the split.** `Harbor.Application`
> was a 14-area, 19.5k-line project (Sessions 44%, Agents 27%), and the owner decided
> on 2026-10-16 to decompose it into **five assemblies (variant A)**. The decision and
> the slice issues are recorded in
> [ADR-018](adr/ADR-018-harbor-application-split-variant-a.md). Four of them have
> landed and are now rows of this box: `Harbor.AgentRuntime` (#1623, PR #1666),
> `Harbor.SessionContext` (#1624, PR #1714), `Harbor.ChangeTracking` (#1616,
> PR #1660) and `Harbor.PolicyConfig` (#1625 — the configuration family, whose
> remaining cohort was `Configuration/*` alone, because Permissions and Onboarding
> already left under #1658 and #1701). The last slice is open: #1626
> (`Intelligence`). This box lists
> what exists today; it does not pre-announce the slices.
>
> Each new assembly in this plan costs one row in the matrix below (§5.4), the cost
> variant A's own minus-column names. The plan runs under #555's standing rule
> that the guard lands before the rewrite. A split is not a new extension axis: it
> adds no marker interface and no `Register*` door.

> **Update 2026-10-20 (#1899): the PRESENTATION box gained the desktop
> view-model layer.** `Harbor.Desktop.Abstractions` used to be one entry that
> held BOTH the config schema and the concrete desktop view-models — 46 public
> types, 9 project references, an 18-assembly dependency closure, under a name
> that promised a contract layer. #1899 split it at the measured dependency
> seam: `Harbor.Desktop.Abstractions` keeps the config schema, the config-store
> ports, the cross-view-model messages and the shared models/enums, and the
> concrete view-models moved to `Harbor.Desktop.ViewModels`. The leaf's closure
> is now two assemblies (itself + `Harbor.Abstractions.Contracts`) instead of
> eighteen, and the `#188` Presentation → Application edge moved with the
> view-models that read the preset catalogue (the edge points at
> `Harbor.PolicyConfig` since #1625 moved the catalogue out of
> `Harbor.Application`). The decision and the per-option
> costs are in
> [ADR-021](adr/ADR-021-desktop-abstractions-split.md).
>
> **Update 2026-12-19: the desktop GUI and Harbor.Desktop.* left the product.**
> `apps/Harbor.App.Avalonia`, `Harbor.Desktop.Abstractions`,
> `Harbor.Desktop.ViewModels`, `Harbor.Desktop.Shared` and
> `Harbor.Desktop.Animations` moved to `contrib/desktop-avalonia/`. The shared
> config contracts (`CommonConfig`, `AppConfigBase`, `CompositeConfig<T>`,
> `IAppConfigStore<T>`, `ICommonConfigStore`) moved into `Harbor.PolicyConfig`
> (namespace `Harbor.Application.Configuration`); `CommandNameHumanizer` moved to
> `Harbor.Ui.Framework.Abstractions`; the shared VM bases (`ChatViewModelBase`,
> `DiffViewModelBase`, `DiffViewModel`) moved into `Harbor.Ui.Framework.ViewModels`;
> and the animation types moved into `Harbor.DesignSystem`. Their matrix rows
> are gone with the projects. `Harbor.Logging` stays in the solution closure as
> the observability seed with no compiled consumer in the main apps.

> **Update 2026-10-20: the PRESENTATION box lost a renderer.**
> `Harbor.Tui.NickConsoleEx` (the SharpConsoleUI wrapper) and the vendored
> `nickprotop/ConsoleEx` submodule moved to `contrib/`: unmaintained, not built
> by CI, not published, and no `ProjectReference` from `src/` or `apps/` points
> at them any more. The wrapper had a matrix row here
> (`["Harbor.Tui.NickConsoleEx"] = new(Layer.Presentation, …)`), and that row is
> gone with the project: the matrix classifies src assemblies, and this is no
> longer one. The product ships two renderers, CellForge and AnsiPlain, and
> `HARBOR_TUI=nickconsoleex` selects nothing. The decision and the measured cost
> are recorded in
> [ADR-019](adr/ADR-019-vendored-sharpconsoleui-renderer-leaves-the-product.md).

> **Two of this box's entries were wrong until #751, and they were wrong from the
> start, not out of date.** `Harbor.Desktop.Abstractions` and
> `Harbor.Terminal.Abstractions` were both listed here as Domain.
> `FullLayerMatrixTests` has carried `new(Layer.Presentation, …)` for both **since the
> matrix row was created** (2026-08-25, `5d2df19f`) — nothing was renamed and nothing
> moved, so this was a description disagreeing with the thing it describes rather than
> text left behind by a change. For `Desktop.Abstractions` the correction is mechanical,
> not editorial: `MatrixTable_RespectsLayerRules` lets a `Domain` row reference Domain
> only, and the project has five live edges into
> `Harbor.Ui.Framework.{ViewModels,State,Services,Sessions,Rendering}` — all
> Presentation — so marking it Domain would fail the architecture tests. §2 and the tests
> were always the truth; this box is only a summary of them.
>
> The `-Abstractions` suffix carries no layer meaning, which is why the name could not
> settle it: Domain holds `Harbor.Abstractions.Contracts`,
> `Harbor.Diagnostics.Abstractions`, `Harbor.Extensions` and
> `Harbor.Ui.Framework.Abstractions`; Presentation holds
> `Harbor.Terminal.Abstractions` and `Harbor.Desktop.Abstractions`. Which name a project
> *should* have is a layering decision, not a docs one. (The #555 freeze that
> used to hold that decision was lifted on 2026-10-20; the matrix in §2 is what
> decides it now.)
>
> The `Harbor.Desktop.Abstractions → Harbor.Ui.Framework.*` edges this box used to carry
> as an EXCEPTION are ordinary Presentation-to-Presentation edges the matrix permits; the
> circular-dependency workaround they caused is unchanged and is described in the next
> subsection. The `Harbor.Ui.Framework` *shell* edge that old EXCEPTION named is dead —
> that project has no `.cs` files at all and an empty allowed set (#450).

> **Fourteen more entries in this diagram were wrong until #888, in three boxes, and the
> same way: never right.** `FullLayerMatrixTests.Matrix` is measured from
> `Assembly.GetReferencedAssemblies()`; every list above is hand-typed, and until #888
> nothing compared the two. Measured against the matrix, the APPLICATION box named 16
> assemblies and agreed on 3:
>
> | §1 said | §1 placed | matrix says |
> |---|---|---|
> | `Harbor.Plugins.{Runtime, Hosting, Registration, Instantiation, Compilation, Storage}` | Application | Infrastructure (6 projects) |
> | `Harbor.Ipc.{Client, InProcess, Server}` | Application | Infrastructure |
> | `Harbor.Ipc.Abstractions` | Application | **Domain** — it is in this box's DOMAIN list too, one screen up |
> | `Harbor.Logging` | Application | Infrastructure |
> | `Harbor.Plugins.Host` | Application | **not a layer at all** — `OutOfScopeAssemblies`: "a composition root" |
> | `Harbor.DesignSystem` | Infrastructure | Presentation |
>
> `Harbor.Plugins.Host` is why it is no longer in any layer box. The matrix declines to
> classify it, so a diagram that puts it in a layer is asserting a third answer to a
> question the gate answers with "neither" — it is an `OutputType=Exe` out-of-process MCP
> stdio server, the same kind of thing as `apps/*`.
>
> **Why the diagram was wrong and the gate was not.** The Allowed sets are measurements.
> The plugin classification is then *forced* rather than chosen: the matrix permits
> Infrastructure→Infrastructure only through its `Family()` carve-out, and two
> `SharedSourceFolders` reasons exist precisely because the matrix "forbids
> Infrastructure→Infrastructure project references" — so reading those six rows as
> Application contradicts the same file four times over. The `Layer` enum's own doc comment
> already said it: Infrastructure is "providers, storage, tools, **IPC endpoints**,
> telemetry, plugin machinery" (`FullLayerMatrixTests.cs:37`).
>
> The honest limit, because it decides what may be claimed: for the IPC rows the *edges*
> do not force the class. `Harbor.Ipc.Server`'s Allowed set is two Domain targets and
> `MatrixTable_RespectsLayerRules` would accept that row as Domain, Application or
> Infrastructure alike. The layer there is a judgement, corroborated by what the projects
> contain — MessagePack framing in `Harbor.Ipc.Client`, named pipes and broadcast fanout
> in `Harbor.Ipc.Server`, pure `[UnionTag]` request/response records and no I/O in
> `Harbor.Ipc.Abstractions`. What is measured is the Allowed set, and it is not in dispute.
> No edge is wrong; the prose was.
>
> **Fourteen, not the thirteen the guard's first red run reported — the difference was a
> bug in the guard that found the other thirteen.** `Harbor.Plugins.Instantiation`
> produced no finding, and not because this box was right about it. The extractor read
> each row as `line[1..].Trim()`, which leaves the row's closing `│` in place: it is not
> whitespace, so trimming keeps it. On a brace form wrapped across two lines that bar
> lands *inside* the braces, so the item became `│Instantiation`, the extracted name was
> `Harbor.Plugins.│Instantiation`, and that key is not in the matrix — so the assembly
> was counted as unjudged and produced nothing. Only a name beginning a *wrapped* line is
> affected, which is why five siblings in the same brace list were flagged and the sixth
> was not. `InnerText` strips the trailing bar, and
> `The_Extractor_Reads_Wrapped_And_Repeated_Brace_Forms` plants this exact shape.
>
> Recorded in the document as well as in the guard's history, because the failure mode is
> the dangerous kind: a silently *unchecked* assembly, in a guard whose whole subject is
> unchecked claims. A rule that under-reports is harder to catch than one that
> over-reports, and `13` was wrong for a reason no reader of that run could have derived.
>
> **This is the third time, which is why #888 also added the check.** #879 found three
> false rows in §5.6's capability table; #896 found nine here, two of them false since the
> matrix row was created; #888 found fourteen, one of which (`Harbor.Ipc.Abstractions`
> appearing in two layer boxes at once) is #896's own residue. Three doc edits and the file
> still lied, because `ci.yml` ignores `**.md` and `docs/**` by design (#509) and
> `check-doc-cites.py` proves a cited `file:line` still *exists* — it says itself that this
> is "necessary but NOT sufficient". Layer assignment is prose, so no existing gate saw it
> at all. `LayerDocAgreementRule.cs` in `tests/Harbor.Architecture.Tests/` now compares
> these boxes to the matrix rows, and **§1 is the only section it covers** — the
> abbreviations this diagram still uses (`Harbor.Storage.Jsonl / Memory / Sqlite`) and the
> `UI FRAMEWORK` box, which has no counterpart in the gate's five layers, are declared
> holes in that file's header rather than things it pretends to check.

> **ADR-088 planned UI split (2026-12-27).**
> [ADR-088](adr/ADR-088-generic-ui-library-harbor-ui-app-and-cellforge-primitives.md)
> records the planned split of `Harbor.Ui.Framework` into a generic library and the new
> `Harbor.Ui.App`, plus the CellForge widget, host and UiDebug boundaries. Phase 1 has
> extracted `Harbor.Tui.CellForge.UiDebug` into its own non-packable Presentation row;
> F1 creates the non-packable `Harbor.Ui.App` row and moves Harbor ports, strings,
> slash commands and overlay ids into it; F2 moves Harbor palettes, file-tree/git/status
> services and the rest of session orchestration into `Harbor.Ui.App` and deletes the
> `Harbor.Ui.Framework.Sessions` project; F3 moves the projection layer into `Harbor.Ui.App`
> and deletes the `Harbor.Ui.Framework.Projection` project; F4 genericizes
> `StoreSubscriberViewModel<TState>` and moves the Harbor view-models (`ChatLineViewModel`,
> `ChatViewModelBase`, `DiffViewModelBase`, `SessionItemViewModel`, `TokenUsageViewModel`,
> `ToolCallViewModel`, `ToolCallProjection`, `StatusMappers`, `CostAnimator`) into
> `Harbor.Ui.App`; F5a installs the generic TEA engine in `Harbor.Ui.Framework.State`
> and F5b moves Harbor state, reducers, effects, question-form models and panel
> contracts into `Harbor.Ui.App.State` and `Harbor.Ui.App.Panels` (`HarborUiState`,
> `HarborAppMsg`, `HarborEffect`, `HarborUiStore`, `HarborEffectHost`); F5c keeps the
> generic `TuiPanel`/`TuiPanelPlacement`/`TuiPanelState` layout vocabulary in
> `Harbor.Ui.Framework.State/Panels`, removes the `Harbor.Terminal.Abstractions`
> `Harbor.Ui.App` carrier edge (the plugin assemblies reference `Harbor.Ui.App`
> directly), and retargets the plugin layer exceptions; F5d wires the generic
> `FrameworkUiState` into `HarborUiState.Ui` and splits Harbor workspace/panel
> data into `HarborWorkspaceState`; F6 moves the
> Harbor cell widgets (`StatusViewModel`, `MascotPhases`, `ApprovalGateView`,
> `QuestionFormView`) out of generic `Harbor.Ui.Framework.Rendering` into the CellForge
> widget layer (`Harbor.Tui.CellForge/Widgets`) and moves `UnicodeDisplayWidth` to
> `Harbor.Extensions`, dropping `Harbor.Abstractions.Contracts` from
> `Harbor.Ui.Framework.Rendering` (the CellForge host stays a future row); F7 moves the
> tool-call lifecycle vocabulary to `Harbor.Ui.App.State`, trims stale package/IVT
> metadata and splits renderer-free `Harbor.Ui.Framework.Tests` from `Harbor.Ui.App.Tests`.
> The Phase 0 guardrails
> (`UiFrameworkPollutionRules`, `UiAppLayerBoundaryRules`, `StateSecretRules`,
> `UiRendererOwnershipRules`, `UiWorkflowFilterCoverageTests`) keep those boundaries
> enforced. S6 adds `Harbor.Ui.App/Client/`: `HarborClientHost` and its connection,
> run, session/paging/hydration, interaction, queue, turn-change, cost-alert and event
> projection controllers are wired through the `IHarborClient` roles in
> `Harbor.Ipc.Abstractions`, so `Harbor.Ui.App` now takes that Domain contract edge
> while still forbidding the concrete `Ipc.Client`/`Ipc.InProcess` implementations.
> The old attach `RemoteAgent`, `RemoteSessionStore`, `ThinAttachAgent`,
> `AttachSessionStore`, `IpcEventBus` and `DeferredEventBus` shims are deleted;
> the TUI host extraction (H1-H2) and Phase 4 B1-B2 moved the CellForge host to
> explicit ports and deleted the remaining temporary adapters.

> **ADR-088 F7 packaging note (2026-12-27).** `Harbor.Ui.Framework` is the generic
> meta-package over `Abstractions`, `State`, `ViewModels` and `Services`;
> `Harbor.Ui.Framework.Rendering` is the separate packable renderer-primitives leaf.
> Removing Harbor product types and the tool-call lifecycle vocabulary from the two
> packages is a breaking package change, so the release plan records the major or
> minor version bump and migration note. `Harbor.Ui.App`, `Harbor.Tui.CellForge.*`
> (including `UiDebug`) stay non-packable, and `contrib/desktop-avalonia` is
> explicitly outside package source compatibility (it stays in `contrib/` and is not
> revived or built by CI). The generic modules declare no `InternalsVisibleTo`
> friends; `Rendering` keeps only the documented CellForge and CellForge.Tests
> fast-path friends. Generic framework tests live in the renderer-free
> `Harbor.Ui.Framework.Tests`; Harbor product UI tests live in `Harbor.Ui.App.Tests`.

> **ADR-088 IStateSource dependency flip (2026-12-28).** `IStateSource<TState>`
> moved from `Harbor.Ui.Framework.ViewModels` to `Harbor.Ui.Framework.State`.
> The generic store now depends only on the `Rendering` damage primitive;
> `ViewModels` depends on `State` for the stream contract, `Services` reaches
> `State` alone for `IDispatcherAdapter<TState>`, and `Harbor.Tui.CellForge`
> dropped its declared-but-unbound `ViewModels` reference. No friend seam or
> Harbor type was added; the framework pollution ledger stays empty.
>
> **ADR-088 Phase 5 headless replacement proof (2026-12-28).**
> `tests/Harbor.Ui.App.Headless.Tests` drives the renderer-neutral
> `HarborClientHost`/`HarborUiStore`/`DefaultUiProjector` over a fake
> `IHarborClient` role client (bind, prompt, stream, steer, abort, approvals,
> questions, paging, reconnect, masked auth/settings and panel data) and renders
> plain text without any CellForge, TUI or GUI assembly. `UiAppLayerBoundaryRules`
> pins that project's csproj closure to `Harbor.Ui.App`, Domain contracts, generic
> `Ui.Framework` modules and `Harbor.Ipc.Abstractions`.
>
> **ADR-088 Phase 4 B1-B2 shared client bootstrap (2026-12-28).**
> `Registration.AddHarborClient` in `Harbor.Hosting/Registration.Client.cs` is the
> one client composition used by the full local host and the thin attach host:
> it registers `HarborClientHost`, the shared `HarborUiStore`, the event bridge,
> approval coordinator and `ConfigSettingsStore` over the active `IHarborClient`.
> Local mode keeps `InProcessHarborClient` (or `IpcHarborClient` wrapped in
> `ReconnectingHarborClient` for `ipc-client`); the thin host registers the same
> remote pair. `Harbor.Tui.CellForge.Host` dispatches the complete slash catalog
> through explicit ports (`IReplSkillsPort`, `IReplPermissionsPort`, the
> `IHarborSessionClient` fork role), and the temporary
> `HarborClientHostAgent`/`HarborClientHostSessionStore` adapters and
> `ProviderRegistryCatalogClient` are deleted.

> **ADR-088 S1 command registry (2026-12-27).** `Harbor.Ui.App.Commands` owns the
> single command metadata catalog (`SlashCommandCatalog` with title, scope, surface,
> group, shortcut, arguments and provenance), the renderer-neutral
> `CommandContext`/`ICommandPorts`/`IHarborCommand` seam and `SlashCommandOutcome`.
> Renderer-neutral handlers (`Help`, `Exit`, `Vim`, `Theme`, `ToggleSidebar`,
> `Boop`, `Queue`, `Context`, `Editor`, `CloseOtherTabs`, `Diagnostics`) moved from
> `Harbor.App.Cli/Repl/Commands`; TUI-only commands moved to the non-packable
> `Harbor.Tui.CellForge.Host` adapter host (ADR-088 H1-H2) behind the
> `ITuiCommandSurface` seam. The legacy `IReplHost`/sub-host interfaces,
> `LegacySlashRunner`, `ReplCommandRegistry` and `InfoCommand` are deleted;
> `SlashCommandDispatcher` keeps one renderer-free `DispatchAsync` entry point.

> **ADR-088 S2 settings slice (2026-12-27).** `Harbor.Ui.App/Settings/` owns
> `UiSettings`, `SettingsCatalog`, `SettingsController`, `SettingsUiState` and the
> `IClientPreferencesStore` port, together with `ShellChromeConfig`,
> `ShellChromeLayout`, `PanelShortcuts` and the `MascotMode`/`MascotQuipMode`
> preference enums. The CellForge `SettingsWindow` keeps paint, hit boxes and key
> forwarding only; `SettingsEditorState` is deleted, and the renderer-neutral
> `SettingsCommand` moved to `Harbor.Ui.App.Commands.Handlers`. The composition
> root keeps the `ConfigSettingsStore` adapter over `IConfigStore`
> (`src/Harbor.Hosting/Configuration/`, registered by `Registration.AddHarborClient`)
> because `IConfigStore` and `UserSettings` live in PolicyConfig/Application,
> outside `Harbor.Ui.App`.

> **ADR-088 S4 session picker slice (2026-12-27).** `Harbor.Ui.App/SessionPicker/`
> owns `SessionPickerUiState`, `SessionPickerController`, `ISessionPickerActions`,
> the picker entry/status models and `SessionRowProjection`. The controller lists,
> loads, renames and deletes sessions through `IHarborSessionClient` and publishes
> session sync and tab close into the shared `HarborUiStore`. The CellForge
> `SessionPickerOverlay` keeps paint, hit-testing and key forwarding only;
> `SessionPickerListState` and its renderer callbacks are deleted, and the
> renderer-neutral `SessionsCommand` moved to `Harbor.Ui.App.Commands.Handlers`.
> The CLI adapts local `ISessionStore` through `SessionStoreHarborSessionClient`
> and keeps the palette fallback in `ReplSessionSwitch`.
> **ADR-088 S11 command-palette slice (2026-12-27).** `Harbor.Ui.App/Palette/`
> owns `CommandPaletteUiState`, `CommandPaletteMsg`, `CommandPaletteReducer`,
> `CommandPaletteKeyRouter`, `CommandPaletteController`, the palette action port,
> models, fuzzy scorer, `CommandPaletteCatalog`/`PaletteIconMap` and
> `KeybindingsCatalog`, stored as `HarborUiState.CommandPalette` and folded through
> `HarborAppMsg.CommandPalette` in the shared `HarborUiStore`. Palette surface
> metadata projects from the single `SlashCommandCatalog`; the CLI adapter supplies
> panel-row items from `Harbor.Ui.App.Panels.PanelRowCatalog` through `ShowSurface`, and
> commit/input effects route through the controller action port or frame-local
> handlers. The CellForge `CommandPaletteView` keeps paint, measurement, viewport
> sync and key forwarding only; `CommandPaletteModel`, `CommandPaletteModels`,
> `PaletteCatalogs` and the CellForge `KeybindingsCatalog` are deleted, and the
> CLI wires `TuiPaletteActionPort` through `ITuiCommandSurface`. Because
> `CommandPalettePolicies` (the last IL use of
> `Harbor.Ui.Framework.ViewModels` in CellForge) moved with the palette to
> `Harbor.Ui.App`, the CellForge matrix allowed-set entry for ViewModels was
> removed and the still-compile-required declared reference is tracked as
> declared-but-unbound in `EnforcerIntegrityTests`.
> **ADR-088 S13 panels and panel data slice (2026-12-27).** `Harbor.Ui.App/Panels/`
> owns the builtin panel providers (`HarborHelpPanel`, `HarborTodoListPanel`,
> `HarborDiffPreviewPanel`, `HarborFileTreePanel`, `HarborTokenBreakdownPanel`,
> `HarborDiagnosticsPanel`, `HarborLogsPanel`, `HarborSubagentsPanel`,
> `HarborPrCommentCardsPanel`, `HarborToolsPanel`, `HarborTerminalPanel`,
> `HarborSkillFreshnessPanel`), `HarborPanelCatalog`/`PanelArbiter`, metadata and
> row catalogs (`PanelMetadata`, `PanelRowCatalog`), widget decoders and the
> styled row vocabulary (`PanelView`, `PanelLine`), plus the
> `HarborUiState.Panels` view-state slice (`PanelsUiState`/`PanelsMsg`/
> `PanelsReducer`). `HunkVirtualizer` moved to `Harbor.Ui.App/State`. CellForge
> keeps only `CellForgePanelAdapter`, the dock paint/hit surface and
> `FloatingTerminalSession` (implementing `ITerminalPanelSession`); the terminal
> pane launcher stays in `Harbor.Terminal.Pty`.
> `HarborClientHost.PanelData` (`PanelDataController` implementing
> `IPanelDataGateway` over `IHarborPanelDataClient`) serves typed panel documents
> and demand-driven file-tree loads for local in-process and remote IPC clients;
> `/jump` worktrees and subagent reads cross the panel-data/session roles. The
> workspace-local `FileTreeLoader` remains only as a fallback when the
> panel-data role returns `UNSUPPORTED`; `GitService`'s session branch badge
> stays the one non-panel direct `IGitQuery` consumer.
> **ADR-088 S3 model-picker slice (2026-12-27).** `Harbor.Ui.App/ModelPicker/`
> owns `ModelPickerUiState`, `ModelPickerMsg`, `ModelPickerReducer`,
> `ModelPickerKeyRouter`, `ModelPickerController`, `IModelPickerHostPort` and
> `IModelPickerCatalogProjector`, stored as `HarborUiState.ModelPicker` and folded
> through `HarborAppMsg.ModelPicker` in the shared `HarborUiStore`. The controller
> loads models/providers through `IHarborCatalogClient` and applies selections
> through the host port; `ModelPickerCatalogState` and the CellForge model-picker
> models are deleted. The CellForge `ModelPickerOverlay` keeps paint, hit-testing
> and key forwarding only. `ModelCommand` moved to
> `Harbor.Ui.App.Commands.Handlers`; the CLI keeps the `ReplModelPickerController`
> host adapter and a fallback palette adapter. No project references changed.

> **ADR-088 S7 composer slice (2026-12-27).** `Harbor.Ui.App/Composer/` owns
> `ComposerUiState`/`ComposerMsg`/`ComposerReducer`, `ComposerStateController`,
> `PromptBuffer`/`PromptHistoryState`/`DictationUiState`/`MarkdownEditOps`,
> `OfflineSpeechToText`, `PromptSubmitPolicy` and
> `SessionPromptHistoryController` over the shared `HarborUiStore`
> (`HarborUiState.Composer`, `HarborAppMsg.Composer`, effects
> `HarborEffect.StartDictation`/`StopDictation`). The CellForge
> `ComposerController` keeps only TUI key translation and forwarding over the
> app controller; `PromptRenderer`/`PromptViewport`/`VimComposerMode` stay
> renderer paint/key-routing adapters. The CLI keeps its infrastructure
> `SessionPromptHistory` adapter and `PromptPipeline` host wiring.

> **ADR-088 S9 shell chrome/sidebar slice (2026-12-27).** `Harbor.Ui.App/Shell/`
> owns `ShellUiState`/`ShellMsg`/`ShellReducer` (sidebar mode/collapse/config,
> resize previews, focus/search/query/selection, rename/delete arming, hint and
> rail icon, viewport and clock-bucket geometry), `ShellRowProjection`/
> `ShellProjectionCache` (cached sidebar/header rows keyed by revision, cols,
> rows, settings and clock bucket) and the moved sidebar/shell snapshot models,
> `SideBarState`, `SideBarProjection` and `SideBarProjectionCache`. Stored in
> `HarborUiState.Shell` and folded through `HarborAppMsg.Shell`. The CLI
> `ReplShellCoordinator` is a thin adapter that dispatches messages, applies
> resolved geometry and performs host I/O; the CellForge `ShellSidebarLayout`
> memoizes the paint/hit plan so steady sidebar frames allocate nothing. No
> project references changed.

> **ADR-088 S10 overlays/toasts slice (2026-12-27).** `Harbor.Ui.App/Overlays/`
> owns `OverlayRegistry`/`OverlayDescriptor`/`OverlayUiState`/`OverlayReducer`
> (single seat registry, deterministic order, modality, hit transparency,
> focus and close-on-Escape stack semantics), `ToastUiState`/`ToastReducer`
> (queue, pending backlog, kind/id, TTL tick and dismiss), `ContextBreakdownUiState`,
> `ImageViewerUiState`, `FilePickerItem`/`FilePickerCatalog`/`FilePickerUiState`/
> `FilePickerReducer`/`FilePickerController` (catalog parse, filter, selection,
> scroll, preview clip and commit), `SetupChecklistUiState`/
> `SetupChecklistController`, `WhichKeyUiState`/`WhichKeyReducer` and
> `LeaderKeyUiState`/`LeaderKeyReducer`. The slices fold through
> `HarborAppMsg.Overlay`/`Toast`/`ContextBreakdown`/`ImageViewer`/`FilePicker`/
> `SetupChecklist`/`WhichKey`; `MarkupOverlayState` already lived in
> `HarborUiState.Chat.Markup`. CellForge overlays keep paint, geometry, hit
> caches and key decoding only; `OverlaySeatCoordinator` orders seats from
> `OverlayRegistry`; CLI `ReplFilePickerController`, `ReplContextBreakdownController`
> (store-backed context slice) and `SetupChecklistController` are thin adapters.
> No project references or IVT seams changed; generic `Harbor.Ui.Framework*`
> pollution ledger and `StateSecretRules` raw-key ledger remain empty.

> **ADR-088 S12 welcome/projections slice (2026-12-27).** `Harbor.Ui.App/Welcome/`
> owns `WelcomeUiState`/`WelcomeMsg`/`WelcomeReducer` (`HarborUiState.Welcome`),
> the six-scene `WelcomeSceneCatalog` and `WelcomeScenePicker`, `WelcomeController`
> (settings apply, scene resolution, `lastWelcomeScene` persistence signal),
> `WelcomeProjection`/`WelcomeProjectionCache` (stage/input/Kitty/transition
> projection cached by state, revision, geometry, composer, clock bucket and
> renderer flags) and `WelcomeTransitionTiming`/`WelcomeTransitionPlan`. The
> CellForge `WelcomeSplashPanel`, `WelcomeStagePanel` and
> `WelcomeTransitionController` are thin paint/effect adapters; the scene DSL,
> parser, painters, Raster/Kitty tiles, animation clocks and crossfade effect
> stay in CellForge. S9's `SideBarProjection`/cache stay the single sidebar
> projection; no project references or `InternalsVisibleTo` changed.

> **ADR-088 S14 streaming tracker slice (2026-12-27).** `Harbor.Ui.App/Streaming/`
> owns the renderer-neutral streaming state and transitions: `ToolCardStream`
> (tool-card lifecycle, task-card child-run tallies/transcript, read-group
> coalescing and expansion), `ToolCallCardState`/`ToolCallInfo`/`ToolResultBody`,
> `TaskCardState`, `ReadGroupState`, `ToolArgsShaper`, `ToolDiffExtractor`,
> `SubAgentCardTracker`/`SubAgentEventFeed`/`SubAgentCardViewState` (child
> entries, activity, transcript, child-traffic maps and card collapse/selection
> state) and `AgentEventAdaptationState` (parent session id, error card sequence,
> child/foreign gates). `StreamingController` publishes the
> immutable `HarborUiState.Streaming` slice through `HarborAppMsg.Streaming` and
> `StreamingReducer`, store-backed or standalone. The CellForge bridge, tracker,
> dispatcher and blocks keep event subscription, timeline blocks, clocks, dirty
> marking, paint/hit geometry, key/click routing and image/kitty hand-off; the
> CLI REPL wires the shared store into the bridge's streaming slice. No project
> references changed and `Harbor.Ui.Framework*` stays Harbor-free.

### Why so many projects in the Domain layer?

| Project | Why it's separate | Why it's in Domain (not Application) |
|---|---|---|
| `Harbor.Abstractions` | Pure contract surface for the agent harness (LLM, tools, sessions, events, permissions, plugins). A headless consumer (CLI script, MCP bridge, test harness) can reference just this. | Contracts only — `Harbor.Abstractions.Contracts` and the BCL, no I/O. |
| `Harbor.Abstractions.Contracts` | Holds the concrete model types (`Session`, `ContentPart`, `ToolResult`, `Usage`, etc.). They declare `namespace Harbor.Abstractions.Models` so consumers don't need a second `using`. Бывший `Harbor.Domain.dll` — переименован в F1 decoupling (ADR-007, commit fa8d3ae, 2026-08-24). | Pure data + formatters — no I/O. |
| `Harbor.Ipc.Abstractions` | IPC contracts for the daemon/remote transport, so a client can be referenced without `Harbor.Ipc.Server` / `Harbor.Ipc.Client`. | Contracts only — `Harbor.Abstractions`, no I/O. |
| `Harbor.Ui.Framework.Abstractions` | Generic UI contracts: diagnostics, shell chrome, navigation hosts and locale/string interfaces. ADR-088 F1 moved the Harbor-specific ports, strings, slash commands and overlay ids to `Harbor.Ui.App`; F7 moved the tool-call lifecycle vocabulary to `Harbor.Ui.App.State` and removed the last Domain helper edge. | Contracts only, no I/O. |
| `Harbor.Diagnostics.Abstractions`, `Harbor.Extensions` | Telemetry contracts (`ITracer`, `IMetrics`, `CorrelationContext`) and small cross-cutting helpers. | Zero Harbor references — leaves over BCL. |

Projects named `-Abstractions` that are **not** in this layer: `Harbor.Terminal.Abstractions`
(TUI contracts — Presentation) and `Harbor.Desktop.Abstractions` (config schema + shared
models/enums — Presentation). Both were rows in this table's Domain column until #751; see the
note above the diagram. Since #1899 `Harbor.Desktop.Abstractions` is what its name says it
is: a leaf holding contracts and models, with `Harbor.Desktop.ViewModels` carrying the
concrete view-models.

### Circular-dependency workaround: `ICommonConfigModelRefReader`

```
Harbor.Ui.Framework
  ↓ (needs to read config for SessionFactory)
Harbor.Desktop.Abstractions (has ICommonConfigStore + CommonConfig)
  ↓ (direct ProjectReference, plus one to each of
  ↓  Ui.Framework.{ViewModels,State,Services,Sessions,Rendering})
Harbor.Ui.Framework  ← CYCLE!
```

**#1899 closed the lower half of that diagram.** The leaf's six
`Ui.Framework.*` edges moved to `Harbor.Desktop.ViewModels` with the
view-models that needed them, so `Harbor.Desktop.Abstractions` no longer
references `Harbor.Ui.Framework` at all — it references
`Harbor.Abstractions.Contracts` and nothing else. The workaround below is
still the reason the narrow port exists; what changed is that the leaf no
longer carries the edge the cycle was about.

**Fix**: `ICommonConfigModelRefReader` lives in
`Harbor.Ui.App/Configuration/` with a narrow contract (just
`ReadModelRefAsync`). Each platform app implements it as an adapter over its own
`ICommonConfigStore` (e.g. `CommonConfigReaderAdapter` in Avalonia).

Earlier revisions of this section named `Terminal.Abstractions` as the edge that
closes the cycle. It is one more edge in the same direction, not the cause: the
`Ui.Framework` edge is a direct `ProjectReference` (#453). The cycle is real
either way, which is why the workaround stands.

**These two contracts are a split of capability, not a duplicate** (#453). The
store is read/write over the whole `CommonConfig` and reports failures as
`Result`; the reader is read-only, hands out the single `ModelRef` session
bootstrap needs, and has no failure channel because "not configured yet" is the
normal pre-onboarding state. They cannot be merged — the cycle above — and
`CommonConfigContractRules` in `tests/Harbor.Architecture.Tests/` fails if the
narrow one grows a write member, a second implementer, or a re-derivation of
"is this reference whole?".

### Presentation → Application is a violation, not a preference: `ISessionForker`

The UI framework forks sessions, and the fork is Application-layer business logic
(`SessionForkService`). `FullLayerMatrixTests.Matrix_AllowedEntries_RespectLayerRules`
draws `Presentation → Application` as a violation, so `Harbor.Ui.App.Sessions`
cannot reference `Harbor.Application` — and the single existing exception on that
edge (`Harbor.Desktop.ViewModels` → `ProviderPresets`, #188/#96; it was
`Harbor.Desktop.Abstractions` until #1899 moved it with the view-models) is a named
debt with a stated fix, not a precedent to widen.

**What that cost, and the fix (#670).** `SessionFactory.CreateBranchAsync` used to
fork sessions itself, and the copy drifted until a desktop fork set no
`ParentSessionId`, persisted no title, and regenerated every copied message id — a
fork the user could not recognise as a fork. The same answer as the config seam
above applies: declared **`ISessionForker`** in
`Harbor.Ui.App/Forking/` (moved there from `Harbor.Ui.Framework.Abstractions` by
ADR-088 F1), and had the composition root adapt it —
`SessionForkerAdapter` in Avalonia forwards to `SessionForkService`, which is
where `Harbor.App.Cli` already called it from. The port and its consumer are
Presentation siblings in `Harbor.Ui.App`, and the adapter sits in a
`CompositionRoot`, which the matrix permits unrestricted.

`SessionFactory`'s constructor takes the port as a **required** parameter. That is
the load-bearing part: a required dependency means a host that wants to fork names
the one implementation, and a host that wires nothing gets a compile error instead
of silently falling back to a second, different fork — which is exactly how the
duplicate survived.

### Mermaid diagram

```mermaid
flowchart TB
    subgraph Pres["Presentation (UI / CLI)"]
        Cli["Harbor.App.Cli<br/>(Composition Root)"]
        TuiAnsi["Harbor.Tui.AnsiPlain (ANSI + plain)"]
        TuiConsoleEx["Harbor.Tui.CellForge (+ .Engine / .Syntax / .Prompts / .Primitives / .Effects / .Raster)<br/>(cell-diff backends)"]
        TuiContrib["contrib/tui: Spectre / SpectreTui<br/>/ TerminalGui / Termina / RazorConsole / Sixel"]
        DesktopContrib["contrib/desktop-avalonia:<br/>Harbor.App.Avalonia + Harbor.Desktop.*"]
    end

    subgraph App["Application (use cases)"]
        AppLayer["Harbor.Application<br/>(config, resources, skills, fs + git probes)"]
        Core["Harbor.Registries"]
        Plugins["Harbor.Plugins.*<br/>(8 projects, Roslyn CS-source)"]
    end

    subgraph Infra["Infrastructure (adapters)"]
        Storage["Harbor.Storage.Jsonl / Memory / Sqlite"]
        Providers["Harbor.Providers.OpenAiCompatible / Anthropic / OpenAI / Ollama<br/>(+ Shared linked-source, no csproj)"]
        Tools["Harbor.Tools.Builtin<br/>(25 tools incl. MCP client)"]
    end

    subgraph Domain["Domain / Abstractions (hexagon core)"]
        Abs["Harbor.Abstractions + Abstractions.Contracts<br/>(IAgent, ITool, ILlmClient, ISessionStore, ...)"]
    end

    subgraph UiPres["Presentation (UI contracts)"]
        TuiAbs["Harbor.Terminal.Abstractions<br/>(ITuiRenderer, ITuiPlugin)"]
    end

    Cli --> Core
    Cli --> Plugins
    Cli --> Storage
    Cli --> Providers
    Cli --> Tools
    Cli --> Abs
    Cli --> TuiAbs

    DesktopContrib -.-> Abs

    TuiAnsi --> Abs
    TuiAnsi --> TuiAbs
    TuiConsoleEx --> Abs
    TuiConsoleEx --> TuiAbs
    TuiContrib --> Abs
    TuiContrib --> TuiAbs

    AppLayer --> Abs
    Core --> Abs
    Plugins --> Abs
    Plugins --> TuiAbs

    Storage --> Abs
    Providers --> Abs
    Tools --> Abs

    TuiAbs --> Abs

    classDef domain fill:#d4edda,stroke:#28a745,stroke-width:2px
    classDef app fill:#cce5ff,stroke:#007bff,stroke-width:2px
    classDef infra fill:#fff3cd,stroke:#ffc107,stroke-width:2px
    classDef pres fill:#f8d7da,stroke:#dc3545,stroke-width:2px

    class Abs domain
    class AppLayer,Core,Plugins app
    class Storage,Providers,Tools infra
    class Cli,TuiAnsi,TuiConsoleEx,TuiContrib,DesktopContrib,TuiAbs pres
```

`Harbor.Terminal.Abstractions` sits in a Presentation subgraph rather than the Domain
one: it is an `-Abstractions`-named project that the matrix does not place in Domain.
Corrected in #751 — see the note under the ASCII diagram above.

> **The Application subgraph above is coarse (2026-10-20).** It names three of the
> Application-layer projects and does not enumerate the others: `Harbor.Hooks`,
> `Harbor.Permissions`, `Harbor.Onboarding`, `Harbor.PolicyConfig`, and, since the
> #1608 split (variant A),
> `Harbor.AgentRuntime`, `Harbor.SessionContext` and `Harbor.ChangeTracking`. §1's box
> lists the Application layer as it stands; the matrix in §5.4 is the one that is
> enforced, and
> [ADR-018](adr/ADR-018-harbor-application-split-variant-a.md) records the split's
> decision and its remaining slices.

**Dependency direction = inward only.** Outer layers may reference inner layers;
inner layers never reference outer layers. The Domain layer has no inbound
arrows from outside itself — only outbound to BCL / third-party NuGet packages, plus
Domain-to-Domain edges *within* the layer (`Harbor.Abstractions` →
`Harbor.Abstractions.Contracts`, `Harbor.Ipc.Abstractions` → `Harbor.Abstractions`).


### Why so many projects in the Domain layer? (the split, not the count)

`Harbor.Abstractions` is the contract surface for the agent harness (LLM, tools, sessions,
events, permissions). `Harbor.Abstractions.Contracts` holds the concrete model types
those contracts speak in, split off in F1 decoupling (ADR-007) so a consumer can take the
contracts without the data. They are kept separate so that a headless consumer
(CLI script, MCP bridge, test harness) can reference just `Harbor.Abstractions` without
dragging in model DTOs. Both are Domain and reference each other in one direction only:
`Harbor.Abstractions` → `Harbor.Abstractions.Contracts`, never the reverse.

> This subsection used to be headed "Why **two** projects in the Domain layer?" and named
> `Harbor.Tui.Abstractions` as the second one. That project does not exist — it was
> renamed to `Harbor.Terminal.Abstractions`, it has no matrix row, and `src/` has no
> directory for it any more.
> The Domain layer is six projects deep in the matrix, and §1's diagram lists them. The
> `-Abstractions`-named projects that are **not** Domain are `Harbor.Terminal.Abstractions`
> and `Harbor.Desktop.Abstractions` (both Presentation) — corrected in #751. Since #1899 the
> second of them is a leaf in fact as well as in name: it holds the config schema and the
> shared models/enums, and the concrete view-models live in `Harbor.Desktop.ViewModels`.

---

## 2. Allowed and forbidden project references

> **Единственный механический источник правды** для рёбер `<ProjectReference>` сегодня —
> `tests/Harbor.Architecture.Tests`, в первую очередь `FullLayerMatrixTests` (§5.4):
> data-table на каждый src-assembly главного решения (вне области по документированным
> причинам: CodeGen build-tool, Plugins.Host exe; плюс два csproj-less каталога
> linked-source — `Providers.Shared`, `Storage.Shared`, см. §5.4). Таблица ниже —
> устоявшийся TL;DR, полезный как шпаргалка; при расхождении доверяйте тестам.

The matrix below is a **coarse-grain summary** of allowed `<ProjectReference>` edges.

| Project (row) → may reference (column)         | Domain (Abs. / Contracts / Tui.Abs.) | Application (Application/Core/Registries) | Plugins.* | Storage.* | Providers.* | Tools.Builtin | Tui.* (concrete) | Cli |
|------------------------------------------------|:---:|:---:|:---:|:---:|:---:|:---:|:---:|:---:|
| **Harbor.Abstractions**                        | ❌ (—) | ❌  | ❌  | ❌  | ❌  | ❌  | ❌  | ❌  |
| **Harbor.Application / Core**                  | ✅  | Registries only | ❌  | ❌  | ❌  | ❌  | ❌* | ❌  |
| **Harbor.Plugins.{Runtime, Hosting, …}**       | ✅ (Runtime also Tui.Abstractions) | ❌  | —   | ❌  | ❌  | ❌  | ❌  | ❌  |
| **contrib/scripting Harbor.Scripting***        | ✅  | ❌  | ❌  | ❌  | ❌  | ❌  | ❌  | ❌  |
| **Harbor.Storage.Jsonl / Memory / Sqlite**     | ✅  | ❌  | ❌  | —   | ❌  | ❌  | ❌  | ❌  |
| **Harbor.Providers.OpenAiCompatible / .Anthropic / .OpenAI / .Ollama** | ✅  | ❌  | ❌  | ❌  | —   | ❌  | ❌  | ❌  |
| **Harbor.Tools.Builtin**                       | ✅  | ❌  | ❌  | ❌  | ❌  | —   | ❌  | ❌  |
| **Tui renderers (AnsiPlain / CellForge; contrib Spectre-family, SharpConsoleUI и др.)** | ✅  | ❌  | ❌  | ❌  | ❌  | ❌  | ❌ (не друг друга) | ❌  |
| **Harbor.Tui.CellForge.Effects / Harbor.Tui.CellForge.Raster** | ❌  | ❌  | ❌  | ❌  | ❌  | ❌  | ✅ (Engine only) | ❌  |
| **apps/Harbor.App.Cli**                        | ✅  | ✅  | ✅  | ✅  | ✅  | ✅  | ✅  | —   |

`❌*` Application layer (Core/Application) may not depend on UI vocabulary
(`Harbor.Terminal.Abstractions`) — Core is the agent-harness application layer and must not
know about UI vocabulary. If Core needs to expose a hook that the UI cares about,
declare the contract in `Harbor.Abstractions` (or `Harbor.Terminal.Abstractions` if it is
UI-specific), and let the Composition Root (`HostBuilder`) wire the UI-side adapter in.
Within the Application layer, Core may reference only its siblings
`Harbor.Application` + `Harbor.Registries` plus Domain
(see rule `Core_ReferencesOnlyApplicationAndRegistriesAndAbstractions`).

`\*` contrib-проекты (`Harbor.Scripting.*`, `contrib/apps/*`) живут вне `Harbor.slnx`
и правятся в `contrib/Contrib.slnx`; правила направления зависимостей те же.

### Concrete impl types belong ONLY in the Composition Root

Concrete implementations of:

- `ILlmClient` (e.g. `AnthropicLlmClient`, `OpenAiCompatibleLlmClient`, `OllamaLlmClient`)
- `ISessionStore` (e.g. `JsonlSessionStore`, `SqliteSessionStore`, `MemorySessionStore`)
- `ITool` (e.g. `ReadTool`, `BashTool`, `WebFetchTool`)
- `ITuiRenderer` (e.g. `AnsiTuiRenderer`, ConsoleEx `ScreenSession`-based renderer)
- `IAgent` (e.g. `DefaultAgent`)
- `IAgentLoop` (e.g. `AgentLoop`)
- `IEventBus` (e.g. `InMemoryEventBus`)

…may be **constructed** (i.e. `new`'d) **only** inside
`apps/Harbor.App.Cli/Hosting/HostBuilder.cs`
(the Composition Root). `Program.cs` resolves them from DI by their interface; it must NOT
`new` them directly. The architecture tests in §5 do NOT enforce this rule mechanically
(it requires call-site analysis, not just assembly references) — code review enforces it.

---

## 3. Layer responsibilities

### Domain / Abstractions

- **Contains:** interfaces (`IAgent`, `IAgentLoop`, `ITool`, `ILlmClient`,
  `ISessionStore`, `IProviderRegistry`, `IToolRegistry`, `IAgentRegistry`,
  `IEventBus`, `IPermissionService`, `ICompactionService`, `ISystemPromptBuilder`),
  value objects (`SessionId`, `MessageId`, `ProviderId`, `ModelRef`, `ToolName`,
  `AgentName`), record models (`Session`, `Message`, `AgentEvent`, `LlmEvent`,
  `ToolResult`, `AgentDefinition`, `AgentState`), and pure rulesets
  (`PermissionRuleset`).
- **Forbidden:** any I/O (file, network, console), any DI registration, any
  Roslyn/Jint/HttpClient dependency, any `sealed class` with mutable state.
- **Allowed NuGet:** `CSharpFunctionalExtensions` (for `Result<T>`), `MemoryPack`,
  `Microsoft.Extensions.Configuration.Abstractions`,
  `Microsoft.Extensions.DependencyInjection.Abstractions`,
  `Microsoft.Extensions.Logging.Abstractions`, `ZLinq` (+ `ZLinq.DropInGenerator`
  source generator). Gated by the compiled `check-abstractions-contract` gate — the
  previously listed `CommunityToolkit.HighPerformance` was a phantom edge
  (declared, used by nothing — the `Frozen*`/`Span<T>` usage it looked like it
  justified is BCL) and has been removed.

### Application

- **Contains:** use-case orchestration. `AgentLoop.RunAsync` is the canonical use case
  ("advance the conversation one full turn"). `CompactionService.CompactAsync`,
  `PermissionService.CheckAsync`, contrib `ScriptHost.EvaluateAsync`,
  `PluginHost.LoadAllAsync` are all use cases. Registries (`ToolRegistry`,
  `ProviderRegistry`, `AgentRegistry`) live in `Harbor.Registries`/`Harbor.Application`
  because they hold the in-memory state that use cases mutate.
- **Forbidden:** `HttpClient`, file I/O outside of well-defined adapter seams,
  `Console.Write*`.
- **Note:** Roslyn (CS-source plugin compilation) lives in its own project
  `Harbor.Plugins.Compilation` since the plugin-host decomposition — the old
  «Compilation subfolder inside Plugins.Runtime» layout is gone. `Harbor.Plugins.Runtime`
  owns only `CsPluginLoader` + compiled-result types; hosting graph lives in
  `Harbor.Plugins.Hosting`; source sources in `Harbor.Plugins.Storage`;
  instantiation/lifecycle in `Harbor.Plugins.Instantiation`; registration in
  `Harbor.Plugins.Registration`. **The Architecture tests do NOT treat the whole
  `Harbor.Plugins.*` family as Application-layer projects** — §1 listed all eight as
  Application until #888 corrected it. Only `Harbor.Plugins.Abstractions` is Application;
  the other six in-solution projects are classified Infrastructure, and
  `Harbor.Plugins.Host` is not classified at all (`OutOfScopeAssemblies` — an
  `OutputType=Exe` composition root). The reason the six are Infrastructure rather than
  Application is not a preference: they reference each other, and
  `MatrixTable_RespectsLayerRules` forbids Infrastructure→Infrastructure except *within* a
  family, via the `Harbor.Plugins.*` prefix in its `Family()` helper. Application sits a
  layer **above** Infrastructure, so an implementation stack that composes its own
  machinery cannot be an Application project. `Harbor.Plugins.Runtime`'s row says this
  outright: "classified Infrastructure-plugins rather than Application because of those
  intra-family edges".

### Infrastructure

- **Contains:** adapters — concrete implementations of `ILlmClient`, `ISessionStore`,
  `ITool`, etc. These projects translate between the outside world (HTTP, filesystem,
  subprocess, native interop) and the Domain contracts.
- **Forbidden:** references to the Application layer (`Harbor.Application`,
  `Harbor.Registries`) or to each other (`Harbor.Providers.Anthropic` must not
  reference `Harbor.Providers.OpenAI`).
- **IPC family exception:** the enforced `FullLayerMatrixTests` rows for
  `Harbor.Ipc.Operations`, `Harbor.Ipc.Server` and `Harbor.Ipc.InProcess` permit
  the Application-layer siblings they compose. `Harbor.Ipc.Operations` carries
  the shared daemon operations and the ADR-088 I3 `InteractionBroker`, so its
  row includes `Harbor.Application`, `Harbor.Permissions` (for the broker's
  fallback attachment to `PermissionService`), `Harbor.Intelligence`,
  `Harbor.PolicyConfig` and `Harbor.SessionContext`.
- **Allowed NuGet:** anything I/O-related — `Microsoft.Data.Sqlite`,
  `Microsoft.Extensions.Http`, `Jint`, etc.

### Presentation

- **Contains:** entry points and UI renderers. `apps/Harbor.App.Cli/Program.cs` is the main
  CLI `Main` entry point (`contrib/desktop-avalonia/apps/Harbor.App.Avalonia/Program.cs`
  for the moved desktop app).
  `Harbor.Tui.*` projects are renderers — each implements
  `ITuiRenderer` (or one of the more specific TUI interfaces from
  `Harbor.Terminal.Abstractions`).
- **Composition Root:** `apps/Harbor.App.Cli/Hosting/HostBuilder.cs` is the only place that
  knows about concrete Infrastructure types. It wires them into the DI container by
  interface.
- **Forbidden (references):** Presentation projects must NOT reference each other (e.g.
  `Harbor.Tui.AnsiPlain` must not reference `Harbor.Tui.CellForge`). They may share the
  `Harbor.Terminal.Abstractions` contract surface.
- **Forbidden (capabilities):** a Presentation assembly must not exercise an I/O
  capability directly. The reference matrix cannot catch this — `System.IO.File`,
  `System.Diagnostics.Process` and `System.Net.Http` are BCL types, visible in no
  `<ProjectReference>`. Enforced mechanically by
  `tests/Harbor.Architecture.Tests/PresentationCapabilityRules.cs` (see §5.6); the
  capability-to-layer assignment comes from the Infrastructure clause at the top of this
  section ("subprocess, filesystem, native interop"):

  | Rule id | Forbids | Layer that owns it |
  |---|---|---|
  | `PRESENTATION-MUST-NOT-SPAWN-SUBPROCESSES` | `System.Diagnostics.Process*` | Infrastructure (`BashTool` / `McpProcessClient` in `Harbor.Tools.Builtin`); UI-chrome spawns go through a Domain contract and live in `Harbor.Application` (`ProcessGitQuery` #537, `ProcessNotificationRunner` #665) |
  | `PRESENTATION-MUST-NOT-TOUCH-THE-FILESYSTEM-FILES` | `System.IO.File*` | Infrastructure (`Harbor.Storage.*`, config stores) |
  | `PRESENTATION-MUST-NOT-TOUCH-THE-FILESYSTEM-DIRECTORIES` | `System.IO.Directory*` | Infrastructure (file-tree / theme scanning) |
  | `PRESENTATION-MUST-NOT-USE-THE-NETWORK` | `System.Net.Http*`, `Sockets`, `WebRequest`, … | Infrastructure (`Harbor.Providers.*`, `Harbor.Transport.Remote`) |
  | `PRESENTATION-MUST-NOT-LOAD-ASSEMBLIES-OR-EMIT-IL` | `System.Reflection.Emit`, `AssemblyLoadContext` | nowhere — banned outright (NativeAOT-readiness) |

  A shell-out from the UI is the sharp edge: because the class is not an `ITool`, the
  call never reaches `PermissionRuleset.Evaluate`, never appears in the tool-call
  transcript, and cannot be cancelled by the agent loop. Route it through an `ITool`.

  **Deliberately not capabilities:** `System.IO.Path` (pure string manipulation —
  Presentation formats paths for display), `Console.*` (the renderer's job), and P/Invoke
  to `kernel32`/`libc` for VT-mode handling (also renderer work, in
  `Harbor.Tui.CellForge.Engine`). `System.Environment.GetEnvironmentVariable` /
  `CurrentDirectory` / `GetFolderPath` are genuine configuration leaks but are used
  pervasively by renderers; they are tracked in #518 rather than baselined here.

---

## 4. Layering rules cheat-sheet

| Rule                                                                                              | Enforced by              |
|---------------------------------------------------------------------------------------------------|--------------------------|
| Domain projects reference no other Harbor project (allowed: Tui.Abstractions → Abstractions only). | Architecture tests       |
| Application projects (Application/Core/Registries/Plugins.*) reference Domain only — never Infrastructure, never Presentation. | Architecture tests       |
| Infrastructure projects (Storage.*, Providers.*, Tools.Builtin) reference Domain only — never Application, never each other, never Presentation. | Architecture tests       |
| Presentation projects (Tui.* renderers) reference Domain only — never Application, never Infrastructure, never each other. | Architecture tests       |
| Presentation projects exercise no I/O capability of their own: no subprocess, no `System.IO.File`/`Directory`, no network, no reflection emit (§3 table, §5.6). | Architecture tests (`PresentationCapabilityRules`) |
| A domain fact decided by the core is decided in ONE place, and the presentation layer reads it: no `SessionStatus`-returning method derives it from the transcript (#687), the `SessionStatus` label/brush table exists once, bar one recorded exception (§5.7) (#663), the core classifies diagnostics (#674), money is priced in the core (#653). | Architecture tests (`SessionStatusSourceRule`, `SessionStatusTableRule`, `DiagnosticsClassificationRule`, `CostPricedInCoreRules`) |
| `apps/Harbor.App.Cli` references everything — it is the Composition Root.                         | (by convention)          |
| Concrete impl types (`AnthropicLlmClient`, `JsonlSessionStore`, …) are `new`'d only inside `HostBuilder.cs`. | Code review              |
| `Program.cs` resolves services by interface from DI; it does not `new` Infrastructure types.       | Code review              |
| New interfaces go in `Harbor.Abstractions` (or `Harbor.Terminal.Abstractions` for UI-only contracts), never in the Application layer. | Code review              |
| New value objects / records go in `Harbor.Abstractions.Contracts` (namespace `Harbor.Abstractions.Models`), never in the Application layer.            | Code review              |

---

## 5. Architecture tests

`tests/Harbor.Architecture.Tests/Harbor.Architecture.Tests.csproj` contains the
mechanically-enforced rules. The test project references every Harbor project so it can
load each assembly via reflection and assert on `GetReferencedAssemblies()`.

The tests come in **143 `.cs` files / 874 `[Test]` methods** (measured 2026-10-11
via `grep -rn "\[Test\]" tests/Harbor.Architecture.Tests/ | wc -l`; the core rule
files are `LayerDependencyTests`, `NetArchLayerRules`,
`AbstractionsSplitLayerRules`, `FullLayerMatrixTests`, `CellForgeGraphRules`,
`PresentationCapabilityRules`, `EnforcerIntegrityTests`, plus per-rule `*Rules.cs`
files and their `*Tests.cs` positive controls) — the executed total
exceeds the method count because of parameterised cases:

### 5.1 Reflection-based — `LayerDependencyTests.cs`

Uses plain `System.Reflection` (`Assembly.GetReferencedAssemblies()`) — zero extra
dependencies, fast, trivially readable. This is the zero-dependency fallback so the
layering rules still run even if NetArchTest ever fails to restore.

The 11 rules cover:

1. `Abstractions_HasNoHarborProjectReferences`
2. `TuiAbstractions_ReferencesOnlyAbstractions`
3. `UiFrameworkState_ReferencesOnlyAbstractionsFamily`
4. `Application_ReferencesOnlyAbstractions`
5. `Registries_ReferencesOnlyAbstractions`
6. `PluginsRuntime_ReferencesOnlyAbstractions` (Runtime also allows Tui.Abstractions)
7. `Providers_ReferencesOnlyAbstractions`
8. `Storage_ReferencesOnlyAbstractions`
9. `ToolsBuiltin_ReferencesOnlyAbstractions`
10. `TuiRenderers_ReferencesOnlyAbstractionsAndTuiAbstractions`
11. `AllExpectedHarborAssembliesAreLoaded` (coverage guard — a new src project without a rule fails loudly)

> #451 removed the `Harbor.Core` facade and with it
> `Core_ReferencesOnlyApplicationAndRegistriesAndAbstractions`; the invariant it
> stood for is now enforced against both real owners (`Harbor.Application`,
> `Harbor.Registries`) above and, table-wide, by `FullLayerMatrixTests`.
>
> #450 removed the `Harbor.Scripting` entries from the shared forbidden lists:
> that name is a `contrib/` project *family*, never an assembly, so every
> constraint naming it could never fail. The whole-layer rules above already
> cover those assemblies.

### 5.2 NetArchTest-based — `NetArchLayerRules.cs`

Uses the [`NetArchTest.Rules`](https://github.com/BenMorris/NetArchTest) fluent DSL
(`Types.InAssembly(...).Should().NotHaveDependencyOn(...).GetResult()`). The same
invariants are expressed in the more declarative NetArchTest style; this acts as a
cross-check that survives both tool surfaces and serves as a copy-paste template for
contributors who already know NetArchTest.

The 21 NetArchTest rules mirror the reflection-based rules above with names like
`NetArch_<Project>_DoesNotDependOn_<ForbiddenLayer>`. The pattern is:

```csharp
[Test]
public async Task NetArch_Core_DoesNotDependOn_Infrastructure()
{
    var types = Types.InAssembly(typeof(AgentLoop).Assembly);
    var result = types
        .Should()
        .NotHaveDependencyOn("Harbor.Providers.OpenAiCompatible")
        .And().NotHaveDependencyOn("Harbor.Storage.Jsonl")
        // ...
        .GetResult();
    await Assert.That(result.IsSuccessful).IsTrue();
}
```

Additionally `AbstractionsSplitLayerRules.cs` pins the F1-decoupling invariants
(`Harbor.Abstractions.Contracts` ↔ `Harbor.Abstractions` split — ADR-007).

### 5.3 Running the tests

```bash
# Build only:
dotnet build tests/Harbor.Architecture.Tests/Harbor.Architecture.Tests.csproj

# Run the architecture tests:
dotnet run --project tests/Harbor.Architecture.Tests/Harbor.Architecture.Tests.csproj
```

If a test fails, the assertion message lists every forbidden assembly that the project
actually references. Fix the `<ProjectReference>` in the offending `.csproj`, then
re-run.

### 5.4 Full-project matrix — `FullLayerMatrixTests.cs` (ROP-D)

Before ROP-D only assemblies with a hand-written `typeof()` probe had layer rules
(~18 src projects). `FullLayerMatrixTests.cs` closes the gap with one data
table covering **every main-solution src assembly** (**59 rows** as of 2026-11-17;
the #1626 `Harbor.Intelligence` leaves (git probes, ProviderHealthCheck,
DefaultFileTreePolicy, SkillFreshnessSeeder, then image attachments) and the #1625
`Harbor.PolicyConfig` row landed with their extractions; the count is 60
src assemblies in `Harbor.slnx` minus the `Harbor.Plugins.Host` exe, which is
`OutOfScopeAssemblies` — see §2 banner; the table was 45 rows at inception and
47/50 src dirs as of 2026-08-27):

1. *Reference check* — actual `Assembly.GetReferencedAssemblies()` ⊆ the row's
   Allowed set (+ documented exceptions). IL-level: transitive ProjectReferences
   that leak types into a consumer's AssemblyRef are caught too.
2. *Allowed-set liveness* — every entry a row permits must be a reference the
   assembly really has. Without this the Allowed side rots silently: a permitted
   edge nobody uses is a hole waiting for the next contributor.
3. *Table guard* — Allowed sets themselves must respect the layer classes
   (Presentation ↛ Infrastructure/Application, Infrastructure ↛ Presentation,
   Domain ↛ Domain-only), so a violation cannot be pre-declared as "allowed";
   real exceptions live in `DocumentedExceptions`, each with a reason.
4. *Exception liveness* — every documented exception must correspond to a real
   current reference (no rotting into blanket permissions).
5. *Exception scope* — a documented exception names the **individual source
   files** allowed to bind the target assembly, not the whole project. A new
   file reaching into the offending assembly fails, so an exception cannot
   absorb unrelated future violations.
6. *Coverage* — adding a src project without a matrix row (and a ProjectReference
   in the test csproj) fails loudly instead of silently skipping.

Out of scope by design: `Harbor.CodeGen` (source-generator project, consumed via
`OutputItemType=Analyzer`), `Harbor.Arch.Analyzers` (the repository's own
architecture rules as build-time analyzers, consumed the same way — #1842),
`Harbor.Plugins.Host` (OutputType=Exe out-of-process
MCP server — an app), and `apps/*` composition roots. Every one of these lives in
`OutOfScopeAssemblies` with a reason, and `EnforcerIntegrityTests.SrcProjects_AreAllClassified`
fails when a new `src/` project is in neither list.

Two further folders are out of scope because they produce no assembly at all:
`Harbor.Providers.Shared` and `Harbor.Storage.Shared`. Their files are
`<Compile Include>`-linked into their consumers (four providers, and the Jsonl +
Sqlite stores) rather than referenced, because the matrix forbids
Infrastructure→Infrastructure project references and these are exactly the cases
that would need one. They live in `SharedSourceFolders` as folder → reason.

**A csproj-less folder is not off the map — it is a separate, checked case (#456).**
`SrcProjects_AreAllClassified` iterates projects that *have* a csproj, so on its own
it cannot see a folder that has none; `Harbor.Storage.Shared` was undeclared there
while the gate was green. `SharedSourceLinkRules` closes that, and closes the half
that mattered more: linked source is compiled *into* the consumer, so the IL matrix
already judges its references, but a rule walking `src/<project>/**` did not see
the file at all — so "which files bind the forbidden target?" answered without it.
`RepoPaths.EnumerateCsFiles` now returns the link items too, which is what makes
`DocumentExceptions_AreScopedToNamedFiles` see shared code.

**The namespace-ownership rule needed its own resolution, and did not get one (#763).**
That sentence used to claim `EnumerateCsFiles` was also "what makes the
namespace-ownership map see shared code". It is not: `AbstractionsNamespaceOwnershipRules`
has its own project map and its own walk-up for an owning `*.csproj`, and never
called the helper #456 had just fixed. A file in a csproj-less folder therefore left
that walk with nothing, and the rule reported green having read none of the six
linked files. `FindAssembliesCompiling` now falls back to the `<Compile Include>`
items — the same `RepoPaths.ReadCompileIncludes` the other rules read — and attributes
a shared file to *every* assembly that compiles it, because the namespace is declared
by all of them and picking one copy would make the verdict depend on which copy the
walk reached. `No_Namespace_Declaration_Is_Left_Without_An_Assembly_To_Judge_It` makes
the leftover case a failure instead of a silent skip.

Converting either folder to a real assembly is *not* a mechanical follow-up: it
would mean an Infrastructure assembly referenced by other Infrastructure
assemblies, i.e. widening the rule the mechanism works around, plus a
public-surface decision for code that is `internal` in every consumer. That is a
layer-model change with its own trade-offs and belongs on its own issue.

### 5.5 Rules about the rules — `EnforcerIntegrityTests.cs` (#450)

The checks above have a failure mode they cannot see themselves: a rule naming
something that does not exist, permitting more than intended, or covering nothing
is green forever. `EnforcerIntegrityTests.cs` closes that class:

| Rule | Guards against |
|---|---|
| `RepositoryInventory_IsDiscoverable` | csproj-walking rules silently passing when the repo root is not found |
| `RuleTargetAssemblyNames_AllExist` | **vacuous targets** — a typo, rename or deleted project left in a forbidden/allowed list |
| `SrcProjects_AreAllClassified` | an assembly in `src/` that is on no list at all (unbounded reach) |
| `Matrix_AllowedEntries_AreLive` | **allowed-set rot** — permitted edges nobody uses |
| `DeclaredProjectReferences_AreJustifiedByTheMatrix` | **csproj-level drift** — a `<ProjectReference>` that binds no type emits no IL, so every AssemblyRef-based rule is blind to it |
| `DeclaredButUnboundProjectReferences_AreReallyUnbound` | a "vestigial" exemption that is actually a live dependency in disguise |
| `DocumentedExceptions_AreScopedToNamedFiles` | **project-granular exceptions** hiding new violations |
| `DocumentedExceptions_AllHaveReasons` | reasonless, accidental exceptions |

The vacuity trap in particular: NetArchTest's `NotHaveDependencyOn("X")` and the
reflection `FindForbiddenReferences(asm, "X")` both treat a **non-existent
assembly name as a satisfied constraint**. `Harbor.Scripting` (a `contrib/`
project *family*, never an assembly) and `Harbor.Domain` (deleted in the F1
split) were named by 15 rule positions and enforced nothing.
`RuleTargetAssemblyNames_AllExist` resolves every name against the real project
tree, so that class of rot now fails.

Adding a `<ProjectReference>` that binds no type therefore needs an explicit
entry in `DeclaredButUnboundProjectReferences` with a reason — a deliberate act
a reviewer can see, instead of an invisible edge.

### 5.6 Skipping a test for a known violation

When a real violation is found and cannot be fixed in the current sprint, mark the
test with a `// TODO(arch): violation, see ARCHITECTURE_LAYERS.md §known-violations`
comment and skip it via `Assert.Skip(...)`. Do NOT leave a layering test red on
`main` — either fix the violation or skip the test.

```csharp
[Test]
public async Task NetArch_SomeRule()
{
    // TODO(arch): violation, see ARCHITECTURE_LAYERS.md §known-violations
    await Assert.Skip("Known violation — see ARCHITECTURE_LAYERS.md §known-violations");
    // ... rest of test stays for documentation ...
}
```

### 5.6 Capability rules — `PresentationCapabilityRules.cs` (#455)

The four files above enforce the **reference** half of the contract: which
`<ProjectReference>` edges may exist. That is not sufficient. `System.IO.File`,
`System.Diagnostics.Process` and `System.Net.Http` are BCL types — they appear in no
ProjectReference, so a perfectly layered assembly can still fork a shell or overwrite
the user's config. `PresentationCapabilityRules.cs` enforces the missing half.

**Mechanism.** Mono.Cecil (declared by the test project and version-pinned in
`Directory.Packages.props`; it used to arrive transitively with `NetArchTest.Rules 1.3.2`,
which made the rules depend on a DSL library's dependency graph — #1865 made the
dependency explicit) reads each Presentation assembly's metadata, walks every method body,
and collects every BCL type referenced from an IL operand or a type/field/method
signature. A rule is a list of type-name prefixes matched with `StartsWith`, so one entry
covers a family (`System.IO.File` also covers `FileStream`, `FileInfo`, `FileAccess`).
Because this is IL-level it catches a `File.ReadAllText` that no assembly-reference check
can see.

**The instrumented copy.** The nightly coverage lane instruments every assembly it
measures, and the instrumentation **injects** a tracker into each one: a generated
`Microsoft.CodeCoverage.Instrumentation.Static.Tracker.*` class whose job is to record
which lines ran, which it does by writing files. The probe therefore skips the
instrumenter's own types: they are absent from an uninstrumented build and say nothing
about the architecture, and the product's calls **into** the tracker are still read (the
tracker is not a `System.IO` type, so such a call matches no rule prefix). The engine is
recognised by its namespace **and** by the stamped type name, because its namespace is a
configurable value — one engine bump away from a probe that blames the product for the
instrumenter's I/O is one bump too far (#2089). When the binary the probe read carries
the instrumenter's marker, the failure message says so: the verdict is still the
product's, but the file it was read from was not the product's own build.

**Scope.** The Presentation set is not a second hand-maintained list — it is read from
`FullLayerMatrixTests.Matrix` via `PresentationLayerAssemblies()`, so a new Presentation
src project becomes capability-enforced the moment it gets a matrix row.

**Attribution.** `async` methods and lambdas live in compiler-generated nested types
(`<Foo>d__7`, `<>c__DisplayClass0_0`). The probe collapses those to the nearest type a
human wrote, so baseline keys survive edits and CI failures name a findable type.

**Baseline, not a skip.** Presentation performs I/O today, so the rules land *enforced*
against a `KnownViolations` table keyed by (assembly, rule id, declaring type) — the same
shape as `DocumentedExceptions` in §5.4. A rule holds only if its hits are a subset of the
baseline, so new I/O in any Presentation type is red on the spot. The baseline is
type-granular, not method-granular; see §6 for the inventory and the per-site issues.

**Permanent capabilities, in a second table.** A baseline row is a promise *to fix*: it
names the issue that will delete it, and §6 counts rows deleted. Some capabilities are
real, legitimate and unfixable — the console device a renderer reads stdin from is the
canonical one. Filing those as violations misfiles a permission as debt: it reads as
precedent ("renderers may touch the filesystem"), and it makes the owning issue's
checkbox unreachable, since the row can be neither deleted nor kept in the right place.
Such capabilities go in `PermanentCapabilities`, keyed identically but valued by their
**reason** rather than a tracking issue. The reason is mandatory and the table gets the
baseline's anti-rot liveness test, so it is a decision on the record, not a hole
(#669).

**Non-vacuity.** A rule nobody can fail is a comment, and NetArchTest's
`NotHaveDependencyOn` has a failure mode here: an unmatched name is a satisfied
constraint, so a typo'd or deleted assembly passes forever. Five tests close that door:

1. `NonVacuity_Probe_ReadsRealIlFromThisTestAssembly` — probes this test assembly, whose
   source is in the repo and is known to call `Directory.GetFiles` and `File.Exists`; both
   rules must fire, and the assembly file must exist. "No violations" can never mean "no
   input".
2. `NonVacuity_Probe_CanStillDetectForbiddenCapabilities` — the sensitivity control: the
   same probe, rules and matchers run against a *real* positive control,
   `Harbor.Tools.Builtin` (ReadTool/EditTool/GlobTool touch the filesystem,
   BashTool/McpProcessClient fork processes), and MUST report hits. If the probe ever
   degrades to "nothing anywhere", the Presentation rules go red instead of vacuously
   green.
3. `NonVacuity_GrandfatheredViolations_AreStillReal` — every baseline row must still match
   a real hit, so the list cannot rot into a blanket permission (the
   `DocumentedExceptions_AllCurrentlyRealized` pattern).
4. `PermanentCapabilities_AreAllCurrentlyRealized` — the same guarantee for the
   permanent-capability table, so the second table gets no weaker a deal than the first.
5. `RuleTable_And_Baseline_Are_WellFormed` — rule ids unique and non-blank, every rule
   states what it forbids and why, every baseline row names an existing rule, points at a
   tracking issue, and names an assembly the matrix really classifies as Presentation (a
   typo there would grandf nothing). For the permanent table: same, minus the issue URL,
   plus a mandatory reason and no row may appear in both tables at once.

`PRESENTATION-MUST-NOT-USE-THE-NETWORK` and
`PRESENTATION-MUST-NOT-LOAD-ASSEMBLIES-OR-EMIT-IL` have **empty** baselines: Presentation
is clean on both today, so they run fully armed rather than being deferred with the rest.

### 5.7 Single-source rules — a fact decided once, in the core

The §5.6 rules ask *which capabilities* Presentation may use. These ask a different
question: **is a domain fact decided in one place, or does every consumer reach its
own verdict?** A second verdict is not a style difference — it disagrees with the first,
and nothing in the type system objects.

| Rule | Fact | Issue |
|---|---|---|
| `LayerTableDocAgreementRules` | a layer table — any layer-labelled row in any markdown file — agrees with `FullLayerMatrixTests.Matrix`, which is where the layer of a project actually lives; the two tables in this repository are the root `README.md` architecture block and the `CLAUDE.md` layer table | [#922](https://github.com/refusedguy/Harbor-Harness/issues/922) |
| `SessionStatusSourceRule` | a `SessionStatus` is decided on the transition that establishes it (`HarborChatReducer`, from the core's own `AgentErrorEvent` / `AgentEndEvent`), and no method returning one may read the transcript | [#687](https://github.com/refusedguy/Harbor-Harness/issues/687) |
| `SessionStatusTableRule` | the `SessionStatus` → label / brush-key table exists in exactly one file (`StatusMappers`), **with one recorded exception** — see the exception note below | [#663](https://github.com/refusedguy/Harbor-Harness/issues/663) |
| `ToastKindTableRule` | a toast KIND and the shape it is drawn in exist in exactly one table (`ToastPresentations`, in `Harbor.Ui.Framework.Services`); no product file maps a kind to a glyph or to a theme resource key of its own | [#1543](https://github.com/refusedguy/Harbor-Harness/issues/1543) |
| `DiagnosticsClassificationRule` | the detector patterns are declared once, in the core detector, and the LSP counts stay connected to state | [#674](https://github.com/refusedguy/Harbor-Harness/issues/674) |
| `CostPricedInCoreRules` | money is priced by the core from the model that made the call; no renderer recomputes it | [#653](https://github.com/refusedguy/Harbor-Harness/issues/653) |

**Mechanism.** Repository text scans over `src/` + `apps/` (`contrib/` is outside CI and
outside support by owner decision, so it is neither scanned nor expected clean). These
are rules about a table NOT existing in a second file and about a method's body, neither
of which survives into metadata — a compiled check could not be landed before the fix it
guards, and the whole point of writing the guard first is that it is red against the
defect. Comments are stripped first (`SourceCommentStripper`, shared across these rules)
so a file's own doc comment quoting the rule it violates is not graded as code.

**Perimeters are derived, not re-typed.** `SessionStatusSourceRule` reads its Presentation
set from `FullLayerMatrixTests.PresentationLayerAssemblies()` for the same reason §5.6
does, so a new Presentation project is covered the moment it gets a matrix row.

**The recorded exception to "exactly one file" — and why it is not removable here.**
`SessionStatusTableRule` carries the only allowlist in this section:
`SessionStatusTableProbe.KnownDuplicates`, with exactly one entry,
`src/Harbor.Ui.App/Projection/SubagentsModel.cs`. So the honest count is
**two tables in the tree, one of them recorded** — the wording above is the rule's
aspiration, not the whole current tree.

The second table is a real `SessionStatus` → label switch that had already drifted
(`Working` → `"running"`, where `StatusMappers` says `"working"`), so it is not a
harmless copy. It survives for a visible-output reason, and the reason is still true today:

- The canonical table lives in `Harbor.Ui.App.ViewModels` (moved from
  `Harbor.Ui.Framework.ViewModels` by ADR-088 F4).
- ADR-088 F3 moved `SubagentsModel` into `Harbor.Ui.App/Projection`, and F4 moved
  `StatusMappers` into the same `Harbor.Ui.App` project, so the structural blocker is gone.
- Collapsing it means calling `StatusMappers` and accepting a label change, or
  relocating the canonical table downward — a behavior or architecture change, not a doc fix.
- `"running"` is pinned as visible CellForge output by
  `HarborSubagentsPanelTests.FormatAge_And_StatusText_CoverVocabulary`, so relabelling
  is a visible-output decision owed its own issue.

Two things keep the record honest rather than an allowlist that rots into a blanket
permission. `RecordedDuplicates_AreStillReal` fails the moment the entry stops being a
real duplicate, so the excuse has to be deleted in the same commit that removes the table;
and the entry is valued by its **reason**, not by a tracking issue, per §5.9. Note that
the entry is graded rather than skipped — the switch in `SubagentsModel` is still scanned
and would still fail the rule if the entry were ever dropped.

This sentence exists because the summary table above used to state "exactly one file" with
no mention of the exception, while the rule file recorded one — the guard and the prose
disagreed, and only the prose was wrong. Related: [#862](https://github.com/refusedguy/Harbor-Harness/issues/862),
[#896](https://github.com/refusedguy/Harbor-Harness/issues/896),
[#902](https://github.com/refusedguy/Harbor-Harness/issues/902).

**Non-vacuity.** Each rule carries a liveness check (the scan really walked a checkout,
the canonical file really exists, the rule table is non-empty) and a positive control that
feeds the probe a synthetic violation and REQUIRES a hit, alongside snippets it must not
report. A probe whose matchers stopped working reports nothing, and the rule goes green
while enforcing nothing — which is the failure mode these rules exist to prevent.

### 5.8 The reflection convention — allowed in tests, banned in product, plugins excepted

> **Reflection is allowed in tests. It is forbidden in shipped product code, except in
> the `src/Harbor.Plugins.*` family, which needs it deliberately.**

Until [#626](https://github.com/refusedguy/Harbor-Harness/issues/626) this existed only as
an emergent property of the zero-warning bar. The `ReflectionAnalyzers` (`REFL*`) diagnostics
did not contribute to it: all 46 rules are about member-by-member reflection — 32 report a
reflective call that cannot work as written, 14 ask for a different spelling (binding flags,
overloads, `nameof`) — and the shipped analyzer contains no rule for `Assembly.Load`,
`AssemblyLoadContext`, `Reflection.Emit`, `TypeBuilder` or `DynamicMethod` — measured in
issue #1905, by reading the ids, titles, severities and strings out of the shipped
`analyzers/dotnet/cs/ReflectionAnalyzers.dll`. The dynamic-code ban was held by
`ReflectionConventionRule` and by nothing else. Nothing in the repo said it was a rule, so a
contributor adding `Assembly.Load` somewhere new had no way to know it was the thing the
codebase is built to avoid. Since
[#1844](https://github.com/refusedguy/Harbor-Harness/issues/1844) it is **the compiler's
rule**: the ban file [`BannedSymbols.DynamicCode.txt`](../BannedSymbols.DynamicCode.txt) is
listed in every product project's `<AdditionalFiles>` and enforced by the `RS0030`
diagnostic of `Microsoft.CodeAnalysis.BannedApiAnalyzers` (already referenced
solution-wide — the migration added no package). The convention, its reason and the proof
that the compiler-side configuration is live live in
`tests/Harbor.Architecture.Tests/ReflectionConventionRule.cs`.

**What is banned, and where.** The dynamic-code family — `Assembly.Load` / `LoadFrom` /
`LoadFile`, `AssemblyLoadContext`, `Reflection.Emit`, `TypeBuilder`, `DynamicMethod`,
`AppDomain.DefineDynamicAssembly` — may appear only under `src/Harbor.Plugins.`. These are
one capability, not seven: a run-time-loaded or emitted assembly is invisible to NativeAOT,
appears in no `<ProjectReference>`, and is therefore invisible to every reference rule in
§5.1–§5.2. A guard naming only `Assembly.Load(` would be satisfied by switching to
`AssemblyLoadContext`. The rule covers every product project (`src/` and `apps/`) plus
`contrib/` and `samples/`; `tests/` and `samples/` carry `RS0030` in `NoWarn`, because the
convention allows reflection there.

Two details of the compiler-side expression are worth writing down, because both are
traps:

* **An ID with no parameter list matches only the parameterless overload.**
  `M:System.Reflection.Assembly.Load` on its own bans *nothing*: every `Assembly.Load`
  overload takes an argument, and Roslyn's documentation-comment-ID resolver requires the
  parameter count to match exactly. The ban file therefore lists all seven public
  `Load` / `LoadFrom` / `LoadFile` overloads with their parameter lists, and
  `The_Ban_File_Covers_Every_Public_Assembly_Load_Overload` fails when the list stops
  covering the framework's own surface.
* **`AppDomain.DefineDynamicAssembly` is not in the ban list, on purpose.** It is the
  .NET Framework spelling of "manufacture an assembly at run time" and it is **not public
  API in .NET 10** — the compiler rejects the call with `CS1061` before any analyzer sees
  it, so a ban entry for it would resolve to no symbol and enforce nothing. Its live
  spelling, `System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly`, sits in the
  banned `System.Reflection.Emit` namespace. `Every_Ban_Entry_Resolves_To_A_Real_Symbol`
  is what keeps dead entries out.

**The plugin exception is expressed by the tool, not by a comment.** The ban file is
**not added** to the `src/Harbor.Plugins.*` projects' `<AdditionalFiles>`, so the compiler
never sees the rule there. That is the absence of a file — something a tool enforces —
rather than a baseline a scanner subtracts, which a reader has to believe. The predicate is
`$(MSBuildProjectName.StartsWith('Harbor.Plugins.'))` (a project *name*, so it does not
depend on how a checkout spells a path separator), and the prefix lives in one property,
`HarborDynamicCodeBanExemptProjectNamePrefix`, in `Directory.Build.props`.

**One more place the banned NAMES appear: the analyzer that enforces the ban.**
`src/Harbor.Arch.Analyzers/` holds the rules the compiler now runs over the product tree
(#1842), and one of them is this ban. A rule that matches a name has to hold the name, so
the banned spellings live in that project as string constants — the matcher's operand, not
a call the code makes. The compiler-side ban does not fire there (RS0030 sees symbols, and
a string is not one), and neither does the analyzer. A text scan cannot tell the two apart,
so the text rule's baseline carries a row for that project with the reason in the row; the
row lives in the rule that needs it, not in the plugin allowance the trim-safety rules
read. The differential between the two rules names the same difference — a name in a
string literal is data, not a call — and fails when a difference is not named.

**What is deliberately NOT banned.** `GetMethod("Name")` / `GetProperty("Name")` /
`GetField("Name")` looks like the same thing and is not. Over `src/` and `apps/` the
overwhelming majority of that shape is `JsonElement.GetProperty` / `TryGetProperty` — a
JSON key, not a CLR member, where the string *is* the call. A blanket ban would fire on
every tool's argument reader and every provider payload builder, and the cheapest way to
green such a ban is to suppress it, at which point it enforces nothing. **The
classification that would be needed before that form can be ruled on is NOT DONE** — do
not add a rule over it on the strength of a count.

Three facts the survey did establish, recorded because they are the non-obvious part:

* The dynamic-load/emit family has **exactly one** real site in `src/`, and it is in the
  allowed family: `CollectiblePluginLoadContext` in
  `src/Harbor.Plugins.Compilation/`, which derives from `AssemblyLoadContext`. Every other
  occurrence of these names in `src/` is inside a `///` comment.
* `apps/` has **zero**.
* One real Type-level reflection outside the plugins was **not** covered by this rule:
  `contrib/desktop-avalonia/src/Harbor.Desktop.Shared/Locators/ViewModelLocator.cs` called
  `typeof(ServiceProviderServiceExtensions).GetMethods()` and `MakeGenericMethod`, then
  `Expression.Lambda(...).Compile()`, to build a service call. That is member-by-reflection
  and IL emitted at run time, not assembly loading, so banning it here would have widened
  the rule on a guess about intent. Recorded as **out of scope**, not approved — and then
  **fixed** by [#414](#58a-the-trim-safety-convention--zero-allocations-is-not-aot-safety),
  which is the shape the out-of-scope note was pointing at.

**Why the plugin exception is the product, not debt.** CS-source plugins are compiled
in-memory with Roslyn and run with full trust; DLL plugins are loaded at run time so a swap
needs no host restart; `Harbor.Plugins.Host` is the separate-process boundary. The
allowance is therefore a permission carrying a **reason**, not a TODO — the point is that
the next contributor reads it as a decision and does not "fix" it like a bug.

**Non-vacuity, in five places.** A guard that names a path nobody occupies is the
NetArchTest trap in a new coat — and a rule that lives in the build has no test of its
own at all, because the only evidence it works is a build that has not failed yet:

1. `The_Ban_File_Holds_Exactly_The_Declared_List` — the file holds the declared list and
   nothing else. A ban added without being declared is a rule nobody reviewed; a declared
   ban missing from the file is a rule that reads as enforced and is not.
2. `Every_Ban_Entry_Resolves_To_A_Real_Symbol` — no dead entries. An ID that resolves to
   nothing is inert configuration that reads like live policy.
3. `The_Ban_File_Covers_Every_Public_Assembly_Load_Overload` — the list is complete
   against the framework's own public surface, with the parameter lists the resolver
   requires.
4. `NonVacuity_The_Compiler_Bans_A_Synthetic_Violation` and
   `NonVacuity_The_Compiler_Stays_Silent_On_The_Near_Misses` — the build's **own**
   analyzer, run in-process over planted source, must report every capability the
   convention names and stay silent on JSON property access, on `///` prose that quotes a
   banned API, and on a non-dynamic `Assembly` member.
5. `The_Ban_File_Reaches_Every_Product_Project_Except_The_Plugin_Family` and
   `The_Plugin_Family_Code_Is_Banned_Only_Because_The_Tool_Exempts_It` — the wiring is
   live: the plugin family's own code trips the ban when the ban file is applied and is
   silent when it is not, so the exemption is the tool's doing rather than a stale entry
   nobody reads.

The allowance itself keeps its own two checks —
`The_Plugin_Allowance_Is_NonEmpty_Scoped_And_Explained` (the prefix must match real
project directories, must carry a reason, and must not reach past the plugin family) and
`The_Plugin_Allowance_Is_Not_A_Dead_Prefix` (the family is still allowed, and the rest of
the product tree is not).

**What is left of the text rule, and why.** The matcher, its baseline and its ten planted
controls survive in `ReflectionConventionRule.Rule` — as the **oracle of the #1729 pilot**
(`Roslyn/ArchAnalyzerPromotionTests.cs`), which measures a Roslyn analyzer against a text rule and
therefore needs both implementations. It gates nothing: the compiler decides, on every
build, for every product project, and it decides on the SYMBOL rather than on the
spelling. The two tests that keep the oracle honest
(`NonVacuity_The_Forbidden_Construct_Matcher_Fires_On_A_Planted_Offender_Only` and
`NonVacuity_Discovery_Sees_The_Product_Tree_And_Excludes_Tests_On_Purpose`) are the
remains of the old rule's own checks, and they measure the oracle rather than the
convention. When the pilot is retired, the matcher goes with it.

### 5.8a The trim-safety convention — zero allocations is not AOT-safety

> **A hot path may not depend on the trimmer having proven a type.**

Added by [#414](https://github.com/refusedguy/Harbor-Harness/issues/414) ("48/S3"), enforced by
`TrimUnsafeReflectionRules`. It is a **separate** rule from §5.8, not an extension of it: §5.8's
banned family is dynamic *code*, and this one is dynamic *metadata*. `PluginAllowance`'s
plugin allowance is `internal` and **shared** rather than copied — two tables describing one
architectural fact is the drift `SourceScan` exists to end.

**Why it is a separate question from performance.** Every number in
[BENCHMARKS.md](./BENCHMARKS.md) is a BenchmarkDotNet measurement of running code, and is sound
*for what it measures*. Allocations can be counted. Trimming cuts something else: it is a property
of what the trimmer could **prove** at publish time, and it removes reflection-based serialization,
`dynamic`, string-named types, `MethodInfo` / `Type.GetType`, `Activator.CreateInstance`, generic
virtual methods, and run-time-compiled expression trees. **A path allocating zero bytes can depend
on all seven.** "No allocations" was therefore never evidence of AOT-safety, and nothing tested the
second claim.

**First, is there anything to trim?** Asked before anything was written, because the answer sizes
the rule. Measured over the whole repository:

* `PublishTrimmed` — **0** occurrences. `TrimMode=full` appears once, inside
  `Condition="'$(HarborWithAot)' == 'true'"` in `Harbor.App.Cli.csproj`, and `HarborWithAot`
  **defaults to false** — `Directory.Build.props` sets `PublishAot=false` repo-wide ("NativeAOT
  opt-in per project; default off"). **No trimmer runs.**
* `TrimmerRootAssembly` — **0**. `ILLink.Descriptors.xml` / `link.xml` / `rd.xml` — **0 files**.
  There is no root set to feed a trimmer, so any root-list audit bottoms out in "not specified".
* `IsAotCompatible=true` — **10** projects: `Harbor.Tui.CellForge`, `Harbor.Tui.CellForge.Engine`,
  `Harbor.Tui.CellForge.Syntax`, `Harbor.Tui.CellForge.Prompts`, `Harbor.Tui.CellForge.Primitives`,
  `Harbor.Tui.CellForge.Effects`, `Harbor.Tui.CellForge.Raster`, `Harbor.Tui.CellForge.UiDebug`,
  `Harbor.Ui.Framework.Rendering`, `Harbor.DesignSystem`. (Two further textual hits are prose in
  comments.) That flag defaults `IsTrimmable`, `EnableTrimAnalyzer`, `EnableSingleFileAnalyzer` and
  `EnableAotAnalyzer` to true, so IL2xxx **is** machine-checked — **inside those nine projects
  only**, and only for code written in them. Eight of the nine contain no `JsonSerializer` call at
  all; `Harbor.DesignSystem` has one file and it already routes through `ThemeJsonContext`.

So the honest subject is small, and the guard is sized to the measured count rather than to the size
of the fear. Turning the publish on, and triaging what it emits, is #413's job; nothing here touches
`.github/workflows/`.

**The three rules, and what each actually found.**

| rule | construct | naive count | real |
|---|---|---|---|
| `TRIM-SERIALIZATION-MAY-NOT-DEPEND-ON-AN-UNPROVEN-TYPE` | a `JsonSerializer` call handed only a `JsonSerializerOptions` | 56 | **3** |
| `TRIM-MAY-NOT-RESOLVE-A-CLR-MEMBER-BY-A-STRING-NAME` | `typeof(T).GetXxx`, `Type.GetType`, `Activator.CreateInstance`, `MakeGenericMethod/Type` | 36 | **2** |
| `TRIM-MAY-NOT-COMPILE-AN-EXPRESSION-TREE-AT-RUN-TIME` | `System.Linq.Expressions` | 1 | **1** |

Also swept and measured **zero**: `Type.GetType("name")`, `MethodInfo.Invoke` (76 of 77 raw hits are
`?.Invoke()` on a delegate), `dynamic` (the single hit is the word inside a log message), and
`XAttribute` / `XElement` / `XName.Get`.

**Why the counts collapse, since it is the whole difficulty.** Seven of the 56 pass an options
object that *does* install a `TypeInfoResolver`; five more are `JsonConverter<T>` internals passing
the ambient `options` parameter and inheriting the caller's resolver; and **all 34** string-literal
`GetProperty` calls are `JsonElement` — the JSON-key carve-out §5.8 declines to match. Reporting
the raw numbers would have been red on correct code, and a guard that cries wolf gets deleted rather
than fixed. Both skew directions are honoured here: the classified count is *above* what a
one-shape scan suggests, and #970's 245 → 87 is the same lesson — a naive scan over-matches.

For the same reason the string-named-member rule matches `typeof(…).GetXxx` and **not** bare
`x.GetProperty("key")`. The two are one token apart and only the receiver distinguishes them; §5.8
says the classification is not done, and this rule does not guess it.

**No allowance table, on purpose.** There is no `KnownViolations` here. #847 closed the declarative
known-unsafe list and #921 deleted an allowance with no reader, and a rule *with* an escape hatch
cannot distinguish "this debt is accepted" from "this rule matches nothing". The three real sites
were **fixed** instead: `ViewModelLocator` resolves through the container (the compiled delegate was
reaching `sp.GetService(typeof(T))`, which needs no reflection — `T` is statically known), and
`JsonAppConfigStore<T>`'s reflective fallback was removed in favour of per-app
`CliJsonContext` / `AvaloniaJsonContext`.

**The fallback was not a fallback.** `JsonAppConfigStore<T>` took an *optional* `JsonTypeInfo<T>` and
otherwise called `JsonSerializer.Deserialize<T>(json, JsonOptions)` — a reflective contract, warned
about once per launch. Both product call sites omitted the argument, so the reflective path was the
path every CLI and desktop run took. Reading only the signature would have called it an optional
convenience; that is the failure mode this section exists to prevent.

**Non-vacuity, and a bug it caught before push.** The planted-offender control reported a plausible
3 of 4 on its first run: the call matcher used `[A-Za-z]*`, and `SerializeToUtf88**8**Bytes`
contains a **digit**, so the matcher stopped one character short of the `(` and was blind to the
single most common write form in the repository. That is [#591](https://github.com/refusedguy/Harbor-Harness/issues/591)'s
failure mode — an instrument that quietly under-matches and returns zeros — caught on synthetic
source, which is the only reason that control exists. The digit case is now planted explicitly.
Alongside it: a control asserting a JSON key is silent while `typeof(T).GetMethod("M")` is not; one
asserting `RegexOptions.Compiled` is not an expression tree; a comment-stripping control that first
asserts the raw prose **does** match, so it proves the stripper and not a blind matcher; and a
discovery control over the scoped trees.

### 5.8b The telemetry export boundary — the OpenTelemetry SDK stays out of the product graph

> **The OTLP exporter (`Harbor.Telemetry.Otlp`) may not enter the dependency graph of a
> product binary, and no product project may declare an `OpenTelemetry*` package.**

**The rule, in one line.** `Harbor.Telemetry.Otlp` carries the OpenTelemetry SDK plus the
OTLP exporter. It is the **one** project allowed to declare an `OpenTelemetry*` package,
and no product project may reference it — directly or transitively. Its legitimate
consumer is an **embedding JIT host**: an application that references
`Harbor.Telemetry.Otlp` itself and calls `HarborOtlpExporter.Attach(endpoint)`. The
exporter subscribes to the canonical `Harbor.Telemetry` source and meter **by name**, so
it observes exactly the same spans and measurements the visible sink does.

**Why, measured rather than remembered.** The rule exists because the graph is
published with NativeAOT and the SDK is not AOT-shaped. On the pinned versions
(`OpenTelemetry` and `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.22.0, the
`Microsoft.Extensions.*` family 11.0.1 or newer; byte counts below were measured
on the 1.20.0 / 10.0.x pins before the .NET 11 migration):

* **What the SDK would add.** Four assemblies that the CLI does not carry today —
  `OpenTelemetry` (338,944 bytes of managed IL), `OpenTelemetry.Api` (83,968),
  `OpenTelemetry.Api.ProviderBuilderExtensions` (24,576) and
  `OpenTelemetry.Exporter.OpenTelemetryProtocol` (195,072) — 642,560 bytes of IL before
  the trimmer has said anything about them.
* **What the SDK would NOT add.** Every `Microsoft.Extensions.*` package the SDK pulls in
  is **already in the CLI's resolved package graph**, because
  `Microsoft.Extensions.Hosting` brings
  `Microsoft.Extensions.Configuration.Binder`, `…Logging.Configuration`,
  `…Options.ConfigurationExtensions` and `…Configuration.EnvironmentVariables` with it.
  The delta is therefore *exactly* the four OpenTelemetry assemblies and nothing else —
  a claim worth stating, because the obvious story ("the SDK drags in the reflection
  binder") is not why this is a boundary: the binder is already there, and the four
  assemblies are not.
* **Why four assemblies are a problem.** `OpenTelemetry.dll` carries
  `RequiresDynamicCodeAttribute`, `DynamicallyAccessedMembersAttribute` and
  `UnconditionalSuppressMessageAttribute` — it is trim-aware, but it is annotated, so
  the trim/AOT analyzer's output for the published graph changes when it becomes
  reachable. `OpenTelemetry.Exporter.OpenTelemetryProtocol.dll` references
  `Microsoft.Extensions.Configuration.Binder` **and**
  `Microsoft.Extensions.Configuration.Binder.SourceGeneration` directly, and it
  implements the OTLP protobuf/gRPC framing **itself** (`GrpcMessageHeaderSize`,
  `GrpcStartWritePosition`, `GrpcStatusDeserializer`) rather than delegating it to
  `Google.Protobuf` / `Grpc.Net.Client`, which the 1.20.0 packages no longer depend on.
  The framing surface is still in the binary.
* **What the gate would say.** The `aot-publish` job publishes `apps/Harbor.App.Cli`
  with NativeAOT and its pass criterion is that the publish **SUCCEEDS** — not "zero
  IL2026". Its inventory is a ratchet in **both** directions: a new diagnostic id, a
  changed count, a new first-party site **or** a vanished row is red
  ([`harbor-gates aot-publish-gate`](../tools/gates/aot-publish-gate)). So "just add the
  package" cannot land unnoticed — but the gate reports *"the inventory moved"*, not
  *"you broke the telemetry boundary"*, and a reader who does not know the boundary
  cannot tell which of the two happened.
* **The licence, for completeness.** All four packages are **Apache-2.0**; Harbor is
  **MIT**. Permissive and compatible — the licence is not the reason for the
  boundary, and it is stated here so that it is not mistaken for one.

**What ships instead.** The visible sink in `Harbor.Telemetry.Core`: an
`ActivityListener` / `MeterListener` over the canonical `ActivitySource` / `Meter`,
writing one line per record to the console or a file, bounded and redacted
(`TelemetryTextExporter`, `TelemetryRedaction`). Framework types only — no SDK, no
reflection, no protobuf, no gRPC — and therefore AOT-safe by construction rather than
by promise.

**What protects the boundary.** Four layers, and they are not redundant:

| layer | what it catches | what it cannot catch |
|---|---|---|
| the layer matrix (`FullLayerMatrixTests.Matrix`) | an `src/` project edge to the exporter — its row carries an **empty** allowed set, and `Harbor.Hosting`'s allowed set does not name it | `apps/` (the matrix is not defined for composition roots), and a **package** reference, which creates no project edge at all |
| the declaration-level check (`TelemetryOtlpBoundaryRules`) | a `<ProjectReference>` to the exporter **or** a `<PackageReference>` to any `OpenTelemetry*` package, in every `src/**` and `apps/**` csproj, and in the central props files that would push the package into all of them | an edge that arrives **transitively**, with no csproj of ours declaring it |
| the IL-level check (the same file) | an `AssemblyRef` from any product assembly to the exporter or to an `OpenTelemetry*` assembly — the transitive case | a package that is present in the graph but bound by no type |
| the `aot-publish` ratchet | any change in the published graph's diagnostic inventory, in either direction | a violation that changes nothing the trimmer can see |

**How to do it right.** Two answers, and they are the only two:

* **In-process:** attach an `ActivityListener` / `MeterListener` to the canonical
  `Harbor.Telemetry` source and meter. That is what `TelemetryTextExporter` does, and
  it is what every host that ships today does.
* **Out-of-process:** run the OTLP export in a host that is allowed to be a JIT
  process — a daemon/server publish profile, or an external collector that scrapes
  the visible sink's output. The exporter assembly travels with that host, not with
  Harbor's binaries.

**The allow-list has two sides.** A one-sided ban turns "forbidden" into "delete it and
forget it". The allow-list is a ratchet in both directions: a project that declares
the SDK and is not on the list is red, **and** an entry on the list whose project no
longer declares the SDK is red too — because an exemption that grants nothing is a
row nobody has to think about, and it is how the next OTel package arrives
unremarked. If the boundary is ever relaxed on purpose, it is relaxed by **editing
that list with a reason**, not by reaching around the guard.

**Non-vacuity.** The guard plants a forbidden package in a **synthetic** product tree
and requires the same probe the rule uses to report it — and requires the probe to
stay silent on the same tree without the plant, and on the allowed side of the
boundary. A guard that never fires is a guard that is not armed; a guard that always
fires is a guard nobody reads.

### 5.9 An exemption row must state a reason

Permission-granting tables in the architecture tests, and the count has grown. The five this
section named — the Presentation capability baseline, the permanent-capability table,
`FullLayerMatrixTests.DocumentedExceptions`, the declared-but-unbound `<ProjectReference>` list,
and the reflection plugin allowance — are now **ten** across the project. Three joined them since:
`FullLayerMatrixTests.SharedSourceFolders` (#456),
`ProviderPayloadSerializationRules.KnownViolations`, and `AotBlockDemotionRules.KnownDemotions`; a
fourth, `CellForgeEngineAtomicityRules`'s reviewed-imports list, is checked under its own label.

Eight of the ten route through `ExemptionReason.RowsWithoutAReason`. The permanent-capability
table carries its own blank-reason check, because it owes two rules the others do not (a row may
not shadow a baseline row, and it has no tracking URL to confuse the reason with).
`SessionStatusTableProbe.KnownDuplicates` — the allowlist in §5.7 — is not checked at all. Before
[#626](https://github.com/refusedguy/Harbor-Harness/issues/626) each table asked "does this row
have a reason?" in its own words, and the one that most needed the answer — the tracked-violation
baseline — did not ask at all: its value was the issue URL, and the argument for tolerating the
violation lived in a `//` comment that no tool can read.

That last gap is the same shape as the defect fixed in §5.7 above, one level down: a
permission that is recorded, justified and kept live, which a document then described as if
it were not there. `SessionStatusTableProbe.KnownDuplicates` grants a real
permission: it excuses `SubagentsModel` from the single-definition rule, and its entry is valued
by its reason rather than by a tracking issue, so the row shape is right. What is missing is the
call. Liveness covers part of it — `RecordedDuplicates_AreStillReal` fails once an entry stops
being a real duplicate — but liveness catches a stale excuse, not a blank or URL-only one, which
is exactly what `RowsWithoutAReason` exists to catch. Routing the table through the shared check
is a small mechanical follow-up; it is left undone here because it changes a guard rather than a
document, and no local build is available to verify a new test compiles.

`ExemptionReason.RowsWithoutAReason` is now the single answer, and a row that fails it does
not pass. Three rules, the third being the one that matters: not blank; not the tracking
issue again (a URL names where the debt is, not why it is tolerated here); and at least 40
characters, so `later` and `TODO` stop counting as reasons. Whether the reason is *true*,
and whether the debt still exists, are separate questions — those are answered by liveness,
since every baseline row is re-probed against reality and fails when the violation it
grandfathers is gone.

---

## 6. Known violations

> This section lists every layering violation that exists in the codebase at the time
> of writing and is intentionally NOT fixed yet. Each entry has a `TODO(arch)` owner
> and a planned fix sprint. **Do not add a new violation without adding an entry
> here.**

**As of 2026-09-29 (issue #455) the REFERENCE matrix has zero known violations** —
`LayerDependencyTests` + `NetArchLayerRules` + `AbstractionsSplitLayerRules` +
`FullLayerMatrixTests` + `CellForgeGraphRules` are all green. The suite has since
grown to 143 `.cs` files / 874 `[Test]` methods (measured 2026-10-11); the
previously cited counts (46 tests = 21 reflection + 25 NetArchTest, 54 executed
cases) are historical.

**The CAPABILITY rules added in #455 have ZERO known violations.** `KnownViolations` is
an empty table, so all five rules are enforced across all 17 Presentation assemblies with
nothing held back. The list used to be the other way round — rows each rule held only
while the violation was still exactly reproduced, each carrying a tracking issue — and
every one of those rows has now been deleted rather than re-baselined. The table below
is the per-rule split; §ARCH-5 is why a row was never the answer.

Rows that no longer count, in five issues. #536: the four
`Harbor.DesignSystem` rows — `ThemeStore` and `ThemeDirectoryWatcher` — are gone, and
the `["Harbor.DesignSystem"]` entry with them, because an entry with no rows is still a
claim that the assembly is dirty. That assembly is the HDS v1 package: `IsPackable`,
`PackageId: Harbor.DesignSystem`, an empty allowed-reference set, no `PackageReference`.
It is the one assembly a consumer can take without pulling Harbor in, and the two types
were the only thing in it that read a disk or the user's home directory. The persistence
half moved to `Harbor.Hosting.Themes`; the `IThemeStore` port and every token stayed in
the leaf, so the contract and the bytes are now in different assemblies on purpose.
`DesignSystemLeafTakesNoIoRules` is the guard, and it covers the two `Environment.Get*`
reads that no capability rule could see. #535: the two `Harbor.Desktop.Shared` rows —
`RecentItemsService` — are gone, and the `["Harbor.Desktop.Shared"]` entry with them,
for a different reason. That type was **constructed nowhere** — not by a product, not
by a test — so the port #535 proposed would have had zero callers, and a seam with no
consumer substitutes nothing. It was deleted rather than relocated, and the same five
sites went with it: three `File.*`, one `Directory.CreateDirectory`, and the
`Environment.GetFolderPath(UserProfile)` that resolved the path in the first place and
that no capability rule could see. That leaves `Harbor.Desktop.Shared` with no I/O at
all and no waiver — and, unlike the other clean Presentation assemblies, with a rule
that says so: `DesktopSharedTakesNoIoRules` rules the whole project directory, because
a per-type "resolved" row was unusable — `ResolvedRows_AreWellFormed` fails on a row
whose type no longer exists. #668: the
terminal `JsonThemeLoader` and `ThemeFileWatcher` were not a filesystem permission but a
second implementation of theme loading beside `ThemeStore`. They read through
`IThemeStore` now, and `ThemeStoreSeamRules` fails if a second implementation of that
port appears. #667: the two `HarborFileTreePanel` rows — the file tree, described
below. #666: the last row of all —
`PRESENTATION-MUST-NOT-SPAWN-SUBPROCESSES` on the since-deleted jump palette panel,
which forked `git worktree list --porcelain` from inside a painted frame; it was moved
behind the Domain `IGitQuery` the branch badge has used since #537, with
`ProcessGitQuery` doing the spawning in Application. All five deletions are forced rather than asserted: the
liveness test fails the build on a row that outlived its violation, and — where the type
still exists — the resolved-list test fails it if the capability returns.

A further capability is recorded in `PermanentCapabilities` — not a violation, so not
counted above. See "Permanent capabilities" in §5.6.

> These counts come from `KnownViolations`; the table below is the source of truth for
> the per-rule split. The prose had drifted from it three times — "21 … 14 types across
> 7" when the table held 13 across 6, then "18 … 12 types" when it held 13 across 6
> again, then "13 … 7 types across 4" when the deletions of #537, #665, #667 and #668
> had left it holding 11 across 6, then "5 violations in 3 types across 2 assemblies"
> when #534 had emptied everything but the jump palette — so it now says where the
> numbers come from rather than only what they are. #536 recomputed both halves from the
> table; #666 recomputed them again, and the table is now all zeroes.

| Rule | Violating types | Assemblies | Tracking issues |
|---|---:|---:|---|
| `PRESENTATION-MUST-NOT-SPAWN-SUBPROCESSES` | 0 | 0 | — clean since [#666](https://github.com/refusedguy/Harbor-Harness/issues/666) |
| `PRESENTATION-MUST-NOT-TOUCH-THE-FILESYSTEM-FILES` | 0 | 0 | — clean since #534 |
| `PRESENTATION-MUST-NOT-TOUCH-THE-FILESYSTEM-DIRECTORIES` | 0 | 0 | — clean since #534 |
| `PRESENTATION-MUST-NOT-USE-THE-NETWORK` | 0 | 0 | — clean, never baselined |
| `PRESENTATION-MUST-NOT-LOAD-ASSEMBLIES-OR-EMIT-IL` | 0 | 0 | — clean, never baselined |

| Permanent capability | Assembly | Reason |
|---|---|---|
| `PRESENTATION-MUST-NOT-TOUCH-THE-FILESYSTEM-FILES` / `TerminalInputStream` | `Harbor.Tui.CellForge.Engine` | Console device, not storage: fd 0 is the renderer's input medium (#669) |

### ARCH-5 template — new capability violations

The reference-layer template below applies to the capability rules too, keyed by
(assembly, rule id, declaring type). **Do not delete a baseline row when a rule goes
red** — that is the one move that turns an enforced rule back into a comment. Either fix
the I/O (move it behind a Domain contract + an Infrastructure implementation) or, if it
genuinely must stay, add a row with a real issue URL.

### ARCH-5 completed — the file tree (#667)

`HarborFileTreePanel` was the clearest example of why a rule needs a *design* and not
just a moved call. It listed the working directory with `Directory.EnumerateDirectories`
/ `EnumerateFiles` and read `FileAttributes`, from inside `Build` — inside a painted
frame. Deleting those three calls was not possible on its own, because the listing lived
in a private field and **a render-thread cache can only be filled by the render thread**.
Three layers had to land together:

| Layer | Before | After |
|---|---|---|
| State | `_entries` + `_entriesDir` fields, lock-guarded | `HarborUiState.Workspace.FileTrees` → `FileTreeSnapshot`, reducer-written |
| Seam | none — the call was inline | Domain `IDirectoryLister`, implemented by `SystemDirectoryLister` (Application) |
| Cancellation | none | `PanelDataController` owns a per-panel `CancellationTokenSource` over the panel-data role; `FileTreeLoader` stays as the workspace-local fallback when the role answers `UNSUPPORTED` |

The third layer is what makes the second one safe rather than merely relocated: a walk
is bounded (entry cap), cancellable, and superseded — navigating away cancels the walk
in flight, and a result that arrives for a directory the panel has left is dropped by
the reducer rather than painted. The panel now performs **no** `System.IO` at all;
`Path.GetDirectoryName` replaces `Directory.GetParent` for the `h` key, which is pure
string handling and explicitly not forbidden.

Two baseline rows are gone, and both deletions are enforced in both directions:
`NonVacuity_GrandfatheredViolations_AreStillReal` fails the build on a row that outlived
its violation, and `ResolvedViolations_HaveNoHits` fails it if the capability returns.
The second is the one worth copying whenever a violation is removed — a removed violation
with nothing guarding its removal is indistinguishable from one that was never paid for.

**#538 is closed, and this is the whole of it.** Its "Done when" asked for the seven
baseline rows across the notification renderer, `Harbor.Tui.CellForge` and
`Harbor.Tui.CellForge.Engine` to be deleted, *or* the `TerminalInputStream` row to be
re-homed under a terminal-specific rule. Both hold, so no product change is outstanding:
the table above is all zeroes, and the one surviving capability sits in
`PermanentCapabilities` (#669). The row count went to zero across five merged
sub-issues — #665 (notifications behind `INotificationProcessRunner`), #666 (the jump
palette behind `IGitQuery`), #667 (the file tree behind `IDirectoryLister`, off the
render thread), #668 (theme loading behind `IThemeStore`, which also deleted the
duplicate), #669 (the re-home).

This matters for reading the paragraph above: "the remaining #538 sites" was written when
four of the five were still open, and there are none now. What an emptied baseline buys
is not that the capability is gone — that was the code change — but that any **new**
`System.Diagnostics.Process*` / `System.IO.File*` / `System.IO.Directory*` reach from a
Presentation type is red on the spot, in all 17 Presentation assemblies, with nothing to
grandf. The five rules that carry no baseline (`KnownViolations` is empty) are fully
armed rather than merely green.

### ARCH-6 completed — the desktop file tree (#492)

`MainViewModel` — the Avalonia shell's view-model — carried its own recursive filesystem
scanner: `Directory.GetDirectories` / `Directory.GetFiles` / `new DirectoryInfo`, a
literal `if (depth > 3) return`, a private ignore list (`bin`/`obj`/`node_modules`/`.git`/
`packages` plus dotfiles) and a private extension→icon `switch`, all inside a `Task.Run`
with no cancellation and no entry budget.

**It was not a second #667, and the difference is worth stating.** #667's panel enumerated
from inside `Build`, i.e. from a painted frame; this one wrapped the walk in `Task.Run`, so
the syscalls ran on the thread pool. What the two had in common was the class of defect —
unbounded, uncancellable, untestable filesystem work owned by a presentation type — not the
thread. The consequences that remain: no `CancellationTokenSource` at all, so a Refresh
during a scan started a second uncancellable walk and the later result won; a depth cap
with no count cap, so a wide shallow tree was unbounded; no seam, so nothing about the
ignore list, the recursion or the icon map could be asserted without a real temp directory;
and `ProjectRootPath` read twice from inside the `Task.Run` while the UI thread could write
it, with no snapshot to tell a late result from a current one.

| Layer | Before | After |
|---|---|---|
| Walk | `Directory.Get*` in a view-model | Domain `IDirectoryLister` — **the #667 port, reused** |
| Policy | two private statics in the view-model | Domain `IFileTreePolicy` + `DefaultFileTreePolicy` (Application) |
| Recursion | private `LoadDirectory`, literal depth cap | `ProjectFileTreeScanner` (app-local), named depth **and node** budgets |
| Cancellation | none | the view-model owns one `CancellationTokenSource` per request and supersedes the previous one |

The walk port was **not** re-invented. `SystemDirectoryLister` already bounds one directory
at 4096 entries, times out at 5s and checks its token between entries; what it does not
have is a bound on the WALK, which is why the node budget is new and why it is the same
number as the port's own entry cap — one idea, one constant.

Policy is a separate contract from the listing on purpose: `IDirectoryLister` answers "what
is on disk", `IFileTreePolicy` answers "what does a tree display", and the dependency runs
one way. A view may list a directory and still hide half of it; the lister must have no
opinion about glyphs.

**Where the rule lives, and why not in `PresentationCapabilityRules`.**
`Harbor.App.Avalonia` is an app. It is absent from `AllSrcAssemblies` (a `src/`-only list),
so the IL probe never opens it, and a `KnownViolations` row naming `MainViewModel` would be
a row against an assembly the enforcer never scans — a lie in the one table whose purpose is
to be checkable. The rule is therefore source-level, like #569's and #672's, in
`tests/Harbor.Architecture.Tests/AvaloniaFileTreeWalkRules.cs`. It forbids the four
spellings of a directory walk and nothing else: `Directory.CreateDirectory` (the app
creating its own `~/.harbor`) and `File.*` are different capabilities in different types, and
folding a live defect into a rule whose subject is the walk would make it permanently red and
therefore deletable. Its second test pins
the same decision structurally — the app may consume `IFileTreePolicy` / `IDirectoryLister`
but may not declare an implementer of either — because "policy is not in the view-model"
is not greppable without pinning today's vocabulary.

**The `File.*` capability, one step over (#934).** That walk rule's header used to excuse
`File.*` by saying the sites were *tracked elsewhere (#534, #535)*. It was false: both are
closed, both were about `JsonCommonConfigStore` / `JsonAppConfigStore` /
`RecentItemsService` in `Harbor.Desktop.Abstractions` and `Harbor.Desktop.Shared` —
different projects, different types — and neither ever named `CodeEditorViewModel`. A
carve-out citing a closed issue that does not cover the code it excuses reads as *handled*
to the next reader, which is the worse failure: an untracked defect that nobody owns. #941
corrected the citation; #934 is the capability it now points at.

`CodeEditorViewModel` read and wrote the file the user picked with no seam at all — the path
came through `IFilePicker` (which returns paths and does no I/O) and the content did not —
and the synchronous `File.Exists` was a blocking `stat` on the UI thread, reached from
`ActivityRailView.FileTreeView_SelectionChanged` and from the toolbar button, in front of two
calls that were already async. It now goes through the Domain `ITextFileStore`
(Harbor.Abstractions, beside `IDirectoryLister`), implemented by `SystemTextFileStore` in
Harbor.Application beside `SystemDirectoryLister` and registered in
`ServiceRegistration.RegisterAppServices`, the method `AppHost.cs:79` calls.

The guard is `tests/Harbor.Architecture.Tests/AvaloniaTextFileIoRules.cs` — a separate file,
because two capabilities in one rule is a rule that will drift. **Its perimeter is the
view-model TYPE, not the app.** `ThemeService.LoadJson` also calls `File.*` and is
deliberately outside it, because
`src/Harbor.DesignSystem/DesignSystem/IThemeStore.cs` already names that site in its own
remarks as one that did not adopt that port; and `App.axaml.cs`'s first-launch `File.Exists`
is the composition root, the same shape the walk rule grandfathers for
`Directory.CreateDirectory`. Its seam half checks four separate facts — contract in Domain,
app declares no implementer, **app registers one**, **a view-model consumes one** — because a
port that exists and is registered nowhere compiles, passes every other gate and substitutes
nothing, which is the state `IGitQuery` was in.

### Previously suspected (not a violation)

An earlier audit suspected a violation — *"Harbor.Tui.Abstractions references the
agent-harness assembly via `IAgent`"* — that does **not** exist: `IAgent` lives in
`Harbor.Abstractions/Agents/IAgent.cs` (Domain), not in `Harbor.Application` or
`Harbor.Registries`. That suspicion named `Harbor.Tui.Abstractions`, a project that
has since been renamed to `Harbor.Terminal.Abstractions`; no
`Harbor.Tui.Abstractions.csproj` exists in the tree today. This was a rename, not a
deprecated facade kept around for later removal.

### Template for future violations

When (not if) a new violation slips in, add an entry in the format below so the
audit history is preserved:

```markdown
### ARCH-NNN: <project> illegally references <forbidden-project>

- **Detected by:** `NetArch_<Project>_DoesNotDependOn_<ForbiddenLayer>` (or
  the reflection-based equivalent).
- **Symptom:** the test fails with `<forbidden-project>` listed in the
  forbidden-references set.
- **Root cause:** <one-paragraph explanation>.
- **Planned fix:** <one-paragraph description of the design change that
  removes the dependency — usually "extract the shared type into Domain" or
  "introduce a new interface in Domain and inject it via the Composition Root">.
- **Owner / sprint:** TODO(arch) — Sprint N.
- **Tracking test skip:** <test name> is skipped via `Assert.Skip(...)` with a
  `// TODO(arch): violation, see ARCHITECTURE_LAYERS.md §known-violations`
  comment until the fix lands.
```

---


## 7. How to add a new project

1. **Pick the layer.** Decide which of the four layers the new project belongs to
   using §3 as a guide. If it implements an interface from `Harbor.Abstractions`,
   it's almost certainly Infrastructure.
2. **Add `<ProjectReference>` entries** that respect the matrix in §2. If you need
   a reference that is marked ❌, you have a layering violation — fix the design
   first.
3. **Update `Harbor.Architecture.Tests`** if the new project should be covered by
   an existing rule (e.g. a new `Harbor.Providers.XYZ` provider is automatically
   covered by `Providers_ReferencesOnlyAbstractions` because the test enumerates
   all loaded assemblies whose name starts with `Harbor.Providers.`).
4. **Update `Harbor.slnx`** to include the new project.
5. **Update this document** if the new project creates a new sub-category that
   deserves its own row in the §2 matrix.

### Worked example — adding `Harbor.Providers.Bedrock`

```xml
<!-- Harbor.Providers.Bedrock.csproj -->
<ItemGroup>
  <ProjectReference Include="..\Harbor.Abstractions\Harbor.Abstractions.csproj"/>
  <!-- ❌ DO NOT add Harbor.Application / Harbor.Registries here — Bedrock is Infrastructure, they are Application. -->
</ItemGroup>
<ItemGroup>
  <PackageReference Include="AWSSDK.BedrockRuntime" Version="..."/>
  <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="11.0.1"/>
</ItemGroup>
```

Then in `HostBuilder.cs`:

```csharp
pb.AddProvider("bedrock", () => new BedrockLlmClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("bedrock"),
    new BedrockConfig(),
    loggerFactory.CreateLogger<BedrockLlmClient>()));
```

The new project is automatically picked up by the
`Providers_ReferencesOnlyAbstractions` architecture test.

---

## 8. Audit history

See [Quality and guards](./QUALITY_AND_GUARDS.md) §ARCH-001..§ARCH-NNN for the
full audit trail of layering violations found and fixed when this document was
introduced.
