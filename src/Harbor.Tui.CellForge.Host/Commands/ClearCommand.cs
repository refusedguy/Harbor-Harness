using Harbor.Abstractions.Extensions;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     <c>/clear</c>: clear the chat and return to an empty welcome session.
///     Starts a fresh persisted session so the previous history stays
///     switchable instead of being deleted.
/// </summary>
internal sealed class ClearCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        return new NewSessionCommand().ExecuteAsync(ctx, ct, "✓ Cleared");
    }
}
