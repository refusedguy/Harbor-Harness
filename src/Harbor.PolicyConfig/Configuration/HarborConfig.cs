using System.Text.Json.Serialization;
namespace Harbor.Application.Configuration;
/// <summary>
///     Harbor application configuration.
///     Stored at ~/.harbor/config.json. No env vars required.
/// </summary>
/// <remarks>
///     <para>
///         The config is composed of self-validating sections (see
///         <see cref="IdentityConfig" />, <see cref="ToolingConfig" />, etc.).
///         The flat string properties (<see cref="Provider" />, <see cref="Model" />,
///         <see cref="Agent" />, …) are kept for backward compatibility with the
///         many call sites and are computed/written through the typed sections.
///     </para>
///     <para>
///         Legacy fields written by the desktop <c>CommonConfig</c> writer
///         (<c>defaultProvider</c>, <c>defaultModel</c>, <c>onboardingCompleted</c>, …)
///         are normalised once during load (see <see cref="ConfigNormalizer" />),
///         never stored as duplicate public state.
///     </para>
/// </remarks>
public sealed class HarborConfig
{
    // #2568: the flat Provider / Model / Agent setters exist for backward
    // compatibility and keep their silent-fallback behavior. They used to throw
    // the TrySet* Result away; the reason is now kept here so a refused write is
    // diagnosable instead of invisible. Code that can act on a refusal should
    // call TrySet* and inspect the returned Result directly.
    private readonly List<string> _setFailures = new();

    /// <summary>Provider / model / agent selection.</summary>
    public IdentityConfig Identity { get; set; } = IdentityConfig.Default;

    /// <summary>UI + storage presentation preferences.</summary>
    public PresentationConfig Ui { get; set; } = PresentationConfig.Default;

    /// <summary>Compact typed UI settings (<c>settings</c> in config.json).</summary>
    public UserSettings Settings { get; set; } = UserSettings.Default;

    /// <summary>Plugin + builtin-tool toggles.</summary>
    public ToolingConfig Tooling { get; set; } = ToolingConfig.Default;

    /// <summary>Cost guardrail (USD). 0 = no limit.</summary>
    public CostConfig Cost { get; set; } = CostConfig.Default;

    /// <summary>Compaction tuning.</summary>
    public CompactionConfig Compaction { get; set; } = CompactionConfig.Default;

    /// <summary>
    ///     Ф8/A3: optional cheap model reference (<c>"provider/model"</c>) used
    ///     for background summarization (compaction). Empty/null → the primary
    ///     model summarizes (previous behavior).
    /// </summary>
    public string? SecondaryModel { get; set; }

    /// <summary>Run limits (max steps per agent run).</summary>
    public RunLimitsConfig Run { get; set; } = RunLimitsConfig.Default;

    /// <summary>
    ///     Tool-output budget: the inline budget per tool result and how long a
    ///     spilled output is kept (#1748).
    /// </summary>
    public ToolOutputConfig ToolOutput { get; set; } = ToolOutputConfig.Default;

    /// <summary>Persisted per-agent permission overrides (user decisions from Ask prompts).</summary>
    public Dictionary<string, List<PermissionRule>> Permissions { get; set; } = new();

    /// <summary>API keys per provider.</summary>
    public Dictionary<string, string> ApiKeys { get; set; } = new();

    /// <summary>Custom provider configs (path to JSON or inline).</summary>
    public Dictionary<string, ProviderConfigEntry> Providers { get; set; } = new();

    /// <summary>
    ///     The per-plugin configuration sections, keyed by plugin id (#1734).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A plugin's own settings live under <c>plugins.&lt;plugin-id&gt;</c>
    ///         and nowhere else. The section is kept exactly as the user wrote
    ///         it: what it means is the plugin's schema, and the schema
    ///         travels with the plugin, so the host does not interpret the
    ///         section here. The plugin pipeline checks it against that schema
    ///         before the plugin starts.
    ///     </para>
    ///     <para>
    ///         Keeping the section raw is what lets the configuration survive
    ///         a round trip: a section for a plugin this build does not have
    ///         is still the user's setting, and writing the configuration back
    ///         does not lose it.
    ///     </para>
    /// </remarks>
    public Dictionary<string, JsonElement> Plugins { get; set; } = new();

