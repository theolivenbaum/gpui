# GPUI for .NET

A port of [GPUI](https://github.com/zed-industries/gpui), the GPU-accelerated UI framework behind
[Zed](https://zed.dev), from Rust to pure C# on .NET 11, for Windows, Linux and macOS.

**Status:** Linux is fully validated: X11, Wayland, headless, and the software and Vulkan renderers, covered by about
3,200 tests. The Windows and macOS backends compile on every OS but haven't been run yet. [TODO.md](TODO.md) tracks
what's left on each platform.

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
- **Renderers:** a SIMD software renderer, which can also draw on several threads, and a Vulkan renderer. Turn Vulkan
  on with `GPUI_RENDERER=vulkan`.
- **Platforms:**
  - Linux: X11 and Wayland (`GPUI_PLATFORM=wayland|x11|headless` forces one). A pure C# D-Bus client handles file
    dialogs and other portals, notifications, the secret service and the AT-SPI accessibility bridge.
  - Windows: Win32.
  - macOS: AppKit.
  - Headless, for tests and screenshots.
- **No native dependencies** beyond the OS's own libraries:
  - Linux: libX11 and the X extension libraries, or libwayland-client and libxkbcommon.
  - Windows: user32 and gdi32.
  - macOS: AppKit and CoreGraphics.
  - The Vulkan loader, only when Vulkan is turned on.

  No reflection-based serialization and no runtime code generation, so apps can be trimmed and AOT-compiled.
- **All 50 GPUI examples** are ported under [`examples/`](examples).
- **Five sample apps** under [`samples/`](samples) (database explorer, file explorer, disk usage, video editor, paint) in a shared macOS-like style.

## Faithfulness and performance

- **Benchmarks:** [`benchmarks/`](benchmarks) runs the same workloads, through the same timing harness, against the
  original Rust GPUI. Frames, layout, text shaping and glyph rasterization are within 10% of the original or faster.
  Steady-state frames allocate only a few kilobytes. The latest numbers are in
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

- **Project layout:** [CLAUDE.md](CLAUDE.md) gives the project layout, build and test setup (including the Wayland and
  X11 test environments) and coding conventions.
- **Port status:** [TODO.md](TODO.md) holds the port's status and the map from Rust crates to C# projects.
- **Rust sources:** the original Rust sources are kept in [`.references/gpui`](.references/gpui) as the
  specification.

Licensed under Apache-2.0, like GPUI.
