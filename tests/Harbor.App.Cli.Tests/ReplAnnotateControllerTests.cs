using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using KeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using KeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using KeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using EngineInput = Harbor.Tui.CellForge.Input;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP2c: ReplAnnotateController owns markup capture/save/send, unique
///     annotated path generation, the in-flight send latch, selection finish
///     and clipboard interactions. These tests pin the ownership boundaries
///     and the behavior moved out of ReplInputLoop/ReplClickRouter.
/// </summary>
public sealed class ReplAnnotateControllerTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static void OpenMarkup(ReplTestRig rig, string sourcePath, string sourceName, bool withAnnotation = true)
    {
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenMarkup(sourcePath, sourceName, 1, 1, 0));
        if (withAnnotation)
        {
            _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.MarkupPlace());
        }

        rig.Screen.SyncMarkup(rig.Runner._replStore.State.Chat.Markup);
    }

    [Test]
    public async Task UniqueAnnotatedPath_UsesSiblingStemAndNumericSuffixes()
    {
        using var temp = new TempDirScope("repl-annotate-path");
        string source = temp.Combine("shot.png");
        await File.WriteAllBytesAsync(source, OnePixelPng);

        string first = ReplAnnotateController.UniqueAnnotatedPath(source, "shot.png", Directory.Exists, File.Exists);
        await Assert.That(first).IsEqualTo(temp.Combine("shot.annotated.png"));
        await File.WriteAllBytesAsync(first, [1]);

        string second = ReplAnnotateController.UniqueAnnotatedPath(source, "shot.png", Directory.Exists, File.Exists);
        await Assert.That(second).IsEqualTo(temp.Combine("shot.annotated-2.png"));
        await File.WriteAllBytesAsync(second, [1]);

        string third = ReplAnnotateController.UniqueAnnotatedPath(source, "shot.png", Directory.Exists, File.Exists);
        await Assert.That(third).IsEqualTo(temp.Combine("shot.annotated-3.png"));
    }

    [Test]
    public async Task UniqueAnnotatedPath_FallsBackToWorkingDirectoryAndAnnotatedStem()
    {
        using var temp = new TempDirScope("repl-annotate-path-fallback");
        string missingDirSource = temp.Combine("missing", "shot.png");
        string expected = Path.Combine(Environment.CurrentDirectory, "annotated.annotated.png");

        await Assert.That(ReplAnnotateController.UniqueAnnotatedPath(missingDirSource, "?", Directory.Exists, File.Exists))
            .IsEqualTo(expected);
        await Assert.That(ReplAnnotateController.UniqueAnnotatedPath(missingDirSource, "   ", Directory.Exists, File.Exists))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task AnnotateController_ImageAnnotateChord_OpensMarkupAndHidesViewer()
    {
        using var rig = ReplTestRig.Create();
        var block = new ImageBlock("/shots/broken.png", "image/png", OnePixelPng.Length, OnePixelPng);
        rig.Runner.Images.Show(block, rig.ScreenSession.Images);
        await Assert.That(rig.Runner.Images.Visible).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Char(new Rune('m')), CancellationToken.None);

        var markup = rig.Runner._replStore.State.Chat.Markup;
        await Assert.That(markup.IsOpen).IsTrue();
        await Assert.That(markup.SourcePath).IsEqualTo("/shots/broken.png");
        await Assert.That(markup.SourceName).IsEqualTo("broken.png");
        await Assert.That(markup.SourceWidth).IsEqualTo(1);
        await Assert.That(markup.SourceHeight).IsEqualTo(1);
        await Assert.That(rig.Runner.Images.Visible).IsFalse();
        await Assert.That(rig.Screen.Markup.Visible).IsTrue()
            .Because("the controller syncs the markup overlay right after opening");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty)
            .Because("the annotate gesture is a modal key and must not type into the composer");
    }

    [Test]
    public async Task AnnotateController_MarkupKeyBarrier_ClosesOverlayAndSyncsScreen()
    {
        using var rig = ReplTestRig.Create();
        OpenMarkup(rig, "/shots/broken.png", "broken.png");
        await Assert.That(rig.Screen.Markup.Visible).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Simple(KeyCode.Escape), CancellationToken.None);

        await Assert.That(rig.Runner._replStore.State.Chat.Markup.IsOpen).IsFalse();
        await Assert.That(rig.Screen.Markup.Visible).IsFalse()
            .Because("closing must sync the store snapshot back onto the overlay");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task AnnotateController_SaveChord_BakesSiblingAndRecordsSavedPath()
    {
        using var temp = new TempDirScope("repl-annotate-save");
        string source = temp.Combine("shot.png");
        await File.WriteAllBytesAsync(source, OnePixelPng);
        using var rig = ReplTestRig.Create();
        OpenMarkup(rig, source, "shot.png");

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('s'), KeyModifiers.Ctrl), CancellationToken.None);

        string target = temp.Combine("shot.annotated.png");
        var markup = rig.Runner._replStore.State.Chat.Markup;
        await Assert.That(markup.SavedPath).IsEqualTo(target);
        await Assert.That(markup.Error).IsEmpty();
        await Assert.That(File.Exists(target)).IsTrue();
        byte[] bytes = await File.ReadAllBytesAsync(target);
        await Assert.That(bytes.Length).IsGreaterThan(8);
        await Assert.That(bytes[0]).IsEqualTo((byte)0x89);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(
                l => l.Text.Contains("Saved annotated image: " + target, StringComparison.Ordinal)))
            .IsTrue();
        await Assert.That(rig.Screen.Timeline.Timeline.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(rig.Screen.Timeline.Timeline.BlockAt(0)).IsTypeOf<ImageBlock>();
    }

    [Test]
    public async Task AnnotateController_SaveWithoutAnnotations_FailsInline()
    {
        using var rig = ReplTestRig.Create();
        OpenMarkup(rig, "/shots/shot.png", "shot.png", withAnnotation: false);

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('s'), KeyModifiers.Ctrl), CancellationToken.None);

        await Assert.That(rig.Runner._replStore.State.Chat.Markup.Error)
            .IsEqualTo("Nothing to save yet — place an arrow, box or text first.");
    }

    [Test]
    public async Task AnnotateController_SendChord_RequiresSaveThenSubmitsImageTurn()
    {
        using var temp = new TempDirScope("repl-annotate-send");
        string source = temp.Combine("shot.png");
        await File.WriteAllBytesAsync(source, OnePixelPng);
        IProviderRegistry visionRegistry = new FakeProviderRegistry(
            new ScriptedLlmClient(ScriptedLlmClient.TestModel with { SupportsVision = true }));
        using var rig = ReplTestRig.Create(providerRegistry: visionRegistry);
        OpenMarkup(rig, source, "shot.png");

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Simple(KeyCode.Enter, KeyModifiers.Ctrl), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.Markup.Error)
            .IsEqualTo("Save first (Ctrl+S), then send (Ctrl+Enter).");
        await Assert.That(rig.TestAgent!.PromptCalls).IsEqualTo(0);

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('s'), KeyModifiers.Ctrl), CancellationToken.None);
        string target = rig.Runner._replStore.State.Chat.Markup.SavedPath;
        await Assert.That(target).IsNotEmpty();

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Simple(KeyCode.Enter, KeyModifiers.Ctrl), CancellationToken.None);

        await Assert.That(rig.TestAgent!.PromptCalls).IsEqualTo(1);
        UserBlock? user = null;
        for (int index = 0; index < rig.Screen.Timeline.Timeline.Count; index++)
        {
            if (rig.Screen.Timeline.Timeline.BlockAt(index) is UserBlock block)
            {
                user = block;
                break;
            }
        }

        await Assert.That(user).IsNotNull();
        await Assert.That(user!.RawText()).Contains(MarkupSendPreamble.Build("shot.png", 1, target));
    }

    [Test]
    public async Task AnnotateController_SendLatch_IgnoresSecondSendWhileFirstInFlight()
    {
        using var temp = new TempDirScope("repl-annotate-latch");
        string source = temp.Combine("shot.png");
        await File.WriteAllBytesAsync(source, OnePixelPng);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new BlockingCatalogRegistry(
            new FakeProviderRegistry(new ScriptedLlmClient()), entered, release);
        using var rig = ReplTestRig.Create(providerRegistry: registry);
        OpenMarkup(rig, source, "shot.png");

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('s'), KeyModifiers.Ctrl), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.Markup.SavedPath).IsNotEmpty();

        Task first = rig.Runner.Annotate.SendMarkupAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(rig.Runner.Annotate.MarkupSendInFlight).IsTrue();

        await rig.Runner.Annotate.SendMarkupAsync(CancellationToken.None);
        await Assert.That(rig.TestAgent!.PromptCalls).IsEqualTo(0)
            .Because("the in-flight latch refuses a second send before validation/submit");

        release.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(rig.Runner.Annotate.MarkupSendInFlight).IsFalse();
        await Assert.That(rig.TestAgent!.PromptCalls).IsEqualTo(1);
    }

    [Test]
    public async Task ClickRouter_MarkupMouseCapture_PlacesAnnotationAndBlocksSelection()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenMarkup(
            "/shots/broken.png", "broken.png", 800, 600, 0));
        rig.Screen.SyncMarkup(rig.Runner._replStore.State.Chat.Markup);
        var viewport = new Rect(0, 0, ReplTestRig.Cols, ReplTestRig.Rows);
        Rect image = rig.Screen.Markup.ComputeImageRect(rig.Screen.Markup.ComputeBox(viewport));
        int cx = image.X + (image.Width / 2);
        int cy = image.Y + (image.Height / 2);

        await SendMouseAsync(rig, EngineInput.MouseEventType.Press, cx, cy);
        await Assert.That(rig.Runner._replStore.State.Chat.Markup.Draft is not null).IsTrue();
        await Assert.That(rig.Runner._selection.IsActive).IsFalse();

        await SendMouseAsync(rig, EngineInput.MouseEventType.Drag, cx + 4, cy + 2);
        await SendMouseAsync(rig, EngineInput.MouseEventType.Release, cx + 4, cy + 2);

        await Assert.That(rig.Runner._replStore.State.Chat.Markup.Model.Items.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.Markup.Draft is null).IsTrue();
        await Assert.That(rig.Runner._selection.IsActive).IsFalse()
            .Because("ReplAnnotateController captures markup mouse events before copy-on-select");
    }

    [Test]
    public async Task AnnotateController_FinishSelection_CopiesViaOsc52AndClearsSelection()
    {
        using var rig = ReplTestRig.Create();
        rig.ScreenSession.PaintBuffer.SetText(0, 0, "hello world", CellStyle.Plain);
        rig.Runner._selection.OnPress(0, 0, EngineInput.MouseButton.Left);
        rig.Runner._selection.OnDrag(4, 0);

        await rig.Runner.Annotate.FinishSelectionAsync(4, 0, CancellationToken.None);

        await Assert.That(rig.Backend.Text)
            .Contains(Harbor.Tui.CellForge.Rendering.Osc52Clipboard.Encode("hello"));
        await Assert.That(rig.Runner._selection.IsActive).IsFalse();
        await Assert.That(rig.Screen.Toasts.Count).IsEqualTo(1);
    }

    private static async Task SendMouseAsync(
        ReplTestRig rig, EngineInput.MouseEventType type, int col, int row)
    {
        await rig.Runner.ClickRouter.HandleMouseAsync(
            new EngineInput.MouseEvent(
                type, EngineInput.MouseButton.Left, col, row, EngineInput.KeyModifiers.None),
            CancellationToken.None);
    }

    private sealed class BlockingCatalogRegistry(
        FakeProviderRegistry inner,
        TaskCompletionSource entered,
        TaskCompletionSource release) : IProviderRegistry
    {
        public IReadOnlyList<ProviderId> GetRegisteredProviderIds() => inner.GetRegisteredProviderIds();

        public Result<ILlmClient> GetClient(ProviderId providerId) => inner.GetClient(providerId);

        public Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default) =>
            inner.GetAllModelsAsync(cancellationToken);

        public async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
            ProviderId providerId, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return Result.Failure<IReadOnlyList<ModelInfo>>("catalog unavailable");
        }

        public void Register(ProviderId providerId, Func<ILlmClient> factory) => inner.Register(providerId, factory);

        public Result Unregister(ProviderId providerId) => inner.Unregister(providerId);
    }
}
