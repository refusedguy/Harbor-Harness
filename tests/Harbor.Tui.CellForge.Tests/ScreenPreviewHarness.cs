using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Tests;

internal enum PreviewKind
{
    Chat,
    UserBlock,
    ToolCallBlock,
    Sidebar,
    ScreenshotBaselines,
    Ce3ChatScreen,
    Ce4Repl,
    Overlay,
}

internal sealed record PreviewScenario(
    string Name,
    int Cols,
    int Rows,
    bool Chrome,
    MascotMode MascotMode,
    bool ScrollTop = false,
    PreviewKind Kind = PreviewKind.Chat,
    bool ProjectedStatus = false,
    string OverlayKind = "");

/// <summary>
/// Deterministic fixture screens shared by the preview workflow and tests.
/// Uses only APIs present on the PR base so the workflow can copy this file
/// and GridDump.cs into a base worktree and render both sides with one harness.
/// </summary>
internal static class ScreenPreviewHarness
{
    internal static readonly PreviewScenario[] Scenarios =
    [
        new("chat-80x24", 80, 24, true, MascotMode.Footer),
        new("chat-120x36", 120, 36, true, MascotMode.Footer),
        new("chat-120x36-cache", 120, 36, true, MascotMode.Footer, ProjectedStatus: true),
        new("chat-120x36-panel-mascot", 120, 36, true, MascotMode.Panel),
        new("chat-120x36-scroll-top", 120, 36, true, MascotMode.Footer, true),
        new("chat-120x36-legacy", 120, 36, false, MascotMode.Footer),
        new("chat-160x48", 160, 48, true, MascotMode.Footer),
        new("chat-200x40", 200, 40, true, MascotMode.Footer),
        new("ce3-chat-screen", 64, 14, false, MascotMode.Off, Kind: PreviewKind.Ce3ChatScreen),
        new("ce4-consoleex-repl", 80, 24, false, MascotMode.Off, Kind: PreviewKind.Ce4Repl),
        new("screenshot-baselines", 72, 18, false, MascotMode.Off, Kind: PreviewKind.ScreenshotBaselines),
        new("t3-sidebar", 30, 8, false, MascotMode.Off, Kind: PreviewKind.Sidebar),
        new("t3-toolcall-block", 48, 3, false, MascotMode.Off, Kind: PreviewKind.ToolCallBlock),
        new("t3-user-block", 40, 3, false, MascotMode.Off, Kind: PreviewKind.UserBlock),
        new("overlay-dialog-40x12", 40, 12, false, MascotMode.Off, Kind: PreviewKind.Overlay, OverlayKind: "dialog"),
        new("overlay-palette-40x12", 40, 12, false, MascotMode.Off, Kind: PreviewKind.Overlay, OverlayKind: "palette"),
    ];

    internal static ScreenBuffer Render(PreviewScenario scenario)
    {
        HarborTheme previousTheme = TerminalColorPalette.Current;
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
        ChatPalette.PinFrame();
        try
        {
            return scenario.Kind switch
            {
                PreviewKind.UserBlock => RenderUserBlock(scenario),
                PreviewKind.ToolCallBlock => RenderToolCallBlock(scenario),
                PreviewKind.Sidebar => RenderSidebar(scenario),
                PreviewKind.ScreenshotBaselines => RenderScreenshotBaselines(scenario),
                PreviewKind.Ce3ChatScreen => RenderCe3ChatScreen(scenario),
                PreviewKind.Ce4Repl => RenderCe4Repl(scenario),
                PreviewKind.Overlay => RenderOverlay(scenario),
                _ => RenderChat(scenario),
            };
        }
        finally
        {
            ChatPalette.UnpinFrame();
            TerminalColorPalette.Apply(previousTheme);
        }
    }

