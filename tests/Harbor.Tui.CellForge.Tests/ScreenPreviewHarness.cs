using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.StarNag;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.Overlays;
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
    MarkdownBlock,
    Overlay,
    Scrollbar,
    Alert,
    BorderPanel,
    ResizeShrink,
    StarNag,
    CommandPalette,
    FilePicker,
    PanelChrome,
    StreamingMarkdown,
    ToastOverlay,
    Brand,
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
    string Theme = "harbor-dark",
    int ScrollRows = 0,
    bool Busy = false,
    bool Error = false,
    bool LongCollapsed = false,
    bool Streaming = false,
    int ElapsedSeconds = 0,
    string OverlayKind = "",
    string MascotCandidate = "",
    string MascotState = "",
    bool Welcome = false,
    string Quips = "off",
    bool CustomPack = false,
    bool Boop = false);

/// <summary>
/// Deterministic fixture screens shared by the preview workflow and tests.
/// The brand scenarios use PR-only engine types; the workflow renders the base
/// side with the base worktree's own harness.
/// </summary>
internal static class ScreenPreviewHarness
{
    internal static readonly PreviewScenario[] Scenarios =
    [
        new("chat-80x24", 80, 24, true, MascotMode.Footer),
        new("chat-120x30", 120, 30, true, MascotMode.Footer, ProjectedStatus: true, ElapsedSeconds: 13),
        new("chat-120x36", 120, 36, true, MascotMode.Footer),
        new("chat-120x36-cache", 120, 36, true, MascotMode.Footer, ProjectedStatus: true),
        new("chat-120x36-panel-mascot", 120, 36, true, MascotMode.Panel),
        new("chat-120x36-scroll-top", 120, 36, true, MascotMode.Footer, true),
        new("chat-120x36-mid-scroll", 120, 36, true, MascotMode.Footer, ScrollRows: 6),
        new("chat-120x36-streaming", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Streaming: true),
        new("chat-120x36-busy", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Busy: true),
        new("chat-120x36-error", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Error: true),
        new("chat-120x36-long-collapsed", 120, 36, true, MascotMode.Footer, LongCollapsed: true),
        new("chat-120x36-light", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Theme: "harbor-light"),
        new("chat-120x36-warm", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Theme: "harbor-warm"),
        new("chat-120x36-cool", 120, 36, true, MascotMode.Footer, ProjectedStatus: true, Theme: "harbor-cool"),
        new("chat-120x36-legacy", 120, 36, false, MascotMode.Footer),
        new("chat-160x48", 160, 48, true, MascotMode.Footer),
        new("chat-200x40", 200, 40, true, MascotMode.Footer),
        new("chat-200x50", 200, 50, true, MascotMode.Footer),
        new("ce3-chat-screen", 64, 14, false, MascotMode.Off, Kind: PreviewKind.Ce3ChatScreen),
        new("ce3-markdown-block", 64, 18, false, MascotMode.Off, Kind: PreviewKind.MarkdownBlock),
        new("ce4-consoleex-repl", 80, 24, false, MascotMode.Off, Kind: PreviewKind.Ce4Repl),
        new("screenshot-baselines", 72, 18, false, MascotMode.Off, Kind: PreviewKind.ScreenshotBaselines),
        new("t3-sidebar", 30, 8, false, MascotMode.Off, Kind: PreviewKind.Sidebar),
        new("t3-scrollbar", 4, 8, false, MascotMode.Off, Kind: PreviewKind.Scrollbar),
        new("t3-toolcall-block", 48, 3, false, MascotMode.Off, Kind: PreviewKind.ToolCallBlock),
        new("t3-user-block", 40, 3, false, MascotMode.Off, Kind: PreviewKind.UserBlock),
        new("overlay-dialog-40x12", 40, 12, false, MascotMode.Off, Kind: PreviewKind.Overlay, OverlayKind: "dialog"),
        new("overlay-palette-40x12", 40, 12, false, MascotMode.Off, Kind: PreviewKind.Overlay, OverlayKind: "palette"),
        new("alert-inline", 20, 3, false, MascotMode.Off, Kind: PreviewKind.Alert),
        new("border-panel", 24, 8, false, MascotMode.Off, Kind: PreviewKind.BorderPanel),
        new("resize-shrink", 15, 8, false, MascotMode.Off, Kind: PreviewKind.ResizeShrink),
        new("starnag-card", 48, 14, false, MascotMode.Off, Kind: PreviewKind.StarNag),
        new("t3-command-palette", 40, 12, false, MascotMode.Off, Kind: PreviewKind.CommandPalette),
        new("t3-file-picker", 32, 8, false, MascotMode.Off, Kind: PreviewKind.FilePicker),
        new("t3-panel-chrome", 24, 6, false, MascotMode.Off, Kind: PreviewKind.PanelChrome),
        new("t3-streaming-markdown", 40, 8, false, MascotMode.Off, Kind: PreviewKind.StreamingMarkdown),
        new("t3-toast-overlay", 40, 6, false, MascotMode.Off, Kind: PreviewKind.ToastOverlay),
        .. BuildBrandScenarios(),
    ];

