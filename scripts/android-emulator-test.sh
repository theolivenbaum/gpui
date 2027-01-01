#!/usr/bin/env bash
# Runs GPUI's Android backend in the Android emulator: builds examples/HelloWorld.Android, installs it in an emulator
# (booted here, without KVM if need be) and drives it with adb: startup and drawing, a tap, the soft keyboard and an input
# method typing into a GPUI text field, backspace, the back gesture, a touch scroll, rotation, the accessibility tree
# (uiautomator), and leaving and resuming.
# Each step checks the app's logcat lines (tag DOTNET, "gpui-demo: ...") and saves a screenshot.
#
#   scripts/android-emulator-test.sh --setup     download the SDK, emulator and system image, create the AVD (once)
#   scripts/android-emulator-test.sh             boot (if needed), build, install and drive the app
#   scripts/android-emulator-test.sh --no-build  reinstall what was built last time
#   scripts/android-emulator-test.sh --keep      leave the emulator running afterwards (the next run reuses it)
#
# Needs the .NET for Android workload (dotnet workload install android), a JDK (17+), curl and unzip.
# GPUI_ANDROID_DIR (default /tmp/gpui-android) holds the SDK (sdk/), the AVD (avd/), logs and screenshots; ANDROID_HOME
# overrides the SDK's location. GPUI_ANDROID_RENDERER=vulkan|software forces a renderer (debug.gpui.renderer).
#
# Without /dev/kvm the emulator runs on QEMU's TCG (ANDROID_I_WANT_MY_TCG=yes, -accel off): an x86_64 API 30 image
# boots in 5 to 10 minutes on 4 cores, and a software-rendered 720x1280 frame takes 2 to 15 s, so Android shows
# "isn't responding" dialogs, which the script answers with Wait (a tap on it, found with uiautomator). The coordinates below assume the AVD --setup makes
# (720x1280 at 280 dpi) and the image's LatinIME keyboard. The emulator is evidence, not a device (see TODO.md).
set -uo pipefail

repo=$(cd "$(dirname "$0")/.." && pwd)
out=${GPUI_ANDROID_DIR:-/tmp/gpui-android}
export ANDROID_HOME=${ANDROID_HOME:-$out/sdk} ANDROID_SDK_ROOT=${ANDROID_HOME:-$out/sdk} ANDROID_AVD_HOME=$out/avd
export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
image="system-images;android-30;default;x86_64"
avd=gpui30
package=dev.gpui.helloworld
setup=0 build=1 keep=0
for arg in "$@"; do
    case $arg in
        --setup) setup=1 ;;
        --no-build) build=0 ;;
        --keep) keep=1 ;;
        *) echo "unknown argument $arg" >&2; exit 2 ;;
    esac
done
mkdir -p "$out/logs" "$out/screenshots" "$ANDROID_AVD_HOME"
adb=$ANDROID_HOME/platform-tools/adb
jdk=${JAVA_HOME:-$(dirname "$(dirname "$(readlink -f "$(command -v java)")")")}

if [ $setup = 1 ]; then
    if [ ! -x "$ANDROID_HOME/cmdline-tools/latest/bin/sdkmanager" ]; then
        tools=$(curl -fsSL https://dl.google.com/android/repository/repository2-3.xml \
            | grep -o 'commandlinetools-linux-[0-9]*_latest.zip' | sort -t- -k3 -n | tail -1)
        echo "Downloading $tools"
        mkdir -p "$ANDROID_HOME/cmdline-tools"
        curl -fsSLo "$out/cmdline-tools.zip" "https://dl.google.com/android/repository/$tools" || exit 1
        rm -rf "$ANDROID_HOME/cmdline-tools/latest" "$ANDROID_HOME/cmdline-tools/cmdline-tools"
        unzip -q "$out/cmdline-tools.zip" -d "$ANDROID_HOME/cmdline-tools" && mv "$ANDROID_HOME/cmdline-tools/cmdline-tools" "$ANDROID_HOME/cmdline-tools/latest"
        rm -f "$out/cmdline-tools.zip"
    fi
    sdkmanager=$ANDROID_HOME/cmdline-tools/latest/bin/sdkmanager
    yes | "$sdkmanager" --licenses >/dev/null 2>&1
    # build-tools and the platform are what the workload builds with; see its AndroidSdkBuildToolsVersion.
    "$sdkmanager" --install emulator platform-tools "$image" "build-tools;36.0.0" "platforms;android-37.0" >"$out/logs/sdkmanager.log" 2>&1 \
        || { echo "sdkmanager failed; see $out/logs/sdkmanager.log" >&2; exit 1; }
    echo no | "$ANDROID_HOME/cmdline-tools/latest/bin/avdmanager" create avd -n $avd -k "$image" -d pixel_4 --force >/dev/null || exit 1
    sed -i 's/^hw.ramSize=.*/hw.ramSize=3072/; s/^hw.lcd.width=.*/hw.lcd.width=720/; s/^hw.lcd.height=.*/hw.lcd.height=1280/; s/^hw.lcd.density=.*/hw.lcd.density=280/' \
        "$ANDROID_AVD_HOME/$avd.avd/config.ini"
    echo "SDK in $ANDROID_HOME, AVD $avd in $ANDROID_AVD_HOME"
    exit 0
