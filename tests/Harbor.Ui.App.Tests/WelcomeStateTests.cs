using System.Security.Cryptography;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Welcome;

namespace Harbor.Ui.App.Tests;

public sealed class WelcomeStateTests
{
    private static WelcomeUiState Step(WelcomeUiState state, WelcomeMsg msg) => WelcomeReducer.Reduce(state, msg);

    private static WelcomeMsg.ApplySettings SettingsMsg(
        UiSettings settings,
        string? lastScene = null,
        bool startup = false) =>
        new(
            UiSettings.ParseWelcomeScene(settings.WelcomeScene),
            lastScene ?? UiSettings.ParseLastWelcomeScene(settings.LastWelcomeScene),
            settings.MascotCandidate,
            settings.WelcomeBackdrop,
            settings.WelcomeEffects,
            settings.WelcomeTransition,
            settings.Hints,
            startup);

    private static WelcomeProjectionInputs Inputs(
        WelcomeUiState welcome,
        long revision = 1,
        long nowMs = 0,
        string composerText = "",
        int composerCursor = 0,
        bool timelineEmpty = true,
        bool chatLinesEmpty = true,
        bool shellSupportsShell = true,
        bool hasActivePanel = false,
        bool shellPageActive = false,
        bool shellModeIsWelcome = false,
        bool windowFocused = true,
        bool reducedMotion = false,
        bool kittyInlineImage = false,
        bool imagesEnabled = true,
        bool nonInputOverlay = false,
        string? connectionBanner = null,
        long lastSceneBucket = long.MinValue) =>
        new(
            revision,
            Cols: 120,
            Rows: 40,
            Welcome: welcome,
            ComposerText: composerText,
            ComposerCursor: composerCursor,
            TimelineEmpty: timelineEmpty,
            ChatLinesEmpty: chatLinesEmpty,
            ShellSupportsShell: shellSupportsShell,
            HasActivePanel: hasActivePanel,
            ShellPageActive: shellPageActive,
            ShellModeIsWelcome: shellModeIsWelcome,
            WindowFocused: windowFocused,
            ReducedMotion: reducedMotion,
            KittyInlineImage: kittyInlineImage,
            ImagesEnabled: imagesEnabled,
            NonInputOverlay: nonInputOverlay,
            ConnectionBanner: connectionBanner,
            NowMs: nowMs,
            LastSceneBucket: lastSceneBucket);

    [Test]
    public async Task ApplySettings_FoldsConfigAndCapturesFirstRunHistory()
    {
        UiSettings settings = UiSettings.Default with
        {
            WelcomeScene = "drowned-keeper",
            MascotCandidate = "seal",
            WelcomeBackdrop = WelcomeBackdropMode.Matrix,
            WelcomeEffects = WelcomeEffectsMode.Light,
            WelcomeTransition = WelcomeTransitionStyle.Wipe,
            Hints = false,
        };

        WelcomeUiState first = Step(WelcomeUiState.Empty, SettingsMsg(settings, lastScene: string.Empty, startup: true));
        await Assert.That(first.SceneSetting).IsEqualTo("drowned-keeper");
        await Assert.That(first.MascotCandidate).IsEqualTo("seal");
        await Assert.That(first.Backdrop).IsEqualTo(WelcomeBackdropMode.Matrix);
        await Assert.That(first.Effects).IsEqualTo(WelcomeEffectsMode.Light);
        await Assert.That(first.Transition).IsEqualTo(WelcomeTransitionStyle.Wipe);
        await Assert.That(first.HintsEnabled).IsFalse();
        await Assert.That(first.IsFirstRun).IsTrue();
        await Assert.That(first.IsWelcomeBack).IsFalse();

        WelcomeUiState returning = Step(WelcomeUiState.Empty, SettingsMsg(settings, lastScene: "seal-night-tide", startup: true));
        await Assert.That(returning.IsFirstRun).IsFalse();
        await Assert.That(returning.IsWelcomeBack).IsTrue();

        // A later non-startup settings update must not rewrite launch history.
        WelcomeUiState updated = Step(first, SettingsMsg(settings with { Hints = true }, lastScene: "beacon-heart", startup: false));
        await Assert.That(updated.IsFirstRun).IsTrue();
        await Assert.That(updated.HintsEnabled).IsTrue();
        await Assert.That(updated.LastScene).IsEqualTo("beacon-heart");
    }

