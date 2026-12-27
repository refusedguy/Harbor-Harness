using System.Collections.Immutable;
using Harbor.Ui.Framework.Services;

namespace Harbor.Ui.App.Overlays;

/// <summary>
///     Renderer-neutral toast queue state (ADR-088 S10): visible strip,
///     pending backlog and the tick counter driving the shared lifetime. The
///     CellForge <c>ToastOverlay</c> paints this state and forwards semantic
///     adds, dismissals and ticks here.
/// </summary>
public sealed record ToastUiState(
    ImmutableArray<ToastNotification> Active,
    ImmutableArray<ToastNotification> Pending,
    long TickCount)
{
    /// <summary>Maximum toasts visible in the strip at once.</summary>
    public const int MaxVisible = 4;

    /// <summary>Ticks between automatic dismissals of the oldest active toast.</summary>
    public const int DismissAfterTicks = 240;

    /// <summary>Empty queue.</summary>
    public static readonly ToastUiState Empty = new([], [], 0);

    /// <summary>Number of queued toasts (visible plus pending).</summary>
    public int Count => Active.Length + Pending.Length;

    /// <summary>True when the queue holds no toast.</summary>
    public bool IsEmpty => Active.Length == 0 && Pending.Length == 0;

    /// <summary>True when <paramref name="id" /> is among the visible toasts.</summary>
    public bool HasActive(Guid id)
    {
        for (int i = 0; i < Active.Length; i++)
        {
            if (Active[i].Id == id)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Messages folded into <see cref="ToastUiState" />.</summary>
public abstract record ToastMsg
{
    /// <summary>Enqueue a materialised notification.</summary>
    public sealed record Show(ToastNotification Toast) : ToastMsg;

    /// <summary>Dismiss the visible toast with the given id.</summary>
    public sealed record Dismiss(Guid Id) : ToastMsg;

    /// <summary>Drop every visible and pending toast.</summary>
    public sealed record Clear : ToastMsg;

    /// <summary>Advance the lifetime counter by one tick.</summary>
    public sealed record Tick : ToastMsg;

    /// <summary>Move pending toasts into the visible strip up to the cap.</summary>
    public sealed record Drain : ToastMsg;
}

/// <summary>Pure toast queue transitions over <see cref="ToastUiState" />.</summary>
public static class ToastReducer
{
    /// <summary>Fold one toast message into the immutable queue state.</summary>
    public static ToastUiState Reduce(ToastUiState state, ToastMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            ToastMsg.Show show => Enqueue(state, show.Toast),
            ToastMsg.Dismiss dismiss => Dismiss(state, dismiss.Id),
            ToastMsg.Clear => state with { Active = [], Pending = [] },
            ToastMsg.Tick => Tick(state),
            ToastMsg.Drain => Drain(state),
            _ => state,
        };
    }

    private static ToastUiState Enqueue(ToastUiState state, ToastNotification toast)
    {
        if (toast is null || string.IsNullOrEmpty(toast.Message))
        {
            return state;
        }

        return state with { Pending = state.Pending.Add(toast) };
    }

    private static ToastUiState Dismiss(ToastUiState state, Guid id)
    {
        int index = -1;
        for (int i = 0; i < state.Active.Length; i++)
        {
            if (state.Active[i].Id == id)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return state;
        }

        return Drain(state with { Active = state.Active.RemoveAt(index) });
    }

    private static ToastUiState Tick(ToastUiState state)
    {
        long nextTick = state.TickCount + 1;
        ToastUiState next = state with { TickCount = nextTick };
        if (next.Active.Length > 0 && nextTick % ToastUiState.DismissAfterTicks == 0)
        {
            next = next with { Active = next.Active.RemoveAt(0) };
        }

        return Drain(next);
    }

    private static ToastUiState Drain(ToastUiState state)
    {
        if (state.Pending.Length == 0 || state.Active.Length >= ToastUiState.MaxVisible)
        {
            return state;
        }

        int take = Math.Min(ToastUiState.MaxVisible - state.Active.Length, state.Pending.Length);
        var active = ImmutableArray.CreateBuilder<ToastNotification>(state.Active.Length + take);
        for (int i = 0; i < state.Active.Length; i++)
        {
            active.Add(state.Active[i]);
        }

        for (int i = 0; i < take; i++)
        {
            active.Add(state.Pending[i]);
        }

        var pending = ImmutableArray.CreateBuilder<ToastNotification>(state.Pending.Length - take);
        for (int i = take; i < state.Pending.Length; i++)
        {
            pending.Add(state.Pending[i]);
        }

        return state with
        {
            Active = active.ToImmutable(),
            Pending = pending.ToImmutable(),
        };
    }
}
