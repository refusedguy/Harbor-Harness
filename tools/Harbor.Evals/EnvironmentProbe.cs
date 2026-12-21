using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Harbor.Evals;

/// <summary>Environment fingerprint recorded per attempt; never includes env values or secrets.</summary>
internal sealed class EvalEnvironment
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("platform")] public string Platform { get; set; } = "linux";
    [JsonPropertyName("os_description")] public string OsDescription { get; set; } = string.Empty;
    [JsonPropertyName("runtime")] public string Runtime { get; set; } = string.Empty;
    [JsonPropertyName("skills_fixture")] public string SkillsFixture { get; set; } = "empty";
    [JsonPropertyName("skills_roots")] public string[] SkillsRoots { get; set; } = [".harbor/skills", ".config/opencode/skills", ".agents/skills"];
    [JsonPropertyName("tools")] public Dictionary<string, string?> Tools { get; set; } = new(StringComparer.Ordinal);
}

internal static class EnvironmentProbe
{
    public const string DefaultSkillsFixture = "empty";

    public static string[] DefaultSkillsRoots() => [".harbor/skills", ".config/opencode/skills", ".agents/skills"];

    public static EvalEnvironment Describe(string? skillsFixture = null)
    {
        var tools = new SortedDictionary<string, string?>(StringComparer.Ordinal)
        {
            ["bash"] = FirstLine(Probe("bash", "--version")),
            ["jq"] = FirstLine(Probe("jq", "--version")),
            ["rg"] = FirstLine(Probe("rg", "--version")),
        };
        return new EvalEnvironment
        {
            Platform = Validation.EvalPlatform.CurrentName(),
            OsDescription = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription,
            SkillsFixture = string.IsNullOrWhiteSpace(skillsFixture) ? DefaultSkillsFixture : skillsFixture,
            SkillsRoots = DefaultSkillsRoots(),
            Tools = new Dictionary<string, string?>(tools, StringComparer.Ordinal),
        };
    }

    private static string? Probe(string fileName, string argument)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(argument);
            using Process? process = Process.Start(psi);
            if (process is null)
                return null;
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) { _ = ex; }
                return null;
            }

            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static string? FirstLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string trimmed = value.Trim();
        int newline = trimmed.IndexOf('\n');
        return newline >= 0 ? trimmed[..newline].Trim() : trimmed;
    }
}
