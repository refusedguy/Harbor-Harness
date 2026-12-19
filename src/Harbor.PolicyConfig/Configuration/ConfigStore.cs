using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Harbor.Abstractions.Results;

namespace Harbor.Application.Configuration;
/// <summary>
///     Configuration store — reads/writes ~/.harbor/config.json.
///     Implements Repository pattern for config.
/// </summary>
/// <remarks>
///     <para>
///         The configuration store is the single source of truth for user
///         preferences and API keys. The default <see cref="JsonConfigStore" />
///         reads and writes a JSON file at <see cref="JsonConfigStore.GetDefaultPath" />;
///         alternative implementations can back the store with a database, OS keychain, etc.
///     </para>
///     <para>
///         Implementations MUST be thread-safe. <see cref="JsonConfigStore" /> uses a
///         process-wide lock to serialize reads/writes.
///     </para>
/// </remarks>
public interface IConfigStore
{
    /// <summary>Load the current configuration.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The loaded <see cref="HarborConfig" />, or failure with an error message.</returns>
    public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default);

    /// <summary>Save the supplied configuration atomically.</summary>
    /// <param name="config">The configuration to save.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Success, or failure with an error message.</returns>
    public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default);

    /// <summary>
    ///     Load → mutate → save in one atomic operation. The supplied
    ///     <paramref name="updater" /> function receives the current config and
    ///     returns the modified copy.
    /// </summary>
    /// <param name="updater">Pure function that maps the current config to the new one.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Success, or failure with an error message.</returns>
    public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default);

    /// <summary>
    ///     Look up a single API key without loading the whole config into a
    ///     <see cref="HarborConfig" /> snapshot.
    /// </summary>
    /// <param name="providerId">The provider id (e.g. <c>anthropic</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Success with the key, or failure if not present.</returns>
    public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default);
}

/// <summary>
///     JSON-backed <see cref="IConfigStore" /> implementation. Reads/writes
///     ~/.harbor/config.json.
/// </summary>
public sealed class JsonConfigStore : IConfigStore
{
    private readonly string _configPath;
    private readonly ILogger<JsonConfigStore>? _logger;

