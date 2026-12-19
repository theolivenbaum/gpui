# GPUI → C# port: work plan

Status legend: ✅ done · 🟡 partial · ⬜ not started · 🧪 written but untested (needs the target OS)

Last updated: 2026-12-18 (Linux container session).

## Validation status by platform

| Platform | Build | Unit tests | Runs a window | Notes |
|---|---|---|---|---|
| Linux (X11) | ✅ | ✅ 996 passing | ✅ HelloWorld under Xvfb | Software renderer + XPutImage |
| Linux (headless) | ✅ | ✅ | ✅ `--screenshot` PNG | `GPUI_HEADLESS=1` |
| Windows | ✅ (cross-compiled) | ⬜ run them | 🧪 | Win32 + GDI `SetDIBitsToDevice` |
| macOS | ✅ (cross-compiled) | ⬜ run them | 🧪 | AppKit via objc_msgSend + CGImage layer contents |

### Next session on Windows
1. `dotnet test --solution Gpui.slnx` (all suites should be platform-neutral).
2. `dotnet run --project examples/HelloWorld`: check window opens, DPI scaling, resize redraw, close quits.
3. Check key names/`KeyChar` from `ToUnicode`, mouse capture, wheel direction, cursor shapes.
4. Known gaps: no redraw during the modal resize loop; no IME; no file dialogs.

### Next session on macOS
1. `dotnet test --solution Gpui.slnx`.
2. `dotnet run --project examples/HelloWorld`: window, Retina scale, layer contents, event loop wakeups.
3. Verify `objc_msgSend` signatures (NSRect returns use `_stret` on x86-64 only), `isFlipped` coordinates,
   `postEvent:atStart:` wake from background threads, `windowShouldClose:` close flow.
4. Known gaps: no menu bar / app menu, no CoreText, no IME (NSTextInputClient), no Metal.

## Rust crate → C# project map

| Rust crate (`.references/gpui/crates`) | C# project | Status |
|---|---|---|
| `gpui_util`, `gpui_shared_string` | `Gpui.Util` (pooled collections, FxHash); strings are `string` | 🟡 |
| `gpui_scheduler` | `Gpui.Scheduler` (executors, `TestDispatcher`, `MainThreadDispatcher`, pooled timers) | 🟡 |
| `taffy` (dependency) | `Gpui.Layout` (Taffy 0.9.2 flex/block/leaf; 742 fixture tests) | 🟡 grid missing |
| `gpui` | `Gpui` | 🟡 see below |
| `gpui_macros` | `scripts/GenerateStyled.cs` → `Styled.Generated.cs`; no derive macros needed | 🟡 |
| `refineable` | hand-written `StyleRefinement`/`TextStyleRefinement` | ✅ |
| `sum_tree` | — | ⬜ (needed for `List` element and text) |
| `gpui_renderer_wgpu` / `_metal` / `_d3d11` | `Gpui.Renderer.Software` (CPU, SIMD) | 🟡 GPU renderers ⬜ |
| `gpui_platform_linux` | `Gpui.Platform.Linux` (X11) | 🟡 Wayland ⬜ |
| `gpui_platform_windows` | `Gpui.Platform.Windows` | 🧪 |
| `gpui_platform_macos`, `_apple` | `Gpui.Platform.MacOS` | 🧪 |
| `gpui_platform` | `Gpui.Platform` (`Application`, headless) | 🟡 |
| cosmic-text / swash / font-kit | `HarfBuzz.Net` (package) + `Gpui.Text` | 🟡 |
| `gpui_platform_web`, `_ios` | — | out of scope for now |
| `gpui_visual_tests` | — | ⬜ |
| `bench_metrics` | — | ⬜ (use BenchmarkDotNet) |

## Core (`src/Gpui`) — what exists and what's missing

### Done
- Geometry: `Pixels`/`ScaledPixels`/`DevicePixels`/`Rems`, generic `Point/Size/Bounds` over `IUnit<T>`, `Edges`, `Corners`, lengths.
- Color: `Rgba`, `Hsla`, `Background` (solid, linear gradient sRGB/Oklab, pattern slash, checkerboard), shader-compatible layout.
- Style: `Style` (value type), `StyleRefinement`, `TextStyle`, full Tailwind-style fluent API (generated matrix + hand-written).
- App model: `App`, `Entity<T>`/`WeakEntity<T>` (GC-assisted release with finalizer-queued release + release observers),
  `Context<T>` (cached per entity, weak), effects queue (notify/emit/defer/refresh/global observers),
  subscriptions activate after already-queued effects (Rust semantics), globals, `AsyncApp`, `Spawn` on the foreground executor.
