# Plugins

Write, install, package, and debug Harbor plugins. A plugin is a single
`.cs` file with a public class implementing a plugin interface. Drop it
in `~/.harbor/plugins/` for a user-global plugin, or
`<project>/.harbor/plugins/` for a project-local one, then restart
Harbor. No DLL. No project file. No build step.

The CLI process never compiles plugins. An out-of-process host compiles
Roslyn source and serves plugin tools over MCP. The CLI loads the host
automatically when it ships beside it. That split is deliberate: the
compiler stays out of the agent process, and a plugin that crashes its
host does not crash the session.

## The axes

A plugin implements one or more of the existing axes. No new axis exists
without a declaration in the axis registry and wiring in the host.

- Tool axis: contributes tools the model can call.
- Provider axis: contributes an LLM provider.
- Agent axis: contributes an agent definition.
- Panel axis: contributes a TUI panel through the panel registry.

The old TUI view seam is closed. The host dispatches it and collects
nothing, so a view registered through it is never painted. For a panel,
implement the panel plugin interface and register panels through the
panel registry. For a cell-level widget, build it in-tree in the
renderer that owns the layout. The plugin guide below shows both shapes.
The showcase plugins use the panel axis the same way.

## Lifecycle

Default since the out-of-process host: a plugin compiles at load, runs in
the host process, and stops when the host stops it. Compilation caches
by source hash, so an unchanged plugin loads from cache and an edited
one recompiles. The life of a plugin is define, run, stop, update:

1. Define: drop or edit the `.cs` file. Reload picks up the change.
2. Run: the host compiles, constructs the plugin with a parameterless
   constructor, and registers its tools, panels, and routes.
3. Stop: disable or remove the file. The host drops its registration.
4. Update: replace the file and reload. The cache key changes with the
   source.

Debugging compilation errors: the full compiler log lands under
`~/.harbor/logs/`. Read the first error, not the last. Most plugin
failures are a missing using or an assembly the loader does not
reference. A CS-source plugin can only use assemblies Harbor already
loads. For anything else, ship a DLL plugin through the host. See the
guide section on reading compilation errors below.

## Contract and compatibility

The plugin contract lives in the shared contracts assembly. A minimal
plugin implements the plugin interface, names itself and its version,
states the minimum Harbor version it needs, and initializes against the
plugin context. Version compatibility is checked at load: a plugin that
declares a newer required version than the running Harbor refuses with
the declared reason, instead of failing mid-call.

Declared dependencies defer activation. A plugin that needs another
plugin's tools lists the dependency. The host activates it after its
dependencies register, or reports the missing dependency by name.

The manifest carries metadata the file name cannot: identity, version,
description, axes, and settings. A plugin's own settings live in its
manifest, not in the shared config. The plugin inventory snapshot
(`docs/PLUGIN_INVENTORY.json`) records the axes, the per-route verdicts,
and the shipped plugins in the same schema the product writes at runtime
for the live composition. A gate compares the snapshot against the
registries and fails on drift.

Security warning, plainly: a plugin is code you choose to run. It
executes with your privileges inside the host process boundary the host
draws. Read a plugin's source before installing it from anywhere. The
host boundary is containment for crashes. It is not a sandbox against a
hostile author, and this file will not pretend otherwise.

## Managing plugins from the agent

The plugin manager tool lists installed plugins and proposes install,
remove, enable, and disable actions. Every change asks first. The agent
proposes. The user approves. Nothing installs, removes, or enables
itself silently.

## Packaging and sharing

Two lanes ship a plugin. Both use the existing axes. Neither needs a new
one.

- Single `.cs` file: you ship one source file. Harbor compiles it at
  load time. Best for sharing a small tool through a gist or a repo.
  The recipient reads the file, drops it in the plugins directory, and
  restarts Harbor.
- Out-of-process host: you ship a DLL, or source the host compiles in
  its own process. Best when the plugin must not put Roslyn in the CLI,
  carries a manifest, or needs assemblies the CS loader does not
  reference.

Pick the single file when the plugin is small and its dependencies are
already loaded. Pick the host when it is not. The earlier DLL sample
projects migrated to `.cs` files for the same reason: file-drop loading
scans source only, and a compiled plugin needs host registration to run
at all.

## Showcases

Two slice showcases prove the axes end to end. Both are read-only panels
over daemon data. Neither forks a shell per frame. Without its data
service registered, each panel degrades to placeholders and never
throws.

GitTools: branch and pull-request facts over IPC, plus structured
status, branch, and PR actions beside the free-form git tool. The panel
reads branch facts through the daemon's git query port. The structured
tool complements the verbatim git tool kept for compatibility. Install
is one command in git history. The demo shows branch, status, and PR
panels in one minute.

TodoWrite: persistent cross-session todos with search, plus a read-only
panel. Storage writes through to a JSON file on every mutation, best
effort: a corrupt file degrades to in-memory state and never breaks
startup or a tool result. Search matches case-insensitively over all
sessions, capped at 50 hits. List stays per-session. The panel renders
totals and up to 10 recent items, clipped to the dock geometry. Its key
handler returns false always. It paints. It does not act.

Both showcases build on the existing axes only. No new axis opened for
either. That constraint is the point of a showcase: the seam is enough.

## Plugin development guide

The guide below is folded in full. It carries the worked examples, the
plugin context tour, the limitations, and the gotchas. Example code
fences import the namespaces the contracts declare. If a fence names a
namespace your build does not have, the contracts moved. Fix the guide
in the same change as the move.

> How to write plugins for Harbor — tools, providers, agents, TUI panels.
>
> **TL;DR**: Drop a `.cs` file in `~/.harbor/plugins/`, restart Harbor. That's it.