    private static ScreenBuffer RenderUserBlock(PreviewScenario scenario)
    {
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        var block = new UserBlock("please fix the parser");
        block.Paint(TestRender.Ctx(buffer, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderToolCallBlock(PreviewScenario scenario)
    {
        var running = new ToolCallBlock(new ToolCallInfo("tc1", "read", "{\"path\":\"a.cs\"}"));
        var done = new ToolCallBlock(new ToolCallInfo("tc2", "edit", "{\"path\":\"b.cs\"}"));
        done.Complete(new ToolResultBody("patched 3 lines", isError: false, duration: TimeSpan.FromMilliseconds(120)));
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        int h1 = running.Measure(scenario.Cols).MinLines;
        running.Paint(TestRender.Ctx(buffer, scenario.Cols, h1));
        done.Paint(TestRender.Ctx(buffer, 0, h1, scenario.Cols, Math.Max(1, scenario.Rows - h1)));
        return buffer;
    }

    private static ScreenBuffer RenderSidebar(PreviewScenario scenario)
    {
        var state = new SideBarState(
            SessionTitle: "fix parser",
            Model: "kilocode/hy3",
            TokensIn: 1200,
            TokensOut: 300,
            CostUsd: 0.001);
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        SideBarView.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows), state);
        return buffer;
    }

    private static ScreenBuffer RenderScreenshotBaselines(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("fix the parser|");
        var status = new StatusViewModel
        {
            Model = "kilocode/tencent/hy3:free",
            Mode = StatusBarMode.Running,
        };
        status.SetContext(7200, 10_000);
        status.SetUsage(120_000, 45_500, 0.0042m);
        var screen = ChatScreen.Build(composer, status, mascotMode: scenario.MascotMode);
        screen.Timeline.Timeline.DisableEntranceFx();
        var tl = screen.Timeline.Timeline;
        tl.Append(new UserBlock("please fix it"));
        tl.Append(new ToolCallBlock(new ToolCallInfo("tc1", "edit", "{\"path\":\"src/app.cs\"}")));
        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        _ = tl.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(buffer);
        return buffer;
    }

    private static ScreenBuffer RenderCe3ChatScreen(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("fix the bug in |");
        var status = new StatusViewModel
        {
            Model = "kilocode/hy3",
            Mode = StatusBarMode.Running,
        };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);
        var screen = ChatScreen.Build(composer, status, mascotMode: scenario.MascotMode);
        var tl = screen.Timeline.Timeline;
        tl.DisableEntranceFx();
        tl.Append(new UserBlock("please fix the parser"));
        var stream = new StreamingMarkdownBlock();
        stream.Push("Looking **at** it.\n- step one\n");
        tl.Append(stream);
        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        _ = tl.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(buffer);
        return buffer;
    }

