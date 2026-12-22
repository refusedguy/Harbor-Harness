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
}

/// <summary>
/// 100% local mascot quip engine: phrase selection, per-event and global
/// cooldowns, auto-hide, and contextual threshold rules. No LLM or network
/// call is made; the clock is injectable for deterministic tests.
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

    private static readonly MascotQuips DisabledInstance = new(MascotQuipMode.Off, "auto", MascotPack.BuiltIn, TimeProvider.System);

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> BuiltIn =
        BuildBuiltIn();

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly long[] _eventLastMs = new long[18];
    private readonly int[] _eventCursor = new int[18];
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

    /// <summary>Reconfigures mode, locale and pack; clears the bubble when turned off.</summary>
    public void Update(MascotQuipMode mode, string locale, MascotPack? pack = null)
    {
        lock (_gate)
        {
            _mode = mode;
            _locale = string.IsNullOrWhiteSpace(locale) ? "auto" : locale.Trim().ToLowerInvariant();
            if (pack is not null)
            {
                _pack = pack;
            }

            if (mode == MascotQuipMode.Off)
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
                int cursor = _eventCursor[(int)evt]++;
                phrase = packPhrases[Math.Abs(cursor) % packPhrases.Count];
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

            if (BuiltIn.TryGetValue(builtInLocale, out var builtInEvents)
                && builtInEvents.TryGetValue(eventKey, out string[]? phrases)
                && phrases.Length > 0)
            {
                int cursor = _eventCursor[(int)evt]++;
                phrase = phrases[Math.Abs(cursor) % phrases.Length];
                language = builtInLocale;
            }
        }

        if (string.IsNullOrWhiteSpace(phrase))
        {
            return false;
        }

        text = phrase!
            .Replace("{n}", count > 0 ? count.ToString(CultureInfo.InvariantCulture) : "1", StringComparison.Ordinal)
            .Replace("{name}", _pack.Name, StringComparison.Ordinal);
        if (text.Length > 140)
        {
            text = text[..140];
        }

        return true;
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
        }

        return "idle";
    }

    // ── Contextual reactions ───────────────────────────────────────────────

    /// <summary>Cache hit quip fires only when percent is strictly above 85%.</summary>
    public bool OnCacheHit(double percent) =>
        percent > CacheThresholdPercent && Trigger(MascotQuipEvent.CacheHit, (int)Math.Round(percent));

    /// <summary>Context pressure quip fires only when percent is strictly above 80%.</summary>
    public bool OnContextUsage(double percent) =>
        percent > ContextThresholdPercent && Trigger(MascotQuipEvent.ContextHigh, (int)Math.Round(percent));

    /// <summary>Waiting quip fires once after more than 12 seconds of waiting.</summary>
    public bool OnWaiting(long waitedMs) =>
        waitedMs > LongWaitThresholdMs && Trigger(MascotQuipEvent.LongWait);

    /// <summary>Sub-agent quip includes the active count via <c>{n}</c>.</summary>
    public bool OnSubagents(int count) =>
        count > 0 && Trigger(MascotQuipEvent.Subagents, count);

    public bool OnPermissionRequest() => Trigger(MascotQuipEvent.Permission);
    public bool OnApprovalRequest() => Trigger(MascotQuipEvent.Approval);
    public bool OnConnectionLost() => Trigger(MascotQuipEvent.Reconnecting);
    public bool OnConnectionRestored() => Trigger(MascotQuipEvent.Restored);
    public bool OnUndo() => Trigger(MascotQuipEvent.Undo);
    public bool OnAbort() => Trigger(MascotQuipEvent.Abort);
    public bool OnBoop() => Trigger(MascotQuipEvent.Boop, 0, force: false);
    public bool OnWelcome() => Trigger(MascotQuipEvent.Welcome, 0, force: true);
    public bool OnError() => Trigger(MascotQuipEvent.Error);
    public bool OnSleep() => Trigger(MascotQuipEvent.Sleep);

    /// <summary>Night easter egg window: 01:00-05:00 local UTC clock.</summary>
    public static bool IsNightWindow(int hour) => hour is >= 1 and < 5;

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> BuildBuiltIn()
    {
        var catalogs = new Dictionary<string, IReadOnlyDictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = Events(
                ("welcome", ["Welcome aboard. Small ship, big harbor.", "Tea is hot. Prompt is ready."]),
                ("idle", ["All quiet on deck.", "Waiting for your next move."]),
                ("thinking", ["Thinking. Not staring into the void.", "Chewing on that thought."]),
                ("working", ["On it. Carrying the crate.", "Working. No drama."]),
                ("approval", ["A signature would be lovely.", "Your call, captain."]),
                ("permission", ["Permission? I promise to be careful.", "May I touch that tool?"]),
                ("subagents", ["{n} helpers on deck.", "{n} subagents are rowing."]),
                ("reconnecting", ["Signal dropped. Reeling the cable back.", "Lost the line. Trying again."]),
                ("restored", ["Back online. Carry on.", "Signal restored. Good as new."]),
                ("error", ["That one hit a rock.", "Error. We patch and sail on."]),
                ("sleep", ["Dozing. Wake me when it matters.", "Lights low. Eyes half closed."]),
                ("boop", ["Boop!", "Boop received. Squeak approved."]),
                ("cache", ["Cache hit {n}%. That was cheap.", "Cache is warm at {n}%."]),
                ("longwait", ["Twelve seconds feels longer from down here.", "Still waiting. Still calm."]),
                ("context", ["Context is {n}% full. Maybe tidy up.", "The hold is filling up."]),
                ("undo", ["Rewound. No witnesses.", "Undone. Fresh page."]),
                ("abort", ["Stopped on your word.", "Aborting. Breath restored."]),
                ("night", ["It is the middle of the night. Go to sleep.", "Night watch is on. Tea recommended."])),
            ["ru"] = Events(
                ("welcome", ["Добро пожаловать в гавань.", "Чай горячий, промпт готов."]),
                ("idle", ["Тихо на палубе.", "Ждём твой следующий ход."]),
                ("thinking", ["Думаю, а не в пустоту смотрю.", "Мыслим потихоньку."]),
                ("working", ["Работаю. Тащу ящик.", "Делаю. Без драмы."]),
                ("approval", ["Тут подпись бы не помешала.", "Твоё слово, капитан."]),
                ("permission", ["Разрешение? Обещаю аккуратно.", "Можно взять этот инструмент?"]),
                ("subagents", ["{n} помощников на борту.", "{n} субагентов гребут."]),
                ("reconnecting", ["Связь пропала. Тянем кабель обратно.", "Связи нет. Пробуем снова."]),
                ("restored", ["Снова на связи. Продолжаем.", "Сигнал вернулся. Всё как было."]),
                ("error", ["Камень на пути. Пройдём.", "Ошибка. Залатаем и дальше."]),
                ("sleep", ["Дремлю. Разбуди, когда важно.", "Свет приглушён. Глаза наполовину."]),
                ("boop", ["Буп!", "Буп принят. Писк одобрен."]),
                ("cache", ["Кэш попал на {n}%. Дёшево.", "Кэш тёплый: {n}%."]),
                ("longwait", ["Двенадцать секунд снизу кажутся дольше.", "Ждём. Спокойно."]),
                ("context", ["Контекст заполнен на {n}%. Может, почистим?", "Трюм наполняется."]),
                ("undo", ["Отмотали. Свидетелей нет.", "Отменено. Чистый лист."]),
                ("abort", ["Остановились по твоему слову.", "Прерываем. Выдох."]),
                ("night", ["Ночь на дворе. Пора спать.", "Ночная вахта. Чай рекомендуем."])),
            ["ru-memes"] = Events(
                ("welcome", ["Гавань открыта, погнали.", "Ладно, поехали."]),
                ("idle", ["Сидим, ждём.", "Тишина. Подозрительно."]),
                ("thinking", ["Тупо думаем.", "Мозг скрипит, но работает."]),
                ("working", ["Работаем, не трогай.", "Тащу, тащу."]),
                ("approval", ["Ну? Подписывай.", "Разрешение дали, чё стоим."]),
                ("permission", ["Дай добро, всё будет чётко.", "Не боись, инструмент не укусит."]),
                ("subagents", ["{n} стажёров на борту.", "{n} помощников, щас всё сделаем."]),
                ("reconnecting", ["Связь моргнула. Терпим.", "Сеть легла, встаём."]),
                ("restored", ["Поднялись. Погнали дальше.", "Связь вернулась, живы."]),
                ("error", ["Ну приехали.", "Ошибочка. Бывает."]),
                ("sleep", ["Сплю. Не буди без дела.", "Режим энергосбережения."]),
                ("boop", ["Буп! Ты чё делаешь.", "Буп. Принято."]),
                ("cache", ["Кэш {n}%. Щедро.", "Попали в кэш, {n}%."]),
                ("longwait", ["12 секунд? Это уже не смешно.", "Долго. Но мы держимся."]),
                ("context", ["Контекст {n}%. Скоро вещи выносить.", "Память забита, {n}%."]),
                ("undo", ["Отмотали, как будто не было.", "Отмена, никто не видел."]),
                ("abort", ["Стоп. Молодец.", "Прервали. Выдохнули."]),
                ("night", ["Ночь. Спи уже.", "Час ночи, а ты тут."])),
            ["de"] = Events(
                ("welcome", ["Willkommen im Hafen."]),
                ("idle", ["Alles ruhig an Deck."]),
                ("thinking", ["Ich denke nach."]),
                ("working", ["Ich arbeite."]),
                ("approval", ["Deine Unterschrift, Kapitän."]),
                ("permission", ["Darf ich dieses Werkzeug benutzen?"]),
                ("subagents", ["{n} Helfer an Bord."]),
                ("reconnecting", ["Signal verloren. Neuer Versuch."]),
                ("restored", ["Wieder verbunden."]),
                ("error", ["Da ist etwas schiefgelaufen."]),
                ("sleep", ["Ich döse vor mich hin."]),
                ("boop", ["Boop!"]),
                ("cache", ["Cache bei {n}%."]),
                ("longwait", ["Schon über zwölf Sekunden."]),
                ("context", ["Kontext zu {n}% voll."]),
                ("undo", ["Zurückgespult."]),
                ("abort", ["Gestoppt."]),
                ("night", ["Es ist mitten in der Nacht."])),
            ["es"] = Events(
                ("welcome", ["Bienvenido al puerto."]),
                ("idle", ["Todo tranquilo en cubierta."]),
                ("thinking", ["Pensando un poco."]),
                ("working", ["Trabajando."]),
                ("approval", ["Falta tu firma, capitán."]),
                ("permission", ["¿Puedo usar esta herramienta?"]),
                ("subagents", ["{n} ayudantes a bordo."]),
                ("reconnecting", ["Se perdió la señal. Reintentando."]),
                ("restored", ["Conexión restaurada."]),
                ("error", ["Algo salió mal."]),
                ("sleep", ["Echando una siesta."]),
                ("boop", ["¡Boop!"]),
                ("cache", ["Caché al {n}%."]),
                ("longwait", ["Ya pasaron más de doce segundos."]),
                ("context", ["Contexto al {n}%."]),
                ("undo", ["Deshecho."]),
                ("abort", ["Detenido."]),
                ("night", ["Es de madrugada."])),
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
