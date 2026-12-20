using System.Globalization;
using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;

namespace Harbor.Tui.CellForge.UiDebug;

public sealed partial class UiDebugSession
{
    private UiDebugNode CaptureTree(
        UiDebugDamage damage,
        UiDebugTimelineView timeline,
        UiDebugStatus status,
        UiDebugSidebar sidebar,
        UiDebugComposer composer,
        out IReadOnlyList<UiDebugCell>? cellGrid)
    {
        _ = sidebar;
        _ = composer;
        var builder = new DebugTreeBuilder(this, _session.PaintBuffer, damage, timeline, status);
        UiDebugNode root = builder.Build();
        cellGrid = _scenario.CellGrid ? builder.BuildCellGrid() : null;
        return root;
    }

    private sealed class DebugTreeBuilder
    {
        private readonly UiDebugSession _session;
        private readonly ScreenBuffer _buffer;
        private readonly UiDebugDamage _damage;
        private readonly UiDebugTimelineView _timeline;
        private readonly UiDebugStatus _status;
        private readonly Rect _viewport;
        private readonly string?[] _owner;

        public DebugTreeBuilder(
            UiDebugSession session,
            ScreenBuffer buffer,
            UiDebugDamage damage,
            UiDebugTimelineView timeline,
            UiDebugStatus status)
        {
            _session = session;
            _buffer = buffer;
            _damage = damage;
            _timeline = timeline;
            _status = status;
            _viewport = new Rect(0, 0, session._cols, session._rows);
            _owner = new string?[Math.Max(0, session._cols * session._rows)];
        }

        public UiDebugNode Build()
        {
            var children = new List<UiDebugNode>();
            SetOwner(_viewport, "/");
            int zOrder = 0;
            foreach (Panel panel in _session._screen.Tree.Panels)
            {
                children.Add(BuildPanel(panel, zOrder));
                zOrder++;
            }

            int overlayZ = 1000;
            foreach (IOverlayLayer layer in _session._screen.Tree.Overlays.Layers)
            {
                children.Add(BuildOverlay(layer, overlayZ));
                overlayZ++;
            }

            return MakeNode(
                "screen",
                "/",
                "screen",
                "screen",
                _viewport,
                _viewport,
                true,
                true,
                0,
                false,
                false,
                false,
                null,
                _viewport,
                null,
                children);
        }

        public IReadOnlyList<UiDebugCell> BuildCellGrid()
        {
            var cells = new List<UiDebugCell>(Math.Max(0, _session._cols * _session._rows));
            for (int y = 0; y < _session._rows; y++)
            {
                for (int x = 0; x < _session._cols; x++)
                {
                    Cell cell = _buffer.Get(x, y);
                    CellStyle style = cell.Style;
                    cells.Add(new UiDebugCell(
                        x,
                        y,
                        FormatRune(cell),
                        cell.Width,
                        FormatColor(style.Fg),
                        FormatColor(style.Bg),
                        FormatAttrs(style.Attrs),
                        RoleOf(style),
                        _owner[(y * _session._cols) + x] ?? "/"));
                }
            }

            return cells;
        }

        private UiDebugNode BuildPanel(Panel panel, int zOrder)
        {
            string role = PanelRole(panel);
            string id = "panel." + panel.Id;
            string path = "/panel/" + panel.Id;
            Rect rect = panel.Rect;
            bool visible = panel.IsVisible && rect.Width > 0 && rect.Height > 0;
            return BuildNode(
                id,
                path,
                "panel",
                role,
                rect,
                _viewport,
                visible,
                panel.Focused,
                zOrder,
                contentRect: panel.ContentRect,
                addChildren: (area, children, coverage) =>
                    BuildPanelChildren(panel, area, children, coverage, path, zOrder));
        }

        private void BuildPanelChildren(
            Panel panel,
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            if (panel is ChatTimelinePanel)
            {
                AddTimelineChildren(area, children, coverage, path, zOrder);
            }
            else if (panel is StatusPanel)
            {
                AddStatusChildren(area, children, coverage, path, zOrder);
            }
            else if (panel is SideBarPanel)
            {
                AddSidebarChildren(area, children, coverage, path, zOrder);
            }
            else if (panel is SessionTabStripPanel tabs)
            {
                AddTabsChildren(tabs, area, children, coverage, path, zOrder);
            }
            else if (panel is ComposerPanel)
            {
                AddComposerChildren(area, children, coverage, path, zOrder);
            }
        }

