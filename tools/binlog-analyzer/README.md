# binlog-analyzer

Read-only analyzer for MSBuild binary logs (`.binlog`, format v18 or newer). It parses the gzip-compressed binary log directly with the Go standard library, without the .NET SDK or MSBuild assemblies, and reports incremental-build evidence.

## Build and test

```bash
cd tools/binlog-analyzer
go test ./...
go vet ./...
go build ./...
```

Build a static linux-x64 binary:

```bash
CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build -trimpath -ldflags="-buildid= -s -w" -o ../../dist/binlog-analyzer-linux-x64 .
```

## Usage

```bash
binlog-analyzer [flags] <file.binlog>

  -json            emit the full structured report as JSON
  -format string   output format: text (default) or json
```

The default text output is a concise summary. `-json` or `-format json` writes the full report with stable field names for scripts and CI job summaries.

Examples:

```bash
binlog-analyzer msbuild-build.binlog
binlog-analyzer -json msbuild-build.binlog > build-report.json
binlog-analyzer -format json aot-publish.binlog | jq '.core_compile | length'
```

## What it extracts

- Format header and parser diagnostics: string and name-value-list counts, record counts by kind, parse errors, bad string references, bad dictionary references, unknown records.
- Build duration from `BuildStarted` and `BuildFinished`.
- `CoreCompile` project set with duration, start offset, target framework, configuration, `ProduceReferenceAssembly`, `/refout` path, `/out` path, analyzer count and analyzer paths, build reason, and the incremental reason attached to the target build.
- Target skips from `TargetSkipped` events with skip reason counts and compile-related skipped targets.
- Incremental evidence from MSBuild messages: `Building target "..." completely|partially`, `Input file "..." is newer than output file "..."`, `Output file "..." does not exist`, and `Skipping target "..." because ...`.
- Reference assembly clues: `ProduceReferenceAssembly` values from evaluated project properties, Csc `/refout` and `/out` paths, and newer-input or missing-output messages whose paths mention `refint` or `referenceassembly`.
- Csc and `ResolveAssemblyReference` task timing, per-project Csc rows, task statistics, and analyzer usage from Csc command lines. The Csc duration is the envelope that includes analyzer and generator time; MSBuild does not emit a separate analyzer timing event unless the compiler's own report is enabled.
- Project, target, and task statistics.

The JSON report contains the full lists. The text summary limits long lists to its first entries for readability and says when it truncates them.

## Format support

The parser follows `BuildEventArgsReader` and `BuildEventArgsWriter` from `dotnet/msbuild` for binary log format v28. It rejects logs older than v18 and reports recoverable record parse errors in diagnostics instead of losing stream synchronization, because every event record carries its own length. Auxiliary `String`, `NameValueList`, and `ProjectImportArchive` records are consumed as the stream is read.

Supported event payloads are `BuildStarted`, `BuildFinished`, `ProjectStarted`, `ProjectFinished`, `ProjectEvaluationFinished`, `TargetStarted`, `TargetFinished`, `TaskStarted`, `TaskFinished`, `Message`, `CriticalBuildMessage`, `TaskCommandLine`, and `TargetSkipped`. Other event payloads are skipped by their length prefix and counted in the diagnostics.

## Limits

- The analyzer reads the log only. It does not build, restore, or modify a tree.
- Analyzer timing is the Csc task envelope, not per-analyzer seconds. Per-analyzer timing requires the compiler report analyzer switch in the captured build.
- The text summary prints the full `CoreCompile` list, while skipped target lists and long newer-input lists are capped; the JSON output has all entries.
