# Harbor.Ui.Framework.Abstractions

Generic contracts and abstractions for the Harbor UI Framework: diagnostics, shell chrome, navigation hosts, locale/string interfaces and the shared tool-call state vocabulary. Renderer-agnostic; desktop GUIs and terminal hosts both reference this project.

## Layer

**Domain (framework contracts).** Innermost UI Framework project — and the matrix places it in **Domain**, not with its `Ui.Framework.*` siblings, which is what lets generic ports sit below their consumers instead of beside them. Depends on `Harbor.Extensions` and `Microsoft.Extensions.Logging.Abstractions` only; the Harbor-specific ports, strings, slash commands and overlay ids live in `Harbor.Ui.App` (ADR-088 F1).

## What's in it

| Subfolder | Contents |
|-----------|----------|
| `Commands/` | `CommandNameHumanizer` — turns technical command identifiers into readable names for palettes and help surfaces. |
| `Diagnostics/` | `IDiagnosticsPanel`, `InMemoryDiagnosticsPanel`, `DiagnosticEntry`, `DiagnosticsPanelLoggerProvider` (ILoggerProvider that forwards logs into the panel), `LogLevelTag` + `LogRow`/`LogRowFormat` — the one table that spells the 4-char level mnemonic and the named row format that producers format and readers parse by rules rather than by character offset (issue #563). |
| `Navigation/` | `IContentHost` and `IShellChrome` — generic shell navigation and chrome ports. Harbor workspace commands and overlay ids live in `Harbor.Ui.App.Navigation`. |
| `Strings/` | `ILocaleService` and `IUiStrings` — generic locale and string-catalogue service contracts. The product catalogue (`UiStrings`, `UiStringsCatalog`, resources) lives in `Harbor.Ui.App.Strings`. |
| `ToolCallState.cs` | `ToolCallState` + `ToolCallStateExtensions.IsTerminal()` — the single tool-call lifecycle vocabulary (issue #567). |

## Public API summary

- **`DiagnosticsPanelLoggerProvider` / `DiagnosticsPanelLogger` : `ILoggerProvider` / `ILogger` — bridges `Microsoft.Extensions.Logging` into the diagnostics panel.
- **`LogLevelTag.For(LogLevel)` / `TryParse(string?, out LogLevel)`**: the single 4-character level mnemonic — `TRAC`, `DBUG`, `INFO`, `WARN`, `ERRO`, `CRIT`, `NONE`. The switch names every member and carries **no wildcard arm**, so adding a `LogLevel` member is a compile error here (CS8509, escalated by `TreatWarningsAsErrors`) and a value outside the enum throws instead of rendering a token.
- **`LogRow`** (`Timestamp`, `Level`, `Category`, `Message`) + **`LogRowFormat`**: the named row format, its two documented layouts (`Panel` — `HH:mm:ss.fff TAG cat msg`, local time; `File` — `HH:mm:ss.fff [TAG] [thread] cat: msg`, UTC time), and `LogRowFormat.TryParse` which reads either back **by rule, not by offset**.
- **`ToolCallState`**: `Pending`, `Running`, `Success`, `Error`, `Cancelled`, `TimedOut`. `IsTerminal()` classifies once instead of per call site.
- **`IContentHost` / `IShellChrome`**: generic navigation and shell-chrome contracts.
- **`ILocaleService` / `IUiStrings`**: minimal locale resolution and string lookup contracts.
- **`CommandNameHumanizer.Humanize(string?)`**: splits separators and case transitions into readable names.

## Dependencies

| Package | Purpose |
|---------|---------|
| `Microsoft.Extensions.Logging.Abstractions` | ILogger contracts |

| Project | Purpose |
|---------|---------|
| `Harbor.Extensions` | `Ensure` guard helpers |

## Tests

No dedicated test project. Validated by `tests/Harbor.Ui.Framework.Tests/` and app-level tests.

## Build

```bash
dotnet build src/Harbor.Ui.Framework.Abstractions/Harbor.Ui.Framework.Abstractions.csproj
```

## Known limitations

- `InMemoryDiagnosticsPanel` capacity is fixed at construction; no auto-resize.
- `LogRowFormat.TryParse` anchors a parsed clock to today because rendered rows carry no date.
- Product-specific commands, strings, configuration ports and overlay ids are deliberately absent; they live in `Harbor.Ui.App`.
