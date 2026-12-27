using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.ViewModels;

namespace Harbor.Ui.Framework.State;

/// <summary>
///     Generic Elm-style store: owns an immutable snapshot plus its monotonic
///     revision, folds messages through an <see cref="IUiReducer{TState,TMsg,TEffect}" />,
///     and fans transitions out to subscribers without holding a lock across the
///     reducer.
/// </summary>
/// <remarks>
///     <para>
///         State updates use a compare-and-swap loop over the immutable snapshot.
///         The reducer runs outside the commit gate, so a slow fold never blocks
///         other dispatchers. The short commit gate only keeps the snapshot write
///         and the revision increment from inverting while keeping dispatch
///         allocation-free (no wrapper object per transition).
///     </para>
///     <para>
///         A transition that returns the same state reference is a no-op: no
///         revision bump and no notification. Subscribers consume
///         <see cref="UiStoreChangedEventArgs{TState}.State" /> and drop stale
///         delivery via <see cref="UiStoreChangedEventArgs{TState}.IsStale" />;
///         a throwing subscriber is isolated.
///     </para>
/// </remarks>
/// <typeparam name="TState">Immutable snapshot type (reference type for the no-op short-circuit).</typeparam>
/// <typeparam name="TMsg">Message type folded by the reducer.</typeparam>
/// <typeparam name="TEffect">Side-effect type returned to the host.</typeparam>
public sealed class UiStore<TState, TMsg, TEffect> : IStateSource<TState>
    where TState : class
{
    private readonly IUiReducer<TState, TMsg, TEffect> _reducer;
    private TState _state;
    private long _revision;
    private int _publishing;

    private readonly object _subscribersGate = new();
    private readonly List<EventHandler<UiStoreChangedEventArgs<TState>>> _subscribers = [];
    private volatile EventHandler<UiStoreChangedEventArgs<TState>>[] _delivery =
        Array.Empty<EventHandler<UiStoreChangedEventArgs<TState>>>();
    private readonly List<EventHandler<TState>> _stateSubscribers = [];
    private volatile EventHandler<TState>[] _stateDelivery = Array.Empty<EventHandler<TState>>();

    /// <summary>Construct a store with its initial snapshot.</summary>
    /// <param name="reducer">Pure reducer that folds messages.</param>
    /// <param name="initial">Initial immutable snapshot.</param>
    public UiStore(IUiReducer<TState, TMsg, TEffect> reducer, TState initial)
    {
        ArgumentNullException.ThrowIfNull(reducer);
        if (initial is null)
            throw new ArgumentNullException(nameof(initial));
        _reducer = reducer;
        _state = initial;
    }

    /// <summary>The current immutable snapshot. Cheap to read; never mutate.</summary>
    public TState State => Volatile.Read(ref _state);

    /// <summary>Monotonic revision owned by the store, bumped once per successful transition.</summary>
    public long Revision => Volatile.Read(ref _revision);

    // ── Addressable damage (issue #2354) ───────────────────────────────────
    // Damage rides beside the state, not inside it: a view marks what a
    // transition touched, the frame thread drains it through DirtyRect into
    // narrow diff hints. The ledger has its own gate, so Dispatch stays the
    // lock-free hot path it always was.

    private readonly UiDamageLedger _damage = new();

    /// <summary>Per-frame damage marks (view ids and rects) awaiting resolution.</summary>
    public UiDamageLedger DamageLedger => _damage;

    /// <summary>Marks one view subgraph dirty for the next frame.</summary>
    public void Damage(string id) => _damage.Damage(id);

    /// <summary>Marks several view subgraphs dirty for the next frame.</summary>
    public void Damage(params string[] ids) => _damage.Damage(ids);

    /// <summary>Marks a screen rect dirty for the next frame.</summary>
    public void Damage(in Rect rect) => _damage.Damage(rect);

    /// <summary>Forces the next frame to a full scan (broad/untrackable damage).</summary>
    public void DamageAll() => _damage.DamageAll();

    /// <summary>Narrows a pending broad mark to one view subgraph.</summary>
    public void NarrowDamageTo(string id) => _damage.NarrowTo(id);

    /// <summary>
    ///     Raised after every successful <see cref="Dispatch" />.
    ///     Delivery is synchronous on the dispatching thread: subscribers must
    ///     consume <see cref="UiStoreChangedEventArgs{TState}.State" /> (and drop
    ///     stale revisions via <see cref="UiStoreChangedEventArgs{TState}.IsStale" />)
    ///     — never re-read the store and never mutate state. A throwing subscriber
    ///     is isolated: remaining subscribers are still notified.
    /// </summary>
    public event EventHandler<UiStoreChangedEventArgs<TState>>? Changed
    {
        add
        {
            if (value is null)
                return;
            lock (_subscribersGate)
            {
                _subscribers.Add(value);
                PublishDeliveryLocked();
            }
        }
        remove
        {
            if (value is null)
                return;
            lock (_subscribersGate)
            {
                for (int i = _subscribers.Count - 1; i >= 0; i--)
                {
                    if (!_subscribers[i].Equals(value))
                        continue;
                    _subscribers.RemoveAt(i);
                    break;
                }

                PublishDeliveryLocked();
            }
        }
    }

    /// <summary>
    ///     Generic state stream required by <see cref="IStateSource{TState}" />:
    ///     raised on the dispatching thread with the new snapshot for consumers
    ///     that do not need event args or revision ordering.
    /// </summary>
    public event EventHandler<TState>? StateChanged
    {
        add
        {
            if (value is null)
                return;
            lock (_subscribersGate)
            {
                _stateSubscribers.Add(value);
                PublishDeliveryLocked();
            }
        }
        remove
        {
            if (value is null)
                return;
            lock (_subscribersGate)
            {
                for (int i = _stateSubscribers.Count - 1; i >= 0; i--)
                {
                    if (!_stateSubscribers[i].Equals(value))
                        continue;
                    _stateSubscribers.RemoveAt(i);
                    break;
                }

                PublishDeliveryLocked();
            }
        }
    }

    private void PublishDeliveryLocked()
    {
        _delivery = _subscribers.Count == 0
            ? Array.Empty<EventHandler<UiStoreChangedEventArgs<TState>>>()
            : _subscribers.ToArray();
        _stateDelivery = _stateSubscribers.Count == 0
            ? Array.Empty<EventHandler<TState>>()
            : _stateSubscribers.ToArray();
    }

    /// <summary>
    ///     Fold one message and commit the result. Returns the effect the reducer
    ///     produced; a no-op fold returns without notifying or bumping revision.
    /// </summary>
    /// <param name="msg">Message to fold.</param>
    /// <returns>The effect returned by the reducer.</returns>
    public TEffect Dispatch(TMsg msg)
    {
        while (true)
        {
            TState original = Volatile.Read(ref _state);
            ReduceResult<TState, TEffect> result = _reducer.Reduce(original, msg);
            if (ReferenceEquals(original, result.State))
                return result.Effect;

            TState next = result.State;
            long nextRevision = 0;
            SpinWait spin = default;
            while (Interlocked.CompareExchange(ref _publishing, 1, 0) != 0)
                spin.SpinOnce();
            try
            {
                if (!ReferenceEquals(Volatile.Read(ref _state), original))
                    continue;
                if (Interlocked.CompareExchange(ref _state, next, original) != original)
                    continue;
                nextRevision = Volatile.Read(ref _revision) + 1;
                Volatile.Write(ref _revision, nextRevision);
            }
            finally
            {
                Volatile.Write(ref _publishing, 0);
            }

            Notify(next, nextRevision);
            return result.Effect;
        }
    }

    private void Notify(TState next, long revision)
    {
        var delivery = _delivery;
        if (delivery.Length != 0)
        {
            var args = new UiStoreChangedEventArgs<TState>(next, revision);
            for (int i = 0; i < delivery.Length; i++)
            {
                try
                {
                    delivery[i](this, args);
                }
                catch
                {
                    // Isolated per subscriber (issue #81): notification fan-out
                    // must survive a failing renderer. No logging here — the store
                    // is framework-free by design; renderers own error reporting.
                }
            }
        }

        var stateDelivery = _stateDelivery;
        for (int i = 0; i < stateDelivery.Length; i++)
        {
            try
            {
                stateDelivery[i](this, next);
            }
            catch
            {
                // Isolated per subscriber, matching Changed.
            }
        }
    }
}

