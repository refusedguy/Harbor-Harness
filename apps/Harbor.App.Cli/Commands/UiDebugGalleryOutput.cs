using System.Globalization;
using System.Text;
using System.Text.Json;
using Harbor.Tui.CellForge.UiDebug;

namespace Harbor.App.Cli.Commands;

/// <summary>One rendered gallery scenario: metadata plus every captured snapshot frame.</summary>
internal sealed record UiDebugRenderedScenario(
    UiDebugGalleryScenario Entry,
    IReadOnlyList<UiDebugSnapshot> Frames);

/// <summary>Writes deterministic JSONL/text/ANSI/PNG/HTML/manifest artifacts for the gallery.</summary>
internal static class UiDebugGalleryOutput
{
    private const int ContactSheetColumns = 2;
    private const int ContactSheetTilesPerPage = 6;

    internal static void Write(
        string outputDirectory,
        IReadOnlyList<UiDebugRenderedScenario> rendered,
        IReadOnlyList<string> validationErrors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(rendered);

        string framesDir = Path.Combine(outputDirectory, "frames");
        string shotsDir = Path.Combine(outputDirectory, "screenshots");
        string sheetsDir = Path.Combine(outputDirectory, "contact-sheets");
        Directory.CreateDirectory(framesDir);
        Directory.CreateDirectory(shotsDir);
        Directory.CreateDirectory(sheetsDir);

        var frameRecords = new List<FrameRecord>(rendered.Count);
        var sheetRecords = new List<SheetRecord>();
        var byGroup = new Dictionary<string, List<UiDebugRenderedScenario>>(StringComparer.Ordinal);
        foreach (UiDebugRenderedScenario entry in rendered)
        {
            List<UiDebugRenderedScenario>? group = byGroup.GetValueOrDefault(entry.Entry.Group);
            if (group is null)
            {
                group = [];
                byGroup[entry.Entry.Group] = group;
            }

            group.Add(entry);
        }

        foreach (UiDebugRenderedScenario entry in rendered)
        {
            frameRecords.Add(WriteScenario(entry, outputDirectory, framesDir, shotsDir));
        }

        foreach ((string group, List<UiDebugRenderedScenario> groupEntries) in byGroup)
        {
            for (int start = 0; start < groupEntries.Count; start += ContactSheetTilesPerPage)
            {
                int count = Math.Min(ContactSheetTilesPerPage, groupEntries.Count - start);
                var tiles = new List<UiDebugContactSheetTile>(count);
                var ids = new List<string>(count);
                for (int i = 0; i < count; i++)
                {
                    UiDebugRenderedScenario item = groupEntries[start + i];
                    UiDebugSnapshot primary = item.Frames[^1];
                    string label = item.Entry.Id + " " + primary.Cols.ToString(CultureInfo.InvariantCulture) + "x" + primary.Rows.ToString(CultureInfo.InvariantCulture);
                    tiles.Add(new UiDebugContactSheetTile(label, primary));
                    ids.Add(item.Entry.Id);
                }

                string fileName = group + "-" + (start / ContactSheetTilesPerPage + 1).ToString("00", CultureInfo.InvariantCulture) + ".png";
                byte[] png = UiDebugArtifacts.RenderContactSheet(tiles, ContactSheetColumns);
                string fullPath = Path.Combine(sheetsDir, fileName);
                File.WriteAllBytes(fullPath, png);
                sheetRecords.Add(new SheetRecord(group, start / ContactSheetTilesPerPage + 1, "contact-sheets/" + fileName, ids));
            }
        }

        WriteManifest(outputDirectory, rendered, frameRecords, sheetRecords, validationErrors);
        WriteIndexHtml(outputDirectory, rendered, sheetRecords, validationErrors);
    }

