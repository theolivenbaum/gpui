#!/usr/bin/env bash
# Runs the C# port and the original Rust GPUI on the same workloads, RUNS times each
# (interleaved to spread machine noise), and writes a comparison to RESULTS.md.
set -euo pipefail
cd "$(dirname "$0")"
RUNS="${RUNS:-3}"
OUT="${OUT:-$(mktemp -d)}"

dotnet build -c Release Gpui.Benchmarks >/dev/null
(cd rust && cargo build --release --quiet)

for i in $(seq 1 "$RUNS"); do
  echo "run $i/$RUNS" >&2
  dotnet Gpui.Benchmarks/bin/Release/net11.0/Gpui.Benchmarks.dll > "$OUT/cs_$i.jsonl"
  rust/target/release/gpui-port-bench > "$OUT/rust_$i.jsonl"
done

dotnet run Compare.cs -- "$OUT" > RESULTS.md
cat RESULTS.md
