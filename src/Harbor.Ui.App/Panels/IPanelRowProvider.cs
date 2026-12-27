namespace Harbor.Ui.App.Panels;

/// <summary>
///     Renderer-neutral styled panel rows. Builtin providers in
///     <c>Harbor.Ui.App.Panels</c> implement this beside
///     <see cref="IPanelProvider" /> so renderers with a styled panel surface
///     (CellForge) can paint semantic row kinds and spans without moving any
///     panel logic out of the app layer. <see cref="IPanelProvider.Build" />
///     still returns the plain text rows every renderer can consume.
/// </summary>
public interface IPanelRowProvider
{
    /// <summary>Build the clipped styled rows for the current frame.</summary>
    /// <param name="ctx">Per-frame context (state, geometry, typed services).</param>
    /// <returns>Styled rows clipped to the supplied geometry.</returns>
    public IReadOnlyList<PanelLine> BuildRows(PanelContext ctx);
}
