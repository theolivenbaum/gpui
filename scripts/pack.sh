#!/usr/bin/env bash
# Builds the NuGet packages of every library under src/ into artifacts/packages (nothing is published).
# Usage: scripts/pack.sh [version]   (default: GpuiVersion in src/Directory.Build.props)
# HarfBuzz.Net, which Gpui.Text depends on, comes from the local feed in packages/ until it is on nuget.org:
# consumers of these packages need that feed too.
set -euo pipefail
cd "$(dirname "$0")/.."
out="artifacts/packages"
rm -rf "$out"
args=(-c Release -o "$out")
if [ $# -gt 0 ]; then
  args+=("-p:GpuiVersion=$1")
fi
for project in src/*/*.csproj; do
  dotnet pack "$project" "${args[@]}"
done
ls -1 "$out"
