namespace Harbor.Ui.Framework.State;

/// <summary>Result of one reducer transition: the next immutable state plus its effect.</summary>
/// <typeparam name="TState">Immutable snapshot type.</typeparam>
/// <typeparam name="TEffect">Side-effect type returned to the host.</typeparam>
/// <param name="State">The next immutable snapshot.</param>
/// <param name="Effect">The effect for the host to run.</param>
public readonly record struct ReduceResult<TState, TEffect>(TState State, TEffect Effect)
{
    /// <summary>A transition that changes state and runs no effect.</summary>
    public static ReduceResult<TState, TEffect> NoOp(TState state, TEffect effect) =>
        new ReduceResult<TState, TEffect>(state, effect);

    /// <summary>Keep the deconstruction shape of the pre-generic tuple result.</summary>
    public void Deconstruct(out TState state, out TEffect effect)
    {
        state = State;
        effect = Effect;
    }
}

/// <summary>Pure transition function over an immutable snapshot.</summary>
/// <typeparam name="TState">Immutable snapshot type.</typeparam>
/// <typeparam name="TMsg">Message type folded by the reducer.</typeparam>
/// <typeparam name="TEffect">Side-effect type returned to the host.</typeparam>
public interface IUiReducer<TState, TMsg, TEffect>
{
    /// <summary>Fold one message into the next snapshot and effect.</summary>
    ReduceResult<TState, TEffect> Reduce(TState state, TMsg msg);
}

/// <summary>
///     Extension point that lets a domain claim messages, answer busy queries and
///     fold its own state on top of a generic reducer without forking it.
/// </summary>
/// <typeparam name="TState">Immutable snapshot type.</typeparam>
/// <typeparam name="TMsg">Message type folded by the reducer.</typeparam>
/// <typeparam name="TEffect">Side-effect type returned to the host.</typeparam>
public interface IReducerPlugin<TState, TMsg, TEffect>
{
    /// <summary>
    ///     Try to consume <paramref name="msg" />. Return <see langword="null" />
    ///     for any message this plugin does not own so the generic pass runs.
    /// </summary>
    ReduceResult<TState, TEffect>? Reduce(TState state, TMsg msg);

    /// <summary>
    ///     Whether a domain operation is in flight for <paramref name="state" />.
    ///     The reducer owns how that answer gates its arms.
    /// </summary>
    bool IsBusy(TState state);

    /// <summary>
    ///     Fold domain state on top of a transition the generic reducer already
    ///     applied. Return <paramref name="state" /> unchanged when there is
    ///     nothing to add.
    /// </summary>
    TState After(TState state, TMsg msg) => state;
}
