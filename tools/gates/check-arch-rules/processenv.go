package archrules

import (
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"

	"harbor.local/gates/internal/archscan"
)

const (
	envWriteCall         = "Environment.SetEnvironmentVariable("
	envReadCall          = "Environment.GetEnvironmentVariable("
	folderReadCall       = "Environment.GetFolderPath("
	envAttributeLookback = 60
)

var (
	envTypeDeclaration = regexp.MustCompile(
		`^\s*(?:\[[^\]]*\]\s*|public\s+|internal\s+|private\s+|protected\s+|sealed\s+|abstract\s+|static\s+|partial\s+|file\s+|unsafe\s+)*(?:class|record|struct)\s+(?P<name>[A-Za-z_]\w*)`)
	envTestAttribute = regexp.MustCompile(
		`^\s*\[Test(\]|\(|\s|,)`)
	envNotInParallelAttribute = regexp.MustCompile(
		`NotInParallel\s*\(([^)]*)\)`)
	envQuotedKey = regexp.MustCompile(`"([^"]*)"`)
)

var envNeverARestoredValue = map[string]bool{
	"null":    true,
	"true":    true,
	"false":   true,
	"default": true,
}

type parallelism struct {
	IsGlobal bool
	Keys     []string
}

type typeSite struct {
	Project           string
	File              string
	Class             string
	Line              int
	Form              parallelism
	DeclaresTests     bool
	WriteLine         int
	WrittenVariables  []string
	RestoredVariables map[string]bool
	DeclaresEnvRead   bool
}

type envRivalPair struct {
	Project string
	Writer  string
	Reader  string
	Shared  string
}

var envRivalPairs = []envRivalPair{
	{
		Project: "Harbor.Tools.Builtin.Tests",
		Writer:  "McpRemoteTransportTests",
		Reader:  "McpTransportFactoryTests",
		Shared:  "HARBOR_MCP_OAUTH_TOKEN: McpRemoteTransportTests pins it to null so the no-token path is real; McpTransportFactoryTests reaches McpRegistry.GetTransport through registry.InvokeAsync.",
	},
	{
		Project: "Harbor.App.Cli.Tests",
		Writer:  "HostBuilderDiTests",
		Reader:  "McpLoginRunnerTests",
		Shared:  "HARBOR_MCP_CONFIG and HARBOR_HOME: McpLoginRunnerTests points the first at a temp mcp.json; HostBuilderDiTests reaches ToolsCatalog.CreateMcpRegistry through HostBuilder.Build.",
	},
	{
		Project: "Harbor.Config.Tests",
		Writer:  "AuthStoreTests",
		Reader:  "OnboardingWizardTests",
		Shared:  "ANTHROPIC_API_KEY, plus the whole-environment enumeration. Both classes reach AuthStore.ListApiKeysAsync.",
	},
	{
		Project: "Harbor.Config.Tests",
		Writer:  "AuthStoreTests",
		Reader:  "SetupChecklistDetectorTests",
		Shared:  "The whole-environment enumeration from the other direction: AuthStore.ListApiKeysAsync.",
	},
}

type envProcessLifetimeWrite struct {
	Project  string
	Class    string
	Variable string
	Why      string
}

var envProcessLifetimeWrites = []envProcessLifetimeWrite{
	{
		Project:  "Harbor.App.Cli.Tests",
		Class:    "HostBuilderDiTests",
		Variable: "HOME",
		Why:      "Written once in the static Lazy<IHost> shape for the whole process.",
	},
	{
		Project:  "Harbor.App.Cli.Tests",
		Class:    "HostBuilderDiTests",
		Variable: "USERPROFILE",
		Why:      "The Windows half of the same swap; GetFolderPath(UserProfile) uses the user token.",
	},
	{
		Project:  "Harbor.App.Cli.Tests",
		Class:    "HostBuilderDiTests",
		Variable: "HARBOR_HOME",
		Why:      "The third leg of the same swap; HarborPaths reads it directly.",
	},
}

