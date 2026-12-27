using CSharpFunctionalExtensions;

namespace Harbor.Ipc;

/// <summary>
///     Run role: bind a session, submit prompts, steer and abort the agent run.
/// </summary>
public interface IHarborRunClient
{
    /// <summary>Bind the agent loop to a session and prepare it for prompts.</summary>
    Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default);

    /// <summary>Abort the in-flight run at the next safe boundary.</summary>
    Task<Result> AbortAgentAsync(CancellationToken ct = default);

    /// <summary>Submit a user prompt to the currently bound session.</summary>
    Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default);

    /// <summary>Bind a session and return the binding/lease descriptor.</summary>
    Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<SessionBinding>(nameof(BindSessionAsync));

    /// <summary>Submit a prompt scoped to a specific session.</summary>
    Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync($"session-scoped {nameof(SendPromptAsync)}");

    /// <summary>Steer the running turn with an additional user message.</summary>
    Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync(nameof(SteerAsync));

    /// <summary>Abort the run for a specific session, or the active run when null.</summary>
    Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync(nameof(AbortAsync));
}