    [Test]
    public async Task SceneResolved_AndSplashLifecycle_AreNoOpsWhenUnchanged()
    {
        WelcomeUiState state = Step(
            WelcomeUiState.Empty,
            new WelcomeMsg.SceneResolved(WelcomeSceneChoice.DrownedKeeper, "drowned-keeper"));
        await Assert.That(state.ResolvedScene).IsEqualTo(WelcomeSceneChoice.DrownedKeeper);
        await Assert.That(state.ResolvedSceneWire).IsEqualTo("drowned-keeper");
        await Assert.That(state.LastScene).IsEqualTo("drowned-keeper");

        WelcomeUiState same = Step(state, new WelcomeMsg.SceneResolved(WelcomeSceneChoice.DrownedKeeper, "drowned-keeper"));
        await Assert.That(ReferenceEquals(same, state)).IsTrue();

        WelcomeUiState splash = Step(state, new WelcomeMsg.EnableSplash("banner", "model: a/b"));
        await Assert.That(splash.SplashEnabled).IsTrue();
        await Assert.That(splash.Banner).IsEqualTo("banner");
        await Assert.That(splash.ModelLine).IsEqualTo("model: a/b");
        WelcomeUiState sameSplash = Step(splash, new WelcomeMsg.EnableSplash("banner", "model: a/b"));
        await Assert.That(ReferenceEquals(sameSplash, splash)).IsTrue();

        WelcomeUiState painted = Step(splash, new WelcomeMsg.SetStagePainted(true));
        await Assert.That(painted.StagePainted).IsTrue();
        await Assert.That(ReferenceEquals(Step(painted, new WelcomeMsg.SetStagePainted(true)), painted)).IsTrue();
        await Assert.That(Step(painted, new WelcomeMsg.SetStagePainted(false)).StagePainted).IsFalse();

        WelcomeUiState disabled = Step(painted, new WelcomeMsg.SetTransitionEnabled(false));
        await Assert.That(disabled.TransitionEnabled).IsFalse();
        await Assert.That(ReferenceEquals(Step(disabled, new WelcomeMsg.SetTransitionEnabled(false)), disabled)).IsTrue();
    }

    [Test]
    public async Task ResetAndHydrate_PreserveWelcomeSlice()
    {
        WelcomeUiState welcome = Step(
            Step(
                WelcomeUiState.Empty,
                new WelcomeMsg.SceneResolved(WelcomeSceneChoice.HermitSignal, "hermit-signal")),
            new WelcomeMsg.EnableSplash("banner", "model: x/y"));
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty.AddLine(Harbor.Abstractions.Models.ChatRole.User, "hi"),
            Welcome = welcome,
        };

        HarborUiState reset = HarborChatReducer.Update(state, new HarborAppMsg.Reset()).State;
        await Assert.That(reset.Welcome).IsEqualTo(welcome);
        await Assert.That(reset.Welcome.SplashEnabled).IsTrue();
        await Assert.That(reset.Welcome.ResolvedScene).IsEqualTo(WelcomeSceneChoice.HermitSignal);

