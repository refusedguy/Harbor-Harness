using CSharpFunctionalExtensions;
using Harbor.Application.Configuration;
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
        };
    }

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
