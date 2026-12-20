using Harbor.DesignSystem;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Generic;

/// <summary>
/// Neutral terminal token projection for generic widgets. Resolves the same
/// HDS v1 theme tokens and cell styles as the shared renderer palette and
/// re-projects on <see cref="TerminalColorPalette.ThemeChanged" /> so theme
/// switches are picked up without a chat dependency.
/// </summary>
public static class GenericPalette
{
    private sealed class Catalog
    {
        public Catalog(HarborTheme theme)
        {
            _accent = Project(theme.Accent);
            _success = Project(theme.Success);
            _warning = Project(theme.Warning);
            _error = Project(theme.Error);
            _tool = Project(theme.Tool);
            _text = Project(theme.Text);
            _muted = Project(theme.Muted);
            _border = Project(theme.Border);
            _background = Project(theme.Background);
            _panel = Project(theme.Panel);
            _surface = Project(theme.Surface);
            _surface2 = Project(theme.Surface2);

            ToolArgsStyle = new CellStyle(_text);
            ToolOkStyle = new CellStyle(_success);
            ToolBodyStyle = new CellStyle(_text);
            DimStyle = new CellStyle(attrs: StyleAttr.Dim);
        }

        private static PackedColor Project(RgbColor c) => TerminalColorOutput.Project(c, TerminalColorPalette.ColorMode);

        public readonly PackedColor _accent, _success, _warning, _error, _tool, _text, _muted, _border;
        public readonly PackedColor _background, _panel, _surface, _surface2;

        public readonly CellStyle ToolArgsStyle, ToolOkStyle, ToolBodyStyle, DimStyle;
    }

    private static readonly Catalog _initialCatalog = BuildInitial();

    private static volatile Catalog _catalog = _initialCatalog;

    [ThreadStatic]
    private static Catalog? _framePinned;

    private static Catalog BuildInitial()
    {
        TerminalColorPalette.ThemeChanged += (_, _) => _catalog = new Catalog(TerminalColorPalette.Current);
        return new Catalog(TerminalColorPalette.Current);
    }

    internal static void PinFrame() => _framePinned = _catalog;

    internal static void UnpinFrame() => _framePinned = null;

    private static Catalog C => _framePinned ?? _catalog;

    public static PackedColor Accent => C._accent;
    public static PackedColor Success => C._success;
    public static PackedColor Warning => C._warning;
    public static PackedColor Error => C._error;
    public static PackedColor Tool => C._tool;
    public static PackedColor Text => C._text;
    public static PackedColor Muted => C._muted;
    public static PackedColor Border => C._border;
    public static PackedColor Background => C._background;
    public static PackedColor Panel => C._panel;
    public static PackedColor Surface => C._surface;
    public static PackedColor Surface2 => C._surface2;

    public static CellStyle ToolArgs => C.ToolArgsStyle;
    public static CellStyle ToolOk => C.ToolOkStyle;
    public static CellStyle ToolBody => C.ToolBodyStyle;
    public static CellStyle Dim => C.DimStyle;
}
