using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Screen-space rectangle in cells.</summary>
public readonly record struct UiDebugRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) =>
        x >= X && x < X + Width && y >= Y && y < Y + Height;
}

/// <summary>One panel resolved by the real layout tree.</summary>
public sealed record UiDebugPanel(
    string Id,
    string Kind,
    UiDebugRect Rect,
    UiDebugRect ContentRect,
    bool Visible,
    bool DeclaredVisible,
    bool Focused,
    int Priority,
    int MinWidth,
    int MinHeight);

/// <summary>One seated overlay layer, bottom-to-top order as painted.</summary>
public sealed record UiDebugOverlay(
    string Id,
    UiDebugRect Bounds,
    bool Visible,
    bool Opaque,
    bool HitTransparent,
    bool IsModal);

/// <summary>Overlay stack state: layers, barrier flag, top modal id.</summary>
public sealed record UiDebugOverlays(
    IReadOnlyList<UiDebugOverlay> Layers,
    string? TopModal,
    bool HasModalBarrier);

/// <summary>One queued toast as exposed by the toast overlay.</summary>
public sealed record UiDebugToast(string Id, string Message, string Kind);

/// <summary>Toast queue + painted strip geometry.</summary>
public sealed record UiDebugToasts(
    int Count,
    int Active,
    bool Visible,
    UiDebugRect Bounds,
    IReadOnlyList<UiDebugToast> Items);

/// <summary>Structured GFM table details when a timeline block is a TableBlock.</summary>
public sealed record UiDebugTable(
    string RawText,
    int Columns,
    int BodyRows,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<string> Alignments);

/// <summary>One timeline block with its layout geometry and collapse/tool/approval state.</summary>
public sealed record UiDebugTimelineBlock(
    int Index,
    string Kind,
    long Top,
    int Height,
    bool Expanded,
    bool Collapsible,
    bool HasCollapsibleContent,
    bool Visible,
    UiDebugRect? ScreenRect,
    UiDebugRect? HeaderHit,
    string? ToolName,
    string? ToolStatus,
    string? ApprovalDecision,
    UiDebugTable? Table = null);

/// <summary>Scroll position, viewport window and scrollbar geometry.</summary>
public sealed record UiDebugScroll(
    long ScrollY,
    long EffectiveScrollY,
    bool FollowTail,
    long TotalHeight,
    int ViewportHeight,
    int VisibleFirst,
    int VisibleLast,
    bool ScrollbarVisible,
    int ThumbStart,
    int ThumbLength,
    bool ShowSeparators,
    bool ShowScrollbar);

/// <summary>Timeline view: block list + scroll state.</summary>
public sealed record UiDebugTimelineView(
    int Count,
    IReadOnlyList<UiDebugTimelineBlock> Blocks,
    UiDebugScroll Scroll);

/// <summary>Damage ledger snapshot + the hint decision taken for this frame.</summary>
public sealed record UiDebugDamage(
    string Path,
    UiDebugRect? DirtyRect,
    bool TimelineFullScan,
    IReadOnlyList<UiDebugRect> TimelineRects,
    bool StoreBroad,
    IReadOnlyList<string> StoreIds,
    IReadOnlyList<UiDebugRect> StoreRects,
    IReadOnlyList<UiDebugRect> Hints);

/// <summary>Composer buffer/caret and typing-feedback state.</summary>
public sealed record UiDebugComposer(
    string Text,
    int Cursor,
    int Length,
    int LineCount,
    int QueuedCount,
    bool IsAnimating,
    bool WindowFocused);

/// <summary>One footer segment after projection.</summary>
public sealed record UiDebugStatusSegment(string Text, string Accent, bool FixedPriority);

/// <summary>Painted mascot state plus the StatusViewModel mode/phase behind it.</summary>
public sealed record UiDebugMascot(
    bool Present,
    string? Mood,
    string? Art,
    bool Sleeping,
    string? Mode,
    string? Phase,
    string? Candidate = null,
    string? VisualState = null,
    ulong? FrameHash = null);

/// <summary>Local quip bubble state, pack provenance and painted bubble rect.</summary>
public sealed record UiDebugQuip(
    bool Visible,
    string Text,
    string Mode,
    string Language,
    string PackId,
    string PackName,
    UiDebugRect BubbleRect,
    string? Event = null,
    int? Count = null,
    string? Tool = null);

