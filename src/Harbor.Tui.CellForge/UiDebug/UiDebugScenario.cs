using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>One message supplied to a history-replay or reconnect step.</summary>
public sealed record UiDebugMessage(string Role, string Text, string? Id = null);

/// <summary>One palette row supplied by a scripted scenario.</summary>
public sealed record UiDebugPaletteItem(
    string Title,
    string? Detail = null,
    string? Shortcut = null,
    string? Group = null,
    string? Id = null);

/// <summary>One scripted input/event for the headless UI debug session.</summary>
public sealed record UiDebugStep(
    string Op,
    string? Key = null,
    string? Text = null,
    string? Name = null,
    string? Title = null,
    string? Message = null,
    string? Detail = null,
    string? Id = null,
    string? Tool = null,
    string? Args = null,
    string? Output = null,
    string? Kind = null,
    string? SessionId = null,
    string? Theme = null,
    string? Button = null,
    string? Type = null,
    int? X = null,
    int? Y = null,
    int? Cols = null,
    int? Rows = null,
    int? Count = null,
    int? Delta = null,
    int? InputTokens = null,
    int? OutputTokens = null,
    long? CacheRead = null,
    long? CacheWrite = null,
    double? CostUsd = null,
    int? ContextTokens = null,
    int? ContextWindow = null,
    bool? Value = null,
    bool? IsError = null,
    bool? Cancelled = null,
    IReadOnlyList<UiDebugMessage>? Messages = null,
    IReadOnlyList<string>? Options = null,
    bool? Active = null,
    bool? Pinned = null,
    bool? Dirty = null,
    int? Ms = null,
    IReadOnlyList<UiDebugPaletteItem>? PaletteItems = null);

/// <summary>Declarative headless UI scenario: initial viewport/flags plus an ordered step list.</summary>
public sealed record UiDebugScenario(
    string Name = "scenario",
    int Cols = 120,
    int Rows = 36,
    string Theme = "harbor-dark",
    bool ReducedMotion = false,
    bool Chrome = true,
    bool IncludeSidebar = true,
    bool IncludeTabStrip = true,
    string Mascot = "off",
    bool Grid = false,
    bool CellGrid = false,
    string Model = "",
    string Provider = "",
    string Agent = AgentName.Fallback,
    string SessionId = "s1",
    string SessionTitle = "headless session",
    int ContextWindow = 0,
    IReadOnlyList<UiDebugStep>? Steps = null,
    bool Welcome = false,
    string Quips = "off",
    string QuipLocale = "auto",
    string MascotPackFile = "",
    string MascotCandidate = "",
    string MascotState = "",
    string MascotColor = "",
    long? MascotTick = null,
    string MascotPack = "",
    string MascotStyle = "mix",
    string WelcomeBackdrop = "swirl",
    string WelcomeScene = "auto",
    string WelcomeEffects = "full",
    string LastWelcomeScene = "",
    long? WelcomeTimeMs = null,
    string ShellPreset = "",
    int SidebarWidth = 0,
    int ContextWidth = 0,
    bool? ContextCollapsed = null,
    string PanelsPlacement = "",
    string Panel = "",
    string Overlay = "",
    bool WelcomeStage = false,
    bool Kitty = false)
{
    public IReadOnlyList<UiDebugStep> StepList => Steps ?? Array.Empty<UiDebugStep>();
}

