using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Auth;

/// <summary>Authentication methods the provider auth flow can represent.</summary>
public enum ProviderAuthMethod
{
    /// <summary>Paste an API key; the only method exposed in W16.</summary>
    ApiKey,

    /// <summary>Reserved seam for a later device-code flow; no UI in W16.</summary>
    OAuthDevice,
}

/// <summary>Provider row status in the master list.</summary>
public enum ProviderAuthStatus
{
    /// <summary>API key configured; the provider is connected.</summary>
    Ok,

    /// <summary>API key required and still missing.</summary>
    Key,

    /// <summary>Provider is unavailable.</summary>
    Off,

    /// <summary>Local provider that needs no API key.</summary>
    Local,
}

/// <summary>State of the selected provider form.</summary>
public enum ProviderAuthState
{
    Entry,
    Saving,
    Saved,
    Error,
}

/// <summary>Pending confirmation that may destroy or replace a stored key.</summary>
public enum ProviderAuthConfirm
{
    None,
    ReplaceKey,
    RemoveKey,
}

/// <summary>Keyboard focus target inside the provider auth modal.</summary>
public enum ProviderAuthFocusTarget
{
    ProviderList,
    KeyField,
    OpenKeyPage,
    CopyUrl,
    Done,
    ReplaceKey,
    RemoveKey,
    RetrySave,
    CopyError,
    Cancel,
    ConfirmReplace,
    ConfirmRemove,
}

/// <summary>URL launcher port; the composition root supplies the OS implementation.</summary>
public interface IUrlLauncher
{
    /// <summary>Opens <paramref name="url"/> in the user's browser.</summary>
    Result Launch(string url);
}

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

    /// <summary>
    ///     Best-effort fingerprint from a daemon masked status. Only the last four
    ///     characters are recoverable when the mask carries a four-character tail;
    ///     shorter masks stay fingerprint-free instead of inventing digits.
    /// </summary>
    public static ProviderKeyFingerprint? FromMasked(int length, string? maskedKey)
    {
        if (length <= 0 || string.IsNullOrEmpty(maskedKey))
        {
            return null;
        }

        int marker = maskedKey.LastIndexOf("...", StringComparison.Ordinal);
        if (marker < 0)
        {
            return null;
        }

        string tail = maskedKey[(marker + 3)..];
        return tail.Length >= 4 ? new ProviderKeyFingerprint(length, tail[^4..]) : null;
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

/// <summary>Static provider metadata; host-supplied, contains no secrets or key status.</summary>
public sealed record ProviderAuthPreset(
    string Id,
    string DisplayName,
    string Description,
    bool RequiresApiKey,
    string? KeyPageUrl = null,
    string? SetupHint = null);

/// <summary>One provider row and its right-panel auth data.</summary>
public sealed record ProviderAuthProvider(
    string Id,
    string DisplayName,
    string Description,
    bool RequiresApiKey,
    bool HasKey = false,
    bool IsAvailable = true,
    string? KeyPageUrl = null,
    string? SetupHint = null,
    ProviderKeyFingerprint? Fingerprint = null,
    string? LiveCheck = null)
{
    /// <summary>Row status derived from the provider flags.</summary>
    public ProviderAuthStatus Status =>
        !IsAvailable ? ProviderAuthStatus.Off
        : !RequiresApiKey ? ProviderAuthStatus.Local
        : HasKey ? ProviderAuthStatus.Ok
        : ProviderAuthStatus.Key;

    /// <summary>Resolved key page URL, or empty when neither field declares one.</summary>
    public string ResolvedKeyPageUrl => ProviderKeyPageUrl.Resolve(KeyPageUrl, SetupHint) ?? string.Empty;
}