    /// <summary>Construct a JSON-backed config store.</summary>
    /// <param name="configPath">Optional path override; defaults to <see cref="GetDefaultPath" />.</param>
    /// <param name="logger">Optional logger.</param>
    public JsonConfigStore(string? configPath = null, ILogger<JsonConfigStore>? logger = null)
    {
        _configPath = configPath ?? GetDefaultPath();
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default)
    {
        SemaphoreSlim gate = ConfigFilePersistence.GetPathLock(_configPath);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Result<HarborConfig> loaded = LoadCore();
            if (loaded.IsFailure) // §4.6-ok: единая точка лога провала загрузки (rop-final-mile B2).
                if (_logger is not null) JsonConfigStoreLog.LoadConfigFailed(_logger, loaded.Error);
            return loaded;
        }
        finally
        {
            gate.Release();
        }
    }

    // #3393: the config path is caller-supplied, so treat it as untrusted at
    // this boundary. A parent-directory segment would let a read or write
    // step outside the directory the path names. Both guards run before any
    // File/Directory call, so a rejected path never reaches the file system.
    private Result ValidateConfigPath()
        => ConfigPathGuard.ClassifyContainment(_configPath) == ConfigPathProtection.DirectoryEscape
            ? Result.Failure($"config path leaves its directory: '{_configPath}'")
            : Result.Success();

    // rop-final-mile B2 / §4.6: only File/Deserialize throw; everything
    // downstream is Result-native. Error texts preserved: "config.json is
    // empty", normalize-error passthrough, "config.json is corrupt: …" for
    // JsonException. Honest loss vs the old catch blocks: one consolidated
    // failure log instead of two exception-shaped ones.
    private Result<HarborConfig> LoadCore()
    {
        Result pathCheck = ValidateConfigPath();
        if (pathCheck.IsFailure) return pathCheck.ConvertFailure<HarborConfig>();

        if (!File.Exists(_configPath))
        {
            if (_logger is not null) JsonConfigStoreLog.ConfigFileNotFound(_logger);
            return Result.Success(HarborConfig.Default);
        }

        // Result.Try + ResultErrors.Message collapse errors to strings (bible §4.5:
        // the single canon — no ResultGuard), so the JsonException vs generic
        // discrimination happens HERE at the boundary while the exception is
        // still typed; downstream the railway is string-typed.
        return Result.Try(() =>
            {
                try
                {
                    string json = File.ReadAllText(_configPath);
                    return JsonSerializer.Deserialize(json, ConfigJsonContext.Default.RawConfigDto)
                           ?? throw new InvalidDataException("config.json is empty");
                }
                catch (JsonException je)
                {
                    // #1848 and #1849: the JsonException is the CAUSE, not just a
                    // message. Interpolating je.Message kept the text and dropped
                    // the stack trace and the JSON position of the malformed key,
                    // and a corrupt config is what a user sends us in a bug report.
                    // The message text is unchanged, so what the user reads stays
                    // exactly as it was, and the chain now carries the parse error
                    // itself.
                    throw new InvalidDataException($"config.json is corrupt: {je.Message}", je);
                }
            }, ResultErrors.Message)
            .Bind(raw => ConfigNormalizer.Normalize(raw))
            .Bind(config => config.Validate());
    }

    /// <inheritdoc />
    public async Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default)
    {
        // #3393: reject an escaping path before Directory/File is touched;
        // the same guard LoadCore applies on the read side.
        Result pathCheck = ValidateConfigPath();
        if (pathCheck.IsFailure) return pathCheck;

        // #881: the store VALIDATED on read and not on write. `LoadCore`
        // ends in `.Bind(config => config.Validate())`; this method used to
        // serialize whatever it was handed, so `UpdateAsync` — which loads,
        // mutates, then saves — could write a config the same store refuses
        // to load, and report success doing it. `harbor config set maxsteps
        // 5000` printed `✓` and left a config.json that every later
        // `LoadAsync` rejected.
        //
        // The guard is HERE rather than at the CLI because the property is
        // a property of the FILE, not of a command: "what is on disk is
        // always something this store can read". `SaveAsync` is on the
        // public `IConfigStore` interface and its callers live in another
        // assembly, so the store cannot rely on a policy those callers
        // happen to apply — and #875, which owns the CLI's decision table,
        // deliberately declined range checks as a separate policy decision.
        // One rule, honoured in the one place the reader honours it.
        //
        // Nothing legitimate is blocked. Every production writer goes
        // through `UpdateAsync`, whose load step has already returned a
        // valid config before the updater runs; there is no migration
        // writer (legacy field names are folded in `ConfigNormalizer` at
        // LOAD and never written back) and no caller persists an
        // intermediate state. Measured: eleven production `UpdateAsync`
        // sites, zero direct production `SaveAsync` sites.
        //
        // `Validate()` returns `Result<HarborConfig>`; the failure carries
        // the READER's own wording — the same string `LoadAsync` would have
        // produced — so the user is not told the rule twice in two
        // vocabularies.
        Result validation = ValidateForSave(config);
        if (validation.IsFailure) return validation;

        SemaphoreSlim gate = ConfigFilePersistence.GetPathLock(_configPath);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SaveUnderLockAsync(config, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<Result> SaveUnderLockAsync(HarborConfig config, CancellationToken ct)
    {
        // rop-final-mile B3 / §4.6: one guard around the IO core. OCE
        // propagates instead of masking cancellation as a save failure —
        // same contract as LoadAsync.
        try
        {
            await SaveCoreAsync(config, ct).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception ex)
        {
            string error = ResultErrors.Message(ex);
            if (_logger is not null) JsonConfigStoreLog.SaveConfigFailed(_logger, error);
            return Result.Failure(error);
        }
    }

    private async Task SaveCoreAsync(HarborConfig config, CancellationToken ct)
    {
        // Serialize the canonical flat shape (not the composed sections)
        // so a reload reads the same fields back via RawConfigDto. Preserve
        // keys owned by the other config schema sharing config.json.
        string existingJson = "{}";
        if (File.Exists(_configPath))
        {
            existingJson = await File.ReadAllTextAsync(_configPath, ct).ConfigureAwait(false);
        }

        string json = ConfigFilePersistence.SerializeMergedWithExisting(
            existingJson,
            config.ToRaw()!,
            ConfigJsonContext.Default.RawConfigDto,
            indented: false,
            removeOmittedOwnProperties: true);
        await ConfigFilePersistence.WriteAtomicAsync(_configPath, json, ct).ConfigureAwait(false);
        if (_logger is not null) JsonConfigStoreLog.ConfigSaved(_logger, _configPath);
    }

    /// <inheritdoc />
    public async Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default)
    {
        Result pathCheck = ValidateConfigPath();
        if (pathCheck.IsFailure) return pathCheck;

        SemaphoreSlim gate = ConfigFilePersistence.GetPathLock(_configPath);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Result<HarborConfig> loadResult = LoadCore();
            if (loadResult.IsFailure) // §4.6-ok: одиночный passthrough.
            {
                if (_logger is not null) JsonConfigStoreLog.LoadConfigFailed(_logger, loadResult.Error);
                return loadResult;
            }

            HarborConfig updated = updater(loadResult.Value);
            Result validation = ValidateForSave(updated);
            if (validation.IsFailure) return validation;
            return await SaveUnderLockAsync(updated, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private Result ValidateForSave(HarborConfig config)
    {
        Result validation = config.Validate();
        if (validation.IsFailure)
        {
            if (_logger is not null) JsonConfigStoreLog.SaveConfigFailed(_logger, validation.Error);
            return validation;
        }

        // #2679 F020: never persist an "always" permission rule for a protected
        // Harbor settings path. PermissionService refuses at the persist site;
        // this is the second gate on the config save path itself.
        foreach (var (_, rules) in config.Permissions)
        {
            foreach (var rule in rules)
            {
                if (!ConfigPathGuard.IsProtected(rule.Pattern)) continue;
                string protectedError =
                    $"permissions: refusing to persist an always rule for protected path '{rule.Pattern}'";
                if (_logger is not null) JsonConfigStoreLog.SaveConfigFailed(_logger, protectedError);
                return Result.Failure(protectedError);
            }
        }

        return Result.Success();
    }

    /// <inheritdoc />
    public async Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default)
    {
        var loadResult = await LoadAsync(ct).ConfigureAwait(false);
        if (loadResult.IsFailure) return loadResult.ConvertFailure<string>(); // §4.6-ok: одиночный passthrough, re-type через ConvertFailure.

        if (loadResult.Value.ApiKeys.TryGetValue(providerId, out string? key) && !string.IsNullOrEmpty(key))
            return Result.Success(key);
        return Result.Failure<string>($"No API key for '{providerId}' in config.json");
    }

    /// <summary>Returns the default config file path (<c>~/.harbor/config.json</c>).</summary>
    /// <returns>The absolute default path.</returns>
    public static string GetDefaultPath()
    {
        string harborDir = Harbor.Abstractions.Filesystem.HarborPaths.GetHarborHome();
        return Path.Combine(harborDir, "config.json");
    }
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="JsonConfigStore" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class JsonConfigStoreLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Failed to load config: {Error}")]
    public static partial void LoadConfigFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Config file not found, using defaults")]
    public static partial void ConfigFileNotFound(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Failed to save config: {Error}")]
    public static partial void SaveConfigFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Config saved to {Path}")]
    public static partial void ConfigSaved(ILogger logger, string path);

}
