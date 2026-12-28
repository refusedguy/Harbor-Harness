# Harbor.Ui.App

The Harbor UI application layer for renderer-agnostic UI state, ports, commands,
strings, palettes, services and session orchestration. It is the home for Harbor
product code that must stay out of the reusable `Harbor.Ui.Framework` library
(ADR-088).

## Layer

**Presentation** - the Harbor application row of the UI stack. It is
non-packable, AOT-compatible and references only Domain contracts plus generic
`Harbor.Ui.Framework.*` modules. It must not reference renderers, terminal or
GUI toolkits, Application, Hosting, storage, providers, tools or IPC
implementations.

## What's in it

| Subfolder | Contents |
|-----------|----------|
| `Client/` | `HarborClientHost`, `ConnectionController`, `RunController`, `SessionController`, `SessionHistoryPager`, `SessionHydration`, `SessionUsageProjection`, `EventProjector`, `InteractionController`, `InteractionUiController`, `QueueController`, `TurnChangeController`, `CostAlertMonitor`, `CostAlertThreshold`, `PanelDataController` and `AddHarborClientHost` - the renderer-neutral client host over the `IHarborClient` role contracts, shared by in-process and remote clients; `PanelDataController` owns typed panel-data queries and demand-driven file-tree loads over `IHarborPanelDataClient`. |
| `Dialogs/` | `ApprovalGateController`, `DialogUiController`, `ApprovalDiffNavigation` and `PermissionAskFlow` - renderer-neutral approval/dialog controllers over the shared `HarborUiStore` slices, diff-navigation table and shared permission ask description/mapping used by the CellForge card and plain askers. |
| `Auth/` | `ProviderAuthUiState` / `ProviderAuthMsg` / `ProviderAuthReducer`, `ProviderAuthSecretBuffer` (host-owned raw-key isolation), `ProviderAuthController` (masked status/save/remove/test effects over `IHarborSettingsClient`), `ProviderAuthProvider`/`ProviderAuthPreset`/`ProviderKeyFingerprint`/`ProviderKeyPageUrl` and `ProviderAuth*` enums. Raw keys never enter state; only length, mask and fingerprint are stored. |
| `Onboarding/` | `OnboardingUiState` / `OnboardingMsg` / `OnboardingReducer`, `OnboardingController`, `OnboardingDialogState` and `OnboardingProvider`/`OnboardingAgent`/`OnboardingResult` — first-run wizard state without any raw-key field, key capture through the host buffer and save/update through `IHarborSettingsClient`. |
| `Commands/` | The single command metadata catalog (`SlashCommandCatalog`, `SlashCommandDefinition`, `CommandMetadata`, `CommandSource`/`CommandSourceLabels`), the renderer-neutral `CommandContext`/`ICommandPorts`/`IHarborCommand` seam, `SlashCommandOutcome` and the moved app command handlers under `Handlers/` (`HelpCommand`, `ExitCommand`, `VimCommand`, `ThemeCommand`, `ToggleSidebarCommand`, `BoopCommand`, `QueueCommand`, `ContextCommand`, `EditorCommand`, `CloseOtherTabsCommand`, `DiagnosticsCommand`, `SettingsCommand`, `AuthCommand`, `ProvidersCommand`, `SetupCommand`, `SessionsCommand`, `ModelCommand`) and `CommandMenuItem`. |
| `Composer/` | `ComposerUiState` / `ComposerMsg` / `ComposerReducer` (draft snapshot, history rail, queue, vim flags, dictation state, busy/disabled), `ComposerStateController` (shared-store mutations, buffer sync, dictation session lifecycle), `PromptBuffer`, `PromptHistoryState`, `DictationUiState`, `MarkdownEditOps`, `OfflineSpeechToText`, `PromptSubmitPolicy` and `SessionPromptHistoryController` with the `IPromptHistoryStore` port - renderer-neutral composer/prompt state moved out of CellForge and Repl in ADR-088 S7. |
| `Configuration/` | `ICommonConfigModelRefReader` - read-only port over the one provider/model reference session bootstrap needs. |
| `Forking/` | `ISessionForker` and `SessionForked` - narrow port over the core session fork operation. |
| `Navigation/` | `IWorkspaceCommands` and `OverlayIds` - Harbor workspace command and overlay identifier contracts. |
| `ModelPicker/` | `ModelPickerUiState`, `ModelPickerMsg`, `ModelPickerReducer`, `ModelPickerKeyRouter`, `ModelPickerController`, `IModelPickerHostPort`, `IModelPickerCatalogProjector` and the model/provider/entry display records - the unified model picker's renderer-neutral state, pure messages, key routing, catalog loading through `IHarborCatalogClient` and selection effects through host ports. Stored in `HarborUiState.ModelPicker`; the CellForge `ModelPickerOverlay` paints, hit-tests and forwards keys only. |
| `Palette/` | `CommandPaletteUiState`, `CommandPaletteMsg`, `CommandPaletteReducer`, `CommandPaletteKeyRouter`, `CommandPaletteController`, `CommandPaletteAction`/`ICommandPaletteActionPort`, `CommandPaletteModels` (`CommandItem`, `PaletteFrame`, `CommandPaletteFrame`), `CommandPaletteScorer`, `CommandPaletteCatalog`/`PaletteIconMap` and `KeybindingsCatalog` - the command palette's renderer-neutral state, filtering/ranking, groups, selection/scroll, recents, alias/history policies, staged commit/input actions and catalog projections from the single `SlashCommandCatalog` plus panel rows. Stored in `HarborUiState.CommandPalette`; the CellForge `CommandPaletteView` only paints, measures, syncs the viewport and forwards keys, and CLI adapters supply panel-row items and route semantic actions through `ITuiCommandSurface`/`ICommandPorts`. |
| `Streaming/` | `StreamingController`, `StreamingUiState` / `StreamingMsg` / `StreamingReducer`, `ToolCardStream` (tool/task/read-group state machine), `ToolCallCardState` / `ToolCallInfo` / `ToolResultBody`, `TaskCardState`, `ReadGroupState`, `ToolArgsShaper`, `ToolDiffExtractor`, `SubAgentCardTracker` / `SubAgentEventFeed` / `SubAgentCardViewState` and `AgentEventAdaptationState` - renderer-neutral streaming state, task child-run tallies/transcript, read-group coalescing/collapse rules, sub-agent entries/feed maps and agent-event child/foreign gates. Published as `HarborUiState.Streaming` through `HarborAppMsg.Streaming`; the CellForge bridge, dispatcher, tracker and blocks keep only event subscription, timeline blocks, clocks, paint, hit-testing and image/kitty hand-off. |
| `Strings/` | `UiStrings`, `UiStringsCatalog` and their neutral/Russian resources - the product string catalogue and DI singleton. |
| `Shell/` | `ShellUiState` / `ShellMsg` / `ShellReducer` (sidebar mode/collapse/config, resize previews, focus/search/query/selection, inline rename/delete arming, hint and active rail icon, viewport and clock-bucket inputs), `ShellRowProjection` / `ShellProjectionCache` (cached sidebar/header row snapshots keyed by revision, geometry, settings, clock bucket and session/tab inputs), `SideBarState` / `SideBarProjection` / `SideBarProjectionCache`, `McpServerState`/`McpServerStatus` and the `ShellSidebarState`/`ShellHeaderState`/`ShellSessionRow`/`ShellPanelRow`/`ShellSidebarHit` row models. Stored in `HarborUiState.Shell`; CellForge paints and hit-tests the projected rows through `ShellSidebarLayout` and keeps only layout geometry. |
| `Welcome/` | `WelcomeUiState` / `WelcomeMsg` / `WelcomeReducer` (resolved scene, backdrop/effects/transition choices, hints, splash lifecycle, first-run/welcome-back history), `WelcomeSceneCatalog` / `WelcomeScenePicker` (six-scene metadata, mascot mapping, pinned/mascot/auto scene resolution), `WelcomeController` (settings apply, scene resolution and `lastWelcomeScene` persistence signal over the shared store), `WelcomeProjection` / `WelcomeProjectionCache` (stage activation, animation cadence, Kitty ownership, leave/handoff and the `WelcomeInputProjection` card text/model/hints/focus/visibility; single-slot cache keyed by state, revision, geometry, composer, clock bucket and renderer flags) and `WelcomeTransitionTiming`/`WelcomeTransitionPlan` (600-900 ms clamp, reduced-motion static swap and enabled switch). Stored in `HarborUiState.Welcome`; CellForge keeps the scene DSL/parser, painters, Raster/Kitty drawing, animation clocks and transition crossfade effect. |
| `State/` | `HarborUiState` (`Ui` framework shell + `Workspace` Harbor workspace + `Chat` domain + `ProviderAuth`/`Onboarding`/`Composer`/`Shell`/`ModelPicker`/`CommandPalette`/`Welcome`/`Panels`/`Approval`/`Streaming`/`Overlays`/`Toasts`/`ContextBreakdown`/`ImageViewer`/`FilePicker`/`SetupChecklist`/`WhichKey`/`Dialog`/`Interaction` slices), `HarborWorkspaceState`, `ChatDomainState`, `HarborAppMsg` (+ chat/auth/composer/shell/model-picker/palette/welcome/panels/approval/streaming/dialog/interaction/overlay/toast/context-breakdown/image-viewer/file-picker/setup-checklist/which-key arms), `HarborAppReducer`, `HarborChatReducer`, `HarborEffect`, `HarborEffectHost`, `HarborUiStore`, `ApprovalUiState`/`ApprovalReducer` (gates, pending queue, reasons, always patterns, stage machines), `DialogUiState`/`DialogReducer`/`DialogTextBuffer`, `InteractionUiState`/`InteractionReducer`, `PermissionPresentation`/`PermissionMiniLine`, `ChatKeyMap`, `InputModel`, `StatusBarText`, `ShellStatus`, `AgentReducer`, `SessionReducer`, `TabStripReducer`, `MarkupReducer`, `DiffPreview`, `HunkVirtualizer`, `ToolCallState`/`ToolCallStateExtensions`, and the session/tool/file-tree/PR state records moved from `Harbor.Ui.Framework.State` in ADR-088 F5b/F5d (tool-call vocabulary moved from `Harbor.Ui.Framework.Abstractions` in F7). |
| `Panels/` | `IPanelRegistry`/`PanelRegistry`/`PanelRegistryView`, `IPanelProvider`/`PanelProviderBase`/`IPanelRowProvider`, `PanelContext`, `PanelServices`, `ITuiPanelPlugin`, `IPanelSessionGateway`, `IFileTreeLoader`, `IPanelDataGateway`, `PanelDataDocuments`, `HelpKeymap`, `HarborPanelCatalog`, `PanelArbiter`, `PanelMetadata`, `PanelRowCatalog`, `PanelView` (`PanelLine`/`PanelSpan`/`PanelLineKind`), `PanelWidgetDecoders` and the moved builtin providers under `Providers/`. `CellForgePanelAdapter` paints the styled rows; `HarborFileTreePanel` and the other providers read state and the panel-data gateway only. The generic `TuiPanel`/`TuiPanelPlacement`/`TuiPanelState` layout vocabulary stays in `Harbor.Ui.Framework.State/Panels`. |
| `Services/` | `UiStringsRegistration.AddUiStrings`, `FileTreeLoader`, `GitService`, `GitSessionInfo` and `SessionStatusTracker` - string registration, git status projection, session status projection and the workspace-local `FileTreeLoader` fallback used only when the panel-data role answers `UNSUPPORTED`. |
| `Settings/` | `UiSettings`, `SettingsCatalog`, `SettingsController`, `SettingsUiState` and the `IClientPreferencesStore` port - persisted UI preferences, settings categories/rows, staged validation and dialog state; `ShellChromeConfig`/`ShellChromeLayout`, `PanelShortcuts` and the `MascotMode`/`MascotQuipMode` preference enums moved with them. The CellForge `SettingsWindow` paints and hit-tests this state; the CLI composition root implements `IClientPreferencesStore` over `IConfigStore`. |
| `Overlays/` | `OverlayRegistry`/`OverlayDescriptor`/`OverlayUiState`/`OverlayReducer` (single overlay seat registry, ordering, modality, focus and close-on-Escape stack semantics); `ToastUiState`/`ToastMsg`/`ToastReducer` (visible strip, pending backlog, TTL tick, kind/id/dismiss); `ContextBreakdownUiState`/`ContextBreakdownData`; `ImageViewerUiState`/`ImageViewerReducer`; `FilePickerItem`/`FilePickerCatalog`/`FilePickerUiState`/`FilePickerReducer`/`FilePickerController` (catalog parse, filter, selection, scroll, preview clip and commit); `SetupChecklistUiState`/`SetupChecklistController` (completion map, first-run gate and in-place model refresh); `WhichKeyUiState`/`WhichKeyContext`/`LeaderEntry`/`WhichKeyReducer`; `LeaderKeyUiState`/`LeaderKeyReducer` (leader arm/resolve window and staged message) alongside the palette/plugin/provider/session/worktree-jump models. CellForge overlays paint, hit-test and forward keys; CLI `ReplFilePickerController`, `ReplContextBreakdownController` and `SetupChecklistController` are thin adapters. |
| `Projection/` | `IUiProjector`, `DefaultUiProjector`, `IUiViewport`, `UiScreenModel` record hierarchy, `UiRenderedLine`, `StyledSpan`, `StatusProjector`, `StatusBarFacts`, `StatusSegmentOrdering`, `ChatStreamingPresenter`, `PanelRows`, `PanelExtractors`, `PanelDescriptorRegistry`, `SubagentsModel`, `SetupChecklistModel`, `SkillFreshnessModel` and their supporting records - the Harbor-specific projection layer moved from `Harbor.Ui.Framework.Projection` by ADR-088 F3. |
| `Sessions/` | `SessionFactory`, `SessionSwitcher`, `SessionLifecycleService`, `SessionLifecycleScope`, `SessionManager`, `SessionEventRouter`, `SessionGitTracker`, `SessionStatusService`, `SessionOptionalFactories`, `SessionContext`, `SessionLog`, `IChatViewBinder`, `ISessionManager`, `ISessionLifecycle`, `ISessionQueries` and `ISessionStatusTracker` - the full harbor session orchestration cluster. |
| `SessionPicker/` | `SessionPickerUiState`, `SessionPickerController`, `ISessionPickerActions`, `SessionPickerEntry`/`SessionPickerStatus`/`SessionPickerRow`/`SessionPickerFormat` and `SessionRowProjection` - app-owned session-picker visibility, search, scope, groups, selection, scroll, preview, inline rename, delete confirm, pins, loading/error states and session-list projection. The controller lists/loads/renames/deletes sessions over `IHarborSessionClient` and publishes `SyncSessions`/`CloseTab` into the shared `HarborUiStore`; the CellForge `SessionPickerOverlay` only paints, hit-tests and forwards keys. |
| `ViewModels/` | `ChatLineViewModel`, `ChatViewModelBase` (+ gestures), `DiffViewModelBase`, `SessionItemViewModel`, `TokenUsageViewModel`, `ToolCallViewModel`, `ToolCallProjection`, `StatusMappers`, `CostAnimator` - Harbor view-models moved from `Harbor.Ui.Framework.ViewModels` in ADR-088 F4. |

