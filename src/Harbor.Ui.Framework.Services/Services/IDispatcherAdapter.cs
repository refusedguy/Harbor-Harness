using Harbor.Ui.Framework.State;
namespace Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.ViewModels;
/// <summary>
///     Abstraction for marshalling work to the UI thread.
///     Each desktop app implements this (Avalonia → Dispatcher.UIThread,
///     WPF → Dispatcher, MAUI → MainThread, Blazor → InvokeAsync).
/// </summary>
/// <typeparam name="TState">Immutable UI state snapshot type owned by the store.</typeparam>
public interface IDispatcherAdapter<TState> : IStateSource<TState>
    where TState : class
{
    /// <summary>Post an action to the UI thread (non-blocking).</summary>
    public void Post(Action action);

    /// <summary>Run an action on the UI thread and wait for completion.</summary>
    public T Invoke<T>(Func<T> func);

    /// <summary>Subscribe to state changes from a UiStore.</summary>
    public void Bind<TMsg, TEffect>(UiStore<TState, TMsg, TEffect> store);

    /// <summary>Unsubscribe from state changes for a UiStore.</summary>
    public void Unbind<TMsg, TEffect>(UiStore<TState, TMsg, TEffect> store);
}
