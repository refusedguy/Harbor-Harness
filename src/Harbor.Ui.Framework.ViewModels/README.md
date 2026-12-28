# Harbor.Ui.Framework.ViewModels

Generic view-model base and tooling for the Harbor UI Framework. Renderer-agnostic — Avalonia, WPF, MAUI, Blazor, CLI, and terminal hosts all consume these.

## Layer

**Presentation (framework view models).** Depends on `Harbor.Ui.Framework.Rendering` for the shared line-diff engine and on `Harbor.Ui.Framework.State` for `IStateSource<TState>`. Harbor-specific view-models live in `Harbor.Ui.App/ViewModels` after ADR-088 F4.

## What's in it

| Subfolder | Contents |
|-----------|----------|
| `ViewModels/` | `StoreSubscriberViewModel<TState>`, `DiffViewModel`, `SideBySideDiffViewModel`, `QueryHistory`, `CommandPalettePolicies`. |

## Public API summary

- **`StoreSubscriberViewModel<TState>`**: base class that subscribes to an `IStateSource<TState>` stream (the contract lives in `Harbor.Ui.Framework.State`), selects slices of `TState`, and applies changed values to properties. `OnStoreChanged`/`OnAfterSelectorsApplied` are the subscription hooks; `Select`/`ApplySelectors`/`ResetSelectors` are the protected selector API.
- **`DiffViewModel`**: unified diff view-model with `Before`, `After`, `ComputeDiff()`, `CopyAsync(copyToClipboard)`.
- **`SideBySideDiffViewModel`**: `ObservableCollection<DiffRowViewModel>` with per-row `BrushKey`. Named for its projection since #570 — the desktop `Harbor.Desktop.Abstractions.ViewModels.DiffViewModel` is a different surface, and both compute their diff with the shared `LineDiff` engine.
- **`QueryHistory`** and **`CommandPalettePolicies`**: prefix-scoped query history, invocation ranking, exact-query aliases and weighted scoring shared by desktop and terminal palettes.

Harbor chat/session/status/tool/cost view-models (`ChatLineViewModel`, `ChatViewModelBase`, `DiffViewModelBase`, `SessionItemViewModel`, `TokenUsageViewModel`, `ToolCallProjection`, `ToolCallViewModel`, `StatusMappers`, `CostAnimator`) moved to `src/Harbor.Ui.App/ViewModels/` in ADR-088 F4.

## Dependencies

| Package | Purpose |
|---------|---------|
| `Microsoft.Extensions.Logging.Abstractions` | Logging |
| `CommunityToolkit.Mvvm` | `ObservableObject`, source generators |

| Project | Purpose |
|---------|---------|
| `Harbor.Ui.Framework.Rendering` | `LineDiff` and `UnifiedDiffParser` for the diff view-models |
| `Harbor.Ui.Framework.State` | `IStateSource<TState>` contract consumed by `StoreSubscriberViewModel<TState>` |

## Tests

No dedicated test project. Validated by `tests/Harbor.Ui.Framework.Tests/` and app-level rendering tests.

## Build

```bash
dotnet build src/Harbor.Ui.Framework.ViewModels/Harbor.Ui.Framework.ViewModels.csproj
```

## Known limitations

- `StoreSubscriberViewModel<TState>` uses `IEqualityComparer<T>` for selector deduplication — incorrect comparers can cause missed updates or infinite loops.
- The state-source seam is generic; Harbor's concrete `HarborUiState`/`HarborUiStore` binding lives in `Harbor.Ui.App` after ADR-088 F5b.
