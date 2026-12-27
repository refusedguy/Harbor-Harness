# Harbor.Ui.Framework

Generic meta-package for the Harbor UI Framework. It references the four generic sub-modules below (Abstractions, State, ViewModels, Services) and produces no code of its own. `Harbor.Ui.Framework.Rendering` is a separate packable leaf package.

## Layer

**Presentation (framework meta-package).** Aggregator only; the real code lives in sibling projects.

## What's in it

| ProjectReference | Purpose |
|------------------|---------|
| `Harbor.Ui.Framework.Abstractions` | Generic contracts: diagnostics panel, shell chrome, navigation, locale/string interfaces |
| `Harbor.Ui.Framework.State` | Generic TEA state machine: `UiStore<TState, TMsg, TEffect>`, reducer/effect contracts, `FrameworkUiState`, keys, async/damage helpers and streaming buffers |
| `Harbor.Ui.Framework.Services` | Generic platform services: dispatcher, dialogs, theme, toast, file picker, overlays, select/fuzzy helpers |
| `Harbor.Ui.Framework.ViewModels` | Generic VM base (`StoreSubscriberViewModel<TState>`), diff VMs, query history, palette policies |

Harbor product UI code — commands, strings, overlay ids, palette models, file-tree/git/session services, session orchestration, the projection layer, Harbor view-models, state/reducers/effects, tool-call lifecycle vocabulary and panel contracts — lives in `Harbor.Ui.App` (ADR-088 F1-F7).

## Wiring

This project is an aggregation root only: reference `Harbor.Ui.Framework` to bring the generic Abstractions, State, ViewModels and Services modules into a consumer. Add `Harbor.Ui.Framework.Rendering` explicitly when the consumer paints cells or streams markdown. None of the generic modules grant `InternalsVisibleTo` to desktop or legacy host assemblies; the only documented fast-path friend is the CellForge renderer pair on Rendering.

## Public API summary

None of its own. Exposes the combined public surface of the sub-modules listed above.

## Dependencies

Inherited from the sub-modules. See individual project READMEs for details.

## Tests

`tests/Harbor.Ui.Framework.Tests/` — renderer-independent generic framework tests (headless). `tests/Harbor.Ui.App.Tests/` — Harbor product UI layer tests.

## Build

```bash
dotnet build src/Harbor.Ui.Framework/Harbor.Ui.Framework.csproj
```

## Known limitations

- This is a pure aggregation project; adding/removing sub-modules requires updating the `.csproj` ProjectReferences and this README.
- The generic modules declare no `InternalsVisibleTo` friends; only `Harbor.Ui.Framework.Rendering` keeps its documented CellForge fast-path friends.
