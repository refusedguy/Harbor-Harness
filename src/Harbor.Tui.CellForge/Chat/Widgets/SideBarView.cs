using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.State;
using Harbor.Abstractions.Models;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>MCP server connectivity for the sidebar widget.</summary>
public enum McpServerState : byte
{
    Connected = 0,
    Connecting = 1,
    Error = 2,
}

/// <summary>One MCP server row of the sidebar.</summary>
public sealed record McpServerStatus(string Name, McpServerState State);

/// <summary>
///     What one MCP server row paints — its glyph and colour, owned by the
///     state (State pattern, #1550). <c>PaintMcp</c> used to carry the
///     mapping as an inline switch over <see cref="McpServerState" />:
///     painting behaviour derived from internal state, every pixel pair
///     living as an arm of the paint method — and each new status meaning a
///     fresh edit to the painter. Now each state owns one instance of this
///     record and the painter asks the state for its row. Adding a status is
///     one enum member plus one table entry below, PaintMcp untouched;
///     pixels are identical to the switch it replaced.
/// </summary>
/// <remarks>
///     The three instances are the pixels; the frozen table is the only
///     state → visual declaration, built once — no per-lookup
///     allocation on the paint hot path. An out-of-range byte throws (fail
///     fast) instead of silently painting as some other state; the byte is
///     only ever produced inside this file, so the throw fires on corrupted
///     data only.
/// </remarks>
public sealed record McpServerStateVisual(char Glyph, PackedColor Color)
{
    /// <summary>Established session: filled dot, success colour.</summary>
    public static readonly McpServerStateVisual Connected = new('●', ChatPalette.Success);

    /// <summary>Handshake in flight: half-filled dot, warning colour.</summary>
    public static readonly McpServerStateVisual Connecting = new('◐', ChatPalette.Warning);

    /// <summary>Unreachable or failed: filled dot, error colour.</summary>
    public static readonly McpServerStateVisual Error = new('●', ChatPalette.Error);

    private static readonly FrozenDictionary<McpServerState, McpServerStateVisual> ByState =
        new Dictionary<McpServerState, McpServerStateVisual>(3)
        {
            [McpServerState.Connected] = Connected,
            [McpServerState.Connecting] = Connecting,
            [McpServerState.Error] = Error,
        }.ToFrozenDictionary();

    /// <summary>The visual this state paints with. An undefined byte throws.</summary>
    public static McpServerStateVisual Of(McpServerState state) => ByState[state];
}

/// <summary>
/// Immutable sidebar snapshot — session info, token counter, model, modified
/// files, LSP/MCP health, and the full session list. The host refreshes the
/// instance; the sidebar itself holds no state (pure paint function).
/// </summary>
public sealed record SideBarState(
    string? SessionTitle = null,
    string? SessionId = null,
    string? Model = null,
    long TokensIn = 0,
    long TokensOut = 0,
    double CostUsd = 0,
    IReadOnlyList<string>? ModifiedFiles = null,
    int LspErrors = 0,
    int LspWarnings = 0,
    IReadOnlyList<McpServerStatus>? McpServers = null,
    SessionId? ActiveSessionId = null,
    IReadOnlyList<SessionInfo>? Sessions = null,
    string? Agent = null,
    int MessageCount = 0,
    int ContextWindow = 0,
    long TokensCacheRead = 0,
    long TokensCacheWrite = 0,
    int TraceErrors = 0,
    int TraceDebug = 0,
    string? Directory = null,
    string? DirectoryDisplay = null,
    long ContextTokens = 0,
    TokenDetailMode TokenDetail = TokenDetailMode.Compact)
{
    /// <summary>Static «nothing to show» snapshot.</summary>
    public static readonly SideBarState Empty = new();

    /// <summary>Current context occupancy percent; never derived from cumulative totals.</summary>
    public int ContextPercent => ContextWindow > 0 ? ContextUsage.PercentUsed(ContextTokens, ContextWindow) : 0;
}

/// <summary>One plugin-contributed sidebar line (title row → value row).</summary>
public sealed record SideBarLine(string Title, string Value);

/// <summary>
/// Named mount point for a sidebar slot (opencode sidebar parity, #1181):
/// <see cref="Content" /> sections flow below the built-in sections (every
/// contributor paints, ordered by <see cref="SideBarSlot.Order" />),
/// <see cref="Footer" /> is single-winner (lowest order wins, registration
/// order breaks ties) pinned to the bottom rows — the same contract as
/// opencode's <c>sidebar_content</c> / <c>sidebar_footer</c> slots.
/// </summary>
public enum SideBarSlotPoint : byte
{
    /// <summary>Flowing section below the built-ins (multi-contributor).</summary>
    Content = 0,

    /// <summary>Pinned bottom block (single winner).</summary>
    Footer = 1,
}

/// <summary>
/// Plugin-extensible sidebar slot (widgets §3.x): a section title plus a
/// pure line provider evaluated per paint. Providers must not allocate
/// heavily — they run every paint frame while the sidebar is visible.
/// <see cref="Point" /> selects the opencode-parity mount point
/// (<c>sidebar_content</c> vs <c>sidebar_footer</c>); <see cref="Order" />
/// sorts contributors (and picks the footer winner). Both default to the
/// pre-#1181 behaviour (flowing content, order 100), so existing call sites
/// — and their goldens — compile and paint unchanged.
/// </summary>
public sealed record SideBarSlot(
    string Title,
    Func<SideBarState, IReadOnlyList<SideBarLine>> Lines,
    SideBarSlotPoint Point = SideBarSlotPoint.Content,
    int Order = 100);

/// <summary>
/// Right sidebar (OpenCode/Kilo pattern): a 42-column context panel shown
/// automatically on wide terminals. Pure paint over <see cref="SideBarState" />
/// — the host decides placement via <see cref="SideBarLayout.ComputeArea" />
/// and refreshes state; the view draws session info, token counter, model,
/// modified files, LSP health, MCP servers, and any registered slots.
/// </summary>
public static class SideBarView
{
    private const char SectionDot = '●';
    private const int ContextBarCells = 6;
    private const string FractionBlocks = "▏▎▍▌▋▊▉█";

