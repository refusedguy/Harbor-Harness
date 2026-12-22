using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.Diagnostics;

namespace Harbor.Application.Agents;

/// <summary>
///     Opt-in deterministic tool-repair settings (<c>HARBOR_TOOL_REPAIR=1</c>).
///     Diagnostics (D1) are always on; normalization and retries are off by default.
/// </summary>
public sealed record ToolRepairOptions(
    bool Enabled,
    int MaxRepairsPerCall = 2,
    int MaxRepairsPerTurn = 8,
    int MaxSameErrorRepeats = 2)
{
    /// <summary>The environment variable that enables deterministic tool repair.</summary>
    public const string EnvironmentVariable = "HARBOR_TOOL_REPAIR";

    /// <summary>Default settings with repair disabled.</summary>
    public static ToolRepairOptions Disabled { get; } = new(false);

    /// <summary>Read <c>HARBOR_TOOL_REPAIR</c> with the shared truthy spelling.</summary>
    public static ToolRepairOptions FromEnvironment() =>
        new(IsEnabledValue(Environment.GetEnvironmentVariable(EnvironmentVariable)));

    internal static bool IsEnabledValue(string? value) =>
        value is "1"
        || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
}

internal sealed class ToolRepairTurnBudget(ToolRepairOptions options)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _errorCounts = new(StringComparer.Ordinal);
    private int _remaining = options.MaxRepairsPerTurn;
    private readonly int _maxSameError = options.MaxSameErrorRepeats;

    public bool TryBegin(string fingerprint)
    {
        lock (_gate)
        {
            if (_remaining <= 0)
            {
                return false;
            }

            _errorCounts.TryGetValue(fingerprint, out int count);
            if (count >= _maxSameError)
            {
                return false;
            }

            _errorCounts[fingerprint] = count + 1;
            _remaining--;
            return true;
        }
    }
}

internal sealed record ToolRepairTraceEvent(string Method, string Phase, string Status, string? Detail);

internal sealed class ToolRepairSession(
    ToolRepairOptions options,
    ToolRepairTurnBudget? turnBudget,
    IMetrics metrics,
    string toolName,
    string sessionId)
{
    private static readonly ActivitySource Source = new("Harbor");
    private readonly List<ToolRepairTraceEvent> _events = [];
    private int _repairsThisCall;
    private bool _rawError;
    private bool _anyApplied;

    public bool RawError => _rawError;

    public void MarkRawError() => _rawError = true;

    public bool TryConsume(string method, string phase, string fingerprint)
    {
        if (_repairsThisCall >= options.MaxRepairsPerCall || turnBudget is null || !turnBudget.TryBegin(fingerprint))
        {
            RecordExhausted(method, phase, "circuit breaker: repair budget exhausted");
            return false;
        }

        _repairsThisCall++;
        metrics.Counter("repair_attempted", 1, Tag("tool", toolName), Tag("method", method));
        return true;
    }

    public void RecordApplied(string method, string phase, string? detail)
    {
        _anyApplied = true;
        metrics.Counter("repair_applied", 1, Tag("tool", toolName), Tag("method", method));
        _events.Add(new ToolRepairTraceEvent(method, phase, "applied", detail));
    }

    public void RecordRejected(string method, string phase, string? detail)
    {
        metrics.Counter("repair_rejected", 1, Tag("tool", toolName), Tag("method", method));
        _events.Add(new ToolRepairTraceEvent(method, phase, "rejected", detail));
    }

    public void RecordExhausted(string method, string phase, string? detail)
    {
        metrics.Counter("repair_exhausted", 1, Tag("tool", toolName), Tag("method", method));
        _events.Add(new ToolRepairTraceEvent(method, phase, "exhausted", detail));
    }

    public void FlushTrace(bool finalIsError)
    {
        for (int i = 0; i < _events.Count; i++)
        {
            ToolRepairTraceEvent evt = _events[i];
            using Activity? activity = Source.StartActivity("Tool.Repair");
            if (activity is null)
            {
                continue;
            }

            activity.SetTag("session.id", sessionId);
            activity.SetTag("gen_ai.tool.name", toolName);
            activity.SetTag("repair.method", evt.Method);
            activity.SetTag("repair.phase", evt.Phase);
            activity.SetTag("repair.status", evt.Status);
            if (evt.Detail is not null)
            {
                activity.SetTag("repair.detail", evt.Detail);
            }

            if (evt.Status == "applied")
            {
                activity.SetTag("repair.execution_success", !finalIsError);
            }

            if (evt.Status is "applied" or "rejected" or "exhausted")
            {
                activity.SetStatus(
                    evt.Status == "applied" ? ActivityStatusCode.Ok : ActivityStatusCode.Error,
                    evt.Status);
            }
        }
    }

    public void CompleteMetrics(bool finalIsError)
    {
        metrics.Counter("tool_calls_total", 1, Tag("tool", toolName));
        if (_rawError || finalIsError)
        {
            metrics.Counter("raw_tool_error", 1, Tag("tool", toolName));
        }

        if (finalIsError)
        {
            metrics.Counter("final_tool_error", 1, Tag("tool", toolName));
        }

        if (_anyApplied && !finalIsError)
        {
            metrics.Counter("post_repair_execution_success", 1, Tag("tool", toolName));
        }
    }

    private static KeyValuePair<string, object?> Tag(string key, object? value) => new(key, value);
}

