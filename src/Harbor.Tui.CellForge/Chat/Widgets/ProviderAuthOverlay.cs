using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Auth;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Master-detail provider auth modal: 13-provider list + search on the left,
/// API-key form / saved / error state on the right. Pure UI state; the host
/// persists through AuthStore and feeds completion back.
/// </summary>
public sealed class ProviderAuthOverlay
{
    /// <summary>Minimum modal width.</summary>
    public const int MinWidth = 60;
    /// <summary>Maximum modal width.</summary>
    public const int MaxWidth = 112;
    /// <summary>Minimum modal height.</summary>
    public const int MinHeight = 16;
    /// <summary>Maximum modal height.</summary>
    public const int MaxHeight = 30;
    private const int LeftWidth = 22;
    private const int Padding = 1;

    private sealed class NoUrlLauncher : IUrlLauncher
    {
        public Result Launch(string url) => Result.Failure("no browser launcher is configured");
    }

    private readonly ProviderAuthController _controller;
    private readonly ProviderAuthOverlayComponent _component = new();
    private CellLayout<ProviderAuthOverlayAction>? _lastLayout;
    private int _lastLayoutX;
    private int _lastLayoutY;

    private ProviderAuthFocusTarget Focus => State.Focus;
    private int _listScroll;
    private Rect _lastBox;
    private bool _showAddProvider;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Creates the provider auth modal over the shared app controller.</summary>
    public ProviderAuthOverlay(ProviderAuthController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    internal ProviderAuthController Controller => _controller;

    /// <summary>Masked auth state projected from the store.</summary>
    internal ProviderAuthUiState State => _controller.State;

    /// <summary>True while the modal is visible.</summary>
    public bool Visible => State.Visible;

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Active auth method seam; W16 always renders API key entry.</summary>
    public ProviderAuthMethod Method { get; set; } = ProviderAuthMethod.ApiKey;

    /// <summary>Current keyboard focus target.</summary>
    public ProviderAuthFocusTarget FocusTarget => Focus;

    /// <summary>Host-supplied browser launcher.</summary>
    public IUrlLauncher UrlLauncher { get; set; } = new NoUrlLauncher();

    /// <summary>Host callback for copying a URL or error string to the clipboard.</summary>
    public Action<string> CopyRequested { get; set; } = static _ => { };

    /// <summary>Opens the modal with the supplied provider rows.</summary>
    public void Show(IReadOnlyList<ProviderAuthProvider> providers, string? initialProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _listScroll = 0;
        _showAddProvider = false;
        _controller.Show(providers, initialProviderId);
    }

    /// <summary>Closes the modal and clears transient key state.</summary>
    public void Hide()
    {
        _showAddProvider = false;
        _controller.Hide();
    }

    /// <summary>Routes one decoded key while visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (IsCtrlO(key))
        {
            TryOpenKeyPage();
            return true;
        }

        if (IsCtrlA(key))
        {
            _showAddProvider = true;
            return true;
        }

        if (State.State == ProviderAuthState.Saving)
        {
            return true;
        }

        if (key.Key == KeyCode.Char && key.Character.Value is '\r' or '\n')
        {
            return true;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                HandleEscape();
                return true;

            case KeyCode.Tab:
                MoveFocus((key.Modifiers & KeyModifiers.Shift) != 0);
                return true;

            case KeyCode.Enter:
            case KeyCode.KeypadEnter:
                ActivateEnter();
                return true;

            case KeyCode.Backspace:
                HandleBackspace();
                return true;

            case KeyCode.Up when Focus == ProviderAuthFocusTarget.ProviderList:
                _controller.MoveSelection(-1);
                return true;

            case KeyCode.Down when Focus == ProviderAuthFocusTarget.ProviderList:
                _controller.MoveSelection(1);
                return true;

            case KeyCode.Home when Focus == ProviderAuthFocusTarget.ProviderList:
                _controller.MoveSelection(int.MinValue);
                return true;

            case KeyCode.End when Focus == ProviderAuthFocusTarget.ProviderList:
                _controller.MoveSelection(int.MaxValue);
                return true;

            case KeyCode.Char:
                HandleChar(in key);
                return true;

            default:
                return true;
        }
    }

    /// <summary>Captures bracketed paste at the modal level; newlines are stripped.</summary>
    public bool HandlePaste(string text)
    {
        if (!Visible)
        {
            return false;
        }

        _controller.PasteKey(text);
        return true;
    }

    /// <summary>Routes a left click at screen cell (<paramref name="column"/>, <paramref name="row"/>).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible)
        {
            return false;
        }

