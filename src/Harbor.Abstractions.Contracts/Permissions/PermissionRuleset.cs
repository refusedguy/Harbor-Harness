using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
namespace Harbor.Abstractions.Permissions;
/// <summary>
///     Permission ruleset for an agent or session.
///     Implements Specification pattern (GOF).
/// </summary>
/// <remarks>
///     <para>
///         A ruleset is an ordered list of <see cref="PermissionRule" /> entries. Evaluation walks
///         the rules from most-specific to least-specific pattern, returning the action of the
///         first matching rule. When no rule matches, the evaluator falls back to
///         <see cref="PermissionAction.Ask" />.
///     </para>
///     <para>
///         Builtin rulesets: <see cref="Empty" /> (matches nothing, asks for everything) and
///         <see cref="Default" /> (safe defaults: read-only tools allow, writes outside <c>src/</c>
///         ask, <c>rm -rf /</c> and <c>sudo</c> always deny).
///     </para>
///     <para>
///         Instances are immutable; <see cref="Merge" /> returns a new ruleset. Thread-safe for
///         concurrent reads.
///     </para>
///     <para>
///         Performance: rules are pre-sorted by specificity (descending) and Deny-first at
///         construction time so <see cref="Evaluate" /> can iterate the array directly without
///         re-sorting on every call. Glob patterns are compiled to a Regex once and
///         cached in a process-wide bounded cache (LRU-evicted; see PermissionRule.RegexCacheProvider).
///     </para>
/// </remarks>
public sealed record PermissionRuleset
{
    /// <summary>
    ///     Pre-sorted array of rules: most-specific first, Deny before Allow before Ask on ties.
    ///     Materialized once in the constructor; <see cref="Evaluate" /> iterates this directly
    ///     (no per-call LINQ OrderByDescending allocation).
    /// </summary>
    private readonly PermissionRule[] _sortedRules;

    /// <summary>
    ///     Cached read-only view over <see cref="_sortedRules" /> returned by
    ///     <see cref="Rules" /> (#183): repeat accesses allocate nothing.
    ///     Mutation attempts throw <see cref="NotSupportedException" /> instead
    ///     of silently forking a copy.
    /// </summary>
    private readonly IReadOnlyList<PermissionRule> _rulesView;

    /// <summary>
    ///     Argument-safety strategies consulted by <see cref="Evaluate" />. Defaults to
    ///     <see cref="DefaultSafetyPolicies" />; inject a custom list to guard a new
    ///     path-like or exec-style tool without editing the contract.
    /// </summary>
    private readonly IReadOnlyList<IArgSafetyPolicy> _safetyPolicies;

    /// <summary>
    ///     Construct a ruleset from an enumeration of rules.
    /// </summary>
    /// <param name="rules">The rules to include. Order is preserved; evaluation reorders by specificity.</param>
    /// <param name="safetyPolicies">
    ///     Argument-safety strategies for <see cref="Evaluate" />. When <see langword="null" />,
    ///     <see cref="DefaultSafetyPolicies" /> is used.
    /// </param>
    public PermissionRuleset(
        IEnumerable<PermissionRule> rules,
        IReadOnlyList<IArgSafetyPolicy>? safetyPolicies = null)
    {
        // Materialize once, then sort in-place by (specificity desc, Deny-first).
        // We deliberately avoid LINQ here so construction is allocation-light.
        var source = rules as ICollection<PermissionRule> ?? new List<PermissionRule>(rules);
        var arr = new PermissionRule[source.Count];
        int i = 0;
        foreach (var r in source)
        {
            arr[i++] = r;
        }

        Array.Sort(arr, static (a, b) =>
        {
            int sa = PatternSpecificity(a.Pattern);
            int sb = PatternSpecificity(b.Pattern);
            if (sa != sb) return sb.CompareTo(sa); // higher specificity first
            // On ties: Deny (1) before Ask (0) before Allow (-1)
            int da = DenyRank(a.Action);
            int db = DenyRank(b.Action);
            return db.CompareTo(da);
        });

        _sortedRules = arr;
        _rulesView = Array.AsReadOnly(arr);
        _safetyPolicies = safetyPolicies ?? DefaultSafetyPolicies;
    }

    /// <summary>
    ///     The rules in this ruleset, pre-sorted by specificity (most-specific first, Deny-first
    ///     on ties). The returned list is a cached read-only view over the internal sort —
    ///     repeat accesses allocate nothing. Do not mutate it: mutation attempts throw
    ///     <see cref="NotSupportedException" />.
    /// </summary>
    public IReadOnlyList<PermissionRule> Rules => _rulesView;

