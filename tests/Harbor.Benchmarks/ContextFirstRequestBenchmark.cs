#nullable enable
using System.Net.Http;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Interaction;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Sessions;
using Harbor.Providers.OpenAiCompatible;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Harbor.Registries.Tools;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tools.Builtin;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Benchmarks;

/// <summary>
///     First-request context overhead over the real builtin tool catalog (all 25
///     builtins registered by the full composition root, with their generated
///     schemas), the committed synthetic skill fixtures from empty to large, and a
///     25 KiB project-context tail. Existing <see cref="SystemPromptBuilderBenchmark" />
///     and <see cref="CachingPromptBenchmark" /> use tiny synthetic <c>{}</c> schemas;
///     this class prices the real catalog and reports the context-observability
///     metrics (tool-definition canonical bytes/tokens, prompt chars/tokens, skill
///     catalog chars/tokens, project-context and history token estimates).
///     <para>
///         Each <c>[GlobalSetup]</c> prints one <c>[context-first-request]</c> line
///         per skill fixture with the measured bytes, characters, tokens and budget,
///         plus the serialized provider-request byte count. The BDN table reports
///         latency and allocations for the same scenarios.
///     </para>
/// </summary>
/// <para><b>Measurement contract (#408)</b> — what these numbers include:</para>
/// <list type="bullet">
///          <item><c>Operation:</c> one cold <c>SystemPromptBuilder.BuildAsync</c>
///          per skill fixture; one <c>ContextObservability.Measure</c> over the
///          skills-large request; one <c>MessageConverter.ToLlmMessages</c> +
///          <c>LlmRequestBuilder.ForTurn</c> + <c>OpenAiCompatibleLlmClient.BuildRequest</c>
///          payload build; or one <c>CachingSystemPromptBuilder.BuildAsync</c> hit/miss
///          over the real catalog.</item>
///          <item><c>Payload:</c> the 25 builtin tools from the full composition root
///          with their real parameter schemas; the committed
///          <c>tests/fixtures/skills/skills-*</c> catalogs (<c>skills-empty</c> 0,
///          <c>skills-small</c> 8, <c>skills-medium</c> 40, <c>skills-large</c> 90,
///          <c>skills-large-body</c> 4 entries); two project context files
///          (AGENTS.md 20 KiB, CLAUDE.md 5 KiB); and one fixed user message.</item>
///          <item><c>StateReset:</c> per invocation — the prompt rows are stateless;
///          the cache rows rebuild the decorator in <c>[IterationSetup]</c> and re-warm
///          the hit key, then mint a unique working-directory suffix per miss so the
///          miss row measures one cold miss without unbounded cache growth.
///          <c>[IterationCleanup]</c> releases the decorator.</item>
///          <item><c>Drain:</c> none — prompt assembly and measurement are
///          synchronous; the provider-payload build only constructs an
///          <see cref="HttpRequestMessage" /> and disposes it without network I/O.</item>
///          <item><c>RetainedState:</c> the frozen tool descriptors/definitions,
///          loaded skill fixtures, context files, message history and prompt strings
///          live for the benchmark case; the caching decorator is retained only within
///          an iteration.</item>
///          <item><c>AwaitSemantics:</c> the prompt rows await <c>BuildAsync</c>; on
///          these contexts it completes synchronously. The measure and payload rows
///          are synchronous and await nothing.</item>
///          <item><c>AllocAttribution:</c> prompt rows allocate the final prompt
///          string plus cache-key/hash work on the caching rows; measurement rows
///          allocate the canonical JSON UTF-8 staging for tool definitions and the
///          metric strings used for token estimates; the payload row allocates the
///          converted LLM messages, the request object, the UTF-8 JSON body and its
///          byte-array content wrapper.</item>
/// </list>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class ContextFirstRequestBenchmark
{
    private const string ModelId = "stub-1";
    private const string ProviderName = "stub";
    private const string WorkingDirectory = "/work/harbor";
    private const int ExpectedBuiltinToolCount = 25;

    private static readonly string[] SkillFixtures =
    [
        "skills-empty",
        "skills-small",
        "skills-medium",
        "skills-large",
        "skills-large-body",
    ];

    private static readonly ContextFile[] ProjectContextFiles =
    [
        new("AGENTS.md", new string('A', 20 * 1024)),
        new("CLAUDE.md", new string('C', 5 * 1024)),
    ];

    private readonly Dictionary<string, SkillFixtureCase> _fixtures = new(StringComparer.Ordinal);
    private SystemPromptBuilder _builder = null!;
    private CachingSystemPromptBuilder _caching = null!;
    private SystemPromptContext _cachingHitContext = null!;
    private MessageConverter _messageConverter = null!;
    private OpenAiCompatibleLlmClient _openAiClient = null!;
    private HttpClient _http = null!;
    private ModelInfo _model = null!;
    private AgentDefinition _agent = null!;
    private ToolDescriptor[] _tools = null!;
    private ToolDefinition[] _definitions = null!;
    private AgentMessage[] _history = null!;
    private int _missCounter;

    [GlobalSetup]
    public void Setup()
    {
        _builder = new SystemPromptBuilder();
        _messageConverter = new MessageConverter();
        _model = new ModelInfo(
            ModelId,
            ProviderName,
            "Stub Model",
            131_072,
            4_096,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");
        _agent = AgentDefinition.CodeDefault(ModelId, ProviderName);

        var registry = new ToolRegistry();
        foreach (ITool tool in CreateBuiltinTools())
        {
            Result registered = registry.Register(tool);
            if (registered.IsFailure)
            {
                throw new InvalidOperationException(
                    $"ContextFirstRequestBenchmark: failed to register '{tool.Name.Value}': {registered.Error}");
            }
        }

        registry.Freeze();
        IReadOnlyList<ToolDescriptor> descriptors = registry.GetAllTools();
        if (descriptors.Count != ExpectedBuiltinToolCount)
        {
            throw new InvalidOperationException(
                $"ContextFirstRequestBenchmark expects {ExpectedBuiltinToolCount} real builtin tools, "
                + $"but the catalog has {descriptors.Count}. Update the fixture when the builtin catalog changes.");
        }

        _tools = new ToolDescriptor[descriptors.Count];
        _definitions = new ToolDefinition[descriptors.Count];
        for (int i = 0; i < descriptors.Count; i++)
        {
            _tools[i] = descriptors[i];
            _definitions[i] = new ToolDefinition(
                descriptors[i].Name.Value,
                descriptors[i].Description,
                descriptors[i].Schema);
        }

        _history =
        [
            TestMessages.User(
                "Inspect the repository and summarize the active tool catalog.",
                sessionId: "bench-first-request",
                model: ModelId),
        ];

        string repoRoot = FindRepoRoot();
        foreach (string fixture in SkillFixtures)
        {
            string fixtureRoot = Path.Combine(repoRoot, "tests", "fixtures", "skills", fixture);
            IReadOnlyList<SkillDescriptor> skills =
                WorkspaceContextSource.LoadSkillsFromRoots(fixtureRoot, globalSkillsDir: null);
            var context = new SystemPromptContext(
                _agent,
                _model,
                _tools,
                ProjectContextFiles,
                skills,
                null,
                WorkingDirectory);
            string prompt = _builder.BuildAsync(context).GetAwaiter().GetResult();
            ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
                prompt,
                _definitions,
                skills,
                ProjectContextFiles,
                _history,
                _model);
            _fixtures[fixture] = new SkillFixtureCase(fixture, skills, context, prompt, snapshot);
            Console.WriteLine(
                $"[context-first-request] fixture={fixture} tools={snapshot.ToolDefinitionCount} "
                + $"toolBytes={snapshot.ToolDefinitionBytes} toolTokens={snapshot.ToolDefinitionTokensEstimated} "
                + $"promptChars={snapshot.SystemPromptChars} promptTokens={snapshot.SystemPromptTokensEstimated} "
                + $"skillCount={snapshot.SkillCatalogCount} skillChars={snapshot.SkillCatalogChars} "
                + $"skillTokens={snapshot.SkillCatalogTokensEstimated} "
                + $"projectTokens={snapshot.ProjectContextTokensEstimated} "
                + $"historyTokens={snapshot.MessageHistoryTokensEstimated} "
                + $"remainingBudget={snapshot.EstimatedRemainingBudget}");
        }

        _cachingHitContext = _fixtures["skills-large"].Context;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        _openAiClient = new OpenAiCompatibleLlmClient(
            _http,
            CreateProviderConfig(),
            new TestAuthResolver("bench-key"),
            new EmptyModelCatalog(),
            NullLogger<OpenAiCompatibleLlmClient>.Instance);
        Console.WriteLine($"[context-first-request] providerRequestBytes={SerializeProviderRequestCore()}");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _http?.Dispose();
    }

    [IterationSetup]
    public void ResetCachingBuilder()
    {
        _caching = new CachingSystemPromptBuilder(new SystemPromptBuilder());
        _caching.BuildAsync(_cachingHitContext).GetAwaiter().GetResult();
        _missCounter = 0;
    }

    [IterationCleanup]
    public void ReleaseCachingBuilder()
    {
        _caching = null!;
    }

    [Benchmark(Description = "First-request prompt: skills-empty (25 builtin tools + project context)", Baseline = true)]
    public Task<string> BuildPrompt_SkillsEmpty()
        => _builder.BuildAsync(_fixtures["skills-empty"].Context);

    [Benchmark(Description = "First-request prompt: skills-small (8 skills)")]
    public Task<string> BuildPrompt_SkillsSmall()
        => _builder.BuildAsync(_fixtures["skills-small"].Context);

    [Benchmark(Description = "First-request prompt: skills-medium (40 skills)")]
    public Task<string> BuildPrompt_SkillsMedium()
        => _builder.BuildAsync(_fixtures["skills-medium"].Context);

    [Benchmark(Description = "First-request prompt: skills-large (90 skills)")]
    public Task<string> BuildPrompt_SkillsLarge()
        => _builder.BuildAsync(_fixtures["skills-large"].Context);

    [Benchmark(Description = "First-request prompt: skills-large-body (4 lazy bodies)")]
    public Task<string> BuildPrompt_SkillsLargeBody()
        => _builder.BuildAsync(_fixtures["skills-large-body"].Context);

    [Benchmark(Description = "ContextObservability.Measure (real catalog + skills-large + project context)")]
    public ContextObservabilitySnapshot MeasureFirstRequest()
    {
        SkillFixtureCase fixture = _fixtures["skills-large"];
        return ContextObservability.Measure(
            fixture.Prompt,
            _definitions,
            fixture.Skills,
            ProjectContextFiles,
            _history,
            _model);
    }

    [Benchmark(Description = "OpenAI-compatible request payload build (real catalog + skills-large + context)")]
    public long SerializeProviderRequest() => SerializeProviderRequestCore();

    [Benchmark(Description = "Caching prompt hit (real catalog + skills-large + context)")]
    public Task<string> CachingPrompt_Hit() => _caching.BuildAsync(_cachingHitContext);

    [Benchmark(Description = "Caching prompt miss (fresh working directory, real catalog)")]
    public Task<string> CachingPrompt_Miss()
    {
        int n = Interlocked.Increment(ref _missCounter);
        SkillFixtureCase fixture = _fixtures["skills-large"];
        var context = new SystemPromptContext(
            _agent,
            _model,
            _tools,
            ProjectContextFiles,
            fixture.Skills,
            null,
            WorkingDirectory + "-miss-" + n);
        return _caching.BuildAsync(context);
    }

    private long SerializeProviderRequestCore()
    {
        SkillFixtureCase fixture = _fixtures["skills-large"];
        IReadOnlyList<LlmMessage> messages = _messageConverter.ToLlmMessages(_history);
        LlmRequest request = LlmRequestBuilder.ForTurn(
                ModelId,
                messages,
                fixture.Prompt,
                _definitions,
                _model.MaxOutputTokens,
                temperature: null,
                reasoningEffort: null)
            .WithSessionAffinity("bench-first-request")
            .Build();
        using HttpRequestMessage http = _openAiClient.BuildRequest(request, "bench-key");
        return http.Content?.Headers.ContentLength ?? 0;
    }

    private ProviderConfig CreateProviderConfig() => new()
    {
        Id = ProviderName,
        DisplayName = "Stub OpenAI-compatible provider",
        BaseUrl = "http://localhost:1",
        ApiType = "openai-compatible",
        AuthType = "bearer",
        AuthEnvVar = "STUB_API_KEY",
        Models = new[] { _model },
    };

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Harbor.slnx"))
                || File.Exists(Path.Combine(dir.FullName, "Harbor.SLNX")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "ContextFirstRequestBenchmark cannot find Harbor.slnx above " + AppContext.BaseDirectory);
    }

    private static ITool[] CreateBuiltinTools()
    {
        var sessions = new MemorySessionStore();
        string notesRoot = Path.Combine(Path.GetTempPath(), "harbor-bench-first-request-notes");
        return
        [
            new ReadTool(NullLogger<ReadTool>.Instance),
            new WriteTool(NullLogger<WriteTool>.Instance),
            new EditTool(NullLogger<EditTool>.Instance),
            new BashTool(new SystemProcessProxy(), NullLogger<BashTool>.Instance),
            new GlobTool(NullLogger<GlobTool>.Instance),
            new GrepTool(NullLogger<GrepTool>.Instance),
            new LsTool(NullLogger<LsTool>.Instance),
            new SkillTool(NullLogger<SkillTool>.Instance),
            new InspectTool(
                new ToolRegistry(),
                new AgentRegistry(),
                new ProviderRegistry(),
                null,
                null,
                null,
                RuntimeApiFacts.Empty,
                NullLogger<InspectTool>.Instance),
            new TaskTool(new AgentRegistry(), NullLogger<TaskTool>.Instance),
            new WebFetchTool(NullLogger<WebFetchTool>.Instance),
            new SessionReadTool(sessions, NullLogger<SessionReadTool>.Instance),
            new SessionSteerTool(sessions, NullLogger<SessionSteerTool>.Instance),
            new GoalTool(null, NullLogger<GoalTool>.Instance),
            new PatchTool(NullLogger<PatchTool>.Instance),
            new NotebookTool(NullLogger<NotebookTool>.Instance, notesRoot),
            new SpillReadTool(new EmptySpillStore(), NullLogger<SpillReadTool>.Instance),
            new AskUserQuestionTool(new EmptyQuestionService(), NullLogger<AskUserQuestionTool>.Instance),
            new RipGrepTool(NullLogger<RipGrepTool>.Instance),
            new TreeTool(NullLogger<TreeTool>.Instance),
            new LspTool(NullLogger<LspTool>.Instance),
            new PluginManagerTool(new EmptyPluginInventory(), NullLogger<PluginManagerTool>.Instance),
            new McpToolTool(NullLogger<McpToolTool>.Instance),
            new McpResourceTool(NullLogger<McpResourceTool>.Instance),
            new McpPromptTool(NullLogger<McpPromptTool>.Instance),
        ];
    }

    private sealed record SkillFixtureCase(
        string Name,
        IReadOnlyList<SkillDescriptor> Skills,
        SystemPromptContext Context,
        string Prompt,
        ContextObservabilitySnapshot Snapshot);

    private sealed class EmptyQuestionService : IUserQuestionService
    {
        public Task<UserQuestionOutcome> AskAsync(UserQuestionRequest request, CancellationToken ct = default)
            => Task.FromResult(UserQuestionOutcome.Unavailable("Benchmark context fixture."));
    }

    private sealed class EmptySpillStore : IToolOutputSpillStore
    {
        public string Root => Path.GetTempPath();

        public Result<ToolOutputSpill> Spill(string sessionId, string toolCallId, string content)
            => Result.Failure<ToolOutputSpill>("Benchmark context fixture does not spill.");

        public Task<Result<string>> ReadAsync(string sessionId, string path, CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Failure<string>("Benchmark context fixture does not read."));

        public Result<int> Sweep() => Result.Success(0);
    }

    private sealed class EmptyPluginInventory : IInstalledPluginInventory
    {
        public Result<IReadOnlyList<InstalledPluginEntry>> List()
            => Result.Success<IReadOnlyList<InstalledPluginEntry>>(Array.Empty<InstalledPluginEntry>());

        public Result<InstalledPluginEntry> DescribeSource(string sourcePath, PluginScope scope)
            => Result.Failure<InstalledPluginEntry>("Benchmark context fixture has no plugin inventory.");

        public Task<Result<PluginInventoryChangeResult>> ApplyAsync(
            PluginInventoryChange change,
            CancellationToken ct = default)
            => Task.FromResult(Result.Failure<PluginInventoryChangeResult>("Benchmark context fixture has no plugin inventory."));
    }

    private sealed class EmptyModelCatalog : IModelCatalog
    {
        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(
            ProviderConfig config,
            CancellationToken ct = default)
            => Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(Array.Empty<ModelInfo>()));
    }
}
