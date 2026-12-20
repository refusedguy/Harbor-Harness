using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Models;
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

    private static string HashPart(string anchor) => anchor[(anchor.IndexOf('#') + 1)..];

    // ── read rendering ───────────────────────────────────────────────

    [Test]
    public async Task Read_HashlineMode_RendersAnchors_WhileLegacyRenderIsDefault()
    {
        string path = WriteFile("lines.txt", "alpha\nbeta\n");

        ToolResult legacy = await new ReadTool(NullLogger<ReadTool>.Instance).ExecuteAsync(
            ReadArgs(path), TestAgents.CreateToolContext());
        await Assert.That(legacy.IsError).IsFalse();
        await Assert.That(legacy.Output).Contains("[0001] alpha");
        await Assert.That(legacy.Output).DoesNotContain("#");

        ToolResult hashed = await HashReadTool().ExecuteAsync(
            ReadArgs(path), TestAgents.CreateToolContext());
        await Assert.That(hashed.IsError).IsFalse();
        await Assert.That(hashed.Output).Contains("[0001#");
        await Assert.That(hashed.Output).Contains("] alpha");
        await Assert.That(hashed.Output).Contains("[0002#");
        await Assert.That(hashed.Output).Contains("] beta");

        string[] anchors = await ReadAnchorsAsync(path);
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

        ToolResult legacy = await new ReadTool(NullLogger<ReadTool>.Instance).ExecuteAsync(
            ReadArgs(path), TestAgents.CreateToolContext());
        ToolResult hashed = await HashReadTool().ExecuteAsync(
            ReadArgs(path), TestAgents.CreateToolContext());

        await Assert.That(legacy.IsError).IsFalse();
        await Assert.That(hashed.IsError).IsFalse();
        await Assert.That(legacy.Output).Contains("truncated at 100000 chars");
        await Assert.That(hashed.Output).Contains("truncated at 100000 chars");

        int legacyLines = legacy.Output.Split('\n').Count(l => l.StartsWith('['));
        int hashedLines = hashed.Output.Split('\n').Count(l => l.StartsWith('['));
        await Assert.That(hashedLines).IsLessThan(legacyLines);
    }

    // ── anchor edits ─────────────────────────────────────────────────

    [Test]
    public async Task Edit_AnchorSingle_TargetsSecondDuplicateLine()
    {
        string path = WriteFile("dupes.txt", "same\nsame\nsame\n");
        string[] anchors = await ReadAnchorsAsync(path);
        await Assert.That(HashPart(anchors[0])).IsEqualTo(HashPart(anchors[1]));

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, anchors[1], "second"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Effect).IsEqualTo(ToolResultEffect.FileChange);
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("same\nsecond\nsame\n");
    }

    [Test]
    public async Task Edit_AnchorSingle_IsIndentationSensitive()
    {
        string path = WriteFile("nested.py", "if x:\n\tvalue = 1\n    value = 2\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, anchors[1], "\tvalue = 10"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path))
            .IsEqualTo("if x:\n\tvalue = 10\n    value = 2\n");
    }

    [Test]
    public async Task Edit_AnchorRange_ReplacesInclusiveBlock()
    {
        string path = WriteFile("block.txt", "one\ntwo\nthree\nfour\nfive\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, $"{anchors[1]}..{anchors[3]}", "TWO\nTHREE\nFOUR"),
            TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains("replacement(s)");
        await Assert.That(await File.ReadAllTextAsync(path))
            .IsEqualTo("one\nTWO\nTHREE\nFOUR\nfive\n");
    }

    [Test]
    public async Task Edit_AnchorEmptyNewString_DeletesLine()
    {
        string path = WriteFile("delete.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, anchors[1], string.Empty), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorInsertBeforeAndAfter_AddsLinesWithoutReplacingTarget()
    {
        string path = WriteFile("insert.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            MultiEditArgs(
                path,
                ($"{anchors[1]}-", "before"),
                ($"{anchors[1]}+", "after")),
            TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path))
            .IsEqualTo("one\nbefore\ntwo\nafter\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorHashMismatch_NamesCurrentAndNearestHash()
    {
        string path = WriteFile("mismatch.txt", "alpha\nbeta\ngamma\n");
        string[] anchors = await ReadAnchorsAsync(path);
        string wrongAtLine1 = "@0001#" + HashPart(anchors[2]);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, wrongAtLine1, "A"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("hash mismatch");
        await Assert.That(result.Output).Contains("#" + HashPart(anchors[0]));
        await Assert.That(result.Output).Contains("#" + HashPart(anchors[2]));
        await Assert.That(result.Output).Contains(anchors[2]);
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("alpha\nbeta\ngamma\n");
    }

    [Test]
    public async Task Edit_AnchorHashMismatch_WithNoNearestHash_NamesCurrentHash()
    {
        string path = WriteFile("mismatch-none.txt", "alpha\nbeta\n");
        string[] anchors = await ReadAnchorsAsync(path);
        string unused = "0000";
        for (int i = 0; i < 10000; i++)
        {
            string candidate = i.ToString("x4");
            if (anchors.All(a => !HashPart(a).StartsWith(candidate, StringComparison.Ordinal)))
            {
                unused = candidate;
                break;
            }
        }

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, $"@0001#{unused}", "A"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("hash mismatch");
        await Assert.That(result.Output).Contains("#" + HashPart(anchors[0]));
        await Assert.That(result.Output).Contains("no line has hash");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("alpha\nbeta\n");
    }

    [Test]
    public async Task Edit_AnchorMissingLine_IsRejectedWithoutWrite()
    {
        string path = WriteFile("missing.txt", "alpha\nbeta\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, $"@0099#{HashPart(anchors[0])}", "X"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("missing");
        await Assert.That(result.Output).Contains("snapshot");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("alpha\nbeta\n");
    }

    [Test]
    public async Task Edit_AnchorReversedRange_IsRejectedWithoutWrite()
    {
        string path = WriteFile("reversed.txt", "one\ntwo\nthree\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, $"{anchors[2]}..{anchors[0]}", "X"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("reversed");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\ntwo\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorOverlappingRanges_AreRejectedWithoutWrite()
    {
        string path = WriteFile("overlap.txt", "one\ntwo\nthree\nfour\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            MultiEditArgs(
                path,
                ($"{anchors[0]}..{anchors[1]}", "X"),
                ($"{anchors[1]}..{anchors[2]}", "Y")),
            TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("overlap");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\ntwo\nthree\nfour\n");
    }

    [Test]
    public async Task Edit_MultiAnchor_OneInvalidRejectsWholeCallWithoutWrite()
    {
        string path = WriteFile("atomic.txt", "one\ntwo\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            MultiEditArgs(
                path,
                (anchors[0], "X"),
                ("@0099#" + HashPart(anchors[1]), "Y")),
            TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("missing");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\ntwo\n");
    }

    [Test]
    public async Task Edit_AnchorStaleAfterExternalDrift_RejectsThenFreshAnchorSucceeds()
    {
        string path = WriteFile("drift.txt", "one\ntwo\nthree\n");
        string[] stale = await ReadAnchorsAsync(path);

        await File.WriteAllTextAsync(path, "one\nchanged\nthree\n", new UTF8Encoding(false));

        ToolResult rejected = await HashEditTool().ExecuteAsync(
            EditArgs(path, stale[1], "TWO"), TestAgents.CreateToolContext());
        await Assert.That(rejected.IsError).IsTrue();
        await Assert.That(rejected.Output).Contains("hash mismatch");
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\nchanged\nthree\n");

        string[] fresh = await ReadAnchorsAsync(path);
        ToolResult retried = await HashEditTool().ExecuteAsync(
            EditArgs(path, fresh[1], "TWO"), TestAgents.CreateToolContext());

        await Assert.That(retried.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\nTWO\nthree\n");
    }

    [Test]
    public async Task Edit_AnchorCRLF_PreservesCRLFOnUntouchedAndReplacedLines()
    {
        string path = WriteFile("crlf.txt", "alpha\r\nbeta\r\ngamma\r\n");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult result = await HashEditTool().ExecuteAsync(
            EditArgs(path, anchors[1], "BETA\nmore"), TestAgents.CreateToolContext());

        await Assert.That(result.IsError).IsFalse();
        byte[] bytes = await File.ReadAllBytesAsync(path);
        await Assert.That(bytes).IsEquivalentTo(Encoding.UTF8.GetBytes("alpha\r\nBETA\r\nmore\r\ngamma\r\n"));
    }

    [Test]
    public async Task Edit_AnchorTrailingNoNewline_IsPreservedOnReplaceAndInsertAfterLast()
    {
        string path = WriteFile("no-newline.txt", "one\ntwo\nthree");
        string[] anchors = await ReadAnchorsAsync(path);

        ToolResult replaced = await HashEditTool().ExecuteAsync(
            EditArgs(path, anchors[2], "THREE"), TestAgents.CreateToolContext());
        await Assert.That(replaced.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\ntwo\nTHREE");

        string[] fresh = await ReadAnchorsAsync(path);
        ToolResult inserted = await HashEditTool().ExecuteAsync(
            EditArgs(path, $"{fresh[2]}+", "FOUR"), TestAgents.CreateToolContext());
        await Assert.That(inserted.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("one\ntwo\nTHREE\nFOUR");
    }

    [Test]
    public async Task Edit_HashlineMode_LegacyExactMatchingStillWorks()
    {
        string path = WriteFile("legacy.txt", "alpha beta alpha\n");

        ToolResult single = await HashEditTool().ExecuteAsync(
            EditArgs(path, "beta", "BETA"), TestAgents.CreateToolContext());
        await Assert.That(single.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("alpha BETA alpha\n");

        ToolResult all = await HashEditTool().ExecuteAsync(
            EditArgs(path, "alpha", "A", replaceAll: true), TestAgents.CreateToolContext());
        await Assert.That(all.IsError).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("A BETA A\n");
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