fi
[ -x "$adb" ] || { echo "No Android SDK in $ANDROID_HOME; run $0 --setup first" >&2; exit 1; }

passed=() failed=()
check() { if [ "$2" = 0 ]; then passed+=("$1"); echo "PASS $1"; else failed+=("$1"); echo "FAIL $1"; fi; }
shot() { "$adb" exec-out screencap -p >"$out/screenshots/$1.png"; }

# Android's "isn't responding" dialog: tap its Wait button, found in the dialog's own view tree (uiautomator), so the app
# keeps running. Not keys, nor a fixed position: "Close app" has the focus, and keys or a tap sent as the dialog goes away
# reach the busy app (a tap at Wait's place presses whatever the app has there; keys time out and raise the next dialog,
# where a following Enter closes the app).
dismiss_anr() {
    local bounds
    for _ in 1 2 3; do
        case $("$adb" shell dumpsys window 2>/dev/null | grep mCurrentFocus) in
            *"Not Responding"*)
                bounds=$("$adb" shell "uiautomator dump /sdcard/anr.xml >/dev/null 2>&1 && cat /sdcard/anr.xml" 2>/dev/null \
                    | grep -o 'text="Wait"[^>]*bounds="[^"]*"' | sed -n 's/.*bounds="\[\([0-9]*\),\([0-9]*\)\]\[\([0-9]*\),\([0-9]*\)\]".*/\1 \2 \3 \4/p')
                if [ -n "$bounds" ]; then
                    read -r x1 y1 x2 y2 <<<"$bounds"
                    "$adb" shell input tap $(((x1 + x2) / 2)) $(((y1 + y2) / 2))
                fi
                sleep 3 ;;
            *) return ;;
        esac
    done
}

# Input only once no dialog is up: a tap or key sent while Android's dialog shows would answer it ("Close app").
tap() { dismiss_anr; "$adb" shell input tap "$@"; }
key() { dismiss_anr; "$adb" shell input keyevent "$@"; }
swipe() { dismiss_anr; "$adb" shell input swipe "$@"; }

# Waits until the app's log has a line matching $1 (seconds: $2), answering dialogs meanwhile.
wait_log() {
    local deadline=$((SECONDS + $2))
    while [ $SECONDS -lt $deadline ]; do
        "$adb" logcat -d -s DOTNET:I 2>/dev/null | grep -q -- "$1" && return 0
        dismiss_anr
        sleep 3
    done
    return 1
}

# ---- Emulator ------------------------------------------------------------------------------------------------------
emulator_pid=
if ! "$adb" get-state >/dev/null 2>&1; then
    accel=()
    if [ ! -w /dev/kvm ]; then
        # The emulator refuses x86_64 guests without a hypervisor unless asked to use TCG.
        export ANDROID_I_WANT_MY_TCG=yes
        accel=(-accel off)
    fi
    echo "Booting the emulator (${accel[*]:-KVM}); without KVM this takes several minutes"
    # -GLDirectMem: without KVM the guest can't map host GPU memory, which crashes Vulkan apps in vkMapMemory; with it
    # off, gfxstream's Vulkan offers no host-visible memory and GPUI falls back to its software renderer.
    "$ANDROID_HOME/emulator/emulator" -avd $avd -no-window -no-audio "${accel[@]}" -gpu swiftshader_indirect \
        -no-snapshot -no-boot-anim -cores "$(nproc)" -feature -GLDirectMem >"$out/logs/emulator.log" 2>&1 &
    emulator_pid=$!
    "$adb" wait-for-device
