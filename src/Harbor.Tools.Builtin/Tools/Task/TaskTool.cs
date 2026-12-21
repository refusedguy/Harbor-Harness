using Harbor.Abstractions.Agents;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Sub-agent delegation surface. Validates the requested sub-agent (name,
///     registry membership, IsSubAgent flag) and then EXECUTES it through
///     <see cref="ISubAgentRunner" />: the run happens in an isolated session bound to the
///     sub-agent definition, and the sub-run's final assistant text is returned as this
///     tool's output for the parent agent.
/// </summary>
/// <remarks>
///     <para>
///         When no runner is wired (e.g. legacy call sites), execution fails with an
///         explicit error instead of fabricating success — never fake a run that did not
///         happen (G4). Nesting is refused up front via <see cref="ISubAgentRunner.CanSpawn" />
///         so a sub-agent cannot recurse into <c>task</c>.
///     </para>
/// </remarks>
[ToolInfo(
    "task",
    "Task",
    "Delegate a self-contained task to a sub-agent (explore, plan, or custom agents marked as sub-agents). The sub-agent runs in its own isolated session with its own context window and tool access; only its final answer is returned here. Use it for wide read-only reconnaissance or focused planning that would otherwise flood your context. The sub-agent cannot spawn further sub-agents. Long independent work: pass background=true and continue other work — the final report arrives as a follow-up message, no polling needed.",
    Glyph = "☐",
    ExecutionMode = ExecutionMode.Sequential,
    PromptSnippet = "task: delegate a self-contained task to a sub-agent and receive its final report",
    PromptGuidelines = new[]
    {
        "`prompt` must be fully self-contained: include file paths, constraints, and exactly what to report back",
        "sub-agents cannot see this conversation and cannot delegate further — do not ask them to call `task`",
        "prefer `task(explore)` for broad code searches, keep small lookups in your own session",
        "long independent recon: `background: true`, keep working — the report arrives as a follow-up message, do not poll"
    })]
[ToolSchema]
[ToolParam("agent", "string", Description = "Name of the sub-agent to use (e.g. 'explore', 'plan')", Required = true)]
[ToolParam("prompt", "string", Description = "Task description for the sub-agent. Should be self-contained.", Required = true)]
[ToolParam("background", "boolean", Description = "Run detached and return immediately with a handle (task_N). The final report arrives as a follow-up message; continue other work meanwhile.")]
[ToolParam("max_steps", "integer", Description = "Optional hard cap on child loop steps (1-100).")]
[ToolParam("timeout_seconds", "integer", Description = "Optional per-child timeout in seconds (1-3600).")]
public sealed partial class TaskTool : ITool
{
    /// <summary>Hard cap on steps granted to one child run.</summary>
    public const int MaxChildSteps = 100;

    /// <summary>Hard cap on a requested per-child timeout.</summary>
    public const int MaxChildTimeoutSeconds = 3600;

    private readonly IAgentRegistry _agents;
    private readonly ILogger<TaskTool> _logger;
    private readonly ISubAgentRunner? _subAgents;
    private readonly IBackgroundTaskRegistry? _backgroundTasks;

    public TaskTool(IAgentRegistry agents, ILogger<TaskTool> logger, ISubAgentRunner? subAgents = null, IBackgroundTaskRegistry? backgroundTasks = null)
    {
        _agents = agents;
        _logger = logger;
        _subAgents = subAgents;
        _backgroundTasks = backgroundTasks;
    }

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;

    public Result ValidateArguments(JsonElement args)
    {
        Result<string> agent = JsonArgValidator.RequiredString(
            args, "agent", "Missing required argument 'agent'.");
        if (agent.IsFailure)
            return agent;

        Result<string> prompt = JsonArgValidator.RequiredString(
            args, "prompt", "Missing required argument 'prompt'.");
        if (prompt.IsFailure)
            return prompt;

        Result<bool> background = JsonArgValidator.OptionalBool(
            args, "background", "Optional argument 'background' must be a boolean.");
        if (background.IsFailure)
            return background;

        Result steps = JsonArgValidator.OptionalIntInRange(
            args, "max_steps", 1, MaxChildSteps,
            $"Optional argument 'max_steps' must be an integer between 1 and {MaxChildSteps}.");
        if (steps.IsFailure)
            return steps;

        return JsonArgValidator.OptionalIntInRange(
            args, "timeout_seconds", 1, MaxChildTimeoutSeconds,
            $"Optional argument 'timeout_seconds' must be an integer between 1 and {MaxChildTimeoutSeconds}.");
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string agentName = args.GetProperty("agent").GetString()!;
        string prompt = args.GetProperty("prompt").GetString()!;

        // ROP-A Z1 п.6: validation composes into one railway; each failure keeps its own
        // message at its source; the available-agents hint is built only on failure paths.
        Result<AgentDefinition> validated = AgentName.TryCreate(agentName)
            .MapError(e => $"Invalid agent name: {e}")
            .Bind(name => _agents.GetAgent(name).MapError(_ =>
                $"Unknown sub-agent: '{agentName}'. Available sub-agents: " +
                string.Join(", ", _agents.GetAllAgents()
                    .Where(a => a.IsSubAgent).Select(a => a.Name.Value))))
            .Ensure(a => a.IsSubAgent,
                $"Agent '{agentName}' is not a sub-agent. Only agents with IsSubAgent=true can be used with task.");

        if (validated.IsFailure)
            return ToolResult.Error(validated.Error);

        if (_subAgents is null)
            return NotImplementedResult(agentName, prompt);

        if (!_subAgents.CanSpawn)
        {
            TaskToolLog.NestedInvocationRefused(_logger, agentName, context.Agent);
            return ToolResult.Error(
                "Sub-agents cannot invoke 'task'. Finish your part of the work with your own tools; " +
                "the parent agent will aggregate results.");
        }

        // Surface activity while the sub-run streams elsewhere.
        await context.ReportProgress(
            new ToolProgressUpdate($"Running sub-agent '{agentName}'…"), cancellationToken);

        int? maxSteps = ReadOptionalInt(args, "max_steps", MaxChildSteps);
        int? timeoutSeconds = ReadOptionalInt(args, "timeout_seconds", MaxChildTimeoutSeconds);
        AgentDefinition childAgent = maxSteps is { } steps
            ? validated.Value with { MaxSteps = steps }
            : validated.Value;
        var request = new SubAgentRunRequest(
            prompt,
            ParentSessionId: context.SessionId,
            ParentMessageId: context.MessageId);

        // Detached launch: the run is bound to this turn's token (parent abort
        // cancels it, turn boundaries do not) and scheduled on the pool — the
        // tool returns the handle NOW, the report pings the loop on completion.
        if (args.TryGetProperty("background", out var bgEl) && bgEl.ValueKind == JsonValueKind.True)
        {
            if (_backgroundTasks is null)
                return ToolResult.Error(
                    "Background execution is unavailable in this configuration (no registry wired). Run without 'background' instead.");

            CancellationTokenSource? timeoutCts = timeoutSeconds is { } seconds
                ? new CancellationTokenSource(TimeSpan.FromSeconds(seconds))
                : null;
            CancellationTokenSource? linkedCts = timeoutCts is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            CancellationToken runCt = linkedCts?.Token ?? cancellationToken;
            var started = _backgroundTasks.Start(
                agentName,
                context.SessionId,
                async ct =>
                {
                    try
                    {
                        Result<SubAgentRunResult> run = await _subAgents!.RunAsync(childAgent, request, ct)
                            .ConfigureAwait(false);
                        if (run.IsFailure
                            && timeoutCts?.IsCancellationRequested == true
                            && !cancellationToken.IsCancellationRequested
                            && timeoutSeconds is { } limit)
                        {
                            return TimeoutFailure(run.Error, agentName, limit);
                        }

                        return run;
                    }
                    finally
                    {
                        linkedCts?.Dispose();
                        timeoutCts?.Dispose();
                    }
                },
                runCt);
            if (started.IsFailure)
            {
                linkedCts?.Dispose();
                timeoutCts?.Dispose();
                return ToolResult.Error(started.Error);
            }

            await context.ReportProgress(
                new ToolProgressUpdate($"Sub-agent '{agentName}' running in background as {started.Value}…"), cancellationToken);
            return ToolResult.Success(
                $"[sub-agent '{agentName}' started in background as {started.Value} — continue other work; its final report will arrive as a follow-up message]");
        }

        CancellationTokenSource? foregroundTimeoutCts = timeoutSeconds is { } foregroundSeconds
            ? new CancellationTokenSource(TimeSpan.FromSeconds(foregroundSeconds))
            : null;
        CancellationTokenSource? foregroundLinkedCts = foregroundTimeoutCts is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, foregroundTimeoutCts.Token);
        Result<SubAgentRunResult> result;
        bool timedOut;
        try
        {
            result = await _subAgents.RunAsync(
                childAgent,
                request,
                foregroundLinkedCts?.Token ?? cancellationToken).ConfigureAwait(false);
            timedOut = foregroundTimeoutCts?.IsCancellationRequested == true
                && !cancellationToken.IsCancellationRequested;
        }
        finally
        {
            foregroundLinkedCts?.Dispose();
            foregroundTimeoutCts?.Dispose();
        }

        if (result.IsFailure && timedOut && timeoutSeconds is { } timeoutLimit)
        {
            result = TimeoutFailure(result.Error, agentName, timeoutLimit);
        }

        return result.Match(
            run => SuccessResult(run),
            err => FailureResult(err, agentName));
    }

    private static int? ReadOptionalInt(JsonElement args, string name, int max)
    {
        if (!args.TryGetProperty(name, out JsonElement element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out int value))
        {
            return null;
        }

        return Math.Clamp(value, 1, max);
    }

    private static Result<SubAgentRunResult> TimeoutFailure(string error, string agentName, int timeoutSeconds)
    {
        Maybe<SubAgentResumeHint> hint = SubAgentFailureFormat.TryExtractResumeHint(error, agentName);
        string message = $"Sub-agent '{agentName}' timed out after {timeoutSeconds}s.";
        if (hint.HasValue)
        {
            message = SubAgentFailureFormat.WithResumeTrailer(
                message + $" Its partial history is preserved in session {hint.Value.SessionId}.",
                hint.Value.SessionId);
        }

        return Result.Failure<SubAgentRunResult>(message);
    }

    private static ToolResult FailureResult(string error, string agentName)
    {
        // The hint is metadata, not part of the error text: a failure
        // with no resumable session carries NO metadata at all, so the
        // absence is unwrapped here instead of being boxed as an empty
        // Maybe.
        Maybe<SubAgentResumeHint> hint = SubAgentFailureFormat.TryExtractResumeHint(error, agentName);
        return ToolResult.Error(error, hint.HasValue ? hint.Value : null);
    }

    private ToolResult SuccessResult(SubAgentRunResult run)
    {
        TaskToolLog.SubAgentCompleted(_logger, run.AgentName, run.SessionId, run.NewMessages, run.FinalOutput.Length);
        // [UX6] #266: the child cost delta rides the envelope header so the
        // parent model sees what the delegation burned. Zero-cost runs keep
        // the legacy shape byte-identical.
        string costSuffix = run.HasUsage
            ? $", +{run.ChildUsage!.InputTokens}↑ {run.ChildUsage.OutputTokens}↓"
            : string.Empty;
        return ToolResult.Success($"""
                                   [sub-agent '{run.AgentName}' finished — session {run.SessionId}, {run.NewMessages} message(s){costSuffix}]

                                   {run.FinalOutput}
                                   """,
            metadata: run.ChildUsage);
    }

    private ToolResult NotImplementedResult(string agentName, string prompt)
    {
        // G4: honest failure when the host did not wire a runner — never fabricate a run
        // that did not happen.
        TaskToolLog.NoRunnerWired(_logger, agentName, prompt.Length);
        return ToolResult.Error(
            $"Sub-agent execution is unavailable in this configuration (no runner wired). Do the work yourself with the available tools instead.");
    }
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="TaskTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class TaskToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Nested 'task' invocation refused: agent={Agent} caller={Caller}")]
    public static partial void NestedInvocationRefused(ILogger logger, string agent, string caller);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Sub-agent completed: agent={Agent} session={SessionId} messages={Messages} outputChars={Length}")]
    public static partial void SubAgentCompleted(ILogger logger, string agent, string sessionId, int messages, int length);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "No sub-agent runner wired: agent={Agent} promptLength={Length}")]
    public static partial void NoRunnerWired(ILogger logger, string agent, int length);
}
