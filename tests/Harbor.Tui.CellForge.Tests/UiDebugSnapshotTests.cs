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
              "cellGrid": true,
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
        await Assert.That(line).Contains("\"tree\"");
        await Assert.That(line).Contains("\"cellGrid\"");
        await Assert.That(line).Contains("\"nodePath\"");
        await Assert.That(line).Contains("\"tabs\"");
        await Assert.That(line).Contains("\"clipboard\"");
        await Assert.That(line).Contains("\"settings\"");
        await Assert.That(frames[0].Tree.Kind).IsEqualTo("screen");
        await Assert.That(frames[0].CellGrid!.Count).IsEqualTo(100 * 30);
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
            Grid: true,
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
        await Assert.That(GridText(frames[0])).Contains("скопировано 5");
    }

    [Test]
    public async Task ToastStep_RendersInSameCapturedFrame()
    {
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 32,
            IncludeSidebar: false,
            Grid: true,
            Steps:
            [
                new UiDebugStep("toast", Text: "settings saved", Kind: "success"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Toasts.Active).IsEqualTo(1);
        await Assert.That(GridText(frames[0])).Contains("settings saved");
    }

    [Test]
    public async Task PanelLifecycle_DoesNotAppendTranscriptOrPersistUiNotices()
    {
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 32,
            IncludeSidebar: false,
            Grid: true,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "hello", "u1"),
                        new UiDebugMessage("assistant", "world", "a1"),
                    ]),
                new UiDebugStep("openpanel", Name: "help"),
                new UiDebugStep("closepanel", Name: "help"),
                new UiDebugStep("frame"),
                new UiDebugStep("system", Text: "panel notice"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames[0].Timeline.Count).IsEqualTo(2);
        await Assert.That(frames[0].Timeline.Blocks.Select(b => b.Kind).ToArray())
            .IsEquivalentTo(new[] { "user", "assistant" });
        await Assert.That(GridText(frames[0])).DoesNotContain("panel notice");
        await Assert.That(frames[1].Timeline.Blocks.Any(b => b.Kind == "system")).IsTrue();
    }

    [Test]
    public async Task DialogStep_DefaultIsConfirmWithoutDuplicateOptionRow()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Grid: true,
            Steps:
            [
                new UiDebugStep("openDialog", Title: "Confirm", Message: "Delete the selected session?"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        string art = GridText(frames[0]);
        await Assert.That(art).Contains("Delete the selected session?");
        await Assert.That(art).Contains("[OK]");
        await Assert.That(art).Contains("[Cancel]");
        await Assert.That(art).DoesNotContain("› OK");
        await Assert.That(CountOf(art, "[OK]")).IsEqualTo(1);
    }

    [Test]
    public async Task DialogStep_SelectWithOptionsAndApprovalWithDiffRenderTruthfully()
    {
        var scenario = new UiDebugScenario(
            Cols: 110,
            Rows: 34,
            IncludeSidebar: false,
            Grid: true,
            Steps:
            [
                new UiDebugStep("openDialog", Title: "Pick target", Message: "Choose a branch", Options: ["main", "feature/ui", "release"]),
                new UiDebugStep("frame"),
                new UiDebugStep("closeDialog"),
                new UiDebugStep(
                    "openDialog",
                    Kind: "approval",
                    Tool: "edit",
                    Args: "src/app.cs",
                    Message: "Apply patch?",
                    Output: "--- a/src/app.cs\n+++ b/src/app.cs\n@@ -1 +1 @@\n-old\n+new"),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        string select = GridText(frames[0]);
        await Assert.That(select).Contains("Choose a branch");
        await Assert.That(select).Contains("feature/ui");
        await Assert.That(select).Contains("release");

        string approval = GridText(frames[1]);
        await Assert.That(approval).Contains("permission required");
        await Assert.That(approval).Contains("Allow once");
        await Assert.That(approval).Contains("src/app.cs");
        await Assert.That(approval).Contains("new");
    }

    private static string GridText(UiDebugSnapshot snapshot) =>
        string.Join("\n", snapshot.Grid ?? Array.Empty<string>());

    private static int CountOf(string text, string needle) =>
        text.Split(needle, StringSplitOptions.None).Length - 1;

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
        await Assert.That(snapshot.Status.TokensIn).IsEqualTo(snapshot.Sidebar.TokensIn);
        await Assert.That(snapshot.Status.TokensOut).IsEqualTo(snapshot.Sidebar.TokensOut);
        await Assert.That(snapshot.Status.CachePercent).IsEqualTo(snapshot.Sidebar.CacheHitPercent);
        await Assert.That(snapshot.Status.CostUsd).IsEqualTo(snapshot.Sidebar.CostUsd);

        UiDebugSidebarSection tokens = snapshot.Sidebar.Sections
            .Single(section => section.Title == "TOKENS & CACHE");
        await Assert.That(tokens.Lines.Any(line => line.Contains("↑") && line.Contains("↓"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("$0.0021"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("cache 41%"))).IsTrue();
        await Assert.That(tokens.Lines.Any(line => line.Contains("ctx 43%"))).IsTrue();
        await Assert.That(snapshot.Sidebar.TokensIn).IsEqualTo(12400);
        await Assert.That(snapshot.Sidebar.CostUsd).IsEqualTo(0.0021);
        await Assert.That(snapshot.Sidebar.CacheHitPercent).IsEqualTo(41);
        await Assert.That(snapshot.Sidebar.ContextPercent).IsEqualTo(43);
        await Assert.That(snapshot.Sidebar.ContextWindow).IsEqualTo(10000);
        UiDebugTokensCache breakdown = snapshot.Sidebar.TokensCache!;
        await Assert.That(breakdown.Present).IsTrue();
        await Assert.That(breakdown.TokensLine).IsNotNull();
        await Assert.That(breakdown.PromptTokens).IsEqualTo(12400 + 9300 + 1200);
        await Assert.That(breakdown.CacheHitPercent).IsEqualTo(41);
        await Assert.That(breakdown.CostUsd).IsEqualTo(0.0021);
    }


    [Test]
    public async Task CachedStepFinish_FooterAndSidebarContextAgree()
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
                new UiDebugStep(
                    "stepFinish",
                    InputTokens: 4300,
                    OutputTokens: 120,
                    CacheRead: 4100,
                    CacheWrite: 900),
                new UiDebugStep("stats", InputTokens: 12400, OutputTokens: 5200, CostUsd: 0.0042, CacheRead: 9300, CacheWrite: 1200),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot snapshot = frames[0];
        await Assert.That(snapshot.Status.ContextPercent).IsEqualTo(93);
        await Assert.That(snapshot.Sidebar.ContextPercent).IsEqualTo(93);
        string[] statusTexts = snapshot.Status.Segments.Select(s => s.Text).ToArray();
        await Assert.That(statusTexts.Any(text => text.Contains("ctx 93%"))).IsTrue();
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
}

internal static class ChatScreenIds
{
    public const string Timeline = "chat.timeline";
    public const string Status = "chat.status";
}
