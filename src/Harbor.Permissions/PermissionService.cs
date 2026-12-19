using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using Microsoft.Extensions.Logging;
namespace Harbor.Application.Permissions;
/// <summary>
///     Default permission service. Implements Specification pattern (GOF).
/// </summary>
public sealed class PermissionService : IPermissionService
{
    private static readonly ActivitySource Source = new("Harbor");

    private readonly IAgentRegistry _agents;
    private readonly ILogger<PermissionService> _logger;
    private readonly Func<PermissionRequest, CancellationToken, Task<PermissionResponse>>? _userAsker;
    private readonly string? _workspaceRoot;
    private readonly IPermissionConfigStore? _configStore;
    private readonly IPathExtractionPolicy[] _pathPolicies;

    /// <summary>
    ///     Supplies the argument-safety policies assembled from the tools that
    ///     actually registered (<c>IToolRegistry.SafetyPolicies</c>), so the traversal
    ///     guard covers every path-taking tool that exists rather than the ones
    ///     someone remembered to list (#557). A delegate, not a captured list, so a
    ///     tool registered later (a plugin, a hot reload) is guarded from its first
    ///     check. <see langword="null" /> falls back to each ruleset's own
    ///     <c>PermissionRuleset.DefaultSafetyPolicies</c>.
    /// </summary>
    private readonly Func<IReadOnlyList<IArgSafetyPolicy>>? _safetyPolicies;

    /// <summary>
    ///     Session-wide overlay applied to the ruleset verdict on every check
    ///     (#3411). <see langword="null" /> keeps the ruleset-only evaluation for
    ///     callers that have no session scope.
    /// </summary>
    private readonly SessionPermissionOverlay? _overlay;

    /// <summary>
    ///     Persisted user decisions (A2): agent name → rule key ("toolName:argPath") → the
    ///     rule recorded when the user answered a prompt with "always". Consulted before
    ///     prompting and merged into <see cref="GetRuleset" /> so the decision survives
    ///     across checks. Thread-safe via concurrent dictionaries.
    /// </summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, PermissionRule>> _persisted = new();

    /// <summary>
    ///     Background load of persisted permission decisions (#82). Kicked off
    ///     in the ctor without blocking; awaited via <see cref="EnsureLoadedAsync" />.
    /// </summary>
    private readonly Task _persistedLoad;

    /// <summary>
    ///     Construct a <see cref="PermissionService" /> wired to the supplied registry.
    /// </summary>
    /// <param name="agents">The agent registry for ruleset lookup.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="userAsker">Optional callback for prompting the user on <see cref="PermissionAction.Ask" /> decisions.</param>
    /// <param name="workspaceRoot">
    ///     Optional workspace root for path confinement. When set, tool paths are normalized
    ///     against it before rule matching and any Allow decision for a path resolving
    ///     outside the workspace is downgraded to <see cref="PermissionAction.Ask" />.
    ///     When <see langword="null" />, relative paths resolve against the process working directory.
    /// </param>
    /// <param name="configStore">
    ///     Optional persisted-decision store for this service's own
    ///     <see cref="IPermissionConfigStore" /> seam (#1615), implemented on
    ///     the Application side over the whole-config IConfigStore.
    /// </param>
    /// <param name="pathPolicies">
    ///     Optional path-extraction policy registry (Strategy, issue #178). Consulted in
    ///     order; the first policy whose <see cref="IPathExtractionPolicy.Handles" />
    ///     accepts the tool name extracts the rule-matching argument. When
    ///     <see langword="null" />, <see cref="DefaultPathExtractionPolicies.Defaults" />
    ///     is used. <see cref="LegacyArgExtractionPolicy" /> is appended as the terminal
    ///     fallback when absent, so dispatch is total.
    /// </param>
    /// <param name="safetyPolicies">
    ///     Optional supplier of argument-safety policies (#557). Wire it to
    ///     <c>IToolRegistry.SafetyPolicies</c> so a newly registered path-taking tool
    ///     is guarded without editing any list. When <see langword="null" />, each
    ///     agent ruleset's own <c>SafetyPolicies</c> is used.
    /// </param>
    /// <param name="overlay">
    ///     Optional session-wide overlay (#3411). When supplied, its session
    ///     decisions are applied on top of the agent's ruleset verdict on every
    ///     check. When <see langword="null" />, the ruleset verdict stands alone.
    /// </param>
    public PermissionService(
        IAgentRegistry agents,
        ILogger<PermissionService> logger,
        Func<PermissionRequest, CancellationToken, Task<PermissionResponse>>? userAsker = null,
        string? workspaceRoot = null,
        IPermissionConfigStore? configStore = null,
        IEnumerable<IPathExtractionPolicy>? pathPolicies = null,
        Func<IReadOnlyList<IArgSafetyPolicy>>? safetyPolicies = null,
        SessionPermissionOverlay? overlay = null)
    {
        _agents = agents;
        _logger = logger;
        _userAsker = userAsker;
        _workspaceRoot = workspaceRoot;
        _configStore = configStore;
        _pathPolicies = ResolvePolicies(pathPolicies);
        _safetyPolicies = safetyPolicies;
        _overlay = overlay;

        // #82: never block the ctor on IO (sync-over-async deadlocks under any
        // SynchronizationContext). The persisted-permissions load runs in the
        // background; CheckAsync/SaveAsync/CreateAsync await it via
        // EnsureLoadedAsync. Invoking an async method never throws
        // synchronously — failures surface as a faulted task observed there.
        _persistedLoad = _configStore is not null
            ? LoadPersistedAsync()
            : Task.CompletedTask;
    }

