// Wave 4 Step 0 skeleton marker: binds the three reviewed ProjectReferences
// so the layer matrix sees real IL edges before any extraction moves code.
namespace Harbor.Tui.CellForge.Primitives;

internal static class PrimitivesSkeletonMarker
{
    internal static Type EngineCellType => typeof(Harbor.Tui.CellForge.Rendering.Cell);

    internal static Type RenderingWidthType => typeof(Harbor.Ui.Framework.Rendering.UnicodeWidth);

    internal static Type DesignSystemThemeType => typeof(Harbor.DesignSystem.HarborTheme);
}
