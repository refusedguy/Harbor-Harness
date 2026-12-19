using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;

using FakeSessionStoreBase = Harbor.TestKit.Generated.FakeSessionStore; // #1769: generated double

namespace Harbor.App.Cli.Tests;

/// <summary>
///     The session-store double the slash-panels and slash-tree suites share
///     (V14-04). Two nested copies were identical; the fork suite's variant
///     (with messages) stays local to that file. Members the flow does not
///     touch keep the generated default — a loud "not configured" failure —
///     so this fake declares only what the panel/tree flows actually read.
/// </summary>
internal sealed class FakeStore : FakeSessionStoreBase
{
    public readonly Dictionary<string, Session> Sessions = [];

    public FakeStore() => DeleteAsyncResult = Result.Success();

    public void Add(Session session) => Sessions[session.Id] = session;

    public override Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<Session>>([.. Sessions.Values]));

    public override Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(Sessions.TryGetValue(sessionId, out var s)
            ? Result.Success(s)
            : Result.Failure<Session>($"Session '{sessionId}' not found."));
}
