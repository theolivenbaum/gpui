# GPUI for .NET

A pure C# port of [GPUI](https://github.com/zed-industries/gpui), the GPU-accelerated UI framework behind
[Zed](https://zed.dev), on .NET 11, for Windows, Linux and macOS. It keeps GPUI's model and API shape (in
PascalCase) and its behaviour, with no Rust or other native code of its own.

This is not the Rust crate. The original Rust sources are kept, unmodified, in [`.references/gpui`](.references/gpui)
as the specification.

**Status:** Linux is fully validated: X11, Wayland, headless, and the software and Vulkan renderers, covered by about
3,900 tests. The Windows and macOS backends compile on every OS but haven't been run yet, nor has the experimental iOS
backend. [TODO.md](TODO.md) tracks what's left on each platform.

```csharp
using Gpui;
using Gpui.Platform;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;

Application.Create().Run(cx =>
    cx.OpenWindow(new WindowOptions(), (_, app) => app.New(() => new Hello())));

sealed class Hello : IRender<Hello>
{
    public IIntoElement Render(Window window, Context<Hello> cx) =>
        Div().Flex().Size(Px(300)).JustifyCenter().ItemsCenter()
             .Bg(Rgb(0x505050)).TextColor(White()).TextXl()
             .Child("Hello, World!");
}
```

## What's in it

- **The same model as GPUI.** It has entities and contexts, and views that render element trees every frame, with
  cached views reused across frames. Styling is Tailwind-like. The port also covers:
  - actions and key bindings, focus and tab navigation;
  - drag and drop, tooltips and popovers, animations;
  - lists and virtualized lists, scrolling;
  - an inspector and a profiler, and accessibility.

  API names follow Rust in PascalCase (`cx.Notify()`, `cx.Observe(...)`).
- **Layout:** a full port of [Taffy](https://github.com/DioxusLabs/taffy) 0.16.1, the version GPUI uses, covering
  flexbox, block and CSS grid. It passes all 1,449 of Taffy's fixture tests.
- **Text:** shaping (OpenType and Apple AAT), font fallback, bidirectional text, color emoji, variable fonts, and
  hinted glyphs like GPUI's swash rasterizer. These come from
  [HarfBuzz.Net](https://github.com/curiosity-ai/harfbuzz), a pure C# port of HarfBuzz.
- **Images and SVG:** PNG, APNG, JPEG, GIF, BMP and WebP decoders, and an SVG renderer, all in C#. Images can also
  load over HTTP.
- **Renderers:** a SIMD software renderer, which can also draw on several threads, a Vulkan renderer, a Direct3D 11
  renderer and a Metal renderer. Turn Vulkan on with `GPUI_RENDERER=vulkan`. Direct3D 11 is the default on Windows and
  Metal on macOS, as in Rust (neither run on its OS yet); `GPUI_RENDERER=software` keeps the software renderer.
- **Platforms:**
  - Linux: X11 and Wayland (`GPUI_PLATFORM=wayland|x11|headless` forces one). A pure C# D-Bus client handles file
    dialogs and other portals, notifications, the secret service and the AT-SPI accessibility bridge.
  - Windows: Win32.
  - macOS: AppKit.
  - iOS (experimental, as in Rust): UIKit, with touch gestures, the soft keyboard and native text input, safe-area
    insets and the back gesture; see [`examples/HelloWorld.iOS`](examples/HelloWorld.iOS).
  - Headless, for tests and screenshots.
- **No native dependencies** beyond the OS's own libraries:
  - Linux: libX11 and the X extension libraries, or libwayland-client and libxkbcommon.
  - Windows: user32 and gdi32; d3d11, dxgi, dcomp and d3dcompiler_47 for Direct3D 11.
  - macOS: AppKit, CoreGraphics, QuartzCore and Metal.
  - iOS: UIKit, CoreGraphics, QuartzCore and Metal.
  - The Vulkan loader, only when Vulkan is turned on.

  No reflection-based serialization and no runtime code generation, so apps can be trimmed and AOT-compiled.
- **All 50 GPUI examples** are ported under [`examples/`](examples).
- **Sample apps** under [`samples/`](samples): a database explorer, file explorer, disk usage viewer, video editor and
  paint app, plus a gallery of their shared controls. Each can be drawn in a macOS-like or a Windows 11 style
  (`--style macos|windows`). See [samples/README.md](samples/README.md) for screenshots.
- **Port-only extensions,** all opt-in, so defaults stay identical to Rust GPUI: fractional line heights and text
  widths, per-side border colours, multi-stop, radial and repeating gradients, letter-spacing, text shadows,
  transforms (including percentage translation), `calc()` lengths, sticky positioning, CSS-style shadow clipping,
  aspect ratio for content-sized boxes, CSS `overflow-wrap` and soft hyphens, WOFF/WOFF2 fonts, background images
  (`background-size`/`-position`/`-repeat`/`-origin`/`-clip`), `border-image`, conic gradients, Chromium's line
  breaking and baselines, CSS min-content widths for wrapping text, variable font axes (`font-variation-settings`) and optical sizing, and offscreen effect layers
  for CSS `filter`, `backdrop-filter` and `mask-image` (both renderers, compared with Chromium in `tests/Gpui.Tests/Chromium`). They
  exist for [Tesserae on GPUI](https://github.com/curiosity-ai/tesserae-gpui), which draws a CSS component library
  with them. The list, with the API for each, is in [TODO.md](TODO.md#port-only-extensions-not-in-rust-gpui-opt-in-defaults-unchanged).

## Faithfulness and performance

- **Benchmarks:** [`benchmarks/`](benchmarks) runs the same workloads, through the same timing harness, against the
  original Rust GPUI. Every benchmark (frames, layout, text shaping, glyph rasterization) is within 10% of the original
  or faster. Steady-state frames allocate only a few kilobytes. The latest numbers are in
  [benchmarks/README.md](benchmarks/README.md).
- **Visual tests:** the original's own visual-test scenes are rendered with Rust GPUI and committed. The port's
  renderings are held to a per-scene limit against them (`tests/Gpui.VisualTests`).

## Building

```sh
dotnet build Gpui.slnx
dotnet test --solution Gpui.slnx                                      # on Linux CI: xvfb-run -a dotnet test ...
dotnet run --project examples/HelloWorld
dotnet run --project examples/HelloWorld -- --screenshot hello.png   # headless, writes a PNG
```

- **Packages:** every library under `src/` is a NuGet package (`Gpui`, `Gpui.Platform`, `Gpui.Text`, ...).
  `scripts/pack.sh <version>` builds them locally; `.devops/build-nuget.yml` is the Azure DevOps release pipeline.
- **Project layout:** [CLAUDE.md](CLAUDE.md) gives the project layout, build and test setup (including the Wayland and
  X11 test environments) and coding conventions.
- **Port status:** [TODO.md](TODO.md) holds the port's status and the map from Rust crates to C# projects.

Licensed under Apache-2.0, like GPUI.
