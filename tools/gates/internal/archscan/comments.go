// Package archscan is the shared tree snapshot and line scanner for the
// compiled architecture-rule gates.
//
// It is the Go equivalent of the C# architecture suite's source-scanning
// foundation: one walk per process, one read per file, comment stripping that
// preserves line numbers, and the ScanRule control/discovery harness.
package archscan

import (
	"regexp"
	"strings"
	"unicode/utf8"
)

// BlankComments is the compiled equivalent of SourceCommentBlanker.Blank.
//
// Block comments become spaces with newlines kept; line comments become one
// space. Neither phase knows about string literals, which is intentional and
// part of the contract every existing rule was written against.
func BlankComments(source string) string {
	if len(source) == 0 {
		return ""
	}

	runes := []rune(source)
	length := len(runes)
	i := 0
	for i < length-1 {
		if runes[i] != '/' || runes[i+1] != '*' {
			i++
			continue
		}

		close := -1
		for j := i + 2; j+1 < length; j++ {
			if runes[j] == '*' && runes[j+1] == '/' {
				close = j
				break
			}
		}
		if close < 0 {
			i++
			continue
		}

		for k := i; k < close+2; k++ {
			if runes[k] != '\n' {
				runes[k] = ' '
			}
		}
		i = close + 2
	}

	out := make([]rune, 0, length)
	read := 0
	for read < length {
		if runes[read] == '/' && read+1 < length && runes[read+1] == '/' {
			end := read
			for end < length && runes[end] != '\n' {
				end++
			}
			out = append(out, ' ')
			read = end
			continue
		}
		out = append(out, runes[read])
		read++
	}
	return string(out)
}

var markupCommentRe = regexp.MustCompile(`(?s)<!--.*?-->`)

// BlankMarkupComments is the compiled equivalent of
// SourceScan.StripMarkupComments: markup comments become spaces with every
// newline preserved.
func BlankMarkupComments(source string) string {
	return markupCommentRe.ReplaceAllStringFunc(source, func(match string) string {
		buf := []byte(match)
		for i := range buf {
			if buf[i] != '\n' {
				buf[i] = ' '
			}
		}
		return string(buf)
	})
}

// StripLiterals blanks the contents of string and character literals while
// preserving offsets. It is the line-level lexer of ProcessEnvIsolationRule.
func StripLiterals(line string) string {
	code := []rune(line)
	i := 0
	for i < len(code) {
		c := code[i]
		if (c == '@' || c == '$') && i+1 < len(code) && code[i+1] == '"' {
			i = blankLiteral(code, i+1, true, '"') + 1
			continue
		}
		if c == '"' {
			i = blankLiteral(code, i, false, '"') + 1
			continue
		}
		if c == '\'' {
			i = blankLiteral(code, i, false, '\'') + 1
			continue
		}
		i++
	}
	return string(code)
}

func blankLiteral(code []rune, open int, verbatim bool, quote rune) int {
	i := open + 1
	for i < len(code) {
		if !verbatim && code[i] == '\\' && i+1 < len(code) {
			code[i] = ' '
			code[i+1] = ' '
			i += 2
			continue
		}
		if code[i] != quote {
			code[i] = ' '
			i++
			continue
		}
		if verbatim && i+1 < len(code) && code[i+1] == quote {
			code[i] = ' '
			code[i+1] = ' '
			i += 2
			continue
		}
		return i
	}
	return len(code) - 1
}

// SplitLikeReadLine splits text the way File.ReadAllLines does: on CRLF, CR
// or LF, without producing a trailing empty line.
func SplitLikeReadLine(text string) []string {
	if text == "" {
		return nil
	}
	runes := []rune(text)
	lines := make([]string, 0, 32)
	start := 0
	for i := 0; i < len(runes); i++ {
		c := runes[i]
		if c == '\r' {
			lines = append(lines, string(runes[start:i]))
			if i+1 < len(runes) && runes[i+1] == '\n' {
				i++
			}
			start = i + 1
		} else if c == '\n' {
			lines = append(lines, string(runes[start:i]))
			start = i + 1
		}
	}
	if start < len(runes) {
		lines = append(lines, string(runes[start:]))
	}
	return lines
}

// CountLikeReadLine counts lines the way File.ReadAllLines counts them.
func CountLikeReadLine(text string) int {
	if text == "" {
		return 0
	}
	runes := []rune(text)
	count := 0
	start := 0
	for i := 0; i < len(runes); i++ {
		c := runes[i]
		if c == '\r' {
			count++
			if i+1 < len(runes) && runes[i+1] == '\n' {
				i++
			}
			start = i + 1
		} else if c == '\n' {
			count++
			start = i + 1
		}
	}
	if start < len(runes) {
		return count + 1
	}
	return count
}

// TrimLineEnd removes a trailing CR, matching line.TrimEnd('\r').
func TrimLineEnd(line string) string {
	return strings.TrimRight(line, "\r")
}

// IsSpaceAt reports whether the rune at byte offset i is regex whitespace.
func IsSpaceAt(s string, i int) bool {
	if i >= len(s) {
		return false
	}
	r, _ := utf8.DecodeRuneInString(s[i:])
	return r == ' ' || r == '\t' || r == '\n' || r == '\r' || r == '\v' || r == '\f'
}
