// #1748: the tool-output spill defaults live in Harbor.Abstractions.Tools, the
// one tool type the configuration family references — the inline budget and
// the spill TTL are policy numbers that BOTH the configuration default and the
// context boundary read, and a second spelling of them would drift.
using Harbor.Abstractions.Tools;

namespace Harbor.Application.Configuration;
/// <summary>
///     Provider / model / agent identity selection.
///     Replaces the flat <c>Provider</c>/<c>Model</c>/<c>Agent</c> string fields
///     of the legacy <see cref="HarborConfig" /> with strongly-typed value objects.
/// </summary>
public sealed record IdentityConfig(
    ProviderId? Provider,
    ModelRef? Model,
    AgentName? Agent)
{
    public const string FallbackProvider = "kilocode";
    public const string FallbackModel = "kilocode/tencent/hy3:free";

    /// <summary>
    ///     The agent a session gets when nobody named one.
    /// </summary>
    /// <remarks>
    ///     #683: derived from <see cref="AgentName.Fallback" /> rather than spelled
    ///     again. The UI slice (<c>Harbor.Ui.Framework.Sessions</c>) decides which agent
    ///     is the default and cannot reference this assembly, so it reads the constant in
    ///     <c>Harbor.Abstractions.Contracts</c> — the innermost layer, where both sides
    ///     meet. Two layers declaring the same policy means the day one is renamed and
    ///     the other is not, the core and the UI disagree about the default agent and
    ///     nothing reports it.
    /// </remarks>
    public const string FallbackAgent = AgentName.Fallback;

    /// <summary>
    ///     The typed form of <see cref="FallbackModel" />, parsed from it rather than
    ///     spelled again.
    /// </summary>
    /// <remarks>
    ///     #599: this constant used to be spelled a SECOND time seven lines below, with
    ///     the model half recovered by <c>"tencent/hy3:free".Split('/')[1]</c> — an
    ///     expression that yields <c>"hy3:free"</c>, so the two copies disagreed and a
    ///     default install rendered one model id while the constant promised another.
    ///     That raw split was also unguarded and count-unlimited, so it silently
    ///     truncated any multi-segment model id (<c>kilo-auto/free</c> became
    ///     <c>kilo-auto</c>). <c>ModelRef.TryParse</c> is the only function in
    ///     the repo written to read a <c>provider/model</c> reference — it splits with
    ///     count 2, so every model segment survives — so the default goes through it.
    ///     <para>
    ///         The value itself (<c>tencent/hy3:free</c>) is the one
    ///         <c>providers/kilocode.json</c> declares as the gateway's
    ///         <c>defaultModel</c>, which is where <see cref="ProviderPresets" /> projects
    ///         it from; a test ties the two together.
    ///     </para>
    /// </remarks>
    public static readonly ModelRef FallbackModelRef = ParseFallbackModel();

    // #195: fresh instance per access — a shared static would turn any
    // future mutable member into a process-wide global variable. The two
    // members below are immutable value objects, so sharing them is value
    // semantics, not shared mutable state.
    public static IdentityConfig Default => new(
        ProviderId.Create(FallbackProvider),
        FallbackModelRef,
        AgentName.Create(FallbackAgent));

    public ProviderId EffectiveProvider => Provider ?? ProviderId.Create(FallbackProvider);

    public AgentName EffectiveAgent => Agent ?? AgentName.Create(FallbackAgent);

    /// <summary>
    ///     Effective model — uses the explicit <see cref="Model" /> when set,
    ///     otherwise falls back to the default model for the effective provider.
    /// </summary>
    public Result<ModelRef> EffectiveModel()
    {
        if (Model is not null) return Result.Success(Model);
        var preset = ProviderPresets.Find(EffectiveProvider.Value);
        if (preset is not null)
            return ModelRef.TryParse($"{EffectiveProvider}/{preset.DefaultModel}");
        return ModelRef.TryParse($"{EffectiveProvider}/default");
    }

    /// <summary>
    ///     Turn <see cref="FallbackModel" /> into a <see cref="ModelRef" />. Total by
    ///     construction: the happy path is the parse, and the shape the constant is
    ///     required to keep is pinned by a test.
    /// </summary>
    private static ModelRef ParseFallbackModel()
    {
        var parsed = ModelRef.TryParse(FallbackModel);
        if (parsed.IsSuccess)
            return parsed.Value;

        // Unreachable while the constant holds its "provider/model" shape. Falling
        // back to the whole constant as the model id keeps this path total — a throw
        // in a static initializer would reach callers as a TypeInitializationException
        // from IdentityConfig.Default, which the startup path of every app reads.
        return ModelRef.Create(ProviderId.Create(FallbackProvider), FallbackModel);
    }
}

/// <summary>
///     Plugin + builtin-tool toggles.
/// </summary>
public sealed record ToolingConfig(
    IReadOnlyList<string> EnabledPlugins,
    IReadOnlyList<string> DisabledTools,
    [property: JsonPropertyName("autoReloadPlugins")] bool AutoReloadPlugins = true)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static ToolingConfig Default => new(
        Array.Empty<string>(),
        Array.Empty<string>(),
        AutoReloadPlugins: true);

    public Result<ToolingConfig> Validate()
    {
        if (EnabledPlugins is null) return Result.Failure<ToolingConfig>("tooling.enabledPlugins must not be null");
        if (DisabledTools is null) return Result.Failure<ToolingConfig>("tooling.disabledTools must not be null");
        return Result.Success(this);
    }
}

