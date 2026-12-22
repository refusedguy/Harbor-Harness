using Harbor.Evals;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Tests;

public class EnvironmentHygieneTests
{
    [Test]
    public async Task PreparedWorkspace_HasEmptySyntheticSkillRoots()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "probe");
        EvalTask task = TaskLoader.Load(Path.Combine(tasksRoot, "probe")).Value;

        var prepared = WorkspacePreparer.Prepare(Path.Combine(temp.Root, "attempt-1"), task, "openrouter", "openrouter/model");

        foreach (string relative in new[] { ".harbor/skills", ".config/opencode/skills", ".agents/skills" })
        {
            string dir = Path.Combine(prepared.HomeDir, relative);
            await Assert.That(Directory.Exists(dir)).IsTrue();
            await Assert.That(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()).IsFalse();
        }

        await Assert.That(File.Exists(Path.Combine(prepared.HomeDir, ".harbor", "config.json"))).IsTrue();
        await Assert.That(prepared.Verifier.Files.ContainsKey("verify.sh")).IsTrue();
        await Assert.That(prepared.Initial.Files.ContainsKey("input.txt")).IsTrue();
    }

    [Test]
    public async Task ChildEnvironment_DoesNotLeakUnrelatedHostVariablesAndIsolatesHome()
    {
        string isolated = Path.Combine(Path.GetTempPath(), "harbor-evals-home-" + Guid.NewGuid().ToString("N"));
        var host = new List<KeyValuePair<string, string>>
        {
            new("PATH", "/usr/bin"),
            new("HOME", "/home/host"),
            new("DOTNET_ROOT", "/opt/dotnet"),
            new("OPENAI_API_KEY", "sk-child-secret"),
            new("SECRET_TOKEN", "must-not-leak"),
            new("HARBOR_TUI", "host-value"),
        };
        var profileEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HARBOR_TUI"] = "plain",
            ["HARBOR_HASHLINE"] = "1",
            ["HARBOR_REASONING_EFFORT"] = "medium",
        };

        Dictionary<string, string> env = ProcessDriver.BuildChildEnvironment(host, profileEnv, isolated);

        await Assert.That(env["PATH"]).IsEqualTo("/usr/bin");
        await Assert.That(env["DOTNET_ROOT"]).IsEqualTo("/opt/dotnet");
        await Assert.That(env["OPENAI_API_KEY"]).IsEqualTo("sk-child-secret");
        await Assert.That(env.ContainsKey("SECRET_TOKEN")).IsFalse();
        await Assert.That(env["HARBOR_TUI"]).IsEqualTo("plain");
        await Assert.That(env["HARBOR_HASHLINE"]).IsEqualTo("1");
        await Assert.That(env["HARBOR_REASONING_EFFORT"]).IsEqualTo("medium");
        await Assert.That(env["HOME"]).IsEqualTo(Path.GetFullPath(isolated));
        await Assert.That(env["USERPROFILE"]).IsEqualTo(Path.GetFullPath(isolated));
        await Assert.That(env["HARBOR_HOME"]).IsEqualTo(Path.Combine(Path.GetFullPath(isolated), ".harbor"));
        await Assert.That(env["XDG_CONFIG_HOME"]).IsEqualTo(Path.Combine(Path.GetFullPath(isolated), ".config"));
    }

    [Test]
    public async Task SecretRedactor_ReplacesKnownSecretValues()
    {
        var redactor = SecretRedactor.FromValues(["sk-supersecret-12345", "short"]);
        string text = "token=sk-supersecret-12345 and short should stay";

        string redacted = redactor.Redact(text);

        await Assert.That(redacted.Contains("sk-supersecret-12345")).IsFalse();
        await Assert.That(redacted.Contains(SecretRedactor.Replacement)).IsTrue();
        await Assert.That(redacted.Contains("short should stay")).IsTrue();
    }

    [Test]
    public async Task Artifacts_RedactSecretsAndRecordEnvironmentFingerprint()
    {
        using var temp = new TempDirectory();
        string attemptRoot = Path.Combine(temp.Root, "attempt-1");
        Directory.CreateDirectory(attemptRoot);
        string secret = "sk-artifact-secret-98765";
        var profile = new EvalProfile
        {
            RepoRoot = temp.Root,
            Model = "openrouter/model",
            Provider = "openrouter",
            ProfilePath = Path.Combine(temp.Root, "profile.json"),
            ProfileFingerprint = "fingerprint",
            Harbor = new EvalProfile.HarborEntry
            {
                Env = new Dictionary<string, string>(StringComparer.Ordinal) { ["HARBOR_TUI"] = "plain-value" },
            },
        };
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        var now = DateTimeOffset.UtcNow;
        var drive = new ProcessDriver.DriveResult(0, "stdout " + secret, "stderr " + secret, "completed", now, now.AddSeconds(1));
        var events = new EventParser.ParsedEvents(["{\"kind\":\"x\",\"text\":\"secret " + secret + "\"}"], [], true);
        WorkspacePreparer.FileManifest manifest = EvalTestSupport.Manifest(("a.txt", "H"));
        var verify = new VerifierRunner.VerifyResult(true,
            [new VerifierRunner.CheckResult("check", "objective", "pass")], "verifier " + secret, string.Empty, 0);
        var verdict = new ArtifactWriter.AttemptVerdict("completed", "pass", "solved", "pass", null, null, null);
        var usage = new AttemptUsage { Coverage = "complete", Model = profile.Model, Provider = profile.Provider };
        var trace = new TraceStatsArtifact { Coverage = "complete" };
        var redactor = SecretRedactor.FromValues([secret]);

        ArtifactWriter.WriteAll(attemptRoot, task, profile, drive, events, manifest, manifest,
            verify, verdict, "batch", 1, usage, trace, redactor, seed: 42, workers: 1);

        foreach (string file in new[] { "stdout.raw.log", "stderr.raw.log", "events.jsonl", "verifier.stdout.log" })
        {
            string text = File.ReadAllText(Path.Combine(attemptRoot, file));
            await Assert.That(text.Contains(secret)).IsFalse();
            await Assert.That(text.Contains(SecretRedactor.Replacement)).IsTrue();
        }

        string attemptJson = File.ReadAllText(Path.Combine(attemptRoot, "attempt.json"));
        await Assert.That(attemptJson.Contains(secret)).IsFalse();
        await Assert.That(attemptJson.Contains("plain-value")).IsFalse();
        await Assert.That(attemptJson.Contains("HARBOR_TUI")).IsTrue();
        await Assert.That(File.Exists(Path.Combine(attemptRoot, "environment.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(attemptRoot, "usage.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(attemptRoot, "trace-stats.json"))).IsTrue();
        await Assert.That(EvalTestSupport.JsonString(Path.Combine(attemptRoot, "environment.json"), "skills_fixture")).IsEqualTo("empty");
    }

    [Test]
    public async Task EnvironmentProbe_RecordsPlatformAndToolVersions()
    {
        EvalEnvironment environment = EnvironmentProbe.Describe();

        await Assert.That(environment.Platform).IsEqualTo("linux");
        await Assert.That(environment.SkillsFixture).IsEqualTo("empty");
        await Assert.That(environment.SkillsRoots.Contains(".harbor/skills")).IsTrue();
        await Assert.That(environment.Tools.ContainsKey("rg")).IsTrue();
        await Assert.That(environment.Tools.ContainsKey("jq")).IsTrue();
        await Assert.That(environment.Tools.ContainsKey("bash")).IsTrue();
    }
}
