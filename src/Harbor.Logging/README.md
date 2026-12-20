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
| `ProcessMetrics.cs` | Fail-safe cross-platform process/OS metrics snapshot: Linux `/proc` + cgroup v2 plus portable `Process`/GC fallback. |

## Flight recorder

Always-on records cover four coarse spans: `Turn` (`turn`), `LLM.Call` (`llm`), `Tool.Execute` (`tool`) and `Permission.Check` (`permission`). Files live at `$HARBOR_HOME/traces/<session-id>.jsonl` (default `~/.harbor/traces`). Each record carries `ts`, `kind`, `session_id`, `duration_ms`, the kind's fields, and optional `details` when `HARBOR_TRACE_VERBOSE=1`. A bounded channel is drained by one background `Utf8JsonWriter` consumer; full queues drop and count, sink failures disable quietly, and `Dispose` drains and closes files. Tool args redact sensitive keys/secret-shaped values and cap values at 512 chars.

`HARBOR_DEBUG=1` (also `true`, `yes`, `on`; off for unset or `0`) listens to the `Harbor.Debug` activity source and adds bounded, fail-isolated, redacted records without changing the four coarse kinds:

- `startup`: once per process after host build; `phases` (name + elapsed ms), `total_ms` and the process/OS metrics snapshot below; stored in `startup.jsonl`.
- `ipc`: client/server request/response/error/overflow/reconnect events with `op`, `side`, request/response type names, attempt/delay and redacted error text. Payloads and prompts are never recorded.
- `provider`: per-call HTTP status, TTFT, token/cache counts, `cache_hit_pct`, retry count, `error_kind` enum and redacted error, plus retry events with attempt and error kind. Request bodies and API keys are never recorded.
- `tool`: the existing tool record gains `call_id`, `exit_code` and `error_code` when debug is on; args stay redacted.
- `lsp`: `notify`, `wait`, `timeout` and `diagnostics` events with file, server, `diagnostic_count` and `timed_out`.
- `compaction`: trigger/result/retry events with trigger kind, estimated/actual tokens, savings, pruned messages and retry counts.
- `memory`: per-turn snapshot with `turn_id`, `heap_bytes` (`GC.GetTotalMemory`), `working_set_bytes` (RSS/work-set), `threads` and the process/OS fields below.
- `system`: spot snapshot of the same process/OS fields, emitted from a `Harbor.Debug` activity named `system`.

Process/OS snapshot fields (written only when the platform/file supplies them; missing fields are omitted):

- memory: `heap_bytes`, `working_set_bytes`, `peak_working_set_bytes`, `private_bytes`, `threads`, `rss_anon_bytes`, `rss_file_bytes`, `swap_bytes`;
- Linux `/proc/self/io`: `io_read_bytes`, `io_write_bytes`, `io_rchar_bytes`, `io_wchar_bytes`, `io_read_ops`, `io_write_ops`, `major_page_faults`; `/proc/self/status`: context switches (`context_switches_voluntary`, `context_switches_involuntary`);
- GC: `gc_allocated_bytes`, `gc_pause_ms`, `gc_gen0_collections`, `gc_gen1_collections`, `gc_gen2_collections`;
- cgroup v2: `cgroup_memory_current_bytes`, `cgroup_memory_peak_bytes`, `cgroup_memory_swap_bytes` and `memory.stat` `anon`/`file`/`kernel`/`slab`/`slab_reclaimable` as `cgroup_memory_anon_bytes`, `cgroup_memory_file_bytes`, `cgroup_memory_kernel_bytes`, `cgroup_memory_slab_bytes`, `cgroup_memory_reclaimable_bytes`.

`ProcessMetrics.Capture()` is bounded (max 64 KiB per pseudo-file), uses no reflection or external packages, and catches every failure so callers always receive a snapshot. The Linux reader parses `/proc/self/io`, `/proc/self/status` and cgroup v2 memory files; Windows/macOS and any unreadable Linux file fall back to `System.Diagnostics.Process` and GC counters. Capture only runs when `HARBOR_DEBUG` is enabled.

Memory fields are bytes; GC pause is milliseconds; `harbor trace stats` displays MiB (1 MiB = 1024 * 1024 bytes) and also reports current vs peak memory, peak RSS, I/O bytes, GC pause/allocated/collection counts and cgroup values when present. Trace records never contain API keys, authorization headers, bearer tokens or cookie values; new debug record strings pass through `TraceRedaction`.

CLI: `harbor trace tail [session-id] [--lines N]` (default 50 lines), `harbor trace errors [session-id]` and `harbor trace stats [session-id]` (cache hit, cost, average TTFT, error counts by kind, peak/current memory, peak RSS, I/O bytes, GC paused/allocated counts, cgroup memory and record/time range).

## Public API summary

- **`TraceRecorder.Start(...)`**, **`ResolveTracesDirectory(...)`**, **`SanitizeSessionId(...)`**: recorder lifecycle and path helpers.
- **`ProcessMetrics.Capture()`**: fail-safe process/OS metrics snapshot (never throws; missing fields are null).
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

`tests/Harbor.Telemetry.Tests/TraceRecorderTests.cs` covers the four kinds, debug flag parsing, opt-in debug records, redaction, `HARBOR_HOME`, failure isolation, bounded drops and shutdown. `tests/Harbor.Telemetry.Tests/ProcessMetricsTests.cs` drives `/proc/self/io`, `/proc/self/status` and cgroup v2 parsing with fixture strings and covers malformed input and the portable fallback. `tests/Harbor.App.Cli.Tests/TraceVerbTests.cs` covers `tail`, `errors` and `stats`, including current/peak memory, I/O, GC and cgroup output.

## Build

```bash
dotnet build src/Harbor.Logging/Harbor.Logging.csproj
```

## Known limitations

- Log rotation is manual (`CleanupOldLogs`); Serilog's built-in rolling file sink handles retention, but Harbor also sweeps orphaned files.
- Diagnostics panel sink buffers only recent entries (default capacity managed by `InMemoryDiagnosticsPanel`).
- The trace writer keeps one open file per session and does not rotate trace files.
