using System.Text;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Markdown;

namespace Harbor.Ui.Framework.Tests;

/// <summary>
/// Word-boundary wrapping for streaming markdown: styled spans, inline code,
/// mixed Cyrillic/English, wide runes, emoji, URLs and paths stay within the
/// display-cell width without chopping words at the right edge.
/// </summary>
public class MarkdownWrapTests
{
    private static string[] Lines(string source, int width)
    {
        var renderer = new StreamingMarkdownRenderer();
        renderer.Push(source);
        renderer.Complete();
        _ = renderer.RenderTail(width);
        var lines = new List<string>(renderer.LineCount);
        for (int i = 0; i < renderer.LineCount; i++)
        {
            MdLine line = renderer.LineAt(i);
            var sb = new StringBuilder();
            for (int s = 0; s < line.Spans.Count; s++)
            {
                sb.Append(line.Spans[s].Text);
            }

            lines.Add(sb.ToString());
        }

        return [.. lines];
    }

    [Test]
    public async Task MarkdownWrap_CyrillicPhrase_BreaksBetweenWords()
    {
        string[] lines = Lines("с чего начнём\n", 12);

        await Assert.That(lines).IsEquivalentTo(["с чего", "начнём"]);
    }

    [Test]
    public async Task MarkdownWrap_InlineCodeSpans_BreakAtBoundaryAndKeepStyle()
    {
        var renderer = new StreamingMarkdownRenderer();
        renderer.Push("use `source-generated JSON` safely\n");
        renderer.Complete();
        _ = renderer.RenderTail(20);

        await Assert.That(renderer.LineCount).IsEqualTo(2);
        MdLine first = renderer.LineAt(0);
        MdLine second = renderer.LineAt(1);
        await Assert.That(string.Concat(first.Spans.Select(s => s.Text))).IsEqualTo("use source-generated");
        await Assert.That(string.Concat(second.Spans.Select(s => s.Text))).IsEqualTo("JSON safely");
        await Assert.That(first.Spans.Any(s => s.Style == MdStyle.Code && s.Text.Contains("source-generated", StringComparison.Ordinal))).IsTrue();
        await Assert.That(second.Spans.Any(s => s.Style == MdStyle.Code && s.Text == "JSON")).IsTrue();
        await Assert.That(second.Spans.Any(s => s.Style == MdStyle.Normal && s.Text.Contains("safely", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task MarkdownWrap_MixedCyrillicAscii_BreaksBeforeWholeWords()
    {
        string[] lines = Lines("Harbor готов к работе\n", 8);

        await Assert.That(lines).IsEquivalentTo(["Harbor", "готов к", "работе"]);
    }

    [Test]
    public async Task MarkdownWrap_WideAndEmoji_StayWithinCellWidthWithoutSplitting()
    {
        string[] lines = Lines("中文 测试 😀😀 tail\n", 6);

        await Assert.That(lines).IsEquivalentTo(["中文", "测试", "😀😀", "tail"]);
        foreach (string line in lines)
        {
            await Assert.That(UnicodeWidth.Width(line.AsSpan())).IsLessThanOrEqualTo(6);
        }
    }

    [Test]
    public async Task MarkdownWrap_LongPath_MovesWholeTokenFirstThenHardBreaksAtWidth()
    {
        const string path = "/mnt/projects/Harbor-Harness";
        string[] lines = Lines($"see {path} now\n", 12);

        string[] expected = ["see", path[..12], path[12..24], path[24..] + " now"];
        await Assert.That(lines).IsEquivalentTo(expected);
        foreach (string line in lines)
        {
            await Assert.That(UnicodeWidth.Width(line.AsSpan())).IsLessThanOrEqualTo(12);
        }
    }

    [Test]
    public async Task TextWrap_LongUrl_HardBreaksAtExactCellWidth()
    {
        const string url = "https://example.com/releases/v0.4.6/harbor-linux-x64.tar.gz";
        var lines = new List<string>();
        TextWrap.WrapTo(url.AsSpan(), 16, lines);

        await Assert.That(lines.Count).IsGreaterThan(1);
        foreach (string line in lines)
        {
            await Assert.That(UnicodeWidth.Width(line.AsSpan())).IsLessThanOrEqualTo(16);
        }

        await Assert.That(string.Concat(lines)).IsEqualTo(url);
    }
}
