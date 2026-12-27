using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Mascot;

using System.Diagnostics;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Pure screen-text, matching and geometry helpers shared by UI debug capture owners.</summary>
internal static class UiDebugCaptureHelpers
{
    internal static UiDebugRect ToDebugRect(Rect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);

    internal static bool TryFindGlyph(
        ScreenBuffer buffer,
        Rect area,
        char glyph,
        char alternate,
        out Rect found)
    {
        int left = Math.Max(0, area.X);
        int right = Math.Min(buffer.Cols, area.Right);
        int top = Math.Max(0, area.Y);
        int bottom = Math.Min(buffer.Rows, area.Bottom);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                int rune = cell.Rune;
                if (rune == glyph || (alternate != '\0' && rune == alternate))
                {
                    found = new Rect(x, y, 1, 1);
                    return true;
                }
            }
        }

        found = default;
        return false;
    }

    internal static bool TryFindText(
        ScreenBuffer buffer,
        Rect area,
        string text,
        out Rect found)
    {
        found = default;
        if (text.Length == 0)
        {
            return false;
        }

        int left = Math.Max(0, area.X);
        int right = Math.Min(buffer.Cols, area.Right);
        int top = Math.Max(0, area.Y);
        int bottom = Math.Min(buffer.Rows, area.Bottom);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x <= right - text.Length; x++)
            {
                bool match = true;
                for (int i = 0; i < text.Length; i++)
                {
                    Cell cell = buffer.Get(x + i, y);
                    if (cell.Width == Cell.WSkip || cell.Rune != text[i])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    found = new Rect(x, y, text.Length, 1);
                    return true;
                }
            }
        }

        return false;
    }

    internal static string? MatchMascotArt(string row)
    {
        MascotMood[] moods =
        [
            MascotMood.Idle,
            MascotMood.Working,
            MascotMood.Awaiting,
            MascotMood.Sleeping,
            MascotMood.Thinking,
            MascotMood.ToolCall,
            MascotMood.Error,
            MascotMood.Success,
        ];
        for (int m = 0; m < moods.Length; m++)
        {
            string[] frames = AmbientMascot.FramesOf(moods[m]);
            for (int i = 0; i < frames.Length; i++)
            {
                if (row.EndsWith(frames[i], StringComparison.Ordinal)
                    || row.Contains(frames[i], StringComparison.Ordinal))
                {
                    return frames[i];
                }
            }
        }

        string[] reactions =
        [
            .. AmbientMascot.ErrorBlinkFrames,
            .. AmbientMascot.SuccessBounceFrames,
            .. AmbientMascot.ApprovalWiggleFrames,
        ];
        for (int i = 0; i < reactions.Length; i++)
        {
            if (row.Contains(reactions[i], StringComparison.Ordinal))
            {
                return reactions[i];
            }
        }

        return null;
    }

    internal static bool ContainsMascotFrame(string[] frames, string art)
    {
        for (int i = 0; i < frames.Length; i++)
        {
            if (string.Equals(frames[i], art, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static long? ParseCompactTokens(string raw)
    {
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.IsEmpty)
        {
            return null;
        }

        double multiplier = 1;
        char suffix = span[^1];
        if (suffix is 'K' or 'k')
        {
            multiplier = 1_000;
            span = span[..^1];
        }
        else if (suffix is 'M' or 'm')
        {
            multiplier = 1_000_000;
            span = span[..^1];
        }

        return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? (long?)Math.Round(value * multiplier, MidpointRounding.AwayFromZero)
            : null;
    }

    internal static string ReadRow(ScreenBuffer buffer, int x, int width, int y)
    {
        if (y < 0 || y >= buffer.Rows || width <= 0)
        {
            return string.Empty;
        }

        int start = Math.Max(0, x);
        int end = Math.Min(buffer.Cols, x + width);
        if (start >= end)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(end - start);
        for (int col = start; col < end; col++)
        {
            Cell cell = buffer.Get(col, y);
            if (cell.Width == Cell.WSkip)
            {
                continue;
            }

            if (Rune.IsValid(cell.Rune))
            {
                builder.Append(new Rune(cell.Rune).ToString());
            }
            else
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().TrimEnd();
    }

    internal static string ReadText(ScreenBuffer buffer, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return string.Empty;
        }

        int left = Math.Max(0, rect.X);
        int right = Math.Min(buffer.Cols, rect.Right);
        int top = Math.Max(0, rect.Y);
        int bottom = Math.Min(buffer.Rows, rect.Bottom);
        if (left >= right || top >= bottom)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int y = top; y < bottom; y++)
        {
            if (y > top)
            {
                builder.Append('\n');
            }

            for (int x = left; x < right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                if (Rune.IsValid(cell.Rune))
                {
                    builder.Append(new Rune(cell.Rune).ToString());
                }
                else
                {
                    builder.Append(' ');
                }
            }
        }

        return builder.ToString().TrimEnd();
    }
}