Связанные документы:
- [EXAMPLES.md §Plugins](./EXAMPLES.md#plugins) — короткие рецепты.
- [DEVELOPMENT.md §Workflow: contribute a plugin](./DEVELOPMENT.md#workflow-contribute-a-plugin).
- [specs/02-plugins.md](./specs/02-plugins.md) — design rationale.
- [SCRIPTING.md](./SCRIPTING.md) — scripting alternative (shipped under `contrib/scripting/`).

---

### Recipe index

Пять полных плагинов лежат в [5 complete plugin examples](#5-complete-plugin-examples-30-50-lines-each).
Выбери рецепт до чтения разбора. Время указано как грубая оценка на подготовленной
машине (прочтение и первый запуск), а не как измеренный бенчмарк.

| Рецепт | Время | Интерфейсы | Результат |
|---|---|---|---|
| [HelloTool](#example-1-hellotool--minimal) | ~2 мин | `IToolPlugin`, `ITool` | Один tool, возвращающий приветствие; минимальный компилируемый плагин |
| [FsharpTool](#example-2-fsharptool--runs-fsi) | ~5 мин | `IToolPlugin`, `ITool`, `Process` | Запускает `fsi` на коде пользователя и возвращает stdout |
| [WebhookTool](#example-3-webhooktool--fires-http-webhook-on-events) | ~8 мин | `IPlugin`, `PluginContext.EventBus`, `HttpClient` | Отправляет POST со сводками `MessageEndEvent` на webhook URL |
| [AutoLintTool](#example-4-autolinttool--runs-linter-after-edit) | ~8 мин | `IPlugin`, `PluginContext.EventBus`, `Process` | Запускает `dotnet format` после tool `edit` |
| [LspDiagnosticsPanel](#example-5-lspdiagnosticspanel--tui-panel-showing-lsp-diagnostics) | ~10 мин | `ITuiPanelPlugin`, `IPanelProvider`, `IPanelRegistry` | Панель TUI со списком LSP-диагностики |

Первые два рецепта описывают tools, которые вызываются из промпта. Два следующих
подписываются на события и работают в фоне. Последний рендерит панель и
единственный требует UI-поверхности.

### Quickstart

Создай файл `~/.harbor/plugins/hello.cs`:

```csharp
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Tools;

public sealed class HelloPlugin : IToolPlugin
{
    public string Name => "hello";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Says hello";

    public void Initialize(PluginContext context) { }
    public void RegisterTools(IToolRegistryBuilder b) => b.AddTool<HelloTool>();
    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class HelloTool : ITool
{
    public ToolName Name => ToolName.Create("hello");
    public string DisplayName => "Hello";
    public string Description => "Returns a hello message";
    public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
    public string? PromptSnippet => "hello: Say hello";
    public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();
    public JsonDocument ParameterSchema =>
        JsonDocument.Parse("""{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""");
    public Result ValidateArguments(JsonElement args) => Result.Success();
    public Task<ToolResult> ExecuteAsync(JsonElement a, ToolContext c, CancellationToken ct = default)
    {
        var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "world" : "world";
        return Task.FromResult(ToolResult.Success($"Hello, {name}!"));
    }
}
```

Запусти Harbor:

```bash
$ dotnet run --project apps/Harbor.App.Cli
harbor> ask "Say hello to Alice"
[tool_execution_start] id=tc_1 tool=hello args={"name":"Alice"}
[tool_execution_end]   id=tc_1 ok=true
Hello, Alice!
```

Что произошло:
1. **PluginHost** (в `Harbor.Plugins.Hosting`) нашёл `~/.harbor/plugins/hello.cs`
   при запуске через `FileSystemPluginSource`.
2. **Roslyn** скомпилировал его в in-memory assembly (JIT mode) (`Harbor.Plugins.Compilation`).
3. `ReflectionPluginInstantiator` нашёл тип `HelloPlugin`, реализующий `IToolPlugin`.
4. `SafePluginRegistrar` вызвал `Initialize(context)` → `RegisterTools(builder)`.
5. `HelloTool` зарегистрирован в `ToolRegistry`.
6. LLM увидел `hello` в tool definitions и смог его вызвать.

> В REPL нет команды `/plugins`; загруженные плагины видны в логе
> (`~/.harbor/logs/harbor-cli-*.log`: «Loaded N CS plugin(s)»).

---

### Anatomy of a plugin

Все плагины реализуют базовый `IPlugin` + один или несколько специализированных
интерфейсов:

#### `IPlugin` (base contract)

```csharp
public interface IPlugin
{
    string Name { get; }                       // stable lowercase id, e.g. "hello"
    Version Version { get; }                   // semantic version
    Version RequiredHarborVersion { get; }     // minimum Harbor version
    string Description { get; }                // shown in /plugins

    IReadOnlyList<string> Dependencies => [];  // что нужно плагину до активации (#1733)

    void Initialize(PluginContext context);   // called once on load
    Task ShutdownAsync(CancellationToken ct = default);  // called once on unload
}
```

> **`RequiredHarborVersion` проверяется на границе загрузки (#1721).** Это
> минимум, а не прибитая версия: Harbor новее требуемой версии совместим,
> Harbor старее означает, что плагин отклоняется ДО `Initialize`, с понятным отказом
> («требуется Harbor >= X, запущен Harbor Y»), и в хост он не попадает вовсе.
> Сравнение идёт по компонентам, незаданный компонент читается как 0, поэтому
> `0.4` и `0.4.0` это одна и та же версия. Подробности и таблица границ:
> [PLUGIN_SYSTEM.md §Version compatibility](./PLUGINS.md).

#### `Dependencies` — что плагину нужно до активации (#1733)

```csharp
public IReadOnlyList<string> Dependencies => new[] { "mcp-session" };
```

Имена — непрозрачные строки, и ЧТО означает имя, решает хост. Сегодня имя
разрешается двумя способами: имя другого плагина (`IPlugin.Name`) — и оно
удовлетворено, когда этот плагин АКТИВЕН; либо имя возможности, которую хост
опубликовал, — и тогда решает проба хоста. Внепроцессный хост публикует одну
возможность: `mcp-session` (MCP-сессия с CLI). Она становится истинной после
рукопожатия.

**Что значит «не готово».** Плагин ЗАГРУЖЕН (скомпилирован, создан, известен
хосту), но НЕ АКТИВИРОВАН: `Initialize` не вызывался, `Register*` не вызывались,
поэтому он не вносит ни инструмента, ни провайдера, ни агента, ни панели. Он
значится в `PluginHost.PendingPlugins` с именами, которых ждёт, и хост пишет об
этом в лог.

**Когда он активируется.** Хост перепроверяет ожидающие плагины на каждом
проходе активации: один раз в конце загрузки (плагин, ждущий другого плагина из
того же прохода, поднимается вместе с ним) и каждый раз, когда композиционный
корень сообщает, что окружение изменилось. Для внепроцессного хоста это
рукопожатие MCP.

**Имя, которого хост не знает, не удовлетворено никогда.** «Неизвестно» — это
«не готово»: возможность, которую хост не публиковал, не должна читаться как
«доступна».

**Проверка версии Harbor при этом не отменяется.** Плагин, которому нужен Harbor
новее запущенного, всё равно отклоняется регистратором перед `Initialize` (#1721) —
просто проверка происходит в момент активации, то есть когда зависимость уже
удовлетворена.

**Цикл не вешает загрузку.** Два плагина, требующие друг друга, не смогут
активироваться оба. Проход активации — это цикл по снимку, а не рекурсия, он
заканчивается, а цикл попадает в лог отдельной строкой.

Подробности и таблица: [PLUGIN_SYSTEM.md §Declared dependencies and deferred
activation](./PLUGINS.md).

#### `IToolPlugin` — adds tools

```csharp
public interface IToolPlugin : IPlugin
{
    void RegisterTools(IToolRegistryBuilder builder);
}
```

#### `IProviderPlugin` — adds LLM providers

```csharp
public interface IProviderPlugin : IPlugin
{
    void RegisterProviders(IProviderRegistryBuilder builder);
}
```

#### `IAgentPlugin` — adds agent definitions

```csharp
public interface IAgentPlugin : IPlugin
{
    void RegisterAgents(IAgentRegistryBuilder builder);
}
```

#### `ITuiPlugin` — closed seam (#564), adds nothing today

**`ITuiPlugin` is a closed seam (#564).** The marker is dispatched and
`host.RegisterTuiPlugin(...)` is invoked, but since #916 that door stores nothing,
so `RegisterTui` is never called: a plugin view is collected and never rendered.
The canonical CellForge screen could not paint it
even if it were called — that screen is drawn by the cell-diff layout tree, not
by the four placements `ShouldRenderPlacement` queries. **Do not implement this
for a panel; implement `ITuiPanelPlugin` below.** The contract is kept so the
freeze has a name and so a future wiring has somewhere to land.

```csharp
public interface ITuiPlugin
{
    void RegisterTui(ViewRegistry views, ViewModelRegistry viewModels); // never called
}
```

#### `ITuiPanelPlugin` — adds a dockable TUI panel

The final contract lives in `src/Harbor.Ui.Framework.State/Panels/ITuiPanelPlugin.cs`:

```csharp
public interface ITuiPanelPlugin : IPlugin
{
    // Called once after Initialize, once the IPanelRegistry is available. May be
    // called again if panels are re-registered (registry replaces by id).
    void RegisterPanels(IPanelRegistry registry);
}
```

Panels may register lazily — even after the renderer has started — and appear in the
next frame. Panel plugins MUST NOT reference `Harbor.Application` or
`Harbor.Registries`: agent state flows in via
`PanelContext.State` (an immutable `UiState`), side effects go through `UiStore.Dispatch`
read from `PanelContext.Deps.Store` — a typed, nullable field on the `PanelServices`
bag the host attaches (#470; there is no service locator in the per-frame contract).

---

### Plugin context — what can plugins call?

`PluginContext` gives plugins access to the host's services:

```csharp
public sealed class PluginContext
{
    public IServiceCollection Services { get; }       // register DI services
    public IConfiguration Configuration { get; }      // read app config
    public IReadOnlyDictionary<string, PluginConfigValue> Config { get; } // the plugin's own settings
    public ILoggerFactory LoggerFactory { get; }      // create loggers
    public IEventBus EventBus { get; }                 // subscribe to events
    public string PluginDirectory { get; }             // plugin's on-disk dir (read-only)
    public string DataDirectory { get; }               // plugin's data dir (read-write, persisted)
    public Version HarborVersion { get; }              // current Harbor version

    public ILogger<T> CreateLogger<T>() => LoggerFactory.CreateLogger<T>();
}
```

#### Your own settings (#1734)

A plugin declares the settings it wants in its manifest, next to its source
(`MyPlugin.harbor-plugin.json`):

```json
{
  "name": "web-search",
  "config": {
    "endpoint": { "type": "string", "default": "https://api.example.com" },
    "maxResults": { "type": "integer", "default": 5, "minimum": 1, "maximum": 50 }
  }
}
```

The user writes the values under `plugins.web-search` in
`~/.harbor/config.json`, and the host checks them against the declaration
BEFORE the plugin starts. A setting the user did not set carries the default
you published, so the plugin always reads a value:

```csharp
public void Initialize(PluginContext context)
{
    string endpoint = context.Config["endpoint"].AsString();
    int maxResults = (int)context.Config["maxResults"].AsInteger();
}
```

A setting with no `default` is REQUIRED: the plugin does not start until the
user gives it a value. `harbor plugin config web-search` shows the whole form,
with the types, the defaults and the ranges.

#### Available APIs (in `Harbor.Abstractions`)

| Namespace | What's there |
|---|---|
| `Harbor.Abstractions.Models` | `Session`, `AgentMessage`, `AssistantMessage`, `UserMessage`, `ToolResultMessage`, `Usage`, `SessionMetadata` |
| `Harbor.Abstractions.Models.Identifiers` | `SessionId`, `MessageId`, `ToolCallId`, `ProviderId`, `ModelRef`, `ToolName`, `AgentName` |
| `Harbor.Abstractions.Tools` | `ITool`, `IToolRegistry`, `ToolContext`, `ToolResult`, `ExecutionMode`, `ToolDescriptor` |
| `Harbor.Abstractions.Providers` | `ILlmClient`, `IProviderRegistry`, `LlmRequest`, `LlmEvent` (12 variants) |
| `Harbor.Abstractions.Events` | `IEventBus`, `AgentEvent` (13 variants) |
| `Harbor.Abstractions.Sessions` | `ISessionStore`, `ISessionContext`, `ICompactionService` |
| `Harbor.Abstractions.Permissions` | `PermissionRuleset`, `PermissionRule`, `PermissionAction`, `PermissionRequest`, `PermissionResponse` |
| `Harbor.Abstractions.Agents` | `IAgent`, `AgentDefinition` |
| `Harbor.Abstractions.Plugins` | `IPlugin`, `IToolPlugin`, `IProviderPlugin`, `IAgentPlugin`, `PluginContext`, `PluginConfigValue` |
| `Harbor.Terminal.Abstractions.Plugins` | `ITuiPlugin` — **closed seam (#564)**: collected, never rendered. Use `ITuiPanelPlugin`. |
| `Harbor.Terminal.Abstractions` | `ViewRegistry`, `ViewModelRegistry`, `ITuiView`, `ITuiViewModel`, `ITuiRenderContext` (in-tree view work, not a plugin axis) |

#### Via constructor injection (the only supported path since #470)

`ToolContext` no longer carries an `IServiceProvider` — the agent loop always passed
`null!` for it, so anything resolved from it was a latent `NullReferenceException`.
Declare the dependency on your tool and let the composition root wire it:

```csharp
public sealed class MyTool : ITool
{
    private readonly ISessionStore _store;

    public MyTool(ISessionStore store) => _store = store;

    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;

    public async Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var session = await _store.GetAsync(ctx.SessionId, ct);
        // ...
    }
}
```

A host that does not provide the dependency passes `null`; treat that as a graceful
degradation, not an error path.

#### Forbidden APIs

| ❌ Forbidden | Why | ✅ Use instead |
|---|---|---|
| `Harbor.Application.*` / `Harbor.Registries.*` (from TUI plugins) | Couples TUI to the Application layer, breaks AOT | `Harbor.Abstractions.Events` |
| `Newtonsoft.Json` | AOT-incompatible | `System.Text.Json` |
| `Assembly.Load` / `AssemblyLoadContext` collectible | AOT-incompatible | Pre-loaded assemblies |
| `Type.GetProperties()` reflection | AOT-incompatible | Pattern match on known types |
| `unsafe` code | Forbidden project-wide | Safe code only |

---

### Limitations of the Roslyn .cs plugin system

#### In-process, full-trust, no isolation

Plugins run in the same process as Harbor, with full trust. A misbehaving plugin
can crash the host, leak memory, or call `File.Delete("C:/Windows/System32")`.

**Tradeoffs**:
- ✅ Plugins can call any .NET API (no sandboxing limitations).
- ✅ No IPC overhead.
- ❌ No isolation — buggy plugin = buggy Harbor.
- ❌ Cannot unload a plugin without restarting Harbor.

**Future**: out-of-process plugin host (v0.7+) for untrusted plugins.

#### No hot reload

Editing `~/.harbor/plugins/hello.cs` doesn't reload it. Restart Harbor to pick
up changes.

```bash
# After editing a plugin
$ dotnet run --project apps/Harbor.App.Cli
```

#### NativeAOT limitations

When Harbor is published as NativeAOT (v0.8+), Roslyn in-process compilation
**does not work** (Roslyn requires JIT). Options:

1. **JIT mode (default)** — full plugin support, all features work.
2. **AOT mode** — plugins must be pre-compiled DLLs, loaded via `AssemblyLoadFrom`
   (no collectible ALC). Or use the out-of-process plugin host.

#### Multi-type .cs files

A single `.cs` file can contain multiple types (plugin + tool + view model).
`ReflectionPluginInstantiator` scans all public types implementing `IPlugin`.

#### `using` directives

A `.cs` plugin is compiled with a fixed prelude of `global using`s injected by
`RoslynPluginCompiler` (`ImplicitUsingNamespaces`) — the .NET SDK implicit-usings
set (`System`, `System.Collections.Generic`, `System.IO`, `System.Linq`,
`System.Net.Http`, `System.Threading`, `System.Threading.Tasks`) plus the Harbor
contract namespaces every plugin shape needs (`Harbor.Abstractions.Models`,
`Harbor.Abstractions.Plugins`, `Harbor.Abstractions.Tools`,
`Microsoft.Extensions.Logging`). Everything else must be explicit, as the canonical
sample shows:

```csharp
using System.Text.Json;                  // NOT injected — explicit
using CSharpFunctionalExtensions;        // NOT injected — explicit
using Harbor.Abstractions.Models;        // injected, explicit is harmless (duplicates are legal)
using Harbor.Abstractions.Models.Identifiers;  // NOT injected — explicit (ToolName lives here)
using Harbor.Abstractions.Permissions;   // NOT injected — explicit
using Harbor.Abstractions.Plugins;       // injected
using Harbor.Abstractions.Tools;         // injected
```

You can reference any type from assemblies already loaded in the host AppDomain.

---

### Debugging: reading compilation errors

If your plugin fails to compile, the plugin runtime logs the errors:

```bash
$ grep -A 5 "plugin" ~/.harbor/logs/harbor-cli-*.log | tail -20
warn: Harbor.Plugins.Runtime.CsPluginLoader[0]
      Failed to compile ~/.harbor/plugins/webhook.cs:
      (12, 17): error CS0103: The name 'HttpClient' does not exist in the current context
      (15, 32): error CS0246: The type or namespace name 'JsonDocument' could not be found
      (22, 5):  error CS0161: 'WebhookTool.ExecuteAsync': not all code paths return a value
```

Each error line: `(line, column): error CSxxxx: message`.

#### Common errors

##### CS0103: "The name 'X' does not exist in the current context"

Missing `using`. Add:

```csharp
using System.Net.Http;       // for HttpClient
using System.Text.Json;      // for JsonDocument
using Microsoft.Extensions.Logging;  // for LogInformation
```

##### CS0246: "The type 'X' could not be found"

Missing assembly reference. Plugin can only reference assemblies already loaded
by Harbor (i.e. `Harbor.Abstractions`, `Harbor.Terminal.Abstractions`, `System.Text.Json`,
`CSharpFunctionalExtensions`, `Microsoft.Extensions.*`). For anything else, use
a DLL plugin.

##### CS0161: "Not all code paths return a value"

```csharp
// ❌ WRONG
public Task<ToolResult> ExecuteAsync(JsonElement a, ToolContext c, CancellationToken ct)
{
    if (a.TryGetProperty("name", out var n))
        return Task.FromResult(ToolResult.Success($"Hello, {n}!"));
    // ← missing return at end
}

// ✅ RIGHT
public Task<ToolResult> ExecuteAsync(JsonElement a, ToolContext c, CancellationToken ct)
{
    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "world" : "world";
    return Task.FromResult(ToolResult.Success($"Hello, {name}!"));
}
```

##### CS1729: "Constructor cannot take N arguments"

You're using an old API. Check the current `PluginContext` signature in
`src/Harbor.Abstractions/Plugins/IPlugin.cs`.

---

### Full example: `TodoWritePlugin` walkthrough

Полный разбор `samples/plugins/Harbor.Plugin.TodoWrite/TodoWritePlugin.cs` (170 строк).

#### Plugin class (lines 15-29)

```csharp
public sealed class TodoWritePlugin : IToolPlugin
{
    internal static readonly ConcurrentDictionary<string, List<TodoItem>> TodosBySession = new();

    public string Name => "todowrite";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 2, 0);
    public string Description => "Todo list management for agents";

    public void Initialize(PluginContext context)
        => context.CreateLogger<TodoWritePlugin>().LogInformation("TodoWrite plugin initialized");

    public void RegisterTools(IToolRegistryBuilder builder) => builder.AddTool<TodoWriteTool>();

    public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
```

What's happening:
- `TodosBySession` — shared state keyed by `SessionId`. Per-session todo list.
- `Initialize` — just logs.
- `RegisterTools` — registers `TodoWriteTool` (the tool class below).
- `ShutdownAsync` — no cleanup (state is in-memory, lost on shutdown).

#### Tool class (lines 31-162)

```csharp
public sealed class TodoWriteTool : ITool
{
    public ToolName Name => ToolName.Create("todo");
    public string DisplayName => "Todo";
    public string Description => "Manage a todo list... (add, update, list, complete, clear)";
    public ExecutionMode ExecutionMode => ExecutionMode.Sequential;   // ← side effects, run sequentially
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
    public string? PromptSnippet => "todo: Manage task list (add/update/complete/list)";
    public IReadOnlyList<string> PromptGuidelines { get; } = new[]
    {
        "Use `todo` to track progress on multi-step tasks",
        "Add items at the start, mark in_progress when working on them, complete when done",
        "Helps maintain context across long tasks"
    };

    public JsonDocument ParameterSchema { get; } = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["add", "update", "list", "complete", "clear"] },
            "content": { "type": "string" },
            "id": { "type": "string" },
            "status": { "type": "string", "enum": ["pending", "in_progress", "completed"] }
          },
          "required": ["action"]
        }
        """);

    public Result ValidateArguments(JsonElement args)
    {
        if (!args.TryGetProperty("action", out var actionEl) || actionEl.ValueKind != JsonValueKind.String)
            return Result.Failure("Missing 'action' argument.");
        string? action = actionEl.GetString();
        if (action is not ("add" or "update" or "list" or "complete" or "clear"))
            return Result.Failure($"Unknown action: '{action}'.");
        return Result.Success();
    }
}
```

Key choices:
- `ExecutionMode.Sequential` — tool mutates state, don't run in parallel with itself.
- `PromptGuidelines` — 3 short rules injected into system prompt. Helps LLM use tool correctly.
- `ParameterSchema` — JSON Schema with `enum` constraints. LLM sees valid actions.

#### Execute (lines 78-161)

```csharp
public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext context, CancellationToken ct = default)
{
    string action = args.GetProperty("action").GetString()!;
    var todos = TodoWritePlugin.TodosBySession.GetOrAdd(context.SessionId, _ => new List<TodoItem>());

    lock (todos)   // ← mutate under lock, multiple tool calls per turn could race
    {
        switch (action)
        {
            case "add":
                string content = args.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString()! : "";
                if (string.IsNullOrEmpty(content))
                    return Task.FromResult(ToolResult.Error("'content' required for add action."));
                var item = new TodoItem(Guid.NewGuid().ToString("N"), content, TodoStatus.Pending);
                todos.Add(item);
                return Task.FromResult(ToolResult.Success($"Added todo: {item.Id} — {content}", new { id = item.Id }));

            case "list":
                if (todos.Count == 0)
                    return Task.FromResult(ToolResult.Success("No todos. Use action=add to create one."));
                var sb = new StringBuilder();
                sb.AppendLine($"Todos ({todos.Count}):");
                foreach (var t in todos.OrderBy(t => t.Status))
                {
                    string icon = t.Status switch
                    {
                        TodoStatus.Pending => "[ ]",
                        TodoStatus.InProgress => "[~]",
                        TodoStatus.Completed => "[x]",
                        _ => "[?]"
                    };
                    sb.AppendLine($"  {icon} {t.Id} — {t.Content}");
                }
                return Task.FromResult(ToolResult.Success(sb.ToString(), new { count = todos.Count }));

            // ... update / complete / clear
        }
    }
}
```

Key choices:
- `lock (todos)` — the `List<TodoItem>` isn't thread-safe; lock around all mutations.
- `GetOrAdd` — idempotent session creation.
- `OrderBy(t => t.Status)` — deterministic ordering for test stability.
- `ToolResult.Success(message, metadata)` — message goes to LLM, metadata is for
  the host (e.g. UI can show `count`).

#### Records + enums (lines 164-171)

```csharp
public sealed record TodoItem(string Id, string Content, TodoStatus Status);

public enum TodoStatus { Pending, InProgress, Completed }
```

`record` for value equality (so two `TodoItem`s with the same `Id` are equal).
`enum` so the LLM can't pass arbitrary strings.

---

### 5 complete plugin examples (30-50 lines each)

#### Example 1: `HelloTool` — minimal

Самый простой plugin: один tool, никаких побочных эффектов.

```csharp
// ~/.harbor/plugins/hello.cs
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Tools;

public sealed class HelloPlugin : IToolPlugin
{
    public string Name => "hello";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Says hello";
    public void Initialize(PluginContext context) { }
    public void RegisterTools(IToolRegistryBuilder b) => b.AddTool<HelloTool>();
    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class HelloTool : ITool
{
    public ToolName Name => ToolName.Create("hello");
    public string DisplayName => "Hello";
    public string Description => "Returns a hello message";
    public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
    public string? PromptSnippet => "hello: Say hello";
    public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();
    public JsonDocument ParameterSchema =>
        JsonDocument.Parse("""{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""");
    public Result ValidateArguments(JsonElement args) => Result.Success();
    public Task<ToolResult> ExecuteAsync(JsonElement a, ToolContext c, CancellationToken ct = default)
    {
        var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "world" : "world";
        return Task.FromResult(ToolResult.Success($"Hello, {name}!"));
    }
}
```

#### Example 2: `FsharpTool` — runs `fsi`

Tool, который запускает F# interpreter (`fsi`) на пользователском коде.

```csharp
// ~/.harbor/plugins/fsharp.cs
using System.Diagnostics;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Tools;

public sealed class FsharpPlugin : IToolPlugin
{
    public string Name => "fsharp";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Run F# code via fsi";
    public void Initialize(PluginContext c) { }
    public void RegisterTools(IToolRegistryBuilder b) => b.AddTool<FsharpTool>();
    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class FsharpTool : ITool
{
    public ToolName Name => ToolName.Create("fsharp");
    public string DisplayName => "F#";
    public string Description => "Execute F# code via the fsi interpreter";
    public ExecutionMode ExecutionMode => ExecutionMode.Sequential;
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Command("code");
    public string? PromptSnippet => "fsharp: Run F# code (fsi)";
    public IReadOnlyList<string> PromptGuidelines => new[] { "Use for F# code execution" };
    public JsonDocument ParameterSchema =>
        JsonDocument.Parse("""{"type":"object","properties":{"code":{"type":"string"}},"required":["code"]}""");

    public Result ValidateArguments(JsonElement a)
        => a.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
            ? Result.Success()
            : Result.Failure("Missing 'code'.");

    public async Task<ToolResult> ExecuteAsync(JsonElement a, ToolContext c, CancellationToken ct = default)
    {
        var code = a.GetProperty("code").GetString()!;
        using var tmp = new TempFile(".fsx");
        await File.WriteAllTextAsync(tmp.Path, code, ct);

        var psi = new ProcessStartInfo
        {
            FileName = "fsi",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add(tmp.Path);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("fsi not found");
        await proc.WaitForExitAsync(ct);
        string stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        string stderr = await proc.StandardError.ReadToEndAsync(ct);

        return proc.ExitCode == 0
            ? ToolResult.Success(stdout)
            : ToolResult.Error($"fsi exited {proc.ExitCode}:\n{stderr}");
    }
}

file sealed class TempFile : IDisposable
{
    public string Path { get; }
    public TempFile(string ext) { Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ext); }
    public void Dispose() { try { File.Delete(Path); } catch { } }
}
```

#### Example 3: `WebhookTool` — fires HTTP webhook on events

Plugin подписывается на `MessageEndEvent` и POST'ит summary на webhook URL.

```csharp
// ~/.harbor/plugins/webhook.cs
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Plugins;

public sealed class WebhookPlugin : IPlugin
{
    public string Name => "webhook";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Fires HTTP webhook on message_end";
    private HttpClient? _http;
    private string? _url;

    public void Initialize(PluginContext context)
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _url = context.Configuration["HARBOR_WEBHOOK_URL"];
        if (string.IsNullOrEmpty(_url))
        {
            context.CreateLogger<WebhookPlugin>().LogWarning("HARBOR_WEBHOOK_URL not set — webhook disabled");
            return;
        }
        context.EventBus.Subscribe(OnEvent);
    }

    private async Task OnEvent(AgentEvent e, CancellationToken ct)
    {
        if (e is not MessageEndEvent me) return;
        if (_url is null || _http is null) return;

        var payload = JsonSerializer.Serialize(new
        {
            session_id = me.Message.SessionId,
            message_id = me.Message.Id,
            text = me.Message.GetText(),
            timestamp = e.Timestamp
        });

        try
        {
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await _http.PostAsync(_url, content, ct);
            resp.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            // Don't crash the host — log and move on.
            Console.Error.WriteLine($"[webhook] {ex.Message}");
        }
    }

    public async Task ShutdownAsync(CancellationToken ct = default)
    {
        if (_http is not null) _http.Dispose();
        await Task.CompletedTask;
    }
}
```

> **Note**: This is `IPlugin` (not `IToolPlugin`) — it doesn't add tools, only
> subscribes to events. Still loaded the same way (drop in `~/.harbor/plugins/`).

#### Example 4: `AutoLintTool` — runs linter after edit

Plugin подписывается на `ToolExecutionEndEvent` для tool `edit`, запускает
`dotnet format` на отредактированном файле.

```csharp
// ~/.harbor/plugins/autolint.cs
using System.Diagnostics;
using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Plugins;

public sealed class AutoLintPlugin : IPlugin
{
    public string Name => "autolint";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "Runs 'dotnet format' after edit tool";

    public void Initialize(PluginContext context)
        => context.EventBus.Subscribe(OnEvent);

    private static async Task OnEvent(AgentEvent e, CancellationToken ct)
    {
        if (e is not ToolExecutionEndEvent tee) return;
        if (tee.ToolName != "edit" || tee.IsError) return;

        // Extract path from tool result output (heuristic — the edit tool prints "Edited: <path>")
        string? path = ExtractPath(tee.Result.Output);
        if (path is null) return;

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("format");
        psi.ArgumentList.Add(path);

        using var proc = Process.Start(psi);
        if (proc is null) return;
        await proc.WaitForExitAsync(ct);
    }

    private static string? ExtractPath(string output)
    {
        // "Edited: src/Harbor.Application/Agents/AgentLoop.cs"
        var idx = output.IndexOf("Edited: ");
        if (idx < 0) return null;
        var start = idx + "Edited: ".Length;
        var end = output.IndexOf('\n', start);
        return end < 0 ? output[start..] : output[start..end];
    }

    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}
```

#### Example 5: `LspDiagnosticsPanel` — TUI panel showing LSP diagnostics

A panel plugin is two types, and both are in the tree: the `ITuiPanelPlugin` that
registers, and an `IPanelProvider` whose `Build` returns the rows. It is **not** a
view — see the note under the fence.

```csharp
// ~/.harbor/plugins/lsp_diag.cs
using Harbor.Abstractions.Plugins;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

public sealed class LspDiagnosticsPlugin : ITuiPanelPlugin
{
    public string Name => "lsp-diag";
    public Version Version => new(1, 0, 0);
    public Version RequiredHarborVersion => new(0, 3, 0);
    public string Description => "LSP diagnostics panel";

    public void Initialize(PluginContext c) { }

    // The ONE member ITuiPanelPlugin adds to IPlugin. Called once the
    // IPanelRegistry is available; may be called again on re-registration.
    public void RegisterPanels(IPanelRegistry registry) =>
        registry.Register(new LspDiagnosticsPanel());

    public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class LspDiagnosticsPanel : IPanelProvider
{
    public string Id => "lsp-diag";
    public string Title => "Diagnostics";
    public TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;
    public int DefaultSize => 8;

    // Returns ROWS OF TEXT, not a widget object — see the note under the fence.
    // Build is called every frame the panel is visible/pinned/focused, so it must
    // be side-effect free and must return freshly allocated rows.
    public object? Build(PanelContext ctx)
    {
        var rows = new List<string>(8)
        {
            "Diagnostics",
            $"  errors   {Errors}",
            $"  warnings {Warnings}",
        };
        if (LastEdit.Length > 0)
        {
            rows.Add(string.Empty);
            rows.Add($"  last edit: {LastEdit}");
        }
        // Clip to the dock yourself: the builtins call
        // PanelText.Clip(rows, ctx.Width, ctx.Height), which lives in
        // Harbor.Ui.Framework.Projection.
        return rows;
    }

    // Non-interactive panel: consume nothing, let the host handle every key.
    public bool OnKey(UiKey key, PanelContext ctx) => false;

    // A real panel reads these from PanelContext.State and/or from services the
    // plugin registered in Initialize; the values are pinned here so that the
    // example is self-contained.
    private static int Errors => 0;
    private static int Warnings => 0;
    private static string LastEdit => "";
}
```

> **Two things this example deliberately does not do.**
>
> **It returns text, not a widget.** `IPanelProvider.Build` is typed `object?` so
> that `Harbor.Ui.Framework.State` need not reference a TUI framework — but the
> only shipped renderer with a panel path is **CellForge**, and
> `CellForgePanelAdapter.WidgetToRows` flattens a `string`, an
> `IReadOnlyList<string>` or an `IEnumerable<string>` into rows. Anything else
> falls through to `widget.ToString()`, so returning a widget object paints **its
> type name**. The signature leaves room for a native widget; the decoder has no
> case for one. (`AnsiPlain` has no panel path at all. The SharpConsoleUI
> renderer is no longer part of the product — it moved to `contrib/`, ADR-019.)
>
> **It does not register a view.** `ITuiPlugin` and `ITuiView` are a **closed seam
> (#564)** — collected, never rendered. A panel is `ITuiPanelPlugin` +
> `IPanelProvider`; the view seam is for in-tree work.

---

### Plugin migration

The DLL-to-Roslyn migration (before/after commands, tradeoffs, and when to use
each form) lives in [Migration notes](./OPERATIONS.md). DLL plugins are not
file-drop loaded by `~/.harbor/plugins/`; the compiled path needs host
registration or an out-of-process plugin host.

---

### Scripting alternative

If you don't need full .NET API access, you can also extend Harbor with
scripts:

- **TypeScript / JavaScript** (`.ts` / `.js`) — the default Harbor-native
  scripting path. SharpTS is the default engine (runs scripts as a
  subprocess via the `sharpts` dotnet tool, with native TS interpretation);
  Jint is the in-process fallback when `sharpts` is not installed.
- **F# scripts** (`.fsx`) — via the `FsharpTool` plugin above.

Note: the scripting projects live in `contrib/scripting/` (sprint-2 move) and the
main-solution CLI does not support `--script`.

See [SCRIPTING.md](./SCRIPTING.md) for the layered architecture (Engines /
Storage / Compilation / Hosting / Bridge), the four interfaces
(`IScriptEngine`, `IScriptStore`, `IScriptCompiler`, `ScriptGlobals`), and
script authoring examples.

---

### MCP alternative

If your tool already exists as an MCP server (e.g. `@modelcontextprotocol/server-filesystem`),
Harbor wraps it via the `mcp` builtin bridge (see
[TOOLS_CATALOG.md §9](./REFERENCE.md)).
Register it in an `mcp.json` file:

```bash
$ cat > ~/.harbor/mcp.json << 'EOF'
{
  "mcpServers": {
    "filesystem": {
      "command": "npx",
      "args": ["-y", "@modelcontextprotocol/server-filesystem", "${harborHome}"]
    }
  }
}
EOF

# Run Harbor — ToolsCatalog.CreateMcpRegistry loads it on startup
$ dotnet run --project apps/Harbor.App.Cli
```

Config overlay order (later wins): `$HARBOR_MCP_CONFIG`, then `~/.harbor/mcp.json`,
then `<project>/.harbor/mcp.json`. From the REPL, ask the agent to call the `mcp`
tool with `{"server":"filesystem","method":"tools/list"}` to discover available
tools, then `method: "tools/call"` with `{"name": ..., "arguments": ...}` to invoke one.

No plugin code needed — MCP servers expose their own tool schemas.

See [specs/06-mcp.md](./specs/06-mcp.md) for the design.

---

### Testing your plugin

#### Unit tests for the tool

```csharp
using Harbor.Plugin.TodoWrite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

public class TodoWriteToolTests
{
    [Test]
    public async Task Add_Creates_Todo_With_Id()
    {
        var tool = new TodoWriteTool();
        var args = JsonDocument.Parse("""{"action":"add","content":"write tests"}""").RootElement;
        var ctx = MakeContext("test-session");

        var result = await tool.ExecuteAsync(args, ctx);

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains("Added todo:");
        // cleanup
        TodoWritePlugin.TodosBySession.TryRemove("test-session", out _);
    }

    private static ToolContext MakeContext(string sessionId) => new(
        SessionId: sessionId, MessageId: "m1", CallId: "tc1", Agent: "code",
        Abort: CancellationToken.None, Messages: Array.Empty<AgentMessage>(),
        ReportProgress: (_, _) => Task.CompletedTask,
        Ask: (_, _) => Task.FromResult(new PermissionResponse(PermissionAction.Allow, false)));
}
```

#### E2E test (against real provider)

```csharp
[Test]
public async Task Plugin_Tool_IsCallable_By_LLM()
{
    if (Environment.GetEnvironmentVariable("HARBOR_E2E") is null) return;   // skip in CI

    // 1. Set up Harbor with the plugin loaded
    // 2. Run `harbor ask "Add a todo item 'write tests' and list them"`
    // 3. Assert the output contains "Todos (1)" and "write tests"
}
```

#### Manual smoke test

```bash
$ dotnet run --project apps/Harbor.App.Cli
harbor> /plugins
  todowrite  v1.0.0  Todo list management for agents

harbor> Add a todo item 'write tests' and list all todos
[tool_execution_start] id=tc_1 tool=todo args={"action":"add","content":"write tests"}
[tool_execution_end]   id=tc_1 ok=true
[tool_execution_start] id=tc_2 tool=todo args={"action":"list"}
[tool_execution_end]   id=tc_2 ok=true
Todos (1):
  [ ] abc123 — write tests
```

---

### Distribution

#### Sharing a single .cs file

```bash
# Author publishes to gist
$ gh gist create myplugin.cs --public

# User installs
$ curl -fsSL https://gist.githubusercontent.com/user/myplugin.cs/raw > ~/.harbor/plugins/myplugin.cs
$ dotnet run --project apps/Harbor.App.Cli
harbor> /plugins
  myplugin  v1.0.0
```

#### CLI: `harbor plugin list|install|uninstall`

The installer copies a local `.cs` source file into a plugin root; it does not
fetch a URL or a NuGet package, and it does not compile anything. Fetch and
review the source yourself, then restart Harbor after installing so the loader
picks up the new file.

```bash
# Fetch the source yourself and read it before installing.
$ curl -fsSL https://gist.githubusercontent.com/user/myplugin.cs/raw -o myplugin.cs

$ harbor plugin install ./myplugin.cs              # global: ~/.harbor/plugins/
$ harbor plugin install ./myplugin.cs --project    # project-local: .harbor/plugins/
$ harbor plugin install ./myplugin.cs --force      # overwrite an installed file
$ harbor plugin list                               # global and project files
$ harbor plugin uninstall myplugin                 # file name, with or without .cs
```

`harbor plugin inventory` prints the live composition published by the plugin
host, and `harbor plugin config [name]` prints the settings a plugin declares.
Both need a build with the plugin host. Install and uninstall are file
operations confined to the two plugin roots, but a CS plugin still runs in
process with full trust after the next restart. Review the source before you
install it.

---

### Showcase: Echo plugin one-minute install

The [Echo sample plugin](../samples/plugins/Harbor.Plugin.Echo/README.md) is a minimal, dependency-free `IToolPlugin` that registers one `echo` tool. It uses the existing tool axis only, with no new extension axis (#555 freeze). Install it in one command:

```bash
bash samples/plugins/Harbor.Plugin.Echo/install.sh
```

Restart Harbor. The `.cs` drop-in is compiled at startup and the `echo` tool appears in `/plugins`. Ask the agent to call `echo` with `{"text": "hello"}`; it returns `Echo: hello`. The installer copies `EchoPlugin.cs` into `~/.harbor/plugins/` (override with `HARBOR_PLUGINS_DIR`).

---

### Showcase: Pomodoro plugin one-minute install

The [Pomodoro sample plugin](../samples/plugins/Harbor.Plugin.Pomodoro/README.md) is a dependency-free `IToolPlugin` that registers one `pomodoro` focus-timer tool. It runs out-of-proc: the separate host compiles the `.cs` drop-in and serves the tool over MCP stdio, so the AOT CLI never loads Roslyn. It uses the existing tool axis only, with no new extension axis (#555 freeze). Install it in one command:

```bash
bash samples/plugins/Harbor.Plugin.Pomodoro/install.sh
```

Restart Harbor. The `pomodoro` tool appears in `/plugins`. Ask the agent to call it with `{"action": "start", "minutes": 25, "label": "deep work"}`, then `{"action": "status"}` and `{"action": "stop"}`. The installer copies `PomodoroPlugin.cs` into `~/.harbor/plugins/pomodoro.cs` (override with `HARBOR_PLUGINS_DIR`).

---

### Gotchas

#### `using Harbor.Abstractions.Models.Identifiers`

`ToolName` lives in `Harbor.Abstractions.Models.Identifiers`, not in `Tools`.

```csharp
// ❌ WRONG — won't compile
using Harbor.Abstractions.Tools;
public ToolName Name => ToolName.Create("foo");   // CS0246: ToolName not found

// ✅ RIGHT
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
public ToolName Name => ToolName.Create("foo");
```

For `.cs` plugins the namespaces above still need their explicit `using` —
the loader injects only the fixed prelude (`### using directives`), which does
not include `Harbor.Abstractions.Models.Identifiers` — and DLL plugins need it
explicitly too.

#### `using Microsoft.Extensions.Logging`

`LogInformation` is an extension method, not on `ILogger` itself.

```csharp
// ❌ WRONG — won't compile
var logger = context.CreateLogger<MyPlugin>();
logger.LogInformation("foo");   // CS1061: ILogger doesn't have LogInformation

// ✅ RIGHT
using Microsoft.Extensions.Logging;
logger.LogInformation("foo");
```

#### `HttpClient` — static, not per-call

```csharp
// ❌ WRONG — creates new HttpClient per call (socket exhaustion)
public async Task<ToolResult> ExecuteAsync(...)
{
    using var client = new HttpClient();   // ← BAD
    var resp = await client.GetAsync(url, ct);
    // ...
}

// ✅ RIGHT — static singleton
private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };

public async Task<ToolResult> ExecuteAsync(...)
{
    var resp = await Client.GetAsync(url, ct);
    // ...
}
```

#### Plugin state survives across tool calls but NOT across Harbor restarts

```csharp
// Todos are lost when Harbor restarts:
internal static readonly ConcurrentDictionary<string, List<TodoItem>> TodosBySession = new();
```

If you need persistence, write to `context.DataDirectory`:

```csharp
public void Initialize(PluginContext context)
{
    _dataPath = Path.Combine(context.DataDirectory, "todos.json");
    if (File.Exists(_dataPath))
        _todos = JsonSerializer.Deserialize<...>(File.ReadAllText(_dataPath));
}
```

#### Plugins can't reference the Application layer

TUI plugins must use only `Harbor.Abstractions` + `Harbor.Terminal.Abstractions`.
Referencing `Harbor.Application` or `Harbor.Registries` couples TUI to the Application layer, breaks AOT.

```csharp
// ❌ WRONG — TUI plugin referencing Core
using Harbor.Application.Sessions;   // ← will fail in AOT mode

// ✅ RIGHT — TUI plugin uses only Abstractions
using Harbor.Abstractions.Events;   // AgentEvent comes from here
```

---

### See also

- [EXAMPLES.md §Plugins](./EXAMPLES.md#plugins) — short recipes.
- [DEVELOPMENT.md §Workflow: contribute a plugin](./DEVELOPMENT.md#workflow-contribute-a-plugin).
- [ARCHITECTURE.md §Plugin contract](./ARCHITECTURE.md#8-plugin-contract).
- [specs/02-plugins.md](./specs/02-plugins.md) — design rationale.
- [SCRIPTING.md](./SCRIPTING.md) — scripting alternative (shipped under `contrib/scripting/`).
- [specs/06-mcp.md](./specs/06-mcp.md) — MCP server integration.
