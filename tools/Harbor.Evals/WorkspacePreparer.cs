using System.Security.Cryptography;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>Per-attempt workspace: copy fixture, manifest, isolated HOME with synthetic skills.</summary>
internal static class WorkspacePreparer
{
    public const string PermissionProfileName = "evals-default-allow";

    public sealed record PreparedWorkspace(
        string Root,
        string WorkspaceDir,
        string VerifierDir,
        string HomeDir,
        FileManifest Initial,
        FileManifest Verifier);

    public static PreparedWorkspace Prepare(string attemptRoot, EvalTask task, string provider, string model)
    {
        string ws = Path.Combine(attemptRoot, "workspace");
        string verifier = Path.Combine(attemptRoot, "verifier");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(verifier);

        CopyDir(Path.Combine(task.TaskDir, task.SourceDirectory), ws);
        CopyDir(Path.Combine(task.TaskDir, "verifier"), verifier);
        string home = WriteIsolatedHome(attemptRoot, provider, model);
        var manifest = FileManifest.Capture(ws);
        var verifierManifest = FileManifest.Capture(verifier);
        return new PreparedWorkspace(attemptRoot, ws, verifier, home, manifest, verifierManifest);
    }

    /// <summary>Isolated $HOME with a permissive config and explicitly empty synthetic skill roots.
    /// No host skills are copied, and no method ever touches the user's real ~/.harbor.</summary>
    private static string WriteIsolatedHome(string attemptRoot, string provider, string model)
    {
        string home = Path.Combine(attemptRoot, "home");
        Directory.CreateDirectory(Path.Combine(home, ".harbor"));
        // Fixed empty skill roots: evals must not depend on the host's skills.
        Directory.CreateDirectory(Path.Combine(home, ".harbor", "skills"));
        Directory.CreateDirectory(Path.Combine(home, ".config", "opencode", "skills"));
        Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));

        string Allow(string tool) =>
            $$"""{"Permission":"{{tool}}","Pattern":"*","Action":0}""";
        string config = $$"""
            {
              "provider": "{{provider}}",
              "model": "{{model}}",
              "agent": "code",
              "onboarded": true,
              "permissions": {
                "code": [{{Allow("bash")}},{{Allow("write")}},{{Allow("edit")}},{{Allow("read")}},{{Allow("glob")}},{{Allow("grep")}},{{Allow("patch")}},{{Allow("tree")}},{{Allow("lsp")}}]
              }
            }
            """;
        File.WriteAllText(Path.Combine(home, ".harbor", "config.json"), config);
        return home;
    }

    private static void CopyDir(string from, string to)
    {
        if (!Directory.Exists(from))
            return;
        foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories).OrderBy(d => d, StringComparer.Ordinal))
            Directory.CreateDirectory(dir.Replace(from, to, StringComparison.Ordinal));
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            File.Copy(file, file.Replace(from, to, StringComparison.Ordinal), overwrite: true);
    }

    /// <summary>
    ///     Relative path (forward-slashed) -> SHA-256 hex. Files are sorted so
    ///     manifest JSON and constraint evaluation are deterministic. Hashing raw
    ///     bytes preserves CRLF and absence of a trailing newline.
    /// </summary>
    public sealed record FileManifest(Dictionary<string, string> Files)
    {
        public static FileManifest Capture(string root)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root))
                return new FileManifest(files);
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                         .OrderBy(f => EvalPath.Normalize(Path.GetRelativePath(root, f)), StringComparer.Ordinal))
            {
                string rel = EvalPath.Normalize(Path.GetRelativePath(root, file));
                files[rel] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            }

            return new FileManifest(files);
        }

        public bool ContentEquals(FileManifest other)
        {
            if (Files.Count != other.Files.Count)
                return false;
            foreach ((string path, string hash) in Files)
            {
                if (!other.Files.TryGetValue(path, out string? otherHash)
                    || !string.Equals(hash, otherHash, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
    }
}
