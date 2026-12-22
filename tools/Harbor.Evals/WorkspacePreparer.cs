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
        FileManifest Verifier,
        string SkillsFixture);

    public static PreparedWorkspace Prepare(string attemptRoot, EvalTask task, string provider, string model)
    {
        string ws = Path.Combine(attemptRoot, "workspace");
        string verifier = Path.Combine(attemptRoot, "verifier");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(verifier);

        CopyDir(Path.Combine(task.TaskDir, task.SourceDirectory), ws);
        CopyDir(Path.Combine(task.TaskDir, "verifier"), verifier);
        string home = WriteIsolatedHome(attemptRoot, provider, model, task);
        var manifest = FileManifest.CaptureWorkspace(ws);
        var verifierManifest = FileManifest.Capture(verifier);
        return new PreparedWorkspace(attemptRoot, ws, verifier, home, manifest, verifierManifest, task.SkillsFixture);
    }

    /// <summary>Isolated $HOME with task-scoped synthetic skills and permissions.
    /// No host skills are copied, and no method ever touches the user's real ~/.harbor.</summary>
    private static string WriteIsolatedHome(string attemptRoot, string provider, string model, EvalTask task)
    {
        string home = Path.Combine(attemptRoot, "home");
        Directory.CreateDirectory(Path.Combine(home, ".harbor"));
        // Fixed skill roots: evals must not depend on the host's skills.
        string skillsRoot = Path.Combine(home, ".harbor", "skills");
        Directory.CreateDirectory(skillsRoot);
        Directory.CreateDirectory(Path.Combine(home, ".config", "opencode", "skills"));
        Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));
        if (!string.IsNullOrWhiteSpace(task.SkillsDirectory))
            CopyDir(Path.Combine(task.TaskDir, task.SkillsDirectory), skillsRoot);

        string permissionsJson;
        if (!string.IsNullOrWhiteSpace(task.PermissionRulesJson))
        {
            permissionsJson = task.PermissionRulesJson.Trim();
        }
        else
        {
            string[] allowedTools = ["bash", "write", "edit", "read", "glob", "grep", "patch", "tree", "lsp"];
            string[] rules = new string[allowedTools.Length];
            for (int i = 0; i < allowedTools.Length; i++)
                rules[i] = $$"""{"Permission":"{{allowedTools[i]}}","Pattern":"*","Action":0}""";
            permissionsJson = "{\"code\":[" + string.Join(",", rules) + "]}";
        }

        string config = $$"""
            {
              "provider": "{{provider}}",
              "model": "{{model}}",
              "agent": "code",
              "onboarded": true,
              "permissions": {{permissionsJson}}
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
        public static FileManifest Capture(string root) => Capture(root, excludeHarborRewindState: false);

        /// <summary>Workspace manifest omitting only Harbor's own file-rewind state paths.</summary>
        public static FileManifest CaptureWorkspace(string root) => Capture(root, excludeHarborRewindState: true);

        private static FileManifest Capture(string root, bool excludeHarborRewindState)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root))
                return new FileManifest(files);
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                         .OrderBy(f => EvalPath.Normalize(Path.GetRelativePath(root, f)), StringComparer.Ordinal))
            {
                string rel = EvalPath.Normalize(Path.GetRelativePath(root, file));
                if (excludeHarborRewindState && IsHarborRewindStatePath(rel))
                    continue;
                files[rel] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            }

            return new FileManifest(files);
        }

        /// <summary>
        ///     True only for the exact layout Harbor's FileHistoryToolDecorator writes
        ///     under the workspace: <c>.rewind/&lt;32 lowercase hex&gt;/journal.jsonl</c>
        ///     and <c>.rewind/&lt;32 lowercase hex&gt;/objects/&lt;64 uppercase hex&gt;</c>.
        ///     Any other file under <c>.rewind</c> is an ordinary agent-created file.
        /// </summary>
        public static bool IsHarborRewindStatePath(string relativePath)
        {
            string path = EvalPath.Normalize(relativePath);
            if (!path.StartsWith(".rewind/", StringComparison.Ordinal))
                return false;

            string[] parts = path.Split('/');
            if (parts.Length == 3 && parts[2] == "journal.jsonl")
                return IsHex(parts[1], 32, upperCase: false);
            return parts.Length == 4
                && parts[2] == "objects"
                && IsHex(parts[1], 32, upperCase: false)
                && IsHex(parts[3], 64, upperCase: true);
        }

        private static bool IsHex(string value, int length, bool upperCase)
        {
            if (value.Length != length)
                return false;
            foreach (char c in value)
            {
                bool digit = c is >= '0' and <= '9';
                bool letter = upperCase
                    ? (c is >= 'A' and <= 'F')
                    : (c is >= 'a' and <= 'f');
                if (!digit && !letter)
                    return false;
            }

            return true;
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
