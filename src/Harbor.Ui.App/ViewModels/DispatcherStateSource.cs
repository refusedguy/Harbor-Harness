using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.ViewModels;

namespace Harbor.Ui.App.ViewModels;

/// <summary>
///     Adapts the pre-generic <see cref="IDispatcherAdapter" /> state event to
///     <see cref="IStateSource{TState}" /> until ADR-088 F5a rewrites the store
///     and dispatcher around a generic TState.
/// </summary>
internal sealed class DispatcherStateSource : IStateSource<UiState>
{
    private readonly IDispatcherAdapter _dispatcher;

    public DispatcherStateSource(IDispatcherAdapter dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public event EventHandler<UiState>? StateChanged
    {
        add => _dispatcher.StateChanged += value;
        remove => _dispatcher.StateChanged -= value;
    }
}
