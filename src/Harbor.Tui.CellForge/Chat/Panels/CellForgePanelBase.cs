using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

// Cell-native builtin panels for the CellForge renderer (CF-E-002, TOP-1 #27).
// Same panel contracts as the other builtins (identical Id / Title /
// DefaultPlacement / DefaultSize so shortcut slots and EnsureSeeded defaults
// line up). Panels return styled PanelLine rows; Build flattens them to the
// plain text rows the renderer-agnostic IPanelProvider contract promises, and
// CellForgePanelAdapter paints the styles through the sidebar language.
// Purity: every Render reads only ctx.State (+ the typed PanelServices bag) and
// returns fresh rows. OnKey never mutates HarborUiState; transitions go through
// ctx.Deps.Store.

/// <summary>
///     Shared base for the CellForge cell-native builtin panels: one panel = one
///     file. Subclasses render styled rows; non-interactive panels inherit the
///     <c>false</c> <see cref="OnKey"/> default.
/// </summary>
public abstract class CellForgePanelBase : IPanelProvider
{
    /// <inheritdoc />
    public abstract string Id { get; }

    /// <inheritdoc />
    public abstract string Title { get; }

    /// <inheritdoc />
    public abstract TuiPanelPlacement DefaultPlacement { get; }

    /// <inheritdoc />
    public abstract int DefaultSize { get; }

    /// <inheritdoc />
    public object? Build(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        return PanelView.ToText(BuildLines(ctx));
    }

    /// <summary>Clipped styled rows for the CellForge dock painter.</summary>
    internal IReadOnlyList<PanelLine> BuildLines(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        return PanelView.Clip(Render(ctx), ctx.Width, ctx.Height);
    }

    /// <summary>Build the panel's styled rows for the current frame.</summary>
    private protected abstract IReadOnlyList<PanelLine> Render(PanelContext ctx);

    /// <inheritdoc />
    public virtual bool OnKey(UiKey key, PanelContext ctx) => false;
}
