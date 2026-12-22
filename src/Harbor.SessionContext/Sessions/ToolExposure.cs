using System.Collections.Frozen;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;

namespace Harbor.Application.Sessions;

/// <summary>
///     Configuration for the lazy tool table. The default keeps the essential
///     workspace tools active and loads a bounded, deterministically ranked set
///     of specialized tools for the session.
/// </summary>
public sealed record ToolExposureSettings
{
    /// <summary>Environment opt-out switch; <c>0</c>, <c>false</c>, <c>off</c> or <c>no</c> disables lazy tools.</summary>
    public const string LazyToolsEnvVar = "HARBOR_LAZY_TOOLS";

    /// <summary>Environment override for the specialized tool cap.</summary>
    public const string MaxSpecializedEnvVar = "HARBOR_LAZY_TOOL_TOP_N";

    /// <summary>Comma-separated environment allow-list of deferred tool names to load.</summary>
    public const string AlwaysLoadEnvVar = "HARBOR_LAZY_LOAD_TOOLS";

    /// <summary>Default number of specialized tools promoted into the active API tool table.</summary>
    public const int DefaultMaxSpecializedTools = 8;

    /// <summary>Whether the lazy tool table is enabled.</summary>
    public bool LazyToolsEnabled { get; init; } = true;

    /// <summary>Maximum number of non-baseline tools promoted into the API tool table.</summary>
    public int MaxSpecializedTools { get; init; } = DefaultMaxSpecializedTools;

    /// <summary>Tool names that are always promoted, regardless of rank or cap.</summary>
    public IReadOnlyList<string> AlwaysLoad { get; init; } = Array.Empty<string>();

    private static readonly ToolExposureSettings DefaultSettings = new();
    private static readonly ToolExposureSettings DisabledSettings = new() { LazyToolsEnabled = false };

    /// <summary>The default settings.</summary>
    public static ToolExposureSettings Default => DefaultSettings;

    /// <summary>Settings that disable lazy tools and keep the full tool table.</summary>
    public static ToolExposureSettings Disabled => DisabledSettings;

    /// <summary>Read settings from the process environment.</summary>
    public static ToolExposureSettings FromEnvironment() =>
        Parse(
            Environment.GetEnvironmentVariable(LazyToolsEnvVar),
            Environment.GetEnvironmentVariable(MaxSpecializedEnvVar),
            Environment.GetEnvironmentVariable(AlwaysLoadEnvVar));

    /// <summary>Parse the three lazy-tool settings from raw values.</summary>
    public static ToolExposureSettings Parse(
        string? rawEnabled,
        string? rawMax,
        string? rawLoad)
    {
        if (string.IsNullOrWhiteSpace(rawEnabled)
            && string.IsNullOrWhiteSpace(rawMax)
            && string.IsNullOrWhiteSpace(rawLoad))
        {
            return DefaultSettings;
        }

        bool enabled = true;
        if (!string.IsNullOrWhiteSpace(rawEnabled))
        {
            enabled = rawEnabled.Trim().ToLowerInvariant() switch
            {
                "0" or "false" or "off" or "no" => false,
                _ => true,
            };
        }

        int max = DefaultMaxSpecializedTools;
        if (!string.IsNullOrWhiteSpace(rawMax)
            && int.TryParse(rawMax.Trim(), out int parsed)
            && parsed >= 0)
        {
            max = parsed;
        }

        IReadOnlyList<string> alwaysLoad = string.IsNullOrWhiteSpace(rawLoad)
            ? Array.Empty<string>()
            : rawLoad.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new ToolExposureSettings
        {
            LazyToolsEnabled = enabled,
            MaxSpecializedTools = max,
            AlwaysLoad = alwaysLoad,
        };
    }
}

/// <summary>The active and deferred halves of one resolved tool set.</summary>
/// <param name="ActiveTools">Descriptors sent as API tool definitions and listed with snippets.</param>
/// <param name="DeferredTools">Descriptors held back from the API table and rendered as a compact catalog.</param>
public sealed record ToolExposurePlan(
    IReadOnlyList<ToolDescriptor> ActiveTools,
    IReadOnlyList<ToolDescriptor> DeferredTools);