    /// <summary>
    ///     The argument-safety strategies consulted by <see cref="Evaluate" />.
    /// </summary>
    public IReadOnlyList<IArgSafetyPolicy> SafetyPolicies => _safetyPolicies;

    /// <summary>
    ///     The builtin argument-safety strategies, assembled from the safety profiles
    ///     the builtin tools declare in <see cref="BuiltinToolSafetyProfiles" /> — a
    ///     <see cref="BashSafetyPolicy" /> over the command tools and a
    ///     <see cref="PathGuardSafetyPolicy" /> over the path tools.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is the FALLBACK set, for callers that evaluate a ruleset without a
    ///         tool registry in hand. The live <c>IPermissionService</c> overrides it per
    ///         call through <see cref="Evaluate(string, string, IReadOnlyList{IArgSafetyPolicy}?)" />
    ///         with policies built from the tools that actually registered, so a tool
    ///         added to the registry is guarded the moment it exists and cannot be
    ///         omitted from a list to create a bypass (#557).
    ///     </para>
    /// </remarks>
    public static IReadOnlyList<IArgSafetyPolicy> DefaultSafetyPolicies { get; } =
        ToolSafetyPolicies.Build(BuiltinToolSafetyProfiles.All);

    /// <summary>
    ///     An empty ruleset — no rules, every action falls through to <see cref="PermissionAction.Ask" />.
    ///     Cached singleton; instances are immutable and safe to share.
    /// </summary>
    public static PermissionRuleset Empty { get; } = new(Array.Empty<PermissionRule>());

