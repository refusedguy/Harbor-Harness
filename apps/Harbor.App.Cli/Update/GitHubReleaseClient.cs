using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Update;

/// <summary>
///     Reads the latest GitHub Release through <c>curl</c> on the shared
///     process runner (no HttpClient ownership, no reflection JSON). A missing
///     network or a malformed payload becomes a failed Result, never a throw.
/// </summary>
internal sealed class GitHubReleaseClient(string? apiUrl = null) : IReleaseClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    public async Task<Result<ReleaseInfo>> GetLatestAsync(CancellationToken ct)
    {
        string url = string.IsNullOrWhiteSpace(apiUrl) ? UpdateEnvironment.ResolveApiUrl() : apiUrl.Trim();
        Result<string> fetched = await GhProcessRunner.RunAsync(
            "curl",
            [
                "-fsSL",
                "--max-time",
                "8",
                "-H",
                "Accept: application/vnd.github+json",
                "-H",
                "User-Agent: Harbor-Update",
                url,
            ],
            RequestTimeout,
            ct).ConfigureAwait(false);
        return fetched.Bind(static json => ParseLatestRelease(json));
    }

    /// <summary>Parses the subset of the GitHub latest-release payload Harbor needs.</summary>
    internal static Result<ReleaseInfo> ParseLatestRelease(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Result.Failure<ReleaseInfo>("release metadata is not a JSON object");
            }

            if (!root.TryGetProperty("tag_name", out JsonElement tagElement)
                || tagElement.ValueKind != JsonValueKind.String)
            {
                return Result.Failure<ReleaseInfo>("release metadata has no tag_name");
            }

            string tag = tagElement.GetString() ?? string.Empty;
            if (!UpdateVersion.TryParse(tag, out UpdateVersion version))
            {
                return Result.Failure<ReleaseInfo>($"release tag '{tag}' is not a valid x.y.z version");
            }

            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out JsonElement assetsElement)
                && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in assetsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!item.TryGetProperty("name", out JsonElement nameElement)
                        || nameElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    if (!item.TryGetProperty("browser_download_url", out JsonElement urlElement)
                        || urlElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string? name = nameElement.GetString();
                    string? downloadUrl = urlElement.GetString();
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        assets.Add(new ReleaseAsset(name, downloadUrl));
                    }
                }
            }

            return Result.Success(new ReleaseInfo(tag, version, assets));
        }
        catch (JsonException ex)
        {
            return Result.Failure<ReleaseInfo>("release metadata is not valid JSON: " + ex.Message);
        }
    }
}
