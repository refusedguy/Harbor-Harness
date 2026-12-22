# Harbor.Logging

Serilog-based logging bootstrap for Harbor. Configures sinks (file, console, async), enriches with correlation context, and exposes a diagnostics sink that forwards structured logs into Harbor's in-memory diagnostics panel. It also hosts the thin JSONL session flight recorder.

## Layer

**Infrastructure (cross-cutting).** Used by all app hosts and modules; the Serilog seed depends only on Serilog packages.

## What's in it

| File | Purpose |
|------|---------|
| `LoggerSetup.cs` | `Create(...)` and `CreateWithDiagnostics(...)` factory methods that build Serilog loggers from Harbor config. Also `CleanupOldLogs(...)` for log rotation. |
| `TraceRecorder.cs` | Fail-isolated `ActivityListener` on source `Harbor` (and opt-in `Harbor.Debug`) writing bounded JSONL traces. |
| `TraceRedaction.cs` | Sensitive-key/value redaction and length caps for tool args and verbose tags. |
| `StartupDebug.cs` | Opt-in startup phase marks drained into one `startup` record. |

## Flight recorder

Always-on records cover four coarse spans: `Turn` (`turn`), `LLM.Call` (`llm`), `Tool.Execute` (`tool`) and `Permission.Check` (`permission`). Files live at `$HARBOR_HOME/traces/<session-id>.jsonl` (default `~/.harbor/traces`). Each record carries `ts`, `kind`, `session_id`, `duration_ms`, the kind's fields, and optional `details` when `HARBOR_TRACE_VERBOSE=1`. A bounded channel is drained by one background `Utf8JsonWriter` consumer; full queues drop and count, sink failures disable quietly, and `Dispose` drains and closes files. Tool args redact sensitive keys/secret-shaped values and cap values at 512 chars.

`HARBOR_DEBUG=1` (also `true`, `yes`, `on`; off for unset or `0`) listens to the `Harbor.Debug` activity source and adds bounded, fail-isolated, redacted records without changing the four coarse kinds:

- `startup`: once per process after host build; `phases` (name + elapsed ms), `total_ms`, `heap_bytes`, `working_set_bytes`, `threads`; stored in `startup.jsonl`.
- `ipc`: client/server request/response/error/overflow/reconnect events with `op`, `side`, request/response type names, attempt/delay and redacted error text. Payloads and prompts are never recorded.
- `provider`: per-call HTTP status, TTFT, token/cache counts, `cache_hit_pct`, retry count, `error_kind` enum and redacted error, plus retry events with attempt and error kind. Request bodies and API keys are never recorded.
- `tool`: the existing tool record gains `call_id`, `exit_code` and `error_code` when debug is on; args stay redacted.
- `lsp`: `notify`, `wait`, `timeout` and `diagnostics` events with file, server, `diagnostic_count` and `timed_out`.
- `compaction`: trigger/result/retry events with trigger kind, estimated/actual tokens, savings, pruned messages and retry counts.
- `memory`: per-turn snapshot with `heap_bytes` (`GC.GetTotalMemory`), `working_set_bytes` (RSS/work-set) and `threads`.

Memory fields are bytes; `harbor trace stats` displays MiB (1 MiB = 1024 * 1024 bytes). Trace records never contain API keys, authorization headers, bearer tokens or cookie values; new debug record strings pass through `TraceRedaction`.

`turn` and `llm` records also carry the context-observability fields:
`system_prompt_chars`, `system_prompt_tokens_estimated`, `tool_definition_count`,
`tool_definition_bytes`, `tool_definition_tokens_estimated`,
`skill_catalog_count`, `skill_catalog_chars`, `skill_catalog_tokens_estimated`,
`project_context_tokens_estimated`, `message_history_tokens_estimated`,
`provider_input_tokens_actual`, `context_window`, `reserved_output_tokens`
and `estimated_remaining_budget`. Character/byte lengths, local heuristic
token estimates and provider-reported actual tokens are distinct fields and
are never mixed; no prompt text, schema text or skill text is copied into a
trace record. Fixed overhead is `system_prompt_tokens_estimated +
tool_definition_tokens_estimated`; the skill catalog and project context are
subsets of the system prompt and are not added twice. Compaction charges that
fixed overhead and the output reserve against the window, and a compaction
that cannot bring the view under budget switches the run to strict truncation
instead of retrying indefinitely.

CLI: `harbor trace tail [session-id] [--lines N]` (default 50 lines), `harbor trace errors [session-id]` and `harbor trace stats [session-id]` (cache hit, cost, average TTFT, error counts by kind, peak memory, record/time range and the first request's context breakdown when present).

## Public API summary

- **`TraceRecorder.Start(...)`**, **`ResolveTracesDirectory(...)`**, **`SanitizeSessionId(...)`**: recorder lifecycle and path helpers.
- **`LoggerSetup.Create(ILoggerFactory, HarborConfig, IEventBus?)`**: builds a Serilog logger with file/console/async sinks, correlation enrichment, and optional diagnostics panel sink.
- **`LoggerSetup.CreateWithDiagnostics(...)`**: same as `Create` but also attaches a `DiagnosticsSink` that pushes `LogEventLevel` + category + message into `IDiagnosticsPanel`.
- **`LoggerSetup.CleanupOldLogs(string logDir, int maxFiles = 50)`**: deletes oldest log files when the directory exceeds the limit.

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

`tests/Harbor.Telemetry.Tests/TraceRecorderTests.cs` covers the four kinds, debug flag parsing, opt-in debug records, redaction, `HARBOR_HOME`, failure isolation, bounded drops and shutdown. `tests/Harbor.App.Cli.Tests/TraceVerbTests.cs` covers `tail`, `errors` and `stats`.

## Build

```bash
dotnet build src/Harbor.Logging/Harbor.Logging.csproj
```

## Known limitations

- Log rotation is manual (`CleanupOldLogs`); Serilog's built-in rolling file sink handles retention, but Harbor also sweeps orphaned files.
- Diagnostics panel sink buffers only recent entries (default capacity managed by `InMemoryDiagnosticsPanel`).
- The trace writer keeps one open file per session and does not rotate trace files.
