// FakeSessionManager.cs — the shared ISessionManager double (V13-08).
//
// Four test projects each kept a nested clone of this fake, and the clones
// had drifted: one recorded opened sessions, one read status off its
// contexts, one answered only for the active session, and one carried
// settable new/branch results. This is the one configurable version: the
// differences are constructor options or settable result properties, not
// copies. The defaults match the strictest clone (dictionary contexts,
// idle-unknown status, no gateway facts, failing lifecycle results).

using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.Sessions;

namespace Harbor.TestKit;

/// <summary>
///     A configurable <see cref="ISessionManager" /> double for tests that
///     drive a panel, renderer or view-model against a session facade.
/// </summary>
/// <remarks>
///     <para>
///         Contexts are registered with <see cref="AddContext" /> and looked
///         up by session id. A miss falls back to <see cref="ActiveContext" />
///         when it is the requested session — the binding shape, where the
///         active context is assigned directly instead of registered.
///     </para>
///     <para>
///         The <see cref="GatewayMode" /> selects the flat
///         <c>IPanelSessionGateway</c> projection: <see cref="GatewayMode.None" />
///         answers unknown for everything, <see cref="GatewayMode.Context" />
///         derives directory, status text and sub-agent flag from the context,
///         and <see cref="GatewayMode.Full" /> additionally derives branch and
///         dirty state. <see cref="GetStatus" /> reads the context status and
///         falls back to <see cref="SessionStatus.Idle" />.
///     </para>
/// </remarks>
public sealed class FakeSessionManager : ISessionManager
{
    /// <summary>How much the <c>IPanelSessionGateway</c> members derive from a registered context.</summary>
    public enum GatewayMode
    {
        /// <summary>Every gateway fact is unknown (null / false).</summary>
        None,

        /// <summary>Directory, status text and sub-agent flag come from the context; branch and dirty stay unknown.</summary>
        Context,

        /// <summary>Branch (session record first, then context) and dirty (context or session) are derived too.</summary>
        Full,
    }

    private readonly Dictionary<string, SessionContext> _contexts = new(StringComparer.Ordinal);
    private readonly GatewayMode _gateway;
    private readonly bool _deleteRenameSucceed;

    /// <summary>Creates a fake with the given gateway derivation and delete/rename outcome.</summary>
    public FakeSessionManager(GatewayMode gateway = GatewayMode.None, bool deleteRenameSucceed = false)
    {
        _gateway = gateway;
        _deleteRenameSucceed = deleteRenameSucceed;
    }

    /// <summary>Session ids passed to <see cref="OpenSessionAsync" /> / <see cref="OpenPanelSessionAsync" />, in order.</summary>
    public List<string> Opened { get; } = new();

    /// <summary>Result returned by <see cref="NewSessionAsync" />. Set it before exercising the new-session path.</summary>
    public Result<Session> NewSessionResult { get; set; } = Result.Failure<Session>("Not supported in tests.");

    /// <summary>Whether <see cref="NewSessionAsync" /> was called.</summary>
    public bool NewSessionCalled { get; private set; }

    /// <summary>Result returned by <see cref="BranchActiveAsync" />. Set it before exercising the branch path.</summary>
    public Result<Session> BranchResult { get; set; } = Result.Failure<Session>("Not supported in tests.");

    /// <summary>Whether <see cref="BranchActiveAsync" /> was called.</summary>
    public bool BranchCalled { get; private set; }

    /// <summary>The active session, derived from <see cref="ActiveContext" />.</summary>
    public Session? Active => ActiveContext?.Session;

    /// <summary>The active context. Assigning it directly is the binding-test shape.</summary>
    public SessionContext? ActiveContext { get; set; }

    /// <summary>Registers a context for <paramref name="session" /> and returns it, so a test can inspect its store.</summary>
    public SessionContext AddContext(Session session, SessionStatus status = SessionStatus.Idle)
    {
        var ctx = new SessionContext(session) { Status = status };
        _contexts[session.Id] = ctx;
        return ctx;
    }

    /// <inheritdoc />
    public SessionContext? GetContext(string sessionId)
    {
        if (_contexts.TryGetValue(sessionId, out SessionContext? ctx))
        {
            return ctx;
        }

        return ActiveContext?.Session.Id == sessionId ? ActiveContext : null;
    }

    /// <inheritdoc />
    public SessionStatus GetStatus(string sessionId) => GetContext(sessionId)?.Status ?? SessionStatus.Idle;

    /// <inheritdoc />
    public void SetStatus(string sessionId, SessionStatus status)
    {
    }

    /// <inheritdoc />
    public void NotifyMessageCount(string sessionId, int count)
    {
    }

    /// <inheritdoc />
    public GitSessionInfo GetGitInfo(string sessionId) => GitSessionInfo.Empty;

    /// <inheritdoc />
    public void RefreshGitInfo(string sessionId, string directory)
    {
    }

    /// <inheritdoc />
    public Task EnsureDefaultSessionAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task RebindFromCommonConfigAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<Result<Session>> NewSessionAsync(
        string? agentName = null,
        string? providerId = null,
        string? modelId = null,
        string? workingDirectory = null)
    {
        NewSessionCalled = true;
        return Task.FromResult(NewSessionResult);
    }

    /// <inheritdoc />
    public Task<bool> OpenSessionAsync(string sessionId)
    {
        Opened.Add(sessionId);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> OpenPanelSessionAsync(string sessionId) => OpenSessionAsync(sessionId);

    /// <inheritdoc />
    public Task<Result<Session>> BranchActiveAsync()
    {
        BranchCalled = true;
        return Task.FromResult(BranchResult);
    }

    /// <inheritdoc />
    public Task<bool> DeleteSessionAsync(string sessionId) => Task.FromResult(_deleteRenameSucceed);

    /// <inheritdoc />
    public Task<bool> RenameSessionAsync(string sessionId, string newTitle) => Task.FromResult(_deleteRenameSucceed);

    /// <inheritdoc />
    public event Action<string, SessionStatus>? StatusChanged;

    /// <inheritdoc />
    public event Action<string, int>? MessageCountChanged;

    // ── IPanelSessionGateway (#470) ─────────────────────────────────────────
    // Flat per-session projection the framework panels read. None mode keeps
    // the degrade-to-unknown shape; Context and Full derive from the
    // registered context dictionary only (never the active fallback).

    /// <inheritdoc />
    public string? GetDirectory(string sessionId) =>
        _gateway != GatewayMode.None && _contexts.TryGetValue(sessionId, out SessionContext? ctx)
            ? ctx.Session.Directory
            : null;

    /// <inheritdoc />
    public string? GetStatusText(string sessionId) =>
        _gateway != GatewayMode.None && _contexts.TryGetValue(sessionId, out SessionContext? ctx)
            ? ctx.StatusText
            : null;

    /// <inheritdoc />
    public string? GetBranch(string sessionId) =>
        _gateway == GatewayMode.Full && _contexts.TryGetValue(sessionId, out SessionContext? ctx)
            ? ctx.Session.GitBranch ?? ctx.GitBranch
            : null;

    /// <inheritdoc />
    public bool GetIsDirty(string sessionId) =>
        _gateway == GatewayMode.Full
        && _contexts.TryGetValue(sessionId, out SessionContext? ctx)
        && (ctx.GitIsDirty || ctx.Session.GitIsDirty);

    /// <inheritdoc />
    public bool? GetIsSubagent(string sessionId) =>
        _gateway != GatewayMode.None && _contexts.TryGetValue(sessionId, out SessionContext? ctx)
            ? ctx.Session.IsSubagent()
            : null;
}
