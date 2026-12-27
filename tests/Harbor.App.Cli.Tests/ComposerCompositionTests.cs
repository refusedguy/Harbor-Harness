namespace Harbor.App.Cli.Tests;

/// <summary>
///     ADR-088 S7 composition: the CellForge composer adapter and the runner
///     share one HarborUiStore, so composer edits/queue state land in the
///     runner's store slice.
/// </summary>
public sealed class ComposerCompositionTests
{
    [Test]
    public async Task Composer_SharesRunnerStore_AndMirrorsStateThroughIt()
    {
        using ReplTestRig rig = ReplTestRig.Create();

        await Assert.That(ReferenceEquals(rig.Runner._replStore, rig.Composer.StateController.Store)).IsTrue();

        rig.Composer.InsertText("hello");
        await Assert.That(rig.Runner._replStore.State.Composer.Draft).IsEqualTo("hello");
        await Assert.That(rig.Runner._replStore.State.Composer.Cursor).IsEqualTo(5);

        rig.Composer.EnqueueQueued("queued");
        await Assert.That(rig.Runner._replStore.State.Composer.QueuedCount).IsEqualTo(1);

        rig.Composer.SetVimEnabled(true);
        await Assert.That(rig.Runner._replStore.State.Composer.Vim.Enabled).IsTrue();
    }
}
