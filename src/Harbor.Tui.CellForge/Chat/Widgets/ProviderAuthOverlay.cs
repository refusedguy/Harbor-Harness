using System.Text;
using CSharpFunctionalExtensions;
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

    private static CellStyle ErrorStyle => new(ChatPalette.Error, attrs: StyleAttr.Bold);
    private static CellStyle SuccessStyle => new(ChatPalette.Success, attrs: StyleAttr.Bold);
    private static CellStyle WarningStyle => new(ChatPalette.Warning);
    private static CellStyle MutedStyle => ChatPalette.Dim;
    private static CellStyle TextStyle => new(ChatPalette.Text);

    private sealed class NoUrlLauncher : IUrlLauncher
    {
        public Result Launch(string url) => Result.Failure("no browser launcher is configured");
    }

    private readonly ProviderAuthController _controller;
    private readonly List<(Rect Rect, int ProviderIndex)> _providerHits = new();

    private ProviderAuthFocusTarget Focus => State.Focus;
    private int _listScroll;
    private Rect _lastBox;
    private Rect _searchHit;
    private Rect _keyFieldHit;
    private Rect _openKeyPageHit;
    private Rect _copyUrlHit;
    private Rect _doneHit;
    private Rect _replaceHit;
    private Rect _removeHit;
    private Rect _retryHit;
    private Rect _copyErrorHit;
    private Rect _cancelHit;
    private Rect _confirmReplaceHit;
    private Rect _confirmRemoveHit;
    private Rect _addProviderHit;
    private bool _showAddProvider;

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

        for (int i = 0; i < _providerHits.Count; i++)
        {
            if (_providerHits[i].Rect.Contains(column, row))
            {
                _showAddProvider = false;
                _controller.SetFocus(ProviderAuthFocusTarget.ProviderList);
                _controller.SelectFiltered(_providerHits[i].ProviderIndex, focusKeyField: true, clearKey: true);
                return true;
            }
        }

        if (_searchHit.Contains(column, row))
        {
            _showAddProvider = false;
            _controller.SetFocus(ProviderAuthFocusTarget.ProviderList);
            return true;
        }

        if (_addProviderHit.Contains(column, row))
        {
            _showAddProvider = true;
            return true;
        }

        if (_keyFieldHit.Contains(column, row) && State.IsKeyEntryState)
        {
            _controller.SetFocus(ProviderAuthFocusTarget.KeyField);
            return true;
        }

        if (_openKeyPageHit.Contains(column, row))
        {
            TryOpenKeyPage();
            return true;
        }

        if (_copyUrlHit.Contains(column, row))
        {
            TryCopyUrl();
            return true;
        }

        if (State.State == ProviderAuthState.Saved)
        {
            if (State.Confirmation == ProviderAuthConfirm.None)
            {
                if (_doneHit.Contains(column, row))
                {
                    Hide();
                    return true;
                }

                if (_replaceHit.Contains(column, row))
                {
                    _controller.BeginConfirmReplace();
                    return true;
                }

                if (_removeHit.Contains(column, row))
                {
                    _controller.BeginConfirmRemove();
                    return true;
                }
            }
            else if (State.Confirmation == ProviderAuthConfirm.ReplaceKey)
            {
                if (_confirmReplaceHit.Contains(column, row))
                {
                    _controller.ApplyConfirmReplace();
                    return true;
                }

                if (_cancelHit.Contains(column, row))
                {
                    _controller.CancelConfirmation();
                    return true;
                }
            }
            else if (State.Confirmation == ProviderAuthConfirm.RemoveKey)
            {
                if (_confirmRemoveHit.Contains(column, row))
                {
                    _controller.ApplyConfirmRemove();
                    return true;
                }

                if (_cancelHit.Contains(column, row))
                {
                    _controller.CancelConfirmation();
                    return true;
                }
            }
        }
        else if (State.State == ProviderAuthState.Error)
        {
            if (_retryHit.Contains(column, row))
            {
                ActivateErrorAction(ProviderAuthFocusTarget.RetrySave);
                return true;
            }

            if (_copyErrorHit.Contains(column, row))
            {
                ActivateErrorAction(ProviderAuthFocusTarget.CopyError);
                return true;
            }

            if (_cancelHit.Contains(column, row))
            {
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
        _providerHits.Clear();
        _searchHit = default;
        _keyFieldHit = default;
        _openKeyPageHit = default;
        _copyUrlHit = default;
        _doneHit = default;
        _replaceHit = default;
        _removeHit = default;
        _retryHit = default;
        _copyErrorHit = default;
        _cancelHit = default;
        _confirmReplaceHit = default;
        _confirmRemoveHit = default;
        _addProviderHit = default;

        int contentX = box.X + Padding + 1;
        int contentY = box.Y + Padding;
        int contentBottom = box.Bottom - 2;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW < LeftWidth + 12)
        {
            return;
        }

        int separatorX = contentX + LeftWidth;
        var vertical = new CellStyle(ChatPalette.Border, ChatPalette.Panel);
        for (int y = contentY; y <= contentBottom; y++)
        {
            buffer.SetRune(separatorX, y, new Rune('│'), in vertical);
        }

        PaintProviderList(buffer, contentX, contentY, contentBottom);

        int rightX = separatorX + 2;
        int rightW = Math.Max(0, box.Right - Padding - 1 - rightX);
        if (rightW <= 0)
        {
            return;
        }

        PaintForm(buffer, rightX, contentY, contentBottom, rightW);
    }

    private void PaintProviderList(ScreenBuffer buffer, int contentX, int contentY, int contentBottom)
    {
        int listWidth = LeftWidth - 1;
        int countWidth = Math.Max(0, listWidth - 9);
        buffer.SetText(contentX, contentY, PanelChrome.FitOverlayText("PROVIDERS", listWidth), PanelChrome.TitleStyle);
        int filteredCount = State.FilteredCount;
        int providerCount = State.Providers.Length;
        string countText = $"{filteredCount} of {providerCount}";
        if (countWidth > 0 && UnicodeWidth.Width(countText) <= countWidth)
        {
            buffer.SetText(contentX + listWidth - UnicodeWidth.Width(countText), contentY, countText, MutedStyle);
        }

        string query = State.Query;
        string search = string.IsNullOrEmpty(query) ? "Search providers…" : query;
        CellStyle searchStyle = Focus == ProviderAuthFocusTarget.ProviderList
            ? PanelChrome.FocusRingStyle
            : ChatPalette.Dim;
        buffer.SetText(contentX, contentY + 1, PanelChrome.FitOverlayText(search, listWidth), searchStyle);
        _searchHit = new Rect(contentX, contentY + 1, listWidth, 1);
        buffer.SetText(contentX, contentY + 2, new string('─', listWidth), PanelChrome.BorderStyle);

        int listTop = contentY + 3;
        int addRow = contentBottom;
        int listRows = Math.Max(0, addRow - listTop);
        int selectedIndex = State.SelectedIndex;
        if (listRows <= 0 || filteredCount == 0)
        {
            if (filteredCount == 0)
            {
                buffer.SetText(contentX, listTop, PanelChrome.FitOverlayText("No matches", listWidth), MutedStyle);
            }

            PaintAddProviderRow(buffer, contentX, addRow, listWidth);
            return;
        }

        if (selectedIndex < _listScroll)
        {
            _listScroll = selectedIndex;
        }
        else if (selectedIndex >= _listScroll + listRows)
        {
            _listScroll = selectedIndex - listRows + 1;
        }

        _listScroll = Math.Clamp(_listScroll, 0, Math.Max(0, filteredCount - 1));
        int painted = 0;
        for (int i = _listScroll; i < filteredCount && painted < listRows; i++, painted++)
        {
            ProviderAuthProvider provider = State.FilteredProviderAt(i);
            bool selected = i == selectedIndex;
            string marker = selected ? "▌ " : "  ";
            string statusLabel = StatusLabel(provider.Status);
            int labelRoom = Math.Max(1, listWidth - 2 - statusLabel.Length - 1);
            string label = PanelChrome.FitOverlayText(provider.Id, labelRoom);
            string prefix = marker + label;
            int pad = Math.Max(0, listWidth - UnicodeWidth.Width(prefix) - statusLabel.Length);
            string line = prefix + new string(' ', pad) + statusLabel;
            line = PanelChrome.FitOverlayText(line, listWidth);
            CellStyle rowStyle = selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(contentX, listTop + painted, line, rowStyle);
            if (statusLabel.Length > 0)
            {
                int statusX = contentX + Math.Max(0, listWidth - statusLabel.Length);
                buffer.SetText(statusX, listTop + painted, statusLabel, StatusStyle(provider.Status));
            }

            _providerHits.Add((new Rect(contentX, listTop + painted, listWidth, 1), i));
        }

        PaintAddProviderRow(buffer, contentX, addRow, listWidth);
    }

    private void PaintAddProviderRow(ScreenBuffer buffer, int x, int y, int width)
    {
        if (y < 0 || width <= 0)
        {
            return;
        }

        string label = _showAddProvider ? "▸ + Add provider…" : "  + Add provider…";
        CellStyle style = _showAddProvider
            ? PanelChrome.FocusRingStyle
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        buffer.SetText(x, y, PanelChrome.FitOverlayText(label, width), style);
        _addProviderHit = new Rect(x, y, width, 1);
    }

    private void PaintForm(ScreenBuffer buffer, int x, int contentY, int contentBottom, int width)
    {
        if (_showAddProvider)
        {
            PaintAddProviderGuide(buffer, x, contentY, contentBottom, width);
            return;
        }

        ProviderAuthProvider? selected = State.SelectedProvider;
        if (selected is null)
        {
            buffer.SetText(x, contentY, PanelChrome.FitOverlayText("Select a provider", width), MutedStyle);
            return;
        }

        string headerStatus = HeaderStatus(selected);
        int headerStatusW = UnicodeWidth.Width(headerStatus);
        int nameRoom = Math.Max(1, width - headerStatusW - 1);
        buffer.SetText(x, contentY, PanelChrome.FitOverlayText(selected.DisplayName, nameRoom),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        buffer.SetText(x + Math.Max(0, width - headerStatusW), contentY, headerStatus, StatusStyle(selected.Status));

        string countText = $"{State.FilteredCount} of {State.Providers.Length}";
        int countStatusW = UnicodeWidth.Width(countText);
        if (nameRoom > countStatusW + 2)
        {
            buffer.SetText(x + Math.Max(0, width - headerStatusW - countStatusW - 2), contentY,
                countText, MutedStyle);
        }

        buffer.SetText(x, contentY + 1, PanelChrome.FitOverlayText(selected.Description, width), MutedStyle);
        buffer.SetText(x, contentY + 2, new string('─', width), PanelChrome.BorderStyle);

        int y = contentY + 3;
        if (!selected.IsAvailable)
        {
            buffer.SetText(x, y, PanelChrome.FitOverlayText("Provider is unavailable.", width), ErrorStyle);
            return;
        }

        if (!selected.RequiresApiKey)
        {
            PaintLocalProvider(buffer, selected, x, y, contentBottom, width);
            return;
        }

        switch (State.State)
        {
            case ProviderAuthState.Entry:
                PaintEntry(buffer, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Saving:
                PaintSaving(buffer, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Error:
                PaintError(buffer, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Saved:
                PaintSaved(buffer, selected, x, y, contentBottom, width);
                break;
        }
    }

    private void PaintLocalProvider(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("No API key required for this local provider.", width), MutedStyle);
        if (!string.IsNullOrWhiteSpace(selected.SetupHint))
        {
            buffer.SetText(x, y + 1, PanelChrome.FitOverlayText(selected.SetupHint, width), ChatPalette.ToolArgs);
        }

        buffer.SetText(
            x,
            y + 2,
            PanelChrome.FitOverlayText(
                "Endpoint host:port · OLLAMA_HOST=http://<host>:<port> · baseUrl for other local providers",
                width),
            ChatPalette.ToolArgs);

        int rowY = y + 4;
        PaintUrlRow(buffer, x, rowY, width);
        string notice = State.InlineNotice;
        if (contentBottom - 1 > rowY && notice.Length > 0)
        {
            buffer.SetText(x, rowY + 1, PanelChrome.FitOverlayText(notice, width), MutedStyle);
        }

        PaintFooter(buffer, x, contentBottom, width, "Ctrl+A add provider · Tab actions · Enter open · Esc close");
    }

    private void PaintAddProviderGuide(ScreenBuffer buffer, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("Add a custom provider", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        buffer.SetText(x, y + 1, PanelChrome.FitOverlayText(
            "Create a provider JSON file and reopen /providers:",
            width), MutedStyle);
        buffer.SetText(x, y + 2, PanelChrome.FitOverlayText("~/.harbor/providers/<id>.json", width),
            new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold));

        string[] template =
        [
            "{",
            "  \"id\": \"my-endpoint\",",
            "  \"displayName\": \"My endpoint\",",
            "  \"description\": \"OpenAI-compatible server\",",
            "  \"baseUrl\": \"http://127.0.0.1:8000/v1\",",
            "  \"apiType\": \"openai-compatible\",",
            "  \"defaultModel\": \"model-name\",",
            "  \"authType\": \"none\",",
            "  \"authEnvVar\": null,",
            "  \"setupHint\": \"http://127.0.0.1:8000\"",
            "}",
        ];

        int row = y + 4;
        for (int i = 0; i < template.Length && row < contentBottom; i++, row++)
        {
            buffer.SetText(x, row, PanelChrome.FitOverlayText(template[i], width), ChatPalette.ToolArgs);
        }

        if (row < contentBottom)
        {
            buffer.SetText(x, row, PanelChrome.FitOverlayText(
                "Use authType \"none\" for local servers; set authEnvVar for API keys.",
                width), MutedStyle);
        }

        if (row + 1 < contentBottom)
        {
            buffer.SetText(x, row + 1, PanelChrome.FitOverlayText(
                "Style guide: every field matches the bundled providers/*.json files.",
                width), MutedStyle);
        }

        PaintFooter(buffer, x, contentBottom, width, "Esc back · Ctrl+A toggle add provider");
    }

    private void PaintEntry(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        PaintKeyField(buffer, x, y + 1, width, focused: Focus == ProviderAuthFocusTarget.KeyField);

        int actionY = y + 2;
        PaintUrlRow(buffer, x, actionY, width);

        int row = actionY + 1;
        string urlText = selected.ResolvedKeyPageUrl.Length == 0
            ? "No key page URL configured for this provider"
            : selected.ResolvedKeyPageUrl;
        PaintLineIf(buffer, x, row++, contentBottom, width, $"{urlText}  ·  URL stays visible for SSH / headless", MutedStyle);
        string errorMessage = State.ErrorMessage;
        if (errorMessage.Length > 0)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width, errorMessage, ErrorStyle);
        }

        string notice = State.InlineNotice;
        if (notice.Length > 0)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width, notice, WarningStyle);
        }

        row++;
        PaintLineIf(buffer, x, row++, contentBottom, width,
            "Paste is captured here — never sent to the session composer.", MutedStyle);
        PaintLineIf(buffer, x, row++, contentBottom, width,
            $"Stored by AuthStore {ProviderAuthUiState.StoragePathArrow} {ProviderAuthUiState.StoragePathBase} · apiKeys.{selected.Id}", MutedStyle);
        PaintLineIf(buffer, x, row++, contentBottom, width,
            "Save: non-empty → AuthStore → ✓ saved / error keeps field", MutedStyle);
        PaintLineIf(buffer, x, row, contentBottom, width,
            "API key only in W16 · OAuth/device-code seam reserved in auth flow", MutedStyle);

        PaintFooter(buffer, x, contentBottom, width,
            "Enter save · Esc cancel · Tab actions · Ctrl+O open key page · mouse: click actions");
    }

    private void PaintSaving(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        PaintKeyField(buffer, x, y + 1, width, focused: false);
        string label = State.IsRemovingKey
            ? $"Removing key for {selected.DisplayName}…"
            : "Saving key…";
        buffer.SetText(x, y + 3, PanelChrome.FitOverlayText(label, width), WarningStyle);
        PaintLineIf(buffer, x, y + 4, contentBottom, width,
            "AuthStore is writing the config file.", MutedStyle);
        PaintFooter(buffer, x, contentBottom, width, "Saving — please wait");
    }

    private void PaintSaved(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("✓ Key saved", width), SuccessStyle);
        int bullets = selected.Fingerprint?.Length ?? 24;
        string masked = new string('•', Math.Min(Math.Max(0, bullets), Math.Max(0, width - 4)));
        buffer.SetText(x + 2, y + 1, PanelChrome.FitOverlayText(masked, Math.Max(0, width - 2)), TextStyle);

        int row = y + 2;
        if (selected.Fingerprint is { } fingerprint)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                $"fingerprint: {fingerprint} (shown after save only)", MutedStyle);
        }
        else
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                "fingerprint: hidden (key came from environment or legacy config)", MutedStyle);
        }

        PaintLineIf(buffer, x, row++, contentBottom, width,
            $"stored: {ProviderAuthUiState.StoragePathBase} {ProviderAuthUiState.StoragePathArrow} apiKeys.{selected.Id}", MutedStyle);

        if (!string.IsNullOrWhiteSpace(selected.LiveCheck))
        {
            CellStyle style = selected.LiveCheck.StartsWith("ok", StringComparison.OrdinalIgnoreCase)
                ? SuccessStyle
                : selected.LiveCheck.StartsWith("failed", StringComparison.OrdinalIgnoreCase)
                    ? WarningStyle
                    : MutedStyle;
            PaintLineIf(buffer, x, row++, contentBottom, width, $"live check: {selected.LiveCheck}", style);
            PaintLineIf(buffer, x, row++, contentBottom, width,
                "live check is non-blocking; failure keeps the saved key", MutedStyle);
        }

        row++;
        if (State.Confirmation == ProviderAuthConfirm.ReplaceKey)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                $"Replace the stored key for {selected.DisplayName}? The old key stays active until the new one saves.",
                WarningStyle);
            PaintConfirmRow(buffer, x, row, contentBottom, width, isReplace: true);
            PaintFooter(buffer, x, contentBottom, width, "Confirm replace · Esc cancel");
            return;
        }

        if (State.Confirmation == ProviderAuthConfirm.RemoveKey)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                $"Remove the stored key for {selected.DisplayName}? It will be removed from config.json.",
                WarningStyle);
            PaintConfirmRow(buffer, x, row, contentBottom, width, isReplace: false);
            PaintFooter(buffer, x, contentBottom, width, "Confirm remove · Esc cancel");
            return;
        }

        int cursor = x;
        _doneHit = PaintButton(buffer, ref cursor, row, "Done", Focus == ProviderAuthFocusTarget.Done);
        _replaceHit = PaintButton(buffer, ref cursor, row, "Replace key", Focus == ProviderAuthFocusTarget.ReplaceKey);
        _removeHit = PaintButton(buffer, ref cursor, row, "Remove key", Focus == ProviderAuthFocusTarget.RemoveKey);
        row++;
        PaintLineIf(buffer, x, row++, contentBottom, width,
            "Replace / Remove ask for confirm · Esc closes", MutedStyle);
        PaintLineIf(buffer, x, row, contentBottom, width,
            "Key is never printed again; only fingerprint is shown", MutedStyle);
        PaintFooter(buffer, x, contentBottom, width, "Tab actions · Enter activate · Esc close");
    }

    private void PaintConfirmRow(ScreenBuffer buffer, int x, int row, int contentBottom, int width, bool isReplace)
    {
        if (row > contentBottom)
        {
            return;
        }

        int cursor = x;
        if (isReplace)
        {
            PaintButton(buffer, ref cursor, row, "Confirm replace",
                Focus == ProviderAuthFocusTarget.ConfirmReplace, ref _confirmReplaceHit);
        }
        else
        {
            PaintButton(buffer, ref cursor, row, "Confirm remove",
                Focus == ProviderAuthFocusTarget.ConfirmRemove, ref _confirmRemoveHit);
        }

        PaintButton(buffer, ref cursor, row, "Cancel",
            Focus == ProviderAuthFocusTarget.Cancel, ref _cancelHit);
    }

    private void PaintError(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        PaintKeyField(buffer, x, y + 1, width, focused: Focus == ProviderAuthFocusTarget.KeyField);
        buffer.SetText(x, y + 3, PanelChrome.FitOverlayText("✗ Couldn't save key", width), ErrorStyle);
        PaintLineIf(buffer, x, y + 4, contentBottom, width, State.ErrorMessage, ErrorStyle);
        PaintLineIf(buffer, x, y + 5, contentBottom, width,
            "Nothing changed. The key stays in this field so you can retry.", MutedStyle);
        PaintLineIf(buffer, x, y + 6, contentBottom, width,
            "Fix permissions or free space, then Retry; Cancel keeps old key.", MutedStyle);

        int actionY = y + 8;
        if (actionY <= contentBottom)
        {
            int cursor = x;
            _retryHit = PaintButton(buffer, ref cursor, actionY, "Retry save", Focus == ProviderAuthFocusTarget.RetrySave);
            _copyErrorHit = PaintButton(buffer, ref cursor, actionY, "Copy error", Focus == ProviderAuthFocusTarget.CopyError);
            _cancelHit = PaintButton(buffer, ref cursor, actionY, "Cancel", Focus == ProviderAuthFocusTarget.Cancel);
        }

        if (actionY + 1 <= contentBottom)
        {
            PaintLineIf(buffer, x, actionY + 1, contentBottom, width, State.InlineNotice, WarningStyle);
        }

        if (actionY + 2 <= contentBottom)
        {
            PaintLineIf(buffer, x, actionY + 2, contentBottom, width,
                "Esc cancels without saving; focus stays in the key field", MutedStyle);
        }

        PaintFooter(buffer, x, contentBottom, width,
            "Enter retry · Tab actions · Esc cancel · focus stays in key field");
        _ = selected;
    }

    private void PaintKeyField(ScreenBuffer buffer, int x, int y, int width, bool focused)
    {
        if (width <= 0)
        {
            return;
        }

        string prefix = "  ❯ ";
        int fieldRoom = Math.Max(0, width - prefix.Length);
        int keyLength = State.KeyLength;
        string bullets = keyLength == 0 && !focused
            ? string.Empty
            : new string('•', Math.Min(keyLength, fieldRoom));
        string caret = focused ? "▏" : string.Empty;
        string body = keyLength == 0 && !focused ? "Paste your key…" : bullets + caret;
        string text = PanelChrome.FitOverlayText(prefix + body, width);
        CellStyle style = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
        buffer.SetText(x, y, text, style);
        _keyFieldHit = new Rect(x, y, width, 1);
    }

    private void PaintUrlRow(ScreenBuffer buffer, int x, int y, int width)
    {
        int cursor = x;
        PaintButton(buffer, ref cursor, y, "↗ Open key page",
            Focus == ProviderAuthFocusTarget.OpenKeyPage, ref _openKeyPageHit);
        PaintButton(buffer, ref cursor, y, "copy URL",
            Focus == ProviderAuthFocusTarget.CopyUrl, ref _copyUrlHit);
        if (ShowHints && cursor < x + width)
        {
            buffer.SetText(cursor, y, PanelChrome.FitOverlayText("Tab → action", x + width - cursor), MutedStyle);
        }
    }

    private Rect PaintButton(ScreenBuffer buffer, ref int cursor, int y, string label, bool focused)
    {
        string text = $"[ {label} ]";
        int width = UnicodeWidth.Width(text);
        CellStyle style = focused ? PanelChrome.FocusRingStyle : new CellStyle(ChatPalette.Accent);
        buffer.SetText(cursor, y, text, style);
        var hit = new Rect(cursor, y, width, 1);
        cursor += width + 1;
        return hit;
    }

    private void PaintButton(ScreenBuffer buffer, ref int cursor, int y, string label, bool focused, ref Rect hit)
    {
        hit = PaintButton(buffer, ref cursor, y, label, focused);
    }

    private void PaintLineIf(ScreenBuffer buffer, int x, int y, int contentBottom, int width, string text, CellStyle style)
    {
        if (y > contentBottom || width <= 0)
        {
            return;
        }

        buffer.SetText(x, y, PanelChrome.FitOverlayText(text, width), style);
    }

    private void PaintFooter(ScreenBuffer buffer, int x, int contentBottom, int width, string hints)
    {
        if (!ShowHints || contentBottom < 0 || width <= 0)
        {
            return;
        }

        buffer.SetText(x, contentBottom, PanelChrome.FitOverlayText(hints, width), MutedStyle);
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

    private static string StatusLabel(ProviderAuthStatus status) => status switch
    {
        ProviderAuthStatus.Ok => "ok",
        ProviderAuthStatus.Key => "key",
        ProviderAuthStatus.Off => "off",
        _ => "local",
    };

    private static string HeaderStatus(ProviderAuthProvider provider) => provider.Status switch
    {
        ProviderAuthStatus.Ok => "● connected",
        ProviderAuthStatus.Key => "● needs key",
        ProviderAuthStatus.Off => "○ off",
        _ => "● local",
    };

    private static CellStyle StatusStyle(ProviderAuthStatus status) => status switch
    {
        ProviderAuthStatus.Ok => SuccessStyle,
        ProviderAuthStatus.Key => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold),
        ProviderAuthStatus.Off => MutedStyle,
        _ => new CellStyle(ChatPalette.Accent),
    };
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
