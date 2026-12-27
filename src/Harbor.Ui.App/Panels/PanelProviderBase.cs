using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Panels;

/// <summary>
///     Shared base for the Harbor builtin panel providers. Subclasses build
///     styled rows from the immutable <see cref="HarborUiState" /> and typed
///     <see cref="PanelServices" />; <see cref="Build" /> flattens them to the
///     renderer-neutral text rows the <see cref="IPanelProvider" /> contract
///     promises, and <see cref="BuildRows" /> exposes the styled rows for a
///     renderer adapter. The base performs no I/O and owns no panel state.
/// </summary>
public abstract class PanelProviderBase : IPanelProvider, IPanelRowProvider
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
        return PanelView.ToText(BuildRows(ctx));
    }

    /// <inheritdoc />
    public IReadOnlyList<PanelLine> BuildRows(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        return PanelView.Clip(Render(ctx), ctx.Width, ctx.Height);
    }

    /// <summary>Build the panel's styled rows before geometry clipping.</summary>
    /// <param name="ctx">Per-frame context.</param>
    private protected abstract IReadOnlyList<PanelLine> Render(PanelContext ctx);

    /// <inheritdoc />
    public virtual bool OnKey(UiKey key, PanelContext ctx) => false;
}
