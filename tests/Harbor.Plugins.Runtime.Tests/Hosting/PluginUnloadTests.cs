using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Abstractions;
using Harbor.Plugins.Compilation;
using Harbor.Plugins.Hosting;
using Harbor.Plugins.Instantiation;
using Harbor.Plugins.Registration;
using Harbor.Plugins.Runtime.Tests.TestSupport;
using Harbor.Plugins.Storage;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Plugins.Runtime.Tests.Hosting;

/// <summary>
///     HC-39 / V7-05: the collectible load context is threaded through the
///     compiled and loaded records, unloaded only after the run stops and its
///     registrations are taken back, and a reload serves the new plugin while
///     releasing the old context to the GC.
/// </summary>
public sealed class PluginUnloadTests
{
    [Test]
    public async Task Load_Stop_Reload_UnloadsOldContextAndServesNewVersion()
    {
        using var fixture = await PluginTestFixture.CreateAsync("context-unload").ConfigureAwait(false);
        Directory.CreateDirectory(fixture.CacheDir);

        var references = new PluginAssemblyReferences(NullLogger<PluginAssemblyReferences>.Instance);
        var compiler = new CachingCompiler(
            new RoslynPluginCompiler(references),
            fixture.CacheDir,
            NullLogger<CachingCompiler>.Instance);
        var instantiator = new ReflectionPluginInstantiator();
        var source = new InMemoryPluginSource(
        [
            new PluginScript("reload.cs", VersionedPluginSource("v1", "reload_tool_v1", "one")),
        ]);
        PluginHost host = new PluginHostBuilder()
            .WithSource(source)
            .WithCompiler(compiler)
            .WithInstantiator(instantiator)
            .WithRegistrar(new SafePluginRegistrar(
                new PluginRegistrar(
                    fixture.PluginsDir,
                    NullLogger<PluginRegistrar>.Instance,
                    NullLoggerFactory.Instance),
                NullLogger.Instance))
            .WithOptions(o =>
            {
                o.PluginRoot = fixture.PluginsDir;
                o.ContinueOnError = false;
            })
            .Build(NullLogger<PluginHost>.Instance);
        var loadHost = new FakePluginLoadHost();

        WeakReference oldHandle = await LoadV1Async(host, loadHost).ConfigureAwait(false);
        await Assert.That(loadHost.RegisteredTools.Count).IsEqualTo(1);
        await Assert.That(loadHost.RegisteredTools[0].Name.Value).IsEqualTo("reload_tool_v1");

        Result stopped = await host.StopAsync("reload-plugin").ConfigureAwait(false);
        await Assert.That(stopped.IsSuccess).IsTrue();
        await Assert.That(loadHost.RegisteredTools.Count).IsEqualTo(0)
            .Because("the context must be unloaded only after the run stops and registrations are taken back.");

        var v2Script = new PluginScript(
            "reload.cs",
            VersionedPluginSource("v2", "reload_tool_v2", "two"));
        Result<CompiledPluginAssembly> compiled = await compiler.CompileAsync(v2Script).ConfigureAwait(false);
        await Assert.That(compiled.IsSuccess).IsTrue();
        Result<IReadOnlyList<LoadedPlugin>> instantiated = instantiator.Instantiate(compiled.Value);
        await Assert.That(instantiated.IsSuccess).IsTrue();

        Result updated = await host.UpdateAsync(instantiated.Value[0], loadHost).ConfigureAwait(false);
        await Assert.That(updated.IsSuccess).IsTrue();
        await Assert.That(loadHost.RegisteredTools.Count).IsEqualTo(1);
        ITool tool = loadHost.RegisteredTools[0];
        await Assert.That(tool.Name.Value).IsEqualTo("reload_tool_v2");

        ToolResult execution = await tool.ExecuteAsync(
            JsonDocument.Parse("{}").RootElement,
            TestToolContext.Create()).ConfigureAwait(false);
        await Assert.That(execution.Output).Contains("two");

        bool unloaded = false;
        for (int i = 0; i < 30 && !unloaded; i++)
        {
            ForceCollect();
            GC.WaitForPendingFinalizers();
            ForceCollect();
            unloaded = !oldHandle.IsAlive;
            if (!unloaded)
                await Task.Delay(10).ConfigureAwait(false);
        }

        await Assert.That(unloaded).IsTrue()
            .Because("stopping and replacing the old run must unload its collectible load context so the old assembly can be reclaimed.");
    }

    private static async Task<WeakReference> LoadV1Async(PluginHost host, FakePluginLoadHost loadHost)
    {
        Result<IReadOnlyList<LoadedPlugin>> load = await host.LoadAllAsync(loadHost).ConfigureAwait(false);
        await Assert.That(load.IsSuccess).IsTrue();
        LoadedPlugin loaded = load.Value[0];
        IDisposable handle = loaded.LoadHandle
            ?? throw new InvalidOperationException("compiled plugin did not carry its collectible load handle");
        return new WeakReference(handle);
    }

    [SuppressMessage("Performance", "S1215", Justification = "Collectible ALC unload test: must drive finalization to prove no leaks.")]
    private static void ForceCollect() => GC.Collect();

    private static string VersionedPluginSource(string version, string toolName, string output) => $$"""
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        using System.Threading;
        using System.Threading.Tasks;
        using CSharpFunctionalExtensions;
        using Harbor.Abstractions.Models;
        using Harbor.Abstractions.Models.Identifiers;
        using Harbor.Abstractions.Permissions;
        using Harbor.Abstractions.Plugins;
        using Harbor.Abstractions.Tools;
        using Microsoft.Extensions.Logging;

        public sealed class ReloadPlugin : IToolPlugin
        {
            public string Name => "reload-plugin";
            public Version Version => new(1, 0, 0);
            public Version RequiredHarborVersion => new(0, 4, 0);
            public string Description => "reload test {{version}}";

            public void Initialize(PluginContext context) { }

            public void RegisterTools(IToolRegistryBuilder builder) => builder.AddTool(new ReloadTool());

            public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        public sealed class ReloadTool : ITool
        {
            private static readonly ToolName Tool = ToolName.Create("{{toolName}}");
            public ToolName Name => Tool;
            public string DisplayName => "Reload {{version}}";
            public string Description => "reload test tool";
            public JsonDocument ParameterSchema => JsonDocument.Parse("{\"type\":\"object\"}");
            public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
            public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
            public string? PromptSnippet => null;
            public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

            public Task<ToolResult> ExecuteAsync(
                JsonElement args,
                ToolContext context,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(ToolResult.Success("{{output}}"));
        }
        """;
}
