using System.Collections.Immutable;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.State;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Pure tab-strip layout tests: focus-centred fit, title budget, overflow
///     split, clamping and the memo keyed by (snapshot, width).
/// </summary>
public class TabStripLayoutTests
{
    private static SessionId Sid(string id) => SessionId.Create(id);

    private static SessionTab Tab(string id, string title = "session") => new(Sid(id), title);

    private static TabStripState Strip(int activeIndex, params SessionTab[] tabs) => new()
    {
        Tabs = tabs.ToImmutableArray(),
        ActiveTabId = activeIndex >= 0 ? tabs[activeIndex].SessionId : null,
    };

    [Test]
    public async Task Plan_ReusesMemoForSameSnapshotAndWidth()
    {
        var layout = new TabStripLayout();
        TabStripState strip = Strip(0, Tab("a", "alpha"), Tab("b", "beta"));

        TabStripPlan first = layout.Plan(strip, 60);
        TabStripPlan second = layout.Plan(strip, 60);
        TabStripPlan resized = layout.Plan(strip, 40);
        TabStripPlan changed = layout.Plan(Strip(1, Tab("a", "alpha"), Tab("b", "beta")), 40);

        await Assert.That(first.Cells == second.Cells).IsTrue();
        await Assert.That(first).IsEqualTo(second);
        await Assert.That(resized.FirstVisible).IsEqualTo(0);
        await Assert.That(changed.Cells.Single(cell => cell.IsActive).Index).IsEqualTo(1);
    }

    [Test]
    public async Task Plan_HandsLeftoverColumnsToFocusedTabFirstThenRoundRobin()
    {
        var layout = new TabStripLayout();
        TabStripPlan plan = layout.Plan(Strip(1, Tab("a", "alpha"), Tab("b", "beta"), Tab("c", "gamma")), 60);

        var active = plan.Cells[1];
        var left = plan.Cells[0];
        var right = plan.Cells[2];
        await Assert.That(plan.IsVisible).IsTrue();
        await Assert.That(plan.Cells.Length).IsEqualTo(3);
        await Assert.That(active.IsActive).IsTrue();
        await Assert.That(active.Title).IsEqualTo("beta");
        await Assert.That(left.Title).IsEqualTo("alpha");
        await Assert.That(right.Title).IsEqualTo("gamma");
        await Assert.That(active.TitleCells >= left.TitleCells).IsTrue();
        await Assert.That(left.TitleCells >= right.TitleCells).IsTrue();
        await Assert.That(left.TitleCells - right.TitleCells).IsLessThanOrEqualTo(1);
        await Assert.That(active.TitleCells).IsLessThanOrEqualTo(TabStripLayout.MaxTitleCells);
    }

    [Test]
    public async Task Plan_OverflowKeepsFocusedTabAndPositionsTrailingChrome()
    {
        var layout = new TabStripLayout();
        var tabs = Enumerable.Range(0, 12).Select(i => Tab($"s{i}", $"session-number-{i}")).ToArray();
        TabStripPlan plan = layout.Plan(Strip(6, tabs), 40);

        await Assert.That(plan.IsVisible).IsTrue();
        await Assert.That(plan.FirstVisible).IsGreaterThan(0);
        await Assert.That(plan.HiddenLeft).IsEqualTo(plan.FirstVisible);
        await Assert.That(plan.MoreLeft).IsTrue();
        await Assert.That(plan.HiddenRight).IsGreaterThan(0);
        await Assert.That(plan.OverflowX).IsGreaterThanOrEqualTo(0);
        await Assert.That(plan.NewSessionX).IsGreaterThanOrEqualTo(0);
        await Assert.That(plan.OverflowX).IsGreaterThan(plan.NewSessionX);

        var active = plan.Cells.Single(cell => cell.IsActive);
        await Assert.That(active.Index).IsEqualTo(6);
        await Assert.That(active.TitleCells).IsGreaterThan(0);
    }

    [Test]
    public async Task Plan_SqueezedWidthClampsEveryCellInsideTheRow()
    {
        var layout = new TabStripLayout();
        TabStripState strip = Strip(2,
            Tab("a", "a-rather-long-session-title-0"),
            Tab("b", "a-rather-long-session-title-1"),
            Tab("c", "a-rather-long-session-title-2"),
            Tab("d", "a-rather-long-session-title-3"));

        for (int width = 1; width <= 16; width++)
        {
            TabStripPlan plan = layout.Plan(strip, width);
            await Assert.That(plan.IsVisible).IsTrue();
            foreach (TabCell cell in plan.Cells)
            {
                await Assert.That(cell.X).IsGreaterThanOrEqualTo(0);
                await Assert.That(cell.Width).IsGreaterThanOrEqualTo(0);
                await Assert.That(cell.X + cell.Width).IsLessThanOrEqualTo(width);
                await Assert.That(cell.TitleCells).IsLessThanOrEqualTo(TabStripLayout.MaxTitleCells);
            }

            if (plan.OverflowX >= 0)
                await Assert.That(plan.OverflowX).IsLessThanOrEqualTo(width);
            if (plan.NewSessionX >= 0)
                await Assert.That(plan.NewSessionX).IsLessThan(width);
        }
    }

    [Test]
    public async Task Plan_PinnedUnreadAndErrorMarkersReachTheCell()
    {
        var layout = new TabStripLayout();
        var strip = new TabStripState
        {
            Tabs = ImmutableArray.Create(
                new SessionTab(Sid("a"), "alpha", IsDirty: true, IsPinned: true, HasError: true),
                Tab("b", "beta")),
            ActiveTabId = Sid("a"),
        };

        TabStripPlan plan = layout.Plan(strip, 60);
        TabCell first = plan.Cells[0];
        await Assert.That(first.HasPinMarker).IsTrue();
        await Assert.That(first.HasDirtyMarker).IsTrue();
        await Assert.That(first.HasErrorMarker).IsTrue();
        await Assert.That(first.TitleX).IsEqualTo(first.X + TabStripLayout.PinWidth + TabStripLayout.DotWidth + TabStripLayout.GapWidth);
        await Assert.That(first.HasCloseGlyph).IsTrue();
        await Assert.That(first.CloseX).IsEqualTo(first.X + first.Width - 1);
    }

    [Test]
    public async Task OverflowLabel_FormatsDigits()
    {
        var buffer = new char[TabStripLayout.OverflowLabelMaxChars];
        int length = TabStripLayout.FormatOverflowLabel(123, buffer);

        await Assert.That(new string(buffer, 0, length)).IsEqualTo("+123");
        await Assert.That(TabStripLayout.FormatOverflowLabel(0, buffer)).IsEqualTo(0);
        await Assert.That(TabStripLayout.FormatOverflowLabel(9, buffer)).IsEqualTo(2);
    }
}
