using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.Framework.ViewModels;

/// <summary>
///     Push source for <see cref="StoreSubscriberViewModel{TState}" />: one
///     <c>StateChanged</c> stream per UI state type. Renderer hosts adapt their
///     dispatcher/store to this seam; ADR-088 F5a replaces the pre-generic store
///     with a generic store whose event implements it directly.
/// </summary>
public interface IStateSource<TState>
{
    event EventHandler<TState>? StateChanged;
}

/// <summary>
///     Base class for view-models that subscribe to a state-change source,
///     project selected slices of <typeparamref name="TState" /> onto
///     properties, and notify only when a selected slice changes.
/// </summary>
public abstract class StoreSubscriberViewModel<TState> : ObservableObject, IDisposable
{
    private readonly IStateSource<TState> _source;
    private readonly ILogger _logger;
    private readonly EventHandler<TState> _onStoreChanged;

    protected ILogger Logger => _logger;

    private interface ISelector { void Apply(TState s); void Reset(); }

    private sealed class Selector<T> : ISelector
    {
        private readonly Func<TState, T> _read;
        private readonly Action<T> _apply;
        private readonly IEqualityComparer<T> _cmp;
        private T _last;
        private bool _has;

        public Selector(Func<TState, T> read, Action<T> apply, IEqualityComparer<T>? cmp)
        {
            _read = read;
            _apply = apply;
            _cmp = cmp ?? EqualityComparer<T>.Default;
            _last = default!;
        }

        public void Apply(TState s)
        {
            var v = _read(s);
            if (_has && _cmp.Equals(_last, v)) return;
            _last = v;
            _has = true;
            _apply(v);
        }

        public void Reset() => _has = false;
    }

    private readonly List<ISelector> _selectors = new();

    protected StoreSubscriberViewModel(
        IStateSource<TState> source,
        ILogger logger)
    {
        _source = source;
        _logger = logger;
        _onStoreChanged = (_, state) =>
        {
            OnStoreChanged(state);
            OnAfterSelectorsApplied(state);
        };
        _source.StateChanged += _onStoreChanged;
    }

    protected abstract void OnStoreChanged(TState state);

    /// <summary>
    ///     Called after all selectors have been applied and INPC notifications raised.
    ///     Override in platform-specific ViewModels to execute platform-specific logic
    ///     (e.g., Avalonia Dispatcher.UIThread.Post, WPF Dispatcher.Invoke).
    /// </summary>
    protected virtual void OnAfterSelectorsApplied(TState state) { }

    /// <summary>
    ///     Declare a state→VM projection. Applied only when the slice actually changes.
    ///     Use inside <see cref="OnStoreChanged" /> to eliminate manual assignments.
    /// </summary>
    protected void Select<T>(Func<TState, T> read, Action<T> apply, IEqualityComparer<T>? cmp = null)
        => _selectors.Add(new Selector<T>(read, apply, cmp));

    /// <summary>Apply all declared selectors against a state snapshot.</summary>
    protected void ApplySelectors(TState state)
    {
        for (int i = 0; i < _selectors.Count; i++)
            _selectors[i].Apply(state);
    }

    /// <summary>Reset selector caches so the next state change always applies.</summary>
    protected void ResetSelectors()
    {
        for (int i = 0; i < _selectors.Count; i++)
            _selectors[i].Reset();
    }

    public virtual void Dispose()
    {
        _source.StateChanged -= _onStoreChanged;
    }
}
