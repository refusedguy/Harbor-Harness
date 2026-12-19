package archrules

import (
	"fmt"
	"regexp"
	"strings"

	"harbor.local/gates/internal/archscan"
)

type tokenMarkup int

const (
	tokenCode tokenMarkup = iota
	tokenXaml
)

type tokenRule struct {
	ID      string
	Markup  tokenMarkup
	Instead string
	Match   func(line string) bool
}

var (
	tokenXamlCellFormat = regexp.MustCompile(`\{0:N[0-9]`)
	tokenXamlBinding    = regexp.MustCompile(`\{Binding\s+[A-Za-z0-9_]*[Tt]oken`)
	tokenScaledScale    = regexp.MustCompile(`/\s*1_?000(?:_000)?(?:\.0)?\s*[,)]`)
	tokenScaledFormat   = regexp.MustCompile(`\.ToString\(\s*"(?:[Ff][0-9]|0\.#)`)
	tokenScaledSuffix   = regexp.MustCompile(`[KkMm]\b`)
	tokenCellIdentifier = regexp.MustCompile(`\b[A-Za-z0-9_]*[Tt]oken[A-Za-z0-9_]*\b`)
	tokenSpanHelper     = regexp.MustCompile(`\bFormat[A-Za-z0-9_]*[Tt]okens?[A-Za-z0-9_]*\s*\([^)]*Span<char>`)
)

var tokenRules = []tokenRule{
	{
		ID:      "TOKEN-CELL-HAND-SPELLED-IN-XAML",
		Markup:  tokenXaml,
		Instead: "a token cell spelled in .axaml is invisible to a .cs scan; bind an already-spelled cell instead",
		Match: func(line string) bool {
			return strings.Contains(line, "StringFormat=") &&
				tokenXamlCellFormat.MatchString(line) &&
				tokenXamlBinding.MatchString(line)
		},
	},
	{
		ID:      "TOKEN-CELL-SCALED-AND-SUFFIXED-BY-HAND",
		Markup:  tokenCode,
		Instead: "a hand-scaled token figure is a second writer; use the home that already writes that shape",
		Match: func(line string) bool {
			return tokenScaledScale.MatchString(line) &&
				tokenScaledFormat.MatchString(line) &&
				tokenScaledSuffix.MatchString(line)
		},
	},
	{
		ID:      "TOKEN-CELL-ASSEMBLED-BY-HAND",
		Markup:  tokenCode,
		Instead: "the in/out cell is a second writer wherever it is spelled by hand; use a derived cell property",
		Match: func(line string) bool {
			return tokenCellIdentifier.MatchString(line) &&
				strings.ContainsAny(line, "\u2191\u2193")
		},
	},
	{
		ID:      "TOKEN-CELL-HAND-ROLLED-INTO-A-SPAN",
		Markup:  tokenCode,
		Instead: "a span token cell is still a writer; call the home that already writes this shape",
		Match: func(line string) bool {
			return tokenSpanHelper.MatchString(line)
		},
	},
}

type tokenHome struct {
	RelativePath    string
	Marker          string
	ExpectedMatches int
	Reason          string
}

