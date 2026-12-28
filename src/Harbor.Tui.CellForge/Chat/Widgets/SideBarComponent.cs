using System.Buffers;
using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

internal enum SideBarAction : byte
{
    None = 0,
}

internal readonly record struct SideBarProps(
    SideBarState State,
    SideBarSlotsSnapshot Slots,
    int Height,
    HarborTheme Theme,
    ColorOutputMode ColorMode);

internal sealed class SideBarSlotSection
{
    public SideBarSlotSection(string title, int order, IReadOnlyList<SideBarLine> lines)
    {
        Title = title;
        Order = order;
        int count = lines.Count;
        Titles = new string[count];
        Values = new string[count];
        for (int i = 0; i < count; i++)
        {
            SideBarLine line = lines[i];
            Titles[i] = line.Title ?? string.Empty;
            Values[i] = line.Value ?? string.Empty;
        }
    }

    public string Title { get; }

    public int Order { get; }

    public string[] Titles { get; }

    public string[] Values { get; }

    public bool Matches(string title, int order, IReadOnlyList<SideBarLine> lines)
    {
        if (Order != order || !string.Equals(Title, title, StringComparison.Ordinal) || Titles.Length != lines.Count)
        {
            return false;
        }

        for (int i = 0; i < Titles.Length; i++)
        {
            SideBarLine line = lines[i];
            if (!string.Equals(Titles[i], line.Title ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(Values[i], line.Value ?? string.Empty, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

internal sealed class SideBarSlotsSnapshot
{
    public static readonly SideBarSlotsSnapshot Empty = new([], null);

    public SideBarSlotsSnapshot(SideBarSlotSection[] content, SideBarSlotSection? footer)
    {
        Content = content;
        Footer = footer;
    }

    internal SideBarSlotSection[] Content { get; }

    internal SideBarSlotSection? Footer { get; }
}

/// <summary>Evaluates plugin slot providers per paint and reuses the snapshot while values match.</summary>
internal sealed class SideBarSlotTracker
{
    private SideBarSlotsSnapshot _snapshot = SideBarSlotsSnapshot.Empty;
    private SideBarSlot[] _orderedSlots = Array.Empty<SideBarSlot>();
    private IReadOnlyList<SideBarLine>[] _orderedLines = Array.Empty<IReadOnlyList<SideBarLine>>();

    public SideBarSlotsSnapshot Update(SideBarState state, IReadOnlyList<SideBarSlot>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            _snapshot = SideBarSlotsSnapshot.Empty;
            return _snapshot;
        }

        if (_orderedSlots.Length < slots.Count)
        {
            _orderedSlots = new SideBarSlot[slots.Count];
            _orderedLines = new IReadOnlyList<SideBarLine>[slots.Count];
        }

        int count = 0;
        SideBarSlot? footer = null;
        for (int i = 0; i < slots.Count; i++)
        {
            SideBarSlot? slot = slots[i];
            if (slot is null || slot.Lines is null || string.IsNullOrWhiteSpace(slot.Title))
            {
                continue;
            }

            if (slot.Point == SideBarSlotPoint.Content)
            {
                int at = count;
                while (at > 0 && _orderedSlots[at - 1].Order > slot.Order)
                {
                    at--;
                }

                for (int j = count; j > at; j--)
                {
                    _orderedSlots[j] = _orderedSlots[j - 1];
                }

                _orderedSlots[at] = slot;
                count++;
            }
            else if (slot.Point == SideBarSlotPoint.Footer)
            {
                if (footer is null || slot.Order < footer.Order)
                {
                    footer = slot;
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            _orderedLines[i] = _orderedSlots[i].Lines(state);
        }

        IReadOnlyList<SideBarLine> footerLines =
            footer is null ? Array.Empty<SideBarLine>() : footer.Lines(state);

        if (count == 0 && footer is null)
        {
            _snapshot = SideBarSlotsSnapshot.Empty;
            return _snapshot;
        }

        bool same = _snapshot.Content.Length == count;
        if (same)
        {
            for (int i = 0; i < count; i++)
            {
                SideBarSlot slot = _orderedSlots[i];
                if (!_snapshot.Content[i].Matches(slot.Title, slot.Order, _orderedLines[i]))
                {
                    same = false;
                    break;
                }
            }
        }

        if (same)
        {
            SideBarSlotSection? cachedFooter = _snapshot.Footer;
            same = footer is null
                ? cachedFooter is null
                : cachedFooter is not null && cachedFooter.Matches(footer.Title, footer.Order, footerLines);
        }

        if (same)
        {
            return _snapshot;
        }

        var content = new SideBarSlotSection[count];
        for (int i = 0; i < count; i++)
        {
            SideBarSlot slot = _orderedSlots[i];
            content[i] = new SideBarSlotSection(slot.Title, slot.Order, _orderedLines[i]);
        }

        SideBarSlotSection? footerSection = footer is null
            ? null
            : new SideBarSlotSection(footer.Title, footer.Order, footerLines);
        _snapshot = new SideBarSlotsSnapshot(content, footerSection);
        return _snapshot;
    }
}

/// <summary>Pure cell layout for the context sidebar: sections, plugin slots and overlay scrollbar.</summary>
internal sealed class SideBarComponent
    : CellComponent<SideBarProps, SideBarAction>
{
    private const string Ellipsis = "…";

    public override CellLayout<SideBarAction> Build(in SideBarProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(0, props.Height);
        var card = new CellCard<SideBarAction>(w);

        var fillStyle = new CellStyle(bg: ChatPalette.Panel);
        card.Fill(0, 0, w, h, new Rune(' '), fillStyle);
        var borderStyle = new CellStyle(ChatPalette.Border, ChatPalette.Panel);
        card.Rail(new Rune('│'), borderStyle, h, 0);

        if (w < 12 || h < 6)
        {
            return card.Build(height: h);
        }

        CellStyle labelStyle = ChatPalette.Dim;
        CellStyle valueStyle = ChatPalette.ToolArgs;
        var headingStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);

        TitleRow(card, w);

        var painter = new SideBarPainter(card, w, h, labelStyle, valueStyle, headingStyle) { Y = 1 };
        SideBarState state = props.State;

        painter.PaintSession(state);
        painter.PaintDirectory(state);
        painter.PaintModel(state);
        painter.PaintAgent(state);
        painter.PaintTokens(state);
        painter.PaintModifiedFiles(state);
        painter.PaintDiagnostics(state);
        painter.PaintMcp(state);
        painter.PaintTrace(state);

        int contentStart = 1;
        painter.PaintContentSlots(props.Slots);
        int contentEnd = painter.Y;
        int footerTop = painter.PaintFooterSlot(props.Slots);
        painter.PaintOverlayScrollbar(contentStart, contentEnd, footerTop);

        return card.Build(height: h);
    }

    private static void TitleRow(CellCard<SideBarAction> card, int width)
    {
        const int x = 1;
        int titleWidth = width - 2;
        string title = PanelChrome.SidebarTitle;
        if (titleWidth <= 0 || title.Length == 0)
        {
            return;
        }

        CellStyle ruleStyle = PanelChrome.BorderStyle;
        CellStyle titleStyle = PanelChrome.TitleStyle;
        card.TextAt("─ ", ruleStyle, x, 0, truncate: false);

        int titleAvail = Math.Max(0, titleWidth - 3);
        int titleCells = 0;
        int titleChars = 0;
        ReadOnlySpan<char> titleSpan = title.AsSpan();
        while (!titleSpan.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(titleSpan, out Rune rune, out int consumed) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }

            int runeWidth = UnicodeWidth.Width(rune);
            if (titleCells + runeWidth > titleAvail)
            {
                break;
            }

            titleCells += runeWidth;
            titleChars += consumed;
            titleSpan = titleSpan[consumed..];
        }

        if (titleChars > 0)
        {
            card.TextAt(title[..titleChars], titleStyle, x + 2, 0, truncate: false);
        }

        int fillFrom = x + 2 + titleCells + 1;
        int fillTo = x + titleWidth;
        if (fillFrom < fillTo)
        {
            card.TextAt(new string(PanelChrome.RuleGlyph, fillTo - fillFrom), ruleStyle, fillFrom, 0, truncate: false);
            card.TextAt(" ", ruleStyle, fillFrom - 1, 0, truncate: false);
        }
    }

    internal static void PaintClamped(
        CellCard<SideBarAction> card,
        int x,
        int y,
        string text,
        int maxCells,
        CellStyle style)
    {
        if (maxCells <= 0 || text.Length == 0)
        {
            return;
        }

        if (UnicodeWidth.Width(text.AsSpan()) <= maxCells)
        {
            card.TextAt(text, style, x, y, truncate: false);
            return;
        }

        int budget = Math.Max(0, maxCells - 1);
        int used = 0;
        int consumed = 0;
        ReadOnlySpan<char> rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int size) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                size = 1;
            }

            int runeWidth = UnicodeWidth.Width(rune);
            if (used + runeWidth > budget)
            {
                break;
            }

            used += runeWidth;
            consumed += size;
            rest = rest[size..];
        }

        if (consumed > 0)
        {
            card.TextAt(text[..consumed], style, x, y, truncate: false);
        }

        card.TextAt(Ellipsis, style, x + used, y, truncate: false);
    }

    private struct SideBarPainter(
        CellCard<SideBarAction> card,
        int width,
        int height,
        CellStyle labelStyle,
        CellStyle valueStyle,
        CellStyle headingStyle)
    {
        private const char SectionDot = '●';
        private const int ContextBarCells = 6;
        private const string FractionBlocks = "▏▎▍▌▋▊▉█";

        public int Y;

        public int Clipped;

        public void PaintSession(SideBarState state)
        {
            Y = Section(Y, "SESSION");
            Y = ValueLine(Y, 2, width - 3, state.SessionTitle ?? "(no session)", valueStyle);
            string shortId = ShortId(state.SessionId);
            if (shortId.Length > 0)
            {
                Y = ValueLine(Y, 2, width - 3, shortId, labelStyle);
            }

            if (state.MessageCount > 0)
            {
                Span<char> msgBuf = stackalloc char[24];
                int msgLen = SideBarView.FormatWithSuffix(
                    state.MessageCount,
                    state.MessageCount == 1 ? " msg" : " msgs",
                    msgBuf);
                Y = ValueLine(Y, 2, width - 3, new string(msgBuf[..msgLen]), labelStyle);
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

            Y = Section(Y, "DIRECTORY");
            Y = TailValueLine(Y, 2, width - 3, display, valueStyle);
        }

        public void PaintModel(SideBarState state)
        {
            Y = Section(Y, "MODEL");
            Y = ValueLine(Y, 2, width - 3, state.Model ?? "—", valueStyle);
        }

        public void PaintAgent(SideBarState state)
        {
            Y = Section(Y, "AGENT");
            Y = ValueLine(Y, 2, width - 3, state.Agent ?? "—", valueStyle);
        }

        public void PaintTokens(SideBarState state)
        {
            Y = Section(Y, "TOKENS & CACHE");
            var tokenStyle = new CellStyle(ChatPalette.Muted);
            if (state.TokenDetail == TokenDetailMode.Detailed)
            {
                PaintTokensDetailed(state, tokenStyle);
                return;
            }

            Span<char> tokenBuf = stackalloc char[24];
            int tokenLen = SideBarView.AppendTokenLine(state.TokensIn, state.TokensOut, tokenBuf);
            Y = ValueLine(Y, 2, width - 3, new string(tokenBuf[..tokenLen]), tokenStyle);
            if (state.CostUsd > 0)
            {
                Span<char> costBuf = stackalloc char[16];
                int costLen = SideBarView.AppendUsd(state.CostUsd, costBuf);
                Y = ValueLine(Y, 2, width - 3, new string(costBuf[..costLen]), tokenStyle);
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
                cacheLen += SideBarView.AppendDigits(hit, cacheBuf[cacheLen..]);
                if (cacheLen < cacheBuf.Length)
                {
                    cacheBuf[cacheLen++] = '%';
                }

                Y = ValueLine(Y, 2, width - 3, new string(cacheBuf[..cacheLen]), tokenStyle);
            }

            if (state.ContextWindow > 0)
            {
                PaintContextPercent(state.ContextPercent, tokenStyle);
            }
        }

        private void PaintTokensDetailed(SideBarState state, CellStyle tokenStyle)
        {
            Span<char> line = stackalloc char[48];
            int len = SideBarView.AppendLabeledCount("in ", state.TokensIn, line);
            Y = ValueLine(Y, 2, width - 3, new string(line[..len]), tokenStyle);
            len = SideBarView.AppendLabeledCount("out ", state.TokensOut, line);
            Y = ValueLine(Y, 2, width - 3, new string(line[..len]), tokenStyle);
            len = SideBarView.AppendLabeledCount("cache read ", state.TokensCacheRead, line);
            Y = ValueLine(Y, 2, width - 3, new string(line[..len]), tokenStyle);
            len = SideBarView.AppendLabeledCount("cache write ", state.TokensCacheWrite, line);
            Y = ValueLine(Y, 2, width - 3, new string(line[..len]), tokenStyle);

            long totalPrompt = state.TokensIn + state.TokensCacheRead + state.TokensCacheWrite;
            int hit = totalPrompt <= 0
                ? 0
                : (int)Math.Round(state.TokensCacheRead * 100.0 / totalPrompt, MidpointRounding.AwayFromZero);
            "cache hit ".AsSpan().CopyTo(line);
            len = 10;
            len += SideBarView.AppendDigits(hit, line[len..]);
            if (len < line.Length)
            {
                line[len++] = '%';
            }

            Y = ValueLine(Y, 2, width - 3, new string(line[..len]), tokenStyle);

            if (state.ContextWindow > 0)
            {
                PaintContextPercent(state.ContextPercent, tokenStyle);
            }

            if (state.CostUsd > 0)
            {
                Span<char> costBuf = stackalloc char[16];
                int costLen = SideBarView.AppendUsd(state.CostUsd, costBuf);
                Y = ValueLine(Y, 2, width - 3, new string(costBuf[..costLen]), tokenStyle);
            }
        }

        private void PaintContextPercent(int pct, CellStyle tokenStyle)
        {
            if (Y >= height - 1)
            {
                Y++;
                return;
            }

            Span<char> head = stackalloc char[24];
            "ctx ".AsSpan().CopyTo(head);
            int len = 4;
            len += SideBarView.AppendDigits(pct, head[len..]);
            if (len < head.Length)
            {
                head[len++] = '%';
            }

            if (len < head.Length)
            {
                head[len++] = ' ';
            }

            const int headX = 3;
            string headText = new string(head[..len]);
            card.TextAt(headText, tokenStyle, headX, Y, truncate: false);
            int barX = headX + UnicodeWidth.Width(headText.AsSpan());
            int maxCells = Math.Max(0, (width - 3) - 1 - len);
            int cells = Math.Min(ContextBarCells, maxCells);
            int eighths = Math.Clamp(
                (int)Math.Round(Math.Clamp(pct, 0, 100) * (ContextBarCells * 8) / 100.0, MidpointRounding.AwayFromZero),
                0,
                ContextBarCells * 8);
            var barStyle = new CellStyle(SideBarView.ContextGaugeColor(pct));
            var trackStyle = new CellStyle(ChatPalette.Border);
            for (int i = 0; i < cells; i++)
            {
                int part = Math.Clamp(eighths - (i * 8), 0, 8);
                char glyph = part == 0 ? '░' : FractionBlocks[part - 1];
                card.TextAt(
                    glyph.ToString(),
                    part == 0 ? trackStyle : barStyle,
                    barX + i,
                    Y,
                    truncate: false);
            }

            Y++;
        }

        public void PaintModifiedFiles(SideBarState state)
        {
            var files = state.ModifiedFiles;
            Span<char> modBuf = stackalloc char[32];
            if (files is { Count: > 0 })
            {
                int modLen = SideBarView.FormatSectionTitle("FILES (", files.Count, ')', modBuf);
                Y = Section(Y, new string(modBuf[..modLen]));
                int fileRows = Math.Min(files.Count, Math.Max(0, height - 2 - Y));
                for (int i = 0; i < fileRows; i++)
                {
                    Y = ValueLine(Y, 2, width - 3, files[i] ?? string.Empty, valueStyle);
                }

                Clipped += files.Count - fileRows;
            }
            else
            {
                Y = Section(Y, "FILES");
                Y = ValueLine(Y, 2, width - 3, "(none)", labelStyle);
            }
        }

        public void PaintDiagnostics(SideBarState state)
        {
            Y = Section(Y, "LSP");
            var errStyle = new CellStyle(state.LspErrors > 0 ? ChatPalette.Error : ChatPalette.Muted);
            var warnStyle = new CellStyle(state.LspWarnings > 0 ? ChatPalette.Warning : ChatPalette.Muted);
            Span<char> diagBuf = stackalloc char[24];
            int errLen = SideBarView.FormatWithSuffix(state.LspErrors, " errors", diagBuf);
            Y = ValueLine(Y, 2, width - 3, new string(diagBuf[..errLen]), errStyle);
            int warnLen = SideBarView.FormatWithSuffix(state.LspWarnings, " warnings", diagBuf);
            Y = ValueLine(Y, 2, width - 3, new string(diagBuf[..warnLen]), warnStyle);
        }

        public void PaintMcp(SideBarState state)
        {
            var servers = state.McpServers;
            Y = Section(Y, "MCP");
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
            int countLen = SideBarView.FormatWithSuffix(connected, " connected", countBuf);
            Y = ValueLine(Y, 2, width - 3, new string(countBuf[..countLen]), labelStyle);

            if (servers is { Count: > 0 })
            {
                int serverRows = Math.Min(servers.Count, Math.Max(0, height - 2 - Y));
                Span<char> glyphBuf = stackalloc char[2];
                for (int i = 0; i < serverRows; i++)
                {
                    var server = servers[i];
                    var visual = McpServerStateVisual.Of(server.State);
                    var style = new CellStyle(visual.Color);
                    if (Y < height - 1)
                    {
                        glyphBuf[0] = visual.Glyph;
                        glyphBuf[1] = ' ';
                        card.TextAt(new string(glyphBuf), style, 3, Y, truncate: false);
                        _ = ValueLine(Y, 5, width - 6, server.Name ?? string.Empty, style);
                    }

                    Y++;
                }

                Clipped += servers.Count - serverRows;
            }
        }

        public void PaintTrace(SideBarState state)
        {
            if (state.TraceErrors <= 0 && state.TraceDebug <= 0)
            {
                return;
            }

            Y = Section(Y, "TRACE");
            Span<char> traceBuf = stackalloc char[24];
            if (state.TraceErrors > 0)
            {
                int len = SideBarView.FormatWithSuffix(state.TraceErrors, " errors", traceBuf);
                Y = ValueLine(Y, 2, width - 3, new string(traceBuf[..len]), new CellStyle(ChatPalette.Error));
            }

            if (state.TraceDebug > 0)
            {
                int len = SideBarView.FormatWithSuffix(state.TraceDebug, " debug", traceBuf);
                Y = ValueLine(Y, 2, width - 3, new string(traceBuf[..len]), labelStyle);
            }
        }

        public void PaintContentSlots(SideBarSlotsSnapshot slots)
        {
            if (slots.Content.Length == 0)
            {
                return;
            }

            for (int s = 0; s < slots.Content.Length; s++)
            {
                SideBarSlotSection slot = slots.Content[s];
                Y = Section(Y, slot.Title);
                int lineRows = Math.Min(slot.Titles.Length, Math.Max(0, height - 2 - Y));
                Clipped += slot.Titles.Length - lineRows;
                for (int i = 0; i < lineRows; i++)
                {
                    Y = ValueLine(Y, 2, width - 3, slot.Titles[i], valueStyle);
                    _ = ValueLine(Y, 2, width - 3, slot.Values[i], labelStyle);
                    Y++;
                }
            }
        }

        public int PaintFooterSlot(SideBarSlotsSnapshot slots)
        {
            int limit = height - 1;
            SideBarSlotSection? winner = slots.Footer;
            if (winner is null)
            {
                return limit;
            }

            int avail = limit - 1;
            int shown = Math.Min(winner.Titles.Length, Math.Max(0, (avail - 1) / 2));
            int footerTop = limit - 1 - (shown * 2);

            int y = Section(footerTop, winner.Title);
            for (int i = 0; i < shown; i++)
            {
                _ = ValueLine(y, 2, width - 3, winner.Titles[i], valueStyle);
                _ = ValueLine(y + 1, 2, width - 3, winner.Values[i], labelStyle);
                y += 2;
            }

            Clipped += winner.Titles.Length - shown;
            return footerTop;
        }

        public void PaintOverlayScrollbar(int contentStart, int contentEnd, int footerTop)
        {
            int top = Math.Max(contentStart, 0);
            int bottom = Math.Min(footerTop, height - 1);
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

            ScrollbarSymbols symbols = Scrollbar.ThinVertical;
            var (thumbStart, thumbLength, _) = Scrollbar.ThumbGeometry(total, 0, viewport, viewport);
            if (thumbLength <= 0)
            {
                return;
            }

            card.Rail(
                new Rune(symbols.Track),
                new CellStyle(ChatPalette.Border, ChatPalette.Panel),
                viewport,
                width - 1,
                top);
            card.Rail(
                new Rune(symbols.Thumb),
                new CellStyle(ChatPalette.Muted, ChatPalette.Panel),
                thumbLength,
                width - 1,
                top + thumbStart);
        }

        private int Section(int y, string title)
        {
            if (y >= height - 1)
            {
                return y + 1;
            }

            int innerW = width - 3;
            int avail = Math.Max(0, innerW - 2);
            card.TextAt("● ", headingStyle, 2, y, truncate: false);
            if (title.Length > 0)
            {
                card.TextAt(title[..Math.Min(title.Length, avail)], headingStyle, 4, y, truncate: false);
            }

            return y + 1;
        }

        private int ValueLine(int y, int x, int innerW, string value, CellStyle style) =>
            SideBarView.ValueLine(card, height, y, x, innerW, value, style);

        private int TailValueLine(int y, int x, int innerW, string value, CellStyle style)
        {
            if (y >= height - 1)
            {
                return y + 1;
            }

            PaintTailClamped(x + 1, y, value, Math.Max(0, innerW - 1), style);
            return y + 1;
        }

        private void PaintTailClamped(int x, int y, string text, int maxCells, CellStyle style)
        {
            if (maxCells <= 0 || text.Length == 0)
            {
                return;
            }

            if (UnicodeWidth.Width(text.AsSpan()) <= maxCells)
            {
                card.TextAt(text, style, x, y, truncate: false);
                return;
            }

            if (maxCells == 1)
            {
                card.TextAt(Ellipsis, style, x, y, truncate: false);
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

                var slice = text.AsSpan(index, start - index);
                if (Rune.DecodeFromUtf16(slice, out Rune rune, out _) != OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar;
                }

                int runeWidth = UnicodeWidth.Width(rune);
                if (used + runeWidth > budget)
                {
                    break;
                }

                used += runeWidth;
                start = index;
            }

            card.TextAt(Ellipsis, style, x, y, truncate: false);
            if (start < text.Length)
            {
                card.TextAt(text[start..], style, x + 1, y, truncate: false);
            }
        }

        private static string ShortId(string? id) =>
            string.IsNullOrEmpty(id) ? string.Empty : id[..Math.Min(8, id.Length)];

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
                return Ellipsis;
            }

            int keep = maxCells - 1;
            string tail = path[^keep..];
            if (tail.Length > 1 && char.IsLowSurrogate(tail[0]))
            {
                tail = tail[1..];
            }

            return Ellipsis + tail;
        }
    }
}