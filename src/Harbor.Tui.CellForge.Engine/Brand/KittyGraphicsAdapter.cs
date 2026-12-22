using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Conservative Kitty Graphics placement guard and cleanup writer. The
/// half-block SDF renderer is always the fallback; this type only decides
/// whether the optional graphics path may arm and emits the placement delete
/// sequence on resize/overlay/exit without allocating.
/// </summary>
public static class KittyGraphicsAdapter
{
    /// <summary>Maximum bytes of the delete sequence (ESC_G + header + 10 digits + ESC).</summary>
    public const int MaxDeleteSequenceBytes = 32;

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
}
