using Harbor.Tui.CellForge.UiDebug;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Headless UI debug snapshot driver: scripted scenarios run the real
///     ChatScreen/LayoutTree/ScreenSession/ChatScreenBridge/UiStore pipeline
///     and expose JSONL snapshots agents can assert against.
/// </summary>
// Rendering reads process-wide theme/motion state; stay alone like UiGlowupTests.
[NotInParallel]
public sealed class UiDebugSnapshotTests
{
    private static IReadOnlyList<UiDebugSnapshot> Run(UiDebugScenario scenario)
    {
        using var session = new UiDebugSession(scenario);
        var result = session.Run();
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }

        return result.Value;
    }

    [Test]
    public async Task ScenarioParser_AndJsonWriter_ProduceFramesAndJsonl()
    {
        const string json = """
            {
              "name": "parse",
              "cols": 100,
              "rows": 30,
              "grid": true,
              "sidebar": false,
              "steps": [
                { "op": "frame" },
                { "op": "text", "text": "hello" },
                { "op": "frame" }
              ]
            }
            """;
        var parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        using var session = new UiDebugSession(parsed.Value);
        var result = session.Run();
        await Assert.That(result.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = result.Value;

        await Assert.That(frames.Count).IsEqualTo(2);
        await Assert.That(frames[0].Frame).IsEqualTo(1);
        await Assert.That(frames[0].Cols).IsEqualTo(100);
        await Assert.That(frames[0].Rows).IsEqualTo(30);
        await Assert.That(frames[0].Composer.Text).IsEqualTo(string.Empty);
        await Assert.That(frames[1].Composer.Text).IsEqualTo("hello");
        await Assert.That(frames[0].Grid).IsNotNull();
        await Assert.That(frames[0].Grid!.Count).IsEqualTo(30);
        await Assert.That(frames[0].Panels.Any(p => p.Id == ChatScreenIds.Timeline && p.Visible)).IsTrue();
        await Assert.That(frames[0].Panels.Any(p => p.Id == ChatScreenIds.Status && p.Visible)).IsTrue();

        string line = UiDebugSnapshotJson.Serialize(frames[1]);
        await Assert.That(line).Contains("\"frame\":2");
        await Assert.That(line).Contains("\"text\":\"hello\"");
        await Assert.That(line).Contains("\"panels\"");
        await Assert.That(line).Contains("\"timeline\"");
        await Assert.That(line).Contains("\"grid\"");
        await Assert.That(line).DoesNotContain("\n");
    }

    [Test]
    public async Task InvalidScenario_FailsWithReadableError()
    {
        var parsed = UiDebugScenarioParser.Parse("{\"steps\":[{\"op\":\"frame\"}], \"cols\": 0}");
        await Assert.That(parsed.IsFailure).IsTrue();
        await Assert.That(parsed.Error).Contains("cols and rows");
    }

    [Test]
    public async Task CollapseExpand_ChangesBlockHeightAndHitRegion()
    {
        string longAnswer = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"detail line {i}"));
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 36,
            Chrome: true,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "please inspect", "u1"),
                        new UiDebugMessage("assistant", longAnswer, "a1"),
                    ]),
                new UiDebugStep("frame"),
                new UiDebugStep("expandAll"),
                new UiDebugStep("frame"),
                new UiDebugStep("collapseAll"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames.Count).IsEqualTo(3);
        UiDebugTimelineBlock collapsed = frames[0].Timeline.Blocks.Single(b => b.Kind == "assistant");
        UiDebugTimelineBlock expanded = frames[1].Timeline.Blocks.Single(b => b.Kind == "assistant");
        UiDebugTimelineBlock recollapsed = frames[2].Timeline.Blocks.Single(b => b.Kind == "assistant");

        await Assert.That(collapsed.Expanded).IsFalse();
        await Assert.That(collapsed.HasCollapsibleContent).IsTrue();
        await Assert.That(collapsed.Visible).IsTrue();
        await Assert.That(collapsed.HeaderHit).IsNotNull();
        await Assert.That(expanded.Expanded).IsTrue();
        await Assert.That(expanded.Height).IsGreaterThan(collapsed.Height);
        await Assert.That(recollapsed.Expanded).IsFalse();
        await Assert.That(recollapsed.Height).IsEqualTo(collapsed.Height);
    }

    [Test]
    public async Task CopyToast_ExpiresAfter240Ticks()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("copy", Text: "hello"),
                new UiDebugStep("frame"),
                new UiDebugStep("toastTick", Count: 239),
                new UiDebugStep("frame"),
                new UiDebugStep("toastTick", Count: 1),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Toasts.Active).IsEqualTo(1);
        await Assert.That(frames[0].Toasts.Visible).IsTrue();
        await Assert.That(frames[0].Toasts.Items[0].Message).Contains("скопировано 5");
        await Assert.That(frames[1].Toasts.Active).IsEqualTo(1);
        await Assert.That(frames[2].Toasts.Active).IsEqualTo(0);
        await Assert.That(frames[2].Toasts.Visible).IsFalse();
    }

    [Test]
    public async Task ModalDialog_BlocksKeysUntilDismissed()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("openDialog", Title: "Confirm", Message: "Delete?"),
                new UiDebugStep("frame"),
                new UiDebugStep("key", Key: "x"),
                new UiDebugStep("frame"),
                new UiDebugStep("key", Key: "escape"),
                new UiDebugStep("frame"),
                new UiDebugStep("text", Text: "ok"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Overlays.HasModalBarrier).IsTrue();
        await Assert.That(frames[0].Overlays.TopModal).IsEqualTo("dialog");
        await Assert.That(frames[0].Overlays.Layers.Any(l => l.Id == "dialog" && l.IsModal)).IsTrue();
        await Assert.That(frames[1].Composer.Text).IsEqualTo(string.Empty);
        await Assert.That(frames[2].Overlays.HasModalBarrier).IsFalse();
        await Assert.That(frames[2].Overlays.TopModal).IsNull();
        await Assert.That(frames[3].Composer.Text).IsEqualTo("ok");
    }

    [Test]
    public async Task HistoryReplay_IsIdempotentAcrossReconnect()
    {
        UiDebugMessage[] history =
        [
            new UiDebugMessage("user", "hello", "u1"),
            new UiDebugMessage("assistant", "hi there", "a1"),
        ];
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("history", Messages: history),
                new UiDebugStep("frame"),
                new UiDebugStep("history", Messages: history),
                new UiDebugStep("reconnect", Messages: history),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Timeline.Count).IsEqualTo(2);
        await Assert.That(frames[1].Timeline.Count).IsEqualTo(2);
        string[] kinds = frames[1].Timeline.Blocks.Select(b => b.Kind).ToArray();
        await Assert.That(kinds).IsEquivalentTo(new[] { "user", "assistant" });
    }

    [Test]
    public async Task Resize_ReflowsLayoutAndCollapsesSidebar()
    {
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            Steps:
            [
                new UiDebugStep("frame"),
                new UiDebugStep("resize", Cols: 80, Rows: 24),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Sidebar.Present).IsTrue();
        await Assert.That(frames[0].Sidebar.Visible).IsTrue();
        await Assert.That(frames[0].Sidebar.Rect.Width).IsEqualTo(42);
        await Assert.That(frames[1].Cols).IsEqualTo(80);
        await Assert.That(frames[1].Rows).IsEqualTo(24);
        await Assert.That(frames[1].Sidebar.Visible).IsFalse();
        UiDebugPanel timeline = frames[1].Panels.Single(p => p.Id == ChatScreenIds.Timeline);
        await Assert.That(timeline.Rect.Width).IsEqualTo(80);
        await Assert.That(frames[1].Damage.Path).IsEqualTo("full-scan");
    }

    [Test]
    public async Task FooterAndSidebar_SyncTokensCacheCostAndContext()
    {
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    ContextWindow: 10000,
                    Messages:
                    [
                        new UiDebugMessage("user", "hello", "u1"),
                        new UiDebugMessage("assistant", "ok", "a1"),
                    ]),
                new UiDebugStep("stepFinish", InputTokens: 4300, OutputTokens: 100),
                new UiDebugStep(
                    "stats",
                    InputTokens: 12400,
                    OutputTokens: 5200,
                    CostUsd: 0.0021,
                    CacheRead: 9300,
                    CacheWrite: 1200),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot snapshot = frames[0];
        string[] statusTexts = snapshot.Status.Segments.Select(s => s.Text).ToArray();
        await Assert.That(statusTexts.Any(text => text.Contains("ctx 43%"))).IsTrue();
        await Assert.That(statusTexts.Any(text => text.Contains("cache 41%"))).IsTrue();
        await Assert.That(statusTexts.Any(text => text.Contains("$0.0021"))).IsTrue();
        await Assert.That(statusTexts.Any(text => text.Contains("4.3K↑ 5.2K↓"))).IsTrue();

        UiDebugSidebarSection tokens = snapshot.Sidebar.Sections
            .Single(section => section.Title == "TOKENS & CACHE");
        await Assert.That(tokens.Lines.Any(line => line.Contains("12.4k↑ 5.2k↓"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("$0.0021"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("cache 41%"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("ctx 100%"))).IsTrue();
        await Assert.That(snapshot.Sidebar.TokensIn).IsEqualTo(12400);
        await Assert.That(snapshot.Sidebar.CostUsd).IsEqualTo(0.0021);
        await Assert.That(snapshot.Sidebar.CacheHitPercent).IsEqualTo(41);
        await Assert.That(snapshot.Sidebar.ContextPercent).IsEqualTo(100);
        await Assert.That(snapshot.Sidebar.ContextWindow).IsEqualTo(10000);
    }

    [Test]
    public async Task Scroll_UpdatesTimelineOffsetAndScrollbarState()
    {
        string longAnswer = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"row {i} long enough to wrap at narrow widths"));
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 24,
            Chrome: true,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "long answer", "u1"),
                        new UiDebugMessage("assistant", longAnswer, "a1"),
                    ]),
                new UiDebugStep("expandAll"),
                new UiDebugStep("frame"),
                new UiDebugStep("scroll", Delta: 10),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugScroll before = frames[0].Timeline.Scroll;
        UiDebugScroll after = frames[1].Timeline.Scroll;
        await Assert.That(before.TotalHeight).IsGreaterThan(before.ViewportHeight);
        await Assert.That(before.ScrollbarVisible).IsTrue();
        await Assert.That(before.FollowTail).IsTrue();
        await Assert.That(after.FollowTail).IsFalse();
        await Assert.That(after.ScrollY).IsLessThan(before.ScrollY);
    }

    [Test]
    public async Task ThemeAndReducedMotion_ChangeSnapshotState()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            Theme: "harbor-dark",
            ReducedMotion: false,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("frame"),
                new UiDebugStep("theme", Theme: "harbor-light"),
                new UiDebugStep("reducedMotion", Value: true),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Theme).IsEqualTo("harbor-dark");
        await Assert.That(frames[0].ReducedMotion).IsFalse();
        await Assert.That(frames[1].Theme).IsEqualTo("harbor-light");
        await Assert.That(frames[1].ReducedMotion).IsTrue();
    }

    [Test]
    public async Task DebugTree_IsTheCanonicalFullTreeAndMatchesTheRenderedCellBuffer()
    {
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: true,
            Grid: true,
            CellGrid: true,
            Steps:
            [
                new UiDebugStep("openTab", Id: "tab-1", Title: "alpha", Active: true),
                new UiDebugStep("openTab", Id: "tab-2", Title: "beta", Active: false),
                new UiDebugStep(
                    "history",
                    ContextWindow: 10000,
                    Messages:
                    [
                        new UiDebugMessage("user", "please inspect the tree", "u1"),
                        new UiDebugMessage("assistant", "the tree matches the buffer", "a1"),
                    ]),
                new UiDebugStep("stepFinish", InputTokens: 4300, OutputTokens: 100),
                new UiDebugStep("stats", InputTokens: 12400, OutputTokens: 5200, CostUsd: 0.0021, CacheRead: 9300, CacheWrite: 1200),
                new UiDebugStep("toolStart", Id: "tc1", Tool: "edit", Args: "{\"path\":\"src/app.cs\"}"),
                new UiDebugStep("toolEnd", Id: "tc1", Output: "patched 3 lines"),
                new UiDebugStep("approval", Tool: "bash", Detail: "rm -rf /"),
                new UiDebugStep("frame"),
                new UiDebugStep("copy", Text: "hello"),
                new UiDebugStep("frame"),
                new UiDebugStep("openDialog", Kind: "prompt", Title: "Confirm", Message: "Delete?", Args: "draft"),
                new UiDebugStep("frame"),
                new UiDebugStep("key", Key: "escape"),
                new UiDebugStep("palette", Options: ["alpha", "beta"]),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames.Count).IsEqualTo(4);

        UiDebugSnapshot first = frames[0];
        await Assert.That(first.Tree.Kind).IsEqualTo("screen");
        await Assert.That(first.Tree.Path).IsEqualTo("/");
        await Assert.That(first.Tree.Children.Any(n => n.Kind == "panel" && n.Role == "timeline")).IsTrue();
        await Assert.That(first.Tree.Children.Any(n => n.Kind == "panel" && n.Role == "composer")).IsTrue();
        await Assert.That(first.Tree.Children.Any(n => n.Kind == "panel" && n.Role == "status")).IsTrue();
        await Assert.That(first.Tree.Children.Any(n => n.Kind == "panel" && n.Role == "sidebar")).IsTrue();
        await Assert.That(first.Tree.Children.Any(n => n.Kind == "panel" && n.Role == "tabs")).IsTrue();

        IReadOnlyList<UiDebugNode> all = Flatten(first.Tree);
        string[] kinds = all.Select(n => n.Kind).Distinct().ToArray();
        await Assert.That(kinds.Any(k => k == "panel")).IsTrue();
        await Assert.That(kinds.Any(k => k == "row")).IsTrue();
        await Assert.That(kinds.Any(k => k == "span")).IsTrue();
        await Assert.That(kinds.Any(k => k == "tab")).IsTrue();
        await Assert.That(kinds.Any(k => k == "segment")).IsTrue();
        await Assert.That(kinds.Any(k => k == "sidebar-section")).IsTrue();
        await Assert.That(kinds.Any(k => k == "card")).IsTrue();
        await Assert.That(kinds.Any(k => k == "caret")).IsTrue();

        AssertTreeInvariants(first);
        await Assert.That(frames[1].Tree.Children.Any(n => n.Kind == "toast-overlay" && n.Children.Any(c => c.Kind == "toast"))).IsTrue();
        await Assert.That(frames[2].Tree.Children.Any(n => n.Kind == "dialog" && n.Children.Any(c => c.Kind == "button"))).IsTrue();
        AssertTreeInvariants(frames[2]);
        await Assert.That(frames[3].Tree.Children.Any(n => n.Kind == "palette")).IsTrue();
        AssertTreeInvariants(frames[3]);
    }

    [Test]
    public async Task TreeNodes_CarryStablePathsFocusZOrderClippingAndDamage()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("frame"),
                new UiDebugStep("openDialog", Kind: "alert", Title: "Hi", Message: "There"),
                new UiDebugStep("frame"),
                new UiDebugStep("key", Key: "escape"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot modal = frames[1];
        UiDebugNode dialog = modal.Tree.Children.Single(n => n.Kind == "dialog");
        await Assert.That(dialog.Modal).IsTrue();
        await Assert.That(dialog.Opaque).IsTrue();
        await Assert.That(dialog.ZOrder).IsGreaterThanOrEqualTo(1000);
        await Assert.That(dialog.Rect.Width).IsGreaterThan(0);
        await Assert.That(dialog.Damaged).IsTrue();
        await Assert.That(dialog.HitRegion).IsNull();
        await Assert.That(modal.Overlays.HasModalBarrier).IsTrue();

        UiDebugNode panel = modal.Tree.Children.First(n => n.Kind == "panel");
        await Assert.That(panel.ZOrder).IsGreaterThanOrEqualTo(0);
        await Assert.That(panel.ClipRect).IsNotNull();
        await Assert.That(frames[2].Overlays.HasModalBarrier).IsFalse();
        AssertTreeInvariants(frames[1]);
    }

    [Test]
    public async Task ScenarioDsl_OpensTabsPaletteAndDialogKinds()
    {
        const string json = """
            {
              "name": "dsl",
              "cols": 120,
              "rows": 36,
              "cellGrid": true,
              "steps": [
                { "op": "openTab", "id": "s1", "title": "one", "active": true },
                { "op": "openTab", "id": "s2", "title": "two", "active": false },
                { "op": "openPalette", "options": ["switch", "quit"] },
                { "op": "frame" },
                { "op": "closePalette" },
                { "op": "openDialog", "kind": "select", "title": "Pick", "message": "Choose", "options": ["a", "b"] },
                { "op": "frame" },
                { "op": "closeDialog" },
                { "op": "openDialog", "kind": "approval", "tool": "bash", "message": "run?", "output": "+added" },
                { "op": "frame" }
              ]
            }
            """;
        var parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = Run(parsed.Value);
        await Assert.That(frames.Count).IsEqualTo(3);
        await Assert.That(frames[0].Tree.Children.Any(n => n.Kind == "palette")).IsTrue();
        await Assert.That(frames[1].Tree.Children.Any(n => n.Kind == "dialog" && n.Role == "Select")).IsTrue();
        await Assert.That(frames[2].Tree.Children.Any(n => n.Kind == "dialog" && n.Role == "Approval")).IsTrue();
        AssertTreeInvariants(frames[0]);
        AssertTreeInvariants(frames[1]);
        AssertTreeInvariants(frames[2]);
    }

    private static List<UiDebugNode> Flatten(UiDebugNode root)
    {
        var result = new List<UiDebugNode>();
        void Visit(UiDebugNode node)
        {
            result.Add(node);
            foreach (UiDebugNode child in node.Children)
            {
                Visit(child);
            }
        }

        Visit(root);
        return result;
    }

    private static void AssertTreeInvariants(UiDebugSnapshot snapshot)
    {
        IReadOnlyList<UiDebugNode> all = Flatten(snapshot.Tree);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (UiDebugNode node in all)
        {
            if (!paths.Add(node.Path))
            {
                throw new InvalidOperationException("duplicate node path: " + node.Path);
            }

            if (!node.Path.StartsWith("/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("node path must be absolute: " + node.Path);
            }

            if (node.Rect.X < 0 || node.Rect.Y < 0
                || node.Rect.X + node.Rect.Width > snapshot.Cols
                || node.Rect.Y + node.Rect.Height > snapshot.Rows)
            {
                throw new InvalidOperationException("node rect escapes viewport: " + node.Path + " " + node.Rect);
            }

            if (node.ClipRect is { } clip
                && (node.Rect.X < clip.X || node.Rect.Y < clip.Y
                    || node.Rect.X + node.Rect.Width > clip.X + clip.Width
                    || node.Rect.Y + node.Rect.Height > clip.Y + clip.Height))
            {
                throw new InvalidOperationException("node rect escapes its clip: " + node.Path);
            }

            if (node.Text is { } text && snapshot.CellGrid is not null)
            {
                string actual = CellGridText(snapshot.CellGrid, node.Rect);
                if (!string.Equals(text, actual, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "node text drifted from the rendered buffer at " + node.Path + ": '"
                        + text + "' != '" + actual + "'");
                }
            }
        }

        if (snapshot.CellGrid is { } cellGrid)
        {
            if (cellGrid.Count != snapshot.Cols * snapshot.Rows)
            {
                throw new InvalidOperationException("cell grid size mismatch");
            }

            var byPath = all.ToDictionary(n => n.Path, StringComparer.Ordinal);
            foreach (UiDebugCell cell in cellGrid)
            {
                if (!byPath.TryGetValue(cell.NodePath, out UiDebugNode? owner))
                {
                    throw new InvalidOperationException("cell owner path is not in the tree: " + cell.NodePath);
                }

                if (!owner.Rect.Contains(cell.X, cell.Y))
                {
                    throw new InvalidOperationException("cell owner does not cover the cell: " + cell.NodePath);
                }
            }
        }
    }

    private static string CellGridText(IReadOnlyList<UiDebugCell> cells, UiDebugRect rect)
    {
        var map = new Dictionary<(int X, int Y), UiDebugCell>(cells.Count);
        foreach (UiDebugCell cell in cells)
        {
            map[(cell.X, cell.Y)] = cell;
        }

        var builder = new System.Text.StringBuilder();
        for (int y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            if (y > rect.Y)
            {
                builder.Append('\n');
            }

            for (int x = rect.X; x < rect.X + rect.Width; x++)
            {
                if (map.TryGetValue((x, y), out UiDebugCell? cell) && cell.Width != 0)
                {
                    builder.Append(cell.Rune);
                }
            }
        }

        return builder.ToString().TrimEnd();
    }
}

internal static class ChatScreenIds
{
    public const string Timeline = "chat.timeline";
    public const string Status = "chat.status";
}
