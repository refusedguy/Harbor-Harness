using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Application.Agents;
using Harbor.Application.Permissions;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.Application.Tests.Fakes;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Application.Tests;

/// <summary>
///     #1516: TurnModelResolver.FindModel used to signal a missing model with a
///     null pointer that the caller wrapped in Maybe.From. It now answers
///     <c>Maybe&lt;ModelInfo&gt;</c> directly, so absence is a value at the type
///     level. These tests pin the observable hit, miss and resolution-failure
///     outcomes through the public AgentLoop seam; the miss path proves the None
///     never collapses back to a silent null (it becomes the "not found"
///     failure).
/// </summary>
public class TurnRunnerFindModelTests
{
    private static AgentDefinition AgentWithModel(string model, string provider = "test") => new(
        AgentName.Create("code"),
        "Code",
        "find-model harness",
        model,
        provider,
        new PermissionRuleset(new PermissionRule[] { new("*", "*", PermissionAction.Allow) }));

    private static TestSessionContext NewSession() => new(
        Session.Create("/tmp/harbor-find-model-tests", "code", "test", "test-model"));

    private static AgentLoop NewLoop(AgentDefinition agent, IProviderRegistry? providers = null)
    {
        // ScriptedLlmClient's catalog holds exactly one model: "test-model".
        var client = new ScriptedLlmClient(
        [
            new LlmEvent[]
            {
                TestEvents.TextDelta(delta: "ok"),
                TestEvents.StepFinish(1, usage: new Usage(1, 1))
            }
        ]);
        var agents = new FakeAgentRegistry(agent);
        return new AgentLoop(
            providers ?? new FakeProviderRegistry(client),
            new FakeToolRegistry(),
            agents,
            new StubSystemPromptBuilder(),
            new FakeCompactionService(),
            new FakeTokenTracker(),
            new RetryPolicy(),
            new FakeEventBus(),
            new PermissionService(agents, NullLogger<PermissionService>.Instance),
            new MessageConverter(),
            NullLogger<AgentLoop>.Instance);
    }

    [Test]
    public async Task RunAsync_ModelPresent_ResolvesAndSucceeds()
    {
        // Hit: the catalog's only model matches the agent's model.
        AgentDefinition agent = AgentWithModel("test-model");

        Result result = await NewLoop(agent).RunAsync(NewSession(), agent);

        await Assert.That(result.IsSuccess).IsTrue();
    }

    [Test]
    public async Task RunAsync_ModelAbsent_FailsWithNotFound()
    {
        // Miss: no catalog entry matches, so FindModel returns Maybe.None and
        // the caller's ToResult turns it into the same "not found" failure.
        AgentDefinition agent = AgentWithModel("missing-model");

        Result result = await NewLoop(agent).RunAsync(NewSession(), agent);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).IsEqualTo("Model 'missing-model' not found in provider 'test'.");
    }

    [Test]
    public async Task RunAsync_ProviderIdInvalid_FailsBeforeAnyRegistryLookup()
    {
        AgentDefinition agent = AgentWithModel("test-model", provider: "bad provider");
        var providers = new RejectingProviderRegistry("unexpected registry lookup", throwOnLookup: true);

        Result result = await NewLoop(agent, providers).RunAsync(NewSession(), agent);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("contains invalid characters")
            .Because("the provider-id parse is the first Bind step, so an invalid id stops before client lookup");
    }

    [Test]
    public async Task RunAsync_ClientResolutionFails_PropagatesRegistryError()
    {
        AgentDefinition agent = AgentWithModel("test-model");
        var providers = new RejectingProviderRegistry("provider 'test' is not configured", throwOnLookup: false);

        Result result = await NewLoop(agent, providers).RunAsync(NewSession(), agent);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).IsEqualTo("provider 'test' is not configured");
    }

    private sealed class RejectingProviderRegistry(string error, bool throwOnLookup) : IProviderRegistry
    {
        public IReadOnlyList<ProviderId> GetRegisteredProviderIds() => [];

        public Result<ILlmClient> GetClient(ProviderId providerId) =>
            throwOnLookup
                ? throw new InvalidOperationException("client lookup must not run after a failed provider-id parse")
                : Result.Failure<ILlmClient>(error);

        public Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default) =>
            throwOnLookup
                ? throw new InvalidOperationException("catalog lookup must not run after a failed client lookup")
                : Task.FromResult(Result.Failure<IReadOnlyList<ModelInfo>>(error));

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
            ProviderId providerId, CancellationToken cancellationToken = default) =>
            GetAllModelsAsync(cancellationToken);

        public void Register(ProviderId providerId, Func<ILlmClient> factory)
        {
        }

        public Result Unregister(ProviderId providerId) => Result.Failure("read-only registry");
    }
}
