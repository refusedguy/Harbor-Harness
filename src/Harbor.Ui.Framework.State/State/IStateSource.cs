namespace Harbor.Ui.Framework.State;

/// <summary>
///     Push source for <see cref="StateChanged" /> subscribers: one stream per
///     UI state type. Implemented by <see cref="UiStore{TState, TMsg, TEffect}" />
///     and inherited by the dispatcher adapters; generic state code depends on
///     this contract without referencing the view-model assembly.
/// </summary>
public interface IStateSource<TState>
{
    event EventHandler<TState>? StateChanged;
}
