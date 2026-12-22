using System.Globalization;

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

        text = phrase!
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

        if (name is "edit" or "write" or "patch" or "apply_patch" or "notebook" or "multi_edit"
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
                    "{n} helpers on deck.",
                    "{n} subagents are rowing.",
                    "Crew of {n} is on the job.",
                    "{n} little boats left the harbor.",
                    "{n} extra pairs of hands are working.",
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
                    "{n} помощников на борту.",
                    "{n} субагентов гребут.",
                    "Бригада из {n} уже в пути.",
                    "{n} лодок вышли из гавани.",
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
                    "Распустил {N} субагентов — сижу, пью чай, делаю вид тимлида",
                    "{N} матросов на палубе копают репо одновременно!",
                    "Мультипоточный разнос пошёл, капитан.",
                    "{N} субагентов гребут, не спрашивают.",
                    "Бригада {N} человек уже потеет.",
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
                    "Ночная смена? Ну держись.",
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