var tokenHomes = []tokenHome{
	{
		RelativePath:    "src/Harbor.Ui.Framework.State/State/StatusBarText.cs",
		Marker:          `(tokens / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}K`,
		ExpectedMatches: 1,
		Reason:          "CONVENTION 'F1 + K/M' (the K branch), magnitude A; ADR-010 §6 leaves the precision open.",
	},
	{
		RelativePath:    "src/Harbor.Ui.Framework.State/State/StatusBarText.cs",
		Marker:          `return $"{(tokens / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}M";`,
		ExpectedMatches: 1,
		Reason:          "The M branch of the same writer; ADR-010 §6 leaves the K/M precision choice open.",
	},
	{
		RelativePath:    "src/Harbor.Ui.Framework.State/State/StatusBarText.cs",
		Marker:          `? TokensToCompact(tokensIn) + "↑ " + TokensToCompact(tokensOut) + "↓"`,
		ExpectedMatches: 1,
		Reason:          "The cell shape itself, magnitude A; changing the arrows starts here.",
	},
	{
		RelativePath:    "src/Harbor.Abstractions.Contracts/Models/TokenCell.cs",
		Marker:          `>= 1_000_000 => (tokens / 1_000_000.0).ToString("0.#"`,
		ExpectedMatches: 1,
		Reason:          "CONVENTION '0.# + k/M', magnitude A — the one string home since the #788 slice.",
	},
	{
		RelativePath:    "src/Harbor.Abstractions.Contracts/Models/TokenCell.cs",
		Marker:          `>= 1_000 => (tokens / 1000.0).ToString("0.#"`,
		ExpectedMatches: 1,
		Reason:          "The K branch of the same home; lowercase 'k' against uppercase 'K' is the open notation axis.",
	},
	{
		RelativePath:    "src/Harbor.Ui.Framework.Rendering/Widgets/StatusViewModel.cs",
		Marker:          `Tokens = FormatCount(inputTokens) + "↑ " + FormatCount(outputTokens) + "↓";`,
		ExpectedMatches: 2,
		Reason:          "The cell composed from TokenCell.ToCompact, magnitude A, in SetUsage and its sibling.",
	},
	{
		RelativePath:    "src/Harbor.Ui.Framework.Projection/Projection/PanelRows.cs",
		Marker:          `? (n / 1_000.0).ToString("F1", CultureInfo.InvariantCulture) + "K"`,
		ExpectedMatches: 1,
		Reason:          "CONVENTION 'F1 + K', magnitude A, reader: the Alt+5 token-breakdown panel.",
	},
	{
		RelativePath:    "src/Harbor.Ui.Framework.Projection/Projection/PanelRows.cs",
		Marker:          `? (n / 1_000_000.0).ToString("F2", CultureInfo.InvariantCulture) + "M"`,
		ExpectedMatches: 1,
		Reason:          "The M branch of the same writer, the F1-K/F2-M inconsistency ADR-010 §2.2 records.",
	},
	{
		RelativePath:    "src/Harbor.Tui.CellForge/Chat/Widgets/SideBarView.cs",
		Marker:          "private static int FormatTokensLine(long tokensIn, long tokensOut, Span<char> into)",
		ExpectedMatches: 1,
		Reason:          "MAGNITUDE A, the sidebar's allocation-free span path, reader: a human every frame.",
	},
	{
		RelativePath:    "src/Harbor.Tui.CellForge/Chat/Widgets/SideBarView.cs",
		Marker:          "private static int FormatTokensTo(long tokens, Span<char> into)",
		ExpectedMatches: 1,
		Reason:          "The span helper FormatTokensLine delegates to — one writer seen from two angles.",
	},
	{
		RelativePath:    "src/Harbor.Terminal.Abstractions/ViewModels/TuiViewModels.cs",
		Marker:          "| {TokensIn}↑ {TokensOut}↓{queue} |",
		ExpectedMatches: 1,
		Reason:          "CONVENTION 'RAW, no suffix', magnitude A, reader: the plain/ANSI renderer.",
	},
	{
		RelativePath:    "src/Harbor.Tools.Builtin/Tools/Session/SessionReadTool.cs",
		Marker:          `.Append("↑ ").Append(session.Metadata.TokensOutput)`,
		ExpectedMatches: 1,
		Reason:          "MAGNITUDE A, reader: the model; raw by contract in the session_read report.",
	},
	{
		RelativePath:    "src/Harbor.Tools.Builtin/Tools/Task/TaskTool.cs",
		Marker:          `$", +{run.ChildUsage!.InputTokens}↑ {run.ChildUsage.OutputTokens}↓"`,
		ExpectedMatches: 1,
		Reason:          "A child run's usage delta, raw by contract for the model in the sub-agent envelope.",
	},
}

// tokenRuleFor returns the first rule of the given extension matching line.
func tokenMatch(line string, markup tokenMarkup) (string, bool) {
	for _, rule := range tokenRules {
		if rule.Markup != markup {
			continue
		}
		if rule.Match(line) {
			return rule.ID, true
		}
	}
	return "", false
}

func tokenIsHome(relativePath, line string) bool {
	for _, home := range tokenHomes {
		if relativePath == home.RelativePath && strings.Contains(line, home.Marker) {
			return true
		}
	}
	return false
}

