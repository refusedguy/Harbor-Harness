using System.Collections.Immutable;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using RgbColor = Harbor.Ui.Framework.Projection.RgbColor;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Wave 7 UI glow-up contracts: built-in theme contrast, terminal colour
/// fallbacks, reduced motion, focus pause, rich status/sidebar rows and
/// composer/markdown polish.
/// </summary>
// #58: serialized vs theme tests — rendering reads global TerminalColorPalette,
// and the motion/colour tests mutate process-wide overrides. Bare
// [NotInParallel] keeps these tests completely alone.
[NotInParallel]
public class UiGlowupTests
{
    [After(Test)]
    public void RestoreRenderGlobals()
    {
        ChatPalette.UnpinFrame();
        MotionPreference.SetOverrideForTests(null);
        MascotModeEnv.SetOverrideForTests(null);
        TerminalColorPalette.SetColorMode(ColorOutputMode.TrueColor);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    // ── Accessibility: built-in themes clear WCAG AA ─────────────────────

    [Test]
    public async Task BuiltInThemes_TextAndMuted_ClearAa_OnEverySurface()
    {
        foreach (HarborTheme theme in HarborTheme.BuiltIn)
        {
            RgbColor[] surfaces = [theme.Background, theme.Panel, theme.Surface, theme.Surface2];
            foreach (RgbColor surface in surfaces)
            {
                double text = Accessibility.ContrastRatio(theme.Text, surface);
                double muted = Accessibility.ContrastRatio(theme.Muted, surface);
                await Assert.That(text).IsGreaterThanOrEqualTo(Accessibility.TextAaRatio)
                    .Because($"{theme.Name} text on {surface} = {text:F2}");
                await Assert.That(muted).IsGreaterThanOrEqualTo(Accessibility.TextAaRatio)
                    .Because($"{theme.Name} muted on {surface} = {muted:F2}");
            }

            (RgbColor Color, string Name)[] roles =
            [
                (theme.Accent, "accent"),
                (theme.Success, "success"),
                (theme.Warning, "warning"),
                (theme.Error, "error"),
                (theme.Tool, "tool"),
                (theme.System, "system"),
            ];
            foreach ((RgbColor color, string name) in roles)
            {
                foreach (RgbColor surface in surfaces)
                {
                    double ratio = Accessibility.ContrastRatio(color, surface);
                    await Assert.That(ratio).IsGreaterThanOrEqualTo(Accessibility.LargeTextAaRatio)
                        .Because($"{theme.Name} {name} on {surface} = {ratio:F2}");
                }
            }
        }
    }

    [Test]
    public async Task LightTheme_SecondaryStyles_UseExplicitMutedColor_AndClearAa()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborLight);
        ChatPalette.UnpinFrame();

        await Assert.That(ChatPalette.Dim.Fg).IsEqualTo(ChatPalette.Muted);
        await Assert.That(ChatPalette.Dim.Attrs).IsEqualTo(StyleAttr.None);
        await Assert.That(ChatPalette.System.Fg).IsEqualTo(ChatPalette.Muted);
        await Assert.That(ChatPalette.System.Attrs).IsEqualTo(StyleAttr.Italic);
        await Assert.That(ChatPalette.UserText.Fg.IsDefault).IsFalse();
        await Assert.That(ChatPalette.UserText.Attrs).IsEqualTo(StyleAttr.Bold);
        await Assert.That(ChatPalette.BodyText.Fg).IsEqualTo(ChatPalette.Text);