## Public API

- `SlashCommandCatalog.All`, `.Invocations`, `.Find(text)`, `.Require(text)`,
  `.ForSurface(CommandSurface)` and the `.SlashCommands`/`.PaletteCommands` views,
  plus `SlashCommandDefinition` (name, aliases, title, description, scope,
  surface, group, shortcut, argument suggestions, provenance), `CommandSource`
  and `CommandSourceLabels`.
- `CommandContext`, `ICommandPorts`, `IHarborCommand`, `SlashCommandOutcome` and
  the renderer-neutral `Handlers/*` commands dispatch through the UI store and
  host ports; TUI-only commands register through the CLI's TUI adapter seam.
- `ICommonConfigModelRefReader.ReadModelRefAsync(CancellationToken)` returns
  `Task<Maybe<ModelRef>>`.
- `ISessionForker.ForkAsync(sessionId, upToMessageId, title, ct)` returns
  `Task<Result<SessionForked>>`.
- `IWorkspaceCommands` and `OverlayIds` describe workspace actions and builtin
  overlay identifiers.
- `UiStrings` provides the static catalogue forwarder; `UiStringsCatalog`
  implements `IUiStrings` and resolves locales without process mutation.
- `UiStringsRegistration.AddUiStrings(IServiceCollection)` registers the
  catalogue singleton.