    /// <summary>
    ///     The default safe ruleset for the <c>code</c> agent.
    ///     Cached singleton; instances are immutable and safe to share.
    /// </summary>
    public static PermissionRuleset Default { get; } = new(new PermissionRule[]
    {
        new(WellKnownTools.Read, "*", PermissionAction.Allow),
        new(WellKnownTools.Glob, "*", PermissionAction.Allow),
        new(WellKnownTools.Grep, "*", PermissionAction.Allow),
        new(WellKnownTools.Ls, "*", PermissionAction.Allow),
        new(WellKnownTools.Write, "src/*", PermissionAction.Allow),
        new(WellKnownTools.Write, "*", PermissionAction.Ask),
        new(WellKnownTools.Edit, "src/*", PermissionAction.Allow),
        new(WellKnownTools.Edit, "*.env", PermissionAction.Deny),
        new(WellKnownTools.Edit, "*.env.*", PermissionAction.Deny),
        new(WellKnownTools.Edit, "*", PermissionAction.Ask),
        new(WellKnownTools.Bash, "ls *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "cat *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "grep *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "rg *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "find *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "git status", PermissionAction.Allow),
        new(WellKnownTools.Bash, "git diff *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "git log *", PermissionAction.Allow),
        new(WellKnownTools.Bash, "rm -rf /", PermissionAction.Deny),
        new(WellKnownTools.Bash, "sudo *", PermissionAction.Deny),
        new(WellKnownTools.Bash, "*", PermissionAction.Ask),
        new(WellKnownTools.WebFetch, "*", PermissionAction.Ask),
        new(WellKnownTools.Tree, "*", PermissionAction.Allow),
        new(WellKnownTools.RipGrep, "*", PermissionAction.Allow),
        new(WellKnownTools.Notebook, "*", PermissionAction.Allow),
        new(WellKnownTools.Mcp, "*", PermissionAction.Ask),
        new(WellKnownTools.ReadMcpResource, "*", PermissionAction.Ask),
        new(WellKnownTools.McpPrompt, "*", PermissionAction.Ask),
        new(WellKnownTools.Lsp, "*", PermissionAction.Allow),
        new(WellKnownTools.Patch, "src/*", PermissionAction.Allow),
        new(WellKnownTools.Patch, "*", PermissionAction.Ask),
        new(WellKnownTools.Task, "*", PermissionAction.Allow),
        new(WellKnownTools.Skill, "*", PermissionAction.Allow),
        // #1761: the goal axis. The agent's verdict on the session's own
        // goal is not a workspace mutation and needs no approval — asking
        // the user "did you finish?" on every round would be noise. The
        // read-only modes do not carry this rule, so their goal tool is
        // asked about, not allowed.
        new(WellKnownTools.Goal, "*", PermissionAction.Allow),
        // #1732: the runtime catalog is read-only, so it is allowed outright.
        // The other agents allow it through the Read class their rulesets
        // already name — `new("read", "*", Allow)` matches every tool the Read
        // category holds, this one included — so this row is the explicit
        // statement for the canonical ruleset rather than the only allowance.
        new(WellKnownTools.HarborInspect, "*", PermissionAction.Allow),
        new(WellKnownTools.SessionRead, "*", PermissionAction.Allow),
        new(WellKnownTools.SessionSteer, "*", PermissionAction.Ask),
        // #1759: asking the human a question is not an action on the machine.
        // Nothing is written, nothing is executed, and the question channel is
        // what the human's answer gates, not the permission system. Allow it,
        // so the model may ask without a second prompt on top of the question
        // itself.
        new(WellKnownTools.AskUserQuestion, "*", PermissionAction.Allow),
        new(WellKnownTools.SessionBroadcast, "*", PermissionAction.Allow),
        new(WellKnownTools.SessionInbox, "*", PermissionAction.Allow),
        // #1738: the agent-facing plugin management tool. ALLOW here does NOT
        // mean "the agent may install plugins on its own" — the tool asks the
        // user about every change it proposes, and the answer covers that one
        // call only. The row exists so the DISPATCHER does not ask a second
        // time about the same call: the tool's own question is the one that
        // names the file, the scope and the effect. A user who does not want
        // an agent touching plugins writes new("plugin_manager", "*", Deny)
        // and the tool never starts.
        new(WellKnownTools.PluginManager, "*", PermissionAction.Allow),
        // #1748: reading back a tool output that was spilled to a file. The
        // tool is confined to the CURRENT session's spill directory by the
        // store, so it needs no prompt: the file it can reach holds the output
        // of a tool the agent itself ran.
        new(WellKnownTools.SpillRead, "*", PermissionAction.Allow)
    });

    /// <summary>
    ///     Returns a new ruleset that merges <paramref name="other" /> into this one. User-supplied
    ///     rules take precedence (last wins on duplicate <c>Permission:Pattern</c> keys).
    /// </summary>
    /// <param name="other">The ruleset to merge in.</param>
    /// <returns>A new merged <see cref="PermissionRuleset" />.</returns>
    public PermissionRuleset Merge(PermissionRuleset other)
    {
        // Pre-size the dictionary for the upper bound (no resizes).
        int capacity = _sortedRules.Length + other._sortedRules.Length;
        if (capacity == 0)
        {
            // Both empty: share the cached instance when policies are default,
            // otherwise keep this ruleset's custom policies.
            return ReferenceEquals(_safetyPolicies, DefaultSafetyPolicies)
                ? Empty
                : new PermissionRuleset(Array.Empty<PermissionRule>(), _safetyPolicies);
        }

        var merged = new Dictionary<string, PermissionRule>(capacity, StringComparer.Ordinal);
        foreach (var rule in _sortedRules)
        {
            merged[KeyFor(rule)] = rule;
        }
        foreach (var rule in other._sortedRules)
        {
            merged[KeyFor(rule)] = rule;
        }

        var values = new PermissionRule[merged.Count];
        merged.Values.CopyTo(values, 0);
        // The merged ruleset keeps this ruleset's safety policies.
        return new PermissionRuleset(values, _safetyPolicies);
    }

    /// <summary>
    ///     Evaluate the ruleset for a given permission/tool and argument path.
    ///     Hot path: iterates the pre-sorted rules array directly (no LINQ allocation).
    /// </summary>
    /// <param name="permission">The permission name (typically the tool name, e.g. <c>read</c>, <c>bash</c>).</param>
    /// <param name="argPath">The argument path (e.g. file path for <c>read</c>, command string for <c>bash</c>).</param>
    /// <returns>The action to take; <see cref="PermissionAction.Ask" /> if no rule matches.</returns>
    /// <remarks>
    ///     <para>
    ///         For the <c>bash</c> tool (A2): commands identified as destructive by
    ///         <see cref="BashArgMatcher.IsDestructiveCommand" /> are denied before any rule walk
    ///         — glob deny patterns cannot express flag-swapped or compound spellings such as
    ///         <c>rm -fr /</c> or <c>cd / &amp;&amp; rm -rf .</c>. Deny rules are then tested against
    ///         BOTH the raw command AND the argv-derived targets from
    ///         <see cref="BashArgMatcher.GetDenyMatchTargets" /> for every bash command, so an
    ///         absolute invocation like <c>/usr/bin/sudo ls</c> hits a <c>sudo *</c> deny even
    ///         without shell metacharacters. Commands containing shell metacharacters
    ///         (<c>; | &amp; ` $(&lt; &gt;</c>, newlines) outside quotes are never matched by Allow
    ///         rules — the decision escalates to Ask so glob patterns like <c>cat *</c> cannot
    ///         silently authorize <c>cat f; rm -rf ~</c>.
    ///     </para>
    ///     <para>
    ///         For path-like tools (see <see cref="PathGuardSafetyPolicy" />) whose argument contains a
    ///         <c>..</c> segment or is rooted (A1/A2): glob Allow patterns must not silently
    ///         authorize traversal escapes (<c>src/*</c> matching <c>src/../../../etc/passwd</c>)
    ///         and absolute paths carry no workspace-relative meaning inside a ruleset, so Allow
    ///         rules are skipped and the decision falls through to Ask (or an earlier matching
    ///         Deny). Only an exact literal rule pattern (no glob metacharacters) may still
    ///         allow such an argument — it can only match that one string, so it cannot
    ///         over-match.
    ///     </para>
    /// </remarks>
    public PermissionAction Evaluate(string permission, string argPath)
        => Evaluate(permission, argPath, null);

    /// <summary>
    ///     Evaluate with an explicit safety-policy set — the overload the live
    ///     enforcement point uses so the guards come from the tools that actually
    ///     registered rather than from a static list (#557).
    /// </summary>
    /// <param name="permission">The permission name (typically the tool name).</param>
    /// <param name="argPath">The argument path (file path, command string, etc.).</param>
    /// <param name="policies">
    ///     Safety policies to consult. <see langword="null" /> falls back to this
    ///     ruleset's own <see cref="SafetyPolicies" />.
    /// </param>
    /// <returns>The action to take; <see cref="PermissionAction.Ask" /> if no rule matches.</returns>
    public PermissionAction Evaluate(
        string permission,
        string argPath,
        IReadOnlyList<IArgSafetyPolicy>? policies)
    {
        var rules = _sortedRules;
        var effectivePolicies = policies ?? _safetyPolicies;

        // Hoist per-call policy work out of the rule loop: run pre-walk short-circuits,
        // collect extra deny targets once, and record which policies apply. The rule
        // loop reuses that set instead of dispatching AppliesTo again per Allow rule.
        // One inline slot covers the common single-policy case without allocation;
        // only a second applicable policy allocates the overflow list.
        IReadOnlyList<string>? extraDenyTargets = null;
        IArgSafetyPolicy? firstApplicable = null;
        List<IArgSafetyPolicy>? moreApplicable = null;
        for (int p = 0; p < effectivePolicies.Count; p++)
        {
            var policy = effectivePolicies[p];
            if (!policy.AppliesTo(permission)) continue;

            var pre = policy.PreEvaluate(argPath);
            if (pre.HasValue) return pre.Value;

            if (firstApplicable is null)
                firstApplicable = policy;
            else
                (moreApplicable ??= new List<IArgSafetyPolicy>(2)).Add(policy);

            var targets = policy.GetExtraDenyTargets(argPath);
            if (targets is not null && targets.Count > 0)
                extraDenyTargets = extraDenyTargets is null ? targets : MergeTargets(extraDenyTargets, targets);
        }

        for (int i = 0; i < rules.Length; i++)
        {
            ref readonly var rule = ref rules[i];
            if (!rule.MatchesPermission(permission)) continue;

            if (rule.Action == PermissionAction.Deny
                && extraDenyTargets is not null
                && MatchesAnyTarget(extraDenyTargets, rule))
            {
                return PermissionAction.Deny;
            }

            if (rule.Action == PermissionAction.Allow
                && firstApplicable is not null
                && SuppressAllow(firstApplicable, moreApplicable, rule.Pattern, argPath))
            {
                continue; // Allow must not match; anything else falls through to Ask.
            }

            if (!rule.MatchesPattern(argPath)) continue;
            return rule.Action;
        }

        return PermissionAction.Ask; // default: ask user
    }

    /// <summary>
    ///     Value equality over the sorted rule sequence plus the policy list by element:
    ///     the compiler-synthesized record equality would compare the rule array by
    ///     reference, making two identically-constructed rulesets unequal. Policies
    ///     compare by element equality (reference equality unless a policy overrides
    ///     <see cref="object.Equals(object?)" />); the builtin policies are singletons.
    /// </summary>
    /// <param name="other">The ruleset to compare against.</param>
    public bool Equals(PermissionRuleset? other)
    {
        if (ReferenceEquals(other, null)) return false;
        if (ReferenceEquals(this, other)) return true;
        if (_sortedRules.Length != other._sortedRules.Length) return false;
        for (int i = 0; i < _sortedRules.Length; i++)
        {
            if (!_sortedRules[i].Equals(other._sortedRules[i])) return false;
        }

        if (_safetyPolicies.Count != other._safetyPolicies.Count) return false;
        for (int p = 0; p < _safetyPolicies.Count; p++)
        {
            if (!ReferenceEquals(_safetyPolicies[p], other._safetyPolicies[p])
                && !_safetyPolicies[p].Equals(other._safetyPolicies[p])) return false;
        }

        return true;
    }

    /// <summary>
    ///     Content hash over the sorted rules plus the policy list, consistent with
    ///     <see cref="Equals(PermissionRuleset?)" />.
    /// </summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        for (int i = 0; i < _sortedRules.Length; i++) hash.Add(_sortedRules[i]);
        for (int p = 0; p < _safetyPolicies.Count; p++) hash.Add(_safetyPolicies[p]);
        return hash.ToHashCode();
    }

    /// <summary>
    ///     Returns <see langword="true" /> when any policy already identified as applicable
    ///     suppresses the Allow rule with the given pattern for this argument. The caller
    ///     collects the set in its single policy pass, so <see cref="IArgSafetyPolicy.AppliesTo" />
    ///     runs once per evaluation instead of once per Allow rule.
    /// </summary>
    private static bool SuppressAllow(
        IArgSafetyPolicy firstApplicable,
        List<IArgSafetyPolicy>? moreApplicable,
        string rulePattern,
        string argPath)
    {
        if (firstApplicable.SuppressAllow(rulePattern, argPath))
            return true;
        if (moreApplicable is not null)
        {
            for (int p = 0; p < moreApplicable.Count; p++)
            {
                if (moreApplicable[p].SuppressAllow(rulePattern, argPath))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Merges extra deny targets from two policies, de-duplicated (Ordinal).
    ///     Allocated only when 2+ policies yield targets for one call.
    /// </summary>
    private static IReadOnlyList<string> MergeTargets(IReadOnlyList<string> first, IReadOnlyList<string> second)
    {
        var merged = new List<string>(first.Count + second.Count);
        for (int i = 0; i < first.Count; i++) merged.Add(first[i]);
        for (int i = 0; i < second.Count; i++)
        {
            string candidate = second[i];
            bool seen = false;
            for (int j = 0; j < merged.Count; j++)
            {
                if (merged[j].Equals(candidate, StringComparison.Ordinal)) { seen = true; break; }
            }
            if (!seen) merged.Add(candidate);
        }

        return merged;
    }

    private static bool MatchesAnyTarget(IReadOnlyList<string> targets, PermissionRule rule)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            if (rule.MatchesPattern(targets[i])) return true;
        }
        return false;
    }

    private static string KeyFor(PermissionRule rule) => rule.Permission + ":" + rule.Pattern;

    private static int PatternSpecificity(string pattern)
    {
        if (pattern == "*") return 0;
        // Manual star counter — avoids the LINQ `.Count(c => c == '*')` closure allocation.
        int stars = 0;
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '*') stars++;
        }
        return pattern.Length - stars * 2;
    }