- Window: layout → prepaint → paint, element ids/global ids, cross-frame element state, content masks, element offsets,
  text style stack, opacity, hitboxes + hit testing, mouse listeners (capture/bubble), cursor styles, focus,
  dispatch tree with key contexts, keymap matching, actions (element + global), invalidation tracking per rendered view.
- Elements: `Div` (styles, hover/active/focus styles, click, mouse down/up/move, scroll wheel, overflow scrolling,
  key down/up, actions, focus tracking, occlusion), `TextElement` (wrapping, line clamp, alignment), `Canvas`,
  `Empty`, views (`IRender<T>`, `AnyView`), components (`IRenderOnce`).
- Scene: all primitive structs, paint ordering, allocation-free batch enumeration, paths (flattened).
- Text: `TextSystem` (font id/metrics caching, two-frame line layout cache, word wrapping), `ShapedLine`/`WrappedLine` painting
  with backgrounds/underline/strikethrough.
- Testing: `TestAppContext`, `TestPlatform`, `TestWindow` (simulate mouse/keys/scroll), deterministic `TestDispatcher` with `SEED`.

### To do (roughly in priority order)
- ⬜ **Bounds tree** for draw orders (`scene/bounds_tree.rs`) so non-overlapping primitives batch together.
- ⬜ Quad splitting (`insert_quad` interior/strip split) — only a GPU optimization; software renderer doesn't need it.
- ⬜ **Cached views / `View::cached`** with reuse keys and append-only frame buffers (`window/frame_records.rs`).
- ⬜ Elements: `UniformList`, `List` (needs `SumTree`), `Img` + image loading/decoding/cache, `Svg` (needs an SVG
  parser/rasterizer), `Anchored`, `Deferred`, `Animation`/`with_animation`, `Surface`, tooltips, drag & drop, group hover.
- ⬜ Text input: `IPlatformInputHandler` wiring, `ElementInputHandler`, IME composition on every backend.
- ⬜ Keymap: multi-keystroke sequences, full context predicate grammar (`Editor && !vim_mode`), pending input timeout.
- ⬜ Tab stops / focus navigation, `FocusHandle` release tracking.
- ⬜ Accessibility (AccessKit equivalent: UIA on Windows, NSAccessibility, AT-SPI).
- ⬜ Menus (app menu on macOS, context menus), system notifications, file dialogs, prompts.
- ⬜ Window: decorations (client-side), resize edges, window positioning on displays, appearance (dark mode), blurred background.
- ⬜ Asset system (`AssetSource`), `ImageCache`, hot reload, inspector, profiler/frame records, debug overlay.
- ⬜ Spring/easing animations, gestures (pinch, touch, long press).
- ⬜ `Hsla` named palette (`colors.rs`), `ColorSpace` everywhere.
- ⬜ `SharedString`/`SharedUri` decision: currently plain `string`.
- 🟡 `AppContext` name collides with `System.AppContext` (use `System.AppContext` explicitly in apps); consider renaming.