- `OverlayRegistry.All`/`Get`, `OverlayDescriptor` and `OverlayUiState`/`OverlayReducer` own the single overlay registry/ordering/focus/modal contract; `HarborUiState.Overlays` folds through `HarborAppMsg.Overlay`.
- `ToastUiState`/`ToastReducer`, `ContextBreakdownUiState`/`ContextBreakdownReducer`, `ImageViewerUiState`/`ImageViewerReducer`, `FilePickerUiState`/`FilePickerReducer`/`FilePickerController`/`FilePickerCatalog`, `SetupChecklistUiState`/`SetupChecklistController`/`SetupChecklistReducer`, `WhichKeyUiState`/`WhichKeyReducer` and `LeaderKeyUiState`/`LeaderKeyReducer` own the non-dialog overlay semantic state, queue/lifetime, file picker filtering/selection/preview and key-chord machines; CellForge widgets keep paint, geometry and key forwarding only.
- `SystemCommandProvider.Defaults` projects the builtin system-command rows.
- `PluginPanelModel`, `ProviderPanelModel`, `SessionListSearchModel`,
  `SessionSidebarState`, `SessionTreePanelModel`, `WorktreeJumpPaletteModel` and
  `WorktreeJumpSeeder` own the Harbor palette, picker, sidebar and worktree-jump
  state and filtering.
