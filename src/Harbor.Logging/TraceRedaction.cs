using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Harbor.Logging;

/// <summary>Redaction and length caps for tool arguments and verbose tags.</summary>
internal static class TraceRedaction
{
    internal const int MaxValueLength = 512;
    internal const int MaxArgsLength = 2048;
    internal const string Redacted = "[redacted]";
    private const string TruncatedSuffix = "...(truncated)";

    private static readonly string[] SensitiveKeyMarkers =
    [
        "apikey", "password", "passwd", "passphrase", "secret", "accesstoken",
        "refreshtoken", "idtoken", "authtoken", "authorization", "credential",
        "privatekey", "sessionkey", "cookie", "bearer",
    ];

    private static readonly string[] SensitiveLastSegments =
    [
        "token", "secret", "password", "passwd", "passphrase", "credential",
        "credentials", "authorization", "cookie",
    ];

    private static readonly string[] SecretPrefixes =
    [
        "sk-", "sk_", "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_",
        "glpat-", "xoxb-", "xoxp-", "AKIA", "ASIA", "AIza", "eyJ", "hf_",
        "npm_", "pypi-", "klo_", "r8_", "rsk_", "SG.", "Bearer ", "Basic ",
        "-----BEGIN",
    ];

    private static readonly string[] SecretAssignments =
    [
        "api_key=", "api-key=", "apikey=", "password=", "passwd=", "secret=",
        "token=", "access_token=", "refresh_token=", "authorization:", "bearer ",
    ];

    internal static string FormatArgs(object? raw)
    {
        try
        {
            if (raw is JsonElement element)
            {
                var buffer = new ArrayBufferWriter<byte>(256);
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    WriteElement(writer, element);
                    writer.Flush();
                }

                return Cap(Encoding.UTF8.GetString(buffer.WrittenSpan), MaxArgsLength);
            }

            return RedactValue("args", raw) ?? Redacted;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return Redacted;
        }
    }

    internal static string? RedactValue(string key, object? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (IsSensitiveKey(key))
        {
            return Redacted;
        }

        return value switch
        {
            string text => RedactString(text),
            JsonElement element => FormatArgs(element),
            bool flag => flag ? "true" : "false",
            int number => number.ToString(CultureInfo.InvariantCulture),
            long number => number.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            float number => number.ToString("R", CultureInfo.InvariantCulture),
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            DateTime timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
            Enum enumeration => enumeration.ToString(),
            _ => Redacted,
        };
    }

    internal static string Cap(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return maxLength <= TruncatedSuffix.Length
            ? text[..maxLength]
            : text[..(maxLength - TruncatedSuffix.Length)] + TruncatedSuffix;
    }

    internal static bool IsSensitiveKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        var flattened = new StringBuilder(key.Length);
        foreach (char c in key)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                flattened.Append(char.ToLowerInvariant(c));
            }
        }

        string flat = flattened.ToString();
        foreach (string marker in SensitiveKeyMarkers)
        {
            if (flat.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        int start = key.Length;
        for (int i = key.Length - 1; i >= 0; i--)
        {
            if (key[i] is '.' or '-' or '_')
            {
                start = i + 1;
                break;
            }
        }

        string last = key[start..].ToLowerInvariant();
        return SensitiveLastSegments.Contains(last, StringComparer.Ordinal);
    }

    private static string RedactString(string text) =>
        LooksLikeSecret(text) ? Redacted : Cap(text, MaxValueLength);

    private static bool LooksLikeSecret(string text)
    {
        string trimmed = text.TrimStart();
        foreach (string prefix in SecretPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string assignment in SecretAssignments)
        {
            if (trimmed.Contains(assignment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (IsSensitiveKey(property.Name))
                    {
                        writer.WriteStringValue(Redacted);
                    }
                    else
                    {
                        WriteElement(writer, property.Value);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteElement(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(RedactString(element.GetString() ?? string.Empty));
                break;
            case JsonValueKind.Number:
                element.WriteTo(writer);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }
}