        RgbColor[] surfaces =
        [
            HarborTheme.HarborLight.Background,
            HarborTheme.HarborLight.Panel,
            HarborTheme.HarborLight.Surface,
            HarborTheme.HarborLight.Surface2,
        ];
        foreach (RgbColor surface in surfaces)
        {
            double ratio = Accessibility.ContrastRatio(HarborTheme.HarborLight.Muted, surface);
            await Assert.That(ratio).IsGreaterThanOrEqualTo(Accessibility.TextAaRatio)
                .Because($"harbor-light secondary text on {surface} = {ratio:F2}");
        }
    }

    // ── 256 / 16 / NO_COLOR palette projections ───────────────────────────

    [Test]
    public async Task PaletteProjection_FollowsColorMode_WithThemeDerivedFallbacks()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
        ChatPalette.UnpinFrame();

        TerminalColorPalette.SetColorMode(ColorOutputMode.Colors256);
        await Assert.That(ChatPalette.Accent)
            .IsEqualTo(TerminalColorOutput.Project(HarborTheme.HarborDark.Accent, ColorOutputMode.Colors256));
        await Assert.That(ChatPalette.Accent.IsRgb).IsFalse();

        TerminalColorPalette.SetColorMode(ColorOutputMode.Colors16);
        await Assert.That(ChatPalette.Border)
            .IsEqualTo(TerminalColorOutput.Project(HarborTheme.HarborDark.Border, ColorOutputMode.Colors16));
        await Assert.That(ChatPalette.Border.Index < 16).IsTrue();

        TerminalColorPalette.SetColorMode(ColorOutputMode.NoColor);
        await Assert.That(ChatPalette.Text.IsDefault).IsTrue();
        await Assert.That(ChatPalette.Accent.IsDefault).IsTrue();
        await Assert.That(GenericPalette.Accent.IsDefault).IsTrue();
        await Assert.That(GenericPalette.Border.IsDefault).IsTrue();
    }

    [Test]
    public async Task RendererSystemTheme_MapsDepthAndNoColor_ToColorOutputMode()
    {
        var trueColor = new SystemThemeProfile(TerminalColorDepth.TrueColor, TerminalBackground.Unknown, ColorsDisabled: false);
        var colors256 = new SystemThemeProfile(TerminalColorDepth.Colors256, TerminalBackground.Dark, ColorsDisabled: false);
        var standard = new SystemThemeProfile(TerminalColorDepth.Standard, TerminalBackground.Dark, ColorsDisabled: false);
        var noColor = new SystemThemeProfile(TerminalColorDepth.TrueColor, TerminalBackground.Dark, ColorsDisabled: true);

        await Assert.That(CellForgePalette.ToColorOutputMode(trueColor)).IsEqualTo(ColorOutputMode.TrueColor);
        await Assert.That(CellForgePalette.ToColorOutputMode(colors256)).IsEqualTo(ColorOutputMode.Colors256);
        await Assert.That(CellForgePalette.ToColorOutputMode(standard)).IsEqualTo(ColorOutputMode.Colors16);
        await Assert.That(CellForgePalette.ToColorOutputMode(noColor)).IsEqualTo(ColorOutputMode.NoColor);
    }

    // ── Motion: reduced motion + focus pause ───────────────────────────────

    [Test]
    public async Task MotionPreference_ParsesReducedMotionEnvironmentValues()
    {
        await Assert.That(MotionPreference.IsEnabled("1")).IsTrue();
        await Assert.That(MotionPreference.IsEnabled(" true ")).IsTrue();
        await Assert.That(MotionPreference.IsEnabled(null)).IsFalse();
        await Assert.That(MotionPreference.IsEnabled(string.Empty)).IsFalse();
        await Assert.That(MotionPreference.IsEnabled("0")).IsFalse();
        await Assert.That(MotionPreference.IsEnabled("false")).IsFalse();
        await Assert.That(MotionPreference.IsEnabled("off")).IsFalse();
    }

    [Test]
    public async Task ReducedMotion_DisablesTimelineEntrance_AndSettlesIdentically()
    {
        MotionPreference.SetOverrideForTests(true);
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);

        var timeline = new VirtualizedChatTimeline();
        timeline.EnableEntranceFx();
        timeline.Append(new UserBlock("hello"));
        timeline.Append(new AssistantMarkdownBlock("answer"));

        await Assert.That(timeline.HasActiveAnimation).IsFalse();
        await Assert.That(timeline.EntranceTrackedCountForTests).IsEqualTo(0);

        var composer = new ComposerController();
        composer.Buffer.InsertText("fix it");
        var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Running };
        status.SetContext(4300, 10_000);
        var screen = ChatScreen.Build(composer, status, includeSidebar: false, enableEntranceFx: true, fixedTick: 0);
        screen.Composer.ShowChrome = true;
        screen.Composer.ShowFeedback = true;
        screen.Composer.NowMs = 0;
        screen.Status.ShowChrome = true;
        screen.Status.NowMs = 0;
        screen.Tree.Solve(80, 12);
        screen.Tree.PaintAll(TestRender.Buffer(80, 12));
        screen.Tree.PaintAll(TestRender.Buffer(80, 12));

        await Assert.That(screen.Composer.IsAnimating).IsFalse();
        await Assert.That(screen.Status.IsAnimating).IsFalse();
        await Assert.That(screen.Status.WantsIdleMicroMotion).IsFalse();

        screen.Timeline.Timeline.Append(new UserBlock("x"));
        var buffer = TestRender.Buffer(80, 12);
        screen.Tree.PaintAll(buffer);
        string first = TestRender.Art(buffer);
        screen.Tree.PaintAll(buffer);
        string second = TestRender.Art(buffer);
        await Assert.That(second).IsEqualTo(first);
    }

    [Test]
    public async Task FocusLoss_PausesComposerTypingAndStatusIdleMotion()
    {
        MotionPreference.SetOverrideForTests(false);
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);

        var composer = new ComposerController();
        composer.Buffer.InsertText("a");
        var composerPanel = new ComposerPanel("c", composer, 10, 4)
        {
            ShowChrome = true,
            ShowFeedback = true,
            WindowFocused = true,
            NowMs = 0,
        };
        composerPanel.Rect = new Rect(0, 0, 40, 4);
        var buffer = TestRender.Buffer(40, 4);
        composerPanel.Paint(buffer);
        composer.RestoreToComposer("b");
        composerPanel.NowMs = 100;
        composerPanel.Paint(buffer);
        await Assert.That(composerPanel.IsAnimating).IsTrue();

        composerPanel.WindowFocused = false;
        composerPanel.Paint(buffer);
        await Assert.That(composerPanel.IsAnimating).IsFalse();

        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var statusPanel = new StatusPanel("s", status, 10, 1)
        {
            ShowChrome = true,
            WindowFocused = true,
            NowMs = 0,
            FixedTick = 0,
        };
        statusPanel.Rect = new Rect(0, 0, 100, 1);
        var statusBuffer = TestRender.Buffer(100, 1);
        statusPanel.Paint(statusBuffer);
        status.Mode = StatusBarMode.Running;
        statusPanel.Paint(statusBuffer);
        await Assert.That(statusPanel.IsAnimating).IsTrue();

        statusPanel.WindowFocused = false;
        statusPanel.Paint(statusBuffer);
        await Assert.That(statusPanel.IsAnimating).IsFalse();
        await Assert.That(statusPanel.WantsIdleMicroMotion).IsFalse();
    }

    // ── Status bar: compact elapsed, ctx%, model ellipsis ──────────────────

    [Test]
    public async Task StatusProjector_FormatsWholeSecondElapsed_AndContextPercent()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Status = "running",
                Provider = "prov",
                Model = "m",
                AgentName = "code",
                Cost = new CostSnapshot(1500, 300, 0.0042m),
            },
        };
        var ws = new StatusSeg[StatusProjectorPanel.MaxSegments];
        int n = StatusProjectorPanel.BuildSegments(
            state, ws, elapsed: TimeSpan.FromSeconds(13), contextUsed: 4300, contextWindow: 10_000);
        var cells = new string[n];
        for (int i = 0; i < n; i++)
        {
            cells[i] = ws[i].Text;
        }

        string row = string.Join(" | ", cells);
        await Assert.That(row).Contains("13s");
        await Assert.That(row).Contains("ctx 43%");
        await Assert.That(StatusProjectorPanel.FormatElapsed(TimeSpan.FromSeconds(1.5))).IsEqualTo("1.5s");
        await Assert.That(StatusProjectorPanel.FormatElapsed(TimeSpan.FromTicks(5))).IsEqualTo(string.Empty);

        int defaults = StatusProjectorPanel.BuildSegments(state, ws);
        var defaultCells = new string[defaults];
        for (int i = 0; i < defaults; i++)
        {
            defaultCells[i] = ws[i].Text;
        }

        string defaultRow = string.Join(" | ", defaultCells);
        await Assert.That(defaultRow).DoesNotContain("ctx ");
        await Assert.That(defaultRow).DoesNotContain("13s");
    }

    [Test]
    public async Task StatusPanel_LegacyPath_ShowsStateElapsedAndCtxPercent()
    {
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Running };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);
        status.SetCache(paidInputTokens: 700, cacheReadTokens: 9_300, cacheWriteTokens: 1_200);
        var panel = new StatusPanel("s", status, 10, 1)
        {
            ShowChrome = true,
            NowMs = 0,
            FixedTick = 0,
        };
        panel.Rect = new Rect(0, 0, 100, 1);
        var buffer = TestRender.Buffer(100, 1);

        panel.Paint(buffer);
        panel.NowMs = 13_000;
        panel.Paint(buffer);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("running");
        await Assert.That(art).Contains("13s");
        await Assert.That(art).Contains("ctx 43%");
    }

    [Test]
    public async Task StatusPanel_LongModel_TruncatesWithEllipsis()
    {
        var status = new StatusViewModel
        {
            Model = "deepseek/deepseek-v4.1-flash-1214",
            Mode = StatusBarMode.Running,
        };
        var panel = new StatusPanel("s", status, 10, 1)
        {
            ShowChrome = true,
            FixedTick = 0,
        };
        panel.Rect = new Rect(0, 0, 32, 1);
        var buffer = TestRender.Buffer(32, 1);
        panel.Paint(buffer);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("…");
        await Assert.That(art).DoesNotContain("flash-1214");
    }

    // ── Sidebar: ellipsis, gauge, files, LSP, MCP, TRACE, projection ───────

    [Test]
    public async Task SideBar_LongModel_UsesEllipsis_AndRichSectionsShowData()
    {
        var buffer = TestRender.Buffer(80, 36);
        var rect = new Rect(80 - SideBarLayout.DefaultWidth, 0, SideBarLayout.DefaultWidth, 35);
        var state = new SideBarState(
            SessionTitle: "fix parser",
            SessionId: "0123456789abcdef",
            Model: "openrouter/deepseek/deepseek-v4.1-flash-1214",
            TokensIn: 7400,
            TokensOut: 700,
            CostUsd: 0.0123,
            ModifiedFiles: ["src/A.cs", "src/B.cs"],
            LspErrors: 2,
            LspWarnings: 5,
            McpServers:
            [
                new McpServerStatus("git", McpServerState.Connected),
                new McpServerStatus("fs", McpServerState.Error),
            ],
            Agent: "code",
            MessageCount: 12,
            ContextTokens: 8100,
            ContextWindow: 10_000,
            TokensCacheRead: 500,
            TokensCacheWrite: 0,
            TraceErrors: 2,
            TraceDebug: 3);

        SideBarView.Paint(buffer, rect, state);
        string dump = TestRender.Art(buffer);

        await Assert.That(dump).Contains("01234567");
        await Assert.That(dump).Contains("12 msgs");
        await Assert.That(dump).Contains("AGENT");
        await Assert.That(dump).Contains("code");
        await Assert.That(dump).Contains("…");
        await Assert.That(dump).DoesNotContain("flash-1214");
        await Assert.That(dump).Contains("TOKENS & CACHE");
        await Assert.That(dump).Contains("cache ");
        await Assert.That(dump).Contains("ctx 81%");
        await Assert.That(dump).Contains("█");
        await Assert.That(dump).Contains("FILES (2)");
        await Assert.That(dump).Contains("LSP");
        await Assert.That(dump).Contains("2 errors");
        await Assert.That(dump).Contains("5 warnings");
        await Assert.That(dump).Contains("1 connected");
        await Assert.That(dump).Contains("TRACE");
        await Assert.That(dump).Contains("2 errors");
        await Assert.That(dump).Contains("3 debug");
    }

    [Test]
    public async Task SideBar_Project_PopulatesAgentMessagesFilesAndTrace()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                AgentName = "code",
                Lines = ImmutableArray.Create(
                    new ChatLine(ChatRole.User, "one"),
                    new ChatLine(ChatRole.Assistant, "two"),
                    new ChatLine(ChatRole.Assistant, "three")),
                ToolCalls = ImmutableArray.Create(
                    new ToolCallSnapshot("tc1", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/a.cs"),
                    new ToolCallSnapshot("tc2", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/a.cs"),
                    new ToolCallSnapshot("tc3", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/b.cs")),
                Diagnostics = ImmutableArray.Create(
                    new DiagnosticIssue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", "src/a.cs", 1, "CS1"),
                    new DiagnosticIssue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Error, "node", null, 0, "boom"),
                    new DiagnosticIssue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Warning, "node", null, 0, "warn")),
            },
        };

        var cache = new SideBarProjectionCache();
        SideBarState projected = SideBarProjection.Project(state, cache);
        await Assert.That(projected.Agent).IsEqualTo("code");
        await Assert.That(projected.MessageCount).IsEqualTo(3);
        await Assert.That(projected.ModifiedFiles).IsNotNull();
        await Assert.That(projected.ModifiedFiles!.Count).IsEqualTo(2);
        await Assert.That(projected.ModifiedFiles![0]).IsEqualTo("src/a.cs");
        await Assert.That(projected.ModifiedFiles![1]).IsEqualTo("src/b.cs");
        await Assert.That(projected.LspErrors).IsEqualTo(1);
        await Assert.That(projected.TraceErrors).IsEqualTo(1);
        await Assert.That(projected.TraceDebug).IsEqualTo(1);

        int misses = cache.MissCount;
        _ = SideBarProjection.Project(state, cache);
        await Assert.That(cache.MissCount).IsEqualTo(misses);

        var withLine = state with
        {
            Chat = state.Chat.AddLine(ChatRole.User, "four"),
        };
        SideBarState updated = SideBarProjection.Project(withLine, cache);
        await Assert.That(cache.MissCount).IsGreaterThan(misses);
        await Assert.That(updated.MessageCount).IsEqualTo(4);
    }

    [Test]
    public async Task SideBarLayout_CollapsesBelow120By30()
    {
        await Assert.That(SideBarLayout.ShouldShow(120, 30)).IsTrue();
        await Assert.That(SideBarLayout.ShouldShow(120, 29)).IsFalse();
        await Assert.That(SideBarLayout.ShouldShow(119, 30)).IsFalse();
    }

    // ── Markdown: language pill, blockquote, table, clipping ───────────────

    [Test]
    public async Task AssistantMarkdown_FenceLanguagePill_Blockquote_AndTable_StayInsideContent()
    {
        const string doc = """
            > quoted line
            | name | value |
            | --- | --- |
            | a | b |
            ```csharp
            var x = 1;
            ```
            """;
        var block = new AssistantMarkdownBlock(doc);
        int height = block.Measure(36).MinLines;
        var buffer = TestRender.Buffer(40, height + 2);
        var marker = Cell.From(new Rune('#'), CellStyle.Plain);
        buffer.FillAll(in marker);
        var rect = new Rect(2, 1, 36, height);
        block.Paint(TestRender.Ctx(buffer, rect.X, rect.Y, rect.Width, rect.Height));

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("▎");
        await Assert.That(art).Contains("quoted line");
        await Assert.That(art).Contains("csharp");
        await Assert.That(art).Contains("┌");
        await Assert.That(art).Contains("│");

        bool sawPill = false;
        bool sawQuoteRail = false;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Style.Fg == ChatPalette.Accent && cell.Style.Bg == ChatPalette.Surface2)
                {
                    sawPill = true;
                }

                if (cell.Rune == '▎' && cell.Style.Fg == ChatPalette.Accent)
                {
                    sawQuoteRail = true;
                }
            }
        }

        await Assert.That(sawPill).IsTrue();
        await Assert.That(sawQuoteRail).IsTrue();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                bool inside = x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
                if (!inside)
                {
                    await Assert.That(buffer.Get(x, y).Rune).IsEqualTo((int)'#');
                }
            }
        }
    }

    [Test]
    public async Task LightTheme_FencePlainSpans_UseExplicitBodyTextColor()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborLight);
        ChatPalette.UnpinFrame();

        var block = new AssistantMarkdownBlock("```csharp\nvar value = 1;\n```\n");
        int height = block.Measure(36).MinLines;
        var buffer = TestRender.Buffer(40, height + 2);
        var marker = Cell.From(new Rune('#'), CellStyle.Plain);
        buffer.FillAll(in marker);
        var rect = new Rect(2, 1, 36, height);
        block.Paint(TestRender.Ctx(buffer, rect.X, rect.Y, rect.Width, rect.Height));

        bool sawPlainCodeGlyph = false;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == 'u' || cell.Rune == '=')
                {
                    sawPlainCodeGlyph = true;
                    await Assert.That(cell.Style.Fg).IsEqualTo(ChatPalette.BodyText.Fg)
                        .Because("plain fenced-code spans must name the theme text token on light surfaces");
                }
            }
        }

        await Assert.That(sawPlainCodeGlyph).IsTrue();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
        ChatPalette.UnpinFrame();
    }

    [Test]
    public async Task AssistantMarkdown_LongFenceLine_ClampsToWidth_WithoutOverflow()
    {
        var block = new AssistantMarkdownBlock("```text\n" + new string('x', 120) + "\n```\n");
        int height = block.Measure(20).MinLines;
        var buffer = TestRender.Buffer(30, height + 2);
        var marker = Cell.From(new Rune('#'), CellStyle.Plain);
        buffer.FillAll(in marker);
        var rect = new Rect(2, 1, 20, height);
        block.Paint(TestRender.Ctx(buffer, rect.X, rect.Y, rect.Width, rect.Height));

        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                bool inside = x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
                if (!inside)
                {
                    await Assert.That(buffer.Get(x, y).Rune).IsEqualTo((int)'#');
                }
            }
        }
    }

    // ── Welcome banner ─────────────────────────────────────────────────────

    [Test]
    public async Task WelcomeBanner_FoldsModelHelpLine_IntoOneBlock()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel { Model = "mock/test-model" };
        using var bridge = new ChatScreenBridge(bus, panel, status);

        bridge.AppendSystemLine("Harbor — modular AI coding agent [cellforge]");
        bridge.AppendSystemLine("model: mock/test-model | ввод — текст, /help — команды, Ctrl+C×2 — выход");

        await Assert.That(panel.Timeline.Count).IsEqualTo(1);
        string raw = panel.Timeline.BlockAt(0).RawText();
        await Assert.That(raw).Contains("Harbor — modular AI coding agent [cellforge]");
        await Assert.That(raw).Contains("model: mock/test-model");
        await Assert.That(raw).Contains("Ctrl+C×2 — выход");
        await Assert.That(raw).DoesNotContain("/help");
    }

    // ── Composer: multiline wrap + caret scroll ────────────────────────────

    [Test]
    public async Task ComposerPanel_MultilineWrap_ScrollsToKeepCaretVisible()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("line1\nline2\nline3\nline4");
        var panel = new ComposerPanel("c", composer, 10, 4)
        {
            ShowChrome = true,
            ShowFeedback = true,
        };
        panel.Rect = new Rect(0, 0, 20, 4);
        var buffer = TestRender.Buffer(20, 4);

        panel.Paint(buffer);

        string[] rows = TestRender.Art(buffer).Split('\n');
        await Assert.That(rows[0]).Contains("INPUT");
        await Assert.That(rows[1] + rows[2]).DoesNotContain("line1");
        await Assert.That(rows[1]).Contains("line3");
        await Assert.That(rows[2]).Contains("line4");
        await Assert.That(rows[3]).IsEqualTo(new string('─', 20));
    }

    [Test]
    public async Task ComposerPanel_LongWrappedLine_ScrollsToKeepCaretVisible()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("abcdefghijklmnopqrstuvwxyz0123456789\nend");
        var panel = new ComposerPanel("c", composer, 10, 4)
        {
            ShowChrome = true,
            ShowFeedback = true,
        };
        panel.Rect = new Rect(0, 0, 18, 4);
        var buffer = TestRender.Buffer(18, 4);

        panel.Paint(buffer);

        string[] rows = TestRender.Art(buffer).Split('\n');
        await Assert.That(rows[0]).Contains("INPUT");
        await Assert.That(rows[1]).Contains("23456789");
        await Assert.That(rows[2]).Contains("end");
        await Assert.That(rows[1] + rows[2]).DoesNotContain("abcdef");
        await Assert.That(rows[3]).IsEqualTo(new string('─', 18));
    }

    [Test]
    public async Task ThemeSwitch_RepaintsCachedShellSidebarStylesWithNewPalette()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborLight);
        ChatPalette.UnpinFrame();
        PackedColor lightText = ChatPalette.Text;
        PackedColor lightPanel = ChatPalette.Panel;

        var state = new ShellSidebarState(
            Sessions:
            [
                new ShellSessionRow("s1", "Light session", "now", IsActive: true),
            ]);
        var layout = new ShellSidebarLayout();
        var rect = new Rect(0, 0, 30, 12);
        var buffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellChromeConfig config = ShellChromeConfig.Default;
        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, state, ShellHeaderState.Empty, config);
        Cell lightCell = buffer.Get(6, 4);
        await Assert.That(lightCell.Style.Fg).IsEqualTo(lightText);
        await Assert.That(lightCell.Style.Bg).IsEqualTo(lightPanel);

        TerminalColorPalette.Apply(HarborTheme.HarborWarm);
        ChatPalette.UnpinFrame();
        PackedColor warmText = ChatPalette.Text;
        PackedColor warmPanel = ChatPalette.Panel;
        await Assert.That(warmText).IsNotEqualTo(lightText);
        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, state, ShellHeaderState.Empty, config);
        Cell warmCell = buffer.Get(6, 4);
        await Assert.That(warmCell.Style.Fg).IsEqualTo(warmText);
        await Assert.That(warmCell.Style.Bg).IsEqualTo(warmPanel);
    }

}
