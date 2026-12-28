using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
namespace Harbor.App.Cli.Commands;

/// <summary>One entry in the built-in headless UI debug gallery.</summary>
internal sealed record UiDebugGalleryScenario(
    string Id,
    string Group,
    string Title,
    string Description,
    IReadOnlyList<string> Tags,
    UiDebugScenario Scenario);

/// <summary>
///     The deterministic UI debug/gallery matrix: every important screen, state,
///     panel, overlay, layout, theme, size and interaction flow rendered headlessly
///     without an LLM. Driven by <c>harbor ui-debug --all</c>.
/// </summary>
internal static class UiDebugGallery
{
    private static readonly Lazy<IReadOnlyList<UiDebugGalleryScenario>> LazyAll =
        new(BuildAll, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly UiDebugStep[] DefaultFrameStep = [new("frame")];

    private static readonly string[] MascotStateNames =
    [
        "idle", "thinking", "working", "approval", "subagents", "reconnecting", "error", "success",
        "sleep", "boop", "usertyping", "streaming", "toolread", "tooledit", "toolbash",
        "cachejackpot", "highcontext", "compacting", "restored", "undo", "abort",
    ];

    private static readonly string[] RequiredThemes = ["harbor-dark", "harbor-light", "harbor-warm", "harbor-cool"];
    private static readonly string[] RequiredSizes = ["80x24", "108x34", "140x40", "180x48"];
    private static readonly string[] RequiredPanelPlacements = ["dock", "page"];
    private static readonly string[] RequiredPanelSizes = ["dock", "page", "narrow"];
    private static readonly string[] RequiredContexts = ["expanded", "collapsed", "rail", "hidden"];
    private static readonly string[] RequiredMascotModes = ["panel", "footer", "compact", "off", "kitty"];
    private static readonly string[] RequiredKitty = ["true"];
    private static readonly string[] RequiredWelcomeStages = ["legacy", "stage"];
    private static readonly string[] RequiredMarkdown =
        ["table", "table-wide", "table-long", "inline", "code", "headings", "lists"];
    private static readonly string[] RequiredDiff =
        ["inline-collapsed", "inline-expanded", "panel-list", "panel-detail", "panel-page", "panel-split", "approval-dialog"];
    private static readonly string[] RequiredDialogs = ["confirm", "select", "alert", "prompt", "approval"];
    private static readonly string[] RequiredPaletteModes =
        ["launcher", "default", "root", "panels", "keybindings", "search", "no-matches"];
    private static readonly string[] RequiredOverlays =
        ["settings", "model-picker", "sessions", "provider-auth", "context", "file-picker", "dialog"];

    internal static IReadOnlyList<UiDebugGalleryScenario> All => LazyAll.Value;

    internal static string GroupNames => string.Join(", ", All.Select(static s => s.Group).Distinct(StringComparer.Ordinal));

    internal static IReadOnlyList<string> Validate(IReadOnlyList<UiDebugGalleryScenario> scenarios)
    {
        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var tags = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (UiDebugGalleryScenario entry in scenarios)
        {
            if (!ids.Add(entry.Id))
            {
                errors.Add("duplicate scenario id: " + entry.Id);
            }

            if (!IsValidId(entry.Id))
            {
                errors.Add("invalid scenario id (use lowercase letters, digits, dashes): " + entry.Id);
            }

            if (!entry.Scenario.StepList.Any(static step => string.Equals(step.Op, "frame", StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add("scenario has no frame step: " + entry.Id);
            }

            foreach (string tag in entry.Tags)
            {
                int colon = tag.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                string key = tag[..colon];
                string value = tag[(colon + 1)..];
                HashSet<string>? set = tags.GetValueOrDefault(key);
                if (set is null)
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    tags[key] = set;
                }

                _ = set.Add(value);
            }
        }

        RequireValues(errors, tags, "theme", RequiredThemes);
        RequireValues(errors, tags, "size", RequiredSizes);
        RequireValues(errors, tags, "shell", UiSettings.ShellPresetChoices);
        RequireValues(errors, tags, "panels-placement", RequiredPanelPlacements);
        RequireValues(errors, tags, "panel-size", RequiredPanelSizes);
        RequireValues(errors, tags, "context", RequiredContexts);
        RequireValues(errors, tags, "welcome-stage", RequiredWelcomeStages);
        RequireValues(errors, tags, "welcome-scene", UiSettings.WelcomeSceneChoices);
        RequireValues(errors, tags, "welcome-backdrop", UiSettings.WelcomeBackdropChoices);
        RequireValues(errors, tags, "welcome-effects", UiSettings.WelcomeEffectsChoices);
        RequireValues(errors, tags, "mascot-candidate", UiSettings.MascotCandidateChoices);
        RequireValues(errors, tags, "mascot-state", MascotStateNames);
        RequireValues(errors, tags, "mascot-mode", RequiredMascotModes);
        RequireValues(errors, tags, "kitty", RequiredKitty);
        RequireValues(errors, tags, "markdown", RequiredMarkdown);
        RequireValues(errors, tags, "diff", RequiredDiff);
        RequireValues(errors, tags, "dialog", RequiredDialogs);
        RequireValues(errors, tags, "palette", RequiredPaletteModes);
        RequireValues(errors, tags, "overlay", RequiredOverlays);
        RequireValues(errors, tags, "settings", SettingsCatalog.CategoryTitles.Select(static c => c.ToLowerInvariant()));

        HarborPanelCatalog preview = HarborPanelCatalog.CreateDefault();
        RequireValues(errors, tags, "panel", preview.Registry.All.Select(static p => p.Id));
        foreach (IPanelProvider provider in preview.Registry.All)
        {
            foreach (string panelSize in RequiredPanelSizes)
            {
                bool covered = scenarios.Any(entry =>
                    entry.Tags.Contains("panel:" + provider.Id, StringComparer.OrdinalIgnoreCase)
                    && entry.Tags.Contains("panel-size:" + panelSize, StringComparer.OrdinalIgnoreCase));
                if (!covered)
                {
                    errors.Add($"matrix gap: panel:{provider.Id}:{panelSize}");
                }
            }
        }
        foreach (UiDebugGalleryScenario entry in scenarios)
        {
            if (entry.Group.Length == 0)
            {
                errors.Add("scenario has empty group: " + entry.Id);
            }

            if (entry.Title.Length == 0 || entry.Description.Length == 0)
            {
                errors.Add("scenario has empty title/description: " + entry.Id);
            }

            for (int i = 1; i < entry.Tags.Count; i++)
            {
                if (string.Equals(entry.Tags[i], entry.Tags[i - 1], StringComparison.Ordinal))
                {
                    errors.Add("duplicate tag on " + entry.Id + ": " + entry.Tags[i]);
                }
            }
        }

        return errors;
    }

    private static void RequireValues(
        List<string> errors,
        Dictionary<string, HashSet<string>> tags,
        string key,
        IEnumerable<string> required)
    {
        HashSet<string>? covered = tags.GetValueOrDefault(key);
        foreach (string value in required)
        {
            if (covered is null || !covered.Contains(value))
            {
                errors.Add($"matrix gap: {key}:{value}");
            }
        }
    }

    private static bool IsValidId(string id)
    {
        if (id.Length == 0)
        {
            return false;
        }

        foreach (char c in id)
        {
            bool ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' || c == '-';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<UiDebugGalleryScenario> BuildAll()
    {
        var list = new List<UiDebugGalleryScenario>();
        AddWelcome(list);
        AddMascot(list);
        AddWorkspace(list);
        AddSettings(list);
        AddPalette(list);
        AddPanels(list);
        AddOverlays(list);
        AddLayouts(list);
        AddThemesAndSizes(list);
        AddInteractions(list);
        AddRegressions(list);
        return list;
    }

    private static void Add(
        List<UiDebugGalleryScenario> list,
        string id,
        string group,
        string title,
        string description,
        string[] tags,
        UiDebugScenario scenario)
    {
        UiDebugScenario renderable = scenario with
        {
            Name = id,
            Grid = true,
            CellGrid = true,
            Steps = PrepareSteps(scenario),
        };
        list.Add(new UiDebugGalleryScenario(id, group, title, description, tags, renderable));
    }

    private static IReadOnlyList<UiDebugStep> PrepareSteps(UiDebugScenario scenario)
    {
        IReadOnlyList<UiDebugStep> source = scenario.StepList.Count > 0 ? scenario.StepList : DefaultFrameStep;
        var steps = new List<UiDebugStep>(source.Count + 2);
        bool hasSessions = source.Any(static step => string.Equals(step.Op, "demosessions", StringComparison.OrdinalIgnoreCase));
        bool hasTabOps = source.Any(static step => IsTabOp(step.Op));
        if (!hasSessions)
        {
            steps.Add(new UiDebugStep("demosessions"));
        }

        bool legacyWelcome = scenario.Welcome && string.IsNullOrEmpty(scenario.ShellPreset);
        if (!hasTabOps && !legacyWelcome)
        {
            steps.Add(new UiDebugStep("opentab", SessionId: scenario.SessionId, Title: "Fix overlay z-order", Active: true));
        }

        steps.AddRange(source);
        return steps;
    }

    private static bool IsTabOp(string op) =>
        string.Equals(op, "opentab", StringComparison.OrdinalIgnoreCase)
        || string.Equals(op, "closetab", StringComparison.OrdinalIgnoreCase)
        || string.Equals(op, "activatetab", StringComparison.OrdinalIgnoreCase)
        || string.Equals(op, "selecttab", StringComparison.OrdinalIgnoreCase);

    private static void AddWelcome(List<UiDebugGalleryScenario> list)
    {
        Add(list, "welcome-legacy-140x40", "welcome", "Legacy welcome splash at 140x40",
            "Welcome splash with 3D Portopus, Russian quips and full backdrop.",
            ["welcome", "welcome-stage:legacy", "size:140x40", "mascot-candidate:portopus", "welcome-backdrop:swirl", "welcome-effects:full", "theme:harbor-dark"],
            Make(welcome: true, welcomeStage: false, mascot: "3d", mascotCandidate: "portopus", quips: "ru-memes", quipLocale: "ru",
                welcomeTimeMs: 1000, mascotTick: 1000, steps: [Frame()]));

        Add(list, "welcome-legacy-80x24", "welcome", "Legacy welcome splash narrow",
            "Welcome splash on an 80x24 terminal with quips enabled.",
            ["welcome", "welcome-stage:legacy", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, welcome: true, mascot: "3d", mascotCandidate: "portopus", quips: "en", quipLocale: "en",
                welcomeTimeMs: 1000, mascotTick: 1000, steps: [Frame()]));

        foreach (string scene in UiSettings.WelcomeSceneChoices)
        {
            Add(list, "welcome-scene-" + Slug(scene), "welcome", "Welcome stage scene: " + scene,
                "Full welcome stage scene rendering with the shell welcome layout (sessions and context sidebars hidden).",
                ["welcome", "welcome-stage:stage", "welcome-scene:" + scene, "welcome-effects:full", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:140x40"],
                Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: scene, welcomeEffects: "full",
                    welcomeBackdrop: "swirl", welcomeTimeMs: 1500, steps: [Frame()]));
        }

        foreach (string backdrop in UiSettings.WelcomeBackdropChoices)
        {
            Add(list, "welcome-backdrop-" + Slug(backdrop), "welcome", "Welcome backdrop: " + backdrop,
                "Legacy welcome splash with the selected animated backdrop.",
                ["welcome", "welcome-stage:legacy", "welcome-backdrop:" + backdrop, "welcome-effects:full", "size:140x40"],
                Make(welcome: true, welcomeBackdrop: backdrop, mascot: "3d", mascotCandidate: "portopus", welcomeTimeMs: 1000, mascotTick: 1000));

            Add(list, "welcome-stage-backdrop-" + Slug(backdrop), "welcome", "Welcome stage backdrop: " + backdrop,
                "Full welcome stage with the selected backdrop and shell welcome layout.",
                ["welcome", "welcome-stage:stage", "welcome-backdrop:" + backdrop, "welcome-effects:full", "welcome-scene:auto", "shell:left", "context:hidden", "size:140x40"],
                Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto", welcomeEffects: "full",
                    welcomeBackdrop: backdrop, welcomeTimeMs: 1500));
        }

        foreach (string effects in UiSettings.WelcomeEffectsChoices)
        {
            Add(list, "welcome-effects-" + Slug(effects), "welcome", "Welcome effects: " + effects,
                "Welcome stage with the selected effect intensity.",
                ["welcome", "welcome-stage:stage", "welcome-effects:" + effects, "welcome-scene:auto", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:140x40"],
                Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto", welcomeEffects: effects, welcomeTimeMs: 1500));
        }

        foreach (string candidate in UiSettings.MascotCandidateChoices)
        {
            Add(list, "welcome-mascot-" + Slug(candidate), "welcome", "Welcome mascot candidate: " + candidate,
                "Legacy 3D welcome splash with the selected mascot candidate.",
                ["welcome", "welcome-stage:legacy", "mascot-candidate:" + candidate, "welcome-backdrop:swirl", "size:140x40"],
                Make(welcome: true, mascot: "3d", mascotCandidate: candidate, quips: "en", quipLocale: "en", welcomeTimeMs: 1000, mascotTick: 1000));

            Add(list, "welcome-stage-mascot-" + Slug(candidate), "welcome", "Welcome stage mascot candidate: " + candidate,
                "Full welcome stage with the selected mascot candidate and shell welcome layout.",
                ["welcome", "welcome-stage:stage", "welcome-scene:auto", "welcome-effects:full", "welcome-backdrop:swirl", "mascot-candidate:" + candidate, "shell:left", "context:hidden", "size:140x40"],
                Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto", welcomeEffects: "full",
                    welcomeBackdrop: "swirl", mascot: "3d", mascotCandidate: candidate, welcomeTimeMs: 1500));
        }

        Add(list, "welcome-reduced-motion", "welcome", "Welcome reduced motion",
            "Welcome stage with reduced motion and full effects requested.",
            ["welcome", "welcome-stage:stage", "reduced-motion", "welcome-effects:full", "welcome-scene:auto", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:140x40"],
            Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto", welcomeEffects: "full",
                reducedMotion: true, welcomeTimeMs: 1500));

        Add(list, "welcome-stage-80x24", "welcome", "Welcome stage narrow 80x24",
            "Full welcome stage on an 80x24 terminal with compact header and no sessions sidebar.",
            ["welcome", "welcome-stage:stage", "welcome-scene:auto", "welcome-effects:full", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto",
                welcomeEffects: "full", welcomeBackdrop: "swirl", welcomeTimeMs: 1500));

        Add(list, "welcome-stage-108x34", "welcome", "Welcome stage 108x34",
            "Full welcome stage on a 108x34 terminal with shell welcome layout.",
            ["welcome", "welcome-stage:stage", "welcome-scene:auto", "welcome-effects:full", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:108x34"],
            Make(cols: 108, rows: 34, shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto",
                welcomeEffects: "full", welcomeBackdrop: "swirl", welcomeTimeMs: 1500));

        Add(list, "welcome-stage-180x48", "welcome", "Welcome stage ultrawide 180x48",
            "Full welcome stage on a 180x48 terminal with shell welcome layout.",
            ["welcome", "welcome-stage:stage", "welcome-scene:auto", "welcome-effects:full", "welcome-backdrop:swirl", "shell:left", "context:hidden", "size:180x48"],
            Make(cols: 180, rows: 48, shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto",
                welcomeEffects: "full", welcomeBackdrop: "swirl", welcomeTimeMs: 1500));

        Add(list, "welcome-kitty-legacy", "welcome", "Welcome Kitty mascot (legacy splash)",
            "Legacy welcome splash painting the 3D mascot through a real Kitty inline-image placement.",
            ["welcome", "welcome-stage:legacy", "mascot-mode:kitty", "kitty:true", "mascot-candidate:portopus", "welcome-backdrop:swirl", "welcome-effects:full", "shell:left", "context:hidden", "size:140x40"],
            Make(shell: "left", welcome: true, welcomeStage: false, mascot: "kitty", kitty: true, mascotCandidate: "portopus",
                quips: "en", quipLocale: "en", welcomeTimeMs: 1000, mascotTick: 1000));

        Add(list, "welcome-kitty-stage", "welcome", "Welcome Kitty scene tiles",
            "Full welcome stage painting the scene through real Kitty inline-image tiles with composited PNG capture.",
            ["welcome", "welcome-stage:stage", "mascot-mode:kitty", "kitty:true", "mascot-candidate:portopus", "welcome-scene:auto", "welcome-effects:full", "welcome-backdrop:swirl", "reduced-motion", "shell:left", "context:hidden", "size:80x24"],
            Make(cols: 80, rows: 24, shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto",
                welcomeEffects: "full", welcomeBackdrop: "swirl", mascot: "kitty", kitty: true,
                mascotCandidate: "portopus", reducedMotion: true, welcomeTimeMs: 1500, mascotTick: 1000));
    }

    private static void AddMascot(List<UiDebugGalleryScenario> list)
    {
        foreach (string state in MascotStateNames)
        {
            Add(list, "mascot-state-" + Slug(state), "mascot", "Mascot state: " + state,
                "Workspace with the 3D mascot docked in the context sidebar and pinned to the selected visual state.",
                ["mascot", "mascot-state:" + state, "mascot-mode:panel", "mascot-candidate:portopus", "context:expanded", "shell:left", "size:140x40"],
                Make(shell: "left", mascot: "3d", mascotCandidate: "portopus", mascotState: state, mascotTick: 1000,
                    steps: [History(), Frame()]));
        }

        foreach (string style in UiSettings.MascotStyleChoices)
        {
            Add(list, "mascot-style-" + Slug(style), "mascot", "Mascot art style: " + style,
                "Welcome splash with the selected mascot art direction.",
                ["mascot", "mascot-style:" + style, "welcome", "mascot-mode:panel", "mascot-candidate:portopus", "welcome-stage:legacy", "welcome-backdrop:swirl", "size:140x40"],
                Make(welcome: true, mascot: "3d", mascotCandidate: "portopus", mascotStyle: style, welcomeTimeMs: 1000, mascotTick: 1000));
        }

        Add(list, "mascot-footer-mode", "mascot", "Mascot footer mode",
            "Footer mascot fallback with a live conversation and compact status.",
            ["mascot", "mascot-mode:footer", "shell:left", "size:140x40"],
            Make(shell: "left", mascot: "footer", steps: [History(), Frame()]));

        Add(list, "mascot-compact-mode", "mascot", "Mascot compact mode",
            "Compact footer glyph mascot with a live conversation.",
            ["mascot", "mascot-mode:compact", "shell:left", "size:140x40"],
            Make(shell: "left", mascot: "compact", steps: [History(), Frame()]));

        Add(list, "mascot-off-mode", "mascot", "Mascot disabled",
            "Workspace with the mascot removed from all chrome.",
            ["mascot", "mascot-mode:off", "shell:left", "size:140x40"],
            Make(shell: "left", mascot: "off", steps: [History(), Frame()]));

        Add(list, "mascot-kitty-workspace", "mascot", "Kitty hi-res mascot (workspace)",
            "Workspace with the 3D mascot docked in the context sidebar and painted by a real Kitty inline placement; PNG screenshots composite the decoded image.",
            ["mascot", "mascot-mode:kitty", "kitty:true", "mascot-state:idle", "mascot-candidate:portopus", "context:expanded", "shell:left", "size:140x40", "state:conversation"],
            Make(shell: "left", mascot: "kitty", kitty: true, mascotCandidate: "portopus", mascotState: "idle", mascotTick: 1000,
                steps: [History(), Frame()]));
    }

    private static void AddWorkspace(List<UiDebugGalleryScenario> list)
    {
        Add(list, "workspace-empty", "workspace", "Empty workspace",
            "Empty workspace with shell chrome, seeded sessions, context sidebar mascot and composer.",
            ["workspace", "state:empty", "context:expanded", "shell:left", "size:140x40"],
            Make(shell: "left"));

        Add(list, "workspace-conversation", "workspace", "Workspace conversation",
            "User and assistant messages with markdown, code, seeded sessions and shell chrome.",
            ["workspace", "state:conversation", "context:expanded", "shell:left", "size:140x40"],
            Make(shell: "left", steps: [History(), Frame()]));

        Add(list, "workspace-streaming", "workspace", "Workspace streaming",
            "Active streaming answer with running status.",
            ["workspace", "state:streaming", "flow:streaming", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("startstream"),
                new UiDebugStep("delta", Text: "I am inspecting the renderer "),
                new UiDebugStep("delta", Text: "and found the overlap."),
                Frame(),
                new UiDebugStep("endstream"),
                Frame(),
            ]));

        Add(list, "workspace-thinking", "workspace", "Workspace thinking",
            "Running status in thinking phase with a pending stream.",
            ["workspace", "state:thinking", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("mode", Text: "running", Detail: "thinking"),
                Frame(),
            ]));

        Add(list, "workspace-tool-running", "workspace", "Tool call running",
            "A running edit tool call with pending status.",
            ["workspace", "state:loading", "state:tool-running", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("toolstart", Id: "tc-run", Tool: "edit", Args: "{\"path\":\"src/app.cs\"}"),
                Frame(),
            ]));

        Add(list, "workspace-tool-done", "workspace", "Tool call done",
            "A completed edit tool call with a unified diff.",
            ["workspace", "state:tool-done", "shell:left"],
            Make(shell: "left", steps: [History(), EditTool("tc-done", "src/app.cs"), EditToolEnd("tc-done", "src/app.cs"), Frame()]));

        Add(list, "workspace-tool-error", "workspace", "Tool call error",
            "A failed shell tool call with an error result.",
            ["workspace", "state:error", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("toolstart", Id: "tc-err", Tool: "bash", Args: "{\"command\":\"dotnet test\"}"),
                new UiDebugStep("toolend", Id: "tc-err", Output: "error CS1002: ; expected", IsError: true),
                Frame(),
            ]));

        Add(list, "workspace-approval", "workspace", "Approval gate",
            "Permission approval gate for a bash command.",
            ["workspace", "state:approval", "flow:approval", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("approval", Tool: "bash", Detail: "rm -rf obj && dotnet build"),
                Frame(),
            ]));

        Add(list, "workspace-approval-decision", "workspace", "Approval gate decision",
            "Approval gate resolved with the default allow key.",
            ["workspace", "state:approval", "flow:approval", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("approval", Tool: "bash", Detail: "dotnet test tests/Harbor.Tui.CellForge.Tests"),
                Frame(),
                new UiDebugStep("key", Key: "y"),
                Frame(),
            ]));

