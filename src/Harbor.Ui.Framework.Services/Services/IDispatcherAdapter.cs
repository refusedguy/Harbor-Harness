namespace Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.ViewModels;
/// <summary>
///     Abstraction for marshalling work to the UI thread.
///     Each desktop app implements this (Avalonia → Dispatcher.UIThread,
///     WPF → Dispatcher, MAUI → MainThread, Blazor → InvokeAsync).
/// </summary>
public interface IDispatcherAdapter : IStateSource<UiState>
{
    /// <summary>Post an action to the UI thread (non-blocking).</summary>
    public void Post(Action action);

    /// <summary>Run an action on the UI thread and wait for completion.</summary>
    public T Invoke<T>(Func<T> func);

    /// <summary>Subscribe to state changes from a UiStore.</summary>
    public void Bind(UiStore<UiState, AppMsg, TuiEffect> store);

    /// <summary>Unsubscribe from state changes for a UiStore.</summary>
    public void Unbind(UiStore<UiState, AppMsg, TuiEffect> store);
}
