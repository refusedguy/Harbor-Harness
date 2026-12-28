# Harbor.Ui.Framework.State

Generic TEA (The Elm Architecture) engine for `Harbor.Ui.Framework`: the typed store `UiStore<TState, TMsg, TEffect>`, reducer and effect contracts, the generic `FrameworkUiState` shell, the generic `TuiPanel` layout vocabulary, generic key/async/damage helpers and streaming buffers. It is Harbor-domain-free; Harbor's concrete `HarborUiState`, `HarborAppMsg`, `HarborEffect`, reducers, effects host and panel provider/plugin/context contracts live in `Harbor.Ui.App` (`Harbor.Ui.App.State` and `Harbor.Ui.App.Panels`) after ADR-088 F5b/F5c.

## Layer

**Presentation (framework state).** Innermost UI Framework project after Abstractions. Depends on `Harbor.Ui.Framework.Rendering` (the `Rect` damage primitive) only; `IStateSource<TState>` lives here and `Harbor.Ui.Framework.ViewModels` depends on this module. It has no Harbor domain-assembly reference.

## What's in it

| Subfolder / File | Purpose |
|------------------|---------|
| `State/UiStore.cs` | Generic Elm-style store `UiStore<TState, TMsg, TEffect>` implementing `IStateSource<TState>`: immutable snapshot, store-owned revision, CAS dispatch with a no-op reference short-circuit, `Changed` event carrying revision and stale-drop guard, subscriber isolation, damage ledger. |
| `State/IStateSource.cs` | Generic `IStateSource<TState>` state-stream contract (`StateChanged`) implemented by `UiStore` and inherited by dispatcher adapters; view-models depend on it without reverse coupling. |
| `State/IUiReducer.cs` | Generic `IUiReducer<TState, TMsg, TEffect>`, `IReducerPlugin<TState, TMsg, TEffect>`, `ReduceResult<TState, TEffect>`. |
| `State/IEffectRunner.cs` | Generic `IEffectRunner<in TEffect>`. |
| `State/FrameworkUiState.cs` | Minimal generic shell state: input, focus, viewports, scroll helpers, panel layout/runtime state and quit. |
| `Panels/TuiPanel.cs` | Generic panel layout vocabulary: `TuiPanel`, `TuiPanelPlacement`, `TuiPanelState` and the resize clamp limits (`MinSize`/`MaxSize`); zero Harbor dependency. |
| `State/UiKey.cs` | `UiKeyCode`, `KeyModifierSet`, `KeyModifierSetGate` and the `UiKey` struct. |
| `State/UiDamageLedger.cs` | Addressable view/rect damage marks beside the snapshot. |
| `State/AsyncData.cs` / `State/AsyncFeed.cs` / `State/AsyncDataBinder.cs` | Generic async snapshot, disposable feed and view-model binder. |
| `ChunkedBuffer.cs` / `StreamingSync.cs` | Generic streaming text buffer and flush-sync helper. |

## Public API summary

- **`IStateSource<TState>`** / **`UiStore<TState, TMsg, TEffect>`**: the store implements the generic source seam; `State`, `Revision`, `Dispatch(TMsg)`, `Changed` carrying `UiStoreChangedEventArgs<TState>` with `State`, `Revision`, `IsStale(lastAppliedRevision)`, and `StateChanged` for the generic source seam.
- **`IUiReducer` / `IReducerPlugin` / `ReduceResult` / `IEffectRunner<in TEffect>`**: generic reducer and effect contracts; the reducer may return the same state reference to short-circuit a no-op.
- **`FrameworkUiState`**: generic input/focus/scroll/viewport/panel-order/state/size/quit shell state, with `DefaultViewport` and named-viewport scroll helpers (`ScrollOf`, `SetViewportLines`, `SetTotalLines`, `ResetScrollToTail`, `ClampScroll`, `SetScroll`, `ScrollPercent`).
- **`TuiPanel` / `TuiPanelPlacement` / `TuiPanelState`**: generic panel layout description, docking placement and visibility/focus state.
- **`UiKey`**: renderer-neutral key code, modifier set and gate.
- **`AsyncFeed<T>` / `AsyncData<T>`**: async data primitives with status tracking.
- **`ChunkedBuffer` / `StreamingSync`**: immutable streaming buffer and flush decision helper.

## Dependencies

| Package | Purpose |
|---------|---------|
| `Microsoft.Extensions.Logging.Abstractions` | Logging in `AsyncFeed<T>` |
| `CSharpFunctionalExtensions` | `Result` types in `AsyncData<T>` / `AsyncFeed<T>` |

| Project | Purpose |
|---------|---------|
| `Harbor.Ui.Framework.Rendering` | `Rect` damage primitive |

## Tests

No dedicated test project. Validated by `tests/Harbor.Ui.Framework.Tests/`.

## Build

```bash
dotnet build src/Harbor.Ui.Framework.State/Harbor.Ui.Framework.State.csproj
```

## Known limitations

- The generic engine and `TuiPanel` layout vocabulary are reusable; Harbor-specific state, reducers, effects and panel provider/plugin/context contracts moved to `Harbor.Ui.App` in ADR-088 F5b/F5c.
- `FrameworkUiState` is `HarborUiState.Ui` (ADR-088 F5d); Harbor's prompt/focus and panel-local workspace data live beside it in `HarborWorkspaceState` and the transcript in `ChatDomainState`; generic panel layout and runtime state stay in `FrameworkUiState`.
