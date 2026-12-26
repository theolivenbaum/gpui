#!/usr/bin/env bash
# Runs the C# port and the original Rust GPUI on the same workloads, RUNS times each
# (interleaved to spread machine noise), and writes a comparison to RESULTS.md.
#   RUNS=3        runs per side
#   OUT=dir       where the per-run JSON lines go (default: a temporary directory)
#   RESULTS=file  where the comparison goes (default: RESULTS.md next to this script)
#   SKIP_RUST=1   only the C# side (CI; the Rust column then reads "—")
#   SHARED_PROCESS=1  run all C# benchmarks in one process instead of one process each
set -euo pipefail
cd "$(dirname "$0")"
RUNS="${RUNS:-3}"
OUT="${OUT:-$(mktemp -d)}"
RESULTS="${RESULTS:-RESULTS.md}"
SKIP_RUST="${SKIP_RUST:-}"
mkdir -p "$OUT"

dotnet build -c Release Gpui.Benchmarks >/dev/null
if [ -z "$SKIP_RUST" ]; then
  (cd rust && cargo build --release --quiet)
fi

# Each C# benchmark runs in its own process (as BenchmarkDotNet does): tiered PGO compiles the shared layout and
# paint code for whatever ran first, so in one process a benchmark is timed with code optimized for the previous
# workload (nested_wrap after flex_grid ran ~30% slower than on its own). Set SHARED_PROCESS=1 for the old behavior.
CS=Gpui.Benchmarks/bin/Release/net11.0/Gpui.Benchmarks.dll
mapfile -t NAMES < <(GPUI_BENCH_LIST=1 dotnet "$CS")
for i in $(seq 1 "$RUNS"); do
  echo "run $i/$RUNS" >&2
  if [ -n "${SHARED_PROCESS:-}" ]; then
    dotnet "$CS" > "$OUT/cs_$i.jsonl"
  else
    : > "$OUT/cs_$i.jsonl"
    for name in "${NAMES[@]}"; do
      dotnet "$CS" "$name\$" >> "$OUT/cs_$i.jsonl"
    done
  fi
  if [ -z "$SKIP_RUST" ]; then
    rust/target/release/gpui-port-bench > "$OUT/rust_$i.jsonl"
  fi
done

dotnet run Compare.cs -- "$OUT" > "$RESULTS"
cat "$RESULTS"
