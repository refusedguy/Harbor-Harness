using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using Harbor.Registries;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using Harbor.Registries.Agents;
using Harbor.Registries.Tools;

using FakeToolBase = Harbor.TestKit.Generated.FakeTool; // #1769: generated double

namespace Harbor.Registries.Tests;

public class AgentRegistryTests
{
    [Test]
    public async Task GetAgent_RegisteredAgent_ReturnsSuccess()
    {
        var registry = new AgentRegistry();
        var agent = AgentDefinition.CodeDefault("gpt-4o", "openai");
        registry.Register(agent);

        var result = registry.GetAgent(agent.Name);
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Name).IsEqualTo(agent.Name);
    }

    [Test]
    public async Task GetAgent_UnregisteredAgent_ReturnsFailure()
    {
        var registry = new AgentRegistry();
        var result = registry.GetAgent(AgentName.Create("nonexistent"));
        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task Register_DuplicateAgent_ReturnsFailure()
    {
        var registry = new AgentRegistry();
        var agent = AgentDefinition.CodeDefault("gpt-4o", "openai");
        registry.Register(agent);
        var result = registry.Register(agent);
        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task Unregister_ExistingAgent_ReturnsSuccess()
    {
        var registry = new AgentRegistry();
        var agent = AgentDefinition.CodeDefault("gpt-4o", "openai");
        registry.Register(agent);
        var result = registry.Unregister(agent.Name);
        await Assert.That(result.IsSuccess).IsTrue();
    }

    [Test]
    public async Task Unregister_NonexistentAgent_ReturnsFailure()
    {
        var registry = new AgentRegistry();
        var result = registry.Unregister(AgentName.Create("nonexistent"));
        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task GetAllAgents_EmptyRegistry_ReturnsEmpty()
    {
        var registry = new AgentRegistry();
        await Assert.That(registry.GetAllAgents().Count).IsEqualTo(0);
    }

    [Test]
    public async Task GetAllAgents_WithAgents_ReturnsAll()
    {
        var registry = new AgentRegistry();
        registry.Register(AgentDefinition.CodeDefault("gpt-4o", "openai"));
        registry.Register(AgentDefinition.PlanDefault("gpt-4o", "openai"));
        registry.Register(AgentDefinition.ExploreDefault("gpt-4o", "openai"));
        await Assert.That(registry.GetAllAgents().Count).IsEqualTo(3);
    }
}


public class ToolRegistryTests
{
    private sealed class StubTool : FakeToolBase
    {
        public StubTool()
        {
            Name = ToolName.Create("stub_tool");
            DisplayName = "Stub Tool";
            Description = "A stub tool for testing.";
            ExecuteAsyncValue = ToolResult.Success("stub");
        }
    }

    [Test]
    public async Task ToolRegistry_Register_ReturnsSuccess()
    {
        var registry = new ToolRegistry();
        var result = registry.Register(new StubTool());
        await Assert.That(result.IsSuccess).IsTrue();
    }

    [Test]
    public async Task ToolRegistry_Register_Duplicate_ReturnsFailure()
    {
        var registry = new ToolRegistry();
        var tool = new StubTool();
        registry.Register(tool);
        var result = registry.Register(tool);
        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task ToolRegistry_GetTool_ReturnsRegisteredTool()
    {
        var registry = new ToolRegistry();
        var tool = new StubTool();
        registry.Register(tool);
        var result = registry.GetTool(tool.Name);
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Name).IsEqualTo(tool.Name);
    }

    [Test]
    public async Task ToolRegistry_GetTool_Unregistered_ReturnsFailure()
    {
        var registry = new ToolRegistry();
        var result = registry.GetTool(ToolName.Create("nonexistent"));
        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task ToolRegistry_ResolveTools_ReturnsRegisteredTools()
    {
        var registry = new ToolRegistry();
        registry.Register(new StubTool());
        registry.Freeze();
        var result = registry.ResolveTools("code");
        await Assert.That(result.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task ToolRegistry_ResolveTools_FilteredByPermission_ReturnsOnlyAllowed()
    {
        var registry = new ToolRegistry();
        registry.Register(new StubTool());
        registry.Freeze();

        var permission = new PermissionRuleset(new[]
        {
            new PermissionRule("stub_tool", "*", PermissionAction.Deny)
        });

        var result = registry.ResolveTools("code", permission);
        await Assert.That(result.Count).IsEqualTo(0);
    }
}
