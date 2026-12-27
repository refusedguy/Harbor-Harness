using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.ModelPicker;

internal enum ModelPickerKeyAction : byte
{
    None,
    Commit,
    Dismiss,
    Retry,
}

internal readonly record struct ModelPickerKeyResult(
    bool Handled,
    ModelPickerMsg? Message,
    ModelPickerKeyAction Action)
{
    internal static readonly ModelPickerKeyResult NotHandled = new(false, null, ModelPickerKeyAction.None);
    internal static readonly ModelPickerKeyResult HandledResult = new(true, null, ModelPickerKeyAction.None);
}

/// <summary>
///     Renderer-neutral key routing for the unified model picker. The CellForge
///     overlay forwards keys here through <see cref="ModelPickerController" />
///     and paints the resulting state.
/// </summary>
internal static class ModelPickerKeyRouter
{
    internal static ModelPickerKeyResult Route(ModelPickerUiState state, in KeyEvent key)
    {
        if (!state.IsOpen || key.EventType == KeyEventType.Release)
        {
            return ModelPickerKeyResult.NotHandled;
        }

        if (state.Phase == ModelPickerPhase.Loading)
        {
            return key.Key == KeyCode.Escape
                ? new ModelPickerKeyResult(true, null, ModelPickerKeyAction.Dismiss)
                : ModelPickerKeyResult.HandledResult;
        }

        if (state.Phase == ModelPickerPhase.Error)
        {
            if (key.Key == KeyCode.Escape)
            {
                return new ModelPickerKeyResult(true, null, ModelPickerKeyAction.Dismiss);
            }

            if (key.Key == KeyCode.Enter
                || (key.Key == KeyCode.Char && key.Character.Value == 'R'))
            {
                return new ModelPickerKeyResult(true, null, ModelPickerKeyAction.Retry);
            }

            return ModelPickerKeyResult.HandledResult;
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return ModelPickerKeyResult.NotHandled;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (state.Query.Length > 0)
                {
                    return new ModelPickerKeyResult(true, new ModelPickerMsg.ClearQuery(), ModelPickerKeyAction.None);
                }

                if (state.FreeOnly)
                {
                    return new ModelPickerKeyResult(true, new ModelPickerMsg.ClearFreeOnly(), ModelPickerKeyAction.None);
                }

                if (state.Scope != ModelPickerScope.All)
                {
                    return new ModelPickerKeyResult(true, new ModelPickerMsg.SelectRailAt(0), ModelPickerKeyAction.None);
                }

                return new ModelPickerKeyResult(true, null, ModelPickerKeyAction.Dismiss);

            case KeyCode.Enter:
                return new ModelPickerKeyResult(true, null, ModelPickerKeyAction.Commit);

            case KeyCode.Up:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveSelection(-1), ModelPickerKeyAction.None);

            case KeyCode.Down:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveSelection(1), ModelPickerKeyAction.None);

            case KeyCode.PageUp:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveSelectionPage(-1), ModelPickerKeyAction.None);

            case KeyCode.PageDown:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveSelectionPage(1), ModelPickerKeyAction.None);

            case KeyCode.Home:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveSelectionTo(0), ModelPickerKeyAction.None);

            case KeyCode.End:
                return new ModelPickerKeyResult(
                    true,
                    new ModelPickerMsg.MoveSelectionTo(state.VisibleCount - 1),
                    ModelPickerKeyAction.None);

            case KeyCode.Left:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveRail(-1), ModelPickerKeyAction.None);

            case KeyCode.Right:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.MoveRail(1), ModelPickerKeyAction.None);

            case KeyCode.Backspace:
                return new ModelPickerKeyResult(true, new ModelPickerMsg.BackspaceQuery(), ModelPickerKeyAction.None);

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                if (key.Character.Value == 'F')
                {
                    return new ModelPickerKeyResult(true, new ModelPickerMsg.ToggleFreeOnly(), ModelPickerKeyAction.None);
                }

                if (key.Character.Value < ' ')
                {
                    return ModelPickerKeyResult.NotHandled;
                }

                return new ModelPickerKeyResult(
                    true,
                    new ModelPickerMsg.AppendQuery(key.Character.ToString()),
                    ModelPickerKeyAction.None);

            default:
                return ModelPickerKeyResult.NotHandled;
        }
    }
}