    private static PreviewScenario[] BuildBrandScenarios()
    {
        var scenarios = new List<PreviewScenario>();
        string[] candidates = ["portopus", "beacon", "bosun-cat", "hermit-shell", "seal"];
        string[] states = ["idle", "streaming", "subagents", "approval", "reconnecting", "error"];
        string[] witnessStates =
        [
            "thinking",
            "working",
            "tool-read",
            "tool-edit",
            "tool-bash",
            "cache-jackpot",
            "high-context",
            "compacting",
            "restored",
            "undo",
            "aborted",
            "usertyping",
            "success",
            "sleep",
        ];
        foreach (string candidate in candidates)
        {
            scenarios.Add(new PreviewScenario(
                $"brand-{candidate}-welcome",
                140,
                40,
                true,
                MascotMode.Panel,
                Kind: PreviewKind.Brand,
                MascotCandidate: candidate,
                Welcome: true,
                Quips: "en"));
            foreach (string state in states)
            {
                scenarios.Add(new PreviewScenario(
                    $"brand-{candidate}-{state}",
                    140,
                    40,
                    true,
                    MascotMode.Panel,
                    Kind: PreviewKind.Brand,
                    MascotCandidate: candidate,
                    MascotState: state,
                    Quips: "en"));
            }

            scenarios.Add(new PreviewScenario(
                $"brand-{candidate}-boop",
                140,
                40,
                true,
                MascotMode.Panel,
                Kind: PreviewKind.Brand,
                MascotCandidate: candidate,
                Quips: "en",
                Boop: true));
            scenarios.Add(new PreviewScenario(
                $"brand-{candidate}-narrow-footer",
                80,
                24,
                true,
                MascotMode.Panel,
                Kind: PreviewKind.Brand,
                MascotCandidate: candidate,
                MascotState: "approval",
                Quips: "en"));
        }

        foreach (string state in witnessStates)
        {
            scenarios.Add(new PreviewScenario(
                $"brand-portopus-{state}",
                140,
                40,
                true,
                MascotMode.Panel,
                Kind: PreviewKind.Brand,
                MascotCandidate: "portopus",
                MascotState: state,
                Quips: "en"));
        }

        scenarios.Add(new PreviewScenario(
            "brand-custom-demo-welcome",
            140,
            40,
            true,
            MascotMode.Panel,
            Kind: PreviewKind.Brand,
            Welcome: true,
            Quips: "en",
            CustomPack: true));
        scenarios.Add(new PreviewScenario(
            "brand-custom-demo-working",
            140,
            40,
            true,
            MascotMode.Panel,
            Kind: PreviewKind.Brand,
            MascotState: "working",
            Quips: "en",
            CustomPack: true));
        return scenarios.ToArray();
    }

    private static ScreenBuffer NewBuffer(int cols, int rows)
    {
        ScreenBuffer buffer = TestRender.Buffer(cols, rows);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        return buffer;
    }

