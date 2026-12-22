using CSharpFunctionalExtensions;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.App.Cli.Repl;

/// <summary>
/// Maps validated config-layer packs onto the presentation-layer bake input.
/// The layering keeps PolicyConfig free of presentation types and CellForge
/// free of configuration and filesystem access.
/// </summary>
internal static class MascotPackAdapter
{
    private static readonly Dictionary<string, MascotPackState> StateByKey = new(StringComparer.OrdinalIgnoreCase)
    {
        ["idle"] = MascotPackState.Idle,
        ["thinking"] = MascotPackState.Thinking,
        ["working"] = MascotPackState.Working,
        ["approval"] = MascotPackState.Approval,
        ["subagents"] = MascotPackState.Subagents,
        ["reconnecting"] = MascotPackState.Reconnecting,
        ["error"] = MascotPackState.Error,
        ["sleep"] = MascotPackState.Sleep,
        ["boop"] = MascotPackState.Boop,
    };

    public static MascotPackSpec ToSpec(MascotPackConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var states = new List<MascotStateSpec>(config.States.Count);
        foreach (var (key, animation) in config.States)
        {
            if (!TryParseState(key, out MascotPackState state))
            {
                continue;
            }

            var frames = new List<MascotFrameSpec>(animation.Frames.Count);
            foreach (MascotFrameConfig frame in animation.Frames)
            {
                var colors = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (token, color) in frame.Colors)
                {
                    colors[token] = color;
                }

                frames.Add(new MascotFrameSpec
                {
                    Lines = frame.Lines,
                    Colors = colors,
                });
            }

            states.Add(new MascotStateSpec
            {
                State = state,
                Fps = animation.Fps,
                Frames = frames,
            });
        }

        var quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locale, events) in config.Quips)
        {
            var copied = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (evt, phrases) in events)
            {
                copied[evt] = phrases;
            }

            quips[locale] = copied;
        }

        return new MascotPackSpec
        {
            Id = config.Id,
            Name = config.Name,
            FooterGlyphs = config.FooterGlyphs,
            Preset = config.Preset,
            PalettePrimaryHex = config.Palette.Primary,
            PaletteAccentHex = config.Palette.Accent,
            PaletteBodyHex = config.Palette.Body,
            LightDirection = config.Light.Direction ?? string.Empty,
            LightIntensity = config.Light.Intensity ?? -1,
            States = states,
            Quips = quips,
            SdfModel = BuildSdfModel(config.SdfModel),
        };
    }

    private static MascotSdfModel? BuildSdfModel(MascotSdfModelConfig? config)
    {
        if (config is null || config.Primitives.Count == 0)
        {
            return null;
        }

        int count = Math.Min(config.Primitives.Count, MascotSdfModel.MaxPrimitives);
        var primitives = new MascotSdfPrimitive[count];
        for (int i = 0; i < count; i++)
        {
            MascotSdfPrimitiveConfig source = config.Primitives[i];
            primitives[i] = new MascotSdfPrimitive
            {
                Kind = ParsePrimitiveKind(source.Kind),
                X = source.X,
                Y = source.Y,
                Z = source.Z,
                X2 = source.X2,
                Y2 = source.Y2,
                Z2 = source.Z2,
                R1 = source.R1,
                R2 = source.R2,
                R3 = source.R3,
                SmoothK = source.SmoothK,
                ColorR = source.ColorR,
                ColorG = source.ColorG,
                ColorB = source.ColorB,
                Emissive = source.Emissive,
                Gloss = source.Gloss,
                VisibleInState = ParseVisibleState(source.VisibleInState),
                Pulse = source.Pulse,
            };
        }

        return new MascotSdfModel
        {
            Primitives = primitives,
            Water = config.Scene.Water,
            Particles = config.Scene.Particles,
            Scale = config.Scene.Scale,
            OffsetY = config.Scene.OffsetY,
        };
    }

    private static MascotSdfPrimitiveKind ParsePrimitiveKind(string kind) => kind switch
    {
        "capsule" => MascotSdfPrimitiveKind.Capsule,
        "ellipsoid" => MascotSdfPrimitiveKind.Ellipsoid,
        "box" => MascotSdfPrimitiveKind.Box,
        "torus" => MascotSdfPrimitiveKind.Torus,
        "cone" => MascotSdfPrimitiveKind.Cone,
        _ => MascotSdfPrimitiveKind.Sphere,
    };

    private static MascotVisualState? ParseVisibleState(string? state) => state switch
    {
        "idle" => MascotVisualState.Idle,
        "thinking" or "usertyping" or "streaming" => MascotVisualState.Thinking,
        "working" or "toolread" or "tooledit" or "toolbash" or "highcontext" or "compacting" => MascotVisualState.Working,
        "approval" => MascotVisualState.Approval,
        "subagents" => MascotVisualState.Subagents,
        "reconnecting" => MascotVisualState.Reconnecting,
        "error" or "abort" => MascotVisualState.Error,
        "success" or "cachejackpot" or "restored" => MascotVisualState.Success,
        "sleep" => MascotVisualState.Sleep,
        "boop" => MascotVisualState.Boop,
        "undo" => MascotVisualState.Idle,
        _ => null,
    };

    public static Result<MascotPack> Bake(MascotPackConfig config) =>
        MascotPackBaker.Bake(ToSpec(config));

    public static bool TryParseState(string key, out MascotPackState state)
    {
        if (StateByKey.TryGetValue(key.Trim(), out state))
        {
            return true;
        }

        state = MascotPackState.Idle;
        return false;
    }
}
