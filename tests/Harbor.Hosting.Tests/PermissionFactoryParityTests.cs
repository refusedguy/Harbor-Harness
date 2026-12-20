using System.Reflection;
using System.Text.Json;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Permissions;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     HC-02: one Hosting-owned permission factory reads the live safety
///     policies, path policies, overlay and config store; app overrides pass
///     only the asker.
/// </summary>
[NotInParallel("hosting")]
public sealed class PermissionFactoryParityTests
{
    private static string TempHarborDir() =>
        Path.Combine(Path.GetTempPath(), "harbor-hosting-tests", Guid.NewGuid().ToString("N"));

    private static ServiceProvider Compose(string? harborDir = null)
    {
        var services = new ServiceCollection();
        services.AddHarbor(new HarborComposeOptions
        {
            HarborDir = harborDir ?? TempHarborDir(),
            DefaultStorageBackend = "memory",
            DefaultTuiRenderer = "plain",
        });
        return services.BuildServiceProvider();
    }

    private static Func<IReadOnlyList<IArgSafetyPolicy>> ReadSafetyPolicyDelegate(PermissionService service)
    {
        FieldInfo? field = typeof(PermissionService).GetField(
            "_safetyPolicies",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(service) is not Func<IReadOnlyList<IArgSafetyPolicy>> supplier)
        {
            throw new InvalidOperationException("PermissionService._safetyPolicies delegate was not found.");
        }
        return supplier;
    }

    [Test]
    public async Task HostingFactory_UsesLiveSafetyPoliciesAndOverlay()
    {
        using ServiceProvider sp = Compose();
        var registry = sp.GetRequiredService<IToolRegistry>();
        var overlay = sp.GetRequiredService<SessionPermissionOverlay>();
        var service = (PermissionService)sp.GetRequiredService<IPermissionService>();

        await Assert.That(registry.Register(new ProbePathTool()).IsSuccess).IsTrue();
        IReadOnlyList<IArgSafetyPolicy> policies = ReadSafetyPolicyDelegate(service)();
        await Assert.That(policies.OfType<PathGuardSafetyPolicy>().Any(p => p.AppliesTo("hc02_probe_path")))
            .IsTrue()
            .Because("the Hosting permission factory must read live safety policies from the tool registry");

        overlay.DenyForSession("read", "secret.txt");
        using JsonDocument args = JsonDocument.Parse("""{"path":"secret.txt"}""");
        var result = await service.CheckAsync("code", "read", args.RootElement);
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Action).IsEqualTo(PermissionAction.Deny)
            .Because("the Hosting permission factory must pass the DI overlay instance");
    }

    [Test]
    public async Task HostingFactory_WithAsker_PreservesLiveDependenciesAndUsesAsker()
    {
        using ServiceProvider sp = Compose();
        var registry = sp.GetRequiredService<IToolRegistry>();
        var overlay = sp.GetRequiredService<SessionPermissionOverlay>();
        int asked = 0;
        var service = PermissionServiceFactory.Create(sp, (_, _) =>
        {
            asked++;
            return Task.FromResult(new PermissionResponse(PermissionAction.Allow, PersistDecision: false));
        });

        await Assert.That(registry.Register(new ProbePathTool()).IsSuccess).IsTrue();
        IReadOnlyList<IArgSafetyPolicy> policies = ReadSafetyPolicyDelegate(service)();
        await Assert.That(policies.OfType<PathGuardSafetyPolicy>().Any(p => p.AppliesTo("hc02_probe_path")))
            .IsTrue();

        overlay.DenyForSession("write", "secret.txt");
        using JsonDocument args = JsonDocument.Parse("""{"path":"secret.txt"}""");
        var denied = await service.CheckAsync("code", "write", args.RootElement);
        await Assert.That(denied.Value.Action).IsEqualTo(PermissionAction.Deny);

        // Overlay is the same DI instance even when an asker is supplied.
        overlay.EndSession();
        var alive = await service.CheckAsync("code", "write", args.RootElement);
        await Assert.That(alive.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(asked).IsEqualTo(1)
            .Because("the supplied asker is the one the factory uses");
    }

    [Test]
    public async Task HostingComposition_AppliesConfiguredPermissionsAndResolvesConfiguredTools()
    {
        string dir = TempHarborDir();
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "config.json"), """
            {
              "provider": "kilocode",
              "model": "kilocode/kilo-auto/free",
              "agent": "code",
              "onboarded": true,
              "permissions": {
                "code": [
                  {"Permission":"edit","Pattern":"*","Action":0},
                  {"Permission":"write","Pattern":"*","Action":0},
                  {"Permission":"bash","Pattern":"*","Action":0},
                  {"Permission":"edit","Pattern":".harbor/config.json","Action":0}
                ]
              }
            }
            """);
        try
        {
            using ServiceProvider sp = Compose(dir);
            var agentResult = sp.GetRequiredService<IAgentRegistry>().GetAgent(AgentName.Create("code"));
            await Assert.That(agentResult.IsSuccess).IsTrue();
            AgentDefinition agent = agentResult.Value;

            await Assert.That(agent.Permission.Evaluate("edit", "cart.py")).IsEqualTo(PermissionAction.Allow);
            await Assert.That(agent.Permission.Evaluate("write", "cart.py")).IsEqualTo(PermissionAction.Allow);
            await Assert.That(agent.Permission.Evaluate("bash", "python3 -m unittest -v")).IsEqualTo(PermissionAction.Allow);
            await Assert.That(agent.Permission.Evaluate("edit", ".harbor/config.json"))
                .IsNotEqualTo(PermissionAction.Allow)
                .Because("configured permissions must still ignore Harbor's own settings paths");

            string[] toolNames = sp.GetRequiredService<IToolRegistry>()
                .ResolveTools("code", agent.Permission)
                .Select(t => t.Name.Value)
                .ToArray();
            await Assert.That(toolNames).Contains("edit");
            await Assert.That(toolNames).Contains("write");
            await Assert.That(toolNames).Contains("bash");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class ProbePathTool : ITool
    {
        public ToolName Name => ToolName.Create("hc02_probe_path");
        public string DisplayName => "HC-02 probe";
        public string Description => "Synthetic path tool for the permission factory parity test.";
        public JsonDocument ParameterSchema => JsonDocument.Parse("""{"type":"object"}""");
        public ExecutionMode ExecutionMode => ExecutionMode.Parallel;
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Path();
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => Array.Empty<string>();

        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ToolResult.Success("ok"));
    }
}
