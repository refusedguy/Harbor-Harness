using CSharpFunctionalExtensions;

namespace Harbor.Evals.Suites;

internal sealed record SuiteSelection(SuiteManifest Manifest, IReadOnlyList<EvalTask> Tasks);

/// <summary>Resolves one suite manifest to loaded tasks; --only intersects with suite membership.</summary>
internal static class SuiteSelector
{
    public static Result<SuiteSelection> Select(
        string suitesRoot,
        string suiteId,
        string tasksRoot,
        IReadOnlyList<string>? only = null)
    {
        Result<SuiteManifest> manifestResult = SuiteCatalog.Load(suitesRoot, suiteId);
        if (manifestResult.IsFailure)
            return Result.Failure<SuiteSelection>(manifestResult.Error);

        SuiteManifest manifest = manifestResult.Value;
        if (manifest.Tasks.Length == 0)
            return Result.Failure<SuiteSelection>($"Suite '{suiteId}' has no tasks.");

        Result<IReadOnlyList<EvalTask>> tasksResult = TaskLoader.LoadAll(tasksRoot, only, manifest.Tasks);
        if (tasksResult.IsFailure)
            return Result.Failure<SuiteSelection>(tasksResult.Error);

        return Result.Success(new SuiteSelection(manifest, tasksResult.Value));
    }
}
