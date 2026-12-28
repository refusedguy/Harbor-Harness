using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     Resolved REPL command view: metadata projected from the single
///     <c>Harbor.Ui.App.Commands.SlashCommandCatalog</c> plus the bound handler.
/// </summary>
internal interface IReplCommand
{
    string Id { get; }
    IReadOnlyList<string> Aliases { get; }
    string Title { get; }
    string Description { get; }
    string Group { get; }

    /// <summary>Optional working shortcut hint shown in the command palette.</summary>
    string? Shortcut => null;

    Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct);
}
