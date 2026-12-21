using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// O7 (#1482): the queue dock's dialog half, seated entirely on seams that
/// already exist. The visible counter lives in <see cref="ComposerPanel"/> and
/// reads <see cref="ComposerController.QueuedCounterText"/> directly; when the
/// user opens the queue, this coordinator shows the waiting prompts oldest-first
/// through the stock <see cref="DialogOverlay"/> and pushes the dock seat onto
/// the screen's overlay stack.
/// <para>
/// Actions: <c>e</c>/Enter edits the selected prompt (removes it and returns
/// it to the composer), <c>x</c> cancels it, <c>i</c> injects it into the
/// active run through <see cref="OnInject"/>. The legacy "Undo newest" /
/// "Delete newest" methods remain aliases over the same operations.
/// </para>
/// </summary>
public sealed class QueuedPromptDock
{
    private readonly ComposerController _composer;
    private readonly DialogOverlay _dialog = new();
    private readonly QueuedPromptDockLayer _layer;

    public QueuedPromptDock(ComposerController composer)
    {
        _composer = composer ?? throw new ArgumentNullException(nameof(composer));
        _layer = new QueuedPromptDockLayer(_dialog);
    }

    /// <summary>The composer-backed dock counter (empty when the queue is empty).</summary>
    public string CounterText => _composer.QueuedCounterText() ?? string.Empty;

    /// <summary>The stock dialog model this dock drives.</summary>
    public DialogOverlay Dialog => _dialog;

    /// <summary>The overlay seat hosting <see cref="Dialog"/>.</summary>
    public QueuedPromptDockLayer Layer => _layer;

    private Action<string>? _onInject;
    private Action? _onChanged;

    /// <summary>Host callback for <c>i</c>: injects one queued prompt into the active run.</summary>
    public void SetInjectHandler(Action<string>? handler) => _onInject = handler;

    /// <summary>Called after a queue mutation so the host can mirror the depth.</summary>
    public void SetChangedHandler(Action? handler) => _onChanged = handler;

    public bool IsOpen => _dialog.Visible;

    /// <summary>Selected queued-prompt index, or -1 when the dock is closed/empty.</summary>
    public int SelectedIndex
    {
        get
        {
            int count = _composer.QueuedCount;
            if (!_dialog.Visible || count == 0)
            {
                return -1;
            }

            return Math.Clamp(_dialog.SelectedIndex, 0, count - 1);
        }
    }

    /// <summary>
    /// Opens the queue dialog with the waiting prompts oldest-first. A no-op
    /// (dismiss) on an empty queue — the counter is the only rail state then.
    /// </summary>
    public void Open()
    {
        var prompts = _composer.QueuedPrompts;
        if (prompts.Count == 0)
        {
            _dialog.Dismiss();
            return;
        }

        _dialog.ShowSelect(
            title: "Queued prompts",
            message: "↑↓ select · e edit · x cancel · i inject · esc close",
            options: prompts,
            selectedIndex: prompts.Count - 1,
            okLabel: "Edit",
            cancelLabel: "Cancel ×");
    }

    /// <summary>Routes one key while the dock is open.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!_dialog.Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (key.Key == KeyCode.Escape)
        {
            Close();
            return true;
        }

        if (key.EventType is KeyEventType.Press or KeyEventType.Repeat
            && key.Key == KeyCode.Char
            && key.Modifiers.IsUnmodified())
        {
            switch (key.Character.Value)
            {
                case 'e':
                case 'E':
                    return EditSelected();
                case 'x':
                case 'X':
                    return CancelSelected();
                case 'i':
                case 'I':
                    return InjectSelected();
            }
        }

        if (key.Key == KeyCode.Enter && key.EventType is KeyEventType.Press or KeyEventType.Repeat)
        {
            return EditSelected();
        }

        return _dialog.HandleKey(key);
    }

    /// <summary>Edits the selected prompt: removes it and restores its text to the composer.</summary>
    public bool EditSelected() => Edit(SelectedIndex);

    /// <summary>Cancels the selected prompt without restoring it.</summary>
    public bool CancelSelected() => Cancel(SelectedIndex);

    /// <summary>Injects the selected prompt into the active run (when <see cref="OnInject"/> is set).</summary>
    public bool InjectSelected() => Inject(SelectedIndex);

    /// <summary>Edits the queued prompt at <paramref name="index" /> (oldest-first).</summary>
    public bool Edit(int index)
    {
        if (!_composer.TryRemoveQueuedAt(index, out string text))
        {
            return false;
        }

        _composer.RestoreToComposer(text);
        AfterChange();
        return true;
    }

    /// <summary>Cancels the queued prompt at <paramref name="index" /> (oldest-first).</summary>
    public bool Cancel(int index)
    {
        if (!_composer.TryRemoveQueuedAt(index, out _))
        {
            return false;
        }

        AfterChange();
        return true;
    }

    /// <summary>
    /// Removes the queued prompt at <paramref name="index" /> and hands it to
    /// <see cref="OnInject"/>. Without a callback the entry is left queued.
    /// </summary>
    public bool Inject(int index)
    {
        if (_onInject is not { } inject || !_composer.TryRemoveQueuedAt(index, out string text))
        {
            return false;
        }

        inject(text);
        AfterChange();
        return true;
    }

    /// <summary>
    /// Undo the newest entry: drop it and hand its text back to the composer
    /// (caret at the end). Refreshes the dialog for the remaining entries, or
    /// closes it when the queue drains.
    /// </summary>
    public bool UndoNewest()
    {
        int count = _composer.QueuedCount;
        return count > 0 && Edit(count - 1);
    }

    /// <summary>
    /// Delete the newest entry without returning its text to the composer.
    /// Refreshes the dialog for the remaining entries, or closes it when the
    /// queue drains.
    /// </summary>
    public bool DeleteNewest()
    {
        int count = _composer.QueuedCount;
        return count > 0 && Cancel(count - 1);
    }

    public void Close() => _dialog.Dismiss();

    private void AfterChange()
    {
        _onChanged?.Invoke();
        if (_composer.QueuedCount == 0)
        {
            _dialog.Dismiss();
        }
        else
        {
            Open();
        }
    }
}

/// <summary>
/// Dedicated overlay seat for <see cref="QueuedPromptDock" /> so the dock
/// never shares the main dialog's layer id; modal and opaque like the stock
/// layer.
/// </summary>
public sealed class QueuedPromptDockLayer : OverlayLayerBase<DialogOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "queue-dock";

    /// <summary>Wraps the dock's dialog.</summary>
    public QueuedPromptDockLayer(DialogOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
