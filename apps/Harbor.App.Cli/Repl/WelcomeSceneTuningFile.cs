using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Loads optional <c>~/.harbor/welcome-scenes.json</c> (or the path in
///     <c>HARBOR_WELCOME_SCENES</c>) in the composition root and feeds the
///     presentation registries. Missing files keep compiled defaults; parse
///     failures return a path-qualified error the composition root drops.
/// </summary>
internal static class WelcomeSceneTuningFile
{
    public static Result<WelcomeSceneDslDocument> Load()
    {
        string path = Environment.GetEnvironmentVariable("HARBOR_WELCOME_SCENES") is { Length: > 0 } env
            ? env
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".harbor",
                "welcome-scenes.json");
        try
        {
            if (!File.Exists(path))
            {
                return Result.Success(WelcomeSceneDslDocument.Empty);
            }

            return WelcomeSceneDslParser.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<WelcomeSceneDslDocument>("welcome scenes file unreadable: " + ex.Message);
        }
    }
}