    /// <summary>
    ///     Experimental feature flags, keyed by flag name (<c>AGENT_MANAGER</c>,
    ///     etc.) with the raw switch value the user configured (#3397). A flag
    ///     is enabled only when <see cref="ExperimentalFlagPolicy.Evaluate" />
    ///     resolves it to <see cref="ExperimentalFlagDecision.Enabled" />;
    ///     an unrecognised value fails closed.
    /// </summary>
    public Dictionary<string, string> Experimental { get; set; } = new();

    /// <summary>Effective provider ID.</summary>
    [JsonIgnore]
    public string Provider
    {
        get => Identity.Provider?.Value ?? IdentityConfig.FallbackProvider;
        set => RecordSetFailure(TrySetProvider(value));
    }

    /// <summary>
    ///     Set the provider with diagnostics (ROP boundary #101). Invalid values
    ///     still fall back to unset (null → the built-in default) exactly like
    ///     the <see cref="Provider" /> setter, but the reason comes back as a
    ///     failure instead of being silently dropped.
    /// </summary>
    /// <param name="value">The candidate provider id string (may be null/blank).</param>
    /// <returns>Success, or failure with the parse reason.</returns>
    public Result TrySetProvider(string? value)
    {
        var r = ProviderId.TryCreate(value);
        Identity = r.IsSuccess
            ? Identity with { Provider = r.Value }
            : Identity with { Provider = null };
        return r.IsSuccess ? Result.Success() : r.ConvertFailure();
    }

    /// <summary>Effective model ID (provider/model form).</summary>
    [JsonIgnore]
    public string Model
    {
        get => Identity.Model?.ToString() ?? IdentityConfig.FallbackModel;
        set => RecordSetFailure(TrySetModel(value));
    }

    /// <summary>
    ///     Set the model with diagnostics (ROP boundary #101). Invalid values
    ///     still fall back to unset (null → the built-in default) exactly like
    ///     the <see cref="Model" /> setter, but the reason comes back as a
    ///     failure instead of being silently dropped.
    /// </summary>
    /// <param name="value">The candidate model string (provider/model form).</param>
    /// <returns>Success, or failure with the parse reason.</returns>
    public Result TrySetModel(string? value)
    {
        var r = ModelRef.TryParse(value);
        Identity = r.IsSuccess
            ? Identity with { Model = r.Value }
            : Identity with { Model = null };
        return r.IsSuccess ? Result.Success() : r.ConvertFailure();
    }

    /// <summary>
    ///     Effective agent (mode). Any name the agent registry holds, including one
    ///     a plugin contributed; falls back to
    ///     <see cref="IdentityConfig.FallbackAgent" /> when unset.
    /// </summary>
    /// <remarks>
    ///     The valid values are not enumerated: the set is the agent registry's, and
    ///     a comment that lists it is a list that goes stale the day a builtin agent
    ///     is added (#582).
    /// </remarks>
    [JsonIgnore]
    public string Agent
    {
        get => Identity.Agent?.Value ?? IdentityConfig.FallbackAgent;
        set => RecordSetFailure(TrySetAgent(value));
    }

    /// <summary>
    ///     Set the agent with diagnostics (ROP boundary #101). Invalid values
    ///     still fall back to unset (null → the built-in default) exactly like
    ///     the <see cref="Agent" /> setter, but the reason comes back as a
    ///     failure instead of being silently dropped.
    /// </summary>
    /// <param name="value">The candidate agent name string (may be null/blank).</param>
    /// <returns>Success, or failure with the parse reason.</returns>
    public Result TrySetAgent(string? value)
    {
        var r = AgentName.TryCreate(value);
        Identity = r.IsSuccess
            ? Identity with { Agent = r.Value }
            : Identity with { Agent = null };
        return r.IsSuccess ? Result.Success() : r.ConvertFailure();
    }

