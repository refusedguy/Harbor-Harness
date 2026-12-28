using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Ui.App.Client;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Minimal <see cref="IAgentRunner" /> view over the shared run controller
///     used only by the approval coordinator's cancel funnel.
/// </summary>
internal sealed class ClientHostAgentRunner(HarborClientHost clientHost) : IAgentRunner
{
    public CancellationToken AbortToken => clientHost.Run.AbortToken;

    public void RequestAbort() => clientHost.Run.RequestAbort();

    public Task<Result> PromptAsync(string text, CancellationToken ct = default) =>
        clientHost.Run.PromptAsync(text, ct);

    public Task WaitForIdleAsync(CancellationToken ct = default) =>
        clientHost.Run.WaitForIdleAsync(ct);

    public void ResetAbortSource() => clientHost.Run.ResetAbortSource();
}