/// <summary>Welcome splash visibility and its non-overlapping rects.</summary>
public sealed record UiDebugWelcome(
    bool Enabled,
    bool Visible,
    UiDebugRect HeaderRect,
    UiDebugRect MascotRect,
    UiDebugRect BubbleRect,
    UiDebugRect CheatSheetRect,
    string? Backdrop = null,
    string? ArtStyle = null,
    string? WelcomeScene = null,
    string? WelcomeEffects = null,
    string? ResolvedScene = null,
    string? ResolvedEffects = null,
    long? FrameTimeMs = null);

/// <summary>Footer mode, painted row text, segments, parsed facts and mascot state.</summary>
public sealed record UiDebugStatus(
    string Mode,
    string RowText,
    IReadOnlyList<UiDebugStatusSegment> Segments,
    string? VmMode = null,
    string? VmPhase = null,
    long? TokensIn = null,
    long? TokensOut = null,
    int? CachePercent = null,
    double? CostUsd = null,
    int? ContextPercent = null,
    string? TokensText = null,
    string? CacheText = null,
    string? CostText = null,
    UiDebugMascot? Mascot = null);

/// <summary>One sidebar section extracted from the painted sidebar cells.</summary>
public sealed record UiDebugSidebarSection(string Title, IReadOnlyList<string> Lines);

/// <summary>Structured breakdown of the sidebar's TOKENS &amp; CACHE section.</summary>
public sealed record UiDebugTokensCache(
    bool Present,
    string? TokensLine,
    string? CostLine,
    string? CacheLine,
    string? ContextLine,
    long PromptTokens,
    long CacheRead,
    long CacheWrite,
    int CacheHitPercent,
    double CostUsd,
    int ContextPercent,
    int ContextWindow);

/// <summary>Sidebar visibility, projection fields and rendered sections.</summary>
public sealed record UiDebugSidebar(
    bool Present,
    bool Visible,
    UiDebugRect Rect,
    string? SessionTitle,
    string? Model,
    string? Agent,
    long TokensIn,
    long TokensOut,
    double CostUsd,
    long CacheRead,
    long CacheWrite,
    int CacheHitPercent,
    int ContextPercent,
    int ContextWindow,
    IReadOnlyList<string> Files,
    int LspErrors,
    int LspWarnings,
    int McpConnected,
    IReadOnlyList<UiDebugSidebarSection> Sections,
    string? SessionId = null,
    UiDebugTokensCache? TokensCache = null);

/// <summary>One open session tab with its layout and active state.</summary>
public sealed record UiDebugTab(
    int Index,
    string SessionId,
    string Title,
    bool Active,
    bool Pinned,
    bool Dirty,
    bool HasError,
    string Status,
    UiDebugRect? Rect,
    UiDebugRect? CloseRect);

/// <summary>Tab-strip geometry and active session identity.</summary>
public sealed record UiDebugTabs(
    bool Present,
    bool Visible,
    UiDebugRect Rect,
    string? ActiveTabId,
    string? ActiveSessionId,
    int Count,
    IReadOnlyList<UiDebugTab> Items);

/// <summary>Last text written to the clipboard by the debug session.</summary>
public sealed record UiDebugClipboard(string? Text, string? Source, int Count);

/// <summary>Settings overlay state opened by /settings or the settings op.</summary>
public sealed record UiDebugSettings(
    bool Open,
    string? PageTitle,
    int PageIndex,
    int PageCount,
    string? EntryLabel,
    int EntryIndex,
    int EntryCount,
    string? Value,
    string? Error,
    bool Editing,
    bool FocusOnControls = false,
    bool Searching = false,
    string? SearchQuery = null,
    string? EditDraft = null);

/// <summary>Per-frame renderer measurements.</summary>
public sealed record UiDebugRendererStats(
    long AllocBytes,
    double FrameMs,
    int ChangedCells,
    int BytesWritten,
    int BackendWrites);

/// <summary>Resolved cell style plus its theme-role fingerprint.</summary>
public sealed record UiDebugStyle(
    string Role,
    string Fg,
    string Bg,
    string Attrs);