    /// <summary>
    ///     Parse reasons refused by the compatibility setters
    ///     (<see cref="Provider" />, <see cref="Model" />, <see cref="Agent" />)
    ///     on this instance (#2568). These are the <see cref="Result" /> failures
    ///     the setters used to discard: the setter still falls back to the
    ///     built-in default, but the reason is now observable. New code should
    ///     call <see cref="TrySetProvider" /> / <see cref="TrySetModel" /> /
    ///     <see cref="TrySetAgent" /> and inspect the returned result instead.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> SetFailures => _setFailures.AsReadOnly();

    /// <summary>
    ///     Keep the failure side of a compatibility setter's <see cref="Result" />
    ///     (#2568). A successful write adds nothing: this is an audit trail of
    ///     refusals, not a snapshot of the last assignment.
    /// </summary>
    private void RecordSetFailure(Result result)
    {
        if (result.IsFailure)
        {
            _setFailures.Add(result.Error);
        }
    }

    /// <summary>TUI renderer: cellforge, ansi, plain.</summary>
    [JsonIgnore]
    public string Tui
    {
        get => Ui.Tui;
        set => Ui = Ui with { Tui = value };
    }

    /// <summary>True when <see cref="Tui" /> was explicitly chosen by the user.</summary>
    [JsonIgnore]
    public bool TuiExplicit
    {
        get => Ui.TuiExplicit;
        set => Ui = Ui with { TuiExplicit = value };
    }

    /// <summary>Storage backend: jsonl, memory, sqlite.</summary>
    [JsonIgnore]
    public string Storage
    {
        get => Ui.Storage;
        set => Ui = Ui with { Storage = value };
    }

    /// <summary>Whether onboarding has been completed.</summary>
    [JsonIgnore]
    public bool Onboarded
    {
        get => Ui.Onboarded;
        set => Ui = Ui with { Onboarded = value };
    }

    /// <summary>
    ///     Enabled plugins. Snapshot-backed (#183): the getter returns the underlying
    ///     read-only list directly instead of copying per access. Do not mutate it.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> EnabledPlugins
    {
        get => Tooling.EnabledPlugins;
        set => Tooling = Tooling with
        {
            EnabledPlugins = value is null
                ? Array.Empty<string>()
                : new List<string>(value).AsReadOnly()
        };
    }

    /// <summary>
    ///     Disabled builtin tools. Snapshot-backed (#183): the getter returns the underlying
    ///     read-only list directly instead of copying per access. Do not mutate it.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> DisabledTools
    {
        get => Tooling.DisabledTools;
        set => Tooling = Tooling with
        {
            DisabledTools = value is null
                ? Array.Empty<string>()
                : new List<string>(value).AsReadOnly()
        };
    }

    /// <summary>Default max steps per agent run.</summary>
    [JsonIgnore]
    public int MaxSteps
    {
        get => Run.MaxSteps;
        set => Run = Run with { MaxSteps = value };
    }

    /// <summary>Cost limit per session (USD). 0 = no limit.</summary>
    [JsonIgnore]
    public decimal CostLimit
    {
        get => Cost.Limit;
        set => Cost = Cost with { Limit = value };
    }

    /// <summary>
    ///     Effective provider — the selected provider or the built-in default.
    /// </summary>
    [JsonIgnore]
    public string EffectiveProvider => Identity.EffectiveProvider.Value;

