# Architecture

> High-level design of Harbor. For full details, see [docs/specs/](./specs/).
>
> **Связанные документы:**
> - [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) — canonical Clean / Hexagonal / Onion layering rules + the allowed/forbidden ProjectReference matrix, enforced by `Harbor.Architecture.Tests`.
> - [PATTERNS.md](./QUALITY_AND_GUARDS.md) — каталог из 9 паттернов с примерами кода.
> - [ANTIPATTERNS.md](./QUALITY_AND_GUARDS.md) — 40 "не делайте так" с примерами.
> - [EXAMPLES.md](./EXAMPLES.md) — 40+ рецептов.
> - [QUALITY_AND_GUARDS.md](./QUALITY_AND_GUARDS.md) — 45 known violations + §ARCH-001..§ARCH-NNN layering audit.

## Design goals

1. **Modular** — every concern behind an interface, swappable via DI.
2. **NativeAOT-ready** — Core can be AOT-compiled; TUI runs JIT.
3. **Low memory** — <30MB RSS idle target (vs 1GB+ for Node.js equivalents).
4. **Plugin-extensible** — tools, providers, agents, UI all extensible.
5. **Testable** — ~1350 tests across 37 test projects; interfaces make mocking easy.

## Solution structure

```
Harbor.slnx                          (.sln не существует; есть ещё Harbor.Samples.slnx)
├── apps/
│   ├── Harbor.App.Cli/              (entry point, DI wiring, ReplRunner, TuiMode)
│   └── Harbor.App.Avalonia/         (cross-platform desktop GUI)
├── src/                             (53 проекта на диске — 52 в Harbor.slnx + Harbor.CodeGen build-tool; representative subset below)
│   ├── Harbor.Abstractions/         (contract surface: no Harbor deps except Contracts; 7 NuGet, gated — см. AGENTS.md)
│   ├── Harbor.Abstractions.Contracts/ (models/formatters; бывший Harbor.Domain)
│   ├── Harbor.Application/          (config, resources, skills, fs + git probes)
│   ├── Harbor.AgentRuntime/         (Agents + Pipeline + Resilience, #1623)
│   ├── Harbor.SessionContext/       (compaction, prompt, tracker, #1624)
│   ├── Harbor.ChangeTracking/       (verified-change pipeline, #1616)
│   ├── Harbor.Ui.Framework*/        (generic TEA state + VMs + services + rendering, 6 проектов; Harbor product UI state/panels live in Harbor.Ui.App)
│   ├── Harbor.Storage.Jsonl|Memory|Sqlite/
│   ├── Harbor.Providers.Anthropic|OpenAI|Ollama|OpenAiCompatible|Shared/
│   ├── Harbor.Plugins.{Abstractions..Runtime,Host}/  (8 проектов plugin pipeline)
│   ├── Harbor.Ipc.{Abstractions,Client,Server,InProcess,Operations}/
│   ├── Harbor.Terminal.Abstractions/ (контракты TUI: ITuiRenderer, ITuiPlugin, ViewRegistry, …)
│   ├── Harbor.Tui.{AnsiPlain,CellForge(+.Engine),CellForge.Syntax,CellForge.Prompts,CellForge.Primitives}/
│   ├── Harbor.Tools.Builtin/        (25 builtin tools в Tools/)
│   └── … (Telemetry.*, Logging, Extensions, Hosting, CodeGen и др.)
├── contrib/                         (optional components: tui/, apps/, scripting/, tests/;
│                                     + the vendored ConsoleEx tree, moved out of the
│                                     product — ADR-019)
├── tests/                           (38 test csproj dirs incl. benchmarks + E2E harnesses)
├── providers/                       (13 JSON LLM provider configs)
├── specs/                           (docs/specs/: 19 файлов — 18 design documents + README; top-level specs/ no longer exists)
└── docs/                            (architecture, development guides)
```

## Layered architecture

> **Canonical reference:** [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) — the
> authoritative matrix of allowed and forbidden `<ProjectReference>` edges, mechanically
> enforced by `tests/Harbor.Architecture.Tests` (143 files / 874 `[Test]` methods —
> see [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) §5 for the current count).
> The diagram below is the TL;DR; the full rules, Mermaid
> diagram, and audit history live in that document.

Harbor follows **Clean / Hexagonal / Onion Architecture** — dependency direction is
inward only. The innermost layer (Domain) references no other Harbor assembly —
only BCL plus a gated set of 7 NuGet packages (см. `Harbor.Abstractions` ниже и
the compiled `check-abstractions-contract` gate).

