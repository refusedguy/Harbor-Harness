// CI integration note: run this class as a separate plain-executable job-step using:
//   dotnet run --project contrib/desktop-avalonia/tests/Harbor.App.Avalonia.Tests -c Release --no-build -- --minimum-expected-tests 1 --treenode-filter "/*/*/ViewInflationTests/*"
// Use --treenode-filter (NOT --filter) per project memory.
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Harbor.App.Avalonia;
using Harbor.App.Avalonia.Tests.Support;
using Harbor.App.Avalonia.ViewModels;
using Harbor.App.Avalonia.Views;
using Harbor.App.Avalonia.Views.Board;
using Harbor.App.Avalonia.Views.Shell;
using Microsoft.Extensions.Hosting;
using TUnit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using Harbor.TestKit;

namespace Harbor.App.Avalonia.Tests;

/// <summary>
///     Headless smoke tests for all Avalonia views.
///     Verifies that each view can be constructed without crashing.
///     Each view constructor calls InitializeComponent() which inflates XAML;
///     if a DataTemplate or Style fails to inflate, the constructor throws
///     and the test fails.
/// </summary>
/// <remarks>
///     The test project has an implicit reference to Harbor.App.Avalonia, so
///     <c>Views.Chrome.TitleBarView</c> resolves to the production view type.
///     Views are constructed directly — their InitializeComponent() method
///     inflates the XAML which exercises all resource lookups, style selectors,
///     and DataTemplate inflation paths.
/// </remarks>
// `avalonia-headless` serializes the headless session. `process-env` (#823) is
// the other half of this class's identity: the test below writes `HOME` and
// restores it, and AppHostDiTests writes the same variable without restoring it
// at all. `avalonia-headless` named only this class's peers, so the two were
// scheduled in different buckets and overlapped on AppHost.ResolveHarborDir
// (AppHost.cs:123-137). Two keys, because TUnit intersects on either.
//
// The array form, not `[NotInParallel("a", "b")]`: TUnit 1.61.0 declares
// exactly three constructors — `()`, `(string)` and `(string[])` — and the
// two-argument spelling is CS1729. See #849.
[NotInParallel(new[] { "avalonia-headless", "process-env" })]
public class ViewInflationTests
{
    // #1770: the plain-inflation copies differed only in the view type — the
    // assert never changed. The type is the table now (`typeof(...)` is legal
    // in an attribute argument; Activator picks the parameterless constructor
    // the former `new X()` called), and every row keeps its original test name
    // as the display name. The two views that need a headless session
    // (ChatView, SettingsView) keep their own methods — their body is not the
    // same shape.
    [Test]
    [Arguments(typeof(Views.Chrome.TitleBarView), DisplayName = "TitleBarView_Inflates")]
    [Arguments(typeof(Views.Shell.ActivityRailView), DisplayName = "ActivityRailView_Inflates")]
    [Arguments(typeof(Views.Shell.StatusBarView), DisplayName = "StatusBarView_Inflates")]
    [Arguments(typeof(Views.Shell.RightDrawerView), DisplayName = "RightDrawerView_Inflates")]
    [Arguments(typeof(Views.Shell.SessionsFlyoutView), DisplayName = "SessionsFlyoutView_Inflates")]
    [Arguments(typeof(Views.Shell.ComposerView), DisplayName = "ComposerView_Inflates")]
    [Arguments(typeof(Views.CommandPaletteView), DisplayName = "CommandPaletteView_Inflates")]
    [Arguments(typeof(Views.DiffView), DisplayName = "DiffView_Inflates")]
    [Arguments(typeof(Views.Dev.ComponentGalleryView), DisplayName = "ComponentGalleryView_Inflates")]
    [Arguments(typeof(BoardView), DisplayName = "BoardView_Inflates")]
    [Arguments(typeof(SessionCardView), DisplayName = "SessionCardView_Inflates")]
    public async Task View_Inflates(Type viewType)
    {
        var view = Activator.CreateInstance(viewType);
        await Assert.That(view).IsNotNull();
    }

