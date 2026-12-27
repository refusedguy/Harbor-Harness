# Harbor.Ui.App

The Harbor UI application layer for renderer-agnostic UI state, ports, commands,
strings and session orchestration. It is the home for Harbor product code that
must stay out of the reusable `Harbor.Ui.Framework` library (ADR-088).

## Layer

**Presentation** - the Harbor application row of the UI stack. It is
non-packable, AOT-compatible and references only Domain contracts plus generic
`Harbor.Ui.Framework.*` modules. It must not reference renderers, terminal or
GUI toolkits, Application, Hosting, storage, providers, tools or IPC
implementations.

## What's in it

| Subfolder | Contents |
|-----------|----------|
| `Commands/` | `SlashCommandCatalog`, `SlashCommandDefinition`, `CommandSource` and `CommandSourceLabels` - the canonical slash-command vocabulary and provenance labels. |
| `Configuration/` | `ICommonConfigModelRefReader` - read-only port over the one provider/model reference session bootstrap needs. |
| `Forking/` | `ISessionForker` and `SessionForked` - narrow port over the core session fork operation. |
| `Navigation/` | `IWorkspaceCommands` and `OverlayIds` - Harbor workspace command and overlay identifier contracts. |
| `Strings/` | `UiStrings`, `UiStringsCatalog` and their neutral/Russian resources - the product string catalogue and DI singleton. |
| `Services/` | `UiStringsRegistration.AddUiStrings` - composition-root registration for `IUiStrings`. |
| `Overlays/` | `SystemCommandProvider` and `SystemCommandDef` - the builtin system-command palette rows. |
| `Sessions/` | `SessionFactory`, `SessionSwitcher`, `SessionLifecycleService`, `SessionLifecycleScope` and `SessionManager` - the port-consuming session orchestration cluster. |

## Public API

- `SlashCommandCatalog.All`, `.Invocations` and `.Find(text)`, plus
  `SlashCommandDefinition` and `CommandSource`.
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
- `SystemCommandProvider.Defaults` projects the builtin system-command rows.
- `SessionFactory`, `SessionSwitcher`, `SessionLifecycleService`,
  `SessionLifecycleScope` and `SessionManager` orchestrate sessions over
  `Harbor.Abstractions` and the generic UI framework contracts.

## Wiring

`Harbor.Hosting` registers `AddUiStrings()` and the session/services types.
`Harbor.App.Cli`, `Harbor.Tui.CellForge` and the tests reference this project
directly. No environment variable or `HARBOR_TUI` value activates the project
itself; `HARBOR_LOCALE` selects the UI locale used by `UiStrings`.

## Usage

```csharp
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Strings;

SlashCommandDefinition? help = SlashCommandCatalog.Find("/help");
string title = UiStrings.Get("Settings_Title", "en");
```

## Dependencies

| Project | Why |
|---------|-----|
| `Harbor.Abstractions` | Agent, session and model contracts |
| `Harbor.Extensions` | `Ensure` guard helpers |
| `Harbor.Ui.Framework.Abstractions` | `IUiStrings` and locale contracts |
| `Harbor.Ui.Framework.Services` | `GitSessionInfo` shared session contract |
| `Harbor.Ui.Framework.Sessions` | Remaining session contracts and collaborators |
| `Harbor.Ui.Framework.State` | `UiStore` and panel contracts |

| Package | Why |
|---------|-----|
| `CSharpFunctionalExtensions` | `Result` and `Maybe` |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | `IServiceCollection` registration |
| `Microsoft.Extensions.Logging.Abstractions` | `ILogger` contracts |

Referenced by: `Harbor.Hosting`, `Harbor.App.Cli`, `Harbor.Tui.CellForge`,
`Harbor.Ui.Framework.Tests`, `Harbor.Tui.CellForge.Tests`,
`Harbor.App.Cli.Tests` and `Harbor.Architecture.Tests`.

## Known limitations

- Non-packable product layer: not a reusable NuGet package and not shipped to
  external consumers.
- `Sessions/` currently holds only the port-consuming cluster; the rest of
  `Harbor.Ui.Framework.Sessions` moves here in ADR-088 F2.
- `SlashCommandCatalog` remains the single command registry until the ADR-088
  S1 metadata registry unifies help and palette surfaces.
