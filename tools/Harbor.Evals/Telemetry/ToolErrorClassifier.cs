namespace Harbor.Evals.Telemetry;

internal sealed record ToolClassification(
    string Category,
    string Subcategory,
    string PrimaryOutcome,
    string Source,
    string[] Tags);

/// <summary>
///     Classifies one tool error into a single primary outcome plus
///     non-exclusive behavioral tags. Precedence: structured error_code,
///     compatible trace payload code, text heuristic, unknown. The source of
///     every classification is recorded.
/// </summary>
internal static class ToolErrorClassifier
{
    public const string CatToolFailure = "tool_failure";
    public const string CatPolicyOutcome = "policy_outcome";
    public const string CatUnknown = "unknown";

    public const string TagGoalWithoutActiveGoal = "goal_without_active_goal";

    public static ToolClassification Classify(string? toolName, string? error, string? structuredErrorCode)
    {
        string tool = toolName ?? string.Empty;
        string text = error ?? string.Empty;
        var tags = new List<string>();
        if (string.Equals(tool, "goal", StringComparison.OrdinalIgnoreCase) && LooksLikeNoActiveGoal(text))
            tags.Add(TagGoalWithoutActiveGoal);

        if (!string.IsNullOrWhiteSpace(structuredErrorCode))
        {
            ToolClassification byCode = FromCode(structuredErrorCode.Trim(), text, "error_code");
            return byCode with { Tags = tags.Concat(byCode.Tags).Distinct(StringComparer.Ordinal).ToArray() };
        }

        if (TryExtractLeadingCode(text, out string leadingCode) && leadingCode != "TOOL_ERROR")
        {
            ToolClassification byPayload = FromCode(leadingCode, text, "trace_payload");
            return byPayload with { Tags = tags.Concat(byPayload.Tags).Distinct(StringComparer.Ordinal).ToArray() };
        }

        ToolClassification heuristic = FromText(text);
        if (heuristic.Category == CatUnknown && leadingCode == "TOOL_ERROR")
            heuristic = heuristic with { Source = "trace_payload" };
        return heuristic with { Tags = tags.Concat(heuristic.Tags).Distinct(StringComparer.Ordinal).ToArray() };
    }

    private static ToolClassification FromCode(string code, string text, string source)
    {
        return code switch
        {
            "TOOL_PERMISSION_DENIED" => Result(CatPolicyOutcome, "policy_outcome", "permission_denied", source),
            "TOOL_HOOK_DENIED" => Result(CatPolicyOutcome, "policy_outcome", "permission_denied", source),
            "TOOL_MALFORMED_ARGUMENTS" => Result(CatToolFailure, "argument_error", "malformed_json", source),
            "TOOL_VALIDATION_FAILED" => RefineValidation(text, source),
            "TOOL_NOT_FOUND" => Result(CatToolFailure, "lookup_error", "tool_not_found", source),
            "TOOL_TIMEOUT" => Result(CatToolFailure, "execution_error", "timeout", source),
            "TOOL_EXECUTION_FAILED" => Result(CatToolFailure, "execution_error", "process_failed", source),
            "TOOL_CANCELLED" or "TOOL_ABORTED_BEFORE_DISPATCH" or "TOOL_NOT_STARTED" or "TOOL_ABANDONED"
                => Result(CatToolFailure, "execution_error", "process_failed", source),
            "TOOL_OUTCOME_UNKNOWN" => Result(CatUnknown, "unknown", "unknown", source),
            "TOOL_PERMISSION_FAILED" => Result(CatUnknown, "unknown", "unknown", source),
            "TOOL_ERROR" => FromTextWithFallback(text, source),
            _ => Result(CatUnknown, "unknown", "unknown", source),
        };
    }