        Add(list, "workspace-agent-error", "workspace", "Agent error",
            "Failed agent turn with a system error notice.",
            ["workspace", "state:error", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("agenterror", Message: "provider request failed: 429 rate limited"),
                Frame(),
            ]));

        Add(list, "workspace-high-context", "workspace", "High context usage",
            "Context window nearly full with detailed token status.",
            ["workspace", "state:high-context", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", ContextWindow: 10_000, Messages: ConversationMessages()),
                new UiDebugStep("stepfinish", InputTokens: 4_300, OutputTokens: 120, CacheRead: 4_100, CacheWrite: 900),
                new UiDebugStep("stats", InputTokens: 12_400, OutputTokens: 5_200, CostUsd: 0.0042, CacheRead: 9_300, CacheWrite: 1_200),
                Frame(),
            ]));

        Add(list, "workspace-cache-jackpot", "workspace", "Cache jackpot",
            "High cache hit usage and cache jackpot mascot state.",
            ["workspace", "state:cache-jackpot", "mascot-state:cachejackpot", "shell:left"],
            Make(shell: "left", mascot: "3d", mascotState: "cachejackpot", steps:
            [
                History(),
                new UiDebugStep("stepfinish", InputTokens: 7_000, OutputTokens: 200, CacheRead: 6_500, CacheWrite: 100),
                new UiDebugStep("stats", InputTokens: 12_400, OutputTokens: 5_200, CostUsd: 0.0042, CacheRead: 11_000, CacheWrite: 1_200),
                Frame(),
            ]));

        Add(list, "workspace-compacting", "workspace", "Compacting conversation",
            "Compaction status with a system notice.",
            ["workspace", "state:compacting", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("system", Text: "compacting conversation history…"),
                new UiDebugStep("mode", Text: "compacting"),
                Frame(),
            ]));

        Add(list, "workspace-compacted", "workspace", "Compaction result notice",
            "Transcript showing the system notice emitted after a completed compaction with pruned messages and tokens saved.",
            ["workspace", "state:compacted", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("system", Text: "compacted: pruned 18 msgs, saved ~4200 tokens"),
                Frame(),
            ]));

        Add(list, "workspace-reconnecting", "workspace", "Reconnecting",
            "Connection lost notice with reconnect status.",
            ["workspace", "state:reconnecting", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("system", Text: "⚠ connection lost — reconnecting…"),
                Frame(),
            ]));

        Add(list, "workspace-toast-info", "workspace", "Toast info",
            "Transient info toast above the chat.",
            ["workspace", "state:toast", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("toast", Text: "session autosaved", Kind: "info"), Frame()]));

        Add(list, "workspace-toast-success", "workspace", "Toast success",
            "Transient success toast above the chat.",
            ["workspace", "state:toast", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("toast", Text: "settings saved", Kind: "success"), Frame()]));

        Add(list, "workspace-toast-warning", "workspace", "Toast warning",
            "Transient warning toast above the chat.",
            ["workspace", "state:toast", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("toast", Text: "cache miss detected", Kind: "warning"), Frame()]));

        Add(list, "workspace-toast-error", "workspace", "Toast error",
            "Transient error toast above the chat.",
            ["workspace", "state:toast", "state:error", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("toast", Text: "failed to save key", Kind: "error"), Frame()]));

        Add(list, "workspace-copy-toast", "workspace", "Copy toast",
            "Clipboard toast shown after copying a code block.",
            ["workspace", "state:toast", "flow:copy-toast", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "show the fix", "u1"),
                    new UiDebugMessage("assistant", "Here is the fix:\n\n```cs\nint answer = 42;\n```", "a1"),
                ]),
                new UiDebugStep("copy", Text: "int answer = 42;"),
                Frame(),
            ]));

        Add(list, "workspace-markdown-table", "workspace", "Markdown table",
            "Assistant message containing a GFM table with Unicode borders and column alignment.",
            ["workspace", "state:table", "markdown:table", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "show scores", "u1"),
                    new UiDebugMessage("assistant", "| Name | Score |\n| --- | --- |\n| alpha | 10 |\n| beta | 12 |", "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-markdown-table-wide", "workspace", "Markdown wide table",
            "Four-column aligned GFM table with long cells truncated inside the chat column.",
            ["workspace", "state:table", "markdown:table", "markdown:table-wide", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "summarize the matrix", "u1"),
                    new UiDebugMessage("assistant",
                        "| Surface | Status | Owner | Notes |\n| :--- | :---: | ---: | :--- |\n| Welcome stage | ready | CLI | shell welcome hides the sessions sidebar and context chrome |\n| Panels dock | ready | TUI | unified/split preview follows the available width |\n| Settings | ready | TUI | layered Esc returns to categories before closing |\n| Kitty capture | ready | TUI | decoded inline PNG placements composite into screenshots |",
                        "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-markdown-table-long", "workspace", "Markdown long table collapsed",
            "Twelve-row GFM table inside a collapsed assistant markdown block.",
            ["workspace", "state:table", "markdown:table", "markdown:table-long", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "list every row", "u1"),
                    new UiDebugMessage("assistant", LongMarkdownTable(12), "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-markdown-table-long-expanded", "workspace", "Markdown long table expanded",
            "Twelve-row GFM table with the assistant markdown block expanded via expand-all.",
            ["workspace", "state:table", "markdown:table", "markdown:table-long", "flow:markdown-expand", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "list every row", "u1"),
                    new UiDebugMessage("assistant", LongMarkdownTable(12), "a1"),
                ]),
                Frame(),
                new UiDebugStep("expandall"),
                Frame(),
            ]));

        Add(list, "workspace-markdown-inline", "workspace", "Markdown inline formatting",
            "Assistant markdown with bold, italic, inline code and a blockquote.",
            ["workspace", "state:markdown", "markdown:inline", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "explain the fix", "u1"),
                    new UiDebugMessage("assistant",
                        "The parser keeps **bold** and *italic* spans and renders `inline code` with the code palette.\n\n> Quoted guidance stays readable in a blockquote rail.",
                        "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-markdown-headings-lists", "workspace", "Markdown headings and lists",
            "Assistant markdown with three heading levels and bullet/numbered lists.",
            ["workspace", "state:markdown", "markdown:headings", "markdown:lists", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "show markdown structure", "u1"),
                    new UiDebugMessage("assistant",
                        "# Release checklist\n\n## Verification\n- run the ui-debug matrix\n- inspect the gallery frames\n- verify Kitty screenshots composite images\n\n### Next steps\n1. review the PR diff\n2. wait for CI green\n3. regenerate the gallery after install",
                        "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-inline-diff", "workspace", "Inline edit diff (expanded)",
            "Completed edit tool card expanded to show the full unified diff in the transcript.",
            ["workspace", "state:diff", "diff:inline-expanded", "flow:inline-diff-expand", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                EditTool("tc-diff", "src/Harbor.App.Cli/Program.cs"),
                EditToolEnd("tc-diff", "src/Harbor.App.Cli/Program.cs"),
                new UiDebugStep("toggletool", Id: "tc-diff"),
                Frame(),
            ]));

        Add(list, "workspace-inline-diff-collapsed", "workspace", "Inline edit diff (collapsed preview)",
            "Completed edit tool card collapsed to its preview budget with the hidden-lines marker.",
            ["workspace", "state:diff", "diff:inline-collapsed", "shell:left", "size:140x40"],
            Make(shell: "left", steps: [EditTool("tc-diff", "src/Harbor.App.Cli/Program.cs"), EditToolEnd("tc-diff", "src/Harbor.App.Cli/Program.cs"), Frame()]));

        Add(list, "workspace-code-block", "workspace", "Code block",
            "Assistant markdown answer with a highlighted code block and copy button.",
            ["workspace", "state:code", "markdown:code", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages:
                [
                    new UiDebugMessage("user", "write a render loop", "u1"),
                    new UiDebugMessage("assistant", "```cs\nfor (int i = 0; i < cells.Length; i++)\n{\n    Paint(cells[i]);\n}\n```", "a1"),
                ]),
                Frame(),
            ]));

        Add(list, "workspace-long-history", "workspace", "Long conversation",
            "Scrolled conversation with many messages and separators.",
            ["workspace", "state:long-history", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("history", Messages: LongConversationMessages()),
                Frame(),
            ]));

        Add(list, "workspace-system-notices", "workspace", "System notices",
            "Several system notices mixed into the transcript.",
            ["workspace", "state:notices", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("system", Text: "undo checkpoint created"),
                new UiDebugStep("system", Text: "model switched to transcript-demo"),
                Frame(),
            ]));

        Add(list, "workspace-dialog-select", "workspace", "Select dialog",
            "Modal select dialog above the workspace with real selectable options and OK/Cancel buttons.",
            ["overlay:dialog", "dialog:select", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep(
                    "opendialog",
                    Title: "Switch branch",
                    Message: "Choose the branch to check out:",
                    Options: ["main", "feature/ui-debug", "release/0.10"]),
                Frame(),
            ]));

        Add(list, "workspace-dialog-confirm", "workspace", "Confirm dialog",
            "Modal confirm dialog above the workspace with a single OK/Cancel button row.",
            ["overlay:dialog", "dialog:confirm", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opendialog", Title: "Confirm", Message: "Delete the selected session?"),
                Frame(),
            ]));

        Add(list, "workspace-dialog-approval-diff", "workspace", "Approval dialog with diff",
            "Approval dialog showing the unified diff preview, choice row and reject-reason field.",
            ["overlay:dialog", "dialog:approval", "diff:approval-dialog", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep(
                    "opendialog",
                    Kind: "approval",
                    Tool: "edit",
                    Args: "src/Harbor.App.Cli/Program.cs",
                    Message: "Apply patch to Program.cs?",
                    Output: "--- a/src/Harbor.App.Cli/Program.cs\n+++ b/src/Harbor.App.Cli/Program.cs\n@@ -1,4 +1,5 @@\n+// gallery entry\n using Harbor.App.Cli;\n-var x = 1;\n+var x = 2;\n return;"),
                Frame(),
            ]));

        Add(list, "workspace-empty-narrow", "workspace", "Empty workspace narrow",
            "Empty workspace with seeded sessions at 80x24.",
            ["workspace", "state:empty", "size:80x24", "shell:left"],
            Make(cols: 80, rows: 24, shell: "left"));

        Add(list, "workspace-error-narrow", "workspace", "Error state narrow",
            "Agent error on an 80x24 terminal.",
            ["workspace", "state:error", "size:80x24"],
            Make(cols: 80, rows: 24, shell: "left", steps:
            [
                History(),
                new UiDebugStep("agenterror", Message: "provider request failed: timeout"),
                Frame(),
            ]));

        Add(list, "workspace-conversation-wide", "workspace", "Conversation ultrawide",
            "Workspace conversation at 180x48.",
            ["workspace", "state:conversation", "size:180x48", "shell:left"],
            Make(cols: 180, rows: 48, shell: "left", steps: [History(), Frame()]));
    }

    private static void AddSettings(List<UiDebugGalleryScenario> list)
    {
        foreach (string category in SettingsCatalog.CategoryTitles)
        {
            string slug = Slug(category);
            Add(list, "settings-category-" + slug, "settings", "Settings category: " + category,
                "Settings window opened on the " + category + " category.",
                ["overlay:settings", "settings:" + category.ToLowerInvariant(), "state:category", "shell:left", "size:140x40"],
                Make(shell: "left", steps:
                [
                    History(),
                    new UiDebugStep("opensettings"),
                    new UiDebugStep("settingscategory", Name: category),
                    Frame(),
                ]));
        }

        Add(list, "settings-search", "settings", "Settings search",
            "Settings window with search text filtering controls.",
            ["overlay:settings", "settings:general", "state:search", "flow:settings-search"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingssearch", Text: "sidebar"),
                Frame(),
            ]));

        Add(list, "settings-editing", "settings", "Settings editing",
            "Settings window with keyboard focus moved into controls and an editor open.",
            ["overlay:settings", "settings:general", "state:editing", "flow:settings-edit"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "General"),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "settings-panels-page", "settings", "Settings panels full-page preview",
            "Settings Panels category with panels placement set to Full page.",
            ["overlay:settings", "settings:panels", "panels-placement:page", "shell:left"],
            Make(shell: "left", panelsPlacement: "page", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Panels"),
                Frame(),
            ]));

        Add(list, "settings-narrow", "settings", "Settings narrow full page",
            "Settings window promoted to the full page at 80x24.",
            ["overlay:settings", "settings:appearance", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                Frame(),
            ]));

        Add(list, "settings-change-sidebar-flow", "settings", "Settings change sidebar preset",
            "Interactive settings flow cycling the sidebar preset live.",
            ["overlay:settings", "settings:appearance", "flow:settings-change", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                Frame(),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "right"),
                Frame(),
            ]));

        Add(list, "settings-panels-dock", "settings", "Settings panels dock preview",
            "Settings Panels category with panels placement set to the right dock and live preview.",
            ["overlay:settings", "settings:panels", "panels-placement:dock", "state:preview", "shell:left", "size:140x40"],
            Make(shell: "left", panelsPlacement: "dock", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Panels"),
                Frame(),
            ]));

        Add(list, "settings-search-nomatch", "settings", "Settings search no matches",
            "Settings search showing the empty-filter state.",
            ["overlay:settings", "settings:general", "state:search", "state:empty", "flow:settings-search", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingssearch", Text: "zzzz-no-setting"),
                Frame(),
            ]));

        Add(list, "settings-theme-preview", "settings", "Settings theme preview",
            "Settings Appearance controls with a staged theme preview before Enter applies.",
            ["overlay:settings", "settings:appearance", "state:preview", "flow:settings-preview", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "right"),
                Frame(),
            ]));

        Add(list, "settings-reset-confirm", "settings", "Settings reset confirmation",
            "Settings control with the reset confirmation armed before the second r resets it.",
            ["overlay:settings", "settings:appearance", "state:reset", "flow:settings-reset", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "r"),
                Frame(),
            ]));

        Add(list, "settings-shortcut-capture", "settings", "Settings shortcut capture",
            "Settings Panels category waiting for a Ctrl/Alt shortcut chord.",
            ["overlay:settings", "settings:panels", "state:capture", "flow:settings-shortcut", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Panels"),
                new UiDebugStep("key", Key: "tab"),
                .. Enumerable.Repeat(new UiDebugStep("key", Key: "down"), 13),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "settings-editing-value", "settings", "Settings inline value editor",
            "Settings General model value editor open with filtered suggestions.",
            ["overlay:settings", "settings:general", "state:editing", "flow:settings-edit", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "General"),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "settings-narrow-editing", "settings", "Settings narrow inline edit",
            "Settings promoted to a full page at 80x24 with controls focused.",
            ["overlay:settings", "settings:appearance", "size:80x24", "state:narrow", "state:editing", "shell:left"],
            Make(cols: 80, rows: 24, shell: "left", steps:
            [
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                new UiDebugStep("key", Key: "tab"),
                Frame(),
            ]));
    }

    private static void AddPalette(List<UiDebugGalleryScenario> list)
    {
        Add(list, "palette-launcher", "palette", "Palette launcher",
            "Ctrl+P action launcher with shortcuts and recent actions.",
            ["palette", "palette:launcher", "overlay:palette", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("openpalette", Name: "launcher"), Frame()]));

        Add(list, "palette-default", "palette", "Palette default catalog",
            "Default slash and builtin command catalog grouped by section.",
            ["palette", "palette:default", "overlay:palette", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("openpalette", Name: "default"), Frame()]));

        Add(list, "palette-root-grouped", "palette", "Palette grouped root catalog",
            "Workspace palette grouped into Panels, Workspace and App sections.",
            ["palette", "palette:root", "overlay:palette", "flow:palette", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("openpalette", Title: "Commands", PaletteItems: RootPaletteItems()),
                Frame(),
            ]));

        Add(list, "palette-search", "palette", "Palette search",
            "Grouped palette filtered by typed query.",
            ["palette", "palette:search", "overlay:palette", "flow:palette-search", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("openpalette", Title: "Commands", PaletteItems: RootPaletteItems(), Text: "set"),
                Frame(),
            ]));

        Add(list, "palette-search-nomatch", "palette", "Palette no matches",
            "Palette showing the empty-filter state.",
            ["palette", "palette:no-matches", "overlay:palette", "state:empty", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("openpalette", Title: "Commands", PaletteItems: RootPaletteItems(), Text: "zzzz-no-match"),
                Frame(),
            ]));

        Add(list, "palette-panels", "palette", "Palette panels picker",
            "Panels picker listing every registered builtin panel.",
            ["palette", "palette:panels", "overlay:palette", "flow:palette-panels", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openpalette", Name: "panels"), Frame()]));

        Add(list, "palette-panels-filter", "palette", "Palette panels picker filter",
            "Panels picker filtered to log panel rows.",
            ["palette", "palette:panels", "overlay:palette", "flow:palette-panels", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openpalette", Name: "panels", Text: "log"), Frame()]));

        Add(list, "palette-keybindings", "palette", "Palette keybindings",
            "Grouped compact keybindings reference from Ctrl+P.",
            ["palette", "palette:keybindings", "overlay:palette", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openpalette", Name: "keybindings"), Frame()]));

        Add(list, "palette-keybindings-filter", "palette", "Palette keybindings filter",
            "Keybindings reference filtered to Ctrl chords.",
            ["palette", "palette:keybindings", "overlay:palette", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openpalette", Name: "keybindings", Text: "ctrl"), Frame()]));

        Add(list, "palette-narrow", "palette", "Palette narrow terminal",
            "Palette launcher on an 80x24 terminal.",
            ["palette", "palette:launcher", "overlay:palette", "size:80x24"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("openpalette", Name: "launcher"), Frame()]));
    }

    private static void AddPanels(List<UiDebugGalleryScenario> list)
    {
        HarborPanelCatalog registry = HarborPanelCatalog.CreateDefault();
        IReadOnlyList<IPanelProvider> providers = registry.Registry.All;
        foreach (IPanelProvider provider in providers)
        {
            List<UiDebugStep> steps = [.. PanelSetupSteps(provider.Id), new UiDebugStep("openpanel", Name: provider.Id), Frame()];
            Add(list, "panel-" + Slug(provider.Id), "panels", "Panel dock: " + provider.Title,
                "Builtin " + provider.Title + " panel opened in the right dock.",
                ["panel:" + provider.Id, "panels-placement:dock", "panel-size:dock", "shell:left", "size:140x40", "overlay:panel"],
                Make(shell: "left", panelsPlacement: "dock", steps: steps));

            List<UiDebugStep> pageSteps = [.. PanelSetupSteps(provider.Id), new UiDebugStep("openpanel", Name: provider.Id), Frame()];
            Add(list, "panel-" + Slug(provider.Id) + "-page", "panels", "Panel page: " + provider.Title,
                "Builtin " + provider.Title + " panel opened as a full page.",
                ["panel:" + provider.Id, "panels-placement:page", "panel-size:page", "shell:left", "size:140x40", "overlay:panel"],
                Make(shell: "left", panelsPlacement: "page", steps: pageSteps));

            if (!string.Equals(provider.Id, "help", StringComparison.OrdinalIgnoreCase))
            {
                List<UiDebugStep> narrowSteps = [.. PanelSetupSteps(provider.Id), new UiDebugStep("openpanel", Name: provider.Id), Frame()];
                Add(list, "panel-" + Slug(provider.Id) + "-narrow", "panels", "Panel narrow: " + provider.Title,
                    "Builtin " + provider.Title + " panel opened as a full page on an 80x24 terminal.",
                    ["panel:" + provider.Id, "panels-placement:page", "panel-size:narrow", "size:80x24", "state:narrow", "overlay:panel"],
                    Make(cols: 80, rows: 24, shell: "left", panelsPlacement: "page", steps: narrowSteps));
            }
        }

        Add(list, "panel-narrow-help", "panels", "Help panel narrow",
            "Help panel opened on an 80x24 terminal.",
            ["panel:help", "panels-placement:page", "panel-size:narrow", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, shell: "left", panelsPlacement: "page", steps:
            [
                new UiDebugStep("openpanel", Name: "help"),
                Frame(),
            ]));

        Add(list, "diff-preview-dock-detail", "panels", "Diff Preview detail (dock)",
            "Diff Preview panel in the right dock with the selected change opened as the full scrollable diff detail.",
            ["panel:diff-preview", "panels-placement:dock", "panel-size:dock", "diff:panel-list", "diff:panel-detail", "flow:panel-diff-detail", "shell:left", "size:140x40"],
            Make(shell: "left", panelsPlacement: "dock", steps:
            [
                .. PanelSetupSteps("diff-preview"),
                new UiDebugStep("openpanel", Name: "diff-preview"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "diff-preview-page-detail", "panels", "Diff Preview detail (full page)",
            "Diff Preview panel as a full page with the full diff detail open.",
            ["panel:diff-preview", "panels-placement:page", "panel-size:page", "diff:panel-list", "diff:panel-detail", "diff:panel-page", "flow:panel-diff-detail", "shell:left", "size:140x40"],
            Make(shell: "left", panelsPlacement: "page", steps:
            [
                .. PanelSetupSteps("diff-preview"),
                new UiDebugStep("openpanel", Name: "diff-preview"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "diff-preview-page-split", "panels", "Diff Preview split width (180x48)",
            "Diff Preview full page on a wide 180x48 terminal where the panel prefers the split hunk renderer.",
            ["panel:diff-preview", "panels-placement:page", "panel-size:page", "diff:panel-split", "shell:off", "size:180x48"],
            Make(cols: 180, rows: 48, shell: "off", panelsPlacement: "page", steps:
            [
                .. PanelSetupSteps("diff-preview"),
                new UiDebugStep("openpanel", Name: "diff-preview"),
                Frame(),
            ]));
    }

    private static List<UiDebugStep> PanelSetupSteps(string panelId)
    {
        var steps = new List<UiDebugStep> { History() };
        if (string.Equals(panelId, "todo-list", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(new UiDebugStep("toolstart", Id: "todo-1", Tool: "todo", Args: "{}"));
            steps.Add(new UiDebugStep("toolend", Id: "todo-1", Output:
                "[x] Map welcome stage\n[~] Render panel gallery\n[ ] Review contact sheets\n[ ] Add regression scenario"));
        }
        else if (string.Equals(panelId, "diff-preview", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(EditTool("diff-1", "src/Harbor.Tui.CellForge/UiDebug/UiDebugSession.cs"));
            steps.Add(EditToolEnd("diff-1", "src/Harbor.Tui.CellForge/UiDebug/UiDebugSession.cs"));
            steps.Add(new UiDebugStep("toolstart", Id: "diff-2", Tool: "patch", Args: "{\"path\":\"src/Harbor.App.Cli/Commands/UiDebugVerb.cs\"}"));
            steps.Add(new UiDebugStep("toolend", Id: "diff-2", Output:
                "--- a/src/Harbor.App.Cli/Commands/UiDebugVerb.cs\n+++ b/src/Harbor.App.Cli/Commands/UiDebugVerb.cs\n@@ -1,3 +1,4 @@\n+// gallery entry\n internal static class CafUiDebugCommands"));
        }
        else if (string.Equals(panelId, "token-breakdown", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(new UiDebugStep("stepfinish", InputTokens: 7_000, OutputTokens: 500, CacheRead: 4_200, CacheWrite: 900));
            steps.Add(new UiDebugStep("stats", InputTokens: 12_400, OutputTokens: 5_200, CostUsd: 0.0042, CacheRead: 9_300, CacheWrite: 1_200));
        }
        else if (string.Equals(panelId, "diagnostics", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(new UiDebugStep("diagnostics"));
            steps.Add(new UiDebugStep("toolstart", Id: "diag-1", Tool: "bash", Args: "{\"command\":\"dotnet test\"}"));
            steps.Add(new UiDebugStep("toolend", Id: "diag-1", Output: "error CS1002: ; expected", IsError: true));
        }
        else if (string.Equals(panelId, "tools", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(new UiDebugStep("toolstart", Id: "tools-1", Tool: "edit", Args: "{\"path\":\"src/app.cs\"}"));
            steps.Add(new UiDebugStep("toolend", Id: "tools-1", Output: "patched 3 lines"));
            steps.Add(new UiDebugStep("toolstart", Id: "tools-2", Tool: "bash", Args: "{\"command\":\"dotnet test\"}"));
            steps.Add(new UiDebugStep("toolend", Id: "tools-2", Output: "tests failed", IsError: true));
            steps.Add(new UiDebugStep("toolstart", Id: "tools-3", Tool: "read", Args: "{\"path\":\"README.md\"}"));
        }
        else if (string.Equals(panelId, "file-tree", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add(new UiDebugStep("paneldir", Name: "file-tree", Text: "/work/harbor"));
        }
        return steps;
    }

    private static void AddOverlays(List<UiDebugGalleryScenario> list)
    {
        Add(list, "overlay-model-picker-ready", "overlays", "Model picker ready",
            "Unified model picker with provider rail and model rows.",
            ["overlay:model-picker", "state:ready", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("openmodelpicker", Name: "ready"), Frame()]));

        Add(list, "overlay-model-picker-loading", "overlays", "Model picker loading",
            "Model picker loading catalogue state.",
            ["overlay:model-picker", "state:loading", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openmodelpicker", Name: "loading"), Frame()]));

        Add(list, "overlay-model-picker-error", "overlays", "Model picker error",
            "Model picker with a catalogue request error.",
            ["overlay:model-picker", "state:error", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openmodelpicker", Name: "error", Text: "catalogue request failed: timeout"), Frame()]));

        Add(list, "overlay-model-picker-empty", "overlays", "Model picker empty",
            "Model picker with an empty model catalogue.",
            ["overlay:model-picker", "state:empty", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openmodelpicker", Name: "empty"), Frame()]));

        Add(list, "overlay-model-picker-search", "overlays", "Model picker search",
            "Model picker filtered by typed search query.",
            ["overlay:model-picker", "state:search", "flow:model-picker", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("openmodelpicker", Name: "ready"),
                Frame(),
                new UiDebugStep("text", Text: "claude"),
                Frame(),
                new UiDebugStep("key", Key: "down"),
                Frame(),
            ]));

        Add(list, "overlay-model-picker-narrow", "overlays", "Model picker narrow",
            "Model picker promoted to a full page at 80x24.",
            ["overlay:model-picker", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("openmodelpicker", Name: "ready"), Frame()]));

        Add(list, "overlay-session-picker-ready", "overlays", "Sessions picker ready",
            "Sessions picker listing pinned, active and earlier sessions.",
            ["overlay:sessions", "state:ready", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("opensessionpicker", Name: "ready"), Frame()]));

        Add(list, "overlay-session-picker-loading", "overlays", "Sessions picker loading",
            "Sessions picker in its loading state.",
            ["overlay:sessions", "state:loading", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("opensessionpicker", Name: "loading"), Frame()]));

        Add(list, "overlay-session-picker-error", "overlays", "Sessions picker error",
            "Sessions picker with a storage error.",
            ["overlay:sessions", "state:error", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("opensessionpicker", Name: "error", Text: "could not load sessions: storage unavailable"), Frame()]));

        Add(list, "overlay-session-picker-empty", "overlays", "Sessions picker empty",
            "Sessions picker with no stored sessions.",
            ["overlay:sessions", "state:empty", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("opensessionpicker", Name: "empty"), Frame()]));

        Add(list, "overlay-session-picker-all-projects", "overlays", "Sessions picker all projects",
            "Sessions picker toggled to all projects scope.",
            ["overlay:sessions", "state:all-projects", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("opensessionpicker", Name: "all"), Frame()]));

        Add(list, "overlay-session-picker-preview", "overlays", "Sessions picker preview",
            "Sessions picker with the selected session preview pane expanded.",
            ["overlay:sessions", "state:preview", "flow:sessions-preview", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensessionpicker", Name: "ready"),
                Frame(),
                new UiDebugStep("key", Key: "space"),
                Frame(),
            ]));

        Add(list, "overlay-session-picker-rename-flow", "overlays", "Sessions picker rename flow",
            "Interactive session rename flow inside the picker.",
            ["overlay:sessions", "flow:sessions-rename", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("opensessionpicker", Name: "ready"),
                new UiDebugStep("key", Key: "ctrl+r"),
                Frame(),
                new UiDebugStep("text", Text: "Renamed session"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "overlay-session-picker-narrow", "overlays", "Sessions picker narrow",
            "Sessions picker promoted to a full page at 80x24.",
            ["overlay:sessions", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("opensessionpicker", Name: "ready"), Frame()]));

        Add(list, "overlay-provider-auth-entry", "overlays", "Provider auth entry",
            "Provider auth modal with a provider selected and an empty key field.",
            ["overlay:provider-auth", "state:entry", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("openproviderauth", Name: "entry", Id: "anthropic"), Frame()]));

        Add(list, "overlay-provider-auth-saved", "overlays", "Provider auth saved",
            "Provider auth modal showing a stored key fingerprint.",
            ["overlay:provider-auth", "state:saved", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openproviderauth", Name: "saved", Id: "openrouter"), Frame()]));

        Add(list, "overlay-provider-auth-error", "overlays", "Provider auth error",
            "Provider auth modal showing a save error.",
            ["overlay:provider-auth", "state:error", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openproviderauth", Name: "error", Id: "anthropic", Text: "invalid API key (401)"), Frame()]));

        Add(list, "overlay-provider-auth-local", "overlays", "Provider auth local provider",
            "Provider auth modal for a local provider with its host/port endpoint guidance and no API key.",
            ["overlay:provider-auth", "state:local", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openproviderauth", Name: "entry", Id: "ollama"), Frame()]));

        Add(list, "overlay-provider-auth-off", "overlays", "Provider auth unavailable provider",
            "Provider auth modal for an unavailable provider.",
            ["overlay:provider-auth", "state:off", "shell:left"],
            Make(shell: "left", steps: [new UiDebugStep("openproviderauth", Name: "entry", Id: "cerebras"), Frame()]));

        Add(list, "overlay-provider-auth-flow", "overlays", "Provider auth save flow",
            "Interactive provider auth flow: type key, save, see saved state.",
            ["overlay:provider-auth", "flow:provider-auth", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("openproviderauth", Name: "entry", Id: "anthropic"),
                Frame(),
                new UiDebugStep("text", Text: "sk-ant-demo-1234567890"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "overlay-provider-auth-narrow", "overlays", "Provider auth narrow",
            "Provider auth modal promoted to a full page at 80x24.",
            ["overlay:provider-auth", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("openproviderauth", Name: "entry", Id: "anthropic"), Frame()]));

        Add(list, "overlay-context-breakdown", "overlays", "Context breakdown",
            "Context window breakdown modal with usage bars.",
            ["overlay:context", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("opencontext"), Frame()]));

        Add(list, "overlay-context-breakdown-narrow", "overlays", "Context breakdown narrow",
            "Context breakdown modal at 80x24.",
            ["overlay:context", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("opencontext"), Frame()]));

        Add(list, "overlay-file-picker", "overlays", "File picker",
            "At-mention file picker with preview pane.",
            ["overlay:file-picker", "shell:left"],
            Make(shell: "left", steps: [History(), new UiDebugStep("openfilepicker"), Frame()]));

        Add(list, "overlay-file-picker-query", "overlays", "File picker query",
            "File picker filtered by typed query.",
            ["overlay:file-picker", "state:search", "flow:file-picker", "shell:left"],
            Make(shell: "left", steps:
            [
                new UiDebugStep("openfilepicker"),
                Frame(),
                new UiDebugStep("text", Text: "ui"),
                Frame(),
                new UiDebugStep("key", Key: "down"),
                Frame(),
            ]));

        Add(list, "overlay-file-picker-narrow", "overlays", "File picker narrow",
            "File picker on an 80x24 terminal.",
            ["overlay:file-picker", "size:80x24"],
            Make(cols: 80, rows: 24, steps: [new UiDebugStep("openfilepicker"), Frame()]));

        Add(list, "overlay-dialog-confirm", "overlays", "Confirm dialog",
            "Confirm dialog with OK/Cancel buttons and no duplicate option row.",
            ["overlay:dialog", "dialog:confirm", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opendialog", Title: "Confirm", Message: "Discard unsaved changes?"),
                Frame(),
            ]));

        Add(list, "overlay-dialog-select", "overlays", "Select dialog",
            "Deployment target selector with labeled environments, a highlighted selection row and OK/Cancel buttons.",
            ["overlay:dialog", "dialog:select", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep(
                    "opendialog",
                    Title: "Select target environment",
                    Message: "Where should the next session run? Choose a target:",
                    Options: ["local · this machine", "staging · staging.example", "production · prod.example"]),
                Frame(),
            ]));

        Add(list, "overlay-dialog-alert", "overlays", "Alert dialog",
            "Alert dialog with a single OK button.",
            ["overlay:dialog", "dialog:alert", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opendialog", Kind: "alert", Title: "Notice", Message: "Session archived."),
                Frame(),
            ]));

        Add(list, "overlay-dialog-prompt", "overlays", "Prompt dialog",
            "Prompt dialog with a prefilled text field and OK/Cancel buttons.",
            ["overlay:dialog", "dialog:prompt", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep(
                    "opendialog",
                    Kind: "prompt",
                    Title: "Rename session",
                    Message: "New session title:",
                    Detail: "Fix overlay z-order"),
                Frame(),
            ]));

        Add(list, "overlay-dialog-approval-diff", "overlays", "Approval dialog diff",
            "Approval dialog with radio choices, reject-reason editor and unified diff preview.",
            ["overlay:dialog", "dialog:approval", "diff:approval-dialog", "state:modal", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep(
                    "opendialog",
                    Kind: "approval",
                    Tool: "edit",
                    Args: "src/Harbor.App.Cli/Commands/UiDebugVerb.cs",
                    Message: "Allow edit?",
                    Output: "--- a/src/Harbor.App.Cli/Commands/UiDebugVerb.cs\n+++ b/src/Harbor.App.Cli/Commands/UiDebugVerb.cs\n@@ -10,3 +10,4 @@\n+// gallery variant\n internal static class CafUiDebugCommands\n-// old comment\n+// new comment"),
                Frame(),
            ]));

        Add(list, "overlay-dialog-narrow", "overlays", "Confirm dialog narrow",
            "Confirm dialog on an 80x24 terminal.",
            ["overlay:dialog", "dialog:confirm", "size:80x24", "state:modal"],
            Make(cols: 80, rows: 24, steps:
            [
                new UiDebugStep("opendialog", Title: "Confirm", Message: "Discard unsaved changes?"),
                Frame(),
            ]));
    }

    private static void AddLayouts(List<UiDebugGalleryScenario> list)
    {
        string[] presets = ["left", "right", "top", "rail", "off"];
        (int Cols, int Rows)[] sizes = [(140, 40), (108, 34), (80, 24)];
        foreach (string preset in presets)
        {
            foreach ((int cols, int rows) in sizes)
            {
                string size = cols.ToString(CultureInfo.InvariantCulture) + "x" + rows.ToString(CultureInfo.InvariantCulture);
                Add(list, "layout-" + preset + "-" + size, "layout", $"Shell preset {preset} at {size}",
                    $"W16 shell preset {preset} on a {cols}x{rows} terminal with conversation.",
                    ["layout:shell", "shell:" + preset, "size:" + size, "state:conversation"],
                    Make(cols: cols, rows: rows, shell: preset, steps: [History(), Frame()]));
            }
        }

        Add(list, "layout-context-expanded", "layout", "Context sidebar expanded",
            "Right context sidebar expanded beside the main column.",
            ["layout:context", "shell:left", "context:expanded", "size:140x40"],
            Make(shell: "left", contextWidth: 36, contextCollapsed: false, steps: [History(), Frame()]));

        Add(list, "layout-context-collapsed", "layout", "Context sidebar collapsed",
            "Right context sidebar collapsed to its compact rail.",
            ["layout:context", "shell:left", "context:collapsed", "context:rail", "size:140x40"],
            Make(shell: "left", contextWidth: 36, contextCollapsed: true, steps: [History(), Frame()]));

        Add(list, "layout-context-rail-108", "layout", "Context sidebar with rail preset",
            "Expanded context sidebar beside a 5-column left rail at 108x34.",
            ["layout:context", "shell:rail", "context:expanded", "size:108x34"],
            Make(cols: 108, rows: 34, shell: "rail", contextWidth: 36, contextCollapsed: false, steps: [History(), Frame()]));

        Add(list, "layout-context-rail-collapsed-108", "layout", "Context rail with rail preset",
            "Right context sidebar mirrored to a context rail beside a rail shell at 108x34.",
            ["layout:context", "shell:rail", "context:rail", "context:collapsed", "size:108x34"],
            Make(cols: 108, rows: 34, shell: "rail", contextWidth: 36, contextCollapsed: true, steps: [History(), Frame()]));

        Add(list, "layout-context-narrow-80", "layout", "Context sidebar narrow",
            "Context sidebar collapsed to its rail on an 80x24 terminal.",
            ["layout:context", "shell:left", "context:rail", "context:collapsed", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, shell: "left", contextCollapsed: true, steps: [History(), Frame()]));

        Add(list, "layout-context-hidden-narrow", "layout", "Context sidebar hidden narrow",
            "Shell off at 80x24 hides the context sidebar to keep the 60-column chat floor.",
            ["layout:context", "shell:off", "context:hidden", "size:80x24", "state:narrow"],
            Make(cols: 80, rows: 24, shell: "off", contextWidth: 36, contextCollapsed: false, steps: [History(), Frame()]));

        Add(list, "layout-panel-dock", "layout", "Panel right dock",
            "Diagnostics panel docked right while the conversation stays visible.",
            ["layout:panel", "panels-placement:dock", "panel-size:dock", "panel:diagnostics", "context:hidden", "shell:left", "size:140x40"],
            Make(shell: "left", panelsPlacement: "dock", steps:
            [
                History(),
                new UiDebugStep("diagnostics"),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
            ]));

        Add(list, "layout-panel-page", "layout", "Panel full page",
            "Diagnostics panel replacing the main area as a full page while the context sidebar stays beside it.",
            ["layout:panel", "panels-placement:page", "panel-size:page", "panel:diagnostics", "context:expanded", "shell:left", "size:140x40"],
            Make(shell: "left", panelsPlacement: "page", steps:
            [
                History(),
                new UiDebugStep("diagnostics"),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
            ]));

        Add(list, "layout-tabs-multi", "layout", "Tabs multi",
            "Session tab strip with active, dirty, pinned and error tabs.",
            ["layout:tabs", "tabs:multi", "tabs:dirty", "tabs:pinned", "tabs:error", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opentab", SessionId: "s1", Title: "Harbor workspace", Active: true, Kind: "idle"),
                new UiDebugStep("opentab", SessionId: "s2", Title: "Panel dock", Active: false, Kind: "running", Dirty: true),
                new UiDebugStep("opentab", SessionId: "s3", Title: "Broken build", Active: false, Kind: "error", IsError: true),
                new UiDebugStep("opentab", SessionId: "s4", Title: "Pinned review", Active: false, Kind: "idle", Pinned: true),
                Frame(),
            ]));

        Add(list, "layout-tabs-many", "layout", "Tabs many",
            "Overflowing session tab strip with eight tabs.",
            ["layout:tabs", "tabs:many", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opentab", SessionId: "s1", Title: "Session one", Active: true),
                new UiDebugStep("opentab", SessionId: "s2", Title: "Session two", Active: false, Dirty: true),
                new UiDebugStep("opentab", SessionId: "s3", Title: "Session three", Active: false),
                new UiDebugStep("opentab", SessionId: "s4", Title: "Session four", Active: false, Kind: "running"),
                new UiDebugStep("opentab", SessionId: "s5", Title: "Session five", Active: false, IsError: true),
                new UiDebugStep("opentab", SessionId: "s6", Title: "Session six", Active: false, Pinned: true),
                new UiDebugStep("opentab", SessionId: "s7", Title: "Session seven", Active: false),
                new UiDebugStep("opentab", SessionId: "s8", Title: "Session eight", Active: false),
                Frame(),
            ]));

        Add(list, "layout-tabs-narrow", "layout", "Tabs narrow",
            "Session tab strip at 80x24.",
            ["layout:tabs", "tabs:multi", "size:80x24"],
            Make(cols: 80, rows: 24, shell: "left", steps:
            [
                new UiDebugStep("opentab", SessionId: "s1", Title: "Harbor workspace", Active: true),
                new UiDebugStep("opentab", SessionId: "s2", Title: "Second", Active: false, Dirty: true),
                Frame(),
            ]));

        Add(list, "layout-legacy-sidebar", "layout", "Legacy sidebar layout",
            "Pre-W16 legacy split layout with sidebar and conversation.",
            ["layout:legacy", "shell:legacy", "size:140x40"],
            Make(shell: string.Empty, sidebar: true, steps: [History(), Frame()]));
    }

    private static void AddThemesAndSizes(List<UiDebugGalleryScenario> list)
    {
        foreach (string theme in RequiredThemes)
        {
            Add(list, "theme-" + Slug(theme), "themes", "Theme: " + theme,
                "Workspace conversation rendered with the " + theme + " theme.",
                ["theme:" + theme, "shell:left", "size:140x40"],
                Make(theme: theme, shell: "left", steps: [History(), Frame()]));
        }

        foreach (string size in RequiredSizes)
        {
            string[] parts = size.Split('x');
            int cols = int.Parse(parts[0], CultureInfo.InvariantCulture);
            int rows = int.Parse(parts[1], CultureInfo.InvariantCulture);
            Add(list, "size-" + size, "sizes", "Terminal size: " + size,
                $"Workspace conversation on a {size} terminal.",
                ["size:" + size, "shell:left"],
                Make(cols: cols, rows: rows, shell: "left", steps: [History(), Frame()]));
        }

        Add(list, "reduced-motion-workspace", "themes", "Reduced motion workspace",
            "Workspace with reduced motion freezing status and mascot animation.",
            ["reduced-motion", "mascot", "shell:left"],
            Make(shell: "left", mascot: "3d", mascotState: "thinking", reducedMotion: true,
                steps: [History(), new UiDebugStep("mode", Text: "running", Detail: "thinking"), Frame()]));
    }

    private static void AddInteractions(List<UiDebugGalleryScenario> list)
    {
        Add(list, "flow-welcome-to-workspace", "interactions", "Welcome to workspace flow",
            "Welcome splash gives way to a live workspace conversation.",
            ["flow:welcome-to-workspace", "welcome", "state:conversation"],
            Make(welcome: true, mascot: "3d", mascotCandidate: "portopus", quips: "en", welcomeTimeMs: 1000, steps:
            [
                Frame(),
                History(),
                new UiDebugStep("mode", Text: "running", Detail: "thinking"),
                Frame(),
                new UiDebugStep("mode", Text: "idle"),
                Frame(),
            ]));

        Add(list, "flow-palette-search-enter", "interactions", "Palette search and commit flow",
            "Open Ctrl+P, type a query, move selection and commit.",
            ["flow:palette-search-enter", "palette", "palette:search", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("openpalette", Title: "Commands", PaletteItems: RootPaletteItems()),
                Frame(),
                new UiDebugStep("text", Text: "settings"),
                Frame(),
                new UiDebugStep("key", Key: "down"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "flow-panel-open-resize-close", "interactions", "Panel open resize close flow",
            "Open a panel, resize it twice and close it again.",
            ["flow:panel-open-close", "flow:panel-resize", "panel:help", "shell:left", "panels-placement:dock"],
            Make(shell: "left", steps:
            [
                History(),
                Frame(),
                new UiDebugStep("openpanel", Name: "help"),
                Frame(),
                new UiDebugStep("resizepanel", Name: "help", Delta: -8),
                Frame(),
                new UiDebugStep("resizepanel", Name: "help", Delta: 8),
                Frame(),
                new UiDebugStep("closepanel", Name: "help"),
                Frame(),
            ]));

        Add(list, "flow-panel-page-open-close", "interactions", "Panel page open close flow",
            "Open a full-page panel and close it back to chat.",
            ["flow:panel-page", "panel:diagnostics", "panels-placement:page", "shell:left"],
            Make(shell: "left", panelsPlacement: "page", steps:
            [
                History(),
                new UiDebugStep("diagnostics"),
                Frame(),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
                new UiDebugStep("closepanel", Name: "diagnostics"),
                Frame(),
            ]));

        Add(list, "flow-panel-todo-filter", "interactions", "Todo panel filter flow",
            "Todo panel focus, filter cycling and cursor movement.",
            ["flow:panel-todo-filter", "panel:todo-list", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("todo-list"),
                new UiDebugStep("openpanel", Name: "todo-list"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "j"),
                Frame(),
            ]));

        Add(list, "flow-panel-logs-filter", "interactions", "Logs panel filter flow",
            "Logs panel focus, level filtering, scroll and detail expansion.",
            ["flow:panel-logs-filter", "panel:logs", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("openpanel", Name: "logs"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "down"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
            ]));

        Add(list, "flow-panel-diff-detail", "interactions", "Diff preview panel detail flow",
            "Diff preview panel opens a full diff detail and returns.",
            ["flow:panel-diff-detail", "panel:diff-preview", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("diff-preview"),
                new UiDebugStep("openpanel", Name: "diff-preview"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-panel-file-tree", "interactions", "File tree panel navigation flow",
            "File tree panel expands a directory, moves, attaches a file and refreshes.",
            ["flow:panel-file-tree", "panel:file-tree", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("file-tree"),
                new UiDebugStep("openpanel", Name: "file-tree"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "j"),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "h"),
                Frame(),
                new UiDebugStep("key", Key: "r"),
                Frame(),
            ]));

        Add(list, "flow-panel-diagnostics", "interactions", "Diagnostics panel flow",
            "Diagnostics panel filters errors and expands details.",
            ["flow:panel-diagnostics", "panel:diagnostics", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("diagnostics"),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "down"),
                Frame(),
            ]));

        Add(list, "flow-panel-tools", "interactions", "Tools panel flow",
            "Tools panel expands details and cycles status filters.",
            ["flow:panel-tools", "panel:tools", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("tools"),
                new UiDebugStep("openpanel", Name: "tools"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
                new UiDebugStep("key", Key: "f"),
                Frame(),
            ]));

        Add(list, "flow-panel-subagents", "interactions", "Subagents panel transcript flow",
            "Subagents panel opens a read-only transcript and returns to the list.",
            ["flow:panel-subagents", "panel:subagents", "shell:left"],
            Make(shell: "left", steps:
            [
                .. PanelSetupSteps("subagents"),
                new UiDebugStep("openpanel", Name: "subagents"),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "j"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-tabs-open-switch-close", "interactions", "Tabs open switch close flow",
            "Open three tabs, activate another and close the active one.",
            ["flow:tabs", "layout:tabs", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opentab", SessionId: "s1", Title: "Harbor workspace", Active: true),
                new UiDebugStep("opentab", SessionId: "s2", Title: "Panel dock", Active: false, Dirty: true),
                new UiDebugStep("opentab", SessionId: "s3", Title: "Broken build", Active: false, Kind: "error", IsError: true),
                Frame(),
                new UiDebugStep("activatetab", SessionId: "s2"),
                Frame(),
                new UiDebugStep("closetab", SessionId: "s2"),
                Frame(),
            ]));

        Add(list, "flow-tabs-pin-activate", "interactions", "Tabs pin and activate flow",
            "Pin a tab and switch to it with tab selection.",
            ["flow:tabs", "tabs:pinned", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opentab", SessionId: "s1", Title: "Harbor workspace", Active: true),
                new UiDebugStep("opentab", SessionId: "s2", Title: "Pinned review", Active: false, Pinned: true),
                Frame(),
                new UiDebugStep("selecttab", SessionId: "s2"),
                Frame(),
            ]));

        Add(list, "flow-subagent-card", "interactions", "Subagent card flow",
            "Parallel subagent card with tools, stats, transcript and back.",
            ["flow:subagent-card", "shell:left", "state:subagents"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("subagentstart", Id: "sub-a", Name: "explore", Title: "test/model"),
                new UiDebugStep("subagentstart", Id: "sub-b", Name: "plan", Title: "test/model"),
                new UiDebugStep("subagenttool", Id: "sub-a", Tool: "read", Detail: "src/a.cs", Ms: 120),
                new UiDebugStep("subagenttool", Id: "sub-b", Tool: "grep", Detail: "TODO", Ms: 45),
                new UiDebugStep("subagentstats", Id: "sub-a", InputTokens: 120, OutputTokens: 45, CostUsd: 0.0012),
                new UiDebugStep("subagentstats", Id: "sub-b", InputTokens: 40, OutputTokens: 10, CostUsd: 0.0004),
                new UiDebugStep("subagenttranscript", Id: "sub-a", Text: "found parsers"),
                new UiDebugStep("tick", Ms: 2000),
                Frame(),
                new UiDebugStep("key", Key: "enter"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-context-open-close", "interactions", "Context breakdown open close flow",
            "Open the context breakdown modal and close it with Escape.",
            ["flow:context", "overlay:context", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opencontext"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-dialog-open-close", "interactions", "Dialog open close flow",
            "Open a confirm dialog and dismiss it with Escape.",
            ["flow:dialog", "overlay:dialog", "dialog:confirm", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opendialog", Title: "Confirm", Message: "Delete the selected session?"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-copy-toast-expire", "interactions", "Copy toast expiry flow",
            "Copy toast appears and expires after the toast TTL.",
            ["flow:copy-toast", "state:toast", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("copy", Text: "hello"),
                Frame(),
                new UiDebugStep("toasttick", Count: 239),
                Frame(),
                new UiDebugStep("toasttick", Count: 1),
                Frame(),
            ]));

        Add(list, "flow-panel-close-reopen-all", "interactions", "Panel close and reopen flow",
            "Cycle through help and logs panels closing and reopening each.",
            ["flow:panel-open-close", "panel:help", "panel:logs", "shell:left"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("openpanel", Name: "help"),
                Frame(),
                new UiDebugStep("closepanel", Name: "help"),
                Frame(),
                new UiDebugStep("openpanel", Name: "logs"),
                Frame(),
                new UiDebugStep("closepanel", Name: "logs"),
                Frame(),
            ]));

        Add(list, "flow-settings-esc-back", "interactions", "Settings layered Esc back flow",
            "Settings controls focused, Esc returns to the category list and a second Esc closes the window.",
            ["flow:settings-esc-back", "overlay:settings", "settings:appearance", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                History(),
                new UiDebugStep("opensettings"),
                new UiDebugStep("settingscategory", Name: "Appearance"),
                new UiDebugStep("key", Key: "tab"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "down"),
                new UiDebugStep("key", Key: "right"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
                new UiDebugStep("key", Key: "escape"),
                Frame(),
            ]));

        Add(list, "flow-inline-diff-expand", "interactions", "Inline diff expand flow",
            "Completed edit tool card starts collapsed and toggles to the full inline diff.",
            ["flow:inline-diff-expand", "diff:inline-collapsed", "diff:inline-expanded", "shell:left", "size:140x40"],
            Make(shell: "left", steps:
            [
                EditTool("tc-flow-diff", "src/Harbor.App.Cli/Program.cs"),
                EditToolEnd("tc-flow-diff", "src/Harbor.App.Cli/Program.cs"),
                Frame(),
                new UiDebugStep("toggletool", Id: "tc-flow-diff"),
                Frame(),
            ]));
    }

    private static void AddRegressions(List<UiDebugGalleryScenario> list)
    {
        Add(list, "regression-mascot-welcome-overlap", "regression", "Regression: mascot/welcome overlap",
            "Welcome splash with mascot, quip bubble and shell chrome at 140x40.",
            ["regression:overlapping-mascot-welcome", "welcome", "welcome-stage:legacy", "mascot-candidate:portopus", "shell:left", "size:140x40"],
            Make(shell: "left", welcome: true, mascot: "3d", mascotCandidate: "portopus", quips: "ru-memes", quipLocale: "ru",
                welcomeTimeMs: 1000, mascotTick: 1000));

        Add(list, "regression-mascot-welcome-overlap-narrow", "regression", "Regression: mascot/welcome overlap narrow",
            "Welcome splash quip bubble on a narrow 80x24 terminal.",
            ["regression:overlapping-mascot-welcome", "welcome", "welcome-stage:legacy", "size:80x24"],
            Make(cols: 80, rows: 24, welcome: true, mascot: "3d", mascotCandidate: "portopus", quips: "en", quipLocale: "en",
                welcomeTimeMs: 1000, mascotTick: 1000));

        Add(list, "regression-sidebars-stage-140", "regression", "Regression: sidebars squeezing welcome stage",
            "Welcome stage with shell left and expanded context settings at 140x40; welcome hides both sidebars so the stage stays full-width.",
            ["regression:sidebars-squeezing-stage", "regression:welcome-no-sidebar", "welcome", "welcome-stage:stage", "shell:left", "context:hidden", "size:140x40"],
            Make(shell: "left", contextWidth: 36, contextCollapsed: false, welcome: true, welcomeStage: true,
                welcomeScene: "auto", welcomeEffects: "full", welcomeTimeMs: 1500));

        Add(list, "regression-sidebars-stage-108", "regression", "Regression: sidebars squeezing welcome stage 108",
            "Welcome stage with shell left at 108x34; sessions and context sidebars stay hidden on welcome.",
            ["regression:sidebars-squeezing-stage", "regression:welcome-no-sidebar", "welcome", "welcome-stage:stage", "shell:left", "context:hidden", "size:108x34"],
            Make(cols: 108, rows: 34, shell: "left", welcome: true, welcomeStage: true,
                welcomeScene: "auto", welcomeEffects: "full", welcomeTimeMs: 1500));

        Add(list, "regression-welcome-no-sidebar", "regression", "Regression: welcome hides sessions sidebar",
            "Shell welcome stage with seeded sessions must hide the left sessions sidebar and context sidebar until the first prompt.",
            ["regression:welcome-no-sidebar", "welcome", "welcome-stage:stage", "shell:left", "context:hidden", "size:140x40"],
            Make(shell: "left", welcome: true, welcomeStage: true, welcomeScene: "auto", welcomeEffects: "full",
                welcomeTimeMs: 1500));

        Add(list, "regression-panel-layout-dock", "regression", "Regression: panel dock layout",
            "Panel dock beside chat with context sidebar hidden by the dock.",
            ["regression:panel-layouts", "panel:diagnostics", "panels-placement:dock", "shell:left"],
            Make(shell: "left", panelsPlacement: "dock", steps:
            [
                History(),
                new UiDebugStep("diagnostics"),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
            ]));

        Add(list, "regression-panel-layout-page", "regression", "Regression: panel page layout",
            "Panel page replacing chat while keeping shell chrome.",
            ["regression:panel-layouts", "panel:diagnostics", "panels-placement:page", "shell:left"],
            Make(shell: "left", panelsPlacement: "page", steps:
            [
                History(),
                new UiDebugStep("diagnostics"),
                new UiDebugStep("openpanel", Name: "diagnostics"),
                Frame(),
            ]));

        List<UiDebugStep> namingSteps = [new UiDebugStep("opensettings")];
        foreach (string category in SettingsCatalog.CategoryTitles)
        {
            namingSteps.Add(new UiDebugStep("settingscategory", Name: category));
            namingSteps.Add(Frame());
        }

        Add(list, "regression-settings-naming", "regression", "Regression: settings category naming",
            "Walk every settings category to verify category names and grouping.",
            ["regression:settings-naming", "overlay:settings", "settings:general", "flow:settings-naming"],
            Make(shell: "left", steps: namingSteps));

        foreach (string preset in new[] { "left", "right", "top", "rail", "off" })
        {
            Add(list, "regression-narrow-layout-" + preset, "regression", "Regression: narrow layout preset " + preset,
                "Shell preset " + preset + " at 80x24 with conversation and seeded sessions.",
                ["regression:narrow-layout", "size:80x24", "shell:" + preset, "state:conversation"],
                Make(cols: 80, rows: 24, shell: preset, steps: [History(), Frame()]));
        }
    }

    private static UiDebugScenario Make(
        IReadOnlyList<UiDebugStep>? steps = null,
        int cols = 140,
        int rows = 40,
        string theme = "harbor-dark",
        bool welcome = false,
        bool welcomeStage = false,
        string welcomeBackdrop = "swirl",
        string welcomeScene = "auto",
        string welcomeEffects = "full",
        string mascot = "3d",
        string mascotCandidate = "portopus",
        string mascotState = "",
        string mascotStyle = "mix",
        string quips = "off",
        string quipLocale = "en",
        string shell = "",
        int sidebarWidth = 0,
        int contextWidth = 0,
        bool? contextCollapsed = null,
        string panelsPlacement = "",
        bool sidebar = true,
        bool tabs = true,
        bool chrome = true,
        bool reducedMotion = false,
        string panel = "",
        string overlay = "",
        long? welcomeTimeMs = null,
        long? mascotTick = null,
        string model = "test/model",
        string provider = "kilocode",
        string agent = "code",
        string sessionId = "s1",
        bool kitty = false) =>
        new(
            Name: "gallery",
            Cols: cols,
            Rows: rows,
            Theme: theme,
            ReducedMotion: reducedMotion,
            Chrome: chrome,
            IncludeSidebar: sidebar,
            IncludeTabStrip: tabs,
            Mascot: mascot,
            Grid: true,
            CellGrid: true,
            Model: model,
            Provider: provider,
            Agent: agent,
            SessionId: sessionId,
            SessionTitle: "Fix overlay z-order",
            Steps: steps ?? DefaultFrameStep,
            Welcome: welcome,
            Quips: quips,
            QuipLocale: quipLocale,
            MascotCandidate: mascotCandidate,
            MascotState: mascotState,
            MascotColor: "truecolor",
            MascotTick: mascotTick,
            MascotStyle: mascotStyle,
            WelcomeBackdrop: welcomeBackdrop,
            WelcomeScene: welcomeScene,
            WelcomeEffects: welcomeEffects,
            WelcomeTimeMs: welcomeTimeMs,
            ShellPreset: shell,
            SidebarWidth: sidebarWidth,
            ContextWidth: contextWidth,
            ContextCollapsed: contextCollapsed,
            PanelsPlacement: panelsPlacement,
            Panel: panel,
            Overlay: overlay,
            WelcomeStage: welcomeStage,
            Kitty: kitty);

    private static UiDebugStep Frame() => new("frame");

    private static UiDebugStep History() => new("history", Messages: ConversationMessages());

    private static UiDebugStep EditTool(string id, string path) =>
        new("toolstart", Id: id, Tool: "edit", Args: "{\"path\":\"" + path + "\"}");

    private static UiDebugStep EditToolEnd(string id, string path) =>
        new("toolend", Id: id, Output:
            "--- a/" + path + "\n+++ b/" + path + "\n@@ -1,3 +1,4 @@\n+// gallery\n context\n-old\n+new");

    private static string LongMarkdownTable(int rows)
    {
        var builder = new StringBuilder("| order | item | owner | status |\n| ---: | :--- | :--- | :---: |\n");
        for (int i = 1; i <= rows; i++)
        {
            builder.Append("| ")
                .Append(i.ToString(CultureInfo.InvariantCulture))
                .Append(" | task ")
                .Append(i.ToString(CultureInfo.InvariantCulture))
                .Append(" | cli | ready |\n");
        }

        return builder.ToString().TrimEnd();
    }

    private static UiDebugMessage[] ConversationMessages() =>
    [
        new("user", "Inspect the parser and fix the failing tests.", "u1"),
        new("assistant",
            "I found two failing tests and a layout overlap.\n\n```cs\nvar clamp = Math.Clamp(x, 0, 100);\n```\n\nNext I will patch the renderer.",
            "a1"),
    ];

    private static UiDebugMessage[] LongConversationMessages()
    {
        var messages = new List<UiDebugMessage>();
        for (int i = 0; i < 8; i++)
        {
            messages.Add(new UiDebugMessage("user", $"Question {i + 1}: inspect state {i + 1} and report findings.", "u" + (i + 1).ToString(CultureInfo.InvariantCulture)));
            messages.Add(new UiDebugMessage("assistant",
                $"Answer {i + 1}: state {i + 1} is rendered.\n\n- item {i + 1}\n- detail {i + 1}\n\n```cs\nrender({i + 1});\n```",
                "a" + (i + 1).ToString(CultureInfo.InvariantCulture)));
        }

        return [.. messages];
    }

    private static List<UiDebugPaletteItem> RootPaletteItems()
    {
        var items = new List<UiDebugPaletteItem>();
        HarborPanelCatalog registry = HarborPanelCatalog.CreateDefault();
        foreach (PanelRow row in PanelRowCatalog.Rows(registry.Registry, new HarborUiState(), UiSettings.Default))
        {
            items.Add(new UiDebugPaletteItem(
                row.Title,
                row.Id + " · " + row.StatusText,
                row.Shortcut,
                "Panels",
                "panel:" + row.Id));
        }

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Palette))
        {
            items.Add(new UiDebugPaletteItem(
                descriptor.DisplayTitle,
                descriptor.Description,
                descriptor.Shortcut ?? string.Empty,
                descriptor.Group,
                descriptor.Name));
        }

        return items;
    }

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        bool previousDash = false;
        foreach (char raw in value.Trim().ToLowerInvariant())
        {
            char c = raw;
            bool valid = c is >= 'a' and <= 'z' or >= '0' and <= '9';
            if (valid)
            {
                builder.Append(c);
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        return builder.ToString().Trim('-');
    }
}
