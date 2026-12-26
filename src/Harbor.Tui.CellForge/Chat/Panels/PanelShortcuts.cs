using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>One parsed panel shortcut chord (modifiers plus a char or named key).</summary>
public readonly record struct PanelKeyChord(KeyModifierSet Mods, UiKeyCode Code, char Character)
{
    /// <summary>True when the mapped key press carries exactly this chord.</summary>
    public bool Matches(UiKey key)
    {
        KeyModifierSet mods = key.Mods & (KeyModifierSet.Ctrl | KeyModifierSet.Alt | KeyModifierSet.Shift);
        if (mods != Mods)
        {
            return false;
        }

        if (Code == UiKeyCode.Char)
        {
            if (key.Code != UiKeyCode.Char || key.Character is not { } c)
            {
                return false;
            }

            return char.IsLetter(Character)
                ? char.ToUpperInvariant(c) == char.ToUpperInvariant(Character)
                : c == Character;
        }

        return key.Code == Code;
    }
}

/// <summary>
///     Stable per-panel shortcut defaults plus chord parsing and conflict rules.
///     Defaults are keyed by panel id, never by registration order.
/// </summary>
public static class PanelShortcuts
{
    private static readonly IReadOnlyDictionary<string, string> DefaultByPanelId =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["help"] = "Alt+1",
            ["todo-list"] = "Alt+2",
            ["diff-preview"] = "Alt+3",
            ["file-tree"] = "Alt+4",
            ["token-breakdown"] = "Alt+5",
            ["diagnostics"] = "Alt+6",
            ["logs"] = "Alt+7",
            ["session-sidebar"] = "Alt+8",
            ["subagents"] = "Alt+9",
            ["tools"] = "Alt+T",
            ["terminal"] = "Ctrl+`",
        };

    private readonly record struct NamedKey(UiKeyCode Code, char Character, string Canonical);

    private static readonly IReadOnlyDictionary<string, NamedKey> NamedKeys =
        new Dictionary<string, NamedKey>(StringComparer.OrdinalIgnoreCase)
        {
            ["up"] = new(UiKeyCode.Up, '\0', "Up"),
            ["down"] = new(UiKeyCode.Down, '\0', "Down"),
            ["left"] = new(UiKeyCode.Left, '\0', "Left"),
            ["right"] = new(UiKeyCode.Right, '\0', "Right"),
            ["pageup"] = new(UiKeyCode.PageUp, '\0', "PageUp"),
            ["pgup"] = new(UiKeyCode.PageUp, '\0', "PageUp"),
            ["pagedown"] = new(UiKeyCode.PageDown, '\0', "PageDown"),
            ["pgdn"] = new(UiKeyCode.PageDown, '\0', "PageDown"),
            ["home"] = new(UiKeyCode.Home, '\0', "Home"),
            ["end"] = new(UiKeyCode.End, '\0', "End"),
            ["enter"] = new(UiKeyCode.Enter, '\0', "Enter"),
            ["return"] = new(UiKeyCode.Enter, '\0', "Enter"),
            ["esc"] = new(UiKeyCode.Escape, '\0', "Esc"),
            ["escape"] = new(UiKeyCode.Escape, '\0', "Esc"),
            ["tab"] = new(UiKeyCode.Tab, '\0', "Tab"),
            ["backspace"] = new(UiKeyCode.Backspace, '\0', "Backspace"),
            ["bs"] = new(UiKeyCode.Backspace, '\0', "Backspace"),
            ["space"] = new(UiKeyCode.Char, ' ', "Space"),
            ["backtick"] = new(UiKeyCode.Char, '`', "`"),
            ["grave"] = new(UiKeyCode.Char, '`', "`"),
            ["f1"] = new(UiKeyCode.F1, '\0', "F1"),
            ["f2"] = new(UiKeyCode.F2, '\0', "F2"),
            ["f3"] = new(UiKeyCode.F3, '\0', "F3"),
            ["f4"] = new(UiKeyCode.F4, '\0', "F4"),
            ["f5"] = new(UiKeyCode.F5, '\0', "F5"),
            ["f6"] = new(UiKeyCode.F6, '\0', "F6"),
            ["f7"] = new(UiKeyCode.F7, '\0', "F7"),
            ["f8"] = new(UiKeyCode.F8, '\0', "F8"),
            ["f9"] = new(UiKeyCode.F9, '\0', "F9"),
            ["f10"] = new(UiKeyCode.F10, '\0', "F10"),
            ["f11"] = new(UiKeyCode.F11, '\0', "F11"),
            ["f12"] = new(UiKeyCode.F12, '\0', "F12"),
        };

    private static readonly IReadOnlyDictionary<string, string> ReservedByChord = BuildReserved();

    private static Dictionary<string, string> BuildReserved()
    {
        var reserved = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Ctrl+P"] = "the command palette",
            ["Ctrl+O"] = "the command palette",
            ["Ctrl+B"] = "the left sidebar",
            ["Ctrl+Shift+B"] = "the right context sidebar",
            ["Ctrl+N"] = "new session",
            ["Ctrl+S"] = "the sessions picker",
            ["Ctrl+M"] = "the model picker",
            ["Ctrl+,"] = "settings",
            ["Ctrl+Shift+D"] = "the panel toggle",
            ["Ctrl+C"] = "abort/quit",
            ["Ctrl+L"] = "clear transcript",
            ["Ctrl+E"] = "the external editor",
            ["Ctrl+W"] = "closing a tab",
            ["Ctrl+T"] = "opening a tab",
            ["Ctrl+Shift+T"] = "reopening a tab",
            ["Ctrl+Tab"] = "tab/panel cycling",
            ["Ctrl+Shift+Tab"] = "previous tab",
            ["Ctrl+J"] = "the jump palette",
            ["Ctrl+Alt+K"] = "which-key",
            ["Ctrl+R"] = "input history",
            ["Alt+Left"] = "moving a tab left",
            ["Alt+Right"] = "moving a tab right",
            ["Alt+Up"] = "the previous unread tab",
            ["Alt+Down"] = "the next unread tab",
        };
        for (char digit = '1'; digit <= '9'; digit++)
        {
            reserved["Ctrl+" + digit] = "tab quick slots";
        }

        return reserved;
    }

    /// <summary>Default shortcut for a builtin panel id, or empty when none is assigned.</summary>
    public static string DefaultFor(string? panelId) =>
        panelId is not null && DefaultByPanelId.TryGetValue(panelId, out string? chord) ? chord : string.Empty;

    /// <summary>All builtin default shortcuts keyed by panel id.</summary>
    public static IReadOnlyDictionary<string, string> Defaults => DefaultByPanelId;

    /// <summary>Reason a chord is reserved by the shell, or empty when the chord is free.</summary>
    public static string ReservedReason(string? normalizedChord) =>
        normalizedChord is not null && ReservedByChord.TryGetValue(normalizedChord, out string? reason)
            ? reason
            : string.Empty;

    /// <summary>Normalizes a persisted chord string; rejects malformed input.</summary>
    public static bool TryNormalize(string? raw, out string normalized) =>
        TryParseCore(raw, out normalized, out _);

    /// <summary>Parses a chord string into modifiers and a key for runtime matching.</summary>
    public static bool TryParse(string? raw, out PanelKeyChord chord) =>
        TryParseCore(raw, out _, out chord);

    /// <summary>Formats a captured key event as a canonical chord string.</summary>
    public static bool TryFormatKeyEvent(KeyEvent key, out string normalized)
    {
        normalized = string.Empty;
        KeyModifierSet mods = KeyModifierSet.None;
        if ((key.Modifiers & KeyModifiers.Ctrl) != 0)
        {
            mods |= KeyModifierSet.Ctrl;
        }

        if ((key.Modifiers & KeyModifiers.Alt) != 0)
        {
            mods |= KeyModifierSet.Alt;
        }

        if ((key.Modifiers & KeyModifiers.Shift) != 0)
        {
            mods |= KeyModifierSet.Shift;
        }

        if ((mods & (KeyModifierSet.Ctrl | KeyModifierSet.Alt)) == 0)
        {
            return false;
        }

        if (key.Key == KeyCode.Char)
        {
            int value = key.Character.Value;
            if (value is < 0x20 or 0x7f or > 0xFFFF)
            {
                return false;
            }

            char c = (char)value;
            if (char.IsControl(c))
            {
                return false;
            }

            normalized = Compose(mods, CharToken(c));
            return true;
        }

        if (!TryNamedToken(key.Key, out string token))
        {
            return false;
        }

        normalized = Compose(mods, token);
        return true;
    }

    private static bool TryParseCore(string? raw, out string normalized, out PanelKeyChord chord)
    {
        normalized = string.Empty;
        chord = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string[] parts = raw.Trim().Split('+');
        if (parts.Length < 2)
        {
            return false;
        }

        KeyModifierSet mods = KeyModifierSet.None;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string token = parts[i].Trim().ToLowerInvariant();
            KeyModifierSet bit = token switch
            {
                "ctrl" or "control" => KeyModifierSet.Ctrl,
                "alt" or "option" => KeyModifierSet.Alt,
                "shift" => KeyModifierSet.Shift,
                _ => KeyModifierSet.None,
            };
            if (bit == KeyModifierSet.None || mods.HasFlag(bit))
            {
                return false;
            }

            mods |= bit;
        }

        if ((mods & (KeyModifierSet.Ctrl | KeyModifierSet.Alt)) == 0)
        {
            return false;
        }

        string keyToken = parts[^1].Trim();
        if (keyToken.Length == 0 || keyToken == "+")
        {
            return false;
        }

        UiKeyCode code;
        char character;
        string canonicalKey;
        if (keyToken.Length == 1)
        {
            char c = keyToken[0];
            if (c == ' ' || char.IsControl(c))
            {
                return false;
            }

            code = UiKeyCode.Char;
            character = char.IsLetter(c) ? char.ToUpperInvariant(c) : c;
            canonicalKey = CharToken(c);
        }
        else if (!TryParseNamed(keyToken, out code, out character, out canonicalKey))
        {
            return false;
        }

        normalized = Compose(mods, canonicalKey);
        chord = new PanelKeyChord(mods, code, character);
        return true;
    }

    private static string Compose(KeyModifierSet mods, string keyToken)
    {
        var parts = new List<string>(4);
        if (mods.HasFlag(KeyModifierSet.Ctrl))
        {
            parts.Add("Ctrl");
        }

        if (mods.HasFlag(KeyModifierSet.Alt))
        {
            parts.Add("Alt");
        }

        if (mods.HasFlag(KeyModifierSet.Shift))
        {
            parts.Add("Shift");
        }

        parts.Add(keyToken);
        return string.Join("+", parts);
    }

    private static string CharToken(char c)
    {
        if (c == ' ')
        {
            return "Space";
        }

        return char.IsLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString();
    }

    private static bool TryParseNamed(
        string token,
        out UiKeyCode code,
        out char character,
        out string canonical)
    {
        if (!NamedKeys.TryGetValue(token.Trim(), out NamedKey key))
        {
            code = UiKeyCode.None;
            character = '\0';
            canonical = string.Empty;
            return false;
        }

        code = key.Code;
        character = key.Character;
        canonical = key.Canonical;
        return true;
    }

    private static bool TryNamedToken(KeyCode key, out string token)
    {
        token = key switch
        {
            KeyCode.Enter => "Enter",
            KeyCode.Tab => "Tab",
            KeyCode.Backspace => "Backspace",
            KeyCode.Escape => "Esc",
            KeyCode.Up => "Up",
            KeyCode.Down => "Down",
            KeyCode.Left => "Left",
            KeyCode.Right => "Right",
            KeyCode.Home => "Home",
            KeyCode.End => "End",
            KeyCode.PageUp => "PageUp",
            KeyCode.PageDown => "PageDown",
            KeyCode.F1 => "F1",
            KeyCode.F2 => "F2",
            KeyCode.F3 => "F3",
            KeyCode.F4 => "F4",
            KeyCode.F5 => "F5",
            KeyCode.F6 => "F6",
            KeyCode.F7 => "F7",
            KeyCode.F8 => "F8",
            KeyCode.F9 => "F9",
            KeyCode.F10 => "F10",
            KeyCode.F11 => "F11",
            KeyCode.F12 => "F12",
            _ => string.Empty,
        };
        return token.Length > 0;
    }
}
