using System.Collections.Immutable;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Palette;

/// <summary>
///     Renderer-neutral controller for the command palette. Folds every
///     transition into the shared <see cref="HarborUiStore" />, routes keys
///     through <see cref="CommandPaletteKeyRouter" />, builds the slash/palette
///     surfaces from the single <see cref="SlashCommandCatalog" /> metadata table
///     and executes staged commit/input actions through frame handlers or
///     <see cref="ICommandPaletteActionPort" />. The CellForge view paints and
///     forwards keys only.
/// </summary>
public sealed class CommandPaletteController
{
    private readonly HarborUiStore _store;
    private readonly ICommandPaletteActionPort? _actions;
    private readonly Dictionary<string, Func<CommandItem, CancellationToken, Task>> _commitHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<string, CancellationToken, Task>> _inputHandlers = new(StringComparer.Ordinal);
    private int _actionSequence;

    /// <summary>Create a controller over the shared store and optional action adapter.</summary>
    public CommandPaletteController(HarborUiStore store, ICommandPaletteActionPort? actions = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _actions = actions;
    }

    /// <summary>Current palette slice from the shared UI store.</summary>
    public CommandPaletteUiState State => _store.State.CommandPalette;

    /// <summary>True while the palette is shown.</summary>
    public bool IsVisible => State.Visible;

    /// <summary>Fold one semantic palette message into the shared store.</summary>
    public void Dispatch(CommandPaletteMsg message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _ = _store.Dispatch(new HarborAppMsg.CommandPalette(message));
        PruneHandlers();
    }

    /// <summary>Show the palette over a flat item list.</summary>
    public void Show(IReadOnlyList<CommandItem> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        Dispatch(new CommandPaletteMsg.Show([.. commands]));
    }

    /// <summary>Show the fast action launcher over a flat action list.</summary>
    public void ShowLauncher(IReadOnlyList<CommandItem> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        Dispatch(new CommandPaletteMsg.ShowLauncher([.. actions]));
    }

    /// <summary>Show the default action launcher catalog.</summary>
    public void ShowLauncherDefault(bool useNerdFont = false) =>
        ShowLauncher(CommandPaletteCatalog.GetLauncherCatalog(useNerdFont));

    /// <summary>Show the default slash + builtin catalog.</summary>
    public void ShowDefaultCatalog(bool useNerdFont = false) =>
        Show(CommandPaletteCatalog.GetDefaultCatalog(useNerdFont));

    /// <summary>
    ///     Open the root command palette or the compact slash palette projection
    ///     from the single <see cref="SlashCommandCatalog" /> surface metadata.
    /// </summary>
    public void ShowSurface(CommandSurface surface, IReadOnlyList<CommandItem>? panelItems = null)
    {
        bool palette = surface == CommandSurface.Palette;
        IReadOnlyList<CommandItem> items = palette
            ? CommandPaletteCatalog.BuildPaletteSurfaceItems(panelItems)
            : CommandPaletteCatalog.BuildSlashSurfaceItems();
        var aliasBuilder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> pair in CommandPaletteCatalog.BuildSurfaceAliases(surface))
        {
            aliasBuilder[pair.Key] = pair.Value;
        }