func tokenParse(displayPath, rawSource string, markup tokenMarkup) []archscan.Hit {
	var stripped string
	if markup == tokenXaml {
		stripped = archscan.BlankMarkupComments(rawSource)
	} else {
		stripped = archscan.BlankComments(rawSource)
	}
	lines := strings.Split(stripped, "\n")
	var hits []archscan.Hit
	for i, rawLine := range lines {
		line := archscan.TrimLineEnd(rawLine)
		if tokenIsHome(displayPath, line) {
			continue
		}
		if id, ok := tokenMatch(line, markup); ok {
			hits = append(hits, archscan.Hit{
				RuleID: id,
				File:   displayPath,
				Line:   i + 1,
				Text:   strings.TrimSpace(line),
			})
		}
	}
	return hits
}

func tokenParseCode(displayPath, rawSource string) []archscan.Hit {
	return tokenParse(displayPath, rawSource, tokenCode)
}

func tokenParseXaml(displayPath, rawSource string) []archscan.Hit {
	return tokenParse(displayPath, rawSource, tokenXaml)
}

func tokenCsRule() archscan.ScanRule {
	return archscan.ScanRule{
		ID:    "TokenCellSingleHomeCs",
		Trees: []string{"src", "apps"},
		Forbidden: []archscan.Forbidden{
			{SubID: tokenRules[1].ID, Instead: tokenRules[1].Instead},
			{SubID: tokenRules[2].ID, Instead: tokenRules[2].Instead},
			{SubID: tokenRules[3].ID, Instead: tokenRules[3].Instead},
		},
		Controls: []archscan.Control{
			{
				File:        "Planted/ScaledF1.cs",
				Source:      "rows.Add($\"in    {(n / 1000.0).ToString(\"F1\", CultureInfo.InvariantCulture)}K\");",
				ExpectSubID: "TOKEN-CELL-SCALED-AND-SUFFIXED-BY-HAND",
			},
			{
				File:        "Planted/ScaledF2.cs",
				Source:      "return $\"{(tokens / 1_000_000.0).ToString(\"F2\", CultureInfo.InvariantCulture)}M\";",
				ExpectSubID: "TOKEN-CELL-SCALED-AND-SUFFIXED-BY-HAND",
			},
			{
				File:        "Planted/Span.cs",
				Source:      "private static int FormatTokensTo(long tokens, Span<char> into)",
				ExpectSubID: "TOKEN-CELL-HAND-ROLLED-INTO-A-SPAN",
			},
			{
				File:        "Planted/Raw.cs",
				Source:      "return $\"{head} | {TokensIn}↑ {TokensOut}↓ | {Status}\";",
				ExpectSubID: "TOKEN-CELL-ASSEMBLED-BY-HAND",
			},
			{
				File:   "NearMiss/Millis.cs",
				Source: "long s = ms / 1000;",
			},
			{
				File:   "NearMiss/Interval.cs",
				Source: "public static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(1000.0 / MaxHertz);",
			},
			{
				File:   "NearMiss/Retry.cs",
				Source: "int remaining = _retryTotalSec - (int)((Environment.TickCount64 - _retryErrorMs) / 1000);",
			},
			{
				File:   "NearMiss/KeyHint.cs",
				Source: "rows.Add(\"↑↓ move · Enter view · r refresh · Esc close\");",
			},
			{
				File:   "NearMiss/KeyBind.cs",
				Source: "new(\"Ctrl+↑/↓\", \"grow / shrink focused panel\"),",
			},
			{
				File:   "NearMiss/Scroll.cs",
				Source: "rows.Add(\"  ↑ more above\");",
			},
			{
				File:   "NearMiss/Tokenizer.cs",
				Source: "private static List<CodeSpan> TokenizeLine(ReadOnlySpan<char> line, string? language, ref bool inBlockComment)",
			},
			{
				File:   "NearMiss/DiffLexer.cs",
				Source: "private static bool ExpectToken(ReadOnlySpan<char> header, ref int i, string token)",
			},
			{
				File:   "NearMiss/HomeCall.cs",
				Source: "sb.Append(SideBarView.FormatTokens(_msgTokensIn));",
			},
			{
				File:   "NearMiss/Delegate.cs",
				Source: "Tokens = StatusBarText.TokensCell(tokensIn, tokensOut) ?? \"\";",
			},
			{
				File:   "NearMiss/Comment.cs",
				Source: "// rows.Add($\"{TokensIn}↑ {TokensOut}↓\");",
			},
		},
		MinHits: 500,
		MustContain: []string{
			"src/Harbor.Ui.Framework.State/State/StatusBarText.cs",
			"src/Harbor.Abstractions.Contracts/Models/TokenCell.cs",
			"src/Harbor.Ui.Framework.Rendering/Widgets/StatusViewModel.cs",
			"src/Harbor.Ui.Framework.Projection/Projection/PanelRows.cs",
			"src/Harbor.Tui.CellForge/Chat/Widgets/SideBarView.cs",
			"src/Harbor.Terminal.Abstractions/ViewModels/TuiViewModels.cs",
			"src/Harbor.Tools.Builtin/Tools/Session/SessionReadTool.cs",
			"src/Harbor.Tools.Builtin/Tools/Task/TaskTool.cs",
		},
		CustomParse: tokenParseCode,
	}
}

