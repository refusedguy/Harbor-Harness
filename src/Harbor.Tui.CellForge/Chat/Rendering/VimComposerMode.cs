using System.Collections.Frozen;
using Harbor.Ui.Framework.Rendering.Input;
// File-level alias: the engine owns KeyContext/KeyGesture (Harbor.Tui.CellForge.Input)
// while KeyEvent/KeyCode stay the shared Rendering types from GlobalUsings.cs.
using EngineInput = Harbor.Tui.CellForge.Input;

namespace Harbor.Tui.CellForge.Rendering;

/// <summary>
/// Vim key router over <see cref="ComposerController" /> (optional power-user
/// mode): Esc leaves insert for NORMAL, i/a/A/I return to insert; normal
/// chords map onto readline primitives owned by the app prompt buffer (h/l/w/b
/// moves, 0/$ line jumps, x delete, j/k history recall via the composer's own
/// Up/Down path). ADR-088 S7 moved the mode flags into
/// <c>ComposerUiState.Vim</c>; this type keeps only TUI key translation.
/// When disabled the layer is pure pass-through.
/// </summary>
public sealed class VimComposerMode
{
    private static readonly FrozenDictionary<string, Func<ComposerController, ComposerAction>> ChordHandlers =
        FrozenDictionary.ToFrozenDictionary(
            new Dictionary<string, Func<ComposerController, ComposerAction>>(StringComparer.Ordinal)
            {
                ["move-left"] = static c => { _ = c.Buffer.MoveLeft(); return c.NotifyEdited(); },
                ["move-right"] = static c => { _ = c.Buffer.MoveRight(); return c.NotifyEdited(); },
                ["move-word-right"] = static c => { _ = c.Buffer.MoveWordRight(); return c.NotifyEdited(); },
                ["move-word-left"] = static c => { _ = c.Buffer.MoveWordLeft(); return c.NotifyEdited(); },
                ["line-start"] = static c => { _ = c.Buffer.MoveToLineStart(); return c.NotifyEdited(); },
                ["line-end"] = static c => { _ = c.Buffer.MoveToLineEnd(); return c.NotifyEdited(); },
                ["delete-forward"] = static c => { _ = c.Buffer.DeleteForward(); return c.NotifyEdited(); },

                // j/k reuse the composer's own Up/Down path: history recall from the
                // first/last line, caret movement inside multi-line drafts.
                ["history-next"] = static c => c.HandleKey(KeyEvent.Simple(KeyCode.Down)),
                ["history-prev"] = static c => c.HandleKey(KeyEvent.Simple(KeyCode.Up)),

                ["insert-end"] = static c =>
                {
                    _ = c.Buffer.MoveToLineEnd();
                    c.SetVimNormalMode(false);
                    return c.NotifyEdited();
                },
                ["insert-start"] = static c =>
                {
                    _ = c.Buffer.MoveToLineStart();
                    c.SetVimNormalMode(false);
                    return c.NotifyEdited();
                },
                ["insert-append"] = static c =>
                {
                    _ = c.Buffer.MoveRight();
                    c.SetVimNormalMode(false);
                    return c.NotifyEdited();
                },
                ["insert"] = static c =>
                {
                    c.SetVimNormalMode(false);
                    return c.NotifyEdited();
                },
            },
            StringComparer.Ordinal);

    private readonly EngineInput.KeyContext vimContext;

    /// <summary>Creates a vim key router in the default (disabled, insert) state.</summary>
    public VimComposerMode()
    {
        vimContext = new EngineInput.KeyContext("composer.vim");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('h'), "move-left");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('l'), "move-right");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('w'), "move-word-right");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('b'), "move-word-left");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('0'), "line-start");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('$'), "line-end");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('x'), "delete-forward");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('j'), "history-next");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('k'), "history-prev");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('A'), "insert-end");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('I'), "insert-start");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('a'), "insert-append");
        vimContext.Bind(EngineInput.KeyGesture.ForChar('i'), "insert");
    }

    /// <summary>Routes one key: normal-mode chords first, everything else reaches the composer.</summary>
    public ComposerAction HandleKey(in KeyEvent key, ComposerController composer)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(composer);

        if (!composer.VimEnabled)
        {
            return composer.HandleKey(key);
        }

        if (composer.VimNormalMode && key.Key == KeyCode.Char && key.Modifiers.IsUnmodified())
        {
            var chord = EngineInput.KeyEvent.Char(key.Character);
            var handled = HandleNormal(chord, composer);
            if (handled != ComposerAction.Ignored)
            {
                return handled;
            }
        }

        var action = composer.HandleKey(key);
        if (key.Key == KeyCode.Escape && composer.VimEnabled)
        {
            composer.SetVimNormalMode(true);
        }

        return action;
    }

    private ComposerAction HandleNormal(EngineInput.KeyEvent key, ComposerController composer)
    {
        if (!vimContext.TryMatch(key, out var hit))
        {
            return ComposerAction.Ignored;
        }

        var actionId = hit.ActionId;
        if (actionId is null || !ChordHandlers.TryGetValue(actionId, out var handler))
        {
            return ComposerAction.Ignored;
        }

        return handler(composer);
    }
}