    /// <summary>
    ///     Construct a <see cref="PermissionService" /> and await the
    ///     persisted-permissions load. Prefer this over the ctor when the
    ///     effective ruleset must be complete before the first use
    ///     (e.g. <see cref="GetRuleset" /> immediately after construction).
    /// </summary>
    public static async Task<PermissionService> CreateAsync(
        IAgentRegistry agents,
        ILogger<PermissionService> logger,
        Func<PermissionRequest, CancellationToken, Task<PermissionResponse>>? userAsker = null,
        string? workspaceRoot = null,
        IPermissionConfigStore? configStore = null,
        IEnumerable<IPathExtractionPolicy>? pathPolicies = null,
        Func<IReadOnlyList<IArgSafetyPolicy>>? safetyPolicies = null,
        SessionPermissionOverlay? overlay = null,
        CancellationToken ct = default)
    {
        var service = new PermissionService(agents, logger, userAsker, workspaceRoot, configStore, pathPolicies, safetyPolicies, overlay);
        await service.EnsureLoadedAsync(ct).ConfigureAwait(false);
        return service;
    }

    private Task EnsureLoadedAsync(CancellationToken ct)
    {
        // Fast path: load already finished (the common case after warmup).
        if (_persistedLoad.IsCompleted)
            return _persistedLoad;
        // #82: caller cancellation aborts the wait with
        // OperationCanceledException instead of collapsing into a Deny
        // verdict; the background load itself keeps running to completion.
        return _persistedLoad.WaitAsync(ct);
    }

    /// <inheritdoc />
    public async Task<Result<PermissionResponse>> CheckAsync(
        string agentName,
        string toolName,
        JsonElement args,
        CancellationToken ct = default,
        string? invocationId = null,
        int generation = 1)
    {
        // #82: await the background persisted-load so the first check already
        // sees stored decisions. Cancellation propagates (never a verdict).
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        string? parentSessionId = Activity.Current?.GetTagItem("session.id") as string;
        using var activity = Source.StartActivity("Permission.Check");
        if (activity is not null)
        {
            activity.SetTag("permission.tool", toolName);
            if (!string.IsNullOrEmpty(parentSessionId))
            {
                activity.SetTag("session.id", parentSessionId);
            }
        }

        // ROP-B П.12: name parsing → registry lookup → verdict ride one Bind
        // chain. An invalid agent name is an expected failure (e.g. provider
        // routed a request with a malformed header), so it surfaces as
        // Result.Failure without any .Value read ever compiling in.
        Result<PermissionResponse> result = await AgentName.TryCreate(agentName)
            .Bind(_agents.GetAgent)
            .Bind(agent => EvaluateActionAsync(agent, agentName, toolName, args, invocationId, generation, ct, activity)).ConfigureAwait(false);
        if (activity is not null)
        {
            if (result.IsSuccess)
            {
                activity.SetTag("permission.decision", DecisionName(result.Value.Action));
            }
            else
            {
                activity.SetTag("permission.decision", "deny");
                activity.SetTag("error", result.Error);
                activity.SetStatus(ActivityStatusCode.Error, result.Error);
            }
        }

        return result;
    }