```
┌─────────────────────────────────────────────────────────────────┐
│  PRESENTATION (UI / CLI)                                        │
│  - Harbor.App.Cli (composition root) / Harbor.App.Avalonia      │
│  - contrib: App.Wpf / App.Maui / App.Blazor                     │
│  - In-solution TUI backends: plain, ansi, cellforge (legacy alias consoleex) │
│    — projects Harbor.Tui.AnsiPlain, Harbor.Tui.CellForge(+.Engine/.Syntax/  │
│    .Prompts/.Primitives); TUI contracts live in                            │
│    Harbor.Terminal.Abstractions (Presentation)                              │
│  - contrib/tui (optional, NOT in the default build): Spectre,               │
│    Spectre.Fullscreen, SpectreTui, TerminalGui, Termina, RazorConsole, Sixel │
│  Depends on: Application + Abstractions                         │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ uses
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  APPLICATION (use cases, orchestration)                         │
│  - Harbor.Application (config, resources, skills, fs + git)     │
│  - Harbor.AgentRuntime (Agents + Pipeline + Resilience, #1623)  │
│  - Harbor.SessionContext (compaction, prompt, tracker, #1624)   │
│  - Harbor.ChangeTracking (verified-change pipeline, #1616)      │
│  - Harbor.Registries                                            │
│  - Harbor.Plugins.{Runtime, Hosting, Registration, …}           │
│  - contrib/scripting: Harbor.Scripting.* (ScriptHost, Bridge)   │
│  Depends on: Abstractions ONLY (AgentRuntime,                   │
│            SessionContext and ChangeTracking ride Application   │
│            too, per ADR-018)                                    │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ implements
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  INFRASTRUCTURE (adapters, I/O, external services)              │
│  - Harbor.Storage.Jsonl / Memory / Sqlite                       │
│  - Harbor.Providers.OpenAiCompatible / Anthropic / OpenAI /     │
│    Ollama / Shared                                              │
│  - Harbor.Tools.Builtin (все 14 инструментов в одном проекте,   │
│    каталог Tools/)                                              │
│  - MCP-клиент — src/Harbor.Tools.Builtin/Tools/Mcp/             │
│  Depends on: Abstractions ONLY (NOT Application)                │
└─────────────────────────────────────────────────────────────────┘
                                  ▲
                                  │ declares
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│  DOMAIN / ABSTRACTIONS (the hexagon core)                       │
│  - Harbor.Abstractions (interfaces, events, value objs,         │
│    IAgent, IAgentRunner, IAgentLoop, ITool, IToolRegistry,      │
│    ILlmClient, ISessionStore, IProviderRegistry, IAgentRegistry,│
│    IEventBus, IPermissionService, ICompactionService,           │
│    PermissionRuleset, Identifiers, Plugins/IPlugin, …)          │
│  - Harbor.Abstractions.Contracts (models; namespace            │
│    `Harbor.Abstractions.Models`; бывший Harbor.Domain.dll —     │
│    переименован в F1 decoupling, ADR-007, commit fa8d3ae)       │
│  Depends on: no other Harbor assembly (BCL + 7 gated NuGet —    │
│              CSharpFunctionalExtensions, MemoryPack, ZLinq +     │
│              ZLinq.DropInGenerator, three                       │
│              Microsoft.Extensions.*.Abstractions; gate:          │
│              harbor-gates check-abstractions-contract)          │
│                                                                 │
└─────────────────────────────────────────────────────────────────┘
```

**Key layering invariants** (enforced by `Harbor.Architecture.Tests` — reflection rules
+ NetArchTest + `FullLayerMatrixTests` data-table over all main-solution src assemblies):