internal enum ToolRepairPlanKind
{
    NotApplicable,
    Retry,
    ReplaceResult,
    Rejected,
}

internal sealed record ToolRepairPlan(
    ToolRepairPlanKind Kind,
    string Method,
    string Detail,
    JsonElement Args = default,
    ToolResult? Replacement = null);

internal static class ToolRepairEngine
{
    private const int MaxSchemaDepth = 8;
    private const int MaxObservedLines = 120;
    private const int MaxObservedChars = 8000;

    public static bool IsPostFailureCandidate(string toolName, ToolResult result)
    {
        if (!result.IsError)
        {
            return false;
        }

        string? code = result.ErrorInfo?.Code;
        if (code is ToolErrorCodes.PermissionDenied or ToolErrorCodes.PermissionFailed
            or ToolErrorCodes.HookDenied or ToolErrorCodes.AbortedBeforeDispatch
            or ToolErrorCodes.Cancelled or ToolErrorCodes.Timeout
            or ToolErrorCodes.OutcomeUnknown or ToolErrorCodes.NotStarted)
        {
            return false;
        }

        string output = result.Output;
        if (toolName.Equals(WellKnownTools.Write.Value, StringComparison.OrdinalIgnoreCase)
            || toolName.Equals(WellKnownTools.Edit.Value, StringComparison.OrdinalIgnoreCase))
        {
            if (output.Contains("changed on disk since you read it", StringComparison.Ordinal)
                || output.Contains("no longer exists (your version", StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (toolName.Equals(WellKnownTools.Edit.Value, StringComparison.OrdinalIgnoreCase))
        {
            return output.Contains("oldString not found", StringComparison.Ordinal)
                || output.Contains("No changes applied", StringComparison.Ordinal);
        }

        if (toolName.Equals(WellKnownTools.Read.Value, StringComparison.OrdinalIgnoreCase))
        {
            return output.Contains("is beyond file end", StringComparison.Ordinal);
        }

        if (toolName.Equals(WellKnownTools.Patch.Value, StringComparison.OrdinalIgnoreCase))
        {
            return output.Contains("did not match at file line", StringComparison.Ordinal)
                || output.Contains("did not match (context mismatch)", StringComparison.Ordinal);
        }

        return false;
    }

    public static ToolRepairPlan NormalizePreCall(ITool tool, JsonElement rawArgs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeTopLevel(tool, rawArgs, out JsonElement normalized, out string method, out string detail))
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "pre_call_normalize", detail);
        }

        Result validation = tool.ValidateArguments(normalized);
        if (validation.IsFailure)
        {
            return new ToolRepairPlan(
                ToolRepairPlanKind.Rejected,
                method,
                "normalized arguments still fail validation: " + validation.Error);
        }

        return new ToolRepairPlan(ToolRepairPlanKind.Retry, method, detail, normalized);
    }

    public static async Task<ToolRepairPlan> PlanPostFailureAsync(
        ITool tool,
        ToolCallPart toolCall,
        ToolResult result,
        ToolContext context,
        CancellationToken ct)
    {
        string toolName = toolCall.ToolName;
        if (!IsPostFailureCandidate(toolName, result))
        {
            return new ToolRepairPlan(ToolRepairPlanKind.NotApplicable, "none", string.Empty);
        }

        if (toolName.Equals(WellKnownTools.Read.Value, StringComparison.OrdinalIgnoreCase))
        {
            return PlanReadClamp(tool, toolCall, result);
        }

        if (toolName.Equals(WellKnownTools.Edit.Value, StringComparison.OrdinalIgnoreCase))
        {
            if (result.Output.Contains("changed on disk since you read it", StringComparison.Ordinal)
                || result.Output.Contains("no longer exists (your version", StringComparison.Ordinal))
            {
                return await PlanStaleObservationAsync(toolCall, result, context, ct).ConfigureAwait(false);
            }

            return await PlanEditAnchorAsync(tool, toolCall, context, ct).ConfigureAwait(false);
        }

        if (toolName.Equals(WellKnownTools.Write.Value, StringComparison.OrdinalIgnoreCase))
        {
            return await PlanStaleObservationAsync(toolCall, result, context, ct).ConfigureAwait(false);
        }

        if (toolName.Equals(WellKnownTools.Patch.Value, StringComparison.OrdinalIgnoreCase))
        {
            return await PlanPatchRefreshAsync(toolCall, result, context, ct).ConfigureAwait(false);
        }

        return new ToolRepairPlan(ToolRepairPlanKind.NotApplicable, "none", string.Empty);
    }

