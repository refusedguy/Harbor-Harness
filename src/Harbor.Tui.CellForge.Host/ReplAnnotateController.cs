using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Services;
using Cell = Harbor.Ui.Framework.Rendering.Cell;
using KeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using KeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using Rect = Harbor.Ui.Framework.Rendering.Rect;

using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the CellForge REPL's screenshot-markup host effects and clipboard
///     interactions: opening the markup overlay from the image viewer, the
///     markup modal key/mouse capture barrier, saving and sending annotated
///     images (bake, unique sibling path, image turn, the in-flight latch),
///     copy-on-select finish, code-block copy clicks and OSC 52 clipboard
///     writes. <see cref="ReplInputLoop" /> and <see cref="ReplClickRouter" />
///     route input here; the store and overlay still own the editing session.
/// </summary>
internal sealed class ReplAnnotateController(CellForgeReplRunner host)
{
    /// <summary>
    ///     Send-to-agent latch (issue #402): Press-only plus the busy refuse
    ///     already dedupes most double keypresses, but the validation await
    ///     below still yields — without this flag two Ctrl+Enter presses in
    ///     the same gap would each submit a turn. Two DELIBERATE sends still
    ///     produce two blocks, as specified.
    /// </summary>
    private bool _markupSendInFlight;

    /// <summary>True while a markup send is between validation and submit.</summary>
    internal bool MarkupSendInFlight => _markupSendInFlight;

    /// <summary>Whether the markup overlay is up (store snapshot mirrored onto the screen).</summary>
    internal bool MarkupOpen => host.Screen.Markup.Visible;

    /// <summary>
    ///     Host-owned markup/image modal gestures (#3617). Send is Press-only so
    ///     a held chord cannot submit a second billable turn; Save tolerates
    ///     legacy Repeat, matching IsMarkupSave.
    /// </summary>
    internal async Task HandleModalGestureAsync(string? actionId, KeyEventType eventType, CancellationToken ct)
    {
        switch (actionId)
        {
            case ReplModalKeyContexts.MarkupSend when eventType == KeyEventType.Press:
                await SendMarkupAsync(ct).ConfigureAwait(false);
                break;

            case ReplModalKeyContexts.MarkupSave
                when eventType is KeyEventType.Press or KeyEventType.Repeat:
                await SaveMarkupAsync(ct).ConfigureAwait(false);
                break;

            // #400 store-continuation unchanged: hide the viewer, open the
            // store session snapshotting the scroll, sync it immediately so
            // no key slips through before the next frame.
            case ReplModalKeyContexts.ImageAnnotate
                when (eventType is KeyEventType.Press or KeyEventType.Repeat) && host.Images.Source.HasValue:
            {
                var block = host.Images.Source.Value;
                host.Images.Hide();
                _ = host._replStore.Dispatch(new HarborAppMsg.OpenMarkup(
                    block.FullPath, block.Name, block.PixelWidth, block.PixelHeight,
                    host._replStore.State.Ui.ScrollOffset));
                host.Screen.SyncMarkup(host._replStore.State.Chat.Markup);
                host._replStore.DamageAll();
                host._wake.Writer.TryWrite(null);
                break;
            }
        }
    }

    /// <summary>
    ///     Markup overlay key barrier (#400): consumed gestures dispatch store
    ///     messages (the session lives in HarborUiState, transitions in the reducer),
    ///     everything else is swallowed. Returns false when the overlay is
    ///     closed so the host cascade continues.
    /// </summary>
    internal bool HandleMarkupKey(KeyEvent key)
    {
        if (!host.Screen.Markup.Visible)
        {
            return false;
        }

        if (host.Screen.Markup.HandleKey(key) is { } markupMsg)
        {
            // Close restores the scroll the open snapshotted: the overlay owns
            // no scroll of its own. The reducer restores the store offset;
            // ApplyStoreState mirrors it into the timeline next frame.
            bool closing = markupMsg is HarborAppMsg.CloseMarkup;
            _ = host._replStore.Dispatch(markupMsg);
            if (closing)
            {
                host.Screen.SyncMarkup(host._replStore.State.Chat.Markup);
            }

            host._wake.Writer.TryWrite(null);
        }

        return true;
    }