    private static ToolClassification RefineValidation(string text, string source)
    {
        string lower = text.ToLowerInvariant();
        if (lower.Contains("missing required", StringComparison.Ordinal) || lower.Contains("required argument", StringComparison.Ordinal)
            || lower.Contains("is required", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "missing_required", source);
        if (lower.Contains("invalid type", StringComparison.Ordinal) || lower.Contains("expected", StringComparison.Ordinal)
            || lower.Contains("must be", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "invalid_type", source);
        return Result(CatToolFailure, "argument_error", "validation_failed", source);
    }

    private static ToolClassification FromTextWithFallback(string text, string source)
    {
        ToolClassification heuristic = FromText(text);
        return heuristic.Category == CatUnknown ? Result(CatUnknown, "unknown", "unknown", source) : heuristic;
    }

    private static ToolClassification FromText(string text)
    {
        string lower = text.ToLowerInvariant();
        if (lower.Length == 0)
            return Result(CatUnknown, "unknown", "unknown", "unknown");

        if (lower.Contains("approval required", StringComparison.Ordinal) || lower.Contains("requires approval", StringComparison.Ordinal))
            return Result(CatPolicyOutcome, "policy_outcome", "approval_required", "text_heuristic");
        if (lower.Contains("permission denied", StringComparison.Ordinal) || lower.Contains("denied by policy", StringComparison.Ordinal)
            || lower.Contains("not permitted", StringComparison.Ordinal))
            return Result(CatPolicyOutcome, "policy_outcome", "permission_denied", "text_heuristic");
        if (lower.Contains("outside workspace", StringComparison.Ordinal) || lower.Contains("workspace boundary", StringComparison.Ordinal)
            || lower.Contains("path escapes", StringComparison.Ordinal))
            return Result(CatPolicyOutcome, "policy_outcome", "workspace_boundary", "text_heuristic");

        if (lower.Contains("oldstring not found", StringComparison.Ordinal) || lower.Contains("old string", StringComparison.Ordinal)
            || lower.Contains("old_string", StringComparison.Ordinal))
            return Result(CatToolFailure, "edit_error", "old_string_not_found", "text_heuristic");
        if (lower.Contains("ambiguous", StringComparison.Ordinal) || lower.Contains("multiple matches", StringComparison.Ordinal)
            || lower.Contains("more than one match", StringComparison.Ordinal))
            return Result(CatToolFailure, "edit_error", "ambiguous_match", "text_heuristic");
        if (lower.Contains("identical", StringComparison.Ordinal) || lower.Contains("same old and new", StringComparison.Ordinal))
            return Result(CatToolFailure, "edit_error", "identical_edit", "text_heuristic");
        if (lower.Contains("anchor", StringComparison.Ordinal))
            return Result(CatToolFailure, "edit_error", "anchor_mismatch", "text_heuristic");
        if (lower.Contains("stale", StringComparison.Ordinal) || lower.Contains("changed since", StringComparison.Ordinal))
            return Result(CatToolFailure, "edit_error", "stale_observation", "text_heuristic");

        if (lower.Contains("not installed", StringComparison.Ordinal) || lower.Contains("not on path", StringComparison.Ordinal)
            || lower.Contains("command not found", StringComparison.Ordinal) || lower.Contains("executable not found", StringComparison.Ordinal))
            return Result(CatToolFailure, "lookup_error", "executable_not_found", "text_heuristic");
        if (lower.Contains("skill", StringComparison.Ordinal) && lower.Contains("not found", StringComparison.Ordinal))
            return Result(CatToolFailure, "lookup_error", "skill_not_found", "text_heuristic");
        if (lower.Contains("tool", StringComparison.Ordinal) && lower.Contains("not found", StringComparison.Ordinal))
            return Result(CatToolFailure, "lookup_error", "tool_not_found", "text_heuristic");
        if (lower.Contains("no such file", StringComparison.Ordinal) || lower.Contains("file not found", StringComparison.Ordinal)
            || lower.Contains("enoent", StringComparison.Ordinal) || lower.Contains("does not exist", StringComparison.Ordinal))
            return Result(CatToolFailure, "lookup_error", "file_not_found", "text_heuristic");

        if (lower.Contains("malformed json", StringComparison.Ordinal) || lower.Contains("invalid json", StringComparison.Ordinal)
            || lower.Contains("parse json", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "malformed_json", "text_heuristic");
        if (lower.Contains("missing required", StringComparison.Ordinal) || lower.Contains("required argument", StringComparison.Ordinal)
            || lower.Contains("is required", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "missing_required", "text_heuristic");
        if (lower.Contains("invalid type", StringComparison.Ordinal) || lower.Contains("expected type", StringComparison.Ordinal)
            || lower.Contains("must be a", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "invalid_type", "text_heuristic");
        if (lower.Contains("validation", StringComparison.Ordinal) || lower.Contains("invalid argument", StringComparison.Ordinal))
            return Result(CatToolFailure, "argument_error", "validation_failed", "text_heuristic");

        if (lower.Contains("timed out", StringComparison.Ordinal) || lower.Contains("timeout", StringComparison.Ordinal)
            || lower.Contains("deadline exceeded", StringComparison.Ordinal))
            return Result(CatToolFailure, "execution_error", "timeout", "text_heuristic");
        if (lower.Contains("io error", StringComparison.Ordinal) || lower.Contains("i/o error", StringComparison.Ordinal)
            || lower.Contains("input/output", StringComparison.Ordinal))
            return Result(CatToolFailure, "execution_error", "io_error", "text_heuristic");
        if (lower.Contains("exit code", StringComparison.Ordinal) || lower.Contains("process failed", StringComparison.Ordinal)
            || lower.Contains("failed with", StringComparison.Ordinal))
            return Result(CatToolFailure, "execution_error", "process_failed", "text_heuristic");

        return Result(CatUnknown, "unknown", "unknown", "unknown");
    }

    private static bool LooksLikeNoActiveGoal(string text)
    {
        string lower = text.ToLowerInvariant();
        return lower.Contains("has no goal", StringComparison.Ordinal)
            || lower.Contains("no active goal", StringComparison.Ordinal)
            || lower.Contains("no goal", StringComparison.Ordinal);
    }

    private static bool TryExtractLeadingCode(string text, out string code)
    {
        code = string.Empty;
        string trimmed = text.TrimStart();
        if (!trimmed.StartsWith("TOOL_", StringComparison.Ordinal))
            return false;
        int end = 0;
        while (end < trimmed.Length && (char.IsAsciiLetterOrDigit(trimmed[end]) || trimmed[end] == '_'))
            end++;
        if (end == 0)
            return false;
        code = trimmed[..end];
        return true;
    }

    private static ToolClassification Result(string category, string subcategory, string primary, string source) =>
        new(category, subcategory, primary, source, []);
}
