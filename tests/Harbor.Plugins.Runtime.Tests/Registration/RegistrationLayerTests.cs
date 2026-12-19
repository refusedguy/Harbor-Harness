using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Abstractions;
using Harbor.Plugins.Registration;
using Harbor.Plugins.Runtime.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.Plugins.Runtime.Tests.Registration;
/// <summary>
///     Tests for the Registration layer: <see cref="PluginRegistrar" /> and
///     <see cref="SafePluginRegistrar" />.
/// </summary>
public sealed class RegistrationLayerTests
{
    /// <summary>
    ///     Test 1 — <see cref="PluginRegistrar" /> calls Initialize on the plugin and
    ///     dispatches RegisterTools into the host when the plugin is an IToolPlugin.
    /// </summary>
    [Test]
    public async Task Registrar_ToolPlugin_CallsInitializeAndRegistersTools()
    {
        var host = new FakePluginLoadHost();
        var registrar = new PluginRegistrar(
            "/home/me/.harbor/plugins",
            NullLogger<PluginRegistrar>.Instance,
            NullLoggerFactory.Instance);
        var plugin = new FakeToolPlugin("reg-tool-1", "tool_reg_1");
        var loaded = new LoadedPlugin(
            plugin,
            plugin.Name,
            plugin.Version,
            plugin.GetType(),
            "/home/me/.harbor/plugins/reg1.cs",
            "abc",
            false);

        var result = registrar.Register(loaded, host);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(plugin.WasInitialized).IsTrue();
        await Assert.That(host.RegisteredTools.Count).IsEqualTo(1);
    }

    /// <summary>
    ///     Test 2 — <see cref="SafePluginRegistrar" /> swallows exceptions thrown by the
    ///     inner registrar and returns a failure result instead of propagating.
    /// </summary>
    [Test]
    public async Task SafeRegistrar_SwallowsExceptions_ReturnsFailure()
    {
        var host = new FakePluginLoadHost();
        var throwing = new ThrowingRegistrar();
        var safe = new SafePluginRegistrar(throwing, NullLogger.Instance);
        var loaded = new LoadedPlugin(
            new FakeToolPlugin("reg-throw", "tool_throw"),
            "reg-throw",
            new Version(1, 0, 0),
            typeof(object),
            "/x.cs",
            "x",
            false);

        var result = safe.Register(loaded, host);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("threw");
    }

    /// <summary>
    ///     Test 3 — <see cref="PluginRegistrar" /> reports a failure (not throw) when
    ///     Initialize throws. The error message should mention "Initialize".
    /// </summary>
    [Test]
    public async Task Registrar_InitializeThrows_ReturnsFailure()
    {
        var host = new FakePluginLoadHost();
        var registrar = new PluginRegistrar(
            "/home/me/.harbor/plugins",
            NullLogger<PluginRegistrar>.Instance,
            NullLoggerFactory.Instance);
        var plugin = new ThrowingInitializePlugin();
        var loaded = new LoadedPlugin(
            plugin,
            plugin.Name,
            plugin.Version,
            plugin.GetType(),
            "/x.cs",
            "x",
            false);

        var result = registrar.Register(loaded, host);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("Initialize");
    }

    /// <summary>
    ///     Test 4 — <see cref="PluginRegistrar" /> builds a PluginContext whose
    ///     DataDirectory is derived from the configured plugin root and the plugin's
    ///     Name. We verify by capturing the context inside a fake plugin.
    /// </summary>
    [Test]
    public async Task Registrar_BuildsContextWithDataDirectoryUnderPluginRoot()
    {
        var host = new FakePluginLoadHost();
        var registrar = new PluginRegistrar(
            "/home/me/.harbor/plugins",
            NullLogger<PluginRegistrar>.Instance,
            NullLoggerFactory.Instance);
        var plugin = new ContextCapturingPlugin("capture-1");
        var loaded = new LoadedPlugin(
            plugin,
            plugin.Name,
            plugin.Version,
            plugin.GetType(),
            "/home/me/.harbor/plugins/cap1.cs",
            "x",
            false);

        registrar.Register(loaded, host);

        await Assert.That(plugin.CapturedContext).IsNotNull();
        await Assert.That(plugin.CapturedContext!.DataDirectory)
            .IsEqualTo("/home/me/.harbor/plugins/data/capture-1");
    }

    /// <summary>
    ///     Test 5: #1758, a door that REFUSES a registration must fail the
    ///     plugin's registration. The registrar used to log the refusal and then
    ///     hand the plugin back as <c>Success</c>, so the caller could not tell
    ///     "fully wired" from "half-wired", and the load path went on to log
    ///     "Loaded plugin X" for a plugin that had contributed nothing.
    /// </summary>
    [Test]
    public async Task Registrar_HostRefusesTheDoor_TheRegistrationFails()
    {
        var host = new RefusingPluginLoadHost();
        var registrar = new PluginRegistrar(
            "/home/me/.harbor/plugins",
            NullLogger<PluginRegistrar>.Instance,
            NullLoggerFactory.Instance);
        var plugin = new FakeToolPlugin("reg-refused", "tool_refused");
        var loaded = new LoadedPlugin(
            plugin,
            plugin.Name,
            plugin.Version,
            plugin.GetType(),
            "/home/me/.harbor/plugins/reg-refused.cs",
            "abc",
            false);

        var result = registrar.Register(loaded, host);

        await Assert.That(result.IsFailure).IsTrue()
            .Because("the host refused the tool registration, so the plugin did not arrive wired. "
                   + "Answering Success here is what let a dropped registration look like an active plugin");
        await Assert.That(result.Error).Contains("rejected")
            .Because("the failure must say that the registration was rejected, not merely that something "
                   + "went wrong");
        await Assert.That(result.Error).Contains(RefusingPluginLoadHost.Reason)
            .Because("the host's own reason is what the user needs: the door was refused because the "
                   + "route does not carry that capability");
    }