var envWriterFilesTheIssueNamed = []string{
	"tests/Harbor.App.Cli.Tests/CellForgeModuleApproverTests.cs",
	"tests/Harbor.App.Cli.Tests/HostBuilderDiTests.cs",
	"tests/Harbor.App.Cli.Tests/McpLoginRunnerTests.cs",
	"tests/Harbor.App.Cli.Tests/ReplRunnerConfigLoadTests.cs",
	"tests/Harbor.Config.Tests/AuthStoreTests.cs",
	"tests/Harbor.Config.Tests/OnboardingWizardTests.cs",
	"tests/Harbor.Providers.Tests/ProviderConfigTests.cs",
	"tests/Harbor.Tools.Builtin.Tests/McpRemoteTransportTests.cs",
	"tests/Harbor.Tui.CellForge.Tests/SkillFreshnessPanelRegistrationTests.cs",
}

var envClassesThatRestoredNothing = []string{
	"tests/Harbor.App.Cli.Tests/ReplRunnerConfigLoadTests.cs",
	"tests/Harbor.Config.Tests/OnboardingWizardTests.cs",
	"tests/Harbor.Config.Tests/AuthStoreTests.cs",
	"tests/Harbor.Providers.Tests/ProviderConfigTests.cs",
}

func processEnvExcluded(rel string) bool {
	normalised := "/" + strings.ReplaceAll(rel, "\\", "/")
	return strings.Contains(normalised, "/obj/") ||
		strings.Contains(normalised, "/bin/") ||
		strings.Contains(normalised, "/contrib/") ||
		strings.Contains(normalised, "/.worktrees/")
}

func processEnvTypeDeclarationMatch(line string) (string, bool) {
	if !strings.Contains(line, "class") &&
		!strings.Contains(line, "record") &&
		!strings.Contains(line, "struct") {
		return "", false
	}
	match := envTypeDeclaration.FindStringSubmatch(line)
	if match == nil {
		return "", false
	}
	name := match[1]
	return name, name != ""
}

func processEnvLeadingWhitespace(line string) int {
	i := 0
	for i < len(line) && (line[i] == ' ' || line[i] == '\t') {
		i++
	}
	return i
}