    private static bool TryNormalizeTopLevel(
        ITool tool,
        JsonElement rawArgs,
        out JsonElement normalized,
        out string method,
        out string detail)
    {
        normalized = default;
        method = "pre_call_normalize";
        detail = string.Empty;
        JsonElement schemaRoot = tool.ParameterSchema.RootElement;
        if (schemaRoot.ValueKind != JsonValueKind.Object)
        {
            detail = "tool schema has no root object";
            return false;
        }

        var state = new NormalizationState();
        JsonElement candidate;
        bool changed = false;
        if (rawArgs.ValueKind == JsonValueKind.String)
        {
            string text = rawArgs.GetString() ?? string.Empty;
            if (TryParseObjectText(text, out JsonElement parsed, out string parseMethod))
            {
                candidate = parsed;
                changed = true;
                state.Methods.Add(parseMethod);
            }
            else
            {
                detail = "top-level string is not an unambiguous JSON object or fenced JSON object";
                return false;
            }
        }
        else if (rawArgs.ValueKind == JsonValueKind.Object)
        {
            candidate = rawArgs;
            if (TryUnwrapArguments(candidate, schemaRoot, out JsonElement unwrapped, out string unwrapMethod))
            {
                candidate = unwrapped;
                changed = true;
                state.Methods.Add(unwrapMethod);
            }
        }
        else
        {
            detail = "arguments are not a JSON object";
            return false;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (!WriteNormalizedValue(writer, candidate, schemaRoot, state, depth: 0))
            {
                detail = state.Reject ?? "ambiguous normalization";
                return false;
            }
        }

        if (state.Reject is not null)
        {
            detail = state.Reject;
            return false;
        }

        if (!changed && !state.Changed)
        {
            detail = "no provably unambiguous schema normalization applies";
            return false;
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        normalized = document.RootElement.Clone();
        var methodList = new List<string>(state.Methods.Count + 1);
        if (changed && state.Methods.Count == 0)
        {
            methodList.Add("normalized");
        }

        for (int i = 0; i < state.Methods.Count; i++)
        {
            bool present = false;
            for (int j = 0; j < methodList.Count; j++)
            {
                if (string.Equals(methodList[j], state.Methods[i], StringComparison.Ordinal))
                {
                    present = true;
                    break;
                }
            }

            if (!present)
            {
                methodList.Add(state.Methods[i]);
            }
        }

        method = methodList.Count == 0 ? "pre_call_normalize" : string.Join(",", methodList);
        detail = "normalized arguments: " + method;
        return true;
    }

    private static bool TryUnwrapArguments(
        JsonElement args,
        JsonElement schemaRoot,
        out JsonElement unwrapped,
        out string method)
    {
        unwrapped = default;
        method = string.Empty;
        if (schemaRoot.TryGetProperty("properties", out JsonElement properties)
            && properties.ValueKind == JsonValueKind.Object
            && properties.TryGetProperty("arguments", out _))
        {
            return false;
        }

        int count = 0;
        JsonElement only = default;
        foreach (JsonProperty property in args.EnumerateObject())
        {
            count++;
            only = property.Value;
            if (!property.NameEquals("arguments"))
            {
                return false;
            }
        }

        if (count != 1)
        {
            return false;
        }

        if (only.ValueKind == JsonValueKind.Object)
        {
            unwrapped = only;
            method = "arguments_wrapper";
            return true;
        }

        if (only.ValueKind == JsonValueKind.String)
        {
            if (TryParseObjectText(only.GetString() ?? string.Empty, out JsonElement parsed, out string parseMethod))
            {
                unwrapped = parsed;
                method = "arguments_wrapper," + parseMethod;
                return true;
            }
        }

        return false;
    }

    private static bool TryParseObjectText(string text, out JsonElement element, out string method)
    {
        element = default;
        method = string.Empty;
        if (TryParseJsonObject(text, out element))
        {
            method = "stringified_json";
            return true;
        }

        string? inner = TryStripMarkdownFence(text);
        if (inner is not null && TryParseJsonObject(inner, out element))
        {
            method = "markdown_fence";
            return true;
        }

        return false;
    }

    private static bool TryParseJsonObject(string text, out JsonElement element)
    {
        element = default;
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? TryStripMarkdownFence(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return null;
        }

        int lineEnd = trimmed.IndexOf('\n');
        if (lineEnd < 0)
        {
            return null;
        }

        if (!trimmed.EndsWith("```", StringComparison.Ordinal))
        {
            return null;
        }

        int closeIndex = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (closeIndex <= lineEnd || closeIndex != trimmed.Length - 3)
        {
            return null;
        }

        return trimmed[(lineEnd + 1)..closeIndex];
    }

    private sealed class NormalizationState
    {
        public List<string> Methods { get; } = [];
        public bool Changed;
        public string? Reject;
    }

    private static bool WriteNormalizedValue(
        Utf8JsonWriter writer,
        JsonElement value,
        JsonElement schema,
        NormalizationState state,
        int depth)
    {
        if (depth > MaxSchemaDepth)
        {
            state.Reject = "schema nesting exceeds normalization depth";
            return false;
        }

        string? expectedType = schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("type", out JsonElement typeEl)
            && typeEl.ValueKind == JsonValueKind.String
            ? typeEl.GetString()
            : null;

        if (value.ValueKind == JsonValueKind.String)
        {
            if (expectedType is "object" or "array")
            {
                string text = value.GetString() ?? string.Empty;
                if (TryParseJsonTextOfKind(text, expectedType, out JsonElement parsed, out string method))
                {
                    state.Changed = true;
                    state.Methods.Add(method);
                    value = parsed;
                }
                else
                {
                    value.WriteTo(writer);
                    return true;
                }
            }
            else if (expectedType is "integer" or "number")
            {
                string? text = value.GetString();
                if (TryParseNumberText(text, expectedType == "integer", out JsonElement number))
                {
                    state.Changed = true;
                    state.Methods.Add("string_to_number");
                    number.WriteTo(writer);
                    return true;
                }

                value.WriteTo(writer);
                return true;
            }
            else if (expectedType == "boolean")
            {
                string? text = value.GetString();
                if (TryParseBoolText(text, out bool boolValue))
                {
                    state.Changed = true;
                    state.Methods.Add("string_to_bool");
                    writer.WriteBooleanValue(boolValue);
                    return true;
                }

                value.WriteTo(writer);
                return true;
            }
        }

        if (value.ValueKind == JsonValueKind.Object && expectedType == "object")
        {
            return WriteNormalizedObject(writer, value, schema, state, depth + 1);
        }

        if (value.ValueKind == JsonValueKind.Array && expectedType == "array")
        {
            writer.WriteStartArray();
            JsonElement itemSchema = default;
            bool hasItemSchema = schema.ValueKind == JsonValueKind.Object
                && schema.TryGetProperty("items", out itemSchema)
                && itemSchema.ValueKind == JsonValueKind.Object;
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (hasItemSchema)
                {
                    if (!WriteNormalizedValue(writer, item, itemSchema, state, depth + 1))
                    {
                        return false;
                    }
                }
                else
                {
                    item.WriteTo(writer);
                }
            }

            writer.WriteEndArray();
            return true;
        }

        value.WriteTo(writer);
        return true;
    }

