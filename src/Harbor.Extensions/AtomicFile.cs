namespace Harbor.Abstractions.Extensions;

/// <summary>
///     Temp-write-then-rename helpers shared by file stores (ci audit). Callers keep their
///     own failure wording and overwrite policy; this type owns temp naming,
///     move and best-effort cleanup of an uncommitted temp.
/// </summary>
public static class AtomicFile
{
    private const int BufferSize = 64 * 1024;

    /// <summary>Predictable <c>path + ".tmp"</c>, or a GUID sibling when <paramref name="uniqueTemp" /> is set.</summary>
    public static string TempPath(string path, bool uniqueTemp = false) =>
        uniqueTemp
            ? Path.Combine(
                Path.GetDirectoryName(path) ?? Path.GetTempPath(),
                $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp")
            : path + ".tmp";

    public static string WriteTemp(string path, ReadOnlySpan<byte> bytes, bool uniqueTemp = false)
    {
        string tempPath = TempPath(path, uniqueTemp);
        try
        {
            using var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize);
            stream.Write(bytes);
            return tempPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void Commit(string tempPath, string path, bool overwrite)
    {
        try
        {
            File.Move(tempPath, path, overwrite);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes, bool overwrite = true, bool uniqueTemp = false) =>
        Commit(WriteTemp(path, bytes, uniqueTemp), path, overwrite);

    public static void WriteAllText(string path, string contents, bool overwrite = true, bool uniqueTemp = false)
    {
        string tempPath = TempPath(path, uniqueTemp);
        try
        {
            File.WriteAllText(tempPath, contents);
            Commit(tempPath, path, overwrite);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static async Task WriteAllBytesAsync(
        string path, byte[] bytes, CancellationToken cancellationToken = default,
        bool overwrite = true, bool uniqueTemp = false)
    {
        string tempPath = TempPath(path, uniqueTemp);
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void Write(string path, Action<Stream> write, bool overwrite = true, bool uniqueTemp = false)
    {
        string tempPath = TempPath(path, uniqueTemp);
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
                write(stream);
            File.Move(tempPath, path, overwrite);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static async Task WriteAsync(
        string path, Func<Stream, CancellationToken, Task<bool>> write,
        CancellationToken cancellationToken = default, bool overwrite = true, bool uniqueTemp = false)
    {
        string tempPath = TempPath(path, uniqueTemp);
        try
        {
            bool commit = false;
            await using (var stream = new FileStream(
                             tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             BufferSize, FileOptions.Asynchronous))
            {
                commit = await write(stream, cancellationToken).ConfigureAwait(false);
            }

            if (commit)
                File.Move(tempPath, path, overwrite);
            else
                TryDelete(tempPath);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex;
        }
    }
}
