using Harbor.Ui.App.Palette;

namespace Harbor.Ui.App.State;

/// <summary>
///     Command-palette slice of the message union (ADR-088 S11). The message
///     wraps a <see cref="CommandPaletteMsg" /> folded by
///     <see cref="CommandPaletteReducer" /> into
///     <see cref="HarborUiState.CommandPalette" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one renderer-neutral command-palette message into the shared store.</summary>
    /// <param name="Message">The command-palette message.</param>
    public sealed record CommandPalette(CommandPaletteMsg Message) : HarborAppMsg;
}
