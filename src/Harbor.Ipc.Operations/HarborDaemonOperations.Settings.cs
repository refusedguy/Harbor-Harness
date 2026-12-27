using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;

namespace Harbor.Ipc.Operations;

public sealed partial class HarborDaemonOperations
{
    private static readonly JsonTypeInfo<Dictionary<string, List<PermissionRule>>> PermissionsTypeInfo =
        (JsonTypeInfo<Dictionary<string, List<PermissionRule>>>)
        HarborIpcJsonContext.Default.GetTypeInfo(typeof(Dictionary<string, List<PermissionRule>>))!;

    // ── Settings ─────────────────────────────────────────────────────────

    /// <summary>Read the daemon-owned settings snapshot.</summary>
    public async Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default)
    {
        if (_configStore is null)
        {
            return Result.Failure<HarborSettings>(
                $"{HarborClientErrors.Unsupported}: settings store is not available in this host.");
        }

        Result<HarborConfig> loaded = await _configStore.LoadAsync(ct).ConfigureAwait(false);
        return loaded.Map(BuildSettings);
    }

    /// <summary>Apply a partial update to daemon-owned settings.</summary>
    public async Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default)
    {
        if (_configStore is null)
        {
            return Result.Failure<HarborSettings>(
                $"{HarborClientErrors.Unsupported}: settings store is not available in this host.");
        }

        if (patch.EnabledSkills is not null)
        {
            return Result.Failure<HarborSettings>(
                $"{HarborClientErrors.Unsupported}: settings field 'enabledSkills' is not persisted by this daemon.");
        }

        if (patch.DefaultProvider is not null)
        {
            Result<ProviderId> parsed = ProviderId.TryCreate(patch.DefaultProvider);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure<HarborSettings>()
                    .MapError(error => $"{HarborClientErrors.InvalidRequest}: {error}");
            }
        }

        if (patch.DefaultModel is not null)
        {
            Result<ModelRef> parsed = ModelRef.TryParse(patch.DefaultModel);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure<HarborSettings>()
                    .MapError(error => $"{HarborClientErrors.InvalidRequest}: {error}");
            }
        }

        if (patch.DefaultAgent is not null)
        {
            Result<AgentName> parsed = AgentName.TryCreate(patch.DefaultAgent);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure<HarborSettings>()
                    .MapError(error => $"{HarborClientErrors.InvalidRequest}: {error}");
            }
        }

        if (patch.StorageBackend is not null && string.IsNullOrWhiteSpace(patch.StorageBackend))
        {
            return Result.Failure<HarborSettings>(
                $"{HarborClientErrors.InvalidRequest}: storage backend must not be empty.");
        }

        Dictionary<string, List<PermissionRule>>? permissions = null;
        if (patch.PermissionsJson is not null)
        {
            Result<Dictionary<string, List<PermissionRule>>> parsed = ParsePermissions(patch.PermissionsJson);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure<HarborSettings>();
            }

            permissions = parsed.Match(value => value, _ => new Dictionary<string, List<PermissionRule>>());
        }

        HarborConfig? updated = null;
        Result saved = await _configStore.UpdateAsync(config =>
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

            if (patch.StorageBackend is not null)
            {
                config.Storage = patch.StorageBackend;
            }

            if (patch.EnabledPlugins is not null)
            {
                config.EnabledPlugins = patch.EnabledPlugins;
            }

            if (permissions is not null)
            {
                config.Permissions = permissions;
            }

            updated = config;
            return config;
        }, ct).ConfigureAwait(false);

        if (saved.IsFailure)
        {
            return saved.ConvertFailure<HarborSettings>();
        }

        return updated is null
            ? Result.Failure<HarborSettings>(
                $"{HarborClientErrors.InvalidRequest}: settings update produced no snapshot.")
            : Result.Success(BuildSettings(updated));
    }

    private static HarborSettings BuildSettings(HarborConfig config) => new(
        config.Provider,
        config.Model,
        config.Agent,
        config.Onboarded,
        config.Storage,
        config.EnabledPlugins.ToArray(),
        EnabledSkills: null,
        PermissionsJson: SerializePermissions(config.Permissions));

    private static string SerializePermissions(Dictionary<string, List<PermissionRule>> permissions) =>
        permissions.Count == 0
            ? "{}"
            : JsonSerializer.Serialize(permissions, PermissionsTypeInfo);

    private static Result<Dictionary<string, List<PermissionRule>>> ParsePermissions(string json)
    {
        try
        {
            Dictionary<string, List<PermissionRule>>? parsed =
                JsonSerializer.Deserialize(json, PermissionsTypeInfo);
            return parsed is null
                ? Result.Failure<Dictionary<string, List<PermissionRule>>>(
                    $"{HarborClientErrors.InvalidRequest}: permissions JSON must be an object.")
                : Result.Success(parsed);
        }
        catch (JsonException ex)
        {
            return Result.Failure<Dictionary<string, List<PermissionRule>>>(
                $"{HarborClientErrors.InvalidRequest}: permissions JSON is invalid: {ex.Message}");
        }
    }

    // ── Auth ─────────────────────────────────────────────────────────────

    /// <summary>Read masked provider auth status for every known provider.</summary>
    public async Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default)
    {
        if (_authStore is not { } authStore)
        {
            return Result.Failure<AuthStatusSnapshot>(
                $"{HarborClientErrors.Unsupported}: provider auth is not available in this host.");
        }

        Result<IReadOnlyDictionary<string, bool>> listed = await authStore.ListApiKeysAsync(ct).ConfigureAwait(false);
        return await listed.Bind(async present =>
        {
            Result<Dictionary<string, string>> configKeys = await ReadConfigKeysAsync(ct).ConfigureAwait(false);
            return await configKeys.Bind(keys => BuildAuthStatusAsync(authStore, present, keys, ct))
                .ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Persist a provider key and return only its masked status.</summary>
    public async Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default)
    {
        if (_authStore is not { } authStore)
        {
            return Result.Failure<ProviderAuthStatusInfo>(
                $"{HarborClientErrors.Unsupported}: provider auth is not available in this host.");
        }

        Result<ProviderId> parsedId = ProviderId.TryCreate(providerId);
        if (parsedId.IsFailure)
        {
            return parsedId.ConvertFailure<ProviderAuthStatusInfo>()
                .MapError(error => $"{HarborClientErrors.InvalidRequest}: {error}");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Result.Failure<ProviderAuthStatusInfo>(
                $"{HarborClientErrors.InvalidRequest}: apiKey is required.");
        }

        string normalized = parsedId.Match(id => id.Value, _ => providerId);
        Result saved = await authStore.SetApiKeyAsync(normalized, apiKey, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.ConvertFailure<ProviderAuthStatusInfo>()
                .MapError(error => SanitizeSecret(error, apiKey));
        }

        return await DescribeSingleProviderAsync(authStore, normalized, ct).ConfigureAwait(false);
    }

    /// <summary>Remove a stored provider key and return the masked status.</summary>
    public async Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default)
    {
        if (_authStore is not { } authStore)
        {
            return Result.Failure<ProviderAuthStatusInfo>(
                $"{HarborClientErrors.Unsupported}: provider auth is not available in this host.");
        }

        Result<ProviderId> parsedId = ProviderId.TryCreate(providerId);
        if (parsedId.IsFailure)
        {
            return parsedId.ConvertFailure<ProviderAuthStatusInfo>()
                .MapError(error => $"{HarborClientErrors.InvalidRequest}: {error}");
        }

        string normalized = parsedId.Match(id => id.Value, _ => providerId);
        Result removed = await authStore.RemoveApiKeyAsync(normalized, ct).ConfigureAwait(false);
        if (removed.IsFailure)
        {
            return removed.ConvertFailure<ProviderAuthStatusInfo>();
        }

        return await DescribeSingleProviderAsync(authStore, normalized, ct).ConfigureAwait(false);
    }

    /// <summary>Run a provider health probe and return a secret-free result.</summary>
    public async Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default)
    {
        Result<ProviderId> parsedId = ProviderId.TryCreate(providerId);
        return await parsedId.Bind(async id =>
        {
            string? secret = null;
            if (_authStore is { } authStore)
            {
                Result<string> resolved = await authStore.GetApiKeyAsync(id.Value, ct).ConfigureAwait(false);
                secret = resolved.Match<string?>(key => key, _ => null);
            }

            string? defaultModel = ProviderPresets.Find(id.Value)?.DefaultModel;
            Result<ProviderHealth> health = await _healthCheck.CheckAsync(id, ct).ConfigureAwait(false);
            return health.Match(
                ok => Result.Success(new ProviderTestResult(id.Value, true, defaultModel, ok.LatencyMs, null)),
                error => Result.Success(new ProviderTestResult(
                    id.Value,
                    false,
                    defaultModel,
                    0,
                    SanitizeSecret(error, secret))));
        }).ConfigureAwait(false);
    }

    private async Task<Result<Dictionary<string, string>>> ReadConfigKeysAsync(CancellationToken ct)
    {
        if (_configStore is null)
        {
            return Result.Success<Dictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal));
        }

        Result<HarborConfig> loaded = await _configStore.LoadAsync(ct).ConfigureAwait(false);
        return loaded.Map(config =>
        {
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string key, string value) in config.ApiKeys)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    keys[key] = value;
                }
            }

            return keys;
        });
    }

    private async Task<Result<AuthStatusSnapshot>> BuildAuthStatusAsync(
        AuthStore authStore,
        IReadOnlyDictionary<string, bool> present,
        Dictionary<string, string> configKeys,
        CancellationToken ct)
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ProviderPresets.Preset preset in ProviderPresets.All)
        {
            ids.Add(preset.Id);
        }

        foreach (string id in present.Keys)
        {
            ids.Add(id);
        }

        foreach (string id in configKeys.Keys)
        {
            ids.Add(id);
        }

        var statuses = new List<ProviderAuthStatusInfo>(ids.Count);
        foreach (string id in ids)
        {
            ct.ThrowIfCancellationRequested();
            statuses.Add(await DescribeProviderAsync(authStore, id, configKeys, ct).ConfigureAwait(false));
        }

        return Result.Success(new AuthStatusSnapshot(statuses));
    }

    private async Task<Result<ProviderAuthStatusInfo>> DescribeSingleProviderAsync(
        AuthStore authStore,
        string providerId,
        CancellationToken ct)
    {
        Result<Dictionary<string, string>> configKeys = await ReadConfigKeysAsync(ct).ConfigureAwait(false);
        return await configKeys.Bind(async keys => Result.Success(
                await DescribeProviderAsync(authStore, providerId, keys, ct).ConfigureAwait(false)))
            .ConfigureAwait(false);
    }

    private static async Task<ProviderAuthStatusInfo> DescribeProviderAsync(
        AuthStore authStore,
        string providerId,
        Dictionary<string, string> configKeys,
        CancellationToken ct)
    {
        Result<string> keyResult = await authStore.GetApiKeyAsync(providerId, ct).ConfigureAwait(false);
        string? key = keyResult.Match<string?>(value => value, _ => null);
        if (string.IsNullOrEmpty(key))
        {
            return new ProviderAuthStatusInfo(providerId, Configured: false);
        }

        string source = configKeys.TryGetValue(providerId, out string? stored) && !string.IsNullOrEmpty(stored)
            ? "config"
            : "env";
        return new ProviderAuthStatusInfo(
            providerId,
            Configured: true,
            MaskedKey: MaskKey(key),
            KeyLength: key.Length,
            Source: source);
    }

    private static string MaskKey(string key)
    {
        if (key.Length >= 12)
        {
            return $"{key[..3]}...{key[^4..]}";
        }

        if (key.Length >= 6)
        {
            return $"{key[..2]}...{key[^2..]}";
        }

        return new string('*', key.Length);
    }

    private static string SanitizeSecret(string message, string? secret)
    {
        if (string.IsNullOrEmpty(secret) || !message.Contains(secret, StringComparison.Ordinal))
        {
            return message;
        }

        return message.Replace(secret, "[redacted]", StringComparison.Ordinal);
    }
}
