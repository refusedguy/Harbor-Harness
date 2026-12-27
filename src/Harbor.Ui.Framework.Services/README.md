# Harbor.Ui.Framework.Services

Generic platform service contracts and controllers for the Harbor UI Framework — dispatcher, dialogs, theme, toast, file picker, overlays and pure palette selection helpers.

## Layer

**Presentation (framework services).** Depends on `Harbor.Ui.Framework.State` and `Harbor.Ui.Framework.ViewModels`. Harbor product services (file-tree loader, git status, session status, session orchestration) and Harbor palette models moved to `Harbor.Ui.App` in ADR-088 F2.

## What's in it

| Subfolder / File | Purpose |
|------------------|---------|
| `Overlays/OverlayController.cs` | `OverlayController` — manages overlay open/close/stack state. |
| `Palettes/PaletteSelectController.cs` | `PaletteSelectController` — pure select-list math (clamp/wrap, reveal window). |
| `Palettes/PanelFuzzy.cs` | `PanelFuzzy` — shared fuzzy scorer for panel models. |
| `Services/IDialogService.cs` | `IDialogService` — `ConfirmAsync`, `PromptAsync`, `AlertAsync`. |
| `Services/IDispatcherAdapter.cs` | `IDispatcherAdapter<TState>` — platform dispatcher (`Post`, `Invoke`, generic `Bind`/`Unbind` store) over `IStateSource<TState>`. |
| `Services/IFilePicker.cs` | `IFilePicker` — `PickFilesAsync`, `PickSaveFileAsync`, `PickFolderAsync`. |
| `Services/IOverlayStack.cs` | `IOverlayStack` — `Push`, `PopTop`, `Current`, `Stack`. |
| `Services/IThemeService.cs` | `IThemeService` — theme apply/toggle/dark/light/HDS variants. |
| `Services/IToastService.cs` | `IToastService` — `Show(message, kind)` with `ToastAdded` event. |
| `Services/Notification.cs` | `Notification` — severity + message value shared by inline alerts and toasts. |
| `Services/ToastPresentation.cs` | `ToastPresentations` — the one table that maps a `ToastKind` to a glyph and two theme resource keys (#1543). |

## Public API summary

- **`OverlayController`**: `Register(id, setter)`, `Open(id)`, `Close(id)`, `CloseTop()`, `HasOverlay`, `IsDisposed`, `Dispose()`. `Dispose` detaches from the singleton `IOverlayStack` (both `Changed` and `Popped`) — required because `IOverlayStack` outlives every renderer swap. After disposal the controller is inert: `Open`/`Register` throw `ObjectDisposedException`, `Close` no-ops, `CloseTop` returns `false`, and late stack events do not paint.
- **Platform services**: `IDialogService`, `IDispatcherAdapter`, `IFilePicker`, `IThemeService`, `IToastService`, `IOverlayStack` — all renderer-agnostic contracts.
- **`PaletteSelectController` / `PanelFuzzy`**: pure BCL selection and fuzzy-scoring helpers shared by palette hosts.
- **`ToastPresentations`**: `All` (the table), `For(kind)`, `Glyph(kind)`, `IconResourceKey(kind)`, `BrushResourceKey(kind)`. The rows hold theme resource KEYS, never brushes or geometries, so the XAML dictionaries stay the source of truth.

## Dependencies

| Package | Purpose |
|---------|---------|
| `CSharpFunctionalExtensions` | `Result` returned by `IThemeWatcher` |

| Project | Purpose |
|---------|---------|
| `Harbor.Ui.Framework.State` | Generic `UiStore<TState, TMsg, TEffect>` bound by `IDispatcherAdapter` |
| `Harbor.Ui.Framework.ViewModels` | `IStateSource<TState>` inherited by `IDispatcherAdapter<TState>` |

## Tests

No dedicated test project. Validated by `tests/Harbor.Ui.Framework.Tests/`, `tests/Harbor.Tui.Tests/` and app-level tests.

## Build

```bash
dotnet build src/Harbor.Ui.Framework.Services/Harbor.Ui.Framework.Services.csproj
```

## Known limitations

- `IDispatcherAdapter<TState>.Bind`/`Unbind` are generic over the store's message and effect types and inherit `IStateSource<TState>`; Harbor binds `IDispatcherAdapter<HarborUiState>`.
- Harbor file-tree, git, session-status and palette implementation types live in `Harbor.Ui.App` after ADR-088 F2.
