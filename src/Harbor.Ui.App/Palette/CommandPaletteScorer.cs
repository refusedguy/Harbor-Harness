namespace Harbor.Ui.App.Palette;

/// <summary>
///     BCL-only fuzzy scorer for the app-owned command palette. Same scoring
///     rules as the renderer's <c>FuzzyMatcher</c> (word boundaries, consecutive
///     hits, substring/exact boosts, length penalty); no cache so the reducer
///     stays pure.
/// </summary>
internal static class CommandPaletteScorer
{
    private const double SubstringBoost = 1.5;
    private const double ExactBoost = 2.0;
    private const int FirstLetterBonus = 8;
    private const int GroupBonusScale = 4;

    internal static int? Score(string query, string candidate)
    {
        if (string.IsNullOrEmpty(query))
        {
            return 0;
        }

        if (string.IsNullOrEmpty(candidate) || query.Length > candidate.Length)
        {
            return null;
        }

        int sub = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return sub >= 0
            ? ScoreSubstring(query, candidate, sub)
            : ScoreGreedy(query, candidate);
    }

    internal static IReadOnlyList<T> Filter<T>(string query, IReadOnlyList<T> candidates, Func<T, string> textOf)
    {
        ArgumentNullException.ThrowIfNull(textOf);
        if (query.Length == 0)
        {
            return candidates;
        }

        var ranked = new List<(T Item, int Score)>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            T candidate = candidates[i];
            int? score = Score(query, textOf(candidate));
            if (score.HasValue)
            {
                ranked.Add((candidate, score.Value - i));
            }
        }

        ranked.Sort(static (left, right) => right.Score.CompareTo(left.Score));
        var result = new List<T>(ranked.Count);
        for (int i = 0; i < ranked.Count; i++)
        {
            result.Add(ranked[i].Item);
        }

        return result;
    }

    private static int ScoreSubstring(string query, string candidate, int start)
    {
        int score = 0;
        int firstLetters = 0;
        for (int k = 0; k < query.Length; k++)
        {
            int ci = start + k;
            if (k == 0 || IsWordStart(candidate, ci))
            {
                score += 16;
            }

            if (IsWordStart(candidate, ci))
            {
                firstLetters++;
            }

            if (k > 0)
            {
                score += 12;
            }

            score -= ci;
        }

        score = Finish(score, query.Length, firstLetters, groups: 1, candidate.Length - query.Length);
        double boost = query.Length == candidate.Length ? ExactBoost : SubstringBoost;
        return (int)Math.Round(score * boost, MidpointRounding.AwayFromZero);
    }

    private static int? ScoreGreedy(string query, string candidate)
    {
        int score = 0;
        int qi = 0;
        int prevMatch = -2;
        int matched = 0;
        int firstLetters = 0;
        int groups = 0;
        bool firstSegment = true;

        for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            char cc = candidate[ci];
            char qc = query[qi];
            if (char.ToLowerInvariant(cc) != char.ToLowerInvariant(qc))
            {
                continue;
            }

            bool boundary = prevMatch < 0 && firstSegment || IsWordStart(candidate, ci);
            if (boundary)
            {
                score += 16;
            }

            if (IsWordStart(candidate, ci))
            {
                firstLetters++;
            }

            if (prevMatch == ci - 1)
            {
                score += 12;
            }

            // Group count (textual): a new run starts on every non-adjacent hit.
            if (!(prevMatch == ci - 1 && groups > 0))
            {
                groups++;
            }

            if (prevMatch < 0)
            {
                firstSegment = false;
            }

            score -= ci;
            prevMatch = ci;
            qi++;
            matched++;
        }

        if (matched < query.Length)
        {
            return null;
        }

        return Finish(score, matched, firstLetters, groups, candidate.Length - query.Length);
    }

    private static int Finish(int score, int matched, int firstLetters, int groups, int lengthDelta)
    {
        score -= lengthDelta / 4;
        score += firstLetters * FirstLetterBonus;
        double normalized = (matched - (groups - 1)) / (double)matched;
        score += (int)Math.Round(matched * normalized * normalized * GroupBonusScale, MidpointRounding.AwayFromZero);
        return score;
    }

    private static bool IsWordStart(string candidate, int index)
    {
        if (index == 0)
        {
            return true;
        }

        char prev = candidate[index - 1];
        if (IsSeparator(prev))
        {
            return true;
        }

        char cur = candidate[index];
        return char.IsUpper(cur) && !char.IsUpper(prev);
    }

    private static bool IsSeparator(char c) => c is ' ' or '-' or '_' or '/' or '.' or ':' or '>';
}
