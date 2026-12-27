using Harbor.Application.Observability;
using AppTurnChangeController = Harbor.Ui.App.Client.TurnChangeController;
using AppTurnChangeFile = Harbor.Ui.App.Client.TurnChangeFile;
using AppTurnChangeKind = Harbor.Ui.App.Client.TurnChangeKind;
using AppTurnChangeReport = Harbor.Ui.App.Client.TurnChangeReport;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Adapter from the harness's <see cref="TurnChangeOracle" /> reports to the
///     app-layer <see cref="AppTurnChangeController" />. The controller owns the
///     sequence watermark and line formatting; this type only maps the
///     Application report shape onto the renderer-neutral one.
/// </summary>
internal sealed class TurnChangeSummary
{
    private readonly TurnChangeOracle? _oracle;
    private readonly AppTurnChangeController _controller = new();

    internal TurnChangeSummary(TurnChangeOracle? oracle)
    {
        _oracle = oracle;
    }

    internal IReadOnlyList<string> TakeNewLines()
    {
        if (_oracle is null)
        {
            return [];
        }

        List<AppTurnChangeReport> reports = [];
        foreach (TurnChangeReport report in _oracle.Reports)
        {
            reports.Add(ToControllerReport(report));
        }

        return _controller.TakeNewLines(reports);
    }

    internal static string Describe(TurnChangeReport report) =>
        AppTurnChangeController.Describe(ToControllerReport(report));

    private static AppTurnChangeReport ToControllerReport(TurnChangeReport report)
    {
        List<AppTurnChangeFile> files = [];
        foreach (WorkspaceChange file in report.Files)
        {
            files.Add(new AppTurnChangeFile(file.Path, MapKind(file.Kind)));
        }

        List<string> unobserved = [];
        foreach (string tool in report.UnobservedTools)
        {
            unobserved.Add(tool);
        }

        return new AppTurnChangeReport(report.Sequence, files, unobserved);
    }

    private static AppTurnChangeKind MapKind(WorkspaceChangeKind kind) => kind switch
    {
        WorkspaceChangeKind.Created => AppTurnChangeKind.Created,
        WorkspaceChangeKind.Modified => AppTurnChangeKind.Modified,
        WorkspaceChangeKind.Deleted => AppTurnChangeKind.Deleted,
        WorkspaceChangeKind.Unchanged => AppTurnChangeKind.Unchanged,
        _ => AppTurnChangeKind.Unverified,
    };
}
