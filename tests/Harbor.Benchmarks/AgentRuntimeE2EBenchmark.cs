#nullable enable
using System.Runtime.CompilerServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Benchmarks;

/// <summary>
///     Offline end-to-end scenarios for the real <see cref="AgentLoop" /> and
///     <see cref="SubAgentRunner" />. The existing <see cref="AgentLoopBenchmark" />
///     covers one text-only turn and one single-tool turn with stub dependencies;
///     this class adds the missing runtime shapes without a live provider:
///     - <see cref="MultiTurnToolLoop_3Turns" />: three tool-call turns followed by a
///       final text turn (four model calls, four loop iterations).
///     - <see cref="StreamingText_500Deltas" />: one assistant turn carrying 500 text
///       deltas through the coalescer and update path.
///     - <see cref="ParallelTools_8Calls" />: one assistant step with 8 parallel tool
///       calls dispatched through the pooled task-array path, followed by final text.
///     - <see cref="Subagent_Single" /> and <see cref="Subagents_2Parallel" />: real
///       <see cref="SubAgentRunner" /> child runs over an isolated
///       <see cref="MemorySessionStore" />, sequential and concurrent.
///     The LLM client, event bus and permission service are deterministic in-process
///     stubs; no network, provider key or wall-clock pacing exists.
/// </summary>
/// <para><b>Measurement contract (#408)</b> — what these numbers include:</para>
/// <list type="bullet">
///          <item><c>Operation:</c> one full orchestrator operation: a complete
///          <c>AgentLoop.RunAsync</c> for the multi-turn, streaming and parallel-tool
///          rows, or one/two complete <c>SubAgentRunner.RunAsync</c> child runs for the
///          sub-agent rows.</item>
///          <item><c>Payload:</c> fixed synthetic scripts: three tool-call turns plus
///          final text; 500 text deltas; eight parallel tool calls plus final text;
///          and one or two sub-agent prompts with a fixed final assistant response.
///          Tool calls use <c>{"input":"x"}</c> against one parallel stub tool.</item>
///          <item><c>StateReset:</c> per invocation — every agent row creates a fresh
///          <see cref="BenchSessionContext" /> with a new session and one user message;
///          each sub-agent row creates a fresh <see cref="MemorySessionStore" /> so
///          child sessions, logs and stats never accumulate across iterations. The
///          scripted client is stateless (it chooses its script from the request
///          history), so no per-call counter is shared between operations.</item>
///          <item><c>Drain:</c> none — <see cref="BenchEventBus" /> drops events and
///          the operations await the complete run before returning. No queue or pipe
///          is left with pending work.</item>
///          <item><c>RetainedState:</c> the loop, prompt cache, tool registry and
///          pre-built script arrays live for the benchmark case; the cached prompt
///          is reused across operations, just as one <c>AgentLoop</c> singleton serves
///          repeated turns. The sub-agent rows retain no store between invocations.</item>
///          <item><c>AwaitSemantics:</c> every row awaits the whole operation, including
///          the async iterator's single <c>Task.Yield()</c> per stream, tool dispatch
///          awaits and sub-agent bookkeeping. No model or network latency is included.</item>
///          <item><c>AllocAttribution:</c> orchestration allocations — session/message
///          graphs, prompt-cache key work, tool definitions/materialization, event
///          objects, tool-dispatch arrays and sub-agent session records. The stub LLM
///          reuses pre-built <see cref="LlmEvent" /> arrays; the sub-agent rows include
///          the fresh <see cref="MemorySessionStore" /> and <see cref="SubAgentRunner" />
///          created for the measured operation.</item>
/// </list>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class AgentRuntimeE2EBenchmark
{
    private const string ModelId = "stub-1";
    private const string ProviderName = "stub";

    private static readonly ProviderId StubProviderId = ProviderId.Create(ProviderName);
    private static readonly ModelInfo StubModel = new(
        ModelId,
        ProviderName,
        "Stub Model",
        32_768,
        4_096,
        false,
        false,
        true,
        Pricing.Unknown,
        "openai");

    private AgentDefinition _agent = null!;
    private AgentDefinition _subAgent = null!;
    private AgentLoop _multiTurnLoop = null!;
    private AgentLoop _streamingLoop = null!;
    private AgentLoop _parallelToolsLoop = null!;
    private AgentLoop _subagentLoop = null!;
    private LlmEvent[][] _multiTurnScripts = null!;
    private LlmEvent[] _finalScript = null!;
    private LlmEvent[] _streamingScript = null!;
    private LlmEvent[] _parallelToolScript = null!;

    [GlobalSetup]
    public void Setup()
    {
        _agent = new AgentDefinition(
            AgentName.Create("code"),
            "Code",
            "Benchmark agent with a multi-turn budget.",
            ModelId,
            ProviderName,
            PermissionRuleset.Default,
            10);

        _subAgent = AgentDefinition.ExploreDefault(ModelId, ProviderName);

        _finalScript =
        [
            TestEvents.TextDelta("final", "benchmark final text"),
            TestEvents.StepFinish(usage: new Usage(5, 2)),
        ];

        _multiTurnScripts = new[]
        {
            ToolTurnScript("tc_0"),
            ToolTurnScript("tc_1"),
            ToolTurnScript("tc_2"),
        };

        _streamingScript = new LlmEvent[501];
        for (int i = 0; i < 500; i++)
        {
            _streamingScript[i] = TestEvents.TextDelta("stream", $"chunk-{i:D3} ");
        }
        _streamingScript[500] = TestEvents.StepFinish(usage: new Usage(500, 250));

        _parallelToolScript = new LlmEvent[17];
        for (int i = 0; i < 8; i++)
        {
            _parallelToolScript[i * 2] = TestEvents.ToolCallStart($"parallel_{i}", "bench_tool");
            _parallelToolScript[(i * 2) + 1] = TestEvents.ToolCallDelta($"parallel_{i}", """{"input":"x"}""");
        }
        _parallelToolScript[16] = TestEvents.StepFinish(1, "tool_use", new Usage(80, 32));

        var multiTurnClient = new ScriptedRuntimeLlmClient(
            StubProviderId,
            StubModel,
            request =>
            {
                int completedTurns = CountAssistantMessages(request.Messages);
                return completedTurns < _multiTurnScripts.Length
                    ? _multiTurnScripts[completedTurns]
                    : _finalScript;
            });
        _multiTurnLoop = CreateLoop(multiTurnClient);

        var streamingClient = new ScriptedRuntimeLlmClient(
            StubProviderId,
            StubModel,
            _ => _streamingScript);
        _streamingLoop = CreateLoop(streamingClient);

        var parallelClient = new ScriptedRuntimeLlmClient(
            StubProviderId,
            StubModel,
            request => CountAssistantMessages(request.Messages) == 0 ? _parallelToolScript : _finalScript);
        _parallelToolsLoop = CreateLoop(parallelClient);

        var subAgentClient = new ScriptedRuntimeLlmClient(
            StubProviderId,
            StubModel,
            _ => _finalScript);
        _subagentLoop = CreateLoop(subAgentClient);
    }

    [Benchmark(Description = "Multi-turn tool loop (3 tool-call turns + final text)", Baseline = true)]
    public Task<Result> MultiTurnToolLoop_3Turns()
        => RunScenarioAsync(_multiTurnLoop, "Multi-turn benchmark", "Run the three-step benchmark tool loop.");

    [Benchmark(Description = "Streaming text response (500 deltas in one turn)")]
    public Task<Result> StreamingText_500Deltas()
        => RunScenarioAsync(_streamingLoop, "Streaming benchmark", "Stream 500 benchmark deltas.");

    [Benchmark(Description = "Parallel tool calls (8 calls in one assistant step)")]
    public Task<Result> ParallelTools_8Calls()
        => RunScenarioAsync(_parallelToolsLoop, "Parallel-tools benchmark", "Execute eight parallel benchmark tool calls.");

    private async Task<Result> RunScenarioAsync(AgentLoop loop, string label, string prompt)
    {
        BenchSessionContext session = CreateSessionContext(prompt);
        Result result = await loop.RunAsync(session, _agent, CancellationToken.None).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(label + " failed: " + result.Error);
        }

        return result;
    }

    [Benchmark(Description = "Single sub-agent run (isolated session)")]
    public async Task<int> Subagent_Single()
    {
        var store = new MemorySessionStore();
        var runner = new SubAgentRunner(store, _subagentLoop, NullLogger<SubAgentRunner>.Instance);
        Result<SubAgentRunResult> result = await runner
            .RunAsync(_subAgent, new SubAgentRunRequest("Benchmark sub-agent task."), CancellationToken.None)
            .ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException("Single sub-agent benchmark failed: " + result.Error);
        }

        return result.Value.NewMessages;
    }

    [Benchmark(Description = "Two parallel sub-agent runs (isolated sessions)")]
    public async Task<int> Subagents_2Parallel()
    {
        var store = new MemorySessionStore();
        var runner = new SubAgentRunner(store, _subagentLoop, NullLogger<SubAgentRunner>.Instance);
        Task<Result<SubAgentRunResult>> first = runner.RunAsync(
            _subAgent,
            new SubAgentRunRequest("Benchmark parallel sub-agent task A."),
            CancellationToken.None);
        Task<Result<SubAgentRunResult>> second = runner.RunAsync(
            _subAgent,
            new SubAgentRunRequest("Benchmark parallel sub-agent task B."),
            CancellationToken.None);
        Result<SubAgentRunResult>[] results = await Task.WhenAll(first, second).ConfigureAwait(false);

        int newMessages = 0;
        for (int i = 0; i < results.Length; i++)
        {
            if (results[i].IsFailure)
            {
                throw new InvalidOperationException("Parallel sub-agent benchmark failed: " + results[i].Error);
            }

            newMessages += results[i].Value.NewMessages;
        }

        return newMessages;
    }

    private static AgentLoop CreateLoop(ILlmClient client)
    {
        var toolRegistry = new RuntimeToolRegistry(new AsyncBenchTool());
        return new AgentLoop(
            new BenchProviderRegistry(StubProviderId, client),
            toolRegistry,
            new BenchAgentRegistry(),
            new BenchSystemPromptBuilder(),
            new BenchCompactionService(),
            new TokenTracker(),
            new RetryPolicy(),
            new BenchEventBus(),
            new BenchPermissionService(),
            new MessageConverter(),
            NullLogger<AgentLoop>.Instance);
    }

    private static BenchSessionContext CreateSessionContext(string prompt)
    {
        var session = Session.Create(Path.GetTempPath(), "code", ProviderName, ModelId);
        var messages = new List<AgentMessage>
        {
            TestMessages.User(prompt, sessionId: session.Id, model: ModelId),
        };
        return new BenchSessionContext(session, messages);
    }

    private static LlmEvent[] ToolTurnScript(string callId) =>
    [
        TestEvents.ToolCallStart(callId, "bench_tool"),
        TestEvents.ToolCallDelta(callId, """{"input":"x"}"""),
        TestEvents.StepFinish(1, "tool_use", new Usage(12, 6)),
    ];

    private static int CountAssistantMessages(IReadOnlyList<LlmMessage> messages)
    {
        int count = 0;
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i] is LlmAssistantMessage)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    ///     Stateless deterministic client: the script selector reads the request
    ///     history, so repeated and concurrent runs share one client without call
    ///     counters or mutable state.
    /// </summary>
    private sealed class ScriptedRuntimeLlmClient : ILlmClient
    {
        private readonly Func<LlmRequest, IReadOnlyList<LlmEvent>> _selectScript;
        private readonly ModelInfo _model;

        public ScriptedRuntimeLlmClient(
            ProviderId providerId,
            ModelInfo model,
            Func<LlmRequest, IReadOnlyList<LlmEvent>> selectScript)
        {
            ProviderId = providerId;
            _model = model;
            _selectScript = selectScript;
        }

        public ProviderId ProviderId { get; }

        public IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, CancellationToken cancellationToken = default)
            => StreamScript(_selectScript(request), cancellationToken);

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(new[] { _model }));

        private static async IAsyncEnumerable<LlmEvent> StreamScript(
            IReadOnlyList<LlmEvent> events,
            [EnumeratorCancellation] CancellationToken ct)
        {
            for (int i = 0; i < events.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                yield return events[i];
                if (i == 0)
                {
                    await Task.Yield();
                }
            }
        }
    }

    private sealed class RuntimeToolRegistry : IToolRegistry
    {
        private readonly ITool _tool;
        private readonly ToolDescriptor _descriptor;

        public RuntimeToolRegistry(ITool tool)
        {
            _tool = tool;
            _descriptor = new ToolDescriptor(
                tool.Name,
                tool.DisplayName,
                tool.Description,
                tool.ParameterSchema,
                tool.ExecutionMode,
                tool.PromptSnippet,
                tool.PromptGuidelines);
        }

        public IReadOnlyList<ToolDescriptor> GetAllTools() => new[] { _descriptor };

        public IReadOnlyList<ToolDescriptor> ResolveTools(string agentName, PermissionRuleset? sessionPermission = null)
            => new[] { _descriptor };

        public Result<ITool> GetTool(ToolName name)
            => name == _tool.Name ? Result.Success(_tool) : Result.Failure<ITool>($"Unknown tool '{name.Value}'");

        public IReadOnlyList<IArgSafetyPolicy> SafetyPolicies =>
            ToolSafetyPolicies.Build([new ToolSafetyDeclaration(_tool.Name.Value, _tool.SafetyProfile)]);

        public Result Register(ITool tool) => Result.Success();

        public Result Unregister(ToolName name) => Result.Success();
    }

    private sealed class AsyncBenchTool : ITool
    {
        private static readonly ToolName BenchToolName = ToolName.Create("bench_tool");
        private static readonly JsonDocument SharedSchema = JsonDocument.Parse("{}");

        public ToolName Name => BenchToolName;

        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;

        public string DisplayName => "Bench Tool";

        public string Description => "A trivial async tool used to exercise the tool-dispatch path.";

        public JsonDocument ParameterSchema => SharedSchema;

        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;

        public string? PromptSnippet => "bench_tool: trivial benchmark tool";

        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default) => ExecuteCoreAsync();

        private static async Task<ToolResult> ExecuteCoreAsync()
        {
            await Task.Yield();
            return ToolResult.Success("bench tool output");
        }
    }
}