    internal static ScreenBuffer Render(PreviewScenario scenario)
    {
        HarborTheme previousTheme = TerminalColorPalette.Current;
        TerminalColorPalette.Apply(HarborTheme.ByName(scenario.Theme));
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
                PreviewKind.MarkdownBlock => RenderMarkdownBlock(scenario),
                PreviewKind.Overlay => RenderOverlay(scenario),
                PreviewKind.Scrollbar => RenderScrollbar(scenario),
                PreviewKind.Alert => RenderAlert(scenario),
                PreviewKind.BorderPanel => RenderBorderPanel(scenario),
                PreviewKind.ResizeShrink => RenderResizeShrink(scenario),
                PreviewKind.StarNag => RenderStarNag(scenario),
                PreviewKind.CommandPalette => RenderCommandPalette(scenario),
                PreviewKind.FilePicker => RenderFilePicker(scenario),
                PreviewKind.PanelChrome => RenderPanelChrome(scenario),
                PreviewKind.StreamingMarkdown => RenderStreamingMarkdown(scenario),
                PreviewKind.ToastOverlay => RenderToastOverlay(scenario),
                PreviewKind.Brand => RenderBrand(scenario),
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
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        var block = new UserBlock("please fix the parser");
        block.Paint(TestRender.Ctx(buffer, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderToolCallBlock(PreviewScenario scenario)
    {
        var running = new ToolCallBlock(new ToolCallInfo("tc1", "read", "{\"path\":\"a.cs\"}"));
        var done = new ToolCallBlock(new ToolCallInfo("tc2", "edit", "{\"path\":\"b.cs\"}"));
        done.State.Complete(new ToolResultBody("patched 3 lines", isError: false, duration: TimeSpan.FromMilliseconds(120)));
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        int h1 = running.Measure(scenario.Cols).MinLines;
        running.Paint(TestRender.Ctx(buffer, scenario.Cols, h1));
        done.Paint(TestRender.Ctx(buffer, 0, h1, scenario.Cols, Math.Max(1, scenario.Rows - h1)));
        return buffer;
    }

    private static ScreenBuffer RenderScrollbar(PreviewScenario scenario)
    {
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        var viewport = new ScrollableViewport();
        viewport.Configure(100, scenario.Rows);
        viewport.SetOffset(20);
        _ = Scrollbar.TryPaint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows), viewport);
        return buffer;
    }

    private static ScreenBuffer RenderSidebar(PreviewScenario scenario)
    {
        var state = new SideBarState(
            SessionTitle: "fix parser",
            SessionId: "0123456789abcdef",
            Model: "deepseek/deepseek-v4.1-flash-1214",
            TokensIn: 12_400,
            TokensOut: 5_200,
            CostUsd: 0.0021,
            ModifiedFiles: ["src/app.cs", "src/parser.cs"],
            LspErrors: 1,
            LspWarnings: 3,
            McpServers:
            [
                new McpServerStatus("git", McpServerState.Connected),
                new McpServerStatus("fs", McpServerState.Error),
            ],
            Agent: "code",
            MessageCount: 16,
            ContextWindow: 10_000,
            TokensCacheRead: 9_300,
            TokensCacheWrite: 1_200);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        SideBarView.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows), state);
        return buffer;
    }

    private static ScreenBuffer RenderMarkdownBlock(PreviewScenario scenario)
    {
        const string markdown = """
            # Release notes

            The renderer is **fast**, *safe*, and [documented](https://example.com/docs).

            ## Highlights
            - alpha
              - nested beta
            - gamma

            > quiet quote line with a long tail that wraps within the content column

            | kind | value |
            | --- | --- |
            | speed | 1x |
            | memory | low |

            ```csharp
            var answer = Compute();
            // a long code line that extends past the content column to test clipping
            ```
            """;
        var block = new AssistantMarkdownBlock(markdown);
        int height = Math.Min(scenario.Rows, block.Measure(scenario.Cols).MinLines);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        block.Paint(TestRender.Ctx(buffer, scenario.Cols, height));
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
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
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
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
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
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(buffer);
        return buffer;
    }

    private static ScreenBuffer RenderAlert(PreviewScenario scenario)
    {
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        new Alert(ToastKind.Error, "disk full").Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderBorderPanel(PreviewScenario scenario)
    {
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        var tree = new LayoutTree();
        var chat = new BorderPanel("chat", 4, 3, priority: 5, title: "Chat");
        var status = new BorderPanel("status", 4, 1, priority: int.MaxValue, title: "ready");
        tree.AddRoot(chat);
        tree.Split("chat", SplitDir.Vertical, 0.7f, status, gap: 1);
        tree.Solve(scenario.Cols, scenario.Rows);
        chat.Focused = true;
        foreach (var panel in tree.Panels)
        {
            panel.Paint(buffer);
        }

        return buffer;
    }

    private static ScreenBuffer RenderResizeShrink(PreviewScenario scenario)
    {
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        buffer.Fill(new Rect(0, 0, scenario.Cols, scenario.Rows), Cell.From(new Rune('#'), CellStyle.Plain));
        buffer.SetText(1, 0, "harbor15", CellStyle.Plain);
        return buffer;
    }

    private static ScreenBuffer RenderStarNag(PreviewScenario scenario)
    {
        var toasts = new ToastOverlay();
        var card = new StarNagCard(3);
        _ = card.TryShow(toasts, enabled: true);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        Rect box = toasts.ComputeBounds(new Rect(0, 0, scenario.Cols, scenario.Rows));
        toasts.Paint(buffer, box);
        toasts.Paint(buffer, box);
        return buffer;
    }

    private static ScreenBuffer RenderCommandPalette(PreviewScenario scenario)
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show([
            new CommandItem("clear", "Clear session", "wipe the visible transcript"),
            new CommandItem("fork", "Fork session", "branch from a message"),
            new CommandItem("model", "Switch model", "pick another provider model", "ctrl+m"),
            new CommandItem("quit", "Quit", "leave harbor"),
            new CommandItem("help", "Help", "list commands"),
        ]);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        palette.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderFilePicker(PreviewScenario scenario)
    {
        var picker = new FilePickerView();
        picker.Show([
            new FilePickerItem("src/a.cs", "2 lines", PreviewLines: ["line one", "line two"]),
            new FilePickerItem("README.md", "docs"),
        ]);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        picker.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderPanelChrome(PreviewScenario scenario)
    {
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        PanelChrome.PaintBorderBox(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderStreamingMarkdown(PreviewScenario scenario)
    {
        var stream = new StreamingMarkdownBlock();
        stream.Push("Ship **fast**.\n- one\n");
        int height = Math.Min(scenario.Rows, stream.Measure(scenario.Cols).MinLines);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        stream.Paint(TestRender.Ctx(buffer, scenario.Cols, height));
        return buffer;
    }

    private static ScreenBuffer RenderToastOverlay(PreviewScenario scenario)
    {
        var overlay = new ToastOverlay();
        overlay.Show("saved", ToastKind.Success);
        overlay.Show("disk full", ToastKind.Error);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        overlay.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        overlay.Paint(buffer, new Rect(0, 0, scenario.Cols, scenario.Rows));
        return buffer;
    }

    private static ScreenBuffer RenderOverlay(PreviewScenario scenario)
    {
        if (string.Equals(scenario.OverlayKind, "palette", StringComparison.Ordinal))
        {
            var palette = new CommandPaletteView();
            palette.Controller.Show([
                new CommandItem("model", "Переключить модель и провайдера", "long command detail"),
                new CommandItem("agent", "Long English command title that overflows"),
                new CommandItem("quit", "Quit"),
            ]);
            var buffer = NewBuffer(scenario.Cols, scenario.Rows);
            int maxWidth = Math.Min(Math.Max(1, scenario.Cols), Math.Max(8, scenario.Cols - 8));
            int w = Math.Min(palette.FitWidth(maxWidth), Math.Max(1, scenario.Cols));
            int h = Math.Min(palette.PreferredHeight, Math.Max(5, scenario.Rows - 4));
            h = Math.Min(h, Math.Max(1, scenario.Rows));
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
        var overlayBuffer = NewBuffer(scenario.Cols, scenario.Rows);
        screen.Tree.PaintAll(overlayBuffer);
        return overlayBuffer;
    }

    private static ScreenBuffer RenderBrand(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("fix the parser|");
        MascotCandidateId candidate = string.IsNullOrWhiteSpace(scenario.MascotCandidate)
            ? MascotCandidateId.Portopus
            : MascotCandidates.Parse(scenario.MascotCandidate);
        MascotPack renderPack = scenario.CustomPack ? BuildCustomDemoPack() : MascotPack.ForCandidate(candidate);
        MascotVisualState? pinned = null;
        if (!string.IsNullOrWhiteSpace(scenario.MascotState)
            && MascotStateMap.TryParse(scenario.MascotState, out MascotVisualState parsedState))
        {
            pinned = parsedState;
        }

        StatusBarMode mode = pinned switch
        {
            MascotVisualState.Thinking or MascotVisualState.Streaming => StatusBarMode.Running,
            MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash => StatusBarMode.Running,
            MascotVisualState.Approval => StatusBarMode.AwaitingApproval,
            MascotVisualState.Compacting => StatusBarMode.Compacting,
            _ => StatusBarMode.Idle,
        };
        AgentPhase phase = pinned switch
        {
            MascotVisualState.Thinking or MascotVisualState.Streaming => AgentPhase.Thinking,
            MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash => AgentPhase.ToolCall,
            MascotVisualState.Error or MascotVisualState.Abort => AgentPhase.Errored,
            MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.CacheJackpot => AgentPhase.Succeeded,
            _ => AgentPhase.Auto,
        };
        var status = new StatusViewModel
        {
            Model = "kilocode/tencent/hy3:free",
            Mode = mode,
            Phase = phase,
        };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);
        status.SetCache(paidInputTokens: 700, cacheReadTokens: 9_300, cacheWriteTokens: 1_200);
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            includeTabStrip: false,
            mascotMode: scenario.MascotMode,
            timeProvider: clock,
            enableEntranceFx: false,
            fixedTick: 0);
        screen.Composer.ShowChrome = true;
        screen.Composer.ShowFeedback = true;
        screen.Status.ShowChrome = true;
        screen.Timeline.Timeline.ShowSeparators = true;
        screen.Timeline.Timeline.ShowScrollbar = true;
        if (screen.Sidebar is not null)
        {
            screen.Sidebar.State = new SideBarState(
                SessionTitle: "fix parser",
                SessionId: "0123456789abcdef",
                Model: "kilocode/tencent/hy3:free",
                TokensIn: 12_400,
                TokensOut: 5_200,
                CostUsd: 0.0021,
                ModifiedFiles: ["src/app.cs", "src/parser.cs"],
                LspErrors: 1,
                LspWarnings: 3,
                McpServers:
                [
                    new McpServerStatus("git", McpServerState.Connected),
                    new McpServerStatus("fs", McpServerState.Error),
                ],
                Agent: "code",
                MessageCount: 16,
                ContextWindow: 10_000,
                TokensCacheRead: 9_300,
                TokensCacheWrite: 1_200);
        }

        var quips = new MascotQuips(UiSettings.ParseQuips(scenario.Quips), "en", renderPack, clock);
        if (screen.Mascot is not null)
        {
            screen.Mascot.Pack = renderPack;
            screen.Mascot.Candidate = candidate;
            screen.Mascot.Quips = quips;
            screen.Mascot.ShowQuipBubble = true;
            screen.Mascot.ColorModeOverride = MascotColorMode.TrueColor;
            screen.Mascot.NowMs = 1000;
            screen.Mascot.WindowFocused = true;
            screen.Mascot.StateOverride = scenario.Boop ? null : pinned;
            screen.Mascot.Reconnecting = pinned == MascotVisualState.Reconnecting;
            screen.Mascot.ActiveSubagents = pinned == MascotVisualState.Subagents ? 2 : 0;
            screen.Mascot.ActiveTools = (pinned is MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash)
                ? 1
                : 0;
        }

        WelcomeSplashPanel welcome = screen.Timeline.Welcome;
        welcome.Enabled = scenario.Welcome;
        welcome.Pack = renderPack;
        welcome.CandidateOverride = candidate;
        welcome.Quips = quips;
        welcome.ColorModeOverride = MascotColorMode.TrueColor;
        welcome.WindowFocused = true;
        welcome.Banner = "Harbor — modular AI coding agent [cellforge]";
        welcome.ModelLine = "model: kilocode/tencent/hy3:free";
        if (scenario.Welcome)
        {
            _ = quips.OnWelcome();
        }
        else if (pinned == MascotVisualState.Subagents)
        {
            _ = quips.OnSubagents(2);
        }
        else if (pinned == MascotVisualState.Approval)
        {
            _ = quips.OnApprovalRequest();
        }
        else if (pinned == MascotVisualState.Reconnecting)
        {
            _ = quips.OnConnectionLost();
        }
        else if (pinned == MascotVisualState.Error)
        {
            _ = quips.OnError();
        }
        else if (pinned == MascotVisualState.CacheJackpot)
        {
            _ = quips.OnCacheHit(92);
        }
        else if (pinned == MascotVisualState.HighContext)
        {
            _ = quips.OnContextUsage(85);
        }
        else if (pinned == MascotVisualState.Restored)
        {
            _ = quips.OnConnectionRestored();
        }
        else if (pinned == MascotVisualState.Undo)
        {
            _ = quips.OnUndo();
        }
        else if (pinned == MascotVisualState.Abort)
        {
            _ = quips.OnAbort();
        }

        screen.Status.FooterPack = renderPack;
        bool welcomeEmpty = scenario.Welcome && screen.Timeline.Timeline.Count == 0;
        screen.Shell.SetWelcomeSidebarHidden(welcomeEmpty);
        screen.Tree.Solve(scenario.Cols, scenario.Rows);
        if (screen.Mascot is { } solvedMascot)
        {
            screen.Status.FooterMascotEnabled = solvedMascot.Rect.Height <= 0 && !welcomeEmpty;
        }

        VirtualizedChatTimeline timeline = screen.Timeline.Timeline;
        timeline.NowMs = 1000;
        if (!scenario.Welcome)
        {
            timeline.BudgetBytes = Math.Max(timeline.BudgetBytes, 16L << 20);
            timeline.Append(new UserBlock("please fix the parser"));
            timeline.Append(new AssistantMarkdownBlock("## Parser patch\n- wired the new path\n`dotnet test` stays green.\n"));
            if (pinned == MascotVisualState.Thinking)
            {
                var stream = new StreamingMarkdownBlock();
                stream.Push("## Live answer\nLooking **at** it.\n- step one\n");
                timeline.Append(stream);
            }
            else if (pinned == MascotVisualState.Working || pinned == MascotVisualState.Subagents)
            {
                timeline.Append(new ToolCallBlock(new ToolCallInfo("tc-live", "edit", "{\"path\":\"src/app.cs\"}")));
            }
        }

        if (screen.Mascot is not null && scenario.Boop)
        {
            screen.Mascot.NowMs = 1000;
            screen.Mascot.BoopCommand();
            screen.Mascot.NowMs = 1300;
        }

        _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
        for (int frame = 0; frame < 2; frame++)
        {
            screen.Tree.PaintAll(buffer);
        }

        return buffer;
    }

    private static MascotPack BuildCustomDemoPack()
    {
        static MascotFrameSpec Frame(string[] lines, string glyph, string color) => new()
        {
            Lines = lines,
            Colors = new Dictionary<string, string> { [glyph] = color },
        };

        var states = new List<MascotStateSpec>();
        foreach (MascotPackState state in new[]
                 {
                     MascotPackState.Idle, MascotPackState.Thinking, MascotPackState.Working,
                     MascotPackState.Approval, MascotPackState.Subagents, MascotPackState.Reconnecting,
                     MascotPackState.Error, MascotPackState.Sleep, MascotPackState.Boop,
                 })
        {
            string face = state switch
            {
                MascotPackState.Thinking => "● ?",
                MascotPackState.Working => "> <",
                MascotPackState.Approval => "★ ★",
                MascotPackState.Subagents => "o o",
                MascotPackState.Reconnecting => "! !",
                MascotPackState.Error => "× ×",
                MascotPackState.Sleep => "z z",
                MascotPackState.Boop => "♥ ♥",
                _ => "● ●",
            };
            string color = state is MascotPackState.Error or MascotPackState.Reconnecting ? "#FF6B6B" : "#E2E8F0";
            states.Add(new MascotStateSpec
            {
                State = state,
                Fps = 4,
                Frames =
                [
                    Frame([" ▄▄▄▄ ", "▐ " + face + " ▌", " ▀▀▀▀ "], face[..1], color),
                ],
            });
        }

        var spec = new MascotPackSpec
        {
            Id = "custom-demo",
            Name = "Harbor Otter",
            FooterGlyphs = ["[o_o]", "[-_-]"],
            States = states,
            Quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                {
                    ["welcome"] = ["Otter aboard. Let us ship something."],
                    ["boop"] = ["Boop! Otter approved."],
                },
            },
        };
        var baked = MascotPackBaker.Bake(spec);
        return baked.IsSuccess ? baked.Value : MascotPack.Seal;
    }

    private static ScreenBuffer RenderChat(PreviewScenario scenario)
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText(scenario.LongCollapsed ? "explain every parser stage|" : "fix the parser|");
        var status = new StatusViewModel
        {
            Model = "kilocode/tencent/hy3:free",
            Mode = scenario.Error ? StatusBarMode.Idle : StatusBarMode.Running,
            Phase = scenario.Error ? AgentPhase.Errored
                : scenario.Busy ? AgentPhase.ToolCall
                : scenario.Streaming ? AgentPhase.Thinking
                : AgentPhase.Auto,
        };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);
        status.SetCache(paidInputTokens: 700, cacheReadTokens: 9_300, cacheWriteTokens: 1_200);

        HarborUiState? projectedState = null;
        if (scenario.ProjectedStatus)
        {
            projectedState = new HarborUiState
            {
                Ui = FrameworkUiState.Empty with
                {
                    ScrollOffset = scenario.ScrollRows > 0 ? 60 : 25,
                    ViewportLines = 20,
                    TotalLines = 100,
                },
                Chat = ChatDomainState.Empty with
                {
                    Status = scenario.Error ? "error" : "running",
                    Provider = "kilocode",
                    Model = scenario.Error ? "deepseek/deepseek-v4.1-flash-1214" : "tencent/hy3:free",
                    AgentName = "code",
                    Lines = ImmutableArray.Create(
                        new ChatLine(ChatRole.User, "user prompt"),
                        new ChatLine(ChatRole.Assistant, "answer"),
                        new ChatLine(ChatRole.Tool, "→ edit src/app.cs")),
                    ToolCalls = ImmutableArray.Create(
                        new ToolCallSnapshot("tc1", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/app.cs"),
                        new ToolCallSnapshot("tc2", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/parser.cs")),
                    Diagnostics = ImmutableArray.Create(
                        new DiagnosticIssue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", "src/app.cs", 12, "CS0103"),
                        new DiagnosticIssue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Warning, "csharp", "src/parser.cs", 4, "unused"),
                        new DiagnosticIssue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Error, "node", null, 0, "npm ERR!"),
                        new DiagnosticIssue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Warning, "node", null, 0, "npm WARN")),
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
            screen.Timeline.Timeline.ShowScrollbar = true;
        }

        if (projectedState is not null)
        {
            screen.Status.ProjectedState = projectedState;
            if (scenario.ElapsedSeconds > 0)
            {
                screen.Status.ProjectedElapsed = TimeSpan.FromSeconds(scenario.ElapsedSeconds);
            }

            if (screen.Sidebar is not null)
            {
                screen.Sidebar.State = SideBarProjection.ProjectFromStore(projectedState);
            }
        }
        else if (screen.Sidebar is not null)
        {
            screen.Sidebar.State = new SideBarState(
                SessionTitle: "fix parser",
                SessionId: "0123456789abcdef",
                Model: "kilocode/tencent/hy3:free",
                TokensIn: 12_400,
                TokensOut: 5_200,
                CostUsd: 0.0021,
                ModifiedFiles: ["src/app.cs", "src/parser.cs"],
                LspErrors: 1,
                LspWarnings: 3,
                McpServers:
                [
                    new McpServerStatus("git", McpServerState.Connected),
                    new McpServerStatus("fs", McpServerState.Error),
                ],
                Agent: "code",
                MessageCount: 16,
                ContextWindow: 10_000,
                TokensCacheRead: 9_300,
                TokensCacheWrite: 1_200);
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

        if (scenario.LongCollapsed)
        {
            timeline.Append(new UserBlock(string.Join("\n", Enumerable.Range(0, 16).Select(n => $"stage {n}: inspect parser input"))));
            timeline.Append(new AssistantMarkdownBlock(
                "## Long answer\n" + string.Join("\n", Enumerable.Range(0, 18).Select(n => $"- detail {n} with a long explanation that wraps within the feed column"))));
        }

        if (scenario.Streaming)
        {
            var stream = new StreamingMarkdownBlock();
            stream.Push("## Live answer\nLooking **at** it.\n> quoted note\n- step one\n```csharp\nvar x = 1;\n");
            timeline.Append(stream);
        }

        if (scenario.Busy)
        {
            timeline.Append(new ToolCallBlock(new ToolCallInfo("tc-live", "bash", "{\"command\":\"dotnet test\"}")));
        }

        if (scenario.Error)
        {
            var failed = new ToolCallBlock(new ToolCallInfo("tc-fail", "edit", "{\"path\":\"src/parser.cs\"}"));
            failed.State.Complete(new ToolResultBody("failed to patch parser", isError: true, duration: TimeSpan.FromMilliseconds(180)));
            timeline.Append(failed);
            timeline.Append(new SystemBlock("✗ error: build failed with 2 diagnostics", isError: true));
        }

        _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        if (scenario.ScrollTop)
        {
            timeline.ScrollToTop();
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        }

        if (scenario.ScrollRows > 0)
        {
            timeline.ScrollUp(scenario.ScrollRows);
            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        }

        var buffer = NewBuffer(scenario.Cols, scenario.Rows);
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
