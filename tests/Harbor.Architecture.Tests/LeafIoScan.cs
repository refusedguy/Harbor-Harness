// LeafIoScan.cs — the one leaf-IO parser shared by the three
// *TakesNoIoRules files (#534, #535, #536).
//
// CONTRACT
// --------
// These rules grade through `SourceCommentStripper.StripAll` over
// CRLF-normalised lines, reporting one hit per matching line. That is the
// masking lexer, NOT the shared `SourceScan.StripComments` / snapshot Blanker
// (which preserve/wipe string literals differently), so the helper stays on
// the stripper and is only ever called from `ScanRule.CustomParse`.
//
// Each caller keeps its own `ScanRule` data block, regex, sub-id, planted
// controls and discovery floor. The helper removes the duplicated line loop
// only; it does not move a verdict.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

internal static class LeafIoScan
{
    internal static IEnumerable<ScanHit> Parse(
        string displayPath,
        string rawSource,
        Regex pattern,
        string subId)
    {
        string[] lines = SourceCommentStripper.StripAll(
            rawSource.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'));
        for (int i = 0; i < lines.Length; i++)
        {
            if (pattern.IsMatch(lines[i]))
            {
                yield return new ScanHit(subId, displayPath, i + 1, lines[i].Trim());
            }
        }
    }
}
