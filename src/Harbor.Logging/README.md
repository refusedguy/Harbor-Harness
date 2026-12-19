# Harbor.Logging

Serilog-based logging bootstrap for Harbor plus a thin session flight recorder. The bootstrap configures sinks (file, console, async), enriches with correlation context, and exposes a diagnostics sink that forwards structured logs into Harbor's in-memory diagnostics panel. The flight recorder turns four coarse `Harbor` activity spans into bounded JSONL session traces.

## Layer

**Infrastructure (cross-cutting).** Used by app hosts and modules; the Serilog bootstrap depends only on Serilog packages.

## What's in it

| File | Purpose |
|------|---------|
| `LoggerSetup.cs` | `Create(...)` and `CreateWithDiagnostics(...)` factory methods that build Serilog loggers from Harbor config. Also `CleanupOldLogs(...)` for log rotation. |
| `TraceRecorder.cs` | `TraceRecorder.Start(...)` attaches a fail-isolated `ActivityListener` on source `Harbor` and writes turn, LLM, tool and permission JSONL events through one bounded channel and background writer. |
| `TraceRedaction.cs` | Sensitive-key and secret-shaped value redaction plus value-length capping for tool arguments and verbose tags. |

## Public API summary

- **`LoggerSetup.Create(...)`**: builds a Serilog logger with file/console/async sinks.
- **`LoggerSetup.CreateWithDiagnostics(...)`**: same as `Create` but also attaches a `DiagnosticsSink` that pushes `LogEventLevel` + category + message into `IDiagnosticsPanel`.
- **`LoggerSetup.CleanupOldLogs(string logDir, int maxFiles = 50)`**: deletes oldest log files when the directory exceeds the limit.
- **`TraceRecorder.Start(string? harborHome = null, int capacity = 256)`**: starts the flight recorder for the process. Never throws: an unwritable traces path leaves it inert.
- **`TraceRecorder.ResolveTracesDirectory(string? harborHome = null)`**: resolves `<harbor-home>/traces`, honoring `HARBOR_HOME` with the same semantics as `HarborPaths.GetHarborHome()`.
- **`TraceRecorder.SanitizeSessionId(string? sessionId)`**: turns a session id into a single safe filename component.

## Flight recorder

`Harbor.Logging` attaches a `System.Diagnostics.ActivityListener` that listens only to source name `Harbor` and records only these four coarse span names:

| Kind | Operation name | Fields |
|------|----------------|--------|
| `turn` | `Turn` | `turn_id`, `model`, `duration_ms`, `stop_reason`, token totals, optional `cost_usd`, `error` |
| `llm` | `LLM.Call` | `provider`, `model`, token totals, optional `cost_usd`, `ttft_ms`, `retries`, `http_status`, `error`, `duration_ms` |
| `tool` | `Tool.Execute` | `name`, redacted/truncated `args`, `duration_ms`, `outcome`, `error` |
| `permission` | `Permission.Check` | `name`, `decision` (`allow`/`ask`/`deny`), exact `policy` source (ruleset rule, safety policy, overlay, persisted rule or asker path) |

Other spans on the source, streaming deltas, render frames and per-token work are ignored. Every record carries `ts`, `kind` and `session_id`. Files live at `$HARBOR_HOME/traces/<session-id>.jsonl` (default `~/.harbor/traces`).

The listener callback only maps the event and calls `TryWrite` on a bounded channel. A single background consumer appends JSON lines with `Utf8JsonWriter`, flushes, and disables itself quietly on any sink failure. When the channel is full the record is dropped and counted. `Dispose` stops the listener, completes the channel and waits for the consumer to drain and close the files. Tool arguments pass through `TraceRedaction`: sensitive keys such as `api_key`, `password` and `authorization` become `[redacted]`, secret-shaped values are redacted under benign keys, and long values are capped at 512 characters.

Set `HARBOR_TRACE_VERBOSE=1` to attach the remaining span tags under `details` on the same four event kinds.

## CLI usage

```bash
harbor trace tail [session-id] [--lines N]
harbor trace errors [session-id]
```

`tail` prints the last 50 lines of the latest or named session trace by default; `--lines N` (`-n`) changes the count. `errors` summarizes failed turns, failed LLM calls, failed tools and denied permissions from the latest or named trace.

## Dependencies

| Package | Purpose |
|---------|---------|
| `Serilog` | Core logging API |
| `Serilog.Extensions.Hosting` | `ILoggerFactory` integration |
| `Serilog.Sinks.File` | Rolling file sink |
| `Serilog.Sinks.Console` | Console sink |
| `Serilog.Sinks.Async` | Async wrapper for other sinks |
| `Microsoft.Extensions.Logging.Abstractions` | `ILoggerFactory` / `ILogger` contracts |

## Tests

`tests/Harbor.Telemetry.Tests/TraceRecorderTests.cs` covers the four coarse event kinds, redaction and truncation, `HARBOR_HOME` resolution, writer failure isolation, bounded queue drops and clean shutdown. `tests/Harbor.App.Cli.Tests/TraceVerbTests.cs` covers the `tail` and `errors` commands.

## Build

```bash
dotnet build src/Harbor.Logging/Harbor.Logging.csproj
```

## Known limitations

- Log rotation is manual (`CleanupOldLogs`); Serilog's built-in rolling file sink handles retention, but Harbor also sweeps orphaned files.
- Diagnostics panel sink buffers only recent entries (default capacity managed by `InMemoryDiagnosticsPanel`).
- The trace writer keeps one open file per session seen during the process and does not rotate trace files.
