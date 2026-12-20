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
    string? ApprovalDecision);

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

/// <summary>Footer mode, painted row text and segments.</summary>
public sealed record UiDebugStatus(
    string Mode,
    string RowText,
    IReadOnlyList<UiDebugStatusSegment> Segments);

/// <summary>One sidebar section extracted from the painted sidebar cells.</summary>
public sealed record UiDebugSidebarSection(string Title, IReadOnlyList<string> Lines);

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
    IReadOnlyList<UiDebugSidebarSection> Sections);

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
    IReadOnlyList<UiDebugCell>? CellGrid);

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
        writer.WriteString("mode", snapshot.Status.Mode);
        writer.WriteString("rowText", snapshot.Status.RowText);
        writer.WritePropertyName("segments");
        writer.WriteStartArray();
        for (int i = 0; i < snapshot.Status.Segments.Count; i++)
        {
            UiDebugStatusSegment segment = snapshot.Status.Segments[i];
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
