using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents;
using Harbor.Application.Permissions;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.Diagnostics;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Application.Tests;

/// <summary>
///     Turn-level lazy tool exposure, prefix stability, context metrics, and
///     first-prompt overflow safety. All provider streams are scripted.
/// </summary>
public class ContextLazyToolsTurnTests
{
    private sealed class NamedTool(string name, string description) : ITool
    {
        public ToolName Name => ToolName.Create(name);
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string DisplayName => name;
        public string Description => description;
        public JsonDocument ParameterSchema { get; } = JsonDocument.Parse("""{"type":"object"}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public string? PromptSnippet => $"{name}: {description}";
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Result ValidateArguments(JsonElement args) => Result.Success();

        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ToolResult.Success("ok"));
    }

    private sealed class StableRegistry : IToolRegistry
    {
        private readonly ToolDescriptor[] _descriptors;
        private readonly Dictionary<string, ITool> _tools;

        public StableRegistry(params ITool[] tools)
        {
            _tools = tools.ToDictionary(t => t.Name.Value, StringComparer.Ordinal);
            _descriptors = tools.Select(t => new ToolDescriptor(
                t.Name, t.DisplayName, t.Description, t.ParameterSchema,
                t.ExecutionMode, t.PromptSnippet, t.PromptGuidelines)).ToArray();
        }

        public IReadOnlyList<ToolDescriptor> GetAllTools() => _descriptors;
        public IReadOnlyList<ToolDescriptor> ResolveTools(string agentName, PermissionRuleset? sessionPermission = null) => _descriptors;
        public IReadOnlyList<IArgSafetyPolicy> SafetyPolicies => ToolSafetyPolicies.Build(
            _tools.Values.Select(t => new ToolSafetyDeclaration(t.Name.Value, t.SafetyProfile)));
        public Result<ITool> GetTool(ToolName name) =>
            _tools.TryGetValue(name.Value, out ITool? tool)
                ? Result.Success(tool)
                : Result.Failure<ITool>($"Unknown tool '{name.Value}'.");
        public Result Register(ITool tool) => Result.Failure("read-only");
        public Result Unregister(ToolName name) => Result.Failure("read-only");
    }

    private sealed class RecordingMetrics : IMetrics
    {
        public List<KeyValuePair<string, double>> Histograms { get; } = [];
        public List<KeyValuePair<string, double>> Counters { get; } = [];

        public void Counter(string name, double value = 1, params KeyValuePair<string, object?>[] tags) =>
            Counters.Add(new KeyValuePair<string, double>(name, value));

        public void Histogram(string name, double value, params KeyValuePair<string, object?>[] tags) =>
            Histograms.Add(new KeyValuePair<string, double>(name, value));
    }

    private sealed class CountingCompactionService : ICompactionService
    {
        public int Calls { get; private set; }

        public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model) => false;

        public Task<Result<CompactionResult>> CompactAsync(
            string sessionId,
            IReadOnlyList<AgentMessage> messages,
            ModelInfo model,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Result.Failure<CompactionResult>("must not compact"));
        }
    }

    private static AgentLoop NewLoop(
        ScriptedLlmClient client,
        StableRegistry tools,
        AgentDefinition agent,
        ITokenTracker tracker,
        ICompactionService? compaction = null,
        IMetrics? metrics = null)
    {
        var agents = new FakeAgentRegistry(agent);
        return new AgentLoop(
            new FakeProviderRegistry(client),
            tools,
            agents,
            new SystemPromptBuilder(),
            compaction ?? new FakeCompactionService(),
            tracker,
            new RetryPolicy(),
            new FakeEventBus(),
            new PermissionService(agents, NullLogger<PermissionService>.Instance),
            new MessageConverter(),
            NullLogger<AgentLoop>.Instance,
            metrics: metrics);
    }

    private static TestSessionContext NewSession(string prefix) => new(
        Session.Create(TestTempDirs.NewDirectory(prefix), "code", "test", "test-model"),
        []);

    [Test]
    public async Task TurnRunner_DefersMcpTools_KeepsBaselineAndPrefixStableAcrossTurns()
    {
        var metrics = new RecordingMetrics();
        var toolList = new ITool[]
        {
            new NamedTool("read", "Read files"),
            new NamedTool("bash", "Run commands"),
            new NamedTool("task", "Delegate work"),
            new NamedTool("webfetch", "Fetch a URL"),
            new NamedTool("ripgrep", "Search with rg"),
            new NamedTool("tree", "Render a tree"),
            new NamedTool("lsp", "Language-server queries"),
            new NamedTool("notebook", "Edit notebooks"),
            new NamedTool("goal", "Report goal verdict"),
            new NamedTool("ask_user_question", "Ask the human"),
            new NamedTool("session_read", "Read a peer session"),
            new NamedTool("session_steer", "Steer a peer session"),
            new NamedTool("harbor_inspect", "Read the runtime catalog"),
            new NamedTool("mcp_alpha", "First MCP tool"),
            new NamedTool("mcp_beta", "Second MCP tool"),
        };
        var tools = new StableRegistry(toolList);
        var agent = TestAgents.AllowAll();
        var client = new ScriptedLlmClient(
            new LlmEvent[]
            {
                TestEvents.ToolCallStart(toolName: "read"),
                TestEvents.ToolCallDelta(argsDelta: "{}"),
                TestEvents.StepFinish(finishReason: "tool_use", usage: new Usage(10, 5)),
            },
            new LlmEvent[]
            {
                TestEvents.TextDelta("0", "done"),
                TestEvents.StepFinish(usage: new Usage(5, 2)),
            });
        var loop = NewLoop(client, tools, agent, new TokenTracker(), metrics: metrics);

        Result result = await loop.RunAsync(NewSession("harbor-lazy-turn"), agent);

        await Assert.That(result).IsSuccessful();
        await Assert.That(client.Requests.Count).IsEqualTo(2);

        LlmRequest first = client.Requests[0];
        string[] toolNames = first.Tools.Select(t => t.Name).ToArray();
        await Assert.That(toolNames).Contains("read");
        await Assert.That(toolNames).Contains("bash");
        await Assert.That(toolNames).Contains("task");
        await Assert.That(toolNames).Contains("ask_user_question");
        await Assert.That(toolNames).Contains("goal");
        await Assert.That(toolNames).DoesNotContain("mcp_alpha")
            .Because("MCP tools stay in the deferred catalog when the specialized cap is reached");
        await Assert.That(toolNames).DoesNotContain("mcp_beta");
        await Assert.That(toolNames.Length).IsEqualTo(12);
        await Assert.That(first.SystemPrompt).Contains("## Deferred Tools");
        await Assert.That(first.SystemPrompt).Contains("mcp_alpha");
        await Assert.That(first.SystemPrompt).Contains("Rules: read before edit");

        LlmRequest second = client.Requests[1];
        await Assert.That(second.SystemPrompt).IsEqualTo(first.SystemPrompt)
            .Because("same resolved tools yield the same active and deferred sets, so the cached prefix is byte-identical");
        await Assert.That(ReferenceEquals(first.Tools, second.Tools)).IsTrue()
            .Because("the API tool table is not rebuilt or reordered between turns");

        await Assert.That(metrics.Histograms.Any(h => h.Key == "session.context.fixed_overhead" && h.Value > 0)).IsTrue();
        await Assert.That(metrics.Histograms.Any(h => h.Key == "session.context.remaining_budget")).IsTrue();
    }

    [Test]
    public async Task TurnRunner_FirstPromptOverflow_FromFixedOverhead_SkipsPointlessCompaction()
    {
        ModelInfo model = new(
            "test-model", "test", "Tiny Model", 8_192, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        AgentDefinition agent = TestAgents.AllowAll() with
        {
            SystemPromptAppend = new string('x', 40_000),
        };
        var compaction = new CountingCompactionService();
        var client = new ScriptedLlmClient(
            model,
            new LlmEvent[]
            {
                TestEvents.TextDelta("0", "answered"),
                TestEvents.StepFinish(usage: new Usage(5, 2)),
            });
        var loop = NewLoop(
            client,
            new StableRegistry(new NamedTool("read", "Read files")),
            agent,
            new TokenTracker(),
            compaction);

        TestSessionContext session = new(
            Session.Create(TestTempDirs.NewDirectory("harbor-overflow-turn"), "code", "test", "test-model"),
            []);
        Result result = await loop.RunAsync(session, agent);

        await Assert.That(result).IsSuccessful();
        await Assert.That(compaction.Calls).IsEqualTo(0)
            .Because("fixed overhead alone overflows the window; compacting history cannot fix it");
        await Assert.That(client.Requests.Count).IsEqualTo(1);
    }

    [Test]
    public async Task CachingPromptBuilder_DeferredToolsChangeInvalidatesPrompt()
    {
        var caching = new CachingSystemPromptBuilder(new SystemPromptBuilder());
        ModelInfo model = new(
            "test-model", "test", "Test Model", 32_768, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        ToolDescriptor read = new(
            ToolName.Create("read"), "read", "Read files", JsonDocument.Parse("{}"),
            ExecutionMode.Parallel, "read: Read files", Array.Empty<string>());
        ToolDescriptor task = new(
            ToolName.Create("task"), "task", "Delegate work", JsonDocument.Parse("{}"),
            ExecutionMode.Parallel, "task: Delegate work", Array.Empty<string>());
        ToolDescriptor webfetch = new(
            ToolName.Create("webfetch"), "webfetch", "Fetch a URL", JsonDocument.Parse("{}"),
            ExecutionMode.Parallel, "webfetch: Fetch a URL", Array.Empty<string>());
        SystemPromptContext Base() => new(
            TestAgents.AllowAll(), model, [read], [], [], null, "/work");

        string first = await caching.BuildAsync(Base() with { DeferredTools = [task] });
        string second = await caching.BuildAsync(Base() with { DeferredTools = [webfetch] });
        string third = await caching.BuildAsync(Base() with { DeferredTools = [webfetch] });

        await Assert.That(first).Contains("`task`");
        await Assert.That(second).Contains("`webfetch`");
        await Assert.That(second).DoesNotContain("`task`");
        await Assert.That(third).IsEqualTo(second);
        await Assert.That(caching.CacheHits).IsEqualTo(1);
        await Assert.That(caching.Misses).IsEqualTo(2);
    }
}