/// <summary>
///     One node of the canonical UI debug tree. Every visible terminal element
///     is represented: screen, panels, overlays, toasts, tabs, timeline
///     blocks/cards, rows, text spans/segments, composer, sidebar, status bar,
///     scrollbars, dialogs, hit regions and style/theme roles.
/// </summary>
public sealed record UiDebugNode(
    string Id,
    string Path,
    string Kind,
    string? Role,
    UiDebugRect Rect,
    UiDebugRect? ClipRect,
    UiDebugRect? ContentRect,
    bool Visible,
    bool Focused,
    int ZOrder,
    bool Modal,
    bool Opaque,
    bool HitTransparent,
    string? HitRegion,
    string? Text,
    UiDebugStyle? Style,
    bool Damaged,
    IReadOnlyList<UiDebugNode> Children);

/// <summary>One painted cell in the optional cell-grid dump.</summary>
public sealed record UiDebugCell(
    int X,
    int Y,
    string Rune,
    int Width,
    string Fg,
    string Bg,
    string Attrs,
    string StyleRole,
    string NodePath);

/// <summary>Hardware cursor visibility and parked position for the frame.</summary>
public readonly record struct UiDebugHardwareCursor(bool Hidden, int? X, int? Y, bool Parked);

/// <summary>One Kitty inline-image placement captured from the real sink for PNG compositing.</summary>
internal sealed record UiDebugKittyImage(int X, int Y, int Cols, int Rows, string PngBase64, int Z = 0);

/// <summary>One complete headless UI snapshot (one JSONL line).</summary>
public sealed record UiDebugSnapshot(
    long Frame,
    string Scenario,
    int Cols,
    int Rows,
    string Theme,
    bool ReducedMotion,
    IReadOnlyList<UiDebugPanel> Panels,
    UiDebugOverlays Overlays,
    UiDebugToasts Toasts,
    UiDebugTimelineView Timeline,
    UiDebugDamage Damage,
    UiDebugComposer Composer,
    UiDebugStatus Status,
    UiDebugSidebar Sidebar,
    UiDebugRendererStats Renderer,
    UiDebugNode Tree,
    IReadOnlyList<string>? Grid,
    IReadOnlyList<UiDebugCell>? CellGrid,
    UiDebugTabs? Tabs = null,
    UiDebugClipboard? Clipboard = null,
    UiDebugSettings? Settings = null,
    UiDebugHardwareCursor? HardwareCursor = null,
    UiDebugQuip? Quip = null,
    UiDebugWelcome? Welcome = null)
{
    internal IReadOnlyList<UiDebugKittyImage>? Images { get; init; }

    internal UiDebugSnapshot WithoutImages() => this with { Images = null };
}