    private static int DenyRank(PermissionAction action) => action switch
    {
        PermissionAction.Deny => 2,
        PermissionAction.Ask => 1,
        _ => 0
    };
}

/// <summary>
///     Single permission rule.
/// </summary>
/// <param name="Permission">The permission/tool name (or <c>"*"</c> to match all).</param>
/// <param name="Pattern">
///     A glob pattern matching the argument path. <c>*</c> matches any sequence, <c>?</c> matches one
///     char.
/// </param>
/// <param name="Action">The action to take when this rule matches.</param>
public sealed record PermissionRule(
    string Permission,
    string Pattern,
    PermissionAction Action)
{
    /// <summary>
    ///     Shared compiled-glob cache (#195): bounded LRU
    ///     (<see cref="BoundedPatternRegexCache.DefaultCapacity" /> entries) instead of the
    ///     former unbounded process-lifetime dictionary. Patterns are highly repeated across
    ///     rulesets (most agents share the same builtin patterns), so caching avoids re-compiling
    ///     the same regex on every <see cref="MatchesPattern" /> call without growing without limit.
    /// </summary>
    /// <remarks>
    ///     Written only during startup via <see cref="RegexCacheProvider" />, then frozen on
    ///     first use so no running agent can have its matching style swapped underneath it.
    ///     <c>volatile</c> publishes the fully constructed cache to every reader; the one-time
    ///     write and the freeze are serialized by <see cref="RegexCacheGate" />.
    /// </remarks>
    private static volatile IPatternRegexCache _regexCache = new BoundedPatternRegexCache();

    private static readonly object RegexCacheGate = new();
    private static volatile bool _regexCacheFrozen;

    // Settable once at startup before the first MatchesPattern call; after that the
    // cache is frozen and any assignment throws InvalidOperationException (see field doc).
    public static IPatternRegexCache RegexCacheProvider
    {
        get => _regexCache;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (RegexCacheGate)
            {
                if (_regexCacheFrozen)
                {
                    throw new InvalidOperationException(
                        "The glob-regex cache is frozen after first use and cannot be replaced at runtime.");
                }

                _regexCache = value;
            }
        }
    }

    /// <summary>
    ///     Returns <see langword="true" /> if this rule applies to the given permission name
    ///     (case-insensitive), if <see cref="Permission" /> is <c>"*"</c>, or — since sprint 6 C2 —
    ///     if <see cref="Permission"/> names a <see cref="ToolCategory"/> that contains the tool
    ///     (e.g. permission <c>"exec"</c> matches the <c>bash</c> tool).
    /// </summary>
    /// <param name="permission">The permission name to test.</param>
    public bool MatchesPermission(string permission) =>
        Permission == "*"
        || Permission.Equals(permission, StringComparison.OrdinalIgnoreCase)
        || ToolCategories.CategoryMatches(Permission, permission);

    /// <summary>
    ///     Returns <see langword="true" /> if <see cref="Pattern" /> matches the given argument path.
    /// </summary>
    /// <param name="argPath">The argument path (file path, command string, etc.).</param>
    public bool MatchesPattern(string argPath)
    {
        // Fast path: wildcard matches everything.
        if (Pattern == "*") return true;
        // No per-call canonical strings (#1528): the cached regex is compiled
        // from the canonical pattern with a separator class matching both '/'
        // and '\' (see BoundedPatternRegexCache.CompileGlob), so the raw
        // argPath matches directly with identical cross-OS semantics.
        return GetOrCompileRegex(Pattern).IsMatch(argPath);
    }

    private static System.Text.RegularExpressions.Regex GetOrCompileRegex(string pattern)
    {
        // Delegates to the process-wide bounded cache; the closure allocation of
        // the old GetOrAdd factory is gone — compilation lives in the cache.
        return GetRegexCache().GetOrAdd(pattern);
    }

    /// <summary>
    ///     Reads the frozen cache without taking a lock on the hot path. The first call
    ///     freezes the cache under <see cref="RegexCacheGate" /> so a concurrent
    ///     <see cref="RegexCacheProvider" /> assignment can never win after matching
    ///     has begun.
    /// </summary>
    private static IPatternRegexCache GetRegexCache()
    {
        if (_regexCacheFrozen)
        {
            return _regexCache;
        }

        lock (RegexCacheGate)
        {
            if (!_regexCacheFrozen)
            {
                _regexCacheFrozen = true;
            }

            return _regexCache;
        }
    }
}