        private void AddTimelineChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            foreach (UiDebugTimelineBlock block in _timeline.Blocks)
            {
                if (block.ScreenRect is not { } sr)
                {
                    continue;
                }

                var rect = new Rect(sr.X, sr.Y, sr.Width, sr.Height);
                if (!Overlaps(area, rect))
                {
                    continue;
                }

                int index = block.Index;
                string blockPath = path + "/block/" + index.ToString(CultureInfo.InvariantCulture);
                string kind = block.ToolName is not null || block.ApprovalDecision is not null
                    ? "card"
                    : string.Equals(block.Kind, "table", StringComparison.Ordinal)
                        ? "table"
                        : "block";
                UiDebugNode blockNode = BuildNode(
                    "timeline.block." + index.ToString(CultureInfo.InvariantCulture),
                    blockPath,
                    kind,
                    block.Kind,
                    rect,
                    area,
                    true,
                    false,
                    zOrder,
                    contentRect: rect,
                    addChildren: (blockArea, blockChildren, blockCoverage) =>
                    {
                        if (UiDebugSession.TryFindText(_buffer, blockArea, "[copy]", out Rect copyRect))
                        {
                            string copyId = "timeline.block." + index.ToString(CultureInfo.InvariantCulture) + ".copy";
                            _session.RegisterCopyHit(index, copyRect);
                            UiDebugNode copyHit = BuildNode(
                                copyId,
                                blockPath + "/copy",
                                "button",
                                "copy",
                                copyRect,
                                blockArea,
                                true,
                                false,
                                zOrder,
                                hitRegion: copyId,
                                fillRows: false);
                            AddChild(blockChildren, blockCoverage, blockArea, copyHit, copyRect, covers: true);
                        }

                        if (block.HeaderHit is { } header)
                        {
                            var headerRect = new Rect(header.X, header.Y, header.Width, header.Height);
                            UiDebugNode hit = BuildNode(
                                "timeline.block." + index.ToString(CultureInfo.InvariantCulture) + ".header",
                                blockPath + "/header",
                                "hit",
                                "toggle",
                                headerRect,
                                blockArea,
                                true,
                                false,
                                zOrder,
                                hitRegion: "timeline.block." + index.ToString(CultureInfo.InvariantCulture) + ".header",
                                fillRows: false,
                                setOwner: false);
                            if (hit.Visible && hit.Rect.Width > 0 && hit.Rect.Height > 0)
                            {
                                blockChildren.Add(hit);
                            }
                        }
                    });
                AddChild(children, coverage, area, blockNode, rect, covers: true);
            }

            if (_timeline.Scroll.ScrollbarVisible)
            {
                Rect timelineRect = _session._screen.Timeline.Rect;
                int x = timelineRect.Right - 1;
                var thumbRect = new Rect(
                    x,
                    timelineRect.Y + _timeline.Scroll.ThumbStart,
                    1,
                    _timeline.Scroll.ThumbLength);
                if (Overlaps(area, thumbRect))
                {
                    UiDebugNode scrollbar = BuildNode(
                        "timeline.scrollbar",
                        path + "/scrollbar",
                        "scrollbar",
                        "scrollbar",
                        thumbRect,
                        area,
                        true,
                        false,
                        zOrder,
                        hitRegion: "timeline.scrollbar",
                        contentRect: thumbRect);
                    AddChild(children, coverage, area, scrollbar, thumbRect, covers: true);
                }
            }
        }

        private void AddStatusChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            StatusPanel panel = _session._screen.Status;
            Rect panelRect = panel.Rect;
            if (panelRect.Width <= 0 || panelRect.Height <= 0)
            {
                return;
            }

