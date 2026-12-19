#!/usr/bin/env bash
# Runs the C# port and the original Rust GPUI on the same workloads, RUNS times each
# (interleaved to spread machine noise), and writes a comparison to RESULTS.md.
#   RUNS=3        runs per side
#   OUT=dir       where the per-run JSON lines go (default: a temporary directory)
#   RESULTS=file  where the comparison goes (default: RESULTS.md next to this script)
#   SKIP_RUST=1   only the C# side (CI; the Rust column then reads "—")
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

for i in $(seq 1 "$RUNS"); do
  echo "run $i/$RUNS" >&2
  dotnet Gpui.Benchmarks/bin/Release/net11.0/Gpui.Benchmarks.dll > "$OUT/cs_$i.jsonl"
  if [ -z "$SKIP_RUST" ]; then
    rust/target/release/gpui-port-bench > "$OUT/rust_$i.jsonl"
  fi
done

dotnet run Compare.cs -- "$OUT" > "$RESULTS"
cat "$RESULTS"
