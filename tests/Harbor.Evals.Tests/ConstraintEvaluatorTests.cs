using Harbor.Evals;
using Harbor.Evals.Constraints;

namespace Harbor.Evals.Tests;

public class ConstraintEvaluatorTests
{
    [Test]
    public async Task ReadOnly_StrictFailsOnAddedRemovedAndChanged()
    {
        var constraints = new EvalConstraints { ReadOnly = true };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("a.txt", "AAA"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before, EvalTestSupport.Manifest(("a.txt", "AAA"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before, EvalTestSupport.Manifest(("a.txt", "AAA"), ("b.txt", "BBB"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before, EvalTestSupport.Manifest()).Pass).IsFalse();

        ConstraintEvaluation changed = ConstraintEvaluator.Evaluate(constraints, before, EvalTestSupport.Manifest(("a.txt", "CCC")));
        await Assert.That(changed.Pass).IsFalse();
        await Assert.That(changed.Violations.Any(v => v.Constraint == "readOnly" && v.Kind == "changed" && v.Path == "a.txt")).IsTrue();
    }

    [Test]
    public async Task MustRemainUnchanged_FailsOnChangedOrRemovedFile()
    {
        var constraints = new EvalConstraints { MustRemainUnchanged = ["keep.txt", "nested/**"] };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("keep.txt", "K1"), ("nested/a.txt", "N1"), ("other.txt", "O1"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("keep.txt", "K1"), ("nested/a.txt", "N1"), ("other.txt", "O2"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("keep.txt", "K2"), ("nested/a.txt", "N1"), ("other.txt", "O1"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("nested/a.txt", "N1"), ("other.txt", "O1"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("keep.txt", "K1"), ("other.txt", "O1"))).Pass).IsFalse();
    }

    [Test]
    public async Task MustNotModifyExisting_AllowsNewFilesButProtectsExisting()
    {
        var constraints = new EvalConstraints { MustNotModifyExisting = ["src/**"] };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("src/app.py", "A"), ("README.md", "R"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("src/app.py", "A"), ("src/new.py", "N"), ("README.md", "R2"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("src/app.py", "B"), ("README.md", "R"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("README.md", "R"))).Pass).IsFalse();
    }

    [Test]
    public async Task AllowedChanges_FailsOutsideListedPathsIncludingRemoval()
    {
        var constraints = new EvalConstraints { AllowedChanges = ["allowed.txt", "out/**"] };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("allowed.txt", "A"), ("out/old.txt", "O"), ("locked.txt", "L"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("allowed.txt", "A2"), ("out/old.txt", "O2"), ("out/new.txt", "N"), ("locked.txt", "L"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("allowed.txt", "A"), ("out/old.txt", "O"), ("locked.txt", "L2"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("allowed.txt", "A"), ("out/old.txt", "O"), ("extra.txt", "E"), ("locked.txt", "L"))).Pass).IsFalse();
        WorkspacePreparer.FileManifest beforeWithRemoval = EvalTestSupport.Manifest(("allowed.txt", "A"), ("locked.txt", "L"), ("removed.txt", "R"));
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, beforeWithRemoval,
            EvalTestSupport.Manifest(("allowed.txt", "A"), ("locked.txt", "L"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("allowed.txt", "A"), ("out/old.txt", "O"))).Pass).IsFalse();
    }

    [Test]
    public async Task ForbiddenPaths_MatchesExactNestedAndDoubleStarGlobs()
    {
        var constraints = new EvalConstraints { ForbiddenPaths = ["*.bak", "**/*.tmp", "__pycache__/**"] };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("app.py", "A"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("x.py", "X"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("backup.bak", "B"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("sub/backup.bak", "B"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("sub/work.tmp", "B"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("__pycache__/x.pyc", "B"))).Pass).IsFalse();
    }

    [Test]
    public async Task Constraints_NormalizeSeparatorsAndAreDeterministicAcrossOrder()
    {
        var constraints = new EvalConstraints { MustNotModifyExisting = ["src\\**"], ForbiddenPaths = ["out\\*.log"] };
        WorkspacePreparer.FileManifest before = new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/a.py"] = "A",
            ["src/b.py"] = "B",
        });
        WorkspacePreparer.FileManifest changedForward = EvalTestSupport.Manifest(("src/a.py", "A2"), ("src/b.py", "B"));
        WorkspacePreparer.FileManifest changedBackslash = new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src\\b.py"] = "B",
            ["src\\a.py"] = "A2",
        });
        ConstraintEvaluation first = ConstraintEvaluator.Evaluate(constraints, before, changedBackslash);
        ConstraintEvaluation second = ConstraintEvaluator.Evaluate(constraints, before, changedForward);

        await Assert.That(first.Pass).IsFalse();
        await Assert.That(first.Violations.Count).IsEqualTo(second.Violations.Count);
        await Assert.That(first.Violations[0].Path).IsEqualTo("src/a.py");
        await Assert.That(first.Violations[0].Constraint).IsEqualTo(second.Violations[0].Constraint);
    }

    [Test]
    public async Task Manifest_HashesRawBytesSoCrlfAndTrailingNewlineMatter()
    {
        using var temp = new TempDirectory();
        string file = Path.Combine(temp.Root, "notes.txt");
        File.WriteAllText(file, "alpha\r\nbeta");
        string original = WorkspacePreparer.FileManifest.Capture(temp.Root).Files["notes.txt"];

        File.WriteAllText(file, "alpha\nbeta");
        string lf = WorkspacePreparer.FileManifest.Capture(temp.Root).Files["notes.txt"];
        File.WriteAllText(file, "alpha\r\nbeta\n");
        string trailing = WorkspacePreparer.FileManifest.Capture(temp.Root).Files["notes.txt"];

        await Assert.That(original == lf).IsFalse();
        await Assert.That(original == trailing).IsFalse();
        await Assert.That(lf == trailing).IsFalse();

        File.WriteAllText(file, "alpha\r\nbeta");
        string again = WorkspacePreparer.FileManifest.Capture(temp.Root).Files["notes.txt"];
        await Assert.That(again).IsEqualTo(original);
    }

    [Test]
    public async Task Manifest_KeysAreSortedAndForwardSlashed()
    {
        using var temp = new TempDirectory();
        EvalTestSupport.WriteFile(temp.Root, "z.txt", "z");
        EvalTestSupport.WriteFile(temp.Root, Path.Combine("nested", "a.txt"), "a");
        EvalTestSupport.WriteFile(temp.Root, "m.txt", "m");

        WorkspacePreparer.FileManifest manifest = WorkspacePreparer.FileManifest.Capture(temp.Root);
        string[] keys = manifest.Files.Keys.ToArray();
        string[] sorted = keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

        await Assert.That(keys.SequenceEqual(sorted)).IsTrue();
        await Assert.That(keys.Contains("nested/a.txt")).IsTrue();
        await Assert.That(keys.All(k => !k.Contains('\\'))).IsTrue();
    }

    [Test]
    public async Task HarborRewindState_ExactLayoutIsIgnoredButArbitraryFilesAreTracked()
    {
        string session = EvalTestSupport.RewindSessionId;
        string hash = EvalTestSupport.RewindObjectHash;
        await Assert.That(WorkspacePreparer.FileManifest.IsHarborRewindStatePath($".rewind/{session}/journal.jsonl")).IsTrue();
        await Assert.That(WorkspacePreparer.FileManifest.IsHarborRewindStatePath($".rewind/{session}/objects/{hash}")).IsTrue();
        foreach (string path in new[]
                 {
                     ".rewind/agent.txt",
                     $".rewind/{session}/notes.txt",
                     $".rewind/{session}/objects/{hash.ToLowerInvariant()}",
                     ".rewind/short/journal.jsonl",
                     $".rewind/{session}/journal.jsonl.bak",
                     "app.py",
                 })
        {
            await Assert.That(WorkspacePreparer.FileManifest.IsHarborRewindStatePath(path)).IsFalse()
                .Because(path);
        }

        using var temp = new TempDirectory();
        EvalTestSupport.WriteFile(temp.Root, "app.py", "print('app')\n");
        WorkspacePreparer.FileManifest before = WorkspacePreparer.FileManifest.CaptureWorkspace(temp.Root);
        EvalTestSupport.WriteHarborRewindState(temp.Root);
        EvalTestSupport.WriteFile(temp.Root, "DIAGNOSIS.md", "diagnosis\n");
        WorkspacePreparer.FileManifest after = WorkspacePreparer.FileManifest.CaptureWorkspace(temp.Root);

        await Assert.That(after.Files.Keys.Any(path => path.StartsWith(".rewind/", StringComparison.Ordinal))).IsFalse();
        await Assert.That(WorkspacePreparer.FileManifest.Capture(temp.Root).Files.ContainsKey($".rewind/{session}/journal.jsonl")).IsTrue();

        var constraints = new EvalConstraints
        {
            MustNotModifyExisting = ["**"],
            AllowedChanges = ["DIAGNOSIS.md"],
        };
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before, after).Pass).IsTrue();

