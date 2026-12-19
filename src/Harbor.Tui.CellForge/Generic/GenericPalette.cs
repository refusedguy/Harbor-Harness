using Harbor.DesignSystem;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Generic;

/// <summary>
/// Neutral terminal token projection for generic widgets. Resolves the same
/// HDS v1 theme tokens and cell styles as the shared renderer palette and
/// re-projects on <see cref="TerminalColorPalette.ThemeChanged" /> so theme
/// switches are picked up without a chat dependency.
/// </summary>
internal static class GenericPalette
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

            ToolArgsStyle = new CellStyle(_text);
            ToolOkStyle = new CellStyle(_success);
            ToolBodyStyle = new CellStyle(_text);
            DimStyle = new CellStyle(attrs: StyleAttr.Dim);
        }

        private static PackedColor Project(RgbColor c) => PackedColor.Rgb(c.R, c.G, c.B);

        public readonly PackedColor _accent, _success, _warning, _error, _tool, _text, _muted, _border;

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

    internal static PackedColor Accent => C._accent;
    internal static PackedColor Success => C._success;
    internal static PackedColor Warning => C._warning;
    internal static PackedColor Error => C._error;
    internal static PackedColor Tool => C._tool;
    internal static PackedColor Text => C._text;
    internal static PackedColor Muted => C._muted;
    internal static PackedColor Border => C._border;

    internal static CellStyle ToolArgs => C.ToolArgsStyle;
    internal static CellStyle ToolOk => C.ToolOkStyle;
    internal static CellStyle ToolBody => C.ToolBodyStyle;
    internal static CellStyle Dim => C.DimStyle;
}
