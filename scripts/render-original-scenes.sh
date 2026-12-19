#!/usr/bin/env bash
# Renders the original Rust GPUI's visual test scenes (crates/gpui_visual_tests in .references/gpui)
# at 1x on the light backdrop and imports them into tests/Gpui.VisualTests/Original, which
# OriginalParityTests compares the port's renders with.
#
# Needs a Rust toolchain and a Vulkan device (lavapipe works). The Cargo build goes to
# CARGO_TARGET_DIR (default: a directory outside the repository), so nothing is written under
# .references except the gitignored CJK font the scenes need. After running, look at the changed
# images, run the visual tests and update OriginalBudgets.cs with the shares they report.
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
export CARGO_TARGET_DIR="${CARGO_TARGET_DIR:-${TMPDIR:-/tmp}/gpui-original-scenes-target}"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

bash "$repo/.references/gpui/crates/gpui_visual_tests/fonts/fetch-cjk-font.sh"
(
  cd "$repo/.references/gpui"
  cargo run -p gpui_visual_tests --features test-support --release --bin render_scenes -- \
    --out "$out" --scale 1 --backdrop light
)

export PATH="${DOTNET_ROOT:-$HOME/.dotnet}:$PATH"
GPUI_IMPORT_ORIGINAL_RENDERS="$out" dotnet test --project "$repo/tests/Gpui.VisualTests" -- \
  --filter-method "*ImportOriginalRenders"
echo "Imported $(ls "$out"/*@1x-light.png | wc -l) renders into tests/Gpui.VisualTests/Original."
