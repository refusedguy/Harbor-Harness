using System.Text;

namespace Harbor.App.Cli.Repl;

/// <summary>
/// Lightweight polling watcher for <c>~/.harbor/mascots/*.json</c>. A
/// fingerprint over file names, sizes and mtimes detects create/edit/delete
/// without FileSystemWatcher; <c>Poll()</c> is public for deterministic tests.
/// </summary>
internal sealed class MascotDirectoryWatcher : IDisposable
{
    /// <summary>Poll interval (750 ms; imperceptible for a mascot hot reload).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(750);

    private readonly string _directory;
    private readonly string? _extraFile;
    private readonly Action _onChanged;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private string _fingerprint;

    public MascotDirectoryWatcher(string directory, Action onChanged, string? extraFile = null)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _extraFile = extraFile;
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        _fingerprint = SnapshotWithExtra(_directory, _extraFile);
        _timer = new Timer(_ => Poll(), null, Interval, Interval);
    }

    /// <summary>One poll cycle; invokes the callback once per changed fingerprint.</summary>
    public void Poll()
    {
        bool changed;
        lock (_gate)
        {
            string next = SnapshotWithExtra(_directory, _extraFile);
            changed = !string.Equals(next, _fingerprint, StringComparison.Ordinal);
            if (changed)
            {
                _fingerprint = next;
            }
        }

        if (changed)
        {
            try
            {
                _onChanged();
            }
            catch (IOException)
            {
                // Watcher callbacks are best effort; the next poll retries.
            }
            catch (UnauthorizedAccessException)
            {
                // Same: an unwritable mascot home must not crash the REPL.
            }
        }
    }

    /// <summary>Deterministic fingerprint for a mascot pack directory.</summary>
    internal static string Snapshot(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
                return string.Empty;

            string[] files = Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.Ordinal);
            var builder = new StringBuilder(files.Length * 32);
            for (int i = 0; i < files.Length; i++)
            {
                var info = new FileInfo(files[i]);
                if (!info.Exists)
                    continue;
                builder.Append(info.Name)
                    .Append('|')
                    .Append(info.Length)
                    .Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks)
                    .Append('\n');
            }
            return builder.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private static string SnapshotWithExtra(string directory, string? extraFile)
    {
        string snapshot = Snapshot(directory);
        if (string.IsNullOrWhiteSpace(extraFile))
        {
            return snapshot;
        }

        try
        {
            var info = new FileInfo(extraFile);
            if (!info.Exists)
            {
                return snapshot + "\nconfig|missing";
            }

            return snapshot + "\nconfig|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return snapshot;
        }
    }

    public void Dispose() => _timer.Dispose();
}