- `FileTreeLoader`, `GitService`, `GitSessionInfo` and `SessionStatusTracker`
  own Harbor file-tree demand loading, git status mapping, session git info and
  session status projection.
- `ProviderAuthUiState`, `ProviderAuthController`, `ProviderAuthSecretBuffer`, `OnboardingUiState`, `OnboardingController` and their reducers own provider auth and onboarding state with masked key summaries only; raw keys stay in the host buffer and travel solely on the `IHarborSettingsClient` save call.
- `ComposerUiState`, `ComposerMsg`, `ComposerReducer`, `ComposerStateController`, `PromptBuffer`, `PromptHistoryState`, `DictationUiState`, `PromptSubmitPolicy` and `SessionPromptHistoryController` own the
  renderer-neutral composer/prompt state, editing engine, history/queue/vim/dictation transitions and
  submit classification over the shared `HarborUiStore`; dictation transitions emit
  `HarborEffect.StartDictation`/`StopDictation` and the cell renderer keeps only TUI key routing
  and painting (`ComposerController` adapter, `PromptRenderer`, `PromptViewport`, `VimComposerMode`).
- `StreamingController`, `ToolCardStream`, `StreamingUiState`, `StreamingReducer`, `ToolCallCardState`, `ReadGroupState`, `TaskCardState`, `SubAgentCardTracker`, `SubAgentEventFeed`, `SubAgentCardViewState` and `AgentEventAdaptationState` own the renderer-neutral streaming slice (`HarborUiState.Streaming`), tool/task/read-group coalescing, sub-agent child tracking and agent-event adaptation gates; CellForge keeps timeline binding, clocks, paint and key/click routing.
- `HarborUiState` (`Ui` + `Workspace` + `Chat` + `ProviderAuth` + `Onboarding`), `HarborWorkspaceState`, `HarborAppMsg`, `HarborEffect`, `HarborUiStore` and `HarborAppReducer`/`HarborChatReducer` own Harbor's concrete TEA state, reducers and effects; `HarborEffectHost` executes effects over `HarborUiStore`.
- `PanelRegistry`, `IPanelProvider`, `PanelContext`, `PanelServices`, `IPanelDataGateway` and `ITuiPanelPlugin` own the Harbor panel contracts; `HarborPanelCatalog`, `PanelArbiter`, `PanelMetadata`, `PanelRowCatalog`, `PanelView`/`PanelLine` and `PanelWidgetDecoders` own builtin registration, metadata, rows and decoders.
- `PanelsUiState`/`PanelsMsg`/`PanelsReducer` own builtin panel view state in `HarborUiState.Panels`; `PanelDataController` (exposed as `HarborClientHost.PanelData`) serves typed panel documents and file-tree loads over `IHarborPanelDataClient`/`IPanelDataGateway` with `PanelDataDocuments` AOT-safe parsing.
- `IUiProjector.Project(HarborUiState, long revision = 0)` / `DefaultUiProjector`, `IUiViewport`,
  `UiScreenModel` and the `Harbor.Ui.App.Projection` records own the
  renderer-agnostic projection of `HarborUiState` into screen, status, panel and
  streaming-presentation models.
