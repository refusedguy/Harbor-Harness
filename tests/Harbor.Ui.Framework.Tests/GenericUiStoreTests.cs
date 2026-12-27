using System.Collections.Concurrent;
using System.Collections.Immutable;
using Harbor.Ui.Framework.ViewModels;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

using Harbor.Ui.Framework.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     Proves the generic TEA engine works with arbitrary state, message and
///     effect types, independent of the Harbor HarborUiState composition.
/// </summary>
[NotInParallel("alloc-tripwire")]
public class GenericUiStoreTests
{
    private sealed record CounterState(int Count, string Label = "");

    private abstract record CounterMsg
    {
        public sealed record Increment(int By = 1) : CounterMsg;

        public sealed record SetLabel(string Label) : CounterMsg;

        public sealed record Touch : CounterMsg;
    }

    private abstract record CounterEffect
    {
        public sealed record None : CounterEffect;

        public sealed record Announced(int Count) : CounterEffect;

        public static readonly CounterEffect NoEffect = new None();
    }

    private sealed class CounterReducer : IUiReducer<CounterState, CounterMsg, CounterEffect>
    {
        public ReduceResult<CounterState, CounterEffect> Reduce(CounterState state, CounterMsg msg) => msg switch
        {
            CounterMsg.Increment increment => new ReduceResult<CounterState, CounterEffect>(
                new CounterState(state.Count + increment.By, state.Label),
                new CounterEffect.Announced(state.Count + increment.By)),
            CounterMsg.SetLabel label => new ReduceResult<CounterState, CounterEffect>(
                state with { Label = label.Label },
                CounterEffect.NoEffect),
            _ => new ReduceResult<CounterState, CounterEffect>(state, CounterEffect.NoEffect),
        };
    }

    private sealed class RecordingEffectRunner : IEffectRunner<CounterEffect>
    {
        public List<CounterEffect> Seen { get; } = new();

        public void Run(CounterEffect effect) => Seen.Add(effect);
    }

    private sealed record ShellMsg(string? Input = null, int? Scroll = null);

    private abstract record ShellEffect
    {
        public sealed record None : ShellEffect;

        public static readonly ShellEffect NoEffect = new None();
    }

    private sealed class ShellReducer : IUiReducer<FrameworkUiState, ShellMsg, ShellEffect>
    {
        public ReduceResult<FrameworkUiState, ShellEffect> Reduce(FrameworkUiState state, ShellMsg msg)
        {
            if (msg.Input is { } text)
                return new ReduceResult<FrameworkUiState, ShellEffect>(state with { InputText = text }, ShellEffect.NoEffect);
            if (msg.Scroll is { } scroll)
                return new ReduceResult<FrameworkUiState, ShellEffect>(state with { ScrollOffset = scroll }, ShellEffect.NoEffect);
            return new ReduceResult<FrameworkUiState, ShellEffect>(state, ShellEffect.NoEffect);
        }
    }

    private const int Writers = 8;
    private const int PerWriter = 25;
    private const int Total = Writers * PerWriter;

    [Test]
    public async Task Dispatch_ArbitraryTypes_FoldsAndReturnsEffect()
    {
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            new CounterReducer(),
            new CounterState(0, "start"));

        CounterEffect first = store.Dispatch(new CounterMsg.Increment(2));
        CounterEffect second = store.Dispatch(new CounterMsg.SetLabel("named"));