## Layout (`src/Gpui.Layout`)
- ✅ Flexbox, block (with margin collapsing), leaf/measure, absolute positioning, caching, rounding (disabled by GPUI).
- ⬜ **CSS Grid** (`grid_cols`/`grid_rows`/`grid_location` → `repeat(N, minmax(...))`). Currently laid out as flex.
- ⬜ Cross-frame layout reuse (GPUI's `LayoutCache`).
- ⚠️ **Behavior divergence from GPUI:** the port is Taffy 0.9.2, GPUI ships Taffy 0.16.1, and they lay out nested
  `flex-wrap` + `space-between` trees differently (`benchmarks/`, `GPUI_BENCH_CHECK=1`). Chromium agrees with the port
  in the sized case. Decide whether to port 0.16.1 (match GPUI) or keep CSS-correct behavior, and report the 0.16.1
  difference to Taffy upstream if it's a regression.

## Text (`HarfBuzz.Net` package, `src/Gpui.Text`)
- Shaping/parsing/rasterization moved to the HarfBuzz.Net repository (curiosity-ai/harfbuzz), a full C# port of
  HarfBuzz in progress; consumed from the local feed `packages/` until published. Its own TODO.md tracks shaping work.
- ✅ HarfBuzz.Net 0.1.0-preview.2: the full managed HarfBuzz shaping pipeline (all OpenType complex
  shapers: Arabic, Hebrew, Indic, Khmer, Myanmar, USE, Thai, Hangul; 95.6% of HarfBuzz's in-house
  shaping tests, 100% of AOTS; differential tests against native HarfBuzz), TrueType/CFF outlines,
  font collections and CSS matching, SIMD coverage rasterizer.
- ✅ Bidi and script itemization per line (`TextItemizer`: UAX #9 + UAX #24), runs shaped in their
  direction and laid out in visual order, per-cluster font fallback in both directions,
  direction-aware `XForIndex`/`ClosestIndexForX` (`ShapedRun.Direction`); tests in
  `tests/Gpui.Tests/BidiTextTests.cs` (Hebrew/Arabic/Devanagari via Noto fonts when installed).
- 🟡 Wrapping (`TextSystem.ComputeWraps`) and wrapped-line painting split lines at visual x
  positions, which is only right for left-to-right lines. Lines with right-to-left runs should be
  wrapped in logical order and each visual line re-ordered (UAX #9 L1–L2 per line). Paragraph
  direction is always taken from the first strong character (no explicit RTL paragraphs or
  right alignment by default). Pre/post context is not passed across font-run boundaries, so
  Arabic joining breaks where the font changes mid-word.
- ⬜ Variable font instances from GPUI's font API (HarfBuzz.Net shapes with variations; GPUI passes none),
  gvar outlines in the rasterizer, CFF2.
- ⬜ Color glyphs (COLR/CPAL, CBDT, sbix) → polychrome emoji sprites.
- ⬜ Hinting, LCD subpixel AA.
- ⬜ Native text systems: DirectWrite (Windows) and CoreText (macOS) behind `IPlatformTextSystem`, as Rust does.

## Renderers
- ✅ Software: quads (SDF corners, solid/dashed borders, gradients, patterns), blurred shadows (Levien's approximation),
  underlines (straight/wavy), monochrome/polychrome sprites, paths (signed-area accumulation), SIMD row blending, PNG output.
- ⬜ Software: sprite transformations, subpixel (LCD) sprites, multi-threaded tile rendering on the background executor.
- ⬜ GPU: Vulkan (Linux/Windows) via hand-written P/Invoke, D3D11 (Windows) via COM, Metal (macOS) via objc;
  port the WGSL/HLSL/MSL shaders from `.references`. Atlas eviction and device-loss handling (`None` on miss).

## Platforms
- Linux X11: ✅ windows, input (mouse, wheel, keys via XLookupString), cursors, Xft.dpi scale, eventfd wakeups.
  ⬜ selections/clipboard (in-process only), XIM, XShm present, _NET_WM_STATE (maximize/fullscreen), multiple monitors (XRandR), drag & drop.
- Linux Wayland: ⬜ (libwayland-client P/Invoke, xdg-shell, wl_shm buffers, xkbcommon).
- Windows: 🧪 see checklist above. ⬜ D3D11/DirectComposition, TSF/IMM32, IFileDialog, dark mode, per-monitor displays.
- macOS: 🧪 see checklist above. ⬜ menus, CVDisplayLink pacing, NSTextInputClient, open/save panels.

## Infrastructure
- ⬜ CI for the .NET port (Linux/Windows/macOS matrix running build + tests + headless screenshot). The original Rust workflows
  are disabled (`*.yml.disabled`).
- ⬜ Visual regression tests: port scenes from `crates/gpui_visual_tests` and compare PNGs from the headless platform.
- ✅ Port-vs-Rust benchmarks (`benchmarks/`, see its README for results). Remaining gaps to close:
  `frame/labels_200` is 2.8× Rust (per-glyph paint, text measure during layout), `layout/flex_grid` 1.5×,
  glyph rasterization 1.4×.
- ⬜ Add the benchmarks to CI and track regressions; add scroll/hover/input-latency scenarios.
- ⬜ NuGet packaging.
- ⬜ More examples ported from `crates/gpui/examples` (input, scrollable, uniform_list, animation, painting...).
