using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Composition entrypoint that drives the real CellForge screen stack
///     (ChatScreen + LayoutTree + ScreenSession + ChatScreenBridge + UiStore)
///     from a declarative scenario and returns structured snapshots per frame.
/// </summary>
public sealed class UiDebugSession : IDisposable
{
    private readonly UiDebugHost _host;
    private readonly UiDebugStepExecutor _executor;

    public UiDebugSession(
        UiDebugScenario scenario,
        MascotPack? customPack = null,
        ISyncTerminalBackend? liveBackend = null)
    {
        _host = new UiDebugHost(scenario, customPack, liveBackend);
        _executor = new UiDebugStepExecutor(_host);
    }

    public UiDebugScenario Scenario => _host.Scenario;

    public Result<Maybe<UiDebugSnapshot>> Apply(UiDebugStep step) => _executor.Apply(step);

    public Result<IReadOnlyList<UiDebugSnapshot>> Run() => _executor.Run();

    public void Dispose() => _host.Dispose();
}
