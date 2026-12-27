using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;
using Harbor.Ipc;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Test settings/auth client over the real AuthStore and config store for
///     REPL rigs (ADR-088 S5). Mirrors the daemon's masked-status contract.
/// </summary>
internal sealed class StoreBackedSettingsClient(
    IConfigStore configStore,
    AuthStore authStore,
    IProviderHealthCheck? healthCheck) : IHarborSettingsClient
{
    public async Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default)
    {
        var statuses = new List<ProviderAuthStatusInfo>();
        foreach (ProviderPresets.Preset preset in ProviderPresets.All)
        {
            Result<string> key = await authStore.GetApiKeyAsync(preset.Id, ct).ConfigureAwait(false);
            statuses.Add(Describe(preset.Id, key));
        }

        return Result.Success(new AuthStatusSnapshot(statuses));
    }

    public async Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId, string apiKey, CancellationToken ct = default)
    {
        Result saved = await authStore.SetApiKeyAsync(providerId, apiKey, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.ConvertFailure<ProviderAuthStatusInfo>();
        }

        Result<string> key = await authStore.GetApiKeyAsync(providerId, ct).ConfigureAwait(false);
        return Result.Success(Describe(providerId, key));
    }

    public async Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId, CancellationToken ct = default)
    {
        Result removed = await authStore.RemoveApiKeyAsync(providerId, ct).ConfigureAwait(false);
        if (removed.IsFailure)
        {
            return removed.ConvertFailure<ProviderAuthStatusInfo>();
        }

        return Result.Success(new ProviderAuthStatusInfo(providerId, Configured: false));
    }

    public async Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId, CancellationToken ct = default)
    {
        if (healthCheck is null)
        {
            return Result.Failure<ProviderTestResult>("skipped (no health probe configured)");
        }

        Result<ProviderId> parsed = ProviderId.TryCreate(providerId);
        if (parsed.IsFailure)
        {
            return parsed.ConvertFailure<ProviderTestResult>();
        }

        Result<ProviderHealth> health = await healthCheck.CheckAsync(parsed.Value, ct).ConfigureAwait(false);
        return health.Map(h => new ProviderTestResult(
            providerId,
            Ok: true,
            Model: $"{h.ModelsCount} model(s) reachable",
            LatencyMs: h.LatencyMs,
            Error: null));
    }

    public async Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch, CancellationToken ct = default)
    {
        HarborConfig? updated = null;
        Result saved = await configStore.UpdateAsync(config =>
        {
            if (patch.DefaultProvider is not null)
            {
                config.Provider = patch.DefaultProvider;
            }

            if (patch.DefaultModel is not null)
            {
                config.Model = patch.DefaultModel;
            }

            if (patch.DefaultAgent is not null)
            {
                config.Agent = patch.DefaultAgent;
            }

            if (patch.OnboardingCompleted is { } onboarded)
            {
                config.Onboarded = onboarded;
            }

            updated = config;
            return config;
        }, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.ConvertFailure<HarborSettings>();
        }

        HarborConfig config = updated ?? HarborConfig.Default;
        return Result.Success(new HarborSettings(
            config.Provider,
            config.Model,
            config.Agent,
            config.Onboarded,
            config.Storage));
    }

    private static ProviderAuthStatusInfo Describe(string providerId, Result<string> key)
    {
        string value = key.IsSuccess ? key.Value : string.Empty;
        if (value.Length == 0)
        {
            return new ProviderAuthStatusInfo(providerId, Configured: false);
        }

        string masked = value.Length >= 8 ? $"{value[..2]}...{value[^2..]}" : new string('*', value.Length);
        return new ProviderAuthStatusInfo(providerId, true, masked, value.Length, "config");
    }
}
