using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Abstractions;
using Harbor.Plugins.Registration;
using Harbor.Plugins.Runtime.Tests.TestSupport;
using Harbor.Ui.Framework.Panels;
using TUnit.Assertions;

namespace Harbor.Plugins.Runtime.Tests.Registration;

/// <summary>
///     HC-38 / V7-12: a throw from the panel, session-store, or TUI-backend
///     registrar fails the registration and rolls back what landed earlier,
///     instead of swallowing the throw and reporting a wired plugin.
/// </summary>
public sealed class PluginRegistrarThrowRollbackTests
{
    private enum ThrowingAxis
    {
        Panel,
        SessionStore,
        TuiBackend,
    }

    [Test]
    public async Task PanelRegistrarThrows_FailsAndRollsBackEarlyTool() =>
        await AssertThrowRollsBackAsync(ThrowingAxis.Panel);

    [Test]
    public async Task SessionStoreRegistrarThrows_FailsAndRollsBackEarlyTool() =>
        await AssertThrowRollsBackAsync(ThrowingAxis.SessionStore);

    [Test]
    public async Task TuiBackendRegistrarThrows_FailsAndRollsBackEarlyTool() =>
        await AssertThrowRollsBackAsync(ThrowingAxis.TuiBackend);

    private static async Task AssertThrowRollsBackAsync(ThrowingAxis axis)
    {
        var host = new FakePluginLoadHost();
        PluginRegistrar registrar = PluginGateFixture.NewRegistrar();
        var plugin = new ThrowingAxisPlugin(axis);

        Result<IPluginRun> result = registrar.Register(PluginGateFixture.Loaded(plugin), host);

        await Assert.That(result.IsFailure).IsTrue()
            .Because("a registrar throw on any axis must fail registration, not be logged and swallowed.");
        await Assert.That(result.Error).Contains("threw")
            .Because("the outer guard owns every axis and reports the throw.");
        await Assert.That(host.RegisteredTools.Count).IsEqualTo(0)
            .Because("the tool registered before the throwing axis must be taken back.");
        await Assert.That(host.RegisteredPanelProviders.Count).IsEqualTo(0);
        await Assert.That(host.RegisteredSessionStores).IsEmpty();
        await Assert.That(host.RegisteredTuiBackends).IsEmpty();
    }

    private sealed class ThrowingAxisPlugin(ThrowingAxis axis) :
        IToolPlugin,
        ITuiPanelPlugin,
        ISessionStorePlugin,
        ITuiBackendPlugin
    {
        public string Name => "throwing-axis-plugin";
        public Version Version => new(1, 0, 0);
        public Version RequiredHarborVersion => new(0, 4, 0);
        public string Description => "throw axis test plugin";

        public void Initialize(PluginContext context) { }

        public void RegisterTools(IToolRegistryBuilder builder) =>
            builder.AddTool(new EarlyTool("early_tool"));

        public void RegisterPanels(IPanelRegistry registry)
        {
            if (axis == ThrowingAxis.Panel)
                throw new InvalidOperationException("panel registrar exploded");
        }

        public void RegisterSessionStores(ISessionStoreRegistrar registrar)
        {
            if (axis == ThrowingAxis.SessionStore)
                throw new InvalidOperationException("session-store registrar exploded");
        }

        public void RegisterTuiBackends(ITuiBackendRegistrar registrar)
        {
            if (axis == ThrowingAxis.TuiBackend)
                throw new InvalidOperationException("TUI-backend registrar exploded");
        }

        public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EarlyTool : ITool
    {
        private readonly ToolName _name;

        public EarlyTool(string name) => _name = ToolName.Create(name);

        public ToolName Name => _name;
        public string DisplayName => _name.Value;
        public string Description => "early tool";
        public JsonDocument ParameterSchema => JsonDocument.Parse("{\"type\":\"object\"}");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ToolResult.Success("ok"));
    }
}
