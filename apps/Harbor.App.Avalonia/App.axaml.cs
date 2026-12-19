using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Harbor.App.Avalonia.Configuration;
using Harbor.App.Avalonia.Services;
using Harbor.App.Avalonia.ViewModels;
using Harbor.App.Avalonia.Views;
using Harbor.App.Avalonia.Views.Dev;
using Harbor.Desktop.Abstractions.Configuration;
using Harbor.Abstractions.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShutdownMode = Avalonia.Controls.ShutdownMode;

namespace Harbor.App.Avalonia;
/// <summary>
///     Avalonia <see cref="Application" /> subclass. The composition root for the
///     UI layer: receives the DI container from <see cref="AppHost.BuildAsync" />
///     (set on <see cref="Services" /> by <c>Program.cs</c>'s AfterSetup callback),
///     constructs the <see cref="MainViewModel" />, and shows the
///     <see cref="MainWindow" />.
/// </summary>
public partial class App : global::Avalonia.Application
{
    /// <summary>
    ///     The handover backing <see cref="Services" />. Null until
    ///     <c>Program.cs</c> hands the built host over.
    /// </summary>
    /// <remarks>
    ///     #779: this used to be one <c>public static IServiceProvider Services
    ///     { get; set; } = null!</c>, read twelve times from XAML view code-behinds
    ///     as well as here. Those twelve reads are gone — they resolve through
    ///     <c>ShellLocator</c>, which walks up to the window this class builds.
    /// </remarks>
    private static IServiceProvider? s_services;

    /// <summary>
    ///     The DI container, handed over by <c>Program.cs</c> in the Avalonia
    ///     <c>AfterSetup</c> callback, before <see cref="OnFrameworkInitializationCompleted" />
    ///     runs.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Reading this before the handover used to fail as a bare
    ///         <see cref="NullReferenceException" /> from whatever line happened to
    ///         touch it — including the <c>FirstChanceException</c> handler below,
    ///         which runs while Avalonia is still bringing itself up. That is the
    ///         "works in the REPL, dies in a test" shape: the failure named nothing
    ///         about the step that was missed. The getter names it now.
    ///     </para>
    ///     <para>
    ///         This stays for <see cref="OnFrameworkInitializationCompleted" /> and the
    ///         two window paths only, because that IS the composition root:
    ///         <c>ServiceLocatorBoundaryRules</c> exempts container use at the root as
    ///         the one legitimate use, and pins this file plus <c>Program.cs</c> as the
    ///         only two allowed to name the ambient. Removing the handover entirely
    ///         would mean moving Avalonia startup ordering out of
    ///         <see cref="Application" />, which Avalonia instantiates with a
    ///         parameterless constructor — a change to WHEN the window is built, not a
    ///         change to how it is wired. That is a separate decision for the owner, not
    ///         a quiet part of this one.
    ///     </para>
    /// </remarks>
    public static IServiceProvider Services
    {
        get => s_services ?? throw new InvalidOperationException(
            "App.Services was read before Program.cs handed over the built host. " +
            "Program.cs assigns it in AppBuilder.AfterSetup, which runs before the " +
            "desktop lifetime starts; anything that touches the container earlier — a " +
            "test that constructs App directly, or a host built outside Program.cs — " +
            "must hand it over itself.");
        set => s_services = value;
    }

    /// <summary>
    ///     The host built by <c>AppHost.BuildAsync</c>. Kept as the headless-test
    ///     handover seam (the E2E driver and view-inflation tests set it directly).
    ///     Production ownership stays in <c>Program.cs</c>, which awaits
    ///     <see cref="StopHostAsync" /> after the desktop lifetime returns.
    /// </summary>
    public static IHost? Host { get; set; }

    /// <summary>
    ///     Shell layout mode — <c>"classic"</c> (default) or <c>"orca"</c>
    ///     (experimental Orca-inspired Harbor Desktop Shell).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Set by <c>Program.cs</c> from the <c>--shell</c> CLI arg OR the
    ///         <c>HARBOR_SHELL</c> env var, BEFORE the Avalonia lifetime
    ///         starts. <c>MainWindow</c> reads this in its constructor to
    ///         decide between the classic Catppuccin-Mocha layout and the
    ///         Orca shell root view.
    ///     </para>
    ///     <para>
    ///         The E2E test driver (<c>HeadlessAvaloniaDriver</c>) sets this
    ///         directly via reflection before initializing the app, so the
    ///         Orca E2E test can opt in without spinning up a second process.
    ///     </para>
    /// </remarks>
    public static string ShellMode { get; set; } = "classic";

