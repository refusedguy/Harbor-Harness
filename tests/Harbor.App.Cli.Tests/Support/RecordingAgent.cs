using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;

using FakeAgentBase = Harbor.TestKit.Generated.FakeAgent; // #1769: generated double

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Records what the REPL forwarded to the agent, and which agent it
///     initialized (V14-04). Three nested copies differed only by the
///     extra <see cref="Initialize" /> override in the config-load suite;
///     recording the name unconditionally is inert for the other two.
/// </summary>
internal sealed class RecordingAgent : FakeAgentBase
{
    private readonly CancellationTokenSource _abortSource = new();

    public List<string> Prompts { get; } = [];

    public string? InitializedAgentName { get; private set; }

    public override CancellationToken AbortToken => _abortSource.Token;

    public override void RequestAbort() => _abortSource.Cancel();

    // #559: Maybe-shaped, like the interface. This double is never initialized
    // (the tests assert on Initialize calls, not on state), so it throws if
    // anything ever reads it — which is the honest signal.
    public override Maybe<AgentState> State => throw new NotSupportedException("Not used in these tests.");

    public override IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) => new NopDisposable();

    public override Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default)
    {
        Prompts.Add(message.Content);
        return Task.FromResult(Result.Success());
    }

    public override Task<Result> PromptAsync(string text, CancellationToken ct = default)
    {
        Prompts.Add(text);
        return Task.FromResult(Result.Success());
    }

    public override void Initialize(Session session, AgentDefinition agent) => InitializedAgentName = agent.Name.Value;

    public override void Dispose() => _abortSource.Dispose();

    private sealed class NopDisposable : IDisposable
    {
        public void Dispose() { }
    }
}
