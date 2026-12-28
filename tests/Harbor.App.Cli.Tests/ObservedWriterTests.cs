using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Writer-delegate ordering and fault observation for the onboarding wizard
///     and slash dispatch paths (HC-45).
/// </summary>
public class ObservedWriterTests
{
    [Test]
    public async Task ObservedSequentialWriter_PreservesWizardWriteOrder()
    {
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new List<string>();
        var completed = new List<string>();
        var writer = new ObservedSequentialWriter(async message =>
        {
            started.Add(message);
            if (message == "Welcome")
            {
                await releaseFirst.Task.ConfigureAwait(false);
            }
            completed.Add(message);
        });

        writer.Write("Welcome");
        writer.Write("Provider?");
        writer.Write("Model?");

        // A synchronous writer delegate must not start line 2 before line 1 has
        // settled: that is the ordering guarantee the wizard output depends on.
        await Assert.That(started.SequenceEqual(["Welcome"])).IsTrue();

        releaseFirst.SetResult();
        await writer.FlushAsync();

        await Assert.That(completed.SequenceEqual(["Welcome", "Provider?", "Model?"])).IsTrue();
    }

    [Test]
    public async Task ObservedSequentialWriter_ObservesFault_AndKeepsDraining()
    {
        var observed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new List<string>();
        var writer = new ObservedSequentialWriter(
            message =>
            {
                if (message == "boom")
                {
                    return Task.FromException(new InvalidOperationException("writer is down"));
                }
                completed.Add(message);
                return Task.CompletedTask;
            },
            ex => observed.TrySetResult(ex));

        writer.Write("boom");
        writer.Write("after");
        await writer.FlushAsync();

        Exception? fault = await observed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(fault).IsTypeOf<InvalidOperationException>();
        await Assert.That(fault.Message).IsEqualTo("writer is down");
        await Assert.That(completed.SequenceEqual(["after"])).IsTrue()
            .Because("a reported fault must not poison later lines in the queue");
    }
}