    private static FrameRecord WriteScenario(
        UiDebugRenderedScenario entry,
        string outputDirectory,
        string framesDir,
        string shotsDir)
    {
        _ = outputDirectory;
        string id = entry.Entry.Id;
        string jsonlPath = Path.Combine(framesDir, id + ".jsonl");
        string textPath = Path.Combine(framesDir, id + ".txt");
        string ansiPath = Path.Combine(framesDir, id + ".ansi");

        var jsonl = new StringBuilder();
        var text = new StringBuilder();
        var ansi = new StringBuilder();
        var frames = new List<RenderedFrame>(entry.Frames.Count);
        for (int i = 0; i < entry.Frames.Count; i++)
        {
            UiDebugSnapshot snapshot = entry.Frames[i];
            if (i > 0)
            {
                text.Append("\n\n");
                ansi.Append("\n\n");
            }

            text.Append("===== frame ");
            text.Append(snapshot.Frame.ToString(CultureInfo.InvariantCulture));
            text.Append(' ');
            text.Append(snapshot.Cols.ToString(CultureInfo.InvariantCulture));
            text.Append('x');
            text.Append(snapshot.Rows.ToString(CultureInfo.InvariantCulture));
            text.Append(" =====\n");
            text.Append(UiDebugArtifacts.RenderText(snapshot));
            ansi.Append(UiDebugArtifacts.RenderAnsi(snapshot));
            jsonl.Append(UiDebugSnapshotJson.Serialize(snapshot));
            jsonl.Append('\n');

            string pngName = id + "-f" + snapshot.Frame.ToString("00", CultureInfo.InvariantCulture) + ".png";
            string pngPath = Path.Combine(shotsDir, pngName);
            File.WriteAllBytes(pngPath, UiDebugArtifacts.RenderPng(snapshot));
            frames.Add(new RenderedFrame(
                snapshot.Frame,
                snapshot.Cols,
                snapshot.Rows,
                UiDebugArtifacts.Fingerprint(snapshot),
                "screenshots/" + pngName));
        }

        File.WriteAllText(jsonlPath, jsonl.ToString());
        File.WriteAllText(textPath, text.ToString());
        File.WriteAllText(ansiPath, ansi.ToString());
        return new FrameRecord(entry, frames, "frames/" + id + ".jsonl", "frames/" + id + ".txt", "frames/" + id + ".ansi");
    }

