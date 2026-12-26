using Harbor.Ui.Framework.Panels;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Adapts the REPL's session switcher to the panel-facing
///     <see cref="IPanelSessionGateway" /> seam. Only the open action is backed;
///     the sync getters stay total and return null/false when the runner has no
///     cached projection to offer.
/// </summary>
internal sealed class ReplPanelSessionGateway(Func<string, Task> openSession) : IPanelSessionGateway
{
    /// <inheritdoc />
    public string? GetDirectory(string sessionId) => null;

    /// <inheritdoc />
    public string? GetStatusText(string sessionId) => null;

    /// <inheritdoc />
    public string? GetBranch(string sessionId) => null;

    /// <inheritdoc />
    public bool GetIsDirty(string sessionId) => false;

    /// <inheritdoc />
    public bool? GetIsSubagent(string sessionId) => null;

    /// <inheritdoc />
    public Task<bool> OpenPanelSessionAsync(string sessionId) => OpenAsync(sessionId);

    private async Task<bool> OpenAsync(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return false;
        }

        await openSession(sessionId).ConfigureAwait(false);
        return true;
    }
}
