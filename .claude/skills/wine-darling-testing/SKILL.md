---
name: wine-darling-testing
description: Exercise GPUI's Windows code under Wine and its macOS code under Darling on Linux (setup, scripts, reading the results, telling port bugs from Wine/Darling gaps). Use when changing src/Gpui.Platform.Windows, src/Gpui.Renderer.D3D11, DirectWrite, src/Gpui.Platform.MacOS, src/Gpui.Renderer.Metal or CoreText, or when asked to test on Windows/macOS from this Linux container.
---

# Testing the Windows and macOS code on Linux

The Windows backend (Win32, Direct3D 11, DirectWrite, UI Automation, toasts) and the macOS backend (AppKit, Metal,
CoreText, NSAccessibility, notifications) can't run natively in a Linux container. They can still be exercised under
**Wine** (Windows) and **Darling** (macOS). Both runs found real port bugs that unit tests on Linux couldn't. Examples:
a COM struct read at the wrong offset, a frame measured before the caption was removed, and AppKit never being loaded.

Wine and Darling are **evidence, not the OS**. A pass checks our vtable slots, struct layouts, `objc_msgSend`
signatures, selectors, message handling, event loops and shaders against another implementation. It does not prove
the code works on Windows or macOS. So:

For the Android backend, the emulator plays the same role: see the `android-emulator-testing` skill.

- Keep the 🧪 marks in `TODO.md`. Note under "Checked under Wine 9.0" / "Checked under Darling" what the run
  covered and what it couldn't.
- Never add a Wine- or Darling-only workaround that would change behaviour on the real OS. The exception is a fallback
  that is also correct there (e.g. handling an API that fails).

## Wine (Windows code)

**Setup**:
- Ubuntu 24.04 ships Wine 9.0: `apt-get install -y wine64`. Xvfb, ImageMagick, curl and unzip are also needed.
- Wine 9.0 aborts at startup with `free(): invalid pointer` if `/run/user/<uid>` is missing, as in containers. The
  script creates it.

**Run**:
```sh
export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_ROOT=/root/.dotnet
scripts/wine-test.sh                    # publish win-x64 self-contained, run the Windows test projects + HelloWorld
scripts/wine-test.sh --no-publish       # rerun the last publish
scripts/wine-test.sh Gpui.Tests         # only these test projects (HelloWorld still runs)
```

**Output**:
- Everything goes to `GPUI_WINE_DIR` (default `/tmp/gpui-wine`): the prefix, the published apps, `logs/` and
  `hello-*.png` (headless, D3D11, software, HarfBuzz.Net).
- Put it under the session scratchpad if `/tmp` is shared.

**What the script handles for you**, so you know where to look if it breaks:
- **Test executables:** published Microsoft Testing Platform test projects are executables, so they run directly under
  `wine64`.
- **Shader compiler:**
  - Wine 9's own `d3dcompiler_47` (vkd3d-shader 1.10) can't parse `StructuredBuffer`, which fxc accepts and Rust's HLSL
    uses.
  - The script therefore takes Microsoft's compiler (`D3DCompiler_47_cor3.dll`) from the
    `microsoft.windowsdesktop.app.runtime.win-x64` NuGet package. It copies it next to the exe as `d3dcompiler_47.dll`
    and runs with `WINEDLLOVERRIDES=d3dcompiler_47=n`.
  - `GPUI_WINE_D3DCOMPILER=builtin` uses Wine's compiler instead. Direct3D 11 then falls back to software.
- **Fonts:** Wine's `C:\windows\Fonts` has no TrueType fonts HarfBuzz.Net can use, so the host's DejaVu/Liberation fonts
  are linked in.
- **Crash handling:** the AeDebug `Debugger` value is removed, so an unhandled exception exits instead of hanging in
  winedbg.

**Other apps, by hand**:
```sh
dotnet publish samples/Controls -c Release -r win-x64 --self-contained -o "$OUT/controls"
xvfb-run -a -s "-screen 0 1920x1300x24" wine64 explorer /desktop=gpui,1920x1300 "$OUT/controls/Controls.exe" --style windows
```
- Use `explorer /desktop=…` to get Wine-drawn title bars, since Xvfb has no window manager.
- Drive input with `xdotool`.
- Take screenshots with `import -window root`.

