using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Local-mode adapter from the existing <see cref="ISessionStore" /> to the
///     renderer-neutral <see cref="IHarborSessionClient" /> session role so the
///     sessions picker controller uses one client contract in local and attach
///     modes.
/// </summary>
internal sealed class SessionStoreHarborSessionClient(ISessionStore store) : IHarborSessionClient
{
    public Task<Result<Session>> CreateSessionAsync(
        string dir,
        string agent,
        string provider,
        string model,
        CancellationToken ct = default) =>
        store.CreateAsync(dir, agent, provider, model, ct);

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
        store.ListAsync(ct: ct);

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        store.GetAsync(sessionId, ct);

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        store.DeleteAsync(sessionId, ct);

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
        store.UpdateAsync(session, ct);

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId,
        CancellationToken ct = default) =>
        store.GetMessagesAsync(sessionId, ct);
}
