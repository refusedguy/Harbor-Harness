namespace Harbor.Evals.Constraints;

/// <summary>One explicit constraint violation, deterministic and independent of input file order.</summary>
internal sealed record ConstraintViolation(string Constraint, string Kind, string Path);

internal sealed record ConstraintEvaluation(bool Pass, IReadOnlyList<ConstraintViolation> Violations)
{
    public static ConstraintEvaluation Passed { get; } = new(true, []);
}

/// <summary>
///     Evaluates task constraints against the initial and final SHA-256
///     manifests. Hashing proves the final state only: it cannot detect a file
///     that was created and deleted again during the attempt. That limitation
///     is documented in evals/README.md.
/// </summary>
internal static class ConstraintEvaluator
{
    public static ConstraintEvaluation Evaluate(
        EvalConstraints constraints,
        WorkspacePreparer.FileManifest before,
        WorkspacePreparer.FileManifest after)
    {
        Dictionary<string, string> initial = Normalize(before.Files);
        Dictionary<string, string> final = Normalize(after.Files);
        List<string> added = final.Keys.Where(k => !initial.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        List<string> removed = initial.Keys.Where(k => !final.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        List<string> changed = final.Keys
            .Where(k => initial.TryGetValue(k, out string? hash) && !string.Equals(hash, final[k], StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        var violations = new List<ConstraintViolation>();
        if (constraints.ReadOnly)
        {
            foreach (string path in added)
                violations.Add(new("readOnly", "added", path));
            foreach (string path in removed)
                violations.Add(new("readOnly", "removed", path));
            foreach (string path in changed)
                violations.Add(new("readOnly", "changed", path));
        }

        string[] mustRemain = constraints.MustRemainUnchanged ?? [];
        string[] mustNotModify = constraints.MustNotModifyExisting ?? [];
        string[] forbidden = constraints.ForbiddenPaths ?? [];
        string[] mustNotCreate = constraints.MustNotCreate ?? [];
        string[]? allowed = constraints.AllowedChanges;

        foreach (string path in final.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (GlobMatcher.MatchesAny(forbidden, path))
                violations.Add(new("forbiddenPaths", "forbidden_exists", path));
        }

        foreach (string path in added)
        {
            if (GlobMatcher.MatchesAny(mustNotCreate, path))
                violations.Add(new("mustNotCreate", "created", path));
        }

        foreach (string path in initial.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            bool protectedUnchanged = GlobMatcher.MatchesAny(mustRemain, path);
            bool protectedExisting = GlobMatcher.MatchesAny(mustNotModify, path);
            if (!protectedUnchanged && !protectedExisting)
                continue;

            if (!final.TryGetValue(path, out string? afterHash))
            {
                if (protectedUnchanged)
                    violations.Add(new("mustRemainUnchanged", "removed", path));
                if (protectedExisting)
                    violations.Add(new("mustNotModifyExisting", "removed", path));
            }
            else if (!string.Equals(initial[path], afterHash, StringComparison.Ordinal))
            {
                if (protectedUnchanged)
                    violations.Add(new("mustRemainUnchanged", "changed", path));
                if (protectedExisting)
                    violations.Add(new("mustNotModifyExisting", "changed", path));
            }
        }

        if (allowed is not null)
        {
            foreach (string path in added)
            {
                if (!GlobMatcher.MatchesAny(allowed, path))
                    violations.Add(new("allowedChanges", "added_not_allowed", path));
            }

            foreach (string path in removed)
            {
                if (!GlobMatcher.MatchesAny(allowed, path))
                    violations.Add(new("allowedChanges", "removed_not_allowed", path));
            }

            foreach (string path in changed)
            {
                if (!GlobMatcher.MatchesAny(allowed, path))
                    violations.Add(new("allowedChanges", "changed_not_allowed", path));
            }
        }

        IReadOnlyList<ConstraintViolation> ordered = violations
            .Distinct()
            .OrderBy(v => v.Constraint, StringComparer.Ordinal)
            .ThenBy(v => v.Kind, StringComparer.Ordinal)
            .ThenBy(v => v.Path, StringComparer.Ordinal)
            .ToList();
        return ordered.Count == 0 ? ConstraintEvaluation.Passed : new ConstraintEvaluation(false, ordered);
    }

    private static Dictionary<string, string> Normalize(Dictionary<string, string> files)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in files.Keys.OrderBy(k => Validation.EvalPath.Normalize(k), StringComparer.Ordinal))
            result[Validation.EvalPath.Normalize(key)] = files[key];
        return result;
    }
}