    private static ScreenBuffer RenderCe4Repl(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "mock/mock-model" };
        var screen = ChatScreen.Build(composer, status, mascotMode: scenario.MascotMode);
        screen.Timeline.Timeline.DisableEntranceFx();
        var tl = screen.Timeline.Timeline;
        tl.Append(new UserBlock("скажи привет"));
        tl.Append(new AssistantMarkdownBlock("Готово: mock-ответ"));
        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        _ = tl.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(buffer);
        return buffer;
    }

    private static ScreenBuffer RenderOverlay(PreviewScenario scenario)
    {
        if (string.Equals(scenario.OverlayKind, "palette", StringComparison.Ordinal))
        {
            var palette = new CommandPaletteView();
            palette.Show([
                new CommandItem("model", "Переключить модель и провайдера", "long command detail"),
                new CommandItem("agent", "Long English command title that overflows"),
                new CommandItem("quit", "Quit"),
            ]);
            var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
            int w = Math.Clamp(scenario.Cols - 8, 20, 56);
            int h = Math.Min(palette.Results.Count + 5, Math.Max(5, scenario.Rows - 4));
            int x = Math.Max(0, (scenario.Cols - w) / 2);
            int y = Math.Max(0, (scenario.Rows - h) / 3);
            palette.Paint(buffer, new Rect(x, y, w, h));
            return buffer;
        }

        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "mock/mock-model" };
        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: false,
            includeTabStrip: false,
            mascotMode: MascotMode.Off,
            enableEntranceFx: false,
            fixedTick: 0);
        screen.Dialog.ShowPrompt(
            "Подтвердите действие — permission required",
            "Очень длинное сообщение для проверки переноса на узком экране вместе с long-english-word-that-must-not-split.",
            "draft",
            "Применить изменения",
            "Отмена");
        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        screen.SyncOverlays(new Rect(0, 0, scenario.Cols, scenario.Rows));
        var overlayBuffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(overlayBuffer);
        return overlayBuffer;
    }

    private static ScreenBuffer RenderChat(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("fix the parser|");
        var status = new StatusViewModel
        {
            Model = "kilocode/hy3",
            Mode = StatusBarMode.Running,
        };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);

        UiState? projectedState = null;
        if (scenario.ProjectedStatus)
        {
            projectedState = new UiState
            {
                Chat = ChatDomainState.Empty with
                {
                    Status = "running",
                    Provider = "kilocode",
                    Model = "hy3",
                    AgentName = "code",
                    Cost = new CostSnapshot(
                        TokensIn: 12_400,
                        TokensOut: 5_200,
                        CostUsd: 0.0021m,
                        IsCostUnpriced: false,
                        ContextTokens: 4_300,
                        TokensCacheRead: 9_300,
                        TokensCacheWrite: 1_200),
                },
            };
        }

        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: true,
            mascotMode: scenario.MascotMode,
            timeProvider: new ManualTimeProvider());
        screen.Timeline.Timeline.DisableEntranceFx();
        if (scenario.Chrome)
        {
            screen.Composer.ShowChrome = true;
            screen.Status.ShowChrome = true;
            screen.Timeline.Timeline.ShowSeparators = true;
        }

        if (projectedState is not null)
        {
            screen.Status.ProjectedState = projectedState;
            if (screen.Sidebar is not null)
            {
                screen.Sidebar.State = SideBarView.ProjectFromStore(projectedState);
            }
        }

        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        var timeline = screen.Timeline.Timeline;
        timeline.BudgetBytes = Math.Max(timeline.BudgetBytes, 16L << 20);
        for (int i = 0; i < 8; i++)
        {
            timeline.Append(new UserBlock($"user prompt {i} asking for a parser fix in src/app.cs"));
            timeline.Append(new AssistantMarkdownBlock($"## Answer {i}\n- alpha\n- beta\n`code` tail.\n"));
            timeline.Append(new ToolCallBlock(new ToolCallInfo($"tc{i}", "edit", "{\"path\":\"src/app.cs\"}")));
            timeline.Append(new SystemBlock("context compacted"));
        }

        _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        if (scenario.ScrollTop)
        {
            timeline.ScrollToTop();
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        }

        var buffer = TestRender.Buffer(scenario.Cols, scenario.Rows);
        for (int frame = 0; frame < 2; frame++)
        {
            screen.Tree.PaintAll(buffer);
        }

        return buffer;
    }

    internal static void WriteArtifacts(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var manifest = new StringBuilder();
        manifest.Append("name\tcols\trows\tsha256\n");
        foreach (PreviewScenario scenario in Scenarios)
        {
            ScreenBuffer buffer = Render(scenario);
            string svg = GridDump.ToSvg(buffer);
            string txt = ScreenFixtures.GoldenDocument(scenario.Name, buffer)
                + "\n## cells\n"
                + GridDump.Cells(buffer);
            File.WriteAllText(Path.Combine(outDir, scenario.Name + ".svg"), svg);
            File.WriteAllText(Path.Combine(outDir, scenario.Name + ".txt"), txt);
            string hash = Hash(svg + "\n" + txt);
            manifest.Append(CultureInfo.InvariantCulture,
                $"{scenario.Name}\t{scenario.Cols}\t{scenario.Rows}\t{hash}\n");
        }

        File.WriteAllText(Path.Combine(outDir, "manifest.tsv"), manifest.ToString());
    }

    internal static void WriteGallery(string previewRoot)
    {
        string baseDir = Path.Combine(previewRoot, "base");
        string afterDir = Path.Combine(previewRoot, "after");
        Dictionary<string, ManifestRow> baseRows = ReadManifest(Path.Combine(baseDir, "manifest.tsv"));
        Dictionary<string, ManifestRow> afterRows = ReadManifest(Path.Combine(afterDir, "manifest.tsv"));

        var names = baseRows.Keys
            .Union(afterRows.Keys, StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var verdicts = new List<(string Name, string Size, string Verdict)>();
        foreach (string name in names)
        {
            bool hasBase = baseRows.TryGetValue(name, out ManifestRow baseRow);
            bool hasAfter = afterRows.TryGetValue(name, out ManifestRow afterRow);
            string verdict = !hasBase ? "added"
                : !hasAfter ? "removed"
                : string.Equals(baseRow.Sha256, afterRow.Sha256, StringComparison.Ordinal) ? "unchanged"
                : "changed";
            string size = hasAfter
                ? $"{afterRow.Cols}x{afterRow.Rows}"
                : $"{baseRow.Cols}x{baseRow.Rows}";
            verdicts.Add((name, size, verdict));
        }

        var verdictsMd = new StringBuilder();
        verdictsMd.Append("# Screen preview verdicts\n\n");
        verdictsMd.Append("| scenario | size | verdict |\n|---|---|---|\n");
        foreach ((string name, string size, string verdict) in verdicts)
        {
            verdictsMd.Append(CultureInfo.InvariantCulture, $"| {name} | {size} | {verdict} |\n");
        }

        File.WriteAllText(Path.Combine(previewRoot, "verdicts.md"), verdictsMd.ToString());
        File.WriteAllText(Path.Combine(previewRoot, "index.html"), BuildGalleryHtml(verdicts, baseRows, afterRows));
        File.WriteAllText(Path.Combine(previewRoot, "comment.md"), BuildComment(verdicts));
    }

    internal static IReadOnlyList<string> MissingGoldenPreviews(
        IEnumerable<string> changedPaths,
        IEnumerable<string> previewNames)
    {
        var available = new HashSet<string>(previewNames, StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (string raw in changedPaths)
        {
            string path = raw.Trim().Replace('\\', '/');
            if (path.Length == 0)
            {
                continue;
            }

            string fileName = Path.GetFileName(path);
            string? name = null;
            if (fileName.EndsWith(".golden.txt", StringComparison.Ordinal))
            {
                name = fileName[..^".golden.txt".Length];
            }
            else if (fileName.StartsWith("screenshot-baselines.", StringComparison.Ordinal))
            {
                name = "screenshot-baselines";
            }
            else
            {
                int verified = fileName.IndexOf(".verified.", StringComparison.Ordinal);
                if (verified > 0)
                {
                    name = fileName[..verified];
                }
            }

            if (name is null || available.Contains(name))
            {
                continue;
            }

            missing.Add($"{name} ({path})");
        }

        return missing;
    }

    internal static void VerifyGoldenCoverage(string changedGoldensFile, IEnumerable<string> previewNames)
    {
        if (!File.Exists(changedGoldensFile))
        {
            return;
        }

        IReadOnlyList<string> missing = MissingGoldenPreviews(File.ReadAllLines(changedGoldensFile), previewNames);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "changed golden fixtures have no rendered preview entry: "
                + string.Join(", ", missing)
                + ". Add a ScreenPreviewHarness scenario named after each changed golden.");
        }
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static Dictionary<string, ManifestRow> ReadManifest(string path)
    {
        var rows = new Dictionary<string, ManifestRow>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return rows;
        }

        foreach (string line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("name\t", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split('\t');
            if (parts.Length < 4
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cols)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rowsCount))
            {
                continue;
            }

            rows[parts[0]] = new ManifestRow(parts[0], cols, rowsCount, parts[3]);
        }

        return rows;
    }

    private static string BuildGalleryHtml(
        IReadOnlyList<(string Name, string Size, string Verdict)> verdicts,
        Dictionary<string, ManifestRow> baseRows,
        Dictionary<string, ManifestRow> afterRows)
    {
        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <title>Harbor screen preview</title>
              <style>
                body { margin: 0; padding: 16px; background: #0a0e14; color: #e6e6e6; font: 14px/1.4 system-ui, sans-serif; }
                h1 { font-size: 20px; }
                section { margin: 24px 0; padding: 12px; border: 1px solid #1a1f2b; border-radius: 6px; }
                h2 { font-size: 16px; margin: 0 0 8px; }
                .verdict { font-weight: 600; margin-left: 8px; }
                .changed { color: #ffb454; }
                .unchanged { color: #7fd962; }
                .added, .removed { color: #39bae6; }
                .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
                figure { margin: 0; overflow: auto; background: #101018; padding: 8px; }
                figcaption { margin-bottom: 6px; color: #9aa4b2; }
                img { max-width: 100%; height: auto; display: block; }
                a { color: #39bae6; }
              </style>
            </head>
            <body>
            <h1>Harbor screen preview</h1>
            """);

        foreach ((string name, string size, string verdict) in verdicts)
        {
            string encodedName = WebUtility.HtmlEncode(name);
            string encodedSize = WebUtility.HtmlEncode(size);
            string encodedVerdict = WebUtility.HtmlEncode(verdict);
            sb.Append(CultureInfo.InvariantCulture,
                $"<section><h2>{encodedName} <span class='verdict {encodedVerdict}'>{encodedVerdict}</span> <small>({encodedSize})</small></h2><div class='grid'>");
            sb.Append(BuildFigure("base", name, baseRows.ContainsKey(name)));
            sb.Append(BuildFigure("after", name, afterRows.ContainsKey(name)));
            sb.Append("</div></section>\n");
        }

        sb.Append("</body></html>\n");
        return sb.ToString();
    }

    private static string BuildFigure(string side, string name, bool exists)
    {
        string encodedName = WebUtility.HtmlEncode(name);
        if (!exists)
        {
            return $"<figure><figcaption>{side}: not present</figcaption></figure>";
        }

        return $"<figure><figcaption>{side}: <a href='{side}/{encodedName}.svg'>svg</a> · <a href='{side}/{encodedName}.txt'>txt</a></figcaption><img src='{side}/{encodedName}.svg' alt='{side} {encodedName}' /></figure>";
    }

    private static string BuildComment(IReadOnlyList<(string Name, string Size, string Verdict)> verdicts)
    {
        var sb = new StringBuilder();
        sb.Append("## Screen preview\n\n");
        string? runUrl = Environment.GetEnvironmentVariable("HARBOR_PREVIEW_RUN_URL");
        string? artifact = Environment.GetEnvironmentVariable("HARBOR_PREVIEW_ARTIFACT");
        if (!string.IsNullOrWhiteSpace(runUrl))
        {
            sb.Append(CultureInfo.InvariantCulture, $"Run: [workflow run]({runUrl})\n\n");
        }

        if (!string.IsNullOrWhiteSpace(artifact))
        {
            sb.Append(CultureInfo.InvariantCulture, $"Artifact: `{artifact}`\n\n");
        }

        sb.Append("| scenario | size | verdict |\n|---|---|---|\n");
        foreach ((string name, string size, string verdict) in verdicts)
        {
            sb.Append(CultureInfo.InvariantCulture, $"| {name} | {size} | {verdict} |\n");
        }

        return sb.ToString();
    }

    private readonly record struct ManifestRow(string Name, int Cols, int Rows, string Sha256);
}
