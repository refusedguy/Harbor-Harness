using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Projection;

namespace Harbor.Ui.App.Streaming;

/// <summary>One child tool call recorded on a sub-agent card.</summary>
public sealed class SubAgentToolActivity
{
    public string CallId = string.Empty;
    public string Name = string.Empty;
    public string? Summary;
    public bool IsDone;
    public bool IsError;
    public TimeSpan? Duration;
}

/// <summary>One child sub-agent run recorded on a sub-agent card.</summary>
public sealed class SubAgentEntry
{
    public string SessionId = string.Empty;
    public string Role = "subagent";
    public string Model = string.Empty;
    public DateTimeOffset StartedAt;
    public DateTimeOffset? EndedAt;
    public SessionStatus Status = SessionStatus.Working;
    public int InputTokens;
    public int OutputTokens;
    public int StepInputTokens;
    public int StepOutputTokens;
    public decimal Cost;
    public bool CostKnown = true;
    public readonly List<SubAgentToolActivity> Tools = new();
    public readonly List<string> Transcript = new();
}

/// <summary>
///     Owns the sub-agent feed/activity/entry state: child entries, their last
///     three tool calls, transcript lines, token/cost totals, elapsed clock and
///     the monotonic clock. <see cref="SubAgentCardFeed" /> folds events into
///     this tracker; <see cref="SubAgentCardBlock" /> paints a locked view of it.
/// </summary>
public sealed class SubAgentCardTracker
{
    public const int MaxRecentTools = 3;
    public const int MaxTranscriptLines = 200;

    public object Gate { get; } = new();

    /// <summary>Card-level collapse/selection/transcript state painted by the sub-agent card.</summary>
    public SubAgentCardViewState View { get; } = new();

    private readonly List<SubAgentEntry> _entries = new();
    private DateTimeOffset _now;

    /// <summary>Entries in arrival order. Read under <see cref="Gate" />.</summary>
    public IReadOnlyList<SubAgentEntry> Entries => _entries;

    /// <summary>Latest observed clock for elapsed formatting. Read under <see cref="Gate" />.</summary>
    public DateTimeOffset Now => _now;

    /// <summary>Number of child runs carried by this tracker.</summary>
    public int Count
    {
        get { lock (Gate) return _entries.Count; }
    }

