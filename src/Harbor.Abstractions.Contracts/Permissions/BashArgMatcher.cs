using System.Text;
namespace Harbor.Abstractions.Permissions;
/// <summary>
///     Quote-aware shell command analysis used when evaluating <c>bash</c> permission rules.
/// </summary>
/// <remarks>
///     <para>
///         Glob rules such as <c>bash "cat *"</c> compile to regexes whose <c>.*</c> crosses shell
///         control characters, so <c>cat file; rm -rf ~</c> would match an Allow rule. This matcher
///         splits the raw command into argv (handling single/double quotes and backslash escapes,
///         like POSIX sh) and detects control characters that change shell execution semantics.
///     </para>
///     <para>
///         Contract used by <see cref="PermissionRuleset.Evaluate" /> (A2):
///         <see cref="IsDestructiveCommand" /> denies recursive-force deletions of dangerous
///         targets (<c>/</c>, <c>.</c>, <c>~</c>, glob tails) before any rule walk, including
///         flag-swapped (<c>rm -fr /</c>) and compound (<c>cd / &amp;&amp; rm -rf .</c>) forms.
///         Deny rules are additionally tested against every target returned by
///         <see cref="GetDenyMatchTargets" /> — argv[0], its basename and the normalized
///         "basename + args" form of each command segment — so <c>/usr/bin/sudo ls</c> hits a
///         <c>sudo *</c> deny even without metacharacters. When
///         <see cref="HasShellMetacharacters" /> returns <see langword="true" />, Allow rules
///         must never match (the decision escalates to Ask).
///     </para>
///     <para>
///         All methods are pure and thread-safe.
///     </para>
/// </remarks>
public static class BashArgMatcher
{
    /// <summary>
    ///     Returns <see langword="true" /> if the command contains any of <c>; | &amp; ` $(&lt; &gt;</c>
    ///   or a newline <b>outside quotes</b>, or command-substitution / escape constructs
    ///   (<c>$()</c>, backticks, backslashes) <b>inside double quotes</b>, or has an
    ///     unterminated quote / trailing escape. Single-quoted content stays safe: POSIX
    ///     single quotes are fully literal. Such commands must never be silently allowed
    ///     by a glob rule.
    /// </summary>
    /// <param name="command">The raw command string from tool arguments.</param>
    public static bool HasShellMetacharacters(string command)
    {
        int n = command.Length;
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        for (int i = 0; i < n; i++)
        {
            char c = command[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                continue;
            }

            if (inDouble)
            {
                // POSIX shells execute $() and backtick substitution inside double quotes
                // and process backslash escapes there, so these must be flagged exactly
                // like unquoted metacharacters (Allow rules must not match).
                if (c == '\\' || c == '`'
                    || (c == '$' && i + 1 < n && command[i + 1] == '('))
                {
                    return true;
                }

                if (c == '"') inDouble = false;
                continue;
            }

            switch (c)
            {
                case '\'':
                    inSingle = true;
                    break;
                case '"':
                    inDouble = true;
                    break;
                case '\\':
                    escaped = true;
                    break;
                case ';':
                case '|':
                case '&':
                case '`':
                case '<':
                case '>':
                case '\n':
                case '\r':
                    return true;
                case '$' when i + 1 < n && command[i + 1] == '(':
                    return true;
            }
        }

        return inSingle || inDouble || escaped;
    }

