using System.Runtime.CompilerServices;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Large sessions picker: search in the header, project scope toggle,
///     Pinned/Today/Earlier groups, status gutter, relative time, preview on
///     demand, inline rename and two-step in-row delete. State, key routing and
///     I/O live in <see cref="SessionPickerUiState" /> and
///     <see cref="SessionPickerController" />; this overlay only paints,
///     hit-tests and forwards keys.
/// </summary>
public sealed class SessionPickerOverlay
{
    public const int MinWidth = 42;
    public const int MaxWidth = 98;
    public const int MinHeight = 8;
    public const int MaxHeight = 24;
    public const string Shortcut = "Ctrl+T";
    public const string SlashCommand = "/sessions";

    private const int Padding = 1;

    private readonly SessionPickerUiState _state;
    private readonly SessionPickerComponent _component = new();
    private CellLayout<SessionPickerAction>? _lastLayout;
    private int _lastOriginX;
    private int _lastOriginY;

    /// <summary>Creates the sessions picker overlay over app-owned state.</summary>
    public SessionPickerOverlay(SessionPickerUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
    }

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>App-owned picker state this overlay paints and forwards keys to.</summary>
    public SessionPickerUiState State => _state;

    /// <summary>True while the picker is visible.</summary>
    public bool Visible => _state.IsOpen;

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Opens the picker with the supplied entries.</summary>
    public void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        _state.Show(entries);
    }

    /// <summary>Opens the picker in the Loading state.</summary>
    public void ShowLoading()
    {
        _state.ShowLoading();
    }

    /// <summary>Opens the picker in the Error state with retry hint.</summary>
    public void ShowError(string error)
    {
        _state.ShowError(error);
    }

    /// <summary>Hides the picker and clears transient rows.</summary>
    public void Hide()
    {
        _state.Hide();
    }

    /// <summary>Forwards one key while visible to the app-owned state.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        return _state.HandleKey(in key);
    }

    /// <summary>Left-click at screen cell (column, row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible || _state.IsLoading || _state.IsError)
        {
            return false;
        }

        if (_lastLayout is null
            || !_lastLayout.TryHit(column - _lastOriginX, row - _lastOriginY, out SessionPickerAction hit))
        {
            return false;
        }

        switch (hit.Kind)
        {
            case SessionPickerActionKind.CurrentScope:
                if (_state.Scope != SessionListScope.Cwd)
                {
                    _state.ToggleScope();
                }

                return true;
            case SessionPickerActionKind.AllProjects:
                if (_state.Scope != SessionListScope.AllProjects)
                {
                    _state.ToggleScope();
                }

                return true;
            case SessionPickerActionKind.Row:
                int index = -1;
                IReadOnlyList<SessionPickerEntry> visible = _state.VisibleEntries;
                for (int j = 0; j < visible.Count; j++)
                {
                    if (string.Equals(visible[j].SessionId, hit.SessionId, StringComparison.Ordinal))
                    {
                        index = j;
                        break;
                    }
                }

                if (index >= 0)
                {
                    _state.MoveSelectionTo(index);
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Centered box for the viewport; promoted to a full page below 100 columns.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        if (viewport.Width < 100)
        {
            return viewport;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int rowCount = Math.Max(_state.PreviewVisible ? 21 : 1, _state.RowCount + 7);
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, rowCount)));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the picker centered in <paramref name="viewport"/>.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width <= 0 || box.Height <= 0 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _lastLayout = null;

        int innerX = box.X + Padding + 1;
        int innerY = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW <= 0)
        {
            return;
        }

        int innerH = box.Height - 2;
        if (innerH <= 0)
        {
            return;
        }

        int available = Math.Max(1, innerH - 5);
        bool listBranch = !_state.IsLoading
            && !_state.IsError
            && !_state.IsSearching
            && _state.Entries.Count > 0
            && _state.VisibleEntries.Count > 0;
        bool previewOnly = listBranch && _state.PreviewVisible && innerW < 56;
        bool paintList = listBranch && !previewOnly;
        bool usesPreview = listBranch && _state.PreviewVisible;
        int firstRow = 0;
        if (paintList)
        {
            firstRow = _state.UpdateScrollWindow(available);
        }

        DateTimeOffset now = paintList || usesPreview ? _state.Clock() : default;
        SessionPickerEntry? selectedEntry = null;
        if (usesPreview && _state.TryGetSelected(out SessionPickerEntry entry))
        {
            selectedEntry = entry;
        }

        string emptyMessage = _state.Entries.Count > 0 && _state.VisibleEntries.Count == 0
            ? _state.EmptyStateMessage
            : string.Empty;
        string footerStatus = _state.Notice.Length > 0 ? string.Empty : _state.FooterStatusText(available);
        var props = new SessionPickerProps(
            _state.Scope,
            _state.Query,
            _state.Error,
            _state.Notice,
            emptyMessage,
            _state.RenameDraft.HasValue ? _state.RenameDraft.Value : null,
            _state.DeleteArmedId.HasValue ? _state.DeleteArmedId.Value : null,
            _state.PreviewVisible,
            _state.IsLoading,
            _state.IsError,
            _state.IsSearching,
            _state.Entries.Count,
            _state.VisibleEntries.Count,
            _state.SelectedRow,
            firstRow,
            now,
            footerStatus,
            selectedEntry,
            _state.Rows,
            paintList ? ComputeRowsVersion(firstRow, available) : 0,
            ShowHints,
            innerH);
        CellLayout<SessionPickerAction> layout = _component.Layout(in props, innerW);
        layout.Paint(buffer, new Rect(innerX, innerY, innerW + 1, innerH));
        _lastLayout = layout;
        _lastOriginX = innerX;
        _lastOriginY = innerY;
    }

    private int ComputeRowsVersion(int firstRow, int available)
    {
        IReadOnlyList<SessionPickerRow> rows = _state.Rows;
        int hash = 17;
        unchecked
        {
            hash = (hash * 31) + rows.Count;
            hash = (hash * 31) + firstRow;
            int end = Math.Min(rows.Count, firstRow + available);
            for (int r = firstRow; r < end; r++)
            {
                SessionPickerRow row = rows[r];
                hash = (hash * 31) + RuntimeHelpers.GetHashCode(row);
                string? group = row.Group;
                if (group is not null)
                {
                    hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(group);
                }

                SessionPickerEntry? entry = row.Entry;
                if (entry is not null)
                {
                    hash = (hash * 31) + RuntimeHelpers.GetHashCode(entry);
                }
            }
        }

        return hash;
    }
}

/// <summary>Seats <see cref="SessionPickerOverlay"/> on the overlay stack as a modal.</summary>
public sealed class SessionPickerOverlayLayer : OverlayLayerBase<SessionPickerOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "sessions";

    /// <summary>Wraps a session picker.</summary>
    public SessionPickerOverlayLayer(SessionPickerOverlay overlay)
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