fi
deadline=$((SECONDS + 3600))
until [ "$("$adb" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1 ]; do
    [ $SECONDS -lt $deadline ] || { echo "The emulator didn't boot in an hour; see $out/logs/emulator.log" >&2; exit 1; }
    sleep 10
done
echo "Booted"
cleanup() { [ -n "$emulator_pid" ] && [ $keep = 0 ] && { "$adb" emu kill >/dev/null 2>&1; wait "$emulator_pid" 2>/dev/null; }; }
trap cleanup EXIT
for setting in window_animation_scale transition_animation_scale animator_duration_scale; do
    "$adb" shell settings put global $setting 0
done
"$adb" shell settings put global hide_error_dialogs 0
"$adb" shell settings put system accelerometer_rotation 0
"$adb" shell settings put system user_rotation 0
"$adb" shell setprop debug.gpui.trace 1
"$adb" shell setprop debug.gpui.renderer "'${GPUI_ANDROID_RENDERER:-}'"

# ---- Build and install ---------------------------------------------------------------------------------------------
apk=$repo/examples/HelloWorld.Android/bin/Release/net11.0-android/android-x64/$package-Signed.apk
if [ $build = 1 ]; then
    echo "Building the APK"
    dotnet build "$repo/examples/HelloWorld.Android" -c Release -p:RuntimeIdentifier=android-x64 \
        -p:AndroidSdkDirectory="$ANDROID_HOME" -p:JavaSdkDirectory="$jdk" >"$out/logs/build.log" 2>&1
    check "build the APK" $?
fi
"$adb" install -r "$apk" >"$out/logs/install.log" 2>&1
check "install" $?
"$adb" shell am force-stop $package
"$adb" logcat -c

# ---- Drive the app -------------------------------------------------------------------------------------------------
activity=$("$adb" shell cmd package resolve-activity --brief $package | tail -1 | tr -d '\r')
"$adb" shell am start -n "$activity" >/dev/null
wait_log "gpui-demo: window open" 600; check "start the app" $?
wait_log "gpui: frame [0-9]* .* Presented" 600; check "draw a frame" $?
wait_log "gpui-demo: lifecycle Active" 60; check "lifecycle: Active" $?
sleep 20; dismiss_anr; shot 01-started

tap 360 380
wait_log "gpui-demo: tapped 1" 120; check "tap the button" $?

tap 360 470
deadline=$((SECONDS + 120)); shown=1
while [ $SECONDS -lt $deadline ]; do
    "$adb" shell dumpsys input_method | grep -q "mInputShown=true" && { shown=0; break; }
    dismiss_anr; sleep 3
done
check "focus the text input: the soft keyboard shows" $shown
sleep 15; dismiss_anr; shot 02-keyboard

# LatinIME keys at 720x1280: H, i, space (composing, then committing).
for key in "430 912" "540 803" "360 1133"; do
    tap $key
    sleep 12; dismiss_anr
done
wait_log 'gpui-demo: text "Hi "' 120; check "type with the input method" $?
tap 650 1022
wait_log 'gpui-demo: text "Hi"$' 120; check "backspace on the soft keyboard" $?
sleep 10; dismiss_anr; shot 03-typed

# Back hides the keyboard (Android), then leaves the focused field (a claimed BackGestureEvent).
key KEYCODE_BACK; sleep 10; dismiss_anr
key KEYCODE_BACK
wait_log "gpui-demo: back Committed" 120; check "back gesture claimed by the app" $?

frames() { "$adb" logcat -d -s DOTNET:I | grep -c "gpui: frame"; }
before=$(frames)
swipe 360 1100 360 700 800
sleep 30; dismiss_anr; shot 04-scrolled
[ "$(frames)" -gt "$before" ]; check "scroll by touch: the list redraws (see 04-scrolled.png)" $?

"$adb" shell settings put system user_rotation 1
wait_log "gpui: frame [0-9]* [A-Za-z]* 1280x720" 180; check "rotate to landscape" $?
sleep 10; dismiss_anr; shot 05-landscape
"$adb" shell settings put system user_rotation 0
wait_log "gpui: frame [0-9]* [A-Za-z]* 720x1280 .*" 180

# Accessibility: uiautomator reads GPUI's nodes through the view's AccessibilityNodeProvider. Its first query activates
# the tree (the answer has only the root) and the next frame sends the full tree, so the second dump sees the nodes.
a11y_dump() { "$adb" shell "uiautomator dump /sdcard/a11y.xml >/dev/null 2>&1 && cat /sdcard/a11y.xml" 2>/dev/null; }
dismiss_anr; a11y_dump >/dev/null
deadline=$((SECONDS + 240)); found=1
while [ $SECONDS -lt $deadline ]; do
    sleep 20; dismiss_anr
    a11y_dump >"$out/logs/a11y.xml"
    grep -q 'class="android.widget.Button" package="'$package'" content-desc="Tapped 1 times"' "$out/logs/a11y.xml" \
        && grep -q 'class="android.widget.EditText"' "$out/logs/a11y.xml" && { found=0; break; }
done
check "accessibility: uiautomator sees GPUI's button and text field (logs/a11y.xml)" $found

# Unclaimed back sends the app to the background; launching it again resumes the same app.
key KEYCODE_BACK
wait_log "gpui-demo: lifecycle Background" 120; check "unclaimed back: to the background" $?
"$adb" logcat -c
"$adb" shell am start -n "$activity" >/dev/null
wait_log "gpui-demo: lifecycle Active" 120; check "resume" $?
wait_log "gpui: frame" 180; check "draw after resuming" $?
sleep 10; dismiss_anr; shot 06-resumed

"$adb" logcat -d >"$out/logs/logcat.txt"
echo
echo "Passed ${#passed[@]}, failed ${#failed[@]}; screenshots in $out/screenshots, logs in $out/logs"
for f in "${failed[@]}"; do echo "  failed: $f"; done
[ ${#failed[@]} = 0 ]
