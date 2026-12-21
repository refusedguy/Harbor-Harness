namespace Harbor.Evals.Validation;

internal sealed record ValidationFinding(string Scope, string Path, string Code, string Message);

internal sealed class ValidationReport
{
    private readonly List<ValidationFinding> _findings = [];

    public IReadOnlyList<ValidationFinding> Findings => _findings;

    public bool IsValid => _findings.Count == 0;

    public void Add(string scope, string path, string code, string message) =>
        _findings.Add(new ValidationFinding(scope, path, code, message));

    public IReadOnlyList<ValidationFinding> Ordered() => _findings
        .OrderBy(f => f.Scope, StringComparer.Ordinal)
        .ThenBy(f => f.Path, StringComparer.Ordinal)
        .ThenBy(f => f.Code, StringComparer.Ordinal)
        .ThenBy(f => f.Message, StringComparer.Ordinal)
        .ToList();

    public IReadOnlyList<string> FormatLines() => Ordered()
        .Select(f => $"{f.Scope}: {f.Path}: {f.Code}: {f.Message}")
        .ToList();
}
