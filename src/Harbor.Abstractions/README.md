# Harbor.Abstractions

The **thin facade** layer of Harbor — interface contracts only. After the round-6 architecture split and the F1 decoupling, this project contains no domain models and no extension helpers; it forwards to `Harbor.Abstractions.Contracts` (namespace-preserved models) only. Infrastructure helpers were *not* re-exported — consumers reference `Harbor.Extensions` directly.

> Design principle: **the facade knows nothing about how it is implemented.** Interfaces, plugin contexts, agent definitions, and the slash-command router contract live here; the implementations live in higher layers (`Harbor.Application`, `Harbor.Registries`, `Harbor.Providers.*`, `Harbor.Storage.*`, `Harbor.Tui.*`).

## Layer

**Domain (facade).** The innermost layer of the [Clean Architecture](../../docs/ARCHITECTURE_LAYERS.md) onion. Every other layer points inward to this one. This project, in turn, points only at `Harbor.Abstractions.Contracts` (the model types its interfaces reference). Architecture tests pin this down:
`Contracts_HasZeroHarborProjectReferences`,
`Extensions_HasZeroHarborProjectReferences` and
`Abstractions_ReferencesOnlyContracts` in
[`tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs`](../../tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs).

## What's in it (post-split)

| Subfolder                         | Contents                                                                                                                                                                                                     |
|-----------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Agents/`                         | `IAgentRunner`, `IAgent`, `IAgentLoop` (interfaces), `IAgentRegistry`, `IAgentRegistryBuilder`                                                                                                               |
| `Events/`                         | `IEventBus`, `IEventSubscriber` (the event-bus interface — the `AgentEvent` discriminated union itself lives in `Harbor.Abstractions.Contracts/Events/`)                                                     |
| `Interaction/`                    | `IUserQuestionService` — the channel the model asks the human a question on, with the question/answer vocabulary beside it (#1759)                                                                          |
| `Permissions/`                    | `IPermissionService` (the rule types live in `Harbor.Abstractions.Contracts/Permissions/`)                                                                                                                   |
| `Plugins/`                        | `IPlugin`, `IToolPlugin`, `IProviderPlugin`, `IAgentPlugin`, `PluginContext`, `IPluginHost` (reserved, no implementor by decision, see #1831)                                  |
| `Providers/`                      | `ILlmClient`, `IProviderRegistry`, `IProviderRegistryBuilder`, plus the LLM-message contract types (`LlmRequest`, `LlmMessage` hierarchy, `LlmContentBlock` hierarchy, `ToolDefinition`)                       |
| `Results/`                        | `ResultErrors` — shared Result failure codes used by contract implementations                                                                                                                                 |
| `Sessions/`                       | `ISessionStore`, `ISessionContext`, `ISystemPromptBuilder`, `SystemPromptContext`, `ContextFile`, `SkillDescriptor` (+ its invocation flags), `ISkillProvider`, `ISkillRegistry`, `SkillCaller`, `ICompactionService`, `CompactionResult`, `ITokenEstimator`, `HeuristicTokenEstimator`, `ITokenTracker` |
| `Tools/`                          | `ITool`, `ToolContext`, `ToolProgressUpdate`, `ToolDescriptor`, `ExecutionMode`, `IToolRegistry`, `IToolRegistryBuilder`, `IMcpRegistry`                                                                     |
| `Tui/`                            | `KeyPress`, `ISlashCommand`, `ICommandContext` (full TUI contracts may still move to `Harbor.Ui.Framework` per Task A2)                           |
| `ZLinqDropInAssemblyAttribute.cs` | Assembly-level source-generator config (kept here because the interfaces' LINQ call sites resolve via ZLinq drop-in)                                                                                         |

Domain models (`Session`, `AgentMessage`, identifiers like `SessionId`/`ModelRef`, `PermissionRuleset`, `Usage`, `Pricing`) now live in **`Harbor.Abstractions.Contracts`** (formerly the separate `Harbor.Domain` project, deleted in the F1 decoupling). All moved files keep their original `namespace Harbor.Abstractions.{Models,Events,Permissions,...};` declarations, so consumer `using`s resolve unchanged.

## What's NOT in it (post-split)

- **No domain models.** `Session`, `AgentMessage`, `ModelInfo`, `Usage`, `Pricing`, `ToolResult`, `ToolResultEntry`, `FileAttachment`, every `AgentEvent` record variant and every derived `LlmEvent` streaming-event type, `PermissionRuleset` / `PermissionRule` / `PermissionAction`, and the identifiers (`SessionId`, `MessageId`, `ToolCallId`, `ProviderId`, `ModelRef`, `ToolName`, `AgentName`) — all live in `Harbor.Abstractions.Contracts`. (This sentence previously said "all 16 … and all 13". The second number was right and the first was stale — 17 direct `AgentEvent` subtypes at the time of writing. Count them in [`Events/AgentEvent.cs`](../Harbor.Abstractions.Contracts/Events/AgentEvent.cs); do not trust a number restated here.)
- **No infrastructure helpers.** `ArrayPoolExtensions.RentScoped<T>`, `StringBuilderPool`, `RentedArray<T>`, `CollectionExtensions.ToFrozenSet<T>` / `ToFrozenDictionary<...>`, `MemoryPackExtensions.ToMemoryPackBytes<T>` / `FromMemoryPackBytes<T>` — all live in `Harbor.Extensions`. The facade does **not** re-export them; add a direct project reference when you need them.
- **No HTTP, no HttpClient, no JSON serialization beyond `JsonElement`/`JsonDocument`.** Provider implementations live in `Harbor.Providers.*` (Infrastructure).
- **No DI registration.** `IServiceCollection` extensions live in `Harbor.Hosting` or composition roots.
- **No Roslyn, no reflection-based activation.** Plugin instantiation lives in `Harbor.Plugins.Instantiation`.
- **No file I/O.** Session storage lives in `Harbor.Storage.*`.
- **No UI code.** TUI renderers live in `Harbor.Tui.*`.
- **No business logic.** The agent loop lives in `Harbor.Application` (split out of `Harbor.Core` in round 5).

If you find yourself adding any of the above to `Harbor.Abstractions`, **stop** — models belong in `Harbor.Abstractions.Contracts`, helpers belong in `Harbor.Extensions`, business logic belongs in `Harbor.Application` / `Harbor.Registries`.

## Dependencies

### Project references

| Project                        | Why                                                                                                                                                                                                                                                                                            |
|--------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Harbor.Abstractions.Contracts` | Interfaces reference contract types: `ITool.ExecuteAsync` returns `Task<ToolResult>` (Contracts), `ISessionStore.AppendMessageAsync` takes `AgentMessage` (Contracts), `IAgentRegistry.GetAgent` returns `AgentDefinition` (Contracts), events are `AgentEvent` (Contracts). `Harbor.Extensions` is deliberately *not* referenced — that would couple interface consumers to pooling helpers they may not use (`Abstractions_ReferencesOnlyContracts`). |

