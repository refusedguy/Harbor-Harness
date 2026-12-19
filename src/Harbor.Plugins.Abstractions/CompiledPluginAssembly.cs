using System.Reflection;
namespace Harbor.Plugins.Abstractions;
/// <summary>
///     A successfully-compiled plugin assembly, plus the metadata needed by downstream
///     layers (instantiation, caching, logging).
/// </summary>
/// <param name="Assembly">The loaded <see cref="Assembly" />.</param>
/// <param name="SourceHash">
///     SHA-256 hex hash of the source text the assembly was compiled from. Used as the
///     cache key.
/// </param>
/// <param name="SourcePath">
///     Source identity (filesystem path, resource name, or synthetic id) — used for
///     diagnostics only.
/// </param>
/// <param name="AssemblyBytes">
///     Raw PE image of the compiled assembly, when available. Used by
///     <see cref="CachingCompiler" /> to persist to disk. May be <see langword="null" />
///     when the assembly was loaded from a path rather than from bytes (e.g. cache hit).
/// </param>
/// <param name="FromCache">
    ///     <see langword="true" /> if the assembly was loaded from the on-disk cache rather
    ///     than freshly compiled this run. Threads through to
    ///     <see cref="Instantiation.LoadedPlugin.LoadedFromCache" />.
    /// </param>
    /// <param name="DeclaredCapabilities">
///     Capabilities declared in the plugin's manifest (fail-closed empty set when
///     absent). Used by the sandbox ALC and the execution guard.
/// </param>
/// <param name="Manifest">
///     The manifest the plugin shipped next to its source, or <c>null</c> when the
///     plugin ships none (#1739). It travels with the assembly so the registration
///     layer can check the declaration against the code it describes.
/// </param>
/// <param name="LoadHandle">
///     Disposable handle for the collectible load context that owns
///     <see cref="Assembly" />, or <c>null</c> when the assembly was not loaded
///     into a collectible context (e.g. an injected loader). Threaded through
///     <see cref="Instantiation.LoadedPlugin" /> so the host can unload it after
///     the plugin run stops and its registrations are taken back (#HC-39).
/// </param>
public sealed record CompiledPluginAssembly(
    Assembly Assembly,
    string SourceHash,
    string SourcePath,
    byte[]? AssemblyBytes = null,
    bool FromCache = false,
    IReadOnlySet<PluginCapability>? DeclaredCapabilities = null,
    PluginManifest? Manifest = null,
    IDisposable? LoadHandle = null);