- `SessionFactory`, `SessionSwitcher`, `SessionLifecycleService`,
  `SessionLifecycleScope`, `SessionManager`, `SessionEventRouter`,
  `SessionGitTracker`, `SessionStatusService`, `SessionOptionalFactories`,
  `SessionContext`, `IChatViewBinder`, `ISessionManager`, `ISessionLifecycle`,
  `ISessionQueries` and `ISessionStatusTracker` orchestrate Harbor sessions
  over `Harbor.Abstractions` and the generic UI framework contracts.
- `ChatLineViewModel`, `ChatViewModelBase`, `DiffViewModelBase`,
  `SessionItemViewModel`, `TokenUsageViewModel`, `ToolCallViewModel`,
  `ToolCallProjection`, `StatusMappers` and `CostAnimator` own the Harbor
  chat/session/tool/status/diff-base view-model projections.
- `UiSettings`, `SettingsCatalog`, `SettingsController`, `SettingsUiState` and
  `IClientPreferencesStore` own persisted UI preferences, validation, wire
  parsing and dialog state; `SettingsCommand` opens the settings window through
  `ICommandPorts`.
- `SessionPickerUiState`, `SessionPickerController`, `ISessionPickerActions`,
  `SessionPickerEntry`, `SessionRowProjection` and the session-picker formats
  own picker state and session-list projection over `IHarborSessionClient`;
  `SessionsCommand` opens the picker through `ICommandPorts`.
