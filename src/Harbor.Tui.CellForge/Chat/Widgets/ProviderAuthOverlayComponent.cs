using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Auth;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ProviderAuthOverlayActionKind : byte
{
    None = 0,
    ProviderRow,
    Search,
    AddProvider,
    KeyField,
    OpenKeyPage,
    CopyUrl,
    Done,
    ReplaceKey,
    RemoveKey,
    ConfirmReplace,
    ConfirmRemove,
    RetrySave,
    CopyError,
    CancelConfirm,
    CancelError,
}

internal readonly record struct ProviderAuthOverlayAction(
    ProviderAuthOverlayActionKind Kind,
    int Index = 0);

internal readonly record struct ProviderAuthOverlayProps(
    ProviderAuthUiState State,
    int ListScroll,
    bool ShowAddProvider,
    bool ShowHints,
    int InnerHeight);

/// <summary>Pure paint layout and hit regions for the provider auth modal.</summary>
internal sealed class ProviderAuthOverlayComponent
    : CellComponent<ProviderAuthOverlayProps, ProviderAuthOverlayAction>
{
    private const int LeftWidth = 22;

    private static readonly string[] AddProviderTemplate =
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

    private static CellStyle ErrorStyle => new(ChatPalette.Error, attrs: StyleAttr.Bold);
    private static CellStyle SuccessStyle => new(ChatPalette.Success, attrs: StyleAttr.Bold);
    private static CellStyle WarningStyle => new(ChatPalette.Warning);
    private static CellStyle MutedStyle => ChatPalette.Dim;
    private static CellStyle TextStyle => new(ChatPalette.Text);

    public override CellLayout<ProviderAuthOverlayAction> Build(in ProviderAuthOverlayProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int innerH = Math.Max(0, props.InnerHeight);
        var card = new CellCard<ProviderAuthOverlayAction>(innerW);
        var vertical = new CellStyle(ChatPalette.Border, ChatPalette.Panel);
        card.Rail(new Rune('│'), vertical, height: innerH, x: LeftWidth, y: 0);

        PaintProviderList(card, in props, innerH);

        int rightX = LeftWidth + 2;
        int rightW = Math.Max(0, innerW - LeftWidth - 2);
        if (rightW > 0)
        {
            PaintForm(card, in props, rightX, innerH - 1, rightW);
        }

        return card.Build(height: innerH);
    }

    private static void PaintProviderList(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int innerH)
    {
        int listWidth = LeftWidth - 1;
        int countWidth = Math.Max(0, listWidth - 9);
        card.TextAt(
            PanelChrome.FitOverlayText("PROVIDERS", listWidth),
            PanelChrome.TitleStyle,
            0,
            0,
            truncate: false);

        ProviderAuthUiState state = props.State;
        int filteredCount = state.FilteredCount;
        int providerCount = state.Providers.Length;
        string countText = $"{filteredCount} of {providerCount}";
        if (countWidth > 0 && UnicodeWidth.Width(countText) <= countWidth)
        {
            card.TextAt(
                countText,
                MutedStyle,
                listWidth - UnicodeWidth.Width(countText),
                0,
                truncate: false);
        }

        string query = state.Query;
        string search = string.IsNullOrEmpty(query) ? "Search providers…" : query;
        CellStyle searchStyle = state.Focus == ProviderAuthFocusTarget.ProviderList
            ? PanelChrome.FocusRingStyle
            : ChatPalette.Dim;
        card.TextAt(PanelChrome.FitOverlayText(search, listWidth), searchStyle, 0, 1, truncate: false);
        card.Hit(0, 1, listWidth, 1, new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.Search));
        card.TextAt(new string('─', listWidth), PanelChrome.BorderStyle, 0, 2, truncate: false);

        int listTop = 3;
        int addRow = innerH - 1;
        int listRows = Math.Max(0, addRow - listTop);
        int selectedIndex = state.SelectedIndex;
        if (listRows <= 0 || filteredCount == 0)
        {
            if (filteredCount == 0)
            {
                card.TextAt(
                    PanelChrome.FitOverlayText("No matches", listWidth),
                    MutedStyle,
                    0,
                    listTop,
                    truncate: false);
            }

            PaintAddProviderRow(card, in props, 0, addRow, listWidth);
            return;
        }

        int painted = 0;
        for (int i = props.ListScroll; i < filteredCount && painted < listRows; i++, painted++)
        {
            ProviderAuthProvider provider = state.FilteredProviderAt(i);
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
            int rowY = listTop + painted;
            card.TextAt(line, rowStyle, 0, rowY, truncate: false);
            if (statusLabel.Length > 0)
            {
                int statusX = Math.Max(0, listWidth - statusLabel.Length);
                card.TextAt(statusLabel, StatusStyle(provider.Status), statusX, rowY, truncate: false);
            }

            card.Hit(
                0,
                rowY,
                listWidth,
                1,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.ProviderRow, i));
        }

        PaintAddProviderRow(card, in props, 0, addRow, listWidth);
    }

    private static void PaintAddProviderRow(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int y,
        int width)
    {
        if (y < 0 || width <= 0)
        {
            return;
        }

        string label = props.ShowAddProvider ? "▸ + Add provider…" : "  + Add provider…";
        CellStyle style = props.ShowAddProvider
            ? PanelChrome.FocusRingStyle
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        card.TextAt(PanelChrome.FitOverlayText(label, width), style, x, y, truncate: false);
        card.Hit(x, y, width, 1, new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.AddProvider));
    }

    private static void PaintForm(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int contentBottom,
        int width)
    {
        ProviderAuthUiState state = props.State;
        if (props.ShowAddProvider)
        {
            PaintAddProviderGuide(card, in props, x, 0, contentBottom, width);
            return;
        }

        ProviderAuthProvider? selected = state.SelectedProvider;
        if (selected is null)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("Select a provider", width),
                MutedStyle,
                x,
                0,
                truncate: false);
            return;
        }

        string headerStatus = HeaderStatus(selected);
        int headerStatusW = UnicodeWidth.Width(headerStatus);
        int nameRoom = Math.Max(1, width - headerStatusW - 1);
        card.TextAt(
            PanelChrome.FitOverlayText(selected.DisplayName, nameRoom),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
            x,
            0,
            truncate: false);
        card.TextAt(
            headerStatus,
            StatusStyle(selected.Status),
            x + Math.Max(0, width - headerStatusW),
            0,
            truncate: false);

        string countText = $"{state.FilteredCount} of {state.Providers.Length}";
        int countStatusW = UnicodeWidth.Width(countText);
        if (nameRoom > countStatusW + 2)
        {
            card.TextAt(
                countText,
                MutedStyle,
                x + Math.Max(0, width - headerStatusW - countStatusW - 2),
                0,
                truncate: false);
        }

        card.TextAt(
            PanelChrome.FitOverlayText(selected.Description, width),
            MutedStyle,
            x,
            1,
            truncate: false);
        card.TextAt(new string('─', width), PanelChrome.BorderStyle, x, 2, truncate: false);

        int y = 3;
        if (!selected.IsAvailable)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("Provider is unavailable.", width),
                ErrorStyle,
                x,
                y,
                truncate: false);
            return;
        }

        if (!selected.RequiresApiKey)
        {
            PaintLocalProvider(card, in props, selected, x, y, contentBottom, width);
            return;
        }

        switch (state.State)
        {
            case ProviderAuthState.Entry:
                PaintEntry(card, in props, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Saving:
                PaintSaving(card, in props, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Error:
                PaintError(card, in props, selected, x, y, contentBottom, width);
                break;
            case ProviderAuthState.Saved:
                PaintSaved(card, in props, selected, x, y, contentBottom, width);
                break;
        }
    }

    private static void PaintLocalProvider(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        ProviderAuthProvider selected,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        card.TextAt(
            PanelChrome.FitOverlayText("No API key required for this local provider.", width),
            MutedStyle,
            x,
            y,
            truncate: false);
        if (!string.IsNullOrWhiteSpace(selected.SetupHint))
        {
            card.TextAt(
                PanelChrome.FitOverlayText(selected.SetupHint, width),
                ChatPalette.ToolArgs,
                x,
                y + 1,
                truncate: false);
        }

        card.TextAt(
            PanelChrome.FitOverlayText(
                "Endpoint host:port · OLLAMA_HOST=http://<host>:<port> · baseUrl for other local providers",
                width),
            ChatPalette.ToolArgs,
            x,
            y + 2,
            truncate: false);

        int rowY = y + 4;
        PaintUrlRow(card, in props, x, rowY, width);
        string notice = props.State.InlineNotice;
        if (contentBottom - 1 > rowY && notice.Length > 0)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(notice, width),
                MutedStyle,
                x,
                rowY + 1,
                truncate: false);
        }

        PaintFooter(card, in props, x, contentBottom, width,
            "Ctrl+A add provider · Tab actions · Enter open · Esc close");
    }

    private static void PaintAddProviderGuide(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        card.TextAt(
            PanelChrome.FitOverlayText("Add a custom provider", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
            x,
            y,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText("Create a provider JSON file and reopen /providers:", width),
            MutedStyle,
            x,
            y + 1,
            truncate: false);
        card.TextAt(
            PanelChrome.FitOverlayText("~/.harbor/providers/<id>.json", width),
            new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold),
            x,
            y + 2,
            truncate: false);

        int row = y + 4;
        for (int i = 0; i < AddProviderTemplate.Length && row < contentBottom; i++, row++)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(AddProviderTemplate[i], width),
                ChatPalette.ToolArgs,
                x,
                row,
                truncate: false);
        }

        if (row < contentBottom)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(
                    "Use authType \"none\" for local servers; set authEnvVar for API keys.",
                    width),
                MutedStyle,
                x,
                row,
                truncate: false);
        }

        if (row + 1 < contentBottom)
        {
            card.TextAt(
                PanelChrome.FitOverlayText(
                    "Style guide: every field matches the bundled providers/*.json files.",
                    width),
                MutedStyle,
                x,
                row + 1,
                truncate: false);
        }

        PaintFooter(card, in props, x, contentBottom, width, "Esc back · Ctrl+A toggle add provider");
    }

    private static void PaintEntry(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        ProviderAuthProvider selected,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        card.TextAt(
            PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
            x,
            y,
            truncate: false);
        PaintKeyField(card, in props, x, y + 1, width, focused: props.State.Focus == ProviderAuthFocusTarget.KeyField);

        int actionY = y + 2;
        PaintUrlRow(card, in props, x, actionY, width);

        int row = actionY + 1;
        string urlText = selected.ResolvedKeyPageUrl.Length == 0
            ? "No key page URL configured for this provider"
            : selected.ResolvedKeyPageUrl;
        PaintLineIf(card, x, row++, contentBottom, width,
            $"{urlText}  ·  URL stays visible for SSH / headless", MutedStyle);
        string errorMessage = props.State.ErrorMessage;
        if (errorMessage.Length > 0)
        {
            PaintLineIf(card, x, row++, contentBottom, width, errorMessage, ErrorStyle);
        }

        string notice = props.State.InlineNotice;
        if (notice.Length > 0)
        {
            PaintLineIf(card, x, row++, contentBottom, width, notice, WarningStyle);
        }

        row++;
        PaintLineIf(card, x, row++, contentBottom, width,
            "Paste is captured here — never sent to the session composer.", MutedStyle);
        PaintLineIf(card, x, row++, contentBottom, width,
            $"Stored by AuthStore {ProviderAuthUiState.StoragePathArrow} {ProviderAuthUiState.StoragePathBase} · apiKeys.{selected.Id}", MutedStyle);
        PaintLineIf(card, x, row++, contentBottom, width,
            "Save: non-empty → AuthStore → ✓ saved / error keeps field", MutedStyle);
        PaintLineIf(card, x, row, contentBottom, width,
            "API key only in W16 · OAuth/device-code seam reserved in auth flow", MutedStyle);

        PaintFooter(card, in props, x, contentBottom, width,
            "Enter save · Esc cancel · Tab actions · Ctrl+O open key page · mouse: click actions");
    }

    private static void PaintSaving(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        ProviderAuthProvider selected,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        card.TextAt(
            PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
            x,
            y,
            truncate: false);
        PaintKeyField(card, in props, x, y + 1, width, focused: false);
        string label = props.State.IsRemovingKey
            ? $"Removing key for {selected.DisplayName}…"
            : "Saving key…";
        card.TextAt(PanelChrome.FitOverlayText(label, width), WarningStyle, x, y + 3, truncate: false);
        PaintLineIf(card, x, y + 4, contentBottom, width,
            "AuthStore is writing the config file.", MutedStyle);
        PaintFooter(card, in props, x, contentBottom, width, "Saving — please wait");
    }

    private static void PaintSaved(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        ProviderAuthProvider selected,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        ProviderAuthUiState state = props.State;
        card.TextAt(PanelChrome.FitOverlayText("✓ Key saved", width), SuccessStyle, x, y, truncate: false);
        int bullets = selected.Fingerprint?.Length ?? 24;
        string masked = new string('•', Math.Min(Math.Max(0, bullets), Math.Max(0, width - 4)));
        card.TextAt(
            PanelChrome.FitOverlayText(masked, Math.Max(0, width - 2)),
            TextStyle,
            x + 2,
            y + 1,
            truncate: false);

        int row = y + 2;
        if (selected.Fingerprint is { } fingerprint)
        {
            PaintLineIf(card, x, row++, contentBottom, width,
                $"fingerprint: {fingerprint} (shown after save only)", MutedStyle);
        }
        else
        {
            PaintLineIf(card, x, row++, contentBottom, width,
                "fingerprint: hidden (key came from environment or legacy config)", MutedStyle);
        }

        PaintLineIf(card, x, row++, contentBottom, width,
            $"stored: {ProviderAuthUiState.StoragePathBase} {ProviderAuthUiState.StoragePathArrow} apiKeys.{selected.Id}", MutedStyle);

        if (!string.IsNullOrWhiteSpace(selected.LiveCheck))
        {
            CellStyle style = selected.LiveCheck.StartsWith("ok", StringComparison.OrdinalIgnoreCase)
                ? SuccessStyle
                : selected.LiveCheck.StartsWith("failed", StringComparison.OrdinalIgnoreCase)
                    ? WarningStyle
                    : MutedStyle;
            PaintLineIf(card, x, row++, contentBottom, width, $"live check: {selected.LiveCheck}", style);
            PaintLineIf(card, x, row++, contentBottom, width,
                "live check is non-blocking; failure keeps the saved key", MutedStyle);
        }

        row++;
        if (state.Confirmation == ProviderAuthConfirm.ReplaceKey)
        {
            PaintLineIf(card, x, row++, contentBottom, width,
                $"Replace the stored key for {selected.DisplayName}? The old key stays active until the new one saves.",
                WarningStyle);
            PaintConfirmRow(card, in props, x, row, contentBottom, width, isReplace: true);
            PaintFooter(card, in props, x, contentBottom, width, "Confirm replace · Esc cancel");
            return;
        }

        if (state.Confirmation == ProviderAuthConfirm.RemoveKey)
        {
            PaintLineIf(card, x, row++, contentBottom, width,
                $"Remove the stored key for {selected.DisplayName}? It will be removed from config.json.",
                WarningStyle);
            PaintConfirmRow(card, in props, x, row, contentBottom, width, isReplace: false);
            PaintFooter(card, in props, x, contentBottom, width, "Confirm remove · Esc cancel");
            return;
        }

        int cursor = x;
        cursor = PaintButton(card, cursor, row, "Done",
            state.Focus == ProviderAuthFocusTarget.Done,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.Done));
        cursor = PaintButton(card, cursor, row, "Replace key",
            state.Focus == ProviderAuthFocusTarget.ReplaceKey,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.ReplaceKey));
        _ = PaintButton(card, cursor, row, "Remove key",
            state.Focus == ProviderAuthFocusTarget.RemoveKey,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.RemoveKey));
        row++;
        PaintLineIf(card, x, row++, contentBottom, width,
            "Replace / Remove ask for confirm · Esc closes", MutedStyle);
        PaintLineIf(card, x, row, contentBottom, width,
            "Key is never printed again; only fingerprint is shown", MutedStyle);
        PaintFooter(card, in props, x, contentBottom, width, "Tab actions · Enter activate · Esc close");
    }

    private static void PaintConfirmRow(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int row,
        int contentBottom,
        int width,
        bool isReplace)
    {
        if (row > contentBottom)
        {
            return;
        }

        ProviderAuthUiState state = props.State;
        int cursor = x;
        if (isReplace)
        {
            cursor = PaintButton(card, cursor, row, "Confirm replace",
                state.Focus == ProviderAuthFocusTarget.ConfirmReplace,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.ConfirmReplace));
        }
        else
        {
            cursor = PaintButton(card, cursor, row, "Confirm remove",
                state.Focus == ProviderAuthFocusTarget.ConfirmRemove,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.ConfirmRemove));
        }

        _ = PaintButton(card, cursor, row, "Cancel",
            state.Focus == ProviderAuthFocusTarget.Cancel,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.CancelConfirm));
    }

    private static void PaintError(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        ProviderAuthProvider selected,
        int x,
        int y,
        int contentBottom,
        int width)
    {
        ProviderAuthUiState state = props.State;
        card.TextAt(
            PanelChrome.FitOverlayText("API key", width),
            new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
            x,
            y,
            truncate: false);
        PaintKeyField(card, in props, x, y + 1, width, focused: state.Focus == ProviderAuthFocusTarget.KeyField);
        card.TextAt(
            PanelChrome.FitOverlayText("✗ Couldn't save key", width),
            ErrorStyle,
            x,
            y + 3,
            truncate: false);
        PaintLineIf(card, x, y + 4, contentBottom, width, state.ErrorMessage, ErrorStyle);
        PaintLineIf(card, x, y + 5, contentBottom, width,
            "Nothing changed. The key stays in this field so you can retry.", MutedStyle);
        PaintLineIf(card, x, y + 6, contentBottom, width,
            "Fix permissions or free space, then Retry; Cancel keeps old key.", MutedStyle);

        int actionY = y + 8;
        if (actionY <= contentBottom)
        {
            int cursor = x;
            cursor = PaintButton(card, cursor, actionY, "Retry save",
                state.Focus == ProviderAuthFocusTarget.RetrySave,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.RetrySave));
            cursor = PaintButton(card, cursor, actionY, "Copy error",
                state.Focus == ProviderAuthFocusTarget.CopyError,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.CopyError));
            _ = PaintButton(card, cursor, actionY, "Cancel",
                state.Focus == ProviderAuthFocusTarget.Cancel,
                new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.CancelError));
        }

        if (actionY + 1 <= contentBottom)
        {
            PaintLineIf(card, x, actionY + 1, contentBottom, width, state.InlineNotice, WarningStyle);
        }

        if (actionY + 2 <= contentBottom)
        {
            PaintLineIf(card, x, actionY + 2, contentBottom, width,
                "Esc cancels without saving; focus stays in the key field", MutedStyle);
        }

        PaintFooter(card, in props, x, contentBottom, width,
            "Enter retry · Tab actions · Esc cancel · focus stays in key field");
        _ = selected;
    }

    private static void PaintKeyField(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int y,
        int width,
        bool focused)
    {
        if (width <= 0)
        {
            return;
        }

        ProviderAuthUiState state = props.State;
        string prefix = "  ❯ ";
        int fieldRoom = Math.Max(0, width - prefix.Length);
        int keyLength = state.KeyLength;
        string bullets = keyLength == 0 && !focused
            ? string.Empty
            : new string('•', Math.Min(keyLength, fieldRoom));
        string caret = focused ? "▏" : string.Empty;
        string body = keyLength == 0 && !focused ? "Paste your key…" : bullets + caret;
        string text = PanelChrome.FitOverlayText(prefix + body, width);
        CellStyle style = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
        card.TextAt(text, style, x, y, truncate: false);
        if (state.IsKeyEntryState)
        {
            card.Hit(x, y, width, 1, new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.KeyField));
        }
    }

    private static void PaintUrlRow(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int y,
        int width)
    {
        int cursor = x;
        cursor = PaintButton(card, cursor, y, "↗ Open key page",
            props.State.Focus == ProviderAuthFocusTarget.OpenKeyPage,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.OpenKeyPage));
        cursor = PaintButton(card, cursor, y, "copy URL",
            props.State.Focus == ProviderAuthFocusTarget.CopyUrl,
            new ProviderAuthOverlayAction(ProviderAuthOverlayActionKind.CopyUrl));
        if (props.ShowHints && cursor < x + width)
        {
            card.TextAt(
                PanelChrome.FitOverlayText("Tab → action", x + width - cursor),
                MutedStyle,
                cursor,
                y,
                truncate: false);
        }
    }

    private static int PaintButton(
        CellCard<ProviderAuthOverlayAction> card,
        int cursor,
        int y,
        string label,
        bool focused,
        ProviderAuthOverlayAction action)
    {
        string text = $"[ {label} ]";
        int width = UnicodeWidth.Width(text);
        CellStyle style = focused ? PanelChrome.FocusRingStyle : new CellStyle(ChatPalette.Accent);
        card.TextAt(text, style, cursor, y, truncate: false);
        card.Hit(cursor, y, width, 1, action);
        return cursor + width + 1;
    }

    private static void PaintLineIf(
        CellCard<ProviderAuthOverlayAction> card,
        int x,
        int y,
        int contentBottom,
        int width,
        string text,
        CellStyle style)
    {
        if (y > contentBottom || width <= 0)
        {
            return;
        }

        card.TextAt(PanelChrome.FitOverlayText(text, width), style, x, y, truncate: false);
    }

    private static void PaintFooter(
        CellCard<ProviderAuthOverlayAction> card,
        in ProviderAuthOverlayProps props,
        int x,
        int contentBottom,
        int width,
        string hints)
    {
        if (!props.ShowHints || contentBottom < 0 || width <= 0)
        {
            return;
        }

        card.TextAt(
            PanelChrome.FitOverlayText(hints, width),
            MutedStyle,
            x,
            contentBottom,
            truncate: false);
    }

    internal static string StatusLabel(ProviderAuthStatus status) => status switch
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
