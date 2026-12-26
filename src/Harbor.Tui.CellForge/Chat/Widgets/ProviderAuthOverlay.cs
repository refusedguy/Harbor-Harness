using System.Text;
using CSharpFunctionalExtensions;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Authentication methods the provider auth flow can represent.</summary>
public enum ProviderAuthMethod
{
    /// <summary>Paste an API key; the only method exposed in W16.</summary>
    ApiKey,

    /// <summary>Reserved seam for a later device-code flow; no UI in W16.</summary>
    OAuthDevice,
}

/// <summary>Provider row status in the master list.</summary>
public enum ProviderAuthStatus
{
    /// <summary>API key configured; the provider is connected.</summary>
    Ok,

    /// <summary>API key required and still missing.</summary>
    Key,

    /// <summary>Provider is unavailable.</summary>
    Off,

    /// <summary>Local provider that needs no API key.</summary>
    Local,
}

/// <summary>State of the selected provider form.</summary>
public enum ProviderAuthState
{
    Entry,
    Saving,
    Saved,
    Error,
}

/// <summary>Pending confirmation that may destroy or replace a stored key.</summary>
public enum ProviderAuthConfirm
{
    None,
    ReplaceKey,
    RemoveKey,
}

/// <summary>Keyboard focus target inside the provider auth modal.</summary>
public enum ProviderAuthFocusTarget
{
    ProviderList,
    KeyField,
    OpenKeyPage,
    CopyUrl,
    Done,
    ReplaceKey,
    RemoveKey,
    RetrySave,
    CopyError,
    Cancel,
    ConfirmReplace,
    ConfirmRemove,
}

/// <summary>URL launcher port; the composition root supplies the OS implementation.</summary>
public interface IUrlLauncher
{
    /// <summary>Opens <paramref name="url"/> in the user's browser.</summary>
    Result Launch(string url);
}

/// <summary>Non-secret fingerprint shown only after a save succeeds.</summary>
public sealed record ProviderKeyFingerprint(int Length, string LastFour)
{
    /// <summary>Builds the length + last-four fingerprint from a stored key.</summary>
    public static ProviderKeyFingerprint FromKey(string key)
    {
        string trimmed = (key ?? string.Empty).Trim();
        string lastFour = trimmed.Length <= 4 ? trimmed : trimmed[^4..];
        return new ProviderKeyFingerprint(trimmed.Length, lastFour);
    }

    /// <summary>Display form used by the saved panel.</summary>
    public override string ToString() => $"length {Length} · last4 {LastFour}";
}

/// <summary>Key-page URL resolution with setup-hint fallback.</summary>
public static class ProviderKeyPageUrl
{
    /// <summary>Returns an absolute http(s) key page URL from metadata or its setup hint.</summary>
    public static string? Resolve(string? keyPageUrl, string? setupHint)
    {
        if (TryWebUrl(keyPageUrl, out string explicitUrl))
        {
            return explicitUrl;
        }

        return ExtractFirstWebUrl(setupHint);
    }

    private static bool TryWebUrl(string? raw, out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string candidate = raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        url = candidate;
        return true;
    }

    private static string? ExtractFirstWebUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        int https = text.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        int http = text.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        int start = https < 0 ? http : http < 0 ? https : Math.Min(https, http);
        if (start < 0)
        {
            return null;
        }

        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end])
               && text[end] is not ('`' or ')' or ']' or '>' or ',' or ';' or '\'' or '"'))
        {
            end++;
        }

        string candidate = text[start..end].TrimEnd('.');
        return TryWebUrl(candidate, out string url) ? url : null;
    }
}

/// <summary>One provider row and its right-panel auth data.</summary>
public sealed record ProviderAuthProvider(
    string Id,
    string DisplayName,
    string Description,
    bool RequiresApiKey,
    bool HasKey = false,
    bool IsAvailable = true,
    string? KeyPageUrl = null,
    string? SetupHint = null,
    ProviderKeyFingerprint? Fingerprint = null,
    string? LiveCheck = null)
{
    /// <summary>Row status derived from the provider flags.</summary>
    public ProviderAuthStatus Status =>
        !IsAvailable ? ProviderAuthStatus.Off
        : !RequiresApiKey ? ProviderAuthStatus.Local
        : HasKey ? ProviderAuthStatus.Ok
        : ProviderAuthStatus.Key;

    /// <summary>Resolved key page URL, or empty when neither field declares one.</summary>
    public string ResolvedKeyPageUrl => ProviderKeyPageUrl.Resolve(KeyPageUrl, SetupHint) ?? string.Empty;
}

/// <summary>Save intent handed to the host after Enter on a non-empty key.</summary>
public sealed record ProviderAuthSaveRequest(string ProviderId, string Key);

