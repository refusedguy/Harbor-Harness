using Harbor.Abstractions.Models;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP6a: <see cref="ReplFrameModel" /> owns the ENG7 gate baseline, the
///     memoized status snapshot, context/cost sync and changed-only timeline
///     geometry; <see cref="ReplWelcomePresenter" /> owns welcome activation,
///     stage paint state, Kitty tile cadence and the welcome-to-workspace
///     transition. <see cref="ReplFrameRenderer" /> reads both owners.
/// </summary>
[NotInParallel("process-env")]
public class ReplFrameOwnershipTests
{
    private static void Sync(ReplTestRig rig, int cols, int rows)
    {
        rig.Runner.Shell.Sync(cols, rows);
        rig.Screen.Tree.Solve(cols, rows);
    }

    [Test]
    public async Task FrameModel_OwnsGateBaselineStatusMemoContextAndGeometry()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40);
        ReplFrameModel model = rig.Runner.FrameModel;
        await Assert.That(rig.Runner.FrameModel).IsSameReferenceAs(model);

        var state = rig.Runner._replStore.State;
        await Assert.That(model.IsModelVersionChanged(rig.Runner._replStore.Revision, rig.Runner._frameDirtySeq)).IsTrue();
        await Assert.That(model.IsGeometryChanged(120, 40)).IsTrue();

        model.SnapshotFrameModel();
        await Assert.That(model.IsModelVersionChanged(rig.Runner._replStore.Revision, rig.Runner._frameDirtySeq)).IsFalse();
        await Assert.That(model.IsGeometryChanged(120, 40)).IsFalse();
        await Assert.That(model.IsGeometryChanged(121, 40)).IsTrue();
        await Assert.That(model.IsModelVersionChanged(rig.Runner._replStore.Revision + 1, rig.Runner._frameDirtySeq)).IsTrue();
        await Assert.That(model.IsModelVersionChanged(rig.Runner._replStore.Revision, rig.Runner._frameDirtySeq + 1)).IsTrue();

        HarborUiState first = model.ProjectStatusSnapshot(state, 20, 40);
        HarborUiState second = model.ProjectStatusSnapshot(state, 20, 40);
        await Assert.That(ReferenceEquals(first, second)).IsTrue();

        model.InvalidateStatusSnapshot();
        HarborUiState rebuilt = model.ProjectStatusSnapshot(state, 20, 40);
        await Assert.That(ReferenceEquals(first, rebuilt)).IsFalse();

        rig.Screen.Sidebar!.State = rig.Screen.Sidebar.State with { ContextWindow = 100_000 };
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(TestEvents.StepFinishUpdate(
            usage: new Usage(4_000, 500, 0, 0, 0),
            partial: AssistantMessage.Empty(rig.SessionModel.Id, rig.SessionModel.Model))));
        model.SyncStatusContext();
        await Assert.That(rig.Status.ContextWindow).IsEqualTo(100_000);
        await Assert.That(rig.Status.ContextTokensUsed).IsEqualTo(4_000);

        long beforeGeometry = rig.Runner._replStore.Revision;
        model.PublishTimelineGeometry(40, 20);
        long afterFirst = rig.Runner._replStore.Revision;
        await Assert.That(afterFirst).IsGreaterThan(beforeGeometry);
        model.PublishTimelineGeometry(40, 20);
        await Assert.That(rig.Runner._replStore.Revision).IsEqualTo(afterFirst);
    }

    [Test]
    public async Task WelcomePresenter_OwnsStageActivationPaintAndTransition()
    {
        MotionPreference.SetOverrideForTests(false);
        try
        {
            using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
            rig.Runner.EnableWelcomeSplash("model: test/test-model");
            rig.Runner.WelcomeController.SetTransitionEnabled(true);
            Sync(rig, 120, 40);
            ReplWelcomePresenter welcome = rig.Runner.Welcome;
            await Assert.That(rig.Runner.Welcome).IsSameReferenceAs(welcome);
            await Assert.That(welcome.Active).IsTrue();
            await Assert.That(welcome.StageAnimating).IsTrue();
            await Assert.That(welcome.StagePainted).IsFalse();
            await Assert.That(welcome.IsLeaving(welcomeActive: true)).IsFalse();

            welcome.PaintStage(120, 40, 1000, overlayUp: false);
            await Assert.That(rig.Screen.Timeline.Stage.Visible).IsTrue();
            await Assert.That(welcome.StagePainted).IsTrue();
            await Assert.That(welcome.IsFrameDue(1000)).IsTrue();
            await Assert.That(welcome.IsLeaving(welcomeActive: false)).IsTrue();

            rig.Screen.Shell.SetPageActive(true);
            await Assert.That(welcome.StageAnimating).IsFalse();
            await Assert.That(welcome.ResolveStageActive(welcomeActive: true)).IsFalse();
            await Assert.That(welcome.StagePainted).IsFalse();
            rig.Screen.Shell.SetPageActive(false);

            welcome.PaintStage(120, 40, 1100, overlayUp: false);
            rig.Bridge.AppendSystemLine("workspace marker");
            await Assert.That(welcome.Active).IsFalse();
            await Assert.That(welcome.IsLeaving(welcomeActive: false)).IsTrue();
            welcome.FinishLeavingWelcome(120, 40);
            await Assert.That(welcome.TransitionActive).IsTrue();
            await Assert.That(welcome.StagePainted).IsFalse();

            welcome.CancelTransitionOnResize(120, 40);
            await Assert.That(welcome.TransitionActive).IsTrue();
            welcome.CancelTransitionOnResize(121, 40);
            await Assert.That(welcome.TransitionActive).IsFalse();
        }
        finally
        {
            MotionPreference.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task Renderer_TransitionsWelcomeThroughPresenterOwner()
    {
        MotionPreference.SetOverrideForTests(false);
        try
        {
            using var rig = ReplTestRig.Create(cols: 120, rows: 40, shell: ShellChromeConfig.Default);
            rig.Runner.EnableWelcomeSplash("model: test/test-model");
            rig.Runner.WelcomeController.SetTransitionEnabled(true);
            var renderer = new ReplFrameRenderer(rig.Runner);

            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);
            await Assert.That(rig.Runner.Welcome.StagePainted).IsTrue();

            rig.Bridge.AppendSystemLine("workspace marker");
            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Runner.Welcome.Active).IsFalse();
            await Assert.That(rig.Runner.Welcome.TransitionActive).IsTrue();
            await Assert.That(rig.Runner.Welcome.StagePainted).IsFalse();
            await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);

            rig.Runner.Welcome.CancelTransitionOnResize(121, 40);
            await Assert.That(rig.Runner.Welcome.TransitionActive).IsFalse();
        }
        finally
        {
            MotionPreference.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task WelcomePresenter_KittyCadence_RoundsToSceneBucket_AndOverlayYieldsStage()
    {
        string? previous = Environment.GetEnvironmentVariable("HARBOR_INLINE_IMAGE");
        Environment.SetEnvironmentVariable("HARBOR_INLINE_IMAGE", "kitty");
        MotionPreference.SetOverrideForTests(false);
        try
        {
            using var rig = ReplTestRig.Create(cols: 120, rows: 40);
            rig.ScreenSession.Images.Kind = InlineImageKind.KittyApc;
            rig.Runner.EnableWelcomeSplash("model: test/test-model");
            ReplWelcomePresenter welcome = rig.Runner.Welcome;
            long nowMs = 1000;
            long bucketMs = WelcomeProjection.SceneBucketMs;
            long nextBucketStart = (((nowMs / bucketMs) + 1) * bucketMs);

            await Assert.That(welcome.KittyOwnsStage).IsTrue();
            welcome.PaintStage(120, 40, nowMs, overlayUp: false);
            await Assert.That(rig.Screen.Timeline.Stage.KittyAvailable).IsTrue();
            await Assert.That(welcome.IsFrameDue(nextBucketStart - 1)).IsFalse();
            await Assert.That(welcome.IsFrameDue(nextBucketStart)).IsTrue();

            rig.Runner.Commands.OpenCommandPalette();
            await Assert.That(welcome.KittyOwnsStage).IsFalse();
            await Assert.That(welcome.IsFrameDue(nowMs)).IsTrue();
            welcome.PaintStage(120, 40, nowMs, overlayUp: true);
            await Assert.That(rig.Screen.Timeline.Stage.KittyAvailable).IsFalse();
        }
        finally
        {
            MotionPreference.SetOverrideForTests(null);
            Environment.SetEnvironmentVariable("HARBOR_INLINE_IMAGE", previous);
        }
    }
}
