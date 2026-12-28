using Harbor.Ui.App.Client;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Adapter from the host turn-change report source to the app-layer
///     <see cref="TurnChangeController" />. The controller owns the sequence
///     watermark and line formatting.
/// </summary>
internal sealed class TurnChangeSummary
{
    private readonly IReplTurnChangeSource? _source;
    private readonly TurnChangeController _controller = new();

    internal TurnChangeSummary(IReplTurnChangeSource? source)
    {
        _source = source;
    }

    internal IReadOnlyList<string> TakeNewLines()
    {
        if (_source is null)
        {
            return [];
        }

        return _controller.TakeNewLines(_source.Reports);
    }
}
