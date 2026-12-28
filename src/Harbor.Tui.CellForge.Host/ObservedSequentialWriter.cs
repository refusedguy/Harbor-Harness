using Harbor.Abstractions.Tools;
using Harbor.Terminal.Abstractions;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Serializes fire-and-forget writes in call order and observes every fault
///     through <see cref="TaskFireAndForget.Forget" />.
/// </summary>
/// <remarks>
///     The onboarding wizard and slash dispatcher take a synchronous
///     <c>Action&lt;string&gt;</c> writer, while renderer writes are async. A bare
///     discard there can reorder lines and leaves a fault unobserved. This
///     adapter starts each write only after the previous one settles, reports
///     faults through the caller's sink, and exposes <see cref="FlushAsync" />
///     so the call site can await the tail before returning.
/// </remarks>
internal sealed class ObservedSequentialWriter
{
    private readonly Func<string, Task> _write;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    internal ObservedSequentialWriter(Func<string, Task> write, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(write);
        _write = write;
        _onError = onError;
    }

    /// <summary>
    ///     Adapt <see cref="ITuiRenderer.WriteLineAsync" /> (a
    ///     <c>Task&lt;Result&gt;</c>) to a plain <c>Func&lt;string, Task&gt;</c>
    ///     without dropping the returned task: the adapter awaits the renderer
    ///     write so ordering and fault observation stay with the queue.
    /// </summary>
    internal static Func<string, Task> ForRenderer(ITuiRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return message => AwaitWriteLineAsync(renderer, message);
    }

    private static async Task AwaitWriteLineAsync(ITuiRenderer renderer, string message)
    {
        await renderer.WriteLineAsync(message).ConfigureAwait(false);
    }

    internal void Write(string text)
    {
        Task next;
        lock (_gate)
        {
            next = WriteAfterAsync(_tail, text);
            _tail = next;
        }

        TaskFireAndForget.Forget(next, _onError);
    }

    private async Task WriteAfterAsync(Task previous, string text)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // The previous link's fault was observed by its own Forget continuation;
            // keep draining later writes instead of poisoning the queue.
        }

        await _write(text).ConfigureAwait(false);
    }

    internal async Task FlushAsync()
    {
        Task tail;
        lock (_gate)
        {
            tail = _tail;
        }

        try
        {
            await tail.ConfigureAwait(false);
        }
        catch
        {
            // Faults are reported by the TaskFireAndForget observer attached per write.
        }
    }
}
