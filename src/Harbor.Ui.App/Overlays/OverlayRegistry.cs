using System.Collections.Immutable;
using Harbor.Ui.App.Navigation;

namespace Harbor.Ui.App.Overlays;

/// <summary>
///     Renderer-neutral description of one overlay seat (ADR-088 F4/S10):
///     stable layer id, deterministic ordering, modality, hit transparency and
///     the close-on-Escape contract. The CellForge layers keep paint and
///     geometry; this registry is the single source of their relative order.
/// </summary>
public sealed record OverlayDescriptor(
    string Id,
    int Order,
    bool Modal,
    bool HitTransparent,
    bool CloseOnEscape)
{
    /// <summary>True when the overlay forms a modal input barrier.</summary>
    public bool BlocksInput => Modal && !HitTransparent;
}

/// <summary>
///     The single overlay registry shared by the app state reducer and the
///     CellForge overlay seats. Orders follow the existing layer stack
///     (setup-guide at the bottom, toasts hit-transparent on top).
/// </summary>
public static class OverlayRegistry
{
    /// <summary>All registered overlays in deterministic seat order.</summary>
    public static ImmutableArray<OverlayDescriptor> All { get; } =
    [
        new(OverlayIds.SetupChecklist, 10, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.Dialog, 20, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.ImageViewer, 30, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.Markup, 40, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.Sheet, 50, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.FloatingTerminal, 60, Modal: true, HitTransparent: false, CloseOnEscape: false),
        new(OverlayIds.Toast, 70, Modal: false, HitTransparent: true, CloseOnEscape: false),
        new(OverlayIds.ContextBreakdown, 80, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.FilePicker, 90, Modal: true, HitTransparent: false, CloseOnEscape: true),
        new(OverlayIds.WhichKey, 100, Modal: true, HitTransparent: false, CloseOnEscape: true),
    ];

    /// <summary>Lookup a registered overlay descriptor by id.</summary>
    public static OverlayDescriptor? Get(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        for (int i = 0; i < All.Length; i++)
        {
            if (string.Equals(All[i].Id, id, StringComparison.Ordinal))
            {
                return All[i];
            }
        }

        return null;
    }
}

