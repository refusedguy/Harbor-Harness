using CSharpFunctionalExtensions;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public sealed class MascotBrandCustomizationTests
{
    private static MascotPackSpec DemoSpec(string id = "custom-demo") => new()
    {
        Id = id,
        Name = "Harbor Otter",
        FooterGlyphs = ["[o_o]", "[-_-]"],
        PalettePrimaryHex = "#38BDF8",
        PaletteAccentHex = "#F59E0B",
        PaletteBodyHex = "#E2E8F0",
        LightDirection = "top-left",
        LightIntensity = 0.7,
        States =
        [
            new MascotStateSpec
            {
                State = MascotPackState.Idle,
                Fps = 4,
                Frames =
                [
                    new MascotFrameSpec
                    {
                        Lines = [" ▄▄▄▄ ", "▐ ● ● ▌"],
                        Colors = new Dictionary<string, string> { ["●"] = "#E2E8F0" },
                    },
                    new MascotFrameSpec
                    {
                        Lines = [" ▄▄▄▄ ", "▐ - - ▌"],
                        Colors = new Dictionary<string, string> { ["-"] = "#E2E8F0" },
                    },
                ],
            },
            new MascotStateSpec
            {
                State = MascotPackState.Boop,
                Fps = 10,
                Frames =
                [
                    new MascotFrameSpec
                    {
                        Lines = [" ▄▄▄▄ ", "▐ ♥ ♥ ▌"],
                        Colors = new Dictionary<string, string> { ["♥"] = "#F59E0B" },
                    },
                ],
            },
        ],
        Quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new Dictionary<string, IReadOnlyList<string>>
            {
                ["boop"] = ["Boop! Otter approved."],
            },
            ["ru"] = new Dictionary<string, IReadOnlyList<string>>
            {
                ["boop"] = ["Буп! Выдра одобряет."],
            },
            ["es"] = new Dictionary<string, IReadOnlyList<string>>
            {
                ["boop"] = ["¡Boop! Nutria aprobada."],
            },
        },
    };

    private static void Step(UiDebugSession session, UiDebugStep step)
    {
        Result<Maybe<UiDebugSnapshot>> result = session.Apply(step);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }
    }

    private static UiDebugSnapshot Frame(UiDebugSession session)
    {
        Result<Maybe<UiDebugSnapshot>> result = session.Apply(new UiDebugStep("frame"));
        if (result.IsFailure || result.Value.HasNoValue)
        {
            throw new InvalidOperationException(result.IsFailure ? result.Error : "no frame");
        }

        return result.Value.Value;
    }

    private static bool Intersects(UiDebugRect a, UiDebugRect b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.X < b.X + b.Width
        && a.X + a.Width > b.X
        && a.Y < b.Y + b.Height
        && a.Y + a.Height > b.Y;

    [Test]
    public async Task Baker_CustomPack_BakesStatesColorsAndLocalesOnce()
    {
        Result<MascotPack> baked = MascotPackBaker.Bake(DemoSpec());

        await Assert.That(baked.IsSuccess).IsTrue();
        MascotPack pack = baked.Value;
        await Assert.That(pack.IsBuiltIn).IsFalse();
        await Assert.That(pack.Id).IsEqualTo("custom-demo");
        await Assert.That(pack.FooterGlyphs.Count).IsEqualTo(2);
        MascotCanvasTrack? idle = pack.TrackFor(MascotPackState.Idle);
        await Assert.That(idle).IsNotNull();
        await Assert.That(idle!.Frames.Length).IsEqualTo(2);
        await Assert.That(idle.Fps).IsEqualTo(4);
        await Assert.That(pack.TrackFor(MascotPackState.Boop)!.Frames.Length).IsEqualTo(1);
        await Assert.That(pack.Quips.ContainsKey("es")).IsTrue();
        await Assert.That(pack.Quips["es"]["boop"][0]).Contains("Nutria");
    }

    [Test]
    public async Task SpeechBubbleAndCanvas_PaintWithinReservedRects()
    {
        var bubble = new SpeechBubble();
        bubble.Set("A short one line quip", 30);
        await Assert.That(bubble.IsVisible).IsTrue();
        await Assert.That(bubble.Lines.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(bubble.Lines.Count).IsLessThanOrEqualTo(2);
        var buffer = TestRender.Buffer(40, 10);
        Cell panelCell = Cell.From(new System.Text.Rune(' '), new CellStyle(bg: GenericPalette.Panel));
        buffer.FillAll(panelCell);
        bubble.Paint(buffer, new Rect(1, 1, 30, 4));
        await Assert.That(bubble.LastRect.Width).IsGreaterThan(0);
        await Assert.That(bubble.LastRect.X).IsEqualTo(1);
        await Assert.That(bubble.LastRect.Y).IsEqualTo(1);
        Cell frameCell = buffer.Get(bubble.LastRect.X, bubble.LastRect.Y);
        await Assert.That(PackedColor.FromRaw(frameCell.Bg)).IsEqualTo(PackedColor.Rgb(0x0B, 0x10, 0x18));
        Cell textCell = buffer.Get(bubble.LastRect.X + 1, bubble.LastRect.Y + 1);
        await Assert.That(PackedColor.FromRaw(textCell.Fg)).IsEqualTo(PackedColor.Rgb(0xF8, 0xFA, 0xFC));
        await Assert.That(PackedColor.FromRaw(textCell.Bg)).IsEqualTo(PackedColor.Rgb(0x0B, 0x10, 0x18));

        MascotCanvasFrame frame = MascotPack.Seal.TrackFor(MascotPackState.Idle)!.Frames[0];
        var canvas = new MascotCanvas { Frame = frame, Center = true };
        canvas.Paint(buffer, new Rect(2, 2, 20, 6));
        await Assert.That(canvas.LastRect.Width).IsEqualTo(frame.Width);
        await Assert.That(canvas.LastRect.X).IsGreaterThanOrEqualTo(2);
        await Assert.That(canvas.LastRect.Right).IsLessThanOrEqualTo(22);
        await Assert.That(canvas.LastRect.Bottom).IsLessThanOrEqualTo(8);
    }

    [Test]
    public async Task Baker_PresetAppliesPaletteAndLightOverrides()
    {
        var overridden = new MascotPackSpec
        {
            Id = "red-seal",
            Name = "Red Seal",
            FooterGlyphs = ["( •ᴥ• )"],
            Preset = "seal",
            PalettePrimaryHex = "#FF0000",
            PaletteAccentHex = "#00FF00",
            PaletteBodyHex = "#0000FF",
            LightDirection = "none",
        };

        Result<MascotPack> baked = MascotPackBaker.Bake(overridden);

        await Assert.That(baked.IsSuccess).IsTrue();
        MascotPack pack = baked.Value;
        for (int state = 0; state < MascotBakeLimits.StateCount; state++)
        {
            await Assert.That(pack.Tracks[state]).IsNotNull();
        }

        MascotCanvasFrame customFrame = pack.TrackFor(MascotPackState.Idle)!.Frames[0];
        MascotCanvasFrame defaultFrame = MascotPack.Seal.TrackFor(MascotPackState.Idle)!.Frames[0];
        await Assert.That(FrameColorsDiffer(customFrame, defaultFrame)).IsTrue();
    }

    private static bool FrameColorsDiffer(MascotCanvasFrame left, MascotCanvasFrame right)
    {
        int count = Math.Min(left.Cells.Length, right.Cells.Length);
        for (int i = 0; i < count; i++)
        {
            if (left.Cells[i].Color != right.Cells[i].Color)
            {
                return true;
            }
        }
        return false;
    }

    [Test]
    public async Task Baker_RejectsOversizedFrameCount()
    {
        var frames = new List<MascotFrameSpec>();
        for (int i = 0; i <= MascotBakeLimits.MaxFramesPerState; i++)
        {
            frames.Add(new MascotFrameSpec { Lines = ["x"] });
        }

        var spec = new MascotPackSpec
        {
            Id = "big",
            Name = "Big",
            States = [new MascotStateSpec { State = MascotPackState.Idle, Frames = frames }],
        };

        Result<MascotPack> baked = MascotPackBaker.Bake(spec);
        await Assert.That(baked.IsFailure).IsTrue();
    }

    [Test]
    public async Task MascotQuips_ThresholdsCooldownAndAutoHide_UseInjectedClock()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var quips = new MascotQuips(MascotQuipMode.En, "en", MascotPack.BuiltIn, clock);

        await Assert.That(quips.OnCacheHit(85)).IsFalse();
        await Assert.That(quips.OnCacheHit(86)).IsTrue();
        await Assert.That(quips.IsVisible).IsTrue();
        await Assert.That(quips.OnCacheHit(95)).IsFalse();
        await Assert.That(quips.CurrentText).Contains("86");

        clock.AdvanceMs(MascotQuips.AutoHideMs);
        await Assert.That(quips.IsVisible).IsFalse();

        clock.AdvanceMs(MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnContextUsage(80)).IsFalse();
        await Assert.That(quips.OnContextUsage(81)).IsTrue();
        await Assert.That(quips.CurrentText).Contains("81");

        clock.AdvanceMs(MascotQuips.AutoHideMs);
        clock.AdvanceMs(MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnSubagents(3)).IsTrue();
        await Assert.That(quips.CurrentText).Contains("3");

        clock.AdvanceMs(MascotQuips.AutoHideMs);
        await Assert.That(quips.OnWaiting(12_000)).IsFalse();
        await Assert.That(quips.OnWaiting(12_001)).IsTrue();
    }

    [Test]
    public async Task MascotQuips_LocalePackAndOffMode()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        MascotPack pack = MascotPackBaker.Bake(DemoSpec()).Value;
        var custom = new MascotQuips(MascotQuipMode.En, "es", pack, clock);
        await Assert.That(custom.Trigger(MascotQuipEvent.Boop, 0, true)).IsTrue();
        await Assert.That(custom.Language).IsEqualTo("es");
        await Assert.That(custom.CurrentText).Contains("Nutria");

        var memes = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(memes.Trigger(MascotQuipEvent.Boop, 0, true)).IsTrue();
        await Assert.That(memes.Language).IsEqualTo("ru-memes");

        var off = new MascotQuips(MascotQuipMode.Off, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(off.Trigger(MascotQuipEvent.Boop, 0, true)).IsFalse();

        var events = new MascotQuips(MascotQuipMode.En, "en", MascotPack.BuiltIn, clock);
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnPermissionRequest()).IsTrue();
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnConnectionLost()).IsTrue();
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnConnectionRestored()).IsTrue();
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnUndo()).IsTrue();
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnAbort()).IsTrue();
        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(events.OnError()).IsTrue();
    }

    [Test]
    public async Task Baker_CustomSdfModel_MarksPackAsThreeD()
    {
        var spec = new MascotPackSpec
        {
            Id = "sdf-demo",
            Name = "SDF Demo",
            SdfModel = new MascotSdfModel
            {
                Primitives =
                [
                    new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Sphere, R1 = 0.4f, ColorR = 1f },
                ],
                Water = false,
            },
        };

        Result<MascotPack> baked = MascotPackBaker.Bake(spec);

        await Assert.That(baked.IsSuccess).IsTrue();
        MascotPack pack = baked.Value;
        await Assert.That(pack.IsThreeD).IsTrue();
        await Assert.That(pack.SdfModel).IsNotNull();
        await Assert.That(pack.SdfModel!.Primitives.Length).IsEqualTo(1);
        await Assert.That(pack.SdfModel.Water).IsFalse();
        await Assert.That(MascotPack.BosunCat.Id).IsEqualTo("bosun-cat");
        await Assert.That(MascotPack.HermitShell.Id).IsEqualTo("hermit-shell");
        await Assert.That(MascotPack.ForCandidateName("bosun-cat").Id).IsEqualTo("bosun-cat");
        await Assert.That(MascotPack.ForCandidateName("hermit-shell").Id).IsEqualTo("hermit-shell");
    }

    [Test]
    public async Task MascotQuips_NewEventsPlaceholdersToolClassificationAndAntiRepeat()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var quips = new MascotQuips(MascotQuipMode.En, "en", MascotPack.BuiltIn, clock);

        await Assert.That(quips.OnTool("read_file")).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.ToolRead);
        await Assert.That(quips.CurrentText).Contains("read_file");

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnTool("edit")).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.ToolEdit);

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnTool("bash")).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.ToolBash);

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnCompacting()).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.Compacting);

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnDealWithIt()).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.DealWithIt);

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnApprovalRequest("apply_patch")).IsTrue();
        await Assert.That(quips.CurrentText).Contains("apply_patch");

        clock.AdvanceMs(MascotQuips.AutoHideMs + MascotQuips.EventCooldownMs);
        await Assert.That(quips.OnCacheHit(93)).IsTrue();
        await Assert.That(quips.CurrentText).Contains("93");
        await Assert.That(quips.CurrentText).Contains("%");

        var memes = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        string first = string.Empty;
        for (int i = 0; i < 3; i++)
        {
            await Assert.That(memes.Trigger(MascotQuipEvent.ToolEdit, 0, true)).IsTrue();
            if (i == 0)
                first = memes.CurrentText;
            else
                await Assert.That(memes.CurrentText).IsNotEqualTo(first);
        }

        await Assert.That(MascotQuips.ClassifyTool("web_fetch")).IsEqualTo(MascotQuipEvent.ToolRead);
        await Assert.That(MascotQuips.ClassifyTool("notebook")).IsEqualTo(MascotQuipEvent.ToolEdit);
        await Assert.That(MascotQuips.ClassifyTool("shell")).IsEqualTo(MascotQuipEvent.ToolBash);
        await Assert.That(MascotQuips.ClassifyTool("task")).IsEqualTo(MascotQuipEvent.Working);
    }

    [Test]
    public async Task MascotQuips_RuMemes_IncludesOwnerMandatoryPhrasesAndPlaceholders()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var welcome = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(welcome.OnWelcome()).IsTrue();
        await Assert.That(welcome.CurrentText).IsEqualTo("Швартовы отданы. Что сегодня чиним, а что сносим?");

        var cache = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(cache.OnCacheHit(93)).IsTrue();
        await Assert.That(cache.CurrentText).Contains("93%");
        await Assert.That(cache.CurrentText).Contains("шаурму");

        var context = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(context.OnContextUsage(87)).IsTrue();
        await Assert.That(context.CurrentText).Contains("node_modules");
        await Assert.That(context.CurrentText).Contains("87%");

        var subagents = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(subagents.OnSubagents(4)).IsTrue();
        await Assert.That(subagents.CurrentText).Contains("4");

        var approval = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(approval.OnApprovalRequest("apply_patch")).IsTrue();
        await Assert.That(approval.CurrentText).Contains("apply_patch");

        var deal = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(deal.OnDealWithIt()).IsTrue();
        await Assert.That(deal.CurrentText).IsEqualTo("Окей, бро, погнали на стиле 😎");

        var tool = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, clock);
        await Assert.That(tool.OnTool("write")).IsTrue();
        await Assert.That(tool.LastEvent).IsEqualTo(MascotQuipEvent.ToolEdit);
        await Assert.That(tool.CurrentText).Contains("Варим патч");
    }

    [Test]
    public async Task MascotQuips_NightEasterEgg_FiresOnlyInEarlyMorningWindow()
    {
        var nightClock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 2, 30, 0, TimeSpan.Zero));
        var quips = new MascotQuips(MascotQuipMode.En, "en", MascotPack.BuiltIn, nightClock);
        quips.Tick(waiting: false);

        await Assert.That(quips.IsVisible).IsTrue();
        await Assert.That(quips.LastEvent).IsEqualTo(MascotQuipEvent.Night);
        await Assert.That(MascotQuips.IsNightWindow(2)).IsTrue();
        await Assert.That(MascotQuips.IsNightWindow(5)).IsFalse();
    }

    [Test]
    public async Task WelcomeSplash_RectsStayInsideTimeline_AndCollapseOnFirstMessage()
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(composer, status, includeSidebar: true, mascotMode: MascotMode.Panel);
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        Result<MascotPack> baked = MascotPackBaker.Bake(DemoSpec());
        MascotPack pack = baked.IsSuccess ? baked.Value : MascotPack.Seal;
        var quips = new MascotQuips(MascotQuipMode.En, "es", pack, clock);
        _ = quips.Trigger(MascotQuipEvent.Boop, 0, true);
        MascotPanel mascotPanel = screen.Mascot ?? throw new InvalidOperationException("missing mascot panel");
        mascotPanel.Pack = pack;
        mascotPanel.Quips = quips;
        var welcome = screen.Timeline.Welcome;
        welcome.Enabled = true;
        welcome.Pack = pack;
        welcome.Quips = quips;
        welcome.ModelLine = "model: mock/test-model";

        var buffer = TestRender.Buffer(140, 40);
        screen.Tree.Solve(140, 40);
        foreach (Panel panel in screen.Tree.Panels)
        {
            panel.Paint(buffer);
        }

        Rect timelineRect = screen.Timeline.Rect;
        await Assert.That(welcome.Visible).IsTrue();
        Rect[] rects = [welcome.HeaderRect, welcome.MascotRect, welcome.BubbleRect, welcome.CheatSheetRect, welcome.BannerRect];
        foreach (Rect rect in rects)
        {
            await Assert.That(rect.Width > 0 && rect.Height > 0).IsTrue();
            await Assert.That(rect.X >= timelineRect.X && rect.Right <= timelineRect.Right).IsTrue();
            await Assert.That(rect.Y >= timelineRect.Y && rect.Bottom <= timelineRect.Bottom).IsTrue();
        }

        for (int i = 0; i < rects.Length; i++)
        {
            for (int j = i + 1; j < rects.Length; j++)
            {
                bool overlap = rects[i].X < rects[j].Right && rects[i].Right > rects[j].X
                    && rects[i].Y < rects[j].Bottom && rects[i].Bottom > rects[j].Y;
                await Assert.That(overlap).IsFalse();
            }
        }

        string art = TestRender.Art(buffer);
        await Assert.That(welcome.HeaderRect.Height).IsEqualTo(5);
        await Assert.That(art.Contains('▛') || art.Contains('▜') || art.Contains('▐')).IsTrue();
        await Assert.That(art).DoesNotContain("█  █  ██");
        await Assert.That(art.ToUpperInvariant()).Contains("HARBOR");
        await Assert.That(art).Contains("@file");
        await Assert.That(art).Contains("Ctrl+P");
        await Assert.That(art).Contains("Ctrl+X");
        await Assert.That(art).Contains("/undo");
        await Assert.That(art).Contains("model: mock/test-model");

        screen.Timeline.Timeline.Append(new UserBlock("first message"));
        screen.Tree.Solve(140, 40);
        buffer = TestRender.Buffer(140, 40);
        foreach (Panel panel in screen.Tree.Panels)
        {
            panel.Paint(buffer);
        }

        await Assert.That(welcome.Visible).IsFalse();
        await Assert.That(TestRender.Art(buffer)).DoesNotContain("HARBOR");
    }

    [Test]
    public async Task WorkingMascot_SitsAtBottomOfSidebar_AndCollapsesOnNarrowScreens()
    {
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        var screen = ChatScreen.Build(
            composer,
            status,
            includeSidebar: true,
            mascotMode: MascotMode.Panel,
            timeProvider: new ManualTimeProvider());
        screen.Tree.Solve(140, 40);
        MascotPanel mascotPanel = screen.Mascot ?? throw new InvalidOperationException("missing mascot panel");
        SideBarPanel sidebarPanel = screen.Sidebar ?? throw new InvalidOperationException("missing sidebar");
        await Assert.That(mascotPanel.IsVisible).IsTrue();
        Rect mascot = mascotPanel.Rect;
        Rect sidebar = sidebarPanel.Rect;
        await Assert.That(mascot.X).IsEqualTo(sidebar.X);
        await Assert.That(mascot.Width).IsEqualTo(sidebar.Width);
        await Assert.That(mascot.Y).IsGreaterThanOrEqualTo(sidebar.Y);
        await Assert.That(mascot.Height).IsGreaterThanOrEqualTo(3);

        screen.Tree.Solve(80, 24);
        await Assert.That(screen.Mascot.Rect.Height).IsEqualTo(0);
    }

    [Test]
    public async Task UiDebug_SplashAndWorkingBubble_NeverOverlapChatSidebarOrOverlays()
    {
        Result<MascotPack> baked = MascotPackBaker.Bake(DemoSpec());
        MascotPack pack = baked.Value;
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: false,
            Mascot: "3d",
            Welcome: true,
            Quips: "en",
            QuipLocale: "es",
            Provider: "kilocode",
            Model: "test/model",
            Agent: "code",
            Steps: Array.Empty<UiDebugStep>());
        using var session = new UiDebugSession(scenario, pack);
        UiDebugSnapshot splash = Frame(session);
        UiDebugWelcome splashWelcome = splash.Welcome ?? throw new InvalidOperationException("missing welcome snapshot");
        UiDebugQuip splashQuip = splash.Quip ?? throw new InvalidOperationException("missing quip snapshot");
        await Assert.That(splashWelcome.Visible).IsTrue();
        await Assert.That(splashQuip.PackId).IsEqualTo("custom-demo");
        await Assert.That(splashQuip.Visible).IsTrue();
        await Assert.That(splashQuip.BubbleRect.Width).IsGreaterThan(0);
        await AssertNoOverlapWithReservedChrome(splash, splashQuip.BubbleRect);

        Step(session, new UiDebugStep("quip", Name: "boop"));
        Step(session, new UiDebugStep("frame"));
        Step(session, new UiDebugStep("history", Messages:
        [
            new UiDebugMessage("user", "hello", "u1"),
            new UiDebugMessage("assistant", "world", "a1"),
        ]));
        Step(session, new UiDebugStep("tick", Ms: 6000));
        Step(session, new UiDebugStep("quip", Name: "subagents", Count: 2));
        UiDebugSnapshot working = Frame(session);
        UiDebugWelcome workingWelcome = working.Welcome ?? throw new InvalidOperationException("missing welcome snapshot");
        UiDebugQuip workingQuip = working.Quip ?? throw new InvalidOperationException("missing quip snapshot");
        await Assert.That(workingWelcome.Visible).IsFalse();
        await Assert.That(workingQuip.Visible).IsTrue();
        await Assert.That(workingQuip.BubbleRect.Width).IsGreaterThan(0);
        await AssertNoOverlapWithReservedChrome(working, workingQuip.BubbleRect);
        UiDebugPanel? mascotPanel = working.Panels.FirstOrDefault(p => p.Kind == "mascot" && p.Visible);
        await Assert.That(mascotPanel).IsNotNull();
        await Assert.That(Intersects(workingQuip.BubbleRect, mascotPanel!.Rect)).IsTrue();

        Step(session, new UiDebugStep("mascotPack", Name: "builtin"));
        Step(session, new UiDebugStep("frame"));
        UiDebugSnapshot switched = Frame(session);
        UiDebugQuip switchedQuip = switched.Quip ?? throw new InvalidOperationException("missing quip snapshot");
        await Assert.That(switchedQuip.PackId).IsEqualTo("builtin");
    }

    [Test]
    public async Task MascotQuips_SubagentsPluralizationAndCandidateVoice()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));

        var one = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.Portopus, clock);
        await Assert.That(one.OnSubagents(1)).IsTrue();
        await Assert.That(one.CurrentText).Contains("1 помощник на борту");
        await Assert.That(one.CurrentText).DoesNotContain("1 помощников");

        var two = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.Portopus, clock);
        await Assert.That(two.OnSubagents(2)).IsTrue();
        await Assert.That(two.CurrentText).Contains("2 помощника на борту");

        var seal = new MascotQuips(MascotQuipMode.RuMemes, "auto", MascotPack.Seal, clock);
        await Assert.That(seal.OnApprovalRequest("apply_patch")).IsTrue();
        await Assert.That(seal.CurrentText).Contains("apply_patch");
        await Assert.That(seal.CurrentText).DoesNotContain("помощник");
    }

    private static async Task AssertNoOverlapWithReservedChrome(UiDebugSnapshot snapshot, UiDebugRect bubble)
    {
        foreach (UiDebugPanel panel in snapshot.Panels)
        {
            if (!panel.Visible)
            {
                continue;
            }

            if (panel.Kind is "sidebar" or "composer" or "status")
            {
                await Assert.That(Intersects(bubble, panel.Rect)).IsFalse()
                    .Because($"bubble must not overlap {panel.Kind}");
            }
        }

        foreach (UiDebugOverlay layer in snapshot.Overlays.Layers)
        {
            if (layer.Visible)
            {
                await Assert.That(Intersects(bubble, layer.Bounds)).IsFalse();
            }
        }
    }
}
