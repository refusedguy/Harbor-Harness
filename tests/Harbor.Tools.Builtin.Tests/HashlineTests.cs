using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Tools.Builtin.Tests;

public class HashlineTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("harbor-hashline").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static ReadTool HashReadTool() =>
        new(NullLogger<ReadTool>.Instance, null, hashline: true);

    private static EditTool HashEditTool() =>
        new(NullLogger<EditTool>.Instance, null, hashline: true);

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string JsonString(string value) =>
        JsonSerializer.Serialize(value, TestJsonContext.Default.String);

    private static JsonElement ReadArgs(string path, int? offset = null, int? limit = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"path\":").Append(JsonString(path));
        if (offset is not null)
            sb.Append(",\"offset\":").Append(offset.Value);
        if (limit is not null)
            sb.Append(",\"limit\":").Append(limit.Value);
        sb.Append('}');
        return TestArgs.FromJson(sb.ToString());
    }

    private static JsonElement EditArgs(
        string path,
        string oldString,
        string newString,
        bool replaceAll = false,
        string? expectedVersion = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"path\":").Append(JsonString(path))
            .Append(",\"oldString\":").Append(JsonString(oldString))
            .Append(",\"newString\":").Append(JsonString(newString));
        if (replaceAll)
            sb.Append(",\"replaceAll\":true");
        if (expectedVersion is not null)
            sb.Append(",\"expectedVersion\":").Append(JsonString(expectedVersion));
        sb.Append('}');
        return TestArgs.FromJson(sb.ToString());
    }

    private static JsonElement MultiEditArgs(string path, params (string OldString, string NewString)[] edits)
    {
        var sb = new StringBuilder();
        sb.Append("{\"path\":").Append(JsonString(path)).Append(",\"edits\":[");
        for (int i = 0; i < edits.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append("{\"oldString\":").Append(JsonString(edits[i].OldString))
                .Append(",\"newString\":").Append(JsonString(edits[i].NewString)).Append('}');
        }

        sb.Append("]}");
        return TestArgs.FromJson(sb.ToString());
    }

    private static async Task<string[]> ReadAnchorsAsync(string path, int? offset = null, int? limit = null)
    {
        ToolResult result = await HashReadTool().ExecuteAsync(
            ReadArgs(path, offset, limit), TestAgents.CreateToolContext());
        await Assert.That(result.IsError).IsFalse();

        var anchors = new List<string>();
        foreach (string line in result.Output.Split('\n'))
        {
            if (line.Length < 3 || line[0] != '[')
                continue;
            int close = line.IndexOf(']');
            if (close <= 1)
                continue;
            string inner = line[1..close];
            if (inner.Contains('#'))
                anchors.Add("@" + inner);
        }

        return anchors.ToArray();
    }

    private static Task<ToolResult> RunReadAsync(string path, bool hashline) =>
        (hashline ? (ITool)HashReadTool() : new ReadTool(NullLogger<ReadTool>.Instance))
            .ExecuteAsync(ReadArgs(path), TestAgents.CreateToolContext());

    private static Task<ToolResult> RunEditAsync(string path, string oldString, string newString) =>
        HashEditTool().ExecuteAsync(EditArgs(path, oldString, newString), TestAgents.CreateToolContext());

    private static Task<ToolResult> RunMultiEditAsync(
        string path, params (string OldString, string NewString)[] edits) =>
        HashEditTool().ExecuteAsync(MultiEditArgs(path, edits), TestAgents.CreateToolContext());

    private static Task<ToolResult> AssertRejectedAsync(
        Task<ToolResult> pendingEdit,
        string path,
        string expectedOutput,
        string expectedContent) =>
        AssertOutcomeAsync(pendingEdit, path, expectedContent, expectedOutput, expectFileChange: false);

    private static Task<ToolResult> AssertEditedAsync(
        Task<ToolResult> pendingEdit,
        string path,
        string expectedContent,
        bool expectFileChange = false) =>
        AssertOutcomeAsync(pendingEdit, path, expectedContent, expectedOutput: null, expectFileChange);

    private static async Task<ToolResult> AssertOutcomeAsync(
        Task<ToolResult> pendingEdit,
        string path,
        string expectedContent,
        string? expectedOutput,
        bool expectFileChange)
    {
        ToolResult result = await pendingEdit;
        await Assert.That(result.IsError).IsEqualTo(expectedOutput is not null);
        if (expectedOutput is not null)
            await Assert.That(result.Output).Contains(expectedOutput);
        if (expectFileChange)
            await Assert.That(result.Effect).IsEqualTo(ToolResultEffect.FileChange);
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo(expectedContent);
        return result;
    }

    private static async Task AssertContainsAsync(ToolResult result, params string[] parts)
    {
        foreach (string part in parts)
            await Assert.That(result.Output).Contains(part);
    }

    private static string HashPart(string anchor) => anchor[(anchor.IndexOf('#') + 1)..];

    // ── read rendering ───────────────────────────────────────────────

    [Test]
    public async Task Read_HashlineMode_RendersAnchors_WhileLegacyRenderIsDefault()
    {
        string path = WriteFile("lines.txt", "alpha\nbeta\n");
        ToolResult legacy = await RunReadAsync(path, hashline: false);
        ToolResult hashed = await RunReadAsync(path, hashline: true);
        string[] anchors = await ReadAnchorsAsync(path);

        await Assert.That(legacy.Output).Contains("[0001] alpha");
        await Assert.That(legacy.Output).DoesNotContain("#");
        await Assert.That(hashed.Output).Contains("[0001#");
        await Assert.That(hashed.Output).Contains("] alpha");
        await Assert.That(hashed.Output).Contains("[0002#");
        await Assert.That(hashed.Output).Contains("] beta");
        await Assert.That(anchors.Length).IsEqualTo(2);
        await Assert.That(anchors[0]).StartsWith("@0001#");
        await Assert.That(anchors[1]).StartsWith("@0002#");
        await Assert.That(HashPart(anchors[0]).Length).IsEqualTo(4);
    }

    [Test]
    public async Task Read_HashlineMode_CRLFAndLFSameLineTextShareHash()
    {
        string lf = WriteFile("lf.txt", "alpha\nbeta\n");
        string crlf = WriteFile("crlf.txt", "alpha\r\nbeta\r\n");
        string[] lfAnchors = await ReadAnchorsAsync(lf);
        string[] crlfAnchors = await ReadAnchorsAsync(crlf);

        await Assert.That(crlfAnchors[0]).IsEqualTo(lfAnchors[0]);
        await Assert.That(crlfAnchors[1]).IsEqualTo(lfAnchors[1]);
    }

    [Test]
    public async Task Read_HashlineMode_CountsAnchorBytesAgainstCharCap()
    {
        string body = string.Join('\n', Enumerable.Range(1, 1700)
            .Select(i => $"line {i:D4} " + new string('x', 55)));
        string path = WriteFile("cap.txt", body + "\n");

        ToolResult legacy = await RunReadAsync(path, hashline: false);
        ToolResult hashed = await RunReadAsync(path, hashline: true);
        int legacyLines = legacy.Output.Split('\n').Count(l => l.StartsWith('['));
        int hashedLines = hashed.Output.Split('\n').Count(l => l.StartsWith('['));

        await Assert.That(legacy.Output).Contains("truncated at 100000 chars");
        await Assert.That(hashed.Output).Contains("truncated at 100000 chars");
        await Assert.That(hashedLines).IsLessThan(legacyLines);
    }

    // ── anchor edits ─────────────────────────────────────────────────

    [Test]
    public async Task Edit_AnchorSingle_TargetsSecondDuplicateLine()
    {
        string path = WriteFile("dupes.txt", "same\nsame\nsame\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, anchors[1], "second"), path, "same\nsecond\nsame\n", expectFileChange: true);

        await Assert.That(HashPart(anchors[0])).IsEqualTo(HashPart(anchors[1]));
    }

    [Test]
    public async Task Edit_AnchorSingle_IsIndentationSensitive()
    {
        string path = WriteFile("nested.py", "if x:\n\tvalue = 1\n    value = 2\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, anchors[1], "\tvalue = 10"), path, "if x:\n\tvalue = 10\n    value = 2\n");
    }

    [Test]
    public async Task Edit_AnchorRange_ReplacesInclusiveBlock()
    {
        string path = WriteFile("block.txt", "one\ntwo\nthree\nfour\nfive\n");
        string[] anchors = await ReadAnchorsAsync(path);
        ToolResult result = await AssertEditedAsync(
            RunEditAsync(path, $"{anchors[1]}..{anchors[3]}", "TWO\nTHREE\nFOUR"),
            path, "one\nTWO\nTHREE\nFOUR\nfive\n");

        await Assert.That(result.Output).Contains("replacement(s)");
    }

    [Test]
    public async Task Edit_AnchorEmptyNewString_DeletesLine()
    {
        string path = WriteFile("delete.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, anchors[1], string.Empty), path, "one\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorInsertBeforeAndAfter_AddsLinesWithoutReplacingTarget()
    {
        string path = WriteFile("insert.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertEditedAsync(
            RunMultiEditAsync(path, ($"{anchors[1]}-", "before"), ($"{anchors[1]}+", "after")),
            path, "one\nbefore\ntwo\nafter\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorHashMismatch_NamesCurrentAndNearestHash()
    {
        string path = WriteFile("mismatch.txt", "alpha\nbeta\ngamma\n");
        string[] anchors = await ReadAnchorsAsync(path);
        ToolResult result = await AssertRejectedAsync(RunEditAsync(path, "@0001#" + HashPart(anchors[2]), "A"), path, "hash mismatch", "alpha\nbeta\ngamma\n");
        await AssertContainsAsync(result, "#" + HashPart(anchors[0]), "#" + HashPart(anchors[2]), anchors[2]);
    }

    [Test]
    public async Task Edit_AnchorHashMismatch_WithNoNearestHash_NamesCurrentHash()
    {
        string path = WriteFile("mismatch-none.txt", "alpha\nbeta\n");
        string[] anchors = await ReadAnchorsAsync(path);
        ToolResult result = await AssertRejectedAsync(RunEditAsync(path, $"@0001#{FindUnusedHash(anchors)}", "A"), path, "hash mismatch", "alpha\nbeta\n");
        await AssertContainsAsync(result, "#" + HashPart(anchors[0]), "no line has hash");
    }

    [Test]
    public async Task Edit_AnchorMissingLine_IsRejectedWithoutWrite()
    {
        string path = WriteFile("missing.txt", "alpha\nbeta\n");
        string[] anchors = await ReadAnchorsAsync(path);
        ToolResult result = await AssertRejectedAsync(RunEditAsync(path, $"@0099#{HashPart(anchors[0])}", "X"), path, "missing", "alpha\nbeta\n");
        await Assert.That(result.Output).Contains("snapshot");
    }

    [Test]
    public async Task Edit_AnchorReversedRange_IsRejectedWithoutWrite()
    {
        string path = WriteFile("reversed.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertRejectedAsync(RunEditAsync(path, $"{anchors[2]}..{anchors[0]}", "X"), path, "reversed", "one\ntwo\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorOverlappingRanges_AreRejectedWithoutWrite()
    {
        string path = WriteFile("overlap.txt", "one\ntwo\nthree\nfour\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertRejectedAsync(RunMultiEditAsync(path, ($"{anchors[0]}..{anchors[1]}", "X"), ($"{anchors[1]}..{anchors[2]}", "Y")), path, "overlap", "one\ntwo\nthree\nfour\n");
    }

    [Test]
    public async Task Edit_MultiAnchor_OneInvalidRejectsWholeCallWithoutWrite()
    {
        string path = WriteFile("atomic.txt", "one\ntwo\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertRejectedAsync(RunMultiEditAsync(path, (anchors[0], "X"), ("@0099#" + HashPart(anchors[1]), "Y")), path, "missing", "one\ntwo\n");
    }

    [Test]
    public async Task Edit_AnchorStaleAfterExternalDrift_RejectsThenFreshAnchorSucceeds()
    {
        string path = WriteFile("drift.txt", "one\ntwo\nthree\n");
        string[] stale = await ReadAnchorsAsync(path);
        await File.WriteAllTextAsync(path, "one\nchanged\nthree\n", new UTF8Encoding(false));
        await AssertRejectedAsync(RunEditAsync(path, stale[1], "TWO"), path, "hash mismatch", "one\nchanged\nthree\n");
        string[] fresh = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, fresh[1], "TWO"), path, "one\nTWO\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorCRLF_PreservesCRLFOnUntouchedAndReplacedLines()
    {
        string path = WriteFile("crlf.txt", "alpha\r\nbeta\r\ngamma\r\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await RunEditAsync(path, anchors[1], "BETA\nmore");
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(Encoding.UTF8.GetBytes("alpha\r\nBETA\r\nmore\r\ngamma\r\n"));
    }

    [Test]
    public async Task Edit_AnchorTrailingNoNewline_IsPreservedOnReplaceAndInsertAfterLast()
    {
        string path = WriteFile("no-newline.txt", "one\ntwo\nthree");
        string[] anchors = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, anchors[2], "THREE"), path, "one\ntwo\nTHREE");
        string[] fresh = await ReadAnchorsAsync(path);
        await AssertEditedAsync(RunEditAsync(path, $"{fresh[2]}+", "FOUR"), path, "one\ntwo\nTHREE\nFOUR");
    }

    [Test]
    public async Task Edit_HashlineMode_LegacyExactMatchingStillWorks()
    {
        string path = WriteFile("legacy.txt", "alpha beta alpha\n");
        await AssertEditedAsync(RunEditAsync(path, "beta", "BETA"), path, "alpha BETA alpha\n");
        await AssertEditedAsync(HashEditTool().ExecuteAsync(EditArgs(path, "alpha", "A", replaceAll: true), TestAgents.CreateToolContext()), path, "A BETA A\n");
    }

    [Test]
    public async Task Edit_WithoutHashlineMode_AnchorShapeIsNotReserved()
    {
        string path = WriteFile("off.txt", "alpha\n");
        ToolResult result = await new EditTool(NullLogger<EditTool>.Instance).ExecuteAsync(
            EditArgs(path, "@0001#0000", "beta"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("not found");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("alpha\n");
    }

    private static string FindUnusedHash(string[] anchors)
    {
        for (int i = 0; i < 10000; i++)
        {
            string candidate = i.ToString("x4");
            if (anchors.All(a => !HashPart(a).StartsWith(candidate, StringComparison.Ordinal)))
                return candidate;
        }

        return "0000";
    }

    // ── prompt decorator ─────────────────────────────────────────────

    [Test]
    public async Task PromptDecorator_OverridesOnlyPromptFields_AndForwardsSchemaAndExecution()
    {
        string path = WriteFile("decorate.txt", "alpha\n");
        ReadTool inner = new(NullLogger<ReadTool>.Instance, null, hashline: true);
        ITool decorated = HashlinePromptToolDecorator.ForRead(inner);

        await Assert.That(decorated.Name.Value).IsEqualTo(inner.Name.Value);
        await Assert.That(decorated.DisplayName).IsEqualTo(inner.DisplayName);
        await Assert.That(decorated.Glyph).IsEqualTo(inner.Glyph);
        await Assert.That(decorated.SafetyProfile).IsEqualTo(inner.SafetyProfile);
        await Assert.That(decorated.ExecutionMode).IsEqualTo(inner.ExecutionMode);
        await Assert.That(ReferenceEquals(decorated.ParameterSchema, inner.ParameterSchema)).IsTrue();
        await Assert.That(decorated.Description).IsNotEqualTo(inner.Description);
        await Assert.That(decorated.Description).Contains("[0001#3fa2]");
        await Assert.That(decorated.PromptSnippet).IsNotEqualTo(inner.PromptSnippet);
        await Assert.That(decorated.PromptGuidelines.Count).IsGreaterThan(inner.PromptGuidelines.Count);

        ToolResult result = await decorated.ExecuteAsync(
            ReadArgs(path), TestAgents.CreateToolContext());
        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains("[0001#");

        EditTool editInner = new(NullLogger<EditTool>.Instance, null, hashline: true);
        ITool editDecorated = HashlinePromptToolDecorator.ForEdit(editInner);
        await Assert.That(ReferenceEquals(editDecorated.ParameterSchema, editInner.ParameterSchema)).IsTrue();
        await Assert.That(editDecorated.Description).Contains("@0007#3fa2+");
        await Assert.That(editDecorated.Description).Contains("@0007#3fa2-");
        await Assert.That(editDecorated.PromptGuidelines.Count).IsGreaterThan(editInner.PromptGuidelines.Count);
    }
}
