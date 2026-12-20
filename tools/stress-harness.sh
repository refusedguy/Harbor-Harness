#!/usr/bin/env bash
# Run the deterministic Harbor stress/soak harness scenarios and print one
# JSONL metric record per scenario.
#
# Usage:
#   tools/stress-harness.sh [scenario|all] [iterations]
#
# Environment:
#   HARBOR_STRESS_JSONL=/path/to/metrics.jsonl  also write the JSONL records to a file
#
# The harness lives in tests/Harbor.LoadTests/StressHarness.cs; this wrapper
# only selects the TUnit class so the existing Release test binary is used.
set -euo pipefail

scenario="${1:-all}"
iterations="${2:-32}"
export HARBOR_STRESS_SCENARIO="$scenario"
export HARBOR_STRESS_ITERATIONS="$iterations"

exec dotnet run --project tests/Harbor.LoadTests -c Release --no-build -- \
  --minimum-expected-tests 1 \
  --treenode-filter "/*/*/StressHarnessTests/*"