    /// <summary>
    ///     Effective model — the selected model or the provider default.
    ///     Falls back to the built-in default when neither resolves.
    /// </summary>
    /// <remarks>
    ///     CFE0001 found the previous `Identity.EffectiveModel().Value`, which
    ///     was the ONE genuinely unguarded <c>.Value</c> in production code:
    ///     <see cref="IdentityConfig.EffectiveModel" /> can fail (it ends in
    ///     <c>ModelRef.TryParse</c>), and this is an expression-bodied property
    ///     read on the startup path (<c>HarborComposeOptions</c>,
    ///     <c>ToolsCatalog</c>, <c>ReplRunner</c>), so a failure threw
    ///     <c>ResultFailureException</c> out of a getter during composition
    ///     root setup. <c>GetValueOrDefault</c> applies the fallback this
    ///     property's own summary already promises, and cannot throw.
    /// </remarks>
    [JsonIgnore]
    public string EffectiveModel =>
        Identity.EffectiveModel()
                .GetValueOrDefault(IdentityConfig.FallbackModelRef)
                .ToString();

    /// <summary>
    ///     Resolve an experimental flag through the policy gate (#3397), before
    ///     any feature reads it. A flag that was not configured, or that has a
    ///     blank value, is
    ///     <see cref="ExperimentalFlagDecision.Disabled" />; a malformed name or
    ///     value is reported as a failure by
    ///     <see cref="ExperimentalFlagPolicy.Evaluate" />.
    /// </summary>
    /// <param name="flag">The flag name, e.g. <c>AGENT_MANAGER</c>.</param>
    public Result<ExperimentalFlagDecision> EvaluateExperimentalFlag(string flag)
    {
        _ = Experimental.TryGetValue(flag, out string? raw);
        return ExperimentalFlagPolicy.Evaluate(flag, raw);
    }

    /// <summary>
    ///     Whether an experimental feature may be enabled. Fails closed: only an
    ///     explicitly enabled, well-formed flag returns <see langword="true" />.
    /// </summary>
    /// <param name="flag">The flag name, e.g. <c>AGENT_MANAGER</c>.</param>
    public bool IsExperimentalEnabled(string flag) =>
        EvaluateExperimentalFlag(flag)
            .GetValueOrDefault(ExperimentalFlagDecision.Disabled)
            is ExperimentalFlagDecision.Enabled;

    /// <summary>
    ///     Returns a default <see cref="HarborConfig" /> (kilocode provider,
    ///     tencent/hy3:free model, code agent, CellForge TUI, jsonl storage).
    /// </summary>
    public static HarborConfig Default => new();

    /// <summary>
    ///     Projects the composed sections back into the canonical persisted
    ///     <see cref="RawConfigDto" /> shape (flat fields + legacy aliases
    ///     for cross-app compatibility). Used by <see cref="JsonConfigStore" />
    ///     so a reload reads the same fields back via <see cref="ConfigNormalizer" />.
    /// </summary>
    public RawConfigDto ToRaw() => new()
    {
        Provider = Identity.Provider?.Value,
        Model = Identity.Model?.ToString(),
        Agent = Identity.Agent?.Value,
        Tui = Ui.Tui,
        TuiExplicit = Ui.TuiExplicit ? true : null,
        Storage = Ui.Storage,
        Onboarded = Ui.Onboarded,
        // Persist the CellForge section (nested under `ui`) only when it
        // diverges from defaults — keeps config.json free of knob noise for
        // users who never touched it.
        Ui = Ui.CellForge == CellForgeUiConfig.Default ? null : new UiRawDto { CellForge = Ui.CellForge },
        Settings = Settings == UserSettings.Default ? null : UserSettingsRaw.FromSettings(Settings),
        DefaultProvider = Identity.Provider?.Value,
        DefaultModel = Identity.Model?.ToString(),
        OnboardingCompleted = Ui.Onboarded,
        StorageBackend = Ui.Storage,
        ApiKeys = ApiKeys,
        Providers = Providers,
        EnabledPlugins = Tooling.EnabledPlugins.ToList(),
        DisabledTools = Tooling.DisabledTools.ToList(),
        // Persist only when the user changed it from the default, matching the
        // other knobs, and write the value unchanged so a save never flips it.
        AutoReloadPlugins = Tooling.AutoReloadPlugins == ToolingConfig.Default.AutoReloadPlugins
            ? null
            : Tooling.AutoReloadPlugins,
        MaxSteps = Run.MaxSteps,
        // #1756: the repeat-guard threshold is written only when it diverges
        // from the default — same "no knob noise in config.json" rule the
        // CellForge section follows.
        RepeatToolThreshold = Run.RepeatToolThreshold == RunLimitsConfig.Default.RepeatToolThreshold
            ? null
            : Run.RepeatToolThreshold,
        CostLimit = Cost.Limit,
        Compaction = Compaction,
        SecondaryModel = SecondaryModel,
        // Persist the tool-output budget only when it diverges from the
        // defaults — keeps config.json free of knob noise for users who never
        // touched it.
        ToolOutput = ToolOutput == ToolOutputConfig.Default ? null : ToolOutput,
        Permissions = Permissions.Count == 0 ? null : Permissions,
        // The per-plugin sections are kept as the user wrote them (#1734), so
        // they are written back unchanged. A section for a plugin this build
        // does not have survives the round trip: it is still the user's
        // setting, and dropping it would be the host losing data it never
        // owned.
        Plugins = Plugins.Count == 0 ? null : Plugins,
        // #3397: keep the experimental switches empty by default so a config
        // that never touched them serialises byte-for-byte as before.
        Experimental = Experimental.Count == 0 ? null : new Dictionary<string, string>(Experimental),
    };