    private async Task<Result<PermissionResponse>> EvaluateActionAsync(
        AgentDefinition agent,
        string agentName,
        string toolName,
        JsonElement args,
        string? invocationId,
        int generation,
        CancellationToken ct,
        Activity? activity)
    {
        var extraction = NormalizePathExtraction(toolName, args, _workspaceRoot ?? Environment.CurrentDirectory);
        // #557: the safety policies are the ones derived from the tools that
        // actually registered, not a static name list — so a path-taking tool that
        // nobody remembered to list is still guarded.
        IReadOnlyList<IArgSafetyPolicy>? livePolicies = _safetyPolicies?.Invoke();
        var baseline = agent.Permission.Evaluate(toolName, extraction.ArgPath, livePolicies);
        if (activity is not null)
        {
            activity.SetTag("permission.policy", DescribePolicy(agent.Permission, livePolicies, toolName, extraction.ArgPath));
        }

        // #3411: the session overlay is applied on top of the ruleset verdict.
        // The ruleset keeps using the live safety policies from the tool registry
        // (#557); the overlay contributes the session deny/allow and mode. A
        // session deny therefore overrides a base allow without weakening the
        // traversal and destructive-command guards.
        var action = _overlay is not null
            ? _overlay.ApplyTo(baseline, toolName, extraction.ArgPath)
            : baseline;
        if (activity is not null && _overlay is not null && action != baseline)
        {
            activity.SetTag("permission.policy", DescribeOverlay(_overlay, baseline, action));
        }

        // Workspace confinement (A1/A2): a path that resolves outside the workspace root —
        // or the process working directory when no explicit root is configured — must never
        // be silently allowed, whether or not a root was configured. Deny decisions are
        // preserved — they are strictly safer than Ask.
        if (action == PermissionAction.Allow
            && extraction.IsOutsideWorkspace)
        {
            action = PermissionAction.Ask;
            if (activity is not null)
            {
                activity.SetTag("permission.policy", "workspace-confinement");
            }
        }

        if (action is PermissionAction.Allow or PermissionAction.Deny)
        {
            return Result.Success(new PermissionResponse(action, false));
        }

        // Ask: a previously persisted user decision for this exact tool + argument (A2)
        // short-circuits without prompting again.
        string ruleKey = toolName + ":" + extraction.ArgPath;
        string persistedAgentKey = agent.Name.Value;
        if (_persisted.TryGetValue(persistedAgentKey, out var byRule)
            && byRule.TryGetValue(ruleKey, out var persistedRule))
        {
            if (activity is not null)
            {
                activity.SetTag("permission.policy", "persisted:" + persistedRule.Permission + ":" + persistedRule.Pattern);
            }

            return Result.Success(new PermissionResponse(persistedRule.Action, false));
        }

        // No UI configured — default to deny for safety
        if (_userAsker is null)
        {
            if (activity is not null)
            {
                activity.SetTag("permission.policy", "asker:none");
            }

            return Result.Success(new PermissionResponse(PermissionAction.Deny, false));
        }

        var askResult = await AskUserAsync(new PermissionRequest(
            toolName,
            extraction.ArgPath,
            args,
            new[] { "allow", "deny" },
            invocationId,
            generation), ct).ConfigureAwait(false);
        if (activity is not null)
        {
            activity.SetTag("permission.policy", "asker:user");
        }

        // A2: an explicit "always" answer is recorded as a literal-pattern rule so later
        // checks for the same tool + argument skip the prompt and GetRuleset reflects it.
        // A protected settings path may be approved for this call only, never recorded
        // as an "always" rule (#2679 F020).
        if (askResult.IsSuccess
            && askResult.Value.PersistDecision
            && askResult.Value.Action != PermissionAction.Ask)
        {
            if (ProtectedConfigPathClassifier.IsProtected(extraction.ArgPath))
            {
                PermissionServiceLog.ProtectedPathPersistRefused(_logger, toolName, extraction.ArgPath);
                return Result.Success(askResult.Value with { PersistDecision = false });
            }

            var byAgent = _persisted.GetOrAdd(
                persistedAgentKey,
                static _ => new ConcurrentDictionary<string, PermissionRule>(StringComparer.Ordinal));
            byAgent[ruleKey] = new PermissionRule(toolName, extraction.ArgPath, askResult.Value.Action);
        }

        return askResult;
    }