/// <summary>
///     Splits a resolved tool set into always-available baseline tools plus a
///     bounded, deterministically ranked active set. Everything else is placed
///     in the deferred catalog. The split depends only on the resolved set and
///     settings, so it is stable across turns of a session and leaves the
///     provider prefix cache untouched.
/// </summary>
public static class ToolExposurePolicy
{
    private static readonly FrozenSet<string> BaselineToolNames = new[]
    {
        WellKnownTools.Read.Value,
        WellKnownTools.Write.Value,
        WellKnownTools.Edit.Value,
        WellKnownTools.Patch.Value,
        WellKnownTools.Bash.Value,
        WellKnownTools.Glob.Value,
        WellKnownTools.Grep.Value,
        WellKnownTools.Ls.Value,
        WellKnownTools.Skill.Value,
        WellKnownTools.SpillRead.Value,
        WellKnownTools.AskUserQuestion.Value,
        WellKnownTools.Goal.Value,
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] SpecializedPriority =
    [
        WellKnownTools.SessionRead.Value,
        WellKnownTools.SessionSteer.Value,
        WellKnownTools.Task.Value,
        WellKnownTools.WebFetch.Value,
        WellKnownTools.RipGrep.Value,
        WellKnownTools.Tree.Value,
        WellKnownTools.Lsp.Value,
        WellKnownTools.Notebook.Value,
        WellKnownTools.HarborInspect.Value,
        WellKnownTools.PluginManager.Value,
    ];

    /// <summary>Whether a tool is in the always-available baseline set.</summary>
    public static bool IsBaseline(string toolName) => BaselineToolNames.Contains(toolName);

    /// <summary>Build the active/deferred split for one resolved tool set.</summary>
    public static ToolExposurePlan BuildPlan(
        IReadOnlyList<ToolDescriptor> resolvedTools,
        ToolExposureSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(resolvedTools);
        settings ??= ToolExposureSettings.Default;

        if (resolvedTools.Count == 0)
        {
            return new ToolExposurePlan(
                Array.Empty<ToolDescriptor>(),
                Array.Empty<ToolDescriptor>());
        }

        if (!settings.LazyToolsEnabled)
        {
            return new ToolExposurePlan(resolvedTools, Array.Empty<ToolDescriptor>());
        }

        var active = new List<ToolDescriptor>(resolvedTools.Count);
        var specialized = new List<ToolDescriptor>();
        for (int i = 0; i < resolvedTools.Count; i++)
        {
            ToolDescriptor tool = resolvedTools[i];
            if (IsBaseline(tool.Name.Value) || IsAlwaysLoaded(tool.Name.Value, settings.AlwaysLoad))
            {
                active.Add(tool);
            }
            else
            {
                specialized.Add(tool);
            }
        }

        specialized.Sort(CompareRank);
        int take = Math.Min(Math.Max(0, settings.MaxSpecializedTools), specialized.Count);
        for (int i = 0; i < take; i++)
        {
            active.Add(specialized[i]);
        }

        var deferred = new List<ToolDescriptor>(specialized.Count - take);
        for (int i = take; i < specialized.Count; i++)
        {
            deferred.Add(specialized[i]);
        }

        active.Sort(CompareByName);
        deferred.Sort(CompareByName);
        return new ToolExposurePlan(active, deferred);
    }

    private static bool IsAlwaysLoaded(string name, IReadOnlyList<string> alwaysLoad)
    {
        for (int i = 0; i < alwaysLoad.Count; i++)
        {
            if (string.Equals(alwaysLoad[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int CompareRank(ToolDescriptor left, ToolDescriptor right)
    {
        int byTier = RankTier(left.Name.Value).CompareTo(RankTier(right.Name.Value));
        if (byTier != 0)
        {
            return byTier;
        }

        int leftIndex = PriorityIndex(left.Name.Value);
        int rightIndex = PriorityIndex(right.Name.Value);
        int byPriority = leftIndex.CompareTo(rightIndex);
        return byPriority != 0
            ? byPriority
            : string.CompareOrdinal(left.Name.Value, right.Name.Value);
    }

    private static int CompareByName(ToolDescriptor left, ToolDescriptor right) =>
        string.CompareOrdinal(left.Name.Value, right.Name.Value);

    private static int RankTier(string name)
    {
        if (name.StartsWith("mcp", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (ToolCategories.TryClassify(name, out ToolCategory category) && category == ToolCategory.Mcp)
        {
            return 2;
        }

        return PriorityIndex(name) < int.MaxValue ? 0 : 1;
    }

    private static int PriorityIndex(string name)
    {
        for (int i = 0; i < SpecializedPriority.Length; i++)
        {
            if (string.Equals(SpecializedPriority[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
