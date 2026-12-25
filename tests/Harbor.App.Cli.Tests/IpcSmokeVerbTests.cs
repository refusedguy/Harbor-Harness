using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.Ipc;
using Harbor.Storage.Memory;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Tests for the internal <c>harbor ipc-smoke</c> probe: the happy-path
///     round-trip including the non-Idle status, and the failure modes the
///     published-binary smoke must reject instead of silently passing.
/// </summary>
[NotInParallel]
public class IpcSmokeVerbTests : CafVerbTestBase
{
    [Test]
    public async Task IpcSmoke_Help_ExitsZeroWithUsage()
    {
        await AssertHelpExitsZeroWithUsage("ipc-smoke");
    }

    [Test]
    public async Task IpcSmoke_UnexpectedArgument_FailsClosed()
    {
        try
        {
            var (exit, _, error) = await RunCafAsync("ipc-smoke", ["bogus"]);
            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(error).Contains("unexpected argument");
        }
        finally
        {
            Environment.ExitCode = 0;
        }
    }

    [Test]
    public async Task Runner_HappyPath_RoundTripsNonIdleStatusAndExpectedAuthFailure()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store);
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(output, error, client, store);

        await Assert.That(exit).IsEqualTo(0);
        string text = output.ToString();
        await Assert.That(text).Contains("ipc-smoke: Connect ok");
        await Assert.That(text).Contains("ipc-smoke: CreateSession ok");
        await Assert.That(text).Contains("ipc-smoke: ListSessions ok");
        await Assert.That(text).Contains("status=Working");
        await Assert.That(text).Contains("ipc-smoke: StartAgent ok");
        await Assert.That(text).Contains("ipc-smoke: SendPrompt expected failure ok");
        await Assert.That(text).Contains("ipc-smoke: GetMessages ok");
        await Assert.That(text).Contains("ipc-smoke: DeleteSession ok");
        await Assert.That(text).Contains("ipc-smoke: all operations passed");
        await Assert.That(error.ToString()).IsEmpty();
    }

    [Test]
    public async Task Runner_CreateSessionFormatterException_FailsLoudly()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store)
        {
            CreateFailure = new NotSupportedException(
                "FormatterNotRegisteredException: GenericEnumFormatter<SessionStatus>"),
        };
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(output, error, client, store);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(error.ToString()).Contains("ipc-smoke: FAIL CreateSession");
        await Assert.That(error.ToString()).Contains("NotSupportedException");
        await Assert.That(output.ToString()).DoesNotContain("all operations passed");
    }

    [Test]
    public async Task Runner_SendPromptFormatterFailure_FailsLoudly()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store)
        {
            PromptResult = Result.Failure("FormatterNotRegisteredException: SessionStatus"),
        };
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(output, error, client, store);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(error.ToString()).Contains("ipc-smoke: FAIL SendPrompt");
        await Assert.That(error.ToString()).Contains("FormatterNotRegisteredException");
    }

    [Test]
    public async Task Runner_SendPromptUnexpectedSuccess_FailsLoudly()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store) { PromptResult = Result.Success() };
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(output, error, client, store);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(error.ToString()).Contains("ipc-smoke: FAIL SendPrompt");
        await Assert.That(error.ToString()).Contains("expected missing-key/provider failure");
    }

    [Test]
    public async Task Runner_RegisteredProviderBranch_UsesRegisteredProviderWithoutPrompt()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store)
        {
            Providers = [ProviderId.Create("ollama")],
        };
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(
            output, error, client, store, registeredProviderOnly: true);

        await Assert.That(exit).IsEqualTo(0);
        string text = output.ToString();
        await Assert.That(text).Contains("RegisteredProviders ok (count=1, provider=ollama)");
        await Assert.That(text).Contains("RegisteredProviderCreateSession ok");
        await Assert.That(text).Contains("registered provider no-network branch passed");
        await Assert.That(client.PromptCalls).IsEqualTo(0);
        await Assert.That(client.DeletedSessions).IsEqualTo(1);
        await Assert.That(error.ToString()).IsEmpty();
    }

    [Test]
    public async Task Runner_RegisteredProviderBranch_NoProviders_FailsLoudly()
    {
        var store = new MemorySessionStore();
        var client = new SmokeClient(store);
        var output = new StringWriter();
        var error = new StringWriter();

        int exit = await IpcSmokeRunner.RunAsync(
            output, error, client, store, registeredProviderOnly: true);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(error.ToString()).Contains("ipc-smoke: FAIL ListProviders");
    }

    private sealed class SmokeClient(MemorySessionStore store) : IHarborClient
    {
        public Exception? CreateFailure { get; init; }
        public Result? PromptResult { get; init; }
        public IReadOnlyList<ProviderId> Providers { get; init; } = [];
        public int PromptCalls { get; private set; }
        public int DeletedSessions { get; private set; }
        public bool IsConnected { get; private set; }

        public Task ConnectAsync(CancellationToken ct = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken ct = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
        {
            PromptCalls++;
            return Task.FromResult(PromptResult
                ?? Result.Failure("Provider 'openai' is not registered."));
        }

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default)
        {
            if (CreateFailure is not null)
                throw CreateFailure;
            return store.CreateAsync(dir, agent, provider, model, ct);
        }

        public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
            store.ListAsync(null, ct);

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            store.GetAsync(sessionId, ct);

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
        {
            DeletedSessions++;
            return store.DeleteAsync(sessionId, ct);
        }

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
            store.UpdateAsync(session, ct);

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
            string sessionId, CancellationToken ct = default) =>
            store.GetMessagesAsync(sessionId, ct);

        public Task<Result<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>(Providers));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

        public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
