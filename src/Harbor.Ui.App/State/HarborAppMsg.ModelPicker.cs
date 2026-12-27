using Harbor.Ui.App.ModelPicker;

namespace Harbor.Ui.App.State;

/// <summary>
///     Model-picker slice of the message union (ADR-088 S3). The message wraps a
///     <see cref="ModelPickerMsg" /> folded by <see cref="ModelPickerReducer" />
///     into <see cref="HarborUiState.ModelPicker" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one renderer-neutral model-picker message into the shared store.</summary>
    /// <param name="Message">The model-picker message.</param>
    public sealed record ModelPicker(ModelPickerMsg Message) : HarborAppMsg;
}
