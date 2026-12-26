package checkanalyzerscope

import (
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

// diSurfaceRe is the DI API surface a product project must not use while it
// is outside the DependencyInjection.Lifetime.Analyzers allowlist. The
// patterns name DI methods and types, not dictionary helpers such as
// Dictionary.TryAdd or HttpClient.TryAddWithoutValidation.
var diSurfaceRe = regexp.MustCompile(`\b(?:IServiceCollection|IServiceProvider|IServiceScope\w*|AsyncServiceScope|GetRequiredService|GetRequiredKeyedService|GetService|ActivatorUtilities|BuildServiceProvider|CreateAsyncScope|CreateScope|AddSingleton|AddScoped|AddTransient|AddHostedService|AddOptions|AddHttpClient|ServiceDescriptor|FromKeyedServices|AddKeyed(?:Singleton|Scoped|Transient)|TryAdd(?:Singleton|Scoped|Transient|Enumerable|Keyed(?:Singleton|Scoped|Transient)))\b`)

type diSurfaceHit struct {
	path   string
	line   int
	symbol string
}

// findDISurface finds the first DI API symbol in a project directory. The
// walk skips bin/, obj/ and .git so restored packages and build output are
// not read, and files are visited in sorted order so the first hit is stable.
func findDISurface(root string, directory string) (diSurfaceHit, bool) {
	var files []string
	var walk func(dir string)
	walk = func(dir string) {
		entries, err := os.ReadDir(dir)
		if err != nil {
			return
		}
		for _, entry := range entries {
			name := entry.Name()
			full := filepath.Join(dir, name)
			if entry.IsDir() {
				switch name {
				case "bin", "obj", ".git", ".vs":
					continue
				}
				walk(full)
				continue
			}
			if strings.HasSuffix(name, ".cs") {
				files = append(files, full)
			}
		}
	}
	walk(directory)
	sort.Strings(files)
	for _, full := range files {
		data, err := os.ReadFile(full)
		if err != nil {
			continue
		}
		stripped := stripCSharpCommentsAndStrings(string(data))
		loc := diSurfaceRe.FindStringIndex(stripped)
		if loc == nil {
			continue
		}
		relative, err := filepath.Rel(root, full)
		if err != nil {
			relative = full
		}
		symbol := diSurfaceRe.FindString(stripped[loc[0]:])
		return diSurfaceHit{
			path:   filepath.ToSlash(relative),
			line:   strings.Count(stripped[:loc[0]], "\n") + 1,
			symbol: symbol,
		}, true
	}
	return diSurfaceHit{}, false
}

// stripCSharpCommentsAndStrings blanks C# comments, string literals and
// character literals while preserving newlines and byte offsets, so a
// symbol found in the result has the line number it has in the source file.
// It handles line comments, block comments, regular, verbatim, interpolated
// and raw string literals.
func stripCSharpCommentsAndStrings(text string) string {
	b := []byte(text)
	out := make([]byte, len(b))
	copy(out, b)
	blank := func(from, to int) {
		for k := from; k < to && k < len(out); k++ {
			if out[k] != '\n' && out[k] != '\r' {
				out[k] = ' '
			}
		}
	}
	for i := 0; i < len(b); {
		if b[i] == '/' && i+1 < len(b) && b[i+1] == '/' {
			start := i
			i += 2
			for i < len(b) && b[i] != '\n' {
				i++
			}
			blank(start, i)
			continue
		}
		if b[i] == '/' && i+1 < len(b) && b[i+1] == '*' {
			start := i
			i += 2
			for i+1 < len(b) && !(b[i] == '*' && b[i+1] == '/') {
				i++
			}
			if i+1 < len(b) {
				i += 2
			} else {
				i = len(b)
			}
			blank(start, i)
			continue
		}
		if end := csharpLiteralEnd(b, i); end > i {
			blank(i, end)
			i = end
			continue
		}
		if b[i] == '\'' {
			start := i
			i++
			for i < len(b) {
				if b[i] == '\\' {
					i += 2
					continue
				}
				if b[i] == '\'' {
					i++
					break
				}
				if b[i] == '\n' {
					break
				}
				i++
			}
			blank(start, i)
			continue
		}
		i++
	}
	return string(out)
}

// csharpLiteralEnd returns the byte offset just after a C# string literal
// that starts at i, or i when no string literal starts there.
func csharpLiteralEnd(b []byte, i int) int {
	n := len(b)
	if i >= n {
		return i
	}
	// Raw string literals (""", $""" , $$""" ...) and regular/interpolated
	// strings, including the @ and $ prefixes in either order.
	prefixEnd := i
	for prefixEnd < n && (b[prefixEnd] == '$' || b[prefixEnd] == '@') && prefixEnd-i <= 4 {
		prefixEnd++
	}
	if prefixEnd < n && b[prefixEnd] == '"' {
		quoteStart := prefixEnd
		quoteCount := 0
		for quoteStart+quoteCount < n && b[quoteStart+quoteCount] == '"' {
			quoteCount++
		}
		if quoteCount >= 3 {
			// Raw string: closes at the same count of consecutive quotes.
			j := quoteStart + quoteCount
			for j < n {
				if b[j] == '"' {
					run := 0
					for j+run < n && b[j+run] == '"' {
						run++
					}
					if run >= quoteCount {
						return j + quoteCount
					}
					j += run
					continue
				}
				j++
			}
			return n
		}
		if prefixEnd != i && (b[i] == '@' || (prefixEnd > i+1 && b[prefixEnd-1] == '@')) {
			// Verbatim string: "" is an escaped quote; a single " closes it.
			j := quoteStart + 1
			for j < n {
				if b[j] == '"' {
					if j+1 < n && b[j+1] == '"' {
						j += 2
						continue
					}
					return j + 1
				}
				j++
			}
			return n
		}
		// Regular or interpolated string; backslash escapes and a raw
		// newline ends an unterminated literal.
		j := quoteStart + 1
		for j < n {
			if b[j] == '\\' {
				j += 2
				continue
			}
			if b[j] == '"' {
				return j + 1
			}
			if b[j] == '\n' {
				return j
			}
			j++
		}
		return n
	}
	// @"..." or $@"..." or @$"..." where prefix detection above also covers
	// the @ before the quote; nothing to do when no quote follows.
	return i
}
