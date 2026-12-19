# GPUI → C# port: work plan

Status legend: ✅ done · 🟡 partial · ⬜ not started · 🧪 written but untested (needs the target OS)

Last updated: 2026-12-19 (Linux container session).

## Validation status by platform

| Platform | Build | Unit tests | Runs a window | Notes |
|---|---|---|---|---|
| Linux (X11) | ✅ | ✅ all passing, incl. 59 Xvfb end-to-end (`Gpui.Platform.Linux.Tests`) | ✅ HelloWorld under Xvfb | Software renderer + MIT-SHM (XPutImage fallback); Vulkan with `GPUI_RENDERER=vulkan` (lavapipe) |
| Linux (Wayland) | ✅ | ✅ 36 passing (`Gpui.Platform.Wayland.Tests`, private Weston) | ✅ HelloWorld on Weston | Software renderer + wl_shm, xdg-shell |
| Linux (headless) | ✅ | ✅ | ✅ `--screenshot` PNG | `GPUI_HEADLESS=1` |
| Windows | ✅ (cross-compiled) | ⬜ run them | 🧪 | Win32 + GDI `SetDIBitsToDevice` |
| macOS | ✅ (cross-compiled) | ⬜ run them | 🧪 | AppKit via objc_msgSend + CGImage layer contents |

### Next session on Windows
1. `dotnet test --solution Gpui.slnx` (all suites should be platform-neutral; `Gpui.VisualTests` compares software
   renders with references made on Linux x64, so a mismatch there is either a determinism bug or a real difference).
2. `dotnet run --project examples/HelloWorld`: check window opens, DPI scaling, resize redraw, close quits.
3. Check key names/`KeyChar` from `ToUnicode`, mouse capture, wheel direction, cursor shapes.
4. Known gaps: no redraw during the modal resize loop; no IME; no file dialogs.

### Next session on macOS
1. `dotnet test --solution Gpui.slnx` (on arm64, watch `Gpui.VisualTests` for SIMD/FMA rounding differences).
2. `dotnet run --project examples/HelloWorld`: window, Retina scale, layer contents, event loop wakeups.
3. Verify `objc_msgSend` signatures (NSRect returns use `_stret` on x86-64 only), `isFlipped` coordinates,
   `postEvent:atStart:` wake from background threads, `windowShouldClose:` close flow.
4. Known gaps: no menu bar / app menu, no CoreText, no IME (NSTextInputClient), no Metal.

## Rust crate → C# project map

| Rust crate (`.references/gpui/crates`) | C# project | Status |
|---|---|---|
| `gpui_util`, `gpui_shared_string` | `Gpui.Util` (pooled collections, FxHash); strings are `string` | 🟡 |
| `gpui_scheduler` | `Gpui.Scheduler` (executors, `TestDispatcher`, `MainThreadDispatcher`, pooled timers) | 🟡 |
| `taffy` (dependency) | `Gpui.Layout` (Taffy 0.9.2 flex/block/grid/leaf; 1022 fixture tests) | 🟡 named grid lines/areas missing |
| `gpui` | `Gpui` | 🟡 see below |
| `gpui_macros` | `scripts/GenerateStyled.cs` → `Styled.Generated.cs`; no derive macros needed | 🟡 |
| `refineable` | hand-written `StyleRefinement`/`TextStyleRefinement` | ✅ |
| `sum_tree` | — | ⬜ (needed for `List` element and text) |
| `gpui_renderer_wgpu` / `_metal` / `_d3d11` | `Gpui.Renderer.Software` (CPU, SIMD), `Gpui.Renderer.Vulkan` | 🟡 Vulkan ✅ on Linux/X11, D3D11/Metal ⬜ |
| `gpui_platform_linux` | `Gpui.Platform.Linux` (X11, Wayland) | 🟡 |
| `gpui_platform_windows` | `Gpui.Platform.Windows` | 🧪 |
| `gpui_platform_macos`, `_apple` | `Gpui.Platform.MacOS` | 🧪 |
| `gpui_platform` | `Gpui.Platform` (`Application`, headless) | 🟡 |
| cosmic-text / swash / font-kit | `HarfBuzz.Net` (package) + `Gpui.Text` | 🟡 |
| `gpui_platform_web`, `_ios` | — | out of scope for now |
| `image` crate (dependency) | `Gpui.Imaging` (PNG/JPEG/GIF/BMP/WebP → premultiplied BGRA, SIMD conversions) | 🟡 |
| `resvg`/`usvg` (dependency) | `Gpui.Svg` (parser + exact-coverage scanline renderer, alpha mask or BGRA) | 🟡 text/filters/patterns ⬜ |
| `gpui_visual_tests` | `tests/Gpui.VisualTests` (all 27 scenes, references at 1x/1.5x, software + Vulkan) | 🟡 |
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
- Scene: all primitive structs, bounds-tree draw orders and layers, allocation-free batch enumeration, paths (flattened).
- Text: `TextSystem` (font id/metrics caching, two-frame line layout cache, word wrapping), `ShapedLine`/`WrappedLine` painting
  with backgrounds/underline/strikethrough.