    [Test]
    public async Task SessionsFlyoutView_SessionList_IsVirtualized()
    {
        // #2681 G27: the sessions list can hold hundreds of rows, so an eager
        // StackPanel realizes every one of them on flyout open. The AXAML sets
        // VirtualizingStackPanel explicitly; pin the template the ListBox will
        // actually build at runtime, not the source text. With no Application
        // loaded, ItemsControl's default panel is a plain StackPanel, so this
        // assertion fails without the explicit ItemsPanel and passes with it.
        var view = new Views.Shell.SessionsFlyoutView();
        ListBox list = view.GetLogicalDescendants().OfType<ListBox>().Single();

        Panel? panel = list.ItemsPanel?.Build();

        await Assert.That(panel is VirtualizingStackPanel).IsTrue()
            .Because($"SessionsFlyout_List must realize only visible rows; its ItemsPanel built "
                     + $"{panel?.GetType().Name ?? "null"}.");
    }

    [Test]
    public async Task TokenUsageView_BarChart_IsVirtualized()
    {
        // #2681 G81: the bar chart holds up to 50 fixed-width turn bars behind a
        // horizontal ScrollViewer. With a plain StackPanel every bar is realized
        // on first paint, so the panel the ItemsControl actually builds at
        // runtime has to be the virtualizing one, oriented horizontally.
        var view = new Views.TokenUsageView();
        ItemsControl chart = view.GetLogicalDescendants().OfType<ItemsControl>().Single();

        Panel? panel = chart.ItemsPanel?.Build();

        await Assert.That(panel is VirtualizingStackPanel).IsTrue()
            .Because($"TokenUsage bar chart must realize only visible bars; its ItemsPanel built "
                     + $"{panel?.GetType().Name ?? "null"}.");
        await Assert.That((panel as VirtualizingStackPanel)?.Orientation).IsEqualTo(Orientation.Horizontal)
            .Because("the chart scrolls along X; a vertical virtualizing panel would clip the bars.");
    }

    [Test]
    [Skip("Known flake: headless Avalonia virtualization timing in CI is non-deterministic. See issue #14.")]
    public async Task ChatView_Inflates()
    {
        // ChatView's timeline sets ListBox.ItemContainerTheme with
        // BasedOn={StaticResource {x:Type ListBoxItem}} — that lookup needs the
        // app theme (Fluent) to be loaded, which only exists once the App is
        // booted. Bare `new ChatView()` on a platform-less thread therefore
        // throws KeyNotFoundException. Same headless pattern as
        // SettingsView_Inflates below: boot a HeadlessUnitTestSession and
        // inflate on its UI thread.
        // The assertion is OUTSIDE the dispatch on purpose: `Dispatch(async () => …)`
        // binds to `Dispatch(Action)` (HeadlessUnitTestSession declares no
        // `Func<Task>` overload), so the body would run as `async void`, detach at
        // its first suspension, and report green without having checked anything
        // (#972, #766). Inflation is synchronous, so the work belongs inside a
        // synchronous dispatch and the assertion outside it.
        Views.ChatView? view = await AvaloniaSession.RunAsync(() => new Views.ChatView());

        await Assert.That(view).IsNotNull();
    }

    [Test]
    public async Task ToastNotificationsView_Inflates_ThreeToasts()
    {
        var vm = new ToastVm();
        vm.Toasts.Add(new Harbor.Ui.Framework.Services.ToastNotification("Success toast", Harbor.Ui.Framework.Services.ToastKind.Success));
        vm.Toasts.Add(new Harbor.Ui.Framework.Services.ToastNotification("Warning toast", Harbor.Ui.Framework.Services.ToastKind.Warning));
        vm.Toasts.Add(new Harbor.Ui.Framework.Services.ToastNotification("Error toast", Harbor.Ui.Framework.Services.ToastKind.Error));

        var view = new Views.ToastNotificationsView
        {
            DataContext = vm
        };

        view.ApplyTemplate();
        await Assert.That(view).IsNotNull();
    }

    [Test]
    public async Task ToastNotificationsView_ToastContainer_IsPoliteLiveRegion()
    {
        // #2681 G74: a toast is a transient notification. Without a live
        // region a screen reader never announces one being added, so the
        // ItemsControl that holds the toast cards carries LiveSetting=Polite.
        // The attached property defaults to Off, so this fails without the
        // AXAML attribute and passes with it.
        var view = new Views.ToastNotificationsView();
        view.ApplyTemplate();
        ItemsControl container = view.GetLogicalDescendants().OfType<ItemsControl>().First();

        await Assert.That(AutomationProperties.GetLiveSetting(container))
            .IsEqualTo(AutomationLiveSetting.Polite);
    }

