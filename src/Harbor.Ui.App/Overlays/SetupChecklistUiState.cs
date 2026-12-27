using System.Collections.Immutable;
using Harbor.Ui.App.Projection;

namespace Harbor.Ui.App.Overlays;

/// <summary>
///     Renderer-neutral setup-guide checklist state (ADR-088 S10): visibility
///     and the immutable checklist model. The CellForge overlay only measures,
///     paints and forwards dismiss keys.
/// </summary>
public sealed record SetupChecklistUiState(bool Visible, SetupChecklistModel Model)
{
    /// <summary>Hidden checklist over the empty canonical model.</summary>
    public static readonly SetupChecklistUiState Empty = new(false, SetupChecklistModel.Empty);
}

/// <summary>Messages folded into <see cref="SetupChecklistUiState" />.</summary>
public abstract record SetupChecklistMsg
{
    /// <summary>Show the checklist, optionally publishing a new model first.</summary>
    public sealed record Show(SetupChecklistModel? Model = null) : SetupChecklistMsg;

    /// <summary>Hide the checklist.</summary>
    public sealed record Hide : SetupChecklistMsg;

    /// <summary>Publish a new model snapshot; null resets to the empty checklist.</summary>
    public sealed record SetModel(SetupChecklistModel? Model) : SetupChecklistMsg;
}

/// <summary>Pure setup-checklist transitions.</summary>
public static class SetupChecklistReducer
{
    /// <summary>Fold one setup-checklist message into the immutable state.</summary>
    public static SetupChecklistUiState Reduce(SetupChecklistUiState state, SetupChecklistMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            SetupChecklistMsg.Show show => state with
            {
                Visible = true,
                Model = show.Model ?? state.Model,
            },
            SetupChecklistMsg.Hide => state.Visible ? state with { Visible = false } : state,
            SetupChecklistMsg.SetModel model => state with
            {
                Model = model.Model ?? SetupChecklistModel.Empty,
            },
            _ => state,
        };
    }
}

/// <summary>
///     Renderer-neutral setup-guide state controller (ADR-088 S10): owns the
///     task completion map, first-run auto-open gate, in-place model refresh
///     and dismiss semantics. Detection and provider probing stay in the host;
///     the CellForge overlay paints and forwards keys.
/// </summary>
public sealed class SetupChecklistController
{
    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _completion = BuildInitialCompletion();
    private volatile SetupChecklistUiState _state = SetupChecklistUiState.Empty;
    private bool _gateArmed;

    /// <summary>Current immutable checklist state.</summary>
    public SetupChecklistUiState State => _state;

    /// <summary>True while the checklist owns the screen.</summary>
    public bool Visible => _state.Visible;

    /// <summary>Current checklist model snapshot (never null).</summary>
    public SetupChecklistModel Model => _state.Model;

    /// <summary>True while the first-run auto-open gate is armed.</summary>
    public bool GateArmed
    {
        get
        {
            lock (_gate)
            {
                return _gateArmed;
            }
        }
    }

    /// <summary>Apply one setup-checklist message to the immutable state.</summary>
    public void Dispatch(SetupChecklistMsg message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            SetupChecklistUiState next = SetupChecklistReducer.Reduce(_state, message);
            if (message is SetupChecklistMsg.Hide)
            {
                _gateArmed = false;
            }

            _state = next;
        }
    }

    /// <summary>Show the checklist, optionally publishing a new model first.</summary>
    public void Show(SetupChecklistModel? model = null) => Dispatch(new SetupChecklistMsg.Show(model));

    /// <summary>Hide the checklist and disarm the first-run gate.</summary>
    public void Hide() => Dispatch(new SetupChecklistMsg.Hide());

    /// <summary>Publish a new snapshot; null resets to the empty checklist.</summary>
    public void SetModel(SetupChecklistModel? model) => Dispatch(new SetupChecklistMsg.SetModel(model));

    /// <summary>Arm the first-run auto-open gate.</summary>
    public void ArmGate()
    {
        lock (_gate)
        {
            _gateArmed = true;
        }
    }

    /// <summary>
    ///     Record one task completion. No-op when unchanged. While the gate is
    ///     armed the published model is shown again; otherwise visibility is
    ///     untouched so a dismissed first-run guide never re-traps the user.
    /// </summary>
    /// <returns>True when the completion snapshot changed.</returns>
    public bool SetTask(string taskId, bool done)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return false;
        }

        lock (_gate)
        {
            if (_completion.TryGetValue(taskId, out bool current) && current == done)
            {
                return false;
            }

            _completion[taskId] = done;
            SetupChecklistModel model = SetupChecklistModel.Empty.WithCompletion(_completion);
            SetupChecklistUiState next = SetupChecklistReducer.Reduce(_state, new SetupChecklistMsg.SetModel(model));
            if (_gateArmed)
            {
                next = SetupChecklistReducer.Reduce(next, new SetupChecklistMsg.Show(model));
            }

            _state = next;
            return true;
        }
    }

    /// <summary>Read the completion map snapshot (tests/diagnostics).</summary>
    public ImmutableDictionary<string, bool> CompletionSnapshot()
    {
        lock (_gate)
        {
            var builder = ImmutableDictionary.CreateBuilder<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, bool> pair in _completion)
            {
                builder.Add(pair.Key, pair.Value);
            }

            return builder.ToImmutable();
        }
    }

    private static Dictionary<string, bool> BuildInitialCompletion()
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in SetupTaskIds.All)
        {
            map[id] = false;
        }

        return map;
    }
}
