using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;

namespace Harbor.Evals;

/// <summary>Profile: Harbor entry, model, timeouts. Secrets pass via env, never artifacts.</summary>
internal sealed class EvalProfile
{
    public string RepoRoot { get; set; } = string.Empty;
    public HarborEntry Harbor { get; set; } = new();
    public string Model { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;

    [JsonIgnore]
    public string ProfilePath { get; set; } = string.Empty;

    [JsonIgnore]
    public string ProfileFingerprint { get; set; } = string.Empty;

    public static Result<EvalProfile> Load(string path, string repoRoot)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return Result.Failure<EvalProfile>($"Profile not found: {path}.");

            string json = File.ReadAllText(fullPath);
            EvalProfile? profile;
            try
            {
                profile = JsonSerializer.Deserialize(json, EvalContractJsonContext.Default.EvalProfile);
            }
            catch (JsonException ex)
            {
                return Result.Failure<EvalProfile>($"Invalid profile {path}: {ex.Message}");
            }

            if (profile is null)
                return Result.Failure<EvalProfile>($"Invalid profile {path}.");
            profile.RepoRoot = repoRoot;
            profile.ProfilePath = fullPath;
            profile.ProfileFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            profile.Harbor ??= new HarborEntry();
            profile.Harbor.Env ??= new Dictionary<string, string>(StringComparer.Ordinal);
            return Result.Success(profile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<EvalProfile>($"Cannot read profile {path}: {ex.Message}");
        }
    }

    public sealed class HarborEntry
    {
        public string Dotnet { get; set; } = "dotnet";
        public string CliDll { get; set; } = string.Empty;
        public Dictionary<string, string> Env { get; set; } = new();
    }
}
