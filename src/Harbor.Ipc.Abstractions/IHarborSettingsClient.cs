using CSharpFunctionalExtensions;

namespace Harbor.Ipc;

/// <summary>
///     Settings/auth role for daemon-owned configuration and provider keys.
///     Client-local UI preferences are a separate store and are not part of
///     this contract.
/// </summary>
public interface IHarborSettingsClient
{
    /// <summary>Read the daemon-owned settings snapshot.</summary>
    Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<HarborSettings>(nameof(GetSettingsAsync));

    /// <summary>Apply a partial settings update and return the new snapshot.</summary>
    Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<HarborSettings>(nameof(UpdateSettingsAsync));

    /// <summary>Read masked provider auth status. Raw keys never cross this call.</summary>
    Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<AuthStatusSnapshot>(nameof(GetAuthStatusAsync));

    /// <summary>
    ///     Persist a provider API key. The raw key travels only on this
    ///     daemon-bound request; the returned status is masked.
    /// </summary>
    Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<ProviderAuthStatusInfo>(nameof(SetProviderApiKeyAsync));

    /// <summary>Remove a stored provider API key and return the masked status.</summary>
    Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<ProviderAuthStatusInfo>(nameof(ClearProviderApiKeyAsync));

    /// <summary>Run a provider health probe and return a secret-free result.</summary>
    Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<ProviderTestResult>(nameof(TestProviderAsync));
}
