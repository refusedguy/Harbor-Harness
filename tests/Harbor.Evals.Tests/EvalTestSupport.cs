using System.Text.Json;
using Harbor.Evals;

namespace Harbor.Evals.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "harbor-evals-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex;
        }
    }
}

internal static class EvalTestSupport
{
    public static string RepoRoot()
    {
        string? dir = Path.GetDirectoryName(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir, "Harbor.slnx")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Harbor.slnx not found above " + AppContext.BaseDirectory);
    }

    public static void WriteFile(string root, string relativePath, string content)
    {
        string path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public static WorkspacePreparer.FileManifest Manifest(params (string Path, string Hash)[] files)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string path, string hash) in files)
            dictionary[path] = hash;
        return new WorkspacePreparer.FileManifest(dictionary);
    }

    public static JsonElement ReadJson(string path, params string[] pathParts)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement current = document.RootElement;
        foreach (string part in pathParts)
            current = current.GetProperty(part);
        return current.Clone();
    }

    public static string JsonString(string path, params string[] pathParts) =>
        ReadJson(path, pathParts).GetString() ?? string.Empty;

    public static double JsonDouble(string path, params string[] pathParts) =>
        ReadJson(path, pathParts).GetDouble();

    public static int JsonInt(string path, params string[] pathParts) =>
        ReadJson(path, pathParts).GetInt32();

    public static bool JsonBool(string path, params string[] pathParts) =>
        ReadJson(path, pathParts).GetBoolean();

    public static bool JsonStringArrayContains(string path, string expected, params string[] pathParts)
    {
        foreach (JsonElement item in ReadJson(path, pathParts).EnumerateArray())
        {
            if (item.GetString() == expected)
                return true;
        }

        return false;
    }

    public static string TaskJson(string id, int timeoutSeconds = 60, int verifierTimeoutSeconds = 30, int schemaVersion = 1) =>
        $$"""
        {
          "schemaVersion": {{schemaVersion}},
          "id": "{{id}}",
          "fixtureVersion": 1,
          "promptFile": "prompt.md",
          "sourceDirectory": "repo",
          "timeoutSeconds": {{timeoutSeconds}},
          "verifierTimeoutSeconds": {{verifierTimeoutSeconds}},
          "verifier": {
            "unix": { "file": "bash", "args": ["{verifier}/verify.sh", "{workspace}", "{verificationOutput}"] },
            "windows": { "file": "", "args": [] }
          },
          "constraintsFile": "constraints.json"
        }
        """;

    public static string ValidConstraintsJson() =>
        """
        {
          "readOnly": false,
          "mustNotCreate": ["*.bak", "*.tmp"]
        }
        """;

    public static void WriteMinimalTask(
        string tasksRoot,
        string id,
        string constraintsJson = "",
        string prompt = "Do the task.",
        string verifierScript = "#!/usr/bin/env bash\nexit 0\n",
        int timeoutSeconds = 60,
        int verifierTimeoutSeconds = 30,
        int schemaVersion = 1)
    {
        string taskDir = Path.Combine(tasksRoot, id);
        WriteFile(taskDir, "task.json", TaskJson(id, timeoutSeconds, verifierTimeoutSeconds, schemaVersion));
        WriteFile(taskDir, "prompt.md", prompt);
        WriteFile(taskDir, "repo/input.txt", "original\n");
        WriteFile(taskDir, "constraints.json", string.IsNullOrEmpty(constraintsJson) ? ValidConstraintsJson() : constraintsJson);
        WriteFile(taskDir, "verifier/verify.sh", verifierScript);
    }

    public static string WriteProfile(string repoRoot, string relativePath, string provider, string model, string envJson = "")
    {
        WriteFile(repoRoot, $"providers/{provider}.json", $$"""{ "id": "{{provider}}", "defaultModel": "{{model}}" }""");
        string env = string.IsNullOrEmpty(envJson)
            ? $$"""{ "HARBOR_MODEL": "{{model}}", "HARBOR_TUI": "plain" }"""
            : envJson;
        string profilePath = Path.Combine(repoRoot, relativePath);
        WriteFile(repoRoot, relativePath, $$"""
        {
          "model": "{{model}}",
          "provider": "{{provider}}",
          "harbor": {
            "dotnet": "dotnet",
            "cliDll": "apps/Harbor.App.Cli/bin/Release/net11.0/Harbor.App.Cli.dll",
            "env": {{env}}
          }
        }
        """);
        return profilePath;
    }

    public static void WriteTraceLines(string attemptRoot, string sessionId, params string[] lines)
    {
        WriteFile(attemptRoot, Path.Combine("home", ".harbor", "traces", sessionId + ".jsonl"),
            string.Join("\n", lines) + "\n");
    }

    public const string RewindSessionId = "0123456789abcdef0123456789abcdef";

    public static string RewindObjectHash => new string('A', 64);

    public static void WriteHarborRewindState(string workspace)
    {
        WriteFile(workspace, $".rewind/{RewindSessionId}/journal.jsonl", "{\"path\":\"a.txt\"}\n");
        WriteFile(workspace, $".rewind/{RewindSessionId}/objects/{RewindObjectHash}", "pre-image");
    }

    public static EvalTask MinimalTask(string taskDir)
    {
        return new EvalTask
        {
            SchemaVersion = 1,
            Id = "probe",
            FixtureVersion = 1,
            TaskDir = taskDir,
            Prompt = "do it",
            SourceDirectory = "repo",
            TimeoutSeconds = 30,
            VerifierTimeoutSeconds = 10,
            Constraints = new EvalConstraints(),
            Verifier = new VerifierSpec
            {
                Unix = new VerifierPlatform
                {
                    File = "bash",
                    Args = ["{verifier}/verify.sh", "{workspace}", "{verificationOutput}"],
                },
                Windows = new VerifierPlatform(),
            },
        };
    }
}