    /// <inheritdoc />
    public async Task<Result<PermissionResponse>> AskUserAsync(
        PermissionRequest request,
        CancellationToken ct = default)
    {
        // #82: an already-cancelled caller never gets a verdict —
        // cancellation propagates instead of collapsing into Deny.
        ct.ThrowIfCancellationRequested();

        if (_userAsker is null)
            return Result.Success(new PermissionResponse(PermissionAction.Deny, false));

        try
        {
            PermissionResponse response = await _userAsker(request, ct).ConfigureAwait(false);

            // #1584: a misbehaving injected asker may badly answer null. It must
            // not ride the success rail — Success(null) previously flowed past
            // the .PersistDecision / .Action reads in EvaluateActionAsync and
            // NRE'd into the generic tool-execution catch, masking the Ask
            // context (§ROP-002 class: trusted boundary without a null guard).
            // A null answer is an expected failure: explicit Result.Failure with
            // diagnostics; every caller folds a non-success verdict into a
            // fail-closed Deny (mirror of the deliberate Deny for no asker).
            if (response is null)
            {
                PermissionServiceLog.AskerReturnedNull(_logger, request.Permission, request.Pattern);
                return Result.Failure<PermissionResponse>(
                    $"Permission asker returned null for '{request.Permission}' ('{request.Pattern}') — failing closed to Deny.");
            }

            return Result.Success(response);
        }
        catch (Exception ex)
        {
            // #82: caller cancellation (OperationCanceledException or any
            // failure racing with it) propagates instead of collapsing into
            // a Deny verdict that would let the run continue.
            if (ct.IsCancellationRequested)
                throw;
            PermissionServiceLog.PermissionDenied(_logger, ex, request.Permission, request.Pattern);
            return Result.Success(new PermissionResponse(PermissionAction.Deny, false));
        }
    }

    /// <inheritdoc />
    public PermissionRuleset GetRuleset(string agentName)
    {
        // NOTE(#82): synchronous by contract — merges whatever persisted
        // decisions have loaded so far. Construction-time IO is backgrounded,
        // so prefer CreateAsync when the merged view must be complete.
        // ROP-B П.12 (residual): same railway as CheckAsync — name parsing and
        // registry lookup ride one Bind chain with no .Value read compiling in.
        // GetRuleset's contract is "best-effort lookup", so any failure (bad
        // name, unknown agent) collapses to the empty ruleset at the Match
        // boundary — callers (e.g. /permissions) get a safe default rather
        // than an exception bubbling up to the UI.
        return AgentName.TryCreate(agentName)
            .Bind(_agents.GetAgent)
            .Match(
                agent => MergePersisted(agent.Name.Value, agent.Permission),
                _ => PermissionRuleset.Empty);
    }

    private PermissionRuleset MergePersisted(string agentKey, PermissionRuleset ruleset)
    {
        // A2: merge persisted user decisions on top of the agent's static ruleset so
        // callers (e.g. /permissions) see the effective ruleset.
        if (!_persisted.TryGetValue(agentKey, out var byRule) || byRule.IsEmpty)
            return ruleset;

        var persistedRules = new PermissionRule[byRule.Count];
        int index = 0;
        foreach (var kvp in byRule)
        {
            persistedRules[index++] = kvp.Value;
        }

        return ruleset.Merge(new PermissionRuleset(persistedRules));
    }

