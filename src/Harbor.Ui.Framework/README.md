# Harbor.Ui.Framework

Meta-package that references all `Harbor.Ui.Framework.*` sub-modules. Produces no code of its own — consumers reference this single project to get the generic TEA/ELM UI framework (State, ViewModels, Services, Abstractions).

## Layer

**Presentation (framework meta-package).** Aggregator only; the real code lives in sibling projects.

## What's in it

| ProjectReference | Purpose |
|------------------|---------|
| `Harbor.Ui.Framework.Abstractions` | Generic contracts: diagnostics panel, shell chrome, navigation, locale/string interfaces, tool-call state |
| `Harbor.Ui.Framework.State` | Generic TEA state machine: `UiStore<TState, TMsg, TEffect>`, reducer/effect contracts, `FrameworkUiState`, keys, async/damage helpers and streaming buffers |
| `Harbor.Ui.Framework.Services` | Generic platform services: dispatcher, dialogs, theme, toast, file picker, overlays, select/fuzzy helpers |
| `Harbor.Ui.Framework.ViewModels` | Generic VM base (`StoreSubscriberViewModel<TState>`), diff VMs, query history, palette policies |

Harbor product UI code — commands, strings, overlay ids, palette models, file-tree/git/session services, session orchestration, the projection layer, Harbor view-models, state/reducers/effects and panel contracts — lives in `Harbor.Ui.App` (ADR-088 F1-F5b).

## Public API summary

None of its own. Exposes the combined public surface of the sub-modules listed above.

## Dependencies

Inherited from the sub-modules. See individual project READMEs for details.

## Tests

`tests/Harbor.Ui.Framework.Tests/` — integration tests for the framework surface.

## Build

```bash
dotnet build src/Harbor.Ui.Framework/Harbor.Ui.Framework.csproj
```

## Known limitations

- This is a pure aggregation project; adding/removing sub-modules requires updating the `.csproj` ProjectReferences and this README.
- All sub-modules share `InternalsVisibleTo` with the same set of app assemblies (`Avalonia`, `Wpf`, `Maui`, `Blazor`, `Cli`, terminal hosts).
