using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the queued-prompt dock: lazy dock creation, the prompt-inject and
///     changed callbacks that mirror depth into the bridge, the empty-queue
///     notice, and the open action.
/// </summary>
internal sealed class ReplQueuedDockController(CellForgeReplRunner host)
{
    private QueuedPromptDock? _dock;

    /// <summary>Queued-prompt dock (Ctrl+X q / /queue).</summary>
    internal QueuedPromptDock Dock => _dock ??= CreateDock();

    /// <summary>True when the queue dock is open (lazy-safe for input barriers).</summary>
    internal bool IsOpen => _dock is { IsOpen: true };

    private QueuedPromptDock CreateDock()
    {
        var dock = new QueuedPromptDock(host._composer);
        dock.SetInjectHandler(text => host.Pipeline.InjectQueuedPrompt(text));
        dock.SetChangedHandler(() =>
        {
            host.Bridge.SetQueuedCount(host._composer.QueuedCount);
            host._wake.Writer.TryWrite(null);
        });
        return dock;
    }

    internal void Open()
    {
        host._palette.Controller.Hide();
        if (host._composer.QueuedCount == 0)
        {
            host.Bridge.AppendSystemLine("queue is empty");
            host._wake.Writer.TryWrite(null);
            return;
        }

        Dock.Open();
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }
}