/// <summary>Remove intent handed to the host after the confirm step.</summary>
public sealed record ProviderAuthRemoveRequest(string ProviderId);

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
    /// <summary>Storage path prefix shown in the saved / entry states.</summary>
    public const string StoragePathBase = "~/.harbor/config.json";
    public const string StoragePathArrow = "→";
    private const int LeftWidth = 22;
    private const int Padding = 1;

    private static readonly CellStyle ErrorStyle = new(ChatPalette.Error, attrs: StyleAttr.Bold);
    private static readonly CellStyle SuccessStyle = new(ChatPalette.Success, attrs: StyleAttr.Bold);
    private static readonly CellStyle WarningStyle = new(ChatPalette.Warning);
    private static readonly CellStyle MutedStyle = ChatPalette.Dim;
    private static readonly CellStyle TextStyle = new(ChatPalette.Text);

    private sealed class NoUrlLauncher : IUrlLauncher
    {
        public Result Launch(string url) => Result.Failure("no browser launcher is configured");
    }

    private readonly List<ProviderAuthProvider> _providers = new();
    private readonly List<int> _filtered = new();
    private readonly List<(Rect Rect, int ProviderIndex)> _providerHits = new();

    private string _query = string.Empty;
    private int _selectedIndex = -1;
    private string _selectedProviderId = string.Empty;
    private string _key = string.Empty;
    private string _errorMessage = string.Empty;
    private string? _failedRemoveProviderId;
    private string _notice = string.Empty;
    private ProviderAuthState _state = ProviderAuthState.Entry;
    private ProviderAuthConfirm _confirm = ProviderAuthConfirm.None;
    private ProviderAuthFocusTarget _focus = ProviderAuthFocusTarget.KeyField;
    private ProviderAuthSaveRequest? _pendingSave;
    private ProviderAuthRemoveRequest? _pendingRemove;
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

    /// <summary>True while the modal is visible.</summary>
    public bool Visible { get; private set; }

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Current form state for the selected provider.</summary>
    public ProviderAuthState State => _state;

    /// <summary>Pending replace/remove confirmation, if any.</summary>
    public ProviderAuthConfirm Confirmation => _confirm;

    /// <summary>Active auth method seam; W16 always renders API key entry.</summary>
    public ProviderAuthMethod Method { get; set; } = ProviderAuthMethod.ApiKey;

    /// <summary>Current provider filter query.</summary>
    public string Query => _query;

    /// <summary>Selected row index in the filtered list, or -1 when empty.</summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>Selected provider id, or empty when the filter has no match.</summary>
    public string SelectedProviderId => _selectedProviderId;

    /// <summary>Masked field contents: bullets only, never the raw key.</summary>
    public string KeyFieldMask => new string('•', _key.Length);

    /// <summary>Number of characters held in the masked key field.</summary>
    public int KeyLength => _key.Length;

    /// <summary>Current keyboard focus target.</summary>
    public ProviderAuthFocusTarget FocusTarget => _focus;

    /// <summary>Last concrete save/remove error, or empty.</summary>
    public string ErrorMessage => _errorMessage;

    /// <summary>Transient inline note (copied, browser launch failure, etc.).</summary>
    public string InlineNotice => _notice;

    /// <summary>Resolved key page URL for the selected provider.</summary>
    public string ResolvedKeyPageUrl => SelectedProvider()?.ResolvedKeyPageUrl ?? string.Empty;

    /// <summary>Stable storage path note for the selected provider.</summary>
    public string KeyStorageNote
    {
        get
        {
            ProviderAuthProvider? selected = SelectedProvider();
            return selected is null
                ? $"{StoragePathBase} {StoragePathArrow} apiKeys"
                : $"{StoragePathBase} {StoragePathArrow} apiKeys.{selected.Id}";
        }
    }

    /// <summary>Host-supplied browser launcher.</summary>
    public IUrlLauncher UrlLauncher { get; set; } = new NoUrlLauncher();

    /// <summary>Host callback for copying a URL or error string to the clipboard.</summary>
    public Action<string> CopyRequested { get; set; } = static _ => { };

    /// <summary>All provider rows in onboarding order.</summary>
    public IReadOnlyList<ProviderAuthProvider> Providers => _providers;

    /// <summary>Providers matching the current filter query.</summary>
    public IReadOnlyList<ProviderAuthProvider> FilteredProviders
    {
        get
        {
            var result = new List<ProviderAuthProvider>(_filtered.Count);
            for (int i = 0; i < _filtered.Count; i++)
            {
                result.Add(_providers[_filtered[i]]);
            }

            return result;
        }
    }

    /// <summary>Opens the modal with the supplied provider rows.</summary>
    public void Show(IReadOnlyList<ProviderAuthProvider> providers, string? initialProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers.Clear();
        for (int i = 0; i < providers.Count; i++)
        {
            _providers.Add(providers[i]);
        }

        _query = string.Empty;
        _key = string.Empty;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _confirm = ProviderAuthConfirm.None;
        _pendingSave = null;
        _pendingRemove = null;
        _listScroll = 0;
        RebuildFilter();

        int index = 0;
        if (!string.IsNullOrWhiteSpace(initialProviderId))
        {
            for (int i = 0; i < _filtered.Count; i++)
            {
                if (string.Equals(_providers[_filtered[i]].Id, initialProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        Visible = true;
        if (_filtered.Count == 0)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            _focus = ProviderAuthFocusTarget.ProviderList;
            return;
        }

        SelectFiltered(index, focusKeyField: true, clearKey: true);
    }

    /// <summary>Closes the modal and clears transient key state.</summary>
    public void Hide()
    {
        Visible = false;
        _key = string.Empty;
        _query = string.Empty;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _confirm = ProviderAuthConfirm.None;
        _pendingSave = null;
        _pendingRemove = null;
        _state = ProviderAuthState.Entry;
        _focus = ProviderAuthFocusTarget.KeyField;
        _providers.Clear();
        _filtered.Clear();
        _selectedIndex = -1;
        _selectedProviderId = string.Empty;
    }

    /// <summary>Takes the pending save request emitted by Enter, if any.</summary>
    public ProviderAuthSaveRequest? TakePendingSave()
    {
        ProviderAuthSaveRequest? request = _pendingSave;
        _pendingSave = null;
        return request;
    }

    /// <summary>Takes the pending remove request emitted by the confirm step, if any.</summary>
    public ProviderAuthRemoveRequest? TakePendingRemove()
    {
        ProviderAuthRemoveRequest? request = _pendingRemove;
        _pendingRemove = null;
        return request;
    }

    /// <summary>Applies a successful AuthStore save and switches to Saved.</summary>
    public void CompleteSave(string providerId, string key)
    {
        UpdateProvider(providerId, provider => provider with
        {
            HasKey = true,
            Fingerprint = ProviderKeyFingerprint.FromKey(key),
            LiveCheck = string.Empty,
        });

        if (string.Equals(_selectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            _state = ProviderAuthState.Saved;
            _confirm = ProviderAuthConfirm.None;
            _focus = ProviderAuthFocusTarget.Done;
            _key = string.Empty;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = string.Empty;
        }
    }

    /// <summary>Switches to Error while preserving the masked field and focus.</summary>
    public void FailSave(string error)
    {
        _state = ProviderAuthState.Error;
        _errorMessage = string.IsNullOrWhiteSpace(error) ? "Could not save API key" : error;
        _failedRemoveProviderId = null;
        _focus = ProviderAuthFocusTarget.KeyField;
        _notice = string.Empty;
    }

    /// <summary>Applies a successful key removal and returns to Entry.</summary>
    public void CompleteRemove(string providerId)
    {
        UpdateProvider(providerId, provider => provider with
        {
            HasKey = false,
            Fingerprint = null,
            LiveCheck = string.Empty,
        });

        if (string.Equals(_selectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            _state = ProviderAuthState.Entry;
            _confirm = ProviderAuthConfirm.None;
            _focus = ProviderAuthFocusTarget.KeyField;
            _key = string.Empty;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = "Key removed.";
        }
    }

    /// <summary>Reports a failed removal without losing the error cause.</summary>
    public void FailRemove(string providerId, string error)
    {
        _state = ProviderAuthState.Error;
        _errorMessage = string.IsNullOrWhiteSpace(error) ? "Could not remove API key" : error;
        _failedRemoveProviderId = providerId;
        _focus = ProviderAuthFocusTarget.KeyField;
        _notice = string.Empty;
    }

    /// <summary>Stores a non-blocking live-check result for a provider.</summary>
    public void SetLiveCheck(string providerId, string text)
    {
        UpdateProvider(providerId, provider => provider with { LiveCheck = text });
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

        if (_state == ProviderAuthState.Saving)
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

            case KeyCode.Up when _focus == ProviderAuthFocusTarget.ProviderList:
                MoveSelection(-1);
                return true;

            case KeyCode.Down when _focus == ProviderAuthFocusTarget.ProviderList:
                MoveSelection(1);
                return true;

            case KeyCode.Home when _focus == ProviderAuthFocusTarget.ProviderList:
                MoveSelection(int.MinValue);
                return true;

            case KeyCode.End when _focus == ProviderAuthFocusTarget.ProviderList:
                MoveSelection(int.MaxValue);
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

        if (_state is ProviderAuthState.Saving or ProviderAuthState.Saved)
        {
            return true;
        }

        ProviderAuthProvider? selected = SelectedProvider();
        if (selected is null || !selected.IsAvailable || !selected.RequiresApiKey)
        {
            return true;
        }

        string sanitized = SanitizeKeyPaste(text);
        if (sanitized.Length == 0)
        {
            return true;
        }

        _key += sanitized;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _focus = ProviderAuthFocusTarget.KeyField;
        return true;
    }

    /// <summary>Strips CR/LF and control chars from pasted key text, then trims.</summary>
    public static string SanitizeKeyPaste(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n' || char.IsControl(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString().Trim();
    }

    /// <summary>Routes a left click at screen cell (<paramref name="column"/>, <paramref name="row"/>).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible)
        {
            return false;
        }

        if (_state == ProviderAuthState.Saving)
        {
            return _lastBox.Contains(column, row);
        }

        for (int i = 0; i < _providerHits.Count; i++)
        {
            if (_providerHits[i].Rect.Contains(column, row))
            {
                _focus = ProviderAuthFocusTarget.ProviderList;
                SelectFiltered(_providerHits[i].ProviderIndex, focusKeyField: true, clearKey: true);
                return true;
            }
        }

        if (_searchHit.Contains(column, row))
        {
            _focus = ProviderAuthFocusTarget.ProviderList;
            return true;
        }

        if (_keyFieldHit.Contains(column, row) && IsKeyEntryState())
        {
            _focus = ProviderAuthFocusTarget.KeyField;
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

        if (_state == ProviderAuthState.Saved)
        {
            if (_confirm == ProviderAuthConfirm.None)
            {
                if (_doneHit.Contains(column, row))
                {
                    Hide();
                    return true;
                }

                if (_replaceHit.Contains(column, row))
                {
                    BeginConfirmReplace();
                    return true;
                }

                if (_removeHit.Contains(column, row))
                {
                    BeginConfirmRemove();
                    return true;
                }
            }
            else if (_confirm == ProviderAuthConfirm.ReplaceKey)
            {
                if (_confirmReplaceHit.Contains(column, row))
                {
                    ApplyConfirmReplace();
                    return true;
                }

                if (_cancelHit.Contains(column, row))
                {
                    CancelConfirmation();
                    return true;
                }
            }
            else if (_confirm == ProviderAuthConfirm.RemoveKey)
            {
                if (_confirmRemoveHit.Contains(column, row))
                {
                    ApplyConfirmRemove();
                    return true;
                }

                if (_cancelHit.Contains(column, row))
                {
                    CancelConfirmation();
                    return true;
                }
            }
        }
        else if (_state == ProviderAuthState.Error)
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
        string countText = $"{_filtered.Count} of {_providers.Count}";
        if (countWidth > 0 && UnicodeWidth.Width(countText) <= countWidth)
        {
            buffer.SetText(contentX + listWidth - UnicodeWidth.Width(countText), contentY, countText, MutedStyle);
        }

        string search = string.IsNullOrEmpty(_query) ? "Search providers…" : _query;
        CellStyle searchStyle = _focus == ProviderAuthFocusTarget.ProviderList
            ? PanelChrome.FocusRingStyle
            : ChatPalette.Dim;
        buffer.SetText(contentX, contentY + 1, PanelChrome.FitOverlayText(search, listWidth), searchStyle);
        _searchHit = new Rect(contentX, contentY + 1, listWidth, 1);
        buffer.SetText(contentX, contentY + 2, new string('─', listWidth), PanelChrome.BorderStyle);

        int listTop = contentY + 3;
        int listRows = Math.Max(0, contentBottom - listTop + 1);
        if (listRows <= 0 || _filtered.Count == 0)
        {
            if (_filtered.Count == 0)
            {
                buffer.SetText(contentX, listTop, PanelChrome.FitOverlayText("No matches", listWidth), MutedStyle);
            }

            return;
        }

        if (_selectedIndex < _listScroll)
        {
            _listScroll = _selectedIndex;
        }
        else if (_selectedIndex >= _listScroll + listRows)
        {
            _listScroll = _selectedIndex - listRows + 1;
        }

        _listScroll = Math.Clamp(_listScroll, 0, Math.Max(0, _filtered.Count - 1));
        int painted = 0;
        for (int i = _listScroll; i < _filtered.Count && painted < listRows; i++, painted++)
        {
            int providerIndex = _filtered[i];
            ProviderAuthProvider provider = _providers[providerIndex];
            bool selected = i == _selectedIndex;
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
    }

    private void PaintForm(ScreenBuffer buffer, int x, int contentY, int contentBottom, int width)
    {
        ProviderAuthProvider? selected = SelectedProvider();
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

        int countStatusW = UnicodeWidth.Width($"{_filtered.Count} of {_providers.Count}");
        if (nameRoom > countStatusW + 2)
        {
            buffer.SetText(x + Math.Max(0, width - headerStatusW - countStatusW - 2), contentY,
                $"{_filtered.Count} of {_providers.Count}", MutedStyle);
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

        switch (_state)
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

        int rowY = y + 3;
        PaintUrlRow(buffer, x, rowY, width);
        if (contentBottom - 1 > rowY && _notice.Length > 0)
        {
            buffer.SetText(x, rowY + 1, PanelChrome.FitOverlayText(_notice, width), MutedStyle);
        }

        PaintFooter(buffer, x, contentBottom, width, "Tab actions · Enter open · Esc close");
    }

    private void PaintEntry(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        PaintKeyField(buffer, x, y + 1, width, focused: _focus == ProviderAuthFocusTarget.KeyField);

        int actionY = y + 2;
        PaintUrlRow(buffer, x, actionY, width);

        int row = actionY + 1;
        string urlText = selected.ResolvedKeyPageUrl.Length == 0
            ? "No key page URL configured for this provider"
            : selected.ResolvedKeyPageUrl;
        PaintLineIf(buffer, x, row++, contentBottom, width, $"{urlText}  ·  URL stays visible for SSH / headless", MutedStyle);
        if (_errorMessage.Length > 0)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width, _errorMessage, ErrorStyle);
        }

        if (_notice.Length > 0)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width, _notice, WarningStyle);
        }

        row++;
        PaintLineIf(buffer, x, row++, contentBottom, width,
            "Paste is captured here — never sent to the session composer.", MutedStyle);
        PaintLineIf(buffer, x, row++, contentBottom, width,
            $"Stored by AuthStore {StoragePathArrow} {StoragePathBase} · apiKeys.{selected.Id}", MutedStyle);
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
        string label = _pendingRemove is not null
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
            $"stored: {StoragePathBase} {StoragePathArrow} apiKeys.{selected.Id}", MutedStyle);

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
        if (_confirm == ProviderAuthConfirm.ReplaceKey)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                $"Replace the stored key for {selected.DisplayName}? The old key stays active until the new one saves.",
                WarningStyle);
            PaintConfirmRow(buffer, x, row, contentBottom, width, isReplace: true);
            PaintFooter(buffer, x, contentBottom, width, "Confirm replace · Esc cancel");
            return;
        }

        if (_confirm == ProviderAuthConfirm.RemoveKey)
        {
            PaintLineIf(buffer, x, row++, contentBottom, width,
                $"Remove the stored key for {selected.DisplayName}? It will be removed from config.json.",
                WarningStyle);
            PaintConfirmRow(buffer, x, row, contentBottom, width, isReplace: false);
            PaintFooter(buffer, x, contentBottom, width, "Confirm remove · Esc cancel");
            return;
        }

        int cursor = x;
        _doneHit = PaintButton(buffer, ref cursor, row, "Done", _focus == ProviderAuthFocusTarget.Done);
        _replaceHit = PaintButton(buffer, ref cursor, row, "Replace key", _focus == ProviderAuthFocusTarget.ReplaceKey);
        _removeHit = PaintButton(buffer, ref cursor, row, "Remove key", _focus == ProviderAuthFocusTarget.RemoveKey);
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
                _focus == ProviderAuthFocusTarget.ConfirmReplace, ref _confirmReplaceHit);
        }
        else
        {
            PaintButton(buffer, ref cursor, row, "Confirm remove",
                _focus == ProviderAuthFocusTarget.ConfirmRemove, ref _confirmRemoveHit);
        }

        PaintButton(buffer, ref cursor, row, "Cancel",
            _focus == ProviderAuthFocusTarget.Cancel, ref _cancelHit);
    }

    private void PaintError(ScreenBuffer buffer, ProviderAuthProvider selected, int x, int y, int contentBottom, int width)
    {
        buffer.SetText(x, y, PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        PaintKeyField(buffer, x, y + 1, width, focused: _focus == ProviderAuthFocusTarget.KeyField);
        buffer.SetText(x, y + 3, PanelChrome.FitOverlayText("✗ Couldn't save key", width), ErrorStyle);
        PaintLineIf(buffer, x, y + 4, contentBottom, width, _errorMessage, ErrorStyle);
        PaintLineIf(buffer, x, y + 5, contentBottom, width,
            "Nothing changed. The key stays in this field so you can retry.", MutedStyle);
        PaintLineIf(buffer, x, y + 6, contentBottom, width,
            "Fix permissions or free space, then Retry; Cancel keeps old key.", MutedStyle);

        int actionY = y + 8;
        if (actionY <= contentBottom)
        {
            int cursor = x;
            _retryHit = PaintButton(buffer, ref cursor, actionY, "Retry save", _focus == ProviderAuthFocusTarget.RetrySave);
            _copyErrorHit = PaintButton(buffer, ref cursor, actionY, "Copy error", _focus == ProviderAuthFocusTarget.CopyError);
            _cancelHit = PaintButton(buffer, ref cursor, actionY, "Cancel", _focus == ProviderAuthFocusTarget.Cancel);
        }

        if (actionY + 1 <= contentBottom)
        {
            PaintLineIf(buffer, x, actionY + 1, contentBottom, width, _notice, WarningStyle);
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
        string bullets = string.IsNullOrEmpty(_key) && !focused
            ? string.Empty
            : new string('•', Math.Min(_key.Length, fieldRoom));
        string caret = focused ? "▏" : string.Empty;
        string body = string.IsNullOrEmpty(_key) && !focused ? "Paste your key…" : bullets + caret;
        string text = PanelChrome.FitOverlayText(prefix + body, width);
        CellStyle style = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
        buffer.SetText(x, y, text, style);
        _keyFieldHit = new Rect(x, y, width, 1);
    }

    private void PaintUrlRow(ScreenBuffer buffer, int x, int y, int width)
    {
        int cursor = x;
        PaintButton(buffer, ref cursor, y, "↗ Open key page",
            _focus == ProviderAuthFocusTarget.OpenKeyPage, ref _openKeyPageHit);
        PaintButton(buffer, ref cursor, y, "copy URL",
            _focus == ProviderAuthFocusTarget.CopyUrl, ref _copyUrlHit);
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

    private void HandleEscape()
    {
        if (_state == ProviderAuthState.Error)
        {
            CancelError();
            return;
        }

        if (_state == ProviderAuthState.Saved && _confirm != ProviderAuthConfirm.None)
        {
            CancelConfirmation();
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

        int index = cycle.IndexOf(_focus);
        if (index < 0)
        {
            index = backward ? 0 : -1;
        }

        index = backward ? (index - 1 + cycle.Count) % cycle.Count : (index + 1) % cycle.Count;
        _focus = cycle[index];
    }

    private List<ProviderAuthFocusTarget> BuildFocusCycle()
    {
        if (_confirm == ProviderAuthConfirm.ReplaceKey)
        {
            return [ProviderAuthFocusTarget.ConfirmReplace, ProviderAuthFocusTarget.Cancel];
        }

        if (_confirm == ProviderAuthConfirm.RemoveKey)
        {
            return [ProviderAuthFocusTarget.ConfirmRemove, ProviderAuthFocusTarget.Cancel];
        }

        if (_state == ProviderAuthState.Saved)
        {
            return [ProviderAuthFocusTarget.Done, ProviderAuthFocusTarget.ReplaceKey,
                ProviderAuthFocusTarget.RemoveKey, ProviderAuthFocusTarget.ProviderList];
        }

        if (_state == ProviderAuthState.Error)
        {
            return [ProviderAuthFocusTarget.KeyField, ProviderAuthFocusTarget.RetrySave,
                ProviderAuthFocusTarget.CopyError, ProviderAuthFocusTarget.Cancel,
                ProviderAuthFocusTarget.ProviderList];
        }

        ProviderAuthProvider? selected = SelectedProvider();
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
        if (_confirm == ProviderAuthConfirm.ReplaceKey)
        {
            if (_focus == ProviderAuthFocusTarget.Cancel)
            {
                CancelConfirmation();
            }
            else
            {
                ApplyConfirmReplace();
            }

            return;
        }

        if (_confirm == ProviderAuthConfirm.RemoveKey)
        {
            if (_focus == ProviderAuthFocusTarget.Cancel)
            {
                CancelConfirmation();
            }
            else
            {
                ApplyConfirmRemove();
            }

            return;
        }

        switch (_state)
        {
            case ProviderAuthState.Saved:
                switch (_focus)
                {
                    case ProviderAuthFocusTarget.Done:
                        Hide();
                        break;
                    case ProviderAuthFocusTarget.ReplaceKey:
                        BeginConfirmReplace();
                        break;
                    case ProviderAuthFocusTarget.RemoveKey:
                        BeginConfirmRemove();
                        break;
                }

                return;

            case ProviderAuthState.Error:
                ActivateErrorAction(_focus);
                return;

            case ProviderAuthState.Entry:
                switch (_focus)
                {
                    case ProviderAuthFocusTarget.KeyField:
                        AttemptSave();
                        break;
                    case ProviderAuthFocusTarget.OpenKeyPage:
                        TryOpenKeyPage();
                        break;
                    case ProviderAuthFocusTarget.CopyUrl:
                        TryCopyUrl();
                        break;
                    case ProviderAuthFocusTarget.ProviderList:
                        if (SelectedProvider() is { RequiresApiKey: true, IsAvailable: true })
                        {
                            _focus = ProviderAuthFocusTarget.KeyField;
                        }
                        else
                        {
                            _focus = ProviderAuthFocusTarget.OpenKeyPage;
                        }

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
                if (_failedRemoveProviderId is { Length: > 0 } removeId)
                {
                    _pendingRemove = new ProviderAuthRemoveRequest(removeId);
                    _state = ProviderAuthState.Saving;
                    return;
                }

                AttemptSave();
                return;
            case ProviderAuthFocusTarget.CopyError:
                TryCopyError();
                return;
            case ProviderAuthFocusTarget.Cancel:
                CancelError();
                return;
        }
    }

    private void AttemptSave()
    {
        ProviderAuthProvider? selected = SelectedProvider();
        if (selected is null || !selected.RequiresApiKey || !selected.IsAvailable)
        {
            return;
        }

        string trimmed = _key.Trim();
        if (trimmed.Length == 0)
        {
            _errorMessage = "API key cannot be empty";
            _notice = string.Empty;
            _focus = ProviderAuthFocusTarget.KeyField;
            return;
        }

        _key = trimmed;
        _state = ProviderAuthState.Saving;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _failedRemoveProviderId = null;
        _pendingSave = new ProviderAuthSaveRequest(selected.Id, trimmed);
        _focus = ProviderAuthFocusTarget.KeyField;
    }

    private void HandleBackspace()
    {
        if (_focus == ProviderAuthFocusTarget.KeyField && IsKeyEntryState() && _key.Length > 0)
        {
            _key = _key[..^1];
            _errorMessage = string.Empty;
            _notice = string.Empty;
            return;
        }

        if (_focus == ProviderAuthFocusTarget.ProviderList && _query.Length > 0)
        {
            _query = _query[..^1];
            RebuildFilter();
            SelectFirstFiltered();
        }
    }

    private void HandleChar(in KeyEvent key)
    {
        if (_focus == ProviderAuthFocusTarget.KeyField && IsKeyEntryState())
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

            _key += rune.ToString();
            _errorMessage = string.Empty;
            _notice = string.Empty;
            return;
        }

        if (_focus == ProviderAuthFocusTarget.ProviderList && key.Modifiers.AcceptsTypedChar())
        {
            Rune rune = key.Character;
            if (rune.Value is '\r' or '\n' || Rune.IsControl(rune))
            {
                return;
            }

            _query += rune.ToString();
            RebuildFilter();
            SelectFirstFiltered();
        }
    }

    private void BeginConfirmReplace()
    {
        _confirm = ProviderAuthConfirm.ReplaceKey;
        _focus = ProviderAuthFocusTarget.ConfirmReplace;
        _notice = string.Empty;
    }

    private void BeginConfirmRemove()
    {
        _confirm = ProviderAuthConfirm.RemoveKey;
        _focus = ProviderAuthFocusTarget.ConfirmRemove;
        _notice = string.Empty;
    }

    private void ApplyConfirmReplace()
    {
        _confirm = ProviderAuthConfirm.None;
        _state = ProviderAuthState.Entry;
        _key = string.Empty;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _focus = ProviderAuthFocusTarget.KeyField;
    }

    private void ApplyConfirmRemove()
    {
        ProviderAuthProvider? selected = SelectedProvider();
        if (selected is null)
        {
            _confirm = ProviderAuthConfirm.None;
            return;
        }

        _confirm = ProviderAuthConfirm.None;
        _pendingRemove = new ProviderAuthRemoveRequest(selected.Id);
        _state = ProviderAuthState.Saving;
        _errorMessage = string.Empty;
        _notice = string.Empty;
    }

    private void CancelConfirmation()
    {
        _confirm = ProviderAuthConfirm.None;
        _state = ProviderAuthState.Saved;
        _focus = ProviderAuthFocusTarget.Done;
    }

    private void CancelError()
    {
        _state = ProviderAuthState.Entry;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _focus = ProviderAuthFocusTarget.KeyField;
    }

    private void TryOpenKeyPage()
    {
        ProviderAuthProvider? selected = SelectedProvider();
        string url = selected?.ResolvedKeyPageUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            _notice = "No key page URL configured for this provider.";
            RestoreInputFocus();
            return;
        }

        Result launched = UrlLauncher.Launch(url);
        if (launched.IsFailure)
        {
            _notice = $"Couldn't open browser: {launched.Error}. Copy the URL or open it manually.";
            RestoreInputFocus();
            return;
        }

        _notice = $"Opening {url} in your browser…";
        RestoreInputFocus();
    }

    private void TryCopyUrl()
    {
        ProviderAuthProvider? selected = SelectedProvider();
        string url = selected?.ResolvedKeyPageUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            _notice = "No key page URL to copy.";
            return;
        }

        CopyRequested(url);
        _notice = "URL copied.";
    }

    private void TryCopyError()
    {
        if (string.IsNullOrWhiteSpace(_errorMessage))
        {
            return;
        }

        CopyRequested(_errorMessage);
        _notice = "Error copied.";
    }

    private void RestoreInputFocus()
    {
        ProviderAuthProvider? selected = SelectedProvider();
        if (_state is ProviderAuthState.Entry or ProviderAuthState.Error
            && selected is { RequiresApiKey: true, IsAvailable: true })
        {
            _focus = ProviderAuthFocusTarget.KeyField;
        }
        else if (_state == ProviderAuthState.Saved)
        {
            _focus = ProviderAuthFocusTarget.Done;
        }
        else if (_focus is ProviderAuthFocusTarget.OpenKeyPage or ProviderAuthFocusTarget.CopyUrl)
        {
            _focus = ProviderAuthFocusTarget.ProviderList;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_filtered.Count == 0)
        {
            return;
        }

        int next;
        if (delta == int.MinValue)
        {
            next = 0;
        }
        else if (delta == int.MaxValue)
        {
            next = _filtered.Count - 1;
        }
        else
        {
            next = Math.Clamp(_selectedIndex + delta, 0, _filtered.Count - 1);
        }

        SelectFiltered(next, focusKeyField: false, clearKey: true);
        _focus = ProviderAuthFocusTarget.ProviderList;
    }

    private void SelectFiltered(int filteredIndex, bool focusKeyField, bool clearKey)
    {
        if (filteredIndex < 0 || filteredIndex >= _filtered.Count)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            _focus = ProviderAuthFocusTarget.ProviderList;
            if (clearKey)
            {
                _key = string.Empty;
            }

            return;
        }

        _selectedIndex = filteredIndex;
        ProviderAuthProvider provider = _providers[_filtered[filteredIndex]];
        if (!string.Equals(_selectedProviderId, provider.Id, StringComparison.OrdinalIgnoreCase))
        {
            _selectedProviderId = provider.Id;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = string.Empty;
            _confirm = ProviderAuthConfirm.None;
            if (clearKey)
            {
                _key = string.Empty;
            }
        }

        if (!provider.IsAvailable || !provider.RequiresApiKey)
        {
            _state = ProviderAuthState.Entry;
            _focus = focusKeyField ? ProviderAuthFocusTarget.OpenKeyPage : ProviderAuthFocusTarget.ProviderList;
        }
        else if (provider.HasKey)
        {
            _state = ProviderAuthState.Saved;
            _focus = ProviderAuthFocusTarget.Done;
            _key = string.Empty;
        }
        else
        {
            _state = ProviderAuthState.Entry;
            _focus = focusKeyField ? ProviderAuthFocusTarget.KeyField : ProviderAuthFocusTarget.ProviderList;
        }
    }

    private void SelectFirstFiltered()
    {
        if (_filtered.Count == 0)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            _focus = ProviderAuthFocusTarget.ProviderList;
            _key = string.Empty;
            return;
        }

        _selectedIndex = 0;
        SelectFiltered(0, focusKeyField: false, clearKey: true);
        _focus = ProviderAuthFocusTarget.ProviderList;
    }

    private void RebuildFilter()
    {
        _filtered.Clear();
        string q = _query.Trim();
        for (int i = 0; i < _providers.Count; i++)
        {
            ProviderAuthProvider provider = _providers[i];
            if (q.Length == 0
                || provider.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                || provider.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || provider.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filtered.Add(i);
            }
        }
    }

    private ProviderAuthProvider? SelectedProvider()
    {
        if (_selectedProviderId.Length == 0)
        {
            return null;
        }

        for (int i = 0; i < _providers.Count; i++)
        {
            if (string.Equals(_providers[i].Id, _selectedProviderId, StringComparison.OrdinalIgnoreCase))
            {
                return _providers[i];
            }
        }

        return null;
    }

    private void UpdateProvider(string providerId, Func<ProviderAuthProvider, ProviderAuthProvider> update)
    {
        for (int i = 0; i < _providers.Count; i++)
        {
            if (string.Equals(_providers[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                _providers[i] = update(_providers[i]);
                return;
            }
        }
    }

    private bool IsKeyEntryState() =>
        _state is ProviderAuthState.Entry or ProviderAuthState.Error;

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