    /// <summary>
    ///     Returns <see langword="true" /> if any command segment invokes <c>rm</c> with BOTH a
    ///     recursive flag (<c>-r</c>/<c>-R</c>, letters inside combined clusters like <c>-rf</c>,
    ///     or <c>--recursive</c>) AND a force flag (<c>-f</c>, or <c>--force</c>) against a
    ///     dangerous target: a path that is empty after trailing-slash trim (i.e. <c>/</c>),
    ///     <c>.</c>, <c>..</c>, <c>~</c>, <c>*</c>, or ends with <c>/*</c>. Targets are the
    ///     non-flag tokens following the flags, with an optional bare <c>--</c> separator
    ///     skipped. Pure and thread-safe; runs on every bash evaluation, so it avoids LINQ.
    /// </summary>
    /// <param name="command">The raw command string from tool arguments.</param>
    public static bool IsDestructiveCommand(string command)
    {
        if (!ContainsQuoteOrEscape(command))
            return IsDestructiveCommandUnquoted(command.AsSpan());

        var segments = SplitSegments(command);
        for (int s = 0; s < segments.Count; s++)
        {
            var argv = SplitArgv(segments[s]);
            if (argv.Count == 0) continue;
            if (!BasenameOf(argv[0]).Equals("rm", StringComparison.Ordinal)) continue;

            bool recursive = false;
            bool force = false;
            int index = 1;

            // Consume the leading flag section: short clusters contribute their letters,
            // long options are recognized individually, a bare "--" ends the section.
            // S127: manual loop control — the body may skip the "--" token itself.
            int scan = index;
            while (scan < argv.Count)
            {
                string token = argv[scan];
                if (token.Length == 0 || token[0] != '-') break;
                if (token.Length == 1)
                {
                    scan++; // bare "-" carries no letters but is not a target
                    continue;
                }
                if (token[1] == '-')
                {
                    if (token.Length == 2)
                    {
                        scan++; // "--": everything after it is a literal target
                        break;
                    }
                    if (token.Equals("--recursive", StringComparison.Ordinal)) recursive = true;
                    else if (token.Equals("--force", StringComparison.Ordinal)) force = true;
                    scan++;
                    continue;
                }

                for (int k = 1; k < token.Length; k++)
                {
                    char flag = token[k];
                    if (flag == 'r' || flag == 'R') recursive = true;
                    else if (flag == 'f' || flag == 'F') force = true;
                }
                scan++;
            }
            index = scan;

            if (!recursive || !force) continue;

            for (; index < argv.Count; index++)
            {
                string target = argv[index].TrimEnd('/', '\\');
                if (IsDangerousTarget(target.AsSpan()))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    ///     Returns the deduplicated strings a Deny rule is tested against for a bash command:
    ///     for EVERY segment (the command split on unquoted <c>;</c>, <c>&amp;&amp;</c>,
    ///     <c>||</c>, <c>|</c> and newlines) the segment's argv[0], its basename, and the
    ///     normalized form "basename + remaining tokens" (so <c>/usr/bin/sudo ls</c> yields
    ///     <c>sudo ls</c>, matching a <c>sudo *</c> deny). Empty when the command has no tokens.
    /// </summary>
    /// <param name="command">The raw command string from tool arguments.</param>
    public static IReadOnlyList<string> GetDenyMatchTargets(string command)
    {
        if (!ContainsQuoteOrEscape(command))
            return GetDenyMatchTargetsUnquoted(command.AsSpan());

        var segments = SplitSegments(command);
        List<string> targets = new();

        for (int s = 0; s < segments.Count; s++)
        {
            var argv = SplitArgv(segments[s]);
            if (argv.Count == 0) continue;

            string basename = BasenameOf(argv[0]);
            AddUnique(targets, argv[0]);
            AddUnique(targets, basename);

            if (argv.Count > 1)
            {
                var normalized = new StringBuilder(basename.Length + 8);
                normalized.Append(basename);
                for (int j = 1; j < argv.Count; j++)
                {
                    normalized.Append(' ');
                    normalized.Append(argv[j]);
                }
                AddUnique(targets, normalized.ToString());
            }
        }

        return targets.Count == 0 ? Array.Empty<string>() : (IReadOnlyList<string>)targets;
    }

    /// <summary>
    ///     Token-level prefix matching for Allow rules (sprint 6 C1): the
    ///     rule pattern is parsed into expected tokens; every non-wildcard
    ///     token must equal the corresponding leading argv token EXACTLY
    ///     (case-sensitive, Ordinal); a trailing <c>*</c> allows any further
    ///     arguments; without it the segment's argv must match the tokens
    ///     exactly. <c>git *</c> therefore matches <c>git status -sb</c> but
    ///     not <c>gitk</c>, <c>GIT push</c>, or <c>git status; rm x</c>.
    /// </summary>
    /// <param name="pattern">The rule pattern, e.g. <c>"git diff *"</c>.</param>
    /// <param name="command">The raw command string.</param>
    public static bool IsAllowedByPrefixRule(string pattern, string command)
    {
        if (HasShellMetacharacters(command)) return false;

        if (!ContainsQuoteOrEscape(pattern) && !ContainsQuoteOrEscape(command))
            return IsAllowedByPrefixRuleUnquoted(pattern, command);

        var expected = SplitArgv(pattern);
        if (expected.Count == 0) return false;

        bool openEnded = expected[expected.Count - 1] == "*";
        int fixedCount = openEnded ? expected.Count - 1 : expected.Count;
        if (fixedCount == 0) return openEnded;

        var segments = SplitSegments(command);
        for (int s = 0; s < segments.Count; s++)
        {
            var argv = SplitArgv(segments[s]);
            if (!SegmentMatchesPrefix(argv, expected, fixedCount, openEnded)) return false;
        }

        return true;
    }

    private static bool SegmentMatchesPrefix(
        IReadOnlyList<string> argv,
        IReadOnlyList<string> expected,
        int fixedCount,
        bool openEnded)
    {
        // Open-ended rules ("git *") allow extra arguments; exact rules
        // ("git status") require the full token sequence and nothing more.
        if (openEnded ? argv.Count < fixedCount : argv.Count != fixedCount) return false;
        for (int k = 0; k < fixedCount; k++)
        {
            if (!argv[k].Equals(expected[k], StringComparison.Ordinal)) return false;
        }

        return true;
    }

    private static bool IsAllowedByPrefixRuleSlow(string pattern, string command)
    {
        var expected = SplitArgv(pattern);
        if (expected.Count == 0) return false;

        bool openEnded = expected[expected.Count - 1] == "*";
        int fixedCount = openEnded ? expected.Count - 1 : expected.Count;
        if (fixedCount == 0) return openEnded;

        var segments = SplitSegments(command);
        for (int s = 0; s < segments.Count; s++)
        {
            var argv = SplitArgv(segments[s]);
            if (!SegmentMatchesPrefix(argv, expected, fixedCount, openEnded)) return false;
        }

        return true;
    }

    private static bool IsAllowedByPrefixRuleUnquoted(string pattern, string command)
    {
        ReadOnlySpan<char> patternSpan = pattern.AsSpan();
        Span<int> starts = stackalloc int[16];
        Span<int> lengths = stackalloc int[16];
        int expectedCount = 0;
        int patternPos = 0;
        while (NextToken(patternSpan, ref patternPos, out var patToken, out int start))
        {
            if (expectedCount == starts.Length)
                return IsAllowedByPrefixRuleSlow(pattern, command);

            starts[expectedCount] = start;
            lengths[expectedCount] = patToken.Length;
            expectedCount++;
        }

        if (expectedCount == 0) return false;

        bool openEnded = lengths[expectedCount - 1] == 1
                         && pattern[starts[expectedCount - 1]] == '*';
        int fixedCount = openEnded ? expectedCount - 1 : expectedCount;
        if (fixedCount == 0) return openEnded;

        ReadOnlySpan<char> commandSpan = command.AsSpan();
        int segmentPos = 0;
        while (TryNextSegment(commandSpan, ref segmentPos, out var segment))
        {
            int tokenPos = 0;
            int argc = 0;
            while (NextToken(segment, ref tokenPos, out var token))
            {
                if (argc < fixedCount
                    && !patternSpan.Slice(starts[argc], lengths[argc]).SequenceEqual(token))
                {
                    return false;
                }

                argc++;
            }

            if (openEnded ? argc < fixedCount : argc != fixedCount) return false;
        }

        return true;
    }

    private static bool IsDestructiveCommandUnquoted(ReadOnlySpan<char> command)
    {
        int segmentPos = 0;
        while (TryNextSegment(command, ref segmentPos, out var segment))
        {
            int tokenPos = 0;
            if (!NextToken(segment, ref tokenPos, out var first)) continue;
            if (!IsBasename(first, "rm")) continue;

            bool recursive = false;
            bool force = false;
            bool flagsDone = false;
            while (NextToken(segment, ref tokenPos, out var token))
            {
                if (!flagsDone && token[0] == '-')
                {
                    if (token.Length == 1) continue;
                    if (token[1] == '-')
                    {
                        if (token.Length == 2)
                        {
                            flagsDone = true;
                            continue;
                        }

                        if (token.SequenceEqual("--recursive")) recursive = true;
                        else if (token.SequenceEqual("--force")) force = true;
                        continue;
                    }

                    for (int k = 1; k < token.Length; k++)
                    {
                        char flag = token[k];
                        if (flag == 'r' || flag == 'R') recursive = true;
                        else if (flag == 'f' || flag == 'F') force = true;
                    }
                    continue;
                }

                flagsDone = true;
                if (!recursive || !force) break;
                if (IsDangerousTarget(token)) return true;
                while (NextToken(segment, ref tokenPos, out var target))
                {
                    if (IsDangerousTarget(target)) return true;
                }
                break;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> GetDenyMatchTargetsUnquoted(ReadOnlySpan<char> command)
    {
        List<string>? targets = null;
        int segmentPos = 0;
        while (TryNextSegment(command, ref segmentPos, out var segment))
        {
            int tokenPos = 0;
            if (!NextToken(segment, ref tokenPos, out var first)) continue;

            string argv0 = first.ToString();
            int slash = first.LastIndexOf('/');
            string basename = slash >= 0 && slash < first.Length - 1
                ? first[(slash + 1)..].ToString()
                : argv0;
            List<string> list = targets ??= new List<string>(4);
            AddUnique(list, argv0);
            AddUnique(list, basename);

            if (NextToken(segment, ref tokenPos, out var second))
            {
                var normalized = new StringBuilder(segment.Length);
                normalized.Append(basename);
                normalized.Append(' ');
                normalized.Append(second);
                while (NextToken(segment, ref tokenPos, out var rest))
                {
                    normalized.Append(' ');
                    normalized.Append(rest);
                }

                AddUnique(list, normalized.ToString());
            }
        }

        return targets is null ? Array.Empty<string>() : (IReadOnlyList<string>)targets;
    }

    private static bool ContainsQuoteOrEscape(string command)
    {
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (c == '\'' || c == '"' || c == '\\') return true;
        }

        return false;
    }

    private static bool IsSegmentSeparator(char c) =>
        c == ';' || c == '|' || c == '&' || c == '\n' || c == '\r';

    private static bool IsTokenSeparator(char c) =>
        c == ' ' || c == '\t' || c == '\n' || c == '\r';

    private static bool TryNextSegment(
        ReadOnlySpan<char> command,
        ref int pos,
        out ReadOnlySpan<char> segment)
    {
        while (pos < command.Length && IsSegmentSeparator(command[pos])) pos++;
        if (pos >= command.Length)
        {
            segment = default;
            return false;
        }

        int start = pos;
        while (pos < command.Length && !IsSegmentSeparator(command[pos])) pos++;
        segment = command[start..pos];
        return true;
    }

    private static bool NextToken(ReadOnlySpan<char> segment, ref int pos, out ReadOnlySpan<char> token) =>
        NextToken(segment, ref pos, out token, out _);

    private static bool NextToken(
        ReadOnlySpan<char> segment,
        ref int pos,
        out ReadOnlySpan<char> token,
        out int start)
    {
        while (pos < segment.Length && IsTokenSeparator(segment[pos])) pos++;
        if (pos >= segment.Length)
        {
            token = default;
            start = pos;
            return false;
        }

        start = pos;
        while (pos < segment.Length && !IsTokenSeparator(segment[pos])) pos++;
        token = segment[start..pos];
        return true;
    }

    private static bool IsBasename(ReadOnlySpan<char> token, ReadOnlySpan<char> expected)
    {
        int slash = token.LastIndexOf('/');
        ReadOnlySpan<char> basename = slash >= 0 && slash < token.Length - 1
            ? token[(slash + 1)..]
            : token;
        return basename.SequenceEqual(expected);
    }

    private static bool IsDangerousTarget(ReadOnlySpan<char> target)
    {
        int length = target.Length;
        while (length > 0 && (target[length - 1] == '/' || target[length - 1] == '\\')) length--;
        ReadOnlySpan<char> trimmed = target[..length];
        if (trimmed.Length == 0) return true;
        if (trimmed.Length == 1)
        {
            char c = trimmed[0];
            if (c == '.' || c == '~' || c == '*') return true;
        }

        if (trimmed.Length == 2 && trimmed[0] == '.' && trimmed[1] == '.') return true;
        return trimmed.Length >= 2 && trimmed[^1] == '*' && trimmed[^2] == '/';
    }

    /// <summary>
    ///     Splits a command into argv using shlex-like rules: whitespace separates tokens,
    ///     single quotes are literal, double quotes allow backslash escapes, backslash escapes
    ///     the next character outside quotes. Quote characters themselves are not part of tokens.
    /// </summary>
    /// <param name="command">The raw command string from tool arguments.</param>
    public static IReadOnlyList<string> SplitArgv(string command)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder(command.Length);
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;
        bool hasContent = false;

        // #97 per-call: static flush takes its state by ref — the previous
        // capturing local allocated a display class per SplitArgv call
        // (twice+ per bash Evaluate: SplitSegments + SplitArgv per segment).
        static void Flush(List<string> tokens, StringBuilder sb, ref bool hasContent)
        {
            if (!hasContent) return;
            tokens.Add(sb.ToString());
            sb.Clear();
            hasContent = false;
        }

        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (escaped)
            {
                sb.Append(c);
                escaped = false;
                continue;
            }

            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                else sb.Append(c);
                continue;
            }

            if (inDouble)
            {
                if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
                else sb.Append(c);
                continue;
            }

            switch (c)
            {
                case '\'':
                    inSingle = true;
                    hasContent = true;
                    break;
                case '"':
                    inDouble = true;
                    hasContent = true;
                    break;
                case '\\':
                    escaped = true;
                    hasContent = true;
                    break;
                case ' ':
                case '\t':
                case '\n':
                case '\r':
                    Flush(tokens, sb, ref hasContent);
                    break;
                default:
                    sb.Append(c);
                    hasContent = true;
                    break;
            }
        }

        Flush(tokens, sb, ref hasContent);
        return tokens;
    }

    /// <summary>
    ///     Splits a raw command into pipeline/list segments on unquoted shell control operators
    ///     (<c>;</c>, <c>&amp;</c>, <c>|</c> — with <c>&amp;&amp;</c>/<c>||</c> consumed as one
    ///     operator — and newlines). All other characters, including quote characters and
    ///     backslash escapes, are copied verbatim so downstream <see cref="SplitArgv" /> parses
    ///     each segment exactly as written.
    /// </summary>
    private static List<string> SplitSegments(string command)
    {
        var segments = new List<string>(1);
        var sb = new StringBuilder(command.Length);
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        // #97 per-call: static flush — same closure-avoidance as SplitArgv.
        static void Flush(List<string> segments, StringBuilder sb)
        {
            if (sb.Length == 0) return;
            segments.Add(sb.ToString());
            sb.Clear();
        }

        // S127: manual loop control — the body may skip a second operator char (||, &&).
        // Every branch must advance the index: quote/escape paths copy
        // verbatim and jump straight to the next character. A missing advance
        // here used to spin forever on any quoted command.
        int i = 0;
        while (i < command.Length)
        {
            char c = command[i];
            if (escaped)
            {
                sb.Append(c);
                escaped = false;
                i++;
                continue;
            }

            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                sb.Append(c);
                i++;
                continue;
            }

            if (inDouble)
            {
                if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
                sb.Append(c);
                i++;
                continue;
            }

            switch (c)
            {
                case '\'':
                    inSingle = true;
                    sb.Append(c);
                    break;
                case '"':
                    inDouble = true;
                    sb.Append(c);
                    break;
                case '\\':
                    escaped = true;
                    sb.Append(c);
                    break;
                case ';':
                case '\n':
                case '\r':
                    Flush(segments, sb);
                    break;
                case '|':
                case '&':
                    if (i + 1 < command.Length && command[i + 1] == c) i++;
                    Flush(segments, sb);
                    break;
                default:
                    sb.Append(c);
                    break;
            }
            i++;
        }

        Flush(segments, sb);
        return segments;
    }

    /// <summary>
    ///     Returns the substring after the last <c>/</c>; when argv[0] has no usable basename
    ///     (no slash, or a trailing slash) the input itself is returned.
    /// </summary>
    private static string BasenameOf(string argv0)
    {
        int slash = argv0.LastIndexOf('/');
        return slash >= 0 && slash < argv0.Length - 1 ? argv0[(slash + 1)..] : argv0;
    }

    private static void AddUnique(List<string> list, string candidate)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Equals(candidate, StringComparison.Ordinal)) return;
        }
        list.Add(candidate);
    }
}