func processEnvIdentStart(b byte) bool {
	return (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || b == '_'
}

func processEnvIdentPart(b byte) bool {
	return processEnvIdentStart(b) || (b >= '0' && b <= '9')
}

func processEnvSpace(b byte) bool {
	switch b {
	case ' ', '\t', '\n', '\r', '\f', '\v':
		return true
	}
	return false
}

func processEnvBoundaryChar(b byte) bool {
	return b == '.' || processEnvIdentPart(b)
}

func processEnvAmbientCallAt(line string, pos int) bool {
	return strings.HasPrefix(line[pos:], envReadCall) ||
		strings.HasPrefix(line[pos:], folderReadCall)
}

func processEnvSavedIdentifier(line string) (string, bool) {
	for i := 0; i < len(line); i++ {
		if !processEnvIdentStart(line[i]) {
			continue
		}
		idEnd := i + 1
		for idEnd < len(line) && processEnvIdentPart(line[idEnd]) {
			idEnd++
		}
		k := idEnd
		for k < len(line) && processEnvSpace(line[k]) {
			k++
		}
		if k >= len(line) || line[k] != '=' {
			continue
		}
		k++
		for k < len(line) && processEnvSpace(line[k]) {
			k++
		}
		limit := len(line)
		if semi := strings.IndexByte(line[k:], ';'); semi >= 0 {
			limit = k + semi
		}
		for pos := k; pos < limit; pos++ {
			if !processEnvAmbientCallAt(line, pos) {
				continue
			}
			if pos == 0 || !processEnvBoundaryChar(line[pos-1]) {
				return line[i:idEnd], true
			}
		}
	}
	return "", false
}

func processEnvHasAmbientRead(text string) bool {
	for _, call := range []string{envReadCall, folderReadCall} {
		from := 0
		for {
			index := strings.Index(text[from:], call)
			if index < 0 {
				break
			}
			at := from + index
			if at == 0 || !processEnvBoundaryChar(text[at-1]) {
				return true
			}
			from = at + 1
		}
	}
	return false
}

func processEnvIsAmbientRead(line string) bool {
	if !strings.Contains(line, envReadCall) && !strings.Contains(line, folderReadCall) {
		return false
	}
	return processEnvHasAmbientRead(archscan.StripLiterals(archscan.BlankComments(line)))
}

func processEnvIsEnvWrite(rawLine string) bool {
	if !strings.Contains(rawLine, envWriteCall) {
		return false
	}
	return strings.Contains(
		archscan.StripLiterals(archscan.BlankComments(rawLine)),
		envWriteCall,
	)
}

func processEnvReadArgument(line string, cursor *int) (string, bool) {
	depth := 0
	start := *cursor
	for *cursor < len(line) {
		c := line[*cursor]
		if c == '(' || c == '[' || c == '{' {
			depth++
		} else if c == ')' || c == ']' || c == '}' {
			if depth == 0 {
				break
			}
			depth--
		} else if c == ',' && depth == 0 {
			arg := line[start:*cursor]
			*cursor = *cursor + 1
			return arg, true
		}
		*cursor = *cursor + 1
	}
	if *cursor <= start {
		return "", false
	}
	return line[start:*cursor], true
}

func processEnvUnquote(value string) string {
	if len(value) >= 2 && value[0] == '"' && value[len(value)-1] == '"' {
		return value[1 : len(value)-1]
	}
	return value
}

func processEnvReadWriteArguments(commentStrippedLine string) (string, string) {
	open := strings.Index(commentStrippedLine, envWriteCall)
	if open < 0 {
		return "", ""
	}
	cursor := open + len(envWriteCall)
	name, ok := processEnvReadArgument(commentStrippedLine, &cursor)
	if !ok {
		return "", ""
	}
	value, ok := processEnvReadArgument(commentStrippedLine, &cursor)
	if !ok {
		return name, ""
	}
	return processEnvUnquote(strings.TrimSpace(name)), strings.TrimSpace(value)
}

func processEnvReadTraffic(code []string, from, to int) ([]string, map[string]bool) {
	written := []string{}
	restored := map[string]bool{}

	saved := map[string]bool{}
	for i := from; i < to && i < len(code); i++ {
		if id, ok := processEnvSavedIdentifier(code[i]); ok {
			saved[id] = true
		}
	}

	for i := from; i < to && i < len(code); i++ {
		if !processEnvIsEnvWrite(code[i]) {
			continue
		}
		name, value := processEnvReadWriteArguments(code[i])
		if name == "" {
			continue
		}
		if !containsString(written, name) {
			written = append(written, name)
		}
		if saved[value] && !envNeverARestoredValue[value] && containsString(written, name) {
			restored[name] = true
		}
	}
	return written, restored
}

func containsString(values []string, want string) bool {
	for _, value := range values {
		if value == want {
			return true
		}
	}
	return false
}

func processEnvReadParallelism(code []string, declarationIndex int) parallelism {
	floor := declarationIndex - envAttributeLookback
	if floor < 0 {
		floor = 0
	}
	depth := 0
	var run []string
	for i := declarationIndex - 1; i >= floor; i-- {
		trimmed := strings.TrimSpace(code[i])
		insideAttribute := depth > 0
		depth += strings.Count(trimmed, "[") - strings.Count(trimmed, "]")
		inRun := insideAttribute ||
			trimmed == "" ||
			strings.HasPrefix(trimmed, "///") ||
			strings.HasPrefix(trimmed, "//") ||
			strings.HasPrefix(trimmed, "/*") ||
			strings.HasPrefix(trimmed, "*/") ||
			strings.HasPrefix(trimmed, "*") ||
			strings.HasPrefix(trimmed, "[")
		if !inRun {
			break
		}
		run = append(run, trimmed)
	}
	if len(run) == 0 {
		return parallelism{}
	}

	text := strings.Join(run, "\n")
	var keys []string
	for _, attribute := range envNotInParallelAttribute.FindAllStringSubmatch(text, -1) {
		arguments := attribute[1]
		if strings.TrimSpace(arguments) == "" {
			return parallelism{IsGlobal: true}
		}
		for _, key := range envQuotedKey.FindAllStringSubmatch(arguments, -1) {
			value := key[1]
			if !containsString(keys, value) {
				keys = append(keys, value)
			}
		}
	}
	if len(keys) > 0 {
		return parallelism{Keys: keys}
	}
	if strings.Contains(text, "NotInParallel") {
		return parallelism{IsGlobal: true}
	}
	return parallelism{}
}

func processEnvDeclaresTestMethods(code []string, from, to int) bool {
	for i := from; i < to && i < len(code); i++ {
		if envTestAttribute.MatchString(code[i]) {
			return true
		}
	}
	return false
}

func processEnvFirstEnvWriteBetween(code []string, from, to int) int {
	for i := from; i < to && i < len(code); i++ {
		if processEnvIsEnvWrite(code[i]) {
			return i + 1
		}
	}
	return 0
}

func processEnvDeclaresEnvRead(code []string, from, to int) bool {
	for i := from; i < to && i < len(code); i++ {
		if processEnvIsAmbientRead(code[i]) {
			return true
		}
	}
	return false
}

func processEnvProjects(snap *archscan.Snapshot) []string {
	entries, err := os.ReadDir(filepath.Join(snap.Root(), "tests"))
	if err != nil {
		return nil
	}
	var names []string
	for _, entry := range entries {
		if !entry.IsDir() {
			continue
		}
		if entry.Name() == "" {
			continue
		}
		names = append(names, entry.Name())
	}
	sort.Strings(names)
	return names
}

func processEnvTypes(snap *archscan.Snapshot) ([]typeSite, error) {
	allPaths, err := snap.TestCsFiles()
	if err != nil {
		return nil, err
	}
	var all []typeSite
	for _, project := range processEnvProjects(snap) {
		prefix := "tests/" + project + "/"
		var files []string
		for _, rel := range allPaths {
			if !strings.HasPrefix(rel, prefix) || processEnvExcluded(rel) {
				continue
			}
			files = append(files, rel)
		}
		for _, rel := range files {
			view, ok := snap.File(rel)
			if !ok {
				continue
			}
			code := view.StrippedReadLineLines()
			if len(code) != view.RawLineCount() {
				continue
			}

			type declaration struct {
				index  int
				column int
				name   string
			}
			var declarations []declaration
			for i, line := range code {
				if name, ok := processEnvTypeDeclarationMatch(line); ok {
					declarations = append(declarations, declaration{
						index:  i,
						column: processEnvLeadingWhitespace(line),
						name:   name,
					})
				}
			}

			for t := 0; t < len(declarations); t++ {
				if declarations[t].column != 0 {
					continue
				}
				start := declarations[t].index
				end := len(code)
				for u := t + 1; u < len(declarations); u++ {
					if declarations[u].column == 0 {
						end = declarations[u].index
						break
					}
				}

				written, restored := processEnvReadTraffic(code, start, end)
				all = append(all, typeSite{
					Project:           project,
					File:              rel,
					Class:             declarations[t].name,
					Line:              start + 1,
					Form:              processEnvReadParallelism(code, start),
					DeclaresTests:     processEnvDeclaresTestMethods(code, start, end),
					WriteLine:         processEnvFirstEnvWriteBetween(code, start, end),
					WrittenVariables:  written,
					RestoredVariables: restored,
					DeclaresEnvRead:   processEnvDeclaresEnvRead(code, start, end),
				})
			}
		}
	}
	return all, nil
}

func processEnvWriters(types []typeSite) []typeSite {
	var writers []typeSite
	for _, site := range types {
		if site.WriteLine > 0 && site.DeclaresTests {
			writers = append(writers, site)
		}
	}
	return writers
}

func processEnvTypesInProject(types []typeSite, project string) []typeSite {
	var out []typeSite
	for _, site := range types {
		if site.Project == project {
			out = append(out, site)
		}
	}
	return out
}

func processEnvIsRestored(site typeSite) bool {
	if len(site.WrittenVariables) == 0 {
		return false
	}
	for _, variable := range site.WrittenVariables {
		if !site.RestoredVariables[variable] {
			return false
		}
	}
	return true
}

func processEnvUnrestoredVariables(site typeSite) []string {
	var out []string
	for _, variable := range site.WrittenVariables {
		if !site.RestoredVariables[variable] {
			out = append(out, variable)
		}
	}
	return out
}

func processEnvIsProcessLifetime(site typeSite) bool {
	unrestored := processEnvUnrestoredVariables(site)
	if len(unrestored) == 0 {
		return false
	}
	for _, variable := range unrestored {
		matched := false
		for _, row := range envProcessLifetimeWrites {
			if row.Project == site.Project && row.Class == site.Class && row.Variable == variable {
				matched = true
				break
			}
		}
		if !matched {
			return false
		}
	}
	return true
}

func processEnvHolds(a, b parallelism) bool {
	if a.IsGlobal || b.IsGlobal {
		return true
	}
	for _, left := range a.Keys {
		for _, right := range b.Keys {
			if left == right {
				return true
			}
		}
	}
	return false
}

func processEnvDescribe(form parallelism) string {
	if form.IsGlobal {
		return "NotInParallel (the bare form — completely alone)"
	}
	if len(form.Keys) > 0 {
		return "NotInParallel(" + strings.Join(form.Keys, ", ") + ")"
	}
	return "no [NotInParallel] at all"
}

func processEnvCountEnvWritesOf(snap *archscan.Snapshot, site typeSite, variable string) int {
	view, ok := snap.File(site.File)
	if !ok {
		return 0
	}
	lines := archscan.SplitLikeReadLine(view.Text())
	code := strings.Split(archscan.BlankComments(strings.Join(lines, "\n")), "\n")
	count := 0
	for _, line := range code {
		if !processEnvIsEnvWrite(line) {
			continue
		}
		name, _ := processEnvReadWriteArguments(line)
		if name == variable {
			count++
		}
	}
	return count
}

func processEnvTestSourceFiles(snap *archscan.Snapshot) []string {
	allPaths, err := snap.TestCsFiles()
	if err != nil {
		return nil
	}
	projects := processEnvProjects(snap)
	known := map[string]bool{}
	for _, project := range projects {
		known["tests/"+project+"/"] = true
	}
	var files []string
	for _, rel := range allPaths {
		if processEnvExcluded(rel) {
			continue
		}
		for prefix := range known {
			if strings.HasPrefix(rel, prefix) {
				files = append(files, rel)
				break
			}
		}
	}
	sort.Strings(files)
	return files
}

func evaluateProcessEnv(snap *archscan.Snapshot) ([]string, error) {
	types, err := processEnvTypes(snap)
	if err != nil {
		return nil, err
	}
	writers := processEnvWriters(types)
	var findings []string

	// Rule (1): every writer carries a parallelism form.
	for _, site := range writers {
		if site.Form.IsGlobal || len(site.Form.Keys) > 0 {
			continue
		}
		findings = append(findings, fmt.Sprintf(
			"[process-env] %s:%d — %s holds a [Test] method and calls %s) but carries no [NotInParallel] form",
			site.File, site.WriteLine, site.Class, envWriteCall))
	}

	// Rule (2): declared writer/reader pairs hold intersecting keys.
	for _, pair := range envRivalPairs {
		projectTypes := processEnvTypesInProject(types, pair.Project)
		if len(projectTypes) == 0 {
			findings = append(findings, fmt.Sprintf(
				"[process-env] %s — the rival table names this project but no source in it could be scanned",
				pair.Project))
			continue
		}
		var writer, reader *typeSite
		for i := range projectTypes {
			if projectTypes[i].Class == pair.Writer && writer == nil {
				writer = &projectTypes[i]
			}
			if projectTypes[i].Class == pair.Reader && reader == nil {
				reader = &projectTypes[i]
			}
		}
		if writer == nil {
			findings = append(findings, fmt.Sprintf(
				"[process-env] %s — the rival table names %s as the writer and no such type was found",
				pair.Project, pair.Writer))
		}
		if reader == nil {
			findings = append(findings, fmt.Sprintf(
				"[process-env] %s — the rival table names %s as the reader and no such type was found",
				pair.Project, pair.Reader))
		}
		if writer == nil || reader == nil {
			continue
		}
		if processEnvHolds(writer.Form, reader.Form) {
			continue
		}
		findings = append(findings, fmt.Sprintf(
			"[process-env] %s / %s — %s writes and %s reads the same process state in %s, and their [NotInParallel] declarations do not intersect: writer [%s], reader [%s]; they share %s",
			writer.File, reader.File, pair.Writer, pair.Reader, pair.Project,
			processEnvDescribe(writer.Form), processEnvDescribe(reader.Form), pair.Shared))
	}

	// Rule (3): every writer restores the variables it wrote, or is declared process-lifetime.
	for _, site := range writers {
		if processEnvIsRestored(site) || processEnvIsProcessLifetime(site) {
			continue
		}
		unrestored := processEnvUnrestoredVariables(site)
		findings = append(findings, fmt.Sprintf(
			"[process-env] %s:%d — %s writes %s and never restores it to a value it read (pins %d variable(s) from line %d)",
			site.File, site.WriteLine, site.Class, strings.Join(unrestored, ", "),
			len(site.WrittenVariables), site.WriteLine))
	}

	// Process-lifetime exemptions are closed in both directions.
	seen := map[string]bool{}
	var stale []string
	for _, row := range envProcessLifetimeWrites {
		var site *typeSite
		for i := range writers {
			if writers[i].Project == row.Project && writers[i].Class == row.Class {
				site = &writers[i]
				break
			}
		}
		if site == nil {
			for i := range types {
				if types[i].Project == row.Project && types[i].Class == row.Class {
					site = &types[i]
					break
				}
			}
		}
		if site == nil {
			stale = append(stale, fmt.Sprintf("%s/%s — named in the process-lifetime table and no such type was found", row.Project, row.Class))
			continue
		}
		key := row.Project + "/" + row.Class + "/" + row.Variable
		if seen[key] {
			stale = append(stale, key+" — listed twice")
		}
		seen[key] = true
		writes := processEnvCountEnvWritesOf(snap, *site, row.Variable)
		if writes != 1 {
			stale = append(stale, fmt.Sprintf(
				"%s/%s — the table says %s is a one-shot write, and it is written %d times",
				row.Project, row.Class, row.Variable, writes))
		}
		if processEnvIsRestored(*site) {
			stale = append(stale, fmt.Sprintf(
				"%s/%s — exempted as never restoring, and it now restores %s",
				row.Project, row.Class, strings.Join(site.WrittenVariables, ", ")))
		}
	}
	for _, problem := range stale {
		findings = append(findings, fmt.Sprintf("[process-env] process-lifetime table: %s", problem))
	}
	if len(seen) != len(envProcessLifetimeWrites) {
		findings = append(findings, fmt.Sprintf(
			"[process-env] process-lifetime table has a duplicate row (%d unique of %d)",
			len(seen), len(envProcessLifetimeWrites)))
	}

	// Non-vacuity: the walk still reaches the writer set and no architecture rule prose.
	testFiles := processEnvTestSourceFiles(snap)
	if len(testFiles) <= 500 {
		findings = append(findings, fmt.Sprintf(
			"[process-env] non-vacuity: scanned %d test source files, floor is > 500", len(testFiles)))
	}
	writerFiles := map[string]bool{}
	for _, site := range writers {
		writerFiles[site.File] = true
	}
	if len(writerFiles) < 8 {
		findings = append(findings, fmt.Sprintf(
			"[process-env] non-vacuity: found %d writer file(s), floor is 8", len(writerFiles)))
	}
	for _, named := range envWriterFilesTheIssueNamed {
		if !writerFiles[named] {
			findings = append(findings, fmt.Sprintf(
				"[process-env] non-vacuity: named writer %s is not in the derived writer set", named))
		}
	}
	for file := range writerFiles {
		if strings.Contains(file, "Harbor.Architecture.Tests") {
			findings = append(findings, fmt.Sprintf(
				"[process-env] non-vacuity: %s must not be a writer (literal/comment stripping regressed)", file))
		}
	}

	for _, restoredNothing := range envClassesThatRestoredNothing {
		if !writerFiles[restoredNothing] {
			findings = append(findings, fmt.Sprintf(
				"[process-env] non-vacuity: %s was a writer and is not in the derived writer set", restoredNothing))
		}
	}

	cleanCount := 0
	hasHostBuilder := false
	hasTuiMode := false
	for _, site := range writers {
		if processEnvIsRestored(site) || processEnvIsProcessLifetime(site) {
			cleanCount++
			if site.Class == "HostBuilderDiTests" {
				hasHostBuilder = true
			}
			if site.Class == "TuiModeTests" {
				hasTuiMode = true
			}
			continue
		}
		if site.Class == "ReplRunnerConfigLoadTests" ||
			site.Class == "McpRemoteTransportTests" {
			findings = append(findings, fmt.Sprintf(
				"[process-env] non-vacuity: %s restores its values and must not be reported", site.Class))
		}
		if !site.DeclaresEnvRead {
			continue
		}
		findings = append(findings, fmt.Sprintf(
			"[process-env] %s is reported by rule (3) yet declares an env read", site.Class))
	}
	if cleanCount < 8 {
		findings = append(findings, fmt.Sprintf(
			"[process-env] non-vacuity: only %d writer(s) restore or are process-lifetime, floor is 8", cleanCount))
	}
	if !hasHostBuilder {
		findings = append(findings, "[process-env] non-vacuity: HostBuilderDiTests is not accepted by the process-lifetime table")
	}
	if !hasTuiMode {
		findings = append(findings, "[process-env] non-vacuity: TuiModeTests is not accepted as a restoring writer")
	}

	return findings, nil
}