        await Assert.That(store.State).IsEqualTo(new CounterState(2, "named"));
        await Assert.That(store.Revision).IsEqualTo(2L);
        await Assert.That(first).IsTypeOf<CounterEffect.Announced>();
        await Assert.That(((CounterEffect.Announced)first).Count).IsEqualTo(2);
        await Assert.That(second).IsTypeOf<CounterEffect.None>();
    }

    [Test]
    public async Task NoOp_ReturnsSameStateWithoutRevisionOrNotification()
    {
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            new CounterReducer(),
            new CounterState(0));
        int notifications = 0;
        store.Changed += (_, _) => notifications++;

        CounterState before = store.State;
        CounterEffect effect = store.Dispatch(new CounterMsg.Touch());

        await Assert.That(store.State).IsSameReferenceAs(before);
        await Assert.That(store.Revision).IsEqualTo(0L);
        await Assert.That(notifications).IsEqualTo(0);
        await Assert.That(effect).IsTypeOf<CounterEffect.None>();
    }

    [Test]
    public async Task ChangedEventArgs_CarryStoreRevisionAndStaleDropSemantics()
    {
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            new CounterReducer(),
            new CounterState(0));
        var delivered = new List<UiStoreChangedEventArgs<CounterState>>();
        store.Changed += (_, e) => delivered.Add(e);

        store.Dispatch(new CounterMsg.Increment(1));
        store.Dispatch(new CounterMsg.Increment(1));

        await Assert.That(delivered.Count).IsEqualTo(2);
        await Assert.That(delivered[0].Revision).IsEqualTo(1L);
        await Assert.That(delivered[1].Revision).IsEqualTo(2L);
        await Assert.That(delivered[0].IsStale(0L)).IsFalse();
        await Assert.That(delivered[0].IsStale(1L)).IsTrue();
        await Assert.That(delivered[1].IsStale(1L)).IsFalse();
        await Assert.That(delivered[0].IsStale(2L)).IsTrue();
        await Assert.That(delivered[1].State).IsSameReferenceAs(store.State);
    }

    [Test]
    public async Task ConcurrentDispatch_AppliesEveryTransitionExactlyOnce()
    {
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            new CounterReducer(),
            new CounterState(0));
        var revisions = new ConcurrentBag<long>();
        store.Changed += (_, e) => revisions.Add(e.Revision);

        var tasks = new Task[Writers];
        for (int w = 0; w < Writers; w++)
        {
            tasks[w] = Task.Run(() =>
            {
                for (int i = 0; i < PerWriter; i++)
                    store.Dispatch(new CounterMsg.Increment(1));
            });
        }

        await Task.WhenAll(tasks);

        await Assert.That(store.State.Count).IsEqualTo(Total);
        await Assert.That(store.Revision).IsEqualTo(Total);
        await Assert.That(revisions.Count).IsEqualTo(Total);
        await Assert.That(revisions.Max()).IsEqualTo(Total);
        await Assert.That(revisions.All(r => r is >= 1 and <= Total)).IsTrue();
    }

    [Test]
    public async Task Store_ImplementsIStateSource()
    {
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            new CounterReducer(),
            new CounterState(0));
        IStateSource<CounterState> source = store;
        var seen = new List<CounterState>();
        source.StateChanged += (_, state) => seen.Add(state);

        store.Dispatch(new CounterMsg.Increment(3));

        await Assert.That(seen.Count).IsEqualTo(1);
        await Assert.That(seen[0].Count).IsEqualTo(3);
    }

    [Test]
    public async Task EffectRunner_ExecutesArbitraryEffectType()
    {
        var runner = new RecordingEffectRunner();
        IEffectRunner<CounterEffect> effectRunner = runner;
        var effect = new CounterEffect.Announced(7);

        effectRunner.Run(effect);

        await Assert.That(runner.Seen).Count().IsEqualTo(1);
        await Assert.That(runner.Seen[0]).IsEqualTo(effect);
    }

    [Test]
    public async Task FrameworkUiState_DrivesTheGenericStore()
    {
        var store = new UiStore<FrameworkUiState, ShellMsg, ShellEffect>(
            new ShellReducer(),
            FrameworkUiState.Empty);

        _ = store.Dispatch(new ShellMsg(Input: "hello"));
        _ = store.Dispatch(new ShellMsg(Scroll: 4));

        await Assert.That(store.State.InputText).IsEqualTo("hello");
        await Assert.That(store.State.ScrollOffset).IsEqualTo(4);
        await Assert.That(store.State.ShouldQuit).IsFalse();
        await Assert.That(store.Revision).IsEqualTo(2L);
    }

    [Test]
    public async Task FrameworkUiState_ScrollViewportsAndPanelLayout_AreGeneric()
    {
        var scrolled = FrameworkUiState.Empty
            .SetViewportLines(FrameworkUiState.DefaultViewport, 10)
            .SetTotalLines(FrameworkUiState.DefaultViewport, 100)
            .SetScroll(FrameworkUiState.DefaultViewport, 60)
            .SetViewportLines("files", 5)
            .SetTotalLines("files", 20)
            .SetScroll("files", 12);
        var laidOut = scrolled with
        {
            PanelOrder = ["help", "logs"],
            PanelSizes = ImmutableDictionary<string, int>.Empty.Add("help", 48),
            FocusedPanelId = "help",
            ShouldQuit = true,
        };

        await Assert.That(laidOut.ScrollOf(null)).IsEqualTo((60, 10, 100));
        await Assert.That(laidOut.ScrollOf("files")).IsEqualTo((12, 5, 20));
        await Assert.That(laidOut.ScrollPercent).IsEqualTo(67);
        await Assert.That(laidOut.PanelOrder.SequenceEqual(new[] { "help", "logs" })).IsTrue();
        await Assert.That(laidOut.PanelSizes["help"]).IsEqualTo(48);
        await Assert.That(laidOut.FocusedPanelId).IsEqualTo("help");
        await Assert.That(laidOut.ShouldQuit).IsTrue();
    }

    [Test]
    public async Task Dispatch_AddsNoAllocationOverTheReducerFold()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Tripwire is Linux-only: GC accounting varies across OS runtimes.");
            return;
        }

        const int Dispatches = 2_000;
        const int Rounds = 3;
        const int Warmup = 256;
        var msg = new CounterMsg.Increment(1);
        var reducer = new CounterReducer();
        var store = new UiStore<CounterState, CounterMsg, CounterEffect>(
            reducer,
            new CounterState(0));
        var foldState = new CounterState(0);

        for (int i = 0; i < Warmup; i++)
        {
            _ = store.Dispatch(msg);
            foldState = reducer.Reduce(foldState, msg).State;
        }

        long bestStore = long.MaxValue;
        long bestReducer = long.MaxValue;
        for (int round = 0; round < Rounds; round++)
        {
            bestStore = Math.Min(bestStore, Measure(() =>
            {
                for (int i = 0; i < Dispatches; i++)
                    _ = store.Dispatch(msg);
            }));
            bestReducer = Math.Min(bestReducer, Measure(() =>
            {
                for (int i = 0; i < Dispatches; i++)
                    foldState = reducer.Reduce(foldState, msg).State;
            }));
        }

        long storePer = bestStore / Dispatches;
        long reducerPer = bestReducer / Dispatches;
        await Assert.That(storePer - reducerPer).IsLessThanOrEqualTo(24L)
            .Because($"generic store overhead is {storePer - reducerPer} B per dispatch; "
                + "the store must not allocate a second state copy or a revision envelope.");
    }


    private sealed class FakeStateSource<TState> : IStateSource<TState>
    {
        public event EventHandler<TState>? StateChanged;

        public void Publish(TState state) => StateChanged?.Invoke(this, state);
    }

    private sealed class CounterSubscriber : StoreSubscriberViewModel<CounterState>
    {
        public List<int> Observed { get; } = [];

        public CounterSubscriber(IStateSource<CounterState> source)
            : base(source, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
        {
            Select(s => s.Count, value => Observed.Add(value));
        }

        protected override void OnStoreChanged(CounterState state) => ApplySelectors(state);
    }

    [Test]
    public async Task GenericSubscriber_ConsumesFakeStateSourceWithoutHarborTypes()
    {
        var source = new FakeStateSource<CounterState>();
        using var subscriber = new CounterSubscriber(source);

        source.Publish(new CounterState(4));
        source.Publish(new CounterState(4));
        source.Publish(new CounterState(9));

        await Assert.That(subscriber.Observed.SequenceEqual([4, 9])).IsTrue()
            .Because("the generic subscriber applies its selector once per distinct slice: " + string.Join(", ", subscriber.Observed));
    }

    private static long Measure(Action work)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        work();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