- Testing: `TestAppContext`, `TestPlatform`, `TestWindow` (simulate mouse/keys/scroll), deterministic `TestDispatcher` with `SEED`.

### To do (roughly in priority order)
- ✅ **Bounds tree** for draw orders (`scene/bounds_tree.rs` → `Scene/BoundsTree.cs`): paged R-tree with SoA
  lanes (Vector256/Vector128 scans, scalar fallback), three size tiers, max-key pruning, dropping/overwriting of
  contained bounds; `Scene` assigns orders through it (`MaxSharedKind`) and inserts layers as one order each,
  like `push_layer`/`pop_layer`. The batch iterator compares `(order, kind)` like Rust. All Rust tests ported
  (`BoundsTreeTests`, `SceneTests`). Not ported: native-view layer splitting and `PaintOperation` replay
  (`FlatLayer`), since the port has neither native views nor recorded paint operations yet.
- ⬜ Quad splitting (`insert_quad` interior/strip split) — only a GPU optimization; software renderer doesn't need it.
- ⬜ **Cached views / `View::cached`** with reuse keys and append-only frame buffers (`window/frame_records.rs`).
- ✅ Elements: `UniformList`, `List` (Fenwick height index instead of `SumTree`), `Anchored`, `Deferred`,
  `WithAnimation`/`WithAnimations` (oneshot chains, repeat, easing, steps, max fps), tooltips (500 ms delay, window-edge
  flip), drag & drop (`OnDrag`/`OnDrop`/`DragOver`/`CanDrop`, 2 px threshold, preview overlay), `Group`/`GroupHover`/
  `GroupActive` (innermost-group stack, paint-time style like GPUI). Tests: `ListTests`, `InteractionTests`.
- ✅ Elements: `Img` (asset/file/`file://`/`RenderImage`/`Image`/custom sources, `ObjectFit`, rounded corners, grayscale,
  loading (200 ms delay)/fallback, animated GIFs via `RequestAnimationFrame`, `RetainAllImageCache` entities) and
  `SvgElement` (`Elements.Svg()`: asset path/file/bytes, text-color tint, `Transformation`), `Window.PaintImage`/`PaintSvg`/
  `UseAsset`/`GetAsset` (`Window.Images.cs`). Tests: `ImageTests`. ⬜ `ImageCacheElement` (cache for a subtree),
  HTTP image loading (no HTTP client), re-rasterizing SVG images at paint size.
- ✅ Animations (`Elements/Animation.cs`, `Elements/Spring.cs`): `WithSpring` (`SpringAnimation.New(config).To(...)`,
  analytic `SpringConfig.Step/StepRamp/SettleTime/SampledEasing`, `SpringPlayback` running/paused/stopped/completed/
  cancelled, `AnimationPhase` interpolation incl. shortest-hue `Hsla`), `Animation.RepeatSynced()` (phase from
  `App.SyncedAnimationEpoch`, integer-tick modulo), `App.SetReduceMotion` (static frames, no frame requests),
  `SvgElement.WithTimedTransformation(TimedTransformation)` (per-value easing, alternate, max fps). Tests:
  `AnimationTests` (ports of the Rust animation/spring/svg tests). Difference: Rust animates timed SVGs in the
  retained scene (`SpriteAnimation`) without rendering views; the port redraws the window each animation frame.
- ⬜ Elements: `Surface`, hoverable tooltips,
  external (OS) drag payloads, drag cursor styles, `focus_visible`/`in_focus` styles.
