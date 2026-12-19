// MethodWindowScan.cs — the one method-window scanner shared by the four
// MethodWindow rules (BackgroundTaskSyncResultRule 40, ToolDispatcherSyncResultRule
// 30/40, OpenAiCompatiblePumpObserveRule 130, OnboardingFireAndForgetRule 60).
//
// The window size is a VERDICT PARAMETER, not a default: every call site passes
// its explicit literal so a refactor cannot silently move a rule's reach. The
// simple `//`-comment strip here is deliberately not the string-aware
// DiagnosticsClassificationRule stripper, which stays separate.

namespace Harbor.Architecture.Tests;

internal static class MethodWindowScan
{
    internal static string[] MethodWindow(string[] lines, int start, int maxLines)
    {
        int end = Math.Min(lines.Length, start + maxLines);
        var window = new string[end - start];
        Array.Copy(lines, start, window, 0, end - start);
        return window;
    }

    internal static string StripLineComment(string line)
    {
        int at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }

    internal static List<int> FindSyncResultLines(string[] lines, int start, int maxLines)
    {
        var offenders = new List<int>();
        string[] window = MethodWindow(lines, start, maxLines);
        for (int k = 0; k < window.Length; k++)
        {
            string code = StripLineComment(window[k]);
            if (code.Contains(".Result", StringComparison.Ordinal))
            {
                offenders.Add(start + k + 1);
            }
        }

        return offenders;
    }
}
