using Harbor.DesignSystem;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Shared color projection and channel interpolation for the legacy welcome
/// splash painters (backdrop effects and header wordmark).
/// </summary>
internal static class WelcomeSplashColor
{
    internal static PackedColor ProjectColor(PackedColor color)
    {
        if (!color.IsRgb)
        {
            return color;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return ProjectRgb(r, g, b);
    }

    internal static PackedColor ProjectRgb(byte r, byte g, byte b) =>
        TerminalColorOutput.Project(new RgbColor(r, g, b), TerminalColorPalette.ColorMode);

    internal static byte LerpChannel(byte from, byte to, float t)
    {
        float value = from + ((to - from) * t);
        int rounded = (int)MathF.Round(value);
        return (byte)Math.Clamp(rounded, 0, 255);
    }
}