    /// <summary>
    ///     Test 6: #1758, a host that ACCEPTS every door still yields a
    ///     successful registration. The refusal path must not turn every plugin
    ///     into a failure.
    /// </summary>
    [Test]
    public async Task Registrar_HostAcceptsEveryDoor_TheRegistrationSucceeds()
    {
        var host = new FakePluginLoadHost();
        var registrar = new PluginRegistrar(
            "/home/me/.harbor/plugins",
            NullLogger<PluginRegistrar>.Instance,
            NullLoggerFactory.Instance);
        var plugin = new FakeToolPlugin("reg-accepted", "tool_accepted");
        var loaded = new LoadedPlugin(
            plugin,
            plugin.Name,
            plugin.Version,
            plugin.GetType(),
            "/home/me/.harbor/plugins/reg-accepted.cs",
            "abc",
            false);

        var result = registrar.Register(loaded, host);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(host.RegisteredTools.Count).IsEqualTo(1);
    }

    /// <summary>
    ///     HC-25 / V2-11: the plugin builder's eager provider overload must
    ///     invoke the factory once and register that same instance, not invoke
    ///     it again on first resolution.
    /// </summary>
    [Test]
    public async Task Registrar_EagerProviderOverload_InvokesFactoryOnceAndReusesInstance()
    {
        var host = new FakePluginLoadHost();
        PluginRegistrar registrar = PluginGateFixture.NewRegistrar();
        ProviderId providerId = ProviderId.Create("eager-plugin-provider");
        int constructions = 0;
        ILlmClient? built = null;
        var plugin = new EagerProviderPlugin(
            () =>
            {
                Interlocked.Increment(ref constructions);
                built = new EagerProviderClient(providerId);
                return built;
            });

        Result<IPluginRun> result = registrar.Register(PluginGateFixture.Loaded(plugin), host);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(constructions).IsEqualTo(1)
            .Because("the eager overload reads the id by invoking the factory once at registration.");

        Func<ILlmClient>? registered = host.ProviderFactoryFor(providerId);
        await Assert.That(registered).IsNotNull();
        ILlmClient first = registered!();
        ILlmClient second = registered!();

        await Assert.That(constructions).IsEqualTo(1)
            .Because("resolution must reuse the already-built client, not construct a second one.");
        await Assert.That(ReferenceEquals(first, built)).IsTrue();
        await Assert.That(ReferenceEquals(second, first)).IsTrue();
    }

    private sealed class EagerProviderPlugin(Func<ILlmClient> factory) : IProviderPlugin
    {
        public string Name => "eager-provider-plugin";
        public Version Version => new(1, 0, 0);
        public Version RequiredHarborVersion => new(0, 4, 0);
        public string Description => "eager provider test plugin";
        public void Initialize(PluginContext context) { }
        public void RegisterProviders(IProviderRegistryBuilder builder) => builder.AddProvider(factory);
        public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EagerProviderClient(ProviderId providerId) : ILlmClient
    {
        public ProviderId ProviderId { get; } = providerId;

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));
    }

    private sealed class FakeToolPlugin : IToolPlugin
    {
        private readonly string _toolName;
        public FakeToolPlugin(string name, string toolName)
        {
            Name = name;
            _toolName = toolName;
        }
        public bool WasInitialized { get; private set; }
        public string Name { get; }
        public Version Version => new(1, 0, 0);
        public Version RequiredHarborVersion => new(0, 4, 0);
        public string Description => "fake";
        public void Initialize(PluginContext context) => WasInitialized = true;
        public void RegisterTools(IToolRegistryBuilder builder) => builder.AddTool(new FakeTool(_toolName));
        public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeTool : ITool
    {
        public FakeTool(string name) { Name = ToolName.Create(name); }
        public ToolName Name { get; }

        /// <inheritdoc />
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;

        public string DisplayName => "fake";
        public string Description => "fake";
        public JsonDocument ParameterSchema =>
            JsonDocument.Parse("{\"type\":\"object\"}");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();
        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ToolResult.Success("ok"));
    }

    private sealed class ThrowingInitializePlugin : IPlugin
    {
        public string Name => "throw-init";
        public Version Version => new(1, 0, 0);
        public Version RequiredHarborVersion => new(0, 4, 0);
        public string Description => "throws on init";
        public void Initialize(PluginContext context) => throw new InvalidOperationException("boom");
        public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ContextCapturingPlugin : IPlugin
    {
        public ContextCapturingPlugin(string name) { Name = name; }
        public PluginContext? CapturedContext { get; private set; }
        public string Name { get; }
        public Version Version => new(1, 0, 0);
        public Version RequiredHarborVersion => new(0, 4, 0);
        public string Description => "captures context";
        public void Initialize(PluginContext context) => CapturedContext = context;
        public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ThrowingRegistrar : IPluginRegistrar
    {
        public Result<IPluginRun> Register(
            LoadedPlugin plugin,
            IPluginLoadHost host,
            PluginRunMode mode = PluginRunMode.Run)
            => throw new InvalidOperationException("registrar exploded");
    }
}
