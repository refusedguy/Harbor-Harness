using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Harbor.Tui.CellForge.CodeGen.DevReload;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Issue #3358: the pipeline creates a <see cref="DevFileWatcher"/> and
///     an edit to the watched file triggers a debounced rebuild on its own.
///     No test code calls <see cref="DevReloadPipeline.Poll"/> directly.
/// </summary>
[NotInParallel]
public class DevFileWatcherTests
{
    private static readonly TimeSpan WatchTimeout = TimeSpan.FromSeconds(30);

    private const string V1 = """
        panel "main":
            .text "hello"
            text "done"
        """;

    private const string V2 = """
        panel "main":
            .text "goodbye"
            text "done"
        """;

    private static string WriteMarkup(string text)
    {
        string path = Path.Combine(Path.GetTempPath(), $"harbor-watch-{Guid.NewGuid():N}.harbor-ui");
        File.WriteAllText(path, text);
        return path;
    }

    // Atomic replace so the polling watcher never observes a half-written file
    // whose transient stamp could be consumed and lost.
    private static void ReplaceMarkup(string path, string text)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    [Test]
    public async Task WatchFile_FileEdit_RebuildsWithoutManualPoll()
    {
        string path = WriteMarkup(V1);
        try
        {
            var pipeline = new DevReloadPipeline(
                () => File.ReadAllText(path),
                debounce: TimeSpan.FromMilliseconds(30));
            var published = new TaskCompletionSource<ReloadCommitResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            void OnCommit(ReloadCommitResult result)
            {
                if (result.Outcome == ReloadCommitOutcome.Published && result.Generation == 2)
                    published.TrySetResult(result);
            }

            using var watcher = pipeline.WatchFile(
                path, pollInterval: TimeSpan.FromMilliseconds(20), onCommit: OnCommit);

            await Assert.That(watcher.InitialResult.Outcome).IsEqualTo(ReloadCommitOutcome.Published);
            await Assert.That(ReferenceEquals(watcher.Pipeline, pipeline)).IsTrue();
            await Assert.That(pipeline.Current!.Interpreter.TextOf(1)).IsEqualTo("hello");
            int initialGeneration = pipeline.Generation;

            ReplaceMarkup(path, V2);

            // The watcher's own timer observes the new stamp and publishes once
            // the quiet window closes. Nothing here drives the pipeline by hand.
            await published.Task.WaitAsync(WatchTimeout);

            await Assert.That(pipeline.Generation).IsEqualTo(initialGeneration + 1);
            await Assert.That(pipeline.Current!.Interpreter.TextOf(1)).IsEqualTo("goodbye");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task WatchFile_ObserverSeesInitialAndRebuildDecisions()
    {
        string path = WriteMarkup(V1);
        try
        {
            var seen = new ConcurrentQueue<ReloadCommitResult>();
            var published = new TaskCompletionSource<ReloadCommitResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            void OnCommit(ReloadCommitResult result)
            {
                seen.Enqueue(result);
                if (result.Outcome == ReloadCommitOutcome.Published && result.Generation == 2)
                    published.TrySetResult(result);
            }

            var pipeline = new DevReloadPipeline(
                () => File.ReadAllText(path),
                debounce: TimeSpan.FromMilliseconds(30));
            using var watcher = pipeline.WatchFile(
                path,
                pollInterval: TimeSpan.FromMilliseconds(20),
                onCommit: OnCommit);

            await Assert.That(seen.TryDequeue(out var initial)).IsTrue();
            await Assert.That(initial!.Outcome).IsEqualTo(ReloadCommitOutcome.Published);
            await Assert.That(watcher.InitialResult.Outcome).IsEqualTo(ReloadCommitOutcome.Published);

            ReplaceMarkup(path, V2);
            await published.Task.WaitAsync(WatchTimeout);

            await Assert.That(pipeline.Generation).IsEqualTo(2);
            await Assert.That(pipeline.Current!.Interpreter.TextOf(1)).IsEqualTo("goodbye");

            // Debounced decisions precede the publish; find the one that
            // actually swapped the tree instead of assuming queue order.
            bool sawRebuild = false;
            while (seen.TryDequeue(out var observed))
            {
                if (observed.Outcome == ReloadCommitOutcome.Published && observed.DidPublish)
                {
                    sawRebuild = true;
                    break;
                }
            }

            await Assert.That(sawRebuild).IsTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
