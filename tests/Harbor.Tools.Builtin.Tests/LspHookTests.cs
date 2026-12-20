using System.Text.Json;
using Harbor.Abstractions.Lsp;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.Tools.Builtin.Tests;
/// <summary>
///     Tests for the LSP-aware read/edit hooks: reads auto-open supported
///     files in the language server, edits push changes and summarize fresh
///     diagnostics. Both services are constructor-injected (#470 — the hooks used
///     to resolve <c>ToolContext.Services</c>, which production always passed as
///     <c>null!</c>); without a language server both tools behave exactly as
///     before.
/// </summary>
public class LspHookTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("harbor-lsp-hooks").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Test]
    public async Task Read_SupportedFile_OpensInLanguageServer()
    {
        string path = WriteFile("a.cs", "class A { }\n");
        var lsp = new RecordingLspService();
        var tool = new ReadTool(NullLogger<ReadTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)}}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Opened).Contains(path);
    }

    [Test]
    public async Task Read_UnsupportedFile_SkipsLanguageServer()
    {
        string path = WriteFile("notes.txt", "hello\n");
        var lsp = new RecordingLspService();
        var tool = new ReadTool(NullLogger<ReadTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)}}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Opened).IsEmpty();
    }

    [Test]
    public async Task Read_NoLspService_OutputUnchanged()
    {
        string path = WriteFile("b.cs", "class B { }\n");
        // #470: no language server injected — the hook is skipped, not thrown.
        var tool = new ReadTool(NullLogger<ReadTool>.Instance);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)}}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains("class B");
    }

    [Test]
    public async Task Edit_SupportedFile_NotifiesChange_AndSummarizesDiagnostics()
    {
        string path = WriteFile("c.cs", "class C { }\n");
        var lsp = new RecordingLspService();
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 0, 0, 0, 5, LspSeverity.Error, "cs", "boom"));
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 1, 0, 1, 5, LspSeverity.Warning, "cs", "hmm"));
        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"class C\",\"newString\":\"class C2\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Changed.Count).IsEqualTo(1);
        await Assert.That(lsp.Changed[0].Path).IsEqualTo(path);
        await Assert.That(result.Output).Contains("replacement(s)");
        await Assert.That(result.Output).Contains("LSP: 2 diagnostic(s) (1 error(s), 1 warning(s))");
    }

    [Test]
    public async Task Edit_NoDiagnostics_OutputHasNoLspNote()
    {
        string path = WriteFile("d.cs", "class D { }\n");
        var lsp = new RecordingLspService();
        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"class D\",\"newString\":\"class D2\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).DoesNotContain("LSP:");
        await Assert.That(lsp.Changed.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Edit_UnsupportedFile_SkipsLanguageServer()
    {
        string path = WriteFile("e.txt", "a\n");
        var lsp = new RecordingLspService();
        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"a\",\"newString\":\"b\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Changed).IsEmpty();
        await Assert.That(result.Output).DoesNotContain("LSP:");
    }

    [Test]
    public async Task Edit_Diagnostics_AreFormattedWithLocationSeveritySourceAndMessage()
    {
        string path = WriteFile("f.cs", "class F { }\n");
        var lsp = new RecordingLspService();
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 4, 2, 4, 5, LspSeverity.Error, "cs", "boom"));
        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"class F\",\"newString\":\"class F2\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains($"{path}:5:3 [error] cs boom");
    }

    [Test]
    public async Task Write_SupportedFile_NotifiesChange_AndIncludesDiagnostics()
    {
        string path = Path.Combine(_root, "w.cs");
        var lsp = new RecordingLspService();
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 0, 0, 0, 1, LspSeverity.Warning, "cs", "careful"));
        var tool = new WriteTool(NullLogger<WriteTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"content\":\"class W {{ }}\\n\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Changed.Count).IsEqualTo(1);
        await Assert.That(lsp.Changed[0].Path).IsEqualTo(path);
        await Assert.That(result.Output).Contains("LSP: 1 diagnostic(s)");
        await Assert.That(result.Output).Contains($"{path}:1:1 [warning] cs careful");
    }

    [Test]
    public async Task Patch_SupportedFile_NotifiesChange_AndIncludesDiagnostics()
    {
        string path = WriteFile("p.cs", "class P { }\n");
        var lsp = new RecordingLspService();
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 0, 0, 0, 1, LspSeverity.Error, "cs", "patched error"));
        var tool = new PatchTool(NullLogger<PatchTool>.Instance, lsp);
        string patch = "@@ -1,1 +1,1 @@\n-class P { }\n+class P2 { }\n";

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"patch\":{JsonSerializer.Serialize(patch, TestJsonContext.Default.String)}}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(lsp.Changed.Count).IsEqualTo(1);
        await Assert.That(lsp.Changed[0].Text).Contains("class P2");
        await Assert.That(result.Output).Contains("LSP: 1 diagnostic(s)");
        await Assert.That(result.Output).Contains($"{path}:1:1 [error] cs patched error");
    }

    [Test]
    public async Task Edit_Diagnostics_CappedAt50PerFile()
    {
        string path = WriteFile("many.cs", "class Many { }\n");
        var lsp = new RecordingLspService();
        for (int i = 0; i < 60; i++)
        {
            lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, i, 0, i, 1, LspSeverity.Error, "cs", $"err{i}"));
        }

        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);
        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"class Many\",\"newString\":\"class Many2\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        int lines = result.Output.Split('\n').Count(line => line.Contains("[error]"));
        await Assert.That(lines).IsEqualTo(50);
        await Assert.That(result.Output).Contains("10 more diagnostic(s)");
    }

    [Test]
    public async Task Edit_Diagnostics_GroupedByFile_AndOrderedDeterministically()
    {
        string path = WriteFile("z.cs", "class Z { }\n");
        string other = Path.Combine(_root, "a.cs");
        var lsp = new RecordingLspService();
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 5, 0, 5, 1, LspSeverity.Warning, "cs", "late"));
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(other, 1, 0, 1, 1, LspSeverity.Error, "cs", "other"));
        lsp.DiagnosticsToReturn.Add(new LspDiagnostic(path, 1, 0, 1, 1, LspSeverity.Error, "cs", "early"));

        var tool = new EditTool(NullLogger<EditTool>.Instance, lsp);
        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"oldString\":\"class Z\",\"newString\":\"class Z2\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        int otherIndex = result.Output.IndexOf($"{other}:2:1", StringComparison.Ordinal);
        int earlyIndex = result.Output.IndexOf($"{path}:2:1", StringComparison.Ordinal);
        int lateIndex = result.Output.IndexOf($"{path}:6:1", StringComparison.Ordinal);
        await Assert.That(otherIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(earlyIndex).IsGreaterThan(otherIndex);
        await Assert.That(lateIndex).IsGreaterThan(earlyIndex);
    }

    [Test]
    public async Task Write_NoDiagnostics_OmitsLspNote()
    {
        string path = Path.Combine(_root, "clean.cs");
        var lsp = new RecordingLspService();
        var tool = new WriteTool(NullLogger<WriteTool>.Instance, lsp);

        var result = await tool.ExecuteAsync(
            JsonDocument.Parse($"{{\"path\":{JsonSerializer.Serialize(path, TestJsonContext.Default.String)},\"content\":\"class Clean {{ }}\\n\"}}").RootElement,
            TestToolContext.Create());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).DoesNotContain("LSP:");
        await Assert.That(lsp.Changed.Count).IsEqualTo(1);
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }
}
