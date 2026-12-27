using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Renderer-neutral queued-prompt state: oldest-first waiting prompts plus
///     steering into the active run through <see cref="RunController" />. The
///     renderer owns formatting and draft restoration; this controller owns the
///     queue and the steer call.
/// </summary>
public sealed class QueueController
{
    private readonly RunController _run;
    private readonly Lock _gate = new();
    private readonly List<string> _queued = [];
    private IReadOnlyList<string> _snapshot = Array.Empty<string>();

    /// <summary>Construct over the run controller.</summary>
    public QueueController(RunController run)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
    }

    /// <summary>Number of waiting prompts.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _queued.Count;
            }
        }
    }

    /// <summary>Oldest-first snapshot of waiting prompts.</summary>
    public IReadOnlyList<string> Prompts
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>Queue one busy-time submit; trims and drops empty text.</summary>
    public void Enqueue(string text)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _queued.Add(trimmed);
            _snapshot = _queued.ToArray();
        }
    }

    /// <summary>Take the oldest waiting prompt, if any.</summary>
    public bool TryDequeue(out string text)
    {
        lock (_gate)
        {
            if (_queued.Count == 0)
            {
                text = string.Empty;
                return false;
            }

            text = _queued[0];
            _queued.RemoveAt(0);
            _snapshot = _queued.ToArray();
            return true;
        }
    }

    /// <summary>Drop the queue; returns the newest prompt for draft restore.</summary>
    public bool ClearReturningLast(out string? last)
    {
        lock (_gate)
        {
            if (_queued.Count == 0)
            {
                last = null;
                return false;
            }

            last = _queued[^1];
            _queued.Clear();
            _snapshot = Array.Empty<string>();
            return true;
        }
    }

    /// <summary>Drop every waiting prompt.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _queued.Clear();
            _snapshot = Array.Empty<string>();
        }
    }

    /// <summary>Steer one queued prompt into a running session.</summary>
    public Task<Result> SteerAsync(string sessionId, string text, CancellationToken ct = default) =>
        _run.SteerAsync(sessionId, text, ct);
}
