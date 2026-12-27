using System.Runtime.CompilerServices;
using Harbor.Application.Sessions;

namespace Harbor.Application.Agents;

/// <summary>
///     Owns the per-turn tool table: exposure plan, definition array and metrics,
///     rebuilt only when the resolved descriptor set or the exposure settings move
///     (#1100).
/// </summary>
/// <remarks>
///     Repeat turns with the same resolved reference (the frozen memoised array for
///     an unchanged ruleset) share one built table instead of paying N entries per
///     turn. The default exposure plan depends only on the resolved descriptor set,
///     which frozen registries return as one stable reference; a process-wide weak
///     cache keeps fresh loops over the same frozen set from re-ranking and
///     re-serializing the table, while the weak key lets an unfrozen list be
///     collected.
/// </remarks>
internal sealed class TurnToolTableCache(ToolExposureSettings? toolExposure = null)
{
    private readonly ToolExposureSettings _toolExposure = toolExposure ?? ToolExposureSettings.FromEnvironment();
    private readonly object _toolTableGate = new();
    private IReadOnlyList<ToolDescriptor>? _lastResolvedTools;
    private ToolExposureSettings? _lastToolExposureSettings;
    private BuiltToolTable? _lastToolTable;

    // The default exposure plan depends only on the resolved descriptor set,
    // which frozen registries return as one stable reference. A process-wide
    // weak cache keeps fresh loops over the same frozen set from re-ranking and
    // re-serializing the table, while the weak key lets an unfrozen list be
    // collected.
    private static readonly ConditionalWeakTable<object, BuiltToolTable> DefaultToolTableCache = new();

    /// <summary>
    ///     The turn's <see cref="ToolDefinition" /> table, rebuilt only when the
    ///     resolved set moves (#1100). Repeat turns with the same resolved
    ///     reference (the frozen memoised array for an unchanged ruleset) share
    ///     one built array instead of paying N entries per turn.
    /// </summary>
    /// <remarks>
    ///     Check-then-build runs outside the gate like
    ///     <c>FrozenToolView.Resolve</c>: holding a lock across N entries would
    ///     serialise concurrent first-time builds. A lost race only rebuilds —
    ///     the stored pair is always written together under the gate, so it can
    ///     never mix generations. The returned array is shared across turns and
    ///     must be treated as read-only (providers serialise it; nothing mutates it).
    /// </remarks>
    internal BuiltToolTable GetOrBuild(IReadOnlyList<ToolDescriptor> resolvedTools)
    {
        if (ReferenceEquals(_toolExposure, ToolExposureSettings.Default)
            && DefaultToolTableCache.TryGetValue(resolvedTools, out BuiltToolTable? cachedDefault))
        {
            return cachedDefault;
        }

        lock (_toolTableGate)
        {
            if (ReferenceEquals(_lastResolvedTools, resolvedTools)
                && ReferenceEquals(_lastToolExposureSettings, _toolExposure)
                && _lastToolTable is not null)
            {
                return _lastToolTable;
            }
        }

        ToolExposurePlan plan = ToolExposurePolicy.BuildPlan(resolvedTools, _toolExposure);
        ToolDefinition[] definitions = ToolTableBuilder.BuildToolDefinitions(plan.ActiveTools);
        var built = new BuiltToolTable(
            plan.ActiveTools,
            plan.DeferredTools,
            definitions,
            ContextObservability.MeasureToolDefinitions(definitions));

        if (ReferenceEquals(_toolExposure, ToolExposureSettings.Default))
        {
            return DefaultToolTableCache.GetValue(resolvedTools, _ => built);
        }

        lock (_toolTableGate)
        {
            _lastResolvedTools = resolvedTools;
            _lastToolExposureSettings = _toolExposure;
            _lastToolTable = built;
        }

        return built;
    }
}

/// <summary>The active and deferred halves plus the built wire table for one resolved set.</summary>
internal sealed record BuiltToolTable(
    IReadOnlyList<ToolDescriptor> ActiveTools,
    IReadOnlyList<ToolDescriptor> DeferredTools,
    ToolDefinition[] Definitions,
    ToolDefinitionMetrics Metrics);
