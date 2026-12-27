using MessagePack;

namespace Harbor.Ipc;

/// <summary>Daemon-owned settings snapshot. Client-local preferences are not included.</summary>
[MessagePackObject]
public sealed record HarborSettings(
    [property: Key(0)] string DefaultProvider,
    [property: Key(1)] string DefaultModel,
    [property: Key(2)] string DefaultAgent,
    [property: Key(3)] bool OnboardingCompleted,
    [property: Key(4)] string StorageBackend,
    [property: Key(5)] string[]? EnabledPlugins = null,
    [property: Key(6)] string[]? EnabledSkills = null,
    [property: Key(7)] string? PermissionsJson = null)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public HarborSettings() : this(string.Empty, string.Empty, string.Empty, false, string.Empty) { }
}

/// <summary>Partial update of daemon-owned settings; null fields are unchanged.</summary>
public sealed record HarborSettingsPatch(
    string? DefaultProvider = null,
    string? DefaultModel = null,
    string? DefaultAgent = null,
    bool? OnboardingCompleted = null,
    string? StorageBackend = null,
    IReadOnlyList<string>? EnabledPlugins = null,
    IReadOnlyList<string>? EnabledSkills = null,
    string? PermissionsJson = null);

/// <summary>
///     Masked provider auth status. <see cref="MaskedKey" /> is display-only
///     masking; raw keys never appear in this DTO.
/// </summary>
[MessagePackObject]
public sealed record ProviderAuthStatusInfo(
    [property: Key(0)] string ProviderId,
    [property: Key(1)] bool Configured,
    [property: Key(2)] string? MaskedKey = null,
    [property: Key(3)] int KeyLength = 0,
    [property: Key(4)] string? Source = null)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public ProviderAuthStatusInfo() : this(string.Empty, false) { }
}

/// <summary>Masked auth status for every known provider.</summary>
public sealed record AuthStatusSnapshot(IReadOnlyList<ProviderAuthStatusInfo> Providers);

/// <summary>Secret-free result of a provider health probe.</summary>
[MessagePackObject]
public sealed record ProviderTestResult(
    [property: Key(0)] string ProviderId,
    [property: Key(1)] bool Ok,
    [property: Key(2)] string? Model = null,
    [property: Key(3)] long LatencyMs = 0,
    [property: Key(4)] string? Error = null)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public ProviderTestResult() : this(string.Empty, false) { }
}
