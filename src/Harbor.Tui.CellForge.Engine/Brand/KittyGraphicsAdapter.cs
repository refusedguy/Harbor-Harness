using System;
using System.Buffers.Binary;
using System.Text;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Conservative Kitty Graphics placement guard, real APC transfer/delete
/// encoder and cleanup writer. The half-block SDF renderer is always the
/// fallback; this type decides whether the optional graphics path may arm and
/// emits chunked PNG placements with held image ids.
/// </summary>
public static class KittyGraphicsAdapter
{
    /// <summary>Maximum bytes of the delete sequence (ESC_G + header + 10 digits + ESC).</summary>
    public const int MaxDeleteSequenceBytes = 32;

    /// <summary>Base64 characters carried per Kitty APC chunk.</summary>
    public const int ChunkBase64Chars = 4096;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// True when the half-block fallback must stay active: no confirmed kitty
    /// graphics reply, a dumb/unknown terminal, a multiplexer, or an SSH
    /// session. The guard is intentionally conservative so the protocol never
    /// leaks placements in tmux/SSH.
    /// </summary>
    public static bool ShouldFallback(bool kittyConfirmed, string? term, string? multiplexer, string? sshConnection)
    {
        if (!kittyConfirmed)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(term)
            || string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase)
            || term.Contains("tmux", StringComparison.OrdinalIgnoreCase)
            || term.Contains("screen", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(multiplexer) || !string.IsNullOrWhiteSpace(sshConnection))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Auto-detects a Kitty-compatible environment from TERM/TERM_PROGRAM and
    /// returns true when the cell fallback must stay active (tmux, screen, SSH,
    /// non-kitty terminal or unknown environment).
    /// </summary>
    public static bool ShouldFallback(Func<string, string?>? lookup = null)
    {
        Func<string, string?> get = lookup ?? Environment.GetEnvironmentVariable;
        string? term = get("TERM");
        string? multiplexer = get("TMUX");
        if (string.IsNullOrWhiteSpace(multiplexer))
        {
            multiplexer = get("TMUX_PANE");
        }

        string? ssh = get("SSH_CONNECTION");
        if (string.IsNullOrWhiteSpace(ssh))
        {
            ssh = get("SSH_TTY");
        }

        string? termProgram = get("TERM_PROGRAM");
        bool kittyConfirmed = (term is not null
                && (term.Contains("kitty", StringComparison.OrdinalIgnoreCase)
                    || term.Contains("ghostty", StringComparison.OrdinalIgnoreCase)))
            || (!string.IsNullOrWhiteSpace(termProgram)
                && (termProgram.Contains("kitty", StringComparison.OrdinalIgnoreCase)
                    || termProgram.Contains("ghostty", StringComparison.OrdinalIgnoreCase)))
            || !string.IsNullOrWhiteSpace(get("KITTY_WINDOW_ID"))
            || !string.IsNullOrWhiteSpace(get("GHOSTTY_RESOURCES_DIR"));
        return ShouldFallback(kittyConfirmed, term, multiplexer, ssh);
    }

    /// <summary>True when the environment is detected as Kitty graphics capable and not multiplexed or SSH.</summary>
    public static bool IsKittyEnvironment(Func<string, string?>? lookup = null) => !ShouldFallback(lookup);