- 🟡 Text input: `ElementInputHandler`/`IEntityInputHandler` and the platform adapter are done; IME composition on
  every backend remains.
- ✅ Keymap: multi-keystroke sequences, context predicate grammar, NoAction, pending input timeout.
- ✅ Tab stops: `FocusHandle.TabIndex/TabStop`, `Div.TabIndex/TabGroup`, `Window.FocusNext/FocusPrev` (port of `TabStopMap`).
  ⬜ `FocusHandle` release tracking, focus-in/out listeners.
- ⬜ Accessibility (AccessKit equivalent: UIA on Windows, NSAccessibility, AT-SPI).
- ✅ Prompts: `Window.Prompt` (native via `IPlatformWindow.Prompt`, default null), in-window `FallbackPromptRenderer`, `SetPromptBuilder`.
  🟡 Native prompt dialogs: X11 uses zenity/kdialog when installed (`LinuxFileDialogs.Prompt`); ⬜ NSAlert, TaskDialog, XDG portal, Wayland.
- 🟡 Menus: `Menu`/`MenuItem`/`OsAction`, `App.SetMenus/GetMenus/SetDockMenu`, `IPlatform.InstallMenus` + `AppMenuCallbacks` (validate = availability + highest-precedence binding, dispatch to the active window). ⬜ native NSMenu (macOS), jump lists (Windows); Linux has no global menu bar.
- ⬜ Context menus, system notifications, file dialogs.
- 🟡 Window decorations API: `StartWindowMove/StartWindowResize/ShowWindowMenu/SetClientInset/RequestDecorations/TitlebarDoubleClick`,
  `Decorations`/`Tiling`/`WindowControls`, `Div.WindowControlArea` + `PlatformWindowCallbacks.HitTestWindowControl` (default
  no-op platform methods). ✅ Wayland (`xdg_toplevel.move/resize/show_window_menu`, tiling states). ⬜ Backends: `_NET_WM_MOVERESIZE` (X11),
  `WM_NCHITTEST` (Windows), traffic lights (macOS). ⬜ window positioning on displays, blurred background.
- ✅ Asset system: `IAssetSource` (filesystem, embedded resources, composite), `cx.SetAssetSource`, `AssetCache` global
  (`IAsset<TSource, TOutput>`, one shared load per source, waiting views notified on completion), `RetainAllImageCache`.
