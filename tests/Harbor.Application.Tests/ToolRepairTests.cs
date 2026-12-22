using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents;
using Harbor.Diagnostics;
using Harbor.TestKit;
using Harbor.Tools.Builtin;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Application.Tests;

/// <summary>
///     D1/D2: deterministic tool diagnostics and opt-in tool repair. Every test
///     here is local and deterministic: no provider calls, no network, no keys.
/// </summary>
[NotInParallel("tool-repair")]
public class ToolRepairTests
{
    private const string ShapeSchema =
        """
        {"type":"object","properties":{"name":{"type":"string"},"count":{"type":"integer"},"enabled":{"type":"boolean"},"meta":{"type":"object"},"tags":{"type":"array"},"flag":{"type":"boolean"}},"required":["name","count"],"aliases":{"label":"name"}}
        """;

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string JsonString(string value) =>
        JsonSerializer.Serialize(value, TestJsonContext.Default.String);

    private static TestSessionContext NewSession(string directory) =>
        new(Session.Create(directory, "code", "test", "test-model"));

    private static ToolDispatcher NewDispatcher(
        ITool[] tools,
        IPermissionService permissions,
        ToolRepairOptions? options = null,
        IMetrics? metrics = null) =>
        new(
            new FakeToolRegistry(tools),
            permissions,
            new FakeEventBus(),
            NullLogger<ToolDispatcher>.Instance,
            repairOptions: options ?? ToolRepairOptions.Disabled,
            metrics: metrics);

    private static async Task<ToolResultMessage> DispatchAsync(
        ToolDispatcher dispatcher,
        TestSessionContext session,
        IReadOnlyList<ToolCallPart> calls,
        AgentDefinition? agent = null)
    {
        AgentDefinition effectiveAgent = agent ?? TestAgents.AllowAll();
        return await dispatcher.ExecuteAsync(
            calls,
            session,
            AssistantMessage.Empty("s", "m"),
            effectiveAgent,
            CancellationToken.None).ConfigureAwait(false);
    }

    private static Result ValidateShape(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            return Result.Failure("arguments must be an object");
        }

        if (!args.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(name.GetString()))
        {
            return Result.Failure("Missing or empty 'name'.");
        }

        if (!args.TryGetProperty("count", out JsonElement count) || count.ValueKind != JsonValueKind.Number
            || !count.TryGetInt32(out _))
        {
            return Result.Failure("Missing or non-integer 'count'.");
        }

        if (args.TryGetProperty("enabled", out JsonElement enabled)
            && enabled.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            return Result.Failure("Optional 'enabled' must be a boolean.");
        }

        if (args.TryGetProperty("flag", out JsonElement flag)
            && flag.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            return Result.Failure("Optional 'flag' must be a boolean.");
        }

        if (args.TryGetProperty("meta", out JsonElement meta) && meta.ValueKind != JsonValueKind.Object)
        {
            return Result.Failure("Optional 'meta' must be an object.");
        }

        if (args.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind != JsonValueKind.Array)
        {
            return Result.Failure("Optional 'tags' must be an array.");
        }

