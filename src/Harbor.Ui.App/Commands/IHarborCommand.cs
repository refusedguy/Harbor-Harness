namespace Harbor.Ui.App.Commands;

/// <summary>
///     A renderer-neutral Harbor UI command handler. Metadata lives in
///     <see cref="SlashCommandCatalog" />; the handler carries only behavior.
/// </summary>
public interface IHarborCommand
{
    /// <summary>Executes the command against the per-call context.</summary>
    Task ExecuteAsync(CommandContext ctx, CancellationToken ct);
}
