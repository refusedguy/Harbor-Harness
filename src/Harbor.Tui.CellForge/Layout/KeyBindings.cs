using System.Text;

namespace Harbor.Tui.CellForge.Layout;

/// <summary>One gesture-to-semantic-action binding with optional hint metadata.</summary>
public readonly record struct KeyBinding<TAction>(
    KeyGesture Gesture,
    TAction Action,
    string KeyLabel,
    string Hint)
    where TAction : struct
{
    public bool HasHint => KeyLabel.Length > 0 && Hint.Length > 0;
}

/// <summary>
/// Typed gesture-to-semantic-action table. Bindings own the widget's key
/// vocabulary; hint rows and buttons derive from the same entries so key help
/// cannot drift from the routed action.
/// </summary>
public sealed class KeyBindings<TAction>
    where TAction : struct
{
    private readonly List<KeyBinding<TAction>> _entries = [];
    private readonly List<(int Position, string Text)> _notes = [];

    public int Count => _entries.Count;

    public IReadOnlyList<KeyBinding<TAction>> Entries => _entries;

    public KeyBindings<TAction> Bind(
        KeyGesture gesture,
        TAction action,
        string keyLabel = "",
        string hint = "")
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (_entries[i].Gesture.Equals(gesture))
            {
                _entries.RemoveAt(i);
                break;
            }
        }

        _entries.Add(new KeyBinding<TAction>(gesture, action, keyLabel ?? string.Empty, hint ?? string.Empty));
        return this;
    }

    /// <summary>Appends a non-key hint segment (e.g. "type for custom") to the hint row.</summary>
    public KeyBindings<TAction> Hint(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            _notes.Add((_entries.Count, text));
        }

        return this;
    }

    public bool TryMatch(KeyEvent key, out TAction action)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (_entries[i].Gesture.Matches(key))
            {
                action = _entries[i].Action;
                return true;
            }
        }

        action = default;
        return false;
    }

    /// <summary>Press/repeat gate plus exact Modifiers/rune match.</summary>
    public bool TryRoute(in KeyEvent key, out TAction action)
    {
        if (key.EventType is not (KeyEventType.Press or KeyEventType.Repeat))
        {
            action = default;
            return false;
        }

        return TryMatch(key, out action);
    }

    public CellButton<TAction>[] HintButtons()
    {
        var buttons = new List<CellButton<TAction>>();
        for (int i = 0; i < _entries.Count; i++)
        {
            KeyBinding<TAction> entry = _entries[i];
            if (entry.HasHint)
            {
                buttons.Add(new CellButton<TAction>(entry.KeyLabel, entry.Hint, entry.Action));
            }
        }

        return [.. buttons];
    }

    public string HintLine(string separator = "   ")
    {
        var sb = new StringBuilder();
        for (int i = 0; i <= _entries.Count; i++)
        {
            for (int n = 0; n < _notes.Count; n++)
            {
                if (_notes[n].Position != i)
                {
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append(separator);
                }

                sb.Append(_notes[n].Text);
            }

            if (i == _entries.Count)
            {
                break;
            }

            KeyBinding<TAction> entry = _entries[i];
            if (!entry.HasHint)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(separator);
            }

            sb.Append('[').Append(entry.KeyLabel).Append("] ").Append(entry.Hint);
        }

        return sb.ToString();
    }
}