/// <summary>
///     AOT-safe parser for the JSON scenario format. Uses <see cref="Utf8JsonReader" /> only —
///     no reflection-based serializer, no dynamic code.
/// </summary>
public static class UiDebugScenarioParser
{
    public static Result<UiDebugScenario> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result.Failure<UiDebugScenario>("scenario is empty");
        }

        try
        {
            var options = new JsonReaderOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64,
            };
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Result.Failure<UiDebugScenario>("scenario must be a JSON object");
            }

            Result<UiDebugScenario> parsed = ReadScenario(ref reader);
            if (parsed.IsFailure)
            {
                return parsed;
            }

            if (reader.Read())
            {
                return Result.Failure<UiDebugScenario>("unexpected trailing content after scenario object");
            }

            return parsed;
        }
        catch (JsonException ex)
        {
            return Result.Failure<UiDebugScenario>("invalid JSON: " + ex.Message);
        }
    }

    private static Result<UiDebugScenario> ReadScenario(ref Utf8JsonReader reader)
    {
        string name = "scenario";
        int cols = 120;
        int rows = 36;
        string theme = "harbor-dark";
        bool reducedMotion = false;
        bool chrome = true;
        bool sidebar = true;
        bool tabs = true;
        string mascot = "off";
        bool grid = false;
        bool cellGrid = false;
        string model = string.Empty;
        string provider = string.Empty;
        string agent = AgentName.Fallback;
        string sessionId = "s1";
        string sessionTitle = "headless session";
        int contextWindow = 0;
        bool welcome = false;
        string quips = "off";
        string quipLocale = "auto";
        string mascotPackFile = string.Empty;
        string mascotPack = string.Empty;
        string mascotCandidate = string.Empty;
        string mascotState = string.Empty;
        string mascotColor = string.Empty;
        long? mascotTick = null;
        string mascotStyle = "mix";
        string welcomeBackdrop = "swirl";
        string welcomeScene = "auto";
        string welcomeEffects = "full";
        string lastWelcomeScene = string.Empty;
        long? welcomeTimeMs = null;
        string shellPreset = string.Empty;
        int sidebarWidth = 0;
        int contextWidth = 0;
        bool? contextCollapsed = null;
        string panelsPlacement = string.Empty;
        string panel = string.Empty;
        string overlay = string.Empty;
        bool welcomeStage = false;
        bool kitty = false;
        var steps = new List<UiDebugStep>();

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (cols <= 0 || rows <= 0)
                {
                    return Result.Failure<UiDebugScenario>("cols and rows must be positive");
                }

                return Result.Success(new UiDebugScenario(
                    name, cols, rows, theme, reducedMotion, chrome, sidebar, tabs, mascot, grid, cellGrid,
                    model, provider, agent, sessionId, sessionTitle, contextWindow, steps,
                    welcome, quips, quipLocale, mascotPackFile, mascotCandidate, mascotState,
                    mascotColor, mascotTick, mascotPack, mascotStyle, welcomeBackdrop,
                    welcomeScene, welcomeEffects, lastWelcomeScene, welcomeTimeMs,
                    shellPreset, sidebarWidth, contextWidth, contextCollapsed,
                    panelsPlacement, panel, overlay, welcomeStage, kitty));
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return Result.Failure<UiDebugScenario>("expected a scenario property name");
            }

            string property = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return Result.Failure<UiDebugScenario>($"missing value after '{property}'");
            }

            switch (property)
            {
                case "name":
                    if (!TryString(ref reader, out string? nameValue, out string? nameError))
                    {
                        return Result.Failure<UiDebugScenario>(nameError!);
                    }

                    name = nameValue ?? "scenario";
                    break;
                case "cols":
                    if (!TryInt(ref reader, out int colsValue, out string? colsError))
                    {
                        return Result.Failure<UiDebugScenario>(colsError!);
                    }

                    cols = colsValue;
                    break;
                case "rows":
                    if (!TryInt(ref reader, out int rowsValue, out string? rowsError))
                    {
                        return Result.Failure<UiDebugScenario>(rowsError!);
                    }

                    rows = rowsValue;
                    break;
                case "theme":
                    if (!TryString(ref reader, out string? themeValue, out string? themeError))
                    {
                        return Result.Failure<UiDebugScenario>(themeError!);
                    }

                    theme = themeValue!;
                    break;
                case "reducedMotion":
                    if (!TryBool(ref reader, out bool reducedValue, out string? reducedError))
                    {
                        return Result.Failure<UiDebugScenario>(reducedError!);
                    }

                    reducedMotion = reducedValue;
                    break;
                case "chrome":
                    if (!TryBool(ref reader, out bool chromeValue, out string? chromeError))
                    {
                        return Result.Failure<UiDebugScenario>(chromeError!);
                    }

                    chrome = chromeValue;
                    break;
                case "sidebar":
                    if (!TryBool(ref reader, out bool sidebarValue, out string? sidebarError))
                    {
                        return Result.Failure<UiDebugScenario>(sidebarError!);
                    }

                    sidebar = sidebarValue;
                    break;
                case "tabs":
                    if (!TryBool(ref reader, out bool tabsValue, out string? tabsError))
                    {
                        return Result.Failure<UiDebugScenario>(tabsError!);
                    }

                    tabs = tabsValue;
                    break;
                case "mascot":
                    if (!TryString(ref reader, out string? mascotValue, out string? mascotError))
                    {
                        return Result.Failure<UiDebugScenario>(mascotError!);
                    }

                    mascot = mascotValue!;
                    break;
                case "grid":
                    if (!TryBool(ref reader, out bool gridValue, out string? gridError))
                    {
                        return Result.Failure<UiDebugScenario>(gridError!);
                    }

                    grid = gridValue;
                    break;
                case "cellGrid":
                    if (!TryBool(ref reader, out bool cellGridValue, out string? cellGridError))
                    {
                        return Result.Failure<UiDebugScenario>(cellGridError!);
                    }

                    cellGrid = cellGridValue;
                    break;
                case "model":
                    if (!TryString(ref reader, out string? modelValue, out string? modelError))
                    {
                        return Result.Failure<UiDebugScenario>(modelError!);
                    }

                    model = modelValue!;
                    break;
                case "provider":
                    if (!TryString(ref reader, out string? providerValue, out string? providerError))
                    {
                        return Result.Failure<UiDebugScenario>(providerError!);
                    }

                    provider = providerValue!;
                    break;
                case "agent":
                    if (!TryString(ref reader, out string? agentValue, out string? agentError))
                    {
                        return Result.Failure<UiDebugScenario>(agentError!);
                    }

                    agent = agentValue!;
                    break;
                case "sessionId":
                    if (!TryString(ref reader, out string? sessionValue, out string? sessionError))
                    {
                        return Result.Failure<UiDebugScenario>(sessionError!);
                    }

                    sessionId = sessionValue!;
                    break;
                case "sessionTitle":
                    if (!TryString(ref reader, out string? titleValue, out string? titleError))
                    {
                        return Result.Failure<UiDebugScenario>(titleError!);
                    }

                    sessionTitle = titleValue!;
                    break;
                case "contextWindow":
                    if (!TryInt(ref reader, out int windowValue, out string? windowError))
                    {
                        return Result.Failure<UiDebugScenario>(windowError!);
                    }

                    contextWindow = windowValue;
                    break;
                case "welcome":
                    if (!TryBool(ref reader, out bool welcomeValue, out string? welcomeError))
                    {
                        return Result.Failure<UiDebugScenario>(welcomeError!);
                    }

                    welcome = welcomeValue;
                    break;
                case "quips":
                    if (!TryString(ref reader, out string? quipsValue, out string? quipsError))
                    {
                        return Result.Failure<UiDebugScenario>(quipsError!);
                    }

                    quips = quipsValue ?? "off";
                    break;
                case "quipLocale":
                    if (!TryString(ref reader, out string? localeValue, out string? localeError))
                    {
                        return Result.Failure<UiDebugScenario>(localeError!);
                    }

                    quipLocale = localeValue ?? "auto";
                    break;
                case "mascotPackFile":
                    if (!TryString(ref reader, out string? packFileValue, out string? packFileError))
                    {
                        return Result.Failure<UiDebugScenario>(packFileError!);
                    }

                    mascotPackFile = packFileValue ?? string.Empty;
                    break;
                case "mascotPack":
                    if (!TryString(ref reader, out string? packValue, out string? packError))
                    {
                        return Result.Failure<UiDebugScenario>(packError!);
                    }

                    mascotPack = packValue ?? string.Empty;
                    break;
                case "mascotCandidate":
                    if (!TryString(ref reader, out string? candidateValue, out string? candidateError))
                    {
                        return Result.Failure<UiDebugScenario>(candidateError!);
                    }

                    mascotCandidate = candidateValue ?? string.Empty;
                    break;
                case "mascotState":
                case "mascotMood":
                    if (!TryString(ref reader, out string? stateValue, out string? stateError))
                    {
                        return Result.Failure<UiDebugScenario>(stateError!);
                    }

                    mascotState = stateValue ?? string.Empty;
                    break;
                case "mascotColor":
                    if (!TryString(ref reader, out string? colorValue, out string? colorError))
                    {
                        return Result.Failure<UiDebugScenario>(colorError!);
                    }

                    mascotColor = colorValue ?? string.Empty;
                    break;
                case "mascotTick":
                    if (!TryNullableLong(ref reader, out long? tickValue, out string? tickError))
                    {
                        return Result.Failure<UiDebugScenario>(tickError!);
                    }

                    mascotTick = tickValue;
                    break;
                case "mascotStyle":
                    if (!TryString(ref reader, out string? styleValue, out string? styleError))
                    {
                        return Result.Failure<UiDebugScenario>(styleError!);
                    }

                    mascotStyle = styleValue ?? "mix";
                    break;
                case "welcomeBackdrop":
                    if (!TryString(ref reader, out string? backdropValue, out string? backdropError))
                    {
                        return Result.Failure<UiDebugScenario>(backdropError!);
                    }

                    welcomeBackdrop = backdropValue ?? "swirl";
                    break;
                case "welcomeScene":
                    if (!TryString(ref reader, out string? sceneValue, out string? sceneError))
                    {
                        return Result.Failure<UiDebugScenario>(sceneError!);
                    }

                    welcomeScene = sceneValue ?? "auto";
                    break;
                case "welcomeEffects":
                    if (!TryString(ref reader, out string? effectsValue, out string? effectsError))
                    {
                        return Result.Failure<UiDebugScenario>(effectsError!);
                    }

                    welcomeEffects = effectsValue ?? "full";
                    break;
                case "lastWelcomeScene":
                    if (!TryString(ref reader, out string? lastSceneValue, out string? lastSceneError))
                    {
                        return Result.Failure<UiDebugScenario>(lastSceneError!);
                    }

                    lastWelcomeScene = lastSceneValue ?? string.Empty;
                    break;
                case "welcomeTimeMs":
                    if (!TryNullableLong(ref reader, out long? welcomeTimeValue, out string? welcomeTimeError))
                    {
                        return Result.Failure<UiDebugScenario>(welcomeTimeError!);
                    }

                    welcomeTimeMs = welcomeTimeValue;
                    break;
                case "shellPreset":
                    if (!TryString(ref reader, out string? shellPresetValue, out string? shellPresetError))
                    {
                        return Result.Failure<UiDebugScenario>(shellPresetError!);
                    }

                    shellPreset = shellPresetValue ?? string.Empty;
                    break;
                case "sidebarWidth":
                    if (!TryInt(ref reader, out int sidebarWidthValue, out string? sidebarWidthError))
                    {
                        return Result.Failure<UiDebugScenario>(sidebarWidthError!);
                    }

                    sidebarWidth = sidebarWidthValue;
                    break;
                case "contextWidth":
                    if (!TryInt(ref reader, out int contextWidthValue, out string? contextWidthError))
                    {
                        return Result.Failure<UiDebugScenario>(contextWidthError!);
                    }

                    contextWidth = contextWidthValue;
                    break;
                case "contextCollapsed":
                    if (!TryBool(ref reader, out bool contextCollapsedValue, out string? contextCollapsedError))
                    {
                        return Result.Failure<UiDebugScenario>(contextCollapsedError!);
                    }

                    contextCollapsed = contextCollapsedValue;
                    break;
                case "panelsPlacement":
                    if (!TryString(ref reader, out string? panelsPlacementValue, out string? panelsPlacementError))
                    {
                        return Result.Failure<UiDebugScenario>(panelsPlacementError!);
                    }

                    panelsPlacement = panelsPlacementValue ?? string.Empty;
                    break;
                case "panel":
                    if (!TryString(ref reader, out string? panelValue, out string? panelError))
                    {
                        return Result.Failure<UiDebugScenario>(panelError!);
                    }

                    panel = panelValue ?? string.Empty;
                    break;
                case "overlay":
                    if (!TryString(ref reader, out string? overlayValue, out string? overlayError))
                    {
                        return Result.Failure<UiDebugScenario>(overlayError!);
                    }

                    overlay = overlayValue ?? string.Empty;
                    break;
                case "welcomeStage":
                    if (!TryBool(ref reader, out bool welcomeStageValue, out string? welcomeStageError))
                    {
                        return Result.Failure<UiDebugScenario>(welcomeStageError!);
                    }

                    welcomeStage = welcomeStageValue;
                    break;
                case "kitty":
                    if (!TryBool(ref reader, out bool kittyValue, out string? kittyError))
                    {
                        return Result.Failure<UiDebugScenario>(kittyError!);
                    }

                    kitty = kittyValue;
                    break;
                case "steps":
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        return Result.Failure<UiDebugScenario>("'steps' must be an array");
                    }

                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            break;
                        }

                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<UiDebugScenario>("each step must be an object");
                        }

                        Result<UiDebugStep> step = ReadStep(ref reader);
                        if (step.IsFailure)
                        {
                            return step.ConvertFailure<UiDebugScenario>();
                        }

                        steps.Add(step.Value);
                    }

                    break;
                default:
                    return Result.Failure<UiDebugScenario>($"unknown scenario property '{property}'");
            }
        }

        return Result.Failure<UiDebugScenario>("scenario object is not closed");
    }

    private static Result<UiDebugStep> ReadStep(ref Utf8JsonReader reader)
    {
        string? op = null;
        string? key = null;
        string? text = null;
        string? name = null;
        string? title = null;
        string? message = null;
        string? detail = null;
        string? id = null;
        string? tool = null;
        string? args = null;
        string? output = null;
        string? kind = null;
        string? sessionId = null;
        string? theme = null;
        string? button = null;
        string? type = null;
        int? x = null;
        int? y = null;
        int? cols = null;
        int? rows = null;
        int? count = null;
        int? delta = null;
        int? inputTokens = null;
        int? outputTokens = null;
        long? cacheRead = null;
        long? cacheWrite = null;
        double? costUsd = null;
        int? contextTokens = null;
        int? contextWindow = null;
        bool? value = null;
        bool? isError = null;
        bool? cancelled = null;
        List<UiDebugMessage>? messages = null;
        List<string>? options = null;
        bool? active = null;
        bool? pinned = null;
        bool? dirty = null;
        int? ms = null;
        List<UiDebugPaletteItem>? paletteItems = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return string.IsNullOrWhiteSpace(op)
                    ? Result.Failure<UiDebugStep>("step is missing 'op'")
                    : Result.Success(new UiDebugStep(
                        op!, key, text, name, title, message, detail, id, tool, args, output, kind,
                        sessionId, theme, button, type, x, y, cols, rows, count, delta, inputTokens,
                        outputTokens, cacheRead, cacheWrite, costUsd, contextTokens, contextWindow,
                        value, isError, cancelled, messages, options, active, pinned, dirty, ms,
                        paletteItems));
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return Result.Failure<UiDebugStep>("expected a step property name");
            }

            string property = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return Result.Failure<UiDebugStep>($"missing value after '{property}'");
            }

            switch (property)
            {
                case "op":
                    if (!TryString(ref reader, out op, out string? opError))
                    {
                        return Result.Failure<UiDebugStep>(opError!);
                    }

                    break;
                case "key":
                    if (!TryString(ref reader, out key, out string? keyError))
                    {
                        return Result.Failure<UiDebugStep>(keyError!);
                    }

                    break;
                case "text":
                    if (!TryString(ref reader, out text, out string? textError))
                    {
                        return Result.Failure<UiDebugStep>(textError!);
                    }

                    break;
                case "name":
                    if (!TryString(ref reader, out name, out string? nameError))
                    {
                        return Result.Failure<UiDebugStep>(nameError!);
                    }

                    break;
                case "title":
                    if (!TryString(ref reader, out title, out string? titleError))
                    {
                        return Result.Failure<UiDebugStep>(titleError!);
                    }

                    break;
                case "message":
                    if (!TryString(ref reader, out message, out string? messageError))
                    {
                        return Result.Failure<UiDebugStep>(messageError!);
                    }

                    break;
                case "detail":
                    if (!TryString(ref reader, out detail, out string? detailError))
                    {
                        return Result.Failure<UiDebugStep>(detailError!);
                    }

                    break;
                case "id":
                    if (!TryString(ref reader, out id, out string? idError))
                    {
                        return Result.Failure<UiDebugStep>(idError!);
                    }

                    break;
                case "tool":
                    if (!TryString(ref reader, out tool, out string? toolError))
                    {
                        return Result.Failure<UiDebugStep>(toolError!);
                    }

                    break;
                case "args":
                    if (!TryString(ref reader, out args, out string? argsError))
                    {
                        return Result.Failure<UiDebugStep>(argsError!);
                    }

                    break;
                case "output":
                    if (!TryString(ref reader, out output, out string? outputError))
                    {
                        return Result.Failure<UiDebugStep>(outputError!);
                    }

                    break;
                case "kind":
                    if (!TryString(ref reader, out kind, out string? kindError))
                    {
                        return Result.Failure<UiDebugStep>(kindError!);
                    }

                    break;
                case "sessionId":
                    if (!TryString(ref reader, out sessionId, out string? sessionError))
                    {
                        return Result.Failure<UiDebugStep>(sessionError!);
                    }

                    break;
                case "theme":
                    if (!TryString(ref reader, out theme, out string? themeError))
                    {
                        return Result.Failure<UiDebugStep>(themeError!);
                    }

                    break;
                case "button":
                    if (!TryString(ref reader, out button, out string? buttonError))
                    {
                        return Result.Failure<UiDebugStep>(buttonError!);
                    }

                    break;
                case "type":
                    if (!TryString(ref reader, out type, out string? typeError))
                    {
                        return Result.Failure<UiDebugStep>(typeError!);
                    }

                    break;
                case "x":
                    if (!TryNullableInt(ref reader, out x, out string? xError))
                    {
                        return Result.Failure<UiDebugStep>(xError!);
                    }

                    break;
                case "y":
                    if (!TryNullableInt(ref reader, out y, out string? yError))
                    {
                        return Result.Failure<UiDebugStep>(yError!);
                    }

                    break;
                case "cols":
                    if (!TryNullableInt(ref reader, out cols, out string? colsError))
                    {
                        return Result.Failure<UiDebugStep>(colsError!);
                    }

                    break;
                case "rows":
                    if (!TryNullableInt(ref reader, out rows, out string? rowsError))
                    {
                        return Result.Failure<UiDebugStep>(rowsError!);
                    }

                    break;
                case "count":
                    if (!TryNullableInt(ref reader, out count, out string? countError))
                    {
                        return Result.Failure<UiDebugStep>(countError!);
                    }

                    break;
                case "delta":
                    if (!TryNullableInt(ref reader, out delta, out string? deltaError))
                    {
                        return Result.Failure<UiDebugStep>(deltaError!);
                    }

                    break;
                case "inputTokens":
                    if (!TryNullableInt(ref reader, out inputTokens, out string? inputError))
                    {
                        return Result.Failure<UiDebugStep>(inputError!);
                    }

                    break;
                case "outputTokens":
                    if (!TryNullableInt(ref reader, out outputTokens, out string? outputTokensError))
                    {
                        return Result.Failure<UiDebugStep>(outputTokensError!);
                    }

                    break;
                case "cacheRead":
                    if (!TryNullableLong(ref reader, out cacheRead, out string? cacheReadError))
                    {
                        return Result.Failure<UiDebugStep>(cacheReadError!);
                    }

                    break;
                case "cacheWrite":
                    if (!TryNullableLong(ref reader, out cacheWrite, out string? cacheWriteError))
                    {
                        return Result.Failure<UiDebugStep>(cacheWriteError!);
                    }

                    break;
                case "costUsd":
                    if (!TryNullableDouble(ref reader, out costUsd, out string? costError))
                    {
                        return Result.Failure<UiDebugStep>(costError!);
                    }

                    break;
                case "contextTokens":
                    if (!TryNullableInt(ref reader, out contextTokens, out string? contextTokensError))
                    {
                        return Result.Failure<UiDebugStep>(contextTokensError!);
                    }

                    break;
                case "contextWindow":
                    if (!TryNullableInt(ref reader, out contextWindow, out string? contextWindowError))
                    {
                        return Result.Failure<UiDebugStep>(contextWindowError!);
                    }

                    break;
                case "value":
                    if (!TryBool(ref reader, out bool boolValue, out string? valueError))
                    {
                        return Result.Failure<UiDebugStep>(valueError!);
                    }

                    value = boolValue;
                    break;
                case "isError":
                    if (!TryBool(ref reader, out bool errorValue, out string? isErrorError))
                    {
                        return Result.Failure<UiDebugStep>(isErrorError!);
                    }

                    isError = errorValue;
                    break;
                case "cancelled":
                    if (!TryBool(ref reader, out bool cancelledValue, out string? cancelledError))
                    {
                        return Result.Failure<UiDebugStep>(cancelledError!);
                    }

                    cancelled = cancelledValue;
                    break;
                case "messages":
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        return Result.Failure<UiDebugStep>("'messages' must be an array");
                    }

                    messages = [];
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            break;
                        }

                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<UiDebugStep>("each message must be an object");
                        }

                        Result<UiDebugMessage> messageResult = ReadMessage(ref reader);
                        if (messageResult.IsFailure)
                        {
                            return messageResult.ConvertFailure<UiDebugStep>();
                        }

                        messages.Add(messageResult.Value);
                    }

                    break;
                case "options":
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        return Result.Failure<UiDebugStep>("'options' must be an array");
                    }

                    options = [];
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            break;
                        }

                        if (!TryString(ref reader, out string? optionValue, out string? optionError))
                        {
                            return Result.Failure<UiDebugStep>(optionError!);
                        }

                        options.Add(optionValue ?? string.Empty);
                    }

                    break;
                case "active":
                    if (!TryBool(ref reader, out bool activeValue, out string? activeError))
                    {
                        return Result.Failure<UiDebugStep>(activeError!);
                    }

                    active = activeValue;
                    break;
                case "pinned":
                    if (!TryBool(ref reader, out bool pinnedValue, out string? pinnedError))
                    {
                        return Result.Failure<UiDebugStep>(pinnedError!);
                    }

                    pinned = pinnedValue;
                    break;
                case "dirty":
                    if (!TryBool(ref reader, out bool dirtyValue, out string? dirtyError))
                    {
                        return Result.Failure<UiDebugStep>(dirtyError!);
                    }

                    dirty = dirtyValue;
                    break;
                case "ms":
                    if (!TryNullableInt(ref reader, out ms, out string? msError))
                    {
                        return Result.Failure<UiDebugStep>(msError!);
                    }

                    break;
                case "paletteItems":
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        return Result.Failure<UiDebugStep>("'paletteItems' must be an array");
                    }

                    paletteItems = [];
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            break;
                        }

                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<UiDebugStep>("each palette item must be an object");
                        }

                        string? itemTitle = null;
                        string? itemDetail = null;
                        string? itemShortcut = null;
                        string? itemGroup = null;
                        string? itemId = null;
                        while (reader.Read())
                        {
                            if (reader.TokenType == JsonTokenType.EndObject)
                            {
                                break;
                            }

                            if (reader.TokenType != JsonTokenType.PropertyName)
                            {
                                return Result.Failure<UiDebugStep>("expected a palette item property name");
                            }

                            string itemProperty = reader.GetString() ?? string.Empty;
                            if (!reader.Read())
                            {
                                return Result.Failure<UiDebugStep>($"missing value after '{itemProperty}'");
                            }

                            if (string.Equals(itemProperty, "title", StringComparison.Ordinal))
                            {
                                if (!TryString(ref reader, out itemTitle, out string? itemTitleError))
                                {
                                    return Result.Failure<UiDebugStep>(itemTitleError!);
                                }
                            }
                            else if (string.Equals(itemProperty, "detail", StringComparison.Ordinal))
                            {
                                if (!TryString(ref reader, out itemDetail, out string? itemDetailError))
                                {
                                    return Result.Failure<UiDebugStep>(itemDetailError!);
                                }
                            }
                            else if (string.Equals(itemProperty, "shortcut", StringComparison.Ordinal))
                            {
                                if (!TryString(ref reader, out itemShortcut, out string? itemShortcutError))
                                {
                                    return Result.Failure<UiDebugStep>(itemShortcutError!);
                                }
                            }
                            else if (string.Equals(itemProperty, "group", StringComparison.Ordinal))
                            {
                                if (!TryString(ref reader, out itemGroup, out string? itemGroupError))
                                {
                                    return Result.Failure<UiDebugStep>(itemGroupError!);
                                }
                            }
                            else if (string.Equals(itemProperty, "id", StringComparison.Ordinal))
                            {
                                if (!TryString(ref reader, out itemId, out string? itemIdError))
                                {
                                    return Result.Failure<UiDebugStep>(itemIdError!);
                                }
                            }
                            else
                            {
                                return Result.Failure<UiDebugStep>($"unknown palette item property '{itemProperty}'");
                            }
                        }

                        if (string.IsNullOrWhiteSpace(itemTitle))
                        {
                            return Result.Failure<UiDebugStep>("palette item is missing 'title'");
                        }

                        paletteItems.Add(new UiDebugPaletteItem(itemTitle!, itemDetail, itemShortcut, itemGroup, itemId));
                    }

                    break;
                default:
                    return Result.Failure<UiDebugStep>($"unknown step property '{property}'");
            }
        }

        return Result.Failure<UiDebugStep>("step object is not closed");
    }

    private static Result<UiDebugMessage> ReadMessage(ref Utf8JsonReader reader)
    {
        string role = string.Empty;
        string text = string.Empty;
        string? id = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (string.IsNullOrWhiteSpace(role))
                {
                    return Result.Failure<UiDebugMessage>("message is missing 'role'");
                }

                return Result.Success(new UiDebugMessage(role, text, id));
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return Result.Failure<UiDebugMessage>("expected a message property name");
            }

            string property = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return Result.Failure<UiDebugMessage>($"missing value after '{property}'");
            }

            switch (property)
            {
                case "role":
                    if (!TryString(ref reader, out string? roleValue, out string? roleError))
                    {
                        return Result.Failure<UiDebugMessage>(roleError!);
                    }

                    role = roleValue!;
                    break;
                case "text":
                    if (!TryString(ref reader, out string? textValue, out string? textError))
                    {
                        return Result.Failure<UiDebugMessage>(textError!);
                    }

                    text = textValue!;
                    break;
                case "id":
                    if (!TryString(ref reader, out id, out string? idError))
                    {
                        return Result.Failure<UiDebugMessage>(idError!);
                    }

                    break;
                default:
                    return Result.Failure<UiDebugMessage>($"unknown message property '{property}'");
            }
        }

        return Result.Failure<UiDebugMessage>("message object is not closed");
    }

    private static bool TryString(
        ref Utf8JsonReader reader,
        out string? value,
        out string? error)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            value = null;
            error = "expected a string value";
            return false;
        }

        value = reader.GetString();
        error = null;
        return true;
    }

    private static bool TryBool(ref Utf8JsonReader reader, out bool value, out string? error)
    {
        if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
        {
            value = false;
            error = "expected a boolean value";
            return false;
        }

        value = reader.GetBoolean();
        error = null;
        return true;
    }

    private static bool TryInt(ref Utf8JsonReader reader, out int value, out string? error)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out value))
        {
            value = 0;
            error = "expected an integer value";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryNullableInt(ref Utf8JsonReader reader, out int? value, out string? error)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            value = null;
            error = null;
            return true;
        }

        if (!TryInt(ref reader, out int parsed, out error))
        {
            value = null;
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryNullableLong(ref Utf8JsonReader reader, out long? value, out string? error)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            value = null;
            error = null;
            return true;
        }

        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out long parsed))
        {
            value = null;
            error = "expected an integer value";
            return false;
        }

        value = parsed;
        error = null;
        return true;
    }

    private static bool TryNullableDouble(ref Utf8JsonReader reader, out double? value, out string? error)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            value = null;
            error = null;
            return true;
        }

        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out double parsed))
        {
            value = null;
            error = "expected a number value";
            return false;
        }

        value = parsed;
        error = null;
        return true;
    }
}