**Wine limitations** (not port bugs; don't chase them):
- **DirectComposition:** `CreateSwapChainForComposition` is a stub, so the HWND swap-chain fallback runs.
- **DirectWrite:** `GetFontSet` and `AddMappings` are stubs, and COLR glyph runs report format NONE.
- **UIA:** patterns, `AutomationId` and `IsEnabled` are E_NOTIMPL in Wine's client. The tree, names, types and
  rectangles do work.
- **Toasts:** WinRT `ToastNotificationManager` isn't registered. They should fail with a message and the app carry on.
- **Can't be exercised at all:** IME, Narrator, device loss, snap layouts and real Windows fonts. Tahoma stands in
  for Segoe UI.

## Darling (macOS code)

**Setup**:
1. Install a nightly from https://downloads.darlinghq.org: the `macho` archive and the `host-x86_64` archive of the
   *same* build, both extracted into `/`, giving `/opt/darling`. It runs rootless, with no kernel module.
2. Check it works with `darling shell sw_vers`.
3. **Metal:** Darling's Metal ("Iridium", on Vulkan, so lavapipe here) needs the host's libLLVM 21: `libllvm21` from
   apt.llvm.org. Without it, Metal tests skip and windows use the software renderer.
4. Install `openbox` for title bars and window-manager close.
5. **If `/dev` is a plain file inside the prefix:** the tar that unpacked the archive stored its absolute symlinks as
   files. The script recreates `/dev` as the link it should be.

**Run**:
```sh
scripts/darling-test.sh                 # build osx-x64 self-contained, run the macOS test projects + HelloWorld
scripts/darling-test.sh --no-build      # rerun the last build
scripts/darling-test.sh Gpui.Tests      # only these test projects
```
- Output goes to `GPUI_DARLING_DIR` (default `/tmp/gpui-darling`): `logs/` and screenshots of HelloWorld (headless,
  then windows with Metal, software and HarfBuzz.Net).
- The tests run through `scripts/darling-runner`, a reflection runner that calls `[Fact]`/`[Theory]` methods.
  xUnit's own runner hashes test ids with SHA-256, and .NET's Apple crypto library doesn't load under Darling: its
  Network.framework lacks most of the `nw_*` functions it imports. So anything using SHA-256 fails under Darling;
  that's a Darling limitation.

**Other apps, by hand**:
```sh
dotnet publish samples/Controls -c Release -r osx-x64 --self-contained -o "$OUT/controls"
DISPLAY=:99 DOTNET_EnableWriteXorExecute=0 darling shell /Volumes/SystemRoot$OUT/controls/Controls --style macos
```
- Darling sees the host's `/` at `/Volumes/SystemRoot`.
- `DOTNET_EnableWriteXorExecute=0` avoids intermittent "Failed to create RW mapping for RX memory" crashes.
- Start Xvfb and `openbox` first.
- For notifications, run from a `.app` with an `Info.plist` holding a `CFBundleIdentifier`. Unbundled, the app must
  print "not running from an app bundle" and carry on.

**Darling limitations** (not port bugs):
- **CoreText glyphs:** they draw as filled boxes, because alpha-only `CGBitmapContext`s are broken. Gray and RGBA
  contexts work, and font lookup, fallback and `CTLine` layout work.
- **Title bar:** traffic lights aren't drawn; Openbox draws the frame.
- **Late redraws:** a frame after a resize only shows at the next event. `[CATransaction flush]` shows it, but don't
  add one on that evidence: check live resize on a Mac.
- **Can't be checked:** NSAccessibility queries (there's no Accessibility Inspector or VoiceOver) and notification
  display (post and dismiss return without error, but nothing shows).

## Telling a port bug from a Wine/Darling gap

For each failure:
1. Read the API's Microsoft or Apple documentation, and the Rust reference in `.references/gpui`. Compare the call, the
   struct layout, the vtable order, the selector and type encoding, and the ownership rules. Don't decide by guessing.
2. Treat as a **port bug**:
   - wrong vtable slot or struct offset (`DWRITE_COLOR_GLYPH_RUN1` derives from `DWRITE_COLOR_GLYPH_RUN`);
   - wrong marshalling or ownership (CF get vs copy);
   - a missing framework load (Rust links AppKit; we must `dlopen` it);
   - deferred work that waits for input;
   - a missing fallback that Rust has;
   - code that depends on libm/JIT bit patterns, such as `atan2f` or NaN operand order.
3. Treat as a **Wine/Darling gap**: a stubbed API (E_NOTIMPL, or a nil class from a framework that exists on the OS),
   missing system services, or behaviour that contradicts the documentation. Record it in `TODO.md` and move on.
4. Fix port bugs test-first, with a test that runs on Linux where possible: pure logic, struct layouts with offsets
   written out by hand, or a fake COM object. Break the fix by hand once to see the test fail.

## Afterwards

- Update the "Checked under Wine 9.0" / "Checked under Darling" blocks in `TODO.md`: what ran, what passed, what's a
  limitation. Strengthen a checklist item only where the run really exercised that path.
- Keep the Linux suite green: `dotnet build Gpui.slnx` with 0 warnings, and `xvfb-run -a dotnet test --solution Gpui.slnx`.
- Delete the published apps, prefixes and downloads, which take several GB. Keep logs and screenshots.
