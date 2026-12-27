using System.Diagnostics;
using System.Text.Json;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Host;
using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.Plugins;
using Harbor.Terminal.Abstractions.ViewModels;
using Harbor.Ui.App.Panels;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Core;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Plugins.Host.Tests;

/// <summary>
///     JSON-RPC surface tests for the out-of-process plugin host (#1055 slice
///     3 — the default CS-plugin route). Until this suite the host had no
///     assertion of its own: <c>Harbor.slnx</c> proved it compiles, nothing
///     proved <c>initialize</c> / <c>tools/list</c> / <c>tools/call</c> /
///     <c>ping</c>, the protocol version, or the NDJSON framing.
/// </summary>
/// <remarks>
///     <para>
///         The parity rows pin the capability table from #1041: tools are the
///         only capability the split host exposes over MCP; every other door
///         refuses with a reason (so plugin <c>Initialize</c> never throws) and
///         discards the contribution (#1758).
///     </para>
///     <para>
///         The #1012 link set (which assemblies the host compiler resolves by
///         deployment-directory name, including the panel assembly) is pinned
///         where it lives — <c>Harbor.Plugins.Runtime.Tests/Compilation/PluginReferenceContractTests</c>
///         drives the same <c>PluginAssemblyReferences</c> the host process
///         builds — so this suite does not duplicate it.
///     </para>
///     <para>
///         The latency test is the issue's acceptance data: per-call dispatch
///         overhead of the JSON-RPC loop, measured loopback (no transport).
///     </para>
/// </remarks>
public class PluginHostJsonRpcTests
{
    private static McpPluginLoadHost CreateLoadHost() =>
        new(NullLoggerFactory.Instance, new NullEventBus());

    private static McpStdioServer CreateServer(
        McpPluginLoadHost loadHost,
        int maxToolsPerPage = 50,
        int maxPageBytes = 16 * 1024,
        McpToolListChangeNotifier? notifier = null) =>
        new(loadHost, NullLogger<McpStdioServer>.Instance,
            maxToolsPerPage: maxToolsPerPage, maxPageBytes: maxPageBytes, notifier: notifier);

    private static async Task<JsonDocument> CallAsync(McpStdioServer server, string request)
    {
        string? response = await server.HandleLineAsync(request, CancellationToken.None).ConfigureAwait(false);
        await Assert.That(response is not null).IsTrue()
            .Because("every request in this suite is addressed — a missing frame is a bug, not a protocol answer");
        return JsonDocument.Parse(response!);
    }

