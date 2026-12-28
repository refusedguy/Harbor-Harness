using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the at-mention file picker: lazy view/layer creation, the trigger
///     range the committed path replaces, the <c>rg --files</c> scan against the
///     active session directory, commit back into the composer and TEA store,
///     and bounded preview reads.
/// </summary>
internal sealed class ReplFilePickerController(CellForgeReplRunner host)
{
    private FilePickerController? _controller;
    private FilePickerView? _picker;
    private FilePickerOverlayLayer? _layer;
    private int _replaceStart = -1;
    private int _replaceLength;

    /// <summary>App-owned picker controller over the shared picker state.</summary>
    internal FilePickerController Controller => _controller ??= new FilePickerController(Commit, ReadPreview, FilePickerView.FilterWithEngine);

    /// <summary>The at-mention file picker widget.</summary>
    internal FilePickerView Picker => _picker ??= new FilePickerView(Controller);

    /// <summary>Overlay layer that paints and hit-tests the file picker.</summary>
    internal FilePickerOverlayLayer Layer => _layer ??= new FilePickerOverlayLayer(Picker);

    /// <summary>True while the picker is open.</summary>
    internal bool Visible => Picker.Visible;

    internal async Task OpenAsync(CancellationToken ct)
    {
        if (Visible
            || !host._composer.Buffer.TryScanAutocomplete(out AutocompleteTrigger trigger)
            || trigger.Mode != AutocompleteMode.Reference)
        {
            return;
        }

        string directory = string.IsNullOrWhiteSpace(host.SessionModel.Directory)
            ? Environment.CurrentDirectory
            : host.SessionModel.Directory;
        Result<string> listed = await host.Ports.Files.RunRgFilesAsync(directory, ct).ConfigureAwait(false);
        IReadOnlyList<FilePickerItem> files = listed.IsSuccess
            ? FilePickerCatalog.ParseRgFiles(listed.Value, directory)
            : [];
        _replaceStart = trigger.AnchorIndex;
        _replaceLength = 1 + trigger.QueryLength;
        Picker.Show(files);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    private void Commit(FilePickerItem item)
    {
        int length = host._composer.Buffer.Length;
        int start = Math.Clamp(_replaceStart, 0, length);
        int count = Math.Clamp(_replaceLength, 0, length - start);
        _ = host._composer.ReplaceBufferRange(start, count, "@" + item.Path + " ");
        _ = host._replStore.Dispatch(new HarborAppMsg.InputText(host._composer.Buffer.SnapshotText()));
        _replaceStart = -1;
        _replaceLength = 0;
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    private IReadOnlyList<string>? ReadPreview(FilePickerItem item)
    {
        string directory = string.IsNullOrWhiteSpace(host.SessionModel.Directory)
            ? Environment.CurrentDirectory
            : host.SessionModel.Directory;
        string path = Path.IsPathRooted(item.Path) ? item.Path : Path.Combine(directory, item.Path);
        return host.Ports.Files.ReadLines(path, FilePickerView.MaxPreviewLines);
    }
}
