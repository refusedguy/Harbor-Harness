# Harbor Desktop (Avalonia) — quarantined in contrib

This directory holds the Avalonia desktop app and the desktop projects that left the main
product solution in Wave 1:

- `apps/Harbor.App.Avalonia` — the cross-platform Avalonia desktop GUI.
- `src/Harbor.Desktop.Abstractions` — the remaining desktop-only models and messages.
- `src/Harbor.Desktop.ViewModels` — the desktop-only view-models.
- `src/Harbor.Desktop.Shared` — desktop locator/services helpers.
- `src/Harbor.Desktop.Animations` — empty after the animation types moved into main `Harbor.DesignSystem`.
- `tests/Harbor.App.Avalonia.Tests` — Avalonia unit tests.
- `tests/Harbor.E2E.App.Avalonia` — headless Avalonia E2E tests and shard plan.

These projects are **not built, tested or shipped by CI**. `Harbor.slnx` does not reference them
and no main `src/` or `apps/` project references them. They stay in the repository for history
and manual experiments only. `Harbor.Samples.slnx` points at their new paths but is not built by CI.

## Shared types that moved into the main product

The eviction kept the main solution compiling by moving types that product code still needs:

- Config contracts `CommonConfig`, `AppConfigBase`, `CompositeConfig<T>`, `IAppConfigStore<T>` and
  `ICommonConfigStore` moved to `src/Harbor.PolicyConfig/Configuration/` under
  `Harbor.Application.Configuration`.
- `CommandNameHumanizer` moved to `src/Harbor.Ui.Framework.Abstractions/Commands/` under
  `Harbor.Ui.Framework.Commands`.
- `ChatViewModelBase`, `DiffViewModelBase` and the unified `DiffViewModel` moved to
  `src/Harbor.Ui.Framework.ViewModels/ViewModels/` under `Harbor.Ui.Framework.ViewModels`.
- `AnimationTokens`, `AnimationDurations`, `EasingFunctions` and the transition records moved to
  `src/Harbor.DesignSystem/DesignSystem/Animations/` under `Harbor.DesignSystem.Animations`.

The moved projects reference those main projects with `../../../../src/...` paths from
`contrib/desktop-avalonia/apps` and `contrib/desktop-avalonia/tests`, and `../../src/...` for
sibling desktop projects.

## Build note

There is no CI build for this tree. To try building it locally, restore/build the moved projects
individually; they are not rows of `Harbor.slnx`. The Avalonia tests are TUnit executables, not
`dotnet test` projects.

## Contrast and accessibility gates

The two Avalonia-only documentation gates still run and now point here:

- `tools/check-contrast.py` reads `contrib/desktop-avalonia/apps/Harbor.App.Avalonia/Themes/Dark.axaml`
  and `Light.axaml`.
- `tools/check-accessible-names.py` reads `contrib/desktop-avalonia/apps/Harbor.App.Avalonia/Views`
  and ratchets against `tools/accessible-names-baseline.txt`.

Keep those paths in mind if this tree is archived or moved to a separate repository.

## Known follow-ups

- Remove the desktop-only rows from `tools/coverage-registry.txt`; that file belongs to a
  different owner stream.
- Regenerate `tools/test-dup-baseline.json` metrics/groups and `docs/SEAM_GRAPH.md` after the
  eviction (CI gates compare them mechanically).
- The architecture suite still contains a few rules that deliberately do not police `contrib/`;
  the evicted desktop projects are no longer protected by the layer matrix.