/// <summary>Event args carrying the new immutable snapshot and its store revision.</summary>
/// <typeparam name="TState">Immutable snapshot type.</typeparam>
public sealed class UiStoreChangedEventArgs<TState> : EventArgs
{
    /// <summary>Create event args for a committed transition.</summary>
    /// <param name="state">The published snapshot.</param>
    /// <param name="revision">The store revision of that snapshot.</param>
    public UiStoreChangedEventArgs(TState state, long revision)
    {
        State = state;
        Revision = revision;
    }

    /// <summary>The new snapshot after the transition. Consume this — never re-read the store.</summary>
    public TState State { get; }

    /// <summary>Monotonic revision of <see cref="State" />; every successful transition bumps it by one.</summary>
    public long Revision { get; }

    /// <summary>
    ///     Whether this notification is stale relative to an already-applied one.
    ///     CAS success and delivery are not atomic across threads, so a subscriber
    ///     that applied revision N must ignore any notification with
    ///     <c>Revision &lt;= N</c> instead of rewinding visible state.
    /// </summary>
    /// <param name="lastAppliedRevision">Revision of the last applied notification.</param>
    /// <returns>True when this notification must be dropped.</returns>
    public bool IsStale(long lastAppliedRevision) => Revision <= lastAppliedRevision;
}
