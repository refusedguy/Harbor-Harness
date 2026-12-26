namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Host capability behind the <c>/settings</c> surface.</summary>
internal interface ISettingsOverlayHost
{
    /// <summary>Opens the settings window (hides any palette first).</summary>
    void OpenSettings();

    /// <summary>Toggles the settings window open or closed.</summary>
    void ToggleSettings();
}

/// <summary>Host capability behind the unified model picker (<c>/model</c>, Ctrl+M).</summary>
internal interface IModelPickerHost
{
    /// <summary>Loads the catalogue and opens the model picker in the global view.</summary>
    Task OpenModelPickerAsync(CancellationToken ct);
}

/// <summary>Host capability behind the grouped session picker.</summary>
internal interface ISessionPickerHost
{
    /// <summary>Id of the session currently open in this host.</summary>
    string CurrentSessionId { get; }

    /// <summary>
    ///     Loads sessions and opens the grouped picker overlay. Returns false
    ///     when this host has no picker and the caller should fall back to the
    ///     palette list.
    /// </summary>
    Task<bool> TryOpenSessionPickerAsync(CancellationToken ct);
}