> **Update 2026-10-21: the Application layer is being decomposed (variant A).**
> `Harbor.Application` was one 14-area, 19.5k-line project; the owner decided on
> 2026-10-16 to split it into five assemblies. `Harbor.AgentRuntime` (#1623),
> `Harbor.SessionContext` (#1624), `Harbor.ChangeTracking` (#1616) and
> `Harbor.PolicyConfig` (#1625) have landed; #1626 (`Intelligence`) is open. The
> decision, the
> rejected variants and the sequencing are recorded in
> [ADR-018](adr/ADR-018-harbor-application-split-variant-a.md); the enforced truth
> stays the matrix in
> [ARCHITECTURE_LAYERS.md §5.4](./ARCHITECTURE_LAYERS.md).

> **Update 2026-10-20: the SharpConsoleUI renderer is out of the product.**
> `Harbor.Tui.NickConsoleEx` (id `nickconsoleex`) and the vendored
> `nickprotop/ConsoleEx` submodule moved to `contrib/`: unmaintained, not built
> by CI, not published, and no `ProjectReference` from `src/` or `apps/` points
> at them any more. The product ships two renderers, CellForge and AnsiPlain,
> and `HARBOR_TUI=nickconsoleex` selects nothing. The decision and the measured
> cost are recorded in
> [ADR-019](adr/ADR-019-vendored-sharpconsoleui-renderer-leaves-the-product.md).

> Историческая заметка: этот раздел раньше называл `Harbor.Tui.Abstractions`
> проектом слоя Domain. Такого проекта нет — у него нет `.csproj`, нет каталога
> в `src/`, нет строки в матрице. Контракты TUI живут в
> `Harbor.Terminal.Abstractions` (Presentation); см.
> [ARCHITECTURE_LAYERS.md §1](./ARCHITECTURE_LAYERS.md) (примечание как здесь).

1. `Harbor.Abstractions` references no other Harbor assembly.
2. `Harbor.Terminal.Abstractions` (Presentation; бывший `Harbor.Tui.Abstractions`,
   переименован) references only `Harbor.Abstractions`.
3. `Harbor.Application` and `Harbor.Registries` each reference only Domain and
   not each other; never Infrastructure or Presentation.
4. `Harbor.Plugins.*` reference Domain (NOT Application). The plugin host's
   out-of-process route is default since #1055, so no in-process compile edge
   is implied here.
5. contrib `Harbor.Scripting` references `Harbor.Abstractions` only (NOT `Harbor.Application`).
6. `Harbor.Providers.*` references `Harbor.Abstractions` only (NOT `Harbor.Application`).
7. `Harbor.Storage.*` references `Harbor.Abstractions` only (NOT `Harbor.Application`).
8. `Harbor.Tools.Builtin` references `Harbor.Abstractions` only (NOT `Harbor.Application`).
9. `Harbor.Tui.*` concrete renderers reference `Harbor.Abstractions` +
   `Harbor.Terminal.Abstractions` plus the UI-framework Presentation siblings
   they actually consume — never Application, never Infrastructure
   (см. ARCHITECTURE_LAYERS.md §2; prose — не гейт, гейт — матрица).
10. `apps/Harbor.App.Cli` references everything — it is the Composition Root
    (composition root'ы `apps/*` вне матрицы; исключения также CodeGen и Plugins.Host exe).

See [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) for the full allowed/forbidden
matrix and [QUALITY_AND_GUARDS.md](./QUALITY_AND_GUARDS.md) §ARCH-001+ for the
audit trail of violations found and fixed.

## Key architectural decisions

### 1. Abstractions-first

`Harbor.Abstractions` has no Harbor dependencies except `Harbor.Abstractions.Contracts`,
plus a gated set of 7 NuGet packages (`CSharpFunctionalExtensions`, `MemoryPack`,
`ZLinq` + `ZLinq.DropInGenerator`, three `Microsoft.Extensions.*.Abstractions`;
gate: the compiled `check-abstractions-contract` gate). All interfaces, models, events live here. Plugins and external code can reference just this package.

### 2. Event bus decoupling

Core publishes `AgentEvent` instances to `IEventBus`. Subscribers (TUI, loggers, plugins) receive typed events. This decouples Core from TUI — TUI can be swapped, run in another process, or skipped entirely.

```
AgentLoop → IEventBus.PublishAsync(event) → subscribers
                                            ├── TUI renderer
                                            ├── Logger
                                            └── Plugin handlers
```

**Queue-age instrumentation (#47).** Queue length alone lies — 100 events that
drain instantly are fine, 3 events behind a 200 ms handler are not. The bus
therefore keeps, for the slow path only, the monotonic (never wall-clock)
submission→fan-out-complete duration of every completed publish: a fixed-capacity
256-sample ring (O(1) retained), exposed through the `IEventBusQueueMetrics` port
in `Harbor.Abstractions` — published count, inflight count, oldest-pending age,
max, and p50/p95/p99. `EventBusQueueAgeReporter` (in `Harbor.Telemetry.Core`,
wired in the composition root) polls that port and exports
`eventbus.dispatch.duration.ms` / `eventbus.queue.oldest.pending.age.ms` /
`eventbus.publish.inflight` / `eventbus.publish.count` on the canonical
`Harbor.Telemetry` Meter, plus one Debug line per report so
`harbor logs --last` shows the distribution with no debugger attached. Metric
names are listed in
[src/Harbor.Telemetry.Core/README.md](../src/Harbor.Telemetry.Core/README.md#metric-names-stable).

### 3. Strategy pattern everywhere

Every swappable component is an interface:
- `ILlmClient` — LLM provider (Anthropic, OpenAI, OpenAI-compatible, etc.)
- `ITool` — tool implementation (read, write, bash, custom)
- `ITuiRenderer` — TUI rendering (ANSI, Terminal.Gui, custom)
- `ISessionStore` — storage backend (JSONL, SQLite, future)
- `ISystemPromptBuilder` — prompt assembly

### 4. Registry pattern

Three registries:
- `IProviderRegistry` — LLM clients, lazy-loaded.
- `IToolRegistry` — tools, filtered by permission.
- `IAgentRegistry` — agent definitions: the builtins declared in `AgentDefinition`, plus any a plugin contributed. The set is read from the registry, never restated at a use site.

### 5. Result<T> for error handling

Operations that can fail return `Result<T>` from CSharpFunctionalExtensions:
- No exceptions for expected failures.
- Composable: `result.Bind(...)`, `result.Match(...)`, `result.Ensure(...)`.
- Strongly-typed errors.

### 6. Value objects for identifiers

Strongly-typed IDs prevent mixing up `string` IDs:
- `SessionId`, `MessageId`, `ToolCallId`
- `ProviderId`, `ModelRef` (e.g. `anthropic/claude-opus-4`)
- `ToolName`, `AgentName`

All are `ValueObject` subclasses with `Create()` (throws) and `TryCreate()` (returns Result).

### 7. Permission system

`PermissionRuleset` evaluates `(toolName, argPath)` → `Allow|Ask|Deny`:
- Glob patterns: `src/*`, `*.env`, `*`.
- Per-agent defaults: `code`, `plan`, `explore`, `ask`, `architect`, `debug`, `orchestrator`.
- Mergeable: user config overrides defaults.

### 8. Plugin contract

```csharp
public interface IPlugin
{
    string Name { get; }
    Version Version { get; }
    Version RequiredHarborVersion { get; }   // contract field on IPlugin
    void Initialize(PluginContext context);
    Task ShutdownAsync(CancellationToken ct = default);
}
// ... + IToolPlugin / IProviderPlugin / IAgentPlugin /
// ITuiPlugin (closed seam #564 — collected, never rendered; use ITuiPanelPlugin) —
// полный контракт: src/Harbor.Abstractions/Plugins/IPlugin.cs
```

Two loading paths:
- **In-process CS-source (default):** `.cs` files dropped in `~/.harbor/plugins/`
  are compiled in-memory by Roslyn (`Harbor.Plugins.Runtime/CsPluginLoader.cs`)
  and cached on disk by source SHA-256 (`Harbor.Plugins.Compilation/CachingCompiler.cs`).
- **Out-of-process:** `Harbor.Plugins.Host` is a standalone exe hosting plugins
  over MCP stdio (`McpPluginLoadHost`, `McpStdioServer`).

`RequiredHarborVersion` is enforced at the registration boundary, the one seam both
loading paths pass through: a plugin that declares a newer Harbor than the one
running is refused before it is initialized (#1721,
`src/Harbor.Plugins.Abstractions/PluginCompatibility.cs`).

### 9. JSONL session storage

- Append-only, atomic writes.
- No native dependencies (no SQLite).
- Git-friendly (text format, line-by-line).
- Branching via `parentId` pointers (planned).

```jsonl
{"type":"session","version":1,"id":"abc","projectId":"...","directory":"/home/user/project",...}
{"type":"message","id":"m1","role":"user","createdAt":"...","payload":{"content":"Hello",...}}
{"type":"message","id":"m2","role":"assistant","createdAt":"...","payload":{"parts":[{"type":"text","text":"Hi!"}],...}}
```

#### Session cost is priced by the core, displayed by the UI (#653)

A message history records tokens, never the rates the provider billed them at.
So the price of a session can only be formed where the model is known — the core
resolved `ModelInfo` to make the call, and `ModelInfo.Pricing` carries its rates
(including the separate, much cheaper cache-read/cache-write rates).

- `Pricing.CalculateCost(Usage)` (`Harbor.Abstractions.Contracts`) is the single
  implementation of the formula.
- `SessionMetadata.AddUsage(Usage, Pricing)` is the single fold that turns one
  turn's usage into money; `ISessionContext.UpdateStatsAsync` takes the pricing
  because the caller is the only party that knows the model.
- The running total leaves as `SessionStatsEvent` (once per turn) and is
  mirrored into the store's metadata record. The reducers ASSIGN it; no
  presentation assembly prices anything, and
  `tests/Harbor.Architecture.Tests/CostPricedInCoreRules.cs` fails the build if
  one starts.
- `SessionMetadata.IsCostKnown` carries the core's answer to "does this model
  publish a price at all". A model that does not (Ollama, or a paid provider
  whose catalogue entry carries no rates) publishes a cost *floor* flagged
  false, and the status bar renders an em dash: a `$0.0000` there is a claim
  ("this was free") that nothing downstream can tell from a truth.
- `SessionStatsAggregator` (the JSONL derive path) cannot price — it has no
  rates — and therefore reports `IsCostKnown: false` instead of a bare `0`.

#### Paid and occupied are two numbers (#651)

`Usage.InputTokens` is the size of ONE request's whole input: the provider
re-reads the system prompt and the entire history on every turn. Summing it
therefore yields the bill, not the window — on turn N it reads as N × the
context, and the reported case (six messages, `61.6k↑`) was six full requests
while the prompt never grew. The sum is *not* a bug: an uncached provider bills
it, and hiding it means lying about money. What was wrong is one figure doing
both jobs.

- **Paid** — `SessionMetadata.TokensInput` — the cumulative sum, and the basis
  the core prices with. The cost cell and every bill-shaped view (the per-turn
  bar chart, the token-breakdown panel, `session_read`) keep it.
- **Occupied** — `CostSnapshot.ContextTokens` — the prompt size of the request
  the provider last accepted, taken from `StepFinishEvent.Usage.InputTokens`.
  The status cell's `↑` shows it; the ctx bar beside it already read the same
  figure (#630), so the row can no longer contradict itself.
- `ContextUsage.DisplayedInputTokens` is the single resolution rule, shared by
  every surface: the occupied figure when a request has been seen in this
  process, the session total otherwise. A message history records tokens, never
  the shape of a request, so a restored session cannot reconstruct it — the
  fallback is the degradation, and the live path never takes it.

### 10. Generic OpenAI-compatible adapter

90% of LLM providers speak OpenAI-compatible API. The `OpenAiCompatibleLlmClient` handles:
- Streaming SSE
- Tool calls (function calling)
- Reasoning models (o1, o3, DeepSeek-R1)
- Provider-specific quirks (DeepSeek, Groq, Mistral)

Provider config is JSON:
```jsonc
{
  "id": "openrouter",
  "baseUrl": "https://openrouter.ai/api/v1",
  "apiType": "openai-compatible",
  "modelsUrl": "https://openrouter.ai/api/v1/models",
  "modelMapping": { "id": "id", "contextWindow": "context_length" }
}
```

## Code principles

Harbor следует строгим принципам OOP/SOLID/GoF/FP/ROP/perf. Полный аудит с примерами нарушений и рекомендациями — [docs/QUALITY_AND_GUARDS.md](./QUALITY_AND_GUARDS.md).

### Краткая сводка

| Принцип | Где применять | Эталонные реализации |
|---|---|---|
| **S**RP | Все классы | `HarborAppReducer`, `HarborChatReducer`, `MessageConverter`, `PermissionRuleset` |
| **O**CP | Все switch-dispatch | Strategy-паттерн (`ITool`, `ILlmClient`) |
| **L**SP | Все interface-impls | `JsonlSessionStore`, `MemorySessionStore`, `SqliteSessionStore` — взаимозаменяемы |
| **I**SP | Все интерфейсы | `ITool` (8 методов, все нужны) |
| **D**IP | Все ссылки на модули | Только `Harbor.Abstractions` в зависимостях |
| **FP** — immutability | Доменные модели | `record Session`, `record AgentMessage`, `record HarborUiState` |
| **FP** — pure functions | Reducers | `HarborChatReducer.Reduce`, `Pricing.CalculateCost` |
| **ROP** | Все public APIs что могут ошибиться | `Result<Session>`, `Result<ITool>`, `Result<ProviderId>` |
| **Perf** — pools | Hot paths | `ArrayPool<byte>`, `StringBuilderPool`, `StringPool.Shared` |
| **Perf** — frozen | Read-only collections | `FrozenDictionary` после `Freeze()` |
| **Perf** — span | Парсинг | `IdentifierValidation` (manual char-check) |
| **AOT** | Core/Storage/Providers | `MemoryPack` source-gen, planned `JsonSerializerContext` |

### Чек-лист для PR

См. [docs/QUALITY_AND_GUARDS.md §Antipatterns](./QUALITY_AND_GUARDS.md#antipatterns-what-harbor-forbids).

### Известные нарушения (tech debt)

45 нарушений, 11 критических, разбито по 4 спринта. Полный список — [docs/QUALITY_AND_GUARDS.md §Prioritized plan](./QUALITY_AND_GUARDS.md).

## NativeAOT strategy

**Core** (`Harbor.Abstractions`, `Harbor.Abstractions.Contracts`, `Harbor.Application`, `Harbor.Storage.*`, `Harbor.Providers.*`, `Harbor.Tools.Builtin`) — designed to be AOT-compatible:
- No reflection emit.
- `System.Text.Json` source-gen (planned; MCP уже использует `McpJsonSerializerContext`).
- No `AssemblyLoadContext` collectible.

**TUI** (`Harbor.Tui.AnsiPlain`, `Harbor.Tui.CellForge`, optional `contrib/tui/Harbor.Tui.TerminalGui`) — JIT, runs in-process today; two-process mode planned:
- Can use any library.
- Planned: NDJSON over Unix domain sockets (v0.9, см. ROADMAP).
- Crash isolation — TUI crash doesn't kill Core.

## Performance targets

| Metric | Target | Notes |
|---|---|---|
| Cold start | <50ms | Core only |
| RSS idle | <30MB | Core only |
| Binary size | ~5-7MB | NativeAOT, stripped |
| Token-to-screen latency | <35ms | LLM network dominates |
| Test execution | <2s per project | per-project run; whole-solution test invocation breaks under the MTP host |

## Concrete code flow: one user prompt

Что происходит когда пользователь пишет `harbor ask "Print hello world"`? Пройдём
по каждому слою с реальным кодом.

### Step 1: `Program.cs` → `RunAskAsync`

`apps/Harbor.App.Cli/Program.cs:249`:

```csharp
private static async Task<int> RunAskAsync(string[] args, string? scriptPath = null)
{
    if (args.Length == 0) { Console.Error.WriteLine("Usage: harbor ask <prompt> [--script <path>]"); return 1; }
    string prompt = string.Join(' ', StripLogArgs(args));
    using var host = HostBuilder.Build(args);
    await StartIpcAsync(host.Services).ConfigureAwait(false);
    var runner = new ReplRunner(host.Services.GetRequiredService<ILogger<ReplRunner>>());
    int exitCode = await runner.RunAskAsync(host.Services, prompt).ConfigureAwait(false);
    await StopIpcAsync(host.Services).ConfigureAwait(false);
    return exitCode;
}
```

### Step 2: `HostBuilder.Build` wires DI

`apps/Harbor.App.Cli/Hosting/HostBuilder.cs:27`:

```csharp
public static IHost Build(params string[] args)
{
    // ... create ~/.harbor/{sessions,cache}
    var builder = Host.CreateApplicationBuilder();
    ConfigureLogging(builder, args);
    RegisterCore(builder);                              // AgentLoop, EventBus, registries
    RegisterRegistries(builder, harborDir);             // Tools, Providers, Agents
    RegisterStorage(builder, sessionsDir, sqlitePath);  // Jsonl | Memory | Sqlite
    RegisterTui(builder);                               // plain | ansi | cellforge (+ contrib shells iff HARBOR_WITH_SPECTRE_TUI; см. TuiBackendRegistry)
    RegisterHttpClients(builder);
    return builder.Build();
}
```

`CreateToolRegistry`:

```csharp
var registry = new ToolRegistry();
var tb = new ToolRegistryBuilder(registry);
var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
tb.AddTool(() => new ReadTool(loggerFactory.CreateLogger<ReadTool>()));
tb.AddTool(() => new WriteTool(loggerFactory.CreateLogger<WriteTool>()));
// ... 6 more
registry.Freeze();   // snapshot to FrozenDictionary for O(1) lookups
```

### Step 3: `ReplRunner.RunAskAsync` → `DefaultAgent.PromptAsync`

REPL resolves `IAgent` from DI and calls `PromptAsync(session, prompt, ct)`:

```csharp
// DefaultAgent.PromptAsync (simplified):
public async Task<Result> PromptAsync(ISessionContext session, string prompt, CancellationToken ct = default)
{
    await session.AppendMessageAsync(UserMessage.Create(prompt), ct).ConfigureAwait(false);
    var agent = _agents.GetAgent(session.Session.Agent).Value;
    return await _loop.RunAsync(session, agent, ct).ConfigureAwait(false);
}
```

### Step 4: `AgentLoop.RunAsync` — orchestration

`src/Harbor.Application/Agents/AgentLoop.cs:102`:

```csharp
public async Task<Result> RunAsync(ISessionContext session, AgentDefinition agent, CancellationToken ct = default)
{
    // 1. Resolve provider + model
    var client = _providers.GetClient(ProviderId.TryCreate(agent.ProviderId).Value).Value;
    var model = FindModel(await client.GetModelsAsync(ct).ConfigureAwait(false), agent.Model);

    // 2. Publish agent_start
    await _eventBus.PublishAsync(new AgentStartEvent(session.Session.Id, ..., model), ct)
        .ConfigureAwait(false);

    int turn = 0;
    while (!ct.IsCancellationRequested)
    {
        turn++;
        // 3. Compaction check
        if (_compaction.ShouldCompact(session.Messages, model))
            await _compaction.CompactAsync(...);

        // 4. Build system prompt + tools
        var tools = _tools.ResolveTools(agent.Name.Value, agent.Permission);
        string systemPrompt = await _promptBuilder.BuildAsync(...);

        // 5. Stream LLM with pooled StringBuilders
        var partial = AssistantMessage.Empty(session.Session.Id, model.Id);
        using var textBuffer = StringBuilderPool.Rent(4096);
        await foreach (var evt in client.StreamAsync(request, ct).ConfigureAwait(false))
        {
            switch (evt)
            {
                case TextDeltaEvent td: textBuffer.Builder.Append(td.Delta); break;
                case StepFinishEvent sf: finalUsage = sf.Usage; break;
                // ... tool call accumulation
            }
            await _eventBus.PublishAsync(new MessageUpdateEvent(evt, partial), ct);
        }

        // 6. Execute tool calls (parallel or sequential)
        foreach (var tc in partial.ToolCalls)
        {
            var toolResult = await ExecuteToolCall(tc, session, agent, ct);
            await session.AppendMessageAsync(new ToolResultMessage(...), ct);
        }

        // 7. No tool calls? break.
        if (partial.ToolCalls.Length == 0) break;
    }

    await _eventBus.PublishAsync(new AgentEndEvent(...), ct);
    return Result.Success();
}
```

### Step 5: `ILlmClient.StreamAsync` — HTTP + SSE parsing

`src/Harbor.Providers.OpenAiCompatible/OpenAiCompatibleLlmClient.cs`:

```csharp
public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
{
    using var req = BuildHttpRequest(request);              // POST /v1/chat/completions
    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    resp.EnsureSuccessStatusCode();

    using var stream = await resp.Content.ReadAsStreamAsync(ct);
    using var reader = new StreamReader(stream);

    while (!reader.EndOfStream)
    {
        ct.ThrowIfCancellationRequested();
        var line = await reader.ReadLineAsync(ct);
        if (!line.StartsWith("data: ")) continue;
        var json = line["data: ".Length..];
        if (json == "[DONE]") break;

        using var doc = JsonDocument.Parse(json);
        foreach (var evt in MapChunkToEvent(doc.RootElement))
            yield return evt;                               // ← streaming to AgentLoop
    }
}
```

### Step 6: Tool execution (with permissions)

`AgentLoop.ExecuteToolCall` (simplified):

```csharp
private async Task<ToolResult> ExecuteToolCall(ToolCallPart tc, ISessionContext session, AgentDefinition agent, CancellationToken ct)
{
    var toolResult = _tools.GetTool(ToolName.Create(tc.Name));
    if (toolResult.IsFailure) return ToolResult.Error(toolResult.Error);

    var tool = toolResult.Value;
    var validation = tool.ValidateArguments(tc.Args);
    if (validation.IsFailure) return ToolResult.Error(validation.Error);

    // Permission check
    var perm = await _permissions.CheckAsync(agent.Name.Value, tc.Name, tc.Args, ct);
    if (perm.IsFailure) return ToolResult.Error(perm.Error);
    if (perm.Value.Action == PermissionAction.Deny)
        return ToolResult.Error($"Permission denied for tool '{tc.Name}'.");

    // Execute
    await _eventBus.PublishAsync(new ToolExecutionStartEvent(tc.Id, tc.Name, tc.Args), ct);
    var result = await tool.ExecuteAsync(tc.Args, ctx, ct);
    await _eventBus.PublishAsync(new ToolExecutionEndEvent(tc.Id, result, result.IsError), ct);
    return result;
}
```

### Step 7: Render to terminal

`PlainTuiRenderer` (default for `HARBOR_TUI=plain`) subscribes to events:

```csharp
bus.Subscribe(async (AgentEvent e, CancellationToken ct) =>
{
    switch (e)
    {
        case AgentStartEvent:    Console.WriteLine($"[agent_start] session={e.SessionId}"); break;
        case TurnStartEvent ts:  Console.WriteLine($"[turn_start] turn={ts.TurnIndex}"); break;
        case MessageStartEvent:  Console.WriteLine($"[message_start] id={e.Message.Id}"); break;
        case MessageUpdateEvent mu when mu.LlmEvent is TextDeltaEvent td:
            Console.Write(td.Delta);   // ← streaming to terminal
            break;
        case MessageEndEvent:    Console.WriteLine($"\n[message_end] id={e.Message.Id}"); break;
        case AgentEndEvent:      Console.WriteLine($"[agent_end] new_messages={e.NewMessages.Count}"); break;
    }
    return Task.CompletedTask;
});
```

### Sequence diagrams (ASCII)

#### Streaming a text response

```
User        ReplRunner     AgentLoop      LlmClient         EventBus        PlainTui
 │              │              │              │                 │               │
 │─"ask hello"─▶│              │              │                 │               │
 │              │─PromptAsync─▶│              │                 │               │
 │              │              │─StreamAsync─▶│                 │               │
 │              │              │              │─POST /v1/chat──▶│               │
 │              │              │              │◀─────SSE chunk 1 (delta "Hel")─│
 │              │              │◀─TextDelta("Hel")───│         │               │
 │              │              │─PublishAsync(MessageUpdate)──▶│               │
 │              │              │              │                 │─onNext()─────▶│
 │              │              │              │                 │               │─Console.Write("Hel")
 │              │              │              │◀─────SSE chunk 2 (delta "lo")──│
 │              │              │◀─TextDelta("lo")────│         │               │
 │              │              │─PublishAsync(MessageUpdate)──▶│               │
 │              │              │              │                 │─onNext()─────▶│
 │              │              │              │                 │               │─Console.Write("lo")
 │              │              │              │◀─────SSE "[DONE]"──────────────│
 │              │              │◀─FinishEvent()│                 │               │
 │              │              │─PublishAsync(MessageEnd)─────▶│               │
 │              │              │              │                 │─onNext()─────▶│
 │              │              │              │                 │               │─Console.WriteLine("[message_end]")
 │              │              │─PublishAsync(AgentEnd)──────▶│               │
 │              │              │              │                 │─onNext()─────▶│
 │              │              │              │                 │               │─Console.WriteLine("[agent_end]")
 │              │◀─Result.Success()──│        │                 │               │
 │◀─exit code 0─│              │              │                 │               │
```

#### Tool execution

```
AgentLoop            ToolRegistry        PermissionService    Tool             EventBus
   │                     │                      │                │                 │
   │─GetTool("read")────▶│                      │                │                 │
   │◀─Result<ITool>──────│                      │                │                 │
   │─ValidateArguments(...)│                    │                │                 │
   │                     │                      │                │                 │
   │─CheckAsync("code","read",{"path":"..."})──▶│                │                 │
   │                     │                      │─Evaluate("read","src/...")       │
   │                     │                      │◀─Allow──────────│                 │
   │◀─Result<Allow>────────────────────────────│                │                 │
   │                     │                      │                │                 │
   │─PublishAsync(ToolExecutionStart)─────────────────────────────────────────────▶│
   │─ExecuteAsync(args, ctx, ct)────────────────────────────────▶│                 │
   │                     │                      │                │─File.ReadAllAsync
   │                     │                      │                │─format lines
   │◀─ToolResult.Success("[0001] using ...")─────────────────────│                 │
   │─PublishAsync(ToolExecutionEnd)──────────────────────────────────────────────▶│
```

#### Compaction

```
AgentLoop          CompactionService     LlmClient         EventBus          SessionStore
   │                    │                    │                 │                  │
   │─ShouldCompact(messages, model)─▶│       │                 │                  │
   │◀───true────────────────────────│       │                 │                  │
   │─PublishAsync(CompactionStarted)─────────────────────────▶│                  │
   │─CompactAsync(sessionId, msgs, model, ct)─▶│              │                  │
   │                    │─BuildSummaryRequest(messages)       │                  │
   │                    │─StreamAsync(summaryRequest)────────▶│                  │
   │                    │◀─TextDelta × N──────────────────────│                  │
   │                    │─BuildSummaryMessage(text)           │                  │
   │◀─Result<CompactionResult>──────│        │                 │                  │
   │─session.AppendMessageAsync(summaryMessage)─────────────────────────────────▶│
   │─PublishAsync(CompactionCompleted { Pruned=12, Saved=8000tok })─────────────▶│
```

## "Why X is designed this way" — 5 key decisions

### 1. Why `Result<T>` (ROP) instead of exceptions?

> **TL;DR**: 1000× faster on the happy path, composable, type-safe.

Exceptions are expensive on the failure path (stack walk, allocation). For *expected*
failures (file not found, invalid args, missing API key) we want cheap signalling.

```csharp
// ❌ Exceptions — slow on failure path
public Session Load(string id)
{
    if (string.IsNullOrEmpty(id)) throw new ArgumentException("id");
    return _store.Load(id) ?? throw new NotFoundException(id);
}

// ✅ Result<T> — cheap, composable
public Result<Session> Load(string? id) =>
    SessionId.TryCreate(id)
        .Bind(sid => _store.GetAsync(sid))
        .Ensure(s => s is not null, "session not found");
```

**Cost**: ~30 ns per `Result.Failure` vs ~30 µs per `throw`. **Composability**:
`.Bind` chains happy-path without nested `if`.

**Tradeoff**: `Result<T>` is a struct (boxing risk); can't easily thread through
`async` returns without allocating `Task<Result<T>>`. Acceptable.

### 2. Why `EventBus` decoupling instead of direct calls?

> **TL;DR**: TUI can be swapped, skipped, or run in another process. Core doesn't know.

Without event bus, `AgentLoop` would call `tui.RenderAsync(event)` directly. Tightly
couples Core to TUI; can't run headless; can't add new subscribers (logger, plugin)
without modifying AgentLoop.

```csharp
// ❌ Direct coupling
public async Task RunAsync(...)
{
    await _tui.RenderAsync(messageStartEvent);
    await _logger.LogAsync(messageStartEvent);
    // ... and again for every new subscriber
}

// ✅ Event bus
public async Task RunAsync(...)
{
    await _eventBus.PublishAsync(messageStartEvent);
    // Subscribers (TUI, logger, plugins) handle it without AgentLoop knowing.
}
```

**Tradeoff**: indirection (1 vtable call per event); subscriber exceptions must be
caught (we use `ImmutableArray` snapshot + dead-subscriber removal).

### 3. Why `FrozenDictionary` after `Freeze()`?

> **TL;DR**: 2× faster lookups vs `ConcurrentDictionary`. Lock-free reads.

`ConcurrentDictionary` is great for write-heavy workloads, but its reads involve
hash-bucket locking. `FrozenDictionary` is built once, then read-only — its lookup
is a single hash + array index.

```csharp
public sealed class ToolRegistry : IToolRegistry
{
    private readonly ConcurrentDictionary<ToolName, ITool> _tools = new();
    private FrozenDictionary<ToolName, ITool>? _frozenTools;

    public Result<ITool> GetTool(ToolName name)
    {
        // Fast path: frozen (lock-free, O(1))
        var frozen = _frozenTools;
        if (frozen is not null && frozen.TryGetValue(name, out var t))
            return Result.Success(t);
        // Slow path: concurrent dict (still O(1), but with locking)
        if (_tools.TryGetValue(name, out var t2))
            return Result.Success(t2);
        return Result.Failure<ITool>($"Tool '{name}' is not registered.");
    }

    public void Freeze() { lock (_frozenLock) _frozenTools = _tools.ToFrozenDictionary(); }
}
```

**Numbers**: `ProviderRegistry.GetClient` = 0.18 µs (frozen) vs ~0.4 µs (concurrent).

**Tradeoff**: post-`Freeze()` writes are invisible until next `Freeze()` call (we
invalidate via `InvalidateFrozenSnapshot()`).

### 4. Why `MemoryPack` for serialization?

> **TL;DR**: 10× faster than `System.Text.Json`, 5× smaller. AOT-compatible.

JSON is human-readable but slow. `MemoryPack` is a binary format with source-generated
formatters — no reflection, no boxing, AOT-friendly.

```csharp
[MemoryPackable]
public sealed partial record Session(
    string Id,
    string ProjectId,
    string Directory,
    /* ... */) { /* ... */ }

// Serialize:
byte[] bytes = MemoryPackSerializer.Serialize(session);

// Deserialize:
Session s = MemoryPackSerializer.Deserialize<Session>(bytes);
```

**Used for**: `Session`, `AgentMessage`, `Usage`, `SessionMetadata` (27 `[MemoryPackable]` refs).

**Tradeoff**: not human-readable (but JSONL storage is text anyway — we keep JSON
for storage and MemoryPack for in-process IPC, planned for v0.7 two-process mode).

### 5. Why TEA (The Elm Architecture) for TUI?

> **TL;DR**: pure reducer = trivially testable. Single source of truth.

TUIs typically spread state across many views (`statusBar.Text = ...`,
`history.AddLine(...)`). Hard to test, hard to time-travel-debug.

```csharp
// ❌ Imperative UI updates
public void OnMessageEnd(MessageEndEvent e)
{
    _history.AddLine(new ChatLine(e.Message.GetText()));
    _statusBar.Status = "idle";
    _inputBox.Enabled = true;
    if (_history.Lines > 100) _history.RemoveFirst();
    // ... 5 more updates scattered across views
}

// ✅ TEA — single pure reducer
public static HarborUiState Reduce(HarborUiState state, AgentEvent e) => e switch
{
    MessageEndEvent me => state
        .AddLine(ChatRole.Assistant, me.Message.GetText())
        .WithStatus("idle"),
    AgentEndEvent => state with { Status = "idle", IsAgentRunning = false },
    _ => state
};
// Views just read HarborUiState, no scattered mutations.
```

**Tradeoff**: more allocations (every event creates a new `HarborUiState` via `with`).
Mitigated by `record` value equality + structural sharing.

---

## Anti-patterns we explicitly avoided

> Full list: [ANTIPATTERNS.md](./QUALITY_AND_GUARDS.md). Top 5:

1. **Exceptions for control flow** — forbidden. Use `Result<T>`.
   (Antipattern #4.)

2. **LINQ on hot path** — forbidden. Use `for` loop or `ZLinq`.
   (Antipattern #17.)

3. **Mutable singletons** — forbidden unless `lock`/`Interlocked`/`ConcurrentDictionary`.
   (Antipatterns #3, #29.)

4. **Reflection in AOT paths** — forbidden. Use source-gen.
   (Antipatterns #20, #30, #31, #32, #33.)

5. **Fire-and-forget async** — forbidden without `.ContinueWith(OnlyOnFaulted)`.
   (Antipattern #9.)

Known existing violations documented in [QUALITY_AND_GUARDS.md](./QUALITY_AND_GUARDS.md)
(45 findings, 11 critical). Don't add more of the same kind.

## Future architecture (v0.9+, two-process)

```
┌─────────────────────────────────────────────────────────────┐
│  Harbor Core (NativeAOT, ~5MB binary, <30MB RSS)            │
│  ┌─────────────────────────────────────────────────────┐    │
│  │  AgentLoop / EventBus / Tools / Providers            │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│                    NDJSON over UDS                           │
│                           │                                 │
└───────────────────────────┼─────────────────────────────────┘
                            │
┌───────────────────────────┴─────────────────────────────────┐
│  Harbor TUI (JIT, Terminal.Gui v2, ~80MB process)            │
│  ┌─────────────────────────────────────────────────────┐    │
│  │  Streaming Markdown / SlashCmds / Input              │    │
│  └─────────────────────────────────────────────────────┘    │
└─────────────────────────────────────────────────────────────┘
```

See [docs/specs/14-architecture-revised.md](./specs/14-architecture-revised.md) for full design.

## References

- [Specifications](./specs/README.md) — 16 detailed design documents.
- [ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) — layering matrix + architecture tests.
- [CLAUDE.md](../CLAUDE.md) — code conventions.
- [AGENTS.md](../AGENTS.md) — guide for AI agents.
- [Development Guide](./DEVELOPMENT.md) — how to contribute.
- [PATTERNS.md](./QUALITY_AND_GUARDS.md) — 9 patterns catalog with code.
- [ANTIPATTERNS.md](./QUALITY_AND_GUARDS.md) — 40 antipatterns we forbid.
- [EXAMPLES.md](./EXAMPLES.md) — 40+ recipes.
