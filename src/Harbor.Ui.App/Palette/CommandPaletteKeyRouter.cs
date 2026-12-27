using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Palette;

internal readonly record struct CommandPaletteKeyResult(bool Handled, CommandPaletteMsg? Message)
{
    internal static readonly CommandPaletteKeyResult NotHandled = new(false, null);
}

/// <summary>
///     Renderer-neutral key routing for the command palette. The CellForge view
///     forwards keys here through <see cref="CommandPaletteController" /> and only
///     paints the resulting state.
/// </summary>
internal static class CommandPaletteKeyRouter
{
    internal static CommandPaletteKeyResult Route(CommandPaletteUiState state, in KeyEvent key)
    {
        if (!state.Visible || key.EventType == KeyEventType.Release)
        {
            return CommandPaletteKeyResult.NotHandled;
        }

        if (key.Modifiers == KeyModifiers.None)
        {
            switch (key.Key)
            {
                case KeyCode.Escape:
                    return new CommandPaletteKeyResult(true, new CommandPaletteMsg.Back());
                case KeyCode.Enter:
                    return new CommandPaletteKeyResult(true, new CommandPaletteMsg.Commit());
                case KeyCode.Up:
                {
                    bool handled = state.SelectableCount > 0 || state.Query.Length > 0;
                    return handled
                        ? new CommandPaletteKeyResult(true, new CommandPaletteMsg.MoveSelection(true))
                        : CommandPaletteKeyResult.NotHandled;
                }

                case KeyCode.Down:
                {
                    bool handled = state.SelectableCount > 0 || state.Query.Length > 0;
                    return handled
                        ? new CommandPaletteKeyResult(true, new CommandPaletteMsg.MoveSelection(false))
                        : CommandPaletteKeyResult.NotHandled;
                }

                case KeyCode.PageUp:
                {
                    bool handled = state.SelectableCount > 0;
                    return handled
                        ? new CommandPaletteKeyResult(true, new CommandPaletteMsg.MovePage(true))
                        : CommandPaletteKeyResult.NotHandled;
                }

                case KeyCode.PageDown:
                {
                    bool handled = state.SelectableCount > 0;
                    return handled
                        ? new CommandPaletteKeyResult(true, new CommandPaletteMsg.MovePage(false))
                        : CommandPaletteKeyResult.NotHandled;
                }

                case KeyCode.Backspace:
                    return new CommandPaletteKeyResult(true, new CommandPaletteMsg.Backspace());
            }
        }

        if (key.Key == KeyCode.Char && key.Modifiers.AcceptsTypedChar())
        {
            return new CommandPaletteKeyResult(true, new CommandPaletteMsg.AppendTyped(key.Character.ToString()));
        }

        return CommandPaletteKeyResult.NotHandled;
    }
}