    /// <summary>True when (col, row) lands on the sidebar header/title row.</summary>
    public static bool TryHitHeader(Rect rect, int col, int row) =>
        rect.Width > 0 && rect.Height > 0 && row == rect.Y && col >= rect.X && col < rect.Right;

    /// <summary>Paints the sidebar into <paramref name="rect" />. Tiny rects are skipped.</summary>
    public static void Paint(ScreenBuffer buffer, Rect rect, SideBarState state, IReadOnlyList<SideBarSlot>? extraSlots = null)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        rect = ClampTo(buffer, rect);
        var fillStyle = new CellStyle(bg: ChatPalette.Panel);
        buffer.Fill(rect, Cell.From(new Rune(' '), fillStyle));

        // Left hairline — the sidebar's separator from the chat column. It
        // always runs the full resolved height to the viewport floor, including
        // tiny glide frames where only the border fit.
        var borderStyle = new CellStyle(ChatPalette.Border, ChatPalette.Panel);
        for (int row = rect.Y; row < rect.Bottom; row++)
        {
            buffer.At(rect.X, row) = Cell.From(new Rune('│'), borderStyle);
        }

        // Small rects during the sidebar show/hide glide still get the panel
        // fill and border above; skip the section chrome until enough room.
        if (rect.Width < 12 || rect.Height < 6)
        {
            return;
        }