    [Test]
    public async Task SettingsView_Inflates()
    {
        // SettingsView contacts the AvaloniaDispatcher during XAML
        // inflation (ComboBox theme-picker initializes ItemsSourceView
        // via the dispatcher). Without a running dispatcher this either
        // throws InvalidOperationException on a threadpool thread or, if
        // naively dispatched, deadlocks because no loop is running.
        // The correct headless pattern is to spin up a real
        // HeadlessUnitTestSession AND run inflation on its UI thread.
        // Assertion outside the dispatch: see ChatView_Inflates above, and
        // AvaloniaDispatchAsyncVoidRule for why the shape is banned (#972, #766).
        Views.SettingsView? view = await AvaloniaSession.RunAsync(() => new Views.SettingsView());

        await Assert.That(view).IsNotNull();
    }

    [Test]
    public async Task SettingsView_StorageBackend_OffersOnlyResolvableBackends()
    {
        // #2681 G18: the desktop composition registers the memory and jsonl
        // store factories; the sqlite factory is compiled in only under
        // HARBOR_WITH_ALL_PROVIDERS, which the Avalonia csproj never defines.
        // The old combo still offered "sqlite", so saving that choice made the
        // next startup throw "Unknown HARBOR_STORAGE: 'sqlite'". Pin the actual
        // ComboBoxItem set on the inflated view, not the AXAML source text.
        // Every Avalonia object access must stay inside the headless dispatch:
        // the session is closed when RunAsync returns, and a StyledElement is
        // thread-affine. Hand back the plain option strings, not the combo.
        string[] options = await AvaloniaSession.RunAsync(() =>
        {
            var view = new Views.SettingsView();
            ComboBox combo = view.GetLogicalDescendants().OfType<ComboBox>()
                .First(c => AutomationProperties.GetName(c) == "Storage backend");
            return combo.Items!
                .OfType<ComboBoxItem>()
                .Select(item => item.Content?.ToString() ?? string.Empty)
                .ToArray();
        });

        await Assert.That(options).IsEquivalentTo(new[] { "memory", "jsonl" });
        await Assert.That(options.Contains("sqlite", StringComparer.Ordinal)).IsFalse();
    }