    /// <summary>
    ///     Markup mouse barrier (#400): clicks place/select through the store;
    ///     nothing reaches gates, cards, selection or the sidebar. Returns true
    ///     while the overlay is up so the click router swallows the event.
    /// </summary>
    internal bool TryCaptureMouse(in MouseEvent mouse)
    {
        if (!host.Screen.Markup.Visible)
        {
            return false;
        }

        if (host.Screen.Markup.HandleMouse(mouse, FullViewport()) is { } msg)
        {
            _ = host._replStore.Dispatch(msg);
            host._wake.Writer.TryWrite(null);
        }

        return true;
    }

    /// <summary>Fullscreen viewport the markup overlay maps mouse cells through.</summary>
    private Rect FullViewport() => new(0, 0, host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);

    /// <summary>
    ///     Copy-on-select release (killer features §P6.4): extracts the selected
    ///     text from the back buffer and ships it via OSC 52. Confirmation goes
    ///     to the transient toast seat, never the transcript.
    /// </summary>
    internal async Task FinishSelectionAsync(int releaseX, int releaseY, CancellationToken ct)
    {
        int cols = Math.Max(1, host.ScreenSession.CurrentCols);
        int rows = Math.Max(1, host.ScreenSession.CurrentRows);
        string? text = host._selection.OnRelease(
            releaseX, releaseY, cols, rows,
            (x, y) => x >= 0 && x < cols && y >= 0 && y < rows ? host.ScreenSession.PaintBuffer.Get(x, y) : Cell.Blank);
        host._selection.Clear();
        if (string.IsNullOrEmpty(text))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        await CopyToClipboardAsync(text, ct).ConfigureAwait(false);
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>
    ///     Code-block copy click: writes the OSC 52 sequence the bridge built,
    ///     clears the selection and wakes the frame. Returns false when the
    ///     press is not on a code copy hit.
    /// </summary>
    internal async Task<bool> TryHandleCodeCopyClickAsync(MouseEvent mouse, CancellationToken ct)
    {
        string? clipboardSequence = null;
        if (!host.Bridge.TryRouteCodeCopyClick(mouse, host.Screen.Toasts, osc52 => clipboardSequence = osc52))
        {
            return false;
        }

        if (clipboardSequence is not null)
        {
            await host.Backend.WriteAsync(
                Encoding.UTF8.GetBytes(clipboardSequence), ct).ConfigureAwait(false);
        }

        host._selection.Clear();
        host._wake.Writer.TryWrite(null);
        return true;
    }

    /// <summary>Writes text to the terminal clipboard via OSC 52 and confirms in a transient toast.</summary>
    internal async Task CopyToClipboardAsync(string text, CancellationToken ct)
    {
        await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(Osc52Clipboard.Encode(text)), ct).ConfigureAwait(false);
        host.Screen.Toasts.Show($"⧉ скопировано {text.Length} симв.", ToastKind.Success);
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>
    ///     Bakes the store session onto the source pixels and writes the
    ///     annotated copy into the workspace (issue #400 slice 1/2): read
    ///     source → <see cref="MarkupPngBaker.TryBake" /> → write sibling file
    ///     → timeline <c>ImageBlock</c> with real dimensions + store note.
    ///     Every failure lands in <c>MarkupFailed</c> as inline text — this
    ///     method never throws out of the input loop.
    /// </summary>
    internal async Task SaveMarkupAsync(CancellationToken ct)
    {
        var markup = host._replStore.State.Chat.Markup;
        if (!markup.IsOpen)
        {
            return;
        }

        if (markup.Model.Items.Length == 0)
        {
            Fail("Nothing to save yet — place an arrow, box or text first.");
            return;
        }

        byte[] source;
        try
        {
            source = await host.Ports.Files.ReadAllBytesAsync(markup.SourcePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail($"Cannot read {markup.SourceName}: {ex.Message}");
            return;
        }

        if (!MarkupPngBaker.TryBake(source, markup.Model, out byte[]? baked, out string bakeError) || baked is null)
        {
            Fail(bakeError);
            return;
        }

        string target = UniqueAnnotatedPath(markup.SourcePath, markup.SourceName, host.Ports.Files.DirectoryExists, host.Ports.Files.FileExists);
        try
        {
            await host.Ports.Files.WriteAllBytesAsync(target, baked, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail($"Cannot write {target}: {ex.Message}");
            return;
        }

        host.Bridge.AppendImageCard(target, "image/png", baked.Length, baked);
        _ = host._replStore.Dispatch(new HarborAppMsg.MarkupSaved(target));
        _ = host._replStore.Dispatch(new HarborAppMsg.AppendLine(ChatRole.System, $"Saved annotated image: {target}"));
        host._wake.Writer.TryWrite(null);
        return;

        void Fail(string error)
        {
            _ = host._replStore.Dispatch(new HarborAppMsg.MarkupFailed(error));
            host._wake.Writer.TryWrite(null);
        }
    }

    /// <summary>
    ///     Sends the SAVED annotated copy back to the agent as a real image
    ///     turn (issue #402 slice 2/2): validate the file through the same
    ///     <c>ImageAttachmentReader</c> every <c>/attach</c> goes through
    ///     (magic bytes, size cap, vision capability) and submit a user turn
    ///     carrying the baked PNG plus the <see cref="MarkupSendPreamble" />
    ///     text naming source, count and path. Every failure lands in
    ///     <c>MarkupFailed</c> as inline overlay text — a non-vision model is
    ///     a one-line note, never a raw provider 400. Baking stays silent;
    ///     only this explicit chord spends tokens. This method never throws
    ///     out of the input loop.
    /// </summary>
    internal async Task SendMarkupAsync(CancellationToken ct)
    {
        var markup = host._replStore.State.Chat.Markup;
        if (!markup.IsOpen || _markupSendInFlight)
        {
            return;
        }

        if (markup.Model.Items.Length == 0)
        {
            Fail("Nothing to send yet — place an arrow, box or text first.");
            return;
        }

        if (string.IsNullOrWhiteSpace(markup.SavedPath))
        {
            Fail("Save first (Ctrl+S), then send (Ctrl+Enter).");
            return;
        }

        if (host.Pipeline.IsBusy)
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host._wake.Writer.TryWrite(null);
            return;
        }

        _markupSendInFlight = true;
        try
        {
            var reader = host.Ports.Images;
            var read = await reader.ReadAsync(
                markup.SavedPath, host.SessionModel.ProviderId, host.SessionModel.Model, ct).ConfigureAwait(false);
            if (read.IsFailure)
            {
                Fail(read.Error);
                return;
            }

            string preamble = MarkupSendPreamble.Build(markup.SourceName, markup.Model.Items.Length, read.Value.Path);
            await host.Pipeline.SubmitImageTurnAsync(preamble, [read.Value], ct).ConfigureAwait(false);
        }
        finally
        {
            _markupSendInFlight = false;
        }

        return;

        void Fail(string error)
        {
            _ = host._replStore.Dispatch(new HarborAppMsg.MarkupFailed(error));
            host._wake.Writer.TryWrite(null);
        }
    }

    /// <summary>
    ///     Sibling path for the annotated copy: <c>&lt;stem&gt;.annotated.png</c>
    ///     next to the source (the workspace), numeric suffix while taken.
    ///     Falls back to the process working directory when the source dir is
    ///     missing or unusable.
    /// </summary>
    internal static string UniqueAnnotatedPath(
        string sourcePath,
        string sourceName,
        Func<string, bool>? directoryExists = null,
        Func<string, bool>? fileExists = null)
    {
        string dir = string.Empty;
        try
        {
            dir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
        {
            dir = string.Empty;
        }

        if (dir.Length == 0 || (directoryExists is not null && !directoryExists(dir)))
        {
            dir = Environment.CurrentDirectory;
        }

        string stem = Path.GetFileNameWithoutExtension(
            string.IsNullOrWhiteSpace(sourceName) ? "annotated" : sourceName);
        if (stem.Length == 0 || stem == "?")
        {
            stem = "annotated";
        }

        string candidate = Path.Combine(dir, stem + ".annotated.png");
        for (int i = 2; i < 100 && fileExists is not null && fileExists(candidate); i++)
        {
            candidate = Path.Combine(dir, stem + ".annotated-" + i + ".png");
        }

        return candidate;
    }
}