    /// <summary>
    ///     Validate every section. Aggregates all errors into a single failure
    ///     message so the config store can surface them instead of silently
    ///     falling back to defaults.
    /// </summary>
    /// <remarks>
    ///     ROP-B П.14: the manual errors[] + join aggregation is exactly
    ///     <see cref="Result.Combine(IEnumerable{Result})" /> — every failure
    ///     joined with "; " by the standard combinator, so adding a section
    ///     cannot let the join format drift.
    /// </remarks>
    public Result<HarborConfig> Validate()
    {
        var sections = new List<Result>(capacity: 8 + Providers.Count)
        {
            Identity.EffectiveModel(),
            Tooling.Validate(),
            Cost.Validate(),
            Compaction.Validate(),
            Ui.Validate(),
            ValidateSettings(),
            Run.Validate(),
            ToolOutput.Validate()
        };

        // Cold path (config load) — plain enumeration is fine here.
        foreach (var entry in Providers.Values)
        {
            sections.Add(entry.Validate());
        }

        // #1734: a plugin id is a path segment, so it has to BE one. An id with
        // a dot in it would make `plugins.a.b` ambiguous between a plugin
        // called `a.b` and a setting called `b` of a plugin called `a`, and the
        // host would have to guess which one the user meant.
        foreach (var entry in Plugins)
        {
            sections.Add(ValidatePluginId(entry.Key));
        }

        // #3397: an experimental flag is gated through Evaluate BEFORE a
        // feature can enable it. Every configured flag is evaluated here, so a
        // malformed name or a typo in the value fails config validation instead
        // of silently leaving an unfinished feature half-enabled.
        foreach (string flag in Experimental.Keys)
        {
            _ = Experimental.TryGetValue(flag, out string? raw);
            sections.Add(ExperimentalFlagPolicy.Evaluate(flag, raw).Map(static _ => true));
        }

        return Result.Combine(sections).Map(() => this);
    }

    private Result ValidateSettings() =>
        Settings is null ? Result.Failure("settings must not be null") : Settings.Validate();

    /// <summary>
    ///     Check that a plugin id can be used as a path segment.
    /// </summary>
    /// <param name="pluginId">The plugin id, as written in the configuration file.</param>
    /// <returns>Success, or a failure naming the id.</returns>
    private static Result ValidatePluginId(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return Result.Failure("plugins: a plugin id must not be empty");
        }

        if (pluginId.Contains('.') || pluginId.Contains(':'))
        {
            return Result.Failure(
                $"plugins.{pluginId}: a plugin id must not contain '.' or ':'. The section path "
                + "plugins.<id>.<setting> has to name exactly one plugin");
        }

        return Result.Success();
    }
}