    /// <summary>Number of child runs still working.</summary>
    public int RunningCount
    {
        get
        {
            lock (Gate)
            {
                int count = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status == SessionStatus.Working)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
    }

    /// <summary>Session id when exactly one child is running; null otherwise.</summary>
    public string? SingleRunningSessionId
    {
        get
        {
            lock (Gate)
            {
                string? found = null;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status != SessionStatus.Working)
                        continue;
                    if (found is not null)
                        return null;
                    found = _entries[i].SessionId;
                }

                return found;
            }
        }
    }

    public string? FirstRunningSessionId
    {
        get
        {
            lock (Gate)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Status == SessionStatus.Working)
                        return _entries[i].SessionId;
                }

                return null;
            }
        }
    }

    public bool HasSubAgent(string sessionId)
    {
        lock (Gate)
            return FindEntryLocked(sessionId) is not null;
    }

    public int BudgetBytes
    {
        get
        {
            lock (Gate)
            {
                int size = 128;
                for (int i = 0; i < _entries.Count; i++)
                {
                    SubAgentEntry entry = _entries[i];
                    size += (entry.Role.Length + entry.Model.Length) * 2;
                    for (int t = 0; t < entry.Tools.Count; t++)
                        size += (entry.Tools[t].Name.Length + (entry.Tools[t].Summary?.Length ?? 0)) * 2;
                    for (int l = 0; l < entry.Transcript.Count; l++)
                        size += entry.Transcript[l].Length * 2;
                }

                return size;
            }
        }
    }

    public void Refresh(DateTimeOffset now)
    {
        lock (Gate)
        {
            if (_entries.Count == 0 || now > _now)
                _now = now;
        }
    }

    public void StartSubAgent(
        string sessionId,
        string role,
        string model,
        DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            SubAgentEntry? existing = FindEntryLocked(sessionId);
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(role))
                    existing.Role = role;
                if (!string.IsNullOrWhiteSpace(model))
                    existing.Model = model;
                if (existing.Status != SessionStatus.Working)
                {
                    existing.Status = SessionStatus.Working;
                    existing.EndedAt = null;
                }

                if (timestamp > _now)
                    _now = timestamp;
                return;
            }

            _entries.Add(new SubAgentEntry
            {
                SessionId = sessionId,
                Role = string.IsNullOrWhiteSpace(role) ? "subagent" : role,
                Model = model,
                StartedAt = timestamp,
                Status = SessionStatus.Working
            });
            if (_entries.Count == 1)
            {
                _now = timestamp;
            }
            else if (timestamp > _now)
            {
                _now = timestamp;
            }
        }
    }

    public void UpdateSubAgentStatus(string sessionId, SessionStatus status, DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Status = status;
            if (status is SessionStatus.Done or SessionStatus.Error or SessionStatus.Aborted)
            {
                entry.EndedAt = timestamp < entry.StartedAt ? entry.StartedAt : timestamp;
            }
            else
            {
                entry.EndedAt = null;
            }

            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void CompleteSubAgent(string sessionId, SessionStatus status, DateTimeOffset? at = null)
    {
        UpdateSubAgentStatus(sessionId, status, at);
    }

    public void NoteToolStart(
        string sessionId,
        string toolName,
        string? summary = null,
        string? callId = null,
        DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            string id = callId ?? string.Empty;
            if (id.Length > 0)
            {
                for (int i = 0; i < entry.Tools.Count; i++)
                {
                    if (string.Equals(entry.Tools[i].CallId, id, StringComparison.Ordinal))
                    {
                        entry.Tools[i].Name = toolName;
                        entry.Tools[i].Summary = summary;
                        return;
                    }
                }
            }

            entry.Tools.Add(new SubAgentToolActivity
            {
                CallId = id,
                Name = toolName,
                Summary = summary
            });
            while (entry.Tools.Count > MaxRecentTools)
                entry.Tools.RemoveAt(0);
            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void NoteToolEnd(
        string sessionId,
        string? callId,
        bool isError,
        TimeSpan? duration = null,
        DateTimeOffset? at = null)
    {
        DateTimeOffset timestamp = at ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null || entry.Tools.Count == 0)
                return;
            SubAgentToolActivity? target = null;
            if (!string.IsNullOrEmpty(callId))
            {
                for (int i = entry.Tools.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(entry.Tools[i].CallId, callId, StringComparison.Ordinal))
                    {
                        target = entry.Tools[i];
                        break;
                    }
                }
            }

            if (target is null)
            {
                for (int i = entry.Tools.Count - 1; i >= 0; i--)
                {
                    if (!entry.Tools[i].IsDone)
                    {
                        target = entry.Tools[i];
                        break;
                    }
                }
            }

            target ??= entry.Tools[^1];
            target.IsDone = true;
            target.IsError = isError;
            target.Duration = duration;
            if (timestamp > _now)
                _now = timestamp;
        }
    }

    public void UpdateUsage(
        string sessionId,
        int inputTokens,
        int outputTokens,
        decimal? costUsd = null,
        bool costKnown = true)
    {
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.InputTokens = Math.Max(entry.InputTokens, Math.Max(0, inputTokens));
            entry.OutputTokens = Math.Max(entry.OutputTokens, Math.Max(0, outputTokens));
            if (costUsd is { } cost)
                entry.Cost = Math.Max(entry.Cost, cost);
            entry.CostKnown = costKnown;
        }
    }

    /// <summary>Accumulates one provider step's usage for a child session so
    /// the header total spans every step and cannot shrink when a later
    /// cumulative snapshot is smaller.</summary>
    public void AddStepUsage(string sessionId, int inputTokens, int outputTokens)
    {
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.StepInputTokens = SaturatingAdd(entry.StepInputTokens, inputTokens);
            entry.StepOutputTokens = SaturatingAdd(entry.StepOutputTokens, outputTokens);
            entry.InputTokens = Math.Max(entry.InputTokens, entry.StepInputTokens);
            entry.OutputTokens = Math.Max(entry.OutputTokens, entry.StepOutputTokens);
        }
    }

    public void UpdateStats(string sessionId, SessionMetadata metadata)
    {
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.InputTokens = Math.Max(entry.InputTokens, Math.Max(0, metadata.TokensInput));
            entry.OutputTokens = Math.Max(entry.OutputTokens, Math.Max(0, metadata.TokensOutput));
            if (metadata.IsCostKnown)
            {
                entry.Cost = Math.Max(entry.Cost, metadata.Cost);
                entry.CostKnown = true;
            }
            else
            {
                entry.CostKnown = false;
            }
        }
    }

    private static int SaturatingAdd(int left, int right)
    {
        if (right <= 0)
            return left;
        long sum = (long)left + right;
        return sum >= int.MaxValue ? int.MaxValue : (int)sum;
    }

    public void AppendTranscriptLine(string sessionId, string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        string single = PanelText.SingleLine(line);
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Transcript.Add(single);
            while (entry.Transcript.Count > MaxTranscriptLines)
                entry.Transcript.RemoveAt(0);
        }
    }

    public void SetTranscript(string sessionId, IReadOnlyList<string> lines)
    {
        Ensure.NotNull(lines);
        lock (Gate)
        {
            SubAgentEntry? entry = FindEntryLocked(sessionId);
            if (entry is null)
                return;
            entry.Transcript.Clear();
            for (int i = 0; i < lines.Count && entry.Transcript.Count < MaxTranscriptLines; i++)
            {
                string single = PanelText.SingleLine(lines[i]).Trim();
                if (single.Length > 0)
                    entry.Transcript.Add(single);
            }
        }
    }

    public SubAgentEntry? FindEntry(string? sessionId)
    {
        lock (Gate)
            return FindEntryLocked(sessionId);
    }

    private SubAgentEntry? FindEntryLocked(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
            return null;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].SessionId, sessionId, StringComparison.Ordinal))
                return _entries[i];
        }

        return null;
    }
}
