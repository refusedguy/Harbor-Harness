using System.Diagnostics;
using Harbor.Application.Sessions;

namespace Harbor.Application.Agents;

/// <summary>
///     Owns the turn pipeline's diagnostic activity snapshots and telemetry tags:
///     the HARBOR_DEBUG memory/provider retry snapshots plus the turn, usage,
///     context and stop-reason tags shared by the turn runner and stream owner.
/// </summary>
internal static class TurnDiagnostics
{
    private static readonly ActivitySource DebugSource = new("Harbor.Debug");
    private static readonly bool DebugOptIn =
        Environment.GetEnvironmentVariable("HARBOR_DEBUG")?.ToLowerInvariant() is "1" or "true" or "yes" or "on";

    internal static void EmitMemoryDebug(string sessionId, int turn)
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return;
        using Activity? activity = DebugSource.StartActivity("memory");
        if (activity is null) return;
        activity.SetTag("session.id", sessionId);
        activity.SetTag("turn.id", turn);
        try
        {
            activity.SetTag("heap_bytes", GC.GetTotalMemory(forceFullCollection: false));
            using Process process = Process.GetCurrentProcess();
            activity.SetTag("working_set_bytes", process.WorkingSet64);
            activity.SetTag("threads", process.Threads.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Snapshot fields are best-effort; the turn must never fail on diagnostics.
        }
    }

    internal static void EmitProviderRetryDebug(string sessionId, ModelInfo model, int attempt, ProviderErrorKind kind)
    {
        if (!DebugOptIn || !DebugSource.HasListeners()) return;
        using Activity? activity = DebugSource.StartActivity("provider");
        if (activity is null) return;
        activity.SetTag("session.id", sessionId);
        activity.SetTag("provider.op", "retry");
        activity.SetTag("gen_ai.provider.name", model.ProviderId);
        activity.SetTag("gen_ai.request.model", model.Id);
        activity.SetTag("provider.attempt", attempt);
        activity.SetTag("provider.error_kind", kind.ToString());
    }

    internal static void TagTurnError(Activity? activity, string error)
    {
        if (activity is null || !activity.IsAllDataRequested) return;
        activity.SetTag("error", error);
        activity.SetTag("turn.stop_reason", "error");
        activity.SetStatus(ActivityStatusCode.Error, error);
    }

    internal static void TagTurnUsage(Activity? activity, Usage? usage, ModelInfo model)
    {
        if (activity is null || !activity.IsAllDataRequested || usage is null) return;
        activity.SetTag("tokens.in", usage.InputTokens);
        activity.SetTag("tokens.out", usage.OutputTokens);
        if (usage.CacheReadTokens is int cacheRead) activity.SetTag("tokens.cache_read", cacheRead);
        if (usage.CacheWriteTokens is int cacheWrite) activity.SetTag("tokens.cache_write", cacheWrite);
        if (usage.ReasoningTokens is int reasoning) activity.SetTag("tokens.reasoning", reasoning);
        long actualInput = (long)usage.InputTokens
            + (usage.CacheReadTokens ?? 0)
            + (usage.CacheWriteTokens ?? 0);
        activity.SetTag("context.provider_input_tokens_actual", actualInput);
        if (!model.Pricing.IsUnknown) activity.SetTag("turn.cost_usd", decimal.ToDouble(model.Pricing.CalculateCost(usage)));
    }

    internal static void TagContextObservability(Activity? activity, ContextObservabilitySnapshot snapshot)
    {
        if (activity is null || !activity.IsAllDataRequested) return;
        activity.SetTag("context.system_prompt_chars", snapshot.SystemPromptChars);
        activity.SetTag("context.system_prompt_tokens_estimated", snapshot.SystemPromptTokensEstimated);
        activity.SetTag("context.tool_definition_count", snapshot.ToolDefinitionCount);
        activity.SetTag("context.tool_definition_bytes", snapshot.ToolDefinitionBytes);
        activity.SetTag("context.tool_definition_tokens_estimated", snapshot.ToolDefinitionTokensEstimated);
        activity.SetTag("context.skill_catalog_count", snapshot.SkillCatalogCount);
        activity.SetTag("context.skill_catalog_chars", snapshot.SkillCatalogChars);
        activity.SetTag("context.skill_catalog_tokens_estimated", snapshot.SkillCatalogTokensEstimated);
        activity.SetTag("context.project_context_tokens_estimated", snapshot.ProjectContextTokensEstimated);
        activity.SetTag("context.message_history_tokens_estimated", snapshot.MessageHistoryTokensEstimated);
        activity.SetTag("context.context_window", snapshot.ContextWindow);
        activity.SetTag("context.reserved_output_tokens", snapshot.ReservedOutputTokens);
        if (snapshot.EstimatedRemainingBudget is int remaining)
            activity.SetTag("context.estimated_remaining_budget", remaining);
    }

    internal static string StopReasonName(StopReason reason) => reason switch
    {
        StopReason.Stop => "stop",
        StopReason.Length => "length",
        StopReason.ToolUse => "tool_use",
        StopReason.ContentFilter => "content_filter",
        StopReason.Error => "error",
        StopReason.Aborted => "aborted",
        _ => reason.ToString().ToLowerInvariant(),
    };
}
