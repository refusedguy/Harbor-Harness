using System.Collections.Immutable;
using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Overlays;

/// <summary>
///     Passive context for the which-key help overlay (PRIM11, #306): which panel
///     is focused and which overlay sits on top of the z-stack.
/// </summary>
public sealed record WhichKeyContext(string? FocusedPanelId, string? ActiveOverlayId);

/// <summary>
///     One leader-chord row for the which-key panel (opencode steal O6, #1175):
///     the group it belongs to, the chord character after the leader, and what
///     it does.
/// </summary>
public sealed record LeaderEntry(string Group, char Chord, string Description);

/// <summary>
///     Renderer-neutral which-key help state (ADR-088 S10): shown flag, context,
///     grouped leader rows, pending chord preview and the derived context flag.
///     The CellForge overlay keeps legend binding and paint only.
/// </summary>
public sealed record WhichKeyUiState(
    bool IsShown,
    Maybe<WhichKeyContext> Context,
    ImmutableArray<LeaderEntry> LeaderBindings,
    Maybe<char> PendingChord)
{
    /// <summary>Hidden overlay with no context, leader rows or pending chord.</summary>
    public static readonly WhichKeyUiState Empty = new(
        false,
        Maybe<WhichKeyContext>.None,
        [],
        Maybe<char>.None);

    /// <summary>True when the context section has a focused panel or active overlay to print.</summary>
    public bool HasContext
    {
        get
        {
            Maybe<WhichKeyContext> context = Context;
            if (context.HasNoValue)
            {
                return false;
            }

            WhichKeyContext value = context.Value;
            return !string.IsNullOrEmpty(value.FocusedPanelId) ||
                   !string.IsNullOrEmpty(value.ActiveOverlayId);
        }
    }
}

/// <summary>Messages folded into <see cref="WhichKeyUiState" />.</summary>
public abstract record WhichKeyMsg
{
    /// <summary>Show the overlay, replacing the context (null clears it).</summary>
    public sealed record Show(WhichKeyContext? Context) : WhichKeyMsg;

    /// <summary>Hide the overlay without clearing its context.</summary>
    public sealed record Hide : WhichKeyMsg;

    /// <summary>Prime the context while hidden.</summary>
    public sealed record SetContext(WhichKeyContext? Context) : WhichKeyMsg;

    /// <summary>Replace the mirrored leader rows.</summary>
    public sealed record SetLeaderBindings(ImmutableArray<LeaderEntry> Entries) : WhichKeyMsg;

    /// <summary>Stage or clear the in-flight leader chord preview.</summary>
    public sealed record SetPending(char? Chord) : WhichKeyMsg;
}

/// <summary>Pure which-key transitions.</summary>
public static class WhichKeyReducer
{
    /// <summary>Fold one which-key message into the immutable state.</summary>
    public static WhichKeyUiState Reduce(WhichKeyUiState state, WhichKeyMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            WhichKeyMsg.Show show => state with
            {
                IsShown = true,
                Context = Maybe.From(show.Context),
            },
            WhichKeyMsg.Hide => state.IsShown ? state with { IsShown = false } : state,
            WhichKeyMsg.SetContext context => state with { Context = Maybe.From(context.Context) },
            WhichKeyMsg.SetLeaderBindings bindings => state with
            {
                LeaderBindings = CleanBindings(bindings.Entries),
            },
            WhichKeyMsg.SetPending pending => state with
            {
                PendingChord = pending.Chord is char chord
                    ? Maybe<char>.From(char.ToLowerInvariant(chord))
                    : Maybe<char>.None,
            },
            _ => state,
        };
    }

    private static ImmutableArray<LeaderEntry> CleanBindings(ImmutableArray<LeaderEntry> entries)
    {
        if (entries.IsDefaultOrEmpty)
        {
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<LeaderEntry>(entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            LeaderEntry entry = entries[i];
            if (entry is not null)
            {
                builder.Add(entry);
            }
        }

        return builder.ToImmutable();
    }
}

/// <summary>
///     Renderer-neutral leader-key chord state (ADR-088 S10): arm timestamp,
///     resolve window and one staged app message. Key decoding and chord
///     bindings stay in the adapter.
/// </summary>
public sealed record LeaderKeyUiState(
    Maybe<long> ArmedAtMs,
    Maybe<Harbor.Ui.App.State.HarborAppMsg> Staged)
{
    /// <summary>Resolve window in milliseconds (mirrors opencode's leader timeout).</summary>
    public const int TimeoutMs = 2000;

    /// <summary>No armed leader press and no staged message.</summary>
    public static readonly LeaderKeyUiState Empty = new(
        Maybe<long>.None,
        Maybe<Harbor.Ui.App.State.HarborAppMsg>.None);

    /// <summary>True while a leader press awaits its follow-up key.</summary>
    public bool IsPending => ArmedAtMs.HasValue;

    /// <summary>Staged app message awaiting host drain, or null.</summary>
    public Harbor.Ui.App.State.HarborAppMsg? PendingMessage =>
        Staged.HasValue ? Staged.Value : null;

    /// <summary>True when the arm is still inside its resolve window.</summary>
    public bool IsWithinWindow(long nowMs) =>
        ArmedAtMs.HasValue && nowMs - ArmedAtMs.Value <= TimeoutMs;
}

/// <summary>Pure leader-key state transitions.</summary>
public static class LeaderKeyReducer
{
    /// <summary>Disarm an expired arm before handling the next key.</summary>
    public static LeaderKeyUiState ExpireIfNeeded(LeaderKeyUiState state, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsPending && !state.IsWithinWindow(nowMs)
            ? state with { ArmedAtMs = Maybe<long>.None }
            : state;
    }

    /// <summary>Arm the leader chord when not already armed.</summary>
    public static LeaderKeyUiState Arm(LeaderKeyUiState state, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsPending ? state : state with { ArmedAtMs = Maybe<long>.From(nowMs) };
    }

    /// <summary>Disarm without resolving; returns the next state and whether armed.</summary>
    public static (LeaderKeyUiState State, bool Cancelled) Cancel(LeaderKeyUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsPending
            ? (state with { ArmedAtMs = Maybe<long>.None }, true)
            : (state, false);
    }

    /// <summary>Resolve an armed chord; reports whether it arrived inside the window.</summary>
    public static (LeaderKeyUiState State, bool WithinWindow) Resolve(LeaderKeyUiState state, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.IsPending)
        {
            return (state, false);
        }

        bool within = state.IsWithinWindow(nowMs);
        return (state with { ArmedAtMs = Maybe<long>.None }, within);
    }

    /// <summary>Stage a message for the host to drain.</summary>
    public static LeaderKeyUiState Stage(LeaderKeyUiState state, Harbor.Ui.App.State.HarborAppMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return state with { Staged = Maybe.From(message) };
    }

    /// <summary>Drain the staged message, leaving the stage empty.</summary>
    public static (LeaderKeyUiState State, Harbor.Ui.App.State.HarborAppMsg? Message) Take(LeaderKeyUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Staged.HasNoValue)
        {
            return (state, null);
        }

        Harbor.Ui.App.State.HarborAppMsg message = state.Staged.Value;
        return (state with { Staged = Maybe<Harbor.Ui.App.State.HarborAppMsg>.None }, message);
    }

    /// <summary>Drop both the arm and any staged message.</summary>
    public static LeaderKeyUiState Clear(LeaderKeyUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsPending || state.Staged.HasValue ? LeaderKeyUiState.Empty : state;
    }
}
