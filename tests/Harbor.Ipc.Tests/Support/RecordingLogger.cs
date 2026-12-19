using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>Logger that records messages and the exception object for detail checks.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly Lock _lock = new();
    private readonly List<(LogLevel Level, string Message, Exception? Exception)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries
    {
        get
        {
            lock (_lock) return [.. _entries];
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_lock)
        {
            _entries.Add((logLevel, formatter(state, exception), exception));
        }
    }

    public bool HasExceptionContaining(string fragment)
    {
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.Exception?.ToString().Contains(fragment, StringComparison.Ordinal) == true)
                    return true;
            }
            return false;
        }
    }
}