/// <summary>
///     Permission action returned by <see cref="PermissionRuleset.Evaluate" />.
/// </summary>
public enum PermissionAction
{
    /// <summary>Allow the action without prompting the user.</summary>
    Allow,

    /// <summary>Prompt the user for a one-off or persistent decision.</summary>
    Ask,

    /// <summary>Reject the action; the tool call returns an error.</summary>
    Deny
}

/// <summary>
///     A request for a permission decision, surfaced to the user via <see cref="IPermissionService.AskUserAsync" />.
/// </summary>
/// <param name="Permission">The permission/tool name being requested.</param>
/// <param name="Pattern">The matched pattern (for display only).</param>
/// <param name="Args">The raw JSON arguments of the tool call.</param>
/// <param name="AlwaysOptions">Persistent-decision options the user may pick (e.g. <c>"always-allow"</c>).</param>
/// <param name="InvocationId">
///     The tool-call id of the requesting execution (#49 PR4). Carried from
///     <c>ToolDispatcher</c> (where the invocation is born) so the asker can
///     bind the approval gate to this exact attempt. <see langword="null" />
///     marks a legacy request (e.g. a mid-execution <c>ToolContext.Ask</c>)
///     whose gate stays unbound and resolves via the gate-only path.
/// </param>
/// <param name="Generation">
///     The 1-based approval attempt (#49 PR4). The dispatcher asks once per
///     dispatch, so this is 1 today; a retried attempt re-asked later binds a
///     new generation and a replayed old one is rejected as stale.
/// </param>
public sealed record PermissionRequest(
    string Permission,
    string Pattern,
    JsonElement Args,
    IReadOnlyList<string> AlwaysOptions,
    string? InvocationId = null,
    int Generation = 1)
{
    /// <summary>
    ///     Create a request from possibly short-lived <see cref="JsonElement" />
    ///     args. The args are cloned so the request owns them beyond the source
    ///     <see cref="JsonDocument" /> lifetime (#87).
    /// </summary>
    public static PermissionRequest Create(
        string permission,
        string pattern,
        JsonElement args,
        IReadOnlyList<string> alwaysOptions,
        string? invocationId = null,
        int generation = 1) =>
        new(permission, pattern, OwnedJson.CloneOwned(args), alwaysOptions, invocationId, generation);
}