        if (State.State == ProviderAuthState.Saving)
        {
            return _lastBox.Contains(column, row);
        }

        if (_lastLayout is not null
            && _lastLayout.TryHit(column - _lastLayoutX, row - _lastLayoutY, out ProviderAuthOverlayAction hit))
        {
            switch (hit.Kind)
            {
                case ProviderAuthOverlayActionKind.ProviderRow:
                    _showAddProvider = false;
                    _controller.SetFocus(ProviderAuthFocusTarget.ProviderList);
                    _controller.SelectFiltered(hit.Index, focusKeyField: true, clearKey: true);
                    return true;
                case ProviderAuthOverlayActionKind.Search:
                    _showAddProvider = false;
                    _controller.SetFocus(ProviderAuthFocusTarget.ProviderList);
                    return true;
                case ProviderAuthOverlayActionKind.AddProvider:
                    _showAddProvider = true;
                    return true;
                case ProviderAuthOverlayActionKind.KeyField when State.IsKeyEntryState:
                    _controller.SetFocus(ProviderAuthFocusTarget.KeyField);
                    return true;
                case ProviderAuthOverlayActionKind.OpenKeyPage:
                    TryOpenKeyPage();
                    return true;
                case ProviderAuthOverlayActionKind.CopyUrl:
                    TryCopyUrl();
                    return true;
                case ProviderAuthOverlayActionKind.Done when State.State == ProviderAuthState.Saved
                    && State.Confirmation == ProviderAuthConfirm.None:
                    Hide();
                    return true;
                case ProviderAuthOverlayActionKind.ReplaceKey when State.State == ProviderAuthState.Saved
                    && State.Confirmation == ProviderAuthConfirm.None:
                    _controller.BeginConfirmReplace();
                    return true;
                case ProviderAuthOverlayActionKind.RemoveKey when State.State == ProviderAuthState.Saved
                    && State.Confirmation == ProviderAuthConfirm.None:
                    _controller.BeginConfirmRemove();
                    return true;
                case ProviderAuthOverlayActionKind.ConfirmReplace when State.Confirmation == ProviderAuthConfirm.ReplaceKey:
                    _controller.ApplyConfirmReplace();
                    return true;
                case ProviderAuthOverlayActionKind.ConfirmRemove when State.Confirmation == ProviderAuthConfirm.RemoveKey:
                    _controller.ApplyConfirmRemove();
                    return true;
                case ProviderAuthOverlayActionKind.CancelConfirm when State.State == ProviderAuthState.Saved:
                    _controller.CancelConfirmation();
                    return true;
                case ProviderAuthOverlayActionKind.RetrySave when State.State == ProviderAuthState.Error:
                    ActivateErrorAction(ProviderAuthFocusTarget.RetrySave);
                    return true;
                case ProviderAuthOverlayActionKind.CopyError when State.State == ProviderAuthState.Error:
                    ActivateErrorAction(ProviderAuthFocusTarget.CopyError);
                    return true;
                case ProviderAuthOverlayActionKind.CancelError when State.State == ProviderAuthState.Error:
                    ActivateErrorAction(ProviderAuthFocusTarget.Cancel);
                    return true;
            }
        }

