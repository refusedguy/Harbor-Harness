// RewindJournal.cs — append-only journal of recorded file pre-images for #2659/#3108.
//
// The write-tool decorator captures a pre-image blob before each write; this
// journal records which workspace-relative path that blob belongs to and the
// post-write baseline needed by the origin guard. One JSON object per line is
// appended, so concurrent writers never rewrite each other's entries. The read
// side keeps the first pre-image and the latest baseline for each path.

namespace Harbor.Storage.Jsonl;

/// <summary>
///     Append-only JSONL journal stored under one session's rewind directory.
///     Each record maps a workspace-relative path to its pre-image blob hash
///     (null for a tombstone) and the latest post-write origin snapshot.
/// </summary>
public sealed class RewindJournal
{
    private const string JournalFileName = "journal.jsonl";
    private static readonly Lock JournalLock = new();
    private readonly string _directory;
    private readonly string _path;

    /// <summary>Creates a journal rooted at the given session rewind directory.</summary>
    public RewindJournal(string sessionRewindDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionRewindDirectory);
        _directory = sessionRewindDirectory;
        _path = System.IO.Path.Combine(_directory, JournalFileName);
    }

    /// <summary>Absolute path of the journal file.</summary>
    public string Path => _path;

    /// <summary>Appends one recorded path entry. The caller owns lock-free retries.</summary>
    public void Record(FileRewindEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("path", entry.Path);
            if (entry.PreImageBlobHash is null)
                writer.WriteNull("preImageBlobHash");
            else
                writer.WriteString("preImageBlobHash", entry.PreImageBlobHash);
            writer.WriteStartObject("baseline");
            writer.WriteNumber("size", entry.Baseline.Size);
            writer.WriteNumber("mode", entry.Baseline.Mode);
            writer.WriteNumber("lastWriteTimeUtcTicks", entry.Baseline.LastWriteTimeUtcTicks);
            writer.WriteString("contentHash", entry.Baseline.ContentHash);
            writer.WriteEndObject();
            writer.WriteNumber("version", entry.Version);
            writer.WriteEndObject();
        }
        buffer.WriteByte((byte)'\n');

        lock (JournalLock)
        {
            Directory.CreateDirectory(_directory);
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            buffer.Position = 0;
            buffer.CopyTo(stream);
        }
    }

    /// <summary>
    ///     Reads the journal and folds it to one entry per path: the first
    ///     recorded pre-image wins, while the last baseline is kept so an
    ///     origin check sees the agent's latest write.
    /// </summary>
    public Result<IReadOnlyList<FileRewindEntry>> Read()
    {
        lock (JournalLock)
        {
            if (!File.Exists(_path))
                return Result.Success<IReadOnlyList<FileRewindEntry>>(Array.Empty<FileRewindEntry>());

            var byPath = new Dictionary<string, FileRewindEntry>(StringComparer.Ordinal);
            int lineNumber = 0;
            try
            {
                foreach (string line in File.ReadLines(_path))
                {
                    lineNumber++;
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object
                        || !root.TryGetProperty("path", out JsonElement pathElement)
                        || pathElement.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(pathElement.GetString()))
                    {
                        return Result.Failure<IReadOnlyList<FileRewindEntry>>(
                            $"Rewind journal '{_path}' line {lineNumber} has no path.");
                    }

                    string path = pathElement.GetString()!;
                    string? preImageHash = null;
                    if (root.TryGetProperty("preImageBlobHash", out JsonElement hashElement))
                    {
                        if (hashElement.ValueKind == JsonValueKind.String)
                            preImageHash = hashElement.GetString();
                        else if (hashElement.ValueKind != JsonValueKind.Null)
                            return Result.Failure<IReadOnlyList<FileRewindEntry>>(
                                $"Rewind journal '{_path}' line {lineNumber} has an invalid pre-image hash.");
                    }

                    if (!root.TryGetProperty("baseline", out JsonElement baseline)
                        || baseline.ValueKind != JsonValueKind.Object
                        || !baseline.TryGetProperty("size", out JsonElement sizeElement)
                        || !sizeElement.TryGetInt64(out long size)
                        || !baseline.TryGetProperty("mode", out JsonElement modeElement)
                        || !modeElement.TryGetInt32(out int mode)
                        || !baseline.TryGetProperty("lastWriteTimeUtcTicks", out JsonElement ticksElement)
                        || !ticksElement.TryGetInt64(out long ticks)
                        || !baseline.TryGetProperty("contentHash", out JsonElement contentElement)
                        || contentElement.ValueKind != JsonValueKind.String)
                    {
                        return Result.Failure<IReadOnlyList<FileRewindEntry>>(
                            $"Rewind journal '{_path}' line {lineNumber} has an invalid baseline.");
                    }

                    int version = 1;
                    if (root.TryGetProperty("version", out JsonElement versionElement)
                        && versionElement.ValueKind == JsonValueKind.Number
                        && versionElement.TryGetInt32(out int parsedVersion))
                    {
                        version = parsedVersion;
                    }

                    var entry = new FileRewindEntry(
                        path,
                        preImageHash,
                        new FileOriginSnapshot(size, mode, ticks, contentElement.GetString()!),
                        version);
                    if (byPath.TryGetValue(path, out FileRewindEntry? existing))
                    {
                        entry = entry with
                        {
                            PreImageBlobHash = existing.PreImageBlobHash,
                            Version = existing.Version
                        };
                    }

                    byPath[path] = entry;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Result.Failure<IReadOnlyList<FileRewindEntry>>(
                    $"Rewind journal '{_path}' is unreadable: {ex.Message}");
            }

            return Result.Success<IReadOnlyList<FileRewindEntry>>(byPath.Values.ToArray());
        }
    }
}
