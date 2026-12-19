using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;

namespace Harbor.Application.Tests;

/// <summary>
///     The runner double the approval and dispatcher-commit suites share
///     (V14-04). Three nested copies differed only in the abort-source field
///     name; this is the one version.
/// </summary>
internal sealed class FakeRunner : IAgentRunner
{
    private readonly CancellationTokenSource _abortSource = new();
    public CancellationToken AbortToken => _abortSource.Token;
    public void RequestAbort() => _abortSource.Cancel();
    public Task<Result> PromptAsync(string text, CancellationToken ct = default) =>
        Task.FromResult(Result.Success());
    public Task WaitForIdleAsync(CancellationToken ct = default) => Task.CompletedTask;
    public void ResetAbortSource() { }
}
