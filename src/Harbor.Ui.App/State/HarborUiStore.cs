using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.State;

/// <summary>
///     Harbor's single root TEA store: <see cref="UiStore{TState,TMsg,TEffect}" />
///     specialized to <see cref="HarborUiState" />, <see cref="HarborAppMsg" /> and
///     <see cref="HarborEffect" />.
/// </summary>
public class HarborUiStore : UiStore<HarborUiState, HarborAppMsg, HarborEffect>
{
    /// <summary>Construct a store with the given reducer and initial snapshot.</summary>
    /// <param name="reducer">Pure reducer folding Harbor messages.</param>
    /// <param name="initial">Initial Harbor UI snapshot.</param>
    public HarborUiStore(IUiReducer<HarborUiState, HarborAppMsg, HarborEffect> reducer, HarborUiState initial)
        : base(reducer, initial)
    {
    }

    /// <summary>Create the Harbor store wired to the composed reducer.</summary>
    /// <param name="initial">Optional initial snapshot; a fresh <see cref="HarborUiState" /> when null.</param>
    public static HarborUiStore Create(HarborUiState? initial = null) =>
        new(HarborReducerAdapter.Instance, initial ?? new HarborUiState());

    private sealed class HarborReducerAdapter : IUiReducer<HarborUiState, HarborAppMsg, HarborEffect>
    {
        public static readonly HarborReducerAdapter Instance = new();

        public ReduceResult<HarborUiState, HarborEffect> Reduce(HarborUiState state, HarborAppMsg msg) =>
            HarborChatReducer.Update(state, msg);
    }
}
