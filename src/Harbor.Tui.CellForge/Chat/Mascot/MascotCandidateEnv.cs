using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Mascot;

/// <summary>
/// Env-resolved built-in candidate — read once per process, never per frame.
/// <c>HARBOR_MASCOT_CANDIDATE</c> selects <c>seal</c> (default), <c>portopus</c>
/// or <c>beacon</c>; unknown values fall back to Harbor Seal.
/// </summary>
public static class MascotCandidateEnv
{
    /// <summary>Resolved once at type init; render paths only read this field.</summary>
    public static readonly MascotCandidateId Value = MascotEnvironment.ResolveCandidate();

    private static MascotCandidateId? _overrideForTests;

    /// <summary>Render-path view: the test override when set, else the env value.</summary>
    public static MascotCandidateId Current => _overrideForTests ?? Value;

    /// <summary>Parses a candidate wire name with the seal default.</summary>
    public static MascotCandidateId Parse(string? raw) => MascotCandidates.Parse(raw);

    /// <summary>Pins the candidate for deterministic tests; null restores the env value.</summary>
    internal static void SetOverrideForTests(MascotCandidateId? candidate) => _overrideForTests = candidate;
}
