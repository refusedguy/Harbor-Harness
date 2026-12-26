using CSharpFunctionalExtensions;

namespace Harbor.Tui.CellForge.Widgets;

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

/// <summary>Save intent handed to the host after Enter on a non-empty key.</summary>
public sealed record ProviderAuthSaveRequest(string ProviderId, string Key);

/// <summary>Remove intent handed to the host after the confirm step.</summary>
public sealed record ProviderAuthRemoveRequest(string ProviderId);
