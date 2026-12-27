using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Tests;

public class SideBarProjectionTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    [Test]
    public async Task Project_EmptyState_LeavesOptionalCollectionsUnset()
    {
        SideBarState projected = SideBarProjection.ProjectFromStore(new HarborUiState());
        await Assert.That(projected.Sessions).IsNull();
        await Assert.That(projected.ModifiedFiles).IsNull();
        await Assert.That(projected.Model).IsNull();
        await Assert.That(projected.Agent).IsNull();
        await Assert.That(projected.MessageCount).IsEqualTo(0);
    }

    [Test]
    public async Task Project_ModifiedFiles_DedupesInFirstSeenOrder()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                ToolCalls = ImmutableArray.Create(
                    new ToolCallSnapshot("1", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/a.cs"),
                    new ToolCallSnapshot("2", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/b.cs"),
                    new ToolCallSnapshot("3", "edit", "✎", string.Empty, ToolCallState.Success, "ok", true, "src/a.cs")),
            },
        };

        SideBarState projected = SideBarProjection.ProjectFromStore(state);

        await Assert.That(projected.ModifiedFiles).IsNotNull();
        await Assert.That(projected.ModifiedFiles!.Count).IsEqualTo(2);
        await Assert.That(projected.ModifiedFiles[0]).IsEqualTo("src/a.cs");
        await Assert.That(projected.ModifiedFiles[1]).IsEqualTo("src/b.cs");
    }

    [Test]
    public async Task Cache_IgnoresNonSidebarInputAndReprojectsModelOrAgent()
    {
        var cache = new SideBarProjectionCache();
        var baseline = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Model = "m1",
                AgentName = "code",
                Sessions = ImmutableArray.Create(
                    new SessionInfo(SessionId.Create("s1"), "one", Epoch, Epoch, "active")),
                ActiveSessionId = SessionId.Create("s1"),
            },
        };

        SideBarState first = SideBarProjection.Project(baseline, cache);
        var withScroll = new HarborUiState
        {
            Chat = baseline.Chat,
            Ui = baseline.Ui with { ScrollOffset = 7 },
        };
        SideBarState same = SideBarProjection.Project(withScroll, cache);
        await Assert.That(ReferenceEquals(same, first)).IsTrue();
        await Assert.That(cache.MissCount).IsEqualTo(1);

        var newModel = new HarborUiState { Chat = baseline.Chat with { Model = "m2" }, Ui = baseline.Ui };
        SideBarState reprojected = SideBarProjection.Project(newModel, cache);
        await Assert.That(ReferenceEquals(reprojected, first)).IsFalse();
        await Assert.That(reprojected.Model).IsEqualTo("m2");
        await Assert.That(cache.MissCount).IsEqualTo(2);

        var newAgent = new HarborUiState { Chat = baseline.Chat with { AgentName = "plan" }, Ui = baseline.Ui };
        SideBarState agentChanged = SideBarProjection.Project(newAgent, cache);
        await Assert.That(agentChanged.Agent).IsEqualTo("plan");
        await Assert.That(cache.MissCount).IsEqualTo(3);
    }

    [Test]
    public async Task SideBarLayout_Area_AndPolicy_StayWithLayoutOwner()
    {
        Rect area = SideBarLayout.Area(160, 40);
        await Assert.That(area.Width).IsEqualTo(SideBarLayout.DefaultWidth);
        await Assert.That(area.Height).IsEqualTo(40);
        await Assert.That(SideBarLayout.ShouldShow(SideBarLayout.AutoShowMinWidth, SideBarLayout.AutoShowMinHeight)).IsTrue();
        await Assert.That(SideBarLayout.ClampWidth(SideBarLayout.MaxWidth + 10)).IsEqualTo(SideBarLayout.MaxWidth);
    }
}