        return Result.Success();
    }

    private sealed class SchemaTool : ITool
    {
        private readonly Func<JsonElement, Result> _validator;
        private readonly Func<JsonElement, ToolResult> _executor;
        private int _executions;

        public SchemaTool(
            string name,
            string schema,
            Func<JsonElement, Result> validator,
            Func<JsonElement, ToolResult> executor,
            ExecutionMode mode = ExecutionMode.Parallel)
        {
            Name = ToolName.Create(name);
            DisplayName = name;
            Description = "repair test tool";
            ParameterSchema = JsonDocument.Parse(schema);
            _validator = validator;
            _executor = executor;
            ExecutionMode = mode;
        }

        public ToolName Name { get; }
        public string DisplayName { get; }
        public string Description { get; }
        public JsonDocument ParameterSchema { get; }
        public ExecutionMode ExecutionMode { get; }
        public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;
        public string? PromptSnippet => null;
        public IReadOnlyList<string> PromptGuidelines => [];
        public int Executions => Volatile.Read(ref _executions);
        public JsonElement LastArgs { get; private set; }

        public Result ValidateArguments(JsonElement args) => _validator(args);

        public Task<ToolResult> ExecuteAsync(
            JsonElement args,
            ToolContext context,
            CancellationToken cancellationToken = default)
        {
            LastArgs = args.Clone();
            Interlocked.Increment(ref _executions);
            return Task.FromResult(_executor(args));
        }
    }

    private sealed class AllowPermissions : IPermissionService
    {
        public Task<Result<PermissionResponse>> CheckAsync(
            string agentName,
            string toolName,
            JsonElement args,
            CancellationToken ct = default,
            string? invocationId = null,
            int generation = 1) =>
            Task.FromResult(Result.Success(new PermissionResponse(PermissionAction.Allow, false)));

        public Task<Result<PermissionResponse>> AskUserAsync(
            PermissionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result.Success(new PermissionResponse(PermissionAction.Deny, false)));

        public PermissionRuleset GetRuleset(string agentName) => PermissionRuleset.Empty;

        public Task<Result> SaveAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());
    }

    private sealed class DenyPermissions : IPermissionService
    {
        public Task<Result<PermissionResponse>> CheckAsync(
            string agentName,
            string toolName,
            JsonElement args,
            CancellationToken ct = default,
            string? invocationId = null,
            int generation = 1) =>
            Task.FromResult(Result.Success(new PermissionResponse(PermissionAction.Deny, false)));

        public Task<Result<PermissionResponse>> AskUserAsync(
            PermissionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result.Success(new PermissionResponse(PermissionAction.Deny, false)));

        public PermissionRuleset GetRuleset(string agentName) => PermissionRuleset.Empty;

        public Task<Result> SaveAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());
    }

    private sealed class RecordingMetrics : IMetrics
    {
        private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<(string Name, KeyValuePair<string, object?>[] Tags)> _entries = new();

        public void Counter(string name, double value = 1, params KeyValuePair<string, object?>[] tags)
        {
            _counts.AddOrUpdate(name, (int)value, (_, old) => old + (int)value);
            _entries.Enqueue((name, tags));
        }

        public void Histogram(string name, double value, params KeyValuePair<string, object?>[] tags)
        {
        }

        public int Count(string name) => _counts.TryGetValue(name, out int value) ? value : 0;

        public IReadOnlyList<(string Name, KeyValuePair<string, object?>[] Tags)> Entries => _entries.ToArray();
    }

    [Test]
    public async Task PreCall_FlagOff_LeavesInvalidCallUnchanged_FlagOnRepairsAliasAndStringNumber()
    {
        string root = Path.GetTempPath();
        ToolCallPart call = new(
            "tc1",
            "tool",
            Parse("""{"label":"demo","count":"7"}"""));

        var offTool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        var offMetrics = new RecordingMetrics();
        ToolDispatcher offDispatcher = NewDispatcher([offTool], new AllowPermissions(), ToolRepairOptions.Disabled, offMetrics);
        ToolResultMessage offMessage = await DispatchAsync(offDispatcher, NewSession(root), [call]).ConfigureAwait(false);

        await Assert.That(offMessage.Results[0]).HasFailed();
        await Assert.That(offMessage.Results[0].Output).Contains("TOOL_VALIDATION_FAILED");
        await Assert.That(offTool.Executions).IsEqualTo(0);
        await Assert.That(offMetrics.Count("repair_applied")).IsEqualTo(0);

        var onTool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        var onMetrics = new RecordingMetrics();
        ToolDispatcher onDispatcher = NewDispatcher(
            [onTool], new AllowPermissions(), new ToolRepairOptions(true), onMetrics);
        ToolResultMessage onMessage = await DispatchAsync(onDispatcher, NewSession(root), [call]).ConfigureAwait(false);

        await Assert.That(onMessage.Results[0]).HasSucceeded();
        await Assert.That(onTool.Executions).IsEqualTo(1);
        await Assert.That(onTool.LastArgs.GetProperty("name").GetString()).IsEqualTo("demo");
        await Assert.That(onTool.LastArgs.GetProperty("count").GetInt32()).IsEqualTo(7);
        await Assert.That(onTool.LastArgs.TryGetProperty("label", out _)).IsFalse();
        await Assert.That(onMetrics.Count("invalid_calls_received")).IsEqualTo(1);
        await Assert.That(onMetrics.Count("repair_attempted")).IsEqualTo(1);
        await Assert.That(onMetrics.Count("repair_applied")).IsEqualTo(1);
        await Assert.That(onMetrics.Count("raw_tool_error")).IsEqualTo(1);
        await Assert.That(onMetrics.Count("final_tool_error")).IsEqualTo(0);
        await Assert.That(onMetrics.Count("post_repair_execution_success")).IsEqualTo(1);
    }

    [Test]
    public async Task PreCall_ValidArguments_AreByteIdentical_AndUnknownFieldsAreKept()
    {
        const string payload = """{"name":"demo","count":7,"keep":{"nested":true}}""";
        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));
        ToolCallPart call = new("tc1", "tool", Parse(payload));

        ToolResultMessage message = await DispatchAsync(dispatcher, NewSession(Path.GetTempPath()), [call]).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasSucceeded();
        await Assert.That(tool.Executions).IsEqualTo(1);
        await Assert.That(tool.LastArgs.GetRawText()).IsEqualTo(payload);
    }

    [Test]
    [Arguments("""{"arguments":{"name":"demo","count":2}}""")]
    [Arguments("""{"name":"demo","count":2}""")]
    public async Task PreCall_WrapperAndObject_AreRepaired(string payload)
    {
        ToolCallPart call = payload.StartsWith("{\"arguments\"", StringComparison.Ordinal)
            ? new ToolCallPart("tc1", "tool", Parse(payload))
            : new ToolCallPart("tc1", "tool", Parse(JsonString(payload)));
        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));

        ToolResultMessage message = await DispatchAsync(dispatcher, NewSession(Path.GetTempPath()), [call]).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasSucceeded();
        await Assert.That(tool.LastArgs.GetProperty("name").GetString()).IsEqualTo("demo");
        await Assert.That(tool.LastArgs.GetProperty("count").GetInt32()).IsEqualTo(2);
    }

    [Test]
    public async Task PreCall_MarkdownFence_StringifiedProperty_OptionalNull_AndUnknownField()
    {
        string payload =
            $$"""{"name":"demo","count":"7","enabled":"TRUE","flag":null,"meta":{{JsonString("```json\n{\"a\":1}\n```")}},"tags":"[1,2]","extra":"keep-me"}""";
        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));
        ToolCallPart call = new("tc1", "tool", Parse(payload));

        ToolResultMessage message = await DispatchAsync(dispatcher, NewSession(Path.GetTempPath()), [call]).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasSucceeded();
        await Assert.That(tool.LastArgs.GetProperty("enabled").GetBoolean()).IsTrue();
        await Assert.That(tool.LastArgs.TryGetProperty("flag", out _)).IsFalse();
        await Assert.That(tool.LastArgs.GetProperty("meta").GetProperty("a").GetInt32()).IsEqualTo(1);
        await Assert.That(tool.LastArgs.GetProperty("tags").GetArrayLength()).IsEqualTo(2);
        await Assert.That(tool.LastArgs.GetProperty("extra").GetString()).IsEqualTo("keep-me");
    }

    [Test]
    public async Task PreCall_FencedTopLevelJson_IsRepaired()
    {
        string fenced = "```json\n{\"name\":\"demo\",\"count\":3}\n```";
        ToolCallPart call = new("tc1", "tool", Parse(JsonString(fenced)));
        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));

        ToolResultMessage message = await DispatchAsync(dispatcher, NewSession(Path.GetTempPath()), [call]).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasSucceeded();
        await Assert.That(tool.LastArgs.GetProperty("count").GetInt32()).IsEqualTo(3);
    }

    [Test]
    public async Task PreCall_AmbiguousOrIncompleteCases_FailClosed()
    {
        string[] payloads =
        [
            """{"name":"demo","count":1,"enabled":"yes"}""",
            """{"name":"demo","count":"1 2"}""",
            """{"label":"alias","name":"canonical"}""",
            """{"name":"demo"}""",
            """{"arguments":{"name":"demo","count":1},"other":true}""",
        ];

        foreach (string payload in payloads)
        {
            var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
            var metrics = new RecordingMetrics();
            ToolDispatcher dispatcher = NewDispatcher(
                [tool], new AllowPermissions(), new ToolRepairOptions(true), metrics);
            ToolResultMessage message = await DispatchAsync(
                dispatcher, NewSession(Path.GetTempPath()), [new ToolCallPart("tc1", "tool", Parse(payload))]).ConfigureAwait(false);

            await Assert.That(message.Results[0]).HasFailed();
            await Assert.That(tool.Executions).IsEqualTo(0);
            await Assert.That(metrics.Count("repair_rejected")).IsGreaterThanOrEqualTo(1);
        }
    }

    [Test]
    public async Task Edit_WhitespaceEquivalentUniqueAnchor_RetriesAndPreservesLineEndings()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-edit-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            string original = "line1\r\n  target  \r\nline3\r\n";
            await File.WriteAllTextAsync(file, original);
            string argsJson =
                $$"""{"path":"a.txt","oldString":{{JsonString("line1\n\ttarget\t\nline3")}},"newString":{{JsonString("line1\nchanged\nline3")}}}""";
            ToolCallPart call = new("tc1", "edit", Parse(argsJson));

            ToolDispatcher offDispatcher = NewDispatcher(
                [new EditTool(NullLogger<EditTool>.Instance)],
                new AllowPermissions(),
                ToolRepairOptions.Disabled);
            ToolResultMessage offMessage = await DispatchAsync(offDispatcher, NewSession(root), [call]).ConfigureAwait(false);
            await Assert.That(offMessage.Results[0]).HasFailed();
            await Assert.That(offMessage.Results[0].Output).Contains("whitespace-equivalent matches: 1");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(original);

            var onMetrics = new RecordingMetrics();
            ToolDispatcher onDispatcher = NewDispatcher(
                [new EditTool(NullLogger<EditTool>.Instance)],
                new AllowPermissions(),
                new ToolRepairOptions(true),
                onMetrics);
            ToolResultMessage onMessage = await DispatchAsync(onDispatcher, NewSession(root), [call]).ConfigureAwait(false);

            await Assert.That(onMessage.Results[0]).HasSucceeded();
            await Assert.That(onMessage.Results[0].Output).Contains("Edited");
            await Assert.That(onMessage.Results[0].Output).Contains("Diff (context):");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("line1\r\nchanged\r\nline3\r\n");
            await Assert.That(onMetrics.Count("repair_applied")).IsEqualTo(1);
            await Assert.That(onMetrics.Count("post_repair_execution_success")).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Edit_WhitespaceEquivalentAmbiguous_FailsClosedAndLeavesFileUnchanged()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-edit-amb-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            string original = "x  y\nx\t y\n";
            await File.WriteAllTextAsync(file, original);
            string argsJson =
                $$"""{"path":"a.txt","oldString":"x y","newString":"z"}""";
            var metrics = new RecordingMetrics();
            ToolDispatcher dispatcher = NewDispatcher(
                [new EditTool(NullLogger<EditTool>.Instance)],
                new AllowPermissions(),
                new ToolRepairOptions(true),
                metrics);

            ToolResultMessage message = await DispatchAsync(
                dispatcher, NewSession(root), [new ToolCallPart("tc1", "edit", Parse(argsJson))]).ConfigureAwait(false);

            await Assert.That(message.Results[0]).HasFailed();
            await Assert.That(message.Results[0].Output).Contains("Ambiguous match");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(original);
            await Assert.That(metrics.Count("repair_rejected")).IsEqualTo(1);
            await Assert.That(metrics.Count("repair_applied")).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Edit_LineNumberPrefixes_AreStrippedAndUnknownFieldsPreserved()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-edit-prefix-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "alpha\nbeta\ngamma\n");
            string argsJson =
                $$"""{"path":"a.txt","oldString":{{JsonString("[0001] alpha\n[0002] beta")}},"newString":{{JsonString("[0001] ALPHA\n[0002] BETA")}},"note":"keep"}""";
            var tool = new EditTool(NullLogger<EditTool>.Instance);
            ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));

            ToolResultMessage message = await DispatchAsync(
                dispatcher, NewSession(root), [new ToolCallPart("tc1", "edit", Parse(argsJson))]).ConfigureAwait(false);

            await Assert.That(message.Results[0]).HasSucceeded();
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("ALPHA\nBETA\ngamma\n");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Read_OffsetBeyondBounds_ClampsAndRetriesOnlyWithRepairOn()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-read-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "one\ntwo\nthree\n");
            string argsJson = """{"path":"a.txt","offset":99,"limit":5}""";
            ToolCallPart call = new("tc1", "read", Parse(argsJson));

            ToolDispatcher offDispatcher = NewDispatcher(
                [new ReadTool(NullLogger<ReadTool>.Instance)], new AllowPermissions(), ToolRepairOptions.Disabled);
            ToolResultMessage offMessage = await DispatchAsync(offDispatcher, NewSession(root), [call]).ConfigureAwait(false);
            await Assert.That(offMessage.Results[0]).HasFailed();
            await Assert.That(offMessage.Results[0].Output).Contains("beyond file end");
            await Assert.That(offMessage.Results[0].Output).Contains("file has 3 lines");

            var metrics = new RecordingMetrics();
            ToolDispatcher onDispatcher = NewDispatcher(
                [new ReadTool(NullLogger<ReadTool>.Instance)],
                new AllowPermissions(),
                new ToolRepairOptions(true),
                metrics);
            ToolResultMessage onMessage = await DispatchAsync(onDispatcher, NewSession(root), [call]).ConfigureAwait(false);

            await Assert.That(onMessage.Results[0]).HasSucceeded();
            await Assert.That(onMessage.Results[0].Output).Contains("[0003] three");
            await Assert.That(metrics.Count("repair_applied")).IsEqualTo(1);
            await Assert.That(metrics.Count("post_repair_execution_success")).IsEqualTo(1);

            await File.WriteAllTextAsync(file, string.Empty);
            ToolResultMessage emptyMessage = await DispatchAsync(onDispatcher, NewSession(root), [call]).ConfigureAwait(false);
            await Assert.That(emptyMessage.Results[0]).HasFailed();
            await Assert.That(emptyMessage.Results[0].Output).Contains("0 lines");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task StaleWrite_RefreshesObservationWithoutOverwriting_AndDoesNotSilentlyRetry()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-stale-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "original");
            var readTool = new ReadTool(NullLogger<ReadTool>.Instance);
            ToolResult readResult = await readTool.ExecuteAsync(
                Parse($$"""{"path":{{JsonString(file)}}}"""),
                TestAgents.CreateToolContext());
            await Assert.That(readResult).HasSucceeded();
            string version = ExtractVersion(readResult.Output);
            await File.WriteAllTextAsync(file, "changed by someone else");

            string argsJson =
                $$"""{"path":"a.txt","content":"model write","expectedVersion":{{JsonString(version)}}}""";
            ToolCallPart call = new("tc1", "write", Parse(argsJson));

            ToolDispatcher offDispatcher = NewDispatcher(
                [new WriteTool(NullLogger<WriteTool>.Instance)], new AllowPermissions(), ToolRepairOptions.Disabled);
            ToolResultMessage offMessage = await DispatchAsync(offDispatcher, NewSession(root), [call]).ConfigureAwait(false);
            await Assert.That(offMessage.Results[0]).HasFailed();
            await Assert.That(offMessage.Results[0].Output).Contains("changed on disk");
            await Assert.That(offMessage.Results[0].Output).DoesNotContain("observation-refresh");

            var metrics = new RecordingMetrics();
            ToolDispatcher onDispatcher = NewDispatcher(
                [new WriteTool(NullLogger<WriteTool>.Instance)],
                new AllowPermissions(),
                new ToolRepairOptions(true),
                metrics);
            ToolResultMessage onMessage = await DispatchAsync(onDispatcher, NewSession(root), [call]).ConfigureAwait(false);

            await Assert.That(onMessage.Results[0]).HasFailed();
            await Assert.That(onMessage.Results[0].Output).Contains("observation-refresh");
            await Assert.That(onMessage.Results[0].Output).Contains("no mutation was applied");
            await Assert.That(onMessage.Results[0].Output).Contains("changed by someone else");
            await Assert.That(onMessage.Results[0].Output).Contains("[file-version: sha256:");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("changed by someone else");
            await Assert.That(metrics.Count("repair_applied")).IsEqualTo(1);
            await Assert.That(metrics.Count("post_repair_execution_success")).IsEqualTo(0);
            await Assert.That(metrics.Count("final_tool_error")).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Patch_ContextMismatch_RefreshesObservationWithoutApplying()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar + "harbor-repair-patch-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "one\ntwo\nthree\nfour\nfive\n");
            string patch = "@@ -1,3 +1,3 @@\n one\n-MISSING\n+changed\n three";
            string argsJson = $$"""{"path":"a.txt","patch":{{JsonString(patch)}}}""";
            var metrics = new RecordingMetrics();
            ToolDispatcher dispatcher = NewDispatcher(
                [new PatchTool(NullLogger<PatchTool>.Instance)],
                new AllowPermissions(),
                new ToolRepairOptions(true),
                metrics);

            ToolResultMessage message = await DispatchAsync(
                dispatcher, NewSession(root), [new ToolCallPart("tc1", "patch", Parse(argsJson))]).ConfigureAwait(false);

            await Assert.That(message.Results[0]).HasFailed();
            await Assert.That(message.Results[0].Output).Contains("observation-refresh");
            await Assert.That(message.Results[0].Output).Contains("no patch was applied");
            await Assert.That(message.Results[0].Output).Contains("one");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("one\ntwo\nthree\nfour\nfive\n");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task PermissionDenied_CompoundBash_GetsAllowedOrderHint_AndRepairNeverBypasses()
    {
        var tool = new SchemaTool(
            "bash",
            """{"type":"object","properties":{"command":{"type":"string"}},"required":["command"]}""",
            args => args.TryGetProperty("command", out JsonElement command) && command.ValueKind == JsonValueKind.String
                ? Result.Success()
                : Result.Failure("Missing command"),
            _ => ToolResult.Success("executed"));
        var metrics = new RecordingMetrics();
        ToolDispatcher dispatcher = NewDispatcher(
            [tool], new DenyPermissions(), new ToolRepairOptions(true), metrics);

        ToolResultMessage message = await DispatchAsync(
            dispatcher,
            NewSession(Path.GetTempPath()),
            [new ToolCallPart("tc1", "bash", Parse("""{"command":"cat a; rm -rf /tmp/x"}"""))]).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasFailed();
        await Assert.That(message.Results[0].ErrorInfo!.Code).IsEqualTo(ToolErrorCodes.PermissionDenied);
        await Assert.That(message.Results[0].Output).Contains("TOOL_PERMISSION_DENIED");
        await Assert.That(message.Results[0].Output).Contains("compound shell commands");
        await Assert.That(message.Results[0].Output).Contains("separate simple bash calls");
        await Assert.That(message.Results[0].Output).Contains("required order");
        await Assert.That(tool.Executions).IsEqualTo(0);
        await Assert.That(metrics.Count("repair_attempted")).IsEqualTo(0);
        await Assert.That(metrics.Count("repair_applied")).IsEqualTo(0);

        ToolResultMessage destructive = await DispatchAsync(
            dispatcher,
            NewSession(Path.GetTempPath()),
            [new ToolCallPart("tc2", "bash", Parse("""{"command":"cd / && rm -rf ."}"""))]).ConfigureAwait(false);
        await Assert.That(destructive.Results[0]).HasFailed();
        await Assert.That(destructive.Results[0].Output).Contains("destructive recursive/force");
        await Assert.That(tool.Executions).IsEqualTo(0);
    }

    [Test]
    public async Task CircuitBreaker_TurnBudgetAndSameFingerprint_ReturnOriginalErrorWhenExhausted()
    {
        const string schema = """{"type":"object","properties":{"path":{"type":"string"},"offset":{"type":"integer"},"limit":{"type":"integer"}},"required":["path"]}""";
        SchemaTool NewReadClampTool() => new(
            "read",
            schema,
            args => args.ValueKind == JsonValueKind.Object
                && args.TryGetProperty("path", out JsonElement path)
                && path.ValueKind == JsonValueKind.String
                ? Result.Success()
                : Result.Failure("Missing path"),
            args =>
            {
                int offset = JsonArgs.GetInt(args, "offset") ?? 1;
                return offset > 2
                    ? ToolResult.Error(
                        $"Offset {offset} is beyond file end: the file has 2 lines; valid offset range is 1..2. Hint: use offset <= 2.")
                    : ToolResult.Success("read-ok:" + offset);
            },
            ExecutionMode.Sequential);

        ToolCallPart[] batch =
        [
            new("tc1", "read", Parse("""{"path":"x","offset":99}""")),
            new("tc2", "read", Parse("""{"path":"x","offset":99}""")),
        ];

        var turnTool = NewReadClampTool();
        var turnMetrics = new RecordingMetrics();
        ToolDispatcher turnDispatcher = NewDispatcher(
            [turnTool],
            new AllowPermissions(),
            new ToolRepairOptions(true, MaxRepairsPerCall: 2, MaxRepairsPerTurn: 1, MaxSameErrorRepeats: 5),
            turnMetrics);
        ToolResultMessage turnMessage = await DispatchAsync(turnDispatcher, NewSession(Path.GetTempPath()), batch).ConfigureAwait(false);

        await Assert.That(turnMessage.Results[0]).HasSucceeded();
        await Assert.That(turnMessage.Results[0].Output).Contains("read-ok:2");
        await Assert.That(turnMessage.Results[1]).HasFailed();
        await Assert.That(turnMessage.Results[1].Output).Contains("beyond file end");
        await Assert.That(turnTool.Executions).IsEqualTo(3);
        await Assert.That(turnMetrics.Count("repair_attempted")).IsEqualTo(1);
        await Assert.That(turnMetrics.Count("repair_applied")).IsEqualTo(1);
        await Assert.That(turnMetrics.Count("repair_exhausted")).IsEqualTo(1);

        var repeatTool = NewReadClampTool();
        var repeatMetrics = new RecordingMetrics();
        ToolDispatcher repeatDispatcher = NewDispatcher(
            [repeatTool],
            new AllowPermissions(),
            new ToolRepairOptions(true, MaxRepairsPerCall: 2, MaxRepairsPerTurn: 8, MaxSameErrorRepeats: 1),
            repeatMetrics);
        ToolResultMessage repeatMessage = await DispatchAsync(repeatDispatcher, NewSession(Path.GetTempPath()), batch).ConfigureAwait(false);

        await Assert.That(repeatMessage.Results[0]).HasSucceeded();
        await Assert.That(repeatMessage.Results[1]).HasFailed();
        await Assert.That(repeatMessage.Results[1].Output).Contains("beyond file end");
        await Assert.That(repeatMetrics.Count("repair_attempted")).IsEqualTo(1);
        await Assert.That(repeatMetrics.Count("repair_exhausted")).IsEqualTo(1);
    }

    [Test]
    public async Task Metrics_RecordRejectedAndRawVsFinalErrors()
    {
        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        var metrics = new RecordingMetrics();
        ToolDispatcher dispatcher = NewDispatcher(
            [tool], new AllowPermissions(), new ToolRepairOptions(true), metrics);

        ToolResultMessage rejected = await DispatchAsync(
            dispatcher,
            NewSession(Path.GetTempPath()),
            [new ToolCallPart("tc1", "tool", Parse("""{"name":"demo","count":1,"enabled":"yes"}"""))]).ConfigureAwait(false);
        await Assert.That(rejected.Results[0]).HasFailed();
        await Assert.That(metrics.Count("invalid_calls_received")).IsEqualTo(1);
        await Assert.That(metrics.Count("repair_attempted")).IsEqualTo(1);
        await Assert.That(metrics.Count("repair_rejected")).IsEqualTo(1);
        await Assert.That(metrics.Count("repair_applied")).IsEqualTo(0);
        await Assert.That(metrics.Count("raw_tool_error")).IsEqualTo(1);
        await Assert.That(metrics.Count("final_tool_error")).IsEqualTo(1);

        ToolResultMessage valid = await DispatchAsync(
            dispatcher,
            NewSession(Path.GetTempPath()),
            [new ToolCallPart("tc2", "tool", Parse("""{"name":"demo","count":1}"""))]).ConfigureAwait(false);
        await Assert.That(valid.Results[0]).HasSucceeded();
        await Assert.That(metrics.Count("tool_calls_total")).IsEqualTo(2);
        await Assert.That(metrics.Count("final_tool_error")).IsEqualTo(1);
    }

    [Test]
    public async Task Trace_RepairActivity_IsVisibleWithMethodStatusAndExecutionSuccess()
    {
        string sessionId = "repair-trace-" + Guid.NewGuid().ToString("N");
        var captured = new List<Dictionary<string, object?>>();
        var gate = new object();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, "Harbor", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (!string.Equals(activity.OperationName, "Tool.Repair", StringComparison.Ordinal))
                {
                    return;
                }

                if (!string.Equals(activity.GetTagItem("session.id") as string, sessionId, StringComparison.Ordinal))
                {
                    return;
                }

                var tags = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
                {
                    tags[tag.Key] = tag.Value;
                }

                lock (gate)
                {
                    captured.Add(tags);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var tool = new SchemaTool("tool", ShapeSchema, ValidateShape, _ => ToolResult.Success("ok"));
        ToolDispatcher dispatcher = NewDispatcher([tool], new AllowPermissions(), new ToolRepairOptions(true));
        var session = NewSession(Path.GetTempPath());
        ToolCallPart call = new("tc1", "tool", Parse(JsonString("{\"name\":\"demo\",\"count\":2}")));
        ToolResultMessage message = await dispatcher.ExecuteAsync(
            [call],
            session,
            AssistantMessage.Empty("s", "m"),
            TestAgents.AllowAll(),
            CancellationToken.None).ConfigureAwait(false);

        await Assert.That(message.Results[0]).HasSucceeded();
        await Assert.That(captured.Count).IsGreaterThanOrEqualTo(1);
        Dictionary<string, object?> tags0 = captured[0];
        await Assert.That(tags0.TryGetValue("repair.method", out object? method)).IsTrue();
        await Assert.That(method!.ToString()).Contains("stringified_json");
        await Assert.That(tags0["repair.status"] as string).IsEqualTo("applied");
        await Assert.That(tags0["repair.phase"] as string).IsEqualTo("pre_call");
        await Assert.That((bool)tags0["repair.execution_success"]!).IsTrue();
    }

    private static string ExtractVersion(string output)
    {
        const string marker = "[file-version: ";
        int start = output.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException("no file version in output: " + output);
        }

        int end = output.IndexOf(']', start);
        return output.Substring(start + marker.Length, end - start - marker.Length);
    }
}
