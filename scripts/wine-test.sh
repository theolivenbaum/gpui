#!/usr/bin/env bash
# Runs the Windows backends under Wine on Linux: publishes the Windows-relevant test projects and HelloWorld for
# win-x64 (self-contained, so the runtime comes from NuGet) and runs them in a Wine prefix inside Xvfb.
#
#   scripts/wine-test.sh                 publish and run everything
#   scripts/wine-test.sh --no-publish    rerun what was published last time
#   scripts/wine-test.sh Gpui.Tests      only these test projects (HelloWorld still runs)
#
# Needs wine64 (Ubuntu: apt-get install wine64), Xvfb, ImageMagick's `import`, curl and unzip.
# GPUI_WINE_DIR (default /tmp/gpui-wine) holds the prefix, the published apps, logs and screenshots.
# GPUI_WINE_D3DCOMPILER=builtin uses Wine's own d3dcompiler_47 (vkd3d-shader) instead of Microsoft's, which is taken
# from the Windows Desktop runtime pack on nuget.org (D3DCompiler_47_cor3.dll, fxc's compiler): Wine 9's vkd3d-shader
# can't parse StructuredBuffer, so with it Direct3D 11 falls back to the software renderer.
# Wine is not Windows: a pass here is evidence, not a substitute for running on Windows (see TODO.md).
set -uo pipefail

repo=$(cd "$(dirname "$0")/.." && pwd)
out=${GPUI_WINE_DIR:-/tmp/gpui-wine}
publish=1
tests=()
for arg in "$@"; do
    case $arg in
        --no-publish) publish=0 ;;
        *) tests+=("$arg") ;;
    esac
done
[ ${#tests[@]} -eq 0 ] && tests=(Gpui.Platform.Windows.Tests Gpui.Renderer.D3D11.Tests Gpui.Tests Gpui.VisualTests)

export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export WINEPREFIX=$out/prefix WINEDEBUG=${WINEDEBUG:--all}
wine=$(command -v wine64 || true)
[ -z "$wine" ] && [ -x /usr/lib/wine/wine64 ] && wine=/usr/lib/wine/wine64
[ -z "$wine" ] && wine=$(command -v wine || true)
[ -z "$wine" ] && { echo "wine64 not found (apt-get install wine64)" >&2; exit 1; }
mkdir -p "$out/pub" "$out/logs"

# Wine 9.0 aborts at startup ("free(): invalid pointer") when /run/user/<uid> is missing, as in containers.
uid=$(id -u)
[ -d "/run/user/$uid" ] || mkdir -p -m 700 "/run/user/$uid" 2>/dev/null \
    || echo "warning: /run/user/$uid is missing and can't be created; Wine 9.0 may abort at startup" >&2

# One Xvfb for the whole run.
display=:$((90 + RANDOM % 100))
Xvfb "$display" -screen 0 1280x900x24 -nolisten tcp >/dev/null 2>&1 &
xvfb=$!
export DISPLAY=$display
cleanup() { "${wine%64}server" -k 2>/dev/null || wineserver -k 2>/dev/null; kill $xvfb 2>/dev/null; }
trap cleanup EXIT
sleep 1

if [ ! -f "$WINEPREFIX/system.reg" ]; then
    echo "Creating the Wine prefix in $WINEPREFIX"
    "$wine" wineboot -i >"$out/logs/wineboot.log" 2>&1
    # Unhandled exceptions exit instead of waiting in winedbg.
    "$wine" reg delete 'HKLM\Software\Microsoft\Windows NT\CurrentVersion\AeDebug' /v Debugger /f >/dev/null 2>&1
fi
# Wine's C:\windows\Fonts has only its bitmap fonts; HarfBuzz.Net (GPUI_TEXT_SYSTEM=harfbuzz and tests that use it)
# reads fonts from there, as on Windows. DirectWrite sees the host's fonts through Wine anyway.
for font in /usr/share/fonts/truetype/dejavu/*.ttf /usr/share/fonts/truetype/liberation*/*.ttf; do
    [ -f "$font" ] && ln -sf "$font" "$WINEPREFIX/drive_c/windows/Fonts/"
done

compiler=""
if [ "${GPUI_WINE_D3DCOMPILER:-native}" != builtin ]; then
    compiler=$out/d3dcompiler/d3dcompiler_47.dll
    if [ ! -f "$compiler" ]; then
        pack=microsoft.windowsdesktop.app.runtime.win-x64
        version=${GPUI_WINE_DESKTOP_RUNTIME:-11.0.0}
        mkdir -p "$out/d3dcompiler"
        curl -fsSL -o "$out/d3dcompiler/pack.nupkg" "https://api.nuget.org/v3-flatcontainer/$pack/$version/$pack.$version.nupkg" \
            && unzip -p "$out/d3dcompiler/pack.nupkg" runtimes/win-x64/native/D3DCompiler_47_cor3.dll >"$compiler" \
            && rm "$out/d3dcompiler/pack.nupkg" \
            || { echo "warning: couldn't fetch D3DCompiler_47_cor3.dll; using Wine's d3dcompiler" >&2; rm -f "$compiler"; compiler=""; }
    fi
fi
[ -n "$compiler" ] && export WINEDLLOVERRIDES="d3dcompiler_47=n,b"

publish_win() { # project-dir name
    if [ $publish -eq 1 ]; then
        echo "Publishing $2"
        dotnet publish "$repo/$1" -c Release -r win-x64 --self-contained -o "$out/pub/$2" >"$out/logs/publish-$2.log" 2>&1 \
            || { echo "  publish failed: $out/logs/publish-$2.log"; return 1; }
    fi
    [ -n "$compiler" ] && cp "$compiler" "$out/pub/$2/"
    return 0
}

status=0
for t in "${tests[@]}"; do
    publish_win "tests/$t" "$t" || { status=1; continue; }
    echo "Running $t under Wine"
    (cd "$out/pub/$t" && timeout 1800 "$wine" "./$t.exe" >"$out/logs/$t.log" 2>&1)
    code=$?
    grep -E "^failed |total:|succeeded:|failed:|skipped:" "$out/logs/$t.log" | sed 's/^/  /'
    [ $code -ne 0 ] && { echo "  exit $code (log: $out/logs/$t.log)"; status=1; }
done

publish_win examples/HelloWorld HelloWorld || exit 1
hello=$out/pub/HelloWorld/HelloWorld.exe
echo "HelloWorld --screenshot (headless platform, software renderer, DirectWrite)"
timeout 120 "$wine" "$hello" --screenshot "Z:$(echo "$out/hello-headless.png" | tr / '\\')" \
    >"$out/logs/hello-headless.log" 2>&1 || { echo "  failed: $out/logs/hello-headless.log"; status=1; }
for mode in d3d11 software harfbuzz; do
    case $mode in
        d3d11) env=() ;;
        software) env=(GPUI_RENDERER=software) ;;
        harfbuzz) env=(GPUI_TEXT_SYSTEM=harfbuzz) ;;
    esac
    echo "HelloWorld in a window ($mode)"
    # A Wine virtual desktop draws the title bar (Xvfb has no window manager); the app's output goes to its console.
    env "${env[@]}" timeout 30 "$wine" explorer /desktop=gpui,1280x900 "Z:$(echo "$hello" | tr / '\\')" >"$out/logs/hello-$mode.log" 2>&1 &
    app=$!
    sleep 12
    import -window root "$out/hello-$mode.png"
    "${wine%64}server" -k 2>/dev/null || wineserver -k 2>/dev/null
    wait $app
done
echo "Screenshots and logs: $out"
exit $status