        HarborUiState hydrated = HarborChatReducer.Update(
            state,
            new HarborAppMsg.HydrateSession("model", "provider", "code", [])).State;
        await Assert.That(hydrated.Welcome).IsEqualTo(welcome);
    }

    [Test]
    public async Task Controller_AppliesSettingsAndReportsChangedLastSceneWire()
    {
        var store = HarborAppReducer.CreateStore();
        var controller = new WelcomeController(store);
        UiSettings pinned = UiSettings.Default with
        {
            WelcomeScene = "drowned-keeper",
            WelcomeBackdrop = WelcomeBackdropMode.Fireplace,
            WelcomeEffects = WelcomeEffectsMode.Off,
        };

        controller.ApplySettings(pinned with { LastWelcomeScene = string.Empty }, startup: true);
        await Assert.That(store.State.Welcome.Backdrop).IsEqualTo(WelcomeBackdropMode.Fireplace);
        await Assert.That(store.State.Welcome.Effects).IsEqualTo(WelcomeEffectsMode.Off);

        string? wire = controller.ResolveScene(pinned, seed: 7);
        await Assert.That(wire).IsEqualTo("drowned-keeper");
        await Assert.That(controller.State.ResolvedScene).IsEqualTo(WelcomeSceneChoice.DrownedKeeper);
        await Assert.That(controller.State.LastScene).IsEqualTo("drowned-keeper");

        // Persisting the wire into settings makes the next resolve a no-op.
        string? same = controller.ResolveScene(pinned with { LastWelcomeScene = wire! }, seed: 7);
        await Assert.That(same).IsNull();

        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        string? pinnedWire = controller.ResolveScene(pinned, rng);
        await Assert.That(pinnedWire).IsEqualTo("drowned-keeper");

        controller.SetTransitionEnabled(false);
        await Assert.That(controller.State.TransitionEnabled).IsFalse();
        controller.SetTransitionEnabled(false);
        await Assert.That(controller.State.TransitionEnabled).IsFalse();
        controller.SetStagePainted(true);
        await Assert.That(controller.State.StagePainted).IsTrue();
        controller.SetStagePainted(true);
        await Assert.That(controller.State.StagePainted).IsTrue();
    }

    [Test]
    public async Task Projection_ComputesStageLifecycleAndInputCard()
    {
        WelcomeUiState welcome = new()
        {
            SplashEnabled = true,
            ResolvedScene = WelcomeSceneChoice.BosunNightWatch,
            Backdrop = WelcomeBackdropMode.Matrix,
            Effects = WelcomeEffectsMode.Light,
            Transition = WelcomeTransitionStyle.Iris,
            ModelLine = "model: test/model",
            Banner = "banner",
        };

        WelcomeStageProjection projection = WelcomeProjection.Project(
            Inputs(welcome, composerText: "hello", composerCursor: 5, connectionBanner: "reconnecting"));
        await Assert.That(projection.Active).IsTrue();
        await Assert.That(projection.StageActive).IsTrue();
        await Assert.That(projection.StageAnimating).IsTrue();
        await Assert.That(projection.KittyOwnsStage).IsFalse();
        await Assert.That(projection.FrameDue).IsTrue();
        await Assert.That(projection.Leaving).IsFalse();
        await Assert.That(projection.Scene).IsEqualTo(WelcomeSceneChoice.BosunNightWatch);
        await Assert.That(projection.SceneWire).IsEqualTo("bosun-night-watch");
        await Assert.That(projection.SceneBucket).IsEqualTo(0L);
        await Assert.That(projection.Input.Text).IsEqualTo("hello");
        await Assert.That(projection.Input.Cursor).IsEqualTo(5);
        await Assert.That(projection.Input.ModelLine).IsEqualTo("model: test/model");
        await Assert.That(projection.Input.Hints).IsEqualTo("reconnecting");
        await Assert.That(projection.Input.Placeholder).IsEqualTo(WelcomeInputDefaults.Placeholder);
        await Assert.That(projection.Input.Focused).IsTrue();
        await Assert.That(projection.Input.Visible).IsTrue();
        await Assert.That(projection.Input.IsEmpty).IsFalse();
        await Assert.That(projection.TransitionPlan.Animated).IsTrue();
        await Assert.That(projection.TransitionPlan.Style).IsEqualTo(WelcomeTransitionStyle.Iris);
        await Assert.That(projection.IsFirstRun).IsTrue();
        await Assert.That(projection.IsWelcomeBack).IsFalse();

        // Overlay blurs the input and hides Kitty tiles; hints fall back to defaults.
        WelcomeStageProjection overlay = WelcomeProjection.Project(
            Inputs(welcome with { HintsEnabled = false }, kittyInlineImage: true, nonInputOverlay: true));
        await Assert.That(overlay.KittyTilesAvailable).IsFalse();
        await Assert.That(overlay.Input.Focused).IsFalse();
        await Assert.That(overlay.Input.Hints).IsEmpty();

        // Shell page active hides the stage; timeline content leaves welcome.
        WelcomeStageProjection page = WelcomeProjection.Project(Inputs(welcome, shellPageActive: true));
        await Assert.That(page.Active).IsTrue();
        await Assert.That(page.StageActive).IsFalse();
        await Assert.That(page.StageAnimating).IsFalse();

        WelcomeStageProjection leaving = WelcomeProjection.Project(
            Inputs(welcome, timelineEmpty: false, shellModeIsWelcome: true));
        await Assert.That(leaving.Active).IsFalse();
        await Assert.That(leaving.Leaving).IsTrue();

        // Reduced motion freezes animation and turns the transition plan static.
        WelcomeStageProjection reduced = WelcomeProjection.Project(Inputs(welcome, reducedMotion: true));
        await Assert.That(reduced.StageAnimating).IsFalse();
        await Assert.That(reduced.FrameDue).IsFalse();
        await Assert.That(reduced.TransitionPlan.Animated).IsFalse();
        await Assert.That(reduced.TransitionPlan.DurationMs).IsEqualTo(0f);

        // Kitty ownership refreshes once per scene bucket.
        WelcomeStageProjection kitty = WelcomeProjection.Project(
            Inputs(welcome, nowMs: 100, kittyInlineImage: true, lastSceneBucket: WelcomeProjection.SceneBucketOf(100)));
        await Assert.That(kitty.KittyOwnsStage).IsTrue();
        await Assert.That(kitty.FrameDue).IsFalse();
        WelcomeStageProjection kittyNext = WelcomeProjection.Project(
            Inputs(welcome, nowMs: 134, kittyInlineImage: true, lastSceneBucket: WelcomeProjection.SceneBucketOf(100)));
        await Assert.That(kittyNext.FrameDue).IsTrue();
    }

    [Test]
    public async Task ProjectionCache_KeysOnStateRevisionGeometryComposerClockAndFocus()
    {
        WelcomeUiState welcome = new() { SplashEnabled = true, ModelLine = "model: a/b" };
        WelcomeProjectionInputs inputs = Inputs(welcome, revision: 1, nowMs: 33);
        var cache = new WelcomeProjectionCache();

        WelcomeStageProjection first = cache.Project(inputs);
        await Assert.That(cache.MissCount).IsEqualTo(1);
        await Assert.That(cache.Project(inputs)).IsEqualTo(first);
        await Assert.That(cache.MissCount).IsEqualTo(1);

        // Within one 33 ms bucket the cached projection stays valid.
        await Assert.That(cache.Project(inputs with { NowMs = 65 })).IsEqualTo(first);
        await Assert.That(cache.MissCount).IsEqualTo(1);

        await Assert.That(cache.Project(inputs with { NowMs = 66 }).SceneBucket).IsEqualTo(2L);
        await Assert.That(cache.MissCount).IsEqualTo(2);

        _ = cache.Project(inputs with { Revision = 2 });
        _ = cache.Project(inputs with { Cols = 80 });
        _ = cache.Project(inputs with { Rows = 24 });
        _ = cache.Project(inputs with { Welcome = welcome with { ModelLine = "model: c/d" } });
        _ = cache.Project(inputs with { ComposerText = "x" });
        _ = cache.Project(inputs with { ComposerCursor = 1 });
        _ = cache.Project(inputs with { WindowFocused = false });
        _ = cache.Project(inputs with { NonInputOverlay = true });
        _ = cache.Project(inputs with { ConnectionBanner = "retry" });
        _ = cache.Project(inputs with { KittyInlineImage = true });
        await Assert.That(cache.MissCount).IsEqualTo(12);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task ProjectionCache_SteadyHit_AllocatesNothing()
    {
        WelcomeUiState welcome = new()
        {
            SplashEnabled = true,
            ModelLine = "model: test/model",
            ResolvedScene = WelcomeSceneChoice.Transmission01,
        };
        WelcomeProjectionInputs inputs = Inputs(welcome, revision: 1, nowMs: 100, composerText: "hello", connectionBanner: "note");
        var cache = new WelcomeProjectionCache();
        _ = cache.Project(inputs);

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2_000; i++)
        {
            _ = cache.Project(inputs);
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(cache.MissCount).IsEqualTo(1);
        await Assert.That(after - before).IsEqualTo(0)
            .Because("a steady welcome projection cache hit must not allocate");
    }

    [Test]
    public async Task TransitionTiming_ClampsAndHonorsReducedMotionAndEnable()
    {
        await Assert.That(WelcomeTransitionTiming.ClampDuration(100f)).IsEqualTo(600f);
        await Assert.That(WelcomeTransitionTiming.ClampDuration(5000f)).IsEqualTo(900f);
        await Assert.That(WelcomeTransitionTiming.ClampDuration(750f)).IsEqualTo(750f);

        WelcomeTransitionPlan defaultPlan = WelcomeTransitionTiming.Plan(
            WelcomeTransitionStyle.Dissolve, reducedMotion: false, enabled: true);
        await Assert.That(defaultPlan.Animated).IsTrue();
        await Assert.That(defaultPlan.DurationMs).IsEqualTo(750f);
        await Assert.That(defaultPlan.Style).IsEqualTo(WelcomeTransitionStyle.Dissolve);

        WelcomeTransitionPlan reduced = WelcomeTransitionTiming.Plan(
            WelcomeTransitionStyle.Wipe, reducedMotion: true, enabled: true);
        await Assert.That(reduced.Animated).IsFalse();
        await Assert.That(reduced.ReducedMotion).IsTrue();
        await Assert.That(reduced.DurationMs).IsEqualTo(0f);

        WelcomeTransitionPlan disabled = WelcomeTransitionTiming.Plan(
            WelcomeTransitionStyle.Iris, reducedMotion: false, enabled: false);
        await Assert.That(disabled.Animated).IsFalse();
        await Assert.That(disabled.Enabled).IsFalse();
        await Assert.That(disabled.DurationMs).IsEqualTo(0f);
    }

    [Test]
    public async Task StateAndProjection_DoNotLeakSecretSentinel()
    {
        const string sentinel = "sk-WELCOME-SENTINEL-DO-NOT-LEAK";
        var secrets = new ProviderAuthSecretBuffer();
        secrets.AppendSanitized(sentinel);

        WelcomeUiState welcome = new()
        {
            SplashEnabled = true,
            ModelLine = "model: safe/model",
            ResolvedScene = WelcomeSceneChoice.BeaconHeart,
        };
        WelcomeStageProjection projection = WelcomeProjection.Project(Inputs(welcome));

        await Assert.That(welcome.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(projection.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(secrets.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
    }
}
