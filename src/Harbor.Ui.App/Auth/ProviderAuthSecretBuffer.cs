using System.Text;

namespace Harbor.Ui.App.Auth;

/// <summary>
///     Host-owned raw-key buffer for provider auth and onboarding (ADR-088 S5).
///     The buffer is intentionally outside <see cref="Harbor.Ui.App.State.HarborUiState" />:
///     only its length/mask/fingerprint are mirrored into state, and it clears
///     on cancel, close, replace and successful completion.
/// </summary>
public sealed class ProviderAuthSecretBuffer
{
    private string _buffer = string.Empty;

    /// <summary>Number of characters currently buffered (safe to expose to state).</summary>
    public int Length => _buffer.Length;

    /// <summary>True when no key characters are buffered.</summary>
    public bool IsEmpty => _buffer.Length == 0;

    /// <summary>Masked display value; never reveals buffered characters.</summary>
    public string Mask => new('•', _buffer.Length);

    /// <summary>Non-secret length/last-four fingerprint of the buffered value.</summary>
    public ProviderKeyFingerprint Fingerprint() => ProviderKeyFingerprint.FromKey(_buffer);

    /// <summary>Trimmed copy for the daemon-bound save request only (assembly-internal).</summary>
    internal string Trimmed() => _buffer.Trim();

    /// <summary>Append one decoded character.</summary>
    public void Append(Rune rune) => _buffer += rune.ToString();

    /// <summary>Append sanitized paste text; returns the number of characters appended.</summary>
    public int AppendSanitized(string text)
    {
        string sanitized = ProviderAuthReducer.SanitizePaste(text);
        if (sanitized.Length == 0)
        {
            return 0;
        }

        _buffer += sanitized;
        return sanitized.Length;
    }

    /// <summary>Remove the last character; false when already empty.</summary>
    public bool RemoveLast()
    {
        if (_buffer.Length == 0)
        {
            return false;
        }

        _buffer = _buffer[..^1];
        return true;
    }

    /// <summary>Trim surrounding whitespace in place and return the resulting length.</summary>
    internal int Trim()
    {
        _buffer = _buffer.Trim();
        return _buffer.Length;
    }

    /// <summary>Wipe the buffered key.</summary>
    public void Clear() => _buffer = string.Empty;

    /// <summary>Masked display form; never prints buffered characters.</summary>
    public override string ToString() => Mask;
}
