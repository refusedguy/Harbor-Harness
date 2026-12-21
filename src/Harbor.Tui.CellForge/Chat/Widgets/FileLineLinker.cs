using System.Globalization;
using System.Text;
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Finds <c>path:line</c> tokens on the painted grid and attaches OSC 8
/// <c>file://</c> hyperlinks to their cells; also resolves a click back to the
/// file location. Pure grid manipulation — no filesystem check here.
/// </summary>
public static class FileLineLinker
{
    private const int MaxLinks = 128;
    private const int MaxTokenCells = 512;

    /// <summary>Attaches OSC 8 links for every path:line token on the grid.</summary>
    public static int Apply(
        ScreenBuffer buffer,
        EngineCells.HyperlinkTable links,
        string? workingDirectory = null,
        int maxLinks = MaxLinks)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(links);
        if (maxLinks <= 0)
        {
            return 0;
        }

        int applied = 0;
        for (int y = 0; y < buffer.Rows && applied < maxLinks; y++)
        {
            for (int x = 0; x < buffer.Cols && applied < maxLinks;)
            {
                if (!TryTokenAt(buffer, x, y, out int endX, out string token)
                    || !TryBuildUrl(token, workingDirectory, out string? url)
                    || url is null)
                {
                    x = Math.Max(x + 1, endX);
                    continue;
                }

                for (int cellX = x; cellX < endX; cellX++)
                {
                    _ = links.Set(cellX, y, url);
                }

                applied++;
                x = Math.Max(x + 1, endX);
            }
        }

        return applied;
    }

    /// <summary>Resolves the path:line token under a cell, if any.</summary>
    public static bool TryTargetAt(
        ScreenBuffer buffer,
        int column,
        int row,
        string? workingDirectory,
        out string fullPath,
        out int line)
    {
        fullPath = string.Empty;
        line = 0;
        if (buffer is null || row < 0 || row >= buffer.Rows || column < 0 || column >= buffer.Cols)
        {
            return false;
        }

        int startX = column;
        while (startX > 0 && IsTokenCell(buffer, startX - 1, row))
        {
            startX--;
        }

        if (!TryTokenAt(buffer, startX, row, out int endX, out string token)
            || column >= endX)
        {
            return false;
        }

        return TryParseToken(token, workingDirectory, out fullPath, out line);
    }

    private static bool TryTokenAt(ScreenBuffer buffer, int startX, int row, out int endX, out string token)
    {
        endX = startX;
        token = string.Empty;
        if (startX < 0 || startX >= buffer.Cols || !IsTokenCell(buffer, startX, row))
        {
            return false;
        }

        int x = startX;
        while (x < buffer.Cols && IsTokenCell(buffer, x, row) && x - startX < MaxTokenCells)
        {
            x++;
        }

        endX = x;
        Span<char> chars = stackalloc char[MaxTokenCells * 2];
        int length = 0;
        for (int cellX = startX; cellX < endX; cellX++)
        {
            Cell cell = buffer.Get(cellX, row);
            if (cell.Width == Cell.WSkip)
            {
                continue;
            }

            var rune = new Rune(cell.Rune);
            int encoded = rune.EncodeToUtf16(chars[length..]);
            length += encoded;
        }

        token = TrimPunctuation(new string(chars[..length]));
        return token.Length > 0;
    }

    private static bool IsTokenCell(ScreenBuffer buffer, int x, int row)
    {
        Cell cell = buffer.Get(x, row);
        if (cell.Width == Cell.WSkip || cell.Rune <= 0x20)
        {
            return false;
        }

        return cell.Rune is not ('(' or ')' or '[' or ']' or '{' or '}' or '"' or '\'' or '`' or '<' or '>' or ',' or ';');
    }

    private static string TrimPunctuation(string token)
    {
        int start = 0;
        int end = token.Length;
        while (start < end && token[start] is '.' or ':' or '!')
        {
            start++;
        }

        while (end > start && token[end - 1] is '.' or ',' or ';' or ')' or ']' or '}')
        {
            end--;
        }

        return start == 0 && end == token.Length ? token : token[start..end];
    }

    private static bool TryParseToken(string token, string? workingDirectory, out string fullPath, out int line)
    {
        fullPath = string.Empty;
        line = 0;
        int colon = token.IndexOf(':');
        if (colon <= 0 || colon >= token.Length - 1)
        {
            return false;
        }

        string path = token[..colon];
        if (path.Length < 2 || path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int digitStart = colon + 1;
        int digitEnd = digitStart;
        while (digitEnd < token.Length && token[digitEnd] is >= '0' and <= '9')
        {
            digitEnd++;
        }

        if (digitEnd == digitStart)
        {
            return false;
        }

        // Optional :column suffix.
        if (digitEnd < token.Length && token[digitEnd] != ':')
        {
            return false;
        }

        if (!int.TryParse(token.AsSpan(digitStart, digitEnd - digitStart), NumberStyles.None,
                CultureInfo.InvariantCulture, out int parsedLine) || parsedLine <= 0)
        {
            return false;
        }

        string baseDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Environment.CurrentDirectory
            : workingDirectory;
        try
        {
            string absolute = Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path);
            fullPath = Path.GetFullPath(absolute);
            line = parsedLine;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool TryBuildUrl(string token, string? workingDirectory, out string? url)
    {
        url = null;
        if (!TryParseToken(token, workingDirectory, out string fullPath, out int line))
        {
            return false;
        }

        try
        {
            url = new Uri(fullPath).AbsoluteUri + "#L" + line.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }
}
