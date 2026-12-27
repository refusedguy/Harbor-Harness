using System.Collections.Immutable;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>Renderer-neutral messages folded into <see cref="ModelPickerUiState" />.</summary>
public abstract record ModelPickerMsg
{
    /// <summary>Open the picker in the loading phase while the catalogue is fetched.</summary>
    /// <param name="Providers">Provider rail entries known before the catalogue arrives.</param>
    /// <param name="CurrentProviderId">Currently active provider id.</param>
    /// <param name="CurrentModelId">Currently active model id.</param>
    public sealed record ShowLoading(
        ImmutableArray<ModelPickerProviderInfo> Providers,
        string CurrentProviderId = "",
        string CurrentModelId = "") : ModelPickerMsg;

    /// <summary>Open the picker over a loaded catalogue.</summary>
    /// <param name="Models">Loaded model rows.</param>
    /// <param name="Providers">Provider rail entries.</param>
    /// <param name="CurrentProviderId">Currently active provider id.</param>
    /// <param name="CurrentModelId">Currently active model id.</param>
    public sealed record Show(
        ImmutableArray<ModelPickerModel> Models,
        ImmutableArray<ModelPickerProviderInfo> Providers,
        string CurrentProviderId = "",
        string CurrentModelId = "") : ModelPickerMsg;

    /// <summary>Open the picker with a catalogue request error.</summary>
    /// <param name="Error">Failure text shown in the empty state.</param>
    /// <param name="Providers">Provider rail entries.</param>
    /// <param name="CurrentProviderId">Currently active provider id.</param>
    /// <param name="CurrentModelId">Currently active model id.</param>
    public sealed record ShowError(
        string Error,
        ImmutableArray<ModelPickerProviderInfo> Providers,
        string CurrentProviderId = "",
        string CurrentModelId = "") : ModelPickerMsg;

    /// <summary>Close the picker without selecting.</summary>
    public sealed record Close : ModelPickerMsg;

    /// <summary>Move the current-model marker.</summary>
    /// <param name="ProviderId">Current provider id.</param>
    /// <param name="ModelId">Current model id.</param>
    public sealed record SetCurrentModel(string ProviderId, string ModelId) : ModelPickerMsg;

    /// <summary>Replace the favorite provider set.</summary>
    /// <param name="ProviderIds">Favorite provider ids.</param>
    public sealed record SetFavoriteProviders(ImmutableArray<string> ProviderIds) : ModelPickerMsg;

    /// <summary>Move the provider rail selection by <paramref name="Delta" /> (wraps).</summary>
    /// <param name="Delta">Signed rail delta.</param>
    public sealed record MoveRail(int Delta) : ModelPickerMsg;

    /// <summary>Select the rail entry at <paramref name="Index" />.</summary>
    /// <param name="Index">Zero-based rail index.</param>
    public sealed record SelectRailAt(int Index) : ModelPickerMsg;

    /// <summary>Move the model selection by <paramref name="Delta" />.</summary>
    /// <param name="Delta">Signed selection delta.</param>
    public sealed record MoveSelection(int Delta) : ModelPickerMsg;

    /// <summary>Move the model selection by one page in <paramref name="Direction" />.</summary>
    /// <param name="Direction">Negative page-up, non-negative page-down.</param>
    public sealed record MoveSelectionPage(int Direction) : ModelPickerMsg;

    /// <summary>Move the model selection to <paramref name="Index" /> (clamped).</summary>
    /// <param name="Index">Target row index.</param>
    public sealed record MoveSelectionTo(int Index) : ModelPickerMsg;

    /// <summary>Toggle the free-only filter.</summary>
    public sealed record ToggleFreeOnly : ModelPickerMsg;

    /// <summary>Clear the free-only filter when set.</summary>
    public sealed record ClearFreeOnly : ModelPickerMsg;

    /// <summary>Append text to the search query.</summary>
    /// <param name="Text">Text to append.</param>
    public sealed record AppendQuery(string Text) : ModelPickerMsg;

    /// <summary>Remove the last query character.</summary>
    public sealed record BackspaceQuery : ModelPickerMsg;

    /// <summary>Clear the search query when non-empty.</summary>
    public sealed record ClearQuery : ModelPickerMsg;

    /// <summary>Record the list viewport height reported by the renderer.</summary>
    /// <param name="Rows">Visible table rows.</param>
    public sealed record SetViewportRows(int Rows) : ModelPickerMsg;

    /// <summary>Clamp the list scroll offset so the selection stays visible.</summary>
    public sealed record EnsureVisible : ModelPickerMsg;

    /// <summary>Clamp the rail scroll offset so the active rail item stays visible.</summary>
    /// <param name="Rows">Visible rail rows.</param>
    public sealed record EnsureRailVisible(int Rows) : ModelPickerMsg;

    /// <summary>Commit the selected row, remember its provider as recent, and close.</summary>
    /// <param name="VisibleRowIndex">Optional explicit row index (mouse click).</param>
    public sealed record CommitSelection(int? VisibleRowIndex = null) : ModelPickerMsg;
}