    /// <summary>
    /// Builds a chunked Kitty APC transmit-and-display sequence for a PNG
    /// payload: <c>f=100,a=T,q=2,C=1,i=id,c=cols,r=rows,z=z,m=1|0;base64</c>.
    /// The image id is held for later deletion/replacement. Invalid or
    /// non-PNG payloads yield an empty array.
    /// </summary>
    public static byte[] PngPlacement(ReadOnlySpan<byte> pngBytes, int cols, int rows, uint imageId, int zIndex = 0)
    {
        if (pngBytes.Length < 24 || cols <= 0 || rows <= 0 || imageId == 0 || !IsPng(pngBytes))
        {
            return [];
        }

        string b64 = Convert.ToBase64String(pngBytes);
        var sb = new StringBuilder(b64.Length + (((b64.Length / ChunkBase64Chars) + 1) * 80));
        for (int offset = 0; offset < b64.Length; offset += ChunkBase64Chars)
        {
            int length = Math.Min(ChunkBase64Chars, b64.Length - offset);
            bool more = offset + length < b64.Length;
            sb.Append('\u001B').Append("_Gf=100,a=T,q=2,C=1,i=")
                .Append(imageId)
                .Append(",c=").Append(cols)
                .Append(",r=").Append(rows)
                .Append(",z=").Append(zIndex)
                .Append(",m=").Append(more ? '1' : '0')
                .Append(';')
                .Append(b64, offset, length)
                .Append('\u001B').Append('\\');
        }

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Builds a transmit-and-display sequence anchored at a 1-based terminal
    /// cell origin by prefixing a cursor position move before the chunked APC
    /// payload.
    /// </summary>
    public static byte[] PngPlacementAt(
        ReadOnlySpan<byte> pngBytes,
        int cellColumn,
        int cellRow,
        int cols,
        int rows,
        uint imageId,
        int zIndex = 0)
    {
        if (cellColumn <= 0 || cellRow <= 0)
        {
            return [];
        }

        byte[] placement = PngPlacement(pngBytes, cols, rows, imageId, zIndex);
        if (placement.Length == 0)
        {
            return [];
        }

        byte[] cursor = Encoding.ASCII.GetBytes($"\u001B[{cellRow};{cellColumn}H");
        var result = new byte[cursor.Length + placement.Length];
        Buffer.BlockCopy(cursor, 0, result, 0, cursor.Length);
        Buffer.BlockCopy(placement, 0, result, cursor.Length, placement.Length);
        return result;
    }

    /// <summary>Builds the Kitty delete-by-id byte sequence, or empty for id 0.</summary>
    public static byte[] DeleteSequence(uint imageId)
    {
        if (imageId == 0)
        {
            return [];
        }

        Span<byte> buffer = stackalloc byte[MaxDeleteSequenceBytes];
        int written = WriteDelete(buffer, imageId);
        return written <= 0 ? [] : buffer[..written].ToArray();
    }

    /// <summary>
    /// Writes the Kitty delete-by-id sequence (<c>ESC_Ga=d,d=I,i=&lt;id&gt;ESC\</c>)
    /// for a previously displayed image id. Returns bytes written, or 0 for a
    /// zero id / too-small destination.
    /// </summary>
    public static int WriteDelete(Span<byte> destination, uint imageId)
    {
        if (imageId == 0)
        {
            return 0;
        }

        ReadOnlySpan<byte> prefix = "\x1b_Ga=d,d=I,i="u8;
        ReadOnlySpan<byte> suffix = "\x1b\\"u8;
        int digits = 0;
        uint value = imageId;
        while (value > 0)
        {
            digits++;
            value /= 10;
        }

        int required = prefix.Length + digits + suffix.Length;
        if (destination.Length < required)
        {
            return 0;
        }

        prefix.CopyTo(destination);
        int offset = prefix.Length;
        uint divisor = 1;
        for (int i = 1; i < digits; i++)
        {
            divisor *= 10;
        }

        uint remaining = imageId;
        for (int i = 0; i < digits; i++)
        {
            byte digit = (byte)(remaining / divisor);
            destination[offset++] = (byte)('0' + digit);
            remaining %= divisor;
            if (divisor > 1)
            {
                divisor /= 10;
            }
        }

        suffix.CopyTo(destination[offset..]);
        return required;
    }

    private static bool IsPng(ReadOnlySpan<byte> png)
    {
        if (!png[..8].SequenceEqual(PngSignature))
        {
            return false;
        }

        if (png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R')
        {
            return false;
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(png[16..20]);
        int height = BinaryPrimitives.ReadInt32BigEndian(png[20..24]);
        return width > 0 && height > 0;
    }
}