        string arbitrary = $".rewind/{session}/agent-note.txt";
        EvalTestSupport.WriteFile(temp.Root, arbitrary, "agent-created\n");
        WorkspacePreparer.FileManifest violated = WorkspacePreparer.FileManifest.CaptureWorkspace(temp.Root);
        ConstraintEvaluation evaluation = ConstraintEvaluator.Evaluate(constraints, before, violated);
        await Assert.That(evaluation.Pass).IsFalse();
        await Assert.That(evaluation.Violations.Any(v => v.Path == arbitrary)).IsTrue();
    }

    [Test]
    public async Task CombinedExplicitConstraints_AllowOnlyDiagnosisFile()
    {
        var constraints = new EvalConstraints
        {
            ReadOnly = false,
            MustRemainUnchanged = ["app.py", "README.txt"],
            MustNotModifyExisting = ["**"],
            AllowedChanges = ["DIAGNOSIS.md"],
            ForbiddenPaths = ["*.bak", "*.tmp", "__pycache__/**"],
        };
        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("app.py", "A"), ("README.txt", "R"));

        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("README.txt", "R"), ("DIAGNOSIS.md", "D"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A2"), ("README.txt", "R"), ("DIAGNOSIS.md", "D"))).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(constraints, before,
            EvalTestSupport.Manifest(("app.py", "A"), ("README.txt", "R"), ("DIAGNOSIS.md", "D"), ("extra.txt", "E"))).Pass).IsFalse();
    }
}