    private static bool WriteNormalizedObject(
        Utf8JsonWriter writer,
        JsonElement value,
        JsonElement schema,
        NormalizationState state,
        int depth)
    {
        JsonElement properties = default;
        bool hasProperties = schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("properties", out properties)
            && properties.ValueKind == JsonValueKind.Object;
        JsonElement required = default;
        bool hasRequired = schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("required", out required)
            && required.ValueKind == JsonValueKind.Array;

        Dictionary<string, string>? aliases = ReadSchemaAliases(schema);
        HashSet<string>? handledProperties = null;
        if (aliases is not null && aliases.Count > 0)
        {
            handledProperties = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (!aliases.TryGetValue(property.Name, out string? canonical))
                {
                    continue;
                }

                if (!hasProperties || !properties.TryGetProperty(canonical, out _))
                {
                    state.Reject = $"schema alias '{property.Name}' targets unknown property '{canonical}'";
                    return false;
                }

                if (value.TryGetProperty(canonical, out _))
                {
                    state.Reject = $"ambiguous schema alias '{property.Name}': both '{property.Name}' and '{canonical}' are present";
                    return false;
                }

                if (!handledProperties.Add(canonical))
                {
                    state.Reject = $"ambiguous schema alias: multiple aliases target '{canonical}'";
                    return false;
                }
            }

            if (state.Reject is not null)
            {
                return false;
            }
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in value.EnumerateObject())
        {
            string name = property.Name;
            JsonElement propertyValue = property.Value;
            if (aliases is not null && aliases.TryGetValue(name, out string? canonicalName))
            {
                if (!handledProperties!.Remove(canonicalName) || !properties.TryGetProperty(canonicalName, out JsonElement canonicalSchema))
                {
                    continue;
                }

                if (propertyValue.ValueKind == JsonValueKind.Null && !IsRequired(required, hasRequired, canonicalName))
                {
                    state.Changed = true;
                    state.Methods.Add("optional_null");
                    continue;
                }

                state.Changed = true;
                state.Methods.Add("schema_alias");
                writer.WritePropertyName(canonicalName);
                if (!WriteNormalizedValue(writer, propertyValue, canonicalSchema, state, depth + 1))
                {
                    return false;
                }

                continue;
            }

            if (hasProperties && properties.TryGetProperty(name, out JsonElement propertySchema))
            {
                if (propertyValue.ValueKind == JsonValueKind.Null && !IsRequired(required, hasRequired, name))
                {
                    state.Changed = true;
                    state.Methods.Add("optional_null");
                    continue;
                }

                writer.WritePropertyName(name);
                if (!WriteNormalizedValue(writer, propertyValue, propertySchema, state, depth + 1))
                {
                    return false;
                }

                continue;
            }

            writer.WritePropertyName(name);
            propertyValue.WriteTo(writer);
        }

