using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Mascot;

/// <summary>Built-in local quip mode selected in settings.</summary>
public enum MascotQuipMode : byte
{
    Off = 0,
    RuMemes = 1,
    En = 2,
}

/// <summary>Contextual triggers understood by the local quip engine.</summary>
public enum MascotQuipEvent : byte
{
    Welcome = 0,
    Idle = 1,
    Thinking = 2,
    Working = 3,
    Approval = 4,
    Permission = 5,
    Subagents = 6,
    Reconnecting = 7,
    Restored = 8,
    Error = 9,
    Sleep = 10,
    Boop = 11,
    CacheHit = 12,
    LongWait = 13,
    ContextHigh = 14,
    Undo = 15,
    Abort = 16,
    Night = 17,
    ToolRead = 18,
    ToolEdit = 19,
    ToolBash = 20,
    Compacting = 21,
    DealWithIt = 22,
}

/// <summary>
/// 100% local mascot quip engine: phrase selection, per-event and global
/// cooldowns, auto-hide, anti-repeat history and contextual threshold rules.
/// No LLM or network call is made; the clock is injectable for deterministic
/// tests.
/// </summary>
public sealed class MascotQuips
{
    /// <summary>How long a bubble remains visible after it is shown.</summary>
    public const int AutoHideMs = 5_000;

    /// <summary>Global minimum gap between non-boop quips.</summary>
    public const int GlobalCooldownMs = 1_200;

    /// <summary>Default per-event cooldown.</summary>
    public const int EventCooldownMs = 5_000;

    /// <summary>Boop cooldown (click may repeat quicker than other events).</summary>
    public const int BoopCooldownMs = 300;

    /// <summary>Cache hit percentage that arms the cache quip (strictly greater).</summary>
    public const int CacheThresholdPercent = 85;

    /// <summary>Context usage percentage that arms the context quip (strictly greater).</summary>
    public const int ContextThresholdPercent = 80;

    /// <summary>Waiting duration that arms the long-wait quip (strictly greater).</summary>
    public const int LongWaitThresholdMs = 12_000;

    /// <summary>Number of recent phrases remembered per locale/event for anti-repeat.</summary>
    public const int RecentPhraseMemory = 4;

    private const int EventCount = (int)MascotQuipEvent.DealWithIt + 1;

    private static readonly MascotQuips DisabledInstance = new(MascotQuipMode.Off, "auto", MascotPack.BuiltIn, TimeProvider.System);

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> BuiltIn =
        BuildBuiltIn();

    private static readonly IReadOnlyDictionary<MascotCandidateId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>>> CandidateBuiltIn =
        BuildCandidateBuiltIn();

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly long[] _eventLastMs = new long[EventCount];
    private readonly int[] _eventCursor = new int[EventCount];
    private readonly Dictionary<string, List<string>> _recent = new(StringComparer.Ordinal);
    private MascotQuipMode _mode;
    private string _locale;
    private MascotPack _pack;
    private string _currentText = string.Empty;
    private long _visibleFromMs = -1;
    private long _visibleUntilMs = -1;
    private long _globalLastMs = long.MinValue;
    private long _waitingSinceMs = -1;
    private bool _waitFired;
    private long _nightDay = -1;
    private int? _lastCachePercent;
    private int? _lastContextPercent;
    private string _lastToolName = string.Empty;
    private MascotCandidateId? _candidateOverride;

    /// <summary>A disabled engine that renders no quips.</summary>
    public static MascotQuips Disabled => DisabledInstance;

    /// <summary>Creates a local quip engine over the injected clock.</summary>
    public MascotQuips(
        MascotQuipMode mode = MascotQuipMode.Off,
        string locale = "auto",
        MascotPack? pack = null,
        TimeProvider? clock = null)
    {
        _mode = mode;
        _locale = string.IsNullOrWhiteSpace(locale) ? "auto" : locale.Trim().ToLowerInvariant();
        _pack = pack ?? MascotPack.BuiltIn;
        _clock = clock ?? TimeProvider.System;
    }

    internal MascotQuips(
        MascotQuipMode mode,
        string locale,
        MascotPack? pack,
        TimeProvider? clock,
        MascotCandidateId? candidateOverride)
        : this(mode, locale, pack, clock)
    {
        _candidateOverride = candidateOverride;
    }

    private MascotCandidateId ResolveCandidate() => _candidateOverride ?? _pack.ThreeDCandidate;

    private bool IsBuiltInCandidatePack() =>
        _candidateOverride.HasValue
        || _pack.IsBuiltIn
        || _pack.Id is "seal" or "portopus" or "beacon" or "bosun-cat" or "hermit-shell";

    /// <summary>Current quip mode.</summary>
    public MascotQuipMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    /// <summary>Locale preference (<c>auto</c> or a locale tag).</summary>
    public string Locale
    {
        get { lock (_gate) return _locale; }
    }

    /// <summary>Effective locale resolved for the last shown quip.</summary>
    public string Language { get; private set; } = "en";

    /// <summary>Current bubble text, or empty when hidden.</summary>
    public string CurrentText
    {
        get { lock (_gate) return IsVisibleLocked(NowMs()) ? _currentText : string.Empty; }
    }

    /// <summary>True while a quip bubble is visible.</summary>
    public bool IsVisible
    {
        get { lock (_gate) return IsVisibleLocked(NowMs()); }
    }

    /// <summary>Event that produced the last shown quip.</summary>
    public MascotQuipEvent LastEvent { get; private set; } = MascotQuipEvent.Idle;

    /// <summary>Count passed to the last shown quip (for example active subagents).</summary>
    public int LastCount { get; private set; }

    /// <summary>Double-configured clock for tests and admission gate.</summary>
    public bool IsEnabled => Mode != MascotQuipMode.Off;

    /// <summary>Reconfigures mode, locale and pack; clears the bubble when turned off.</summary>
    public void Update(MascotQuipMode mode, string locale, MascotPack? pack = null)
    {
        lock (_gate)
        {
            string nextLocale = string.IsNullOrWhiteSpace(locale) ? "auto" : locale.Trim().ToLowerInvariant();
            bool localeOrModeChanged = _mode != mode || !string.Equals(_locale, nextLocale, StringComparison.Ordinal);
            _mode = mode;
            _locale = nextLocale;
            if (pack is not null && !ReferenceEquals(_pack, pack))
            {
                _pack = pack;
                _candidateOverride = null;
                _recent.Clear();
            }

            if (mode == MascotQuipMode.Off || localeOrModeChanged)
            {
                ClearLocked();
            }
        }
    }

