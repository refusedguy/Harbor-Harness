using System.Text;
using System.Xml.Linq;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// SVG preview helper contract: valid XML for every rune, escaped text, and
/// cell backgrounds (including reverse-video cells) so previews are readable.
/// </summary>
public class GridDumpSvgTests
{
    [Test]
    public async Task ToSvg_EscapesXmlText_AndEmitsCellBackgrounds()
    {
        var buffer = TestRender.Buffer(6, 2);
        buffer.SetText(0, 0, "<&>", CellStyle.Plain);
        buffer.SetRune(1, 1, new Rune(' '), new CellStyle(bg: PackedColor.Indexed(4)));
        buffer.SetRune(4, 0, new Rune('R'), new CellStyle(PackedColor.Indexed(1), attrs: StyleAttr.Reverse));

        string svg = GridDump.ToSvg(buffer);
        XDocument doc = XDocument.Parse(svg);

        await Assert.That(doc.Root?.Name.LocalName).IsEqualTo("svg");
        await Assert.That(svg.Contains("&lt;", StringComparison.Ordinal)).IsTrue();
        await Assert.That(svg.Contains("&amp;", StringComparison.Ordinal)).IsTrue();
        await Assert.That(svg.Contains("&gt;", StringComparison.Ordinal)).IsTrue();
        await Assert.That(svg.Contains("<&>", StringComparison.Ordinal)).IsFalse();
        string textValues = string.Concat(doc.Descendants()
            .Where(e => e.Name.LocalName == "text")
            .Select(e => e.Value));
        await Assert.That(textValues).IsEqualTo("<&>R");

        var rects = doc.Descendants().Where(e => e.Name.LocalName == "rect").ToList();
        bool hasBlankBg = rects.Any(r =>
            (string?)r.Attribute("x") == "12" &&
            (string?)r.Attribute("y") == "20" &&
            (string?)r.Attribute("fill") == "hsl(188,70%,70%)");
        await Assert.That(hasBlankBg).IsTrue();

        bool hasReverseBg = rects.Any(r =>
            (string?)r.Attribute("x") == "48" &&
            (string?)r.Attribute("y") == "0" &&
            (string?)r.Attribute("fill") == "hsl(47,70%,70%)");
        await Assert.That(hasReverseBg).IsTrue();

        var reverseText = doc.Descendants()
            .First(e => e.Name.LocalName == "text" && (string?)e.Attribute("x") == "48");
        await Assert.That((string?)reverseText.Attribute("fill")).IsEqualTo("#101018");
        await Assert.That(reverseText.Value).IsEqualTo("R");
    }

    [Test]
    public async Task ToSvg_HandlesWideAndNonBmpRunes_AsValidXml()
    {
        var buffer = TestRender.Buffer(6, 1);
        buffer.SetRune(0, 0, new Rune(0x4E2D), CellStyle.Plain);
        buffer.SetRune(2, 0, new Rune(0x1F600), CellStyle.Plain);

        string svg = GridDump.ToSvg(buffer);
        XDocument doc = XDocument.Parse(svg);

        string text = string.Join("|", doc.Descendants()
            .Where(e => e.Name.LocalName == "text")
            .Select(e => e.Value));
        await Assert.That(text).Contains("中");
        await Assert.That(text).Contains("U+1F600");
    }

    [Test]
    public async Task ToSvg_IsDeterministic_ForSameBuffer()
    {
        var buffer = TestRender.Buffer(12, 3);
        buffer.SetText(0, 0, "hello", new CellStyle(PackedColor.Rgb(10, 20, 30), attrs: StyleAttr.Bold));
        buffer.SetText(0, 1, "world", new CellStyle(bg: PackedColor.Indexed(2)));

        string first = GridDump.ToSvg(buffer);
        string second = GridDump.ToSvg(buffer);

        await Assert.That(second).IsEqualTo(first);
    }
}
