# GPUI for .NET — working notes

This repository is a port of [GPUI](https://github.com/zed-industries/gpui), Zed's
GPU-accelerated UI framework, from Rust to pure C# on **.NET 11**, targeting
**Windows, Linux and macOS**, with an experimental **iOS** backend (as Rust's) and an experimental **Android**
backend (port-only: Rust has none; it follows the iOS backend).

The original Rust sources live in [`.references/gpui`](.references/gpui) and are the
specification. When behavior is unclear, read the Rust code there, not memory.
Do not edit anything under `.references/` except to refresh it from upstream.

The work plan and status live in [TODO.md](TODO.md). Update it in the same commit
as the work it tracks.

## Layout

```
Gpui.slnx                       solution (all projects)
src/Gpui.Util                   SharedString, pooled collections, hashing, small helpers
src/Gpui.Scheduler              executors, dispatchers, deterministic test scheduler
src/Gpui.Layout                 flexbox/block/grid layout engine (port of the subset of Taffy GPUI uses)
src/Gpui.Imaging                PNG/JPEG/GIF/BMP decoders to premultiplied BGRA (no native libs)
src/Gpui.Svg                    SVG parser and renderer (alpha masks for icons, BGRA for images)
src/Gpui.Text                   IPlatformTextSystem over HarfBuzz.Net (font matching, fallback)
src/Gpui                        core: geometry, color, style, scene, elements, app, window, input
src/Gpui.Renderer.Software      SIMD CPU renderer for Scenes (headless, tests, fallback)
src/Gpui.Renderer.Vulkan        Vulkan renderer (P/Invoke, GLSL→SPIR-V committed; Shaders/compile.sh regenerates)
src/Gpui.Renderer.Metal         Metal renderer for macOS and iOS (objc_msgSend; MSL compiled at runtime from Shaders/shaders.metal)
src/Gpui.Renderer.D3D11         Direct3D 11 renderer for Windows (COM vtables; HLSL compiled at runtime with D3DCompile)
src/Gpui.Platform.Linux         X11 and Wayland backends (Application picks Wayland when WAYLAND_DISPLAY is set)
src/Gpui.Platform.Windows       Win32 backend; DirectWrite text system (DirectWrite/, the default on Windows)
src/Gpui.Platform.Apple         shared by macOS and iOS: objc runtime helpers, CoreText text system (CoreText/, the default
                                on both), GCD dispatcher, keychain, process info (Rust's gpui_platform_apple)
src/Gpui.Platform.MacOS         AppKit backend
src/Gpui.Platform.iOS           UIKit backend (Rust's gpui_platform_ios); plain net11.0 over the objc runtime
src/Gpui.Platform.Android       Android platform logic behind IAndroidHost (plain net11.0: window, touch, keys, IME, fonts.xml)
src/Gpui.Platform.Android.Host  the activity, SurfaceView and InputConnection (.NET for Android workload; not in Gpui.slnx)
src/Gpui.Platform               Application facade (picks the OS backend) and the headless platform
scripts/GenerateStyled.cs       generates src/Gpui/Styling/Styled.Generated.cs (dotnet run scripts/GenerateStyled.cs)
tests/*                         xUnit v3 test projects (Microsoft Testing Platform)
examples/*                      runnable samples (HelloWorld, ...); examples/HelloWorld.iOS needs the iOS workload (Mac only, not in Gpui.slnx),
                                examples/HelloWorld.Android the Android workload (an APK; not in Gpui.slnx)
benchmarks/                     C# port vs original Rust GPUI, same workloads and harness (./run.sh)
```

Rust crate → C# project mapping is in TODO.md.

## Text shaping: HarfBuzz.Net

Font parsing, shaping and glyph rasterization come from **HarfBuzz.Net**, a pure C#
port of HarfBuzz developed in its own repository,
[curiosity-ai/harfbuzz](https://github.com/curiosity-ai/harfbuzz) (no native code).
It is published on nuget.org as `HarfBuzz.Net` (CalVer `yy.M.<build id>`, pushed by that
repo's Azure DevOps pipeline on every merge to its `main`). To update it, bump `HarfBuzz.Net`
in `Directory.Packages.props`. To try unreleased harfbuzz changes locally, run its `./pack.sh`
and restore from its `artifacts/packages` folder (`dotnet restore --source`); don't commit
`.nupkg` files here. Shaping bugs are fixed there, not here.

On Windows, macOS and iOS the default text system is the OS's (DirectWrite, CoreText), as in Rust;
`GPUI_TEXT_SYSTEM=harfbuzz` forces HarfBuzz.Net there, which is also the fallback and Linux's only text system.

`OpenTypeTextSystem.LayoutLine` itemizes each line with `HarfBuzz.Unicode.TextItemizer`
(UAX #9 bidi levels, UAX #24 scripts) intersected with the font runs, shapes each run in its
direction, and lays runs out in visual order. `ShapedRun.Direction` marks right-to-left runs,
whose glyphs come with decreasing `Index`; `LineLayout.XForIndex`/`ClosestIndexForX` handle
both directions. Code that walks glyphs must not assume `Index` increases with x.

## Layout: Taffy port

`src/Gpui.Layout` follows Taffy 0.16.1 exactly (fixtures, digests equal to Rust's) except for deliberate deviations
listed under Layout in TODO.md (e.g. sizing a node that lays out its descendants drops its final-layout cache entry,
so stale probe layouts don't survive). Keep them; don't revert them to match Rust.

## Building and testing

The container installs the SDK at `/root/.dotnet` (not on PATH by default):

```sh
export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet build Gpui.slnx
dotnet test --solution Gpui.slnx          # Microsoft Testing Platform runner (see global.json)
dotnet run --project examples/HelloWorld   # needs a display; on Linux CI use xvfb-run
dotnet run --project examples/HelloWorld -- --screenshot out.png   # headless, writes a PNG
```

Wayland check used in this container (Weston is installed; `--debug` enables `weston-screenshooter`):
`mkdir -m 700 -p /tmp/xdg && XDG_RUNTIME_DIR=/tmp/xdg weston --backend=headless-backend.so --renderer=pixman --socket=wl-test --idle-time=0 --debug &`
then `XDG_RUNTIME_DIR=/tmp/xdg WAYLAND_DISPLAY=wl-test examples/HelloWorld/bin/Debug/net11.0/HelloWorld`.
`GPUI_PLATFORM=wayland|x11|headless` forces a Linux backend. `tests/Gpui.Platform.Wayland.Tests` starts its
own Weston per test class (headless, and the X11 backend inside Xvfb for a seat driven by xdotool/wl-clipboard), and a
headless Sway (`apt-get install sway`; those tests skip without it) for protocols Weston 13 lacks (primary selection,
xdg-activation, text-input-v3, xdg-decoration, fractional scale, cursor shape).
The X11 input-method test drives a real XIM server (`apt-get install uim-xim locales` and
`localedef -i en_US -f UTF-8 en_US.UTF-8`; it skips without them).

To run a built app host directly (e.g. under `xvfb-run`), also export `DOTNET_ROOT=/root/.dotnet`.
X11 check used in this container:
`xvfb-run -a -s "-screen 0 800x600x24" sh -c 'examples/HelloWorld/bin/Debug/net11.0/HelloWorld & sleep 4; import -window root shot.png'`.

All projects target `net11.0`, build with `TreatWarningsAsErrors`, and are
AOT/trim compatible (no reflection-based serialization, no `dynamic`, no
runtime code generation). Platform projects compile on every OS: native calls are
plain `[LibraryImport]` declarations guarded at runtime with
`OperatingSystem.IsXxx()` and annotated with `[SupportedOSPlatform]`.

Windows code can be exercised under Wine on Linux (`apt-get install wine64`): `scripts/wine-test.sh` publishes the
Windows-relevant test projects and HelloWorld as self-contained win-x64 apps, runs them in a Wine prefix inside Xvfb
(D3D11 on wined3d, with Microsoft's `d3dcompiler_47` fetched from the Windows Desktop runtime pack because Wine 9's
can't compile our HLSL) and writes logs and screenshots to `GPUI_WINE_DIR` (default `/tmp/gpui-wine`); `--no-publish`
reruns, project names narrow it. For other apps, `dotnet publish <project> -c Release -r win-x64 --self-contained` and
run the `.exe` with `wine64`, or with `wine64 explorer /desktop=gpui,1920x1300 <exe>` for a desktop with Wine-drawn
title bars (without a window manager the caption isn't drawn). Wine 9.0 aborts at startup if `/run/user/<uid>` is
missing; the script creates it. Wine is evidence, not Windows:
what it lacks is listed under "Checked under Wine 9.0" in TODO.md.

macOS code can be exercised under Darling on Linux: install a nightly build from https://downloads.darlinghq.org
(its `macho` and `host-x86_64` archives, extracted into `/`, giving `/opt/darling`) and, for its Metal (Vulkan
underneath, lavapipe here), the host's libLLVM 21 (`libllvm21` from apt.llvm.org). `scripts/darling-test.sh` builds
the macOS-relevant test projects for osx-x64 (self-contained) and runs them in a Darling prefix through
`scripts/darling-runner` (a reflection runner: xUnit's own runner needs SHA-256, and .NET's Apple crypto library doesn't
load under Darling), then HelloWorld headless and in Xvfb windows (Metal, software, HarfBuzz.Net), writing logs and
screenshots to `GPUI_DARLING_DIR` (default `/tmp/gpui-darling`); `--no-build` reruns, project names narrow it. For
other apps, `dotnet publish <project> -c Release -r osx-x64 --self-contained` and run
`darling shell /Volumes/SystemRoot/<host path>/<app>` (Darling sees the host's `/` there) with `DISPLAY` set and
`DOTNET_EnableWriteXorExecute=0`; start `openbox` in the Xvfb for title bars and window closing. Darling is evidence,
not macOS: what it lacks is listed under "Checked under Darling" in TODO.md.
iOS code can't run here: the simulator needs Xcode on macOS and Darling has no UIKit. `Gpui.Platform.iOS` stays a plain
`net11.0` library (raw objc interop, no Microsoft.iOS bindings) so it builds everywhere; keep its logic in UIKit-free
classes (`TextInputSession`, `IosEvents`, `KeyboardInsets`, `IosApplicationState`) tested by `tests/Gpui.Platform.iOS.Tests`.
UIKit callbacks record native state and defer GPUI's part with `IosPlatform.Defer`. How to run it in the simulator is
in `examples/HelloWorld.iOS/README.md` and TODO.md ("Next session on macOS: iOS simulator").
Android code runs in the Android emulator here, without KVM: `scripts/android-emulator-test.sh --setup` downloads the
SDK command-line tools, emulator, platform tools and an x86_64 API 30 image into `GPUI_ANDROID_DIR` (default
`/tmp/gpui-android`, about 6 GB) and creates the AVD; `scripts/android-emulator-test.sh` boots it on QEMU's TCG
(`ANDROID_I_WANT_MY_TCG=yes -accel off`, 5–10 minutes), builds `examples/HelloWorld.Android` (needs
`dotnet workload install android` and a JDK), installs it and drives it with adb (tap, soft keyboard and IME typing,
back, scroll, rotation, background/resume), checking its logcat lines and saving screenshots. Frames take seconds under
TCG and Vulkan can't present there (it falls back to software), so it is evidence, not a device: see "Checked in the
Android emulator" in TODO.md. Keep Android logic in `Gpui.Platform.Android` (tested by `tests/Gpui.Platform.Android.Tests`
with a fake `IAndroidHost`) and the Java-facing host thin; Java callbacks defer GPUI's part with `AndroidPlatform.Defer`.
The `wine-darling-testing` skill (`.claude/skills/wine-darling-testing/SKILL.md`) walks through Wine and Darling, and how
to tell a port bug from a Wine or Darling gap; the `android-emulator-testing` skill does the same for the emulator.

Validate on Linux first (this container: build, unit tests, headless rendering,
X11 under `xvfb-run`). macOS and Windows are validated in separate sessions; when
you change a platform backend you cannot run, say so in TODO.md under that
platform.

## Coding rules

These carry over the spirit of the Rust project's `AGENTS.md`.

- **Modern C#.** File-scoped namespaces, `readonly record struct` for small values,
  primary constructors, collection expressions, `required`/`init`, pattern
  matching, `static abstract` interface members where generic math helps,
  `[LibraryImport]` (source-generated P/Invoke), `[InlineArray]` for fixed buffers.
- **Async.** Anything that can wait is async (`Task`/`ValueTask`). UI state is
  touched only on the foreground executor; blocking work goes to the background
  executor. Never block the foreground thread (`.Result`, `.Wait()`, sleeps).
  Never `std::thread`-style raw threads: use the executors.
- **Allocations.** Hot paths (layout, paint, scene building, rendering, text
  shaping, event dispatch) must not allocate per frame in steady state. Use
  `Span<T>`/`ReadOnlySpan<T>`, `stackalloc` for small bounded buffers,
  `ArrayPool<T>`/`ObjectPool<T>` (see `Gpui.Util.Pooling`) and reusable
  `PooledList<T>`. Clear-and-reuse frame buffers instead of reallocating.
- **SIMD.** Use `System.Numerics.Vector<T>` / `Vector128/256` where it pays off
  (rasterization, blending, color conversion), with a scalar fallback.
- **Types.** Prefer types that make incomplete changes fail to compile. Match enums
  exhaustively with `switch` expressions (no `_` default for GPUI enums). Give
  identifiers newtypes (`readonly record struct EntityId(ulong Value)`) instead
  of bare `ulong`/`string`. Prefer enums over `bool` parameters.
- **Unsafe/FFI.** Write a `// SAFETY:` comment for each `unsafe` block. Don't trust
  OS nullability. Memory handed to the OS must outlive every use the OS can make
  of it (pin or use native memory). Structs shared with shaders must match the
  shader layout exactly (`[StructLayout(LayoutKind.Sequential, Pack = ...)]`,
  explicit padding fields).
- **Platform callbacks** never update `App` or a window synchronously; defer to
  the foreground executor.
- **Cached views**: anything that changes what a cached view paints must be part of
  its reuse key. Frame buffers indexed by recorded ranges are append-only.
- **Callbacks stored on entities** capture `WeakEntity<T>`, not `Entity<T>`.
- **Tests.** Write the regression test first. Never assert wall-clock durations or
  sleep to order work; drive the deterministic `TestDispatcher` clock instead.
  Break the code under test by hand once to see a new test fail.

## Porting conventions

- Rust `snake_case` → C# `PascalCase`; Rust modules → namespaces under `Gpui`.
- Rust traits → interfaces; associated types → generic parameters.
- Rust `Option<T>` → nullable (`T?`); `Result<T>` → exceptions for programmer
  errors, `bool TryXxx(out T)` or a result type for expected failures.
- Rust `Rc<RefCell<App>>` → a single-threaded `App` owned by the foreground
  thread; reentrancy is detected and throws like Rust's double-borrow panics.
- Entities: `Entity<T>` is a strong handle; the entity is released when every
  strong handle is unreachable and the app flushes effects (GC-assisted; tests
  can force it with `App.CollectReleasedEntities()`).
- `cx.notify()` / `cx.emit()` / observers / subscriptions keep their Rust names
  in PascalCase (`cx.Notify()`, `cx.Emit(evt)`, `cx.Observe(...)`).
- Tailwind-like style helpers (`.Flex().FlexCol().Gap3().Bg(...)`) are generic
  extension methods on `IStyled` that return the receiver's type.