        Dispatch(new CommandPaletteMsg.ReplaceAliases(aliasBuilder.ToImmutable()));
        PushFrame(new PaletteFrame(
            "Commands",
            palette ? string.Empty : "slash",
            items,
            PreserveOrder: true,
            Compact: !palette,
            ActionId: CommandPaletteActions.ExecuteItem));
    }

    /// <summary>
    ///     Push one frame. Optional continuations are stored as controller action
    ///     handlers addressed by an opaque action id in palette state; no callback
    ///     is carried in the immutable state or in the renderer view.
    /// </summary>
    public void PushFrame(
        PaletteFrame frame,
        Func<CommandItem, CancellationToken, Task>? onCommitAsync = null,
        Func<string, CancellationToken, Task>? onInputSubmitAsync = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        string actionId = frame.ActionId;
        string inputActionId = frame.InputActionId;
        if (onCommitAsync is not null)
        {
            actionId = NextActionId("menu");
            _commitHandlers[actionId] = onCommitAsync;
        }

        if (onInputSubmitAsync is not null)
        {
            inputActionId = NextActionId("input");
            _inputHandlers[inputActionId] = onInputSubmitAsync;
        }

        CommandPaletteFrame stateFrame = CommandPaletteFrame.From(frame, actionId, inputActionId);
        Dispatch(new CommandPaletteMsg.PushFrame(stateFrame));
    }

    /// <summary>Pop one drill-down frame (hides at root); true when a parent frame remains.</summary>
    public bool PopFrame()
    {
        bool popped = State.FrameDepth > 1;
        Dispatch(new CommandPaletteMsg.PopFrame());
        return popped;
    }

    /// <summary>Escape: pop a drill-down frame or hide at root.</summary>
    public bool Back()
    {
        bool popped = State.FrameDepth > 1;
        Dispatch(new CommandPaletteMsg.Back());
        return popped;
    }

    /// <summary>Hide the palette and drop pending actions.</summary>
    public void Hide() => Dispatch(new CommandPaletteMsg.Hide());

    /// <summary>Replace the active frame's items, keeping query and selected id.</summary>
    public void RefreshItems(IReadOnlyList<CommandItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Dispatch(new CommandPaletteMsg.RefreshItems([.. items]));
    }

    /// <summary>Add or replace one exact-query alias.</summary>
    public void AddAlias(string alias, string canonicalQuery) =>
        Dispatch(new CommandPaletteMsg.AddAlias(alias, canonicalQuery));

    /// <summary>Remove one exact-query alias; false when absent.</summary>
    public bool RemoveAlias(string alias)
    {
        bool present = State.Aliases.ContainsKey(alias);
        if (present)
        {
            Dispatch(new CommandPaletteMsg.RemoveAlias(alias));
        }

        return present;
    }

    /// <summary>Drop every alias.</summary>
    public void ClearAliases() => Dispatch(new CommandPaletteMsg.ClearAliases());

    /// <summary>Record the renderer's visible row height and keep the selection visible.</summary>
    public void SyncViewport(int visibleRows)
    {
        CommandPaletteUiState state = State;
        CommandPaletteUiState next = CommandPaletteReducer.Reduce(state, new CommandPaletteMsg.SyncViewport(visibleRows));
        if (next.ViewportHeight != state.ViewportHeight || next.ScrollOffset != state.ScrollOffset)
        {
            Dispatch(new CommandPaletteMsg.SyncViewport(visibleRows));
        }
    }

    /// <summary>Route one key through the renderer-neutral palette key router.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        CommandPaletteKeyResult result = CommandPaletteKeyRouter.Route(State, key);
        if (!result.Handled)
        {
            return false;
        }

        if (result.Message is not null)
        {
            Dispatch(result.Message);
        }

        return true;
    }

    /// <summary>Stage an item commit for the active frame (Enter/Commit path).</summary>
    public void Commit() => Dispatch(new CommandPaletteMsg.Commit());

    /// <summary>Move the selection up or down; returns whether the move is applicable.</summary>
    public bool MoveSelection(bool up)
    {
        CommandPaletteUiState state = State;
        if (state.SelectableIndices.Length == 0 && state.Query.Length == 0)
        {
            return false;
        }

        Dispatch(new CommandPaletteMsg.MoveSelection(up));
        return true;
    }

    /// <summary>Move the selection by one page; returns false without selectable rows.</summary>
    public bool MovePage(bool up)
    {
        if (State.SelectableIndices.Length == 0)
        {
            return false;
        }

        Dispatch(new CommandPaletteMsg.MovePage(up));
        return true;
    }

    /// <summary>Take and clear the staged item commit, if any.</summary>
    public CommandPaletteCommitRequest? TakePendingCommit()
    {
        CommandPaletteCommitRequest? pending = State.PendingCommit;
        if (pending is not null)
        {
            Dispatch(new CommandPaletteMsg.ClearPendingCommit());
        }

        return pending;
    }

    /// <summary>Take and clear the staged input submit, if any.</summary>
    public CommandPaletteInputRequest? TakePendingInput()
    {
        CommandPaletteInputRequest? pending = State.PendingInput;
        if (pending is not null)
        {
            Dispatch(new CommandPaletteMsg.ClearPendingInput());
        }

        return pending;
    }

    /// <summary>Take and clear the staged item commit or input submit, if any.</summary>
    public CommandPaletteAction? TakePendingAction()
    {
        if (State.PendingCommit is { } commit)
        {
            Dispatch(new CommandPaletteMsg.ClearPendingCommit());
            return new CommandPaletteAction.Commit(commit.ActionId, commit.Item, commit);
        }

        if (State.PendingInput is { } input)
        {
            Dispatch(new CommandPaletteMsg.ClearPendingInput());
            return new CommandPaletteAction.Input(input.ActionId, input.Value);
        }

        return null;
    }

    /// <summary>Execute one staged palette action through its registered handler or host port.</summary>
    public async Task ExecuteAsync(CommandPaletteAction action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        ct.ThrowIfCancellationRequested();
        switch (action)
        {
            case CommandPaletteAction.Commit commit:
                if (_commitHandlers.TryGetValue(commit.ActionId, out var commitHandler))
                {
                    await commitHandler(commit.Item, ct).ConfigureAwait(false);
                }
                else if (_actions is not null)
                {
                    await _actions.ExecuteCommitAsync(commit.ActionId, commit.Item, ct).ConfigureAwait(false);
                }

                if (commit.Request is { } request)
                {
                    Dispatch(new CommandPaletteMsg.NoteCommit(request));
                }

                break;

            case CommandPaletteAction.Input input:
                if (_inputHandlers.TryGetValue(input.ActionId, out var inputHandler))
                {
                    await inputHandler(input.Value, ct).ConfigureAwait(false);
                }
                else if (_actions is not null)
                {
                    await _actions.ExecuteInputAsync(input.ActionId, input.Value, ct).ConfigureAwait(false);
                }

                break;
        }

        PruneHandlers();
    }

    /// <summary>Take and execute the staged action, if any; true when one ran.</summary>
    public async Task<bool> ExecutePendingAsync(CancellationToken ct)
    {
        CommandPaletteAction? action = TakePendingAction();
        if (action is null)
        {
            return false;
        }

        await ExecuteAsync(action, ct).ConfigureAwait(false);
        return true;
    }

    private string NextActionId(string prefix) =>
        prefix + ":" + (++_actionSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void PruneHandlers()
    {
        if (_commitHandlers.Count == 0 && _inputHandlers.Count == 0)
        {
            return;
        }

        CommandPaletteUiState state = State;
        var activeCommit = new HashSet<string>(StringComparer.Ordinal);
        var activeInput = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < state.Frames.Length; i++)
        {
            if (state.Frames[i].ActionId.Length > 0)
            {
                activeCommit.Add(state.Frames[i].ActionId);
            }

            if (state.Frames[i].InputActionId.Length > 0)
            {
                activeInput.Add(state.Frames[i].InputActionId);
            }
        }

        if (_commitHandlers.Count > 0)
        {
            List<string> stale = _commitHandlers.Keys.Where(id => !activeCommit.Contains(id)).ToList();
            for (int i = 0; i < stale.Count; i++)
            {
                _commitHandlers.Remove(stale[i]);
            }
        }

        if (_inputHandlers.Count > 0)
        {
            List<string> stale = _inputHandlers.Keys.Where(id => !activeInput.Contains(id)).ToList();
            for (int i = 0; i < stale.Count; i++)
            {
                _inputHandlers.Remove(stale[i]);
            }
        }
    }
}