func tokenXamlRule() archscan.ScanRule {
	return archscan.ScanRule{
		ID:    "TokenCellSingleHomeXaml",
		Trees: []string{"src", "apps"},
		Glob:  "*.axaml",
		Forbidden: []archscan.Forbidden{
			{SubID: tokenRules[0].ID, Instead: tokenRules[0].Instead},
		},
		Controls: []archscan.Control{
			{
				File:        "Planted/Cell.axaml",
				Source:      "<TextBlock Text=\"{Binding TokensIn, StringFormat='↓ {0:N0}'}\" />",
				ExpectSubID: "TOKEN-CELL-HAND-SPELLED-IN-XAML",
			},
			{
				File:   "NearMiss/Msgs.axaml",
				Source: "<TextBlock Text=\"{Binding MessageCount, StringFormat='{}{0} msgs'}\" />",
			},
			{
				File:   "NearMiss/Cost.axaml",
				Source: "<TextBlock Text=\"{Binding CostText, StringFormat='${0:F2}'}\" />",
			},
		},
		MinHits:     0,
		MustContain: []string{},
		CustomParse: tokenParseXaml,
	}
}

func evaluateTokenHomes(snap *archscan.Snapshot) []string {
	var findings []string
	for _, home := range tokenHomes {
		label := home.RelativePath
		if home.Reason == "" {
			findings = append(findings, fmt.Sprintf(
				"[token-cell] home %s must state why that line is not a second implementation", label))
		}
		if home.ExpectedMatches <= 0 || home.ExpectedMatches > 2 {
			findings = append(findings, fmt.Sprintf(
				"[token-cell] home %s is pinned to %d matching line(s); expected between 1 and 2",
				label, home.ExpectedMatches))
		}
		view, ok := snap.File(home.RelativePath)
		if !ok {
			findings = append(findings, fmt.Sprintf(
				"[token-cell] home %s names a file that no longer exists — drop the entry", label))
			continue
		}
		matches := 0
		for _, line := range archscan.SplitLikeReadLine(view.Text()) {
			if strings.Contains(line, home.Marker) {
				matches++
			}
		}
		if matches != home.ExpectedMatches {
			findings = append(findings, fmt.Sprintf(
				"[token-cell] home %s matched %d lines but is declared as %d",
				label, matches, home.ExpectedMatches))
		}
	}
	return findings
}

func evaluateTokenCell(snap *archscan.Snapshot) ([]string, error) {
	var findings []string
	csRule := tokenCsRule()
	xamlRule := tokenXamlRule()

	csHits, err := snap.EvaluateOnDisk(csRule)
	if err != nil {
		return nil, err
	}
	for _, hit := range csHits {
		findings = append(findings, fmt.Sprintf("[token-cell] %s", hit.Report()))
	}

	xamlHits, err := snap.EvaluateOnDisk(xamlRule)
	if err != nil {
		return nil, err
	}
	for _, hit := range xamlHits {
		findings = append(findings, fmt.Sprintf("[token-cell] %s", hit.Report()))
	}

	for _, rule := range []archscan.ScanRule{csRule, xamlRule} {
		for _, failure := range snap.CheckDiscovery(rule) {
			findings = append(findings, fmt.Sprintf("[token-cell] %s", failure))
		}
	}
	findings = append(findings, evaluateTokenHomes(snap)...)
	return findings, nil
}