    [Test]
    public async Task Initialize_ReturnsProtocolVersionAndServerInfo()
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"t","version":"0"}}}""");

        var result = doc.RootElement.GetProperty("result");
        await Assert.That(result.GetProperty("protocolVersion").GetString()).IsEqualTo("2024-11-05");
        await Assert.That(result.GetProperty("serverInfo").GetProperty("name").GetString())
            .IsEqualTo("harbor-csharp-plugins");
        Version assemblyVersion = typeof(McpStdioServer).Assembly.GetName().Version!;
        string expectedVersion = assemblyVersion.Build >= 0
            ? $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}"
            : $"{assemblyVersion.Major}.{assemblyVersion.Minor}";
        await Assert.That(result.GetProperty("serverInfo").GetProperty("version").GetString())
            .IsEqualTo(expectedVersion)
            .Because("the release workflow injects the tag version into the assembly and the host reports that source");
    }

    [Test]
    public async Task ToolsList_EmptyWhenNoToolsRegistered()
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        await Assert.That(doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength())
            .IsEqualTo(0);
    }

    [Test]
    public async Task ToolsList_AdvertisesRegisteredTool()
    {
        var loadHost = CreateLoadHost();
        var registered = loadHost.RegisterTool(new EchoTool());
        await Assert.That(registered.IsSuccess).IsTrue();
        var duplicate = loadHost.RegisterTool(new EchoTool());
        await Assert.That(duplicate.IsSuccess).IsFalse();

        var server = CreateServer(loadHost);
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        await Assert.That(tools.GetArrayLength()).IsEqualTo(1);
        var tool = tools[0];
        await Assert.That(tool.GetProperty("name").GetString()).IsEqualTo("echo");
        await Assert.That(tool.GetProperty("description").GetString()).Contains("Echoes");
        await Assert.That(tool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("text", out _))
            .IsTrue();
    }

    /// <summary>
    ///     #2228: a large catalog is walked with a bounded cursor chain. Every
    ///     tool appears exactly once and the chain terminates instead of looping.
    /// </summary>
    [Test]
    public async Task ToolsList_LargeCatalog_PaginatesAndTerminates()
    {
        var loadHost = CreateLoadHost();
        const int total = 13;
        for (int i = 0; i < total; i++)
            loadHost.RegisterTool(new NamedTool($"tool_{i:00}", $"Description for tool {i}"));

        var server = CreateServer(loadHost, maxToolsPerPage: 3);
        var seen = new List<string>();
        string? cursor = null;
        int pages = 0;
        do
        {
            string request = cursor is null
                ? """{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""
                : "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{\"cursor\":\""
                  + cursor + "\"}}";
            using var doc = await CallAsync(server, request);
            var result = doc.RootElement.GetProperty("result");
            foreach (var tool in result.GetProperty("tools").EnumerateArray())
                seen.Add(tool.GetProperty("name").GetString()!);
            cursor = result.TryGetProperty("nextCursor", out var nc) ? nc.GetString() : null;
            pages++;
            await Assert.That(pages).IsLessThan(20)
                .Because("the cursor chain must terminate rather than loop forever");
        } while (cursor is not null);

        await Assert.That(seen.Count).IsEqualTo(total);
        await Assert.That(seen.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(total)
            .Because("the same tool must not be served twice across pages");
        await Assert.That(seen.Min(StringComparer.Ordinal)).IsEqualTo("tool_00");
        await Assert.That(seen.Max(StringComparer.Ordinal)).IsEqualTo("tool_12");
    }

    /// <summary>#2228: the byte cap also bounds a page, independent of the count cap.</summary>
    [Test]
    public async Task ToolsList_ByteCap_BoundsPageBySize()
    {
        var loadHost = CreateLoadHost();
        for (int i = 0; i < 5; i++)
            loadHost.RegisterTool(new NamedTool($"t{i}", new string('x', 200)));

        // Every entry exceeds the byte cap, so each page carries exactly one tool.
        var server = CreateServer(loadHost, maxToolsPerPage: 50, maxPageBytes: 64);
        using var first = await CallAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var result = first.RootElement.GetProperty("result");
        await Assert.That(result.GetProperty("tools").GetArrayLength()).IsEqualTo(1);
        await Assert.That(result.TryGetProperty("nextCursor", out _)).IsTrue();
    }

    [Test]
    public async Task ToolsList_AdvertisesOutputSchema()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new EchoTool());
        var server = CreateServer(loadHost);
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var tool = doc.RootElement.GetProperty("result").GetProperty("tools")[0];
        var outputSchema = tool.GetProperty("outputSchema");
        await Assert.That(outputSchema.GetProperty("type").GetString()).IsEqualTo("object");
    }

    [Test]
    public async Task Initialize_AdvertisesListChangedCapability()
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{"tools":{"listChanged":true}}}}""");

        var caps = doc.RootElement.GetProperty("result").GetProperty("capabilities");
        await Assert.That(caps.GetProperty("tools").GetProperty("listChanged").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task ToolsCall_StructuredContent_OmittedWithoutClientCapability()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new StructuredTool());
        var server = CreateServer(loadHost);
        using var doc = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"structured"}}""");

        var result = doc.RootElement.GetProperty("result");
        await Assert.That(result.TryGetProperty("structuredContent", out _)).IsFalse()
            .Because("a client that never opted in keeps the old wire shape");
    }

    /// <summary>#2228: structuredContent reaches the client with JSON types intact.</summary>
    [Test]
    public async Task ToolsCall_StructuredContent_PreservedWithClientCapability()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new StructuredTool());
        var server = CreateServer(loadHost);

        using var init = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{"tools":{"structuredContent":true}}}}""");
        await Assert.That(init.RootElement.GetProperty("result").TryGetProperty("protocolVersion", out _)).IsTrue();

        using var doc = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"structured"}}""");
        var result = doc.RootElement.GetProperty("result");
        await Assert.That(result.TryGetProperty("structuredContent", out var structured)).IsTrue();
        await Assert.That(structured.GetProperty("count").GetInt32()).IsEqualTo(42);
        await Assert.That(structured.GetProperty("ok").GetBoolean()).IsTrue();
        await Assert.That(structured.GetProperty("nested").GetProperty("label").GetString()).IsEqualTo("typed");
    }

    [Test]
    public async Task RegisteringAndUnregisteringTools_SignalsTheChangeNotifier()
    {
        var loadHost = CreateLoadHost();
        var notifier = new McpToolListChangeNotifier();
        _ = CreateServer(loadHost, notifier: notifier);

        await Assert.That(notifier.CurrentGeneration).IsEqualTo(0);
        loadHost.RegisterTool(new NamedTool("a", "A"));
        await Assert.That(notifier.CurrentGeneration).IsEqualTo(1);
        loadHost.UnregisterTool(ToolName.Create("a"));
        await Assert.That(notifier.CurrentGeneration).IsEqualTo(2)
            .Because("both add and remove must fold into the same debounced signal");
    }

    [Test]
    public async Task ToolsCall_ExecutesToolAndReturnsTextResult()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new EchoTool());
        var server = CreateServer(loadHost);
        using var doc = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hi"}}}""");

        var result = doc.RootElement.GetProperty("result");
        await Assert.That(result.GetProperty("isError").GetBoolean()).IsFalse();
        await Assert.That(result.GetProperty("content")[0].GetProperty("text").GetString())
            .IsEqualTo("echo:hi");
    }

    // #1808 (partial): the three invalid-params shapes share one body. Keeping
    // the wire shape as data preserves every case and removes the copied
    // assertion block the duplicate-test-body gate reports.
    [Test]
    [Arguments("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{"cursor":"not-a-number"}}""")]
    [Arguments("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"nope"}}""")]
    [Arguments("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{}}""")]
    public async Task InvalidRequests_ReturnInvalidParams(string request)
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(server, request);

        await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32())
            .IsEqualTo(-32602);
    }

    [Test]
    public async Task ToolsCall_ThrowingTool_ReturnsIsErrorAndServerStaysAlive()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new ThrowingTool());
        var server = CreateServer(loadHost);
        using var failed = await CallAsync(
            server,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"boom"}}""");

        var result = failed.RootElement.GetProperty("result");
        await Assert.That(result.GetProperty("isError").GetBoolean()).IsTrue();
        await Assert.That(result.GetProperty("content")[0].GetProperty("text").GetString())
            .Contains("boom failed");

        // One bad tool cannot wedge the loop: the next frame is still served.
        using var ping = await CallAsync(server, """{"jsonrpc":"2.0","id":4,"method":"ping"}""");
        await Assert.That(ping.RootElement.TryGetProperty("result", out _)).IsTrue();
    }

    [Test]
    public async Task UnknownMethod_ReturnsMethodNotFound()
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":5,"method":"frobnicate"}""");

        await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32())
            .IsEqualTo(-32601);
    }

    [Test]
    public async Task Ping_ReturnsEmptyResult()
    {
        var server = CreateServer(CreateLoadHost());
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":4,"method":"ping"}""");

        await Assert.That(doc.RootElement.GetProperty("result").ValueKind).IsEqualTo(JsonValueKind.Object);
    }

    [Test]
    public async Task NotificationsAndUnaddressedFrames_GetNoResponse()
    {
        var server = CreateServer(CreateLoadHost());

        string? initialized = await server
            .HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""", CancellationToken.None)
            .ConfigureAwait(false);
        await Assert.That(initialized is null).IsTrue()
            .Because("notifications/initialized is a no-op by contract");

        string? noMethod = await server
            .HandleLineAsync("""{"jsonrpc":"2.0","id":6}""", CancellationToken.None)
            .ConfigureAwait(false);
        await Assert.That(noMethod is null).IsTrue()
            .Because("a frame without a method is ignored, never answered");
    }

    /// <summary>
    ///     The #1041 capability table as an executable spec: tools are the one
    ///     capability the split host exposes. Every other door REFUSES with a
    ///     reason instead of accepting a registration it never performed (#1758),
    ///     and nothing but tools reaches <c>tools/list</c>.
    /// </summary>
    /// <remarks>
    ///     The REASON each refusal gives is the one the product declares
    ///     (<c>PluginRouteAxisRegistry</c>, #1723) — the carriage suite in
    ///     <c>PluginRouteAxisCarriageTests</c> pins that; here the verdict and
    ///     the axis name are what matters.
    /// </remarks>
    [Test]
    public async Task NonToolRegistrations_RefusedWithAReason_AndNeverExposedOverMcp()
    {
        var loadHost = CreateLoadHost();

        var providerId = ProviderId.TryCreate("s3-probe");
        await Assert.That(providerId.IsSuccess).IsTrue();

        var provider = loadHost.RegisterProvider(providerId.Value, () => null!);
        await Assert.That(provider.IsSuccess).IsFalse();
        await Assert.That(provider.Error).Contains("IProviderPlugin");

        var agent = loadHost.RegisterAgent(AgentDefinition.CodeDefault("probe-model", "probe-provider"));
        await Assert.That(agent.IsSuccess).IsFalse();
        await Assert.That(agent.Error).Contains("IAgentPlugin");

        var tui = loadHost.RegisterTuiPlugin(new ProbeTuiPlugin());
        await Assert.That(tui.IsSuccess).IsFalse();
        await Assert.That(tui.Error).Contains("ITuiPlugin");

        var panel = loadHost.RegisterPanelProvider(new ProbePanel());
        await Assert.That(panel.IsSuccess).IsFalse();
        await Assert.That(panel.Error).Contains("ITuiPanelPlugin");

        var store = loadHost.RegisterSessionStore("s3store", () => null!);
        await Assert.That(store.IsSuccess).IsFalse();
        await Assert.That(store.Error).Contains("ISessionStorePlugin");

        var backend = loadHost.RegisterTuiBackend("s3backend", null, () => null!);
        await Assert.That(backend.IsSuccess).IsFalse();
        await Assert.That(backend.Error).Contains("ITuiBackendPlugin");

        var server = CreateServer(loadHost);
        using var doc = await CallAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        await Assert.That(doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength())
            .IsEqualTo(0);
    }

    /// <summary>
    ///     #1055 acceptance data: per-call dispatch overhead of the JSON-RPC
    ///     loop, measured loopback (no transport, no spawn). A tool call that
    ///     costs more than this bound in pure dispatch would be felt on every
    ///     agent turn, which is what this suite forbids.
    /// </summary>
    [Test]
    public async Task ToolsCall_DispatchLatency_StaysInteractive()
    {
        var loadHost = CreateLoadHost();
        loadHost.RegisterTool(new EchoTool());
        var server = CreateServer(loadHost);
        const string request =
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hi"}}}""";

        // Warmup: JIT + first-dispatch path, not measured.
        _ = await server.HandleLineAsync(request, CancellationToken.None).ConfigureAwait(false);

        const int iterations = 60;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            _ = await server.HandleLineAsync(request, CancellationToken.None).ConfigureAwait(false);
        sw.Stop();

        double meanMs = sw.Elapsed.TotalMilliseconds / iterations;
        TestContext.Current?.Output.WriteLine(
            $"plugin-host tools/call dispatch: mean {meanMs:F3} ms over {iterations} calls "
            + "(in-process loopback, transport excluded)");

        await Assert.That(meanMs < 100.0).IsTrue()
            .Because($"loopback dispatch must stay far below interactivity budgets (measured mean {meanMs:F3} ms)");
    }

    /// <summary>Simple named tool used to build a large catalog for pagination.</summary>
    private sealed class NamedTool(string name, string description) : ITool
    {
        public ToolName Name => ToolName.Create(name);
        public string DisplayName => name;
        public string Description => description;
        public JsonDocument ParameterSchema => JsonDocument.Parse("""{"type":"object"}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(ToolResult.Success(name));
    }

    /// <summary>Tool whose result carries typed structured metadata (#2228).</summary>
    private sealed class StructuredTool : ITool
    {
        public ToolName Name => ToolName.Create("structured");
        public string DisplayName => "Structured";
        public string Description => "Returns structured content";
        public JsonDocument ParameterSchema => JsonDocument.Parse("""{"type":"object"}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext context, CancellationToken cancellationToken = default)
        {
            using var doc = JsonDocument.Parse(
                """{"count":42,"ok":true,"nested":{"label":"typed"}}""");
            return Task.FromResult(ToolResult.Success("structured result", metadata: doc.RootElement.Clone()));
        }
    }

    private sealed class EchoTool : ITool
    {
        public ToolName Name => ToolName.Create("echo");
        public string DisplayName => "Echo";
        public string Description => "Echoes the 'text' argument back";
        public JsonDocument ParameterSchema => JsonDocument.Parse(
            """{"type":"object","properties":{"text":{"type":"string"}}}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext context, CancellationToken cancellationToken = default)
        {
            string text = args.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString()!
                : string.Empty;
            return Task.FromResult(ToolResult.Success("echo:" + text));
        }
    }

    private sealed class ThrowingTool : ITool
    {
        public ToolName Name => ToolName.Create("boom");
        public string DisplayName => "Boom";
        public string Description => "Always throws";
        public JsonDocument ParameterSchema => JsonDocument.Parse("""{"type":"object"}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom failed");
    }

    private sealed class ProbeTuiPlugin : ITuiPlugin
    {
        public string Name => "s3probe";
        public Version Version => new(1, 0, 0);
        public string Description => "Parity probe: closed seam stays discarded out-of-process";

        public void RegisterTui(ViewRegistry views, ViewModelRegistry viewModels)
        {
        }
    }

    private sealed class ProbePanel : IPanelProvider
    {
        public string Id => "s3probe";
        public string Title => "S3 Probe";
        public TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;
        public int DefaultSize => 5;
        public object? Build(PanelContext ctx) => null;
        public bool OnKey(UiKey key, PanelContext ctx) => false;
    }
}
