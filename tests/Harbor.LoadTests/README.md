# Harbor.LoadTests — concurrent multi-session matrix (#420)

In-process load suite: the real agent stack (shared `AgentLoop` singleton,
shared `InMemoryEventBus`, real OpenAI-compatible HTTP client over SSE)
against one `MockLlmServer` in echo mode, with `sessionCount × agentsPerSession`
concurrent agent runs.

Files:

- [MultiSessionLoadTests.cs](MultiSessionLoadTests.cs) — the matrix itself.
- [MultiSessionLoadHarness.cs](MultiSessionLoadHarness.cs) — stack composition
  plus the `LoadStoreBackend` switch (`memory` / `jsonl` / `sqlite`).
- [LoadTestFakes.cs](LoadTestFakes.cs) — the load harness's own composition
  facts and the two doubles that are load-specific: the mock-model catalogue
  and the store-backed session context. Everything else the harness needs
  (the provider registry, the never-compacting compaction service, the
  rate-limited client and its token bucket) is the shared kit's
  (`Harbor.TestKit.Support`), since #1825.

## Shape

Session shapes `1×1` and `10×3` run on every PR; `50×1` and `100×1` run only
under `HARBOR_LOAD=1`. The store axis repeats the small shape (`4×1`) on all
three backends every run, and the `50×1` shape on the file-backed backends
under `HARBOR_LOAD=1`. Every leg asserts the same invariants: all runs
complete, every agent start has a matching end (no EventBus deadlock), the
token bucket admits every run exactly once without exceeding capacity, the
persisted transcript alternates user/assistant with byte-exact echo hashes,
and every message and turn event carries its run's `SessionId`.

## Determinism

The only pacing is the refund-on-completion `TokenBucketRateLimiter` (the
shared kit's) and the mock server's chunk-delay dilation. The harness never
sleeps on real time, so results do not depend on core count or runner
neighbours.

## Budgets are relative, never absolute

An absolute wall-clock threshold on a shared CI runner measures the runner,
not the code. The scaling leg therefore gates only machine-independent counts
(doubling sessions from 4 to 8 inside one run must exactly double admitted
runs, with every start matched by an end) and prints both stopwatches
report-only — at a ~10 ms leg scale the time ratio itself measures the runner
(CI run 37956923400 read 9.6 ms vs 49.3 ms, ratio 5.16; tracked as #1059).
The `[Timeout]` values are liveness tripwires — a deadlock must fail, not
hang — not budgets. See also
[docs/TESTING.md](../../docs/TESTING.md).

## Run commands

```bash
# Fast shapes only (what PR CI runs)
dotnet run --project tests/Harbor.LoadTests -c Release -- --minimum-expected-tests 1

# Full matrix including the heavy shapes
HARBOR_LOAD=1 dotnet run --project tests/Harbor.LoadTests -c Release -- --minimum-expected-tests 1
```

## Stress/soak harness

`StressHarness.cs` drives five deterministic scenarios (`streaming-bursts`,
`frame-ticks-render`, `event-bus-bursts`, `ipc-reconnect`,
`storage-appends-reads`) and emits one JSONL metric record per scenario:
duration, process allocated bytes, heap/RSS/peak RSS, GC counters, and
Linux I/O/cgroup fields when available. `StressHarnessTests.cs` pins the
scenario shapes and correctness; the wrapper selects only that class:

```bash
tools/stress-harness.sh all 32
HARBOR_STRESS_JSONL=/tmp/harbor-stress.jsonl tools/stress-harness.sh all 64
```

Scenarios are sized by `HARBOR_STRESS_ITERATIONS` (default 32 in the
wrapper, 8 in the test). There is no wall-clock assertion; CI checks
correctness and JSONL shape only. The harness is isolated from the
benchmark and perf gates (see [docs/BENCHMARKS.md](../../docs/BENCHMARKS.md)).
