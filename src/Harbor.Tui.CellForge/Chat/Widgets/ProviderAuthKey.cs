namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Non-secret fingerprint shown only after a save succeeds.</summary>
public sealed record ProviderKeyFingerprint(int Length, string LastFour)
{
    /// <summary>Builds the length + last-four fingerprint from a stored key.</summary>
    public static ProviderKeyFingerprint FromKey(string key)
    {
        string trimmed = (key ?? string.Empty).Trim();
        string lastFour = trimmed.Length <= 4 ? trimmed : trimmed[^4..];
        return new ProviderKeyFingerprint(trimmed.Length, lastFour);
    }

    /// <summary>Display form used by the saved panel.</summary>
    public override string ToString() => $"length {Length} · last4 {LastFour}";
}

/// <summary>Key-page URL resolution with setup-hint fallback.</summary>
public static class ProviderKeyPageUrl
{
    /// <summary>Returns an absolute http(s) key page URL from metadata or its setup hint.</summary>
    public static string? Resolve(string? keyPageUrl, string? setupHint)
    {
        if (TryWebUrl(keyPageUrl, out string explicitUrl))
        {
            return explicitUrl;
        }

        return ExtractFirstWebUrl(setupHint);
    }

    private static bool TryWebUrl(string? raw, out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        url = candidate;
        return true;
    }

    private static string? ExtractFirstWebUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        int https = text.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        int http = text.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        int start = https < 0 ? http : http < 0 ? https : Math.Min(https, http);
        if (start < 0)
        {
            return null;
        }

        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end])
               && text[end] is not ('`' or ')' or ']' or '>' or ',' or ';' or '\'' or '"'))
        {
            end++;
        }

        string candidate = text[start..end].TrimEnd('.');
        return TryWebUrl(candidate, out string url) ? url : null;
    }
}
