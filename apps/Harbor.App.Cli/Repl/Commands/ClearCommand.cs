using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     <c>/clear</c>: clear the chat and return to an empty welcome session.
///     Starts a fresh persisted session so the previous history stays
///     switchable instead of being deleted.
/// </summary>
internal sealed class ClearCommand : IReplCommand
{
    public string Id => "clear";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Clear Chat";
    public string Description => "clear the chat and start from an empty welcome";
    public string Group => "Sessions";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        return new NewSessionCommand().ExecuteAsync(ctx, ct, "✓ Cleared");
    }
}
