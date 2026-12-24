using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
///     AOT-safe parser for the versioned welcome-scene DSL and the legacy
///     tuning table. Uses <see cref="Utf8JsonReader" /> only and returns
///     path-qualified <see cref="Result{T}" /> failures.
/// </summary>
public static class WelcomeSceneDslParser
{
    /// <summary>Schema version supported by this parser.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Maximum elements in a scene background or overlay list.</summary>
    public const int MaxElementsPerList = 128;

    /// <summary>Maximum points in a polygon or polyline.</summary>
    public const int MaxPointsPerElement = 64;

    /// <summary>Maximum band colors in a dither band.</summary>
    public const int MaxBandColors = 32;

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
    };

    /// <summary>Parses a versioned DSL document or a legacy tuning-only document.</summary>
    public static Result<WelcomeSceneDslDocument> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result.Failure<WelcomeSceneDslDocument>("welcome scene document is empty");
        }

        try
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            RootScan scan = ScanRoot(utf8);
            if (scan.Failure is not null)
            {
                return Result.Failure<WelcomeSceneDslDocument>(scan.Failure);
            }

            var parser = new Parser(
                utf8,
                scan.HasVersion ? scan.Mode : UnknownFieldMode.Ignore,
                scan.HasVersion);
            return parser.ParseDocument();
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException or InvalidOperationException)
        {
            return Result.Failure<WelcomeSceneDslDocument>("invalid JSON: " + ex.Message);
        }
    }

    private enum UnknownFieldMode : byte
    {
        Error = 0,
        Warn = 1,
        Ignore = 2,
    }

    private readonly record struct RootScan(bool HasVersion, UnknownFieldMode Mode, string? Failure);

    private static RootScan ScanRoot(byte[] utf8)
    {
        var reader = new Utf8JsonReader(utf8, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return new RootScan(false, UnknownFieldMode.Error, "document must be a JSON object");
        }

        bool hasVersion = false;
        string? unknownModeRaw = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return new RootScan(false, UnknownFieldMode.Error, "document must be a JSON object");
            }

            string name = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return new RootScan(false, UnknownFieldMode.Error, "unexpected end of JSON");
            }

            if (name.Equals("version", StringComparison.Ordinal))
            {
                hasVersion = true;
            }
            else if (name.Equals("unknownFields", StringComparison.Ordinal))
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    return new RootScan(hasVersion, UnknownFieldMode.Error, "unknownFields must be a string");
                }

                unknownModeRaw = reader.GetString();
            }

            SkipValue(ref reader);
        }

        if (!hasVersion)
        {
            return new RootScan(false, UnknownFieldMode.Ignore, null);
        }

        UnknownFieldMode mode = UnknownFieldMode.Error;
        if (unknownModeRaw is not null && !TryParseUnknownMode(unknownModeRaw, out mode))
        {
            return new RootScan(true, UnknownFieldMode.Error, "unknownFields must be one of: error, warn, ignore");
        }

        return new RootScan(true, mode, null);
    }

    private static bool TryParseUnknownMode(string raw, out UnknownFieldMode mode)
    {
        if (raw.Equals("error", StringComparison.OrdinalIgnoreCase))
        {
            mode = UnknownFieldMode.Error;
            return true;
        }

        if (raw.Equals("warn", StringComparison.OrdinalIgnoreCase))
        {
            mode = UnknownFieldMode.Warn;
            return true;
        }

        if (raw.Equals("ignore", StringComparison.OrdinalIgnoreCase))
        {
            mode = UnknownFieldMode.Ignore;
            return true;
        }

        mode = UnknownFieldMode.Error;
        return false;
    }

    private sealed class Parser
    {
        private readonly byte[] _utf8;
        private readonly UnknownFieldMode _mode;
        private readonly bool _versioned;
        private readonly List<(string Field, string Path)> _unknown = [];

        public Parser(byte[] utf8, UnknownFieldMode mode, bool versioned)
        {
            _utf8 = utf8;
            _mode = mode;
            _versioned = versioned;
        }

        public Result<WelcomeSceneDslDocument> ParseDocument()
        {
            var reader = new Utf8JsonReader(_utf8, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Result.Failure<WelcomeSceneDslDocument>("document must be a JSON object");
            }

            var scenes = new Dictionary<WelcomeSceneId, WelcomeSceneDslScene>();
            int version = _versioned ? CurrentVersion : 0;
            if (_versioned)
            {
                Result parse = ParseVersionedRoot(ref reader, scenes);
                if (parse.IsFailure)
                {
                    return Result.Failure<WelcomeSceneDslDocument>(parse.Error);
                }
            }
            else
            {
                Result parse = ParseLegacyRoot(ref reader, scenes);
                if (parse.IsFailure)
                {
                    return Result.Failure<WelcomeSceneDslDocument>(parse.Error);
                }
            }

            if (reader.Read())
            {
                return Result.Failure<WelcomeSceneDslDocument>("unexpected trailing content after document object");
            }

            var warnings = new List<string>();
            if (_unknown.Count > 0 && _mode != UnknownFieldMode.Ignore)
            {
                var messages = new List<string>(_unknown.Count);
                for (int i = 0; i < _unknown.Count; i++)
                {
                    (string field, string path) = _unknown[i];
                    messages.Add(path.Length == 0
                        ? $"unknown field '{field}'"
                        : $"unknown field '{field}' at {path}");
                }

                if (_mode == UnknownFieldMode.Error)
                {
                    return Result.Failure<WelcomeSceneDslDocument>(string.Join("; ", messages));
                }

                warnings.AddRange(messages);
            }

            var tunings = new Dictionary<WelcomeSceneId, WelcomeSceneTuning>(scenes.Count);
            foreach (KeyValuePair<WelcomeSceneId, WelcomeSceneDslScene> pair in scenes)
            {
                tunings[pair.Key] = pair.Value.Tuning;
            }

            return Result.Success(new WelcomeSceneDslDocument(version, scenes, tunings, warnings));
        }

        private Result ParseVersionedRoot(ref Utf8JsonReader reader, Dictionary<WelcomeSceneId, WelcomeSceneDslScene> scenes)
        {
            bool seenVersion = false;
            bool seenScenes = false;
            if (!reader.Read())
            {
                return Result.Failure("unexpected end of JSON");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure("expected a document property name");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure($"missing value after '{name}'");
                }

                switch (name)
                {
                    case "version":
                    {
                        Result<int> parsed = ReadInt(ref reader, "version");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure(parsed.Error);
                        }

                        int version = parsed.Value;
                        if (version != CurrentVersion)
                        {
                            return Result.Failure(
                                $"unsupported schema version {version.ToString(CultureInfo.InvariantCulture)} (supported: {CurrentVersion})");
                        }

                        seenVersion = true;
                        break;
                    }

                    case "unknownFields":
                        if (reader.TokenType != JsonTokenType.String)
                        {
                            return Result.Failure("unknownFields must be a string");
                        }

                        break;

                    case "scenes":
                    {
                        if (seenScenes)
                        {
                            return Result.Failure("duplicate field 'scenes'");
                        }

                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure("field 'scenes' must be an object");
                        }

                        Result parsed = ReadSceneMap(ref reader, "scenes", versioned: true, legacy: false, scenes);
                        if (parsed.IsFailure)
                        {
                            return parsed;
                        }

                        seenScenes = true;
                        break;
                    }

                    default:
                        RecordUnknown(name, string.Empty);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure("unexpected end of JSON");
                }
            }

            if (!seenVersion)
            {
                return Result.Failure("missing required field 'version'");
            }

            if (!seenScenes)
            {
                return Result.Failure("versioned document requires a 'scenes' object");
            }

            return Result.Success();
        }

        private Result ParseLegacyRoot(ref Utf8JsonReader reader, Dictionary<WelcomeSceneId, WelcomeSceneDslScene> scenes)
        {
            if (!reader.Read())
            {
                return Result.Failure("unexpected end of JSON");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure("expected a document property name");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure($"missing value after '{name}'");
                }

                if (name.Equals("scenes", StringComparison.Ordinal) && reader.TokenType == JsonTokenType.StartObject)
                {
                    Result parsed = ReadSceneMap(ref reader, "scenes", versioned: false, legacy: true, scenes);
                    if (parsed.IsFailure)
                    {
                        return parsed;
                    }
                }
                else if (WelcomeSceneCatalog.TryParse(name, out WelcomeSceneId id))
                {
                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        return Result.Failure($"scene '{name}' must be an object");
                    }

                    Result<WelcomeSceneDslScene> parsed = ReadScene(ref reader, name, legacy: true);
                    if (parsed.IsFailure)
                    {
                        return Result.Failure(parsed.Error);
                    }

                    scenes[id] = parsed.Value;
                }
                else
                {
                    SkipValue(ref reader);
                }

                if (!reader.Read())
                {
                    return Result.Failure("unexpected end of JSON");
                }
            }

            return Result.Success();
        }

        private Result ReadSceneMap(
            ref Utf8JsonReader reader,
            string path,
            bool versioned,
            bool legacy,
            Dictionary<WelcomeSceneId, WelcomeSceneDslScene> scenes)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return Result.Failure($"field at {path} must be an object");
            }

            if (!reader.Read())
            {
                return Result.Failure($"unexpected end of {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure($"expected a scene name at {path}");
                }

                string key = reader.GetString() ?? string.Empty;
                if (!WelcomeSceneCatalog.TryParse(key, out WelcomeSceneId id))
                {
                    if (versioned)
                    {
                        return Result.Failure($"unknown scene '{key}' at {path}");
                    }

                    if (!reader.Read())
                    {
                        return Result.Failure($"missing value after '{key}'");
                    }

                    SkipValue(ref reader);
                }
                else
                {
                    if (!reader.Read())
                    {
                        return Result.Failure($"missing value after '{key}'");
                    }

                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        return Result.Failure($"scene '{key}' must be an object at {path}.{key}");
                    }

                    Result<WelcomeSceneDslScene> parsed = ReadScene(ref reader, $"{path}.{key}", legacy);
                    if (parsed.IsFailure)
                    {
                        return Result.Failure(parsed.Error);
                    }

                    if (versioned && scenes.ContainsKey(id))
                    {
                        return Result.Failure($"duplicate scene '{key}' at {path}");
                    }

                    scenes[id] = parsed.Value;
                }

                if (!reader.Read())
                {
                    return Result.Failure($"unexpected end of {path}");
                }
            }

            return Result.Success();
        }

        private Result<WelcomeSceneDslScene> ReadScene(ref Utf8JsonReader reader, string path, bool legacy)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return Result.Failure<WelcomeSceneDslScene>($"scene at {path} must be an object");
            }

            float motionScale = 1f;
            float brightness = 1f;
            float contrast = 1f;
            float tintStrength = 0f;
            uint tint = 0xFFFFFFu;
            WelcomeSceneDslReducedMotion reducedMotion = WelcomeSceneDslReducedMotion.Freeze;
            WelcomeSceneDslPalette? palette = null;
            WelcomeSceneDslCel? cel = null;
            List<WelcomeSceneDslKeepOut>? keepOut = null;
            List<WelcomeSceneDslElement>? background = null;
            List<WelcomeSceneDslElement>? elements = null;

            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslScene>($"unexpected end of scene at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslScene>($"expected a scene field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslScene>($"missing value after '{name}' at {path}");
                }

                if (legacy && IsDslOnlySceneField(name))
                {
                    return Result.Failure<WelcomeSceneDslScene>(
                        $"field '{name}' requires schema version {CurrentVersion} at {path}");
                }

                switch (name)
                {
                    case "motionScale":
                    {
                        Result<float> parsed = ReadTuningFloat(ref reader, $"{path}.motionScale", 0.05f, 8f, legacy);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        motionScale = parsed.Value;
                        break;
                    }

                    case "brightness":
                    {
                        Result<float> parsed = ReadTuningFloat(ref reader, $"{path}.brightness", 0.1f, 2f, legacy);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        brightness = parsed.Value;
                        break;
                    }

                    case "contrast":
                    {
                        Result<float> parsed = ReadTuningFloat(ref reader, $"{path}.contrast", 0.1f, 2f, legacy);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        contrast = parsed.Value;
                        break;
                    }

                    case "tintStrength":
                    {
                        Result<float> parsed = ReadTuningFloat(ref reader, $"{path}.tintStrength", 0f, 1f, legacy);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        tintStrength = parsed.Value;
                        break;
                    }

                    case "tint":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.tint");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(raw.Error);
                        }

                        string tintText = raw.Value;
                        if (!TryParseColorHex(tintText, out uint color))
                        {
                            return Result.Failure<WelcomeSceneDslScene>(
                                $"invalid color '{tintText}' at {path}.tint (expected #RGB, #RRGGBB or #AARRGGBB)");
                        }

                        tint = color & 0xFFFFFFu;
                        break;
                    }

                    case "reducedMotion":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.reducedMotion");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(raw.Error);
                        }

                        string reducedMotionText = raw.Value;
                        if (!TryParseSceneReducedMotion(reducedMotionText, out reducedMotion))
                        {
                            return Result.Failure<WelcomeSceneDslScene>(
                                $"invalid reducedMotion '{reducedMotionText}' at {path}.reducedMotion (expected freeze or animate)");
                        }

                        break;
                    }

                    case "palette":
                    {
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<WelcomeSceneDslScene>($"field at {path}.palette must be an object");
                        }

                        Result<WelcomeSceneDslPalette> parsed = ReadPalette(ref reader, $"{path}.palette");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        palette = parsed.Value;
                        break;
                    }

                    case "cel":
                    {
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<WelcomeSceneDslScene>($"field at {path}.cel must be an object");
                        }

                        Result<WelcomeSceneDslCel> parsed = ReadCel(ref reader, $"{path}.cel");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        cel = parsed.Value;
                        break;
                    }

                    case "keepOut":
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                        {
                            return Result.Failure<WelcomeSceneDslScene>($"field at {path}.keepOut must be an array");
                        }

                        Result<List<WelcomeSceneDslKeepOut>> parsed = ReadKeepOutArray(ref reader, $"{path}.keepOut");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        keepOut = parsed.Value;
                        break;
                    }

                    case "background":
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                        {
                            return Result.Failure<WelcomeSceneDslScene>($"field at {path}.background must be an array");
                        }

                        Result<List<WelcomeSceneDslElement>> parsed = ReadElementArray(ref reader, $"{path}.background");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        background = parsed.Value;
                        break;
                    }

                    case "elements":
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                        {
                            return Result.Failure<WelcomeSceneDslScene>($"field at {path}.elements must be an array");
                        }

                        Result<List<WelcomeSceneDslElement>> parsed = ReadElementArray(ref reader, $"{path}.elements");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslScene>(parsed.Error);
                        }

                        elements = parsed.Value;
                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslScene>($"unexpected end of scene at {path}");
                }
            }

            if (background is not null)
            {
                Result colors = ValidateElementColors(background, palette, $"{path}.background");
                if (colors.IsFailure)
                {
                    return Result.Failure<WelcomeSceneDslScene>(colors.Error);
                }
            }

            if (elements is not null)
            {
                Result colors = ValidateElementColors(elements, palette, $"{path}.elements");
                if (colors.IsFailure)
                {
                    return Result.Failure<WelcomeSceneDslScene>(colors.Error);
                }
            }

            var tuning = new WelcomeSceneTuning(motionScale, brightness, contrast, tintStrength, tint);
            return Result.Success(new WelcomeSceneDslScene(tuning, reducedMotion, palette, cel, keepOut, background, elements));
        }

        private static bool IsDslOnlySceneField(string name) =>
            name is "reducedMotion" or "palette" or "cel" or "keepOut" or "background" or "elements";

        private Result<WelcomeSceneDslPalette> ReadPalette(ref Utf8JsonReader reader, string path)
        {
            uint? ink = null;
            uint? paper = null;
            uint? accent = null;
            Dictionary<string, uint>? colors = null;

            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslPalette>($"unexpected end of palette at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslPalette>($"expected a palette field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslPalette>($"missing value after '{name}' at {path}");
                }

                switch (name)
                {
                    case "ink":
                    {
                        Result<uint> parsed = ReadLiteralColor(ref reader, $"{path}.ink");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslPalette>(parsed.Error);
                        }

                        ink = parsed.Value;
                        break;
                    }

                    case "paper":
                    {
                        Result<uint> parsed = ReadLiteralColor(ref reader, $"{path}.paper");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslPalette>(parsed.Error);
                        }

                        paper = parsed.Value;
                        break;
                    }

                    case "accent":
                    {
                        Result<uint> parsed = ReadLiteralColor(ref reader, $"{path}.accent");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslPalette>(parsed.Error);
                        }

                        accent = parsed.Value;
                        break;
                    }

                    case "colors":
                    {
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<WelcomeSceneDslPalette>($"field at {path}.colors must be an object");
                        }

                        colors ??= new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
                        if (!reader.Read())
                        {
                            return Result.Failure<WelcomeSceneDslPalette>($"unexpected end of {path}.colors");
                        }

                        while (reader.TokenType != JsonTokenType.EndObject)
                        {
                            if (reader.TokenType != JsonTokenType.PropertyName)
                            {
                                return Result.Failure<WelcomeSceneDslPalette>($"expected a color name at {path}.colors");
                            }

                            string key = (reader.GetString() ?? string.Empty).Trim();
                            if (key.Length == 0)
                            {
                                return Result.Failure<WelcomeSceneDslPalette>($"palette color name is empty at {path}.colors");
                            }

                            if (!reader.Read())
                            {
                                return Result.Failure<WelcomeSceneDslPalette>($"missing color value for '{key}' at {path}.colors");
                            }

                            Result<uint> parsed = ReadLiteralColor(ref reader, $"{path}.colors.{key}");
                            if (parsed.IsFailure)
                            {
                                return Result.Failure<WelcomeSceneDslPalette>(parsed.Error);
                            }

                            colors[key] = parsed.Value;
                            if (!reader.Read())
                            {
                                return Result.Failure<WelcomeSceneDslPalette>($"unexpected end of {path}.colors");
                            }
                        }

                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslPalette>($"unexpected end of palette at {path}");
                }
            }

            return Result.Success(new WelcomeSceneDslPalette(ink, paper, accent, colors));
        }

        private Result<WelcomeSceneDslCel> ReadCel(ref Utf8JsonReader reader, string path)
        {
            WelcomeSceneDslDither dither = WelcomeSceneDslDither.Bayer4;
            float ditherStrength = 0.32f;
            int bands = 6;

            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslCel>($"unexpected end of cel at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslCel>($"expected a cel field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslCel>($"missing value after '{name}' at {path}");
                }

                switch (name)
                {
                    case "dither":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.dither");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslCel>(raw.Error);
                        }

                        string ditherText = raw.Value;
                        if (!TryParseDither(ditherText, out dither))
                        {
                            return Result.Failure<WelcomeSceneDslCel>(
                                $"invalid dither '{ditherText}' at {path}.dither (expected none or bayer4)");
                        }

                        break;
                    }

                    case "ditherStrength":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.ditherStrength", 0f, 1f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslCel>(parsed.Error);
                        }

                        ditherStrength = parsed.Value;
                        break;
                    }

                    case "bands":
                    {
                        Result<int> parsed = ReadInt(ref reader, $"{path}.bands");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslCel>(parsed.Error);
                        }

                        if (parsed.Value < 2 || parsed.Value > MaxBandColors)
                        {
                            return Result.Failure<WelcomeSceneDslCel>(
                                $"field at {path}.bands must be between 2 and {MaxBandColors}");
                        }

                        bands = parsed.Value;
                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslCel>($"unexpected end of cel at {path}");
                }
            }

            return Result.Success(new WelcomeSceneDslCel(dither, ditherStrength, bands));
        }

        private Result<List<WelcomeSceneDslKeepOut>> ReadKeepOutArray(ref Utf8JsonReader reader, string path)
        {
            var list = new List<WelcomeSceneDslKeepOut>();
            if (!reader.Read())
            {
                return Result.Failure<List<WelcomeSceneDslKeepOut>>($"unexpected end of {path}");
            }

            while (reader.TokenType != JsonTokenType.EndArray)
            {
                string itemPath = $"{path}[{list.Count.ToString(CultureInfo.InvariantCulture)}]";
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return Result.Failure<List<WelcomeSceneDslKeepOut>>($"keep-out at {itemPath} must be an object");
                }

                Result<WelcomeSceneDslKeepOut> parsed = ReadKeepOut(ref reader, itemPath);
                if (parsed.IsFailure)
                {
                    return Result.Failure<List<WelcomeSceneDslKeepOut>>(parsed.Error);
                }

                list.Add(parsed.Value);
                if (!reader.Read())
                {
                    return Result.Failure<List<WelcomeSceneDslKeepOut>>($"unexpected end of {path}");
                }
            }

            return Result.Success(list);
        }

        private Result<WelcomeSceneDslKeepOut> ReadKeepOut(ref Utf8JsonReader reader, string path)
        {
            float? x = null;
            float? y = null;
            float? width = null;
            float? height = null;
            WelcomeSceneDslSpace space = WelcomeSceneDslSpace.Normalized;

            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslKeepOut>($"unexpected end of keep-out at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslKeepOut>($"expected a keep-out field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslKeepOut>($"missing value after '{name}' at {path}");
                }

                switch (name)
                {
                    case "x":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.x");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(parsed.Error);
                        }

                        x = parsed.Value;
                        break;
                    }

                    case "y":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.y");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(parsed.Error);
                        }

                        y = parsed.Value;
                        break;
                    }

                    case "width":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.width");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(parsed.Error);
                        }

                        width = parsed.Value;
                        break;
                    }

                    case "height":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.height");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(parsed.Error);
                        }

                        height = parsed.Value;
                        break;
                    }

                    case "space":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.space");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(raw.Error);
                        }

                        string spaceText = raw.Value;
                        if (!TryParseSpace(spaceText, out space))
                        {
                            return Result.Failure<WelcomeSceneDslKeepOut>(
                                $"invalid space '{spaceText}' at {path}.space (expected normalized, pixels or referenceCells)");
                        }

                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslKeepOut>($"unexpected end of keep-out at {path}");
                }
            }

            if (x is null || y is null || width is null || height is null)
            {
                return Result.Failure<WelcomeSceneDslKeepOut>(
                    $"keep-out at {path} requires x, y, width and height");
            }

            string? error = ValidateCoord(x.Value, "x", path, space, mustBePositive: false)
                ?? ValidateCoord(y.Value, "y", path, space, mustBePositive: false)
                ?? ValidateCoord(width.Value, "width", path, space, mustBePositive: true)
                ?? ValidateCoord(height.Value, "height", path, space, mustBePositive: true);
            if (error is not null)
            {
                return Result.Failure<WelcomeSceneDslKeepOut>(error);
            }

            return Result.Success(new WelcomeSceneDslKeepOut(x.Value, y.Value, width.Value, height.Value, space));
        }

        private Result<List<WelcomeSceneDslElement>> ReadElementArray(ref Utf8JsonReader reader, string path)
        {
            var list = new List<WelcomeSceneDslElement>();
            if (!reader.Read())
            {
                return Result.Failure<List<WelcomeSceneDslElement>>($"unexpected end of {path}");
            }

            while (reader.TokenType != JsonTokenType.EndArray)
            {
                string itemPath = $"{path}[{list.Count.ToString(CultureInfo.InvariantCulture)}]";
                if (list.Count >= MaxElementsPerList)
                {
                    return Result.Failure<List<WelcomeSceneDslElement>>(
                        $"too many elements at {path} (maximum {MaxElementsPerList})");
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return Result.Failure<List<WelcomeSceneDslElement>>($"element at {itemPath} must be an object");
                }

                Result<WelcomeSceneDslElement> parsed = ReadElement(ref reader, itemPath);
                if (parsed.IsFailure)
                {
                    return Result.Failure<List<WelcomeSceneDslElement>>(parsed.Error);
                }

                list.Add(parsed.Value);
                if (!reader.Read())
                {
                    return Result.Failure<List<WelcomeSceneDslElement>>($"unexpected end of {path}");
                }
            }

            return Result.Success(list);
        }

        private Result<WelcomeSceneDslElement> ReadElement(ref Utf8JsonReader reader, string path)
        {
            var builder = new ElementBuilder();
            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslElement>($"unexpected end of element at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslElement>($"expected an element field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslElement>($"missing value after '{name}' at {path}");
                }

                switch (name)
                {
                    case "kind":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.kind");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(raw.Error);
                        }

                        string kindText = raw.Value;
                        if (!TryParseKind(kindText, out WelcomeSceneDslElementKind kind))
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"unknown element kind '{kindText}' at {path}.kind (expected rect, ellipse, circle, polygon, polyline, line, stipple or ditherBand)");
                        }

                        builder.Kind = kind;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "id":
                    {
                        Result<string> parsed = ReadStringValue(ref reader, $"{path}.id");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Id = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "space":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.space");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(raw.Error);
                        }

                        string elementSpaceText = raw.Value;
                        if (!TryParseSpace(elementSpaceText, out WelcomeSceneDslSpace space))
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"invalid space '{elementSpaceText}' at {path}.space (expected normalized, pixels or referenceCells)");
                        }

                        builder.Space = space;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "opacity":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.opacity", 0f, 1f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Opacity = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "strokeWidth":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.strokeWidth", 0.25f, 64f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.StrokeWidth = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "cornerRadius":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.cornerRadius", 0f, 64f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.CornerRadius = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "x":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.x");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.X = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "y":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.y");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Y = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "width":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.width");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Width = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "height":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.height");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Height = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "cx":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.cx");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Cx = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "cy":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.cy");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Cy = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "rx":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.rx");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Rx = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "ry":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.ry");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Ry = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "r":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.r");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.R = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "x1":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.x1");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.X = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "y1":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.y1");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Y = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "x2":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.x2");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.X2 = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "y2":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.y2");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Y2 = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "color":
                    {
                        Result<WelcomeSceneDslColor> parsed = ReadColor(ref reader, $"{path}.color");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Color = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "points":
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                        {
                            return Result.Failure<WelcomeSceneDslElement>($"field at {path}.points must be an array");
                        }

                        Result<List<ShapePoint>> parsed = ReadPoints(ref reader, $"{path}.points");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Points = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "density":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.density", 0f, 1f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Density = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "colors":
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                        {
                            return Result.Failure<WelcomeSceneDslElement>($"field at {path}.colors must be an array");
                        }

                        Result<List<WelcomeSceneDslColor>> parsed = ReadColorList(ref reader, $"{path}.colors");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Colors = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "from":
                    {
                        Result<WelcomeSceneDslColor> parsed = ReadColor(ref reader, $"{path}.from");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.From = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "to":
                    {
                        Result<WelcomeSceneDslColor> parsed = ReadColor(ref reader, $"{path}.to");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.To = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "bands":
                    {
                        Result<int> parsed = ReadInt(ref reader, $"{path}.bands");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        if (parsed.Value < 2 || parsed.Value > MaxBandColors)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"field at {path}.bands must be between 2 and {MaxBandColors}");
                        }

                        builder.Bands = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "direction":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.direction");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(raw.Error);
                        }

                        string directionText = raw.Value;
                        if (!TryParseBandDirection(directionText, out WelcomeSceneDslBandDirection direction))
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"invalid direction '{directionText}' at {path}.direction (expected vertical or horizontal)");
                        }

                        builder.Direction = direction;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "dither":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.dither");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(raw.Error);
                        }

                        string elementDitherText = raw.Value;
                        if (!TryParseDither(elementDitherText, out WelcomeSceneDslDither dither))
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"invalid dither '{elementDitherText}' at {path}.dither (expected none or bayer4)");
                        }

                        builder.Dither = dither;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "ditherStrength":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.ditherStrength", 0f, 1f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.DitherStrength = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "motion":
                    {
                        if (reader.TokenType != JsonTokenType.StartObject)
                        {
                            return Result.Failure<WelcomeSceneDslElement>($"field at {path}.motion must be an object");
                        }

                        Result<WelcomeSceneDslMotion> parsed = ReadMotion(ref reader, $"{path}.motion");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.Motion = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "reducedMotion":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.reducedMotion");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(raw.Error);
                        }

                        string elementReducedText = raw.Value;
                        if (!TryParseElementReducedMotion(elementReducedText, out WelcomeSceneDslElementReducedMotion reduced))
                        {
                            return Result.Failure<WelcomeSceneDslElement>(
                                $"invalid reducedMotion '{elementReducedText}' at {path}.reducedMotion (expected inherit, freeze, animate or hide)");
                        }

                        builder.ReducedMotion = reduced;
                        builder.Fields.Add(name);
                        break;
                    }

                    case "clipToKeepOut":
                    {
                        Result<bool> parsed = ReadBool(ref reader, $"{path}.clipToKeepOut");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslElement>(parsed.Error);
                        }

                        builder.ClipToKeepOut = parsed.Value;
                        builder.Fields.Add(name);
                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslElement>($"unexpected end of element at {path}");
                }
            }

            return BuildElement(builder, path);
        }

        private static Result<WelcomeSceneDslElement> BuildElement(ElementBuilder b, string path)
        {
            if (b.Kind is not { } kind)
            {
                return Result.Failure<WelcomeSceneDslElement>($"missing required field 'kind' at {path}");
            }

            string kindName = KindName(kind);
            for (int i = 0; i < b.Fields.Count; i++)
            {
                string field = b.Fields[i];
                if (!IsAllowedField(kind, field))
                {
                    return Result.Failure<WelcomeSceneDslElement>(
                        $"field '{field}' is not valid for kind '{kindName}' at {path}");
                }
            }

            WelcomeSceneDslSpace space = b.Space ?? WelcomeSceneDslSpace.Normalized;
            float opacity = b.Opacity ?? 1f;
            float strokeWidth = b.StrokeWidth ?? 0f;
            WelcomeSceneDslElementReducedMotion reduced =
                b.ReducedMotion ?? WelcomeSceneDslElementReducedMotion.Inherit;
            bool clip = b.ClipToKeepOut ?? true;
            WelcomeSceneDslMotion? motion = b.Motion;

            switch (kind)
            {
                case WelcomeSceneDslElementKind.Rect:
                {
                    Result<float> x = RequireCoord(b.X, "x", path, space, mustBePositive: false);
                    if (x.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(x.Error);
                    }

                    Result<float> y = RequireCoord(b.Y, "y", path, space, mustBePositive: false);
                    if (y.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(y.Error);
                    }

                    Result<float> width = RequireCoord(b.Width, "width", path, space, mustBePositive: true);
                    if (width.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(width.Error);
                    }

                    Result<float> height = RequireCoord(b.Height, "height", path, space, mustBePositive: true);
                    if (height.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(height.Error);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    float radius = b.CornerRadius ?? 0f;
                    if (strokeWidth > 0f && radius > 0f)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"field 'cornerRadius' cannot combine with 'strokeWidth' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity, strokeWidth,
                        X: x.Value, Y: y.Value, Width: width.Value, Height: height.Value,
                        CornerRadius: radius, Motion: motion, ReducedMotion: reduced,
                        ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.Ellipse:
                {
                    Result<float> cx = RequireCoord(b.Cx, "cx", path, space, mustBePositive: false);
                    if (cx.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(cx.Error);
                    }

                    Result<float> cy = RequireCoord(b.Cy, "cy", path, space, mustBePositive: false);
                    if (cy.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(cy.Error);
                    }

                    Result<float> rx = RequireCoord(b.Rx, "rx", path, space, mustBePositive: true);
                    if (rx.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(rx.Error);
                    }

                    Result<float> ry = RequireCoord(b.Ry, "ry", path, space, mustBePositive: true);
                    if (ry.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(ry.Error);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity, strokeWidth,
                        Cx: cx.Value, Cy: cy.Value, Rx: rx.Value, Ry: ry.Value,
                        Motion: motion, ReducedMotion: reduced, ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.Circle:
                {
                    Result<float> cx = RequireCoord(b.Cx, "cx", path, space, mustBePositive: false);
                    if (cx.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(cx.Error);
                    }

                    Result<float> cy = RequireCoord(b.Cy, "cy", path, space, mustBePositive: false);
                    if (cy.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(cy.Error);
                    }

                    Result<float> r = RequireCoord(b.R, "r", path, space, mustBePositive: true);
                    if (r.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(r.Error);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity, strokeWidth,
                        Cx: cx.Value, Cy: cy.Value, R: r.Value,
                        Motion: motion, ReducedMotion: reduced, ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.Polygon:
                case WelcomeSceneDslElementKind.Polyline:
                {
                    int minimum = kind == WelcomeSceneDslElementKind.Polygon ? 3 : 2;
                    if (b.Points is null || b.Points.Count < minimum)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"field 'points' at {path} requires at least {minimum} points");
                    }

                    string? pointError = ValidatePoints(b.Points, path, space);
                    if (pointError is not null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(pointError);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    float stroke = kind == WelcomeSceneDslElementKind.Polyline
                        ? b.StrokeWidth ?? 1f
                        : strokeWidth;
                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity, stroke,
                        Points: b.Points, Motion: motion, ReducedMotion: reduced,
                        ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.Line:
                {
                    Result<float> x1 = RequireCoord(b.X, "x1", path, space, mustBePositive: false);
                    if (x1.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(x1.Error);
                    }

                    Result<float> y1 = RequireCoord(b.Y, "y1", path, space, mustBePositive: false);
                    if (y1.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(y1.Error);
                    }

                    Result<float> x2 = RequireCoord(b.X2, "x2", path, space, mustBePositive: false);
                    if (x2.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(x2.Error);
                    }

                    Result<float> y2 = RequireCoord(b.Y2, "y2", path, space, mustBePositive: false);
                    if (y2.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(y2.Error);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity, b.StrokeWidth ?? 1f,
                        X: x1.Value, Y: y1.Value, X2: x2.Value, Y2: y2.Value,
                        Motion: motion, ReducedMotion: reduced, ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.Stipple:
                {
                    Result<float> x = RequireCoord(b.X, "x", path, space, mustBePositive: false);
                    if (x.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(x.Error);
                    }

                    Result<float> y = RequireCoord(b.Y, "y", path, space, mustBePositive: false);
                    if (y.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(y.Error);
                    }

                    Result<float> width = RequireCoord(b.Width, "width", path, space, mustBePositive: true);
                    if (width.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(width.Error);
                    }

                    Result<float> height = RequireCoord(b.Height, "height", path, space, mustBePositive: true);
                    if (height.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(height.Error);
                    }

                    if (b.Color is null)
                    {
                        return Result.Failure<WelcomeSceneDslElement>($"missing required field 'color' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, b.Color.Value, opacity,
                        X: x.Value, Y: y.Value, Width: width.Value, Height: height.Value,
                        Density: b.Density ?? 0.5f, Motion: motion, ReducedMotion: reduced,
                        ClipToKeepOut: clip, Id: b.Id));
                }

                case WelcomeSceneDslElementKind.DitherBand:
                {
                    Result<float> x = RequireCoord(b.X, "x", path, space, mustBePositive: false);
                    if (x.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(x.Error);
                    }

                    Result<float> y = RequireCoord(b.Y, "y", path, space, mustBePositive: false);
                    if (y.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(y.Error);
                    }

                    Result<float> width = RequireCoord(b.Width, "width", path, space, mustBePositive: true);
                    if (width.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(width.Error);
                    }

                    Result<float> height = RequireCoord(b.Height, "height", path, space, mustBePositive: true);
                    if (height.IsFailure)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(height.Error);
                    }

                    bool hasColors = b.Colors is not null;
                    bool hasFrom = b.From.HasValue;
                    bool hasTo = b.To.HasValue;
                    if (hasFrom != hasTo)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"ditherBand at {path} requires both 'from' and 'to'");
                    }

                    bool usesGradient = hasFrom && hasTo;
                    if (hasColors && usesGradient)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"ditherBand at {path} cannot combine 'colors' with 'from' and 'to'");
                    }

                    if (!hasColors && !usesGradient)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"ditherBand at {path} requires 'colors' or 'from' and 'to'");
                    }

                    if (hasColors && (b.Colors!.Count < 2 || b.Colors.Count > MaxBandColors))
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"field 'colors' at {path} requires between 2 and {MaxBandColors} colors");
                    }

                    if (hasColors && b.Bands.HasValue)
                    {
                        return Result.Failure<WelcomeSceneDslElement>(
                            $"field 'bands' cannot combine with 'colors' at {path}");
                    }

                    return Result.Success(new WelcomeSceneDslElement(
                        kind, space, default, opacity,
                        X: x.Value, Y: y.Value, Width: width.Value, Height: height.Value,
                        Colors: b.Colors,
                        From: b.From ?? default,
                        To: b.To ?? default,
                        UsesGradient: usesGradient,
                        Bands: b.Bands ?? 0,
                        Direction: b.Direction ?? WelcomeSceneDslBandDirection.Vertical,
                        Dither: b.Dither,
                        DitherStrength: b.DitherStrength,
                        Motion: motion, ReducedMotion: reduced, ClipToKeepOut: clip, Id: b.Id));
                }

                default:
                    return Result.Failure<WelcomeSceneDslElement>($"unsupported element kind '{kindName}' at {path}");
            }
        }

        private static bool IsAllowedField(WelcomeSceneDslElementKind kind, string field)
        {
            if (field is "kind" or "id" or "space" or "opacity" or "motion" or "reducedMotion" or "clipToKeepOut")
            {
                return true;
            }

            return kind switch
            {
                WelcomeSceneDslElementKind.Rect =>
                    field is "x" or "y" or "width" or "height" or "color" or "strokeWidth" or "cornerRadius",
                WelcomeSceneDslElementKind.Ellipse =>
                    field is "cx" or "cy" or "rx" or "ry" or "color" or "strokeWidth",
                WelcomeSceneDslElementKind.Circle =>
                    field is "cx" or "cy" or "r" or "color" or "strokeWidth",
                WelcomeSceneDslElementKind.Polygon or WelcomeSceneDslElementKind.Polyline =>
                    field is "points" or "color" or "strokeWidth",
                WelcomeSceneDslElementKind.Line =>
                    field is "x1" or "y1" or "x2" or "y2" or "color" or "strokeWidth",
                WelcomeSceneDslElementKind.Stipple =>
                    field is "x" or "y" or "width" or "height" or "color" or "density",
                WelcomeSceneDslElementKind.DitherBand =>
                    field is "x" or "y" or "width" or "height" or "colors" or "from" or "to"
                        or "bands" or "direction" or "dither" or "ditherStrength",
                _ => false,
            };
        }

        private Result<WelcomeSceneDslMotion> ReadMotion(ref Utf8JsonReader reader, string path)
        {
            WelcomeSceneDslMotionKind? kind = null;
            float amplitudeX = 0f;
            float amplitudeY = 0f;
            float? frequency = null;
            float phase = 0f;
            float? pulseDepth = null;

            if (!reader.Read())
            {
                return Result.Failure<WelcomeSceneDslMotion>($"unexpected end of motion at {path}");
            }

            while (reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result.Failure<WelcomeSceneDslMotion>($"expected a motion field name at {path}");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslMotion>($"missing value after '{name}' at {path}");
                }

                switch (name)
                {
                    case "kind":
                    {
                        Result<string> raw = ReadStringValue(ref reader, $"{path}.kind");
                        if (raw.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(raw.Error);
                        }

                        string motionKindText = raw.Value;
                        if (!TryParseMotionKind(motionKindText, out WelcomeSceneDslMotionKind parsed))
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(
                                $"unknown motion kind '{motionKindText}' at {path}.kind (expected none, drift or pulse)");
                        }

                        kind = parsed;
                        break;
                    }

                    case "amplitudeX":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.amplitudeX");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(parsed.Error);
                        }

                        if (parsed.Value < 0f)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(
                                $"field at {path}.amplitudeX must be >= 0");
                        }

                        amplitudeX = parsed.Value;
                        break;
                    }

                    case "amplitudeY":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.amplitudeY");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(parsed.Error);
                        }

                        if (parsed.Value < 0f)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(
                                $"field at {path}.amplitudeY must be >= 0");
                        }

                        amplitudeY = parsed.Value;
                        break;
                    }

                    case "frequencyHz":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.frequencyHz");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(parsed.Error);
                        }

                        if (parsed.Value <= 0f)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(
                                $"field at {path}.frequencyHz must be > 0");
                        }

                        frequency = parsed.Value;
                        break;
                    }

                    case "phase":
                    {
                        Result<float> parsed = ReadFiniteFloat(ref reader, $"{path}.phase");
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(parsed.Error);
                        }

                        phase = parsed.Value;
                        break;
                    }

                    case "pulseDepth":
                    {
                        Result<float> parsed = ReadBoundedFloat(ref reader, $"{path}.pulseDepth", 0f, 1f);
                        if (parsed.IsFailure)
                        {
                            return Result.Failure<WelcomeSceneDslMotion>(parsed.Error);
                        }

                        pulseDepth = parsed.Value;
                        break;
                    }

                    default:
                        RecordUnknown(name, path);
                        SkipValue(ref reader);
                        break;
                }

                if (!reader.Read())
                {
                    return Result.Failure<WelcomeSceneDslMotion>($"unexpected end of motion at {path}");
                }
            }

            if (kind is null)
            {
                return Result.Failure<WelcomeSceneDslMotion>($"motion at {path} requires 'kind'");
            }

            if (kind == WelcomeSceneDslMotionKind.None)
            {
                return Result.Success(WelcomeSceneDslMotion.None);
            }

            if (frequency is null)
            {
                return Result.Failure<WelcomeSceneDslMotion>($"motion at {path} requires 'frequencyHz'");
            }

            if (kind == WelcomeSceneDslMotionKind.Drift && amplitudeX <= 0f && amplitudeY <= 0f)
            {
                return Result.Failure<WelcomeSceneDslMotion>(
                    $"drift motion at {path} requires amplitudeX or amplitudeY > 0");
            }

            float pulse = pulseDepth ?? (kind == WelcomeSceneDslMotionKind.Pulse ? 0.25f : 0f);
            if (kind == WelcomeSceneDslMotionKind.Pulse && pulse <= 0f)
            {
                return Result.Failure<WelcomeSceneDslMotion>(
                    $"pulse motion at {path} requires pulseDepth > 0");
            }

            return Result.Success(new WelcomeSceneDslMotion(kind.Value, amplitudeX, amplitudeY, frequency.Value, phase, pulse));
        }

        private Result<List<ShapePoint>> ReadPoints(ref Utf8JsonReader reader, string path)
        {
            var points = new List<ShapePoint>();
            if (!reader.Read())
            {
                return Result.Failure<List<ShapePoint>>($"unexpected end of {path}");
            }

            while (reader.TokenType != JsonTokenType.EndArray)
            {
                string pointPath = $"{path}[{points.Count.ToString(CultureInfo.InvariantCulture)}]";
                if (points.Count >= MaxPointsPerElement)
                {
                    return Result.Failure<List<ShapePoint>>(
                        $"too many points at {path} (maximum {MaxPointsPerElement})");
                }

                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    return Result.Failure<List<ShapePoint>>($"point at {pointPath} must be an array [x, y]");
                }

                if (!reader.Read())
                {
                    return Result.Failure<List<ShapePoint>>($"unexpected end of point at {pointPath}");
                }

                Result<float> x = ReadFiniteFloat(ref reader, $"{pointPath}[0]");
                if (x.IsFailure)
                {
                    return Result.Failure<List<ShapePoint>>(x.Error);
                }

                if (!reader.Read())
                {
                    return Result.Failure<List<ShapePoint>>($"unexpected end of point at {pointPath}");
                }

                Result<float> y = ReadFiniteFloat(ref reader, $"{pointPath}[1]");
                if (y.IsFailure)
                {
                    return Result.Failure<List<ShapePoint>>(y.Error);
                }

                if (!reader.Read())
                {
                    return Result.Failure<List<ShapePoint>>($"unexpected end of point at {pointPath}");
                }

                if (reader.TokenType != JsonTokenType.EndArray)
                {
                    return Result.Failure<List<ShapePoint>>($"point at {pointPath} must contain exactly two numbers");
                }

                points.Add(new ShapePoint(x.Value, y.Value));
                if (!reader.Read())
                {
                    return Result.Failure<List<ShapePoint>>($"unexpected end of {path}");
                }
            }

            return Result.Success(points);
        }

        private Result<List<WelcomeSceneDslColor>> ReadColorList(ref Utf8JsonReader reader, string path)
        {
            var colors = new List<WelcomeSceneDslColor>();
            if (!reader.Read())
            {
                return Result.Failure<List<WelcomeSceneDslColor>>($"unexpected end of {path}");
            }

            while (reader.TokenType != JsonTokenType.EndArray)
            {
                if (colors.Count >= MaxBandColors)
                {
                    return Result.Failure<List<WelcomeSceneDslColor>>(
                        $"too many colors at {path} (maximum {MaxBandColors})");
                }

                Result<WelcomeSceneDslColor> parsed = ReadColor(
                    ref reader,
                    $"{path}[{colors.Count.ToString(CultureInfo.InvariantCulture)}]");
                if (parsed.IsFailure)
                {
                    return Result.Failure<List<WelcomeSceneDslColor>>(parsed.Error);
                }

                colors.Add(parsed.Value);
                if (!reader.Read())
                {
                    return Result.Failure<List<WelcomeSceneDslColor>>($"unexpected end of {path}");
                }
            }

            return Result.Success(colors);
        }

        private static Result ValidateElementColors(
            IReadOnlyList<WelcomeSceneDslElement> elements,
            WelcomeSceneDslPalette? palette,
            string path)
        {
            for (int i = 0; i < elements.Count; i++)
            {
                WelcomeSceneDslElement element = elements[i];
                string elementPath = $"{path}[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (element.Kind != WelcomeSceneDslElementKind.DitherBand)
                {
                    string? colorError = ValidateColorToken(element.Color, palette, elementPath + ".color");
                    if (colorError is not null)
                    {
                        return Result.Failure(colorError);
                    }
                }

                if (element.Colors is { } colors)
                {
                    for (int j = 0; j < colors.Count; j++)
                    {
                        string? colorError = ValidateColorToken(
                            colors[j],
                            palette,
                            $"{elementPath}.colors[{j.ToString(CultureInfo.InvariantCulture)}]");
                        if (colorError is not null)
                        {
                            return Result.Failure(colorError);
                        }
                    }
                }

                if (element.UsesGradient)
                {
                    string? fromError = ValidateColorToken(element.From, palette, elementPath + ".from");
                    if (fromError is not null)
                    {
                        return Result.Failure(fromError);
                    }

                    string? toError = ValidateColorToken(element.To, palette, elementPath + ".to");
                    if (toError is not null)
                    {
                        return Result.Failure(toError);
                    }
                }
            }

            return Result.Success();
        }

        private static string? ValidateColorToken(
            in WelcomeSceneDslColor color,
            WelcomeSceneDslPalette? palette,
            string path)
        {
            if (!color.IsPaletteReference)
            {
                return null;
            }

            string token = color.PaletteToken ?? string.Empty;
            if (token.Equals("ink", StringComparison.OrdinalIgnoreCase)
                || token.Equals("paper", StringComparison.OrdinalIgnoreCase)
                || token.Equals("accent", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (palette?.Colors is { } colors && colors.ContainsKey(token))
            {
                return null;
            }

            return $"unknown palette color '${token}' at {path}";
        }

        private static string? ValidatePoints(IReadOnlyList<ShapePoint> points, string path, WelcomeSceneDslSpace space)
        {
            for (int i = 0; i < points.Count; i++)
            {
                string pointPath = $"{path}.points[{i.ToString(CultureInfo.InvariantCulture)}]";
                string? xError = ValidateCoord(points[i].X, "x", pointPath, space, mustBePositive: false);
                if (xError is not null)
                {
                    return xError;
                }

                string? yError = ValidateCoord(points[i].Y, "y", pointPath, space, mustBePositive: false);
                if (yError is not null)
                {
                    return yError;
                }
            }

            return null;
        }

        private static Result<float> RequireCoord(
            float? value,
            string field,
            string path,
            WelcomeSceneDslSpace space,
            bool mustBePositive)
        {
            if (value is null)
            {
                return Result.Failure<float>($"missing required field '{field}' at {path}");
            }

            string? error = ValidateCoord(value.Value, field, path, space, mustBePositive);
            return error is null
                ? Result.Success(value.Value)
                : Result.Failure<float>(error);
        }

        private static string? ValidateCoord(
            float value,
            string field,
            string path,
            WelcomeSceneDslSpace space,
            bool mustBePositive)
        {
            if (!float.IsFinite(value))
            {
                return $"field '{field}' must be finite at {path}";
            }

            if (mustBePositive ? value <= 0f : value < 0f)
            {
                return $"field '{field}' must be {(mustBePositive ? "> 0" : ">= 0")} at {path}";
            }

            if (space == WelcomeSceneDslSpace.Normalized && value > 1f)
            {
                return $"field '{field}' must be between 0 and 1 for normalized space at {path}";
            }

            return null;
        }

        private void RecordUnknown(string field, string path) => _unknown.Add((field, path));

        private static Result<string> ReadStringValue(ref Utf8JsonReader reader, string path)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                return Result.Failure<string>($"field at {path} must be a string");
            }

            return Result.Success(reader.GetString() ?? string.Empty);
        }

        private static Result<bool> ReadBool(ref Utf8JsonReader reader, string path)
        {
            if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
            {
                return Result.Failure<bool>($"field at {path} must be a boolean");
            }

            return Result.Success(reader.GetBoolean());
        }

        private static Result<int> ReadInt(ref Utf8JsonReader reader, string path)
        {
            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int value))
            {
                return Result.Failure<int>($"field at {path} must be an integer");
            }

            return Result.Success(value);
        }

        private static Result<float> ReadFiniteFloat(ref Utf8JsonReader reader, string path)
        {
            if (!TryGetFiniteFloat(ref reader, out float value))
            {
                return Result.Failure<float>($"field at {path} must be a finite number");
            }

            return Result.Success(value);
        }

        private static Result<float> ReadBoundedFloat(ref Utf8JsonReader reader, string path, float min, float max)
        {
            Result<float> parsed = ReadFiniteFloat(ref reader, path);
            if (parsed.IsFailure)
            {
                return parsed;
            }

            if (parsed.Value < min || parsed.Value > max)
            {
                return Result.Failure<float>(
                    $"field at {path} must be between {min.ToString("0.###", CultureInfo.InvariantCulture)} and {max.ToString("0.###", CultureInfo.InvariantCulture)}");
            }

            return parsed;
        }

        private static Result<float> ReadTuningFloat(
            ref Utf8JsonReader reader,
            string path,
            float min,
            float max,
            bool legacy)
        {
            float value;
            if (reader.TokenType == JsonTokenType.Number)
            {
                if (!TryGetFiniteFloat(ref reader, out value))
                {
                    return Result.Failure<float>($"field at {path} must be a finite number");
                }
            }
            else if (legacy && reader.TokenType == JsonTokenType.String)
            {
                string raw = reader.GetString() ?? string.Empty;
                if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    || !float.IsFinite(value))
                {
                    return Result.Failure<float>($"field at {path} must be a finite number");
                }
            }
            else
            {
                return Result.Failure<float>($"field at {path} must be a number");
            }

            if (legacy)
            {
                return Result.Success(Math.Clamp(value, min, max));
            }

            if (value < min || value > max)
            {
                return Result.Failure<float>(
                    $"field at {path} must be between {min.ToString("0.###", CultureInfo.InvariantCulture)} and {max.ToString("0.###", CultureInfo.InvariantCulture)}");
            }

            return Result.Success(value);
        }

        private static bool TryGetFiniteFloat(ref Utf8JsonReader reader, out float value)
        {
            value = 0f;
            if (reader.TokenType != JsonTokenType.Number)
            {
                return false;
            }

            double parsed = reader.GetDouble();
            if (!double.IsFinite(parsed))
            {
                return false;
            }

            float narrowed = (float)parsed;
            if (!float.IsFinite(narrowed))
            {
                return false;
            }

            value = narrowed;
            return true;
        }

        private static Result<uint> ReadLiteralColor(ref Utf8JsonReader reader, string path)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                return Result.Failure<uint>($"field at {path} must be a color string");
            }

            string raw = reader.GetString() ?? string.Empty;
            if (raw.TrimStart().StartsWith('$'))
            {
                return Result.Failure<uint>($"field at {path} must be a literal color, palette tokens cannot chain");
            }

            if (!TryParseColorHex(raw, out uint color))
            {
                return Result.Failure<uint>(
                    $"invalid color '{raw}' at {path} (expected #RGB, #RRGGBB or #AARRGGBB)");
            }

            return Result.Success(color);
        }

        private static Result<WelcomeSceneDslColor> ReadColor(ref Utf8JsonReader reader, string path)
        {
            Result<string> raw = ReadStringValue(ref reader, path);
            if (raw.IsFailure)
            {
                return Result.Failure<WelcomeSceneDslColor>(raw.Error);
            }

            string value = raw.Value.Trim();
            if (value.StartsWith('$'))
            {
                string token = value[1..].Trim();
                if (token.Length == 0)
                {
                    return Result.Failure<WelcomeSceneDslColor>($"empty palette token at {path}");
                }

                return Result.Success(WelcomeSceneDslColor.FromToken(token));
            }

            if (!TryParseColorHex(value, out uint color))
            {
                return Result.Failure<WelcomeSceneDslColor>(
                    $"invalid color '{value}' at {path} (expected #RGB, #RRGGBB, #AARRGGBB or $token)");
            }

            return Result.Success(WelcomeSceneDslColor.FromArgb(color));
        }

        private static bool TryParseColorHex(string raw, out uint argb)
        {
            argb = 0u;
            string value = raw.Trim();
            if (value.StartsWith('#'))
            {
                value = value[1..];
            }

            if (value.Length == 3)
            {
                if (!TryNibble(value[0], out int r)
                    || !TryNibble(value[1], out int g)
                    || !TryNibble(value[2], out int b))
                {
                    return false;
                }

                argb = 0xFF000000u
                    | ((uint)((r << 4) | r) << 16)
                    | ((uint)((g << 4) | g) << 8)
                    | (uint)((b << 4) | b);
                return true;
            }

            if (value.Length is 6 or 8
                && uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed))
            {
                argb = value.Length == 6 ? 0xFF000000u | parsed : parsed;
                return true;
            }

            return false;
        }

        private static bool TryNibble(char value, out int nibble)
        {
            if (value is >= '0' and <= '9')
            {
                nibble = value - '0';
                return true;
            }

            if (value is >= 'a' and <= 'f')
            {
                nibble = value - 'a' + 10;
                return true;
            }

            if (value is >= 'A' and <= 'F')
            {
                nibble = value - 'A' + 10;
                return true;
            }

            nibble = 0;
            return false;
        }

        private static bool TryParseKind(string raw, out WelcomeSceneDslElementKind kind)
        {
            if (raw.Equals("rect", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Rect;
                return true;
            }

            if (raw.Equals("ellipse", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Ellipse;
                return true;
            }

            if (raw.Equals("circle", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Circle;
                return true;
            }

            if (raw.Equals("polygon", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Polygon;
                return true;
            }

            if (raw.Equals("polyline", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Polyline;
                return true;
            }

            if (raw.Equals("line", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Line;
                return true;
            }

            if (raw.Equals("stipple", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.Stipple;
                return true;
            }

            if (raw.Equals("ditherBand", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslElementKind.DitherBand;
                return true;
            }

            kind = default;
            return false;
        }

        private static string KindName(WelcomeSceneDslElementKind kind) => kind switch
        {
            WelcomeSceneDslElementKind.Rect => "rect",
            WelcomeSceneDslElementKind.Ellipse => "ellipse",
            WelcomeSceneDslElementKind.Circle => "circle",
            WelcomeSceneDslElementKind.Polygon => "polygon",
            WelcomeSceneDslElementKind.Polyline => "polyline",
            WelcomeSceneDslElementKind.Line => "line",
            WelcomeSceneDslElementKind.Stipple => "stipple",
            WelcomeSceneDslElementKind.DitherBand => "ditherBand",
            _ => kind.ToString(),
        };

        private static bool TryParseSpace(string raw, out WelcomeSceneDslSpace space)
        {
            if (raw.Equals("normalized", StringComparison.OrdinalIgnoreCase))
            {
                space = WelcomeSceneDslSpace.Normalized;
                return true;
            }

            if (raw.Equals("pixels", StringComparison.OrdinalIgnoreCase))
            {
                space = WelcomeSceneDslSpace.Pixels;
                return true;
            }

            if (raw.Equals("referenceCells", StringComparison.OrdinalIgnoreCase))
            {
                space = WelcomeSceneDslSpace.ReferenceCells;
                return true;
            }

            space = default;
            return false;
        }

        private static bool TryParseDither(string raw, out WelcomeSceneDslDither dither)
        {
            if (raw.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                dither = WelcomeSceneDslDither.None;
                return true;
            }

            if (raw.Equals("bayer4", StringComparison.OrdinalIgnoreCase))
            {
                dither = WelcomeSceneDslDither.Bayer4;
                return true;
            }

            dither = default;
            return false;
        }

        private static bool TryParseBandDirection(string raw, out WelcomeSceneDslBandDirection direction)
        {
            if (raw.Equals("vertical", StringComparison.OrdinalIgnoreCase))
            {
                direction = WelcomeSceneDslBandDirection.Vertical;
                return true;
            }

            if (raw.Equals("horizontal", StringComparison.OrdinalIgnoreCase))
            {
                direction = WelcomeSceneDslBandDirection.Horizontal;
                return true;
            }

            direction = default;
            return false;
        }

        private static bool TryParseSceneReducedMotion(string raw, out WelcomeSceneDslReducedMotion reduced)
        {
            if (raw.Equals("freeze", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslReducedMotion.Freeze;
                return true;
            }

            if (raw.Equals("animate", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslReducedMotion.Animate;
                return true;
            }

            reduced = default;
            return false;
        }

        private static bool TryParseElementReducedMotion(string raw, out WelcomeSceneDslElementReducedMotion reduced)
        {
            if (raw.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslElementReducedMotion.Inherit;
                return true;
            }

            if (raw.Equals("freeze", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslElementReducedMotion.Freeze;
                return true;
            }

            if (raw.Equals("animate", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslElementReducedMotion.Animate;
                return true;
            }

            if (raw.Equals("hide", StringComparison.OrdinalIgnoreCase))
            {
                reduced = WelcomeSceneDslElementReducedMotion.Hide;
                return true;
            }

            reduced = default;
            return false;
        }

        private static bool TryParseMotionKind(string raw, out WelcomeSceneDslMotionKind kind)
        {
            if (raw.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslMotionKind.None;
                return true;
            }

            if (raw.Equals("drift", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslMotionKind.Drift;
                return true;
            }

            if (raw.Equals("pulse", StringComparison.OrdinalIgnoreCase))
            {
                kind = WelcomeSceneDslMotionKind.Pulse;
                return true;
            }

            kind = default;
            return false;
        }

        private sealed class ElementBuilder
        {
            public WelcomeSceneDslElementKind? Kind;
            public WelcomeSceneDslSpace? Space;
            public float? Opacity;
            public float? StrokeWidth;
            public float? CornerRadius;
            public float? X;
            public float? Y;
            public float? Width;
            public float? Height;
            public float? Cx;
            public float? Cy;
            public float? Rx;
            public float? Ry;
            public float? R;
            public float? X2;
            public float? Y2;
            public WelcomeSceneDslColor? Color;
            public List<ShapePoint>? Points;
            public float? Density;
            public List<WelcomeSceneDslColor>? Colors;
            public WelcomeSceneDslColor? From;
            public WelcomeSceneDslColor? To;
            public int? Bands;
            public WelcomeSceneDslBandDirection? Direction;
            public WelcomeSceneDslDither? Dither;
            public float? DitherStrength;
            public WelcomeSceneDslMotion? Motion;
            public WelcomeSceneDslElementReducedMotion? ReducedMotion;
            public bool? ClipToKeepOut;
            public string? Id;
            public readonly List<string> Fields = [];
        }
    }

    private static void SkipValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            int depth = 1;
            while (depth > 0)
            {
                if (!reader.Read())
                {
                    return;
                }

                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    depth++;
                }
                else if (reader.TokenType == JsonTokenType.EndObject)
                {
                    depth--;
                }
            }
        }
        else if (reader.TokenType == JsonTokenType.StartArray)
        {
            int depth = 1;
            while (depth > 0)
            {
                if (!reader.Read())
                {
                    return;
                }

                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    depth++;
                }
                else if (reader.TokenType == JsonTokenType.EndArray)
                {
                    depth--;
                }
            }
        }
    }
}
