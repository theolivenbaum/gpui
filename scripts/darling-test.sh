#!/usr/bin/env bash
# Runs the macOS backends under Darling (https://github.com/darlinghq/darling) on Linux: builds the macOS-relevant test
# projects and publishes HelloWorld for osx-x64 (self-contained, so the runtime comes from NuGet), then runs them in a
# Darling prefix, with HelloWorld also in a window inside Xvfb.
#
#   scripts/darling-test.sh                 build and run everything
#   scripts/darling-test.sh --no-build      rerun what was built last time
#   scripts/darling-test.sh Gpui.Tests      only these test projects (HelloWorld still runs)
#
# Needs Darling installed in /opt/darling (or `darling` on PATH): a nightly build from https://downloads.darlinghq.org
# (the macho archive and the host archive of the same build, both extracted into /). Its Metal (Vulkan underneath, so
# lavapipe here) needs the host's libLLVM 21 (apt.llvm.org's libllvm21); without it Metal tests skip and windows use
# the software renderer. Also Xvfb, ImageMagick's `import`, and optionally openbox (window decorations).
# GPUI_DARLING_DIR (default /tmp/gpui-darling) holds the prefix, logs and screenshots.
#
# The tests run through scripts/darling-runner, not xUnit's own runner: that hashes test case ids with SHA-256, and
# .NET's Apple crypto library doesn't load under Darling (its Network.framework lacks the nw_* functions it imports).
# Darling is not macOS: a pass here is evidence, not a substitute for running on a Mac (see TODO.md).
set -uo pipefail

repo=$(cd "$(dirname "$0")/.." && pwd)
out=${GPUI_DARLING_DIR:-/tmp/gpui-darling}
build=1
tests=()
for arg in "$@"; do
    case $arg in
        --no-build) build=0 ;;
        *) tests+=("$arg") ;;
    esac
done
[ ${#tests[@]} -eq 0 ] && tests=(Gpui.Platform.MacOS.Tests Gpui.Renderer.Metal.Tests Gpui.Tests Gpui.VisualTests)

export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
darling=$(command -v darling || true)
[ -z "$darling" ] && [ -x /opt/darling/bin/darling ] && darling=/opt/darling/bin/darling
[ -z "$darling" ] && { echo "darling not found (install a nightly build from https://downloads.darlinghq.org into /)" >&2; exit 1; }
export DPREFIX=$out/prefix
mkdir -p "$out/pub" "$out/logs"
# Inside Darling the host's / is /Volumes/SystemRoot.
host() { echo "/Volumes/SystemRoot$1"; }
# W^X double-mapping fails now and then under Darling ("Failed to create RW mapping for RX memory"); telemetry would
# hash with SHA-256 too.
dotnet_env="DOTNET_EnableWriteXorExecute=0 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1"
in_darling() { "$darling" shell sh -c "$1"; }

echo "Darling: $("$darling" shell sw_vers -productVersion 2>/dev/null) in $DPREFIX"
# Paths compiled into the tests (CallerFilePath: references, the repository root) are host paths: give the prefix the
# host's /home. And if the image was unpacked by a tar that stores links leaving the archive as plain files, /dev is a
# file holding its target: make it the link it should be.
in_darling '[ -e /home ] || ln -s /Volumes/SystemRoot/home /home; [ -f /dev ] && rm /dev && ln -s /Volumes/SystemRoot/dev /dev; true'

runner_dir=$repo/scripts/darling-runner/bin/Release/net11.0/osx-x64
if [ $build -eq 1 ]; then
    echo "Building the test runner"
    dotnet build "$repo/scripts/darling-runner" -c Release -r osx-x64 --self-contained >"$out/logs/build-runner.log" 2>&1 \
        || { echo "  build failed: $out/logs/build-runner.log"; exit 1; }
fi

status=0
for t in "${tests[@]}"; do
    bin=$repo/tests/$t/bin/Release/net11.0/osx-x64
    if [ $build -eq 1 ]; then
        echo "Building $t"
        dotnet build "$repo/tests/$t" -c Release -r osx-x64 --self-contained >"$out/logs/build-$t.log" 2>&1 \
            || { echo "  build failed: $out/logs/build-$t.log"; status=1; continue; }
    fi
    cp "$runner_dir"/DarlingTestRunner{,.dll,.deps.json,.runtimeconfig.json} "$bin/"
    echo "Running $t under Darling"
    timeout 3600 "$darling" shell sh -c "cd '$(host "$bin")' && $dotnet_env ./DarlingTestRunner $t.dll" >"$out/logs/$t.log" 2>&1
    code=$?
    grep -E "^failed |^total:" "$out/logs/$t.log" | sed 's/^/  /'
    [ $code -ne 0 ] && { echo "  exit $code (log: $out/logs/$t.log)"; status=1; }
done

hello=$out/pub/HelloWorld
if [ $build -eq 1 ]; then
    echo "Publishing HelloWorld"
    dotnet publish "$repo/examples/HelloWorld" -c Release -r osx-x64 --self-contained -o "$hello" >"$out/logs/publish-HelloWorld.log" 2>&1 \
        || { echo "  publish failed: $out/logs/publish-HelloWorld.log"; exit 1; }
fi
for text in coretext harfbuzz; do
    env=""
    [ $text = harfbuzz ] && env="GPUI_TEXT_SYSTEM=harfbuzz"
    echo "HelloWorld --screenshot (headless platform, software renderer, $text)"
    timeout 120 "$darling" shell sh -c "cd '$(host "$hello")' && $dotnet_env $env ./HelloWorld --screenshot '$(host "$out/hello-headless-$text.png")'" \
        >"$out/logs/hello-headless-$text.log" 2>&1 || { echo "  failed: $out/logs/hello-headless-$text.log"; status=1; }
done

# One Xvfb (and a window manager when there is one) for the windows.
display=:$((90 + RANDOM % 100))
Xvfb "$display" -screen 0 1280x900x24 -nolisten tcp >/dev/null 2>&1 &
xvfb=$!
export DISPLAY=$display
sleep 1
wm=""
if command -v openbox >/dev/null; then
    openbox >/dev/null 2>&1 &
    wm=$!
fi
trap 'kill $wm $xvfb 2>/dev/null' EXIT
for mode in metal software harfbuzz; do
    case $mode in
        metal) env="" ;;
        software) env="GPUI_RENDERER=software" ;;
        harfbuzz) env="GPUI_TEXT_SYSTEM=harfbuzz" ;;
    esac
    echo "HelloWorld in a window ($mode)"
    timeout 40 "$darling" shell sh -c "cd '$(host "$hello")' && $dotnet_env $env ./HelloWorld" >"$out/logs/hello-$mode.log" 2>&1 &
    app=$!
    sleep 20
    import -window root "$out/hello-$mode.png"
    wait $app
done
echo "Screenshots and logs: $out"
exit $status