        int labelX = rect.X + 2;
        int innerW = rect.Width - 3; // border + padding + right margin
        var labelStyle = ChatPalette.Dim;
        var valueStyle = ChatPalette.ToolArgs;
        var headingStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);

        // Panel title row (chrome pattern: thin title + rule, same as INPUT):
        // starts right after the divider so feed separators and the CONTEXT
        // rule read as one continuous line across the divider.
        PanelChrome.PaintTitleRow(buffer, rect.X + 1, rect.Y, rect.Width - 2, PanelChrome.SidebarTitle);

        int y = rect.Y + 1;
        if (y >= rect.Bottom)
        {
            return;
        }

        var painter = new SidebarPainter(buffer, rect, labelX, innerW, labelStyle, valueStyle, headingStyle) { Y = y };

        painter.PaintSession(state);

        painter.PaintDirectory(state);

        painter.PaintModel(state);

        painter.PaintAgent(state);

        painter.PaintTokens(state);

        painter.PaintModifiedFiles(state);

        painter.PaintDiagnostics(state);

        painter.PaintMcp(state);

        painter.PaintTrace(state);

        // O12 steal (epic #1155, opencode sidebar.tsx): named slot points —
        // content sections flow, the footer winner pins to the bottom, and an
        // overlay scrollbar marks clipped content without shifting layout.
        // With no slots and no clipping this is a no-op: the paint below is
        // byte-identical to the pre-#1181 path.
        int contentStart = rect.Y + 1;
        painter.PaintContentSlots(state, extraSlots);
        int contentEnd = painter.Y;
        int footerTop = painter.PaintFooterSlot(state, extraSlots);
        painter.PaintOverlayScrollbar(contentStart, contentEnd, footerTop);
    }

    /// <summary>Stateful section painter threading the row cursor through sidebar sections.</summary>
    /// <remarks>Struct (not class): instantiated per frame on the paint hot
    /// path, a class here cost 88 B/frame and broke the allocation-free
    /// steady-frame budget (RendererMoatPerfTests).</remarks>
    private struct SidebarPainter(
        ScreenBuffer buffer,
        Rect rect,
        int labelX,
        int innerW,
        CellStyle labelStyle,
        CellStyle valueStyle,
        CellStyle headingStyle)
    {
        public int Y;

        /// <summary>
        /// List rows clipped away by caps this frame. Feeds the overlay
        /// scrollbar total (<c>painted + clipped</c>); zero on a fitting
        /// frame, so the scrollbar stays hidden and the buffer untouched.
        /// Item-counted (not row-counted) — the scrollbar is a clipped-below
        /// indicator, and its hidden-iff-fits signal is exact.
        /// </summary>
        public int Clipped;

        public void PaintSession(SideBarState state)
        {
            // ── Session ────────────────────────────────────────────────────────
            Y = Section(buffer, rect, labelX, Y, "SESSION", headingStyle);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, (state.SessionTitle ?? "(no session)").AsSpan(), valueStyle);
            ReadOnlySpan<char> shortId = ShortId(state.SessionId);
            if (!shortId.IsEmpty)
            {
                Y = ValueLine(buffer, rect, labelX, Y, innerW, shortId, labelStyle);
            }

            if (state.MessageCount > 0)
            {
                Span<char> msgBuf = stackalloc char[24];
                int msgLen = FormatWithSuffix(state.MessageCount, state.MessageCount == 1 ? " msg" : " msgs", msgBuf);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, msgBuf[..msgLen], labelStyle);
            }
        }

        public void PaintDirectory(SideBarState state)
        {
            string? display = !string.IsNullOrWhiteSpace(state.DirectoryDisplay)
                ? state.DirectoryDisplay
                : TailTruncateDirectory(state.Directory, 36);
            if (string.IsNullOrWhiteSpace(display))
            {
                return;
            }

            Y = Section(buffer, rect, labelX, Y, "DIRECTORY", headingStyle);
            Y = TailValueLine(buffer, rect, labelX, Y, innerW, display.AsSpan(), valueStyle);
        }

        public void PaintModel(SideBarState state)
        {
            // ── Model ──────────────────────────────────────────────────────────
            Y = Section(buffer, rect, labelX, Y, "MODEL", headingStyle);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, (state.Model ?? "—").AsSpan(), valueStyle);
        }

        public void PaintAgent(SideBarState state)
        {
            // ── Agent ──────────────────────────────────────────────────────────
            Y = Section(buffer, rect, labelX, Y, "AGENT", headingStyle);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, (state.Agent ?? "—").AsSpan(), valueStyle);
        }

        public void PaintTokens(SideBarState state)
        {
            // ── Tokens & cache ─────────────────────────────────────────────────
            Y = Section(buffer, rect, labelX, Y, "TOKENS & CACHE", headingStyle);
            var tokenStyle = new CellStyle(ChatPalette.Muted);
            if (state.TokenDetail == TokenDetailMode.Detailed)
            {
                PaintTokensDetailed(state, tokenStyle);
                return;
            }

            Span<char> tokenBuf = stackalloc char[24];
            int tokenLen = FormatTokensLine(state.TokensIn, state.TokensOut, tokenBuf);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, tokenBuf[..tokenLen], tokenStyle);
            if (state.CostUsd > 0)
            {
                Span<char> costBuf = stackalloc char[16];
                int costLen = FormatCostUsd(state.CostUsd, costBuf);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, costBuf[..costLen], tokenStyle);
            }

            if (state.TokensCacheRead + state.TokensCacheWrite > 0)
            {
                long totalPrompt = state.TokensIn + state.TokensCacheRead + state.TokensCacheWrite;
                int hit = totalPrompt <= 0
                    ? 0
                    : (int)Math.Round(state.TokensCacheRead * 100.0 / totalPrompt, MidpointRounding.AwayFromZero);
                Span<char> cacheBuf = stackalloc char[16];
                "cache ".AsSpan().CopyTo(cacheBuf);
                int cacheLen = 6;
                cacheLen += AppendDigits(hit, cacheBuf[cacheLen..]);
                if (cacheLen < cacheBuf.Length)
                {
                    cacheBuf[cacheLen++] = '%';
                }

                Y = ValueLine(buffer, rect, labelX, Y, innerW, cacheBuf[..cacheLen], tokenStyle);
            }

            if (state.ContextWindow > 0)
            {
                // Current context occupancy (the sidebar matches the footer's ctx cell).
                PaintContextPercent(state.ContextPercent, tokenStyle);
            }
        }

        private void PaintTokensDetailed(SideBarState state, CellStyle tokenStyle)
        {
            Span<char> line = stackalloc char[48];
            int len = AppendLabeledCount("in ", state.TokensIn, line);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, line[..len], tokenStyle);
            len = AppendLabeledCount("out ", state.TokensOut, line);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, line[..len], tokenStyle);
            len = AppendLabeledCount("cache read ", state.TokensCacheRead, line);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, line[..len], tokenStyle);
            len = AppendLabeledCount("cache write ", state.TokensCacheWrite, line);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, line[..len], tokenStyle);

            long totalPrompt = state.TokensIn + state.TokensCacheRead + state.TokensCacheWrite;
            int hit = totalPrompt <= 0
                ? 0
                : (int)Math.Round(state.TokensCacheRead * 100.0 / totalPrompt, MidpointRounding.AwayFromZero);
            "cache hit ".AsSpan().CopyTo(line);
            len = 10;
            len += AppendDigits(hit, line[len..]);
            if (len < line.Length)
            {
                line[len++] = '%';
            }

            Y = ValueLine(buffer, rect, labelX, Y, innerW, line[..len], tokenStyle);

            if (state.ContextWindow > 0)
            {
                PaintContextPercent(state.ContextPercent, tokenStyle);
            }

            if (state.CostUsd > 0)
            {
                Span<char> costBuf = stackalloc char[16];
                int costLen = FormatCostUsd(state.CostUsd, costBuf);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, costBuf[..costLen], tokenStyle);
            }
        }

        private void PaintContextPercent(int pct, CellStyle tokenStyle)
        {
            if (Y >= rect.Bottom - 1)
            {
                Y++;
                return;
            }

            Span<char> head = stackalloc char[24];
            "ctx ".AsSpan().CopyTo(head);
            int len = 4;
            len += AppendDigits(pct, head[len..]);
            if (len < head.Length)
            {
                head[len++] = '%';
            }

            if (len < head.Length)
            {
                head[len++] = ' ';
            }

            int headX = labelX + 1;
            buffer.SetText(headX, Y, head[..len], tokenStyle);
            int barX = headX + UnicodeWidth.Width(head[..len]);
            int maxCells = Math.Max(0, innerW - 1 - len);
            int cells = Math.Min(ContextBarCells, maxCells);
            int eighths = Math.Clamp(
                (int)Math.Round(Math.Clamp(pct, 0, 100) * (ContextBarCells * 8) / 100.0, MidpointRounding.AwayFromZero),
                0,
                ContextBarCells * 8);
            var barStyle = new CellStyle(ContextGaugeColor(pct));
            Span<char> glyph = stackalloc char[1];
            for (int i = 0; i < cells; i++)
            {
                int part = Math.Clamp(eighths - (i * 8), 0, 8);
                glyph[0] = part == 0 ? ' ' : FractionBlocks[part - 1];
                buffer.SetText(barX + i, Y, glyph, barStyle);
            }

            Y++;
        }

        private static PackedColor ContextGaugeColor(int pct)
        {
            double ratio = pct / 100.0;
            return ratio >= ContextUsage.DangerThreshold ? ChatPalette.Error
                : ratio >= ContextUsage.WarnThreshold ? ChatPalette.Warning
                : ChatPalette.Accent;
        }

        private static int AppendLabeledCount(string label, long tokens, Span<char> into)
        {
            label.AsSpan().CopyTo(into);
            int len = label.Length;
            len += FormatTokensTo(tokens, into[len..]);
            return Math.Min(len, into.Length);
        }

        private static string? TailTruncateDirectory(string? path, int maxCells)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            if (maxCells <= 0)
            {
                return string.Empty;
            }

            if (path.Length <= maxCells)
            {
                return path;
            }

            if (maxCells == 1)
            {
                return "…";
            }

            int keep = maxCells - 1;
            string tail = path[^keep..];
            if (tail.Length > 1 && char.IsLowSurrogate(tail[0]))
            {
                tail = tail[1..];
            }

            return "…" + tail;
        }

        public void PaintModifiedFiles(SideBarState state)
        {
            // ── Files modified in this session ─────────────────────────────────
            var files = state.ModifiedFiles;
            Span<char> modBuf = stackalloc char[32];
            if (files is { Count: > 0 })
            {
                int modLen = FormatSectionTitle("FILES (", files.Count, ')', modBuf);
                Y = SectionSpan(buffer, rect, labelX, Y, modBuf[..modLen], headingStyle);
                int fileRows = Math.Min(files.Count, Math.Max(0, rect.Bottom - 2 - Y));
                for (int i = 0; i < fileRows; i++)
                {
                    Y = ValueLine(buffer, rect, labelX, Y, innerW, files[i].AsSpan(), valueStyle);
                }

                Clipped += files.Count - fileRows;
            }
            else
            {
                Y = Section(buffer, rect, labelX, Y, "FILES", headingStyle);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, "(none)".AsSpan(), labelStyle);
            }
        }

        public void PaintDiagnostics(SideBarState state)
        {
            // ── LSP ────────────────────────────────────────────────────────────
            Y = Section(buffer, rect, labelX, Y, "LSP", headingStyle);
            var errStyle = new CellStyle(state.LspErrors > 0 ? ChatPalette.Error : ChatPalette.Muted);
            var warnStyle = new CellStyle(state.LspWarnings > 0 ? ChatPalette.Warning : ChatPalette.Muted);
            Span<char> diagBuf = stackalloc char[24];
            int errLen = FormatWithSuffix(state.LspErrors, " errors", diagBuf);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, diagBuf[..errLen], errStyle);
            int warnLen = FormatWithSuffix(state.LspWarnings, " warnings", diagBuf);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, diagBuf[..warnLen], warnStyle);
        }

        public void PaintMcp(SideBarState state)
        {
            // ── MCP ────────────────────────────────────────────────────────────
            var servers = state.McpServers;
            Y = Section(buffer, rect, labelX, Y, "MCP", headingStyle);
            int connected = 0;
            if (servers is not null)
            {
                for (int i = 0; i < servers.Count; i++)
                {
                    if (servers[i].State == McpServerState.Connected)
                    {
                        connected++;
                    }
                }
            }

            Span<char> countBuf = stackalloc char[32];
            int countLen = FormatWithSuffix(connected, " connected", countBuf);
            Y = ValueLine(buffer, rect, labelX, Y, innerW, countBuf[..countLen], labelStyle);

            if (servers is { Count: > 0 })
            {
                int serverRows = Math.Min(servers.Count, Math.Max(0, rect.Bottom - 2 - Y));
                Span<char> glyphBuf = stackalloc char[2];
                for (int i = 0; i < serverRows; i++)
                {
                    var server = servers[i];
                    // State pattern (#1550): the state owns its glyph + colour —
                    // the painter asks, it never branches.
                    var visual = McpServerStateVisual.Of(server.State);
                    var style = new CellStyle(visual.Color);
                    if (Y < rect.Bottom - 1)
                    {
                        glyphBuf[0] = visual.Glyph;
                        glyphBuf[1] = ' ';
                        buffer.SetText(labelX + 1, Y, glyphBuf, style);
                        ValueLine(buffer, rect, labelX + 3, Y, innerW - 3, server.Name.AsSpan(), style);
                    }

                    Y++;
                }

                Clipped += servers.Count - serverRows;
            }
        }

        public void PaintTrace(SideBarState state)
        {
            // ── Trace indicator (tool-output errors / debug lines) ─────────────
            if (state.TraceErrors <= 0 && state.TraceDebug <= 0)
            {
                return;
            }

            Y = Section(buffer, rect, labelX, Y, "TRACE", headingStyle);
            Span<char> traceBuf = stackalloc char[24];
            if (state.TraceErrors > 0)
            {
                int len = FormatWithSuffix(state.TraceErrors, " errors", traceBuf);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, traceBuf[..len], new CellStyle(ChatPalette.Error));
            }

            if (state.TraceDebug > 0)
            {
                int len = FormatWithSuffix(state.TraceDebug, " debug", traceBuf);
                Y = ValueLine(buffer, rect, labelX, Y, innerW, traceBuf[..len], labelStyle);
            }
        }

        public void PaintContentSlots(SideBarState state, IReadOnlyList<SideBarSlot>? extraSlots)
        {
            // ── Plugin content slots (opencode sidebar_content) ──────────────
            // Null fast path: no allocation, no paint — the steady-state frame
            // never registers slots, so this must stay free.
            if (extraSlots is null || extraSlots.Count == 0)
            {
                return;
            }

            foreach (var slot in ContentSlotsInOrder(extraSlots))
            {
                PaintSlotSection(state, slot);
            }
        }

        /// <summary>
        /// Paints the footer winner pinned to the bottom rows (opencode
        /// sidebar_footer, single-winner). Paints last among content so the
        /// footer always wins its rows. Returns the first footer row, or
        /// <c>rect.Bottom - 1</c> when no footer slot was contributed.
        /// </summary>
        public int PaintFooterSlot(SideBarState state, IReadOnlyList<SideBarSlot>? extraSlots)
        {
            int limit = rect.Bottom - 1;
            if (extraSlots is null || extraSlots.Count == 0)
            {
                return limit;
            }

            var winner = FooterWinner(extraSlots);
            if (winner is null)
            {
                return limit;
            }

            var lines = winner.Lines(state);
            // Footer height is header + one title/value pair per line. Clamp
            // the pair count so the block never covers the title row —
            // a footer that cannot fit still paints its head, never content.
            int avail = limit - (rect.Y + 1);
            int shown = Math.Min(lines.Count, Math.Max(0, (avail - 1) / 2));
            int footerTop = limit - 1 - (shown * 2);

            int y = Section(buffer, rect, labelX, footerTop, winner.Title, headingStyle);
            for (int i = 0; i < shown; i++)
            {
                var line = lines[i];
                y = ValueLine(buffer, rect, labelX, y, innerW, line.Title, valueStyle);
                ValueLine(buffer, rect, labelX, y, innerW, line.Value, labelStyle);
                y++;
            }

            Clipped += lines.Count - shown;
            return footerTop;
        }

        /// <summary>
        /// Overlay scrollbar over the right-margin column (opencode absolute
        /// scrollbar parity): covers, never shifts — the content width is
        /// untouched, and a fitting frame paints nothing at all, so existing
        /// goldens stay byte-identical. Spans the content region only; the
        /// pinned footer (opencode: outside the scrollbox) is never covered.
        /// </summary>
        public void PaintOverlayScrollbar(int contentStart, int contentEnd, int footerTop)
        {
            int top = Math.Max(contentStart, rect.Y);
            int bottom = Math.Min(footerTop, rect.Bottom - 1);
            int viewport = bottom - top;
            if (viewport <= 0)
            {
                return;
            }

            long desired = Math.Max(0, contentEnd - contentStart);
            long total = desired + Math.Max(0, Clipped);
            if (!Scrollbar.IsVisible(total, viewport))
            {
                return;
            }

            _ = Scrollbar.TryPaint(
                buffer,
                new Rect(rect.Right - 1, top, 1, viewport),
                total,
                0,
                viewport,
                symbols: Scrollbar.ThinVertical,
                trackStyle: new CellStyle(ChatPalette.Border, ChatPalette.Panel),
                thumbStyle: new CellStyle(ChatPalette.Muted, ChatPalette.Panel));
        }

        private void PaintSlotSection(SideBarState state, SideBarSlot slot)
        {
            Y = Section(buffer, rect, labelX, Y, slot.Title, headingStyle);
            var lines = slot.Lines(state);
            int lineRows = Math.Min(lines.Count, Math.Max(0, rect.Bottom - 2 - Y));
            Clipped += lines.Count - lineRows;
            for (int i = 0; i < lineRows; i++)
            {
                var line = lines[i];
                Y = ValueLine(buffer, rect, labelX, Y, innerW, line.Title, valueStyle);
                ValueLine(buffer, rect, labelX, Y, innerW, line.Value, labelStyle);
                Y++;
            }
        }

        private static List<SideBarSlot> ContentSlotsInOrder(IReadOnlyList<SideBarSlot> slots)
        {
            // N is a handful: insertion by Order (strictly-greater shift keeps
            // registration order on ties) beats sort + index bookkeeping, and
            // keeps LINQ off the per-frame path.
            var ordered = new List<SideBarSlot>(slots.Count);
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot is null || slot.Point != SideBarSlotPoint.Content
                    || string.IsNullOrWhiteSpace(slot.Title) || slot.Lines is null)
                {
                    continue;
                }

                int at = ordered.Count;
                while (at > 0 && ordered[at - 1].Order > slot.Order)
                {
                    at--;
                }

                ordered.Insert(at, slot);
            }

            return ordered;
        }

        private static SideBarSlot? FooterWinner(IReadOnlyList<SideBarSlot> slots)
        {
            // Single-winner (opencode mode="single_winner"): lowest Order
            // wins, first registration breaks ties.
            SideBarSlot? winner = null;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot is null || slot.Point != SideBarSlotPoint.Footer
                    || string.IsNullOrWhiteSpace(slot.Title) || slot.Lines is null)
                {
                    continue;
                }

                if (winner is null || slot.Order < winner.Order)
                {
                    winner = slot;
                }
            }

            return winner;
        }
        private static int Section(ScreenBuffer buffer, Rect rect, int x, int y, string title, CellStyle style)
        {
            if (y >= rect.Bottom - 1)
            {
                return y + 1;
            }

            // Glyph + literal written as two spans — an interpolated string here
            // would allocate on every frame (sidebar paints each frame).
            int innerW = rect.Width - 3;
            Span<char> dot = [SectionDot, ' '];
            buffer.SetText(x, y, dot, style);
            buffer.SetText(x + 2, y, title.AsSpan(0, Math.Min(title.Length, Math.Max(0, innerW - 2))), style);
            return y + 1;
        }

        private static int SectionSpan(ScreenBuffer buffer, Rect rect, int x, int y, ReadOnlySpan<char> title, CellStyle style)
        {
            if (y >= rect.Bottom - 1)
            {
                return y + 1;
            }

            int innerW = rect.Width - 3;
            Span<char> dot = [SectionDot, ' '];
            buffer.SetText(x, y, dot, style);
            buffer.SetText(x + 2, y, title[..Math.Min(title.Length, Math.Max(0, innerW - 2))], style);
            return y + 1;
        }

        private static int ValueLine(ScreenBuffer buffer, Rect rect, int x, int y, int innerW, ReadOnlySpan<char> value, CellStyle style)
        {
            if (y >= rect.Bottom - 1)
            {
                return y + 1;
            }

            PaintClamped(buffer, x + 1, y, value, Math.Max(0, innerW - 1), style);
            return y + 1;
        }

        private static int TailValueLine(ScreenBuffer buffer, Rect rect, int x, int y, int innerW, ReadOnlySpan<char> value, CellStyle style)
        {
            if (y >= rect.Bottom - 1)
            {
                return y + 1;
            }

            PaintTailClamped(buffer, x + 1, y, value, Math.Max(0, innerW - 1), style);
            return y + 1;
        }

        private static void PaintTailClamped(ScreenBuffer buffer, int x, int y, ReadOnlySpan<char> text, int maxCells, CellStyle style)
        {
            if (maxCells <= 0 || text.IsEmpty)
            {
                return;
            }

            if (UnicodeWidth.Width(text) <= maxCells)
            {
                buffer.SetText(x, y, text, style);
                return;
            }

            if (maxCells == 1)
            {
                buffer.SetText(x, y, "…".AsSpan(), style);
                return;
            }

            int budget = maxCells - 1;
            int used = 0;
            int start = text.Length;
            while (start > 0)
            {
                int index = start - 1;
                if (index > 0 && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]))
                {
                    index--;
                }

                var slice = text[index..start];
                if (Rune.DecodeFromUtf16(slice, out Rune rune, out _) != OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar;
                }

                int width = UnicodeWidth.Width(rune);
                if (used + width > budget)
                {
                    break;
                }

                used += width;
                start = index;
            }

            buffer.SetText(x, y, "…".AsSpan(), style);
            if (start < text.Length)
            {
                buffer.SetText(x + 1, y, text[start..], style);
            }
        }

        private static void PaintClamped(ScreenBuffer buffer, int x, int y, ReadOnlySpan<char> text, int maxCells, CellStyle style)
        {
            if (maxCells <= 0 || text.IsEmpty)
            {
                return;
            }

            if (UnicodeWidth.Width(text) <= maxCells)
            {
                buffer.SetText(x, y, text, style);
                return;
            }

            int budget = Math.Max(0, maxCells - 1);
            int used = 0;
            int consumed = 0;
            var rest = text;
            while (!rest.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar;
                    size = 1;
                }

                int w = UnicodeWidth.Width(rune);
                if (used + w > budget)
                {
                    break;
                }

                used += w;
                consumed += size;
                rest = rest[size..];
            }

            if (consumed > 0)
            {
                buffer.SetText(x, y, text[..consumed], style);
            }

            buffer.SetText(x + used, y, "…".AsSpan(), style);
        }

        private static ReadOnlySpan<char> ShortId(string? id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return ReadOnlySpan<char>.Empty;
            }

            return id.AsSpan(0, Math.Min(8, id.Length));
        }

        /// <summary>Writes «<paramref name="prefix" /><paramref name="value" /><paramref name="suffix" />» into the buffer; returns length.</summary>
        private static int FormatSectionTitle(string prefix, int value, char suffix, Span<char> into)
        {
            int len = 0;
            prefix.AsSpan().CopyTo(into[len..]);
            len += prefix.Length;
            len += AppendDigits(value, into[len..]);
            if (len < into.Length)
            {
                into[len++] = suffix;
            }

            return Math.Min(len, into.Length);
        }

        /// <summary>Writes digits followed by a literal suffix («12 errors»); returns length.</summary>
        private static int FormatWithSuffix(int value, string suffix, Span<char> into)
        {
            int len = AppendDigits(value, into);
            suffix.AsSpan().CopyTo(into[len..]);
            len += suffix.Length;
            return Math.Min(len, into.Length);
        }

        /// <summary>
        /// Allocation-free twin of the interpolated token line
        /// «<c>{in}↑ {out}↓</c>»: both figures formatted into one buffer so the
        /// every-frame sidebar paint stays zero-alloc. Returns the written length.
        /// </summary>
        private static int FormatTokensLine(long tokensIn, long tokensOut, Span<char> into)
        {
            int len = FormatTokensTo(tokensIn, into);
            if (len < into.Length)
            {
                into[len++] = '\u2191';
            }

            if (len < into.Length)
            {
                into[len++] = ' ';
            }

            len += FormatTokensTo(tokensOut, into[len..]);
            if (len < into.Length)
            {
                into[len++] = '\u2193';
            }

            return len;
        }

        /// <summary>Span twin of <see cref="TokenCell.ToCompact" /> — same figures, no string; it cannot delegate because the sidebar paints every frame.</summary>
        private static int FormatTokensTo(long tokens, Span<char> into)
        {
            if (into.Length == 0)
            {
                return 0;
            }

            if (tokens < 1_000)
            {
                return AppendDigits(tokens, into);
            }

            double scaled;
            char suffix;
            if (tokens < 1_000_000)
            {
                scaled = tokens / 1000.0;
                suffix = 'k';
            }
            else
            {
                scaled = tokens / 1_000_000.0;
                suffix = 'M';
            }

            // "0.#": one decimal, dropped when integral.
            long whole = (long)scaled;
            int len = AppendDigits(whole, into);
            int tenth = (int)Math.Round((scaled - whole) * 10);
            if (tenth > 0 && len < into.Length)
            {
                into[len++] = '.';
                into[len++] = (char)('0' + Math.Min(9, tenth));
            }

            if (len < into.Length)
            {
                into[len++] = suffix;
            }

            return len;
        }

        /// <summary>Writes <paramref name="value" /> in decimal digits; returns length.</summary>
        private static int AppendDigits(long value, Span<char> into)
        {
            if (value == 0)
            {
                if (into.Length > 0)
                {
                    into[0] = '0';
                    return 1;
                }

                return 0;
            }

            int len = 0;
            while (value > 0 && len < into.Length)
            {
                into[len++] = (char)('0' + value % 10);
                value /= 10;
            }

            into[..len].Reverse();
            return len;
        }

        /// <summary>
        /// Span twin of <c>cost.ToString("0.####")</c> prefixed with «$»: integer
        /// part plus up to four decimals without trailing zeros, invariant style.
        /// </summary>
        private static int FormatCostUsd(double cost, Span<char> into)
        {
            if (into.Length == 0)
            {
                return 0;
            }

            into[0] = '$';
            double clamped = Math.Max(0, cost);
            long whole = (long)clamped;
            long frac = (long)Math.Round((clamped - whole) * 10_000);
            if (frac >= 10_000)
            {
                whole++; // rounding carried into the integer part
                frac = 0;
            }

            int len = 1 + AppendDigits(whole, into[1..]);
            if (frac <= 0)
            {
                return len;
            }

            Span<char> fracDigits = stackalloc char[4];
            for (int i = 3; i >= 0; i--)
            {
                fracDigits[i] = (char)('0' + frac % 10);
                frac /= 10;
            }

            int significant = 4;
            while (significant > 0 && fracDigits[significant - 1] == '0')
            {
                significant--;
            }

            if (len < into.Length)
            {
                into[len++] = '.';
            }

            for (int i = 0; i < significant && len < into.Length; i++)
            {
                into[len++] = fracDigits[i];
            }

            return len;
        }
    }

    /// <summary>42-column sidebar area docked to the left edge, full viewport height.</summary>
    public static Rect Area(int terminalWidth, int terminalHeight) =>
        new(0, 0, Math.Min(SideBarLayout.DefaultWidth, Math.Max(0, terminalWidth)), Math.Max(0, terminalHeight));

    /// <summary>
    ///     Projects <see cref="UiState"/> session data into a <see cref="SideBarState"/>.
    ///     The active session's chrome (title, id, model, tokens, cost) populates the
    ///     top-level sidebar fields; the full session list is attached for the
    ///     sessions section rendered by <see cref="Paint"/>.
    /// </summary>
    public static SideBarState ProjectFromStore(UiState state) => Project(state, null);

    /// <summary>
    ///     <see cref="ProjectFromStore(UiState)"/> through a
    ///     <paramref name="cache"/>: the linear active-session scan and the
    ///     session-list array copy are skipped while the fingerprint is unchanged
    ///     (issue #466).
    /// </summary>
    public static SideBarState Project(UiState state, SideBarProjectionCache? cache)
    {
        if (cache is not null && cache.TryGet(state, out SideBarState cached))
        {
            return cached;
        }

        SessionInfo? active = default;
        for (int i = 0; i < state.Chat.Sessions.Length; i++)
        {
            var s = state.Chat.Sessions[i];
            if (s.SessionId == state.Chat.ActiveSessionId)
            {
                active = s;
                break;
            }
        }

        // No ToArray: ImmutableArray<SessionInfo> is already immutable (never
        // mutated in place — the projection cache relies on that too) and it
        // implements IReadOnlyList<SessionInfo>, so handing it over boxes one
        // struct instead of copying N elements on every cache miss.
        IReadOnlyList<SessionInfo>? sessions =
            state.Chat.Sessions.Length == 0 ? null : state.Chat.Sessions;
        List<string>? modifiedFiles = null;
        if (state.Chat.ToolCalls.Length > 0)
        {
            var seenFiles = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < state.Chat.ToolCalls.Length; i++)
            {
                string? file = state.Chat.ToolCalls[i].DiffFilePath;
                if (!string.IsNullOrEmpty(file) && seenFiles.Add(file))
                {
                    modifiedFiles ??= new List<string>();
                    modifiedFiles.Add(file);
                }
            }
        }

        var projected = new SideBarState(
            SessionTitle: active?.Title,
            SessionId: active?.SessionId?.Value,
            Model: string.IsNullOrEmpty(state.Chat.Model) ? null : state.Chat.Model,
            TokensIn: state.Chat.Cost.TokensIn,
            TokensOut: state.Chat.Cost.TokensOut,
            CostUsd: (double)state.Chat.Cost.CostUsd,
            ModifiedFiles: modifiedFiles,
            LspErrors: CountLanguageServer(state.Chat.Diagnostics, DiagnosticIssueSeverity.Error),
            LspWarnings: CountLanguageServer(state.Chat.Diagnostics, DiagnosticIssueSeverity.Warning),
            McpServers: null,
            ActiveSessionId: state.Chat.ActiveSessionId,
            Sessions: sessions,
            Agent: string.IsNullOrEmpty(state.Chat.AgentName) ? null : state.Chat.AgentName,
            MessageCount: state.Chat.Lines.Length,
            TokensCacheRead: state.Chat.Cost.TokensCacheRead,
            TokensCacheWrite: state.Chat.Cost.TokensCacheWrite,
            TraceErrors: CountToolOutput(state.Chat.Diagnostics, errorsOnly: true),
            TraceDebug: CountToolOutput(state.Chat.Diagnostics, errorsOnly: false),
            ContextTokens: state.Chat.Cost.ContextTokens);

        cache?.Store(state, projected);
        return projected;
    }

    /// <summary>
    ///     How many of the core's diagnostics a language server reported at
    ///     <paramref name="severity" />.
    /// </summary>
    /// <remarks>
    ///     Counted over <see cref="DiagnosticIssueSource.LanguageServer" /> rows
    ///     ONLY, and that restriction is the point. The snapshot also carries
    ///     <see cref="DiagnosticIssueSource.ToolOutput" /> rows — issues a
    ///     detector pulled out of a build log — and those are not what a sidebar
    ///     section labelled after the language server means. Counting them here
    ///     would re-fuse the two concepts #674 separated, in the one place where
    ///     the label makes the difference visible. #674 also found this pair
    ///     hardcoded to <c>0</c>: an empty snapshot and a never-connected path
    ///     then drew the same picture, so a wired-but-silent channel was
    ///     indistinguishable from a working one.
    /// </remarks>
    internal static int CountLanguageServer(
        ImmutableArray<DiagnosticIssue> issues,
        DiagnosticIssueSeverity severity)
    {
        var count = 0;
        for (int i = 0; i < issues.Length; i++)
        {
            DiagnosticIssue issue = issues[i];
            if (issue.Source == DiagnosticIssueSource.LanguageServer && issue.Severity == severity)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Counts tool-output rows: errors when <paramref name="errorsOnly" />, debug/warnings otherwise.</summary>
    internal static int CountToolOutput(ImmutableArray<DiagnosticIssue> issues, bool errorsOnly)
    {
        var count = 0;
        for (int i = 0; i < issues.Length; i++)
        {
            DiagnosticIssue issue = issues[i];
            if (issue.Source != DiagnosticIssueSource.ToolOutput)
            {
                continue;
            }

            bool error = issue.Severity == DiagnosticIssueSeverity.Error;
            if (errorsOnly == error)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    ///     Compact token figure: 999 → «999», 12 345 → «12.3k», 1 234 567 → «1.2M».
    ///     #788: the shape lives in <see cref="TokenCell" /> now; this is the
    ///     public spelling the message header calls, with unchanged output.
    /// </summary>
    public static string FormatTokens(long tokens) => TokenCell.ToCompact(tokens);

    private static Rect ClampTo(ScreenBuffer buffer, Rect rect)
    {
        int width = Math.Min(rect.Width, buffer.Cols - rect.X);
        int height = Math.Min(rect.Height, buffer.Rows - rect.Y);
        return new Rect(rect.X, rect.Y, Math.Max(0, width), Math.Max(0, height));
    }

}

/// <summary>
///     Single-slot memo for <see cref="SideBarView.ProjectFromStore"/> (issue #466).
///     <para>
///         The projection walks <c>UiState.Chat.Sessions</c> to find the active
///         session and then copies the whole list into a fresh array. Both are
///         pure functions of the sidebar inputs, and a text delta changes none
///         of them — yet the projection ran on every notification, so a
///         200-session store paid a 200-compare scan plus a 200-element array
///         copy per token. The cache answers from the previous instance while
///         the fingerprint matches.
///     </para>
///     <para>
///         The fingerprint is deliberately wider than (Sessions,
///         ActiveSessionId): the projected <see cref="SideBarState"/> also
///         carries model, token counts and cost, and those DO move on a
///         <c>StepFinishEvent</c>. Caching on the session pair alone would pin
///         a stale cost line. Since #674 the DIAGNOSTICS section counts the
///         core's language-server rows, so the fingerprint carries the
///         diagnostics snapshot too: without it the section would go on
///         reporting whatever it first counted, and a count that cannot change
///         is the same lie as a hardcoded zero wearing a live-looking shape.
///         The session list compares by reference — the
///         immutable array is never mutated in place, so a fresh instance can
///         only mean a change and the same instance proves there was none — and
///         the scalars compare by value. Anything less specific re-projects,
///         which is correct but slower; it can never skip a real change.
///     </para>
///     <para>
///         Not thread-safe by design — the frame that owns the sidebar also owns
///         this cache, so it is only ever touched from the render thread.
///     </para>
/// </summary>
public sealed class SideBarProjectionCache
{
    private bool _has;
    private ImmutableArray<SessionInfo> _sessions;
    private SessionId? _activeSessionId;
    private string? _model;
    private string? _agent;
    private ImmutableArray<ChatLine> _lines;
    private ImmutableArray<ToolCallSnapshot> _toolCalls;
    private CostSnapshot _cost;
    private ImmutableArray<DiagnosticIssue> _diagnostics;
    private SideBarState? _state;

    /// <summary>Projections actually computed (cache misses) since construction.</summary>
    public int MissCount { get; private set; }

    /// <summary>
    ///     Reference-equal-or-ordinal-equal, allocation-free. The store hands
    ///     out a fresh <see cref="SessionId" /> / model string whenever a
    ///     session sync re-seeds them, so reference identity alone would miss
    ///     on inputs the sidebar renders identically. Deliberately NOT
    ///     <see cref="SessionId" />'s structural <c>Equals</c>: the ValueObject
    ///     base walks a <c>yield</c> iterator, which would put two allocations
    ///     per comparison back on the per-frame path this cache exists to
    ///     protect. <see cref="SessionId" /> has exactly one equality component
    ///     (its string), so ordinal string equality is the same answer.
    /// </summary>
    internal static bool SameId(SessionId? a, SessionId? b) =>
        ReferenceEquals(a, b)
        || (a is not null && b is not null && string.Equals(a.Value, b.Value, StringComparison.Ordinal));

    /// <summary>Same contract as <see cref="SameId" />, for the model string.</summary>
    internal static bool SameText(string? a, string? b) =>
        ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    ///     The cached projection when <paramref name="state" /> carries the same
    ///     sidebar inputs, otherwise <c>false</c>.
    /// </summary>
    public bool TryGet(UiState state, out SideBarState projected)
    {
        if (_has
            && _sessions.Equals(state.Chat.Sessions)
            && SameId(_activeSessionId, state.Chat.ActiveSessionId)
            && SameText(_model, state.Chat.Model)
            && SameText(_agent, state.Chat.AgentName)
            && _lines.Equals(state.Chat.Lines)
            && _toolCalls.Equals(state.Chat.ToolCalls)
            && _cost == state.Chat.Cost
            && _diagnostics.Equals(state.Chat.Diagnostics))
        {
            projected = _state!;
            return true;
        }

        projected = SideBarState.Empty;
        return false;
    }

    /// <summary>Memoize <paramref name="projected" /> for <paramref name="state" />.</summary>
    public void Store(UiState state, SideBarState projected)
    {
        _has = true;
        _sessions = state.Chat.Sessions;
        _activeSessionId = state.Chat.ActiveSessionId;
        _model = state.Chat.Model;
        _agent = state.Chat.AgentName;
        _lines = state.Chat.Lines;
        _toolCalls = state.Chat.ToolCalls;
        _cost = state.Chat.Cost;
        _diagnostics = state.Chat.Diagnostics;
        _state = projected;
        MissCount++;
    }
}

/// <summary>Sidebar placement policy (Kilo/OpenCode pattern).</summary>
public static class SideBarLayout
{
    /// <summary>Default sidebar width in columns.</summary>
    public const int DefaultWidth = 42;

    /// <summary>Narrowest sidebar the IDE-style divider allows.</summary>
    public const int MinWidth = 24;

    /// <summary>Widest sidebar the IDE-style divider allows.</summary>
    public const int MaxWidth = 70;

    /// <summary>Columns added or removed by one keyboard/mouse settings step.</summary>
    public const int ResizeStep = 4;

    /// <summary>Auto-show threshold: terminals narrower than this keep the single column.</summary>
    public const int AutoShowMinWidth = 120;

    /// <summary>Compact-chrome height threshold: shorter terminals drop the sidebar.</summary>
    public const int AutoShowMinHeight = 30;

    /// <summary>Fixed bottom rows reserved for the sidebar mascot dock (bubble + art).</summary>
    public const int MascotDockRows = 14;

    /// <summary>Clamps a persisted or dragged sidebar width to the resizable range.</summary>
    public static int ClampWidth(int width) => Math.Clamp(width, MinWidth, MaxWidth);

    /// <summary>True when the terminal is wide enough to dock the sidebar.</summary>
    public static bool ShouldShow(int terminalWidth) => terminalWidth >= AutoShowMinWidth;

    /// <summary>True when the terminal clears both compact-layout thresholds (120×30).</summary>
    public static bool ShouldShow(int terminalWidth, int terminalHeight) =>
        terminalWidth >= AutoShowMinWidth && terminalHeight >= AutoShowMinHeight;
}
