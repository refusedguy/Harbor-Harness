using Harbor.Abstractions.Plugins;
using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Panels;
/// <summary>
///     Plugin contract for contributing dockable panels to any TUI renderer that
///     supports the Harbor panel system. Implementations register one or more
///     <see cref="IPanelProvider" /> instances during
///     <see cref="RegisterPanels" />; the host renderer queries them every frame.
/// </summary>
/// <remarks>
///     <para>
///         <b> Lifecycle:</b> the host calls <see cref="IPlugin.Initialize" /> first
///         (for service registration / event subscriptions), then
///         <see cref="RegisterPanels" /> once the <see cref="IPanelRegistry" /> is
///         available. Panels may be registered lazily — even after the renderer has
///         started — and they will appear in the next frame.
///     </para>
///     <para>
///         <b>Decoupling contract:</b> panel plugins MUST NOT reference
///         the Application layer. All agent state flows in through
///         <see cref="PanelContext.State" /> (an immutable <c>HarborUiState</c>); all side
///         effects go through <c>UiStore.Dispatch</c> (read from
///         <c>PanelContext.Deps.Store</c> — a typed, nullable
///         <see cref="PanelServices" /> field, #470: no service locator in the
///         per-frame contract).
///     </para>
///     <para>
///         <b>Widget type:</b> the <see cref="IPanelProvider.Build" /> return type is
///         <see cref="object" /> precisely so a panel plugin can target a renderer
///         without forcing this project to take a dependency on that renderer's widget
///         framework. In practice that means <b>return text rows</b>, and ship
///         <b>one</b> provider: CellForge is the only shipped renderer with a panel
///         path, and its decoder has no case for a native widget — anything that is
///         not a string collection is flattened by <c>ToString()</c> and the dock
///         paints the type name. <c>AnsiPlain</c> reads no
///         panels at all, so a per-renderer assembly for either of them would be
///         collected and never read. See <see cref="IPanelProvider" /> for the
///         measured contract.
///     </para>
/// </remarks>
public interface ITuiPanelPlugin : IPlugin
{
    /// <summary>
    ///     Register this plugin's panels into the supplied registry. Called once after
    ///     <see cref="IPlugin.Initialize" /> and before the first frame that needs the
    ///     panels. May be called more than once if panels are re-registered (registry
    ///     replaces by id).
    /// </summary>
    /// <param name="registry">The host's panel registry.</param>
    public void RegisterPanels(IPanelRegistry registry);
}