- `ModelPickerUiState`, `ModelPickerReducer`, `ModelPickerKeyRouter` and
  `ModelPickerController` own the unified model picker's slice in
  `HarborUiState.ModelPicker`, catalog loading through `IHarborCatalogClient`,
  host-port selection application and key routing; `ModelCommand` opens it
  through `ICommandPorts` and the CLI adapter keeps the fallback palette path.
- `ShellUiState`, `ShellReducer`, `ShellRowProjection` and
  `ShellProjectionCache` own shell chrome semantics, cached sidebar/header row
  projections and the viewport/clock/settings cache key; `SideBarProjection`
  and `SideBarProjectionCache` own the context-sidebar projection.
- `WelcomeUiState`, `WelcomeReducer`, `WelcomeSceneCatalog`,
  `WelcomeScenePicker`, `WelcomeController`, `WelcomeProjection`,
  `WelcomeProjectionCache` and `WelcomeTransitionTiming` own welcome scene
  choice/resolution, settings/lifecycle state, first-run/welcome-back history,
  the cached stage/input projection and the reveal timing plan; CellForge keeps
  only the welcome DSL/painters, Raster/Kitty drawing and transition crossfade
  effect.
- `CommandPaletteUiState`, `CommandPaletteMsg`, `CommandPaletteReducer`, `CommandPaletteKeyRouter` and
  `CommandPaletteController` own the command palette slice in `HarborUiState.CommandPalette`,
  catalog projections from `SlashCommandCatalog`/`SystemCommandProvider`, viewport/scroll
  state and staged commit/input effects; `CommandPaletteCatalog`, `PaletteIconMap` and
  `KeybindingsCatalog` own the renderer-neutral palette and keybinding catalogs, and
  `ICommandPaletteActionPort` routes semantic commits into the host adapter.