        return _lastBox.Contains(column, row);
    }

    /// <summary>Centered box for the viewport; promoted to full-page below 100 columns.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        if (viewport.Width < 100 || viewport.Height < 22)
        {
            return viewport;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 12));
        width = Math.Min(width, viewport.Width);
        if (((viewport.Width - width) & 1) != 0 && width > MinWidth)
        {
            width--;
        }

        int height = Math.Min(MaxHeight, Math.Max(MinHeight, viewport.Height - 6));
        height = Math.Min(height, viewport.Height);
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the modal centered in the viewport.</summary>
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
        _lastBox = box;
        _lastLayout = null;

        int contentX = box.X + Padding + 1;
        int contentY = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW < LeftWidth + 12)
        {
            return;
        }

        int innerH = Math.Max(0, box.Height - (2 * Padding));
        int listRows = Math.Max(0, (innerH - 1) - 3);
        SyncListScroll(listRows);
        var props = new ProviderAuthOverlayProps(State, _listScroll, _showAddProvider, ShowHints, innerH);
        CellLayout<ProviderAuthOverlayAction> layout = _component.Layout(in props, innerW);
        layout.Paint(buffer, new Rect(contentX, contentY, innerW, innerH));
        _lastLayout = layout;
        _lastLayoutX = contentX;
        _lastLayoutY = contentY;
    }

    private void SyncListScroll(int listRows)
    {
        if (listRows <= 0)
        {
            return;
        }

        int filteredCount = State.FilteredCount;
        if (filteredCount == 0)
        {
            return;
        }

        int selectedIndex = State.SelectedIndex;
        if (selectedIndex < _listScroll)
        {
            _listScroll = selectedIndex;
        }
        else if (selectedIndex >= _listScroll + listRows)
        {
            _listScroll = selectedIndex - listRows + 1;
        }

        _listScroll = Math.Clamp(_listScroll, 0, Math.Max(0, filteredCount - 1));
    }

    private static bool IsCtrlA(in KeyEvent key) =>
        key.Key == KeyCode.Char
        && (key.Modifiers & KeyModifiers.Ctrl) != 0
        && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0
        && char.ToLowerInvariant((char)key.Character.Value) == 'a';

    private void HandleEscape()
    {
        if (_showAddProvider)
        {
            _showAddProvider = false;
            return;
        }

        if (State.State == ProviderAuthState.Error)
        {
            _controller.CancelError();
            return;
        }

        if (State.State == ProviderAuthState.Saved && State.Confirmation != ProviderAuthConfirm.None)
        {
            _controller.CancelConfirmation();
            return;
        }

        Hide();
    }

    private void MoveFocus(bool backward)
    {
        List<ProviderAuthFocusTarget> cycle = BuildFocusCycle();
        if (cycle.Count == 0)
        {
            return;
        }

        int index = cycle.IndexOf(Focus);
        if (index < 0)
        {
            index = backward ? 0 : -1;
        }

        index = backward ? (index - 1 + cycle.Count) % cycle.Count : (index + 1) % cycle.Count;
        _controller.SetFocus(cycle[index]);
    }

    private List<ProviderAuthFocusTarget> BuildFocusCycle()
    {
        if (State.Confirmation == ProviderAuthConfirm.ReplaceKey)
        {
            return [ProviderAuthFocusTarget.ConfirmReplace, ProviderAuthFocusTarget.Cancel];
        }

        if (State.Confirmation == ProviderAuthConfirm.RemoveKey)
        {
            return [ProviderAuthFocusTarget.ConfirmRemove, ProviderAuthFocusTarget.Cancel];
        }

        if (State.State == ProviderAuthState.Saved)
        {
            return [ProviderAuthFocusTarget.Done, ProviderAuthFocusTarget.ReplaceKey,
                ProviderAuthFocusTarget.RemoveKey, ProviderAuthFocusTarget.ProviderList];
        }

        if (State.State == ProviderAuthState.Error)
        {
            return [ProviderAuthFocusTarget.KeyField, ProviderAuthFocusTarget.RetrySave,
                ProviderAuthFocusTarget.CopyError, ProviderAuthFocusTarget.Cancel,
                ProviderAuthFocusTarget.ProviderList];
        }

        ProviderAuthProvider? selected = State.SelectedProvider;
        bool keyed = selected is { RequiresApiKey: true, IsAvailable: true };
        if (keyed)
        {
            return [ProviderAuthFocusTarget.KeyField, ProviderAuthFocusTarget.OpenKeyPage,
                ProviderAuthFocusTarget.CopyUrl, ProviderAuthFocusTarget.ProviderList];
        }

        return [ProviderAuthFocusTarget.OpenKeyPage, ProviderAuthFocusTarget.CopyUrl,
            ProviderAuthFocusTarget.ProviderList];
    }

    private void ActivateEnter()
    {
        if (State.Confirmation == ProviderAuthConfirm.ReplaceKey)
        {
            if (Focus == ProviderAuthFocusTarget.Cancel)
            {
                _controller.CancelConfirmation();
            }
            else
            {
                _controller.ApplyConfirmReplace();
            }

            return;
        }

        if (State.Confirmation == ProviderAuthConfirm.RemoveKey)
        {
            if (Focus == ProviderAuthFocusTarget.Cancel)
            {
                _controller.CancelConfirmation();
            }
            else
            {
                _controller.ApplyConfirmRemove();
            }

            return;
        }

        switch (State.State)
        {
            case ProviderAuthState.Saved:
                switch (Focus)
                {
                    case ProviderAuthFocusTarget.Done:
                        Hide();
                        break;
                    case ProviderAuthFocusTarget.ReplaceKey:
                        _controller.BeginConfirmReplace();
                        break;
                    case ProviderAuthFocusTarget.RemoveKey:
                        _controller.BeginConfirmRemove();
                        break;
                }

                return;

            case ProviderAuthState.Error:
                ActivateErrorAction(Focus);
                return;

            case ProviderAuthState.Entry:
                switch (Focus)
                {
                    case ProviderAuthFocusTarget.KeyField:
                        _controller.AttemptSave();
                        break;
                    case ProviderAuthFocusTarget.OpenKeyPage:
                        TryOpenKeyPage();
                        break;
                    case ProviderAuthFocusTarget.CopyUrl:
                        TryCopyUrl();
                        break;
                    case ProviderAuthFocusTarget.ProviderList:
                        _controller.SetFocus(State.SelectedProvider is { RequiresApiKey: true, IsAvailable: true }
                            ? ProviderAuthFocusTarget.KeyField
                            : ProviderAuthFocusTarget.OpenKeyPage);

                        break;
                }

                return;
        }
    }

    private void ActivateErrorAction(ProviderAuthFocusTarget action)
    {
        switch (action)
        {
            case ProviderAuthFocusTarget.KeyField:
            case ProviderAuthFocusTarget.RetrySave:
                _controller.RetrySaveOrRemove();
                return;
            case ProviderAuthFocusTarget.CopyError:
                TryCopyError();
                return;
            case ProviderAuthFocusTarget.Cancel:
                _controller.CancelError();
                return;
        }
    }

    private void HandleBackspace()
    {
        if (Focus == ProviderAuthFocusTarget.KeyField && State.IsKeyEntryState)
        {
            _controller.RemoveLastKeyChar();
            return;
        }

        if (Focus == ProviderAuthFocusTarget.ProviderList)
        {
            _controller.RemoveLastQueryChar();
        }
    }

    private void HandleChar(in KeyEvent key)
    {
        if (Focus == ProviderAuthFocusTarget.KeyField && State.IsKeyEntryState)
        {
            if (!key.Modifiers.AcceptsTypedChar())
            {
                return;
            }

            Rune rune = key.Character;
            if (rune.Value is '\r' or '\n' || Rune.IsControl(rune))
            {
                return;
            }

            _controller.AppendKeyChar(rune);
            return;
        }

        if (Focus == ProviderAuthFocusTarget.ProviderList && key.Modifiers.AcceptsTypedChar())
        {
            Rune rune = key.Character;
            if (rune.Value is '\r' or '\n' || Rune.IsControl(rune))
            {
                return;
            }

            _controller.AppendQueryChar(rune);
        }
    }

    private void TryOpenKeyPage()
    {
        ProviderAuthProvider? selected = State.SelectedProvider;
        string url = selected?.ResolvedKeyPageUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            _controller.SetNotice("No key page URL configured for this provider.");
            RestoreInputFocus();
            return;
        }

        Result launched = UrlLauncher.Launch(url);
        if (launched.IsFailure)
        {
            _controller.SetNotice($"Couldn't open browser: {launched.Error}. Copy the URL or open it manually.");
            RestoreInputFocus();
            return;
        }

        _controller.SetNotice($"Opening {url} in your browser…");
        RestoreInputFocus();
    }

    private void TryCopyUrl()
    {
        ProviderAuthProvider? selected = State.SelectedProvider;
        string url = selected?.ResolvedKeyPageUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            _controller.SetNotice("No key page URL to copy.");
            return;
        }

        CopyRequested(url);
        _controller.SetNotice("URL copied.");
    }

    private void TryCopyError()
    {
        string errorMessage = State.ErrorMessage;
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return;
        }

        CopyRequested(errorMessage);
        _controller.SetNotice("Error copied.");
    }

    private void RestoreInputFocus()
    {
        ProviderAuthProvider? selected = State.SelectedProvider;
        if (State.State is ProviderAuthState.Entry or ProviderAuthState.Error
            && selected is { RequiresApiKey: true, IsAvailable: true })
        {
            _controller.SetFocus(ProviderAuthFocusTarget.KeyField);
        }
        else if (State.State == ProviderAuthState.Saved)
        {
            _controller.SetFocus(ProviderAuthFocusTarget.Done);
        }
        else if (Focus is ProviderAuthFocusTarget.OpenKeyPage or ProviderAuthFocusTarget.CopyUrl)
        {
            _controller.SetFocus(ProviderAuthFocusTarget.ProviderList);
        }
    }

    private static bool IsCtrlO(in KeyEvent key) =>
        key.Key == KeyCode.Char
        && (key.Modifiers & KeyModifiers.Ctrl) != 0
        && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0
        && char.ToLowerInvariant((char)key.Character.Value) == 'o';
}

/// <summary>Modal overlay seat for <see cref="ProviderAuthOverlay"/>.</summary>
public sealed class ProviderAuthOverlayLayer : OverlayLayerBase<ProviderAuthOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "provider-auth";

    /// <summary>Wraps a provider auth modal.</summary>
    public ProviderAuthOverlayLayer(ProviderAuthOverlay overlay)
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
