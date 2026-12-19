// ConfigFilePersistence.cs — shared file persistence for the JSON config stores
// that share config.json (HarborConfig via JsonConfigStore, CommonConfig via
// JsonCommonConfigStore). One path-keyed lock serializes both stores, writes
// go through a sibling temp file plus atomic overwrite-move, and the merge
// helper keeps keys owned by the other schema.
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Harbor.Application.Configuration;

/// <summary>
///     Shared persistence helpers for JSON config stores over the same file.
/// </summary>
public static class ConfigFilePersistence
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(PathComparer());

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    ///     Returns the process-wide lock for <paramref name="path" />. Both config
    ///     stores sharing a file must use the same lock so their read-modify-write
    ///     saves serialize.
    /// </summary>
    /// <param name="path">The config file path (normalized to a full path).</param>
    public static SemaphoreSlim GetPathLock(string path) =>
        PathLocks.GetOrAdd(NormalizePathKey(path), static _ => new SemaphoreSlim(1, 1));

    /// <summary>True when both paths normalize to the same lock key.</summary>
    /// <param name="left">First path.</param>
    /// <param name="right">Second path.</param>
    public static bool AreSamePath(string left, string right) =>
        string.Equals(NormalizePathKey(left), NormalizePathKey(right), PathComparer());

    /// <summary>Creates the target directory when it is missing.</summary>
    /// <param name="path">The config file path.</param>
    public static void EnsureDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <summary>
    ///     Writes <paramref name="content" /> to a sibling temp file and atomically
    ///     replaces <paramref name="path" />. A crash mid-write leaves the previous
    ///     file intact; the temp file is removed when the write or move fails.
    /// </summary>
    /// <param name="path">The final config file path.</param>
    /// <param name="content">The complete file content.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task WriteAtomicAsync(string path, string content, CancellationToken ct = default)
    {
        EnsureDirectory(path);
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, ct).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    /// <summary>
    ///     Serializes <paramref name="config" /> and keeps every key from
    ///     <paramref name="existingJson" /> that the config type does not own.
    /// </summary>
    /// <param name="existingJson">The current file text, or empty when absent.</param>
    /// <param name="config">The config record being saved.</param>
    /// <param name="typeInfo">Source-generated metadata for the config type.</param>
    /// <param name="indented">Whether to write indented JSON.</param>
    /// <param name="removeOmittedOwnProperties">
    ///     When true, existing keys declared by the config type are dropped unless
    ///     present in the serialized config. This lets a config whose serializer
    ///     omits default values clear a stale non-default key on disk instead of
    ///     mistaking it for a foreign key.
    /// </param>
    /// <typeparam name="TConfig">The config record type.</typeparam>
    public static string SerializeMergedWithExisting<TConfig>(
        string existingJson,
        TConfig config,
        JsonTypeInfo<TConfig> typeInfo,
        bool indented,
        bool removeOmittedOwnProperties = false)
        where TConfig : class
    {
        using var existingDoc = JsonDocument.Parse(string.IsNullOrEmpty(existingJson) ? "{}" : existingJson);
        using var memStream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memStream, new JsonWriterOptions { Indented = indented }))
        {
            writer.WriteStartObject();

            byte[] ownJson = JsonSerializer.SerializeToUtf8Bytes(config, typeInfo);
            using var ownDoc = JsonDocument.Parse(ownJson);
            foreach (JsonProperty prop in ownDoc.RootElement.EnumerateObject())
            {
                prop.WriteTo(writer);
            }

            HashSet<string>? ownedNames = null;
            if (removeOmittedOwnProperties)
            {
                ownedNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonPropertyInfo property in typeInfo.Properties)
                {
                    ownedNames.Add(property.Name);
                }
            }

            foreach (JsonProperty prop in existingDoc.RootElement.EnumerateObject())
            {
                if (ownDoc.RootElement.TryGetProperty(prop.Name, out _))
                {
                    continue;
                }
                if (ownedNames is not null && ownedNames.Contains(prop.Name))
                {
                    continue;
                }
                prop.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(memStream.ToArray());
    }

    private static string NormalizePathKey(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
        catch (NotSupportedException)
        {
            return path;
        }
        catch (PathTooLongException)
        {
            return path;
        }
    }
}
