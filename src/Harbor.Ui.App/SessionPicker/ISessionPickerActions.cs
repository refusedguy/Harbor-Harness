namespace Harbor.Ui.App.SessionPicker;

/// <summary>
///     Semantic actions the sessions picker state forwards to its host
///     controller. The CellForge overlay never supplies callbacks; it forwards
///     keys to <see cref="SessionPickerUiState" /> and paints its state.
/// </summary>
public interface ISessionPickerActions
{
    /// <summary>Switches to the chosen session.</summary>
    void Open(SessionPickerEntry entry);

    /// <summary>Persists an inline rename.</summary>
    void Rename(SessionPickerEntry entry, string title);

    /// <summary>Deletes a confirmed non-current session.</summary>
    void Delete(SessionPickerEntry entry);

    /// <summary>Creates a new session from the picker.</summary>
    void New();

    /// <summary>Retries loading the session list after an error.</summary>
    void Retry();

    /// <summary>Persists a pin toggle.</summary>
    void Pin(SessionPickerEntry entry);

    /// <summary>Lazy-loads preview metadata for one entry.</summary>
    void PreviewRequested(SessionPickerEntry entry);
}
