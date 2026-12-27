using Harbor.Abstractions.Models;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>
///     Projects one core catalogue <see cref="ModelInfo" /> row into the picker's
///     renderer-neutral display row. Implemented in the composition root over
///     the core price/context projection so the app layer never computes prices.
/// </summary>
public interface IModelPickerCatalogProjector
{
    /// <summary>Project one catalogue row into a picker model row.</summary>
    /// <param name="model">Core catalogue row.</param>
    /// <param name="isLocalProvider">True when the owning provider is local/key-less.</param>
    ModelPickerModel Project(ModelInfo model, bool isLocalProvider);
}

/// <summary>
///     Host capabilities the renderer-neutral model picker controller needs:
///     busy check, provider metadata, opening preparation, selection application
///     and diagnostics. Implemented by the TUI/CLI adapter; app state never
///     reaches an agent, session store or config store directly.
/// </summary>
public interface IModelPickerHostPort
{
    /// <summary>True while an agent turn is running and opening must wait.</summary>
    bool IsAgentRunning { get; }

    /// <summary>Provider id of the active session model.</summary>
    string CurrentProviderId { get; }

    /// <summary>Model id of the active session model.</summary>
    string CurrentModelId { get; }

    /// <summary>Build provider rail metadata (presets + registered providers + key state).</summary>
    Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct);

    /// <summary>Hide competing overlays before the picker opens.</summary>
    void PrepareForOpen();

    /// <summary>Apply the selected model to config, session, sidebar and agent.</summary>
    Task ApplySelectionAsync(ModelPickerModel model, CancellationToken ct);

    /// <summary>Append one system/status line to the host transcript.</summary>
    void AppendSystemLine(string line);

    /// <summary>Request the host to repaint.</summary>
    void WakeUp();

    /// <summary>Report a failed selection application task.</summary>
    void ReportSelectionFailure(Exception error);

    /// <summary>Report a failed catalogue load task.</summary>
    void ReportLoadFailure(Exception error);
}