/// <summary>
///     Deterministic JSON writer for <see cref="UiDebugSnapshot" />. Uses
///     <see cref="Utf8JsonWriter" /> only — NativeAOT-safe, zero reflection.
/// </summary>
public static class UiDebugSnapshotJson
{
    public static string Serialize(UiDebugSnapshot snapshot)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            Write(writer, snapshot);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Write(Utf8JsonWriter writer, UiDebugSnapshot snapshot)
    {
        writer.WriteStartObject();
        writer.WriteNumber("frame", snapshot.Frame);
        writer.WriteString("scenario", snapshot.Scenario);
        writer.WriteNumber("cols", snapshot.Cols);
        writer.WriteNumber("rows", snapshot.Rows);
        writer.WriteString("theme", snapshot.Theme);
        writer.WriteBoolean("reducedMotion", snapshot.ReducedMotion);

        writer.WritePropertyName("panels");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Panels.Count; i++)
        {
            UiDebugPanel panel = snapshot.Panels[i];
            writer.WriteStartObject();
            writer.WriteString("id", panel.Id);
            writer.WriteString("kind", panel.Kind);
            WriteRect(writer, "rect", panel.Rect);
            WriteRect(writer, "contentRect", panel.ContentRect);
            writer.WriteBoolean("visible", panel.Visible);
            writer.WriteBoolean("declaredVisible", panel.DeclaredVisible);
            writer.WriteBoolean("focused", panel.Focused);
            writer.WriteNumber("priority", panel.Priority);
            writer.WriteNumber("minWidth", panel.MinWidth);
            writer.WriteNumber("minHeight", panel.MinHeight);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("overlays");
        writer.WriteStartObject();
        writer.WritePropertyName("layers");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Overlays.Layers.Count; i++)
        {
            UiDebugOverlay layer = snapshot.Overlays.Layers[i];
            writer.WriteStartObject();
            writer.WriteString("id", layer.Id);
            WriteRect(writer, "bounds", layer.Bounds);
            writer.WriteBoolean("visible", layer.Visible);
            writer.WriteBoolean("opaque", layer.Opaque);
            writer.WriteBoolean("hitTransparent", layer.HitTransparent);
            writer.WriteBoolean("isModal", layer.IsModal);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteNullableString(writer, "topModal", snapshot.Overlays.TopModal);
        writer.WriteBoolean("hasModalBarrier", snapshot.Overlays.HasModalBarrier);
        writer.WriteEndObject();

        writer.WritePropertyName("toasts");
        writer.WriteStartObject();
        writer.WriteNumber("count", snapshot.Toasts.Count);
        writer.WriteNumber("active", snapshot.Toasts.Active);
        writer.WriteBoolean("visible", snapshot.Toasts.Visible);
        WriteRect(writer, "bounds", snapshot.Toasts.Bounds);
        writer.WritePropertyName("items");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Toasts.Items.Count; i++)
        {
            UiDebugToast toast = snapshot.Toasts.Items[i];
            writer.WriteStartObject();
            writer.WriteString("id", toast.Id);
            writer.WriteString("message", toast.Message);
            writer.WriteString("kind", toast.Kind);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WritePropertyName("timeline");
        writer.WriteStartObject();
        writer.WriteNumber("count", snapshot.Timeline.Count);
        writer.WritePropertyName("scroll");
        writer.WriteStartObject();
        UiDebugScroll scroll = snapshot.Timeline.Scroll;
        writer.WriteNumber("scrollY", scroll.ScrollY);
        writer.WriteNumber("effectiveScrollY", scroll.EffectiveScrollY);
        writer.WriteBoolean("followTail", scroll.FollowTail);
        writer.WriteNumber("totalHeight", scroll.TotalHeight);
        writer.WriteNumber("viewportHeight", scroll.ViewportHeight);
        writer.WriteNumber("visibleFirst", scroll.VisibleFirst);
        writer.WriteNumber("visibleLast", scroll.VisibleLast);
        writer.WriteBoolean("scrollbarVisible", scroll.ScrollbarVisible);
        writer.WriteNumber("thumbStart", scroll.ThumbStart);
        writer.WriteNumber("thumbLength", scroll.ThumbLength);
        writer.WriteBoolean("showSeparators", scroll.ShowSeparators);
        writer.WriteBoolean("showScrollbar", scroll.ShowScrollbar);
        writer.WriteEndObject();

        writer.WritePropertyName("blocks");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Timeline.Blocks.Count; i++)
        {
            UiDebugTimelineBlock block = snapshot.Timeline.Blocks[i];
            writer.WriteStartObject();
            writer.WriteNumber("index", block.Index);
            writer.WriteString("kind", block.Kind);
            writer.WriteNumber("top", block.Top);
            writer.WriteNumber("height", block.Height);
            writer.WriteBoolean("expanded", block.Expanded);
            writer.WriteBoolean("collapsible", block.Collapsible);
            writer.WriteBoolean("hasCollapsibleContent", block.HasCollapsibleContent);
            writer.WriteBoolean("visible", block.Visible);
            WriteNullableRect(writer, "screenRect", block.ScreenRect);
            WriteNullableRect(writer, "headerHit", block.HeaderHit);
            WriteNullableString(writer, "toolName", block.ToolName);
            WriteNullableString(writer, "toolStatus", block.ToolStatus);
            WriteNullableString(writer, "approvalDecision", block.ApprovalDecision);
            if (block.Table is { } table)
            {
                WriteTable(writer, table);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WritePropertyName("damage");
        writer.WriteStartObject();
        writer.WriteString("path", snapshot.Damage.Path);
        WriteNullableRect(writer, "dirtyRect", snapshot.Damage.DirtyRect);
        writer.WriteBoolean("timelineFullScan", snapshot.Damage.TimelineFullScan);
        WriteRects(writer, "timelineRects", snapshot.Damage.TimelineRects);
        writer.WriteBoolean("storeBroad", snapshot.Damage.StoreBroad);
        writer.WritePropertyName("storeIds");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Damage.StoreIds.Count; i++)
        {
            writer.WriteStringValue(snapshot.Damage.StoreIds[i]);
        }

        writer.WriteEndArray();
        WriteRects(writer, "storeRects", snapshot.Damage.StoreRects);
        WriteRects(writer, "hints", snapshot.Damage.Hints);
        writer.WriteEndObject();

        writer.WritePropertyName("composer");
        writer.WriteStartObject();
        UiDebugComposer composer = snapshot.Composer;
        writer.WriteString("text", composer.Text);
        writer.WriteNumber("cursor", composer.Cursor);
        writer.WriteNumber("length", composer.Length);
        writer.WriteNumber("lineCount", composer.LineCount);
        writer.WriteNumber("queuedCount", composer.QueuedCount);
        writer.WriteBoolean("isAnimating", composer.IsAnimating);
        writer.WriteBoolean("windowFocused", composer.WindowFocused);
        writer.WriteEndObject();

        writer.WritePropertyName("status");
        writer.WriteStartObject();
        UiDebugStatus status = snapshot.Status;
        writer.WriteString("mode", status.Mode);
        writer.WriteString("rowText", status.RowText);
        WriteNullableString(writer, "vmMode", status.VmMode);
        WriteNullableString(writer, "vmPhase", status.VmPhase);
        WriteNullableNumber(writer, "tokensIn", status.TokensIn);
        WriteNullableNumber(writer, "tokensOut", status.TokensOut);
        WriteNullableNumber(writer, "cachePercent", status.CachePercent);
        WriteNullableNumber(writer, "costUsd", status.CostUsd);
        WriteNullableNumber(writer, "contextPercent", status.ContextPercent);
        WriteNullableString(writer, "tokensText", status.TokensText);
        WriteNullableString(writer, "cacheText", status.CacheText);
        WriteNullableString(writer, "costText", status.CostText);
        if (status.Mascot is { } mascot)
        {
            writer.WritePropertyName("mascot");
            writer.WriteStartObject();
            writer.WriteBoolean("present", mascot.Present);
            WriteNullableString(writer, "mood", mascot.Mood);
            WriteNullableString(writer, "art", mascot.Art);
            writer.WriteBoolean("sleeping", mascot.Sleeping);
            WriteNullableString(writer, "mode", mascot.Mode);
            WriteNullableString(writer, "phase", mascot.Phase);
            WriteNullableString(writer, "candidate", mascot.Candidate);
            WriteNullableString(writer, "visualState", mascot.VisualState);
            if (mascot.FrameHash is { } frameHash)
            {
                writer.WriteNumber("frameHash", frameHash);
            }
            else
            {
                writer.WriteNull("frameHash");
            }

            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("mascot");
        }

        writer.WritePropertyName("segments");
        writer.WriteStartArray();
        for (int i = 0; i < status.Segments.Count; i++)
        {
            UiDebugStatusSegment segment = status.Segments[i];
            writer.WriteStartObject();
            writer.WriteString("text", segment.Text);
            writer.WriteString("accent", segment.Accent);
            writer.WriteBoolean("fixedPriority", segment.FixedPriority);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WritePropertyName("sidebar");
        writer.WriteStartObject();
        UiDebugSidebar sidebar = snapshot.Sidebar;
        writer.WriteBoolean("present", sidebar.Present);
        writer.WriteBoolean("visible", sidebar.Visible);
        WriteRect(writer, "rect", sidebar.Rect);
        WriteNullableString(writer, "sessionTitle", sidebar.SessionTitle);
        WriteNullableString(writer, "sessionId", sidebar.SessionId);
        WriteNullableString(writer, "model", sidebar.Model);
        WriteNullableString(writer, "agent", sidebar.Agent);
        writer.WriteNumber("tokensIn", sidebar.TokensIn);
        writer.WriteNumber("tokensOut", sidebar.TokensOut);
        writer.WriteNumber("costUsd", sidebar.CostUsd);
        writer.WriteNumber("cacheRead", sidebar.CacheRead);
        writer.WriteNumber("cacheWrite", sidebar.CacheWrite);
        writer.WriteNumber("cacheHitPercent", sidebar.CacheHitPercent);
        writer.WriteNumber("contextPercent", sidebar.ContextPercent);
        writer.WriteNumber("contextWindow", sidebar.ContextWindow);
        writer.WritePropertyName("files");
        writer.WriteStartArray();
        for (int i = 0; i < sidebar.Files.Count; i++)
        {
            writer.WriteStringValue(sidebar.Files[i]);
        }

        writer.WriteEndArray();
        writer.WriteNumber("lspErrors", sidebar.LspErrors);
        writer.WriteNumber("lspWarnings", sidebar.LspWarnings);
        writer.WriteNumber("mcpConnected", sidebar.McpConnected);
        writer.WritePropertyName("sections");
        writer.WriteStartArray();
        for (int i = 0; i < sidebar.Sections.Count; i++)
        {
            UiDebugSidebarSection section = sidebar.Sections[i];
            writer.WriteStartObject();
            writer.WriteString("title", section.Title);
            writer.WritePropertyName("lines");
            writer.WriteStartArray();
            for (int line = 0; line < section.Lines.Count; line++)
            {
                writer.WriteStringValue(section.Lines[line]);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (sidebar.TokensCache is { } tokensCache)
        {
            writer.WritePropertyName("tokensCache");
            writer.WriteStartObject();
            writer.WriteBoolean("present", tokensCache.Present);
            WriteNullableString(writer, "tokensLine", tokensCache.TokensLine);
            WriteNullableString(writer, "costLine", tokensCache.CostLine);
            WriteNullableString(writer, "cacheLine", tokensCache.CacheLine);
            WriteNullableString(writer, "contextLine", tokensCache.ContextLine);
            writer.WriteNumber("promptTokens", tokensCache.PromptTokens);
            writer.WriteNumber("cacheRead", tokensCache.CacheRead);
            writer.WriteNumber("cacheWrite", tokensCache.CacheWrite);
            writer.WriteNumber("cacheHitPercent", tokensCache.CacheHitPercent);
            writer.WriteNumber("costUsd", tokensCache.CostUsd);
            writer.WriteNumber("contextPercent", tokensCache.ContextPercent);
            writer.WriteNumber("contextWindow", tokensCache.ContextWindow);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("tokensCache");
        }

        writer.WriteEndObject();

        writer.WritePropertyName("renderer");
        writer.WriteStartObject();
        UiDebugRendererStats renderer = snapshot.Renderer;
        writer.WriteNumber("allocBytes", renderer.AllocBytes);
        writer.WriteNumber("frameMs", renderer.FrameMs);
        writer.WriteNumber("changedCells", renderer.ChangedCells);
        writer.WriteNumber("bytesWritten", renderer.BytesWritten);
        writer.WriteNumber("backendWrites", renderer.BackendWrites);
        writer.WriteEndObject();

        writer.WritePropertyName("tree");
        WriteNode(writer, snapshot.Tree);

        if (snapshot.Tabs is { } tabs)
        {
            writer.WritePropertyName("tabs");
            writer.WriteStartObject();
            writer.WriteBoolean("present", tabs.Present);
            writer.WriteBoolean("visible", tabs.Visible);
            WriteRect(writer, "rect", tabs.Rect);
            WriteNullableString(writer, "activeTabId", tabs.ActiveTabId);
            WriteNullableString(writer, "activeSessionId", tabs.ActiveSessionId);
            writer.WriteNumber("count", tabs.Count);
            writer.WritePropertyName("items");
            writer.WriteStartArray();
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                UiDebugTab tab = tabs.Items[i];
                writer.WriteStartObject();
                writer.WriteNumber("index", tab.Index);
                writer.WriteString("sessionId", tab.SessionId);
                writer.WriteString("title", tab.Title);
                writer.WriteBoolean("active", tab.Active);
                writer.WriteBoolean("pinned", tab.Pinned);
                writer.WriteBoolean("dirty", tab.Dirty);
                writer.WriteBoolean("hasError", tab.HasError);
                writer.WriteString("status", tab.Status);
                WriteNullableRect(writer, "rect", tab.Rect);
                WriteNullableRect(writer, "closeRect", tab.CloseRect);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (snapshot.Clipboard is { } clipboard)
        {
            writer.WritePropertyName("clipboard");
            writer.WriteStartObject();
            WriteNullableString(writer, "text", clipboard.Text);
            WriteNullableString(writer, "source", clipboard.Source);
            writer.WriteNumber("count", clipboard.Count);
            writer.WriteEndObject();
        }

        if (snapshot.Settings is { } settings)
        {
            writer.WritePropertyName("settings");
            writer.WriteStartObject();
            writer.WriteBoolean("open", settings.Open);
            WriteNullableString(writer, "pageTitle", settings.PageTitle);
            writer.WriteNumber("pageIndex", settings.PageIndex);
            writer.WriteNumber("pageCount", settings.PageCount);
            WriteNullableString(writer, "entryLabel", settings.EntryLabel);
            writer.WriteNumber("entryIndex", settings.EntryIndex);
            writer.WriteNumber("entryCount", settings.EntryCount);
            WriteNullableString(writer, "value", settings.Value);
            WriteNullableString(writer, "error", settings.Error);
            writer.WriteBoolean("editing", settings.Editing);
            writer.WriteBoolean("focusOnControls", settings.FocusOnControls);
            writer.WriteBoolean("searching", settings.Searching);
            WriteNullableString(writer, "searchQuery", settings.SearchQuery);
            WriteNullableString(writer, "editDraft", settings.EditDraft);
            writer.WriteEndObject();
        }

        if (snapshot.HardwareCursor is { } hardwareCursor)
        {
            writer.WritePropertyName("hardwareCursor");
            writer.WriteStartObject();
            writer.WriteBoolean("hidden", hardwareCursor.Hidden);
            WriteNullableNumber(writer, "x", hardwareCursor.X);
            WriteNullableNumber(writer, "y", hardwareCursor.Y);
            writer.WriteBoolean("parked", hardwareCursor.Parked);
            writer.WriteEndObject();
        }

        if (snapshot.Quip is { } quip)
        {
            writer.WritePropertyName("quip");
            writer.WriteStartObject();
            writer.WriteBoolean("visible", quip.Visible);
            writer.WriteString("text", quip.Text);
            writer.WriteString("mode", quip.Mode);
            writer.WriteString("language", quip.Language);
            writer.WriteString("packId", quip.PackId);
            writer.WriteString("packName", quip.PackName);
            if (quip.Event is { } quipEvent)
                writer.WriteString("event", quipEvent);
            if (quip.Count is { } quipCount)
                writer.WriteNumber("count", quipCount);
            if (quip.Tool is { } quipTool)
                writer.WriteString("tool", quipTool);
            WriteRect(writer, "bubbleRect", quip.BubbleRect);
            writer.WriteEndObject();
        }

        if (snapshot.Welcome is { } welcome)
        {
            writer.WritePropertyName("welcome");
            writer.WriteStartObject();
            writer.WriteBoolean("enabled", welcome.Enabled);
            writer.WriteBoolean("visible", welcome.Visible);
            WriteRect(writer, "headerRect", welcome.HeaderRect);
            WriteRect(writer, "mascotRect", welcome.MascotRect);
            WriteRect(writer, "bubbleRect", welcome.BubbleRect);
            WriteRect(writer, "cheatSheetRect", welcome.CheatSheetRect);
            if (welcome.Backdrop is { } backdrop)
                writer.WriteString("backdrop", backdrop);
            if (welcome.ArtStyle is { } artStyle)
                writer.WriteString("artStyle", artStyle);
            if (welcome.WelcomeScene is { } welcomeScene)
                writer.WriteString("welcomeScene", welcomeScene);
            if (welcome.WelcomeEffects is { } welcomeEffects)
                writer.WriteString("welcomeEffects", welcomeEffects);
            if (welcome.ResolvedScene is { } resolvedScene)
                writer.WriteString("resolvedScene", resolvedScene);
            if (welcome.ResolvedEffects is { } resolvedEffects)
                writer.WriteString("resolvedEffects", resolvedEffects);
            if (welcome.FrameTimeMs is { } frameTimeMs)
                writer.WriteNumber("frameTimeMs", frameTimeMs);
            writer.WriteEndObject();
        }

        if (snapshot.Images is { Count: > 0 } images)
        {
            writer.WritePropertyName("images");
            writer.WriteStartArray();
            for (int i = 0; i < images.Count; i++)
            {
                UiDebugKittyImage image = images[i];
                writer.WriteStartObject();
                writer.WriteNumber("x", image.X);
                writer.WriteNumber("y", image.Y);
                writer.WriteNumber("cols", image.Cols);
                writer.WriteNumber("rows", image.Rows);
                writer.WriteNumber("z", image.Z);
                writer.WriteString("pngBase64", image.PngBase64);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (snapshot.Grid is not null)
        {
            writer.WritePropertyName("grid");
            writer.WriteStartArray();
            for (int i = 0; i < snapshot.Grid.Count; i++)
            {
                writer.WriteStringValue(snapshot.Grid[i]);
            }

            writer.WriteEndArray();
        }

        if (snapshot.CellGrid is not null)
        {
            writer.WritePropertyName("cellGrid");
            writer.WriteStartArray();
            for (int i = 0; i < snapshot.CellGrid.Count; i++)
            {
                UiDebugCell cell = snapshot.CellGrid[i];
                writer.WriteStartObject();
                writer.WriteNumber("x", cell.X);
                writer.WriteNumber("y", cell.Y);
                writer.WriteString("rune", cell.Rune);
                writer.WriteNumber("width", cell.Width);
                writer.WriteString("fg", cell.Fg);
                writer.WriteString("bg", cell.Bg);
                writer.WriteString("attrs", cell.Attrs);
                writer.WriteString("styleRole", cell.StyleRole);
                writer.WriteString("nodePath", cell.NodePath);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteNode(Utf8JsonWriter writer, UiDebugNode node)
    {
        writer.WriteStartObject();
        writer.WriteString("id", node.Id);
        writer.WriteString("path", node.Path);
        writer.WriteString("kind", node.Kind);
        WriteNullableString(writer, "role", node.Role);
        WriteRect(writer, "rect", node.Rect);
        WriteNullableRect(writer, "clipRect", node.ClipRect);
        WriteNullableRect(writer, "contentRect", node.ContentRect);
        writer.WriteBoolean("visible", node.Visible);
        writer.WriteBoolean("focused", node.Focused);
        writer.WriteNumber("zOrder", node.ZOrder);
        writer.WriteBoolean("modal", node.Modal);
        writer.WriteBoolean("opaque", node.Opaque);
        writer.WriteBoolean("hitTransparent", node.HitTransparent);
        WriteNullableString(writer, "hitRegion", node.HitRegion);
        WriteNullableString(writer, "text", node.Text);
        if (node.Style is { } style)
        {
            writer.WritePropertyName("style");
            writer.WriteStartObject();
            writer.WriteString("role", style.Role);
            writer.WriteString("fg", style.Fg);
            writer.WriteString("bg", style.Bg);
            writer.WriteString("attrs", style.Attrs);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("style");
        }

        writer.WriteBoolean("damaged", node.Damaged);
        writer.WritePropertyName("children");
        writer.WriteStartArray();
        for (int i = 0; i < node.Children.Count; i++)
        {
            WriteNode(writer, node.Children[i]);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteTable(Utf8JsonWriter writer, UiDebugTable table)
    {
        writer.WritePropertyName("table");
        writer.WriteStartObject();
        writer.WriteString("rawText", table.RawText);
        writer.WriteNumber("columns", table.Columns);
        writer.WriteNumber("bodyRows", table.BodyRows);
        writer.WritePropertyName("headers");
        writer.WriteStartArray();
        for (int i = 0; i < table.Headers.Count; i++)
        {
            writer.WriteStringValue(table.Headers[i]);
        }

        writer.WriteEndArray();
        writer.WritePropertyName("rows");
        writer.WriteStartArray();
        for (int r = 0; r < table.Rows.Count; r++)
        {
            writer.WriteStartArray();
            IReadOnlyList<string> row = table.Rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                writer.WriteStringValue(row[c]);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WritePropertyName("alignments");
        writer.WriteStartArray();
        for (int i = 0; i < table.Alignments.Count; i++)
        {
            writer.WriteStringValue(table.Alignments[i]);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, long? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteRect(Utf8JsonWriter writer, string name, UiDebugRect rect)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteNumber("x", rect.X);
        writer.WriteNumber("y", rect.Y);
        writer.WriteNumber("w", rect.Width);
        writer.WriteNumber("h", rect.Height);
        writer.WriteEndObject();
    }

    private static void WriteNullableRect(Utf8JsonWriter writer, string name, UiDebugRect? rect)
    {
        writer.WritePropertyName(name);
        if (rect is { } value)
        {
            writer.WriteStartObject();
            writer.WriteNumber("x", value.X);
            writer.WriteNumber("y", value.Y);
            writer.WriteNumber("w", value.Width);
            writer.WriteNumber("h", value.Height);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static void WriteRects(Utf8JsonWriter writer, string name, IReadOnlyList<UiDebugRect> rects)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        for (int i = 0; i < rects.Count; i++)
        {
            UiDebugRect rect = rects[i];
            writer.WriteStartObject();
            writer.WriteNumber("x", rect.X);
            writer.WriteNumber("y", rect.Y);
            writer.WriteNumber("w", rect.Width);
            writer.WriteNumber("h", rect.Height);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}