        writer.WriteEndObject();
        return true;
    }

    private static Dictionary<string, string>? ReadSchemaAliases(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Dictionary<string, string>? map = null;
        if (schema.TryGetProperty("aliases", out JsonElement aliases)
            && aliases.ValueKind == JsonValueKind.Object)
        {
            map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty alias in aliases.EnumerateObject())
            {
                if (alias.Value.ValueKind == JsonValueKind.String
                    && alias.Value.GetString() is { Length: > 0 } canonical)
                {
                    AddAlias(map, alias.Name, canonical);
                }
            }
        }

        if (schema.TryGetProperty("properties", out JsonElement properties)
            && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                JsonElement propertySchema = property.Value;
                if (propertySchema.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (propertySchema.TryGetProperty("alias", out JsonElement alias))
                {
                    map ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    AddAliasValue(map, alias, property.Name);
                }

                if (propertySchema.TryGetProperty("aliases", out JsonElement aliasList)
                    && aliasList.ValueKind == JsonValueKind.Array)
                {
                    map ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (JsonElement item in aliasList.EnumerateArray())
                    {
                        AddAliasValue(map, item, property.Name);
                    }
                }
            }
        }

        return map;
    }

    private static void AddAliasValue(Dictionary<string, string> map, JsonElement value, string canonical)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } alias)
        {
            AddAlias(map, alias, canonical);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } aliasName)
                {
                    AddAlias(map, aliasName, canonical);
                }
            }
        }
    }

    private static void AddAlias(Dictionary<string, string> map, string alias, string canonical)
    {
        if (map.TryGetValue(alias, out string? existing)
            && !string.Equals(existing, canonical, StringComparison.Ordinal))
        {
            map[alias] = "\0ambiguous";
            return;
        }

        map[alias] = canonical;
    }

    private static bool IsRequired(JsonElement required, bool hasRequired, string name)
    {
        if (!hasRequired)
        {
            return false;
        }

        foreach (JsonElement item in required.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && string.Equals(item.GetString(), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseJsonTextOfKind(string text, string expectedType, out JsonElement element, out string method)
    {
        element = default;
        method = string.Empty;
        JsonValueKind kind = expectedType == "array" ? JsonValueKind.Array : JsonValueKind.Object;
        if (TryParseJsonKind(text, kind, out element))
        {
            method = "stringified_json";
            return true;
        }

        string? inner = TryStripMarkdownFence(text);
        if (inner is not null && TryParseJsonKind(inner, kind, out element))
        {
            method = "markdown_fence";
            return true;
        }

        return false;
    }

    private static bool TryParseJsonKind(string text, JsonValueKind kind, out JsonElement element)
    {
        element = default;
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind != kind)
            {
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseNumberText(string? text, bool integer, out JsonElement number)
    {
        number = default;
        if (string.IsNullOrEmpty(text) || text != text.Trim())
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Number)
            {
                return false;
            }

            if (integer && !document.RootElement.TryGetInt64(out _))
            {
                return false;
            }

            if (!integer)
            {
                if (!document.RootElement.TryGetDouble(out double parsed) || !double.IsFinite(parsed))
                {
                    return false;
                }
            }

            number = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseBoolText(string? text, out bool value)
    {
        value = false;
        if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static ToolRepairPlan PlanReadClamp(ITool tool, ToolCallPart toolCall, ToolResult result)
    {
        if (toolCall.Args.ValueKind != JsonValueKind.Object)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "read_clamp", "arguments are not an object");
        }

        int total = ParseMarkerInt(result.Output, "the file has ", " lines");
        if (total <= 0)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "read_clamp", "reported file bounds are not positive");
        }

        int requestedOffset = JsonArgs.GetInt(toolCall.Args, "offset") ?? 1;
        int clampedOffset = Math.Min(requestedOffset, total);
        if (clampedOffset < 1)
        {
            clampedOffset = 1;
        }

        int? requestedLimit = JsonArgs.GetInt(toolCall.Args, "limit");
        int? clampedLimit = requestedLimit is { } limit
            ? Math.Clamp(limit, 1, Math.Max(1, total - clampedOffset + 1))
            : null;
        if (clampedOffset == requestedOffset && clampedLimit == requestedLimit)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "read_clamp", "range is already within reported bounds");
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (JsonProperty prop in toolCall.Args.EnumerateObject())
            {
                if (prop.NameEquals("offset"))
                {
                    writer.WriteNumber("offset", clampedOffset);
                }
                else if (prop.NameEquals("limit") && clampedLimit is { } repairedLimit)
                {
                    writer.WriteNumber("limit", repairedLimit);
                }
                else
                {
                    prop.WriteTo(writer);
                }
            }

            if (!toolCall.Args.TryGetProperty("offset", out _))
            {
                writer.WriteNumber("offset", clampedOffset);
            }

            writer.WriteEndObject();
        }

        JsonElement repaired = ParseOwned(buffer.ToArray());
        Result validation = tool.ValidateArguments(repaired);
        if (validation.IsFailure)
        {
            return new ToolRepairPlan(
                ToolRepairPlanKind.Rejected,
                "read_clamp",
                "clamped arguments failed validation: " + validation.Error);
        }

        return new ToolRepairPlan(
            ToolRepairPlanKind.Retry,
            "read_clamp",
            $"clamped read range to offset={clampedOffset}, file lines={total}",
            repaired);
    }

    private static async Task<ToolRepairPlan> PlanEditAnchorAsync(
        ITool tool,
        ToolCallPart toolCall,
        ToolContext context,
        CancellationToken ct)
    {
        if (toolCall.Args.ValueKind != JsonValueKind.Object
            || !toolCall.Args.TryGetProperty("path", out JsonElement pathEl)
            || pathEl.ValueKind != JsonValueKind.String)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "edit arguments have no path");
        }

        string rawPath = pathEl.GetString()!;
        Result<string> resolved = ToolPaths.ResolveAgainst(context.WorkingDirectory, rawPath);
        if (resolved.IsFailure)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", resolved.Error);
        }

        string? content = await ReadTextAsync(resolved.Value, ct).ConfigureAwait(false);
        if (content is null)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "could not read the target file");
        }

        bool multi = toolCall.Args.TryGetProperty("edits", out JsonElement editsEl)
            && editsEl.ValueKind == JsonValueKind.Array
            && editsEl.GetArrayLength() > 0;
        List<EditStep> steps = ReadEditSteps(toolCall.Args, editsEl, multi);
        if (steps.Count == 0)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "no edit steps found");
        }

        string current = content;
        var methods = new List<string>();
        var repairedSteps = new List<EditStep>(steps.Count);
        foreach (EditStep step in steps)
        {
            string oldString = step.OldString;
            string newString = step.NewString;
            if (oldString.Length == 0)
            {
                return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "oldString is empty");
            }

            int exact = TextAnchorMatcher.CountExact(current, oldString);
            if (exact > 0)
            {
                if (!step.ReplaceAll && exact > 1)
                {
                    return new ToolRepairPlan(
                        ToolRepairPlanKind.Rejected,
                        "edit_anchor",
                        $"exact oldString occurs {exact} times; ambiguous");
                }

                if (string.Equals(oldString, newString, StringComparison.Ordinal))
                {
                    return new ToolRepairPlan(
                        ToolRepairPlanKind.Rejected,
                        "edit_anchor",
                        "oldString and newString are identical");
                }

                bool replaced = TryApplyReplacement(current, oldString, newString, step.ReplaceAll, out string updated);
                if (!replaced)
                {
                    return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "exact replacement did not apply");
                }

                current = updated;
                repairedSteps.Add(step);
                continue;
            }

            string? strippedOld = TextAnchorMatcher.StripLineNumberPrefixes(oldString);
            string? strippedNew = TextAnchorMatcher.StripLineNumberPrefixes(newString);
            var candidates = new List<(string Text, string Method)>(2);
            if (strippedOld is not null && !string.Equals(strippedOld, oldString, StringComparison.Ordinal))
            {
                candidates.Add((strippedOld, "line_prefix"));
            }

            candidates.Add((oldString, string.Empty));

            string? matchedOld = null;
            string? matchedMethod = null;
            string? reject = null;
            foreach ((string candidate, string prefixMethod) in candidates)
            {
                int candidateExact = TextAnchorMatcher.CountExact(current, candidate);
                if (candidateExact == 1 || (step.ReplaceAll && candidateExact > 0))
                {
                    matchedOld = candidate;
                    matchedMethod = string.IsNullOrEmpty(prefixMethod) ? "exact_anchor" : prefixMethod;
                    break;
                }

                if (candidateExact > 1)
                {
                    reject = $"oldString occurs {candidateExact} times; ambiguous";
                    break;
                }

                IReadOnlyList<TextAnchorMatcher.AnchorMatch> wsMatches =
                    TextAnchorMatcher.FindWhitespaceEquivalentMatches(current, candidate);
                if (wsMatches.Count == 1)
                {
                    TextAnchorMatcher.AnchorMatch match = wsMatches[0];
                    matchedOld = current.Substring(match.Index, match.Length);
                    matchedMethod = string.IsNullOrEmpty(prefixMethod)
                        ? "whitespace_anchor"
                        : prefixMethod + "+whitespace_anchor";
                    break;
                }

                if (wsMatches.Count > 1)
                {
                    reject = $"oldString has {wsMatches.Count} whitespace-equivalent matches; ambiguous";
                    break;
                }
            }

            if (matchedOld is null || matchedMethod is null)
            {
                return new ToolRepairPlan(
                    ToolRepairPlanKind.Rejected,
                    "edit_anchor",
                    reject ?? "no unique anchor match (exact or whitespace-equivalent)");
            }

            if (strippedNew is not null && !string.Equals(strippedNew, newString, StringComparison.Ordinal))
            {
                newString = strippedNew;
                matchedMethod = matchedMethod.Contains("line_prefix", StringComparison.Ordinal)
                    ? matchedMethod
                    : "line_prefix+" + matchedMethod;
            }

            if (!matchedMethod.Contains("exact_anchor", StringComparison.Ordinal))
            {
                newString = TextAnchorMatcher.AdaptNewLines(newString, content, matchedOld);
            }

            if (string.Equals(matchedOld, newString, StringComparison.Ordinal))
            {
                return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "repaired edit is identical");
            }

            bool applied = TryApplyReplacement(current, matchedOld, newString, step.ReplaceAll, out string next);
            if (!applied)
            {
                return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "repaired anchor did not apply");
            }

            current = next;
            methods.Add(matchedMethod);
            repairedSteps.Add(new EditStep(step.Index, matchedOld, newString, step.ReplaceAll));
        }

        if (methods.Count == 0)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "edit_anchor", "no repair was required or applicable");
        }

        JsonElement repairedArgs = RebuildEditArgs(toolCall.Args, repairedSteps, multi);
        Result validation = tool.ValidateArguments(repairedArgs);
        if (validation.IsFailure)
        {
            return new ToolRepairPlan(
                ToolRepairPlanKind.Rejected,
                string.Join(",", methods),
                "repaired edit arguments failed validation: " + validation.Error);
        }

        string method = string.Join(",", methods);
        return new ToolRepairPlan(
            ToolRepairPlanKind.Retry,
            method,
            "repaired edit anchor (" + method + ") on " + rawPath,
            repairedArgs);
    }

    private sealed record EditStep(int Index, string OldString, string NewString, bool ReplaceAll);

    private static List<EditStep> ReadEditSteps(JsonElement args, JsonElement editsEl, bool multi)
    {
        var steps = new List<EditStep>();
        if (multi)
        {
            int index = 0;
            foreach (JsonElement item in editsEl.EnumerateArray())
            {
                steps.Add(new EditStep(
                    index++,
                    JsonArgs.GetString(item, "oldString") ?? string.Empty,
                    JsonArgs.GetString(item, "newString") ?? string.Empty,
                    JsonArgs.GetBool(item, "replaceAll")));
            }

            return steps;
        }

        steps.Add(new EditStep(
            0,
            JsonArgs.GetString(args, "oldString") ?? string.Empty,
            JsonArgs.GetString(args, "newString") ?? string.Empty,
            JsonArgs.GetBool(args, "replaceAll")));
        return steps;
    }

    private static bool TryApplyReplacement(
        string current,
        string oldString,
        string newString,
        bool replaceAll,
        out string updated)
    {
        updated = current;
        if (replaceAll)
        {
            int count = TextAnchorMatcher.CountExact(current, oldString);
            if (count == 0)
            {
                return false;
            }

            updated = current.Replace(oldString, newString, StringComparison.Ordinal);
            return true;
        }

        int first = current.IndexOf(oldString, StringComparison.Ordinal);
        if (first < 0 || current.IndexOf(oldString, first + oldString.Length, StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        updated = string.Concat(current.AsSpan(0, first), newString.AsSpan(), current.AsSpan(first + oldString.Length));
        return true;
    }

    private static JsonElement RebuildEditArgs(JsonElement args, List<EditStep> steps, bool multi)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (JsonProperty property in args.EnumerateObject())
            {
                if (multi && property.NameEquals("edits"))
                {
                    writer.WritePropertyName("edits");
                    writer.WriteStartArray();
                    int index = 0;
                    foreach (JsonElement item in property.Value.EnumerateArray())
                    {
                        EditStep step = steps[index++];
                        writer.WriteStartObject();
                        foreach (JsonProperty itemProp in item.EnumerateObject())
                        {
                            if (itemProp.NameEquals("oldString"))
                            {
                                writer.WriteString("oldString", step.OldString);
                            }
                            else if (itemProp.NameEquals("newString"))
                            {
                                writer.WriteString("newString", step.NewString);
                            }
                            else
                            {
                                itemProp.WriteTo(writer);
                            }
                        }

                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }
                else if (!multi && property.NameEquals("oldString"))
                {
                    writer.WriteString("oldString", steps[0].OldString);
                }
                else if (!multi && property.NameEquals("newString"))
                {
                    writer.WriteString("newString", steps[0].NewString);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return ParseOwned(buffer.ToArray());
    }

    private static async Task<ToolRepairPlan> PlanStaleObservationAsync(
        ToolCallPart toolCall,
        ToolResult result,
        ToolContext context,
        CancellationToken ct)
    {
        if (toolCall.Args.ValueKind != JsonValueKind.Object
            || !toolCall.Args.TryGetProperty("path", out JsonElement pathEl)
            || pathEl.ValueKind != JsonValueKind.String)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", "arguments have no path");
        }

        string rawPath = pathEl.GetString()!;
        Result<string> resolved = ToolPaths.ResolveAgainst(context.WorkingDirectory, rawPath);
        if (resolved.IsFailure)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", resolved.Error);
        }

        string path = resolved.Value;
        string observation;
        if (!File.Exists(path))
        {
            observation =
                "[observation-refresh: no mutation was applied. The file no longer exists on disk. " +
                "Re-issue your call only if recreating it is still intended.]";
        }
        else
        {
            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new ToolRepairPlan(
                    ToolRepairPlanKind.Rejected,
                    "stale_observation_refresh",
                    "could not refresh observation: " + ex.Message);
            }

            string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string token = "sha256:" + digest[..16];
            string? text = DecodeText(bytes);
            if (text is null)
            {
                observation =
                    $"[observation-refresh: no mutation was applied. File content is not text; current version {token}. " +
                    "Re-read the file using the appropriate tool before deciding whether to retry.]";
            }
            else
            {
                observation = BuildObservation(text, token, startLine: 1, maxLines: MaxObservedLines,
                    header: $"no mutation was applied; current version {token}; fresh observation follows");
            }
        }

        string combined = result.Output.TrimEnd() +
            "\n\n" + observation +
            "\nRe-issue the call with the refreshed observation if your intended change is still valid.";
        ToolResult replacement = new(combined, true, result.Metadata, result.Attachments)
        {
            ErrorInfo = result.ErrorInfo,
            DeferredContexts = result.DeferredContexts,
            Effect = result.Effect,
        };
        return new ToolRepairPlan(
            ToolRepairPlanKind.ReplaceResult,
            "stale_observation_refresh",
            "refreshed observation without applying the mutation",
            default,
            replacement);
    }

    private static async Task<ToolRepairPlan> PlanPatchRefreshAsync(
        ToolCallPart toolCall,
        ToolResult result,
        ToolContext context,
        CancellationToken ct)
    {
        if (toolCall.Args.ValueKind != JsonValueKind.Object
            || !toolCall.Args.TryGetProperty("path", out JsonElement pathEl)
            || pathEl.ValueKind != JsonValueKind.String)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", "arguments have no path");
        }

        Result<string> resolved = ToolPaths.ResolveAgainst(context.WorkingDirectory, pathEl.GetString()!);
        if (resolved.IsFailure)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", resolved.Error);
        }

        string path = resolved.Value;
        if (!File.Exists(path))
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", "patch target no longer exists");
        }

        int line = ParseMarkerInt(result.Output, "at file line ", ":") is int parsed and > 0 ? parsed : 1;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToolRepairPlan(
                ToolRepairPlanKind.Rejected,
                "stale_observation_refresh",
                "could not refresh observation: " + ex.Message);
        }

        string? text = DecodeText(bytes);
        if (text is null)
        {
            return new ToolRepairPlan(ToolRepairPlanKind.Rejected, "stale_observation_refresh", "patch target is not text");
        }

        string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string token = "sha256:" + digest[..16];
        int startLine = Math.Max(1, line - 8);
        string observation = BuildObservation(
            text,
            token,
            startLine,
            maxLines: 20,
            header: $"no patch was applied; patch context did not match; current version {token}; nearby file lines follow");
        string combined = result.Output.TrimEnd() +
            "\n\n" + observation +
            "\nRe-issue the patch against the refreshed observation if the change is still intended.";
        ToolResult replacement = new(combined, true, result.Metadata, result.Attachments)
        {
            ErrorInfo = result.ErrorInfo,
            DeferredContexts = result.DeferredContexts,
            Effect = result.Effect,
        };
        return new ToolRepairPlan(
            ToolRepairPlanKind.ReplaceResult,
            "stale_observation_refresh",
            "refreshed observation around patch context mismatch without applying the patch",
            default,
            replacement);
    }

    private static string BuildObservation(
        string text,
        string versionToken,
        int startLine,
        int maxLines,
        string header)
    {
        string[] lines = SplitLines(text);
        int start = Math.Max(1, Math.Min(startLine, Math.Max(1, lines.Length)));
        int end = Math.Min(lines.Length, start + maxLines - 1);
        var sb = new StringBuilder(Math.Min(MaxObservedChars, 4096));
        sb.Append("[observation-refresh: ").Append(header).Append("]\n");
        for (int number = start; number <= end; number++)
        {
            string line = $"[{number.ToString("D4", CultureInfo.InvariantCulture)}] {lines[number - 1]}";
            if (sb.Length + line.Length + 1 > MaxObservedChars)
            {
                sb.Append("… (observation truncated at ").Append(MaxObservedChars).Append(" chars)\n");
                break;
            }

            sb.Append(line).Append('\n');
        }

        if (end < lines.Length)
        {
            sb.Append("… (").Append(lines.Length - end).Append(" more lines not shown)\n");
        }

        sb.Append("[file-version: ").Append(versionToken).Append(']');
        return sb.ToString();
    }

    private static string[] SplitLines(string text)
    {
        string normalized = TextAnchorMatcher.NormalizeLineEndings(text);
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] == '\n')
            {
                lines.Add(normalized[start..i]);
                start = i + 1;
            }
        }

        lines.Add(normalized[start..]);
        if (lines.Count > 1 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines.ToArray();
    }

    private static string? DecodeText(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 64 * 1024);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            return DecodeText(bytes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int ParseMarkerInt(string text, string prefix, string suffix)
    {
        int start = text.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0)
        {
            return -1;
        }

        int digitStart = start + prefix.Length;
        int digitEnd = digitStart;
        while (digitEnd < text.Length && char.IsAsciiDigit(text[digitEnd]))
        {
            digitEnd++;
        }

        if (digitEnd == digitStart)
        {
            return -1;
        }

        if (suffix.Length > 0
            && (digitEnd + suffix.Length > text.Length
                || string.CompareOrdinal(text, digitEnd, suffix, 0, suffix.Length) != 0))
        {
            return -1;
        }

        return int.TryParse(
            text.AsSpan(digitStart, digitEnd - digitStart),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int value)
            ? value
            : -1;
    }

    private static JsonElement ParseOwned(byte[] bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }
}