    private async Task LoadPersistedAsync()
    {
        if (_configStore is null) return;

        var loadResult = await _configStore.LoadAsync().ConfigureAwait(false);
        if (loadResult.IsFailure)
        {
            PermissionServiceLog.LoadPersistedFailed(_logger, loadResult.Error);
            return;
        }

        var persisted = loadResult.Value;
        if (persisted is null || persisted.Count == 0) return;

        foreach (var (agentKey, rules) in persisted)
        {
            var byRule = new ConcurrentDictionary<string, PermissionRule>();
            foreach (var rule in rules)
            {
                if (ProtectedConfigPathClassifier.IsProtected(rule.Pattern))
                {
                    PermissionServiceLog.ProtectedPathRuleIgnored(_logger, rule.Permission, rule.Pattern);
                    continue;
                }
                string ruleKey = $"{rule.Permission}:{rule.Pattern}";
                byRule[ruleKey] = rule;
            }
            if (byRule.IsEmpty) continue;
            _persisted[agentKey] = byRule;
        }

        PermissionServiceLog.PersistedRulesLoaded(_logger, persisted.Values.Sum(list => list.Count), persisted.Count);
    }

    /// <summary>
    ///     Persist the current in-memory permission decisions to the config store.
    ///     Call this after the user changes permissions via the UI or slash commands.
    /// </summary>
    public async Task<Result> SaveAsync(CancellationToken ct = default)
    {
        if (_configStore is null)
            return Result.Failure("No config store configured — permissions cannot be persisted.");

        // Await the background load first so a save racing construction
        // cannot clobber not-yet-loaded decisions with an empty snapshot.
        await EnsureLoadedAsync(ct).ConfigureAwait(false);

        var permissions = new Dictionary<string, List<PermissionRule>>();
        foreach (var (agentKey, byRule) in _persisted)
        {
            if (byRule.IsEmpty) continue;
            var rules = new List<PermissionRule>();
            foreach (var kvp in byRule)
            {
                if (ProtectedConfigPathClassifier.IsProtected(kvp.Value.Pattern))
                {
                    PermissionServiceLog.ProtectedPathRuleNotSaved(_logger, kvp.Value.Permission, kvp.Value.Pattern);
                    continue;
                }
                rules.Add(kvp.Value);
            }
            if (rules.Count == 0) continue;
            permissions[agentKey] = rules;
        }

        var updateResult = await _configStore.UpdateAsync(_ => permissions, ct).ConfigureAwait(false);
        if (updateResult.IsFailure)
        {
            PermissionServiceLog.SavePersistedFailed(_logger, updateResult.Error);
        }
        return updateResult;
    }

    private static string DecisionName(PermissionAction action) => action switch
    {
        PermissionAction.Allow => "allow",
        PermissionAction.Ask => "ask",
        _ => "deny",
    };

    private static string DescribeOverlay(SessionPermissionOverlay overlay, PermissionAction baseline, PermissionAction action)
    {
        if (action == PermissionAction.Deny && baseline != PermissionAction.Deny)
        {
            return "overlay:session-deny";
        }

        if (baseline == PermissionAction.Ask && action == PermissionAction.Allow)
        {
            return overlay.Mode == PermissionMode.Supervised
                ? "overlay:session-allow"
                : "overlay:session-allow-or-mode:" + overlay.Mode;
        }

        return "overlay";
    }

    private static string DescribePolicy(
        PermissionRuleset ruleset,
        IReadOnlyList<IArgSafetyPolicy>? livePolicies,
        string permission,
        string argPath)
    {
        IReadOnlyList<IArgSafetyPolicy> policies = livePolicies ?? ruleset.SafetyPolicies;
        List<IArgSafetyPolicy>? applicable = null;
        List<string>? extraDenyTargets = null;
        for (int p = 0; p < policies.Count; p++)
        {
            IArgSafetyPolicy policy = policies[p];
            if (!policy.AppliesTo(permission))
            {
                continue;
            }

            if (policy.PreEvaluate(argPath) is not null)
            {
                return "safety:" + policy.GetType().Name;
            }

            (applicable ??= new List<IArgSafetyPolicy>()).Add(policy);
            IReadOnlyList<string>? targets = policy.GetExtraDenyTargets(argPath);
            if (targets is { Count: > 0 })
            {
                extraDenyTargets ??= new List<string>(targets.Count);
                for (int t = 0; t < targets.Count; t++)
                {
                    extraDenyTargets.Add(targets[t]);
                }
            }
        }

        IReadOnlyList<PermissionRule> rules = ruleset.Rules;
        for (int i = 0; i < rules.Count; i++)
        {
            PermissionRule rule = rules[i];
            if (!rule.MatchesPermission(permission))
            {
                continue;
            }

            if (rule.Action == PermissionAction.Deny
                && extraDenyTargets is not null
                && MatchesAnyTarget(extraDenyTargets, rule))
            {
                return "ruleset:" + rule.Permission + ":" + rule.Pattern;
            }

            if (rule.Action == PermissionAction.Allow
                && applicable is not null
                && IsSuppressed(applicable, rule.Pattern, argPath))
            {
                continue;
            }

            if (!rule.MatchesPattern(argPath))
            {
                continue;
            }

            return "ruleset:" + rule.Permission + ":" + rule.Pattern;
        }

        return "ruleset:default-ask";
    }

