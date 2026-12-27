using System.Globalization;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Captures per-frame UI debug snapshots (panels, overlays, timeline,
///     composer, status, sidebar, tabs, settings, quip, welcome, tree) from
///     the rendered host stack using the shared copy tracker state.
/// </summary>
internal sealed class UiDebugSnapshotCapturer
{
    private const char ArrowUpChar = '\u2191';
    private const char ArrowDownChar = '\u2193';

    private readonly UiDebugHost _host;
    private readonly UiDebugCopyTracker _copy;

    public UiDebugSnapshotCapturer(UiDebugHost host, UiDebugCopyTracker copy)
    {
        _host = host;
        _copy = copy;
    }

    private UiDebugNode CaptureTree(
        UiDebugDamage damage,
        UiDebugTimelineView timeline,
        UiDebugStatus status,
        out IReadOnlyList<UiDebugCell>? cellGrid)
    {
        var builder = new UiDebugTreeBuilder(
            _host.Screen,
            _host.Cols,
            _host.Rows,
            _host.Session.PaintBuffer,
            damage,
            timeline,
            status,
            _copy);
        UiDebugNode root = builder.Build();
        cellGrid = _host.Scenario.CellGrid ? builder.BuildCellGrid() : null;
        return root;
    }

    public UiDebugSnapshot Capture(UiDebugFrameCapture capture)
    {
        UiDebugDamage damage = capture.Damage;
        UiDebugRendererStats renderer = capture.Renderer;
        var panels = new List<UiDebugPanel>();
        foreach (Panel panel in _host.Screen.Tree.Panels)
        {
            Rect rect = panel.Rect;
            Rect content = panel.ContentRect;
            panels.Add(new UiDebugPanel(
                panel.Id,
                PanelKind(panel),
                UiDebugCaptureHelpers.ToDebugRect(rect),
                UiDebugCaptureHelpers.ToDebugRect(content),
                panel.IsVisible && rect.Width > 0 && rect.Height > 0,
                panel.IsVisible,
                panel.Focused,
                panel.Priority,
                panel.Min.Width,
                panel.Min.Height));
        }

        var layers = new List<UiDebugOverlay>();
        OverlayStack stack = _host.Screen.Tree.Overlays;
        for (int i = 0; i < stack.Layers.Count; i++)
        {
            IOverlayLayer layer = stack.Layers[i];
            layers.Add(new UiDebugOverlay(
                layer.Id,
                UiDebugCaptureHelpers.ToDebugRect(layer.Bounds),
                layer.Visible,
                layer.Opaque,
                layer.HitTransparent,
                layer.IsModal));
        }

        var overlays = new UiDebugOverlays(
            layers,
            stack.TopModal?.Id,
            stack.HasModalBarrier);

        var toastItems = new List<UiDebugToast>();
        for (int i = 0; i < _host.Screen.Toasts.Active.Count; i++)
        {
            ToastNotification toast = _host.Screen.Toasts.Active[i];
            toastItems.Add(new UiDebugToast(
                toast.Id.ToString("N"),
                toast.Message,
                toast.Kind.ToString()));
        }

        Rect viewport = _host.OverlayViewport();
        Rect toastBounds = _host.Screen.Toasts.ComputeBounds(viewport);
        var toasts = new UiDebugToasts(
            _host.Screen.Toasts.Count,
            _host.Screen.Toasts.Active.Count,
            !_host.Screen.Toasts.IsEmpty && toastBounds.Width > 0 && toastBounds.Height > 0,
            UiDebugCaptureHelpers.ToDebugRect(toastBounds),
            toastItems);

        var blocks = new List<UiDebugTimelineBlock>();
        _host.Screen.Timeline.Timeline.CaptureDebugTimeline(_host.Screen.Timeline.Rect, blocks, out UiDebugScroll scroll);
        VirtualizedChatTimeline debugTimeline = _host.Screen.Timeline.Timeline;
        for (int i = 0; i < blocks.Count; i++)
        {
            UiDebugTimelineBlock block = blocks[i];
            if (block.Index >= 0
                && block.Index < debugTimeline.Count
                && block.Kind == "table"
                && (debugTimeline.BlockAt(block.Index) as TableBlock
                    ?? (debugTimeline.BlockAt(block.Index) as AssistantMarkdownBlock)?.DebugTable) is { } tableBlock)
            {
                blocks[i] = block with { Table = CaptureTable(tableBlock) };
            }
        }

        var timeline = new UiDebugTimelineView(
            _host.Screen.Timeline.Timeline.Count,
            blocks,
            scroll);

        PromptBuffer buffer = _host.Composer.Buffer;
        var composer = new UiDebugComposer(
            buffer.SnapshotText(),
            buffer.Cursor,
            buffer.Length,
            buffer.LineCount,
            _host.Composer.QueuedCount,
            _host.Screen.Composer.IsAnimating,
            _host.Screen.Composer.WindowFocused);

        var statusSegments = BuildStatusSegments();
        string statusMode = _host.Screen.Status.ProjectedState is { } projected
            ? StatusProjectorPanel.MapMode(projected.Chat.Status).ToString()
            : _host.Screen.Status.Vm.Mode.ToString();
        string statusRow = UiDebugCaptureHelpers.ReadRow(
            _host.Session.PaintBuffer,
            _host.Screen.Status.Rect.X,
            _host.Screen.Status.Rect.Width,
            _host.Screen.Status.Rect.Y);
        UiDebugStatus status = CaptureStatus(statusMode, statusRow, statusSegments);

        UiDebugSidebar sidebar = CaptureSidebar();
        UiDebugTabs tabs = CaptureTabs();
        UiDebugSettings settings = CaptureSettings();
        UiDebugQuip quip = CaptureQuip();
        UiDebugWelcome welcome = CaptureWelcome();
        (int X, int Y)? cursor = _host.Session.LastFrame.Cursor;
        var hardwareCursor = new UiDebugHardwareCursor(
            _host.Session.HardwareCursorHidden == true,
            cursor?.X,
            cursor?.Y,
            cursor is null || (cursor.Value.X == 0 && cursor.Value.Y == 0));
        IReadOnlyList<string>? grid = _host.Scenario.Grid ? CaptureGrid() : null;
        UiDebugNode tree = CaptureTree(
            damage,
            timeline,
            status,
            out IReadOnlyList<UiDebugCell>? cellGrid);
        UiDebugClipboard clipboard = _copy.Capture();

        return new UiDebugSnapshot(
            capture.FrameIndex,
            _host.Scenario.Name,
            _host.Cols,
            _host.Rows,
            _host.ThemeName,
            _host.ReducedMotion,
            panels,
            overlays,
            toasts,
            timeline,
            damage,
            composer,
            status,
            sidebar,
            renderer,
            tree,
            grid,
            cellGrid,
            tabs,
            clipboard,
            settings,
            hardwareCursor,
            quip,
            welcome);
    }

    private UiDebugQuip CaptureQuip()
    {
        WelcomeSplashPanel welcome = _host.Screen.Timeline.Welcome;
        bool welcomeBubble = welcome.Visible && welcome.BubbleText.Length > 0 && welcome.BubbleRect.Width > 0;
        Rect bubbleRect = welcomeBubble ? welcome.BubbleRect : default;
        bool panelBubble = false;
        if (!welcomeBubble && _host.Screen.Mascot is { } mascot && mascot.LastBubbleRect.Width > 0)
        {
            bubbleRect = mascot.LastBubbleRect;
            panelBubble = _host.MascotQuips.IsVisible;
        }

        string text = welcomeBubble ? welcome.BubbleText : _host.MascotQuips.CurrentText;
        string mode = _host.MascotQuips.Mode switch
        {
            MascotQuipMode.RuMemes => "ru-memes",
            MascotQuipMode.En => "en",
            _ => "off",
        };
        return new UiDebugQuip(
            welcomeBubble || panelBubble,
            text,
            mode,
            _host.MascotQuips.Language,
            _host.ActivePack.Id,
            _host.ActivePack.Name,
            UiDebugCaptureHelpers.ToDebugRect(bubbleRect),
            MascotQuips.EventKeyOf(_host.MascotQuips.LastEvent),
            _host.MascotQuips.LastCount);
    }

    private UiDebugWelcome CaptureWelcome()
    {
        WelcomeSplashPanel welcome = _host.Screen.Timeline.Welcome;
        return new UiDebugWelcome(
            welcome.Enabled,
            welcome.Visible,
            UiDebugCaptureHelpers.ToDebugRect(welcome.HeaderRect),
            UiDebugCaptureHelpers.ToDebugRect(welcome.MascotRect),
            UiDebugCaptureHelpers.ToDebugRect(welcome.BubbleRect),
            UiDebugCaptureHelpers.ToDebugRect(welcome.CheatSheetRect),
            UiSettings.ToWire(welcome.Backdrop),
            UiSettings.ToWire(welcome.ArtStyle),
            _host.SettingsController.Current.WelcomeScene,
            UiSettings.ToWire(_host.SettingsController.Current.WelcomeEffects),
            WelcomeSceneCatalog.ToWire(_host.ResolvedWelcomeScene),
            _host.ResolvedWelcomeEffects(),
            _host.WelcomeFrameTimeMs);
    }

    private List<UiDebugStatusSegment> BuildStatusSegments()
    {
        StatusPanel panel = _host.Screen.Status;
        var segments = new StatusSeg[StatusProjectorPanel.MaxSegments];
        var result = new List<UiDebugStatusSegment>(StatusProjectorPanel.MaxSegments + 1);
        int count;
        if (panel.ProjectedState is { } state)
        {
            int used = 0;
            int window = 0;
            if (panel.Vm.TryGetContextTokens(out int usedTokens) && panel.Vm.ContextWindow > 0)
            {
                used = usedTokens;
                window = panel.Vm.ContextWindow;
            }

            count = StatusProjectorPanel.BuildSegments(
                state,
                segments,
                panel.ProjectedRetry,
                panel.ProjectedElapsed,
                null,
                used,
                window);
            StatusBarMode mode = StatusProjectorPanel.MapMode(state.Chat.Status);
            if (StatusProjectorPanel.MapRhythm(mode) is { } rhythm)
            {
                long spinTick = _host.ReducedMotion ? 0 : panel.Tick;
                result.Add(new UiDebugStatusSegment(
                    SpinnerStrip.FrameString(spinTick, rhythm),
                    StatusAccent.Accent.ToString(),
                    FixedPriority: true));
            }
        }
        else
        {
            count = panel.Vm.BuildSegments(segments);
        }

        for (int i = 0; i < count; i++)
        {
            result.Add(new UiDebugStatusSegment(
                segments[i].Text,
                segments[i].Accent.ToString(),
                segments[i].FixedPriority));
        }

        return result;
    }

    private UiDebugSidebar CaptureSidebar()
    {
        if (_host.Screen.Sidebar is not { } sidebar)
        {
            return new UiDebugSidebar(
                false,
                false,
                default,
                null,
                null,
                null,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                Array.Empty<string>(),
                0,
                0,
                0,
                Array.Empty<UiDebugSidebarSection>());
        }

        SideBarState state = sidebar.State;
        Rect rect = sidebar.Rect;
        bool visible = sidebar.IsVisible && rect.Width > 0 && rect.Height > 0;
        long promptTotal = state.TokensIn + state.TokensCacheRead + state.TokensCacheWrite;
        int cacheHit = state.TokensCacheRead + state.TokensCacheWrite <= 0 || promptTotal <= 0
            ? 0
            : (int)Math.Round(
                state.TokensCacheRead * 100.0 / promptTotal,
                MidpointRounding.AwayFromZero);
        int contextPercent = state.ContextPercent;
        int mcpConnected = 0;
        if (state.McpServers is { } servers)
        {
            for (int i = 0; i < servers.Count; i++)
            {
                if (servers[i].State == McpServerState.Connected)
                {
                    mcpConnected++;
                }
            }
        }

        IReadOnlyList<string> files = state.ModifiedFiles ?? Array.Empty<string>();
        List<UiDebugSidebarSection> sections = visible
            ? ExtractSidebarSections(_host.Session.PaintBuffer, rect)
            : [];
        UiDebugTokensCache tokensCache = CaptureTokensCache(
            sections,
            state,
            cacheHit,
            contextPercent,
            promptTotal);

        return new UiDebugSidebar(
            true,
            visible,
            UiDebugCaptureHelpers.ToDebugRect(rect),
            state.SessionTitle,
            state.Model,
            state.Agent,
            state.TokensIn,
            state.TokensOut,
            state.CostUsd,
            state.TokensCacheRead,
            state.TokensCacheWrite,
            cacheHit,
            contextPercent,
            state.ContextWindow,
            files,
            state.LspErrors,
            state.LspWarnings,
            mcpConnected,
            sections,
            state.SessionId,
            tokensCache);
    }

    private static UiDebugTokensCache CaptureTokensCache(
        IReadOnlyList<UiDebugSidebarSection> sections,
        SideBarState state,
        int cacheHit,
        int contextPercent,
        long promptTotal)
    {
        string? tokensLine = null;
        string? costLine = null;
        string? cacheLine = null;
        string? contextLine = null;
        for (int i = 0; i < sections.Count; i++)
        {
            UiDebugSidebarSection section = sections[i];
            if (!string.Equals(section.Title, "TOKENS & CACHE", StringComparison.Ordinal))
            {
                continue;
            }

            for (int line = 0; line < section.Lines.Count; line++)
            {
                string text = section.Lines[line];
                if (tokensLine is null && text.Contains(ArrowUpChar))
                {
                    tokensLine = text;
                }
                else if (costLine is null && text.StartsWith('$'))
                {
                    costLine = text;
                }
                else if (cacheLine is null && text.StartsWith("cache ", StringComparison.Ordinal))
                {
                    cacheLine = text;
                }
                else if (contextLine is null && text.StartsWith("ctx ", StringComparison.Ordinal))
                {
                    contextLine = text;
                }
            }

            return new UiDebugTokensCache(
                true,
                tokensLine,
                costLine,
                cacheLine,
                contextLine,
                promptTotal,
                state.TokensCacheRead,
                state.TokensCacheWrite,
                cacheHit,
                state.CostUsd,
                contextPercent,
                state.ContextWindow);
        }

        return new UiDebugTokensCache(
            false,
            null,
            null,
            null,
            null,
            promptTotal,
            state.TokensCacheRead,
            state.TokensCacheWrite,
            cacheHit,
            state.CostUsd,
            contextPercent,
            state.ContextWindow);
    }

    private static UiDebugTable CaptureTable(TableBlock block)
    {
        var table = block.Table;
        var alignments = new List<string>(table.Alignments.Count);
        for (int i = 0; i < table.Alignments.Count; i++)
        {
            alignments.Add(table.Alignments[i].ToString());
        }

        return new UiDebugTable(
            block.RawText(),
            table.Headers.Count,
            table.Rows.Count,
            table.Headers,
            table.Rows,
            alignments);
    }

    private UiDebugStatus CaptureStatus(
        string mode,
        string rowText,
        IReadOnlyList<UiDebugStatusSegment> segments)
    {
        string? tokensText = null;
        long? tokensIn = null;
        long? tokensOut = null;
        int? cachePercent = null;
        string? cacheText = null;
        double? costUsd = null;
        string? costText = null;
        int? contextPercent = null;

        for (int i = 0; i < segments.Count; i++)
        {
            string text = segments[i].Text;
            if (tokensText is null && text.Contains(ArrowUpChar) && text.Contains(ArrowDownChar))
            {
                tokensText = text;
                int up = text.IndexOf(ArrowUpChar);
                int down = text.IndexOf(ArrowDownChar);
                if (up > 0 && down > up)
                {
                    tokensIn = UiDebugCaptureHelpers.ParseCompactTokens(text[..up]);
                    tokensOut = UiDebugCaptureHelpers.ParseCompactTokens(text[(up + 1)..down]);
                }
            }
            else if (cacheText is null && text.StartsWith("cache ", StringComparison.Ordinal) && text.EndsWith('%'))
            {
                cacheText = text;
                if (int.TryParse(
                        text.AsSpan(6, text.Length - 7),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int hit))
                {
                    cachePercent = hit;
                }
            }
            else if (costText is null && (text.StartsWith('$') || text == "—"))
            {
                costText = text;
                if (text.StartsWith('$')
                    && double.TryParse(
                        text.AsSpan(1),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double parsed))
                {
                    costUsd = parsed;
                }
            }
            else if (contextPercent is null && text.StartsWith("ctx ", StringComparison.Ordinal) && text.EndsWith('%'))
            {
                if (int.TryParse(
                        text.AsSpan(4, text.Length - 5),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int pct))
                {
                    contextPercent = pct;
                }
            }
        }

        UiDebugMascot mascot = CaptureMascot(mode, rowText);
        return new UiDebugStatus(
            mode,
            rowText,
            segments,
            _host.StatusVm.Mode.ToString(),
            _host.StatusVm.Phase.ToString(),
            tokensIn,
            tokensOut,
            cachePercent,
            costUsd,
            contextPercent,
            tokensText,
            cacheText,
            costText,
            mascot);
    }

    private UiDebugMascot CaptureMascot(string statusMode, string statusRow)
    {
        WelcomeSplashPanel splash = _host.Screen.Timeline.Welcome;
        if (splash.Visible && splash.IsThreeD && splash.MascotRect.Width > 0 && splash.MascotRect.Height > 0)
        {
            MascotVisualState splashState = _host.MascotState
                ?? MascotStateMap.FromQuipEvent(_host.MascotQuips.LastEvent);
            string splashCandidate = UiDebugStepParser.IsNamedCanvasPack(splash.Pack)
                ? splash.Pack.Id
                : (splash.CandidateOverride ?? splash.Pack.ThreeDCandidate).ToString();
            string splashStateName = splashState.ToString();
            return new UiDebugMascot(
                true,
                splashStateName,
                null,
                splashState == MascotVisualState.Sleep,
                _host.StatusVm.Mode.ToString(),
                _host.StatusVm.Phase.ToString(),
                splashCandidate,
                splashStateName,
                splash.FrameHash);
        }

        if (_host.Screen.Mascot is { } threePanel
            && threePanel.IsThreeD
            && threePanel.Rect.Width > 0
            && threePanel.Rect.Height > 0)
        {
            MascotVisualState visual = threePanel.VisualState;
            string stateName = visual.ToString();
            string candidateName = UiDebugStepParser.IsNamedCanvasPack(_host.ActivePack)
                ? _host.ActivePack.Id
                : threePanel.Candidate.ToString();
            return new UiDebugMascot(
                true,
                stateName,
                null,
                visual == MascotVisualState.Sleep,
                _host.StatusVm.Mode.ToString(),
                _host.StatusVm.Phase.ToString(),
                candidateName,
                stateName,
                threePanel.Engine?.FrameHash);
        }

        if (_host.Screen.Status.FooterPack.IsThreeD)
        {
            MascotCandidateId candidate = _host.Screen.Status.FooterPack.ThreeDCandidate;
            for (int i = 0; i < MascotVisualStateInfo.Count; i++)
            {
                var state = (MascotVisualState)i;
                string glyph = MascotCandidates.FooterGlyph(candidate, state).TrimEnd();
                string ascii = MascotCandidates.FooterAsciiGlyph(candidate, state).TrimEnd();
                if (statusRow.Contains(glyph, StringComparison.Ordinal)
                    || statusRow.Contains(ascii, StringComparison.Ordinal))
                {
                    string stateName = state.ToString();
                    return new UiDebugMascot(
                        true,
                        stateName,
                        glyph,
                        state == MascotVisualState.Sleep,
                        _host.StatusVm.Mode.ToString(),
                        _host.StatusVm.Phase.ToString(),
                        candidate.ToString(),
                        stateName);
                }
            }
        }

        string? art = null;
        if (_host.Screen.Mascot is { } panel && panel.Rect.Width > 0 && panel.Rect.Height > 0)
        {
            var rect = new Rect(panel.Rect.X, panel.Rect.Y, panel.Rect.Width, panel.Rect.Height);
            int left = Math.Max(0, rect.X);
            int right = Math.Min(_host.Session.PaintBuffer.Cols, rect.Right);
            int top = Math.Max(0, rect.Y);
            int bottom = Math.Min(_host.Session.PaintBuffer.Rows, rect.Bottom);
            for (int y = top; y < bottom && art is null; y++)
            {
                string row = UiDebugCaptureHelpers.ReadRow(_host.Session.PaintBuffer, left, right - left, y);
                art = UiDebugCaptureHelpers.MatchMascotArt(row);
            }
        }
        else if (MascotModeEnv.Current != MascotMode.Off)
        {
            art = UiDebugCaptureHelpers.MatchMascotArt(statusRow);
        }

        if (art is null)
        {
            return new UiDebugMascot(
                false,
                null,
                null,
                false,
                _host.StatusVm.Mode.ToString(),
                _host.StatusVm.Phase.ToString());
        }

        bool sleeping = UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.SleepingFrames, art);
        string mood;
        if (sleeping)
        {
            mood = nameof(MascotMood.Sleeping);
        }
        else if (UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.ErrorFrames, art)
                 || UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.ErrorBlinkFrames, art))
        {
            mood = nameof(MascotMood.Error);
        }
        else if (UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.SuccessFrames, art)
                 || UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.SuccessBounceFrames, art))
        {
            mood = nameof(MascotMood.Success);
        }
        else if (UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.AwaitingFrames, art)
                 || UiDebugCaptureHelpers.ContainsMascotFrame(AmbientMascot.ApprovalWiggleFrames, art))
        {
            mood = nameof(MascotMood.Awaiting);
        }
        else if (string.Equals(statusMode, nameof(StatusBarMode.Running), StringComparison.Ordinal)
                 || _host.StatusVm.Mode == StatusBarMode.Running)
        {
            mood = nameof(MascotMood.Working);
        }
        else
        {
            mood = nameof(MascotMood.Idle);
        }

        return new UiDebugMascot(
            true,
            mood,
            art,
            sleeping,
            _host.StatusVm.Mode.ToString(),
            _host.StatusVm.Phase.ToString());
    }

    private UiDebugTabs CaptureTabs()
    {
        SessionTabStripPanel? panel = _host.Screen.Tabs;
        TabStripState strip = _host.Store.State.Chat.TabStrip;
        var items = new List<UiDebugTab>(strip.Tabs.Length);
        Rect panelRect = panel?.Rect ?? default;
        TabStripPlan plan = panel?.LastPlan ?? TabStripPlan.Hidden;
        bool present = panel is not null;
        bool visible = panel is not null
            && panel.IsVisible
            && panelRect.Width > 0
            && panelRect.Height > 0
            && plan.IsVisible;

        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = strip.ActiveTabId is { } activeId
                && string.Equals(activeId.Value, tab.SessionId.Value, StringComparison.Ordinal);
            UiDebugRect? rect = null;
            UiDebugRect? closeRect = null;
            if (visible)
            {
                for (int c = 0; c < plan.Cells.Length; c++)
                {
                    TabCell cell = plan.Cells[c];
                    if (cell.Index != i)
                    {
                        continue;
                    }

                    var tabRect = new Rect(panelRect.X + cell.X, panelRect.Y, cell.Width, 1);
                    rect = UiDebugCaptureHelpers.ToDebugRect(tabRect);
                    if (TryFindGlyph(_host.Session.PaintBuffer, tabRect, '×', '✕', out Rect close))
                    {
                        closeRect = UiDebugCaptureHelpers.ToDebugRect(close);
                    }

                    break;
                }
            }

            items.Add(new UiDebugTab(
                i,
                tab.SessionId.Value,
                tab.Title,
                active,
                tab.IsPinned,
                tab.IsDirty,
                tab.HasError,
                tab.ShortStatus,
                rect,
                closeRect));
        }

        return new UiDebugTabs(
            present,
            visible,
            UiDebugCaptureHelpers.ToDebugRect(panelRect),
            strip.ActiveTabId?.Value,
            _host.ActiveSessionId,
            strip.Tabs.Length,
            items);
    }

    private UiDebugSettings CaptureSettings()
    {
        if (!_host.SettingsWindow.Visible)
        {
            return new UiDebugSettings(
                false,
                null,
                0,
                0,
                null,
                0,
                0,
                null,
                null,
                false);
        }

        string? value = _host.SettingsWindow.Editor.IsEditing
            ? _host.SettingsWindow.Editor.EditDraft
            : _host.SettingsWindow.Editor.ThemePreview.Length > 0 ? _host.SettingsWindow.Editor.ThemePreview : null;
        return new UiDebugSettings(
            true,
            _host.SettingsWindow.Editor.CategoryTitle,
            _host.SettingsWindow.Editor.CategoryIndex,
            SettingsCatalog.CategoryTitles.Count,
            null,
            _host.SettingsWindow.Editor.ControlIndex,
            0,
            value,
            string.IsNullOrEmpty(_host.SettingsController.LastError) ? null : _host.SettingsController.LastError,
            _host.SettingsWindow.Editor.IsEditing,
            _host.SettingsWindow.Editor.FocusOnControls,
            _host.SettingsWindow.Editor.IsSearching,
            _host.SettingsWindow.Editor.SearchQuery,
            _host.SettingsWindow.Editor.EditDraft);
    }

    private static List<UiDebugSidebarSection> ExtractSidebarSections(ScreenBuffer buffer, Rect rect)
    {
        var sections = new List<UiDebugSidebarSection>();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return sections;
        }

        int left = Math.Max(0, rect.X);
        int right = Math.Min(buffer.Cols, rect.Right);
        int top = Math.Max(0, rect.Y);
        int bottom = Math.Min(buffer.Rows, rect.Bottom);
        if (left >= right || top >= bottom)
        {
            return sections;
        }

        string? title = null;
        List<string>? lines = null;
        for (int y = top; y < bottom; y++)
        {
            string row = UiDebugCaptureHelpers.ReadRow(buffer, left, right - left, y);
            bool heading = rect.X + 2 >= 0
                && rect.X + 2 < buffer.Cols
                && buffer.Get(rect.X + 2, y).Rune == '●';
            if (heading)
            {
                if (title is not null)
                {
                    sections.Add(new UiDebugSidebarSection(title, lines ?? []));
                }

                int dot = row.IndexOf('●');
                title = (dot >= 0 ? row[(dot + 1)..] : row).Trim();
                lines = [];
                continue;
            }

            if (title is null)
            {
                continue;
            }

            string trimmed = row.Trim();
            if (trimmed.Length == 0 || trimmed == "│")
            {
                continue;
            }

            bool rule = true;
            foreach (char c in trimmed)
            {
                if (c is not ('│' or '─' or ' '))
                {
                    rule = false;
                    break;
                }
            }

            if (rule)
            {
                continue;
            }

            trimmed = trimmed.TrimStart('│').Trim();
            if (trimmed.Length > 0)
            {
                lines!.Add(trimmed);
            }
        }

        if (title is not null)
        {
            sections.Add(new UiDebugSidebarSection(title, lines ?? []));
        }

        return sections;
    }

    private List<string> CaptureGrid()
    {
        var rows = new List<string>(_host.Rows);
        for (int y = 0; y < _host.Rows; y++)
        {
            rows.Add(UiDebugCaptureHelpers.ReadRow(_host.Session.PaintBuffer, 0, _host.Cols, y));
        }

        return rows;
    }

    private static string PanelKind(Panel panel) => panel switch
    {
        ChatTimelinePanel => "timeline",
        ComposerPanel => "composer",
        StatusPanel => "status",
        SideBarPanel => "sidebar",
        SessionTabStripPanel => "tabs",
        CellForgeDockPanel => "dock",
        MascotPanel => "mascot",
        _ => "panel",
    };
}
