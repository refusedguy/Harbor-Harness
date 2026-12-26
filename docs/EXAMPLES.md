# EXAMPLES.md — Harbor Cookbook

> "How do I...?" — 30+ short recipes, each with a code snippet and explanation.
> Russian explanations where they help, English code throughout.

Связанные документы:
- [GETTING_STARTED.md](./OPERATIONS.md) — установка и первый запуск
- [ARCHITECTURE.md](./ARCHITECTURE.md) — high-level дизайн
- [PLUGIN_DEVELOPMENT.md](./PLUGINS.md) — написание плагинов
- [PATTERNS.md](./QUALITY_AND_GUARDS.md) — каталог паттернов
- [ANTIPATTERNS.md](./QUALITY_AND_GUARDS.md) — что мы НЕ делаем

---

## Categories

1. [Tools](#tools) — add / call / wrap tools
2. [Providers](#providers) — LLM clients
3. [Storage](#storage) — session persistence
4. [TUI](#tui) — renderers, views, view models
5. [Plugins](#plugins) — CS-plugin system
6. [Agents](#agents) — add a builtin agent / mode
7. [Sessions](#sessions) — load / branch / compact
8. [Permissions](#permissions) — allow / ask / deny
9. [Performance](#performance) — pools / frozen / span

---

## Tools

### 1. Add a `time` builtin tool

Самый простой tool: возвращает текущее время. 30 строк.

```csharp
// src/Harbor.Tools.Builtin/Tools/Time/TimeTool.cs
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;

namespace Harbor.Tools.Builtin;

public sealed class TimeTool : ITool
{
    public ToolName Name => ToolName.Create("time");
    public string DisplayName => "Time";
    public string Description => "Returns the current UTC time in ISO-8601.";
    public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
    public string? PromptSnippet => "time: Get current UTC time";
    public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

    public JsonDocument ParameterSchema { get; } =
        JsonDocument.Parse("""{"type":"object","properties":{}}""");

    public Result ValidateArguments(JsonElement args) => Result.Success();

    public Task<ToolResult> ExecuteAsync(
        JsonElement args, ToolContext context, CancellationToken ct = default)
        => Task.FromResult(ToolResult.Success(
            DateTimeOffset.UtcNow.ToString("O"),
            new { iso8601 = DateTimeOffset.UtcNow.ToString("O") }));
}
```

Register in `ToolsCatalog.CreateToolRegistry`
(`src/Harbor.Hosting/Modules/ToolsCatalog.cs`):

```csharp
tb.AddTool(lf => new TimeTool(lf.CreateLogger<TimeTool>()));
registry.Freeze();
```

`Glyph` (optional, defaults to a generic 🔧) is the icon every UI surface draws
next to your tool's name. It rides the tool-call event into the UI state, so
declaring it here is the only step — no renderer keeps a table of tool names, and
adding this tool changed none of them (#680). `SafetyProfile` has no default and
must be declared; see [TOOLS_CATALOG.md](./REFERENCE.md).

Имя нового тула добавляется в каталог `WellKnownTools`
(`src/Harbor.Abstractions.Contracts/Models/Identifiers/`). Это единственное
место, где записано имя встроенного тула: оттуда его читают правила
разрешения, декларации безопасности и сравнения в UI (#1564). Собственный
аргумент `[ToolInfo("time", …)]` остаётся литералом — аргумент атрибута обязан
быть константным выражением, — и `WellKnownToolsRule` сверяет его с каталогом,
так что расхождение видно красным тестом, а не «правилом, которое никогда не
срабатывает».

### 2. Validate args with `Result`

Всегда проверяй аргументы до `ExecuteAsync`. Если валидация упала — LLM увидит ошибку и попробует снова.

```csharp
public Result ValidateArguments(JsonElement args)
{
    if (!args.TryGetProperty("path", out var pathEl)
        || pathEl.ValueKind != JsonValueKind.String
        || string.IsNullOrWhiteSpace(pathEl.GetString()))
        return Result.Failure("Missing or empty 'path'.");
    if (args.TryGetProperty("offset", out var o)
        && o.TryGetInt32(out int offset) && offset < 1)
        return Result.Failure("'offset' must be >= 1.");
    return Result.Success();
}
```

### 3. Read a file with offset/limit (existing `read` tool)

```bash
$ dotnet run --project apps/Harbor.App.Cli -- ask \
    "Read the first 20 lines of src/Harbor.Application/Agents/AgentLoop.cs and summarize it"
```

LLM вызовет `read` с `{"path":"...","offset":1,"limit":20}`. Tool вернёт строки в формате `[0001] using ...`.

### 4. Wrap a shell command safely

Используй `ArgumentList.Add`, а не конкатенацию строк — это защита от shell-инъекций.

```csharp
var psi = new ProcessStartInfo
{
    FileName = "git",
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    UseShellExecute = false
};
psi.ArgumentList.Add("log");
psi.ArgumentList.Add("--oneline");
psi.ArgumentList.Add($"-n{n}");           // user input goes as a separate arg
var proc = Process.Start(psi)!;
string stdout = await proc.StandardOutput.ReadToEndAsync(ct);
await proc.WaitForExitAsync(ct);
```

### 5. Stateful tool (per-session)

Используй `ConcurrentDictionary<sessionId, T>` и блокируй на изменения. См.
`samples/plugins/Harbor.Plugin.TodoWrite/TodoWritePlugin.cs` —
полный рабочий пример на 170 строк.

```csharp
internal static readonly ConcurrentDictionary<string, List<TodoItem>> TodosBySession = new();

public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
{
    var todos = TodosBySession.GetOrAdd(ctx.SessionId, _ => new List<TodoItem>());
    lock (todos)
    {
        // mutate safely
    }
    return Task.FromResult(ToolResult.Success("ok"));
}
```

### 6. Report progress from a long-running tool

```csharp
public async Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
{
    for (int i = 0; i < 100; i++)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Delay(50, ct).ConfigureAwait(false);
        await ctx.ReportProgress(new ToolProgressUpdate(
            Status: $"Step {i}/100",
            PercentComplete: i), ct).ConfigureAwait(false);
    }
    return ToolResult.Success("done");
}
```

> **Gotcha**: `ctx.ReportProgress` fire-and-forget — запрещён (см. `§FP-003`).
> `AgentLoop` уже оборачивает колбэк в `try/catch`, но плагин должен `await`.

### 7. Ask the user for permission mid-tool

```csharp
var response = await ctx.Ask(new PermissionRequest(
    Permission: "webhook",
    Pattern: "https://example.com/hook",
    Args: args,
    AlwaysOptions: new[] { "allow", "deny" }), ct).ConfigureAwait(false);

if (response.Action == PermissionAction.Deny)
    return ToolResult.Error("user denied webhook");
```

### 8. Run tools in parallel

Tools с `ExecutionMode.Parallel` запускаются одновременно в одном turn'е. `AgentLoop`
использует `Task.WhenAll`, чтобы ждать все.

```csharp
// Plan agent: several `read` calls + a `glob` — all run concurrently
public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
```

### 8a. Отдать модели контекст вместе с результатом тула (#1763)

У тула два выхода. Первый — обычный результат. Второй — **отложенный контекст**:
кусок контекста, который тул отдал рядом с результатом, и цикл вставил в историю
ПОСЛЕ этого результата. Это не слова юзера: у контекста свой источник, и модель
читает его как наблюдение, а не как реплику человека.

```csharp
public async Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
{
    var report = await RunDiagnosticsAsync(ct).ConfigureAwait(false);

    return ToolResult.Success("3 files checked") with
    {
        DeferredContexts = new[]
        {
            new DeferredToolContext(
                Content: "file a.cs: 3 warnings; file b.cs: 1 warning",
                Source: "linter",
                Metadata: new[] { new DeferredContextMetadata("kind", "diagnostics") })
        }
    };
}
```

**Что видит модель.** `MessageConverter` разворачивает сообщение с результатами в
`результат(и)`, а затем ОДНО пользовательское сообщение с отложенными контекстами:

```
[tool-context] source=linter kind=diagnostics
file a.cs: 3 warnings; file b.cs: 1 warning
```

Порядок — контракт: контекст описывает, что увидел тул, поэтому модель обязана
прочитать результат раньше. Между двумя результатами контекст стоять не может —
это ломает парность `tool_call`/`tool_result` (#1751).

**Три состояния поля `DeferredContexts`** (у `ToolResult` и у `ToolResultEntry`):

| Значение | Что означает | Что делает цикл |
|---|---|---|
| `null` | у тула не было контекста | не вставляет ничего; обычный результат — вся история |
| пустой список | тул **пообещал** контекст и не отдал его | пишет Warning в лог; результат остаётся; прогон продолжается |
| непустой список | контекст пришёл | вставляет его в историю сразу после результата |

Пустой список — это «обещание, которое не выполнено»: продюсер контекста упал,
сработал таймаут или пришлось отмениться. Отличать его от «обещания не было»
важно: без этого промах был бы не виден.

> **Gotcha**: контекст едет в типизированном поле, а не в `Metadata` — `Metadata`
> исключён из MemoryPack, и маркер в нём потерялся бы при первом сохранении
> сессии.

---

## Providers

### 9. Add a new OpenAI-compatible provider (JSON only)

```jsonc
// providers/myllm.json
{
  "id": "myllm",
  "displayName": "MyLLM",
  "description": "Fictional provider — one line, shown in the picker.",
  "baseUrl": "https://api.myllm.com/v1",
  "apiType": "openai-compatible",
  "authType": "bearer",
  "authEnvVar": "MYLLM_API_KEY",
  "modelsUrl": "https://api.myllm.com/v1/models",
  "modelsPath": "data",
  "modelMapping": { "id": "id", "displayName": "name", "contextWindow": "context_length" },
  "defaultModel": "llama-4-70b",
  "setupHint": "Get a key at https://myllm.com/keys",
  "keyPageUrl": "https://myllm.com/keys",
  "icon": "🎯",
  "priority": 200
}
```

```bash
export MYLLM_API_KEY=...
export HARBOR_MODEL=myllm/llama-4-70b
dotnet run --project apps/Harbor.App.Cli -- providers   # verify it's loaded
```

**That file is the whole change — it is the single source, not just for the client
but for the UI.** `ProviderPresets` no longer holds a hand-written table: every
preset in the onboarding wizard, `/providers`, `/auth set` and the desktop pickers
is projected from these same JSON files (`ProviderPresetCatalog`, #580), so a
provider that is registered is by construction a provider the user can see, pick
and authenticate. There is nothing to register anywhere.

Fields the picker reads on top of the client config:

| field | used for | required? |
|---|---|---|
| `id` | registry key, env-var convention, model ref | yes |
| `displayName` / `description` | picker + `/providers` rows | no (falls back to `id`) |
| `defaultModel` | the model the wizard pre-selects | strongly recommended |
| `authType` | `"none"` ⇒ no API key is asked for | no (defaults to `bearer`) |
| `authEnvVar` | where the key is read from — this is how `kilocode` uses `KILO_API_KEY` | for key-bearing providers |
| `setupHint` | "get a key at …" line under the prompt | no |
| `keyPageUrl` | `↗ Open key page` target in the provider auth modal; falls back to the first URL in `setupHint` | no |
| `icon` | glyph next to the picker row | no (defaults to a generic 🔧) |
| `priority` | position in the onboarding picker (lower = earlier; unset = last) | no |

`priority` exists so the bundled recommendation order (free models first, local
providers last) stays a property of the *data* rather than of a C# array. `icon`
is here for the same reason (#560): it used to be a 13-arm `switch` over provider
ids inside the desktop wizard, so adding a provider meant editing existing C#, and
forgetting the arm failed *silently* — the row just rendered the generic wrench.

> Precedence: `~/.harbor/providers/<name>.json` overrides the bundled file with the
> same `id`, so you can retune a shipped provider without touching the repo.

### 10. Add a native LLM provider (Anthropic-style)

```csharp
// src/Harbor.Providers.MyLLM/MyLlmClient.cs
public sealed class MyLlmClient : ILlmClient
{
    public ProviderId ProviderId { get; } = ProviderId.Create("myllm");

    public async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken ct = default)
        => Result.Success<IReadOnlyList<ModelInfo>>(new[]
        {
            new ModelInfo("llama-4-70b", "Llama 4 70B", 128_000, 8_192)
        });

    public async IAsyncEnumerable<LlmEvent> StreamAsync(
        LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return new TextStartEvent("1");
        yield return new TextDeltaEvent("1", "Hello");
        yield return new TextEndEvent("1", "Hello");
        yield return new StepFinishEvent(1, "stop", new Usage(10, 5));
    }
}
```

Register in `ProviderFactories.CreateProviderRegistry`
(`src/Harbor.Hosting/Modules/ProviderFactories.cs`):

```csharp
pb.AddProvider("myllm", () => new MyLlmClient(httpFactory.CreateClient("myllm")));
```

**Provider-specific request quirks are not a switch.** A provider that needs a
field the standard payload does not carry implements `IProviderCompatFlag` and is
registered in `ProviderCompatFlags`:

```csharp
// src/Harbor.Providers.OpenAiCompatible/Compat/MyLlmCompatFlag.cs
public sealed class MyLlmCompatFlag : IProviderCompatFlag
{
    public ProviderId ProviderId { get; } = ProviderId.Create("myllm");

    public bool IsPropertyOmitted(string propertyName, LlmRequest request) => false;

    public void Write(Utf8JsonWriter writer, LlmRequest request)
        => writer.WriteNumber("top_k", 40);
}
```

The client iterates `ProviderConfig.Quirks` and never learns what any individual
quirk does. Provider-keyed behaviour belongs in a registered strategy, never in a
`switch (ProviderId.Value)` — `ProviderIdDispatchRule` (tests/Harbor.Architecture.Tests)
fails the build if one reappears in a switch arm, and
`ProviderCompatFlagTests` fails it if a flag is written but not registered.

#### Which path do I take? (three tiers)

| the provider speaks… | path | files you touch |
|---|---|---|
| the OpenAI wire format | **§9** — drop `providers/<id>.json` | **1** (the JSON) |
| a special API, out-of-tree | implement `IProviderPlugin` | **0** in this repo |
| a special API, in-tree | **§10** above | new `src/` project + registration |

The middle tier is the one that is easiest to forget: a provider with a non-OpenAI
API can ship as a plugin and skip the layer matrix entirely. Reach for it unless the
provider is genuinely part of Harbor's built-in set.

### 11. Use Anthropic cache_control for prompt caching

Anthropic-нативный клиент автоматически добавляет `cache_control` к system prompt +
последним двум сообщениям. Это даёт 90% экономию на повторных turn'ах.

```bash
export HARBOR_MODEL=anthropic/claude-sonnet-4-20250514
# Cache reads billed at $0.30/MTok (vs $3/MTok for fresh input)
```

### 12. Use Ollama locally (zero network)

```bash
ollama pull llama3.2
ollama serve &
export HARBOR_MODEL=ollama/llama3.2
dotnet run --project apps/Harbor.App.Cli -- ask "Write a haiku about .NET"
```

### 13. Switch provider mid-REPL

In the CellForge shell, `/model` (or `Ctrl+M`) opens the unified model picker.
It opens on the global `All providers` view with provider, context, `$in / $out`
per-1M prices, and `FREE` / `paid` columns. Use `←→` or the rail to narrow to
one provider (or `Recent` / `Favorites`), press `F` or click the toggle for
`Free only`, type to search, and press `Enter` to apply.

```
harbor> /model
  Providers        │ Model                              │ PROVIDER   │ CTX  │ PRICE/1M         │ ACCESS
  All providers 12 │ Claude Sonnet 4.5                  │ openrouter │ 200k │ $3.00 / $15.00   │ paid
  Recent         2 │ Stepfun 3.7 Flash                  │ kilocode   │ 256k │ $0.00 / $0.00    │ FREE
  Favorites      1 │ ...
```

`/providers` opens the provider auth modal: paste a key into the masked field
(newlines are stripped and trimmed) and press `Enter` to save it through
`AuthStore` into `~/.harbor/config.json`; the modal shows the saved fingerprint,
storage path, optional non-blocking health check, and `Done` / `Replace key` /
`Remove key`. The action row `[↗ Open key page] [copy URL]` is reachable with
`Tab`, a click, or `Ctrl+O`, and the key-page URL stays visible for SSH/headless
terminals.

`harbor models [provider]` lists models without entering the REPL; the
non-interactive `harbor providers` command lists registered providers with
client-health status, and the legacy text dispatcher still accepts
`/model <provider/model>` directly. `HARBOR_MODEL` selects the model
non-interactively.

---

## Storage

### 14. Default JSONL storage

```bash
$ ls ~/.harbor/sessions/
abc123.jsonl   def456.jsonl
$ head -2 ~/.harbor/sessions/abc123.jsonl
{"type":"session","version":1,"id":"abc123","projectId":"...","directory":"/home/user/project",...}
{"type":"message","id":"m1","role":"user","createdAt":"...","payload":{"content":"Hello",...}}
```

Append-only, git-friendly, zero native deps.

### 15. SQLite for indexed queries

```bash
export HARBOR_STORAGE=sqlite
dotnet run --project apps/Harbor.App.Cli
# Sessions in ~/.harbor/sessions.db
sqlite3 ~/.harbor/sessions.db "SELECT COUNT(*) FROM messages;"
```

### 16. In-memory for tests

```csharp
var store = new MemorySessionStore();
var createResult = await store.CreateAsync("/tmp", "code", "anthropic", "claude-sonnet-4", ct);
var session = createResult.Value;
```

### 17. Implement a custom session store

```csharp
public sealed class RedisSessionStore : ISessionStore
{
    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default)
    {
        // ... fetch from Redis
    }
    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) { /* ... */ }
    public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) { /* ... */ }
    public Task<Result<Session>> CreateAsync(string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) { /* ... */ }
    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) { /* ... */ }
    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) { /* ... */ }
    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) { /* ... */ }
    // ... plus UpdateMessageAsync, UpdateStatsAsync, GetStatsAsync, DeleteMessagesAfterAsync
}
```

Register an `ISessionStoreFactory` in `SessionStoreRegistry` (`src/Harbor.Hosting/Modules/SessionStoreRegistry.cs`) —
the `HARBOR_STORAGE` env var selects the backend (unknown ids fail fast, and the error names every
registered id because that list is derived from the registry rather than a second literal).

```csharp
// src/Harbor.Hosting/Modules/SessionStoreRegistry.cs
public sealed class RedisSessionStoreFactory : ISessionStoreFactory
{
    public string BackendId => "redis";

    public ISessionStore Create(IServiceProvider sp, string sessionsDir, string sqlitePath) =>
        new RedisSessionStore(sp.GetRequiredService<IConnectionMultiplexer>());
}

// …and one line in SessionStoreRegistry.Build()'s array. That array is the ONLY
// declaration: the "Expected one of: …" error text and the /storage output both
// derive from it (#581).
```

`ISessionStoreFactory` is `public` since #581, so a host that composes Harbor itself (rather than
forking `Harbor.Hosting`) can implement and register a backend out-of-tree. The same door exists
for renderers: `ITuiRendererFactory` is public, and a plugin/host may add a TUI backend through
`IPluginLoadHost.RegisterTuiBackend` / `RegisterSessionStore` (`src/Harbor.Plugins.Abstractions/`) —
the host folds the contribution into the same `SessionStoreRegistry` / `TuiBackendRegistry` the
compiled-in backends live in, so a contributed backend is selectable via `HARBOR_STORAGE` /
`HARBOR_TUI` and appears in `/renderer` without a second registration list.

---

## TUI

### 18. Switch TUI renderer via env var

```bash
export HARBOR_TUI=plain      # no colors, for pipes
export HARBOR_TUI=ansi       # default streaming
export HARBOR_TUI=spectre    # rich interactive shell (contrib renderer, compiled in by default)
export HARBOR_TUI=cellforge # second in-process interactive shell (raw mode, cell-diff)
```

> `HARBOR_MINIMAL=true` / `-p:HarborWithSpectreTui=false` excludes the contrib
> renderers from the CLI build; unsupported ids then fall back to `plain`.

`/renderer` (no argument) lists exactly the backends this build compiled in, and
`/renderer <id>` swaps to one of them. Both read the same `TuiBackendRegistry` —
the swap table is derived from the startup registry, so the list can no longer
under-report what is running in the process (#584). Adding a backend is one
factory class plus one array entry; nothing else to keep in sync.

The default `cellforge` shell has its own command and layout map: `/` opens the
prompt/session slash popup (`/model`, `/providers`, `/sessions`, `/agent`, ...),
`Ctrl+P` opens the grouped workspace/app palette (Panels, Workspace, and App
sections; settings, theme, grouped keybindings, quit), and the sidebar preset
switches between Left, Right, Top, Rail, and Off, and sets the sidebar side; panel side, dock/page placement, and dock width are configurable and the dock border drags live. See [Operations](./OPERATIONS.md#interactive-shell-cellforge)
for the responsive layout, pickers, auth flow, sessions picker, and panel
keybindings.

### 19. Add a TUI view model with MVVM

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using Harbor.Abstractions.Events;
using Harbor.Terminal.Abstractions.ViewModels;

public sealed partial class TokenUsageViewModel : ObservableObject, ITuiViewModel
{
    public string Id => "token-usage";

    [ObservableProperty] private int _tokensIn;
    [ObservableProperty] private int _tokensOut;
    [ObservableProperty] private decimal _costUsd;

    public Task UpdateFromEventAsync(AgentEvent @event, CancellationToken ct = default)
    {
        if (@event is MessageUpdateEvent mu && mu.LlmEvent is StepFinishEvent sf && sf.Usage is not null)
        {
            TokensIn  += sf.Usage.InputTokens;
            TokensOut += sf.Usage.OutputTokens;
            CostUsd   += sf.Usage.InputTokens * 3m / 1_000_000m
                       + sf.Usage.OutputTokens * 15m / 1_000_000m;
        }
        return Task.CompletedTask;
    }
}
```

### 20. Add a TUI view (renders VM state)

```csharp
using Harbor.Terminal.Abstractions.Renderers;
using Harbor.Terminal.Abstractions.Views;

public sealed class TokenUsageView : TuiViewBase<TokenUsageViewModel>
{
    public override string Id => "token-usage";
    public override string DisplayName => "Token usage";
    public override TuiViewPlacement Placement => TuiViewPlacement.StatusBar;

    public override Task RenderAsync(ITuiRenderContext ctx, CancellationToken ct = default)
    {
        if (ViewModel is null) return Task.CompletedTask;
        ctx.WriteColored($"${ViewModel.CostUsd:F4} | {ViewModel.TokensIn}↑ {ViewModel.TokensOut}↓",
                         TuiColor.Cyan);
        return Task.CompletedTask;
    }
}
```

### 21. Subscribe to events (logger / metric collector)

```csharp
public sealed class CostLogger
{
    public CostLogger(IEventBus bus)
        => bus.Subscribe(static (AgentEvent e, CancellationToken ct) =>
        {
            if (e is SessionStatsEvent sse)
                Console.WriteLine($"[cost] {sse.SessionId}: ${sse.Metadata.Cost:F4}");
            return Task.CompletedTask;
        });
}
```

### 22. Stream tokens with `IAsyncEnumerable`

LLM clients yield `LlmEvent`s — `AgentLoop` consumes via `await foreach`:

```csharp
await foreach (var evt in client.StreamAsync(request, ct).ConfigureAwait(false))
{
    switch (evt)
    {
        case TextDeltaEvent td: textBuffer.Builder.Append(td.Delta); break;
        case StepFinishEvent sf: finalUsage = sf.Usage; break;
    }
}
```

---

## Plugins

### 23. Drop a .cs plugin file (Roslyn, JIT mode)

> **TODO: confirm with subagent #1** — Roslyn `CsPluginLoader` is being built; this
> API is the expected contract.

```bash
$ cat > ~/.harbor/plugins/HelloTool.cs << 'EOF'
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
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
EOF

$ dotnet run --project apps/Harbor.App.Cli
harbor> /plugins
  hello  v1.0.0  Says hello
harbor> ask "Say hello to Alice"
```

### 24. Migrate a DLL plugin to .cs (Roslyn)

До (DLL, requires `.csproj`, build, copy):

```bash
cd samples/plugins/Harbor.Plugin.TodoWrite
dotnet build -c Release
cp bin/Release/net11.0/Harbor.Plugin.TodoWrite.dll ~/.harbor/plugins/
```

После (CS, just save the file):

```bash
cp TodoWritePlugin.cs ~/.harbor/plugins/   # .cs file with both Plugin + Tool classes
# Harbor compiles & loads it next startup
```

> **TODO: confirm with subagent #1** — `CsPluginLoader` should accept multi-type .cs files.

### 25. Add a TUI panel plugin

> `ITuiPlugin` is a closed seam (#564) — do not write the recipe below. Implement
> `ITuiPanelPlugin` and register through `IPanelRegistry` (see Example 5 in
> PLUGIN_DEVELOPMENT.md). The sample is kept only so the dead route has a name.

> The `TODO: confirm … ITuiPanelPlugin may be added separately` that used to sit
> here is gone because it was false: `ITuiPanelPlugin` **is** added and is the
> axis every document above points at, so the TODO contradicted the paragraph
> directly above it.

```csharp
// NOT REACHABLE — kept as a record of the closed route.
public sealed class LspDiagnosticsPlugin : ITuiPlugin
{
    public string Name => "lsp-diag";
    public Version Version => new(1, 0, 0);
    public string Description => "LSP diagnostics panel";

    public void RegisterTui(ViewRegistry views, ViewModelRegistry vms)
    {
        vms.Register(new LspDiagnosticsViewModel());
        views.Register(new LspDiagnosticsView());
    }
}
```

See [PLUGIN_DEVELOPMENT.md §LspDiagnosticsPanel](./PLUGINS.md) for the full 50-line example.

---

## Agents

### 25a. Add a new builtin agent (a mode)

An agent is the one extension axis with **no** menu to keep in sync: the
onboarding wizard's picker (`/setup`) and both `/agent` commands project from
`IAgentRegistry`, so a registered agent appears in all of them with no edit
(#582). Two files, two lines each.

**1. Declare it** — a factory next to `CodeDefault` in
`src/Harbor.Abstractions/Agents/AgentDefinition.cs`:

```csharp
public static AgentDefinition ReviewDefault(string model, string providerId) => new(
    AgentName.Create("review"),
    "Review",
    "Read-only reviewer. Comments on a diff; never edits.",
    model,
    providerId,
    // A read-only agent: start from PermissionRuleset.Default and DENY what it
    // must not do, rather than re-listing what it may. Naming tools to allow is
    // the part that rots.
    PermissionRuleset.Default.Merge(new PermissionRuleset(new PermissionRule[]
    {
        new("write", "*", PermissionAction.Deny),
        new("edit", "*", PermissionAction.Deny),
    })));
```

`Merge` is last-wins on duplicate `tool:pattern` keys, so the delta above
overrides the `Default` rows for `write` and `edit` and inherits everything
else — including rows added to `Default` later. `PlanDefault` and
`ExploreDefault` predate this and still hand-list their rules; that is a known
divergence, not a pattern to copy.

**2. Register it** — in `ToolsCatalog.CreateAgentRegistry`
(`src/Harbor.Hosting/Modules/ToolsCatalog.cs`):

```csharp
ab.AddAgent(AgentDefinition.ReviewDefault(modelId, providerId));
```

That is the whole job. It is now reachable as `/agent review`, from the setup
wizard, as a `DefaultAgent` in `config.json`, and — if you set
`IsSubAgent: true` — as `task(review)`, because `TaskTool` validates
sub-agents against the registry too.

`BuiltinAgentPickerProjectionRules` in
`tests/Harbor.Architecture.Tests/` fails if a picker ever starts spelling an
agent name again, and `Onboarding_Offers_An_Agent_That_Exists_In_No_Hand_Written_List`
plants a fourth agent to prove the menu really is a projection.

---

## Sessions

### 26. List saved sessions

```bash
$ dotnet run --project apps/Harbor.App.Cli -- sessions
abc123  2026-07-16 14:23  Code review of AgentLoop.cs     17 msgs
def456  2026-07-15 09:11  Refactor PermissionService      8 msgs
```

### 27. Trigger compaction manually

Compaction срабатывает автоматически когда сессия близка к context window.
Программно — через `ICompactionService`:

```csharp
var compaction = sp.GetRequiredService<ICompactionService>();
if (compaction.ShouldCompact(messages, model))
{
    var result = await compaction.CompactAsync(sessionId, messages, model, ct);
    await result.Match(
        ok => session.AppendMessageAsync(ok.SummaryMessage, ct),
        err => { logger.LogWarning(err); return Task.CompletedTask; });
}
```

### 28. Branch a session

```csharp
// Harbor.Application.Sessions.SessionForkService — the ONE fork.
// upToMessageId is an INCLUSIVE cut point; null copies the whole history.
var forked = await new SessionForkService().ForkAsync(store, sessionId, upToMessageId);
// forked.Value.Session.ParentSessionId == sessionId
// forked.Value.Copied                      == messages written into the child
```

The child is stamped with `ParentSessionId` and titled `Fork of {parent title}`, and
copied messages keep their original ids — so a message named in the parent is
namable in the child, and `/tree` renders the fork indented under its parent.

The UI framework reaches this same service through the `ISessionForker` port
(`Harbor.Ui.Framework.Abstractions/Forking/`, adapted by `SessionForkerAdapter` in
the Avalonia composition root). It used to carry a hand-written second copy, which
drifted until a desktop fork set no lineage, persisted no title and regenerated
every copied message id — issue #670, closed by deleting the copy.

### 28a. Orchestrate agents: `task` spawn + `session_read` + `session_steer`

Two different relations — do not mix them. `task` is parent→child: the sub-agent
(`explore`, `plan`, …) runs in an isolated session with no visibility into yours
and only its final report comes back. `session_read` / `session_steer` are
peer-to-peer supervision (#165): parallel sessions inspecting each other and
delivering directives. Rule of thumb: fan out with `task`, check with
`session_read`, intervene with `session_steer`. Full arg reference:
[`task`](./REFERENCE.md) and the `session_read` / `session_steer`
entries in the [per-tool reference](./REFERENCE.md).

Sketch 1 — background fan-out, keep working while the children run:

```jsonc
// Turn 1 — two independent recon passes, detached. Each returns immediately:
// "[sub-agent 'explore' started in background as task_1 — continue other work;
//  its final report will arrive as a follow-up message]"
{"agent": "explore", "prompt": "Map every ITool implementation under src/Harbor.Tools.Builtin/Tools/ — one line per tool: name + what it does.", "background": true}
{"agent": "explore", "prompt": "List every place that calls .Result on a Task under src/ — file:line per hit.", "background": true}
```

```jsonc
// Turn N — a background child is quiet; check the peer WITHOUT pulling its transcript.
{"id": "<peer-session-id>", "include_transcript": false}
```

Background reports need no polling — they arrive as a follow-up message. `session_read`
is for the cases the report does not cover: a peer spawned by someone else, or a
verdict check before you steer. The peer id comes from the `task` finish envelope
(`[sub-agent '…' finished — session <id>, …]`) or from `sessions`.

Sketch 2 — verdict first, steer only when needed:

```jsonc
// Status + last 10 transcript lines. Outcome is succeeded / stopped / failed / unknown;
// "steered by:" lists who already steered this session.
{"id": "<peer-session-id>", "limit": 10}
```

```jsonc
// Stuck peer went down the wrong path — change its task (approval-gated, Ask by default).
{"id": "<peer-session-id>", "operation": "redirect", "instruction": "Stop refactoring; just report the failing tests."}

// Finished peer, refined brief — re-run re-uses its context, nothing was aborted.
{"id": "<peer-session-id>", "operation": "restart", "instruction": "Same audit, but only under src/Harbor.Storage."}

// Default operation is message: share context or a result, no task change.
{"id": "<peer-session-id>", "instruction": "Also check the retry paths — my pass found none under src/Harbor.Storage."}
```

Guards that bite if you skip them:

- `prompt` must be fully self-contained (paths, constraints, what to report back) —
  the child sees none of your context, and nesting is refused: a sub-agent that
  calls `task` gets an error, not a grandchild.
- `session_read` is a point-in-time snapshot (`revision` = message count): a `working`
  session keeps streaming while you read, so re-read before acting. Tail is capped
  (default 20, max 50 entries; 1200 chars per entry).
- `session_steer` never steers your own session and never your supervisor (the session
  that steered you — tracked via the `[steer-from:]` trailer, depth-1). Delivery is
  durable: the directive is appended to the peer's history and picked up on its next
  run — a live run is never interrupted.

Related work: parent-mediated steering exists elsewhere — Codex has it
(`spawn_agent` / `followup_task` / `send_message` in codex-rs, `/agent` threads),
so top-down delegation is not the novelty here. The difference is the level:
`session_read` / `session_steer` are tools in the agents' own hands — a peer agent
itself decides to inspect a neighbor and steer it, plus the supervision protocol
around it (verdicts, provenance trailer, depth-1 guard). A shared event bus on the
Codex side is still an open feature request (#21027).

---

### 28b. Decide who may call a skill (the invocation policy)

A skill is a NAME, a DESCRIPTION and a policy — "when may this be called". The
policy is declared where the skill is declared: the front-matter of the skill
file. Two flags, and a skill that declares neither is callable by both.

```markdown
<!-- .harbor/skills/release/SKILL.md -->
---
name: release
description: Cut a release and walk the checklist
model-invocable: false
---

# Release checklist
...
```

`model-invocable: false` keeps the skill from the model: it is not listed in the
prompt's `<available_skills>` block, and the `skill` tool refuses to load it with
the reason. `user-invocable: false` is the mirror — a prompt fragment the model
should follow on its own, which would only be noise in a human's command list.

The decision is made once, in the skill registry
(`src/Harbor.SessionContext/Skills/SkillRegistry.cs`): it merges the catalogs of
every registered `ISkillProvider`, deduplicates them by name under the providers'
DECLARED `Priority`, and applies the policy. The model-facing catalog (the
prompt) and the model-facing call (the tool) read that one registry, so they
cannot disagree about which skills exist.

A second source of skills — a plugin's bundled catalog, a remote service — is
another `ISkillProvider` with a name and a rank. It joins the merge without a
change to the workspace provider: the project-over-global rule stays inside the
provider that owns the two roots, and the registry's rule is about providers
competing with each other.

The per-request layer is the invocation MATRIX
(`src/Harbor.SessionContext/Skills/SkillPolicyMatrix.cs`): rows that say which
skills a given (source, mode, category) admits. It is data, it narrows and never
widens, and a request no row matches is not narrowed at all.

---

## Permissions

### 29. Deny `bash` for `plan` agent

```csharp
var planRuleset = new PermissionRuleset(new[]
{
    new PermissionRule("bash", "*", PermissionAction.Deny),
    new PermissionRule("write", "*", PermissionAction.Deny),
    new PermissionRule("edit", "*", PermissionAction.Deny),
    new PermissionRule("*", "*", PermissionAction.Allow),   // read-only otherwise
});
```

### 30. Ask before `write` to `*.env`

```csharp
new PermissionRule("write", "*.env", PermissionAction.Ask),
new PermissionRule("write", "*.env.*", PermissionAction.Ask),
new PermissionRule("write", "*secret*", PermissionAction.Ask),
new PermissionRule("write", "*", PermissionAction.Allow),
```

User sees:

```
[permission] write wants to access .env.production
  [a] allow  [d] deny  [A] always allow
```

### 31. Glob patterns in permission rules

```csharp
new PermissionRule("read",  "src/*",          PermissionAction.Allow),
new PermissionRule("read",  "node_modules/*", PermissionAction.Deny),
new PermissionRule("read",  "*.env",          PermissionAction.Ask),
new PermissionRule("read",  "*",              PermissionAction.Allow),
```

Matching is first-wins (in array order); `*` matches any path segment.

---

## Performance

### 32. Use `FrozenDictionary` after registry freeze

```csharp
private FrozenDictionary<ToolName, ITool>? _frozen;

public void Freeze()
{
    _frozen = _tools.ToFrozenDictionary();
}

public Result<ITool> GetTool(ToolName name)
{
    var frozen = _frozen;
    if (frozen is not null && frozen.TryGetValue(name, out var t))
        return Result.Success(t);
    return Result.Failure<ITool>($"Tool '{name}' not registered.");
}
```

Frozen lookup = ~0.18 µs (vs ~0.4 µs for `ConcurrentDictionary`).

### 33. Pool a `StringBuilder` for streaming coalesce

```csharp
using var buf = StringBuilderPool.Rent(4096);
await foreach (var evt in client.StreamAsync(request, ct))
{
    if (evt is TextDeltaEvent td) buf.Builder.Append(td.Delta);
}
partial = partial.AppendText(buf.ToString());
buf.Builder.Clear();
```

### 34. Guard `LogTrace` with `IsEnabled`

Hot path — `LogTrace` вызывается на каждый streaming event. Без guard'а
выделяется `object?[]` под параметры каждый раз.

```csharp
if (_logger.IsEnabled(LogLevel.Trace))
{
    _logger.LogTrace("Stream event: {EventType}", evt.GetType().Name);
}
```

### 35. Use `ArrayPool<T>` for transient buffers

```csharp
byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
try
{
    int n = await stream.ReadAsync(buffer.AsMemory(0, 8192), ct);
    // ...process buffer[0..n]
}
finally
{
    Array.Clear(buffer, 0, 8192);  // don't keep refs alive
    ArrayPool<byte>.Shared.Return(buffer);
}
```

### 36. Use `StringPool` for highly-repeated strings (tool names)

```csharp
// Tool names are highly repeated — intern via StringPool.
string internedName = StringPool.Shared.GetOrAdd(name);
```

### 37. Use `Utf8JsonReader` instead of `JsonDocument.Parse` per line

```csharp
// ❌ SLOW — allocates per line
using var doc = JsonDocument.Parse(line);

// ✅ FAST — zero alloc, span-based
var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(line));
while (reader.Read())
{
    if (reader.TokenType == JsonTokenType.PropertyName
        && reader.ValueTextEquals("type"))
    {
        reader.Read();
        string type = reader.GetString()!;
        // dispatch on type
    }
}
```

### 38. Manual `for` loop instead of `foreach` on hot path

`foreach` на `IEnumerable<T>` аллоцирует enumerator. На hot path — `for` + индекс:

```csharp
var snapshot = _subscriptions;
int n = snapshot.Length;
for (int i = 0; i < n; i++)
{
    await snapshot[i].Handler(@event, ct).ConfigureAwait(false);
}
```

### 39. ConfigureAwait(false) everywhere in library code

```csharp
await _eventBus.PublishAsync(evt, ct).ConfigureAwait(false);
await client.StreamAsync(request, ct).ConfigureAwait(false);
```

193 occurrences in Harbor — enforced by analyzer. Без него в library коде
`SynchronizationContext` host'а захватывается и убивает throughput.

### 40. Pre-size `List<T>` when capacity is known

```csharp
// ❌ List grows by doubling — log(n) reallocations
var list = new List<ToolDescriptor>();

// ✅ Pre-size if you know the upper bound
var list = new List<ToolDescriptor>(capacity: frozen.Count);
```

---

## See also

- [PATTERNS.md](./QUALITY_AND_GUARDS.md) — где какой паттерн применяется и почему.
- [ANTIPATTERNS.md](./QUALITY_AND_GUARDS.md) — 30+ "не делайте так" с примерами.
- [PLUGIN_DEVELOPMENT.md](./PLUGINS.md) — глубокий разбор плагинов.
- [DEVELOPMENT.md](./DEVELOPMENT.md) — workflow add-feature / debug / profile.
- [QUALITY_AND_GUARDS.md](./QUALITY_AND_GUARDS.md) — 45 known violations.