            string rowText = ReadText(_buffer, new Rect(panelRect.X, panelRect.Y, panelRect.Width, 1));
            int cursor = 0;
            int index = 0;
            foreach (UiDebugStatusSegment segment in _status.Segments)
            {
                if (string.IsNullOrEmpty(segment.Text))
                {
                    continue;
                }

                int match = rowText.IndexOf(segment.Text, cursor, StringComparison.Ordinal);
                if (match < 0)
                {
                    continue;
                }

                int x = panelRect.X + UnicodeWidth.Width(rowText.AsSpan(0, match));
                int width = Math.Max(1, UnicodeWidth.Width(segment.Text.AsSpan()));
                var rect = new Rect(x, panelRect.Y, width, 1);
                string segPath = path + "/segment/" + index.ToString(CultureInfo.InvariantCulture);
                UiDebugNode node = BuildNode(
                    "status.segment." + index.ToString(CultureInfo.InvariantCulture),
                    segPath,
                    "segment",
                    "status." + segment.Accent.ToLowerInvariant(),
                    rect,
                    area,
                    true,
                    false,
                    zOrder,
                    hitRegion: "status.segment." + index.ToString(CultureInfo.InvariantCulture));
                AddChild(children, coverage, area, node, rect, covers: true);
                cursor = match + segment.Text.Length;
                index++;
            }
        }

        private void AddSidebarChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            SideBarPanel? sidebar = _session._screen.Sidebar;
            if (sidebar is null)
            {
                return;
            }

            Rect panelRect = sidebar.Rect;
            if (panelRect.Width <= 0 || panelRect.Height <= 0)
            {
                return;
            }

            var titleRect = new Rect(panelRect.X, panelRect.Y, panelRect.Width, 1);
            UiDebugNode title = BuildNode(
                "sidebar.title",
                path + "/title",
                "title",
                "sidebar.title",
                titleRect,
                area,
                true,
                false,
                zOrder);
            AddChild(children, coverage, area, title, titleRect, covers: true);

            int sectionStart = -1;
            int sectionIndex = 0;
            int yEnd = Math.Min(panelRect.Bottom, _session._rows);
            for (int y = Math.Max(panelRect.Y + 1, 0); y < yEnd; y++)
            {
                int dotX = panelRect.X + 2;
                bool heading = dotX >= 0
                    && dotX < _buffer.Cols
                    && _buffer.Get(dotX, y).Rune == '●';
                if (heading)
                {
                    if (sectionStart >= 0)
                    {
                        AddSidebarSection(sectionStart, y - 1, sectionIndex++);
                    }

                    sectionStart = y;
                }
            }

            if (sectionStart >= 0)
            {
                AddSidebarSection(sectionStart, yEnd - 1, sectionIndex);
            }

            void AddSidebarSection(int startY, int endY, int index)
            {
                if (endY < startY)
                {
                    return;
                }

                var rect = new Rect(panelRect.X, startY, panelRect.Width, endY - startY + 1);
                UiDebugNode section = BuildNode(
                    "sidebar.section." + index.ToString(CultureInfo.InvariantCulture),
                    path + "/section/" + index.ToString(CultureInfo.InvariantCulture),
                    "sidebar-section",
                    "sidebar.section",
                    rect,
                    area,
                    true,
                    false,
                    zOrder);
                AddChild(children, coverage, area, section, rect, covers: true);
            }
        }

        private void AddTabsChildren(
            SessionTabStripPanel tabs,
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            TabStripPlan plan = tabs.LastPlan;
            if (!plan.IsVisible)
            {
                return;
            }

            Rect panelRect = tabs.Rect;
            foreach (TabCell cell in plan.Cells)
            {
                int x = panelRect.X + cell.X;
                int width = Math.Min(cell.Width, panelRect.Right - x);
                if (width <= 0)
                {
                    continue;
                }

                var rect = new Rect(x, panelRect.Y, width, 1);
                string role = cell.IsActive ? "active" : "inactive";
                UiDebugNode tab = BuildNode(
                    "tab." + cell.Index.ToString(CultureInfo.InvariantCulture),
                    path + "/tab/" + cell.Index.ToString(CultureInfo.InvariantCulture),
                    "tab",
                    role,
                    rect,
                    area,
                    true,
                    cell.IsActive,
                    zOrder,
                    hitRegion: "tab." + cell.Index.ToString(CultureInfo.InvariantCulture),
                    addChildren: (tabArea, tabChildren, tabCoverage) =>
                    {
                        if (UiDebugSession.TryFindGlyph(_buffer, tabArea, '×', '✕', out Rect closeRect))
                        {
                            string closeId = "tab." + cell.Index.ToString(CultureInfo.InvariantCulture) + ".close";
                            UiDebugNode closeHit = BuildNode(
                                closeId,
                                path + "/tab/" + cell.Index.ToString(CultureInfo.InvariantCulture) + "/close",
                                "hit",
                                "tab.close",
                                closeRect,
                                tabArea,
                                true,
                                false,
                                zOrder,
                                hitRegion: closeId,
                                fillRows: false);
                            AddChild(tabChildren, tabCoverage, tabArea, closeHit, closeRect, covers: true);
                        }
                    });
                AddChild(children, coverage, area, tab, rect, covers: true);

                if (cell.IsActive && panelRect.Height >= 2)
                {
                    var underlineRect = new Rect(x, panelRect.Y + 1, width, 1);
                    UiDebugNode underline = BuildNode(
                        "tab.underline." + cell.Index.ToString(CultureInfo.InvariantCulture),
                        path + "/underline/" + cell.Index.ToString(CultureInfo.InvariantCulture),
                        "tab-underline",
                        "active-underline",
                        underlineRect,
                        area,
                        true,
                        true,
                        zOrder);
                    AddChild(children, coverage, area, underline, underlineRect, covers: true);
                }
            }
        }

        private void AddComposerChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            ComposerPanel panel = _session._screen.Composer;
            Rect content = panel.ContentRect;
            int top = Math.Max(0, content.Y);
            int bottom = Math.Min(Math.Min(_session._rows, _buffer.Rows), content.Bottom);
            int left = Math.Max(0, content.X);
            int right = Math.Min(Math.Min(_session._cols, _buffer.Cols), content.Right);
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    Cell cell = _buffer.Get(x, y);
                    if (((StyleAttr)cell.Flags & StyleAttr.Reverse) == 0)
                    {
                        continue;
                    }

                    var rect = new Rect(x, y, 1, 1);
                    UiDebugNode caret = BuildNode(
                        "composer.caret",
                        path + "/caret",
                        "caret",
                        "caret",
                        rect,
                        area,
                        true,
                        panel.Focused,
                        zOrder,
                        style: StyleOf(cell),
                        fillRows: false,
                        setOwner: false);
                    if (caret.Visible && caret.Rect.Width > 0 && caret.Rect.Height > 0)
                    {
                        children.Add(caret);
                    }

                    return;
                }
            }
        }

        private UiDebugNode BuildOverlay(IOverlayLayer layer, int zOrder)
        {
            Rect bounds = layer.Bounds;
            string kind = layer.Id == DialogOverlayLayer.LayerId
                ? "dialog"
                : layer.Id == ToastOverlayLayer.LayerId
                    ? "toast-overlay"
                    : layer.Id == UiDebugSession.DebugSettingsLayer.LayerId
                        ? "settings"
                        : layer.Id == UiDebugSession.DebugPaletteLayer.LayerId
                            ? "palette"
                            : "overlay";
            string role = layer.Id == DialogOverlayLayer.LayerId && _session._screen.Dialog.Visible
                ? _session._screen.Dialog.Kind.ToString()
                : layer.Id;
            string path = "/overlay/" + layer.Id;
            return BuildNode(
                "overlay." + layer.Id,
                path,
                kind,
                role,
                bounds,
                _viewport,
                layer.Visible,
                false,
                zOrder,
                modal: layer.IsModal,
                opaque: layer.Opaque,
                hitTransparent: layer.HitTransparent,
                contentRect: bounds,
                addChildren: (area, children, coverage) =>
                {
                    if (layer.Id == ToastOverlayLayer.LayerId)
                    {
                        AddToastChildren(area, children, coverage, path, zOrder);
                    }
                    else if (layer.Id == DialogOverlayLayer.LayerId)
                    {
                        AddDialogChildren(area, children, coverage, path, zOrder);
                    }
                });
        }

        private void AddToastChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            ToastOverlay toasts = _session._screen.Toasts;
            Rect bounds = toasts.ComputeBounds(_viewport);
            int count = Math.Min(toasts.Active.Count, 4);
            for (int i = 0; i < count; i++)
            {
                ToastNotification toast = toasts.Active[i];
                var rect = new Rect(bounds.X, bounds.Y + i, bounds.Width, 1);
                UiDebugNode node = BuildNode(
                    "toast." + toast.Id.ToString("N"),
                    path + "/toast/" + i.ToString(CultureInfo.InvariantCulture),
                    "toast",
                    toast.Kind.ToString().ToLowerInvariant(),
                    rect,
                    area,
                    true,
                    false,
                    zOrder);
                AddChild(children, coverage, area, node, rect, covers: true);
            }
        }

        private void AddDialogChildren(
            Rect area,
            List<UiDebugNode> children,
            TreeCoverage coverage,
            string path,
            int zOrder)
        {
            DialogOverlay dialog = _session._screen.Dialog;
            if (!dialog.Visible)
            {
                return;
            }

            List<(DialogButton Button, Rect Rect)> buttons = DialogButtonRects(dialog, dialog.ComputeBox(_viewport));
            for (int i = 0; i < buttons.Count; i++)
            {
                (DialogButton button, Rect rect) = buttons[i];
                UiDebugNode node = BuildNode(
                    "dialog.button." + button.Id,
                    path + "/button/" + i.ToString(CultureInfo.InvariantCulture),
                    "button",
                    "dialog.button",
                    rect,
                    area,
                    true,
                    i == dialog.FocusedButtonIndex,
                    zOrder,
                    hitRegion: "dialog.button." + button.Id);
                AddChild(children, coverage, area, node, rect, covers: true);
            }
        }

        private static List<(DialogButton Button, Rect Rect)> DialogButtonRects(DialogOverlay dialog, Rect box)
        {
            var result = new List<(DialogButton, Rect)>();
            if (dialog.Buttons.Count == 0 || box.Width <= 2 || box.Height <= 0)
            {
                return result;
            }

            const int padding = 1;
            const int buttonRowHeight = 2;
            const int gap = 2;
            int x = box.X + padding;
            int innerW = box.Width - (padding * 2);
            int y = box.Bottom - buttonRowHeight - 1;
            int total = 0;
            for (int i = 0; i < dialog.Buttons.Count; i++)
            {
                total += UnicodeWidth.Width(dialog.Buttons[i].Label.AsSpan()) + 2;
            }

            total += (dialog.Buttons.Count - 1) * gap;
            bool fits = total <= innerW;
            int startX = x + Math.Max(0, (innerW - total) / 2);
            int cursor = fits ? startX : x;
            for (int i = 0; i < dialog.Buttons.Count; i++)
            {
                DialogButton button = dialog.Buttons[i];
                string label = button.Label;
                int labelCells = UnicodeWidth.Width(label.AsSpan());
                if (!fits)
                {
                    int remaining = x + innerW - cursor;
                    if (remaining <= 2)
                    {
                        break;
                    }

                    if (labelCells + 2 > remaining)
                    {
                        label = PanelChrome.FitOverlayText(label, remaining - 2);
                        labelCells = UnicodeWidth.Width(label.AsSpan());
                        if (labelCells == 0)
                        {
                            break;
                        }
                    }
                }

                var rect = new Rect(cursor, y, labelCells + 2, 1);
                result.Add((button, rect));
                cursor += labelCells + 2 + (fits ? gap : 1);
            }

            return result;
        }

        private UiDebugNode BuildNode(
            string id,
            string path,
            string kind,
            string? role,
            Rect rect,
            Rect clip,
            bool visible,
            bool focused,
            int zOrder,
            bool modal = false,
            bool opaque = false,
            bool hitTransparent = false,
            string? hitRegion = null,
            Rect? contentRect = null,
            UiDebugStyle? style = null,
            Action<Rect, List<UiDebugNode>, TreeCoverage>? addChildren = null,
            bool fillRows = true,
            bool setOwner = true)
        {
            Rect area = visible ? ClipRect(rect, clip) : default;
            bool hasArea = visible && area.Width > 0 && area.Height > 0;
            if (hasArea && setOwner)
            {
                SetOwner(area, path);
            }

            var children = new List<UiDebugNode>();
            var coverage = new TreeCoverage(area);
            if (hasArea)
            {
                addChildren?.Invoke(area, children, coverage);
                if (fillRows)
                {
                    AddGenericRows(children, coverage, area, path, zOrder);
                }
            }

            Rect? content = contentRect is { } cr && hasArea ? ClipRect(cr, clip) : null;
            return MakeNode(
                id,
                path,
                kind,
                role,
                area,
                clip,
                visible,
                focused,
                zOrder,
                modal,
                opaque,
                hitTransparent,
                hitRegion,
                content,
                style,
                children);
        }

        private UiDebugNode MakeNode(
            string id,
            string path,
            string kind,
            string? role,
            Rect rect,
            Rect clip,
            bool visible,
            bool focused,
            int zOrder,
            bool modal,
            bool opaque,
            bool hitTransparent,
            string? hitRegion,
            Rect? contentRect,
            UiDebugStyle? style,
            List<UiDebugNode> children)
        {
            string? text = null;
            if (visible && rect.Width > 0 && rect.Height == 1)
            {
                string value = ReadText(_buffer, rect);
                if (value.Length > 0)
                {
                    text = value;
                }
            }

            return new UiDebugNode(
                id,
                path,
                kind,
                role,
                UiDebugSession.ToDebugRect(rect),
                visible ? UiDebugSession.ToDebugRect(clip) : null,
                contentRect is { } cr ? UiDebugSession.ToDebugRect(cr) : null,
                visible,
                focused,
                zOrder,
                modal,
                opaque,
                hitTransparent,
                hitRegion,
                text,
                style,
                visible && IsDamaged(rect),
                children);
        }

        private void AddGenericRows(
            List<UiDebugNode> children,
            TreeCoverage coverage,
            Rect area,
            string parentPath,
            int zOrder)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                return;
            }

            for (int y = area.Y; y < area.Bottom; y++)
            {
                int x = area.X;
                while (x < area.Right)
                {
                    while (x < area.Right && coverage.IsCovered(x, y))
                    {
                        x++;
                    }

                    if (x >= area.Right)
                    {
                        break;
                    }

                    int start = x;
                    while (x < area.Right && !coverage.IsCovered(x, y))
                    {
                        x++;
                    }

                    int end = x;
                    coverage.Mark(new Rect(start, y, end - start, 1));
                    int first = -1;
                    int last = -1;
                    for (int cx = start; cx < end; cx++)
                    {
                        if (!IsVisibleCell(_buffer.Get(cx, y)))
                        {
                            continue;
                        }

                        if (first < 0)
                        {
                            first = cx;
                        }

                        last = cx;
                    }

                    if (first < 0)
                    {
                        continue;
                    }

                    int rowX = first;
                    int rowW = last - first + 1;
                    string rowPath = parentPath
                        + "/row/" + y.ToString(CultureInfo.InvariantCulture)
                        + "." + start.ToString(CultureInfo.InvariantCulture);
                    SetOwner(new Rect(rowX, y, rowW, 1), rowPath);
                    var spans = new List<UiDebugNode>();
                    int spanIndex = 0;
                    int sx = rowX;
                    while (sx < rowX + rowW)
                    {
                        Cell firstCell = _buffer.Get(sx, y);
                        int ex = sx + 1;
                        while (ex < rowX + rowW)
                        {
                            Cell next = _buffer.Get(ex, y);
                            if (next.Fg != firstCell.Fg
                                || next.Bg != firstCell.Bg
                                || next.Flags != firstCell.Flags)
                            {
                                break;
                            }

                            ex++;
                        }

                        var spanRect = new Rect(sx, y, ex - sx, 1);
                        string spanPath = rowPath + "/span/" + spanIndex.ToString(CultureInfo.InvariantCulture);
                        string text = ReadText(_buffer, spanRect);
                        CellStyle style = firstCell.Style;
                        if (text.Length > 0 || !style.IsPlain)
                        {
                            UiDebugNode span = MakeNode(
                                "span." + spanIndex.ToString(CultureInfo.InvariantCulture),
                                spanPath,
                                "span",
                                "text",
                                spanRect,
                                area,
                                true,
                                false,
                                zOrder,
                                false,
                                false,
                                false,
                                null,
                                null,
                                StyleOf(firstCell),
                                new List<UiDebugNode>());
                            SetOwner(spanRect, spanPath);
                            spans.Add(span);
                        }

                        spanIndex++;
                        sx = ex;
                    }

                    if (spans.Count == 0)
                    {
                        SetOwner(new Rect(rowX, y, rowW, 1), parentPath);
                        continue;
                    }

                    var rowRect = new Rect(rowX, y, rowW, 1);
                    UiDebugNode row = MakeNode(
                        "row." + y.ToString(CultureInfo.InvariantCulture) + "." + start.ToString(CultureInfo.InvariantCulture),
                        rowPath,
                        "row",
                        "row",
                        rowRect,
                        area,
                        true,
                        false,
                        zOrder,
                        false,
                        false,
                        false,
                        null,
                        null,
                        null,
                        spans);
                    children.Add(row);
                }
            }
        }

        private void AddChild(
            List<UiDebugNode> children,
            TreeCoverage coverage,
            Rect parentArea,
            UiDebugNode child,
            Rect requested,
            bool covers)
        {
            if (child.Visible && child.Rect.Width > 0 && child.Rect.Height > 0)
            {
                children.Add(child);
            }

            if (covers)
            {
                coverage.Mark(ClipRect(requested, parentArea));
            }
        }

        private void SetOwner(Rect rect, string path)
        {
            Rect c = ClipRect(rect, _viewport);
            for (int y = c.Y; y < c.Bottom; y++)
            {
                int row = y * _session._cols;
                for (int x = c.X; x < c.Right; x++)
                {
                    _owner[row + x] = path;
                }
            }
        }

        private bool IsDamaged(Rect rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return false;
            }

            if (_damage.Path == "full-scan")
            {
                return true;
            }

            if (OverlapsRect(_damage.DirtyRect, rect))
            {
                return true;
            }

            foreach (UiDebugRect r in _damage.TimelineRects)
            {
                if (OverlapsRect(r, rect))
                {
                    return true;
                }
            }

            foreach (UiDebugRect r in _damage.StoreRects)
            {
                if (OverlapsRect(r, rect))
                {
                    return true;
                }
            }

            foreach (UiDebugRect r in _damage.Hints)
            {
                if (OverlapsRect(r, rect))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool OverlapsRect(UiDebugRect? candidate, Rect rect)
        {
            if (candidate is not { } value)
            {
                return false;
            }

            return value.X < rect.Right
                && value.X + value.Width > rect.X
                && value.Y < rect.Bottom
                && value.Y + value.Height > rect.Y;
        }

        private static bool Overlaps(Rect a, Rect b) =>
            a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

        private static Rect ClipRect(Rect rect, Rect clip) => rect.Intersect(clip);

        private static bool IsVisibleCell(Cell cell) =>
            cell.Width != Cell.WSkip
            && !(cell.Rune == ' '
                && cell.Fg == 0
                && cell.Bg == 0
                && cell.Flags == 0
                && cell.Width == Cell.Narrow);

        private static string PanelRole(Panel panel) => panel switch
        {
            ChatTimelinePanel => "timeline",
            ComposerPanel => "composer",
            StatusPanel => "status",
            SideBarPanel => "sidebar",
            SessionTabStripPanel => "tabs",
            CellForgeDockPanel => "dock",
            _ => "panel",
        };

        private static string ReadText(ScreenBuffer buffer, Rect rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return string.Empty;
            }

            int left = Math.Max(0, rect.X);
            int right = Math.Min(buffer.Cols, rect.Right);
            int top = Math.Max(0, rect.Y);
            int bottom = Math.Min(buffer.Rows, rect.Bottom);
            if (left >= right || top >= bottom)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            for (int y = top; y < bottom; y++)
            {
                if (y > top)
                {
                    builder.Append('\n');
                }

                for (int x = left; x < right; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    if (cell.Width == Cell.WSkip)
                    {
                        continue;
                    }

                    if (Rune.IsValid(cell.Rune))
                    {
                        builder.Append(new Rune(cell.Rune).ToString());
                    }
                    else
                    {
                        builder.Append(' ');
                    }
                }
            }

            return builder.ToString().TrimEnd();
        }

        private static UiDebugStyle StyleOf(Cell cell)
        {
            CellStyle style = cell.Style;
            return new UiDebugStyle(
                RoleOf(style),
                FormatColor(style.Fg),
                FormatColor(style.Bg),
                FormatAttrs(style.Attrs));
        }

        private static string RoleOf(CellStyle style)
        {
            var tokens = new List<string>();
            if (!style.Fg.IsDefault)
            {
                tokens.Add("fg:" + TokenName(style.Fg));
            }

            if (!style.Bg.IsDefault)
            {
                tokens.Add("bg:" + TokenName(style.Bg));
            }

            string attrs = FormatAttrs(style.Attrs);
            if (attrs.Length > 0)
            {
                tokens.Add("attrs:" + attrs);
            }

            return tokens.Count == 0 ? "plain" : string.Join(",", tokens);
        }

        private static string TokenName(PackedColor color)
        {
            if (color == ChatPalette.Accent) return "accent";
            if (color == ChatPalette.Success) return "success";
            if (color == ChatPalette.Warning) return "warning";
            if (color == ChatPalette.Error) return "error";
            if (color == ChatPalette.Tool) return "tool";
            if (color == ChatPalette.SystemToken) return "system";
            if (color == ChatPalette.Text) return "text";
            if (color == ChatPalette.Muted) return "muted";
            if (color == ChatPalette.Bg) return "background";
            if (color == ChatPalette.Panel) return "panel";
            if (color == ChatPalette.Surface) return "surface";
            if (color == ChatPalette.Surface2) return "surface2";
            if (color == ChatPalette.Border) return "border";
            return FormatColor(color);
        }

        private static string FormatColor(PackedColor color)
        {
            if (color.IsDefault)
            {
                return "default";
            }

            if (color.IsRgb)
            {
                (byte r, byte g, byte b) = color.RgbChannels;
                return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", r, g, b);
            }

            return "idx" + color.Index.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatAttrs(StyleAttr attrs)
        {
            if (attrs == StyleAttr.None)
            {
                return string.Empty;
            }

            var parts = new List<string>(5);
            if ((attrs & StyleAttr.Bold) != 0) parts.Add("bold");
            if ((attrs & StyleAttr.Dim) != 0) parts.Add("dim");
            if ((attrs & StyleAttr.Italic) != 0) parts.Add("italic");
            if ((attrs & StyleAttr.Underline) != 0) parts.Add("underline");
            if ((attrs & StyleAttr.Blink) != 0) parts.Add("blink");
            if ((attrs & StyleAttr.Reverse) != 0) parts.Add("reverse");
            if ((attrs & StyleAttr.Hidden) != 0) parts.Add("hidden");
            if ((attrs & StyleAttr.Strike) != 0) parts.Add("strike");
            return string.Join("+", parts);
        }

        private static string FormatRune(Cell cell)
        {
            if (cell.Width == Cell.WSkip)
            {
                return string.Empty;
            }

            return Rune.IsValid(cell.Rune) ? new Rune(cell.Rune).ToString() : " ";
        }

        private sealed class TreeCoverage
        {
            private readonly Rect _area;
            private readonly bool[] _covered;

            public TreeCoverage(Rect area)
            {
                _area = area;
                _covered = area.Width > 0 && area.Height > 0
                    ? new bool[area.Width * area.Height]
                    : Array.Empty<bool>();
            }

            public bool IsCovered(int x, int y)
            {
                if (x < _area.X || x >= _area.Right || y < _area.Y || y >= _area.Bottom)
                {
                    return false;
                }

                return _covered[((y - _area.Y) * _area.Width) + (x - _area.X)];
            }

            public void Mark(Rect rect)
            {
                if (_covered.Length == 0)
                {
                    return;
                }

                Rect c = rect.Intersect(_area);
                for (int y = c.Y; y < c.Bottom; y++)
                {
                    int row = (y - _area.Y) * _area.Width;
                    for (int x = c.X; x < c.Right; x++)
                    {
                        _covered[row + (x - _area.X)] = true;
                    }
                }
            }
        }
    }
}