/// <summary>
///     Cost guardrail for a session run.
/// </summary>
public sealed record CostConfig(decimal Limit)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static CostConfig Default => new(10m);

    public Result<CostConfig> Validate()
    {
        if (Limit < 0) return Result.Failure<CostConfig>("cost.limit must be >= 0");
        return Result.Success(this);
    }
}

/// <summary>
///     Compaction tuning.
/// </summary>
public sealed record CompactionConfig(
    [property: JsonPropertyName("reserveTokens")] int ReserveTokens,
    [property: JsonPropertyName("keepRecentTokens")] int KeepRecentTokens,
    [property: JsonPropertyName("tailTurns")] int TailTurns)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static CompactionConfig Default => new(16384, 20000, 2);

    public Result<CompactionConfig> Validate()
    {
        // #799: the accumulator is created by the first violation, not on entry.
        // It used to be `new List<string>(3)` above the predicates, and
        // List<T>'s capacity ctor allocates the backing array inside the ctor —
        // so the well-formed config, which is the shape CompactionConfig.Default
        // already has, paid for a List and a string[3] and dropped both having
        // added nothing. `errors is null` IS the "nothing wrong" test now, which
        // is why the three predicates are not also spelled a second time in a
        // guard ladder in front of them: a rule written twice is a rule that
        // will one day be honoured once (see FallbackModel above, and #599).
        //
        // The message still names EVERY violation, not just the first. That is
        // deliberate, and it is the reason this is not the guard ladder the four
        // sibling Validate methods use: HarborConfig.Validate joins this into
        // one failure the config store shows the user, so reporting one bad
        // field per reload would turn one edit into three.
        List<string>? errors = null;
        if (ReserveTokens <= 0) (errors ??= new List<string>(3)).Add("compaction.reserveTokens must be > 0");
        if (KeepRecentTokens <= 0) (errors ??= new List<string>(3)).Add("compaction.keepRecentTokens must be > 0");
        if (TailTurns <= 0) (errors ??= new List<string>(3)).Add("compaction.tailTurns must be > 0");
        return errors is null
            ? Result.Success(this)
            : Result.Failure<CompactionConfig>(string.Join("; ", errors));
    }
}

/// <summary>
///     CellForge renderer tuning (<c>ui.consoleEx</c> in config.json). The
///     CellForge path itself is selected by <c>tui: "consoleex"</c> or the
///     <c>HARBOR_TUI=consoleex</c> env var; this section is its kill-switch
///     and frame-wrapper knob.
/// </summary>
/// <param name="Enabled">
///     Master switch for the CellForge interactive renderer. When explicitly
///     <c>false</c>, a <c>tui: "consoleex"</c> selection falls back to the
///     legacy ANSI renderer with a log line instead of failing.
/// </param>
/// <param name="SyncUpdates">
///     Wrap frames in the synchronized-update pair <c>CSI ?2026 h/l</c>
///     (DECSYNC). Terminals without support simply ignore the sequence; the
///     probe refines this later, the config is the safe default.
/// </param>
public sealed record CellForgeUiConfig(
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("syncUpdates")] bool SyncUpdates = true)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static CellForgeUiConfig Default => new();
}

/// <summary>
///     UI / storage presentation preferences.
/// </summary>
/// <param name="Tui">
///     Renderer id. The product ships <c>ansi</c>, <c>plain</c> and
///     <c>cellforge</c> (legacy alias <c>consoleex</c>); the contributed
///     Spectre family adds <c>spectre</c>, <c>fullscreen</c>,
///     <c>spectre-tui</c>, <c>terminal-gui</c>, <c>termina</c>, <c>razor</c>
///     and <c>sixel</c> when it is compiled in. An unknown id is NOT a
///     config error: the TUI backend registry resolves it through its single
///     fallback rule and logs a warning naming the requested id. The
///     vendored <c>nickconsoleex</c> backend left the product, so that id
///     now falls back like any other unknown value.
/// </param>
/// <param name="Storage">Session store id: <c>jsonl</c>, <c>memory</c>, <c>sqlite</c>.</param>
/// <param name="Onboarded">Whether the first-run wizard has been completed.</param>
public sealed record PresentationConfig(
    string Tui,
    string Storage,
    bool Onboarded)
{
    /// <summary>CellForge renderer section — defaults apply when absent.</summary>
    [JsonPropertyName("consoleEx")]
    public CellForgeUiConfig CellForge { get; init; } = CellForgeUiConfig.Default;

    /// <summary>
    ///     True when <see cref="Tui" /> came from a deliberate user selection
    ///     (<c>/tui</c> or <c>/config set tui</c>). Legacy configs persisted
    ///     the old default <c>ansi</c> on every save without recording a choice;
    ///     this marker keeps a new explicit line-mode selection authoritative
    ///     while unmarked legacy defaults migrate to CellForge.
    /// </summary>
    [JsonIgnore]
    public bool TuiExplicit { get; init; }

    // #195: fresh instance per access (see IdentityConfig.Default).
    // The nested CellForge snapshot is immutable (two bools), so sharing
    // the value is safe; the outer record is never the same reference twice.
    public static PresentationConfig Default => new("cellforge", "jsonl", false);

    /// <summary>
    ///     True for the line-mode renderer ids that older builds wrote into
    ///     <c>config.json</c> as defaults (<c>ansi</c>, <c>plain</c>).
    /// </summary>
    public static bool IsLegacyLineDefaultTui(string? tui) =>
        string.Equals(tui?.Trim(), "ansi", StringComparison.OrdinalIgnoreCase)
        || string.Equals(tui?.Trim(), "plain", StringComparison.OrdinalIgnoreCase);

    public Result<PresentationConfig> Validate()
    {
        if (string.IsNullOrWhiteSpace(Tui))
            return Result.Failure<PresentationConfig>("ui.tui must not be empty");
        if (string.IsNullOrWhiteSpace(Storage))
            return Result.Failure<PresentationConfig>("ui.storage must not be empty");
        return Result.Success(this);
    }
}