/// <summary>
///     The user's response to a <see cref="PermissionRequest" />.
/// </summary>
/// <param name="Action">The action to apply.</param>
/// <param name="PersistDecision">When <see langword="true" />, the decision is written back to the agent's ruleset.</param>
public sealed record PermissionResponse(
    PermissionAction Action,
    bool PersistDecision);

/// <summary>
///     Service for permission checks.
/// </summary>
/// <remarks>
///     <para>
///         The permission service is the single authority that decides whether a tool call may
///         proceed. It combines the agent's static <see cref="PermissionRuleset" /> with an optional
///         interactive <c>userAsker</c> callback for <see cref="PermissionAction.Ask" /> decisions.
///     </para>
///     <para>
///         Implementations MUST be thread-safe. The default <c>PermissionService</c> lives in
///         <c>Harbor.Application</c>.
///     </para>
/// </remarks>
public interface IPermissionService
{
    /// <summary>
    ///     Check whether a tool call should be allowed, asked, or denied.
    /// </summary>
    /// <param name="agentName">The agent requesting the action (used to look up its ruleset).</param>
    /// <param name="toolName">The tool name (e.g. <c>read</c>, <c>bash</c>).</param>
    /// <param name="args">The raw JSON arguments of the tool call.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="invocationId">
    ///     The tool-call id of the requesting execution (#49 PR4), forwarded
    ///     into the <see cref="PermissionRequest" /> so the asker can bind the
    ///     approval gate. <see langword="null" /> keeps the legacy unbound ask.
    /// </param>
    /// <param name="generation">The 1-based approval attempt (#49 PR4).</param>
    /// <returns>The <see cref="PermissionResponse" />, or failure if the agent is not registered.</returns>
    public Task<Result<PermissionResponse>> CheckAsync(
        string agentName,
        string toolName,
        JsonElement args,
        CancellationToken ct = default,
        string? invocationId = null,
        int generation = 1);

    /// <summary>
    ///     Prompt the user for a permission decision. Falls back to <see cref="PermissionAction.Deny" />
    ///     when no UI is configured.
    /// </summary>
    /// <param name="request">The permission request to surface.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The user's <see cref="PermissionResponse" />.</returns>
    public Task<Result<PermissionResponse>> AskUserAsync(
        PermissionRequest request,
        CancellationToken ct = default);

    /// <summary>
    ///     Return the ruleset currently bound to the named agent, or <see cref="PermissionRuleset.Empty" />
    ///     if the agent is not registered.
    /// </summary>
    /// <param name="agentName">The agent name to look up.</param>
    /// <returns>The agent's ruleset.</returns>
    public PermissionRuleset GetRuleset(string agentName);

    /// <summary>
    ///     Persist the current in-memory permission decisions to the config store.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Success, or failure with an error message.</returns>
    public Task<Result> SaveAsync(CancellationToken ct = default);
}