### Package references (the interface-only contracts)

- `CSharpFunctionalExtensions` — `Result<T>`, `ValueObject` (Railway Oriented Programming)
- `MemoryPack` — `[MemoryPackable]` types referenced by interface signatures (`ToolResult`, `AgentMessage`)
- `ZLinq` + `ZLinq.DropInGenerator` — zero-allocation LINQ (replaces `System.Linq` via `<Using Remove="System.Linq"/>`)
- `Microsoft.Extensions.DependencyInjection.Abstractions` — `IServiceCollection` (`PluginContext.Services`)
- `Microsoft.Extensions.Logging.Abstractions` — `ILogger` (`PluginContext.CreateLogger<T>`)
- `Microsoft.Extensions.Configuration.Abstractions` — `IConfiguration` (`PluginContext.Configuration`)

> **`CommunityToolkit.HighPerformance` was removed from this list by #428.** It
> was declared here and reached by nothing — not this project, not
> `Harbor.Abstractions.Contracts`, not one file in `src/`. The `Frozen*` usage it
> appeared to serve is `System.Collections.Frozen`, BCL since .NET 8, and the
> `Span<T>` / `HashData` this list used to justify it with are `System` and
> `System.Security.Cryptography`.
>
> The list above is **checked against the files, not against prose** by
> [the compiled `check-abstractions-contract` gate](../../tools/gates/check-abstractions-contract/main.go),
> which fails when a `<PackageReference>` has no `using` under it or when a
> non-BCL `using` has no `<PackageReference>` over it. Run it with `--report` to
> print the derived census rather than reading this table for it — this list is a
> copy, and a copy of an answer is what goes stale (#933).

> `AllowUnsafeBlocks` is `false`. The facade is 100% safe code.

## Why split? (rationale)

Before the round-6 split, `Harbor.Abstractions` was a god-project: domain models + interfaces + extension helpers + permissions + events all in one assembly. This had three problems:

1. **Cross-cutting rebuilds.** Touching `Models/Session.cs` rebuilt every interface and every consumer of every interface, even though the interface signatures didn't change. With the split, only `Harbor.Abstractions.Contracts` rebuilds; `Harbor.Abstractions` (and its 30+ consumers) stay cached.
2. **Layering ambiguity.** A new contributor couldn't tell from the namespace whether a type was a pure model or an interface. The split enforces the boundary at the assembly level — architecture tests in [`tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs`](../../tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs) fail the build if anyone adds a model to the facade or a Harbor project reference to Contracts/Extensions.
3. **Forced transitive deps.** Consumers that only needed pure models (e.g. `Harbor.Providers.*`) were forced to pull in the full `Microsoft.Extensions.DependencyInjection.Abstractions` / `Logging.Abstractions` / `Configuration.Abstractions` stack that the interfaces pull in. After the F1 decoupling they can reference `Harbor.Abstractions.Contracts` directly.

The split is **namespace-preserving**: every file moved to `Harbor.Abstractions.Contracts` or `Harbor.Extensions` keeps its original `namespace Harbor.Abstractions.{Models,Events,Permissions,Models.Identifiers,Extensions};` declaration. Consumer code requires zero `using` changes.

## Public API (highlights — interface contracts)

### IEventBus — Observer pattern

```csharp
public interface IEventBus
{
    Task PublishAsync(AgentEvent @event, CancellationToken ct = default);
    IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler);
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : AgentEvent;
    IReadOnlyList<AgentEvent> GetScrollback(int maxEvents);
}
```

`AgentEvent` lives in `Harbor.Abstractions.Contracts`; the bus interface lives here.
An implementation may short-circuit a publish only when the event is provably
unobservable (no subscribers, nothing retained, no mandatory sink — see
`docs/EVENT_BUS_SINKS.md`); a skip that is not self-evident must stay countable.

### IEventBusMiddleware — sink verdict (#47/S3)

```csharp
public interface IEventBusMiddleware
{
    string Name { get; }

    // Defaults to Mandatory: a sink that has not thought about the question
    // must never be bypassed. Declare Optional only for a diagnostic,
    // sampler, secondary projection or third-party extension.
    EventBusSinkKind SinkKind => EventBusSinkKind.Mandatory;

    ValueTask<bool> ProcessAsync(ref AgentEvent @event, CancellationToken ct = default);
}
```

### ITool — Strategy pattern

```csharp
public interface ITool
{
    ToolName Name { get; }                              // ToolName lives in Harbor.Abstractions.Contracts
    string DisplayName { get; }
    JsonDocument ParameterSchema { get; }
    ExecutionMode ExecutionMode { get; }
    Task<ToolResult> ExecuteAsync(                     // ToolResult lives in Harbor.Abstractions.Contracts
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default);
    Result ValidateArguments(JsonElement args) => Result.Success();
}
```

### IPlugin — Plugin pattern

```csharp
public interface IPlugin
{
    string Name { get; }
    Version Version { get; }
    void Initialize(PluginContext context);
    Task ShutdownAsync(CancellationToken cancellationToken = default);
}

public interface IToolPlugin : IPlugin
{
    void RegisterTools(IToolRegistryBuilder builder);
}
```

## Usage

`Harbor.Abstractions` is referenced by **every** other Harbor project. You don't typically consume it directly — you consume the interface contracts it defines via higher-layer packages.

If you're writing a Harbor plugin, you'll reference `Harbor.Abstractions` (and possibly `Harbor.Plugins.Abstractions`) and implement `IPlugin` / `IToolPlugin` / `IProviderPlugin` / `IAgentPlugin`. The domain types your plugin touches (`ToolResult`, `AgentMessage`, `Session`) come transitively via `Harbor.Abstractions → Harbor.Abstractions.Contracts`. Pool helpers (`StringBuilderPool`, `RentScoped`) do **not** come for free — add a direct reference to `Harbor.Extensions` when needed.

## Design principles (preserved from the pre-split era)

1. **Purity** — no side effects, no I/O, no global state.
2. **Immutability** — every type is `sealed` or a `record`. Mutable state lives in `Harbor.Application` / `Harbor.Registries`.
3. **Railway Oriented Programming** — `Result<T>` everywhere; exceptions reserved for bugs.
4. **Zero unsafe code** — `AllowUnsafeBlocks=false`.
5. **Performance** — ZLinq drop-in generator replaces System.Linq for zero-allocation pipelines.
6. **Full XML docs** — every public API ships with `<summary>`/`<param>`/`<returns>`/`<remarks>`.
7. **No business logic** — the facade describes *what*; higher layers describe *how*.

## See also

- [../../docs/ARCHITECTURE_LAYERS.md](../../docs/ARCHITECTURE_LAYERS.md) — full layer diagram
- [../../docs/PATTERNS.md](../../docs/QUALITY_AND_GUARDS.md) — Result<T>, discriminated unions, etc.
- [../../docs/QUALITY_AND_GUARDS.md](../../docs/QUALITY_AND_GUARDS.md) — what NOT to do in the Domain layer
- [../../docs/PLUGIN_SYSTEM.md](../../docs/PLUGINS.md) — `IPlugin` extension model
- [../../docs/CODE_PRINCIPLES_AUDIT.md](../../docs/QUALITY_AND_GUARDS.md)
- [`../Harbor.Abstractions.Contracts/`](../Harbor.Abstractions.Contracts/) — the namespace-preserved model assemblies' source (post-F1, no separate README yet)
- [../Harbor.Extensions/README.md](../Harbor.Extensions/README.md) — the infrastructure-helper layer (post-split)
- [../../tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs](../../tests/Harbor.Architecture.Tests/AbstractionsSplitLayerRules.cs) — enforces the split invariants
