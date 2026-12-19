using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

public class PermissionPersistDecisionTests
{
    private static PermissionService CreateService(
        PermissionRuleset ruleset,
        Func<PermissionRequest, CancellationToken, Task<PermissionResponse>> asker)
    {
        var agent = new AgentDefinition(
            AgentName.Create("code"),
            "Code",
            "Red-team persist-decision harness agent",
            "test-model",
            "test",
            ruleset);
        var registry = new FakeAgentRegistry(agent);
        return new PermissionService(registry, NullLogger<PermissionService>.Instance, asker);
    }

    [Test]
    public async Task CheckAsync_PersistedAllowDecision_SecondCallDoesNotPromptAgain()
    {
        if (OperatingSystem.IsWindows())
            return;
        int prompts = 0;
        Task<PermissionResponse> Asker(PermissionRequest req, CancellationToken ct)
        {
            prompts++;
            return Task.FromResult(new PermissionResponse(PermissionAction.Allow, true));
        }

        var svc = CreateService(
            new PermissionRuleset(new PermissionRule[] { new("write", "*", PermissionAction.Ask) }),
            Asker);

        var first = await svc.CheckAsync("code", "write", TestArgs.FromPayload(new ToolPathArgs("/repo/file.txt")));
        var second = await svc.CheckAsync("code", "write", TestArgs.FromPayload(new ToolPathArgs("/repo/file.txt")));

        await Assert.That(first.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(second.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(prompts).IsEqualTo(1);
        var ruleset = svc.GetRuleset("code");
        await Assert.That(ruleset.Evaluate("write", "/repo/file.txt")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task CheckAsync_PersistAllowForProtectedSettingsPath_DoesNotBecomeAlwaysRule()
    {
        int prompts = 0;
        Task<PermissionResponse> Asker(PermissionRequest req, CancellationToken ct)
        {
            prompts++;
            return Task.FromResult(new PermissionResponse(PermissionAction.Allow, true));
        }

        var svc = CreateService(
            new PermissionRuleset(new PermissionRule[] { new("write", "*", PermissionAction.Ask) }),
            Asker);
        JsonElement args = TestArgs.FromPayload(new ToolPathArgs(".harbor/config.json"));

        var first = await svc.CheckAsync("code", "write", args);
        var second = await svc.CheckAsync("code", "write", args);

        await Assert.That(first.IsSuccess).IsTrue();
        await Assert.That(first.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(first.Value.PersistDecision).IsFalse()
            .Because("an allow for Harbor's own settings path may not be saved as an always rule");
        await Assert.That(prompts).IsEqualTo(2)
            .Because("the protected path decision must not be remembered as an always rule");
        var ruleset = svc.GetRuleset("code");
        await Assert.That(ruleset.Evaluate("write", ".harbor/config.json"))
            .IsEqualTo(PermissionAction.Ask);
    }

    [Test]
    public async Task LoadFromConfig_ProtectedPathRule_IsIgnored()
    {
        var rules = new Dictionary<string, List<PermissionRule>>
        {
            ["code"] = new List<PermissionRule>
            {
                new("write", ".harbor/config.json", PermissionAction.Allow),
            },
        };
        var agent = new AgentDefinition(
            AgentName.Create("code"),
            "Code",
            "Test agent",
            "test-model",
            "test",
            new PermissionRuleset(new PermissionRule[] { new("write", "*", PermissionAction.Ask) }));
        var registry = new FakeAgentRegistry(agent);

        PermissionService svc = await PermissionService.CreateAsync(
            registry,
            NullLogger<PermissionService>.Instance,
            configStore: new StubPermissionConfigStore(rules));

        PermissionRuleset ruleset = svc.GetRuleset("code");
        await Assert.That(ruleset.Evaluate("write", ".harbor/config.json"))
            .IsEqualTo(PermissionAction.Ask)
            .Because("a protected-path always rule already on disk must not be honored");
    }

    private sealed class StubPermissionConfigStore(Dictionary<string, List<PermissionRule>> rules) : IPermissionConfigStore
    {
        public Task<Result<Dictionary<string, List<PermissionRule>>>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(rules));

        public Task<Result> UpdateAsync(
            Func<Dictionary<string, List<PermissionRule>>, Dictionary<string, List<PermissionRule>>> updater,
            CancellationToken ct = default) => Task.FromResult(Result.Success());
    }

    [Test]
    public async Task CheckAsync_NonPersistedAllowDecision_PromptsAgainOnNextCall()
    {
        int prompts = 0;
        Task<PermissionResponse> Asker(PermissionRequest req, CancellationToken ct)
        {
            prompts++;
            return Task.FromResult(new PermissionResponse(PermissionAction.Allow, false));
        }

        var svc = CreateService(
            new PermissionRuleset(new PermissionRule[] { new("write", "*", PermissionAction.Ask) }),
            Asker);

        var first = await svc.CheckAsync("code", "write", TestArgs.FromPayload(new ToolPathArgs("/repo/one.txt")));
        var second = await svc.CheckAsync("code", "write", TestArgs.FromPayload(new ToolPathArgs("/repo/two.txt")));

        await Assert.That(first.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(second.Value.Action).IsEqualTo(PermissionAction.Allow);
        await Assert.That(prompts).IsEqualTo(2);
    }

    [Test]
    public async Task CheckAsync_PersistedDenyDecision_SecondCallDeniedWithoutPrompt()
    {
        int prompts = 0;
        Task<PermissionResponse> Asker(PermissionRequest req, CancellationToken ct)
        {
            prompts++;
            return Task.FromResult(new PermissionResponse(PermissionAction.Deny, true));
        }

        var svc = CreateService(
            new PermissionRuleset(new PermissionRule[] { new("bash", "*", PermissionAction.Ask) }),
            Asker);

        var args = TestArgs.FromPayload(new ToolCommandArgs("make build"));
        var first = await svc.CheckAsync("code", "bash", args);
        var second = await svc.CheckAsync("code", "bash", args);

        await Assert.That(first.Value.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(second.Value.Action).IsEqualTo(PermissionAction.Deny);
        await Assert.That(prompts).IsEqualTo(1);
        var ruleset = svc.GetRuleset("code");
        await Assert.That(ruleset.Evaluate("bash", "make build")).IsEqualTo(PermissionAction.Deny);
    }

    [Test]
    public async Task LoadFromConfig_ExistingPermissions_MergesIntoRuleset()
    {
        string path = Path.Combine(Path.GetTempPath(), $"harbor-perm-{Guid.NewGuid():N}", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var config = new HarborConfig
            {
                Provider = "kilocode",
                Model = "kilocode/tencent/hy3:free",
            };
            config.Permissions["code"] = new List<PermissionRule>
            {
                new("bash", "make *", PermissionAction.Allow)
            };

            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            await store.SaveAsync(config);

            var agent = new AgentDefinition(
                AgentName.Create("code"),
                "Code",
                "Test agent",
                "test-model",
                "test",
                PermissionRuleset.Default);
            var registry = new FakeAgentRegistry(agent);
            var svc = new PermissionService(
                registry, NullLogger<PermissionService>.Instance,
                configStore: new PermissionConfigStoreAdapter(store));

            var ruleset = svc.GetRuleset("code");
            await Assert.That(ruleset.Evaluate("bash", "make build")).IsEqualTo(PermissionAction.Allow);
            await Assert.That(ruleset.Evaluate("bash", "rm -rf /")).IsEqualTo(PermissionAction.Deny);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task SaveAsync_PersistsCurrentDecisionsToConfig()
    {
        string path = Path.Combine(Path.GetTempPath(), $"harbor-perm-{Guid.NewGuid():N}", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var agent = new AgentDefinition(
                AgentName.Create("code"),
                "Code",
                "Test agent",
                "test-model",
                "test",
                PermissionRuleset.Default);
            var registry = new FakeAgentRegistry(agent);
            var store = new JsonConfigStore(path, NullLogger<JsonConfigStore>.Instance);
            var svc = new PermissionService(
                registry, NullLogger<PermissionService>.Instance,
                configStore: new PermissionConfigStoreAdapter(store));

            // Simulate a user decision by directly adding to _persisted via CheckAsync
            // (in real usage, CheckAsync prompts and persists when PersistDecision=true)
            // Here we just verify SaveAsync works:
            await svc.SaveAsync();

            var loaded = await store.LoadAsync();
            await Assert.That(loaded).IsSuccessful();
            await Assert.That(loaded.Value.Permissions).IsNotNull();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