/// <summary>
///     Semantic overlay-stack state (ADR-088 F4/S10): which overlays are
///     open, their deterministic registry order and which one owns focus.
///     Renderer layers still own paint, geometry and hit-test caches; this slice
///     owns ordering, modality and close-on-Escape semantics.
/// </summary>
public sealed record OverlayUiState(
    ImmutableArray<string> Active,
    string? FocusedId)
{
    /// <summary>No overlay open.</summary>
    public static readonly OverlayUiState Empty = new([], null);

    /// <summary>True when no overlay is active.</summary>
    public bool IsEmpty => Active.Length == 0;

    /// <summary>True when <paramref name="id" /> is active.</summary>
    public bool IsActive(string id)
    {
        for (int i = 0; i < Active.Length; i++)
        {
            if (string.Equals(Active[i], id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Topmost active modal overlay id, or null when none is open.</summary>
    public string? TopModalId => TopActive(static descriptor => descriptor.Modal && !descriptor.HitTransparent);

    /// <summary>Topmost active overlay that closes on Escape, or null.</summary>
    public string? TopClosableId => TopActive(static descriptor => descriptor.CloseOnEscape);

    /// <summary>True when any active overlay blocks input.</summary>
    public bool HasInputBarrier => TopModalId is not null;

    private string? TopActive(Func<OverlayDescriptor, bool> predicate)
    {
        OverlayDescriptor? best = null;
        for (int i = 0; i < Active.Length; i++)
        {
            OverlayDescriptor? descriptor = OverlayRegistry.Get(Active[i]);
            if (descriptor is null || !predicate(descriptor))
            {
                continue;
            }

            if (best is null || descriptor.Order > best.Order)
            {
                best = descriptor;
            }
        }

        return best?.Id;
    }
}

/// <summary>Messages folded into <see cref="OverlayUiState" />.</summary>
public abstract record OverlayMsg
{
    /// <summary>Open an overlay id (unknown ids are ignored).</summary>
    public sealed record Open(string Id) : OverlayMsg;

    /// <summary>Close an overlay id.</summary>
    public sealed record Close(string Id) : OverlayMsg;

    /// <summary>Open an overlay or close it when already open.</summary>
    public sealed record Toggle(string Id) : OverlayMsg;

    /// <summary>Move focus to an already-open overlay.</summary>
    public sealed record Focus(string Id) : OverlayMsg;

    /// <summary>Close the topmost Escape-closable overlay.</summary>
    public sealed record CloseTop : OverlayMsg;

    /// <summary>Close every overlay.</summary>
    public sealed record Clear : OverlayMsg;
}

/// <summary>Pure overlay-stack reducer over <see cref="OverlayUiState" />.</summary>
public static class OverlayReducer
{
    /// <summary>Fold one overlay message into the immutable stack state.</summary>
    public static OverlayUiState Reduce(OverlayUiState state, OverlayMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            OverlayMsg.Open open => Open(state, open.Id),
            OverlayMsg.Close close => Close(state, close.Id),
            OverlayMsg.Toggle toggle => state.IsActive(toggle.Id) ? Close(state, toggle.Id) : Open(state, toggle.Id),
            OverlayMsg.Focus focus => state.IsActive(focus.Id) ? state with { FocusedId = focus.Id } : state,
            OverlayMsg.CloseTop => CloseTop(state),
            OverlayMsg.Clear => OverlayUiState.Empty,
            _ => state,
        };
    }

    private static OverlayUiState Open(OverlayUiState state, string id)
    {
        OverlayDescriptor? descriptor = OverlayRegistry.Get(id);
        if (descriptor is null)
        {
            return state;
        }

        if (state.IsActive(id))
        {
            return string.Equals(state.FocusedId, id, StringComparison.Ordinal) ? state : state with { FocusedId = id };
        }

        ImmutableArray<string> active = InsertOrdered(state.Active, descriptor);
        return state with { Active = active, FocusedId = id };
    }

    private static OverlayUiState Close(OverlayUiState state, string id)
    {
        int index = IndexOf(state.Active, id);
        if (index < 0)
        {
            return state;
        }

        ImmutableArray<string> active = state.Active.RemoveAt(index);
        string? focused = string.Equals(state.FocusedId, id, StringComparison.Ordinal)
            ? FocusAfterRemoval(active)
            : state.FocusedId;
        return state with { Active = active, FocusedId = focused };
    }

    private static OverlayUiState CloseTop(OverlayUiState state)
    {
        string? id = state.TopClosableId;
        return id is null ? state : Close(state, id);
    }

    private static ImmutableArray<string> InsertOrdered(ImmutableArray<string> active, OverlayDescriptor incoming)
    {
        for (int i = 0; i < active.Length; i++)
        {
            OverlayDescriptor? existing = OverlayRegistry.Get(active[i]);
            if (existing is not null && existing.Order > incoming.Order)
            {
                return active.Insert(i, incoming.Id);
            }
        }

        return active.Add(incoming.Id);
    }

    private static string? FocusAfterRemoval(ImmutableArray<string> active)
    {
        OverlayDescriptor? best = null;
        string? bestId = null;
        for (int i = 0; i < active.Length; i++)
        {
            OverlayDescriptor? descriptor = OverlayRegistry.Get(active[i]);
            if (descriptor is null)
            {
                continue;
            }

            if (best is null || descriptor.Order > best.Order)
            {
                best = descriptor;
                bestId = descriptor.Id;
            }
        }

        return bestId;
    }

    private static int IndexOf(ImmutableArray<string> active, string id)
    {
        for (int i = 0; i < active.Length; i++)
        {
            if (string.Equals(active[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