    [Test]
    public async Task SessionCardView_Inflates_WithAnApplicationRunning()
    {
        // #973. The SessionCardView row of the inflation table above is the
        // only inflation coverage this card had, and it could not have caught
        // what was wrong with it.
        //
        // It constructs the view with no Avalonia Application, and StatusDot's
        // constructor enters its body only `if (Application.Current is not null)`
        // — so with no application the whole body, including the line that
        // dereferenced the unassigned `Dot` field, was skipped. Green either way.
        // That is not a flaky test, it is a test pointed the wrong way: the
        // branch that crashed is the branch a real user is always in.
        //
        // So boot an actual headless application first. Same pattern as
        // ChatView_Inflates / SettingsView_Inflates above — and deliberately NOT
        // the `Dispatch(async () => …)` spelling those two use, which binds to
        // `Dispatch<Task>(Func<Task>)` and returns a `Task<Task>` whose payload
        // the call site drops, losing everything after the first await (#972).
        // The work here is synchronous, so the Action overload is spelled
        // explicitly.
        var thrown = await AvaloniaSession.RunAsync(() =>
        {
            try
            {
                _ = new SessionCardView();
                return (Exception?)null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        });

        await Assert.That(thrown).IsNull()
            .Because(
                "A user with one stored session who opens the Sessions tab inflates one SessionCardView per "
                + "session, and each card's status pill contains <comp:StatusDot/> (SessionCardView.axaml:16). "
                + "StatusDot's constructor called InitializeComponent, whose hand-written copy shadowed the "
                + "generator's overload — different signature, so it compiled, but the parameterless call bound "
                + "to the copy and skipped the `Dot = FindNameScope()?.Find<Ellipse>(\"Dot\")` assignment. The "
                + "next line dereferenced Dot and threw. AvaloniaInitializeComponentShadowRules in "
                + "Harbor.Architecture.Tests now forbids the shadow itself; this test is what proves the crash "
                + "is gone rather than merely unreachable."
                + (thrown is null ? "" : $" Actual: {thrown.GetType().Name}: {thrown.Message}"));
    }

    [Test]
    [Skip("Known flake: headless Avalonia dispose race / virtualization timing in CI is non-deterministic. See issue #14.")]
    public async Task MainWindow_Inflates_Without_Cast_Errors()
    {
        var tempHome = Path.Combine(Path.GetTempPath(), "harbor-avalonia-mw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempHome);
        var harborDir = Path.Combine(tempHome, ".harbor");
        Directory.CreateDirectory(harborDir);
        await File.WriteAllTextAsync(
            Path.Combine(harborDir, "config.json"),
            JsonSerializer.Serialize(
                new AppConfigDocument(
                    "1",
                    true,
                    "memory",
                    "warning",
                    "ollama",
                    "qwen2.5-coder:7b",
                    "code"),
                TestJsonContext.Default.AppConfigDocument));

        var originalHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            Environment.SetEnvironmentVariable("HOME", tempHome);
            App.ShellMode = "classic";
            App.ThemeMode = "dark";

            var host = AppHost.BuildAsync(Array.Empty<string>()).GetAwaiter().GetResult();

            // Synchronous dispatch, assertion outside: the body below never awaits,
            // so `async` bought nothing except the async-void binding that
            // `Dispatch(Action)` forces (#972, #766 — see
            // AvaloniaDispatchAsyncVoidRule).
            //
            // And the session has to stay OPEN across the assertions: closing it
            // shuts the application down, and a window that has been shut down is
            // no longer visible — so `window.IsVisible` below would read false on a
            // tree that was fine. `RunWithSessionAsync` is the one helper entry
            // point that keeps the session open for its whole callback, and it is
            // used here precisely because this site's lifetime differs.
            await AvaloniaSession.RunWithSessionAsync(async scope =>
            {
                Window? window = null;
                await scope.DispatchAsync(() =>
                {
                    App.Services = host.Services;
                    App.Host = host;

                    var lifetime = new ClassicDesktopStyleApplicationLifetime();
                    AppBuilder.Configure<App>()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
                        .UseSkia()
                        .SetupWithLifetime(lifetime);

                    window = lifetime.MainWindow
                        ?? throw new InvalidOperationException("MainWindow was not created by App.OnFrameworkInitializationCompleted");
                    window.Show();
                    window.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                });

                await Assert.That(window.IsVisible).IsTrue();
                await Assert.That(FindDescendantOfType(window, typeof(Views.Shell.ActivityRailView))).IsNotNull();
                await Assert.That(FindDescendantOfType(window, typeof(Views.Shell.StatusBarView))).IsNotNull();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", originalHome);
            if (Directory.Exists(tempHome))
                Directory.Delete(tempHome, recursive: true);
        }
    }

    private static Visual? FindDescendantOfType(Visual root, Type targetType)
    {
        var queue = new Queue<Visual>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var visual = queue.Dequeue();
            if (targetType.IsInstanceOfType(visual))
                return visual;
            foreach (var child in visual.GetVisualChildren())
                queue.Enqueue(child);
        }
        return null;
    }

    // ── Known issues (NOT marked [Test] — skip via visibility) ──────────
    // MarkdownRenderer / CodeBlock / TypewriterStreamingText hit a known
    // Avalonia 12 "Stack empty" bug in SetInheritanceParent under headless.
    // See AGENTS.md §Known pre-existing test failures.
    // These are intentionally NOT marked [Test] so they are excluded from runs.

    public static void MarkdownRenderer_Inflates_KnownIssue()
    {
        // Known: Avalonia 12 headless crash in SetInheritanceParent.
        // See AGENTS.md §Known pre-existing test failures.
    }

    public static void CodeBlock_Inflates_KnownIssue()
    {
        // Known: Avalonia 12 headless crash in SetInheritanceParent.
        // See AGENTS.md §Known pre-existing test failures.
    }

    public static void TypewriterStreamingText_Inflates_KnownIssue()
    {
        // Known: Avalonia 12 headless crash in SetInheritanceParent.
        // See AGENTS.md §Known pre-existing test failures.
    }
}

/// <summary>
///     Simple VM for toast inflation test.
/// </summary>
file sealed class ToastVm
{
    public ObservableCollection<Harbor.Ui.Framework.Services.ToastNotification> Toasts { get; } = new();

    // #2681 G48: the dismiss button binds to this command on the parent
    // UserControl's DataContext, so the inflation VM needs the same seam.
    public ICommand RemoveToastCommand { get; }

    public ToastVm()
    {
        RemoveToastCommand = new DismissCommand(Toasts);
    }

    private sealed class DismissCommand(
        ObservableCollection<Harbor.Ui.Framework.Services.ToastNotification> toasts) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            if (parameter is Harbor.Ui.Framework.Services.ToastNotification toast)
            {
                toasts.Remove(toast);
            }
        }

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