    /// <summary>
    ///     Convenience flag: <c>true</c> when <see cref="ShellMode" /> is
    ///     <c>"orca"</c>.
    /// </summary>
    public static bool IsOrcaShell => string.Equals(ShellMode, "orca", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Theme mode — <c>"dark"</c>, <c>"light"</c>, or <c>"system"</c>.
    ///     Set by <c>Program.cs</c> from the <c>--theme</c> CLI arg OR the
    ///     <c>HARBOR_THEME</c> env var, BEFORE the Avalonia lifetime starts.
    /// </summary>
    public static string ThemeMode { get; set; } = "dark";

    public static bool ShowGallery { get; set; } = false;

    /// <summary>
    ///     Convenience flag: <c>true</c> when <see cref="ThemeMode" /> is
    ///     <c>"dark"</c>.
    /// </summary>
    public static bool IsDarkTheme => string.Equals(ThemeMode, "dark", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        AppDomain.CurrentDomain.FirstChanceException += (sender, args) =>
        {
            if (args.Exception is InvalidCastException ice
                && ice.StackTrace is { } stack
                && stack.Contains("XamlDynamicSetter", StringComparison.Ordinal))
            {
                AppLog.XamlStyleSetterMismatch(Services.GetRequiredService<ILogger<App>>(), ice);
            }
        };

        if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            // Host lifetime is owned by Program.cs: after the desktop lifetime
            // returns, Program awaits StopHostAsync deterministically before the
            // process exits. No async-void ShutdownRequested handler here — it
            // raced the entry's using-disposal and could stop/dispose twice.

            var logger = Services.GetRequiredService<ILogger<App>>();
            AppLog.StartingBuildingMainViewModel(logger);

            var themeService = Services.GetRequiredService<ThemeService>();
            themeService.Application = this;

            // Apply the persisted theme + window geometry from AvaloniaConfig
            // (~/.harbor/avalonia.json) before the MainWindow is shown — this
            // avoids a visible flash of the default theme/size on launch.
            var config = Services.GetRequiredService<AvaloniaConfig>();
            themeService.ApplyFromConfig(config, App.ThemeMode);

            var commonConfig = Services.GetRequiredService<CommonConfig>();

            // First-launch onboarding: when the common config has
            // OnboardingCompleted=false (the default for a fresh install), OR
            // when ~/.harbor/config.json doesn't exist yet, show the wizard
            // before the main window. The wizard writes OnboardingCompleted=true
            // on finish so subsequent launches skip it. The user can also re-run
            // it from Settings (which sets the flag back to false and restarts).
            bool configExists = File.Exists(commonConfig.ConfigFilePath);
            bool needsOnboarding = !configExists || !commonConfig.OnboardingCompleted;
            if (needsOnboarding)
            {
                AppLog.OnboardingRequired(logger, configExists, commonConfig.OnboardingCompleted);
                ShowOnboardingThenMain(desktop);
            }
            else
            {
                ShowMain(desktop);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    ///     Show the onboarding wizard as a modal child of the (hidden) main
    ///     window. When the wizard completes, the main window becomes visible.
    ///     If the user cancels, the app exits.
    /// </summary>
    private void ShowOnboardingThenMain(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Build the main window up-front so the onboarding dialog has a parent
        // for ShowDialog. We keep it hidden until the wizard finishes.
        var mainViewModel = Services.GetRequiredService<MainViewModel>();
        var toastService = Services.GetRequiredService<ToastService>();
        toastService.ToastAdded += (_, toast) => mainViewModel.AddToast(toast);

        var mainWindow = ActivatorUtilities.CreateInstance<MainWindow>(Services);
        desktop.MainWindow = mainWindow;

        var onboardingVm = Services.GetRequiredService<OnboardingViewModel>();
        var onboardingWindow = new OnboardingWindow();
        onboardingWindow.Bind(onboardingVm);

        // Show the main window first so the dialog has a visible parent.
        // The dialog is modal, so the user cannot interact with the main
        // window while the wizard is open.
        mainWindow.Show();

        // ShowDialog must run after the parent window has been initialized by
        // the dispatcher. Use Dispatcher.UIThread.Post to defer it one tick.
        Dispatcher.UIThread.Post(async () =>
        {
            var result = await onboardingWindow.ShowDialog<OnboardingWindow.OnboardingResult>(mainWindow);
            if (result != OnboardingWindow.OnboardingResult.Cancelled)
            {
                // User finished or skipped — rebind to the saved config and
                // keep the main window open.

                // Rebind the agent to the wizard's saved provider/model. The
                // agent was initialized in AppHost.BuildAsync with the pre-wizard
                // CommonConfig defaults — the wizard just wrote a new config with
                // the user's selections, so we reload and rebind here. This makes
                // "kilocode/tencent/hy3:free" work immediately after the wizard
                // without requiring an app restart.
                var sessionManager = Services.GetRequiredService<SessionManager>();
                try
                {
                    // After wizard: rebind to the new config AND refresh session list.
                    // RebindFromCommonConfigAsync will create a new session if none exists
                    // (using the fresh CommonConfig from disk with the wizard's selections).
                    await sessionManager.RebindFromCommonConfigAsync();

                    // Refresh the session list so the sidebar shows existing sessions.
                    var mainVm = Services.GetRequiredService<MainViewModel>();
                    mainVm.Sessions.RefreshCommand.Execute(null);
                }
                catch (Exception ex)
                {
                    if (Services.GetService<ILogger<App>>() is { } rebindLog)
                        AppLog.RebindAfterOnboardingFailed(rebindLog, ex);
                }

                mainWindow.Show();
            }
            else
            {
                // User cancelled via window-X — exit the app.
                desktop.Shutdown();
            }
        });
    }

    /// <summary>Show the main window directly (onboarding already completed previously).</summary>
    private void ShowMain(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (ShowGallery)
        {
            ShowGalleryView(desktop);
            return;
        }

        var mainViewModel = Services.GetRequiredService<MainViewModel>();
        var toastService = Services.GetRequiredService<ToastService>();
        toastService.ToastAdded += (_, toast) => mainViewModel.AddToast(toast);

        var mainWindow = ActivatorUtilities.CreateInstance<MainWindow>(Services);
        desktop.MainWindow = mainWindow;

        // Initialize session + load existing sessions.
        // For first run (onboarding), session is created AFTER wizard completes
        // (in ShowOnboardingThenMain) so it uses the wizard's provider/model.
        // For subsequent runs, session is created here with config from disk.
        //
        // #569: the inner try/catch reports through ILogger<App>, but the
        // Task.Run handle was discarded bare — so a fault raised outside that
        // try died at finalization. TaskFireAndForget observes it. The task
        // itself is unchanged: startup is still not blocked.
        TaskFireAndForget.Forget(
            Task.Run(async () =>
            {
                try
                {
                    var sessionManager = Services.GetRequiredService<SessionManager>();
                    await sessionManager.EnsureDefaultSessionAsync().ConfigureAwait(false);

                    // Load existing sessions into the sidebar.
                    var sessionsVm = mainViewModel.Sessions;
                    sessionsVm.RefreshCommand.Execute(null);
                }
                catch (Exception ex)
                {
                    if (Services.GetService<ILogger<App>>() is { } sessionLog)
                        AppLog.SessionInitializationFailed(sessionLog, ex);
                }
            }),
            ex =>
            {
                if (Services.GetService<ILogger<App>>() is { } startupLog)
                    AppLog.StartupSessionTaskFaulted(startupLog, ex);
            });
    }

    private void ShowGalleryView(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var galleryWindow = new Window
        {
            Title = "HDS Component Gallery (Dev Mode)",
            Width = 1200,
            Height = 800,
            Content = new ComponentGalleryView()
        };
        desktop.MainWindow = galleryWindow;
    }

    /// <summary>
    ///     The single host stop/dispose sequence. Program.cs owns the host and
    ///     awaits this after the desktop lifetime returns; tests call it with a
    ///     recording host to pin the order. The grace period matches the 5-second
    ///     default so the agent loop / IPC pipe / session store can flush, and
    ///     Dispose runs once even if StopAsync faults.
    /// </summary>
    internal static async Task StopHostAsync(IHost? host, TimeSpan? gracePeriod = null)
    {
        if (host is null)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(gracePeriod ?? TimeSpan.FromSeconds(5));
            await host.StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Logging may already be disposed — fall back to stderr.
            Console.Error.WriteLine($"Harbor shutdown error: {ex}");
        }
        finally
        {
            try
            {
                host.Dispose();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Harbor shutdown dispose error: {ex}");
            }
        }
    }
}

/// <summary>
///     SG12: BCL <c>[LoggerMessage]</c> delegates for <see cref="App" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class AppLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "XAML Style Setter type mismatch — check resource key type in ResourceDictionary")]
    public static partial void XamlStyleSetterMismatch(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Harbor.App.Avalonia starting — building MainViewModel")]
    public static partial void StartingBuildingMainViewModel(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Onboarding required (configExists={Exists}, completed={Completed}) — showing wizard")]
    public static partial void OnboardingRequired(ILogger logger, bool exists, bool completed);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "RebindFromCommonConfig after onboarding failed")]
    public static partial void RebindAfterOnboardingFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Session initialization failed")]
    public static partial void SessionInitializationFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Startup session task faulted")]
    public static partial void StartupSessionTaskFaulted(ILogger logger, Exception ex);
}
