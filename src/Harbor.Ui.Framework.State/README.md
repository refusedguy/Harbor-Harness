# Harbor.Ui.Framework.State

TEA (The Elm Architecture) state machine and panel system for the Harbor UI Framework — generic `UiStore<TState, TMsg, TEffect>`, reducer contracts, `FrameworkUiState`, plus the Harbor `UiState`/`AppMsg`/`ChatAppMsg`, `AppReducer`/`ChatAppReducer`, `TuiEffect`, and the panel registry until ADR-088 F5b moves the Harbor state to `Harbor.Ui.App`.

The root state is split by concern into two typed parts with **no flat forwarding
surface** (#33/T4, #364):

| Part | Type | Owns |
|------|------|------|
| `UiState.Ui` | `TerminalUiState` | input, focus, scroll, viewport, panels, quit — zero chat/AI concerns |
| `UiState.Chat` | `ChatDomainState` | transcript, streaming buffers, agent lifecycle, costs, sessions |

Read `state.Ui.Input` / `state.Chat.Cost` directly; there is no `state.Input` /
`state.Cost` shortcut. No `ImmutableDictionary<string, object?>` extension bag
exists (it was rejected for boxing + IL2xxx under NativeAOT) — extension is typed
composition only.

## Layer

**Presentation (framework state).** Innermost UI Framework project after Abstractions. Depends on `Harbor.Ui.Framework.Abstractions`, `Harbor.Ui.Framework.Rendering`, `Harbor.Ui.Framework.ViewModels` (for `IStateSource<TState>`), and `Harbor.Extensions`; the surviving Harbor state files still bind `Harbor.Abstractions` until ADR-088 F5b moves them out.

## What's in it

| Subfolder / File | Purpose |
|------------------|---------|
| `State/UiStore.cs` | Generic Elm-style store `UiStore<TState, TMsg, TEffect>` implementing `IStateSource<TState>`: immutable snapshot, store-owned revision, CAS dispatch with a no-op reference short-circuit, `Changed` event carrying revision and stale-drop guard, subscriber isolation, damage ledger. |
| `State/IUiReducer.cs` | Generic `IUiReducer<TState, TMsg, TEffect>`, `IReducerPlugin<TState, TMsg, TEffect>`, `ReduceResult<TState, TEffect>`. |
| `State/IEffectRunner.cs` | Generic `IEffectRunner<in TEffect>`. |
| `State/FrameworkUiState.cs` | Minimal generic shell state: input, focus, viewports, panel layout and quit. |
| `State/UiState.cs` | Harbor aggregate record: the `Ui` + `Chat` composition and the fold helpers (`AddLine`, `SetLine`, `SetInput`, `SetFocus`, `SetScroll`, `ClearTranscript`). Revision lives in the store/event args, not on the state record. |
| `TerminalUiState.cs` / `ChatDomainState.cs` | The two typed parts of the Harbor composition. |
| `State/AppMsg.cs` | **Generic** message union: `KeyInput`, `InputText`, `Quit`, `Reset`, `Viewport`, `HistoryMeasured`, `ScrollResetToTail`, `ScrollClamp`, `TogglePanel`, `FocusPanel`, `CyclePanelFocus`, `ResizePanel`, `SeedPanels`, `SetPanelCursor`, `SetPanelDirectory`. |
| `State/ChatAppMsg.cs` | **Harbor chat** arms (`AppMsg` subtype): `Agent`, `AgentStarted`, `AgentEnded`, `StatusChanged`, `AppendLine`, `HydrateSession`, `ConfigureRuntime`, `SyncSessions`. |
| `State/AppReducer.cs` | **Harbor** reducer composition over `UiState`/`AppMsg`: `Update(UiState, AppMsg, IReducerPlugin<UiState, AppMsg, TuiEffect>?)` + panel/scroll/input/focus helpers. |
| `State/ChatAppReducer.cs` | **Harbor chat** extension: `Reduce(UiState, AgentEvent)`, `Update(UiState, AppMsg)`, `ChatAppReducerPlugin` for `IReducerPlugin<UiState, AppMsg, TuiEffect>`, and `ChatUiReducer`/`CreateStore` for the generic store. |
| `State/TuiEffect.cs` | Harbor `TuiEffect` union and `TuiEffects.NoOp` helper; moves to `Harbor.Ui.App` as `HarborEffect` in ADR-088 F5b. |
| `SessionInfo.cs` | One immutable session entry: `SessionId`, `Title`, timestamps, `Status`, `IsSubagent`. |
| `Panels/` | `IPanelRegistry`, `PanelRegistry`, `IPanelProvider`, `TuiPanel`, `TuiPanelPlacement`, `TuiPanelState`, `PanelContext`, `ITuiPanelPlugin`. |
| `State/AsyncData.cs` | `AsyncData<T>` struct: `Idle`, `Loading`, `Success`, `Error`, `Refreshing`. |
| `State/AsyncFeed.cs` | `AsyncFeed<T>` — disposable async data source with `RefreshAsync`. |
| `State/ChatAction.cs` | `ChatAction` enum + `ChatCommands` slash commands + `FocusMode`. |
| `State/ChatKeyMap.cs` | `ChatKeyMap` — binds `UiKey` → `ChatAction`. |
| `State/InputModel.cs` | `InputModel` — text input state with history navigation. |
| `State/ShellStatus.cs` | `ShellStatus` — observable status bar model. |
| `State/StatusBarText.cs` | `StatusBarText` — the single token/cost formatting rule for the status bar (#488). |
| `State/TuiEffectHost.cs` | `TuiEffectHost` — `IEffectRunner<TuiEffect>` over the Harbor store. |
| `State/UiKey.cs` | `UiKeyCode`, `KeyModifierSet`, `UiKey` struct. |
| `State/ChunkedBuffer.cs` | `ChunkedBuffer` — immutable streaming text buffer with `Append`/`Materialize`. |
| `State/StreamingSync.cs` | `StreamingSync` — decides when to flush streaming text to the renderer. |

## Public API summary

- **`UiStore<TState, TMsg, TEffect>`**: implements `IStateSource<TState>`; `State`, `Revision`, `Dispatch(TMsg)`, `Changed` carrying `UiStoreChangedEventArgs<TState>` with `State`, `Revision`, `IsStale(lastAppliedRevision)`, and `StateChanged` for the generic source seam.
- **`IUiReducer` / `IReducerPlugin` / `ReduceResult` / `IEffectRunner<in TEffect>`**: generic reducer and effect contracts; the reducer may return the same state reference to short-circuit a no-op.
- **`FrameworkUiState`**: generic input/focus/scroll/viewport/panel/quit shell state.
- **`AppReducer.Update`**: Harbor reducer composition; the optional `IReducerPlugin<UiState, AppMsg, TuiEffect>` argument is the extension point (claim → generic → plugin post-fold).
- **`ChatAppReducer.Update` / `ChatUiReducer` / `CreateStore`**: composed Harbor reducer and store factory.
- **`ChatDomainState.SessionStatus`**: the domain status, decided on the transition that establishes it and read by the projection afterwards (#687).
- **`PanelRegistry`**: `Register`, `Unregister`, `GetVisible`, `GetVisibleByPlacement`, `GetState`, `GetSize`, `SetSize`, `Toggle`, `Focus`, `CycleFocus`.
- **`IPanelProvider`**: `Id`, `Title`, `DefaultPlacement`, `DefaultSize`, `Build(ctx)`, `OnKey`.
- **`AsyncFeed<T>` / `AsyncData<T>`**: async data primitives with status tracking.
- **`ChatKeyMap`**: `Resolve(UiKey) → ChatAction`, `Get(ChatAction) → Entry`.
- **`ChunkedBuffer`**: immutable streaming buffer for progressive text rendering.

## Dependencies

| Package | Purpose |
|---------|---------|
| `Microsoft.Extensions.Logging.Abstractions` | Logging |
| `CommunityToolkit.Mvvm` | `ObservableValidator` / `ObservableObject` |
| `CSharpFunctionalExtensions` | `Result` types |

| Project | Purpose |
|---------|---------|
| `Harbor.Abstractions` | Harbor state/effect types (`AgentEvent`, `SessionId`, etc.); drops when ADR-088 F5b moves those files. |
| `Harbor.Extensions` | `Ensure` guard helpers |
| `Harbor.Ui.Framework.Abstractions` | Contracts |
| `Harbor.Ui.Framework.Rendering` | `Rect` damage primitive and key vocabulary (`UiKeyDto`) via `KeyEventAdapter` |
| `Harbor.Ui.Framework.ViewModels` | `IStateSource<TState>` implemented by `UiStore<TState, TMsg, TEffect>` |

## Tests

No dedicated test project. Validated by `tests/Harbor.Ui.Framework.Tests/`.

## Build

```bash
dotnet build src/Harbor.Ui.Framework.State/Harbor.Ui.Framework.State.csproj
```

## Known limitations

- The generic engine is reusable; Harbor files still living in this project (`UiState`, `AppMsg`, `ChatAppReducer`, `TuiEffect`, panels) move to `Harbor.Ui.App` in ADR-088 F5b.
- `PanelRegistry` does not persist panel sizes across app restarts.