/// <summary>
///     Per-agent run limits.
/// </summary>
/// <param name="MaxSteps">The step budget of a run (the turn ceiling).</param>
/// <param name="DefaultMaxSteps">The step budget a default install runs with.</param>
/// <param name="RepeatToolThreshold">
///     The count of CONSECUTIVE identical tool calls after which the repeat
///     guard (#1756) tells the model that it is repeating itself. Zero turns
///     the guard off.
/// </param>
public sealed record RunLimitsConfig(
    int MaxSteps,
    int DefaultMaxSteps = 50,
    int RepeatToolThreshold = AgentDefinition.DefaultRepeatToolThreshold)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static RunLimitsConfig Default => new(50);

    public Result<RunLimitsConfig> Validate()
    {
        if (MaxSteps is < 1 or > 1000)
            return Result.Failure<RunLimitsConfig>("run.maxSteps must be in [1, 1000]");
        if (RepeatToolThreshold < 0)
            return Result.Failure<RunLimitsConfig>(
                "run.repeatToolThreshold must be >= 0 (0 turns the repeat guard off)");
        return Result.Success(this);
    }
}

/// <summary>
///     User-supplied provider config entry (overrides the bundled JSON presets).
/// </summary>
public sealed record ProviderConfigEntry(
    [property: JsonPropertyName("baseUrl")] string BaseUrl,
    [property: JsonPropertyName("apiType")] string ApiType,
    [property: JsonPropertyName("modelsUrl")] string? ModelsUrl)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static ProviderConfigEntry Default => new(string.Empty, "openai-compatible", null);

    public Result<ProviderConfigEntry> Validate()
    {
        if (string.IsNullOrWhiteSpace(ApiType))
            return Result.Failure<ProviderConfigEntry>("provider.apiType must not be empty");
        return Result.Success(this);
    }
}

/// <summary>
///     The tool-output budget: how much of a tool result stays inline in the
///     model context, and how long a spilled output is kept (issue #1748).
/// </summary>
/// <param name="SpillMaxChars">
///     The inline budget per tool result, in characters. A result longer than
///     this is written to Harbor's private spill area, and the model receives
///     a preview plus the locator to read the rest back. Zero spills every
///     result; a value above any result's length keeps everything inline.
/// </param>
/// <param name="SpillTtlHours">
///     How long a session's spill directory is kept, in hours. The full output
///     also lives in the session log — the file exists so the model can
///     re-read it during the run.
/// </param>
/// <remarks>
///     <para>
///         <b>How this budget relates to the run budgets (#1557).</b> The run
///         budgets in <c>RunBudgetCaps</c> bound the run as a whole: the
///         tokens it spends, the money it costs, the output bytes it streams.
///         This one bounds a SINGLE tool result on its way INTO the context,
///         and it is the one that decides whether the model can still read what
///         the tool produced. The two are complements, not alternatives: a
///         spilled output costs the context nothing but the preview, so the
///         run's token budget stretches further, while the run budget still
///         stops a runaway agent from spending forever.
///     </para>
/// </remarks>
public sealed record ToolOutputConfig(
    [property: JsonPropertyName("spillMaxChars")] int SpillMaxChars,
    [property: JsonPropertyName("spillTtlHours")] int SpillTtlHours)
{
    // #195: fresh instance per access (see IdentityConfig.Default).
    public static ToolOutputConfig Default => new(
        ToolOutputSpillPolicy.DefaultMaxInlineChars,
        ToolOutputSpillPolicy.DefaultTtlHours);

    public Result<ToolOutputConfig> Validate()
    {
        if (SpillMaxChars < 0)
            return Result.Failure<ToolOutputConfig>("toolOutput.spillMaxChars must be >= 0");
        if (SpillTtlHours < 1)
            return Result.Failure<ToolOutputConfig>("toolOutput.spillTtlHours must be >= 1");
        return Result.Success(this);
    }
}