    private static bool MatchesAnyTarget(List<string> targets, PermissionRule rule)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            if (rule.MatchesPattern(targets[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSuppressed(List<IArgSafetyPolicy> policies, string pattern, string argPath)
    {
        for (int i = 0; i < policies.Count; i++)
        {
            if (policies[i].SuppressAllow(pattern, argPath))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Resolves the effective policy list: defaults when none is supplied,
    ///     otherwise the supplied policies with the terminal legacy fallback
    ///     appended when absent (dispatch stays total).
    /// </summary>
    private static IPathExtractionPolicy[] ResolvePolicies(IEnumerable<IPathExtractionPolicy>? policies)
    {
        if (policies is null)
            return DefaultPathExtractionPolicies.Defaults;

        IPathExtractionPolicy[] list = policies as IPathExtractionPolicy[]
            ?? new List<IPathExtractionPolicy>(policies).ToArray();
        for (int i = 0; i < list.Length; i++)
        {
            if (ReferenceEquals(list[i], LegacyArgExtractionPolicy.Instance))
                return list;
        }

        var withFallback = new IPathExtractionPolicy[list.Length + 1];
        Array.Copy(list, withFallback, list.Length);
        withFallback[list.Length] = LegacyArgExtractionPolicy.Instance;
        return withFallback;
    }

    /// <summary>
    ///     Extracts the rule-matching string for a tool call by dispatching to the
    ///     first registered <see cref="IPathExtractionPolicy" /> handling the tool
    ///     (Strategy, issue #178 — the former tool-name <c>switch</c> lives in the
    ///     policy classes now). Relative paths resolve against
    ///     <paramref name="workspaceRoot" />; the normalized path is expressed
    ///     relative to the workspace root when it stays inside it, and as an
    ///     absolute path otherwise.
    /// </summary>
    private PathExtraction NormalizePathExtraction(string toolName, JsonElement args, string workspaceRoot)
    {
        var policies = _pathPolicies;
        for (int i = 0; i < policies.Length; i++)
        {
            if (policies[i].Handles(toolName))
                return policies[i].Extract(toolName, args, workspaceRoot);
        }

        // Unreachable with the terminal legacy fallback present; degrades to the
        // legacy wildcard for hand-composed lists without it.
        return new PathExtraction("*", false);
    }
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="PermissionService" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class PermissionServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Permission denied for tool '{Tool}' on agent '{Agent}'.")]
    public static partial void PermissionDenied(ILogger logger, Exception ex, string tool, string agent);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Failed to load persisted permissions: {Error}")]
    public static partial void LoadPersistedFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Loaded {Count} persisted permission rule(s) for {AgentCount} agent(s)")]
    public static partial void PersistedRulesLoaded(ILogger logger, int count, int agentCount);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Failed to save persisted permissions: {Error}")]
    public static partial void SavePersistedFailed(ILogger logger, string error);

    // #1584: signals the asker-null boundary so the fail-closed failure is
    // diagnosable instead of surfacing as a masked "tool failed" NRE.
    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Permission asker returned null for tool '{Tool}' on pattern '{Pattern}' — failing closed to Deny.")]
    public static partial void AskerReturnedNull(ILogger logger, string tool, string pattern);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Refusing to persist an always rule for protected path '{Path}' (tool '{Tool}').")]
    public static partial void ProtectedPathPersistRefused(ILogger logger, string tool, string path);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Ignoring persisted permission rule for protected path '{Path}' (tool '{Tool}').")]
    public static partial void ProtectedPathRuleIgnored(ILogger logger, string tool, string path);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Not saving permission rule for protected path '{Path}' (tool '{Tool}').")]
    public static partial void ProtectedPathRuleNotSaved(ILogger logger, string tool, string path);

}
