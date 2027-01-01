---
name: android-emulator-testing
description: Run GPUI's Android backend in the Android emulator in this Linux container (no KVM): SDK and AVD setup, scripts/android-emulator-test.sh, driving the demo APK with adb, reading logcat, and telling port bugs from emulator gaps. Use when changing src/Gpui.Platform.Android, src/Gpui.Platform.Android.Host, examples/HelloWorld.Android, the Vulkan Android surface, or when asked to test on Android.
---

# Testing the Android backend in the emulator

The Android backend has two halves. `src/Gpui.Platform.Android` is plain `net11.0` (in `Gpui.slnx`): the platform,
window, touch/key/mouse mapping, the IME session, fonts.xml and the presenters, behind `IAndroidHost`.
`tests/Gpui.Platform.Android.Tests` covers it on Linux with a fake host; **run those first**, they catch most bugs (a
`TimeSpan.MinValue` overflow on the first tap was found there). `src/Gpui.Platform.Android.Host` (the activity,
`SurfaceView`, `InputConnection`, Choreographer) and `examples/HelloWorld.Android` need the .NET for Android workload and
only run on Android.

The emulator is **evidence, not a device**. There is no `/dev/kvm` here, so it runs on QEMU's TCG: a frame takes
seconds and Vulkan can't present. Keep the 🧪 marks in `TODO.md` and record what ran under "Checked in the Android
emulator". Don't add emulator-only workarounds that change device behaviour.

## Setup (once, about 6 GB)

```sh
export PATH=/root/.dotnet:$PATH
dotnet workload install android            # the workload; a JDK 17+ must be on PATH (java)
scripts/android-emulator-test.sh --setup   # SDK tools, emulator, platform-tools, android-30 x86_64 image, AVD gpui30
```

Everything goes to `GPUI_ANDROID_DIR` (default `/tmp/gpui-android`); `ANDROID_HOME` overrides the SDK's place. The AVD
is 720x1280 at 280 dpi (the script's tap coordinates assume it) with 3 GB of RAM. API 30 `default` (no Play Store)
boots fastest and has LatinIME; `aosp_atd` images lack the keyboard.

## Run

```sh
scripts/android-emulator-test.sh            # boot if needed, build the APK, install, drive, check, screenshot
scripts/android-emulator-test.sh --keep     # leave the emulator up; the next run reuses it (no 5-minute boot)
scripts/android-emulator-test.sh --no-build # reinstall the last APK
GPUI_ANDROID_RENDERER=vulkan scripts/android-emulator-test.sh   # force a renderer (debug.gpui.renderer)
```

It prints PASS/FAIL per step and writes `screenshots/*.png` and `logs/` (emulator, build, logcat). Don't edit the
script while it runs: bash reads it as it goes.

## Driving it by hand

The emulator must be told it may use TCG: `ANDROID_I_WANT_MY_TCG=yes emulator -avd gpui30 -no-window -no-audio
-accel off -gpu swiftshader_indirect -no-snapshot -no-boot-anim -cores 4 -feature -GLDirectMem`, then wait for
`adb shell getprop sys.boot_completed` = 1. Useful commands:

- `adb shell setprop debug.gpui.trace 1`: the app logs each frame (`gpui: frame N Software 720x1280 Presented in … ms`).
- `adb logcat -s DOTNET:I`: GPUI's and the demo's console lines (`gpui-demo: tapped 1`, `text "Hi"`, `lifecycle …`,
  `back …`); `.NET` crashes print a managed stack under `DOTNET` and `AndroidRuntime`.
- `adb exec-out screencap -p > shot.png`, `adb shell input tap X Y`, `input swipe X1 Y1 X2 Y2 MS`,
  `input keyevent KEYCODE_BACK`, `settings put system user_rotation 1` (with `accelerometer_rotation 0`).
- `adb shell input text abc` injects key events, not input-method edits; to exercise the `InputConnection`, tap
  LatinIME's keys (composition, then commit on space).
- `adb shell dumpsys input_method | grep mInputShown` tells whether the soft keyboard is up;
  `dumpsys window | grep mCurrentFocus` shows ANR dialogs.
- `adb root` then `adb shell cat /data/anr/<file>` for where the UI thread was during an ANR.
- `adb shell uiautomator dump` reads GPUI's accessibility tree through the view's `AccessibilityNodeProvider` once the
  app is idle (between frames): the first dump activates the tree and sees only the view, a dump after the next frame
  sees the nodes. The script checks it. TalkBack isn't on the `default` image.
- Document prompts open DocumentsUI; under TCG it ignored `input tap` on file items (chips and buttons worked): move to
  the item with `KEYCODE_DPAD_DOWN` and pick it with `KEYCODE_ENTER`. Push files to `/sdcard/Download` first.
- Another agent may run its own emulator: start yours with `-read-only -port <n>` and set `ANDROID_SERIAL=emulator-<n>`
  for adb and the script (which then reuses it, `--keep`), and kill only yours (`adb emu kill`).
- A NativeAOT build (`dotnet publish … -p:PublishAot=true`) logs under the tag `NativeAotFromAndroid`, not `DOTNET`.

## Telling port bugs from emulator gaps

Emulator gaps (expected here, don't "fix" in the port):
- **"isn't responding" dialogs**: frames take 2–15 s under TCG, longer than Android's 5 s input timeout. Answer Wait (the
  script finds the Wait button with `uiautomator dump`, which works on the dialog's window though not on the busy app's,
  and taps it). Don't answer with keys or a fixed position: "Close app" has the focus, and input sent as the dialog goes
  away reaches the busy app (a tap at Wait's place presses what the app has there; keys time out and raise another dialog,
  which a following Enter answers with Close app: `am_kill … user request after error` in `adb logcat -b events`). For the
  same reason, check for the dialog before every tap or key a script sends. With `settings put global hide_error_dialogs 1`
  the system kills the app instead.
- **Vulkan**: gfxstream exposes Vulkan (host SwiftShader). With the default direct memory, mapping host memory fails
  (`goldfish-address-space: mmap: host memory map failed … errno 1`) and `vkMapMemory` returns a pointer that faults:
  the app dies with an `AccessViolationException` in `SceneRenderer.Upload`, which no port code can catch. With
  `-feature -GLDirectMem`, no memory type is host-visible, presenting fails cleanly and GPUI falls back to the software
  renderer, which is what the script runs. Vulkan has to be checked on a device.
- Boot taking 5–10 minutes, System UI ANRs during boot, `Skipped N frames` from Choreographer.

Port bugs found by running (keep looking for these kinds):
- Font files that load on Linux but not on Android (symlinks in `/system/fonts`; `adb pull` resolves them, so pulled
  copies hide the problem): text rendered in `AndroidClock.ttf` digits with fallback letters.
- Anything Linux tests can't see: Java binding signatures (`WindowInsets` vs GPUI's `WindowInsets` name clashes in
  `Gpui.*` namespaces, `Android.App.Application` vs `Gpui.Platform.Application`), JNI handles, manifest and lifecycle
  ordering (the surface arrives after `onResume`; the first frame is drawn with no surface).

To check rendering or text without the emulator's slowness, render the same view headless on Linux with the device's
fonts: `adb pull /system/fonts` and `/system/etc/fonts.xml`, then `AndroidFonts.CreateTextSystem([dir], config)` with
a `HeadlessPlatform` and `SavePng`.
