using System.Collections.Frozen;
using Harbor.Registries.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NonBlocking;
namespace Harbor.Registries.Providers;
/// <summary>
///     Thread-safe provider registry with lazy instantiation and frozen lookup table.
///     Implements Registry pattern (GOF).
///     Hot path is <see cref="GetClient" /> — uses FrozenDictionary for O(1) lookup
///     after first registration. Write-heavy state is stored in
///     <see cref="NonBlocking.ConcurrentDictionary{TKey, TValue}" />
///     which uses lock-free algorithms for better scaling under contention than
///     <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey, TValue}" />.
/// </summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    // Architecture audit v2 §CONCURRENCY-001 (RESOLVED): InvalidateFrozenSnapshot
    // previously took `lock(_frozenLock)` to null a single reference field.
    // Under plugin hot-reload or runtime provider re-registration this
    // serialised every Register/Unregister call and forced concurrent GetClient
    // readers through the ConcurrentDictionary slow path while the lock was
    // held. Replaced with a single Interlocked.Exchange on a volatile field —
    // see ToolRegistry.cs for the full rationale.
    private readonly ConcurrentDictionary<ProviderId, Lazy<ILlmClient>> _clients = new();
    private readonly ILogger<ProviderRegistry> _logger;
    private readonly Func<ProviderId, CancellationToken, Task<bool>>? _isProviderConfigured;

    // ROP-C П.7: shared short-TTL catalog cache keyed by provider id.
    // GetModelsAsync is a real HTTP round-trip on some providers (Ollama),
    // yet the catalog rarely changes within minutes. The registry owns the
    // entry so every consumer shares one round-trip budget instead of each
    // AgentLoop instance keeping its own map. Failures are never cached.
    // #1108: this is the ONLY model cache. GetAllModelsAsync used to keep a
    // second, TTL-free map (_modelCache) next to it, so the fan-out served
    // forever-stale catalogs while GetModelsCachedAsync re-fetched every
    // 5 minutes. #2571: both readers now go through GetModelsOnce, so one
    // dataset has one freshness check and one entry write.
    private readonly ConcurrentDictionary<ProviderId, CatalogEntry> _catalogCache = new();

    // #1878: the catalogue TTL is read through an injected clock, not through
    // DateTimeOffset.UtcNow. TimeProvider is the BCL clock seam the product
    // already uses (AgentLoop, ToolDispatcher, RetryPolicy, MascotDirector),
    // so the cache can be aged in a test instead of by waiting five minutes.
    private readonly TimeProvider _time;

    private static readonly TimeSpan ModelCatalogTtl = TimeSpan.FromMinutes(5);

    /// <summary>TTL-cached model catalog entry (ROP-C П.7).</summary>
    private sealed record CatalogEntry(IReadOnlyList<ModelInfo> Models, DateTimeOffset ExpiresAt);
    /// <summary>
    ///     The frozen lookup table for fast lock-free reads; <see langword="null" /> until
    ///     <see cref="Freeze" /> is called. Marked <c>volatile</c> so reads have
    ///     acquire semantics (the lock-free <see cref="InvalidateFrozenSnapshot" />
    ///     publishes null via <see cref="Interlocked.Exchange(ref object?, object?)" />
    ///     which already implies a full barrier on success).
    /// </summary>
    private volatile FrozenDictionary<ProviderId, Lazy<ILlmClient>>? _frozenClients;

    public ProviderRegistry() : this(NullLogger<ProviderRegistry>.Instance) { }

    /// <summary>
    ///     Construct the registry with a logger and an optional clock.
    /// </summary>
    /// <param name="logger">Logger for registry diagnostics.</param>
    /// <param name="timeProvider">
    ///     Clock source for the model catalogue TTL (#1878). Production passes
    ///     nothing and reads <see cref="TimeProvider.System" />; a test passes
    ///     a manual clock so the catalogue entry can be aged on demand.
    /// </param>
    /// <param name="isProviderConfigured">
    ///     Optional availability filter for the model fan-out. A keyed provider
    ///     without a configured key is skipped before any catalog request is
    ///     dispatched. Null includes every registered provider (registry tests
    ///     and plugin-only hosts).
    /// </param>
    public ProviderRegistry(
        ILogger<ProviderRegistry> logger,
        TimeProvider? timeProvider = null,
        Func<ProviderId, CancellationToken, Task<bool>>? isProviderConfigured = null)
    {
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
        _isProviderConfigured = isProviderConfigured;
    }

    /// <inheritdoc />
    public IReadOnlyList<ProviderId> GetRegisteredProviderIds()
    {
        // Materialize once into an array (caller expects IReadOnlyList<T>).
        int count = _clients.Count;
        if (count == 0)
        {
            return Array.Empty<ProviderId>();
        }

        var result = new ProviderId[count];
        int i = 0;
        foreach (var key in _clients.Keys)
        {
            result[i++] = key;
        }

        return result;
    }

    /// <inheritdoc />
    public Result<ILlmClient> GetClient(ProviderId providerId)
    {
        // ROP-B П.23: both lookup branches share one Instantiate seam — the
        // duplicated catch blocks (and the error text they format) live in
        // exactly one place now.
        var frozen = _frozenClients;
        if (frozen is not null && frozen.TryGetValue(providerId, out var lazy))
        {
            return Instantiate(lazy, providerId);
        }

        if (_clients.TryGetValue(providerId, out var lazyClient))
        {
            return Instantiate(lazyClient, providerId);
        }

        ProviderRegistryLog.ProviderNotRegistered(_logger, providerId);
        return Result.Failure<ILlmClient>($"Provider '{providerId}' is not registered.");
    }

    /// <summary>Force the lazy factory and classify any instantiation failure.</summary>
    private Result<ILlmClient> Instantiate(Lazy<ILlmClient> lazy, ProviderId providerId) =>
        Result.Success(lazy)
            .MapTry(static l => l.Value,
                ex => $"Failed to instantiate provider '{providerId}': {ex.Message}")
            .TapError(e => ProviderRegistryLog.InstantiationFailed(_logger, providerId, e));

    /// <summary>
    ///     The one read-through of the model catalogue. Both
    ///     <see cref="GetModelsCachedAsync" /> and the fan-out in
    ///     <see cref="GetAllModelsAsync" /> check freshness, fetch and stamp the
    ///     entry here. The caller supplies a single clock read for both the
    ///     freshness check and the stamp (#2571).
    /// </summary>
    private async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsOnce(
        ProviderId providerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (_catalogCache.TryGetValue(providerId, out var cached) && cached.ExpiresAt > now)
        {
            return Result.Success<IReadOnlyList<ModelInfo>>(cached.Models);
        }

        var client = GetClient(providerId);
        if (client.IsFailure) // §4.6-ok: одиночный passthrough после cache-miss (граница честности).
        {
            return client.ConvertFailure<IReadOnlyList<ModelInfo>>();
        }

        var models = await client.Value.GetModelsAsync(cancellationToken).ConfigureAwait(false);
        if (models.IsFailure) // §4.6-ok: failures are never cached; the caller folds them.
        {
            return models;
        }

        // Stamped with the caller's clock read, not a second one, so the check
        // and the write agree on the same instant (#1878).
        _catalogCache[providerId] = new CatalogEntry(models.Value, now.Add(ModelCatalogTtl));
        return models;
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(ProviderId providerId, CancellationToken cancellationToken = default)
    {
        return await GetModelsOnce(providerId, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default)
    {
        // Snapshot keys into a pooled buffer to avoid ToArray() allocating a new array each call.
        var providers = _clients.Keys.ToArray();
        if (providers.Length == 0)
        {
            return Result.Success<IReadOnlyList<ModelInfo>>(Array.Empty<ModelInfo>());
        }

        if (_isProviderConfigured is not null)
        {
            var configured = new List<ProviderId>(providers.Length);
            for (int i = 0; i < providers.Length; i++)
            {
                if (await IsConfiguredAsync(providers[i], cancellationToken).ConfigureAwait(false))
                    configured.Add(providers[i]);
            }

            providers = configured.ToArray();
            if (providers.Length == 0)
                return Result.Success<IReadOnlyList<ModelInfo>>(Array.Empty<ModelInfo>());
        }

        int providerCount = providers.Length;
        var tasksArray = ArrayPool<Task<Result<IReadOnlyList<ModelInfo>>>>.Shared.Rent(providerCount);
        List<string>? errors = null;
        try
        {
            // Kick off all provider queries in parallel. Each provider gets its
            // own 5-second timeout so a missing local provider (e.g. Ollama
            // not running) doesn't cancel the entire fan-out.
            const int PerProviderTimeoutMs = 5000;
            for (int i = 0; i < providerCount; i++)
            {
                var pid = providers[i];
                // #1108: started WITHOUT the outer token. Passing it to
                // Task.Run means a pre-start cancellation lands a cancelled
                // task in the WhenAll below, whose await then throws OCE and
                // discards every healthy provider's catalog. Each dispatch
                // still observes the outer token through its linked per-
                // provider CTS (5 s budget ∪ outer cancellation), and its
                // catch converts that into one more "id: reason" line — a
                // cancelled fan-out degrades to partial results, never to a
                // throw.
                tasksArray[i] = Task.Run(async () =>
                {
                    try
                    {
                        // #1878: one clock read per fan-out task, passed to
                        // GetModelsOnce so its freshness check and the entry it
                        // writes agree on the same instant (#2571).
                        var now = _time.GetUtcNow();

                        using var perProviderCts = new CancellationTokenSource(PerProviderTimeoutMs);
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, perProviderCts.Token);

                        // The provider's own result IS the batch item: one less
                        // wrapper, and a failure can no longer be spelled with
                        // an error that says nothing (Result.Failure<T>("")
                        // throws instead of being built). GetModelsOnce owns the
                        // cache check and the write; the fan-out owns only the
                        // 5 s budget and the partial-result folding below.
                        return await GetModelsOnce(pid, now, linkedCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException ex)
                    {
                        ProviderRegistryLog.ModelFetchTimedOut(_logger, ex, pid);
                        return Result.Failure<IReadOnlyList<ModelInfo>>(
                            $"timed out after {PerProviderTimeoutMs} ms: {Describe(ex)}");
                    }
                    catch (Exception ex)
                    {
                        ProviderRegistryLog.GetModelsFailed(_logger, ex, pid);
                        return Result.Failure<IReadOnlyList<ModelInfo>>(Describe(ex));
                    }
                });
            }

            // Copy the active range into a Task[] for Task.WhenAll (it requires IEnumerable<Task>).
            // We use ArrayPool + manual count to avoid the per-call array allocation of new Task[n].
            // Wrapping the slice in an ArraySegment<Task<Result<IReadOnlyList<ModelInfo>>>> avoids the
            // previous `tasksArray.AsSpan(0, providerCount).ToArray()` secondary allocation.
            //
            // WhenAll returns results in the order of the tasks it was given, and task i was
            // created from providers[i] — so resolved[i] belongs to providers[i]. That is where
            // the provider id for an error message comes from; it is not carried in the result.
            var resolved = await Task.WhenAll(
                new ArraySegment<Task<Result<IReadOnlyList<ModelInfo>>>>(tasksArray, 0, providerCount))
                .ConfigureAwait(false);

            // First pass: compute total capacity to avoid List resizes.
            int totalModels = 0;
            for (int i = 0; i < resolved.Length; i++)
            {
                totalModels += CountOf(resolved[i]);
            }

            // Pre-size a List<ModelInfo> to the exact total and append via index-based loop.
            // AddRange(IReadOnlyList<T>) on a List<T> performs its own per-item Add, so this
            // is equivalent in cost but elides the IEnumerable<T> enumeration overhead.
            var results = new List<ModelInfo>(totalModels);
            for (int i = 0; i < resolved.Length; i++)
            {
                Collect(resolved[i], providers[i], results, ref errors);
            }

            if (results.Count == 0 && errors is not null && errors.Count > 0)
            {
                return Result.Failure<IReadOnlyList<ModelInfo>>(
                    $"Failed to load any models. Errors: {string.Join("; ", errors)}");
            }

            return Result.Success<IReadOnlyList<ModelInfo>>(results);
        }
        finally
        {
            // Clear the rented portion (Task references) before returning to the pool.
            Array.Clear(tasksArray, 0, providerCount);
            ArrayPool<Task<Result<IReadOnlyList<ModelInfo>>>>.Shared.Return(tasksArray);
        }
    }

    private async Task<bool> IsConfiguredAsync(ProviderId providerId, CancellationToken cancellationToken)
    {
        try
        {
            return await _isProviderConfigured!(providerId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            // A broken availability lookup must not fan out to a provider whose
            // key state is unknown.
            return false;
        }
    }

    /// <summary>
    ///     How many models a provider's result carries, counting a failure as zero.
    /// </summary>
    private static int CountOf(Result<IReadOnlyList<ModelInfo>> batch)
    {
        if (batch.IsFailure)
        {
            return 0;
        }

        return batch.Value.Count;
    }

    /// <summary>
    ///     Fold one provider's result into the aggregate: its models on success, its
    ///     <c>"provider: reason"</c> line on failure. A failed provider never
    ///     cancels the fan-out — a missing local provider is expected, and the
    ///     tolerance is what the caller gets when at least one provider answered.
    /// </summary>
    private static void Collect(
        Result<IReadOnlyList<ModelInfo>> batch,
        ProviderId providerId,
        List<ModelInfo> models,
        ref List<string>? errors)
    {
        if (batch.IsFailure)
        {
            errors ??= new List<string>();
            errors.Add($"{providerId}: {batch.Error}");
            return;
        }

        var value = batch.Value;
        for (int i = 0; i < value.Count; i++)
        {
            models.Add(value[i]);
        }
    }

    /// <summary>
    ///     A non-empty description of <paramref name="ex" />. Both catch blocks above
    ///     hand this to <c>Result.Failure</c>, and that call THROWS on a null or
    ///     empty message — an exception thrown from a catch block, turning a dead
    ///     provider into a dead fan-out. <see cref="Exception.Message" /> is
    ///     contractually non-null but not contractually non-empty, so the fallback
    ///     stays.
    /// </summary>
    private static string Describe(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;

    /// <inheritdoc />
    public void Register(ProviderId providerId, Func<ILlmClient> factory)
    {
        // #2574: a duplicate id used to be silently overwritten (last writer
        // wins), so a plugin could replace the client behind an existing user
        // choice without anyone noticing. Fail fast instead. Callers that can
        // recover from a conflict use TryRegister, which reports it as a Result.
        var result = TryRegister(providerId, factory);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }
    }

    /// <summary>
    ///     Atomically register a provider, reporting a duplicate id as a
    ///     failure instead of replacing the existing client (#2574).
    /// </summary>
    /// <param name="providerId">The provider id to register.</param>
    /// <param name="factory">Factory invoked the first time the provider is needed.</param>
    /// <returns>Success on registration, or a failure naming the duplicate id.</returns>
    public Result TryRegister(ProviderId providerId, Func<ILlmClient> factory)
    {
        var lazy = new Lazy<ILlmClient>(() => factory(), LazyThreadSafetyMode.ExecutionAndPublication);
        if (!_clients.TryAdd(providerId, lazy))
        {
            return Result.Failure($"Provider '{providerId}' is already registered.");
        }

        _catalogCache.TryRemove(providerId, out _);
        InvalidateFrozenSnapshot();
        return Result.Success();
    }

    /// <inheritdoc />
    public Result Unregister(ProviderId providerId)
    {
        if (_clients.TryRemove(providerId, out _))
        {
            _catalogCache.TryRemove(providerId, out _);
            InvalidateFrozenSnapshot();
            return Result.Success();
        }

        return Result.Failure($"Provider '{providerId}' is not registered.");
    }

    /// <summary>
    ///     Invalidate the model cache for a specific provider. The next call to
    ///     <see cref="GetAllModelsAsync" /> or <see cref="GetModelsCachedAsync" />
    ///     will re-fetch the model list from the provider (#1108: one shared
    ///     TTL cache serves both readers, so one invalidation covers both).
    /// </summary>
    /// <param name="providerId">The provider whose model cache to invalidate.</param>
    public void InvalidateModelCache(ProviderId providerId)
    {
        _catalogCache.TryRemove(providerId, out _);
    }

    /// <summary>
    ///     Freeze the current provider set for fast lock-free lookups.
    ///     Call this after all providers are registered at startup.
    /// </summary>
    public void Freeze()
    {
        // Atomic publish: readers observe either the prior snapshot or the new
        // one — never a half-built dictionary. Volatile write has release
        // semantics, so the frozen dictionary is fully visible before the
        // reference is published.
        _frozenClients = _clients.ToFrozenDictionary();
    }

    private void InvalidateFrozenSnapshot()
    {
        // Lock-free invalidation — see ToolRegistry.InvalidateFrozenSnapshot
        // for the full rationale. Concurrent GetClient readers may observe the
        // stale-but-consistent prior snapshot or null (falling through to the
        // ConcurrentDictionary slow path); both outcomes are safe.
        Interlocked.Exchange(ref _frozenClients, null);
    }
}

/// <summary>
///     Builder implementation for <see cref="IProviderRegistryBuilder" />.
/// </summary>
public sealed class ProviderRegistryBuilder : IProviderRegistryBuilder
{
    private readonly IProviderRegistry _registry;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    ///     Construct a builder backed by the supplied registry.
    /// </summary>
    /// <param name="registry">The registry to wrap.</param>
    /// <param name="loggerFactory">Logger factory for provider construction.</param>
    public ProviderRegistryBuilder(IProviderRegistry registry, ILoggerFactory loggerFactory)
    {
        _registry = registry;
        _loggerFactory = loggerFactory;
    }

    /// <inheritdoc />
    // S1133 fires on [Obsolete] asking "remember to remove this deprecated code someday".
    // We will — in v0.6, per the [Obsolete] message. Suppress until then.
#pragma warning disable S1133
    [Obsolete("Use AddProvider(ProviderId, Func<ILlmClient>) or AddProvider(string, Func<ILlmClient>) " +
              "to avoid eager factory invocation. This overload instantiates the client once at " +
              "registration time just to read ProviderId, which defeats the Lazy<ILlmClient> wrapping " +
              "in ProviderRegistry. See Architecture audit v2 §3.4.")]
    public void AddProvider(Func<ILlmClient> factory)
#pragma warning restore S1133
    {
        // Architecture audit v2 §3.4: this overload eagerly invokes the factory
        // once to read ProviderId, as the IProviderRegistryBuilder contract
        // promises. Register a factory returning that already-built instance so
        // the client is constructed exactly once, not again on first resolution.
        //
        // Prefer the explicit-id overloads:
        //   AddProvider(ProviderId providerId, Func<ILlmClient> factory)
        //   AddProvider(string providerId, Func<ILlmClient> factory)
        // which never invoke the factory until a client is actually requested.
        ILlmClient client = factory();
        _registry.Register(client.ProviderId, () => client);
    }

    /// <inheritdoc />
    public void AddProvider(ProviderId providerId, Func<ILlmClient> factory) => _registry.Register(providerId, factory);

    /// <summary>
    ///     Register a provider by its string id. Parses <paramref name="providerId" />
    ///     via <see cref="ProviderId.TryCreate" /> and delegates to
    ///     <see cref="AddProvider(ProviderId, Func{ILlmClient})" />. The factory
    ///     is never invoked at registration time — see §3.4 of the architecture
    ///     audit for the lazy-init rationale.
    /// </summary>
    /// <param name="providerId">The string form of the provider id (e.g. <c>ollama</c>).</param>
    /// <param name="factory">The factory that constructs the <see cref="ILlmClient" /> on first use.</param>
    /// <exception cref="ArgumentException"><paramref name="providerId" /> is not a valid <see cref="ProviderId" />.</exception>
    public void AddProvider(string providerId, Func<ILlmClient> factory)
    {
        var result = ProviderId.TryCreate(providerId);
        if (result.IsFailure) // §4.6-ok: ArgumentException с nameof — контракт API, не поток управления.
        {
            throw new ArgumentException(result.Error, nameof(providerId));
        }

        _registry.Register(result.Value, factory);
    }

    /// <summary>
    ///     Register a provider via a factory interface.
    /// </summary>
    /// <param name="factory">The factory producing the client instance.</param>
    public void AddProvider(IProviderFactory factory)
    {
        var pid = factory.ProviderId;
        _registry.Register(pid, () => factory.CreateClient(_loggerFactory));
    }
}

/// <summary>
///     SG3: BCL <c>[LoggerMessage]</c> delegates for <see cref="ProviderRegistry" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ProviderRegistryLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Provider not registered: {ProviderId}")]
    public static partial void ProviderNotRegistered(ILogger logger, ProviderId providerId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Provider instantiation failed: {ProviderId}: {Error}")]
    public static partial void InstantiationFailed(ILogger logger, ProviderId providerId, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Model fetch timed out for provider: {ProviderId}")]
    public static partial void ModelFetchTimedOut(ILogger logger, Exception ex, ProviderId providerId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Failed to get models for provider: {ProviderId}")]
    public static partial void GetModelsFailed(ILogger logger, Exception ex, ProviderId providerId);
}