- ✅ Added for the examples: `Div.OnMouseDownOut/OnMouseUpOut/WhenSome/Map/TabStop`, `App.ObserveKeystrokes`
  (`KeystrokeEvent`), `IPlatform.KeyboardLayout` (default "unknown"; ⬜ query it on X11/Wayland/Windows/macOS),
  `Window.LineHeight()`, `StyleRefinement : IStyled` (fluent `.Hover(s => s.Bg(...))`), `TextOverflow`/`TextDecoration*`
  helpers, `StyledText(...).WithHighlights(...)`, `ContainerQuery`, `Canvas<TState>(prepaint, paint)`,
  `ListState.MeasureAll/MaxOffsetForScrollbar/ScrollPxOffsetForScrollbar/ViewportBounds`,
  `UniformListScrollHandle.Bounds/Offset/SetOffset/ContentHeight`, `PathBuilder.Stroke/Fill/WithStyle/DashArray/ArcTo/AddPolygon`
  (strokes via `Gpui.Svg`'s stroker), `TestWindowHandle.SimulateInput(string)`. Fixes: `Div` pushes its text style during
  prepaint too (custom elements shaping text there saw the parent's size); fill paths close their last contour implicitly; element pools are per thread (parallel test apps raced on the shared stacks); a key the window typed as text is reported as handled, so X11 (which types unhandled keys itself, as in Rust) no longer inserts it twice.
- ⬜ Hot reload, inspector, profiler/frame records, debug overlay.
- ⬜ Gestures (pinch, touch, long press).
- ✅ Default palette (`Colors`, `GlobalColors`, `cx.DefaultColors()`). ⬜ `ColorSpace` everywhere.
- ⬜ `SharedString`/`SharedUri` decision: currently plain `string`.
- 🟡 `AppContext` name collides with `System.AppContext` (use `System.AppContext` explicitly in apps); consider renaming.

## Layout (`src/Gpui.Layout`)
- ✅ Flexbox, block (with margin collapsing), leaf/measure, absolute positioning, caching, rounding (disabled by GPUI).
- ✅ **CSS Grid** (port of Taffy 0.9.2 `compute/grid`): explicit/implicit tracks, auto-placement (row/column, sparse/dense),
  track sizing (fixed, %, fr, `minmax`, `fit-content`, auto/min-/max-content), `repeat()` with counts and auto-fill/auto-fit,
  gaps, track alignment (justify/align-content) and item alignment (justify-items/-self, align-items/-self, auto margins),
  absolutely positioned children with grid-line insets, first-baseline. 280 Taffy grid fixtures (grid, blockgrid, gridflex,
  border-box variants) pass; zero steady-state allocations. GPUI's `GridCols`/`GridRows`(`MinContent`/`MaxContent`) map to
  `repeat(N, minmax(...))` (track lists cached per template), `ColSpan`/`ColStart`/`RowSpan`/... to `grid-row`/`grid-column`.
- ⬜ Grid: named lines and `grid-template-areas` (Taffy's `NamedLineResolver`), `item_is_replaced`, calc(). GPUI doesn't
  expose them, so the port stops at line numbers and spans. GPUI also doesn't map justify-items/justify-self (the layout
  engine supports them).
- ⬜ Content-box fixture variants: the generator translates only Taffy's `__border_box` tests (GPUI is border-box only).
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
- ✅ Software: monochrome sprites scale (box filter) when the tile size differs from the bounds (2× SVG masks).
- ✅ Software: monochrome sprite transformations (inverse-mapped pixel centers, bilinear tile sampling, like the Vulkan shader).
- ⬜ Software: polychrome sprite transformations, subpixel (LCD) sprites, multi-threaded tile rendering on the background executor.
- 🟡 **Vulkan** (`src/Gpui.Renderer.Vulkan`): hand-written P/Invoke over libvulkan (function pointers via
  `vkGetInstanceProcAddr`/`vkGetDeviceProcAddr`), device selection (discrete > integrated > virtual > CPU;
  `GPUI_VULKAN_DEVICE` picks by name), `GPUI_VULKAN_VALIDATION=1` turns on the Khronos layer + debug messenger.
  - ✅ All primitive kinds, one pipeline each, premultiplied-alpha blending, content masks as pixel-rect geometry +
    fractional mask coverage in the shader. Shaders (`Shaders/*.vert|frag`, GLSL) port the software renderer's math
    (itself a port of the WGSL); SPIR-V is committed in `Shaders/Spirv.g.cs`, regenerate with `Shaders/compile.sh`
    (needs `glslang-tools`).
  - ✅ Paths: exact area coverage per pixel in the fragment shader (loops the path's edges, same result as the software
    accumulation), nonzero + even-odd, solid and gradient fills. No intermediate texture.
  - ✅ GPU atlas (`VulkanAtlas`: R8 mono/subpixel, BGRA8 poly, staged uploads flushed at frame start, new textures
    cleared). Texture ids are never reused, so sprites referring to evicted textures (`Clear`, device loss) are
    skipped instead of sampling the wrong pixels.
  - ✅ Per-frame persistently mapped, growable instance buffers (2 frames in flight); zero managed allocations per
    frame in steady state (tested).
  - ✅ Headless offscreen target with readback into a `Framebuffer` (`VulkanRenderer`). Pixel parity with the software
    renderer is tested on lavapipe: every scene in `tests/Gpui.Renderer.Vulkan.Tests` currently matches **exactly**
    (max channel delta 0–1, tolerance ±3).
  - ✅ Presentation: `VulkanSurfacePresenter` (VK_KHR_xlib_surface, VK_KHR_wayland_surface; FIFO; swapchain
    recreation on resize / out-of-date). X11 windows use it with `GPUI_RENDERER=vulkan`
    (`X11/X11VulkanPresenter.cs`), falling back to software if init fails or the device is lost. Smoke-tested under
    Xvfb + lavapipe (pixels read back with XGetImage, resize recreates the swapchain).
  - ⬜ Paths loop over all of a path's edges per pixel: fine for UI icons/charts, slow for huge paths. Bin edges into
    tiles/rows (compute pass) like the WGSL path tiles.
  - ⬜ Device-loss recovery that recreates the device in place (today: the X11 window falls back to software).
  - ⬜ Wayland surface creation is written but untested (no Wayland backend yet); Win32/Metal surfaces not written.
  - ⬜ Quad splitting / opaque pass / depth-based overdraw reduction from the Rust renderer; surfaces (video) primitive.
  - ⬜ Subpixel sprites draw as grayscale coverage (as the software renderer). sRGB swapchain formats are not handled
    specially (UNORM preferred; blending happens in sRGB-encoded space like GPUI).
  - ✅ Fixed: untransformed monochrome sprites whose tile size differs from their bounds (2× SVG masks) were drawn
    1:1 instead of scaled (`UntransformedSpritesWithLargerTilesScaleDown`, found by the visual tests).
  - ⬜ Not validated on a real GPU yet (only lavapipe in this container); try a discrete GPU + validation layer.
- ⬜ GPU: D3D11 (Windows) via COM, Metal (macOS) via objc; port the HLSL/MSL shaders from `.references`.

## Platforms
- Linux X11 (`src/Gpui.Platform.Linux/X11`, E2E suite `tests/Gpui.Platform.Linux.Tests` runs its own Xvfb per class, injects
  input with XTest, reads pixels back with XGetImage, round-trips selections with xclip, and uses a tiny in-test EWMH WM
  and XDND source; it skips when Xvfb is missing):
  - ✅ CLIPBOARD + PRIMARY (`X11Platform.WriteToPrimary/ReadFromPrimary`): owner side answers TARGETS/UTF8_STRING/STRING/TEXT/
    text/plain(;charset=utf-8)/TIMESTAMP, INCR above 256 KiB; reader waits for SelectionNotify/INCR chunks with a 4 s
    timeout, queuing all other events (no re-entrancy) and answering selection requests meanwhile. E2E: both directions,
    INCR both directions (1 MB / 6 MB), SelectionClear, unresponsive owner, events during a read.
    ⬜ clipboard-manager handover (SAVE_TARGETS) on exit, MULTIPLE, images.
  - ✅ EWMH: Zoom/ToggleFullscreen via _NET_WM_STATE (property edit before mapping), WindowBounds with restore bounds,
    Minimize (WM_CHANGE_STATE), Activate (_NET_ACTIVE_WINDOW, XSetInputFocus without a WM), _NET_WM_NAME/WM_NAME, WM_CLASS
    from AppId, _NET_WM_PID, WM_NORMAL_HINTS (min size in device px, fixed size when not resizable), window types
    (PopUp = override-redirect notification, Dialog = modal transient that blocks its parent), ARGB visual for
    transparent backgrounds. E2E for all. ⬜ _NET_WM_SYNC_REQUEST, client-side decorations/move-resize, icons, urgency.
  - ✅ Text input: XIM (IM server from XMODIFIERS, else Xlib's local compose method; LC_CTYPE switched to UTF-8 if needed),
    Xutf8LookupString, on-the-spot preedit callbacks → marked text (recorded in the callback, applied by the loop), spot
    location from SelectedTextRange/BoundsForRange, commit via input handler, unhandled KeyDown text → ReplaceTextInRange,
    keys named like Rust's keystroke_from_xkb, ModifiersChanged, IsHeld via detectable auto-repeat or release/press
    pairing (15 ms hold-back). E2E: typing, ctrl/named keys, Compose sequence, auto-repeat in both modes, preedit
    application. 🧪 preedit callbacks against a real IM server (IBus/Fcitx) — none under Xvfb. ⬜ XIM instantiate/destroy
    callbacks (IM server restarts), keyboard layout change notifications.
  - ✅ XInput 2.2 pointer events (core fallback; both E2E-tested), smooth-scroll valuators (🧪: Xvfb's XTest pointer has
    no scroll valuators, so only the wheel-button path is exercised), themed cursors via libXcursor, CursorStyle.None,
    `HideCursorUntilMouseMoves`. ⬜ pinch gestures.
  - ✅ Displays from RandR 1.5 monitors (E2E with `xrandr --setmonitor`), scale from options → `GPUI_X11_SCALE_FACTOR`
    (number or `randr`) → Xft.dpi → RandR DPI. ⬜ per-monitor refresh rate, DisplayId placement of new windows.
  - ✅ XDND v5 drops → FileDropEvent (Entered/Pending/Submit/Exited), E2E with a protocol-level drag source.
  - ✅ MIT-SHM presents (XPutImage fallback, `GPUI_X11_NO_SHM=1`), Expose repaints the last frame without a new one.
  - ✅ File dialogs and prompts via zenity/kdialog child processes (`GPUI_FILE_DIALOG=zenity|kdialog|none`); null when
    neither exists. ⬜ XDG desktop portal over D-Bus (what Rust uses).
  - ✅ Fixed: `Div` kept the pending mouse-down in a per-frame closure, so a frame drawn between mouse down and up lost
    the click. It now lives in element state (`ClickAcrossFramesTests`).
- Linux Wayland: 🟡 `src/Gpui.Platform.Linux/Wayland/`, pure P/Invoke to libwayland-client (protocol tables built in
  native memory, `wl_proxy_marshal_array_flags`, `[UnmanagedCallersOnly]` listener tables), libwayland-cursor, libxkbcommon.
  ✅ xdg-shell toplevels (configure/ack, close, maximize/fullscreen/minimize requests, min/max size, title/app id),
  wl_shm double buffering from memfd, wl_surface.frame pacing, integer scale (wl_output scale / preferred_buffer_scale) and
  fractional-scale-v1 + viewporter (🧪 Weston 13 lacks fractional scale), xdg-decoration (server-side requested; 🧪 Weston
  has none), pointer (enter/leave/motion/buttons/click counts, wheel lines/continuous pixels), xkb keyboard (keymap fd,
  modifiers, keystroke translation ported from `keystroke_from_xkb`, key repeat from repeat_info), cursor themes,
  CLIPBOARD via wl_data_device (both directions, text), outputs as displays, eventfd wakeups, protocol errors surface as
  exceptions after dispatch. Verified against Weston 13 (headless + X11 backend in Xvfb): pixels via shm buffer and
  `weston-screenshooter`, wl-copy/wl-paste round-trip, xdotool-injected clicks/keys/wheel.
  ⬜ primary selection, drag and drop (FileDropEvent), xdg-activation (`Activate`), text-input-v3 IME, dead keys/compose,
  client-side decorations and resize edges when the compositor has no xdg-decoration, popups/layer-shell, touch, pointer
  gestures, cursor animation, appearance/file dialogs via xdg-desktop-portal, damage tracking, Vulkan renderer.
  Integer HiDPI verified on a Weston scale-2 output. Untested here: KDE/GNOME/wlroots compositors, fractional scaling.
- Windows: 🧪 see checklist above. ⬜ D3D11/DirectComposition, TSF/IMM32, IFileDialog, dark mode, per-monitor displays.
- macOS: 🧪 see checklist above. ⬜ menus, CVDisplayLink pacing, NSTextInputClient, open/save panels.

## Infrastructure
- 🧪 CI for the .NET port: `.github/workflows/dotnet.yml` (ubuntu-24.04/windows/macos matrix; .NET from `global.json`
  via `actions/setup-dotnet`; Linux installs Xvfb/X11 tools, Weston, sway, wtype + wl-clipboard, lavapipe and Noto fonts and runs the
  tests under `xvfb-run`; every example's headless `--screenshot` is uploaded as `screenshots-<os>`, visual-test
  failures as `visual-failures-<os>`). Validated here: YAML parses, the apt packages resolve, and the Linux
  restore/build/test/screenshot commands pass in this container. Not yet run on GitHub: check that setup-dotnet finds
  the preview SDK and that the visual references match on Windows/macOS (x64 vs arm64 float paths). The original
  Rust workflows stay disabled (`*.yml.disabled`).
- ✅ Visual regression tests (`tests/Gpui.VisualTests`, see its README): every scene of `gpui_visual_tests` on the test
  platform with the bundled fonts, software-rendered and compared with `References/*.png` (±2 per channel);
  `GPUI_UPDATE_VISUAL_REFERENCES=1` rewrites them. Each scene is also Vulkan-rendered (lavapipe) and compared with
  the same references (±3, ≤0.2% of pixels). Not ported: Rust's translation/cached-view/atlas-pressure
  invariants (only "render twice → identical"), the comparison site. Known differences the references record:
  Arabic paragraph wrapping (RTL wrap bug, see Text), CJK as `.notdef` (no Noto CJK), no SVG `<text>`,
  no color glyphs, no font-feature toggling, completions popover detail text wrapping in `kitchen_sink`.
  ⬜ Fix the Vulkan slash-pattern decode precision (`patterns` differs from software by up to 26 levels).
- ✅ Port-vs-Rust benchmarks (`benchmarks/`, see its README for results). Remaining gaps to close:
  `frame/labels_200` is 2.8× Rust (per-glyph paint, text measure during layout), `layout/flex_grid` 1.5×,
  glyph rasterization 1.4×.
- ⬜ Add the benchmarks to CI and track regressions; add scroll/hover/input-latency scenarios.
- ⬜ NuGet packaging.
- ✅ `examples/Image`, `examples/Svg` (headless `--screenshot`). The image example uses a `file://` URI instead of HTTP.
- 🟡 Examples ported from `crates/gpui/examples` (one console project each under `examples/`, all with headless
  `--screenshot path.png` via `examples/Shared/ExampleApp.cs`; tests in `tests/Gpui.Examples.Tests` render every example
  and drive Input, TabStop, FocusVisible, DragDrop, Popover and Painting through simulated input):
  ✅ Input (TextInput editor: actions + keymap in context `TextInput`, grapheme-aware cursor movement, selection, mouse
  drag/shift-click selection, platform clipboard, IME marked text, keystroke log; typing verified on X11 under Xvfb),
  UniformList, ListExample, Scrollable, DragDrop, TabStop (verified on X11), Anchor, Popover, Shadow, Gradient, Opacity,
  Pattern, Painting, Text, TextWrapper, TextLayout, Tree, DataTable, FocusVisible, WindowDemo (window.rs), WindowShadow,
  GridLayout, Animation (springs: click-to-retarget knob, damping slider, phase-morphing bar, bouncing spinner),
  SvgAnimation (100 timed-transformation spinners + 100 pulses, toggles to `WithAnimation` + `RepeatSynced`), GifViewer,
  ActiveStateBug (tests in `AnimationExampleTests`). Known differences: SvgAnimation's render counter climbs in timed
  mode too (no retained-scene sprite animation); Painting omits lyon's Rust logo (path data not ported); WindowDemo doesn't log
  `observe_window_bounds` and has no macOS "Hide Application" button; WindowShadow doesn't refresh on appearance
  changes (no observer yet); TextWrapper's ellipsis/truncate rows clip instead of adding "…" (`TextOverflow` isn't
  implemented by `TextElement` yet); Text's emoji/CJK fall back to tofu without system fonts.
  ⬜ Skipped: image_gallery/image_loading (HTTP image loading; could use `file://`), a11y, native_view,
  native_view_appkit_field, set_menus (native menus), system_notifications, layer_shell, mouse_pressure (pressure
  events), window_positioning, window_movable, move_entity_between_windows, toggle_headless, on_window_close_quit
  (needs `App.OnWindowClosed`), ownership_post, paths_bench, testing, view_example.
- ✅ Imaging: WebP (`WebPDecoder`, `WebPLossless`, `Vp8Decoder`, ported from the `image-webp` crate GPUI's `image`
  uses): VP8L (all transforms, color cache, meta Huffman codes), lossy VP8 key frames (segments, partitions, all
  intra modes, normal/simple loop filter, libwebp's fancy upsampling), `ALPH` (raw/lossless, all filters),
  animation (`ANIM`/`ANMF`, offsets, blend/no-blend, dispose to transparent). Fixtures from Pillow/libwebp
  (`Fixtures/generate_webp.py`) decode bit-exactly; `WebPSyntheticTests` builds streams for every VP8L predictor,
  every alpha filter and frame blending. ⬜ Faster paths (the VP8 decoder is scalar, allocation-light, not SIMD).
- ⬜ Imaging: APNG, 12-bit/arithmetic JPEG, PNG gamma/iCCP,
  CMYK JPEG ICC handling. SVG: `<text>` (via HarfBuzz.Net outlines), `<image>`, filters, patterns, markers,
  `@media`/attribute/pseudo-class selectors.