    private static void WriteManifest(
        string outputDirectory,
        IReadOnlyList<UiDebugRenderedScenario> rendered,
        IReadOnlyList<FrameRecord> frameRecords,
        IReadOnlyList<SheetRecord> sheetRecords,
        IReadOnlyList<string> validationErrors)
    {
        var coverage = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var groups = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int totalFrames = 0;
        foreach (UiDebugRenderedScenario entry in rendered)
        {
            totalFrames += entry.Frames.Count;
            groups.TryGetValue(entry.Entry.Group, out int existing);
            groups[entry.Entry.Group] = existing + 1;
            foreach (string tag in entry.Entry.Tags)
            {
                int colon = tag.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                string key = tag[..colon];
                string value = tag[(colon + 1)..];
                SortedSet<string>? values = coverage.GetValueOrDefault(key);
                if (values is null)
                {
                    values = new SortedSet<string>(StringComparer.Ordinal);
                    coverage[key] = values;
                }

                _ = values.Add(value);
            }
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("tool", "harbor ui-debug");
            writer.WriteNumber("scenarios", rendered.Count);
            writer.WriteNumber("frames", totalFrames);
            writer.WriteNumber("groups", groups.Count);
            writer.WriteStartObject("validation");
            writer.WriteBoolean("ok", validationErrors.Count == 0);
            writer.WriteStartArray("errors");
            foreach (string error in validationErrors)
            {
                writer.WriteStringValue(error);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();

            writer.WriteStartObject("coverage");
            foreach ((string key, SortedSet<string> values) in coverage)
            {
                writer.WriteStartArray(key);
                foreach (string value in values)
                {
                    writer.WriteStringValue(value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();

            writer.WriteStartArray("groups");
            foreach ((string group, int count) in groups)
            {
                writer.WriteStartObject();
                writer.WriteString("name", group);
                writer.WriteNumber("scenarios", count);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("contactSheets");
            foreach (SheetRecord sheet in sheetRecords)
            {
                writer.WriteStartObject();
                writer.WriteString("group", sheet.Group);
                writer.WriteNumber("page", sheet.Page);
                writer.WriteString("path", sheet.Path);
                writer.WriteStartArray("scenarios");
                foreach (string id in sheet.ScenarioIds)
                {
                    writer.WriteStringValue(id);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("scenarios");
            foreach (FrameRecord record in frameRecords)
            {
                UiDebugGalleryScenario entry = record.Entry.Entry;
                writer.WriteStartObject();
                writer.WriteString("id", entry.Id);
                writer.WriteString("group", entry.Group);
                writer.WriteString("title", entry.Title);
                writer.WriteString("description", entry.Description);
                writer.WriteStartArray("tags");
                foreach (string tag in entry.Tags)
                {
                    writer.WriteStringValue(tag);
                }

                writer.WriteEndArray();
                writer.WriteString("jsonl", record.JsonlPath);
                writer.WriteString("text", record.TextPath);
                writer.WriteString("ansi", record.AnsiPath);
                writer.WriteNumber("frameCount", record.Frames.Count);
                writer.WriteStartArray("frames");
                foreach (RenderedFrame frame in record.Frames)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("frame", frame.Frame);
                    writer.WriteNumber("cols", frame.Cols);
                    writer.WriteNumber("rows", frame.Rows);
                    writer.WriteString("fingerprint", frame.Fingerprint);
                    writer.WriteString("image", frame.ImagePath);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.WriteAllText(Path.Combine(outputDirectory, "manifest.json"), Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n");
    }

    private static void WriteIndexHtml(
        string outputDirectory,
        IReadOnlyList<UiDebugRenderedScenario> rendered,
        IReadOnlyList<SheetRecord> sheetRecords,
        IReadOnlyList<string> validationErrors)
    {
        int totalFrames = 0;
        foreach (UiDebugRenderedScenario entry in rendered)
        {
            totalFrames += entry.Frames.Count;
        }

        var builder = new StringBuilder(rendered.Count * 2048);
        builder.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        builder.Append("<title>Harbor UI debug gallery</title>\n<style>\n");
        builder.Append("body{margin:0;background:#0b0f14;color:#d7dee9;font:14px/1.45 system-ui,sans-serif}\n");
        builder.Append("header{padding:20px 28px;border-bottom:1px solid #26303d}\n");
        builder.Append("h1{margin:0 0 6px;font-size:22px}h2{margin:28px 0 10px;padding:0 28px;font-size:18px;color:#8fd3ff}\n");
        builder.Append("main{padding:0 28px 40px}nav a{color:#8fd3ff;margin-right:14px}\n");
        builder.Append(".cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(360px,1fr));gap:16px}\n");
        builder.Append(".card{background:#111821;border:1px solid #26303d;border-radius:8px;padding:12px;overflow:hidden}\n");
        builder.Append(".card h3{margin:0 0 4px;font-size:15px}.id{color:#7b8ca1;font-size:12px;font-family:ui-monospace,monospace}\n");
        builder.Append(".desc{color:#aebacb;font-size:12px;margin:6px 0}.tags{display:flex;flex-wrap:wrap;gap:4px;margin:6px 0}\n");
        builder.Append(".tag{background:#1c2733;border-radius:4px;padding:1px 6px;font-size:11px;color:#9fb0c8}\n");
        builder.Append(".frames{display:flex;flex-wrap:wrap;gap:8px;margin-top:8px}.frames a{display:block}\n");
        builder.Append(".frames img{display:block;max-width:100%;height:auto;border:1px solid #26303d;border-radius:4px}\n");
        builder.Append(".meta{font-size:12px;color:#8b99ac;margin-top:6px}.meta a{color:#8fd3ff;margin-right:10px}\n");
        builder.Append(".ok{color:#7ee787}.bad{color:#ff6b81}pre{white-space:pre-wrap;word-break:break-all}\n");
        builder.Append(".sheets{display:grid;grid-template-columns:repeat(auto-fill,minmax(420px,1fr));gap:16px}\n");
        builder.Append(".sheets img{max-width:100%;border:1px solid #26303d;border-radius:6px}\n");
        builder.Append("</style>\n</head>\n<body>\n<header>\n<h1>Harbor UI debug gallery</h1>\n");
        builder.Append("<div>")
            .Append(rendered.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" scenarios · ")
            .Append(totalFrames.ToString(CultureInfo.InvariantCulture))
            .Append(" frames · validation: ")
            .Append(validationErrors.Count == 0 ? "<span class=\"ok\">ok</span>" : "<span class=\"bad\">" + validationErrors.Count.ToString(CultureInfo.InvariantCulture) + " error(s)</span>")
            .Append("</div>\n");
        builder.Append("<nav><a href=\"manifest.json\">manifest.json</a>");
        foreach (string group in rendered.Select(static r => r.Entry.Group).Distinct(StringComparer.Ordinal))
        {
            builder.Append("<a href=\"#group-")
                .Append(AttributeId(group))
                .Append("\">")
                .Append(Escape(group))
                .Append("</a>");
        }

        builder.Append("</nav>\n");
        if (validationErrors.Count > 0)
        {
            builder.Append("<div class=\"bad\"><pre>");
            foreach (string error in validationErrors)
            {
                builder.Append(Escape(error));
                builder.Append('\n');
            }

            builder.Append("</pre></div>\n");
        }

        builder.Append("</header>\n<main>\n");
        if (sheetRecords.Count > 0)
        {
            builder.Append("<h2>Contact sheets</h2>\n<div class=\"sheets\">\n");
            foreach (SheetRecord sheet in sheetRecords)
            {
                builder.Append("<figure style=\"margin:0\"><a href=\"")
                    .Append(EscapeAttr(sheet.Path))
                    .Append("\"><img loading=\"lazy\" src=\"")
                    .Append(EscapeAttr(sheet.Path))
                    .Append("\" alt=\"")
                    .Append(EscapeAttr(sheet.Group + " contact sheet " + sheet.Page.ToString(CultureInfo.InvariantCulture)))
                    .Append("\"></a><figcaption>")
                    .Append(Escape(sheet.Group))
                    .Append(" · page ")
                    .Append(sheet.Page.ToString(CultureInfo.InvariantCulture))
                    .Append("</figcaption></figure>\n");
            }

            builder.Append("</div>\n");
        }

        foreach (IGrouping<string, UiDebugRenderedScenario> group in rendered.GroupBy(static r => r.Entry.Group))
        {
            builder.Append("<h2 id=\"group-")
                .Append(AttributeId(group.Key))
                .Append("\">")
                .Append(Escape(group.Key))
                .Append(" (")
                .Append(group.Count().ToString(CultureInfo.InvariantCulture))
                .Append(")</h2>\n<div class=\"cards\">\n");
            foreach (UiDebugRenderedScenario entry in group)
            {
                UiDebugGalleryScenario meta = entry.Entry;
                UiDebugSnapshot last = entry.Frames[^1];
                builder.Append("<article class=\"card\">\n<h3>")
                    .Append(Escape(meta.Title))
                    .Append("</h3>\n<div class=\"id\">")
                    .Append(Escape(meta.Id))
                    .Append(" · ")
                    .Append(last.Cols.ToString(CultureInfo.InvariantCulture))
                    .Append('x')
                    .Append(last.Rows.ToString(CultureInfo.InvariantCulture))
                    .Append(" · ")
                    .Append(entry.Frames.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" frame(s)</div>\n<div class=\"desc\">")
                    .Append(Escape(meta.Description))
                    .Append("</div>\n<div class=\"tags\">");
                foreach (string tag in meta.Tags)
                {
                    builder.Append("<span class=\"tag\">").Append(Escape(tag)).Append("</span>");
                }

                builder.Append("</div>\n<div class=\"frames\">\n");
                for (int i = 0; i < entry.Frames.Count; i++)
                {
                    UiDebugSnapshot frame = entry.Frames[i];
                    string image = "screenshots/" + meta.Id + "-f" + frame.Frame.ToString("00", CultureInfo.InvariantCulture) + ".png";
                    builder.Append("<a href=\"")
                        .Append(EscapeAttr(image))
                        .Append("\" title=\"frame ")
                        .Append(frame.Frame.ToString(CultureInfo.InvariantCulture))
                        .Append("\"><img loading=\"lazy\" src=\"")
                        .Append(EscapeAttr(image))
                        .Append("\" alt=\"")
                        .Append(EscapeAttr(meta.Title + " frame " + frame.Frame.ToString(CultureInfo.InvariantCulture)))
                        .Append("\"></a>\n");
                }

                builder.Append("</div>\n<div class=\"meta\"><a href=\"frames/")
                    .Append(EscapeAttr(meta.Id + ".txt"))
                    .Append("\">text</a><a href=\"frames/")
                    .Append(EscapeAttr(meta.Id + ".jsonl"))
                    .Append("\">jsonl</a><a href=\"frames/")
                    .Append(EscapeAttr(meta.Id + ".ansi"))
                    .Append("\">ansi</a></div>\n</article>\n");
            }

            builder.Append("</div>\n");
        }

        builder.Append("</main>\n</body>\n</html>\n");
        File.WriteAllText(Path.Combine(outputDirectory, "index.html"), builder.ToString());
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string EscapeAttr(string text) => Escape(text).Replace("'", "&#39;", StringComparison.Ordinal);

    private static string AttributeId(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            builder.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' || c == '-' ? c : '-');
        }

        return builder.ToString();
    }

    private sealed record RenderedFrame(
        long Frame,
        int Cols,
        int Rows,
        string Fingerprint,
        string ImagePath);

    private sealed record FrameRecord(
        UiDebugRenderedScenario Entry,
        IReadOnlyList<RenderedFrame> Frames,
        string JsonlPath,
        string TextPath,
        string AnsiPath);

    private sealed record SheetRecord(
        string Group,
        int Page,
        string Path,
        IReadOnlyList<string> ScenarioIds);
}