    /// <summary>Hides the current bubble and resets the wait latch.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            ClearLocked();
            _waitingSinceMs = -1;
            _waitFired = false;
        }
    }

    /// <summary>Advances timers: auto-hide, long-wait and night easter egg.</summary>
    public void Tick(bool waiting = false)
    {
        lock (_gate)
        {
            long now = NowMs();
            if (!IsVisibleLocked(now))
            {
                _currentText = string.Empty;
            }

            if (_mode == MascotQuipMode.Off)
            {
                _waitingSinceMs = -1;
                return;
            }

            if (waiting)
            {
                if (_waitingSinceMs < 0)
                {
                    _waitingSinceMs = now;
                    _waitFired = false;
                }
                else if (!_waitFired && now - _waitingSinceMs > LongWaitThresholdMs)
                {
                    _waitFired = true;
                    _ = TriggerLocked(MascotQuipEvent.LongWait, 0, now);
                }
            }
            else
            {
                _waitingSinceMs = -1;
                _waitFired = false;
            }

            long day = _clock.GetUtcNow().UtcDateTime.Date.Ticks;
            int hour = _clock.GetUtcNow().Hour;
            if (day != _nightDay && hour is >= 1 and < 5)
            {
                _nightDay = day;
                _ = TriggerLocked(MascotQuipEvent.Night, 0, now);
            }
        }
    }

    /// <summary>Triggers a quip by event; returns true when a phrase was shown.</summary>
    public bool Trigger(MascotQuipEvent evt, int count = 0) =>
        TriggerInternal(evt, count, force: false);

    /// <summary>Triggers a quip, optionally ignoring cooldowns (welcome/boop tests).</summary>
    public bool Trigger(MascotQuipEvent evt, int count, bool force) =>
        TriggerInternal(evt, count, force);

    private bool TriggerInternal(MascotQuipEvent evt, int count, bool force)
    {
        lock (_gate)
        {
            return TriggerLocked(evt, count, NowMs(), force);
        }
    }

    private bool TriggerLocked(MascotQuipEvent evt, int count, long now, bool force = false)
    {
        if (_mode == MascotQuipMode.Off)
        {
            return false;
        }

        int index = (int)evt;
        if ((uint)index >= (uint)_eventLastMs.Length)
        {
            return false;
        }

        long cooldown = evt == MascotQuipEvent.Boop ? BoopCooldownMs : EventCooldownMs;
        if (!force && _eventLastMs[index] != 0 && now - _eventLastMs[index] < cooldown)
        {
            return false;
        }

        long globalCooldown = evt == MascotQuipEvent.Boop ? BoopCooldownMs : GlobalCooldownMs;
        if (!force && _globalLastMs != long.MinValue && now - _globalLastMs < globalCooldown)
        {
            return false;
        }

        if (!TryBuildPhrase(evt, count, out string text, out string language))
        {
            return false;
        }

        _currentText = text;
        _visibleFromMs = now;
        _visibleUntilMs = now + AutoHideMs;
        _eventLastMs[index] = now;
        _globalLastMs = now;
        LastEvent = evt;
        LastCount = count;
        Language = language;
        return true;
    }

    private bool IsVisibleLocked(long now) =>
        _currentText.Length > 0 && _visibleFromMs >= 0 && now < _visibleUntilMs;

    private void ClearLocked()
    {
        _currentText = string.Empty;
        _visibleFromMs = -1;
        _visibleUntilMs = -1;
    }

    private long NowMs() => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private bool TryBuildPhrase(MascotQuipEvent evt, int count, out string text, out string language)
    {
        text = string.Empty;
        string eventKey = EventKey(evt);
        string preferred = ResolveLocale();
        language = preferred;
        string? phrase = null;

        if (!_pack.IsBuiltIn && _pack.Quips.Count > 0)
        {
            string packLocale = PickLocale(_pack.Quips, preferred);
            if (packLocale.Length > 0
                && _pack.Quips.TryGetValue(packLocale, out var packEvents)
                && packEvents.TryGetValue(eventKey, out IReadOnlyList<string>? packPhrases)
                && packPhrases.Count > 0)
            {
                phrase = PickPhrase(evt, packLocale, eventKey, packPhrases);
                language = packLocale;
            }
        }

        if (phrase is null)
        {
            string builtInLocale = PickBuiltInLocale(preferred);
            if (builtInLocale.Length == 0)
            {
                return false;
            }

            MascotCandidateId candidate = ResolveCandidate();
            if (candidate != MascotCandidateId.Portopus
                && IsBuiltInCandidatePack()
                && builtInLocale is "en" or "ru-memes"
                && CandidateBuiltIn.TryGetValue(candidate, out var byLocale)
                && byLocale.TryGetValue(builtInLocale, out var candidateEvents)
                && candidateEvents.TryGetValue(eventKey, out string[]? candidatePhrases)
                && candidatePhrases.Length > 0)
            {
                phrase = PickPhrase(evt, builtInLocale, eventKey, candidatePhrases);
                language = builtInLocale;
            }

            string[] candidates = [builtInLocale, "en", "ru-memes"];
            for (int i = 0; i < candidates.Length && phrase is null; i++)
            {
                string locale = candidates[i];
                if (!BuiltIn.TryGetValue(locale, out var builtInEvents)
                    || !builtInEvents.TryGetValue(eventKey, out string[]? phrases)
                    || phrases.Length == 0)
                {
                    continue;
                }

                phrase = PickPhrase(evt, locale, eventKey, phrases);
                language = locale;
            }
        }

        if (string.IsNullOrWhiteSpace(phrase))
        {
            return false;
        }

        string nText = count > 0 ? count.ToString(CultureInfo.InvariantCulture) : "1";
        string cacheText = evt == MascotQuipEvent.CacheHit
            ? nText
            : (_lastCachePercent ?? (count > 0 ? count : 0)).ToString(CultureInfo.InvariantCulture);
        string contextText = evt == MascotQuipEvent.ContextHigh
            ? nText
            : (_lastContextPercent ?? (count > 0 ? count : 0)).ToString(CultureInfo.InvariantCulture);
        string toolText = string.IsNullOrWhiteSpace(_lastToolName) ? "tool" : _lastToolName;

        int effectiveCount = count > 0 ? count : 1;
        text = ApplyPluralTokens(phrase!, effectiveCount)
            .Replace("{n}", nText, StringComparison.Ordinal)
            .Replace("{N}", nText, StringComparison.Ordinal)
            .Replace("{name}", _pack.Name, StringComparison.Ordinal)
            .Replace("{cache}", cacheText, StringComparison.Ordinal)
            .Replace("{ctx}", contextText, StringComparison.Ordinal)
            .Replace("{tool}", toolText, StringComparison.Ordinal);
        if (text.Length > 140)
        {
            text = text[..140];
        }

        return true;
    }

    // Plural token: {n:one|few|many} or {n|one|many}; plain {n} stays numeric.
    internal static string ApplyPluralTokens(string phrase, int count)
    {
        if (!phrase.Contains("{n", StringComparison.Ordinal) && !phrase.Contains("{N", StringComparison.Ordinal))
        {
            return phrase;
        }

        int value = Math.Abs(count);
        var result = new StringBuilder(phrase.Length);
        for (int i = 0; i < phrase.Length; i++)
        {
            if (i + 2 < phrase.Length
                && phrase[i] == '{'
                && phrase[i + 1] is 'n' or 'N'
                && phrase[i + 2] is ':' or '|')
            {
                int close = phrase.IndexOf('}', i + 3);
                if (close > i + 3)
                {
                    string[] forms = phrase[(i + 3)..close].Split('|');
                    result.Append(PickPluralForm(value, forms));
                    i = close;
                    continue;
                }
            }

            result.Append(phrase[i]);
        }

        return result.ToString();
    }

    private static string PickPluralForm(int count, string[] forms)
    {
        if (forms.Length == 0)
        {
            return string.Empty;
        }

        if (forms.Length >= 3)
        {
            int mod10 = count % 10;
            int mod100 = count % 100;
            if (mod10 == 1 && mod100 != 11)
            {
                return forms[0];
            }

            if (mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14))
            {
                return forms[1];
            }

            return forms[2];
        }

        if (forms.Length == 2)
        {
            return count == 1 ? forms[0] : forms[1];
        }

        return forms[0];
    }

    /// <summary>Russian plural index: 0 for 1, 1 for 2-4, 2 otherwise (11-14 exception).</summary>
    internal static int RussianPluralIndex(int count)
    {
        int value = Math.Abs(count);
        int mod10 = value % 10;
        int mod100 = value % 100;
        if (mod10 == 1 && mod100 != 11) return 0;
        if (mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14)) return 1;
        return 2;
    }

    private string PickPhrase(
        MascotQuipEvent evt,
        string locale,
        string eventKey,
        IReadOnlyList<string> phrases)
    {
        int index = (int)evt;
        int cursor = _eventCursor[index];
        string key = locale + "|" + eventKey;
        if (!_recent.TryGetValue(key, out List<string>? recent))
        {
            recent = new List<string>(RecentPhraseMemory);
            _recent[key] = recent;
        }

        string chosen = phrases[cursor % phrases.Count];
        for (int attempt = 0; attempt < phrases.Count; attempt++)
        {
            string candidate = phrases[(cursor + attempt) % phrases.Count];
            if (!recent.Contains(candidate))
            {
                chosen = candidate;
                cursor = (cursor + attempt + 1) % Math.Max(1, phrases.Count);
                break;
            }

            if (attempt == phrases.Count - 1)
            {
                // Small pool: at minimum avoid repeating the immediately last phrase.
                string last = recent.Count > 0 ? recent[^1] : string.Empty;
                for (int retry = 0; retry < phrases.Count; retry++)
                {
                    string alternative = phrases[(cursor + retry) % phrases.Count];
                    if (!string.Equals(alternative, last, StringComparison.Ordinal))
                    {
                        chosen = alternative;
                        cursor = (cursor + retry + 1) % Math.Max(1, phrases.Count);
                        break;
                    }
                }
            }
        }

        _eventCursor[index] = cursor;
        recent.Add(chosen);
        if (recent.Count > RecentPhraseMemory)
        {
            recent.RemoveAt(0);
        }
        return chosen;
    }

    private string ResolveLocale()
    {
        if (_locale is not ("auto" or ""))
        {
            return _locale;
        }

        if (_mode == MascotQuipMode.RuMemes)
        {
            return "ru-memes";
        }

        if (!_pack.IsBuiltIn && _pack.Quips.Count > 0 && _pack.Quips.ContainsKey("en"))
        {
            return "en";
        }

        string system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        return system.Length >= 2 ? system : "en";
    }

    private string PickBuiltInLocale(string preferred)
    {
        if (_mode == MascotQuipMode.RuMemes && preferred is ("auto" or "ru-memes"))
        {
            return "ru-memes";
        }

        if (preferred == "ru-memes")
        {
            return "ru-memes";
        }

        string language = preferred.Split('-')[0];
        if (BuiltIn.ContainsKey(preferred))
        {
            return preferred;
        }
        if (BuiltIn.ContainsKey(language))
        {
            return language;
        }
        return "en";
    }

    private static string PickLocale(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> catalog,
        string preferred)
    {
        if (catalog.ContainsKey(preferred))
        {
            return preferred;
        }

        int dash = preferred.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0)
        {
            string language = preferred[..dash];
            if (catalog.ContainsKey(language))
            {
                return language;
            }
        }

        if (catalog.ContainsKey("en"))
        {
            return "en";
        }

        foreach (string key in catalog.Keys)
        {
            return key;
        }

        return string.Empty;
    }

    /// <summary>Stable wire key for a quip event (used in pack JSON and UiDebug).</summary>
    public static string EventKeyOf(MascotQuipEvent evt) => EventKey(evt);

    private static string EventKey(MascotQuipEvent evt)
    {
        switch (evt)
        {
            case MascotQuipEvent.Welcome: return "welcome";
            case MascotQuipEvent.Idle: return "idle";
            case MascotQuipEvent.Thinking: return "thinking";
            case MascotQuipEvent.Working: return "working";
            case MascotQuipEvent.Approval: return "approval";
            case MascotQuipEvent.Permission: return "permission";
            case MascotQuipEvent.Subagents: return "subagents";
            case MascotQuipEvent.Reconnecting: return "reconnecting";
            case MascotQuipEvent.Restored: return "restored";
            case MascotQuipEvent.Error: return "error";
            case MascotQuipEvent.Sleep: return "sleep";
            case MascotQuipEvent.Boop: return "boop";
            case MascotQuipEvent.CacheHit: return "cache";
            case MascotQuipEvent.LongWait: return "longwait";
            case MascotQuipEvent.ContextHigh: return "context";
            case MascotQuipEvent.Undo: return "undo";
            case MascotQuipEvent.Abort: return "abort";
            case MascotQuipEvent.Night: return "night";
            case MascotQuipEvent.ToolRead: return "toolread";
            case MascotQuipEvent.ToolEdit: return "tooledit";
            case MascotQuipEvent.ToolBash: return "toolbash";
            case MascotQuipEvent.Compacting: return "compacting";
            case MascotQuipEvent.DealWithIt: return "dealwithit";
        }

        return "idle";
    }

    // ── Contextual reactions ───────────────────────────────────────────────

    /// <summary>Cache hit quip fires only when percent is strictly above 85%.</summary>
    public bool OnCacheHit(double percent)
    {
        int rounded = (int)Math.Round(percent);
        lock (_gate)
        {
            _lastCachePercent = rounded;
            return percent > CacheThresholdPercent && TriggerLocked(MascotQuipEvent.CacheHit, rounded, NowMs());
        }
    }

    /// <summary>Context pressure quip fires only when percent is strictly above 80%.</summary>
    public bool OnContextUsage(double percent)
    {
        int rounded = (int)Math.Round(percent);
        lock (_gate)
        {
            _lastContextPercent = rounded;
            return percent > ContextThresholdPercent && TriggerLocked(MascotQuipEvent.ContextHigh, rounded, NowMs());
        }
    }

    /// <summary>Waiting quip fires once after more than 12 seconds of waiting.</summary>
    public bool OnWaiting(long waitedMs) =>
        waitedMs > LongWaitThresholdMs && Trigger(MascotQuipEvent.LongWait);

    /// <summary>Sub-agent quip includes the active count via <c>{n}</c>.</summary>
    public bool OnSubagents(int count) =>
        count > 0 && Trigger(MascotQuipEvent.Subagents, count);

    /// <summary>Remembers the active tool name and picks the matching tool quip.</summary>
    public bool OnTool(string? toolName)
    {
        string normalized = (toolName ?? string.Empty).Trim();
        MascotQuipEvent evt = ClassifyTool(normalized);
        lock (_gate)
        {
            _lastToolName = normalized;
            return TriggerLocked(evt, 0, NowMs());
        }
    }

    /// <summary>Maps a tool name onto its quip event.</summary>
    public static MascotQuipEvent ClassifyTool(string? toolName)
    {
        string name = (toolName ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0)
            return MascotQuipEvent.Working;

        if (name is "edit" or "write" or "patch" or "notebook"
            || name.Contains("edit", StringComparison.Ordinal)
            || name.Contains("write", StringComparison.Ordinal)
            || name.Contains("patch", StringComparison.Ordinal))
        {
            return MascotQuipEvent.ToolEdit;
        }

        if (name is "bash" or "shell" or "terminal" or "exec" or "command" or "powershell"
            || name.Contains("bash", StringComparison.Ordinal)
            || name.Contains("shell", StringComparison.Ordinal))
        {
            return MascotQuipEvent.ToolBash;
        }

        if (name is "read" or "grep" or "rg" or "ls" or "glob" or "fetch" or "web" or "websearch" or "list"
            || name.Contains("read", StringComparison.Ordinal)
            || name.Contains("grep", StringComparison.Ordinal)
            || name.Contains("glob", StringComparison.Ordinal)
            || name.Contains("fetch", StringComparison.Ordinal)
            || name.Contains("web", StringComparison.Ordinal)
            || name.Contains("search", StringComparison.Ordinal))
        {
            return MascotQuipEvent.ToolRead;
        }

        return MascotQuipEvent.Working;
    }

    public bool OnPermissionRequest() => Trigger(MascotQuipEvent.Permission);
    public bool OnApprovalRequest() => Trigger(MascotQuipEvent.Approval);
    public bool OnApprovalRequest(string? toolName)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(toolName))
                _lastToolName = toolName.Trim();
            return TriggerLocked(MascotQuipEvent.Approval, 0, NowMs());
        }
    }

    public bool OnConnectionLost() => Trigger(MascotQuipEvent.Reconnecting);
    public bool OnConnectionRestored() => Trigger(MascotQuipEvent.Restored);
    public bool OnUndo() => Trigger(MascotQuipEvent.Undo);
    public bool OnAbort() => Trigger(MascotQuipEvent.Abort);
    public bool OnBoop() => Trigger(MascotQuipEvent.Boop, 0, force: false);
    public bool OnWelcome() => Trigger(MascotQuipEvent.Welcome, 0, force: true);
    public bool OnError() => Trigger(MascotQuipEvent.Error);
    public bool OnSleep() => Trigger(MascotQuipEvent.Sleep);
    public bool OnCompacting() => Trigger(MascotQuipEvent.Compacting);
    public bool OnDealWithIt() => Trigger(MascotQuipEvent.DealWithIt);

    /// <summary>Night easter egg window: 01:00-05:00 local UTC clock.</summary>
    public static bool IsNightWindow(int hour) => hour is >= 1 and < 5;

    private static IReadOnlyDictionary<MascotCandidateId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>>> BuildCandidateBuiltIn()
    {
        var portopus = new Dictionary<string, IReadOnlyDictionary<string, string[]>>
        {
            ["en"] = BuiltIn["en"],
            ["ru-memes"] = BuiltIn["ru-memes"],
        };
        return new Dictionary<MascotCandidateId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>>>
        {
            [MascotCandidateId.Portopus] = portopus,
            [MascotCandidateId.HarborSeal] = new Dictionary<string, IReadOnlyDictionary<string, string[]>>
            {
                ["ru-memes"] = SealRuMemes(),
                ["en"] = SealEn(),
            },
            [MascotCandidateId.BosunCat] = new Dictionary<string, IReadOnlyDictionary<string, string[]>>
            {
                ["ru-memes"] = BosunRuMemes(),
                ["en"] = BosunEn(),
            },
            [MascotCandidateId.BeaconBuoy] = new Dictionary<string, IReadOnlyDictionary<string, string[]>>
            {
                ["ru-memes"] = BeaconRuMemes(),
                ["en"] = BeaconEn(),
            },
            [MascotCandidateId.HermitShell] = new Dictionary<string, IReadOnlyDictionary<string, string[]>>
            {
                ["ru-memes"] = HermitRuMemes(),
                ["en"] = HermitEn(),
            },
        };
    }

    private static IReadOnlyDictionary<string, string[]> SealRuMemes() => Events(
        ("welcome", ["Таможня открыта. Декларацию в студию, капитан.", "Печать наготове. Покажи, что везёшь в этом промпте.", "Добро пожаловать. Досмотр будет быстрым и придирчивым.", "Гавань под контролем. Начнём с твоего списка дел.", "Пропускной пункт активен. Проходи, только без контрабанды багов."]),
        ("idle", ["Таможня не спит. Жду следующую декларацию.", "Тишина на границе. Подозрительно тихо.", "Печать остыла. Давай работу, а то ржавею.", "Пост на месте. Ни одна лодка без слова не уйдёт.", "Скучно. Хоть одну форму заполни, что ли."]),
        ("thinking", ["Проверяю декларацию мыслей. Есть расхождения.", "Досматриваю идею. Многовато `Newtonsoft` в трюме.", "Сверяю курс по карте. Штамп не поставлю, пока не сойдётся.", "Думаю придирчиво. Как таможенник в понедельник.", "Изучаю груз идей. Пару ящиков точно лишние."]),
        ("working", ["Таможня работает. Груз на досмотр, ласты в воду.", "Инспектирую код. Руки прочь от печати, пока я занят.", "Растаможка идёт полным ходом. Без взяток.", "Проверяю каждый байт. Бюрократия, но с любовью.", "Работаю. Очередь на границе движется."]),
        ("approval", ["Печать одобрения ждёт подписи под {tool}. Ставить?", "Без твоего штампа {tool} через границу не пройдёт.", "Досмотрел {tool}. Осталась твоя подпись, капитан.", "Одобряешь {tool}? Печать уже греется на столе.", "Служба пропускает {tool} только с твоего слова."]),
        ("permission", ["Запрашиваю допуск. По форме, как положено.", "Разрешение на осмотр не помешает.", "Без пропуска не трону. Таковы правила гавани.", "Дай добро по форме — и я отдам швартовы.", "Официально спрашиваю: можно в инструмент?"]),
        ("subagents", ["{n} {n:инспектор|инспектора|инспекторов} на борту. Граница под замком.", "Досмотр ведут: {n}. Очередь рассосалась.", "Бригада таможни из {n} уже проштамповала полрепо.", "{n} {n:матрос|матроса|матросов} у декларации. Я только проверяю.", "Личный состав досмотра: {n}. Граница закрыта на совесть."]),
        ("reconnecting", ["Связь с постом потеряна. Запрашиваю повторный пропуск.", "Радио молчит, как контрабандист на допросе. Переподключение.", "Канал закрыт на досмотр. Держим очередь, не шумим.", "Пост связи не отвечает. Шлём запрос повторно.", "Сигнал утонул. Поднимаем со дна и продолжаем."]),
        ("restored", ["Пост связи ответил. Печать снова в деле.", "Канал открыт. Досмотр продолжается как ни в чём не бывало.", "Связь растаможена в обе стороны. Полный ход.", "Мы снова на связи. Ни один груз не потерян.", "Пропуск восстановлен. Очередь, проходим."]),
        ("error", ["Груз конфискован: ошибка в декларации. Разбираем.", "Наткнулись на контрабанду бага. Оформляем протокол.", "Досмотр выявил нарушение. Чиним и проходим заново.", "Печать отказала. Такой груз мы не пропускаем.", "Нарушение зафиксировано. Исправляем форму."]),
        ("sleep", ["Таможня закрыта на ночь. Печать спит под замком.", "Пост отдыхает. Очередь пусть подождёт до утра.", "Служба спит. Контрабанда, не проходи мимо тихо.", "Дремлю за стойкой. Разбуди по важному делу.", "Ночной режим таможни. Только экстренные пропуски."]),
        ("boop", ["Не стучи по печати! Буп принят, но с предупреждением.", "Буп зафиксирован в журнале. Продолжай.", "Служба не любит сюрпризов. Буп принят.", "Тыкнул? Оформлено. Буп одобрен строго.", "Буп на посту принят. Не злоупотребляй."]),
        ("cache", ["Кэш {cache}%! Досмотр пройден в ускоренном порядке.", "Печать сработала быстро: {cache}% из кэша.", "Груз из кэша на {cache}%. Экономия по смете одобрена.", "Кэш-хит {cache}%. Таможня довольна.", "{cache}% с таможенного склада. Почти без очереди."]),
        ("longwait", ["Очередь стоит дольше смены. Терпение, капитан.", "Досмотр затянулся. Бумаги уже выцвели.", "Ждём дольше, чем грузят `node_modules`. Спокойно.", "Граница молчит. Держим пост и печать сухими.", "Долгая пауза. Даже чай у таможенника остыл."]),
        ("context", ["Трюм декларации полон на {ctx}%. Пора разгружать.", "Контекст забит под завязку: {ctx}%. Нужна разгрузка.", "Документы заполнили {ctx}% окна. Сокращай форму.", "{ctx}% груза в трюме. Ещё чуть — и печать не влезет.", "Перегруз на {ctx}%. Сбрасывай балласт правильно."]),
        ("undo", ["Запись вычеркнута из журнала. Как будто и не было.", "Печать снята с документа. Откат оформлен.", "Протокол аннулирован. Двигаемся дальше.", "Возвращаем груз на склад. Следов нет.", "Отмотали плёнку досмотра. Чистый лист."]),
        ("abort", ["Досмотр прерван по твоему приказу. Печать поднята.", "Стоп на границе. Все лодки стоят.", "Операция свёрнута. Груз остаётся на месте.", "Abort принят. Таможня уходит на перерыв.", "Прервано. Ни печати, ни суеты."]),
        ("night", ["Ночь. Таможня спит, а ты опять с грузом? Ладно, досмотрю.", "3am на посту. Серьёзно? Декларацию в студию.", "Ночная смена таможни слушает. Коротко и по форме.", "Темно, как в трюме без света. Говори, что везёшь.", "Полночь на границе. Даже печати спят. Я — нет."]),
        ("toolread", ["Досматриваю {tool}. Показывай содержимое как есть.", "Осматриваю {tool} фонарём таможенника.", "Читаю {tool} по строчке. Контрабанда не пройдёт.", "Запрашиваю содержимое {tool} для проверки.", "Инспекция {tool} началась. Не моргай."]),
        ("tooledit", ["Вношу исправления в {tool}. Печать после проверки.", "Правлю {tool} строгой рукой таможенника.", "Переоформляю {tool}. Форму заполняю сам.", "Корректирую {tool}. Без помарок и лишнего груза.", "Штампую правки в {tool}. Аккуратно, по форме."]),
        ("toolbash", ["Запускаю {tool}. Таможня даёт добро на выход в терминал.", "Команда {tool} прошла досмотр. Выполняем.", "Терминал открыт: {tool}. Руки на рубильник.", "Досмотрел {tool} — вперёд по морскому каналу команд.", "{tool} в деле. Граница спокойна, капитан."]),
        ("compacting", ["Архивирую журнал досмотра. Место освобождаем.", "Сжимаю декларации в архив. Печати не мнутся.", "Упаковываю историю переписки по форме.", "Компакчу трюм документов. Порядок прежде всего.", "Складываю протоколы compactно. Почти всё уместилось."]),
        ("dealwithit", ["Печать поставлена. Deal with it.", "Очки таможенника надеты. Deal with it.", "Пропуск оформлен. Deal with it, капитан.", "Таможня одобрила стиль. Deal with it.", "Штамп одобрения активирован. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> SealEn() => Events(
        ("welcome", ["Customs is open. Declare your prompt, captain.", "Stamp is warm. Show me what you are carrying.", "Welcome to the harbor. Inspection will be swift and picky.", "Border post active. No contraband bugs, please.", "Permit desk ready. What are we shipping today?"]),
        ("idle", ["Customs never sleeps. It just stamps slower.", "Quiet at the border. Suspiciously quiet.", "Stamp is cooling. Give me work before I rust.", "Post is manned. No boat leaves without a word.", "Bored. Stamp something, anything."]),
        ("thinking", ["Inspecting the idea. Too much `Newtonsoft` in the hold.", "Cross-checking the manifest. Numbers must agree.", "Declaration under review. I will not stamp a mismatch.", "Thinking pickily, like customs on a Monday.", "Scanning the cargo of ideas. Two crates too many."]),
        ("working", ["Inspection in progress. Hands off the stamp.", "Checking every byte. Paperwork, but with love.", "Customs clearance underway. No bribes taken.", "Working the line. The queue is moving.", "Manifest open, fins wet. On it."]),
        ("approval", ["Approval stamp waits on {tool}. Shall I press it?", "{tool} stays at the border until you sign.", "Inspected {tool}. Your signature is the last form.", "Approve {tool}? The stamp is already warm.", "Service releases {tool} only on your word."]),
        ("permission", ["Requesting clearance, by the book.", "May I inspect that tool? Politely asking.", "No permit, no touch. Harbor rules.", "A small clearance and I am off.", "Asking formally before I use that tool."]),
        ("subagents", ["{n} customs {n:inspector|inspectors} aboard. Border locked.", "Inspection crew: {n}. Queue already cleared.", "Customs team of {n} stamped half the repo.", "{n} {n:sailor|sailors} at the declaration desk.", "Crew on duty: {n}. Nobody crosses unstamped."]),
        ("reconnecting", ["Post lost radio contact. Requesting a new permit.", "Channel closed for inspection. Hold the queue.", "Signal drowned. Raising it and continuing.", "Border radio silent. Retrying the call.", "Link under review. We reconnect, calmly."]),
        ("restored", ["Radio answered. The stamp is back in business.", "Channel cleared both ways. Full speed.", "Link restored. No cargo lost in transit.", "Permit renewed. Queue, move along.", "Back on frequency. Inspection continues."]),
        ("error", ["Cargo seized: declaration error. Filing the report.", "Contraband bug found. We impound and fix it.", "Stamp refused. This shipment does not pass.", "Violation logged. Correct the form and retry.", "Inspection failed. No panic at the border."]),
        ("sleep", ["Customs closed for the night. Stamp under lock.", "Post is dozing. Queue waits till morning.", "Night shift on standby. Emergencies only.", "Dozing at the desk. Wake me for real cargo.", "Quiet hours at the border. Stamp asleep."]),
        ("boop", ["Do not tap the stamp! Boop logged, with a warning.", "Boop recorded in the journal. Carry on.", "Customs dislikes surprises. Boop accepted.", "Boop stamped. Do not abuse the privilege.", "Boop at the post: noted and approved, strictly."]),
        ("cache", ["Cache {cache}%! Cleared through customs in record time.", "Stamp hit fast: {cache}% from cache.", "Cargo from bonded cache: {cache}%. Budget smiles.", "Cache cleared at {cache}%. Duty saved.", "Fast-tracked at {cache}% cache. Almost no queue."]),
        ("longwait", ["Queue longer than a shift change. Patience, captain.", "Inspection dragging. The paperwork faded.", "Waiting longer than `node_modules` loads. Calm.", "Border silent. Keep the stamp dry.", "Long pause. Even customs tea went cold."]),
        ("context", ["Declaration hold is {ctx}% full. Time to unload.", "Context stuffed to {ctx}%. File lighter.", "Papers fill {ctx}% of the window. Trim the form.", "Cargo at {ctx}%. One more crate and the stamp jams.", "Overloaded at {ctx}%. Dump ballast properly."]),
        ("undo", ["Entry struck from the journal. Never happened.", "Stamp lifted off the document. Rollback filed.", "Protocol annulled. Moving on, clean.", "Cargo returned to the warehouse. No trace.", "Inspection tape rewound. Blank page."]),
        ("abort", ["Inspection halted on your order. Stamp raised.", "Stop at the border. All boats hold position.", "Operation folded. Cargo stays put.", "Abort noted. Customs takes a break.", "Halted. No stamp, no fuss."]),
        ("night", ["Night at customs and you bring cargo? Fine, inspecting.", "3am at the post. Seriously? Declare it.", "Night shift listening. Short and by the form.", "Dark as a hold without a lamp. State your cargo.", "Midnight border. Even stamps sleep. I do not."]),
        ("toolread", ["Inspecting {tool}. Show contents as they are.", "Shining the customs lamp on {tool}.", "Reading {tool} line by line. No contraband slips.", "Requesting {tool} contents for review.", "Inspection of {tool} begins. Hold still."]),
        ("tooledit", ["Filing corrections in {tool}. Stamp after review.", "Editing {tool} with a strict customs hand.", "Reissuing {tool}. I fill the form myself.", "Correcting {tool}. No smudges, no extra cargo.", "Stamping fixes into {tool}. Neatly, by the form."]),
        ("toolbash", ["Launching {tool}. Customs clears the terminal exit.", "{tool} passed inspection. Execute.", "Terminal open: {tool}. Hand on the breaker.", "{tool} cleared the border channel. Go.", "{tool} underway. Border calm, captain."]),
        ("compacting", ["Archiving the inspection journal. Freeing space.", "Packing declarations tight. Stamps uncrumpled.", "Filing conversation history by the book.", "Compacting the document hold. Order first.", "Stacks of protocols, compressed. Mostly fits."]),
        ("dealwithit", ["Stamped. Deal with it.", "Customs shades on. Deal with it.", "Permit issued. Deal with it, captain.", "Customs approved the style. Deal with it.", "Approval stamp activated. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> BosunRuMemes() => Events(
        ("welcome", ["Мяу на борту, боцман тут. Что чиним, капитан?", "Каска съехала, хвост поднят. Погнали!", "Мур-мур, гавань моя. Давай задачу и тунца.", "Кот-боцман на мостике. Рули, я мурлычу.", "Лапы белые, совесть чистая. Вперёд!"]),
        ("idle", ["Мурчу вхолостую. Дай хоть мышку — то есть задачку.", "Сижу на канатах, жду. Хвост уже скучает.", "Тишина... Подозрительно. Как перед броском за рыбой.", "Спать хочу, но служба. Дай работу.", "Уши настороже. Ничего не происходит, скучно."]),
        ("thinking", ["Думаю лапой по карте. Мышь идей спряталась.", "Мурлычу и думаю. Главное — не поймать `Newtonsoft` вместо рыбы.", "Усы шевелятся: мысль рядом, почти поймал.", "Считаю байты в `ArrayPool`. Медленно.", "Мозг кошки: клубок распутан на треть."]),
        ("working", ["Ловлю задачу когтями. Не отвлекай мурчанием.", "Работаю хвостом виляя. Прогресс есть.", "Тащу канат зубами. Почти как настоящая помощь.", "Лапы в деле, хвост трубой. Погнали.", "Кот работает. Мыши из кода разбегаются."]),
        ("approval", ["Мур? {tool} трогаем? Хвост уже одобряет.", "Лапа зависла над {tool}. Твоё «да» — и тап!", "Смотрю на {tool} большими глазами. Разрешишь?", "Хвост дёргается: {tool} хочет, чтобы его одобрили.", "Покажи одобрение на {tool}, а то я всё намурлычу сам."]),
        ("permission", ["Мур... можно лапой в инструмент? Аккуратно, обещаю.", "Разреши поточить когти об инструмент — то есть поработать.", "Лапка просится в деле. Пустишь?", "Спрашиваю вежливо: мур, дай инструмент.", "Один тап лапой — и я у цели."]),
        ("subagents", ["Мяу-бригада: {n} {n:котёнок|котёнка|котят} на борту!", "Котов в деле: {n}. Мыши из репо в панике.", "Бригада усатых из {n} уже мурлычет над кодом.", "Хвостов на палубе: {n}. Рыбы хватит не всем.", "{n} {n:помощник|помощника|помощников} на борту, все усатые."]),
        ("reconnecting", ["Связь у кошки из-под носа ушла. Ловлю за хвост!", "Радио пищит, как мышка. Не уходит далеко.", "Кабель погрызли? Ловлю виновника и сигнал.", "Мур-пропажа: связи нет. Ищем по гавани.", "Сеть убежала. Когти наточены, ловим обратно."]),
        ("restored", ["Есть контакт! Мурлычу победную песню.", "Связь вернулась сама, как кот к миске.", "Поймал сигнал за хвост. Продолжаем.", "Радио снова мурлычет. Полный ход!", "Всё на месте. Ни одна мышь не утонула."]),
        ("error", ["Мяу! Что-то хрустнуло когтями по коду.", "Ошибка поймана за хвост. Выпускаем исправленную.", "Лапа поскользнулась на баге. Бывает у кошек.", "Фырчу на ошибку. Сейчас ушатаю и починю.", "Неудача. Кот встаёт на лапы и чинит."]),
        ("sleep", ["Свернулся клубком. Буди только за рыбой и важным.", "Мурчу во сне. Лапы дёргаются — сниться код.", "Кот спит, хвост под носом. Тише.", "Дремлю на канате. Не упаду, я гибкий.", "Тихий час боцмана. Zzz... мур."]),
        ("boop", ["Буп! Тыкнул в живот — засчитано.", "Мур! Буп по носу принят с честью.", "Буп принят. Мур одобрения.", "Ещё буп — и замурлычу на весь терминал.", "Буп! Щекотно усам."]),
        ("cache", ["Кэш {cache}%! Кот нашёл тунца в кэше.", "Мур! {cache}% из кэша — почти бесплатно, как чужая рыба.", "Кэш тёплый на {cache}%. Лапы сами тянут.", "Поймал кэш на {cache}%. Экономный кот доволен.", "{cache}% в миске кэша. Мур, скорость!"]),
        ("longwait", ["Жду, хвост уже зевает.", "Долго... Усы обвисли от ожидания.", "12 секунд — это вечность для кота. Мурчу терпеливо.", "Ждём. Считаю ворон за бортом. Скучно.", "Скорость не слышали. Лапы на месте."]),
        ("context", ["Трюм забит как `node_modules` на {ctx}%! Выгружай!", "Окно трещит на {ctx}%. Усы уже чуят перегруз.", "Память забита рыбой на {ctx}%. Делиться будем?", "{ctx}% трюма занято. Мур, тесно.", "Контекст пухнет: {ctx}%. Пора на диету транскрипта."]),
        ("undo", ["Отмотал клубок назад. Ни ниточка не пострадала.", "Лапа убрала следы. Как и не было.", "Шаг назад когтями. Тихо и чисто.", "Откат! Кот спрятал правку под ковёр.", "Вернули всё. Мурчу, будто так и было."]),
        ("abort", ["Стоп! Хвост поднят — лапы прочь от кода.", "Прервал мурчанье. Всё, стоп.", "Отбой, капитан. Когти убраны.", "Abort! Кот уронил задачу за борт.", "Стоп принят. Лапы на палубу."]),
        ("night", ["3am, а кот на вахте. Кофе и тарелка — мои условия.", "Ночь. Коты не спят, а ты чего не спишь?", "Полночь, усы блестят в темноте. Погнали тихо.", "Ночной рейд. Мурчу шёпотом, чтобы гавань спала.", "Темно и тихо. Только кот и код бодрствуют."]),
        ("toolread", ["Нюхаю {tool}. Усами чую скрытые баги.", "Читаю {tool} глазами кота-детектива.", "Заглядываю в {tool}. Там истина и пыль.", "Сканирую {tool} усами и лапой.", "{tool} открыт. Мур, читаем по строчке."]),
        ("tooledit", ["Точат когти по {tool}. Сейчас будет красиво.", "Правлю {tool} лапой художника.", "Пишу в {tool}. Не смотри, стесняюсь.", "Шью {tool} нитками и мурчанием.", "Вношу правку в {tool}. Хвост доволен."]),
        ("toolbash", ["Запускаю {tool} лапой по кнопкам. Осторожно!", "Терминал мой: {tool} идёт, искры летят.", "Нажал {tool} когтем. Работает?", "{tool} в деле. Кот доволен, терминал мурлычет.", "Командую шеллом через {tool}. Мур!"]),
        ("compacting", ["Сматываю историю в клубок поменьше. Мур.", "Сжимаю транскрипт лапами. Плотно!", "Прячу прошлое в коробку для игрушек.", "Компактим: лишнее под ковёр, главное — в миску.", "Складываю заметки когтями. Аккуратно."]),
        ("dealwithit", ["Очки кота надеты. Deal with it.", "Усы на месте, стиль включён. Deal with it.", "Боцман доволен. Deal with it, капитан.", "Мур-стиль активирован. Deal with it.", "Хвост трубой, очки на носу. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> BosunEn() => Events(
        ("welcome", ["Meow aboard, bosun cat here. Give me the heading.", "Cap tilted, tail up. Let us sail.", "Purr on deck. Hand me a task and some tuna.", "Whiskers forward, captain. What are we fixing?", "White paws, clear conscience. Go."]),
        ("idle", ["Purring into the void. Throw me a task-shaped mouse.", "Sitting on the ropes, tail bored stiff.", "Quiet... suspicious. Like before the fish toss.", "Sleepy, but on duty. Give me work.", "Ears up. Nothing happening is unacceptable."]),
        ("thinking", ["Thinking with a paw on the map. The idea-mouse hides.", "Purring and pondering. Do not catch `Newtonsoft` by mistake.", "Whiskers twitching: almost caught that thought.", "Counting bytes in the `ArrayPool`. Slowly.", "Cat brain: one third of the yarn untangled."]),
        ("working", ["Catching the task with claws. No distractions.", "Working, tail waving. Progress detected.", "Hauling rope by teeth. Basically helpful.", "Paws in, tail high. Go.", "Cat at work. Code mice scattering."]),
        ("approval", ["Meow? Touch {tool}? Tail already approves.", "Paw hovering over {tool}. Your yes means tap.", "Pleading eyes at {tool}. May I?", "Tail twitches: {tool} wants approval, badly.", "Approve {tool} or I will purr the decision myself."]),
        ("permission", ["Purr... paw in the tool, carefully? Promise.", "Let me sharpen claws on that tool. I mean, work.", "Paw begs to help. Let me in?", "Politely: meow, may I borrow the tool?", "One paw tap and I am on target."]),
        ("subagents", ["Meow crew: {n} {n:kitten|kittens} aboard!", "Cats on the job: {n}. Repo mice panicking.", "Whisker brigade of {n} already purring over code.", "Tails on deck: {n}. Not enough fish for all.", "{n} {n:subagent|subagents} aboard, all whiskered."]),
        ("reconnecting", ["Signal slipped from under my nose. Catching its tail!", "Radio squeaks like a mouse. Not getting far.", "Cable chewed? Hunting culprit and signal.", "Meow-loss: no link. Searching the harbor.", "Network bolted. Claws out, we catch it."]),
        ("restored", ["Contact! Purring the victory song.", "Link returned by itself, like a cat to its bowl.", "Caught the signal by the tail. Continue.", "Radio purring again. Full speed!", "All present. No mouse drowned."]),
        ("error", ["Meow! Something crunched under claws.", "Error caught by the tail. Releasing the fixed one.", "Paw slipped on a bug. Happens to cats.", "Hissing at the error. Fixing it next.", "Missed catch. Cat lands on paws and repairs."]),
        ("sleep", ["Curled into a ball. Wake only for fish or emergencies.", "Purring in dreams. Paws twitch: code dreams.", "Cat asleep, tail under nose. Quiet.", "Napping on the rope. Flexible, will not fall.", "Bosun nap time. Zzz... purr."]),
        ("boop", ["Boop! Belly tap accepted.", "Meow! Nose boop received with honor.", "Boop accepted. Approval purr engaged.", "Another boop and I purr through the whole terminal.", "Boop! Whiskers tickled."]),
        ("cache", ["Cache {cache}%! Cat found tuna in cache.", "Meow! {cache}% from cache, nearly free as stolen fish.", "Cache warm at {cache}%. Paws reach on their own.", "Caught cache at {cache}%. Thrifty cat approves.", "{cache}% in the cache bowl. Purr, speed!"]),
        ("longwait", ["Waiting, tail already yawning.", "Long... whiskers drooping from waiting.", "12 seconds is forever for a cat. Purring patiently.", "Waiting. Counting gulls overboard. Bored.", "Speed? Never met it. Paws planted."]),
        ("context", ["Hold stuffed like `node_modules` at {ctx}%! Unload!", "Window creaking at {ctx}%. Whiskers smell overload.", "Memory packed with fish at {ctx}%. Sharing?", "{ctx}% of the hold taken. Meow, cramped.", "Context swelling: {ctx}%. Transcript needs a diet."]),
        ("undo", ["Rewound the yarn ball. No thread harmed.", "Paw covered the tracks. As if it never was.", "One step back by claw. Quiet and clean.", "Rollback! Cat hid the edit under the rug.", "All restored. Purring like it always was."]),
        ("abort", ["Stop! Tail up, paws off the code.", "Purr interrupted. All stop.", "Stand down, captain. Claws sheathed.", "Abort! Cat dropped the task overboard.", "Stop received. Paws on deck."]),
        ("night", ["3am and the cat is on watch. Coffee and a bowl, my terms.", "Night. Cats stay up; why are you awake?", "Midnight, whiskers shining. Go quietly.", "Night raid. Purring in whispers so the harbor sleeps.", "Dark and quiet. Only cat and code awake."]),
        ("toolread", ["Sniffing {tool}. Whiskers smell hidden bugs.", "Reading {tool} with detective-cat eyes.", "Peeking into {tool}. Truth and dust inside.", "Scanning {tool} by whisker and paw.", "{tool} open. Purr, reading line by line."]),
        ("tooledit", ["Sharpening claws on {tool}. Making it pretty.", "Editing {tool} with an artist paw.", "Writing to {tool}. Do not watch, shy.", "Stitching {tool} with thread and purring.", "Patching {tool}. Tail approves."]),
        ("toolbash", ["Launching {tool} by paw on buttons. Careful!", "My terminal: {tool} runs, sparks fly.", "Pressed {tool} with a claw. Working?", "{tool} underway. Cat pleased, terminal purring.", "Commanding the shell via {tool}. Meow!"]),
        ("compacting", ["Winding history into a smaller yarn ball. Purr.", "Compressing the transcript by paw. Tight!", "Hiding the past in a toy box.", "Compacting: extras under the rug, essentials in the bowl.", "Folding notes by claw. Neatly."]),
        ("dealwithit", ["Cat shades on. Deal with it.", "Whiskers set, style on. Deal with it.", "Bosun approves. Deal with it, captain.", "Purr-style activated. Deal with it.", "Tail high, shades on nose. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> BeaconRuMemes() => Events(
        ("welcome", ["Маяк включён. Луч сканирует гавань, курс принят.", "Буюшка на посту. Сонар слышит твой промпт.", "Свет горит, антенны вверх. Что чиним, капитан?", "Режим маяка: бодрствую. Давай задачу.", "Пинг принят. Луч поворачиваю к работе."]),
        ("idle", ["Луч крутится вхолостую. Сонар скучает по эху.", "Тишина на канале. Периодически моргаю для порядка.", "Вахта маяка: сканирую туман взглядом.", "Сонар ловит тишину. Давай сигнал по делу.", "Жду пинг. Терпение запрограммировано."]),
        ("thinking", ["Сканирую мысль сонаром. Эхо возвращается с идеей.", "Луч обработки включён. Не слепит, обещаю.", "Перебираю сенсорами варианты. `Newtonsoft` — помеха, отфильтрована.", "Думаю волнами. `ArrayPool` греется под лучом.", "Сонар рисует карту мысли. Почти готово."]),
        ("working", ["Луч на задаче. Работаю без моргания.", "Сонар ведёт курс. Руки-роботы в деле.", "Скан завершён, ремонт начался.", "Маяк работает. Туман задачам не помеха.", "Пинг за пингом продвигаюсь вперёд."]),
        ("approval", ["Луч остановился на {tool}. Одобрение светом: да?", "Сенсоры ждут твоего сигнала по {tool}.", "Сканирую {tool}. Разрешишь включить зелёный луч?", "Без твоего пинга {tool} не стартует.", "Одобри {tool} — и луч пойдёт дальше."]),
        ("permission", ["Запрашиваю радиодоступ к инструменту. Пинг?", "Разрешишь сканировать инструмент лучом?", "Сонар настроен. Дай добро на запуск.", "Маяк просит разрешения. Вежливо моргаю.", "Один пинг одобрения — и в дело."]),
        ("subagents", ["Отряд маячков: {n} {n:дрон|дрона|дронов} в строю.", "Сонар видит: {n}. Все на связи.", "Эскадрилья буёв из {n} уже сканирует репо.", "{n} {n:помощник|помощника|помощников} на борту, лучи включены.", "Пинги в деле: {n}. Туман отступает."]),
        ("reconnecting", ["Луч потерял сигнал. Сонар ищет эхо.", "Канал в тумане. Пингую без остановки.", "Связь мигает, как маяк в шторм. Ждём чистоты.", "Потерял волну. Перестраиваю антенну.", "Сонар глух. Сканирую эфир повторно."]),
        ("restored", ["Сигнал как зеркало. Сонар снова слышит.", "Луч чист, канал открыт. Продолжаем.", "Пинг ответил. Маяк снова в эфире гавани.", "Связь восстановлена. Эхо ровное.", "На связи. Сканирую горизонт и продолжаю."]),
        ("error", ["Луч упёрся в риф ошибки. Сонар фиксирует поломку.", "Сигнал искажён. Диагноз: баг. Лечим лучом.", "Сенсор ошибки мигает красным. Разбираемся.", "Пинг вернулся с ошибкой. Перепроверяю курс.", "Туман сбоев. Маяк не гаснет, чиним."]),
        ("sleep", ["Луч притушен. Маяк дремлет на энергии сна.", "Режим экономии света. Сонар вполглаза.", "Дремлю миганием. Разбуди важным сигналом.", "Ночная вахта вполсилы. Луч спит, сенсоры слушают.", "Спящий маяк всё равно бдителен. Почти."]),
        ("boop", ["Буп по сенсору принят. Луч дрогнул.", "Пинг! Буп зарегистрирован антенной.", "Буп одобрен маяком. Мигаю в ответ.", "Тыкнул по лучу? Получи буп обратно.", "Буп принят. Сонар доволен эхом."]),
        ("cache", ["Кэш {cache}%! Луч почти не тратился.", "Сонар нашёл кэш на {cache}%. Экономия в лучах.", "{cache}% ответов из памяти волн. Быстро.", "Кэш-маяк сияет на {cache}%. Радуюсь без мигания.", "Пинг из кэша: {cache}%. Почти бесплатно."]),
        ("longwait", ["Жду эха дольше нормы. Луч не гаснет.", "Долгий туман ожидания. Сонар терпелив.", "12 секунд тишины. Даже маяки вздыхают.", "Пинг не возвращается. Сканирую и жду.", "Ожидание как штормовой туман. Держу луч."]),
        ("context", ["Трюм волн полон на {ctx}%. Сонар тонет в данных.", "Контекст зашкаливает: {ctx}%. Луч упирается в потолок.", "{ctx}% эфира занято. Пора разгрузить антенну.", "Память волн переполнена на {ctx}%. Сбрасываем балласт.", "Окно мигает перегрузом: {ctx}%. Чистим канал."]),
        ("undo", ["Луч откатывает волну назад. Эхо стёрто.", "Сонар забыл последний пинг. Откат выполнен.", "Перематываю плёнку эфира. Чисто.", "Возврат по каналу. След ошибки смыт лучом.", "Отмотали скан. Карта как новая."]),
        ("abort", ["Стоп-сигнал принят. Луч погашен по приказу.", "Abort: все дроны на базу. Эхо замолкло.", "Гасим луч. Работа остановлена чисто.", "Прервано по пингу капитана. Стою.", "Стоп принят сенсорами. Тишина эфира."]),
        ("night", ["3am. Маяк не спит — он светит. А ты?", "Ночь, туман, луч. Классика моей вахты.", "Ночной скан включён. Говори тише, свет ярче.", "Полночь над гаванью. Маяк бодрствует за всех.", "Тьма густая, сонар слышит каждый пинг."]),
        ("toolread", ["Сканирую {tool} лучом. Карта собирается.", "Сонар смотрит в {tool}. Вижу структуру.", "Читаю {tool} волнами. Буквы складываются в карту.", "Луч проходит по {tool}. Ни мелочь не скроется.", "{tool} под сонаром. Эхо — информация."]),
        ("tooledit", ["Луч правит {tool}. Точность до байта.", "Настраиваю {tool} сенсорами мастера.", "Ремонтирую {tool} роборуками под лучом.", "Вношу правку в {tool}. Калибровка завершена.", "{tool} под лучом меняется к лучшему."]),
        ("toolbash", ["Запускаю {tool}. Луч на терминале, искры под контролем.", "Команда {tool} уходит волной в шелл.", "Терминал под сонаром: {tool} выполняет.", "Пинг в шелл отправлен: {tool}. Жду эха.", "{tool} работает. Маяк следит за курсором."]),
        ("compacting", ["Сжимаю волну истории. Эхо остаётся, шум уходит.", "Луч сжимает архив эфира в плотный пучок.", "Упаковываю пинги прошлого компактно.", "Сонар чистит канал от старой волны.", "Компакчу память волн. Дальше светлее."]),
        ("dealwithit", ["Луч включён на максимум. Deal with it.", "Очки-сенсоры на месте. Deal with it.", "Маяк в стиле. Deal with it, капитан.", "Сонар одобряет образ. Deal with it.", "Полный луч стиля. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> BeaconEn() => Events(
        ("welcome", ["Beacon lit. Beam sweeping the harbor, heading received.", "Buoy on station. Sonar hears your prompt.", "Light on, antennas up. What are we fixing?", "Lighthouse mode: awake. Hand me the task.", "Ping received. Turning the beam to work."]),
        ("idle", ["Beam idling in circles. Sonar misses an echo.", "Quiet channel. Blinking politely on schedule.", "Lighthouse watch: scanning fog with the light.", "Sonar hears silence. Send a useful signal.", "Awaiting ping. Patience preprogrammed."]),
        ("thinking", ["Scanning the thought by sonar. Echo returns with an idea.", "Processing beam on. No glare, promise.", "Sorting options by sensor. `Newtonsoft` filtered as noise.", "Thinking in waves. `ArrayPool` warming under the beam.", "Sonar maps the thought. Nearly charted."]),
        ("working", ["Beam locked on task. Working without blinking.", "Sonar holds the course. Robot arms engaged.", "Scan complete, repairs underway.", "Beacon working. Fog is no obstacle to tasks.", "Ping by ping, advancing."]),
        ("approval", ["Beam paused on {tool}. Green light? Your call.", "Sensors await your signal on {tool}.", "Scanning {tool}. May I switch to green beam?", "Without your ping, {tool} will not launch.", "Approve {tool} and the beam moves on."]),
        ("permission", ["Requesting radio access to the tool. Ping?", "May I scan the tool with the beam?", "Sonar tuned. Clear me to launch.", "Beacon politely blinking for permission.", "One approval ping and I am underway."]),
        ("subagents", ["Drone squad: {n} {n:drone|drones} in formation.", "Sonar counts {n}. All linked.", "Buoy squadron of {n} scanning the repo.", "{n} {n:helper|helpers} aboard, beams on.", "Pings on the job: {n}. Fog retreating."]),
        ("reconnecting", ["Beam lost the signal. Sonar hunting echo.", "Channel lost in fog. Pinging nonstop.", "Link blinking like a beacon in storm. Holding.", "Lost the wave. Retuning the antenna.", "Sonar deaf. Rescanning the ether."]),
        ("restored", ["Signal like a mirror. Sonar hears again.", "Beam clear, channel open. Continuing.", "Ping answered. Beacon back on harbor frequency.", "Link restored. Echo steady.", "Online. Scanning the horizon and continuing."]),
        ("error", ["Beam hit the reef of an error. Sonar logs the damage.", "Signal distorted. Diagnosis: bug. Treating by beam.", "Error sensor flashing red. Investigating.", "Ping returned with error. Rechecking course.", "Fog of failures. Beacon stays lit; we fix it."]),
        ("sleep", ["Beam dimmed. Beacon dozing on sleep power.", "Light-saving mode. Sonar half awake.", "Doze-blinking. Wake me with an important signal.", "Night watch at low power. Beam asleep, sensors listening.", "Sleeping beacon still vigilant. Mostly."]),
        ("boop", ["Sensor boop received. Beam twitched.", "Ping! Boop registered by antenna.", "Boop approved by beacon. Blinking back.", "Tapped the beam? Boop returned.", "Boop accepted. Sonar pleased with the echo."]),
        ("cache", ["Cache {cache}%! Beam barely spent.", "Sonar found cache at {cache}%. Savings in light.", "{cache}% of answers from wave memory. Fast.", "Cache-beacon shining at {cache}%. No blinking needed.", "Cache ping: {cache}%. Nearly free."]),
        ("longwait", ["Waiting for echo past spec. Beam holds.", "Long fog of waiting. Sonar patient.", "12 seconds of silence. Even beacons sigh.", "No ping returning. Scanning and waiting.", "Wait like storm fog. Holding the beam."]),
        ("context", ["Wave hold {ctx}% full. Sonar drowning in data.", "Context pegged at {ctx}%. Beam hits the ceiling.", "{ctx}% of ether occupied. Unload the antenna.", "Wave memory overflowing at {ctx}%. Dumping ballast.", "Window flashing overload: {ctx}%. Clearing channel."]),
        ("undo", ["Beam rewinds the wave. Echo erased.", "Sonar forgot the last ping. Rollback done.", "Rewinding the ether tape. Clean.", "Return by channel. Error trace washed by beam.", "Scan rewound. Map like new."]),
        ("abort", ["Stop signal received. Beam off on orders.", "Abort: all drones to base. Echo silenced.", "Dimming the beam. Work stopped cleanly.", "Interrupted by captain ping. Standing by.", "Stop accepted by sensors. Ether quiet."]),
        ("night", ["3am. The beacon does not sleep; it shines. You?", "Night, fog, beam. Classic watch.", "Night scan on. Speak softly, light louder.", "Midnight over the harbor. Beacon awake for everyone.", "Thick dark, sonar hears every ping."]),
        ("toolread", ["Scanning {tool} with the beam. Map assembling.", "Sonar looks into {tool}. Structure visible.", "Reading {tool} in waves. Letters chart themselves.", "Beam passes over {tool}. Nothing hides.", "{tool} under sonar. Echo is information."]),
        ("tooledit", ["Beam correcting {tool}. Byte-precise.", "Tuning {tool} with master sensors.", "Repairing {tool} by robot arms under light.", "Patching {tool}. Calibration complete.", "{tool} improving under the beam."]),
        ("toolbash", ["Launching {tool}. Beam on terminal, sparks controlled.", "Command {tool} rides the wave into the shell.", "Terminal under sonar: {tool} executing.", "Shell ping sent: {tool}. Awaiting echo.", "{tool} working. Beacon watching the cursor."]),
        ("compacting", ["Compressing the history wave. Echo stays, noise goes.", "Beam packs the ether archive into a tight bundle.", "Packing past pings compactly.", "Sonar clearing the channel of old waves.", "Compacting wave memory. Brighter ahead."]),
        ("dealwithit", ["Beam at maximum. Deal with it.", "Sensor shades in place. Deal with it.", "Beacon in style. Deal with it, captain.", "Sonar approves the look. Deal with it.", "Full style beam. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> HermitRuMemes() => Events(
        ("welcome", ["Осторожно... >_ бункер открыт. Ты кто и что чинишь?", "Панцирь приподнял. Только не стучи резко, я пугливый.", "Терминал >_ слушает из ракушки. Давай задачу.", "Бункер на связи, лампочка мигает. Что случилось?", "Я тут спрятался с кодом. Заходи тихо."]),
        ("idle", ["Сижу в бункере >_, жду. Клавиатура остыла.", "Тихо... Вдруг `rm`? Шучу. Сижу, жду задачу.", "Панцирь закрыт, уши в сеть. Ау, есть работа?", "Молчу под ракушкой. Только курсор мигает.", "Скучно в бункере. Дай хоть `ls` прибить."]),
        ("thinking", ["Думаю из бункера >_. Мысли крадутся, как я от `sudo`.", "Панцирь скрипит: думаю. Не подходи резко.", "Прячу мысль в `ArrayPool` бункера. Достаю осторожно.", "Ещё подумаю... `Newtonsoft` в бункер не пускаю.", "Мозг в ракушке шевелится. Скоро вынесу идею."]),
        ("working", ["Работаю >_ из бункера. Не стучи по панцирю.", "Руки дрожат, код пишется. Норма для отшельника.", "Копаюсь в терминале. Я тут главный краб.", "Делаю дело, прячусь за промптом >_.", "Работа кипит под панцирем. Не заглядывай."]),
        ("approval", ["Ой! {tool} одобряем? Я спрячусь, пока ты думаешь.", "Панцирь дрожит над {tool}. Скажи да — и я вылез.", "{tool} на пороге бункера. Твоё слово — пропуск.", "Не пугаю, но {tool} ждёт твоего кивка.", "Одобри {tool}, а то я в панцирь уйду с этим вопросом."]),
        ("permission", ["Эй... можно в инструмент? Тихо-тихо, я свой.", "Спрашиваю из бункера: инструмент можно?", "Разрешишь потрогать? Не укушу, я мирный.", "Один маленький допуск >_ и я выползу.", "Пусти к инструменту, обещаю не шуметь."]),
        ("subagents", ["Бункерная бригада: {n} {n:отшельник|отшельника|отшельников} в сети.", "Из ракушек выползли: {n}. Все с терминалами >_.", "{n} {n:помощник|помощника|помощников} на борту. Один я боялся.", "Подмога из {n} уже копает репо из своих бункеров.", "Крабов в деле: {n}. Панцири наготове."]),
        ("reconnecting", ["Связь спряталась! Вылезаю из бункера её искать.", "Сеть пропала >_... Ищу кабель под ракушкой.", "Демон ушёл в бункер и не отвечает. Стучу тихо.", "Пинг потерялся в тумане. Я тоже боюсь тумана.", "Канал глух. Поднимаю антенну панциря."]),
        ("restored", ["Вылез! Связь есть, панцирь приоткрыт.", "Контакт! Бункер снова на связи с гаванью.", "Вернулся сигнал. Я почти не струсил.", "Есть пинг >_. Продолжаем копать.", "Сеть нашлась под ракушкой. Погнали."]),
        ("error", ["Ой-ой, хрустнуло в бункере! Ошибка, отшельники чинят.", "Баг заполз под панцирь. Вытаскиваю осторожно.", "Не пугайся: ошибка. Я уже прячусь и чиню.", "Сбой >_. Откатываюсь в ракушку и переделываю.", "Что-то сломалось. Краб-техник уже ползёт чинить."]),
        ("sleep", ["Залез в панцирь и сплю >_. Буди тихо.", "Бункер закрыт до утра. Только храп из ракушки.", "Дремлю под панцирем. Курсор тоже спит.", "Тишина в бункере. Не стучи — вылезет сонный краб.", "Сплю. Если шум — спрячусь ещё глубже."]),
        ("boop", ["Ой! Буп по панцирю! Я не дома... ладно, буп принят.", "Не пугай отшельника! Буп засчитан, ухожу в панцирь.", "Буп? *прячусь* ... принято, не пугайся.", "Тыкнул в бункер. Буп принят с дрожащим хвостом.", "Буп! Панцирь цел, отшельник доволен."]),
        ("cache", ["Кэш {cache}%! В бункере запасы нашлись сами.", "{cache}% из кэша >_. Экономия радует панцирь.", "Кэш-тайник полон на {cache}%. Брать можно?", "Нашёл кэш на {cache}%. Неплохо для отшельника.", "Кэш {cache}% — как консерва в бункере. Полезно."]),
        ("longwait", ["Жду... >_ уже мигает сам от скуки.", "Долгое ожидание. Панцирь затек.", "12 секунд — вечность для пугливого краба.", "Тишина в бункере давит. Но я держусь.", "Ждём. Считаю камешки под ракушкой."]),
        ("context", ["Трюм бункера полон на {ctx}%! `node_modules` переехал ко мне?", "Окно трещит на {ctx}%. Панцирь жмёт.", "Память забита песком на {ctx}%. Чистим бункер.", "{ctx}% контекста >_. Ещё — и выселяюсь.", "Перегруз {ctx}%. Сбрасываю балласт из ракушки."]),
        ("undo", ["Откатился в панцирь. Правки как не бывало >_.", "Спрятал откат под ракушку. Тихо.", "Шаг назад крабом боком. Следов нет.", "Откатили. Бункер чист, совесть тоже.", "Вернул всё обратно. Никто не видел, правда."]),
        ("abort", ["Стоп! Прячусь в панцирь по приказу >_.", "Abort! Все крабы по ракушкам. Тишина.", "Прервал. Лапы убрал, глаза закрыл.", "Стоп принят. Бункер глух до новых команд.", "Остановился. Даже курсор замер."]),
        ("night", ["3am в бункере >_. Ты вообще спишь? Я — нет, пугливый.", "Ночь. Отшельник не спит, караулит терминал.", "Полночь под ракушкой. Тихо, только `bash` шуршит.", "Темно в бункере. Включи свет — я спрячусь.", "Ночной краб на вахте. Будить строго по делу."]),
        ("toolread", ["Выглядываю в {tool} из панциря... читаю.", "Осторожно листаю {tool}. Не шуми.", "Читаю {tool} >_ по строчке, как тайную карту.", "Забрался в {tool} с фонариком бункера.", "{tool} открыт. Тихо читаем, краб доволен."]),
        ("tooledit", ["Правлю {tool} из бункера >_. Дрожу, но пишу.", "Шью {tool} нитками под панцирем.", "Пишу в {tool}. Только тихо, я пугливый.", "Чиню {tool} крабьими лапками. Готово?", "Вношу правку в {tool} и прячу следы."]),
        ("toolbash", ["Запускаю {tool} >_... Осторожно, искры!", "Шелл из бункера: {tool}. Рука на рубильнике.", "Нажал {tool} и спрятался. Работает?", "{tool} в терминале. Бункер доволен эхом.", "Командую из ракушки через {tool}. Тихо!"]),
        ("compacting", ["Сжимаю бункерный архив >_. Панцирь доволен.", "Складываю историю в ракушку поменьше.", "Прячу прошлое под панцирь компактно.", "Упаковываю транскрипт как чемодан отшельника.", "Чищу бункер от пыли истории. Почти всё."]),
        ("dealwithit", ["Очки на панцирь надел >_. Deal with it.", "Отшельник в стиле. Deal with it.", "Прячусь стильно. Deal with it.", "Бункер одобряет образ. Deal with it.", "Панцирь блестит. Deal with it."]));

    private static IReadOnlyDictionary<string, string[]> HermitEn() => Events(
        ("welcome", ["Careful... >_ bunker open. Who are you and what are we fixing?", "Lifting the shell. Do not knock loudly, I startle.", "Terminal >_ listening from the shell. Task, please.", "Bunker online, lamp blinking. What happened?", "Hiding here with the code. Come in quietly."]),
        ("idle", ["Sitting in bunker >_, waiting. Keyboard gone cold.", "Quiet... sudden `rm`? Kidding. Waiting for a task.", "Shell closed, ears on the network. Any work?", "Silent under the shell. Only the cursor blinks.", "Bored in the bunker. Give me an `ls` to hunt."]),
        ("thinking", ["Thinking from bunker >_. Thoughts sneak like me from `sudo`.", "Shell creaking: thinking. Do not approach suddenly.", "Hiding the thought in the bunker `ArrayPool`. Retrieving carefully.", "Thinking more... `Newtonsoft` stays out of my bunker.", "Brain stirring in the shell. Idea emerging soon."]),
        ("working", ["Working >_ from the bunker. Do not knock the shell.", "Hands trembling, code writing. Normal for a hermit.", "Digging in the terminal. Head crab here.", "Doing the job, hiding behind the >_ prompt.", "Work boiling under the shell. Do not peek."]),
        ("approval", ["Eep! Approve {tool}? I will hide while you think.", "Shell trembling over {tool}. Say yes and I emerge.", "{tool} at the bunker door. Your word is the pass.", "No scare, but {tool} awaits your nod.", "Approve {tool} or I retreat into the shell with this question."]),
        ("permission", ["Hey... may I use the tool? Quietly, I am friendly.", "Asking from the bunker: tool allowed?", "May I touch it? I do not bite, peaceful hermit.", "One small clearance >_ and I crawl out.", "Let me at the tool, promise no noise."]),
        ("subagents", ["Bunker crew: {n} {n:hermit|hermits} online.", "Crawled out of shells: {n}. All with terminals >_.", "{n} {n:helper|helpers} aboard. Less scared now.", "Backup of {n} digging the repo from their bunkers.", "Crabs on the job: {n}. Shells ready."]),
        ("reconnecting", ["Link hid! Crawling out of the bunker to find it.", "Network vanished >_... hunting cable under the shell.", "Daemon retreated to its bunker, silent. Knocking softly.", "Ping lost in fog. I fear fog too.", "Channel deaf. Raising shell antenna."]),
        ("restored", ["Out! Link found, shell ajar.", "Contact! Bunker back on harbor frequency.", "Signal returned. Barely scared.", "Ping >_ alive. Continuing to dig.", "Network found under the shell. Go."]),
        ("error", ["Eep, crunch in the bunker! Error; hermits fixing.", "Bug crawled under the shell. Extracting carefully.", "Do not panic: error. Hiding and fixing already.", "Glitch >_. Retreating to shell and redoing.", "Something broke. Crab tech crawling to repair."]),
        ("sleep", ["Into the shell, asleep >_. Wake me quietly.", "Bunker closed till morning. Only shell snores.", "Napping under the shell. Cursor asleep too.", "Quiet in the bunker. Knock and a sleepy crab emerges.", "Asleep. Noise means hiding deeper."]),
        ("boop", ["Eep! Shell boop! I am not home... fine, accepted.", "Do not startle the hermit! Boop logged; retreating.", "Boop? *hiding* ...accepted, trembling tail and all.", "Tapped the bunker. Boop accepted, tail shaking.", "Boop! Shell intact, hermit pleased."]),
        ("cache", ["Cache {cache}%! Bunker stores found themselves.", "{cache}% from cache >_. Savings please the shell.", "Cache stash full at {cache}%. May I take?", "Found cache at {cache}%. Decent for a hermit.", "Cache {cache}% like bunker preserves. Useful."]),
        ("longwait", ["Waiting... >_ blinking from boredom alone.", "Long wait. Shell going numb.", "12 seconds is eternity for a jumpy crab.", "Bunker silence pressing. Holding on.", "Waiting. Counting pebbles under the shell."]),
        ("context", ["Bunker hold {ctx}% full! Did `node_modules` move in?", "Window creaking at {ctx}%. Shell pinching.", "Memory sand-packed at {ctx}%. Cleaning bunker.", "{ctx}% context >_. More and I evict myself.", "Overload {ctx}%. Dumping ballast from the shell."]),
        ("undo", ["Retreated into the shell. Edit never was >_.", "Rollback hidden under the shell. Quiet.", "Sideways crab step back. No tracks.", "Rolled back. Bunker clean, conscience too.", "All restored. Nobody saw, truly."]),
        ("abort", ["Stop! Hiding in shell on your order >_.", "Abort! All crabs to shells. Silence.", "Interrupted. Paws withdrawn, eyes shut.", "Stop received. Bunker deaf till new orders.", "Stopped. Even the cursor froze."]),
        ("night", ["3am in bunker >_. Do you ever sleep? I cannot, jumpy.", "Night. Hermit awake, guarding the terminal.", "Midnight under the shell. Quiet, only `bash` rustles.", "Dark in the bunker. Light on and I hide.", "Night crab on watch. Wake strictly for business."]),
        ("toolread", ["Peeking into {tool} from the shell... reading.", "Carefully leafing {tool}. No noise.", "Reading {tool} >_ line by line, like a secret map.", "Crawled into {tool} with the bunker flashlight.", "{tool} open. Reading quietly, crab content."]),
        ("tooledit", ["Editing {tool} from the bunker >_. Trembling, writing.", "Stitching {tool} with thread under the shell.", "Writing to {tool}. Quietly now, jumpy here.", "Fixing {tool} with crabby little claws. Done?", "Patching {tool} and hiding the traces."]),
        ("toolbash", ["Launching {tool} >_... Careful, sparks!", "Shell from bunker: {tool}. Hand on breaker.", "Pressed {tool} and hid. Working?", "{tool} in terminal. Bunker pleased with the echo.", "Commanding from the shell via {tool}. Quietly!"]),
        ("compacting", ["Compressing the bunker archive >_. Shell pleased.", "Folding history into a smaller shell.", "Hiding the past compactly under the shell.", "Packing the transcript like a hermit suitcase.", "Clearing bunker dust of history. Almost all."]),
        ("dealwithit", ["Shades on the shell >_. Deal with it.", "Hermit in style. Deal with it.", "Hiding stylishly. Deal with it.", "Bunker approves the look. Deal with it.", "Shell shining. Deal with it."]));

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> BuildBuiltIn()
    {
        var catalogs = new Dictionary<string, IReadOnlyDictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = Events(
                ("welcome", [
                    "Shackles cast off. Welcome aboard, captain.",
                    "Welcome aboard. Small ship, big harbor, ready to ship.",
                    "Lines cast off. Let's make something sail.",
                    "Harbor lights are on. Give me the heading.",
                    "Welcome back. The kettle is hot and the prompt is ready.",
                ]),
                ("idle", [
                    "All quiet on deck.",
                    "Waiting for your next move.",
                    "Ship steady. I am keeping watch.",
                    "Nothing on the radar yet.",
                    "Ready when you are.",
                ]),
                ("thinking", [
                    "Thinking. Not staring into the void.",
                    "Chewing on that thought.",
                    "Connecting the dots down here.",
                    "Let me turn this idea over.",
                    "Brain wheels are turning.",
                ]),
                ("working", [
                    "On it. Carrying the crate.",
                    "Working. No drama.",
                    "Hands on the ropes, pulling.",
                    "Making progress, one plank at a time.",
                    "Busy. Do not touch the engine.",
                ]),
                ("approval", [
                    "Need your sign-off on {tool}.",
                    "A signature on {tool} would be lovely.",
                    "Your call, captain: {tool} is waiting.",
                    "Approve {tool} and I will take it from here.",
                    "Waiting for the stamp on {tool}.",
                ]),
                ("permission", [
                    "Permission? I promise to be careful.",
                    "May I touch that tool?",
                    "One small clearance and I am off.",
                    "Can I borrow that tool for a moment?",
                    "Asking nicely before I touch it.",
                ]),
                ("subagents", [
                    "{n} {n:subagent|subagents} on deck.",
                    "{n} {n:helper|helpers} on deck.",
                    "Crew of {n} is on the job.",
                    "Little boats left the harbor: {n}.",
                    "Extra hands on deck: {n}.",
                ]),
                ("reconnecting", [
                    "Signal dropped. Reeling the cable back.",
                    "Lost the line. Trying again.",
                    "Connection blinked. Hold tight.",
                    "The radio crackled. Redialing.",
                    "Waves are high. Reconnecting.",
                ]),
                ("restored", [
                    "Back online. Carry on.",
                    "Signal restored. Good as new.",
                    "Line is back. Full steam ahead.",
                    "Reconnected. Nothing was lost.",
                    "Radio clear again. Continue.",
                ]),
                ("error", [
                    "That one hit a rock.",
                    "Error. We patch and sail on.",
                    "A splinter, not a shipwreck.",
                    "Something failed. Let's fix it.",
                    "Hit an error. Breathe, then retry.",
                ]),
                ("sleep", [
                    "Dozing. Wake me when it matters.",
                    "Lights low. Eyes half closed.",
                    "Power saving mode: on.",
                    "Zzz. Still keeping one eye open.",
                    "Quiet nap while the harbor sleeps.",
                ]),
                ("boop", [
                    "Boop!",
                    "Boop received. Squeak approved.",
                    "Boop. Right back at you.",
                    "You booped me. No regrets.",
                    "Boop! That tickles.",
                ]),
                ("cache", [
                    "Cache {cache}%! That was cheap.",
                    "Cache is warm at {cache}%.",
                    "Cache hit {cache}%. Speedy.",
                    "{cache}% from cache. Practically free.",
                    "Cache jackpot: {cache}%.",
                ]),
                ("longwait", [
                    "Twelve seconds feels longer from down here.",
                    "Still waiting. Still calm.",
                    "Long wait. I have not fallen asleep. Much.",
                    "Patience is a harbor virtue.",
                    "Waiting long enough to count the gulls.",
                ]),
                ("context", [
                    "Context is {ctx}% full. Maybe tidy up.",
                    "The hold is filling up at {ctx}%.",
                    "Context at {ctx}%. Time for a trim?",
                    "{ctx}% of the window is used. Pack light.",
                    "Context pressure: {ctx}%. Watch the ceiling.",
                ]),
                ("undo", [
                    "Rewound. No witnesses.",
                    "Undone. Fresh page.",
                    "Back one step. No harm done.",
                    "Time travel complete.",
                    "That edit is a ghost now.",
                ]),
                ("abort", [
                    "Stopped on your word.",
                    "Aborting. Breath restored.",
                    "Run cancelled. All hands safe.",
                    "Stopped clean. Nothing broke.",
                    "Abort acknowledged. Standing by.",
                ]),
                ("night", [
                    "It is the middle of the night. Go to sleep.",
                    "Night watch is on. Tea recommended.",
                    "The harbor is asleep. You should be too.",
                    "Late hour. Even the mascot is yawning.",
                    "Night shift speaking. Keep it short.",
                ]),
                ("toolread", [
                    "Reading {tool}. I respect the letters.",
                    "Scouting {tool}. Information is cargo.",
                    "Scanning {tool}. Nothing escapes the lantern.",
                    "Peeking into {tool} with a clean lens.",
                    "Reading {tool}, line by line.",
                ]),
                ("tooledit", [
                    "Editing {tool}. Small careful stitches.",
                    "Patched {tool}. Like new.",
                    "Writing to {tool}. Clean margins.",
                    "Changing {tool}, one line at a time.",
                    "Applying the fix with {tool}.",
                ]),
                ("toolbash", [
                    "Running {tool}. I press buttons deliberately.",
                    "Shell time with {tool}. Watch the sparks.",
                    "Firing up {tool}. Commands away.",
                    "Terminal open: {tool} is doing the heavy lifting.",
                    "Running {tool}. Coast is clear.",
                ]),
                ("compacting", [
                    "Compacting history. Packing the hold tight.",
                    "Tidying the log before the next run.",
                    "Folding the notes into a smaller stack.",
                    "Compaction in progress. Do not fold the captain.",
                    "History is being packed for the road.",
                ]),
                ("dealwithit", [
                    "Glasses on. Deal with it.",
                    "Deal with it, captain.",
                    "Cool shades deployed. Deal with it.",
                    "Too much style for one terminal. Deal with it.",
                    "Boop burst complete. Deal with it.",
                ])),
            ["ru"] = Events(
                ("welcome", [
                    "Добро пожаловать в гавань.",
                    "Чай горячий, промпт готов.",
                    "Швартовы отданы, курс держим.",
                    "Гавань открыта, капитан на борту.",
                    "Рад видеть. Куда плывём?",
                ]),
                ("idle", [
                    "Тихо на палубе.",
                    "Ждём твой следующий ход.",
                    "Всё спокойно, вахта на месте.",
                    "Готов, когда ты готов.",
                ]),
                ("thinking", [
                    "Думаю, а не в пустоту смотрю.",
                    "Мыслим потихоньку.",
                    "Кручу мысль с разных сторон.",
                    "Собираю мысли в кучу.",
                ]),
                ("working", [
                    "Работаю. Тащу ящик.",
                    "Делаю. Без драмы.",
                    "Тяну канат, не отвлекай.",
                    "Продвигаюсь потихоньку.",
                ]),
                ("approval", [
                    "Тут подпись на {tool} бы не помешала.",
                    "Твоё слово, капитан: {tool} ждёт.",
                    "Подтверди {tool}, и я продолжу.",
                    "Жду печать на {tool}.",
                ]),
                ("permission", [
                    "Разрешение? Обещаю аккуратно.",
                    "Можно взять этот инструмент?",
                    "Один маленький допуск, и я в деле.",
                    "Спрашиваю вежливо перед использованием.",
                ]),
                ("subagents", [
                    "{n} {n:помощник|помощника|помощников} на борту.",
                    "{n} {n:субагент|субагента|субагентов} рядом.",
                    "Бригада из {n} уже в пути.",
                    "Из гавани вышли: {n}.",
                    "{n} {n:матрос|матроса|матросов} на палубе.",
                ]),
                ("reconnecting", [
                    "Связь пропала. Тянем кабель обратно.",
                    "Связи нет. Пробуем снова.",
                    "Радио шипит. Переподключаемся.",
                    "Волна смыла сигнал. Держимся.",
                ]),
                ("restored", [
                    "Снова на связи. Продолжаем.",
                    "Сигнал вернулся. Всё как было.",
                    "Линия восстановлена. Полный ход.",
                    "Связь есть. Ничего не потеряли.",
                ]),
                ("error", [
                    "Камень на пути. Пройдём.",
                    "Ошибка. Залатаем и дальше.",
                    "Не кораблекрушение, а щепка.",
                    "Что-то сломалось. Сейчас поправим.",
                ]),
                ("sleep", [
                    "Дремлю. Разбуди, когда важно.",
                    "Свет приглушён. Глаза наполовину.",
                    "Режим энергосбережения включён.",
                    "Тихо дремлю на вахте.",
                ]),
                ("boop", [
                    "Буп!",
                    "Буп принят. Писк одобрен.",
                    "Буп. И тебе того же.",
                    "Буп! Щекотно.",
                ]),
                ("cache", [
                    "Кэш попал на {cache}%. Дёшево.",
                    "Кэш тёплый: {cache}%.",
                    "Кэш {cache}%. Быстро и приятно.",
                    "Кэш-джекпот: {cache}%.",
                ]),
                ("longwait", [
                    "Двенадцать секунд снизу кажутся дольше.",
                    "Ждём. Спокойно.",
                    "Долгое ожидание. Я не сплю, почти.",
                    "Терпение — гаваньская добродетель.",
                ]),
                ("context", [
                    "Контекст заполнен на {ctx}%. Может, почистим?",
                    "Трюм наполняется: {ctx}%.",
                    "Контекст {ctx}%. Пора упаковаться плотнее.",
                    "Занято {ctx}% окна. Следи за потолком.",
                ]),
                ("undo", [
                    "Отмотали. Свидетелей нет.",
                    "Отменено. Чистый лист.",
                    "Шаг назад. Ничего страшного.",
                    "Правка стала призраком.",
                ]),
                ("abort", [
                    "Остановились по твоему слову.",
                    "Прерываем. Выдох.",
                    "Запуск отменён. Все целы.",
                    "Стоп принят. Стоим на месте.",
                ]),
                ("night", [
                    "Ночь на дворе. Пора спать.",
                    "Ночная вахта. Чай рекомендуем.",
                    "Гавань спит. Тебе тоже пора.",
                    "Поздний час. Даже маскот зевает.",
                ]),
                ("toolread", [
                    "Читаю {tool}. Буквы уважаю.",
                    "Смотрю в {tool}. Информация — груз.",
                    "Сканирую {tool} фонарём.",
                    "Заглядываю в {tool} без спешки.",
                ]),
                ("tooledit", [
                    "Правлю {tool}. Аккуратно, по строчке.",
                    "Подлатал {tool}. Как новенький.",
                    "Пишу в {tool}. Ровные поля.",
                    "Вношу правку через {tool}.",
                ]),
                ("toolbash", [
                    "Запускаю {tool}. Кнопки нажимаю осознанно.",
                    "Терминал открыт: {tool} тащит тяжёлое.",
                    "Команда пошла: {tool}.",
                    "Работаю в {tool}. Искры не страшны.",
                ]),
                ("compacting", [
                    "Утрамбовываю историю. Трюм станет плотнее.",
                    "Складываю заметки в стопку поменьше.",
                    "Сжатие в процессе. Капитана не складывать.",
                    "Упаковываю историю в дорогу.",
                ]),
                ("dealwithit", [
                    "Очки надел. Deal with it.",
                    "Стиль включён. Deal with it.",
                    "Deal with it, капитан.",
                    "Буп-серия завершена. Deal with it.",
                ])),
            ["ru-memes"] = Events(
                ("welcome", [
                    "Швартовы отданы. Что сегодня чиним, а что сносим?",
                    "Порт чистый, NativeAOT греется. Погнали!",
                    "Не бойся, тут без Webpack и Electron",
                    "Снова в Ghostty? Уважаю вкус",
                    "Гавань открыта, капитан на борту. Погнали!",
                ]),
                ("idle", [
                    "Скучно... Дай хоть `rg` по репо прогнать",
                    "Я тут подумал: хорошо, что мы не на `EF6` из 2015-го",
                    "Тихо в гавани. Ни один тест ещё не флейкнул",
                    "Сидим, ждём. Дай задачу.",
                    "Тишина. Подозрительно.",
                ]),
                ("thinking", [
                    "Идёт глубокий рисерч... Пересчитываю байты в `ArrayPool`",
                    "Думаем. Главное, чтобы в ответе не всплыл `Newtonsoft`",
                    "Модель ушла на дно за мыслью, скоро всплывёт",
                    "Тупо думаем.",
                    "Мозг скрипит, но работает.",
                ]),
                ("working", [
                    "Работаем, не трогай.",
                    "Тащу, тащу.",
                    "Делаю. Отстань с вопросами.",
                    "Коптим палубу, но делаем.",
                    "Погнали, руки в работу.",
                ]),
                ("approval", [
                    "Он тянет лапы к `{tool}`! Ставлю печать или топим?",
                    "Шеф, пахнет серьёзным действием. Твоё благословение?",
                    "Держу кнопку на стопе. Жду твоё `[y]` или `[n]`",
                    "Ну? Подписывай {tool}.",
                    "Разрешение на {tool} дали, чё стоим.",
                ]),
                ("permission", [
                    "Дай добро, всё будет чётко.",
                    "Не боись, инструмент не укусит.",
                    "Разрешишь? Я аккуратно.",
                    "Один вопросик и я в деле.",
                    "Пусти к инструменту, не подведу.",
                ]),
                ("subagents", [
                    "{n} {n:помощник|помощника|помощников} на борту — сижу, пью чай, делаю вид тимлида",
                    "{n} {n:матрос|матроса|матросов} на палубе — репо копается само!",
                    "Мультипоточный разнос пошёл: {n} в сборе.",
                    "{n} {n:субагент|субагента|субагентов} в деле, я на чайной паузе",
                    "Бригада из {n} уже потеет.",
                ]),
                ("reconnecting", [
                    "Связь легла! Кидаю спасательный круг в `/tmp/harbor-ipc.sock`",
                    "Демон ушёл покурить, ловлю за шиворот...",
                    "Сеть легла, встаём.",
                    "Пинг ушёл в туман, ждём.",
                    "Кабель опять перегрызли.",
                ]),
                ("restored", [
                    "Вытащили! Ни один байт транскрипта не утонул",
                    "Контакт есть, продолжаем разнос!",
                    "Поднялись. Погнали дальше.",
                    "Связь вернулась, живы.",
                    "Вернулись в эфир.",
                ]),
                ("error", [
                    "Налетели на риф! Смотрим трейс и чиним",
                    "Что-то хрустнуло в трюме. Не паникуем.",
                    "Ну приехали.",
                    "Ошибочка. Бывает.",
                    "Не сломалось, а перестало работать.",
                ]),
                ("sleep", [
                    "Сплю. Не буди без дела.",
                    "Режим энергосбережения.",
                    "Закрыл глаза, но не выключился.",
                    "Тихо. Я в отпуске на 5 минут.",
                    "Zzz. Всё под контролем.",
                ]),
                ("boop", [
                    "Не тычь в меня, иди код ревьюй!",
                    "*бульк* Ты зачем в шлем постучал?",
                    "Да-да, я тут, работаю!",
                    "Буп! Ты чё делаешь.",
                    "Буп. Принято.",
                ]),
                ("cache", [
                    "Кэш {cache}%! Опять сэкономил тебе на шаурму 😎",
                    "OpenRouter плачет: {cache}% ответа из кэша!",
                    "Жирный кэш {cache}% — токены почти даром",
                    "Попали в кэш, {cache}%.",
                    "Кэш-джекпот: {cache}%!",
                ]),
                ("longwait", [
                    "12 секунд? Это уже не смешно.",
                    "Долго. Но мы держимся.",
                    "Ждём. Уже считаю ворон.",
                    "Скорость? Не, не слышали.",
                    "Ещё чуть-чуть. Наверное.",
                ]),
                ("context", [
                    "Контекст пухнет как `node_modules` ({ctx}%)! Скоро компактить!",
                    "Окно трещит ({ctx}%), пора сбрасывать балласт",
                    "Память забита, {ctx}%.",
                    "Уже {ctx}%! Куда ты столько грузишь?",
                    "Трюм полон на {ctx}%.",
                ]),
                ("undo", [
                    "Крутим время назад. Никто не видел, что агент тут натворил",
                    "Откат! Как будто этого хода и не было",
                    "Шаг назад. Следов нет.",
                    "Сделали вид, что так и было.",
                    "Откатили. Чисто.",
                ]),
                ("abort", [
                    "Свистать всех наверх! Рубим якоря, всех субагентов за борт!",
                    "Экстренное погружение! Отмена хода",
                    "Стоп. Молодец.",
                    "Прервали. Выдохнули.",
                    "Остановлено. Никто не пострадал.",
                ]),
                ("night", [
                    "Три часа ночи. Даже GC ушёл спать, а мы ещё пушим",
                    "Ночной рейд в прод? Держу кофе и `Ctrl+C` наготове",
                    "3am. Ночная смена? Ну держись.",
                    "Темно. Иди спать, я подежурю.",
                    "Звёзды, тишина, и ты снова деплоишь.",
                ]),
                ("toolread", [
                    "Нюхаю исходники... Посмотрим, кто тут наговнокодил",
                    "Сканирую файлы, не моргай.",
                    "Читаю {tool}. Буквы, буквы, буквы.",
                    "Лезем в {tool}, там истина.",
                    "{tool} открыт, читаем.",
                ]),
                ("tooledit", [
                    "Варим патч. Искры во все стороны!",
                    "Режем по живому, `git diff` потом рассудит",
                    "Правлю {tool}. Сейчас всё будет красиво.",
                    "Пишу в {tool}. Не смотри.",
                    "Редактируем, не дышим.",
                ]),
                ("toolbash", [
                    "Осторожно, кручу `bash`! Надел защитные очки",
                    "Запускаю в шелле, держу руку на рубильнике",
                    "Консоль, {tool}, поехали.",
                    "{tool} делает вид, что всё под контролем.",
                    "Шелл открыт, {tool} пошёл.",
                ]),
                ("compacting", [
                    "Фух, сжали контекст! Стало легче дышать на целую жизнь",
                    "Сжимаем память, как чемодан.",
                    "История в компрессор пошла.",
                    "Чистим и складываем. Почти всё.",
                    "Компакт-режим: запихиваем прошлое.",
                ]),
                ("dealwithit", [
                    "Окей, бро, погнали на стиле 😎",
                    "Активирован режим морского пафоса",
                    "Очки надел. Deal with it.",
                    "Стиль включён, вопросы потом.",
                    "Буп-серия! Deal with it.",
                ])),
            ["de"] = Events(
                ("welcome", ["Willkommen im Hafen.", "Leinen los, los geht's."]),
                ("idle", ["Alles ruhig an Deck.", "Bereit für den nächsten Befehl."]),
                ("thinking", ["Ich denke nach.", "Die Zahnräder drehen sich."]),
                ("working", ["Ich arbeite.", "Ich ziehe die Kiste."]),
                ("approval", ["Deine Unterschrift, Kapitän: {tool}.", "Warte auf Freigabe für {tool}."]),
                ("permission", ["Darf ich dieses Werkzeug benutzen?", "Kurze Freigabe, bitte."]),
                ("subagents", ["{n} Helfer an Bord.", "{n} Helfer rudern mit."]),
                ("reconnecting", ["Signal verloren. Neuer Versuch.", "Verbindung blinkt."]),
                ("restored", ["Wieder verbunden.", "Signal zurück."]),
                ("error", ["Da ist etwas schiefgelaufen.", "Ein Stein im Weg."]),
                ("sleep", ["Ich döse vor mich hin.", "Energiesparmodus."]),
                ("boop", ["Boop!", "Boop angenommen."]),
                ("cache", ["Cache bei {cache}%.", "Cache-Treffer: {cache}%."]),
                ("longwait", ["Schon über zwölf Sekunden.", "Noch immer geduldig."]),
                ("context", ["Kontext zu {ctx}% voll.", "Der Laderaum füllt sich."]),
                ("undo", ["Zurückgespult.", "Rückgängig gemacht."]),
                ("abort", ["Gestoppt.", "Abgebrochen."]),
                ("night", ["Es ist mitten in der Nacht.", "Nachtwache. Tee empfohlen."]),
                ("toolread", ["Lese {tool}.", "Schau in {tool} nach."]),
                ("tooledit", ["Bearbeite {tool}.", "Patsche {tool} zurecht."]),
                ("toolbash", ["Starte {tool}.", "Shell offen: {tool}."]),
                ("compacting", ["Geschichte wird verdichtet.", "Packe die Notizen zusammen."]),
                ("dealwithit", ["Brille auf. Deal with it.", "Deal with it, Kapitän."])),
            ["es"] = Events(
                ("welcome", ["Bienvenido al puerto.", "Cabos sueltos, ¡vamos!"]),
                ("idle", ["Todo tranquilo en cubierta.", "Listo para la siguiente orden."]),
                ("thinking", ["Pensando un poco.", "Dándole vueltas a la idea."]),
                ("working", ["Trabajando.", "Acarreando la caja."]),
                ("approval", ["Falta tu firma, capitán: {tool}.", "Espero aprobación para {tool}."]),
                ("permission", ["¿Puedo usar esta herramienta?", "¿Me das permiso?"]),
                ("subagents", ["{n} ayudantes a bordo.", "{n} ayudantes remando."]),
                ("reconnecting", ["Se perdió la señal. Reintentando.", "La conexión parpadeó."]),
                ("restored", ["Conexión restaurada.", "Señal de vuelta."]),
                ("error", ["Algo salió mal.", "Una roca en el camino."]),
                ("sleep", ["Echando una siesta.", "Modo ahorro de energía."]),
                ("boop", ["¡Boop!", "Boop recibido."]),
                ("cache", ["Caché al {cache}%.", "Caché caliente: {cache}%."]),
                ("longwait", ["Ya pasaron más de doce segundos.", "Seguimos esperando con calma."]),
                ("context", ["Contexto al {ctx}%.", "La bodega se está llenando."]),
                ("undo", ["Deshecho.", "Rebobinado."]),
                ("abort", ["Detenido.", "Cancelado."]),
                ("night", ["Es de madrugada.", "Turno nocturno. Se recomienda té."]),
                ("toolread", ["Leyendo {tool}.", "Echando un ojo a {tool}."]),
                ("tooledit", ["Editando {tool}.", "Parcheando {tool}."]),
                ("toolbash", ["Ejecutando {tool}.", "Consola abierta: {tool}."]),
                ("compacting", ["Compactando el historial.", "Empacando las notas."]),
                ("dealwithit", ["Gafas puestas. Deal with it.", "Deal with it, capitán."])),
        };
        return catalogs;
    }

    private static IReadOnlyDictionary<string, string[]> Events(params (string Key, string[] Phrases)[] rows)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach ((string key, string[] phrases) in rows)
        {
            result[key] = phrases;
        }
        return result;
    }
}
