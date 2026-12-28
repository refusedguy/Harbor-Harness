using System.Buffers;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Right sidebar (OpenCode/Kilo pattern): a 42-column context panel shown
/// automatically on wide terminals. Pure paint over <see cref="SideBarState" />
/// — the host decides placement via <see cref="SideBarLayout.Area" />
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
            var trackStyle = new CellStyle(ChatPalette.Border);
            Span<char> glyph = stackalloc char[1];
            for (int i = 0; i < cells; i++)
            {
                int part = Math.Clamp(eighths - (i * 8), 0, 8);
                glyph[0] = part == 0 ? '░' : FractionBlocks[part - 1];
                buffer.SetText(barX + i, Y, glyph, part == 0 ? trackStyle : barStyle);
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

    private static Rect ClampTo(ScreenBuffer buffer, Rect rect)
    {
        int width = Math.Min(rect.Width, buffer.Cols - rect.X);
        int height = Math.Min(rect.Height, buffer.Rows - rect.Y);
        return new Rect(rect.X, rect.Y, Math.Max(0, width), Math.Max(0, height));
    }
}