- `HarborClientHost` owns the client role facade, connection lifecycle, one
  event subscription/resume cursor and the renderer-facing event bus;
  `ConnectionController`, `RunController`, `SessionController`,
  `InteractionController`, `QueueController` and `EventProjector` expose the
  connection, run, session/paging/hydration, approval/question, steering and
  event-projection behavior over `IHarborClient` roles. `AddHarborClientHost`
  registers the host in DI.

## Wiring

`Harbor.Hosting` registers `AddUiStrings()`, the session cluster and the
file-tree/git services, then `Registration.AddHarborClient()` registers the
shared `HarborClientHost`/store/preferences composition. `Harbor.App.Cli`
builds both the full local host and the thin attach host through that shared
client composition: local mode uses `InProcessHarborClient` (or the remote pair
in `ipc-client` mode), attach uses `IpcHarborClient` wrapped in
`ReconnectingHarborClient` and shares its store with the CellForge runner;
`Harbor.Tui.CellForge`, `Harbor.Tui.CellForge.Host`,
`Harbor.Tui.CellForge.UiDebug` (through CellForge) and the tests reference this
project. No environment variable or `HARBOR_TUI` value activates the project
itself; `HARBOR_LOCALE` selects the UI locale used by `UiStrings`.

## Usage

```csharp
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.State;

IHarborClient client = services.GetRequiredService<IHarborClient>();
var host = new HarborClientHost(client, HarborAppReducer.CreateStore());
host.Sessions.SetActiveSession(session);
using IDisposable feed = host.Subscribe((evt, ct) => renderer.AcceptAsync(evt, ct));
await host.Connection.ConnectWithRetryAsync(ct);
await host.Run.PromptAsync("hello", ct);
```

```csharp
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Strings;

SlashCommandDefinition? help = SlashCommandCatalog.Find("/help");
bool onSlash = help?.Allows(CommandSurface.Slash) ?? false;
bool interactiveOnly = help?.IsInteractiveOnly ?? false;
string title = UiStrings.Get("Settings_Title", "en");
```

## Dependencies

