namespace Harbor.Evals;

/// <summary>Redacts known secret values from text written to attempt artifacts.</summary>
internal sealed class SecretRedactor
{
    public const string Replacement = "[REDACTED]";

    private readonly string[] _secrets;

    private SecretRedactor(string[] secrets)
    {
        _secrets = secrets
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length >= 8)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();
    }

    public static SecretRedactor Empty { get; } = new SecretRedactor([]);

    public static SecretRedactor FromEnvironment() => new(EnvironmentSecretValues());

    public static string[] EnvironmentSecretValues()
    {
        var secrets = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value
                && key.EndsWith("_API_KEY", StringComparison.Ordinal))
                secrets.Add(value);
        }

        return secrets.OrderBy(value => value, StringComparer.Ordinal).ToArray();
    }

    public static SecretRedactor FromValues(IEnumerable<string> values) => new(values.ToArray());

    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text) || _secrets.Length == 0)
            return text ?? string.Empty;
        string result = text;
        foreach (string secret in _secrets)
            result = result.Replace(secret, Replacement, StringComparison.Ordinal);
        return result;
    }
}
