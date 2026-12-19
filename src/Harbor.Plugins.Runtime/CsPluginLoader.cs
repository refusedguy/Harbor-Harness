using Harbor.Plugins.Abstractions;
using Harbor.Plugins.Compilation;
using Harbor.Plugins.Hosting;
using Harbor.Plugins.Instantiation;
using Harbor.Plugins.Registration;
using Harbor.Plugins.Storage;
using Microsoft.Extensions.Logging;
namespace Harbor.Plugins.Runtime;
/// <summary>
///     <b>Obsolete facade.</b> Thin wrapper around <see cref="PluginHost" /> that
///     preserves the original <c>CsPluginLoader</c> API for one release while callers
///     migrate to the layered architecture.
/// </summary>
/// <remarks>
///     <para>
///         The original <c>CsPluginLoader</c> mixed 7+ responsibilities (discovery,
///         hashing, caching, Roslyn compilation, reflection instantiation,
///         initialization, registration). The runtime is now split into five layers:
///         <see cref="Storage" /> → <see cref="Compilation" /> →
///         <see cref="Instantiation" /> → <see cref="Registration" /> →
///         <see cref="Hosting" />. New code should depend on the layer interfaces directly
///         and compose them via <see cref="PluginHostBuilder" />.
///     </para>
///     <para>
///         This facade exists solely to keep the existing <c>Harbor.App.Cli</c> HostBuilder
///         and the existing test suite running without changes. It will be removed in
///         v0.5.
///     </para>
/// </remarks>
// S1133 fires on [Obsolete] asking "remember to remove this deprecated code someday".
// We will — in v0.5, per the [Obsolete] message. Suppress until then.
#pragma warning disable S1133
[Obsolete("Use PluginHostBuilder / PluginHost directly. Will be removed in v0.5.")]
public sealed class CsPluginLoader
#pragma warning restore S1133
{
    private const string PluginsSubDir = "plugins";
    private const string CacheSubDir = "cache";
    private readonly string _cacheDir;
    private readonly string _globalPluginsDir;

    private readonly IPluginLoadHost _host;
    private readonly ILogger<CsPluginLoader> _logger;
    private readonly string _projectPluginsDir;
    private readonly PluginAssemblyReferences _references;
    private readonly object _loadedHostLock = new();
    private PluginHost? _loadedHost;

    /// <summary>
    ///     Construct a new legacy loader. Same parameter shape as the original v0.4 API
    ///     — internally builds a <see cref="PluginHost" /> and delegates to it.
    /// </summary>
    public CsPluginLoader(
        IPluginLoadHost host,
        ILogger<CsPluginLoader> logger,
        string? harborDir = null,
        string? projectDir = null,
        PluginAssemblyReferences? references = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        string home = harborDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".harbor");
        _globalPluginsDir = Path.Combine(home, PluginsSubDir);
        _cacheDir = Path.Combine(_globalPluginsDir, CacheSubDir);

        string project = projectDir ?? Directory.GetCurrentDirectory();
        _projectPluginsDir = Path.Combine(project, ".harbor", PluginsSubDir);

        _references = references ?? new PluginAssemblyReferences(
            _host.LoggerFactory.CreateLogger<PluginAssemblyReferences>());
    }

    /// <summary>
    ///     Discover all CS-source plugins in the configured directories. Reads each file
    ///     from disk and wraps it in a <see cref="PluginScript" /> (path, source, hash).
    /// </summary>
    public async Task<IReadOnlyList<PluginScript>> DiscoverScriptsAsync(CancellationToken ct = default)
    {
        var source = new FileSystemPluginSource(
            new[] { _globalPluginsDir, _projectPluginsDir },
            _host.LoggerFactory.CreateLogger<FileSystemPluginSource>());
        var scripts = new List<PluginScript>();
        await foreach (var s in source.GetScriptsAsync(ct).ConfigureAwait(false))
            scripts.Add(s);
        return scripts;
    }

    /// <summary>
    ///     Discover and load all CS-source plugins. Each plugin that fails to compile or
    ///     initialize is logged and skipped — the operation as a whole succeeds as long
    ///     as the discovery step itself succeeded.
    /// </summary>
    public async Task<Result<IReadOnlyList<CompiledPlugin>>> DiscoverAndLoadAsync(CancellationToken ct = default)
    {
        await StopPreviousHostAsync(ct).ConfigureAwait(false);
        var host = BuildPluginHost();
        var result = await host.LoadAllAsync(_host, ct).ConfigureAwait(false);
        if (result.IsFailure)
            return result.ConvertFailure<IReadOnlyList<CompiledPlugin>>();

        RememberLoadedHost(host, result.Value);
        var compiled = new List<CompiledPlugin>(result.Value.Count);
        foreach (var lp in result.Value)
        {
            compiled.Add(new CompiledPlugin(
                lp.Instance,
                lp.Name,
                lp.Version,
                lp.SourcePath,
                lp.SourceHash,
                lp.LoadedFromCache));
        }
        return Result.Success<IReadOnlyList<CompiledPlugin>>(compiled);
    }

    /// <summary>
    ///     Compile (or load from cache) and register a single CS-source plugin.
    /// </summary>
    public async Task<Result<CompiledPlugin>> CompileAndLoadAsync(PluginScript script, CancellationToken ct = default)
    {
        if (script is null)
            throw new ArgumentNullException(nameof(script));

        await StopPreviousHostAsync(ct).ConfigureAwait(false);
        var inMemory = new InMemoryPluginSource();
        inMemory.Add(script);

        // For the single-script API, use ContinueOnError=false so the underlying
        // compile error propagates to the caller (matches v0.4 behavior where
        // CompileAndLoadAsync returned the actual Roslyn diagnostics).
        var host = new PluginHostBuilder()
            .WithSource(inMemory)
            .WithCompiler(new CachingCompiler(
                new RoslynPluginCompiler(_references),
                _cacheDir,
                _host.LoggerFactory.CreateLogger<CachingCompiler>()))
            .WithInstantiator(new ReflectionPluginInstantiator())
            .WithRegistrar(new SafePluginRegistrar(
                new PluginRegistrar(_globalPluginsDir, _host.LoggerFactory.CreateLogger<PluginRegistrar>(), _host.LoggerFactory),
                _logger))
            .WithOptions(o =>
            {
                o.PluginRoot = _globalPluginsDir;
                o.ContinueOnError = false;
                // #1739: the host refuses a plugin whose manifest asks for a
                // newer Harbor BEFORE it compiles it, and that check needs the
                // running version. The host does not read it from anywhere
                // itself — the composition root injects it.
                o.HarborVersion = PluginLifecycle.CurrentHarborVersion;
            })
            .Build(_host.LoggerFactory.CreateLogger<PluginHost>());

        var result = await host.LoadAllAsync(_host, ct).ConfigureAwait(false);
        if (result.IsFailure)
            return result.ConvertFailure<CompiledPlugin>();

        if (result.Value.Count == 0)
            return Result.Failure<CompiledPlugin>($"No plugins loaded from '{script.Path}'.");

        RememberLoadedHost(host, result.Value);

        // For backwards-compat with single-plugin files, return the first one.
        var lp = result.Value[0];
        return Result.Success(new CompiledPlugin(
            lp.Instance,
            lp.Name,
            lp.Version,
            lp.SourcePath,
            lp.SourceHash,
            lp.LoadedFromCache));
    }

    /// <summary>
    ///     Compile (or load from cache) and register ALL IPlugin implementations in a single
    ///     .cs file.
    /// </summary>
    public async Task<Result<IReadOnlyList<CompiledPlugin>>> CompileAndLoadAllAsync(PluginScript script, CancellationToken ct = default)
    {
        if (script is null)
            throw new ArgumentNullException(nameof(script));

        await StopPreviousHostAsync(ct).ConfigureAwait(false);
        var inMemory = new InMemoryPluginSource();
        inMemory.Add(script);

        var host = new PluginHostBuilder()
            .WithSource(inMemory)
            .WithCompiler(new CachingCompiler(
                new RoslynPluginCompiler(_references),
                _cacheDir,
                _host.LoggerFactory.CreateLogger<CachingCompiler>()))
            .WithInstantiator(new ReflectionPluginInstantiator())
            .WithRegistrar(new SafePluginRegistrar(
                new PluginRegistrar(_globalPluginsDir, _host.LoggerFactory.CreateLogger<PluginRegistrar>(), _host.LoggerFactory),
                _logger))
            .WithOptions(o =>
            {
                o.PluginRoot = _globalPluginsDir;
                // #1739: the running version, for the host's early manifest check.
                o.HarborVersion = PluginLifecycle.CurrentHarborVersion;
            })
            .Build(_host.LoggerFactory.CreateLogger<PluginHost>());

        var result = await host.LoadAllAsync(_host, ct).ConfigureAwait(false);
        if (result.IsFailure)
            return result.ConvertFailure<IReadOnlyList<CompiledPlugin>>();

        RememberLoadedHost(host, result.Value);
        var compiled = new List<CompiledPlugin>(result.Value.Count);
        foreach (var lp in result.Value)
        {
            compiled.Add(new CompiledPlugin(
                lp.Instance,
                lp.Name,
                lp.Version,
                lp.SourcePath,
                lp.SourceHash,
                lp.LoadedFromCache));
        }
        return Result.Success<IReadOnlyList<CompiledPlugin>>(compiled);
    }

    /// <summary>
    ///     Retire the host from the previous load in this obsolete facade: stop its
    ///     runs (registrations taken back, shutdown completed, collectible contexts
    ///     unloaded) before a reload replaces them.
    /// </summary>
    private async Task StopPreviousHostAsync(CancellationToken ct)
    {
        PluginHost? previous;
        lock (_loadedHostLock)
        {
            previous = _loadedHost;
            _loadedHost = null;
        }

        if (previous is null)
            return;

        Result stopped = await previous.StopAllAsync(ct).ConfigureAwait(false);
        if (stopped.IsFailure)
        {
            _logger.LogWarning(
                "Failed to unload a previously loaded plugin run: {Error}",
                stopped.Error);
        }
    }

    private void RememberLoadedHost(PluginHost host, IReadOnlyList<LoadedPlugin> active)
    {
        if (active.Count == 0)
            return;

        lock (_loadedHostLock)
        {
            _loadedHost = host;
        }
    }

    private PluginHost BuildPluginHost()
    {
        var source = new FileSystemPluginSource(
            new[] { _globalPluginsDir, _projectPluginsDir },
            _host.LoggerFactory.CreateLogger<FileSystemPluginSource>());
        var compiler = new CachingCompiler(
            new RoslynPluginCompiler(_references),
            _cacheDir,
            _host.LoggerFactory.CreateLogger<CachingCompiler>());
        var instantiator = new ReflectionPluginInstantiator();
        var registrar = new SafePluginRegistrar(
            new PluginRegistrar(_globalPluginsDir, _host.LoggerFactory.CreateLogger<PluginRegistrar>(), _host.LoggerFactory),
            _logger);

        return new PluginHostBuilder()
            .WithSource(source)
            .WithCompiler(compiler)
            .WithInstantiator(instantiator)
            .WithRegistrar(registrar)
            .WithOptions(o =>
            {
                o.PluginRoot = _globalPluginsDir;
                // #1739: the running version, for the host's early manifest check.
                o.HarborVersion = PluginLifecycle.CurrentHarborVersion;
            })
            .Build(_host.LoggerFactory.CreateLogger<PluginHost>());
    }
}