| Project | Why |
|---------|-----|
| `Harbor.Abstractions` | Agent, session, git, filesystem, permission and model contracts |
| `Harbor.DesignSystem` | `RgbColor` used by track styles and theme-aware projection models |
| `Harbor.Extensions` | Shared guard helpers |
| `Harbor.Ipc.Abstractions` | `IHarborClient` role contracts and wire events consumed by `HarborClientHost` and its controllers; concrete IPC implementations stay out |
| `Harbor.Ui.Framework.Abstractions` | `IUiStrings` and locale contracts |
| `Harbor.Ui.Framework.Services` | `PanelFuzzy` and `PaletteSelectController` used by the palette models |
| `Harbor.Ui.Framework.State` | Generic `UiStore<TState, TMsg, TEffect>`, reducer/effect contracts and `FrameworkUiState` |
| `Harbor.Ui.Framework.ViewModels` | Generic `StoreSubscriberViewModel<TState>` base used by the Harbor view-models (the `IStateSource<TState>` seam lives in `Harbor.Ui.Framework.State`) |
| `Harbor.Ui.Framework.Rendering` | `LineDiff` and `UnifiedDiffParser` used by `DiffViewModelBase` |

| Package | Why |
|---------|-----|
| `CommunityToolkit.Mvvm` | `ObservableObject` and source generators for the Harbor view-models |
| `CSharpFunctionalExtensions` | `Result` and `Maybe` |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | `IServiceCollection` registration |
| `Microsoft.Extensions.Logging.Abstractions` | `ILogger` contracts |

Referenced by: `Harbor.Hosting`, `Harbor.App.Cli`, `Harbor.Tui.CellForge`,
`Harbor.Ui.App.Tests`, `Harbor.Tui.Tests`, `Harbor.Tui.CellForge.Tests`,
`Harbor.TestKit.Tui`, `Harbor.App.Cli.Tests` and `Harbor.Architecture.Tests`.

## Known limitations

- Non-packable product layer: not a reusable NuGet package and not shipped to
  external consumers.
- Harbor view-model types moved here in ADR-088 F4; the remaining generic
  `Harbor.Ui.Framework.ViewModels` base and the generic TEA engine in
  `Harbor.Ui.Framework.State` stay there.
- Harbor state, reducers, effects, `QuestionFormState` and panel contracts moved
  here in ADR-088 F5b; F5d wires the generic `FrameworkUiState` shell (including
  panel runtime state) into `HarborUiState.Ui` and splits Harbor workspace data
  (prompt/focus, cursors, directories, file trees, expanded nodes and PR comments)
  into `HarborWorkspaceState`.
- Generic framework tests live in `tests/Harbor.Ui.Framework.Tests`; this
  product layer's tests live in the split `tests/Harbor.Ui.App.Tests`.
- The projection layer moved here in ADR-088 F3; the separate
  `Harbor.Ui.Framework.Projection` project is gone and `RgbColor` keeps its
  historical `Harbor.Ui.Framework.Projection` namespace inside `Harbor.DesignSystem`.
- ADR-088 S6 moved the client host, controllers, event projection, history
  pager, hydration, cost alert and turn-change formatting here and deleted the
  old attach agent/store/event-bus shims. ADR-088 Phase 4 B1-B2 removed the
  remaining temporary `HarborClientHostAgent`/`HarborClientHostSessionStore`
  adapters: the CellForge host dispatches the full slash catalog through its
  explicit ports and the shared `Registration.AddHarborClient` composition;
  the thin attach host uses only the `IHarborClient` role surface.
- ADR-088 S7 moved composer/prompt state, prompt buffer/history, dictation
  state, submit classification and session prompt-history binding here into
  `Harbor.Ui.App/Composer`. The CellForge `ComposerController` owns no state
  and forwards keys/semantic edits; `PromptRenderer`, `PromptViewport` and
  `VimComposerMode` stay TUI paint/key-routing adapters. The CLI keeps the
  `SessionPromptHistory` infrastructure-store adapter and `PromptPipeline`
  host wiring.
- ADR-088 S9 moved shell chrome semantics (`ShellUiState`, `ShellMsg`,
  `ShellReducer`), row projections/cache and the sidebar/shell snapshot models
  here. `ReplShellCoordinator` dispatches shell messages and applies resolved
  geometry only; `ShellSidebarLayout` paints/hit-tests cached plans; semantic
  coordinator fields are gone. S10-S14 remain follow-ups.
