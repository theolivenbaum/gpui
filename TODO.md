# GPUI → C# port: work plan

Status legend: ✅ done · 🟡 partial · ⬜ not started · 🧪 written but untested (needs the target OS)

Last updated: 2027-01-01 (Linux container session; iOS follow-ups and port-only touch options; Windows backends run under Wine 9.0; iOS backend written, untested;
Android backend run in the Android emulator without KVM).


**Reference revision:** `.references/gpui` is zed-industries/gpui `9b5c8f9` (2026-12-25). It was `edf25d5` before; the
72 upstream commits in between are ported (see "Upstream sync" below).

## Validation status by platform

| Platform | Build | Unit tests | Runs a window | Notes |
|---|---|---|---|---|
| Linux (X11) | ✅ | ✅ all passing, incl. 203 in `Gpui.Platform.Linux.Tests` (Xvfb end-to-end, Openbox, private dbus-daemon, at-spi2-core) | ✅ HelloWorld under Xvfb | Software renderer + MIT-SHM (XPutImage fallback); Vulkan with `GPUI_RENDERER=vulkan` (lavapipe) |
| Linux (Wayland) | ✅ | ✅ 117 passing (`Gpui.Platform.Wayland.Tests`, private Weston, plus headless Sway for protocols Weston 13 lacks) | ✅ HelloWorld on Weston (software and `GPUI_RENDERER=vulkan`) | Software renderer + wl_shm, or Vulkan (lavapipe); xdg-shell |
| Linux (headless) | ✅ | ✅ | ✅ `--screenshot` PNG | `GPUI_HEADLESS=1` |
| Windows | ✅ (cross-compiled) | 🟡 run under Wine 9.0 only (`scripts/wine-test.sh`): `Gpui.Platform.Windows.Tests`, `Gpui.Renderer.D3D11.Tests` (incl. `RenderingTests`), `Gpui.Tests` and `Gpui.VisualTests` (incl. `D3D11VisualTests`) pass; not yet on Windows | 🧪 (under Wine: HelloWorld, samples/Controls, Input, WindowDemo, Accessibility with D3D11 and GDI) | Win32 + Direct3D 11 through DirectComposition (default, 🧪), or GDI `SetDIBitsToDevice` (`GPUI_RENDERER=software`, and the fallback) |
| iOS | 🟡 libraries build everywhere (plain net11.0, raw objc interop); `examples/HelloWorld.iOS` needs the iOS workload on a Mac | 🟡 the UIKit-free logic only: `Gpui.Platform.iOS.Tests` and `Gpui.Platform.Apple.Tests` pass on Linux; nothing on a simulator or device yet | 🧪 (never launched: no simulator off macOS, and Darling has no UIKit) | UIKit via objc_msgSend (`Gpui.Platform.iOS`), 🧪 Metal (`CAMetalLayer` backing a `UIView`) and 🧪 CoreText shared with macOS (`Gpui.Platform.Apple`); see "Next session on macOS: iOS simulator" |
| Android | 🟡 `Gpui.Platform.Android` (plain net11.0, in `Gpui.slnx`) builds everywhere; `Gpui.Platform.Android.Host` and `examples/HelloWorld.Android` need the .NET for Android workload (outside `Gpui.slnx`) | 🟡 `Gpui.Platform.Android.Tests` pass on Linux (platform, window, touch, keys, IME session, fonts.xml, rendering choice, with a fake activity) | 🧪 ran in the Android emulator (API 30 x86_64 on TCG, no KVM; `scripts/android-emulator-test.sh`): software renderer only, not on a device | Activity + `SurfaceView` + `InputConnection` through .NET for Android; Vulkan (`VK_KHR_android_surface`, default from API 29) or the software renderer through `ANativeWindow_lock`; HarfBuzz.Net over `/system/fonts` + `fonts.xml`; see "Next session on an Android device" |
| macOS | ✅ (cross-compiled) | 🟡 run under Darling only (`scripts/darling-test.sh`): `Gpui.Platform.MacOS.Tests`, `Gpui.Renderer.Metal.Tests` (incl. `PixelParityTests` on Darling's Metal), `Gpui.Tests` and `Gpui.VisualTests` (incl. `MetalVisualTests`) pass; not yet on a Mac | 🧪 (under Darling: HelloWorld, samples/Controls, Input, WindowDemo, Accessibility, NativeView, SystemNotifications with Metal and CGImage contents) | AppKit via objc_msgSend; 🧪 Metal renderer by default (CAMetalLayer), CGImage layer contents with `GPUI_RENDERER=software` or without Metal |

### Next session on Windows
**Checked under Wine 9.0** (2026-12-27, this container; `scripts/wine-test.sh`, see CLAUDE.md). Wine is not Windows: a pass
there exercises our vtable slots, struct layouts, message handling and HLSL against Wine's implementations, so the 🧪
marks stay; items below say what Wine covered. Self-contained win-x64 publishes of .NET 11 run unchanged. D3D11 runs on
wined3d (OpenGL, llvmpipe) with Microsoft's shader compiler (`D3DCompiler_47_cor3.dll` from the Windows Desktop runtime
pack, the script fetches it; Wine 9's own vkd3d-shader can't parse `StructuredBuffer`, which fxc accepts and Rust uses).
- Passed: `Gpui.Platform.Windows.Tests` (all), `Gpui.Renderer.D3D11.Tests` (`RenderingTests` and `ReportsTheAdapter` run;
  `ShaderCompileTests` skip: they need glslangValidator), `Gpui.Tests` (all), `Gpui.VisualTests` (all 79 `D3D11VisualTests`
  scenes within tolerance; Metal and the CJK scenes skip; `VulkanVisualTests` pass too, through winevulkan).
- Ran in a window (Wine virtual desktop, xdotool input): HelloWorld (D3D11, `GPUI_RENDERER=software` GDI and D3D11 differ in
  152 antialiased text pixels), `samples/Controls --style windows` (client decorations: no native caption, caption drag,
  double-click maximize/restore, hover on the caption buttons, maximize and close buttons), Input (typing, Backspace,
  shift+Home/Right, Ctrl+A/C/V with the X11 clipboard both ways, mouse clicks, corner-drag resize redraws at the new size),
  wheel scrolling (down scrolls content down), WindowDemo (several windows on one D3D11 session; closing one keeps the app),
  150 % DPI (`LogPixels`=144: 500 px window opens 750 px with scaled content), close quits.
- Port bugs found and fixed: `--screenshot` hung everywhere (OpenWindow presents the first frame before the handler was
  added; `HeadlessWindow.WhenPresented`); DirectWrite found no font when `IDWriteFontCollection1::GetFontSet` fails (falls
  back to `FindFamilyName`/`GetFirstMatchingFont`); `DWRITE_COLOR_GLYPH_RUN1`'s format was read from the base's padding
  (offset 84, not 88), so COLR layers would be skipped; a client-decorated window opened a caption height above its
  requested bounds (the frame is now measured after creation); the HarfBuzz.Net last-resort face ignored weight (bold
  text); `BoundsTree` ordered NaN-sized bounds by whichever NaN the JIT's operand order returned (`NodeBounds.FarEdge`
  now picks it); two file-drag tests assumed Unix paths.
- Wine limitations (not port bugs): DirectComposition (`CreateSwapChainForComposition` is a stub: the HWND swap chain
  fallback runs, so the DirectComposition path and `GPUI_DISABLE_DIRECT_COMPOSITION=1` look the same there);
  `IDWriteFontCollection1::GetFontSet` and `IDWriteFontFallbackBuilder::AddMappings` (stubs: `Font.Fallbacks` are not
  applied, typographic family names not found); Wine leaves `DWRITE_COLOR_GLYPH_RUN1.glyphImageFormat` NONE, so COLR
  glyphs are not drawn; UIA patterns (`IUIAutomationElement::GetCurrentPattern(As)` return E_NOTIMPL, as do `AutomationId`
  and `IsEnabled`); toasts (`Windows.UI.Notifications.ToastNotificationManager` isn't registered: "system notification
  failed: RoGetActivationFactory … 0x80040154" and the app carries on); Wine 9.0 aborts at startup without
  `/run/user/<uid>`; its `C:\windows\Fonts` has no TrueType fonts for HarfBuzz.Net (the script links DejaVu/Liberation).
- Not covered by Wine: IME, device loss, Narrator, snap layouts, `WS_EX_NOREDIRECTIONBITMAP` behaviour, DirectWrite's system
  rendering parameters (Wine reports grayscale), real fonts (Segoe UI is absent; the system UI font is Tahoma).

1. `dotnet test --solution Gpui.slnx` (all suites should be platform-neutral; `Gpui.VisualTests` compares software
   renders with references made on Linux x64, so a mismatch there is either a determinism bug or a real difference).
   On Windows the Direct3D 11 tests run instead of skipping (see item 11).
2. `dotnet run --project examples/HelloWorld`: check window opens, DPI scaling, resize redraw, close quits. (Wine: all four
   held; check again on Windows.)
3. Check key names/`KeyChar` from `ToUnicode`, mouse capture, wheel direction, cursor shapes. (Wine: key names, `KeyChar`
   for shifted keys, wheel direction and clicks right; cursor shapes not checked.)
4. Known gaps: no redraw during the modal resize loop; no IME; no file dialogs.
5. App/window APIs that are default no-ops on Windows (Rust implements them): credentials (Credential Manager),
   `Restart`, `SetWindowAppearance` (dark title bars), `RegisterUrlScheme`, `HideCursorUntilMouseMoves`, `WindowStack`;
   window `Visibility` (+ change callback), `SetBackgroundAppearance` (Mica/acrylic), `RenderToImage`.
6. Client-side decorations (written blind, never run): `Win32Window` with `WindowDecorations.Client` removes the caption
   in `WM_NCCALCSIZE` (keeping side/bottom resize borders), maps `WindowControlArea`s to `HTCAPTION`/`HTMINBUTTON`/
   `HTMAXBUTTON`/`HTCLOSE` in `WM_NCHITTEST`, forwards `WM_NCMOUSEMOVE` over the caption buttons for hover, and runs the
   buttons on `WM_NCLBUTTONUP`. Check with `dotnet run --project samples/Controls`: caption drag, double-click maximize,
   the three buttons, hover, snap layouts on the maximize button, top-edge resize, maximized insets; whether
   `WM_NCACTIVATE` needs handling; that `Segoe UI Variable` is picked up as the Windows 11 style font. (Wine virtual
   desktop: caption drag, double-click maximize/restore, button hover, maximize and close work; the window used to open a
   caption height too high, fixed. Snap layouts, top-edge resize and `WM_NCACTIVATE` not checked.)

7. Upstream sync (edf25d5 → 9b5c8f9), written blind: copying an image (e.g. Paint, Snipping Tool) and pasting reads the
   `CF_DIB` as a BMP `Image` when there is no text; `WindowBounds.Maximized` opens maximized (also when launched from
   Explorer: `SW_SHOWMAXIMIZED`); events recorded after a closing click aren't applied to the removed window.
   Still to port from that sync (the backend lacks the feature): effective power mode reporting (b8b138d: "Best power
   efficiency" is Balanced), maximized/fullscreen restore frames and `WindowBounds.Maximized` reporting (b3503fc,
   34e7c1c: read `GetWindowPlacement` on demand), the jump list (9294268, use `Win32CommandLine.EncodeArguments`),
   `SPI_GETWHEELSCROLLLINES` with `WHEEL_PAGESCROLL` as a page scroll (520ce4d, needs `ScrollDelta.Pages` in core),
   and IME (7e1c85d: negative `ImmGetCompositionStringW` results are errors, not sizes).
8. UI Automation provider (`src/Gpui.Platform.Windows/Accessibility`, written blind; its pure mapping is tested on Linux):
   1. `dotnet run --project examples/Accessibility`. With nothing reading the tree, check no tree is built
      (`Window.IsA11yActive` stays false: nothing sends `WM_GETOBJECT` for `UiaRootObjectId` until a client asks).
   2. Open Accessibility Insights for Windows (or `inspect.exe` from the Windows SDK, `UI Automation` mode, *Raw View*).
      Hover the window: the root should appear under the HWND as a `Window` with the window title, and the next frame's
      full tree under it. For each control check the control type, `Name`, `AutomationId` (from `AriaId`), `IsEnabled`,
      `IsKeyboardFocusable`, `HasKeyboardFocus`, `BoundingRectangle` (highlight rectangles must sit on the controls,
      also at 150 % scaling and on a second monitor with another DPI), and `PositionInSet`/`SizeOfSet`/`HeadingLevel`.
   3. Patterns, from Accessibility Insights' pattern actions or inspect's *Action* menu: `Invoke` on a button runs its
      click; `Toggle` on a check box/switch flips it and `ToggleState` follows; `ExpandCollapse` on a disclosure;
      `SelectionItem.Select` on a tab or list option; `Value.SetValue` on a text field (only when the element offers
      `SetValue`); `RangeValue` on a slider. Each must run on the UI thread (no cross-thread exceptions, no hangs).
   4. Events: in Accessibility Insights' *Events* mode record focus, property and structure changes while tabbing,
      toggling and adding/removing items: `AutomationFocusChanged` on the newly focused node, `ToggleState`/`Name`/
      `Value`/`IsSelected` property changes, `StructureChanged` (`ChildAdded`/`ChildRemoved`/`ChildrenInvalidated`).
   5. Narrator (Ctrl+Win+Enter): Tab through the example; Narrator should read each control's name, type and state,
      Caps+Space should activate buttons and check boxes, and scan mode (Caps+Space toggles it) should walk the tree.
   Wine 9 (a raw-COM `IUIAutomation` client in another process): `ElementFromHandle` + `FindAll(Descendants)` returned the
   whole tree (16 nodes for examples/Accessibility) with the right control types (Window, Pane, Text, Spinner, Button,
   List, ListItem), names and screen bounding rectangles, repeatedly, with no hang; patterns, `AutomationId` and
   `IsEnabled` are unimplemented in Wine's client, so Invoke/Toggle are still untested.
   6. Things that were guesses: whether providers without `ProviderOptions_UseComThreading` are called correctly from
      UIA's threads (if calls hang or fail with `RPC_E_WRONG_THREAD`, try adding the flag); whether the root should
      return `null` from `GetRuntimeId` (it does; the host supplies one); `UiaDisconnectProvider` + `UiaReturnRawElementProvider(hwnd, 0, 0, null)`
      on close (close a window while inspect is attached: no crash, no leaked providers); a client-decorated window
      (`samples/Controls --style windows`) shows no native Minimize/Maximize/Close in the tree (`OBJID_TITLEBAR` → `E_NOINTERFACE`).
9. Toast notifications (written blind, `src/Gpui.Platform.Windows/Notifications`): run
   `dotnet run --project examples/SystemNotifications` unpackaged. Check that `SetAppIdentity` leaves
   `HKCU\Software\Classes\AppUserModelId\<id>` with `DisplayName`, the toast shows the app's name with title, body and
   buttons and no sound; clicking the body reports no action id and a button its id (on the main thread); posting the
   same tag twice replaces the first toast; dismiss removes it from the Action Center; without `SetAppIdentity` the
   warning is printed and nothing shows. Watch for `E_NOINTERFACE` from `add_Activated` (the handler's IID is derived,
   `ab54de2d-…`) and for COM refcount leaks or crashes when a toast is activated after the app replaced it. (Wine has no
   toast activation factory: the failure is printed and the app carries on.)
10. DirectWrite text system (🧪 written blind; the default on Windows, `src/Gpui.Platform.Windows/DirectWrite`):
   - Smoke test: `dotnet run --project examples/HelloWorld` (no `GPUI_TEXT_SYSTEM`) must draw text; stderr must not say
     "the native text system failed to start". Then with `GPUI_TEXT_SYSTEM=harfbuzz` for comparison. (Wine: draws text
     after the GetFontSet fallback; `DirectWriteSystemTests` pass. Under `GPUI_VISUAL_TEXT_SYSTEM=native`, text_shaping's
     ligatures, combining marks, kerning and mixed runs match HarfBuzz.Net's; color glyphs and fallbacks differ for Wine's
     reasons above.)
   - COM slots are hand-written (`DWriteInterop.cs`, `Slot`, taken from windows-rs 0.61's vtables). A wrong slot crashes or
     returns E_NOINTERFACE/garbage: if anything fails, first check the slot of the failing call.
   - `GPUI_VISUAL_TEXT_SYSTEM=native GPUI_VISUAL_OUTPUT=out dotnet test --project tests/Gpui.VisualTests`: text scenes
     will differ from the references (HarfBuzz.Net's antialiasing and hinting); open `out/*.actual.png` next to
     `References/` and `Original/` (Rust's renders) for `text_shaping`, `text_scripts` (Arabic, Hebrew, Devanagari, CJK,
     emoji), `text_baselines`, `text_sizes`, `text_subpixel`, `text_contrast`, `text_decorations`, `text_wrap`,
     `kitchen_sink.editor` and `port_extensions`: glyphs at the same x (±1 px), same baselines and line heights, the
     bundled fallback faces (Noto Arabic/Hebrew, `GpuiVisualTofu` for unmapped characters), RTL words in visual order,
     COLR emoji in color (`GpuiTestColor` glyphs), ligatures not formed across font runs.
   - Check: `AllFontNames` lists typographic names (Segoe UI Variable); `FindFontId` for a missing family is null and
     `FontId` falls back to the system UI font; added fonts (`AddFonts`) are found before system ones; a font with
     `Fallbacks` uses them before the system fallback (Powerline symbols with Lilex as fallback for Consolas, Rust's
     `italic_fallback_glyphs_belong_to_the_font_of_their_run`); `FallbackFont` honors `excluded`; `FontData` returns the
     file bytes and the face index of a TTC (Cambria in cambria.ttc); `\r`/U+2028 inside a line stays on one baseline.
   - RTL: "ab שלום cd", "سمك abc", "aאבb" in Segoe UI: glyph x ascending, the visual orders of Rust's
     `rtl_runs_are_laid_out_in_visual_order`, width equal to `IDWriteTextLayout::GetMetrics().widthIncludingTrailingWhitespace`;
     caret movement and selection over them in `samples/Controls` (text input).
   - Rasterization: grayscale vs ClearType (`RecommendedRenderingMode` follows `SPI_GETFONTSMOOTHINGTYPE`), subpixel
     variants (text should not shimmer when scrolling horizontally), emoji in Segoe UI Emoji drawn in color, a COLR font
     falling back to its outline when it has no layers.
   - Port Rust's Windows-only tests that need DirectWrite (`direct_write.rs` tests): unshaped lines keep cursor
     boundaries, families found by typographic name, Arabic combining mark offset, splitting an RTL run keeps visual order.

11. **Direct3D 11 renderer** (`src/Gpui.Renderer.D3D11`, written blind; the default renderer on Windows). In order:
   1. `dotnet test --project tests/Gpui.Renderer.D3D11.Tests`: the layout, vtable-slot and frame-plan tests already
      pass on Linux; on Windows `RenderingTests` (D3D11 offscreen vs. software, ±1 per channel) and `ReportsTheAdapter`
      must run, not skip. A first failure is most likely shader compilation: `D3DCompile` errors name the entry point
      and fxc's message (shaders.hlsl is only checked with glslang's HLSL front end on Linux; fxc's `vs_4_1`/`ps_4_1`
      rules may reject something, e.g. integer division or `uint` conversions; fix it in the HLSL). Set
      `GPUI_D3D11_DEBUG=1` (with "Graphics Tools" installed) to get the debug layer's messages in the debugger output.
   2. `dotnet test --project tests/Gpui.VisualTests -- --filter-class Gpui.VisualTests.D3D11VisualTests`: every catalog
      scene, D3D11 against the committed software references (±3, ≤ 0.2 % of pixels), like `VulkanVisualTests`. Failures
      save `<scene>.d3d11.png` next to the reference (path in the message). Compare with `VulkanVisualTests` results on
      Linux: both run the same per-pixel math, so a scene that passes on Vulkan and fails here is a port bug (HLSL
      translation, a binding, the y flip in `to_device`, `SV_InstanceID` without `batch_start_index`). Look first at
      `paths`/`path_geometry` (binned edges, t2/t3), `gradients` (stop tables, t4), `port_extensions*` (gradient
      stops, sprite fills, filter and backdrop passes, copies from the target), `text_subpixel` (dual-source blend),
      `image_fit`/`sprites` (polychrome sprites, tiling), `shadows`, `underlines`.
   3. `dotnet run --project examples/HelloWorld` and `samples/Controls`: the window draws (not black/white: a black
      window means the DirectComposition visual isn't committed or `WS_EX_NOREDIRECTIONBITMAP` is missing), resizing
      redraws at the new size (`ResizeBuffers`), DPI change, minimize/restore, two windows at once (shared session),
      closing a window. Then `GPUI_DISABLE_DIRECT_COMPOSITION=1` (HWND swap chain) and `GPUI_RENDERER=software` (GDI)
      must look the same. Check text against the software path: gamma/contrast come from `FontRenderingParams.Default`
      (gamma 1.8, the software renderer's), not yet from DirectWrite's system parameters.
   4. Device loss: `dxcap -forcetdr` (or a driver update / disabling the adapter in Device Manager) while HelloWorld
      runs: expect "Direct3D device lost; recreated it in place" on stderr and the window repainting with text (atlas
      rebuilt, forced render). If the device stays lost for 120 frames the window switches to software, which can't
      show in a DirectComposition window (no GDI surface): note what happens.
   (Wine: 1–3 pass, with Microsoft's compiler, so fxc accepts every entry point; resizing, two windows and closing work
   on the HWND swap chain. DirectComposition and device loss can't be exercised there.)
   5. Rust's default is D3D11 too; once the above holds, drop the 🧪 marks below. Open questions to settle there: whether
      an HWND swap chain on a window created with `WS_EX_NOREDIRECTIONBITMAP` (the fallback when DirectComposition
      setup fails) shows anything, and the run-time cost of compiling the 23 entry points with `D3DCompile` at the
      first window (measure; if it's noticeable, compile on a background thread or cache the bytecode on disk).

### Next session on macOS
**Checked under Darling** (2026-12-27, this container, nightly 20261225-4f16480bc4 reporting macOS 26.4 on x86-64;
`scripts/darling-test.sh`, see CLAUDE.md). Darling is not macOS: its AppKit is Cocotron-based, its Metal ("Iridium")
translates to Vulkan (lavapipe here) with its own MSL compiler, and its CoreText/CoreGraphics are reimplementations, so a
pass checks our `objc_msgSend` signatures, struct returns, selectors, class registration, CF ownership and event loop
against another implementation; the 🧪 marks stay. Self-contained osx-x64 publishes of .NET 11 run unchanged, but xUnit's
runner can't (SHA-256 needs .NET's Apple crypto library, which doesn't load: Darling's Network.framework lacks 41 of the
44 `nw_*` functions it imports), so the tests run through `scripts/darling-runner`.
- Passed: `Gpui.Platform.MacOS.Tests` (all), `Gpui.Renderer.Metal.Tests` (all 27 `PixelParityTests` scenes on Darling's
  Metal, most pixel-identical to the software renderer, plus the atlas/instance/layout tests; the three clang MSL checks
  skip), `Gpui.Tests` (all but 12 that skip for fonts Darling's `/System/Library/Fonts` lacks), `Gpui.VisualTests`
  (80 software and 79 `MetalVisualTests` scenes within tolerance; CJK scenes skip, Vulkan and D3D11 skip).
  With `GPUI_VISUAL_TEXT_SYSTEM=native` the 81 software scenes all lay out through CoreText (`CTLine` runs, RTL,
  cascade fallback, emoji) without an exception; their pixels differ only because Darling draws glyphs as boxes (below).
- Ran in a window (Xvfb, with and without Openbox, xdotool input): HelloWorld with Metal (CAMetalLayer, the default),
  `GPUI_RENDERER=software` (CGImage layer contents) and `GPUI_TEXT_SYSTEM=harfbuzz`, all three alike;
  `samples/Controls --style macos` and `--style windows`; Input (typing, Backspace); Accessibility (clicks on buttons and
  the switch update the view); WindowDemo (a second window opens and closes from its button, the first stays); NativeView
  (a live WKWebView beside GPUI content, keyboard input moves between the GPUI text box and the page's field on click);
  SystemNotifications unbundled ("not running from an app bundle", no crash) and from a `.app` with a
  `CFBundleIdentifier` (authorization request, post and dismiss return without error; Darling shows no notification);
  closing a window from the window manager (`windowShouldClose:` → GPUI's close → `close`); resizing (`windowDidResize:`
  → a frame at the new size).
- Port bugs found and fixed: AppKit was never loaded (Rust links it), so every AppKit class was nil and `GpuiView`/
  `GpuiWindow` became root classes ("Unrecognized selector -[GpuiWindow initialize]"; now `ObjC.LoadAppKit()` and
  `AllocateClass` refuses a missing superclass); work deferred by AppKit callbacks that run inside
  `nextEventMatchingMask:` (the window manager's close request) waited for the next input event (`DeferredActions` wakes
  the loop); CoreText and DirectWrite threw when neither the system UI font nor Helvetica/Arial exists instead of going on
  through Rust's fallback font stack (`NativeTextSupport.ResolveFont`); conic gradients took their angle from libm's
  `atan2f`, whose last bit differs between glibc and Apple's libm, so `port_extensions_4@1.5x`'s repeating conic checker
  moved a column across a hard stop (now double `atan2`, rounded once); the MSL syntax tests failed instead of skipping
  when `/usr/bin/clang++` is the Command Line Tools stub.
- Darling limitations (not port bugs): CoreGraphics bitmap contexts with `kCGImageAlphaOnly` fill each glyph's whole
  bounding box (CoreText text is drawn as boxes; positions and advances match HarfBuzz.Net's, and RGBA/gray contexts draw
  real outlines); CoreText has no `.AppleSystemUIFont`, Helvetica or Arial (it lists the host's fontconfig fonts plus
  Helvetica Neue); a frame drawn after `windowDidResize:` reaches the screen only with the next event (an explicit
  `[CATransaction flush]` shows it at once; on macOS the run loop's Core Animation observer commits it, so check on a Mac
  that live resize redraws promptly before adding a flush); no titlebar or traffic lights are drawn (Openbox draws the
  frame); .NET's W^X double mapping fails now and then ("Failed to create RW mapping for RX memory": the script sets
  `DOTNET_EnableWriteXorExecute=0`); the keyboard layout name is unknown; no Accessibility Inspector or VoiceOver to query
  the NSAccessibility tree; no notification server; no clang++ (the MSL checks skip).
- Not covered by Darling: Retina scale factors, IME, real fonts and CoreText rasterization, display changes, full screen,
  dark mode, the Metal validation layers and Apple's MSL compiler, arm64.

1. `dotnet test --solution Gpui.slnx` (on arm64, watch `Gpui.VisualTests` for SIMD/FMA rounding differences).
2. `dotnet run --project examples/HelloWorld`: window, Retina scale, layer contents, event loop wakeups.
3. Verify `objc_msgSend` signatures (NSRect returns use `_stret` on x86-64 only), `isFlipped` coordinates,
   `postEvent:atStart:` wake from background threads, `windowShouldClose:` close flow.
4. Known gaps: no menu bar / app menu, no IME (NSTextInputClient).
5. App/window APIs that are default no-ops on macOS (Rust implements them): `Hide/HideOtherApps/UnhideOtherApps`,
   credentials (Keychain, incl. `WriteCredentialsIfNotExists`), `Restart`, `RegisterUrlScheme`, `OnOpenUrls`,
   `HideCursorUntilMouseMoves`, `WindowStack`; window `Visibility` (occlusion), `DisplayChanged`,
   `ShowCharacterPalette`, `SetBackgroundAppearance` (vibrancy; the Metal layer's `SetTransparent` is there to call).

6. Upstream sync (edf25d5 → 9b5c8f9), written blind: `WindowAppearance` (app and window) now reads
   `effectiveAppearance` (light/dark/vibrant, high-contrast names keep their side, unknown names via
   `bestMatchFromAppearancesWithNames:`); `ClipboardKind.Find` uses `NSPasteboardNameFind`. Window appearance changes now
   raise `AppearanceChanged` from `viewDidChangeEffectiveAppearance` (🧪); the app-level change is still not wired. Still to port (no `NSTextInputClient`): 5aede63, return an autoreleased
   `NSAttributedString` from `attributedSubstringForProposedRange:actualRange:`.
7. Test pasteboards (upstream 9c2b72f, written blind): `MacPlatform.TestPasteboardName` swaps the general pasteboard
   for a named one, `UniqueTestPasteboardName()` makes UUID names; check `pasteboardWithName:` with such a name round-trips
   text, and that no test uses `pasteboardWithUniqueName` (its names collide across processes).
8. NSAccessibility (`src/Gpui.Platform.MacOS/Accessibility`, written blind; its pure mapping is tested on Linux):
   1. `dotnet run --project examples/Accessibility`. Until something queries it, no tree is built (`Window.IsA11yActive`
      false); the first `accessibilityChildren`/`accessibilityFocusedUIElement`/`accessibilityHitTest:` on the content
      view activates it.
   2. Accessibility Inspector (Xcode → Open Developer Tool): point at the window. The content view's children should be
      the root's children as `GpuiAccessibilityElement`s; check `AXRole`/`AXSubrole` (switch → `AXCheckBox`/`AXSwitch`,
      tab → `AXRadioButton`/`AXTabButton`, password → `AXSecureTextField`), `AXDescription` (label), `AXValue`
      (check state 0/1/2, slider numbers, text), `AXHelp`, `AXIdentifier`, `AXEnabled`, `AXFocused`, `AXParent`,
      `AXChildren`, `AXWindow`, and that `AXFrame` highlights sit on the controls (Retina and non-Retina displays, a
      window on a secondary display, a full-size-content window with a transparent titlebar).
   3. Actions from the Inspector's *Actions* section: `AXPress` on buttons/check boxes, `AXIncrement`/`AXDecrement` on
      a stepper/slider, `AXShowMenu`; only the node's supported actions should be listed (`isAccessibilitySelectorAllowed:`).
      Setting `AXFocused`, `AXValue` (text field with `SetValue`) and `AXExpanded` (disclosure) from the Inspector.
   4. Notifications: in the Inspector's notification view (or `accessibility-inspector` audit), toggling, typing,
      tabbing and adding/removing items should post `AXValueChanged`, `AXTitleChanged`, `AXFocusedUIElementChanged`,
      `AXSelectedChildrenChanged`, `AXRowExpanded`/`AXRowCollapsed`, `AXLayoutChanged` and `AXUIElementDestroyed`.
   5. VoiceOver (Cmd+F5): VO+arrows walk the controls in order with names, roles and states; VO+Space presses; Tab moves
      focus and VoiceOver follows; the VO rotor lists the headings.
   Wine 9 (a raw-COM `IUIAutomation` client in another process): `ElementFromHandle` + `FindAll(Descendants)` returned the
   whole tree (16 nodes for examples/Accessibility) with the right control types (Window, Pane, Text, Spinner, Button,
   List, ListItem), names and screen bounding rectangles, repeatedly, with no hang; patterns, `AutomationId` and
   `IsEnabled` are unimplemented in Wine's client, so Invoke/Toggle are still untested.
   6. Things that were guesses: the method type encodings (`c@:` for BOOL getters on arm64, where BOOL is `B`; the
      runtime only uses them for forwarding), the `accessibilityFrame` struct return through `[UnmanagedCallersOnly]`
      (x86-64 stret and arm64 HFA), returning autoreleased `NSString`/`NSNumber`/`NSArray` from the callbacks, and
      releasing elements when nodes go (open the example, toggle items while VoiceOver is on, close the window: no crash).
   7. Both branches were merged blind: the native-views work made the window's content view a plain NSView holding
      `GpuiView`, and the accessibility methods live on `GpuiView`. Check the Inspector still reaches the GPUI tree through
      the plain content view, and that a focused native view (item 11) hands accessibility focus back correctly.
9. Titlebar (written blind, `MacWindow.Titlebar.cs`): `dotnet run --project samples/Controls -- --style windows`: no
   traffic lights over the caption row at start, after clicking another app and back, after a resize, after entering and
   leaving full screen and after switching dark mode; `--style macos`: the traffic lights sit at (14, 13) in the 38 pt
   strip, stay there on resize, return to AppKit's place in full screen and come back after it, and their hover glyphs
   don't flicker at the group's edge. Double-click the strip with System Settings → Desktop & Dock → "Double-click a
   window's title bar to" set to Zoom, Minimize, Fill and Do Nothing. A window with `AppOwnsTitlebarDrag = true`
   doesn't move from the titlebar unless the app calls `StartWindowMove` (and titlebar clicks arrive without delay);
   `titlebar: null` gives disabled buttons; `IsResizable = false` disables zoom.
10. System notifications (written blind): bundle `examples/SystemNotifications` as an `.app` (Info.plist with a
   `CFBundleIdentifier`), run it, accept the authorization prompt; check title/body, buttons (one category per button
   set), clicking the body (no action id) and a button (its id) on the main thread, a banner while the app is
   frontmost, same tag replacing, dismiss. Run it unbundled with `dotnet run`: the "not running from an app bundle"
   message and no crash. Check the global blocks (`_NSConcreteGlobalBlock` isa) are accepted by
   `requestAuthorizationWithOptions:completionHandler:`.
11. Native views (written blind): `dotnet run --project examples/NativeView`: the page shows right of the sidebar,
   scrolls, takes clicks and typing (the text box and the page swap keyboard input on click), `cmd-shift-p` opens the
   palette over the page even while the page has focus, `escape` closes it and focus returns, `cmd-k` stays with the
   page, other keys the page leaves show in "Keys the page left", dragging the divider resizes the page without a
   black strip (window background), the pointing-hand cursor over the link, "Load the other page" swaps pages;
   `examples/NativeViewAppKitField`: "AppKit field took/kept keyboard input: true" after 1 s / 1.5 s and the top line
   follows clicks into the field, page and window. Check the GPUI view is still first responder after window
   activation changes, that the window's content view is the plain NSView (`[[window contentView] subviews]`: containers
   then `GpuiView`), and that `_opaqueRectForWindowMoveWhenInTitlebar`/titlebar changes still work with it.
12. Metal renderer (`src/Gpui.Renderer.Metal`, written blind; the default renderer of macOS windows):
   1. `dotnet test --project tests/Gpui.Renderer.Metal.Tests`: the shader library must compile
      (`newLibraryWithSource`; a failure names the MSL line) and every `PixelParityTests` case (the Vulkan parity
      scenes, linked unchanged) must pass against the software renderer, ±3 per channel, at most 0.5% of pixels past it
      (`GPUI_SAVE_RENDERS=1` writes `renders/<case>.software.png` / `.metal.png` next to the test binary). Watch
      `OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem` (opaque pass + depth), `PathsNonZeroAndEvenOdd` (binned edges),
      `TiledPolychromeSprites`, `FilledMonochromeSprites`, `FilteredEffectLayers`/`MaskedEffectLayers`/`BackdropFilters`
      (offscreen passes and the blit), `TranslucentClearColor`.
   2. `dotnet test --project tests/Gpui.VisualTests -- --filter-class Gpui.VisualTests.MetalVisualTests`: all 83 catalog
      cases against the committed references (failures saved as `*.metal.png`, see the visual tests README). Compare
      with `VulkanVisualTests` on Linux: the same scenes should pass with the same budgets.
   3. `dotnet run --project examples/HelloWorld` (and `samples/Controls`): the window must look like
      `GPUI_RENDERER=software dotnet run --project examples/HelloWorld`. Look for: an upside-down or mirrored image (the
      view is flipped and the CAMetalLayer is its backing layer via `makeBackingLayer`; if flipped, set the layer's
      `geometryFlipped` or drop `isFlipped` handling), a blank window (the view didn't take the layer: stderr says so),
      stretched content during live resize (Rust sets `presentsWithTransaction` while AppKit asks for frames
      synchronously; the port has no `displayLayer:` path yet), Retina sharpness (`drawableSize` = content size ×
      `backingScaleFactor`, set before each frame), opaque vs transparent windows (`WindowBackground`), text with an
      `Image`/`Svg` (atlas uploads), and `Window.GpuSpecs` (device name, "Metal", the macOS version).
   4. Run once with `MTL_DEBUG_LAYER=1 MTL_SHADER_VALIDATION=1` (Metal API and shader validation) and fix every
      message; check Instruments' Metal System Trace for frames waiting on `waitUntilCompleted` (more than three frames
      in flight) and for allocations per frame.
   5. objc ABI spots to verify: struct arguments by value (`setViewport:` MTLViewport, `setClearColor:`,
      `replaceRegion:` / `getBytes:` MTLRegion, `copyFromTexture:…` MTLOrigin/MTLSize, `setScissorRect:`) on arm64 and,
      if possible, an Intel Mac (managed storage: `didModifyRange:`, `synchronizeResource:` before readback; low-power
      GPU chosen on dual-GPU MacBooks).
   6. An Intel/AMD Mac or an eGPU: `MetalDeviceSelection` picks the built-in low-power GPU, as Rust.
   7. Native views under Metal (merged blind with item 11): `examples/NativeView` with the default renderer. The views sit
      beneath the GPUI view and the layer turns non-opaque while they show, but Rust's hole-punching for native views
      isn't ported, so GPUI may paint over them. If the page doesn't show through, port Rust's hole-punching.
13. CoreText text system (🧪 written blind; the default on macOS and iOS, `src/Gpui.Platform.Apple/CoreText`, shared
    with the iOS backend since it moved out of `Gpui.Platform.MacOS`; the move changed namespaces only, and kept glyph
    dilation macOS-only as Rust does; not rerun under Darling after the move):
   - Smoke test: `dotnet run --project examples/HelloWorld` (no `GPUI_TEXT_SYSTEM`) must draw text; stderr must not say
     "the native text system failed to start". Then with `GPUI_TEXT_SYSTEM=harfbuzz` for comparison. (Wine: draws text
     after the GetFontSet fallback; `DirectWriteSystemTests` pass. Under `GPUI_VISUAL_TEXT_SYSTEM=native`, text_shaping's
     ligatures, combining marks, kerning and mixed runs match HarfBuzz.Net's; color glyphs and fallbacks differ for Wine's
     reasons above.)
   - Interop to check first if it crashes: `CTFontGetBoundingRectsForGlyphs`/`CTFontGetBoundingBox` return a `CGRect`
     by value; `CTFontCopyAvailableTables` returns raw tags in the array (not CFNumbers); the exported `CFStringRef`
     constants are read through `NativeLibrary.GetExport` (`CoreTextInterop.cs`).
   - `GPUI_VISUAL_TEXT_SYSTEM=native GPUI_VISUAL_OUTPUT=out dotnet test --project tests/Gpui.VisualTests`: compare
     `out/*.actual.png` with `References/` (HarfBuzz.Net) and `Original/` (Rust) for `text_shaping`, `text_scripts`,
     `text_baselines`, `text_sizes`, `text_subpixel`, `text_contrast`, `text_decorations`, `text_wrap`,
     `kitchen_sink.editor` and `port_extensions`: same glyph x (±1 px) and baselines, the bundled fallback faces
     (`kCTFontCascadeListAttribute` with the added Noto faces, then `GpuiVisualTofu`), RTL in visual order, COLR v0 and v1
     glyphs (`GpuiTestColor`) and Apple Color Emoji (sbix) in color, no ligatures across font runs.
   - Check: `.SystemUIFont` resolves to SF (`.AppleSystemUIFont`); Helvetica Bold/Oblique pick the right faces (CSS
     matching over font-kit's trait mapping); added variable fonts get `wght` instances (`GpuiTestWeightAxis.ttf`) while
     installed ones keep their named instances; `FontData` serializes a face that reopens with the same PostScript name
     (Rust's `test_font_data_reopens_the_selected_face`); `FallbackFont` skips excluded faces in an app cascade (Rust's
     `test_fallback_font_skips_excluded_face_in_app_cascade`); a lone run is laid out at its exact size (Rust's
     `test_layout_line_sets_a_lone_run_at_its_exact_size`: width equals a plain `CTLine`'s); a leading U+FEFF keeps UTF-16
     indices aligned.
   - Find out whether `CTLine` hands out right-to-left runs' glyphs in visual order (the mapping assumes so but sorts by
     x either way) and whether runs come in logical order (it sorts them by x).
   - Rasterization at 1x and 2x: glyph bitmaps not clipped (bounds padded by a pixel; one more column for subpixel
     variants), emoji tiles not color-swapped (premultiplied RGBA → BGRA), grayscale text at the subpixel offsets.

### Next session on macOS: iOS simulator
The iOS backend (`src/Gpui.Platform.iOS`, a port of Rust's `gpui_platform_ios`) and the code it shares with macOS
(`src/Gpui.Platform.Apple`) were written on Linux and have never run: there is no iOS simulator off macOS and Darling has
no UIKit. Only their UIKit-free logic is tested (`tests/Gpui.Platform.iOS.Tests`, `tests/Gpui.Platform.Apple.Tests`). Work
through this on a Mac with Xcode and an iOS 15+ simulator runtime (and a device if one is at hand):
1. **Build.** `dotnet workload install ios`, then in `examples/HelloWorld.iOS`:
   `dotnet build -f net11.0-ios -p:RuntimeIdentifier=iossimulator-arm64` (`iossimulator-x64` on an Intel Mac). Fix any
   SDK warnings the project's `TreatWarningsAsErrors` turns into errors. Also try `-p:PublishAot=true` (NativeAOT) once
   it runs on the Mono interpreter: `UnmanagedCallersOnly` method pointers and `NativeLibrary.Load` of framework paths
   must work under both.
2. **Launch.** `dotnet build -t:Run …` (see `examples/HelloWorld.iOS/README.md`) or `xcrun simctl install/launch`. Expect
   UIKit to call `GPUIIosAppDelegate`, then `GPUIIosSceneDelegate scene:willConnectToSession:options:`, then GPUI's launch
   callback on the next main-queue turn (`AppleDispatcher` drains on GCD's main queue). If nothing draws: check stderr
   (`xcrun simctl spawn booted log stream`), that `UIApplicationMain` got the delegate class name, that the scene
   manifest in `Info.plist` names `GPUIIosSceneDelegate`, that the display link was unpaused (`sceneWillEnterForeground:`),
   and that `IosWindow` got a `CAMetalLayer` (`+layerClass` is added to the metaclass).
3. **Metal.** The view's layer must be a `CAMetalLayer` configured by `MetalLayerRenderer.TryCreateForLayer` (no
   `setAutoresizingMask:` on iOS; shared storage for everything; `MTLCreateSystemDefaultDevice`). Check the drawable
   size equals the view size × `UIScreen.scale` (sharp text, no letterboxing), colors match macOS, and run once with
   `MTL_DEBUG_LAYER=1 MTL_SHADER_VALIDATION=1` (scheme environment) for validation messages. `Window.GpuSpecs` should name
   the simulator's GPU.
4. **CoreText.** Text must draw (no "the native text system failed to start"): system font resolution on iOS
   (`.AppleSystemUIFont`), emoji (Apple Color Emoji), and that dilation stays off (macOS-only, as Rust). Compare with
   `GPUI_TEXT_SYSTEM=harfbuzz` (set it in the scheme's environment or `SIMCTL_CHILD_GPUI_TEXT_SYSTEM`).
5. **Touch.** A tap on "Taps" increments the counter once (a synthesized left click; `click 1`, then `click 2` for a
   quick double tap). Dragging the log scrolls it with the 8 px slop held back; a flick keeps scrolling with momentum and
   a touch stops it. Long press on the log rows: nothing claims it, so a long touch still taps. Long press on "Taps":
   its tooltip appears at once where the finger is (no 500 ms hover delay), stays while the finger slides off, hides
   when it lifts, and the button is not tapped. Check the touch timestamps (`UITouch.timestamp` vs `systemUptime`) give
   flings the finger's speed. Then tap "Port-only options" (it turns on `TouchPinchEnabled`, `TouchSampleReplay.All`,
   `TouchHover.TappedElements` and `KeepFocusedInputVisible`): pinching the log with two fingers updates "pinch scale"
   (spread: above 1, together: below 1) and logs `pinch Started`/`Ended`, and a pan that gets a second finger stops
   scrolling; with the options off the second finger is ignored (Rust). With them on, drags should feel closer to the
   finger (predicted touches) and fast flicks as fast as before or faster (coalesced samples at 120/240 Hz on a ProMotion
   device or an Apple Pencil); in a debugger, `coalescedTouchesForTouch:` should return several touches per callback and
   `predictedTouchesForTouch:` one or more. Tapping a log row highlights it; with the options on the highlight stays
   on that row when the log scrolls under the finger or new rows push it down, and goes away as the next touch begins;
   with them off it stays on whatever row is under the last tap (Rust). With a hardware trackpad/mouse (Simulator → I/O → Pointer, or an iPad with a trackpad), two-finger scrolling
   arrives through the scroll-type `UIPanGestureRecognizer`.
6. **Back gesture.** Swipe from the left edge: the root div claims it (`back Started`, `Progressed` values, then
   `Committed` past halfway or after a flick, else `Cancelled`), and the touches it took over are cancelled
   (`touchesCancelled:withEvent:` → `TouchPhase.Cancelled`, so the log must not scroll). With a right-to-left language the
   edge must be the right one.
7. **Text input and keyboard.** Tap the field: GPUI focus, `RequestVirtualKeyboard`, then (deferred) the hidden
   `GPUITextInputView` becomes first responder and the keyboard slides up with Done as its return key, sentence
   capitalization, autocorrect and suggestions (from `TextInputConfiguration`). Type, delete (a whole emoji or accented
   letter per backspace), use autocorrect and predictions (they call `replaceRange:withText:`/`setMarkedText:`), Japanese
   or Chinese marked text (underlined composition, then commit), dictation, and the hardware keyboard. Move the caret with
   the loupe (`closestPositionToPoint:`, `caretRectForPosition:`, `selectionRectsForRange:`). Swipe down 24 px over the
   content: the keyboard hides. Tapping elsewhere and back must not lose or duplicate text, and positions from a field
   that lost focus must be ignored (session check). Watch for `-[GPUITextInputView …]: unrecognized selector` in the
   log: add any `UITextInput` method UIKit asks for that Rust also leaves out.
8. **Insets, rotation and appearance.** The content must avoid the notch/Dynamic Island and the home indicator (safe
   area) and the keyboard (`Ime.Bottom` follows `UIKeyboardWillChangeFrameNotification`). Rotate (⌘← / ⌘→): `Resize` with
   the new size, the safe area moves to the sides, no stretched frame. iPad split view and Stage Manager resize the scene.
   On iOS 26, `CornerRadii` reports the display's corners. Toggle dark mode (Settings → Developer → Dark Appearance):
   `AppearanceChanged` → `Window.Appearance`. The status bar text is light (`StatusBar.SetStyle`).
   With the port-only `Window.KeepFocusedInputVisible` on (Tesserae turns it on), a field low on the page must scroll just
   above the keyboard as it slides up (one scroll on `UIKeyboardWillChangeFrameNotification`'s final frame), typing a new
   line under it must keep the caret above it, and hiding the keyboard must not scroll back (checked in the Android
   emulator only). Also with a field in a `UniformList` or `List` row and inside a translated or scaled div (Tesserae's
   gallery has both): the list scrolls, not its parent, and the field ends where it is drawn, above the keyboard.
9. **Lifecycle.** Home (⇧⌘H) and back: `lifecycle Inactive`, `Background` (the display link pauses, windows hidden),
   `Foreground`, `Active`; Simulator → Debug → Simulate Memory Warning: `memory warning`. Open a universal link or a URL
   scheme registered in `Info.plist` with `xcrun simctl openurl booted <url>`: `App.OnOpenUrls` gets it, also when the app
   was not running (connection options).
10. **Everything else.** `cx.OpenUrl("https://…")` presents an `SFSafariViewController`, `Activate` dismisses it; the
    clipboard round-trips text; keychain credentials write/read/delete (the simulator has a keychain; a device needs no
    entitlement for the app's own items); `App.ThermalState` and `PowerMode` (Low Power Mode on a device); a second
    `UIScreen` (Simulator → I/O → External Displays) appears in `cx.Displays`. `cx.PreventAppNap("…")` returns a guard
    without errors (`beginActivityWithOptions:reason:`; Instruments' activity tracing shows the activity until the guard
    is disposed); the file pickers fail with "not yet implemented for iOS", as in Rust.

Rust's iOS crate, beyond the above: ✅ `prevent_app_nap` (`AppleActivity` in `Gpui.Platform.Apple`, also used by macOS
now). ✅ The tooltip shown on a long press: it is core's (Rust's `register_tooltip_mouse_handlers`), so every touch
platform has it. Same as Rust: file pickers fail with "not yet implemented for iOS"; one connected window scene (a
second logs an error and is ignored, as Rust's `scene:willConnectToSession:options:`). Rust doesn't replay UIKit's
coalesced or predicted touches and has no pinch recognition, so those are port-only opt-ins here, off by default
(`Window.TouchSampleReplay`, `Window.TouchPinchEnabled`; see "Port-only extensions"). Skipped: `raw-window-handle`
(Rust's `HasWindowHandle`/`HasDisplayHandle` for wgpu and other Rust graphics crates; .NET has no such ecosystem
interface, and `IPlatformWindow` already hands renderers the native view). Newer upstream iOS commits, past the
reference revision (to port with the next refresh): the key window as `active_window` (#1234), 120 Hz display links
(#1213), keyboard insets limited to the covered part of the window (#1214), back-gesture claims answered only for the
back recognizer (#852). Rust's
`AppleDispatcher` and `display_link.rs` (macOS's CVDisplayLink replacement) have no C# macOS counterpart to share: macOS
keeps its own event loop; iOS uses `AppleDispatcher` (GCD) and a `CADisplayLink` as Rust does. The macOS backend could
adopt `Keychain` and `ProcessInfo` from `Gpui.Platform.Apple` (it still answers with `IPlatform`'s defaults); it uses
`AppleActivity` for `PreventAppNap` now (🧪 on a Mac: `cx.PreventAppNap("…")` shows the app as "Preventing App Nap: Yes"
in Activity Monitor's Energy tab until the guard is disposed).

### Next session on an Android device
The Android backend ran only in an emulator without KVM (software rendering, very slow frames; see "Checked in the Android
emulator" under Platforms). On a real device (Android 10+ arm64, plus an older 7–9 device if possible), with the
workload installed (`dotnet workload install android`) and the device on `adb`:
1. **Build and install.** `dotnet build examples/HelloWorld.Android -c Release -p:RuntimeIdentifier=android-arm64
   -p:AndroidSdkDirectory=<sdk>`, `adb install -r …/dev.gpui.helloworld-Signed.apk`, `adb shell setprop debug.gpui.trace 1`.
2. **Vulkan.** The demo's "renderer:" line should name the GPU's driver, not "ANativeWindow". Check colors (no red/blue
   swap), text, rounded corners, shadows; then `setprop debug.gpui.renderer software` and compare. Frame times from
   `adb logcat -s DOTNET` should be a few ms. Check the swapchain survives rotation and background/resume (surface
   destroyed and recreated) without leaks or validation errors.
3. **Touch.** Tap, double tap, long press (nothing should click), drag-scroll with fling momentum (Android's spline),
   pinch (`PinchEvent`s from the core's recognizer now: spreading two fingers zooms in smoothly, a pan that gets a second
   finger stops and pinches), tapping during a fling stops it, a system edge swipe cancels touches cleanly.
4. **Keyboard and IME.** Gboard and Samsung Keyboard: autocorrect replacing a word (`setComposingRegion` + commit),
   suggestions, gesture typing, voice input, emoji, backspace held down, moving the cursor with the space-bar drag
   (`setSelection`), select-all/cut/copy/paste from the IME toolbar; a CJK IME (composition with candidates); a hardware
   keyboard (shortcuts, arrows, shift-selection) with the soft keyboard hidden.
5. **Back.** Predictive back on Android 14+ (`onBackStarted`/`Progressed` reach a claiming element; an unclaimed back
   goes home with the system animation missing is acceptable), the back key on older versions.
6. **Insets.** Gesture navigation vs. three-button bar, a display cutout in portrait and landscape, split screen and
   freeform windows (surface size changes), the keyboard's inset animating (the demo prints it). With the port-only
   `Window.KeepFocusedInputVisible` on (Tesserae's gallery), a tapped field low on the page ends just above Gboard's and
   Samsung Keyboard's top, also with the inset animating, in split screen and in landscape.
7. **Lifecycle.** Home and back, recents, rotation (state kept), dark mode switch (appearance), font scale, "Don't keep
   activities" in developer options (the app should reattach to the new activity), low memory (`am send-trim-memory
   dev.gpui.helloworld RUNNING_LOW` logs a memory warning).
8. **Performance.** Software rendering at 1080p+ on a real CPU, startup time (fonts.xml parsing and font indexing on the
   UI thread), and whether NativeAOT (`dotnet publish … -p:PublishAot=true`, android-arm64) starts and runs as the default
   runtime does (the emulator result is under "Checked in the Android emulator").
9. **Accessibility.** TalkBack on: explore by touch over the demo (heading, buttons, check box, text field, list rows
   are read with their roles), swipe navigation, double tap clicks the button and toggles the check box (TalkBack says
   "checked"), typing into the field with TalkBack's keyboard and "set text" from Switch Access, two-finger scroll of the
   list (scroll forward/backward), the focus ring following input focus; Accessibility Scanner finds no unlabeled
   controls; `uiautomator dump` lists the nodes with their bounds.
10. **Clipboard and documents.** Copy image, then paste into Gboard's clipboard, Messages or Keep (the image arrives), and
   copy an image from Photos/Chrome and Paste in the demo (`pasted image image/…`); Open… with Files, Drive and Photos
   (single and multiple), Save… into Downloads and Drive, then open the saved file elsewhere; both also after "Don't keep
   activities" (the result reaches the recreated activity).
11. **Input methods and touch.** Gboard's floating keyboard and handwriting mode follow the caret
   (`CursorAnchorInfo`); a landscape full-screen extract editor (`ExtractedText` monitoring) shows the field's text and
   stays in sync while typing; on a 120 Hz+ device with `MotionPredictor` (Pixel 8+), pans look tighter with
   `Window.TouchPredictionEnabled` on than off; rounded display corners reach `Window.Insets.CornerRadii`; an external
   display or `adb shell settings put global overlay_display_devices 1920x1080/320` appears in `cx.Displays`.

## Rust crate → C# project map

| Rust crate (`.references/gpui/crates`) | C# project | Status |
|---|---|---|
| `gpui_util`, `gpui_shared_string` | `Gpui.Util` (pooled collections, FxHash); strings are `string` | 🟡 |
| `gpui_scheduler` | `Gpui.Scheduler` (executors, `TestDispatcher` = `TestScheduler` incl. sessions, blocking, determinism checks, pending traces, `MainThreadDispatcher`, pooled timers, dedicated executors) | ✅ (dedicated executors: `Dedicated.cs`, below) |
| `taffy` (dependency) | `Gpui.Layout` (Taffy 0.16.1 flex/block/grid/leaf/out-of-flow, the version GPUI ships; 1449 fixture tests) | ✅ (features GPUI's style can't express: n/a, see Layout) |
| `gpui` | `Gpui` | 🟡 see below |
| `gpui_macros` | `scripts/GenerateStyled.cs` → `Styled.Generated.cs`; no derive macros needed | 🟡 |
| `refineable` | hand-written `StyleRefinement`/`TextStyleRefinement` | ✅ |
| `sum_tree` | — (`ListState` keeps its own item-height prefix structure, `List.cs`) | n/a: GPUI uses it only for `List`'s item summaries |
| `gpui_renderer_wgpu` / `_metal` / `_d3d11` | `Gpui.Renderer.Software` (CPU, SIMD), `Gpui.Renderer.Vulkan`, `Gpui.Renderer.D3D11`, `Gpui.Renderer.Metal` | 🟡 Vulkan ✅ on Linux/X11, D3D11 🧪 (Windows default, untested), Metal 🧪 (macOS and iOS default, untested) |
| `gpui_platform_linux` | `Gpui.Platform.Linux` (X11, Wayland) | 🟡 |
| `gpui_platform_windows` | `Gpui.Platform.Windows` (DirectWrite text system in `DirectWrite/`) | 🧪 |
| `gpui_platform_apple` | `Gpui.Platform.Apple` (objc runtime helpers, CoreText text system in `CoreText/`, `AppleDispatcher`, `Keychain`, `ProcessInfo`, `NotificationObserver`) | 🧪 (pure logic tested on Linux) |
| `gpui_platform_macos` | `Gpui.Platform.MacOS` (AppKit) | 🧪 |
| `gpui_platform_ios` | `Gpui.Platform.iOS` (UIKit; `examples/HelloWorld.iOS`) | 🧪 (UIKit-free logic tested on Linux; never launched) |
| — (no Rust Android backend) | `Gpui.Platform.Android` (platform logic, net11.0) + `Gpui.Platform.Android.Host` (activity, .NET for Android; `examples/HelloWorld.Android`) | 🧪 (logic tested on Linux; ran in the emulator, software rendering) |
| `gpui_platform` | `Gpui.Platform` (`Application`, headless) | 🟡 |
| cosmic-text / swash / font-kit | `HarfBuzz.Net` (package) + `Gpui.Text` (Linux, and `GPUI_TEXT_SYSTEM=harfbuzz` elsewhere) | 🟡 |
| `gpui_platform_web` | — | out of scope for now |
| `image` crate (dependency) | `Gpui.Imaging` (PNG/JPEG/GIF/BMP/WebP → premultiplied BGRA, SIMD conversions) | 🟡 |
| `resvg`/`usvg` (dependency) | `Gpui.Svg` (parser + exact-coverage scanline renderer, alpha mask or BGRA; text via HarfBuzz.Net; filters via a port of `filtra`) | 🟡 |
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
  Added for testing.rs/view_example: `TestAppContext` is an app context (entity APIs take it: `counter.Update(cx, …)`,
  `ReadWith`, `cx.New`), several apps can share one dispatcher (`new TestAppContext(dispatcher)`, `NewApp`), `Executor`,
  `Read/ReadEntity`, `AddWindow/AddWindowView/AddEmptyWindow`, `DispatchAction`, `OnQuit/Quit`; `VisualTestContext`
  (`FromWindow`, `Update` (draws), `ReadEntity`, `RunUntilParked`, `DispatchAction`, `SimulateKeystrokes/Input/Event/
  MouseMove/Down/Up/Click/Scroll`, `Entity.UpdateIn(vcx, …)`; `TestWindowHandle` now delegates to it); `GpuiTest.Run`
  (the `#[gpui::test]` macro: one `TestAppContext` per context parameter on a shared dispatcher, seeded `Random` for
  `StdRng`, async bodies driven on the foreground executor (`block_test`), `iterations`/explicit `seeds`/`maxRetries`,
  `ITERATIONS`/`SEED` env vars via `CalculateSeeds` (port of `seeds.rs`), failing-seed report, teardown: run until
  parked, forbid parking, quit, drain); `TestDispatcher.AllowParking/ForbidParking/DrainTasks` + `BackgroundExecutor.
  AllowParking/ForbidParking/RunUntilParked/AdvanceClock` (blocking on a task parks for outside work, advancing the clock
  by real time, 15 s timeout, as gpui_scheduler's `park`; "Parking forbidden" otherwise). Tests: `ViewAndTestSupportTests`,
  `ParkingTests` (mutation-checked).
  ✅ Test-scheduler parity with `gpui_scheduler`'s `TestScheduler` (`TestDispatcher`): one queue of runnables, each
  foreground executor a session (`SessionId`, `IDispatcher.AllocateSessionId/DispatchOnMainThread(…, session)`) whose
  tasks keep their order while sessions and background tasks interleave (new tasks inserted at random positions after
  their session's last, priority-weighted choice among each session's first task and every background task, as in
  Rust); `Tick` fires due timers like `step`, `TickBackgroundOnly`, `PendingTaskCounts`, `HasPendingTasks`,
  `AdvanceClockToNextTimer`, `RunWithClockAdvancement`, `YieldRandom`; `IsMainThread` is false inside background
  tasks; zero-duration timers are ready without scheduling. `ForegroundExecutor.BlockOn(task | body)` blocks its own
  session (other sessions and background work run; a body runs as an inline future in a session of its own) and
  `BlockWithTimeout` (random tick budget `SetTimeoutTicks`, default 1..=1000, real-time deadline while parked; the task
  isn't cancelled). Wrong-thread non-determinism detection: work queued from another thread is recorded and
  `EndTest()` (called by `GpuiTest` and property tests) throws "Your test is not deterministic", unless parking was
  ever allowed or the thread is a blocking worker; after `EndTest` it throws on the offending thread. Pending traces:
  `PENDING_TRACES=1`/`CapturePendingTraces` records each spawned task's stack until it completes, and "Parking
  forbidden" lists the pending ones (otherwise it suggests the variable); C# has no wakers, so traces are of spawn
  sites, not of `Waker::clone`. `BackgroundExecutor.SpawnBlocking` (+ `TestAppContext.SpawnBlocking`): production runs
  it on a dedicated long-running thread (`IDispatcher.DispatchBlocking`, GPUI's separate blocking pool); tests queue it
  on the test thread unless `AllowBlockingThreads()` (real worker threads, allowed to wake test tasks, parking allowed
  while one is outstanding); a cancellation token cancelled before start skips it (Rust drops the task). Tests:
  `TestSchedulerParityTests` (ports of `tests.rs`: foreground ordering, randomize order, block/parking/timeouts incl.
  the off-thread deadlock regression, same-session blocking, non-determinism detection, priority scheduling,
  spawn_blocking incl. `spawn_blocking_can_wait_for_test_thread`; mutation-checked). Not ported: waker-drop detection
  (no wakers in .NET), `set_num_cpus`.
  ✅ Dedicated executors (`Gpui.Scheduler/Dedicated.cs`, gpui_scheduler's `spawn_dedicated`/`DedicatedBuilder`/
  `DedicatedExecutor`, `ThreadPriority`): `BackgroundExecutor`/`ForegroundExecutor.Dedicated().Name(..).Priority(..)
  .Spawn(executor => …)` / `.Executor()`, `SpawnDedicated`, `SpawnDedicatedWithPriority`, `DedicatedExecutor()`. The
  work gets a `ForegroundExecutor` pinned to its session. Real dispatchers run the session on its own thread
  (`IDispatcher.SpawnDedicatedThread`, named `spawn_dedicated session N` by default; `ThreadPriority.High` → highest
  .NET priority, the rest default as on Linux in Rust), which exits once every task spawned on the session has
  completed (detached children included) and a live `DedicatedExecutor` handle keeps it; the test dispatcher runs it
  as a fresh session on its loop (deterministic per seed). Disposing (or collecting) a `DedicatedExecutor` cancels its
  queued and later spawns. Not ported: cancel-on-drop of the root task (.NET tasks have no drop). Tests:
  `DedicatedExecutorTests` (ports of the `tests.rs` dedicated tests and gpui's `platform_scheduler.rs` thread tests;
  mutation-checked).
  ✅ `#[gpui::property_test]`: `GpuiTest.Property(strategy, (cx, input) => …)` over a proptest port
  (`Testing/PropertyTest.cs`: `Strategy.Range/RangeInclusive/Bool/UInt64/Index/Just/Select/Vec/Tuple`, `Map`,
  `NoShrink`; value trees with proptest's binary-search integer shrinking, vec element removal then element shrinking,
  tuple component order; runner with `Cases` (256) and `MaxShrinkIterations`, failures reported as
  `PropertyTestFailedException` with the minimal input). As in gpui, the scheduler seed is injected as an unshrunk
  input (`SEED` pins it and the case generator, which otherwise starts from seed 0), each case gets a fresh dispatcher,
  the usual teardown and `EndTest`. Tests: `PropertyTestTests` (shrinking, reproducibility, ports of
  `property_test_runs_shutdown`, `sync/async_property_test_drains_tasks_before_checking_leaks`,
  `scroll_handle_tracks_variable_rows_across_layouts`; mutation-checked). The last one found a parity bug, fixed:
  a scrollable `Div` now scrolls over the union of its children's bounds plus padding (Rust's `Div::prepaint` +
  `scroll_extent`, rounded to hundredths) instead of Taffy's content size, which skips zero-sized children.
- ✅ Gaps the samples hit (framework-gaps branch):
  - In-place image updates (not in Rust, whose `RenderImage` is immutable): `RenderImage.WritePixels(frame, region,
    bgra, stride)` / `MarkPixelsChanged(frame[, region])` / `PixelVersion(frame)`. Each frame remembers its last 8
    changed regions; before presenting, every window uploads the union changed since the version its atlas tile
    holds (the whole frame when further behind) with `IPlatformAtlas.UpdateTile`, so cached views that didn't render
    again show the new pixels too (`ImageUpdateTests`). `DropImage` frees the tile's atlas slot (below).
  - `PathBuilder`: `StrokeOutline` public; Rust's `transform`/`translate`/`scale`/`rotate` (geometry only, before
    stroking), `relative_arc_to`, `with_style(PathStyle::Fill(FillOptions))` (`FillOptions` defaults to even-odd as
    in Rust); `new StrokeOptions()` has Rust's defaults instead of zeros (`PathStrokeTests`: joins at every corner of
    closed contours including the start, caps, stroked arcs, transforms). ✅ `PathBuilder`'s default fill rule is even-odd,
    as Rust's (strokes are still outlined and filled non-zero).
  - External file drops: `FileDropEvent` Entered/Pending/Submit are translated as Rust's `window.rs` does (the files
    become an `ExternalPaths` active drag, then a left-button move/up), so `OnDrop<ExternalPaths>`/`DragOver`/
    `OnDragMove` see OS file-manager drops; the raw `FileDropEvent` is still dispatched in every phase (a C# extra).
    Leaving takes the active drag (Rust's `exit_platform_file_drag`). Tested in core, X11 (XDND) and Wayland (Weston).
    Not run on Windows/macOS (their backends' drop events go through the same translation).
  - `OnWindowShouldClose` → false keeps the window open, and `Window.Close` closes it later (async confirmation):
    tested on the test platform, headless, X11 (WM_DELETE_WINDOW) and Wayland (xdg_toplevel.close);
    `TestWindow`/`HeadlessWindow.SimulateCloseRequest`. Closed headless windows now leave `HeadlessPlatform.Windows`.
    `SetPromptBuilder`: an app's own `IPrompt` view replaces the fallback (focus, Enter/Escape, occluding, wins over
    native dialogs; `PromptTests`); `TestWindow.NativePrompts`/`SimulatePromptAnswer` as Rust's test window.

### Port-only extensions (not in Rust GPUI; opt-in, defaults unchanged)
Added for CSS-parity consumers such as Tesserae (`curiosity-ai/tesserae-gpui`). Each is off by default, so the
default output stays Rust GPUI's.
- ✅ Fractional line heights: `LineHeightRounding.Fractional` on `TextStyle`/`TextStyleRefinement`
  (`.FractionalLineHeight()`, `.LineHeightRounding(...)`): `LineHeightInPixels` doesn't round, text layout doesn't
  pixel-snap the line height, and the text leaf reports `MeasuredSizeSnapping.FractionalHeight` (new
  `IMeasurable.MeasuredSizeSnapping`, default `DevicePixels` = Rust) so 13 px × 1.4 = 18.2 px lines accumulate like
  Chromium and only bounds snap (`FractionalLineHeightTests`).
- ✅ Per-side border colors: `Style.BorderColorTop/Right/Bottom/Left` (`.BorderTopColor(c)`, ..., `.BorderColors(Edges<Hsla>)`;
  a side without one takes `BorderColor`), `PaintQuad.BorderColors`, `Quad.BorderColors` (null = Rust's single color).
  Sides meet on the line from the outer corner to the inner corner (Chromium's split), antialiased over a pixel,
  rounded and dashed borders included. Software `Shaders.SideBorderColor`, Vulkan `side_border_color` (`GpuQuad`
  grew three side colors and an `Extra` word) (`BorderSideColorTests`, Vulkan `PerSideBorderColors`).
- ✅ CSS gradients: `Background.LinearGradient(angle, ReadOnlySpan<LinearColorStop>)` (any number of stops, up to
  `GradientStops.MaxStops`; NaN positions are CSS "auto"; CSS's monotonic fix-up) and `Background.RadialGradient(shape,
  extent, stops, centerX, centerY)` (`RadialGradientShape` circle/ellipse, `RadialGradientExtent` CSS size keywords;
  new `BackgroundTag.RadialGradient`). Stop tables interpolate premultiplied like CSS (hard stops at equal positions)
  and keep GPUI's dithering and Oklab option; GPUI's two-stop gradient is untouched (`Background.Gradient` null).
  `Opacity` fades a stop table without allocating (`GradientOpacity`). Software renders from pooled stop colors;
  Vulkan adds storage binding 8 (`gradient_stops`, two vec4 per stop) and `extra.yz` on quads and paths
  (`GradientStopTests`, Vulkan `StopTableGradients`). Not done: explicit radial sizes (conic gradients: below).
- ✅ Letter-spacing: `TextStyle.LetterSpacing` (`.LetterSpacing(Px(n))`), carried by `TextRun.LetterSpacing` and
  `FontRun.LetterSpacing` (runs with different spacing don't merge; part of the line cache key). `TextSystem.LayoutLine`
  adds it after every cluster, the last included (Chromium), so widths, wrapping, `XForIndex` and `ClosestIndexForX`
  include it (`LetterSpacingTests`). Platform shapers are untouched.
- ✅ Text shadows: `TextShadow(Color, Offset, BlurRadius)`, `TextStyle.TextShadows` (`.TextShadow(...)`), carried by
  `TextRun.Shadows`/`DecorationRun.Shadows`. A `TextPaintPass.Shadow` layer between run backgrounds and glyphs paints
  each shadow layer over the whole line (last first) with `Window.PaintGlyphShadow`: grayscale glyph masks keyed by
  `RenderGlyphParams.BlurRadius` (device px), rasterized sharp then blurred by `TextSystem.RasterizeGlyph` (separable
  Gaussian, σ = radius / 2, padded 3σ). Emoji and decorations cast no shadow (`TextShadowTests`).
- 🟡 Polyline stroke "spur" (reported by Tesserae for its check mark): not reproducible here. Stroked 3-point polylines
  (90°, 60° and 40° joins, arms shorter than the width) cover exactly the two segment bands and the outer miter wedge,
  in the outline (`PathStrokeTests.PolylineJoinsCoverOnlyTheStrokeAndItsMiter`, which fails when the wedge flips to the
  inner side) and rendered at 1x/1.5x/2x in both renderers. Tesserae's own geometry inset the free ends by half the
  stroke, which differs from CSS's rotated border box; revisit with a captured failing case.
- ✅ Off-screen snapshots: `Gpui.Renderer.Software.SnapshotRenderer` (deterministic test dispatcher, any
  `IPlatformTextSystem`, `Update(app => ...)` for globals, `Render(build | (window, app) => element, size,
  new SnapshotOptions(ScaleFactor, Frames))` → `Framebuffer`, `AdvanceClock`), `Framebuffer.SavePng`
  (`SnapshotRendererTests`). Wraps the core test platform so apps don't touch `Gpui.Testing` types.
- ✅ Div transforms: `ElementTransform(Rotation, ScaleX, ScaleY, Translation, OriginX, OriginY)` on `Style.Transform`
  (`.Rotate(Radians)`, `.Scale(s)`, `.Scale(sx, sy)`, `.Translate(Point)`, `.TransformOrigin(x, y)`, `.Transform(t)`);
  `Window.PushPaintTransform(TransformationMatrix)`/`PopPaintTransform`/`WithPaintTransform` for custom elements.
  The device matrix is decomposed into scale (baked into quads, shadows, underlines and images: bounds, radii, border
  widths, blur, thickness) and a `RigidTransform` (rotation + translation) stored on `Quad`/`Shadow`/`Underline`/
  `PolychromeSprite`; renderers shade those in their own space (exact AA; rotated quads antialias both ways, rotated
  images and underlines get SDF edges). Glyphs are rasterized at the transform's scale and placed through the rest
  (grayscale, no subpixel), SVG sprites and paths take the full matrix. Cached views key on the transform
  (`ViewCacheKey.PaintTransform`). Limits (documented on `PushPaintTransform`): layout and hit testing untransformed;
  skew/mirroring approximated for quads/shadows/underlines/images; content masks inside a rotated element clip to their
  rotated bounding box; deferred draws untransformed; only `Div` reads `Style.Transform` (`PaintTransformTests`, Vulkan
  `RigidlyTransformedPrimitives`; `GpuQuad` 14, `GpuShadow` 8, `GpuUnderline` 5, `GpuPolySprite` 6 vec4s).
- ✅ Web fonts: `Gpui.Text.WebFontDecoder.TryDecode/IsWebFont` decodes WOFF (zlib) and WOFF2 (Brotli via
  `System.IO.Compression.BrotliDecoder`; transformed glyf/loca rebuilt per spec §5.1-5.3 incl. composites, bbox and
  overlap bitmaps, instructions; hmtx transform version 1) into sfnt; `OpenTypeTextSystem.AddFonts` accepts them
  directly. Not supported: WOFF2 font collections (`ttcf`). The head checksum adjustment isn't recomputed
  (`WebFontTests`: untransformed tables byte for byte, renders identical to the TTF; fixtures in `tests/Gpui.Tests/Fonts/
  plex-subset.*`). Belongs in HarfBuzz.Net eventually.
- ✅ Visual test `port_extensions` (port-only scene, references at 1x/1.5x, software and Vulkan) shows each of the above.
- ✅ Keeping the focused input above the soft keyboard: `Window.KeepFocusedInputVisible` (off by default) and
  `Window.FocusedInputVisibleMargin` (8 px). Rust GPUI only redraws on `on_insets_changed`/`on_visual_viewport_changed`
  (window.rs) and offers `fully_visible_bounds`, `ScrollHandle` and the input handler's bounds as building blocks; neither
  it nor `gpui_platform_ios` scrolls a focused input into view, so each app would. With it on, while an IME inset (or a
  visual viewport smaller than the content) covers part of the window, scrollable divs record themselves as a tree during
  paint and `HandleInput` records which one the focused input is in; after a frame in which the keyboard opened or moved,
  focus moved to another input, or input (keys, taps, IME edits, `NotifyTextInputChanged`/`NotifyTextSelectionChanged`)
  changed the selection, the input's element (its caret, from `BoundsForRange`, when the element is taller than the room
  left) is scrolled into `FullyVisibleBounds` less the margin by the enclosing `Overflow.Scroll` divs, innermost first,
  each by as little as needed (a container the keyboard covers entirely brings it inside itself and lets its ancestors
  bring it up), tracked `ScrollHandle`s included, then the window redraws. Like Chrome on Android: an input already
  visible doesn't scroll, scrolling by hand isn't undone (only a selection change brings the caret back), and closing the
  keyboard scrolls nothing back. Element bounds come from `ElementInputHandler`; a handler replayed by a cached view
  repaints once with every view to learn its containers. No work while it's off or nothing covers the window; steady
  frames with the keyboard open neither allocate more nor query the input (`FocusedInputRevealTests`: a covered field,
  default off, an already visible field, nested scroll containers, focus moving to a covered field, a tall input's caret
  while typing and the user's scroll, steady frames; mutation-checked). `UniformList` and `List` record themselves as
  containers too and scroll through their own state (`UniformListScrollHandle`'s offset; a `ListState` keeps its
  item-and-offset position, as a wheel scroll does), so a field in a row scrolls the list, not its parent. The input
  and every container remember the paint transform (`Window.PushPaintTransform`, `Style.Transform`) they were painted
  under: the input is compared where it is drawn, and a translated or scaled container scrolls by the distance in its
  own space; a rotated container isn't scrolled (its axes aren't the window's). (`FocusedInputRevealTests`: a field in a
  uniform list's and a list's row, both off by default; a field drawn under the keyboard by a translation; a container
  drawn at twice its size; mutation-checked.) Tesserae turns it on in `Theme.FollowViewport`. Platform-neutral (it reads
  `WindowInsets.Ime`, which the Android and iOS backends report): checked in the Android emulator with Tesserae's gallery
  (see Android, "Checked in the Android emulator with a real app"), lists and transforms not yet; 🧪 not run on iOS (see
  the iOS checklist, item 8).
- ✅ Two-finger pinch from touches: `Window.TouchPinchEnabled` (off by default; `IPlatformGestures.TouchPinchEnabledByDefault`
  lets a platform turn it on, and Android does). Rust's recognizer has no pinch and ignores other fingers while one is
  tracked, which stays the default. With it on, a second finger that lands while the first touch is unclaimed (pending,
  panning or catching a fling; a claimed long press or touch drag keeps its touch) cancels what the first began (a pan
  ends `Cancelled`, no tap, no long press) and the two pinch until either lifts: `PinchEvent`s at their midpoint, whose
  `Delta` is the scale change since the last step (`distance / previous - 1`, like a trackpad's magnification), `Started`
  with 0, `Ended` when a finger lifts (the other is then ignored until it lifts), the keyboard's modifiers; a third
  finger is ignored. It defers to a platform that lists `GestureKinds.Pinch` in `NativeRecognizers`. iOS delivers every
  finger already, so apps turn it on there (🧪 see the iOS checklist, item 5) (`TouchGestureRecognizerTests`: ignored
  when off, scale and midpoint, a cancelled pan, a claimed long press; `WindowTouchTests`; Android's
  `DraggingScrollsAndTwoFingersPinch`; mutation-checked).
- ✅ Coalesced and predicted touches: `Window.TouchSampleReplay` (`TouchSampleReplay.None` by default, as Rust's iOS
  backend, which delivers each touch's newest sample only; `Coalesced`, `Predicted`, `All`), forwarded to the platform by
  `IPlatformWindow.SetTouchSampleReplay`. iOS: `Coalesced` replays `coalescedTouchesForTouch:`'s earlier samples of a
  moving or lifting touch as `Moved` events with their own times before the newest (finer pans, better fling
  velocities); `Predicted` sets the newest sample's `TouchEvent.PredictedPosition` to the furthest of
  `predictedTouchesForTouch:`, which pans use while `Window.TouchPredictionEnabled` (Rust's default). Other platforms
  ignore it (Android's historical samples aren't replayed either). (`IosEventsTests`: the sample logic, UIKit-free in
  `IosEvents.AppendTouchSamples`; `WindowTouchTests`: off by default, forwarded; mutation-checked; 🧪 not run on iOS, see
  the iOS checklist, item 5.)
- ✅ Chromium-like touch hover: `Window.TouchHover` (`TouchHover.FollowsPointer` by default: Rust's, where a tap leaves
  GPUI's pointer where it landed, so whatever ends up under it is hovered, a row that appears there later included).
  `TouchHover.TappedElements` is Chromium's on a phone: when a touch begins nothing stays hovered; a tap, or a long press
  or touch drag while it's offered (kept if claimed), hovers the elements it landed on, wherever they move, until the
  next touch or mouse input. Hitboxes record the id of the element that inserted them (`Frame.HitboxKeys`, replayed by
  cached views), which tells tapped elements apart across frames; element-less hitboxes follow the pointer as by
  default, and scroll targets and `IsHoveredIgnoringLastInput` (pinch listeners, file-drop exit) always do. Tesserae
  will turn it on (`TouchHoverTests`: Rust's default with a row inserted under the tap, the tapped row keeping hover as
  it moves and losing it at the next touch, a pan hovering nothing, the mouse bringing pointer hover back;
  `WindowTouchTests`: pinches still reach their element; mutation-checked).
- ✅ Full CSS grid on `Style` (the Taffy port already had it): `GridTrackList` (`GridTrackList.Of(Px(200), GridTrack.Fr(1))`,
  `GridTrackList.Repeat(GridRepetition.AutoFill, GridTrack.MinMax(Px(100), GridTrackBreadth.Fr(1)))`), tracks `GridTrack`
  (px/rems, `Percent`, `Fr`, `Auto`, `MinContent`, `MaxContent`, `MinMax`, `FitContent`), `GridTrackEntry.Repeat(n | AutoFill |
  AutoFit, ...)`; `Style.GridTemplateColumns/Rows` (win over Rust's `GridCols`/`GridRows`, which are unchanged),
  `GridAutoColumns/Rows`, `GridAutoFlow` (row/column/dense), `JustifyItems`/`JustifySelf`, `.GridColumn(start, end)`/
  `.GridRow(start, end)` with `GridPlacement` lines/spans. Lists are converted to device pixels once per rem size and scale
  factor and cached on the (immutable) list, so steady-state frames don't allocate; layout keys compare them by value.
  Not supported: line names and `grid-template-areas` (the layout engine has neither) (`GridTrackListTests`).
- ✅ `position: sticky`: `Position.Sticky` (`.Sticky().Top(Px(0))`). Laid out as relative without inset offsets; in
  prepaint the div pushes an element offset (so its subtree and hitboxes move) that keeps its border box inside the
  nearest scrolling div's padding box shrunk by its definite insets (top/left win), without leaving its parent div's
  content box (no limit inside a scroll container's own content). Sticky children prepaint and paint after their in-flow
  siblings (CSS paints positioned boxes later), so they cover and hit-test above content scrolling under them. Only
  `Div` reads it; percent insets resolve against the scrollport (`StickyPositionTests`).
- ✅ Repeating gradients and gradient tiles: `Background.RepeatingLinearGradient(angle, stops, units)`,
  `Background.RepeatingRadialGradient(...)`, `Background.LinearGradient(angle, stops, GradientStopUnits.Pixels)` (stop
  positions in logical px along the gradient line / horizontal radius, CSS lengths), and `background.WithTile(new
  GradientTile(width, height, x, y, BackgroundRepeat))` (CSS `background-size`/`-position`/`-repeat`; px or fractions,
  percent positions as CSS's `(box - tile) × p`). Stored on the immutable `GradientStops` (`Repeating`, `Units`, `Tile`);
  `Background.AtDeviceScale` (called by `Window.PaintQuad`/`PaintPath`, a no-op for other backgrounds) records the scale
  for pixel lengths. Software `Shaders.BackgroundColor` via `GradientStops.MapToTile`/`StopProgress`; Vulkan packs the
  flags, scale and device-pixel tile into the spare lanes of the first two stop entries (`common.glsl`). Pixel lengths
  don't follow a div's scale transform (`RepeatingGradientTests`, Vulkan `RepeatingAndTiledGradients`).
- ✅ UniformList measurement: Rust measures the item (`with_width_from_item`, default item 0) at max-content width, so
  wrapping rows get their unwrapped height. Port-only `.MeasureItemAt(UniformListItemMeasure.ListWidth)` measures at the
  rows' width (inside padding and border) in prepaint; inferred sizing still measures at max-content (no width yet).
  Also ported Rust's `.WithWidthFromItem(index)` (clamped to the last item), which the port lacked (`UniformListMeasureTests`).
- ✅ Outer shadows outside their box: Rust draws an outer shadow's whole blurred shape, under the box too, so a
  translucent box shows its own shadow. Port-only `new BoxShadow(..., Clip: BoxShadowClip.OutsideBorderBox)` cuts the
  element's (rounded) border box out of it, antialiased, as CSS: `Shadow.ExcludesBox`/`ExcludedBounds` (radii in the
  outer shadow's unused `CornerRadii`), software `DrawShadow`, Vulkan `shadow.frag` (`GpuShadow` 9 vec4s, `params.w`)
  (`ShadowClipTests`, Vulkan `ShadowsExcludingTheirBox`).
- ✅ `background-clip: text`: `TextStyle.TextFill` (`.TextFill(Background)`): `TextElement` pushes `Window.PushTextFill(fill,
  bounds)` (public, for custom text elements) so its glyphs become grayscale `MonochromeSprite`s with
  `Fill = SpriteFill(background, element bounds)` (one shared object per element, cached by the window so steady frames
  don't allocate); the sprite color is the fill's first color, for the coverage correction. Software
  `DrawFilledMonochrome` evaluates the background per pixel; Vulkan appends a fill record (bounds, colors, params, stop
  range) plus its stops to the gradient stop buffer and `mono_sprite.frag` reads it through `translation.w`. Not filled:
  transformed glyphs (solid), emoji, decorations, text shadows (`TextFillTests`, Vulkan `FilledMonochromeSprites`).
- ✅ Fractional text widths: the drift of word-by-word text came from the layout engine rounding each measured text
  width up to whole device pixels (`SnapMeasured`), not from box positions (each edge is rounded from absolute unsnapped
  coordinates, so position errors don't accumulate). Port-only `TextWidthRounding.Fractional` on `TextStyle`
  (`.FractionalTextWidth()`, `.TextWidthRounding(...)`): the text leaf reports `MeasuredSizeSnapping.FractionalWidth`
  (or `Fractional` with fractional line heights; new enum values) and paints its lines at the unsnapped layout origin
  (`Window.UnsnappedLayoutOrigin`, `LayoutEngine.UnsnappedOrigin`), so glyphs land on their quarter-pixel variants as in
  Chromium; bounds and hit testing stay snapped, and the final measurement's lines are painted, so nothing rewraps
  (`FractionalTextWidthTests`).
- ✅ Visual test `port_extensions_2` (references at 1x/1.5x, software and Vulkan): CSS grid with auto-fill and spans, a
  scrolled sticky header, repeating stripes, a tiled ruling, a repeating radial target, gradient-filled text, default vs
  CSS-clipped shadows on translucent boxes, snapped vs fractional text widths. Existing references are unchanged.
- ✅ Shadow spread grows the corner radii: was port-only `BoxShadowCorners.Spread`; upstream d259dfb (#928) made it Rust's
  only behavior, so it is now the default and `BoxShadowCorners`/`BoxShadow.Corners` are `[Obsolete]` and ignored
  (see "Upstream sync").
- ✅ `calc()` lengths: Rust GPUI's `Length`/`DefiniteLength` have no sum of a percentage and pixels and its Taffy build
  leaves out Taffy's `calc` feature. Port-only `DefiniteLengthKind.Calc` (`Length.Calc(1f, Px(-12))`,
  `DefiniteLength.Calc(0.5f, Rems(1))` = `calc(100% - 12px)`, `calc(50% + 1rem)`) for sizes, min/max sizes, insets,
  margins, padding, gaps, flex basis and line heights; the layout engine's `LengthPercentage`/`LengthPercentageAuto`/
  `Dimension` gained `DimensionKind.Calc` (`Value × basis + Offset`, `Calc(fraction, offset)`), resolved wherever a
  percentage is and, like one, unresolved (auto) against an indefinite basis. They stay eight bytes with two fields
  (kind in the low byte of an int whose upper 24 bits hold the calc offset at 1/256 px, ±32,768; the fraction in the
  float a percentage uses), and percentages and calc values share one resolution arm: a 12-byte version cost ~5-10%
  on `layout/flex_grid_100x10`, a five-field one more (no struct promotion). The offset snaps to device pixels like any
  authored length. Not in grid track sizes (throws). Gradient tiles take calc sizes/positions too (`CalcLengthTests`,
  `LayoutTreeTests.CalcLengths*`).
- ✅ Percentage translations: `ElementTransform.TranslationFractionX/Y` (`.TranslatePercent(-0.5f, 0.1f)` = CSS
  `translate(-50%, 10%)`), fractions of the element's own bounds added to the pixel `Translation` in `ToMatrix`; paint
  only, like the other transforms (`CalcLengthTests.PercentTranslation*`).
- ✅ Aspect ratio of content-sized flex/grid containers: Taffy 0.16.1 (so Rust GPUI) applies `aspect-ratio` to flex and
  grid containers only through their own definite sizes (checked against the crate: a row/column flex or grid box with
  ratio 2 around a 100 × 20 leaf and 5 px padding is 110 × 30; only block containers transfer a known size), where
  Chromium makes it 110 × 55. Port-only `Style.AspectRatioTransfer = AspectRatioTransfer.AnySize`
  (`.AspectRatioTransfer(AspectRatioTransfer.AnySize)`; layout `LayoutStyle.AspectRatioTransfer`): a flex or grid
  container that knows one size (from its parent, or, knowing neither, its content's width measured first) gets the
  other through the ratio, at least its content size there (CSS's automatic minimum), clamped by min/max, then lays out
  with both known (`LayoutTree.ComputeWithTransferredAspectRatio`; up to two extra sizing passes for such boxes only).
  Taffy's fixtures are unchanged (`LayoutTreeTests.*AspectRatio*`, `AspectRatioTransferTests`).
- ✅ `overflow-wrap: normal`: Rust GPUI breaks a word wider than the line at the last cluster that fits
  (`Break::Emergency` in `wrap_plan`, i.e. CSS `anywhere`/`break-word`). Port-only `TextStyle.OverflowWrap =
  OverflowWrap.Normal` (`.OverflowWrap(OverflowWrap.Normal)`; `TextSystem.ShapeText(..., overflowWrap)`, part of the
  shaped-text cache key) lets it overflow and wraps at the next break opportunity, as CSS's default. Break
  opportunities inside the word (hyphens, ideographs) are still taken (`LineBreakingTests`).
- ✅ Soft hyphens shown at breaks: Rust GPUI breaks at U+00AD (UAX #14 BA) but never draws it. Port-only
  `TextStyle.SoftHyphens = SoftHyphens.ShownAtBreaks` (`.SoftHyphens(SoftHyphens.ShownAtBreaks)`, CSS `hyphens: manual`):
  a line whose rows break after a soft hyphen is reshaped (once, when shaped; cached) with those as hyphen-minus, so
  the row ends with a hyphen and is that much wider; `WrappedLine.Text` keeps the soft hyphens. Wraps are chosen
  without the hyphen's width, so it can overhang by its width (`SoftHyphenTests`).
- ✅ Visual test `port_extensions_3` (references at 1x/1.5x, software and Vulkan): `OverflowWrap` anywhere vs normal,
  soft hyphens invisible vs shown at breaks, UAX #14 breaks after hyphens (default), shadow rings with box vs grown
  radii, icon-only aspect-ratio buttons (Taffy vs `AnySize`), a `calc(100% - 40px)` bar with a calc-placed marker, and
  percentage translations. Existing references are unchanged (also `text_scripts` with the CJK font).
- ✅ Mask images: `Style.MaskLayers` (`.MaskLayers(params BackgroundLayer[])`, `.MaskImage(Background)` for a gradient,
  `.MaskImage(ImageSource)`; `BackgroundLayer.MaskFromFill/MaskFromImage` carry CSS's mask defaults, origin and clip at the
  border box) = CSS `mask-image` with `mask-size`/`-position`/`-repeat`/`-origin`/`-clip` (the `mask` shorthand's parts), alpha
  mode, layers composited source-over. Built on the effect layers: `Div` opens a layer (also without a filter), paints the mask
  layers between `Window.BeginEffectMask()`/`EndEffectMask()` (`Scene.BeginEffectMask`/`EndEffectMask`, logged and replayed
  like the rest) into `EffectLayer.Mask` at full opacity (the element's opacity still fades its content), and renderers multiply
  the filtered content by the mask's alpha (`Filters.MaskRow` / `filter_mask.frag`, rounded integer math; Vulkan draws the mask
  into the content image after filtering). Outside what the mask draws the element is hidden, as CSS; a mask image that hasn't
  loaded hides it too. Chromium parity (`Chromium/masks.html`: linear and radial gradient fades, repeated and single SVG star
  masks with mask-size/position, a masked blurred element, a masked rounded box with a child): 0.008% of pixels beyond ±24,
  mean 0.41 levels (`FilterTests.Masks*`, `DivMasks*`, Vulkan `MaskedEffectLayers`). Not supported: `mask-mode: luminance`,
  `mask-composite` other than add, `mask-border`.
- ✅ Visual test `port_extensions_4` (references at 1x/1.5x, software and Vulkan): background images (rounded checker,
  space/round, contained dot in the content box), Graustufe's dithered border-image edge, nine-part border images stretched and
  round, an `feTurbulence` noise texture, filters (blur, grayscale, sepia + hue-rotate, drop shadow), backdrop filters (blur,
  grayscale, invert) over stripes, conic gradients (wheel, pie, tiled checkerboard, repeating sweep) and masks (linear fade,
  radial spot, repeated star image, a blurred box faded in). Existing references are unchanged.
- ✅ The CSS paint extensions above allocate nothing per frame once warm: border image layouts are inline (`BorderImageParts`),
  effect layers and their scenes are pooled by the root scene, filter scratch comes from `ArrayPool` (software) or reused
  images and per-frame buffers (Vulkan) (`FilterTests.SteadyStateEffectFramesDoNotAllocate`, Vulkan
  `SteadyStateEffectFramesDoNotAllocate`). Frame benchmarks without them are unchanged within noise (interleaved, 3 runs each,
  medians new/old: `frame/boxes_1000` 0.97, `frame/labels_200` 0.99, `frame/labels_200_cached` 1.03, software labels 1.01,
  Vulkan labels 0.99, Vulkan panels 0.96, software paths 0.97, `layout/flex_grid_100x10` 1.03; allocations identical).
- ✅ CSS line breaking: Rust GPUI wraps at UAX #14 opportunities (ICU's segmenter; the port uses the `unicode-linebreak`
  pair table). Chromium (`word-break: normal; line-break: auto`) takes different ones: Blink's
  `LazyLineBreakIterator::NextBreakablePosition` answers pairs in `'!'`..U+00FF from a build-time table (printable ASCII:
  the old WebKit/IE table, breaking only after `-` and `?` and before `( [ { <` after most characters, so not after `/`
  in `mount/removal`, not before `!`; the rest from ICU), breaks after `-` before a digit only after an ASCII letter or
  digit (`5-|10`, not ` -10`), keeps U+2019 with its neighbours, breaks after space runs, and asks ICU 78's
  `line_normal` rules (Unicode 17, CJ as ID, LB25 as a number expression) for everything else. Port-only
  `TextStyle.LineBreakRules = LineBreakRules.Css` (`.LineBreakRules(LineBreakRules.Css)`; `TextSystem.ShapeText(...,
  lineBreakRules)`, part of the shaped-text key) wraps at those (`Gpui.Text.CssLineBreaks`: Blink's layer over a
  Unicode 17 UAX #14 implementation, tables from `scripts/generate-css-linebreak-tables.py`; it passes the Unicode
  17 `LineBreakTest.txt` with CJ as NS). Checked against Chromium 158 (`scripts/chromium-line-breaks.js`, data in
  `tests/Gpui.Tests/Data/Chromium`): all 36,100 pairs of '!'..U+00FF, 65,712 pairs of 136 characters (punctuation,
  dashes, quotes, spaces, ZWSP/WJ/ZWJ, CJK incl. small kana and fullwidth forms, Hangul jamo, emoji and modifiers, RI,
  combining marks, Hebrew, Arabic, Devanagari, Tibetan, Ethiopic) in three contexts, 49 sentences (URLs, paths, code,
  JSON, prices, CJK, quotes) and 3,000 random strings. Observed in Chromium and copied: no break between U+200B and
  U+3000. Not matched: dictionary breaking of Southeast Asian scripts (Thai, Lao, Khmer, Myanmar stay unbroken, as in
  GPUI), and emoji modifiers without a base followed by another modifier (Chromium's line breaker skips some of the
  iterator's opportunities there, depending on the emoji font) (`CssLineBreakTests`).
- ✅ Fractional text at its measured width wraps: with `TextWidthRounding.Fractional` a box stretched to its
  content-sized column gets its inner width back as outer width less padding and borders, a float a few ulps under the
  text width it measured (55.342 → 55.341995), and the last word wrapped (Tesserae's "List view", "Add filter",
  "Show HTML" labels: 22 cases in its Zeitung samples). Port-only mode only: snapped widths are whole device pixels,
  so the arithmetic is exact, and neither Rust nor the port's default wraps. Fix: with fractional widths
  `ComputeWraps` lets a row overflow the wrap width by up to 1/128 px (half of Blink's 1/64 px layout unit, below which
  Chromium can't tell widths apart); `ShapeText(..., widthRounding)` is part of the shaped-text key
  (`FractionalTextWidthTests.TextLaidOutAtItsMeasuredWidthDoesNotWrap`/`FractionalRowsFitWithinALayoutUnit`).
- ✅ Variable font axes and optical sizing: Rust GPUI sets only `wght` from the weight. Port-only
  `TextStyle.FontVariations` (`.FontVariations(("opsz", 14), ("wght", 450))`, `new FontVariations([(tag, value)])`,
  compared by value; four-character tags, clamped to the axis, unknown axes ignored; CSS `font-variation-settings`)
  and `TextStyle.FontOpticalSizing = FontOpticalSizing.Auto` (`.FontOpticalSizing(FontOpticalSizing.Auto)`, CSS
  `font-optical-sizing: auto`: `opsz` = the font size in CSS px). Carried by `Font.Variations`/`Font.OpticalSizing`;
  `TextSystem.ResolveFont(font, fontSize)` fills `Font.OpticalSize` from the size (text runs resolve through it), and
  `OpenTypeTextSystem` makes one cached face instance per axis set (weight → `wght`, then optical size → `opsz`, then
  the explicit settings win), so shaping (HVAR advances, feature variations), metrics and rasterization use the axes
  and the FontId, and with it the glyph atlas key and the line/text caches, differs per axis set. Fallback faces don't
  take the axes (as they don't take the weight). Checked against Chromium's widths of the same text in Zeitung Serif
  (opsz 8-60) at 17 sizes with optical sizing off/on/pinned and Literata `wght` via weight and settings
  (`scripts/chromium-text-metrics.js`): within 1/64 px plus 0.02% (Chromium's advances carry unrounded variation
  deltas where HarfBuzz rounds each to a font unit, as HarfBuzz C does; and Skia sets FreeType's size in 26.6 fixed
  point, so 14.56 px shapes as 14.546875 px there: the test shapes at that size, GPUI doesn't) (`FontVariationTests`).
- ✅ Chromium baselines: GPUI centres the shaped line's fractional ascent and descent (the largest of its fonts) in the
  line height. Blink (Linux, `FontMetrics::AscentDescentWithHacks`, `CalculateLeadingSpace`) rounds the primary font's
  ascent and descent (Skia's: OS/2 typo metrics with USE_TYPO_METRICS, else hhea) to whole pixels, keeps the line
  height in 1/64 px layout units (a multiple of the font size truncated, a length rounded), floors the half-leading
  above the text to a whole pixel, and paints glyphs rounded half up. Port-only `TextStyle.BaselineMetrics =
  BaselineMetrics.Css` (`.BaselineMetrics(BaselineMetrics.Css)`) does the same (`TextElement`: baseline offset passed to
  `WrappedLine.Paint(..., baseline)` and `TextPainter.PaintRangeAt(..., baseline, ...)`, also `FirstBaseline`; with
  fractional line heights the line height is quantized to layout units). `TextSystem.CssFontMetrics(fontId, fontSize)`
  gives the rounded ascent, descent, line gap and `LineSpacing` (CSS `line-height: normal`). Checked against Chromium
  158: 800 cases (IBM Plex Sans, Literata, Inter, Noto Sans CJK SC, Zeitung Serif; 16 sizes incl. 14.56 px; ten line
  heights incl. 17.5 px and 20 px; three lines): every baseline and block height to the layout unit, every painted
  glyph on its pixel; GPUI's default paints 391 of the 800 a pixel off. Chromium lays out the same at an emulated 1.5× device
  scale factor, so the metrics are rounded in CSS px. Not modelled: VDMX tables, tiny fonts (ascent under 3 px),
  Linux's descent borrowing with subpixel positioning (off in Chromium at 1×), and the union with fallback fonts'
  metrics under `line-height: normal` (`CssBaselineTests`).
- ✅ Visual test `port_extensions_5` (references at 1x/1.5x, software and Vulkan): UAX #14 vs CSS line breaking of
  `mount/removal back/forward` and `random 5-10 seconds`, a fractional-width label stretched in a column on one line,
  Zeitung Serif at four sizes with `opsz` at its default, auto and pinned, and Literata lines with GPUI's and
  Chromium's baselines over rules at Chromium's baselines. The visual tests now also bundle `Literata-VF.ascii.ttf` and
  `ZeitungSerif-opsz.ascii.ttf` (OFL subsets, `tests/Gpui.Tests/Fonts`); existing references are unchanged (also
  `text_scripts` with the CJK font). The four opt-ins off cost nothing measurable (8 interleaved process runs against
  ace13d5, fastest half: `frame/labels_200` 777 → 787 µs, `labels_200_cached` 260 → 265 µs, `boxes_1000`, shaping and
  layout within ±1%; `TextStyle`/`TextStyleRefinement` are 80 bytes larger per frame). Passing the baseline through
  `TextPainter.PaintRange` as an optional argument had cost `labels_200` 4% (the glyph loop's codegen), hence the separate
  `PaintRangeAt`. In Tesserae (scratch build, opt-ins on in `TssStyle.ApplyText`) the representative screenshots move:
  Graustufe 2.3-7.0% → 0.6-2.5% (baselines), Zeitung 5.2-14.6% → 2.0-4.6% (optical sizing), Pixel Avatar 9.35% → 3.19%
  (line breaking).
- ⬜ Mask images (CSS `mask-image`, e.g. a gradient fading a scroll area's edge): not done. The scene has no
  offscreen layers to composite a subtree through a mask, so it would have to be a per-primitive alpha factor carried
  with the content mask (e.g. feathered content-mask edges: `ContentMask` + 4 fade widths, one more vec4 in every GPU
  primitive struct and a per-pixel factor in every software draw path, including the glyph fast paths). Consumers can
  fade over a solid backdrop with a gradient overlay meanwhile.
- ✅ Inset box shadows were already there (Rust has `BoxShadow.inset` too): `new BoxShadow(color, offset, blur, spread, Inset: true)`.
- ✅ Background images: `Style.BackgroundLayers` (`.BackgroundLayers(params BackgroundLayer[])`, top layer first as CSS lists
  them; `.BackgroundImage(ImageSource)` for one) painted between the background color and inset shadows. `BackgroundLayer`
  (immutable record): `Image` (any `ImageSource`, raster or SVG) or `Fill` (a `Background`, painted over the clip box with its
  own `WithTile` geometry), `Size` (`BackgroundSize.Auto/Cover/Contain/Of(Length, Length)`), `PositionX/Y` (`DefiniteLength`:
  px, `Fraction` = CSS `(area - tile) × p`, `Calc(1, Px(-8))` = `right 8px`), `RepeatX/Y` (`BackgroundRepeatStyle.Repeat/Space/
  Round/NoRepeat`), `Origin`/`Clip` (`BackgroundBox.BorderBox/PaddingBox/ContentBox`; defaults padding/border box). Geometry is
  CSS Backgrounds 3 §3.6-3.9 (`BackgroundTileGeometry.Resolve`; `round` rescales an auto other side; `space` ignores the
  position), clipped to the box's rounded corners (inner radii shrink by border/padding, `Window.BoxOf`). Drawn by
  `Window.PaintTiledImage` as one `PolychromeSprite` with port-only `SpriteTiling` (origin, copy size, step, repeat flags; device
  px): the renderers wrap the sample point into its copy, filter bilinearly across copies along gap-free repeated axes and
  antialias copy ends (`SpriteTiling.Cover`; software `DrawTiledPolychrome`, Vulkan `poly_sprite.frag`, `GpuPolySprite` 8
  vec4s). SVGs are rasterized at a copy's device size without supersampling (Chromium rasterizes CSS images and their
  `feTurbulence` filters at device resolution). Chromium parity (`ChromiumParityTests`, `Chromium/bg-images.html`): 0.90% of
  pixels beyond ±24 (antialiased copy and corner edges), mean 0.40 levels; `feTurbulence` noise textures match Chromium's
  mean within 0.02 levels and deviation within 0.3% (not pixel for pixel: Skia samples its lattice differently) (`bg-noise`).
  Paint transforms scale the tiling too. Vulkan `TiledPolychromeSprites` (`BackgroundImageTests`).
- ✅ Border images: `Style.BorderImage` (`.BorderImage(BorderImage)`), `BorderImage` (immutable record): `Image`, `Slice`
  (`Edges<float>`, image px or fractions with `SliceInFractions`), `Fill`, `Width` (`Edges<BorderImageLength>`: `Number` ×
  border width, `Px`, `Fraction` of the area, `Auto` = slice), `Outset` (numbers or px), `RepeatX/Y` (`BorderImageRepeat.Stretch/
  Repeat/Round/Space`); `BorderImage.FromImage(image, slice, repeat)`. Graustufe's edge is `BorderImage.FromImage(edge, 4,
  BorderImageRepeat.Repeat) with { Width = 4px all, Outset = new(Px(0), Px(3), Px(3), Px(0)) }`. Layout per CSS Backgrounds 3
  §6 (`BorderImageLayout.Resolve`: clamped slices, widths scaled down together, edges keep their slice ratio, `repeat` centred,
  `round`, `space` with whole tiles, middle scaled like the top/left edges); each part is a sub-tile sprite with `SpriteTiling`
  (`Window.PaintBorderImage`). Drawn instead of the border once loaded (the border paints while loading); not clipped by corner
  radii (CSS). Vector images are rasterized at the most magnified part's scale (≤ 8×). Chromium parity (`Chromium/border-image.html`):
  3.9% of pixels beyond ±24, all but ~0.6% in the `space` box: with sub-pixel gaps Chromium places spaced tiles differently
  (it draws the middle without gaps); Graustufe's edge and stretch/round/repeat/auto widths/outsets match. Not supported:
  gradient sources (only images) (`BorderImageTests`).
- ✅ CSS `filter` and `backdrop-filter`: `Style.Filter`/`Style.BackdropFilter` (`.Filter(ElementFilter)`, `.Filter(params
  FilterFunction[])`, `.BackdropFilter(ElementFilter)`), `ElementFilter.Of(FilterFunction.Blur(Px(r)), Brightness(a), Contrast(a),
  Grayscale(a), Saturate(a), Sepia(a), HueRotate(deg), Invert(a), Opacity(a), DropShadow(offset, blur, color))` (immutable, applied in
  order). Scene layer API: `Scene.PushEffect(new EffectParams(filter, scale, contentMask))`/`PopEffect()` (also
  `Window.PushEffect(filter)`/`PopEffect()` for custom elements) send every primitive painted meanwhile to the layer's own
  `Scene` (`Scene.EffectLayers[i].Content`, owned and pooled by the root scene, nested layers included); the paint operation log
  still records them in the root, so cached views replay effects like any range (`Scene.Replay` re-opens the layers; nothing
  new in the reuse key). Popping inserts one `EffectComposite` (new `PrimitiveKind.Effect`) with the layer's output bounds
  (content bounds grown by `ElementFilter.Outset`: 3σ per blur, drop-shadow offsets; whole pixels; clipped to the mask at push)
  into the bounds tree, so later overlapping primitives get later draw orders. `Window.PaintBackdropFilter(bounds, radii,
  filter)` inserts a `BackdropFilter` (`PrimitiveKind.Backdrop`, shares orders only with what it's drawn after). `Div` paints
  the backdrop first, then pushes the filter around shadows, background, children and border. Renderers: every effect layer is
  drawn offscreen (innermost first), filtered and kept for its composite; a backdrop filters a copy of what's drawn inside its box
  (blurs mirror at the box edges, as Chromium) and draws it over itself inside the rounded box. Blurs are separable Gaussians
  (σ = radius × scale, taps ±⌈3σ⌉, `ElementFilter.GaussianWeights`, 8-bit between passes); color functions are Filter Effects
  matrices over unpremultiplied sRGB, clamped after each (consecutive ones in one pass); drop shadows blur the offset, colored
  alpha (whole device-pixel offsets) under the image. Software (`Filters.cs`): layers render into a full-size scratch target,
  backdrops split the band pass at each backdrop. Vulkan (`SceneRenderer.Effects.cs`): one instance upload for the root and every
  layer's scene; a content image (+ depth, render passes compatible with the main one), three scratch images and a shelf-packed
  results image composited by the image-sprite pipeline; filter passes `filter_blur/matrix/shadow/over/copy.frag` (per-frame
  weights and matrices at storage binding 9) do the software arithmetic, so the two renderers match exactly on lavapipe; a
  backdrop ends the pass, copies the target (`vkCmdCopyImage`; swapchains get TRANSFER_SRC usage where the surface allows, else
  backdrops are skipped) and resumes it. The opaque-rectangle pass is off in frames with effects. Chromium parity
  (`Chromium/filters.html`, 12 filter lists on a rounded box with a border and a translucent child: 0.45% of pixels beyond ±24,
  mean 0.54 levels; `Chromium/backdrop-filters.html`, blur/grayscale/glass/invert over stripes: 0.06%, mean 0.83); blur alone
  matches Chromium's profile within ±2 levels at σ 5 and 12 (Chromium uses a true Gaussian). Limits: filters work in window
  space (a rotated element's drop shadow offset isn't rotated), only on-screen pixels are filtered (a blur near the window edge
  doesn't see content beyond it), a backdrop inside a rotated element covers its bounding box without corners, no `url()`
  (SVG) filters, effect layers allocate offscreen memory (software: one full-size scratch; Vulkan: 4 viewport-size images and the
  results image) (`FilterTests`, Vulkan `FilteredEffectLayers`, `BackdropFilters`).
- ✅ Conic gradients: `Background.ConicGradient(fromDegrees, stops, centerX = 0.5f, centerY = 0.5f)` and
  `Background.RepeatingConicGradient(...)` (new `BackgroundTag.ConicGradient`): CSS `conic-gradient(from <angle> at <x> <y>, ...)`
  with 0° up and clockwise sweep; stop positions are fractions of a turn (an angle stop is degrees / 360, NaN = auto, equal
  positions make hard stops), the stop table interpolates and repeats like the other CSS gradients and takes `WithTile`
  (`repeating-conic-gradient(#333 0 25%, #eee 0 50%) 0 0 / 20px 20px` is `RepeatingConicGradient(0, stops).WithTile(new
  GradientTile(Px(20), Px(20)))`). `Background.ConicProgress` is the shared math (software `Shaders.BackgroundColor`, Vulkan
  `background_color` with the center and angle in the quad's background params); quads and paths. Chromium parity
  (`Chromium/conic-gradients.html`: wheel, from/at, pie with hard stops, angle stops, tiled checkerboard, repeating sweep):
  0.22% of pixels beyond ±24, mean 0.35 levels (`GradientStopTests.ConicProgressSweepsClockwiseFromUp`, Vulkan `ConicGradients`).
- ✅ CSS min-content width for wrapping text (reported by Tesserae as "a block-level flex item gets min-width 0 instead of
  its min-content width, so toolbar groups shrank into each other"). Checked first: for that repro (a 120 px row flex
  container, three block children holding unbreakable words, IBM Plex Sans 14 px) Rust GPUI 9b5c8f9 + Taffy 0.16.1 (a
  scratch crate on the reference), Chromium and the port all keep each item at its min-content width and overflow the
  row (Rust x 0 / 71.5 / 148, Chromium 0 / 71.1 / 147.2, the port the same as Rust); nothing overlaps, also with
  `white-space: nowrap`, a nested flex row or padding and borders, and `overflow: hidden` items shrink in all three. Taffy's
  automatic minimum (`resolved_minimum_main_size`) is ported as is. What differs from CSS is the text's min-content width:
  Rust's text measure doesn't wrap intrinsic probes, so text that can wrap ("Zoom in") is never narrower than unwrapped
  (Rust and the port: widths 51 / 60 / 50.5, overflowing; Chromium shrinks them to 37.8 / 44.8 / 37.4 and wraps). Tesserae's
  mapper then gave such items `min-width: 0`, which let unbreakable ones shrink into each other. Port-only
  `TextStyle.MinContent = TextMinContent.Css` (`.TextMinContent(TextMinContent.Css)`, inherited) reports the widest piece
  between line break opportunities (`LineBreakRules`), trailing spaces hanging, words kept whole (CSS `normal`/`break-word`;
  `anywhere`'s per-grapheme min-content isn't modeled), for `WhiteSpace.Normal` text measured at a min-content width
  (`TextMinContentTests`, within a pixel of Chromium, mutation-checked). Defaults unchanged; not in the `port_extensions`
  visual scene.

### To do (roughly in priority order)
- ✅ **Bounds tree** for draw orders (`scene/bounds_tree.rs` → `Scene/BoundsTree.cs`): paged R-tree with SoA
  lanes (Vector256/Vector128 scans, scalar fallback), three size tiers, max-key pruning, dropping/overwriting of
  contained bounds; `Scene` assigns orders through it (`MaxSharedKind`) and inserts layers as one order each,
  like `push_layer`/`pop_layer`. Every renderer uses it, the software renderer included, as in Rust (decided: no
  per-renderer opt-out, although only GPU batching gains from it). The batch iterator compares `(order, kind)` like Rust. All Rust tests ported
  (`BoundsTreeTests`, `SceneTests`). Not ported: native-view layer splitting and `PaintOperation` replay
  (`FlatLayer`), since the port has neither native views nor recorded paint operations yet.
  ✅ Text lines paint inside layers as Rust's `paint_line`/`paint_line_background` do (`paint_layer`): run
  backgrounds (only when a run has one, `has_background`) in one layer, then glyphs, underlines and
  strikethroughs of every row in another, so a line is one bounds-tree entry instead of one per glyph (the port
  had dropped the layers; draw orders now match Rust, pixels don't change). Hot path: `Scene` clips and inserts
  primitives by reference with the untransformed clip spelled out on floats (`TryClipUntransformed`, bit-identical
  to `Bounds.Intersect`), and `Window.PaintGlyph` reads the glyph cache entry in place
  (`CollectionsMarshal.GetValueRefOrNullRef`): copying those structs through locals stalled store forwarding on
  every primitive. Tests: `TextRenderingTests.LinesPaintInALayerSoTheirGlyphsShareOneDrawOrder`,
  `SceneTests.UntransformedClipMatchesBoundsIntersect`, `BoundsTreeTests.VectorSubtreeChoiceMatchesScalarOnTiesAndInfinities`
  (mutation-checked). Tried and dropped: a branch-free or vectorized `PickSubtree` (both slower than the
  well-predicted scalar scan).
- n/a Quad splitting (`insert_quad` interior/strip split): a GPU optimization; the Vulkan renderer gets the same effect from its opaque pass's depth (Renderers), the software renderer doesn't need it.
- ✅ **Cached views** (`AnyView.Cached(style)` / `Entity<T>.Cached(style)`, `Window.Caching.cs`): port of the
  classic GPUI design (`reuse_prepaint`/`reuse_paint` over `PrepaintIndex`/`PaintIndex` ranges of append-only frame
  buffers) rather than upstream's newer `frame_records.rs` record tree. A cached view is laid out from its style,
  renders in prepaint, and otherwise replays last frame's hitboxes (ids now increase across frames), deferred
  draws, element states, view tree edges, arena elements (kept alive while their listeners are reused), scene
  paint operations (`Scene.Replay`, new op log), mouse listeners, dispatch nodes (re-parented, focus re-registered),
  cursor styles, input handlers, tab stop operations, window-control hitboxes and line/text layout cache keys
  (`TextSystem.ReuseLayouts`). Reuse key: bounds, content mask, text style, rem size, scale factor (paint opacity
  mismatch redraws next frame). Nested cached views inside a replayed range get their ranges shifted.
  Dirty tracking: notify marks the view and its ancestors dirty (`ComputeDirtyViews` over last frame's view
  edges); `Window.Refresh()` now means "re-render everything" (focus, resize, activation, appearance,
  `App.Refresh`), `Invalidate()` redraws with caching; hover changes dirty the views owning the hitboxes entered or
  left, and `Div` hover styles notify the current view as in GPUI; `RequestAnimationFrame` re-renders the requesting
  view. Tests: `CachedViewTests` (17, mutation-checked). Bench: `frame/labels_200_cached` (both sides).
  ✅ Accessed-entity tracking (`Frame.AccessedEntities`, append-only and replayed with cached ranges; GPUI's
  `accessed_entities`/`record_frame_entity_accesses`): every entity read or updated while a window draws keeps that
  window subscribed, so notifying it redraws the window even if no view observes it. As in GPUI this redraws
  rather than re-rendering cached views that read it (they still need a notify). Tests: `AccessedEntityTests` (6).
  ✅ Outer-group bindings (GPUI's `OuterGroupBinding`/`outer_groups_match`/`rebind_reused_outer_groups`): paint-time
  group lookups are recorded (`Frame.GroupBindings`), prepaint keeps a group stack with mouse containment, and a
  cached view whose output styled itself from a group outside it renders again when that group appears, disappears,
  or changes containment/hover; replayed bindings are rebound to the group's current hitbox, and a replay painted
  with a stale hover is redrawn next frame. Tests: `CachedGroupTests` (4, port of
  `nested_cached_child_updates_when_ancestor_group_changes` plus occlusion cases).
  ✅ Cache bypass hook: `Window.BeginViewCacheBypass/EndViewCacheBypass(ViewCacheBypass.Accessibility|Inspector)`
  (internal; GPUI's `is_a11y_active`/`is_inspector_picking` checks) renders every cached view while set — used by
  the inspector while picking (the accessibility tree copies reused views' nodes instead). Test in `CachedViewTests`.
  ✅ Line layouts are cached per window (`TextSystem.LayoutCache`, active while a window draws; GPUI's per-window
  `WindowTextSystem`), so the layout ranges cached views replay keep their generation when other windows draw in
  between; text shaped outside draws uses the app's cache. Tests: `MultiWindowTextLayoutTests`.
- ✅ Elements: `UniformList`, `List` (Fenwick height index instead of `SumTree`), `Anchored`, `Deferred`,
  `WithAnimation`/`WithAnimations` (oneshot chains, repeat, easing, steps, max fps), tooltips (500 ms delay, window-edge
  flip), drag & drop (`OnDrag`/`OnDrop`/`DragOver`/`CanDrop`, 2 px threshold, preview overlay), `Group`/`GroupHover`/
  `GroupActive` (innermost-group stack, paint-time style like GPUI). Tests: `ListTests`, `InteractionTests`.
  ✅ `List` keeps a logical scroll top (item + offset, Rust's `logical_scroll_top`, adjusted by `Splice`), so
  `ScrollTo` stays on its item when measured heights replace estimates; `List`/`UniformList` lay items out inside
  their padding and border (`Window.LayoutPadding`), and `UniformList` measures its item at max-content width like
  Rust. `TextElement`: min-content probes don't wrap (Rust measures intrinsic sizes unwrapped), and prepaint keeps
  the final layout's lines (Rust's `final_layout`) instead of re-wrapping at the snapped bounds, and its line
  height is snapped to device pixels (`pixel_snap`, not `line_height_in_pixels`). Decorations as in Rust:
  underlines at baseline + 0.618 × descent, origin/width/stroke snapped, the current wave shader (`fs_underline`:
  amplitude 0.8 × wave thickness); strikethroughs are snapped underline primitives (`paint_strikethrough`).
  Tests: `OriginalParityTests`, `RendererTests.WavyUnderlinesFollowTheOriginalsWave`.
  ✅ `PaintQuad` snaps corner radii like Rust's `snap_corner_radii`: radii larger than half the quad are kept
  (a diamond or lens), the rest clamped to the snapped size.
  ✅ Text overflow like Rust: `TextOverflow` truncation at the end, start and middle (`TextEllipsisMiddle`) with
  `truncate_line`'s per-character widths, `line_clamp` + ellipsis (`truncate_wrapped_line`, end truncation cuts the
  last row from the unclamped wrapping), `line_clamp` alone keeps the rest of the text on the last row; tabs advance
  to stops every 4 space advances (cosmic-text). Measured text widths are no longer ceiled (device snapping does it).
  ✅ `ScrollHandle` + `Div.TrackScroll` (offset set from outside, clamped at prepaint, `Bounds`/`MaxOffset` reported;
  the rest of GPUI's `ScrollHandle` — child bounds, `scroll_to_item`, logical top — isn't ported). A cached view
  shown twice in one frame without distinguishing ids repaints its first occurrence when the second paints, as
  GPUI's shared frame record does (the original's `opacity_blend` shows it). Tests: `OriginalParityTests`,
  `CachedViewTests.AViewCachedTwiceInAFramePaintsItsFirstOccurrenceTwice`.
- ✅ Elements: `Img` (asset/file/`file://`/`RenderImage`/`Image`/custom sources, `ObjectFit`, rounded corners, grayscale,
  loading (200 ms delay)/fallback, animated GIFs via `RequestAnimationFrame`, `RetainAllImageCache` entities) and
  `SvgElement` (`Elements.Svg()`: asset path/file/bytes, text-color tint, `Transformation`), `Window.PaintImage`/`PaintSvg`/
  `UseAsset`/`GetAsset` (`Window.Images.cs`). Tests: `ImageTests`. ✅ HTTP(S) images: `App.HttpClient` (Rust's
  `http_client`; a shared redirect-following client by default), `ImageResourceLoader.FetchAsync` (Rust's
  `fetch_remote_image`: `BadStatus` with the body's first line, 32 MiB cap from Content-Length or the body, network
  errors/timeouts), cached per URI like every resource, and cancelled when the cache entry goes (`AssetLoad.CancellationToken`,
  `AssetCache.Remove`, `RetainAllImageCache.Remove/Clear`). Tests: `HttpImageTests` (fake handler, deterministic).
  ✅ Subtree image caches (GPUI's `image_cache` element): `Elements.ImageCache(provider)` / `Div.ImageCache(...)` with
  `IImageCacheProvider` (entities or `ImageCaches.RetainAll(id)`, kept in element state), `Window.WithImageCache`; an
  `Img`'s own cache wins. ✅ Vector SVG images are rasterized again at their snapped paint size (`RenderImage.Svg`,
  `ImageLoading.SvgRasterForPaint`/`SvgPaintRasterSize`: ≤ 4096² pixels and the atlas' side limit, 2× supersampled
  up to 256², clipped sprites cropped texel for texel, rasters dropped with the image; SVGs embedding raster images
  keep their bitmap), as Rust's `rasterize_for_paint`. Difference: rasterized synchronously during paint. Tests:
  `SvgImageRasterTests`. PNGs (APNGs too) show their default image, as Rust GPUI decodes PNG as a still
  image; `PngDecoder.DecodeAnimation` is there for callers that want the frames.
- ✅ Animations (`Elements/Animation.cs`, `Elements/Spring.cs`): `WithSpring` (`SpringAnimation.New(config).To(...)`,
  analytic `SpringConfig.Step/StepRamp/SettleTime/SampledEasing`, `SpringPlayback` running/paused/stopped/completed/
  cancelled, `AnimationPhase` interpolation incl. shortest-hue `Hsla`), `Animation.RepeatSynced()` (phase from
  `App.SyncedAnimationEpoch`, integer-tick modulo), `App.SetReduceMotion` (static frames, no frame requests),
  `SvgElement.WithTimedTransformation(TimedTransformation)` (per-value easing, alternate, max fps). Tests:
  `AnimationTests` (ports of the Rust animation/spring/svg tests). Difference: Rust animates timed SVGs in the
  retained scene (`SpriteAnimation`) without rendering views; the port redraws the window each animation frame.
- ✅ Hoverable tooltips (`Div.HoverableTooltip`, port of `hoverable_tooltip`/`ActiveTooltip::WaitingForHide`): the
  tooltip stays while the mouse is over its drawn bounds, survives clicks and scrolls, and hides
  `HoverableTooltipHideDelay` (500 ms) after the mouse leaves both it and its element; returning cancels the hide.
  Tests in `InteractionTests`. Not ported: GPUI's prepaint-time visibility check for tooltips whose owner stops
  being painted.
- ✅ Long-press tooltips (Rust's `LongPressEvent` handler in `register_tooltip_mouse_handlers`): a recognized long press
  over an element with a tooltip shows it at once at the finger, claims the press (`PreventDefault`, stops propagation)
  unless a listener claimed it first, keeps it while the finger moves and hides it when the touch ends or is cancelled
  (`InteractionTests.LongPressShowsTheTooltipUntilTheTouchEnds`, Rust's `long_press_shows_tooltip_until_touch_ends`;
  `ALongPressClaimedByAnotherListenerShowsNoTooltip`).
- n/a `Surface`: GPUI's surface element only exists on macOS/iOS (`CVPixelBuffer`); revisit with the Metal renderer.
- ✅ Elements: external (OS) drag payloads and drag cursor styles (see App/Window API gaps), `focus_visible`/`in_focus`
  styles (`Div.FocusVisible/InFocus`).
- 🟡 Text input: `ElementInputHandler`/`IEntityInputHandler` and the platform adapter are done; IME composition ✅ on
  Linux (X11 XIM, Wayland text-input-v3, see Platforms); ⬜ Windows (TSF/IMM32) and macOS (NSTextInputClient).
- ✅ Keymap: multi-keystroke sequences, context predicate grammar, NoAction, pending input timeout.
- ✅ Tab stops: `FocusHandle.TabIndex/TabStop`, `Div.TabIndex/TabGroup`, `Window.FocusNext/FocusPrev` (port of `TabStopMap`).
  ✅ `FocusHandle` release tracking: the window holds its focused handle weakly and is blurred at the next effect
  flush once the handle is garbage collected (GPUI's ref-counted `release_dropped_focus_handles`; GC-assisted like
  entities, `App.CollectReleasedEntities()` forces it). Test: `FocusReleaseTests` (port of
  `test_dropped_focus_handle_blurs_only_its_windows`). Focus-in/out listeners: ✅ (`Window.OnFocusIn/OnFocusOut/...`).
- 🟡 Accessibility (port of `window/a11y.rs` and AccessKit's data model; `src/Gpui/Accessibility`, `Window.Accessibility.cs`,
  `Div.Accessibility.cs`): ✅ `Role`/`AccessibleAction`/`Toggled`/`Orientation`, `A11yNode` (label, description, value,
  placeholder, shortcut, author id, disabled/selected/expanded/toggled, numeric value/min/max/step, orientation, level,
  position/size of set, row/column index/count, actions), `Element.A11yRole/WriteA11yInfo/A11ySyntheticChildren`
  (`A11ySubtreeBuilder`), `Div.Role/Aria*/AriaActiveDescendant/OnA11yAction/A11ySyntheticChildren`, labels from
  `Elements.Text(id, …)`/`AccessibleText(…)` (GPUI's `text!`), `Window.OnA11yAction/IsA11yActive/IsA11yEnabled/A11yNodes/
  A11yFocus/DebugA11yTree`, built-in Click (clicks the node's center)/Focus/Blur, focus and active descendant,
  root labelled with the window title, `GPUI_A11Y=0` disables. The tree is built in prepaint into an append-only
  per-frame node list (pooled nodes; a reused cached view copies its recorded node range with its listeners, and
  activation forces a refresh so no reused range lacks nodes) and diffed against what the adapter has: only new/changed
  nodes, removed ids and focus changes are sent, nothing when nothing changed, no allocation in steady state.
  Seam: `IPlatformWindow.A11yInit(A11yCallbacks)/A11yTreeUpdate/A11yUpdateWindowBounds` (callbacks from any thread,
  queued on the foreground executor). Tests: `AccessibilityTests` (22, mutation-checked, incl. steady-state allocation),
  example `InteractionTests.AccessibilityExampleExposesItsTreeAndActions`.
  ✅ `Window.Transact` rolls back accessibility nodes too (see App/Window API gaps). ✅ `Application.CreateInaccessible`
  / `App.AccessibilityForceDisabled` (Rust's `Application::new_inaccessible`: windows never call `A11yInit`, so no tree
  is built; `AccessibilityTests.AnInaccessibleAppNeverOffersATree`, mutation-checked).
  n/a (GPUI has none): text selection/caret ranges (GPUI never builds AccessKit `TextRun`s or a text selection, so
  accesskit_unix exposes no AT-SPI `Text` for its nodes), scroll actions, platform hit-testing beyond node bounds
  (AccessKit's is bounds-based too). ✅ The debug JSON dump with per-node provenance (`window/a11y/debug.rs`):
  `Window.DebugA11yTreeJson()` (root, GPUI focus and active descendant, frame time/number/title/node and tab-stop
  counts/viewport/scale, nodes under bijective base-26 ephemeral ids in tree order with `accesskit_id`, children,
  `element_id`/`view`/`source_location`/`synthetic` and the `aria` section in Rust's key order). Provenance is kept
  on every node (Rust: debug builds only; here three references per node), copied through cached-view reuse
  (`TheDebugJsonDumpNamesNodesShortlyAndRecordsWhereEachCameFrom`, mutation-checked). `DebugA11yTree` stays as a
  text dump. Differences: AccessKit's `access_key`/`tooltip`/`role_description` don't exist in the port's node.
  Platforms: ✅ Linux AT-SPI2 (below); 🧪 Windows UI Automation and 🧪 macOS NSAccessibility (written blind, see
  Platforms and the "Next session" checklists). Both serve from ✅ `A11yMirror` (`src/Gpui/Accessibility/A11yMirror.cs`),
  a platform-neutral copy of the tree that reports each update's changes (properties, children added/removed/reordered,
  removed nodes, selection per container, focus last; no allocations once warm). Tests: `A11yMirrorTests` (12, incl. a
  real window's updates becoming changes; mutation-checked), `UiaMappingTests` (12) and `MacA11yMappingTests` (8),
  which test the platform mappings and how changes become UIA events and NSAccessibility notifications (mutation-checked).
- ✅ Prompts: `Window.Prompt` (native via `IPlatformWindow.Prompt`, default null), in-window `FallbackPromptRenderer`, `SetPromptBuilder`.
  🟡 Native prompt dialogs: ⬜ NSAlert (macOS), TaskDialog (Windows). Linux: n/a — Rust's X11 and Wayland windows
  return no native prompt (GPUI draws its fallback prompt), and no XDG portal shows message dialogs; the port's X11
  zenity/kdialog prompts (`LinuxFileDialogs.Prompt`) are an extension, Wayland draws the fallback as Rust.
- 🟡 Menus: `Menu`/`MenuItem`/`OsAction`, `App.SetMenus/GetMenus/SetDockMenu`, `IPlatform.InstallMenus` + `AppMenuCallbacks` (validate = availability + highest-precedence binding, dispatch to the active window). ⬜ native NSMenu (macOS), jump lists (Windows); Linux has no global menu bar.
- n/a Context menus: GPUI has no native context-menu API (apps draw them). 🟡 System notifications: ✅ Linux
  (`org.freedesktop.Notifications`, see Platforms); 🧪 Windows (toasts), 🧪 macOS (`UNUserNotificationCenter`). 🟡 File dialogs: Linux via the XDG portal
  (zenity/kdialog fallback); ⬜ Windows, macOS.
- 🟡 Window decorations API: `StartWindowMove/StartWindowResize/ShowWindowMenu/SetClientInset/RequestDecorations/TitlebarDoubleClick`,
  `Decorations`/`Tiling`/`WindowControls`, `Div.WindowControlArea` + `PlatformWindowCallbacks.HitTestWindowControl` (default
  no-op platform methods). ✅ Wayland (`xdg_toplevel.move/resize/show_window_menu`, tiling states). ✅ X11 (see Platforms).
  🧪 Backends: `WM_NCHITTEST` (Windows; untested, see "Next session on Windows"). 🧪 traffic lights (macOS: `TitlebarOptions.TrafficLightPosition`/`Window.SetTrafficLightPosition`, hidden with the native titlebar; see Platforms → macOS). ⬜ window positioning on displays, blurred background.
  Also added: `Window.RequestAttention`/`IPlatformWindow.RequestAttention` (X11 urgency hint; ✅ Wayland: an
  xdg-activation token without a press's serial, Rust's `request_attention`, nothing while active; Sway E2E
  `RequestAttentionAsksForATokenWithoutThePressesSerial`) and `WindowOptions.Icon` (`RenderImage`, X11 `_NET_WM_ICON`;
  n/a on Wayland: Rust sets none there); ⬜ both on Windows/macOS.
- ✅ Asset system: `IAssetSource` (filesystem, embedded resources, composite), `cx.SetAssetSource`, `AssetCache` global
  (`IAsset<TSource, TOutput>`, one shared load per source, waiting views notified on completion), `RetainAllImageCache`.
- ✅ Added for the examples: `Div.OnMouseDownOut/OnMouseUpOut/WhenSome/Map/TabStop`, `App.ObserveKeystrokes`
  (`KeystrokeEvent`), `IPlatform.KeyboardLayout` (default "unknown"; ✅ Wayland from the xkb keymap's effective group, X11 (XKB group name); ⬜ Windows/macOS),
  `Window.LineHeight()`, `StyleRefinement : IStyled` (fluent `.Hover(s => s.Bg(...))`), `TextOverflow`/`TextDecoration*`
  helpers, `StyledText(...).WithHighlights(...)`, `ContainerQuery`, `Canvas<TState>(prepaint, paint)`,
  `ListState.MeasureAll/MaxOffsetForScrollbar/ScrollPxOffsetForScrollbar/ViewportBounds`,
  `UniformListScrollHandle.Bounds/Offset/SetOffset/ContentHeight`, `PathBuilder.Stroke/Fill/WithStyle/DashArray/ArcTo/AddPolygon`
  (strokes via `Gpui.Svg`'s stroker), `TestWindowHandle.SimulateInput(string)`. Fixes: `Div` pushes its text style during
  prepaint too (custom elements shaping text there saw the parent's size); fill paths close their last contour implicitly; element pools are per thread (parallel test apps raced on the shared stacks); a key the window typed as text is reported as handled, so X11 (which types unhandled keys itself, as in Rust) no longer inserts it twice.
- 🟡 **App/Window API gaps** (diff of the public `fn`s of `app.rs`, `app/context.rs`, `window.rs`, `styled.rs`,
  `interactive.rs`, `element.rs`, `elements/interactivity.rs` against the port, 2026-12):
  ✅ added: `App.OnWindowClosed`, `App.ObserveNew<T>` (with the creating window), `App.RemoveGlobal`,
  `App.PromptForPaths/PromptForNewPath`, `App.WithWindow` + entities' current window (`current_window_by_entity`,
  from accessed-entity tracking or the creation window), `Context.SubscribeIn/ObserveIn/SpawnIn`,
  `WeakEntity.UpdateIn`, `Context.ObserveWindowBounds/Activation/Appearance` (and `Window.Observe…`),
  `Window.OnWindowShouldClose`, `Window.ReplaceRoot`, `Window.UseState/UseKeyedState`, `Window.Bounds/WindowBounds/
  IsFullscreen/IsHovered/Display`, `Window.PreventDefault/DefaultPrevented` (focus transfer on mouse down honors it,
  so nested focusables focus the innermost), `Window.WithRemSize/WithId/WithGlobalId`; `Div.OnAnyMouseDown/Up`,
  `CaptureAnyMouseDown/Up`, `CaptureKeyDown/Up`, `OnModifiersChanged`, `TooltipDelay` (GPUI's
  `tooltip_show_delay`), `HoverableTooltip`; styled `FlexGrow0/1`, `FlexShrink1`, `FlexNowrap`, `SelfFlexStart/End`,
  `SelfBaseline`, `ContentNormal`, `ScrollbarWidth`, `TextAlign`. Tests: `AppWindowApiTests`.
  ✅ Added for view_example/testing.rs: `IView` (GPUI's `View` trait for components with props: an entity id makes it a
  reactive boundary with its own element-id space, otherwise it is isolated under its type name; `ViewComponent`
  element), `Context.OnFocus/OnBlur(handle, window, …)` (weak, like GPUI's), `FocusHandle.DispatchAction` (dispatches on
  the element that rendered the handle, focused or not), `AppContextBase.BackgroundSpawn`, `Entity.ReadWith`. Deviation:
  `Window.UseState`'s observer re-renders the current view (`App.InvalidateView`) instead of notifying its entity, because
  for an `IView` keyed on a data entity (view_example's string-backed `Input`) notifying the data entity loops forever
  with an editor that observes it; upstream GPUI hangs the same way (checked by running the Rust example code in a scratch
  crate). Tests: `ViewAndTestSupportTests` (incl. `KeyedStateNotifyingDoesNotNotifyTheViewsDataEntity`).
  ✅ App-level (`App.Platform.cs`, `Platform.AppServices.cs`): `Hide/HideOtherApps/UnhideOtherApps`, `Restart` (restart
  callbacks first, then `IPlatform.Restart` with the path/arguments from `SetRestartPath/SetRestartArguments`, taken like
  Rust), `OnAppRestart` (also `Context.OnAppRestart`), `AppPath`, `Write/ReadCredentials`, `WriteCredentialsIfNotExists`
  (fails except on macOS/iOS, as in Rust), `DeleteCredentials`, `RegisterUrlScheme`, `OnOpenUrls`, `Read/WriteToPrimary`,
  `CursorHideMode` (typing hides the cursor via `IPlatform.HideCursorUntilMouseMoves`; `OnTypingAndAction` also when a binding
  dispatches), `IsCursorVisible`, `TextRenderingMode` (subpixel text: see Text), `ShouldAutoHideScrollbars`,
  `WindowStack`, `ActiveDisplay`, `FindDisplay`, `SetWindowAppearance`, `InterceptKeystrokes` (before listeners and bindings;
  stopping propagation skips dispatch and observers), `ClearKeyBindings` (and `BindKeys` now refreshes windows, as Rust),
  `ObserveReleaseIn`/`Context.OnReleaseIn`/`Context.ObserveReleaseIn` (skipped once the window closed); action registry
  (`ActionRegistry.Register`, no derive macros or reflection: register per process, e.g. in a module initializer; the app
  snapshots it at creation like `load_actions`), `App.BuildAction(name, JsonElement?)` (`ActionBuildException`: not
  found / build error), `AllActionNames`, `ActionDeprecatedAliases`, `ActionDeprecationMessages`, `ActionDocumentation`,
  ✅ action JSON schemas (`App.ActionSchemas()`/`TryGetActionSchema`, Rust's `action_schemas`/`action_schema_by_name`:
  `ActionRegistration.JsonSchema`, or `ActionRegistry.Register(name, JsonTypeInfo<T>)` which deserializes and exports the
  schema from a source-generated `JsonSerializerContext` with `JsonSchemaExporter`, AOT-safe; parameterless actions have
  none, as Rust's unit structs; `ActionSchemaTests`, mutation-checked). Not ported: schemars' shared `$defs` generator
  (each schema is self-contained). Linux: credentials in the Secret Service over D-Bus
  (`SecretService`, as `oo7`: default collection, `credential-key`/`username` attributes, prompts answered; deviations: no
  Flatpak file backend, `plain` session), restart via the same wait-then-exec bash script (no new process group),
  `register_url_scheme` fails ("unimplemented", as Rust), `window_stack` from `_NET_CLIENT_LIST_STACKING` on X11 (null on
  Wayland), cursor hiding on Wayland (null cursor until motion/enter/keyboard leave) and X11. Tests: `AppPlatformApiTests`,
  Linux `AppServicesTests` (fake keyring on a private bus, restart script) and `OpenboxTests.WindowStack...`.
  Deviation: an interceptor that stops propagation in Rust still runs the first key listener (it checks after calling);
  the port runs none.
  ✅ Action propagation as Rust (reported by Tesserae: an `OnAction` handler could not pass its action on). The flag lives
  on `App` like Rust's `propagate_event`: `App.Propagate()`/`StopPropagation()` (also on `Context<T>` and `Window`).
  `Window.DispatchAction` is `dispatch_action_on_node`: element capture root to focus (`Div.CaptureAction`/
  `Window.CaptureAction`, Rust's `capture_action`: goes on unless stopped, propagates in the bubble phase), element bubble
  focus to root (propagation stops before each `OnAction` handler, which calls `Propagate()` to pass it up), then the
  app-level `App.OnAction` handlers newest first, each stopping unless it propagates; `Window.OnAction(Type, listener)` is
  Rust's raw two-phase `on_action`. New `App.DispatchAction` (Rust's): the active window, else every app-level handler
  newest first until one stops. A key binding whose action propagated tries the next binding, then key listeners and typing
  (Rust's `dispatch_key_event`); a handled binding now reports the key event as not propagating. Before, global handlers all
  ran oldest first. Deviation: Rust's `Window::dispatch_action` defers to the end of the effect cycle; the port's runs now
  and restores the propagation state of an event dispatched around it (`ActionPropagationTests`, mutation-checked).
  Remaining key-dispatch differences: the port runs capture-phase key listeners before bindings (Rust: bindings, then
  both phases), and observes keystrokes even when a key listener stopped propagation.
  ✅ Window (`Window.Platform.cs`, `Platform.WindowServices.cs`): `Visibility`/`IsVisible` + `ObserveWindowVisibility`
  (also on `Context`; only changes are reported), `ObserveWindowDisplay` (also on `Context`), `SetWindowEdited`,
  `SetAppId`, `BackgroundAppearance`/`SetBackgroundAppearance`, `ShowCharacterPalette`, `InnerWindowBounds`, `Insets`
  (`WindowInsets`), `CapturePointer/ReleasePointer/CapturedHitbox` (the captured hitbox counts as hovered; released on
  mouse up), `OnActionWhen`, `BindingsForAction`, `BindingsForActionIn(action, focus)`, `BindingsForActionInContext`,
  `HighestPrecedenceBindingForActionIn/InContext` (`Keymap.BindingsForActionInContext`: the winner for the binding's
  keystrokes must have an equal action, as Rust; `HighestPrecedenceBindingFor` now uses the same rule), `AvailableActions`
  (registered actions built without parameters, focus path then app-level), `Transact` (rolls back hitboxes,
  deferred draws and accessibility nodes; element state and text layouts are kept for the retry), `RequestAutoscroll`/
  `TakeAutoscroll` (`List` prepaints in a transaction and retries at the offset that reveals the requesting item, as
  list.rs), `PaintLayer`, `PixelSnap(double)`, `PixelSnapBounds` (`PixelSnap(Pixels)`/`PixelSnapPoint` and
  `PaintStrikethrough` already existed), `RenderToImage` (`BgraImage`; software renderer on X11/Wayland/headless,
  `TestWindow.HeadlessRenderer` in tests). Linux: X11 visibility from map state, `_NET_WM_STATE_HIDDEN` and
  `VisibilityNotify`, `SetAppId` (WM_CLASS), `SetBackgroundAppearance` (clear color; the visual is chosen at creation, as
  Rust), `InnerWindowBounds` minus `_GTK_FRAME_EXTENTS`; X11 never reports display changes (as Rust). Wayland binds
  xdg-shell v6 for the `suspended` state (visibility), `SetAppId`, `SetBackgroundAppearance` (opaque region, buffer format,
  blur added/removed), display changes when the primary output (largest scale entered) changes. Tests:
  `WindowPlatformApiTests`, Linux `WindowStateTests.MinimizingAndCovering...`, `WindowPropertyTests` (set_app_id),
  Wayland `WaylandSwayTests` (background appearance, display).
  ✅ Elements: full `ScrollHandle` (`ScrollHandle.cs`: `ScrollToItem`/`ScrollToTopOfItem`/`ScrollToBottom` applied at the
  next prepaint with that frame's bounds, pending until the child exists; `BoundsForItem`, `ChildrenCount`, `TopItem`/
  `BottomItem`, `LogicalScrollTop/Bottom`; ported interactivity.rs cases), `ScrollAnchor` + `Div.AnchorScroll` (nested
  targets, applied on the next frame), keyboard activation (Enter/Space released on the focused element clicks it, unless
  modified, another key was released or focus moved: `Window.FocusGeneration`; `ClickEvent` now also carries
  `KeyboardClickEvent`, with Rust's `Position`/`MousePosition`/`ClickCount`/`IsRightClick`/`IsMiddleClick`/
  `StandardClick`/`FirstFocus`), `OnAuxClick` (right/middle/navigation; mouse clicks now fire for the button that went
  down, as Rust; a clickable element no longer stops the mouse down, its own `OnMouseDown` listeners run, the
  focus listener runs after them, and clicks fire in the bubble phase innermost first: `SampleRegressionTests`), `OnDragMove<T>` (`DragMoveEvent<T>`), `OnFileDropExit`, `BlockMouseExceptScroll`,
  `WithDynamicPrepaintOrder`, `Debug()`/`DebugBelow()` (outline painted before the background, as Rust; the hover text
  with the element id/source location is not ported), drag cursor styles (`App.ActiveDragCursorStyle`/
  `SetActiveDragCursorStyle`; a drag's cursor wins over hovered elements), native drags (`Div.ExternalDragPayload<T>`,
  `ExternalDragPayload.Files`/`FileDragPaths`, `IPlatformWindow.CanStartExternalDrag/StartExternalDrag`: a left drag
  leaving the viewport is promoted once and suspended, restored as the app's drag when it re-enters its window, and ended
  by `FileDropPhase.Ended`; Wayland starts a `wl_data_device` drag with `text/uri-list` and reports the end; X11 can't,
  as in Rust). Tests: `ElementApiTests`, Wayland `WaylandSeatTests.DroppedFiles...` (now through `StartExternalDrag`).
  Deviation: incoming OS file drags stay `FileDropEvent`s for listeners (Rust turns them into an `ExternalPaths` drag);
  only a restored native drag is translated to mouse moves and a mouse up.
  ✅ `WindowKind.AnchoredPopup` + `WindowOptions.Popup` (`Platform/Popup.cs`: `PopupOptions` parent/anchor rect/anchor/
  gravity/constraint adjustment/offset/grab, `PopupNotSupportedException`): Wayland `xdg_popup` from an `xdg_positioner`
  (anchor rect translated to the parent's window geometry and clamped inside it, as `build_popup_positioner`;
  layer-shell parents adopt it with `get_popup`; grab with the latest press serial, none before any press; `popup_done`
  closes it; resizing re-runs the positioner with `reposition` on xdg_popup v3+, a no-op before, as Rust; xdg-shell
  is now bound at v6). X11, Windows and macOS reject it, as Rust does (the task suggested an override-redirect popup on
  X11, but Rust's X11 backend returns `PopupNotSupportedError`, and the port follows Rust). Tests: Wayland
  `WaylandPopupTests` (Sway: placement, clamping, layer-shell parent, unknown parent; its xdg_popup is v2, so the resize
  case skips) and `WestonPopupTests` (placement and reposition), X11 `WindowPropertyTests.AnchoredPopupsAreNotSupportedOnX11`.
  ✅ Power, thermal and sleep (`Platform.Power.cs`, `App.Power.cs`): `PowerMode`/`App.PowerMode` (updated from the
  platform's change callback, as Rust), `ThermalState`/`OnThermalStateChange`, `OnSystemSleep`/`OnSystemWake`,
  `ActivityGuard`, `PreventAppNap` (an `NSProcessInfo` activity on macOS and iOS, `AppleActivity` as in Rust; a no-op
  elsewhere), `PreventIdleSleep`; the test platform simulates them and counts
  idle-sleep guards. Linux (`LinuxPlatform`, session-independent as `LinuxCommon`): logind's `PrepareForSleep` on the
  system bus, power-profiles-daemon's `ActiveProfile` under both names (UPower first; property and owner changes
  re-read it, only changes reported, unknown once the daemons leave; `SystemPower.cs`, Rust's `power.rs`), idle-sleep
  inhibition with the portal's `Inhibit` (suspend flag, closed with `Request.Close` when the guard is disposed). Thermal
  state stays nominal on Linux, as Rust. Tests: `PowerTests`, Linux `SystemPowerTests` (fake logind, daemons and portal
  on a private bus; mutation-checked).
  ✅ `App.ObserveDisplays` (Rust's `observe_displays`): `DisplayEvent.Added/Removed/Changed` (`DisplayChanges.Bounds/
  RefreshInterval`) from snapshots taken when the platform calls `IPlatform.OnDisplaysChanged`, removals first; windows
  on a changed display notify their display observers. `IPlatformDisplay.RefreshInterval` (default null). Wayland reports
  after an output's `done` and when a complete output's global leaves (`wl_output.mode` refresh in mHz → interval);
  `LinuxPlatform` reports after a mode switch; X11 reports nothing, as Rust. Tests: `DisplayObservationTests`, Sway
  `WaylandDisplayEventTests` (create_output, mode change, unplug; mutation-checked).
  ✅ More of the platform diff (Linux `impl Platform`/`impl PlatformWindow` against the port, 2026-12): `Capslock` (in
  `ModifiersChangedEvent`, `Window.Capslock`, `IPlatformWindow.Capslock`; X11 from XKB state notifications' effective
  Lock, Wayland from `xkb_state` (`capslock_from_xkb`); E2E `KeyboardTests.CapsLockIsReportedWithTheModifiers` under Xvfb,
  Wayland translation test), `Window.GpuSpecs`/`GpuSpecs` (Vulkan: device name, CPU device type, Vulkan 1.2 driver
  name/info, wgpu's adapter fields; the software renderer reports itself as software emulated), `Window.SetClientCornerRadii`
  (Wayland: the ext-background-effect blur region is the inset window area with rounded corners, a port of
  `add_rounded_rect` and its tests; 🧪 no compositor here has the protocol), `App.PlatformInfo` (`OperatingSystemKind`,
  `PlatformTarget`), `App.PathForAuxiliaryExecutable` (Rust's `sibling_executable`). n/a on Linux: `add_recent_document`
  (no-op there), `on_reopen` (stored, never called off macOS). ✅ `App.SetClipboardImagePreferences`: `ImageFormat` is
  upstream's open-ended MIME type (`readonly record struct`: built-ins incl. TIFF/ICO/PNM, `FromMimeType` with aliases and
  RFC 6838 checks), `ClipboardImagePreferences` ranks offered formats (unlisted ones stay eligible); Linux keeps them
  across connections and both backends rank by them (ported `image_format.rs` tests in `ImageFormatTests`; X11
  `ImageReadsFollowTheClipboardImagePreferences` against a fake multi-format owner, mutation-checked). ⬜ Windows/macOS
  clipboards ignore them (`IPlatform` default).
  ✅ `Window.DropImage`, `TextEllipsisMiddle` (`TextOverflow.TruncateMiddle`), action JSON schemas (above). ⬜ still
  missing, core: native tabs (macOS). ✅ The tooltip shown on a long press (above). ✅ Uniform child bounds for `UniformList`
  scroll handles (Rust's `ScrollHandle::set_uniform_children`): `UniformListScrollHandle.BaseHandle` is a `ScrollHandle`
  holding the list's offset, bounds and max offset, whose `BoundsForItem`/`ChildrenCount`/`LogicalScrollTop`/`Bottom`
  answer for every row (rendered or not) from the first row's bounds, and whose `ScrollToItem`/`ScrollToTopOfItem`
  apply at the next prepaint; `LogicalScrollTopIndex` and `IsScrolledToEnd` follow Rust. Test: port of the
  `scroll_handle_matches_uniform_list` property test (`AUniformListsBaseHandleMatchesAScrollingColumn`,
  mutation-checked). Not ported: y-flipped uniform lists (the port's `UniformList` has no flip).
- ✅ **Inspector** (GPUI's `inspector` feature; `Inspector/Inspector.cs`, `Window/Window.Inspector.cs`): `SourceLocation`
  (`[CallerFilePath]/[CallerLineNumber]` on `Elements.Div()`, Rust's `#[track_caller]`), `Element.SourceLocation`/
  `InspectorId`, `InspectorElementPath` (nearest id'd ancestor's global id + source location) and `InspectorElementId`
  (+ per-frame instance number for siblings built on one line), `Inspector` entity (active element, pick depth,
  per-element states by type, `StartPicking`, `RenderInspectorStates`), `DivInspectorState` (base style the inspector
  edits, bounds, children's size; applied in `Div` request-layout/prepaint), `Window.ToggleInspector/IsInspectorOpen/
  IsInspectorPicking/WithInspectorState/InsertInspectorHitbox`, `App.SetInspectorRenderer/RegisterInspectorElement`.
  While open the root is laid out 30 rem narrower and the inspector view drawn on the right; while picking every div
  gets a hitbox, cached views render in full (the existing `ViewCacheBypass.Inspector` hook), mouse input goes to the
  inspector (move hovers, a mouse down selects, the wheel picks deeper: 36 px per layer) and the hovered element is
  highlighted (`rgba(0x61afef4d)`). Bookkeeping exists only while open. Tests: `InspectorTests` (port of
  `inspector_only_tracks_its_open_window` with a cached child, plus picking/highlight/caching/wheel/panel tests;
  mutation-checked). Example: `examples/Inspector` (GPUI has no inspector UI of its own; Zed's `inspector_ui` crate
  isn't ported) with a panel that picks, shows source location/bounds and edits padding/width/background, and a frame
  profiler readout; `InspectorExampleTests`. Not ported: `derive_inspector_reflection` (method reflection of
  `Styled` for an editor UI), source navigation.
- ✅ **Frame profiler** (the frame part of GPUI's `profiler` feature; `Profiler/Profiler.cs`, `Window/Window.Profiler.cs`):
  `Window.Profiler` (`WindowProfiler`, on the dispatcher clock, so deterministic in tests) records each draw
  (`FrameTiming`: first invalidation and count coalesced, draw start/end, `DrawPhases` layout/prepaint/paint, refresh
  interval and frame signal when a platform reports them) and present (`PresentTiming`, animation intervals), view
  phases (`ViewTiming` above the 500 µs floor, self time excluding nested views), action handlers and input dispatches
  (input-to-present latency, events per frame, mid-draw input dropped); aggregates per refresh interval
  (`RefreshIntervalFrames`: on time/late against the budget, missed refreshes, work histograms, `Since`) in a
  three-significant-digit `DurationHistogram` (hdrhistogram's role), `Profiler.HistogramBucketCounts` with GPUI's
  bucket bounds; tracing (`SetTraceEnabled`, nested `TraceScope`) feeds `FrameTimingCollector`/`TraceCollector`.
  No allocation per frame unless tracing. Tests: `ProfilerTests` (ports of the `profiler.rs` frame tests plus a window
  integration test; mutation-checked). Not ported: per-thread task timings and `ProfilingCollector`, the foreground
  journal's power/sleep invalidation and serialization, the hang monitor, platform refresh-interval/frame-signal
  reporting (no backend reports them yet), `bench_metrics`. GPUI core has no debug overlay beyond the inspector
  highlight (`Style.Debug` outlines aside).
- ✅ Hot reload (Rust's `hot_reload.rs`, debug builds with `dx serve --hot-patch`: apply the patch between foreground
  updates, then `refresh_windows`). .NET applies code edits in the runtime (`dotnet watch`/IDE hot reload), so the
  port is the refresh half: `Gpui.HotReload` is the assembly's `MetadataUpdateHandler`; `UpdateApplication` posts a
  window refresh to every live app's foreground executor, so edited render code runs on the next frame and cached
  views render again with their state kept (`HotReloadTests`, port of `refresh_renders_cached_views_without_recreating_state`,
  mutation-checked). Not ported: the dx devserver websocket and jump tables (no equivalent needed). ✅ Tried under a real
  `dotnet watch` session (HelloWorld on X11 in Xvfb): editing the label applied in ~0.6 s and the open window showed
  the new text without restarting.
- ⬜ Complex-UI test bed: Zed's `ui` crate was considered but is GPL-3.0-or-later (removed from `.references` pending
  the owner's decision). Don't fetch or port it without that decision.
- 🟡 Gestures: ✅ `PinchEvent` (a `MouseEvent`), `Div.OnPinch`/`CapturePinch` (`PlatformSettingsTests`). ✅ Touch
  (`Input/Touch.cs`, `Input/Gestures.cs`, `Window/Window.Touch.cs`; Rust's `gestures.rs` and window touch dispatch):
  `TouchEvent`/`TouchId`, `TouchPhase.Cancelled`, `ScrollWheelEvent.Source` (`ScrollSource.Touch` for recognized pans);
  `TouchGestureRecognizer` turns touches into taps (synthesized left mouse down/up with multi-tap counts), pans (slop held
  back from the first step, axis locking, predicted positions without false reversals), flings (closed-form
  `ScrollPhysics.Ios` exponential decay or `ScrollPhysics.Android` OverScroller spline, frame-rate independent, caught by
  a new touch), long presses (`LongPressEvent`, offered after `GestureTuning.LongPressDuration` on the dispatcher clock,
  claimed with `PreventDefault`, `Window.CaptureLongPress`) and touch drags (`TouchDragEvent`, offered at touch start);
  `BackGestureEvent` with `Div.OnBackGesture` (innermost claims); `IPlatform.Gestures` supplies tuning;
  `Window.TouchPredictionEnabled`, `LastInputWasTouch`. Tests: `TouchGestureRecognizerTests` (ports of the recognizer
  tests), `WindowTouchTests` (taps click, back-gesture claims, long-press timer, a fling scrolling a container),
  mutation-checked. Not ported: `OngoingScroll` axis filtering of scroll containers. Other touches are ignored while one
  is tracked, as in Rust, unless the port-only `Window.TouchPinchEnabled` turns them into pinches (see "Port-only
  extensions"). ✅ Upstream #1258 (past the reference revision): `Div.OnPinch` checks hover ignoring the last input, so a
  pinch after a key press isn't dropped (`PinchListenerTests`, Rust's
  `on_pinch_fires_after_keyboard_input_and_respects_occlusion`).
- ✅ Mobile window and app services (`Platform/Platform.Mobile.cs`, `Window/Window.Mobile.cs`, `App/App.Lifecycle.cs`):
  `AppLifecyclePhase` + `App.OnAppLifecycle`/`OnMemoryWarning` (`IPlatform.OnAppLifecycle`/`OnMemoryWarning`);
  `PlatformWindowCallbacks.InsetsChanged`/`VisualViewportChanged` (the window redraws), `Window.VisualViewportBounds`,
  `FullyVisibleBounds`; `Window.RequestVirtualKeyboard`/`DismissVirtualKeyboard`; `TextInputConfiguration`
  (`Autocapitalize`, `TextInputAction`) forwarded after each frame when it changes, `TextInputStateChange` FocusGained/
  FocusLost after each frame and `Window.NotifyTextInputChanged`/`NotifyTextSelectionChanged`; input handler members
  (default interface methods): `SetSelectedTextRange`, `SelectionBoundsForRange`, `TextLengthUtf16`, `AcceptsTextInput`,
  `TextInputEditableRange`, `TextInputConfiguration`, and `IPlatformInputHandler.FocusId`/`QueryAcceptsFocusedTextInput`.
  The test platform records and simulates all of it (`MobilePlatformTests`, mutation-checked). Not ported: Android's back
  handler (`set_back_handler`/`set_back_enabled`), `prepare_frame`.
- ✅ Platform settings and shell hooks (`App.PlatformSettings.cs`): `App.OnKeyboardLayoutChange` (`IPlatform.OnKeyboardLayoutChange`),
  `TextScaleFactor`/`OnTextScaleFactorChange`, `ButtonLayout`/`OnButtonLayoutChange` (`WindowButtonLayout.TryParse`, GNOME
  syntax, ported tests), `RevealPath`/`OpenWithSystem`, `Window.SetInputRegion`/`PlaySystemBell`, `ClipboardItem.Image`.
  Backends: see Platforms (Linux); ⬜ Windows/macOS.
- ✅ Default palette (`Colors`, `GlobalColors`, `cx.DefaultColors()`). ✅ `ColorSpace`: GPUI's only use is the gradient
  interpolation space (`ColorSpace::Srgb/Oklab`, `Background.color_space(...)`), already ported in `Colors.cs`;
  there's no wider color-space notion in GPUI core to port.
- ⬜ `SharedString`/`SharedUri` decision: currently plain `string`.
- 🟡 `AppContext` name collides with `System.AppContext` (use `System.AppContext` explicitly in apps); consider renaming.

## Layout (`src/Gpui.Layout`)
- ✅ **Port of Taffy 0.16.1** (GPUI's `Cargo.lock` pins `taffy = "=0.16.1"` with the `flexbox`, `grid`, `block_layout`
  and `taffy_tree` features): flexbox, block (deferred child layouts, margin collapsing, `align-content`/`justify-self`
  of block children), grid, leaf, out-of-flow positioning (`compute/oof.rs`: candidates collected by each algorithm
  and laid out by the containing block's positioning pass, inset-modified containing blocks, static positions,
  default overflow alignment), root layout (margins, relative insets, an absolutely positioned root in a definite
  viewport), hidden layout, cumulative rounding (disabled by GPUI) and the 0.16 node cache (exact keys incl.
  `known_dimensions_are_definite`, x-axis-only parent size for measurements, cache mode, second-chance eviction).
  `GPUI_BENCH_CHECK=1` digests of every node of both layout benchmarks are bit-identical to the Rust side.
  Fixtures: `tests/Gpui.Layout.Tests/Fixtures/gen_tests.py` translates 0.16.1's XML fixtures (`tests/xml`,
  border-box LTR variants; 1449 pass). Mutation-checked: the 0.9.2 algorithms failed 171 of them.
  Port notes (all unreachable from GPUI's style, and their fixtures skipped and listed by the generator):
  - n/a: `direction: rtl`, floats (`float_layout` is off in GPUI), `contain`, `display: flow-root`, `text-align`,
    sizing keywords (`stretch`/`fit-content`/`min-content`/`max-content` sizes and flex bases, `flex-basis: content`),
    `safe`/`unsafe`, `self-start`/`self-end`, `flex-wrap: balance`/`flex-line-count` (`flexbox_balance` is off),
    `calc()`, content sizes/scrollable overflow (`content_size` is off; GPUI computes its own scroll extents),
    detailed grid info, named grid lines and `grid-template-areas`, tables, replaced elements, `position: static`
    and `fixed` (GPUI's `Position` is relative or absolute), content-box sizing fixtures (the code supports it).
  - Every GPUI node is positioned, so every node is the containing block of its absolutely positioned children and
    claims them: candidates live on a per-tree stack instead of in `LayoutOutput` and never surface to ancestors,
    hoisted-children lists are not kept (rounding visits children in order), and a grid resolves its absolutely
    positioned children's grid areas when it collects them (Taffy does it from `DetailedGridInfo` in the pass).
  - Deliberate deviation: `MarkDirty` walks on through nodes whose last layout was hidden. Taffy stops at the empty
    caches a hidden layout leaves, so a subtree changed under a `display: none` ancestor keeps stale layouts (found by
    `IncrementalLayoutTests`; 2000 seeds pass with the walk). ⬜ Report upstream.
  - Deliberate deviation (keep it, don't "fix" it back to Rust): when sizing a node (`ComputeSize`) lays out
    descendants for real (a baseline-aligned flex row performs its items' layouts to find their baselines, a block
    performs its children), the node's final-layout cache entry is dropped. Taffy 0.16.1 (so Rust GPUI) keeps it, and
    the parent's final layout then hits that entry while the subtree still holds the probe's layouts: in a 150 px tall
    baseline row holding a column holding a baseline row, a measured leaf ends at its min-content layout (30×54) inside
    a 100×18 holder; text wraps ("Ask" / "anything...", found by Tesserae with `TextMinContent.Css`). Repro and tests:
    `LayoutTreeTests.MeasuredLeafKeepsTheSizeOfItsFinalLayout`, `TextMinContentTests.TextInNestedBaselineRowsKeepsItsFinalWidth`
    (both fail with Taffy's behavior). Fixtures, incremental fuzz and `GPUI_BENCH_CHECK=1` digests unchanged; layout
    benchmarks unchanged within noise. ⬜ Report upstream.
- ✅ **CSS Grid** details: explicit/implicit tracks, interval-based cell occupancy (0.16's `CellOccupancyMatrix`,
  reused per tree), auto-placement with cursors and collision jumps, 10,000-track limit, track sizing with
  fit-content limits, flex-factor-scaled contributions of items crossing flexible tracks, grid-area-size caches,
  re-runs when intrinsic contributions change; zero steady-state allocations (pooled arrays). GPUI's
  `GridCols`/`GridRows`(`MinContent`/`MaxContent`) map to `repeat(N, minmax(...))` (track lists cached per template),
  `ColSpan`/`ColStart`/`RowSpan`/... to `grid-row`/`grid-column`. GPUI doesn't map justify-items/justify-self (the
  layout engine supports them).
- ✅ Cross-frame layout reuse (GPUI's `taffy.rs` `LayoutCache`). Core half: `LayoutEngine` keeps nodes across
  frames keyed by layout scope (element id path hash mixed with the cached-view nesting depth, Rust's `mix_depth`) +
  request order (`AcquireNode`), compares the layout fields of `Style` (+ rem, scale) before converting, sets
  children only when they differ, detaches a root from a stale parent before computing, frees nodes no element
  requested (free list reused next frame, then removed) and clears everything when the scale factor changes.
  Cached views record the scopes they requested and keep them alive while they replay (`KeepScopes`, the port's
  counterpart of Rust's per-record `layout_scopes`/`clear_dropping`). Keyed measures: `IKeyedMeasurable`
  (`request_keyed_measure`); `TextElement` takes over last frame's final lines when its text, style, highlights,
  rem size, scale and `TextSystem.FontGeneration` are unchanged, so unchanged text is neither measured nor laid out.
  Tests: `LayoutReuseTests` (40 random view trees with cached child views × 30 mutated frames, every box's bounds
  and every glyph sprite compared with a window that clears its layout cache each frame; measure counts; eviction;
  cached views keeping their nodes). Layout-tree half:
 `LayoutTree` keeps nodes across
  layouts like `TaffyTree` (`SetChildren`/`RemoveChild` with Taffy's detach-from-old-parent semantics and child-range
  reallocation with compaction, `Remove` with a free list, `ReplaceMeasure` for keyed measures that keep their cached
  sizes). A kept tree lays out exactly like a fresh one (`IncrementalLayoutTests`: 300 random trees × 40 steps of
  style/measure/children/move/add/remove mutations and available-space changes, compared node by node with a fresh
  tree; 2000 seeds pass) with Taffy 0.16's cache and deferred block layouts, plus the hidden-layout walk above.
- ✅ Device-pixel layout like GPUI's `taffy.rs`: authored lengths are rounded to whole device pixels before layout
  (borders keep ≥ 1 dp), the tree is computed in device pixels, measured leaves get whole device pixels
  (`logical_measurement_limit`/`snap_measured_size_to_device_pixels`), and element bounds are the absolute edges
  rounded half toward zero (`Window.LayoutBounds`, `LayoutPadding` = `snapped_padding`, element offsets via
  `PixelSnapPoint`). Quad/shadow/border snapping rounds half toward zero too (it rounded half to even).

## Text (`HarfBuzz.Net` package, `src/Gpui.Text`)
- Shaping/parsing/rasterization moved to the HarfBuzz.Net repository (curiosity-ai/harfbuzz), a full C# port of
  HarfBuzz, complete; consumed from nuget.org (26.12.9695, the first published version). Its own TODO.md tracks shaping work.
- ✅ HarfBuzz.Net 0.1.0-preview.2: the full managed HarfBuzz shaping pipeline (all OpenType complex
  shapers: Arabic, Hebrew, Indic, Khmer, Myanmar, USE, Thai, Hangul; 95.6% of HarfBuzz's in-house
  shaping tests, 100% of AOTS; differential tests against native HarfBuzz), TrueType/CFF outlines,
  font collections and CSS matching, SIMD coverage rasterizer.
- ✅ HarfBuzz.Net 0.1.0-preview.5: glyph rasterization 1.3× faster with bit-identical masks (its
  `RasterizerGoldenTests`): segments reach the coverage accumulator without interface dispatch, native
  float conversions where values are in range, a single-row fast path, curve points four at a time.
- ✅ Bidi and script itemization per line (`TextItemizer`: UAX #9 + UAX #24), runs shaped in their
  direction and laid out in visual order, per-cluster font fallback in both directions,
  direction-aware `XForIndex`/`ClosestIndexForX` (`ShapedRun.Direction`); tests in
  `tests/Gpui.Tests/BidiTextTests.cs` (Hebrew/Arabic/Devanagari via Noto fonts when installed).
- ✅ HarfBuzz.Net 0.1.0-preview.3. Wrapping of mixed-direction lines: `TextSystem.ComputeWraps`
  chooses wraps in logical order from each cluster's advance, and `WrappedLine.Rows` re-orders every
  visual row on its own (UAX #9 L1 for trailing whitespace, L2 over per-run embedding levels, now
  kept in `ShapedRun.BidiLevel`); rows are `LineLayout`s covering `[Start, Length)` of the paragraph.
  Painting, decorations (per visual span of a decoration run, so backgrounds and underlines of
  right-to-left text and glyph colors in right-to-left runs are right), `WrappedLine.PositionForIndex`
  (with `WrapAffinity`) and `ClosestIndexForPosition` (with alignment) use the rows. Tests:
  `tests/Gpui.Tests/WrappedBidiTextTests.cs`. Rust GPUI has no paragraph-direction option (it wraps at
  visual positions, "a workaround for the lack of complete UAX #9 support"), so the paragraph
  direction stays first-strong (`LineLayout.ParagraphDirection`) and alignment stays left/center/right.
  **Decision (project owner): keep logical-order wrapping.** Rust's `wrap_plan` wraps the visual-order glyph
  stream, so its wrapped right-to-left paragraphs read bottom to top (asserted upstream in
  `test_wrap_right_to_left_text`); the port deliberately follows UAX #9 §3.4 instead. This is the one intended
  difference behind most of text_scripts' share in `OriginalParityTests` (0.52 of 0.57%). Don't "fix" it to match.
- ✅ Wrapping at UAX #14 line break opportunities, as Rust (`wrap_plan` takes ICU's `LineSegmenter` breaks that
  start a cluster; the port wrapped at white space only): after hyphens (HY, BA: `-`, U+2010, soft hyphens), between
  ideographs, never before closing punctuation or after a no-break space, none between a hyphen and a digit
  (`5-10`, LB25). `ComputeWraps` walks `Gpui.Text.LineBreaks` (the `unicode-linebreak` pair table, moved from
  `Gpui.Text` to core, which `Gpui.Text` now sees through `InternalsVisibleTo`) without allocating. Kept from the port:
  white space (not no-break spaces) hangs past the edge instead of starting rows; logical-order wrapping. Soft hyphens
  stay invisible when broken, as in Rust (port-only `SoftHyphens.ShownAtBreaks` draws them) (`LineBreakingTests`, Rust's `test_wrap_line_break_opportunities` cases).
- ✅ Font fallback as in Rust's text systems: a font's `Fallbacks` families are tried in order before the
  collection-wide fallback (they were ignored), and fallback faces don't change the line's ascent/descent.
  The chain is remembered per primary face (the last chain requested for a face wins). Tests: `TextRenderingTests`.
- ✅ Pre/post context across font runs and fallback runs (`TextShaper.Shape(text, offset, length, …)`,
  `hb_buffer_add_utf16`'s context): Arabic joining survives a font change inside a word.
- ✅ Color glyphs: COLRv0/v1 + CPAL, sbix and CBDT painted by HarfBuzz.Net (`Font.PaintGlyph`,
  differential-tested against native HarfBuzz) and rasterized to premultiplied BGRA by its
  `ColorGlyphRasterizer` (PNG bitmaps decoded with `Gpui.Imaging`); `OpenTypeTextSystem` marks color
  glyphs `IsEmoji`, so they paint as polychrome sprites (software and Vulkan renderers). Emoji
  presentation (Emoji_Presentation ranges or VS16) falls back to a color "… Emoji" family first, fallback
  runs stop where the fallback face stops covering, and grapheme clusters (ZWJ sequences, flags) are
  reshaped whole. Noto Color Emoji renders in color. Layers in the text color use black (atlas tiles
  are shared by every color).
- ✅ Variable font instances: `FontId(Font)` maps weight to the wght axis of a matched variable face
  (`FontFace.WithVariations`, cached per weight): shaping, advances, glyf outlines (gvar, ported in HarfBuzz.Net),
  raster bounds and hinting follow the instance. As in Rust (`coords_of` passes wght only), italic/oblique requests
  set neither ital nor slnt (`ItalicRequestsDoNotSetTheSlantAxisLikeGpui`), and wdth is not set. Hinted CFF2
  instances are varied (blend) like swash's.
- ✅ Text: a glyph the font has in a cluster with a missing one (a base before its missing mark) goes to the
  fallback with it, as cosmic-text replaces whole clusters, and the fallback is looked up for the first character
  the font lacks (the mark), not the base (`AMissingMarkTakesItsCoveredBaseToTheFallbackFace`; before, the base
  was drawn twice, from both faces).
- ✅ Text: fallback runs split per cluster in both directions, as cosmic-text's per-cluster fallback: a right-to-left
  run keeps the logical suffix (its visually first clusters) its fallback covers and the rest is visited next, and in
  either direction a character that an earlier fallback in the chain maps ends the run
  (`RightToLeftFallbackRunsSplitWhereTheFallbackStopsCovering`: alef/bet stay in Noto Sans Hebrew around a DejaVu
  smiley; before, the smiley drew as .notdef; mutation-checked). n/a on Linux: color glyph extents (COLR) in line
  metrics (`CosmicTextSystem` takes ascent/descent from the font metrics only, as the port does).
  n/a: SVG color glyphs (swash, GPUI's Linux rasterizer, draws none either).
- ✅ Subpixel (LCD) text, as GPUI's Linux path: `IPlatformWindow.IsSubpixelRenderingSupported` (+ an opaque background,
  read once per frame: Rust's `can_use_subpixel_rendering`), `App.TextRenderingMode` / the text system's
  `RecommendedRenderingMode` per font and size (`prepare_glyph_run`), `SubpixelSprite`s in `AtlasTextureKind.Subpixel`
  tiles. `OpenTypeTextSystem` rasterizes B/G/R coverage like swash's `Format::subpixel_bgra()` over zeno (the outline
  three times, shifted +0.3/0/−0.3 px, in the grayscale glyph's bounds; alpha byte 0) and follows
  `SetSystemRenderingMode` (default subpixel, as `CosmicTextSystem`). Both renderers blend per channel as
  `fs_subpixel_sprite` (per-channel contrast/gamma with subpixel enhanced contrast 0.5, `dst.c = color.c·a.c +
  dst.c·(1−a.c)`, alpha untouched), with a BGR panel swapping red and blue (X11 `Xft.rgba`, Wayland the display's
  `wl_output.subpixel`). Vulkan: a dual-source-blended pipeline when the device has `dualSrcBlend` (lavapipe has it;
  without it windows draw grayscale, as Rust). The Linux windows support it with the software renderer too (Rust has
  no software renderer; its GPU windows do). The desktop's GNOME `font-antialiasing`/`font-rgba-order` come from the
  portal (see D-Bus). A mode change refreshes every view (cached ones would replay old glyphs; Rust only redraws).
  Tests: `SubpixelTextTests` (window choice, cached views, masks vs. shifted rasterizations, software blending),
  Vulkan `SubpixelGlyphsBlendPerChannelLikeSoftware` (RGB/BGR, pixel-exact vs. software), `X11PortalTests.Text
  FollowsTheDesktopsAntialiasing` (Xvfb: grayscale ↔ subpixel with color fringes read back), Wayland
  `TextIsDrawnWithSubpixelAntialiasing`, portal parsing ported from Rust; mutation-checked.
- ✅ Hinting (HarfBuzz.Net 0.1.0-preview.6-hinting, `GlyphHinting.Smooth`): glyphs and raster bounds are hinted as
  GPUI's swash `hint(true)` does (skrifa's TrueType interpreter in v40 backward-compatibility mode and its CFF
  hinter), at font size × scale factor, with the subpixel offset applied after hinting. Outlines are point-for-point
  equal to swash's for every glyph of the bundled fonts (HarfBuzz.Net's oracle tests). `OriginalParityTests`: 21 of
  30 scenes now differ from the original in under 0.01% of pixels (sum of shares 13.2% → 2.6%); what remains is layout
  and shaping (RTL wrap positions, baseline alignment, no feature toggling, color-glyph placement), state styling,
  and the unhinted test/tofu fonts.
- ✅ Font features, face fallback and text baselines (found through `OriginalParityTests`' text_shaping and
  text_baselines scenes):
  - `Font.Features` reach shaping: a FontId is a face plus its features (Rust's LoadedFont), user fallback families
    shape with the font's features and collection fallbacks with none, as `load_family(fallback, features)` does.
    `FontFeatureAndFaceFallbackTests.DisablingCaltKeepsLilexArrowsApart`.
  - Fallback families are searched face by face (matching style first, then nearest weight, Rust's
    `fallback_chain_for_face`): GpuiTestFallback's Bold face lends "x" to a regular-weight request.
  - Text reports its first line's baseline to layout (`IMeasurable.FirstBaseline`, Rust's
    `LeafMeasurement::first_baseline`, rounded to a device pixel; the tree adds top padding and border), so
    `ItemsBaseline` aligns text of different sizes (`BaselineAlignmentTests`).
  - Parity: text_baselines 0.29% → 0.00%, text_shaping 0.72% → 0.07% (color glyph edges remain).
- ✅ Autohinting (HarfBuzz.Net 0.1.0-preview.8): TrueType fonts without instructions (the tofu font, the
  test fonts, many Noto fonts) are hinted by a port of skrifa's automatic hinter, as swash's `Engine::AutoFallback`
  does; `OpenTypeTextSystem` needs no change (`GlyphHinting.Smooth` picks the engine). Outlines are point-for-point
  equal to swash's (HarfBuzz.Net's oracle tests and sweeps). `OriginalParityTests`: text_scripts 0.64% → 0.57% (the
  tofu boxes now match); text_shaping stays at 0.72%: its differences are not hinting (the ligatures-off row, color
  glyph placement, and the port draws a real "x" where the original shows GpuiTestFallback-Bold's bar glyph); the
  CJK rows of text_scripts sit a pixel lower than the original's.
- ✅ Hinting leftovers (HarfBuzz.Net 0.1.0-preview.9): CFF implied `seac`, CFF2 (blend/vsindex), and
  variation instances (gvar/cvar deltas, HVAR phantom rounding, autohinted instances too) at the coordinates swash
  computes from the instance's design values, all point-for-point equal to swash's. Emoji (COLRv0) go through
  `ColorGlyphRasterizer`'s hinted overloads, drawn as swash's `Source::ColorOutline` with `hint(true)`: hinted layers,
  swash's image placement and 8-bit blit, and text-color layers in swash's default foreground (gray 128, which GPUI
  never overrides). `OriginalParityTests` unchanged (no scene's count of pixels differing by > 32 moved; the
  bundled fonts are static, and GpuiTestColor's red square was already placed alike); text_shaping references
  move by ≤ 4 levels. Left: COLRv1-only glyphs are painted in color here, while swash falls back to a black mask.
- ✅ Parity with the original's renders (`OriginalParityTests`), causes found by diffing each scene against Rust:
  - Words are shaped apart at UAX #14 break opportunities, as cosmic-text's `ShapeSpan::build` does (each word, and
    each whitespace character before a break, is its own HarfBuzz buffer, so nothing kerns across them; a break
    between two ASCII punctuation characters that ligate when shaped alone is skipped). `LineBreaks` is a port of the
    `unicode-linebreak` crate cosmic-text uses (tables from `scripts/generate-linebreak-tables.py`). Tests:
    `LineBreakTests`, `TextRenderingTests.WordsAreShapedApartAtLineBreakOpportunities`/`PunctuationPairsThatLigateAreNotSplit`.
    text_wrap 0.07% → 0.00% (the ellipsis no longer kerns with the next letter), sprites 0.01% → 0.00%.
  - Group hover: an element's paint style is computed before a hidden element is skipped (a group hover can show an
    invisible child), and an identified group styling itself falls back to the group hover its mouse listener
    recorded in element state (GPUI's `ElementHoverState.group`). `InteractionTests`. states.hover/active 0.42% → 0.00%.
  - A clipping div's content mask leaves out a visible border (`Style.OverflowMask`, GPUI's `overflow_mask`, one
    visible axis included). `OverflowMaskTests`. content_masks 0.02% → 0.00%.
  - An underline or strikethrough continues across decoration runs with the same style and is snapped once, as
    `paint_line` does (one without a color restarts at every run, as in Rust). text_decorations 0.01% → 0.00%.
  - Left, not ported on purpose: text_scripts (0.52% of 0.57%) is Rust wrapping right-to-left paragraphs at visual
    positions; upstream's `test_wrap_right_to_left_text` asserts it and its comment calls it a workaround for
    incomplete UAX #9, but it puts a paragraph's last words on its first row (the original's Arabic card reads
    bottom row first), against UAX #9 §3.4 (break in logical order, then reorder each line). text_shaping (0.07%) is
    Rust drawing swash's premultiplied color glyphs through `fs_poly_sprite`, which multiplies by alpha again: edge
    pixels come out darker than both the glyph and the backdrop (212,54,54 between 253,2,2 and white); simulating
    that on the port's render leaves 0 differing pixels.
  - Left: Devanagari stems in text_scripts (0.04%) differ because the Rust originals were rendered with a different
    font, not because of hinting. Rust's `CosmicTextSystem::new` loads system fonts, and its fallback picked Debian's
    `/usr/share/fonts/truetype/noto` copies of Noto Sans Devanagari/Arabic/Hebrew (older versions, other outlines and
    advances) over the bundled ones. With those files swapped into the port's run, the scene drops to the 0.52% of the
    deliberate right-to-left wrapping difference. HarfBuzz.Net's hinting of the bundled font matches swash on all 845
    glyphs (its `tt-devanagari` fixture). ⬜ Optionally regenerate the originals with
    `CosmicTextSystem::new_without_system_fonts` (needs a scratch copy of the Rust renderer, not an edit to `.references`).
    paths (0.03%): single edge pixels ≤ 60 levels apart, wgpu's ray-weighted coverage vs exact area coverage.
    gradients (0.001%): pixel centers exactly on a diagonal hard stop.
  - ✅ Group-hover divs get a hitbox, as Rust's `should_insert_hitbox` does. The earlier attempt rendered the cached
    child of `CachedChildFollowsAnOuterGroupItDoesNotRender` once more because the port redraws the views owning
    hitboxes whose hover changed (`MarkHoverChangedViews`, which Rust doesn't have: there only listeners notify). The
    original, instrumented and run with cargo, renders that child 1× before the group appears and 2× after, as the
    port's test asserts; the hitbox is now inserted without an owner to redraw (`HitboxHoverRedraw.None`: its own
    hover changes nothing it paints). `CachedGroupTests.AGroupHoverDivGetsAHitboxWhoseHoverRendersNothing`
    (mutation-checked).
- 🧪 Native text systems: DirectWrite (Windows) and CoreText (macOS) behind `IPlatformTextSystem`, as Rust does. They
  are the defaults on their OS (as in Rust) but untested there; `GPUI_TEXT_SYSTEM=harfbuzz` forces HarfBuzz.Net, and a
  native system that fails to start falls back to it (`Application.CreateTextSystem`). Linux stays HarfBuzz.Net only.
  They live in the platform projects, as Rust's live in `gpui_platform_windows` and `gpui_platform_apple`, so neither
  depends on HarfBuzz.Net: `src/Gpui.Platform.Windows/DirectWrite`, `src/Gpui.Platform.Apple/CoreText` (macOS and iOS). Shared, in core:
  `FontFaceInfo` (Rust's `font_face_info.rs`: which glyphs the rasterizer draws in color, from COLR/CPAL, sbix,
  CBDT/CBLC) and `NativeTextSupport` (paragraph direction, line separators, by-value font keys). Checklists: "Next
  session on Windows" and "Next session on macOS". Tested on Linux: the pure logic (`DirectWriteLayoutTests`,
  `CoreTextLayoutTests`, `FontFaceInfoTests`, `NativeTextSupportTests`, `TextSystemSelectionTests`), with native runs
  recorded from HarfBuzz.Net's layouts of the same lines (Hebrew, Arabic, mixed) fed through each mapping, which must give
  HarfBuzz.Net's layout back. Port differences: GPUI for .NET's `TextSystem` turns tabs into spaces before the platform
  lays a line out, so neither handles tabs (Rust sets DirectWrite's incremental tab stop and a CoreText tab paragraph
  style); runs carry direction and bidi level (CoreText's from the run status and the paragraph direction); color tiles
  are premultiplied BGRA as the port's atlases want (Rust unpremultiplies); CoreText's extra subpixel column is part of
  the raster bounds; DirectWrite keeps a run's requested `FontId` when DirectWrite drew with its face (Rust maps the
  face back through a cache, which can pick another `FontId` sharing the face); WOFF/WOFF2 fonts are not decoded for
  the native systems; `glyph_dilation_for_color` (macOS font smoothing) has no seam in the port's interface, so
  `RenderGlyphParams.Dilation` stays 0 unless set; no missing-glyph sink (the port has none).

## Renderers
- ✅ Software: quads (SDF corners, solid/dashed borders, gradients, patterns), blurred shadows (Levien's approximation),
  underlines (straight/wavy), monochrome/polychrome sprites, paths (signed-area accumulation), SIMD row blending, PNG output.
- ✅ Software: monochrome sprites scale (box filter) when the tile size differs from the bounds (2× SVG masks).
- ✅ Software: monochrome sprite transformations (inverse-mapped pixel centers, bilinear tile sampling, like the Vulkan shader).
- ✅ Software + Vulkan: monochrome sprite coverage gets GPUI's contrast and gamma correction
  (`apply_contrast_and_gamma_correction`, Windows Terminal's DirectWrite ratios for gamma 1.8, grayscale enhanced
  contrast 1; a per-color 256-entry table in the software renderer). The `GPUI_FONTS_GAMMA`/`..._ENHANCED_CONTRAST`
  overrides aren't read.
- ✅ Software + Vulkan: polychrome sprites (images) sample bilinearly at pixel centers, clamped to the tile's outer texel
  centers, like the original's linear atlas sampler (`fs_poly_sprite`); they sampled nearest-neighbor. No mipmaps, as in Rust.
- ✅ Software: the frame is drawn in horizontal bands (`BandHeight`, default 32 rows; primitives counting-sorted into
  the bands they touch, paint order kept). With a `BackgroundExecutor` (`new SoftwareRenderer(atlas, executor)`), bands are
  shared between the caller and up to `MaxParallelism − 1` workers dispatched on it; the caller claims bands too and
  only spins for bands a worker already started, so it never waits on queued work (the `TestDispatcher` case). Frames
  are byte-identical for any band height and thread count (`SoftwareRendererBandTests`): path edges are evaluated at
  absolute rows instead of stepping x from the buffer's top. Paths with ≥ 64 edges spanning several bands have their
  edges binned per band. Coverage rows (glyphs, solid paths under a row-covering mask) blend with SIMD, bit-identical
  to the scalar loop. ⬜ The platform windows (`X11Window`, `WaylandWindow`, `Win32Window`, `MacWindow`, headless)
  still construct `new SoftwareRenderer()` without the app's background executor, so they draw single-threaded.
- ➖ Software/Vulkan polychrome sprite transformations: GPUI's `PolychromeSprite` has no transformation (only
  monochrome sprites do), so there is nothing to port.
- ✅ Software + Vulkan atlases: `IPlatformAtlas.UpdateTile(key, region, pixels, stride)` rewrites part of a cached
  tile in place (only that region is copied/uploaded; `BytesUploaded` counts it); `Remove` (Rust's `drop_image` path)
  frees the slot to a free list that later tiles of a fitting size reuse (cleared, padding included, so edge sampling
  stays transparent), as etagere reuses freed space in Rust. Win32/macOS windows use the same `SoftwareAtlas`
  (platform-independent code, not run there).
- ✅ Subpixel (LCD) sprites in both renderers (see Text: dual-source blending on Vulkan, per-channel blending in software).
- 🟡 **Vulkan** (`src/Gpui.Renderer.Vulkan`): hand-written P/Invoke over libvulkan (function pointers via
  `vkGetInstanceProcAddr`/`vkGetDeviceProcAddr`), device selection (discrete > integrated > virtual > CPU;
  `GPUI_VULKAN_DEVICE` picks by name), `GPUI_VULKAN_VALIDATION=1` turns on the Khronos layer + debug messenger.
  - ✅ All primitive kinds, one pipeline each, premultiplied-alpha blending, content masks as pixel-rect geometry +
    fractional mask coverage in the shader. Shaders (`Shaders/*.vert|frag`, GLSL) port the software renderer's math
    (itself a port of the WGSL); SPIR-V is committed in `Shaders/Spirv.g.cs`, regenerate with `Shaders/compile.sh`
    (needs `glslang-tools`).
  - ✅ Paths: exact area coverage per pixel in the fragment shader (same result as the software accumulation),
    nonzero + even-odd, solid and gradient fills. No intermediate texture (an MSAA atlas like wgpu's would quantize
    coverage and break parity with the software renderer).
  - ✅ GPU atlas (`VulkanAtlas`: R8 mono/subpixel, BGRA8 poly, staged uploads flushed at frame start, new textures
    cleared). Texture ids are never reused, so sprites referring to evicted textures (`Clear`, device loss) are
    skipped instead of sampling the wrong pixels.
  - ✅ `UpdateTile`: a sub-rect `vkCmdCopyBufferToImage` into the tile's existing slot, the rows copied into a reused
    staging array (no allocation in steady state, tested), ordered after earlier frames' reads by the upload barrier.
  - ✅ Per-frame persistently mapped, growable instance buffers (2 frames in flight); zero managed allocations per
    frame in steady state (tested).
  - ✅ Headless offscreen target with readback into a `Framebuffer` (`VulkanRenderer`). Pixel parity with the software
    renderer is tested on lavapipe: every scene in `tests/Gpui.Renderer.Vulkan.Tests` currently matches **exactly**
    (max channel delta 0–1, tolerance ±3).
  - ✅ Presentation: `VulkanSurfacePresenter` (VK_KHR_xlib_surface, VK_KHR_wayland_surface; FIFO; swapchain
    recreation on resize / out-of-date). X11 windows use it with `GPUI_RENDERER=vulkan`
    (`X11/X11VulkanPresenter.cs`), falling back to software if init fails or no device can be recreated after a loss. Smoke-tested under
    Xvfb + lavapipe (pixels read back with XGetImage, resize recreates the swapchain).
  - ✅ Path edges are binned into row bands on the CPU (`PathBinning`: counting sort into a band table, binding 7);
    each pixel sums only the edges crossing its row. A band per row unless that would copy more than
    max(65,536, 8 × edges) edges, then taller power-of-two bands (≤ 64 rows). `port_only/vulkan_render_paths_1280x800`
    (2,000-point area chart + 300 icons) went from 477 ms to 25 ms on lavapipe. ⬜ Column tiles with a per-tile
    backdrop winding (as the WGSL path tiles) would make interior pixels O(1).
  - ✅ Device-loss recovery in place (as wgpu's `recover`): `VulkanSurfacePresenter.Draw` catches VK_ERROR_DEVICE_LOST,
    releases everything made on the lost device, adopts a replacement (`VulkanDevice.Replace`: the shared device is
    recreated once for every window; a private one is recreated with the same options), recreates the surface on its
    instance and a new, empty atlas, and returns `PresentOutcome.DeviceRecovered`; X11/Wayland windows then request a
    frame (they fall back to software only if no device can be created). Atlas texture ids are unique process-wide,
    so scenes painted for the old atlas skip their sprites. Tested with a simulated loss under Xvfb
    (`ALostDeviceIsRecreatedInPlace`); a real GPU reset is untested. The lost shared device is not destroyed (other
    windows may still hold resources on it). ✅ Cached views no longer replay pre-loss paint output: X11/Wayland
    windows ask for the next frame with `RequestFrameOptions.ForceRender` (Rust's `force_render`) after a recovery or a
    fall back to software, and the window refreshes, so every view renders again with the new atlas
    (`CachedViewTests.AForcedFrameRendersCachedViewsAgain`, mutation-checked).
  - ✅ Wayland windows use it with `GPUI_RENDERER=vulkan` (`Wayland/WaylandVulkanPresenter.cs`; frame callback requested
    before the present so pacing still works), tested on headless Weston + lavapipe with screenshots. ⬜ Win32/Metal surfaces.
  - ✅ Opaque pass / depth-based overdraw reduction (wgpu's `opaque_quads` pipeline + Depth32 buffer with per-quad
    depths; `ScenePipelines`, `opaque_quad.vert`): every primitive's depth grows with paint order (quad `i` at
    `(i + 1)·2⁻ⁿ`, exact; other batches at the next quad's depth), tested GREATER. The opaque pass first writes the
    *fully covered* pixels of opaque rectangles (solid, alpha 1, no corners/border; pixel squares inside bounds and
    mask, so the output equals the quad shader's) front to back without blending; what they cover is rejected before
    shading, the quad's own interior included, so the quad pass shades only edge strips (this replaces Rust's
    `insert_quad` interior/strip split). Batches with no opaque rectangle painted after them use pipelines without a
    depth test, and frames without opaque rectangles use a compatible render pass that doesn't clear depth (lavapipe
    pays for every tested fragment). `port_only/vulkan_render_panels_1280x800` 9.0 → 6.1 ms, labels 2.42 → 2.46 ms,
    paths unchanged (benchmarks README). Tests: `PixelParityTests.OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem`
    (interleaved kinds, layers, fractional bounds and masks; mutation-checked),
    `TheOpaquePassTakesOnlyRectanglesThatCoverAWholePixel`. n/a Surfaces (video) primitive: macOS-only in Rust; its wgpu renderer skips them on Linux too.
  - ✅ Subpixel sprites: `subpixel_sprite.frag` (mono sprite vertex shader) with SRC1_COLOR/ONE_MINUS_SRC1_COLOR blending
    and an RGB write mask, BGRA8 subpixel atlas textures, `dualSrcBlend` enabled when present
    (`VulkanDevice.SupportsDualSourceBlending`), the BGR flag in the push constants.
  - ✅ sRGB swapchain formats (port of wgpu's `SurfaceFormats::choose`): 8-bit UNORM preferred, then any non-sRGB format;
    an sRGB-only surface is drawn through UNORM views with VK_KHR_swapchain_mutable_format (+ image_format_list), so
    sRGB-encoded shader output is not encoded twice (`SrgbOnlySurfacesDrawThroughAUnormView`, Xvfb + lavapipe).
    Without the extension a diagnostic is logged (colors too light), as in Rust.
  - ✅ Fixed: untransformed monochrome sprites whose tile size differs from their bounds (2× SVG masks) were drawn
    1:1 instead of scaled (`UntransformedSpritesWithLargerTilesScaleDown`, found by the visual tests).
  - ⬜ Not validated on a real GPU yet (only lavapipe in this container); try a discrete GPU + validation layer.
- 🧪 **Metal** (`src/Gpui.Renderer.Metal`, macOS and iOS; written in the Linux container, never run): a port of
  `gpui_renderer_metal` over the objc runtime (`Interop/Objc.cs`: typed `objc_msgSend` function pointers, selectors
  registered once, autorelease pools around each frame). The default renderer of macOS windows, as in Rust;
  `GPUI_RENDERER=software` keeps the CPU path, and so does a Mac without a Metal device.
  - 🧪 iOS (Rust's `target_os = "ios"` cfgs): the system default device (no `MTLCopyAllDevices`), shared storage for
    every CPU-written buffer and texture (`MetalDeviceSelection.UsesSharedStorage`; iOS has no managed storage),
    `MetalLayerRenderer.TryCreateForLayer` for the `CAMetalLayer` backing a `UIView`, no layer autoresizing mask.
  - Device selection as Rust's `create_device` (`MetalDeviceSelection`: built-in before removable, then low power;
    `MTLCreateSystemDefaultDevice` when `MTLCopyAllDevices` is empty); one shared device per process (`MetalDevice.Shared`),
    so pipelines compile once. `GpuSpecs`: device name, "Metal", the OS version (Rust's `gpu_specs`).
  - Shaders (`Shaders/shaders.metal`, embedded): Rust's `build.rs` precompiles a metallib with `xcrun metal` (needs
    Xcode, macOS only) unless the `runtime_shaders` feature is on; the port compiles the MSL source at run time
    (`newLibraryWithSource:options:error:`, Rust's `runtime_shaders`), with fast math off (`MTLMathModeSafe`, or
    `fastMathEnabled = NO` before macOS 15) for parity with the software renderer. ⬜ Optionally ship a metallib built
    on a Mac (`xcrun -sdk macosx metal -c shaders.metal -o shaders.air && xcrun -sdk macosx metallib shaders.air -o
    shaders.metallib`, loaded with `newLibraryWithData:error:`) to save the compile at startup.
  - The MSL follows Rust's structure (a vertex/fragment pair per kind, instanced 4-vertex strips indexed by
    `[[instance_id]]` from the draw's base instance, quads at `quad_depth`, the opaque-quads pass with a Depth32Float
    buffer cleared to 0 and tested GREATER, memoryless on Apple GPUs) but the per-pixel math of the port's Vulkan
    GLSL, because the port's scene has more than Rust's (per-side borders, stop tables, rigid transforms, tiling, sprite
    fills, exact-area paths over binned edges instead of Rust's path tiles). Premultiplied output, ONE /
    ONE_MINUS_SOURCE_ALPHA (Rust's straight-alpha shaders use SOURCE_ALPHA). Subpixel sprites: dual-source blending,
    RGB write mask (macOS windows report no subpixel support, as Rust, so only headless rendering uses it).
  - Renderer-neutral code is shared with the Vulkan renderer by linking its sources (`GpuStructs.cs`,
    `PathBinning.cs`, `ShelfPacker.cs`), and `SceneInstances` builds a frame's instance arrays and draw list (every
    scene: root, effect layer contents, masks) without Metal, so it's tested on Linux.
  - Atlas (`MetalAtlas`): R8 / BGRA8 textures written from the CPU (`replaceRegion:`; shared storage on Apple GPUs,
    managed elsewhere), as Rust; removed tiles' space waits until every frame begun before the removal has completed
    (Rust's `pending_deallocations`); `UpdateTile` writes in place; texture ids unique process-wide.
  - Instance buffers: Rust's `InstanceBufferPool` (2 MiB, doubling up to 256 MiB; shared + write-combined with unified
    memory, managed + `didModifyRange:` otherwise) and writer (arrays at 256-byte offsets). Deviation: Rust returns a
    frame's buffer in the command buffer's completion handler; the port polls command buffer status at the next frame
    (no Objective-C blocks) and waits for the oldest when three frames are in flight (`FramesInFlight`).
  - Targets: `MetalLayerRenderer` (CAMetalLayer: BGRA8Unorm, opaque unless the window is transparent, three drawables,
    display sync left on, `presentsWithTransaction` supported, layer opacity off while native views show, cleared to
    transparent/opaque black as Rust) and `MetalRenderer` (offscreen into a `Framebuffer`, Rust's headless renderer;
    `RenderToImage` for both, used by `MacWindow.RenderToImage`).
  - Port-only effects (CSS filter, backdrop-filter, mask-image), as the Vulkan renderer: layers drawn into an offscreen
    texture, filter passes (MSL ports of `filter_*.frag`) over three scratch textures, results texture composited as
    image sprites; a backdrop ends the pass and blits from the target (drawables become readable,
    `framebufferOnly = NO`, from the first frame with a backdrop).
  - ⬜ Not ported: `Surface` (CVPixelBuffer video; the port's scene has no surfaces), Rust's native-view hole punching
    (`native_views` pipeline: the port's scene records `NativeViews` but they aren't batches), the drawable acquired ahead
    on a render thread (`drawable_request.rs`), `displayLayer:`/live-resize `presentsWithTransaction` wiring in
    `MacWindow`, Display P3 (`use_display_p3`), bench GPU timings.
  - Tests that run anywhere (`tests/Gpui.Renderer.Metal.Tests`): MSL layouts written out by hand (`MetalLayoutTests`:
    `Globals`/`FilterPush` with float2/int2 aligned to 8, packed_float2 to 4; every instance struct whole float4s);
    `MslSyntaxTests` compiles the MSL with clang as C++17 against a stand-in `<metal_stdlib>` (MslShim/metal_stdlib:
    syntax, names, vector widths; not Metal's address-space rules) and checks clang's struct offsets against C#, slot
    defines and entry points (mutation-checked); `SceneInstancesTests`, instance buffer, frames-in-flight, atlas and
    device selection tests. On macOS the Vulkan parity scenes and `MetalVisualTests` render with Metal.
- ⬜ GPU: D3D11 (Windows) via COM; port the HLSL shaders from `.references`.
- 🧪 **Direct3D 11** (`src/Gpui.Renderer.D3D11`, port of `gpui_renderer_d3d11`; compiled on Linux, never run — see
  "Next session on Windows", item 11). The default renderer of `Win32Window`, as in Rust; `GPUI_RENDERER=software` keeps
  the software renderer, which is also the fallback when no device can be created or drawing fails.
  - 🧪 COM through vtable function pointers (`Interop/Com.cs`: unmanaged `delegate*` per slot, no runtime marshalling,
    AOT/trim safe, like the platform backends' `[LibraryImport]` calls); `ComVtableTests` checks every slot used against
    hand-counted header order by calling each wrapper on a fake object (runs on Linux).
  - 🧪 Devices (`D3D11Devices`, Rust's `DirectXDevices`): DXGI factory 2, the first adapter with feature level
    11.1/11.0/10.1 and structured buffers, BGRA support, `GPUI_D3D11_DEBUG=1` for the debug layer (Rust: debug builds).
    One `D3D11Session` per process (Rust's), shared by every window.
  - 🧪 Swap chain (`D3D11Renderer`): flip-sequential, 3 BGRA8 buffers; through DirectComposition (composition swap chain,
    premultiplied alpha, `IDCompositionDevice`/target/visual, the window created with `WS_EX_NOREDIRECTIONBITMAP`) unless
    `GPUI_DISABLE_DIRECT_COMPOSITION=1`/`true` (HWND swap chain, `DXGI_MWA_NO_ALT_ENTER`), as Rust. `ResizeBuffers` on size
    changes, D32 depth buffer discarded after each frame (`DiscardView`). `RenderToImage` reads the back buffer back.
  - 🧪 Device loss: `Present`/`Map` failures or `GetDeviceRemovedReason` make the renderer ask the session to replace its
    devices (once for every window; each renderer rebuilds on its next frame via the session's generation), rebuild its
    swap chain, composition objects, pipelines and an emptied atlas, and report `DeviceRecovered`; the window forces a
    full re-render (`RequestFrameOptions.ForceRender`). Rust sleeps 350 ms and retries five times on its vsync thread;
    the port never sleeps on the UI thread and retries once per frame instead (120 frames, then software).
  - 🧪 Atlas (`D3D11Atlas`): R8 monochrome, BGRA8 polychrome and subpixel (B, G, R coverage, as the Vulkan atlas; Rust
    uses RGBA8 for subpixel), the Vulkan atlas's shelf packer and free-list reuse, textures created transparent, uploads
    queued and copied with `UpdateSubresource` on the drawing thread at frame start, `UpdateTile`, process-unique texture ids.
  - 🧪 Pipelines: every primitive (quads, opaque pre-pass with depth, shadows, binned-edge paths, underlines, monochrome,
    subpixel with dual-source blending, polychrome sprites) and the port-only effect passes (CSS `filter` layers,
    `mask-image`, `backdrop-filter`: content, three scratch and a results texture; blur/matrix/shadow/over/copy/mask
    passes). Draws use Rust's registers: GlobalParams b0, BatchParams b1 (start index added to `SV_InstanceID`, which
    excludes the start instance; the port adds the batch depth there instead of collapsing the viewport's depth range),
    the sprite at t0/s0, instances at t1; port-only t2 path edges, t3 path bands, t4 gradient stops, b2/t5/t6 filters.
  - 🧪 Shaders (`Shaders/shaders.hlsl`): the original's layout, entry point names and shader model 4.1 (`vs_4_1`/`ps_4_1`),
    with the per-pixel math of the port's Vulkan GLSL (so of the software renderer): the port's scenes carry data the
    original's don't (gradient stop tables, rigid transforms, sprite fills, flattened paths, filters), and Rust's newer
    path tiles don't fit the port's flattened paths. **Compiled at run time** with `D3DCompile` (d3dcompiler_47.dll,
    in every Windows since 8.1; fxc's compiler library) from the embedded source, once per process; Rust compiles with
    `fxc.exe` in build.rs, which needs the Windows SDK, and no DXBC compiler runs on Linux (DXC emits DXIL only; Ubuntu's
    vkd3d-compiler 1.2 predates its HLSL compiler). `ShaderCompileTests` compiles all 23 entry points on Linux with
    glslang's HLSL front end + spirv-val (skips without `glslang-tools`): syntax/type/semantic checks, not fxc's SM 4.1 rules.
  - ✅ Batching without a device (`FramePlan`, tested on Linux): instance buffers via the Vulkan renderer's
    `GpuConvert` and `PathBinning` (linked source files, same layouts), the opaque pass's rectangles, each scene's draws
    in paint order (pipeline, buffer range, texture, depth, occlusion), effect slots and filter passes
    (`FramePlanTests`); every instance and constant buffer struct is checked against the HLSL by hand-written offsets
    (`LayoutTests`). ⬜ Move `GpuStructs.cs`/`PathBinning.cs` into a shared project once a third renderer (Metal) uses them.
  - ⬜ Not ported: `bench-support`'s GPU frame profiler (timestamp queries), `ID3DUserDefinedAnnotation` batch labels,
    `Surface` primitives (macOS-only in Rust), DirectWrite's system `FontRenderingParams` (gamma 1.8 defaults for now;
    the renderer takes them through `FontRenderingParams`), window background appearance (Mica/acrylic clear colors).
    `Win32Window.IsSubpixelRenderingSupported` still says false (Rust: true).
- ⬜ GPU: Metal (macOS) via objc; port the MSL shaders from `.references`.

## Platforms
- Linux X11 (`src/Gpui.Platform.Linux/X11`, E2E suite `tests/Gpui.Platform.Linux.Tests` runs its own Xvfb per class, injects
  input with XTest, reads pixels back with XGetImage, round-trips selections with xclip, and uses a tiny in-test EWMH WM
  and XDND source; it skips when Xvfb is missing):
  - ✅ CLIPBOARD + PRIMARY (`X11Platform.WriteToPrimary/ReadFromPrimary`): owner side answers TARGETS/UTF8_STRING/STRING/TEXT/
    text/plain(;charset=utf-8)/TIMESTAMP, INCR above 256 KiB; reader waits for SelectionNotify/INCR chunks with a 4 s
    timeout, queuing all other events (no re-entrancy) and answering selection requests meanwhile. E2E: both directions,
    INCR both directions (1 MB / 6 MB), SelectionClear, unresponsive owner, events during a read.
    ✅ MULTIPLE (ATOM_PAIR list, unconvertible targets replaced with None) and the clipboard-manager handover on exit
    (ConvertSelection CLIPBOARD_MANAGER→SAVE_TARGETS, serve its requests until it reports back, 100 ms like Rust),
    both E2E (`ClipboardProtocolTests`, with an in-test clipboard manager). ✅ Images (`ClipboardItem.Image`): offered under
    their MIME type (TARGETS lists text only when there is some), read before text when TARGETS advertises any concrete
    `image/*` type (target names looked up, at most 256), ranked by the clipboard image preferences, empty ones skipped
    (as Rust); E2E both directions with xclip, binary-exact.
  - ✅ EWMH: Zoom/ToggleFullscreen via _NET_WM_STATE (property edit before mapping), WindowBounds with restore bounds,
    Minimize (WM_CHANGE_STATE), Activate (_NET_ACTIVE_WINDOW, XSetInputFocus without a WM), _NET_WM_NAME/WM_NAME, WM_CLASS
    from AppId, _NET_WM_PID, WM_NORMAL_HINTS (min size in device px, fixed size when not resizable), window types
    (PopUp = override-redirect notification, Dialog = modal transient that blocks its parent), ARGB visual for
    transparent backgrounds. E2E for all.
  - ✅ Window-manager integration (`WindowManagerTests` against the in-test WM, `OpenboxTests` against Openbox when
    installed): `StartWindowMove/StartWindowResize` (`_NET_WM_MOVERESIZE` after ungrabbing the pointer — also the XI2
    implicit grab with `XIUngrabDevice`, which core `XUngrabPointer` leaves in place; Openbox's resize needs it), `ShowWindowMenu`
    (`_GTK_SHOW_WINDOW_MENU`), client-side decorations (`_MOTIF_WM_HINTS`; only when the WM supports `_GTK_FRAME_EXTENTS`,
    else server-side as in Rust; requested before mapping from `WindowOptions.WindowDecorations`), `SetClientInset` →
    `_GTK_FRAME_EXTENTS` (tiled edges get 0), tiling from fullscreen / `_GTK_EDGE_CONSTRAINTS` / maximized axes,
    `_NET_WM_SYNC_REQUEST` (XSync counter set after the configure, as Rust), `_NET_WM_ICON`, urgency (`WM_HINTS`
    XUrgencyHint, cleared on focus), `IsMaximized` now reaches the core. Openbox E2E: real interactive move and a
    sync-throttled resize, urgency → `_NET_WM_STATE_DEMANDS_ATTENTION`. 🧪 `_GTK_SHOW_WINDOW_MENU`/CSD against Mutter or
    KWin (Openbox supports neither; only the protocol is tested). ✅ Input shape (`SetInputRegion` via XShape's input kind;
    E2E: clicks outside the region reach the root, `XShapeGetRectangles` checks), `SetBounds` (`_NET_MOVERESIZE_WINDOW` with
    static gravity when the WM advertises it, else ConfigureWindow; Openbox E2E places the client area, not the frame),
    `PlaySystemBell` (XBell).
  - ✅ Text input: XIM (IM server from XMODIFIERS, else Xlib's local compose method; LC_CTYPE switched to UTF-8 if needed),
    Xutf8LookupString, on-the-spot preedit callbacks → marked text (recorded in the callback, applied by the loop), spot
    location from SelectedTextRange/BoundsForRange, commit via input handler, unhandled KeyDown text → ReplaceTextInRange,
    keys named like Rust's keystroke_from_xkb, ModifiersChanged, IsHeld via detectable auto-repeat or release/press
    pairing (15 ms hold-back). E2E: typing, ctrl/named keys, Compose sequence, auto-repeat in both modes, preedit
    application. 🧪 preedit callbacks against a real IM server (IBus/Fcitx) — none under Xvfb. ✅ IM server going away: Rust
    drops its XIM client on a server error and keeps handling keys; the port registers Xlib's destroy callback, stops
    using the dead IM/ICs (using them crashed Xlib) and carries on with Xlib's local method (E2E
    `InputMethodServerTests`: typing through a real uim-xim, killing it, typing again; skips without `uim-xim` and an
    `en_US.UTF-8` locale). n/a: reconnecting when a server starts later (instantiate callback) — Rust connects once. ✅ Keyboard layout change notifications: XKB new-keyboard/map/state events (group changes)
    → `IPlatform.OnKeyboardLayoutChange` when the layout name changes (E2E: setxkbmap two layouts + XkbLockGroup).
  - ✅ XInput 2.2 pointer events (core fallback; both E2E-tested), smooth-scroll valuators (🧪: Xvfb's XTest pointer has
    no scroll valuators, so only the wheel-button path is exercised), themed cursors via libXcursor, CursorStyle.None,
    `HideCursorUntilMouseMoves`. ✅ Pinch gestures: XI 2.4 is announced, `XI_GesturePinchBegin/Update/End` selected
    when the server has it, absolute scale → per-step `PinchEvent.Delta` (as Rust). Tested: the selection on Xvfb
    (`XIGetSelectedEvents`) and the decoding from hand-built events (🧪 no touchpad gestures can be injected under Xvfb).
  - ✅ Displays from RandR 1.5 monitors (E2E with `xrandr --setmonitor`), scale from options → `GPUI_X11_SCALE_FACTOR`
    (number or `randr`) → Xft.dpi → RandR DPI. ✅ Per-monitor refresh rate (monitor output → CRTC → mode clock, Rust's
    `mode_refresh_rate`, 16 ms without a clock as under Xvfb); the loop paces frames at the fastest monitor with a
    pending frame. ✅ `WindowOptions.DisplayId` places new windows without bounds on that monitor (core centers the default
    size on the requested display; E2E with two virtual RandR monitors).
  - ✅ XDND v5 drops → FileDropEvent (Entered/Pending/Submit/Exited), E2E with a protocol-level drag source.
  - ✅ MIT-SHM presents (XPutImage fallback, `GPUI_X11_NO_SHM=1`), Expose repaints the last frame without a new one.
  - ✅ XDG desktop portal over D-Bus, as Rust (shared with Wayland, see below): file dialogs (`FileChooser`
    OpenFile/SaveFile, parent `x11:<xid>` of the focused window), `OpenUrl` (xdg-open, then `OpenURI`), appearance
    (`Settings` color-scheme, `ReadOne` then `Read`, `SettingChanged` → `AppearanceChanged` on every window).
    `X11PlatformOptions.SessionBusAddress` picks the bus. Prompts and the no-portal fallback use zenity/kdialog child
    processes (`GPUI_FILE_DIALOG=portal|zenity|kdialog|none`); null when nothing can show a dialog.
- D-Bus (`src/Gpui.Platform.Linux/DBus/`, shared by X11 and Wayland): ✅ pure C# client: unix socket (path/abstract
  addresses), SASL EXTERNAL, marshalling of every type (either byte order on read) without reflection, method calls with
  timeouts and error replies, signals with match rules, serving method calls (tests' fake services), `XdgDesktopPortal`
  (request handles from `handle_token`, responses that race the reply, pre-0.9 portals' own handle paths). Tests:
  byte-exact marshalling vectors (`DBusMarshallingTests`), a private `dbus-daemon` (`DBusConnectionTests`) and a fake
  portal service (`PortalTests`, `X11PortalTests`). ✅ Unix fd passing: `NEGOTIATE_UNIX_FD`, `DBusMessage.UnixFdHandles`
  sent with SCM_RIGHTS (sendmsg) and received with recvmsg (`MSG_CMSG_CLOEXEC`, zero-byte reads wait for data) — tested
  both ways between peers on dbus-daemon. ✅ `OpenURI.OpenFile`/`OpenDirectory` with an `O_PATH` descriptor:
  `RevealPath` (OpenDirectory, else xdg-open on the folder, as Rust) and `OpenWithSystem` (xdg-open, else OpenFile);
  the fake portal resolves the descriptor through /proc. ✅ Desktop settings (`FollowSettingsAsync`, Rust's
  `XDPEventSource`): color-scheme, GNOME cursor-theme/cursor-size (Wayland's themed-cursor fallback reloads; E2E on Weston
  with Adwaita), button-layout (`IPlatform.ButtonLayout`, both backends; X11 E2E against the fake portal; unparseable →
  Linux default) and text-scaling-factor (clamped to [0.5, 3]; Wayland only — X11 folds it into Xft.dpi, as Rust).
  ✅ Text rendering mode (Rust's `read_text_rendering_mode`): `font-antialiasing` and `font-rgba-order` read first,
  both read again when either changes; `rgba` with an RGB (or unknown) order is subpixel, everything else grayscale →
  `IPlatformTextSystem.SetSystemRenderingMode`, and every window redraws when it changed (X11 and Wayland).
  n/a: GTK file filters (GPUI's `PathPromptOptions` has none, and its portal dialogs pass none).
  - ✅ Fixed: `Div` kept the pending mouse-down in a per-frame closure, so a frame drawn between mouse down and up lost
    the click. It now lives in element state (`ClickAcrossFramesTests`).
- Linux Wayland: 🟡 `src/Gpui.Platform.Linux/Wayland/`, pure P/Invoke to libwayland-client (protocol tables built in
  native memory, `wl_proxy_marshal_array_flags`, `[UnmanagedCallersOnly]` listener tables), libwayland-cursor, libxkbcommon.
  ✅ xdg-shell toplevels (configure/ack, close, maximize/fullscreen/minimize requests, min/max size, title/app id),
  wl_shm double buffering from memfd, wl_surface.frame pacing, integer scale (wl_output scale / preferred_buffer_scale) and
  fractional-scale-v1 + viewporter, xdg-decoration (server-side by default, `RequestDecorations` switches mode), pointer
  (enter/leave/motion/buttons/click counts, wheel lines/continuous pixels), xkb keyboard (keymap fd, modifiers, keystroke
  translation ported from `keystroke_from_xkb`, key repeat from repeat_info), unhandled key presses typed into the input
  handler (Rust's `handle_input`), dead keys/Compose through `xkb_compose` (marked text while composing, cancel/leave/
  pointer-press handling as in Rust), `KeyboardLayout` from the keymap's effective group, cursor-shape-v1 (themed
  libwayland-cursor fallback), CLIPBOARD via wl_data_device and PRIMARY via zwp_primary_selection (`WriteToPrimary`/
  `ReadFromPrimary`, both directions, text), CLIPBOARD images as Rust (offered under their MIME type, alone for an
  image-only item; read when no text is offered, best-ranked first, empty ones skipped; wl-copy/wl-paste E2E both ways), incoming drag and drop of `text/uri-list` → `FileDropEvent`
  (Entered/Pending/Submit/Exited; list read off the main thread, superseded reads dropped), outgoing file drags
  (`WaylandClipboard.StartDrag`, Rust's `start_external_drag`, reached through `IPlatformWindow.StartExternalDrag`),
  activation tokens for launched programs (`OpenUrl`/`RevealPath` after a press ask for a token for it and hand it
  to xdg-open as `XDG_ACTIVATION_TOKEN` or to the portal as `activation_token`, Rust's `PendingActivation::Uri/Path`;
  Sway E2E; programs launched on X11 and Wayland run in the connection's `GraphicalEnvironment`, Rust's
  `apply_to`), xdg-activation-v1
  (`Window.Activate` with a token naming the latest press; `XDG_ACTIVATION_TOKEN` goes to the first window and is
  removed from the environment), text-input-v3 IME (enable/disable with the input handler, pre-edit → marked text with
  UTF-8→UTF-16 cursor, commits, cursor rectangle from the caret after frames), blurred backgrounds via
  ext-background-effect-v1 or KDE blur (🧪 no compositor here has either), Vulkan presentation, outputs as displays,
  eventfd wakeups, protocol errors surface as exceptions after dispatch.
  Tests: Weston 13 (headless + X11 backend in Xvfb, xdotool input, wl-clipboard, `weston-screenshooter`) for the core,
  drag and drop (a real drag started from the window itself) and dead keys (Xvfb keymap set with setxkbmap); headless
  Sway 1.9 (`apt-get install sway`; tests skip without it) for primary selection, xdg-activation, text-input-v3 with a test
  input method (`SeatClient`: input-method-v2 + virtual keyboard/pointer), xdg-decoration, fractional scale and cursor
  shapes. All mutation-checked.
  ✅ Client-side decorations when the compositor has no xdg-decoration (or picks client mode): `SetClientInset` keeps the
  inset out of `xdg_surface.set_window_geometry` on untiled edges, floating configure sizes get it added back (Rust's
  `inset_by_tiling`/`windowed_size`), restore size after unmaximize, ARGB buffers and no opaque region with CSD (opaque
  region for opaque server-decorated windows), `WindowBounds` without the inset, decoration mode changes →
  `AppearanceChanged`. E2E on Weston's desktop shell (`DesktopWeston`: maximize/restore; `DesktopSeatWeston`: an
  interactive resize from the bottom-right edge with xdotool).
  ✅ Damage tracking: the software path compares the new frame with the committed buffer (vectorized row compare) and
  sends `damage_buffer` for the changed bounding box; identical frames attach nothing (a bare commit keeps frame pacing).
  E2E: the damaged rectangle and a Weston screenshot after a partial repaint.
  ✅ text-input-v3 surrounding text: up to 500 UTF-16 units around the selection (cursor/anchor as UTF-8 bytes,
  `IPlatformInputHandler.TextForRange(range, out adjusted)` clamps), sent on enable and after frames when it changed,
  with the change cause; `delete_surrounding_text` applies on done before the batch's commit (commits are held until
  done or the end of dispatch). Sway E2E with the test input method, before and after the cursor.
  ✅ Keyboard layout change callback (keymap or locked group changes the layout name → `OnKeyboardLayoutChange` after
  dispatch; Sway E2E with a two-layout virtual keyboard).
  ✅ `SetInputRegion` (wl_region, committed at once; Weston seat E2E: clicks outside pass through), `PlaySystemBell`
  (xdg_system_bell_v1.ring; 🧪 neither Weston 13 nor Sway 1.9 has it), xdg-foreign v2 (each toplevel exported; the focused
  window's `wayland:<handle>` is the portal dialogs' and OpenURI's parent; Sway E2E), pinch gestures
  (zwp_pointer_gestures_v1 → `PinchEvent` deltas; Sway E2E for the binding, decoding fed by hand — a virtual pointer can't pinch).
  ✅ Layer shell (`WindowKind.LayerShell` + `WindowOptions.LayerShell`, `Window.SetExclusiveZone/SetExclusiveEdge`, on
  `zwlr_layer_shell_v1` v5: anchor, margin, exclusive zone/edge, keyboard interactivity, Rust's configured-size rule;
  `LayerShellNotSupportedException` without the protocol; tested on headless Sway in `WaylandLayerShellTests`, X11 opens
  such windows as normal ones as Rust's does). ✅ Popups
  (`AnchoredPopup` on xdg_popup, layer-surface parents via `get_popup`; see Popups above).
  ✅ Parents and dialogs (Rust's `parent`/`children`): dialogs and floating windows belong to the keyboard-focused
  window and are made transient for it (`xdg_toplevel.set_parent`); a dialog is marked modal with xdg-dialog-v1 when the
  compositor has it (🧪: Weston 13 and Sway 1.9 don't), blocks its parent's input and IME (the parent shows the
  default cursor) until it goes away; popups are non-blocking children; closing a window closes its children first
  (`WaylandDialogTests` on Weston's seat, mutation-checked; `set_parent` seen in `WAYLAND_DEBUG`).
  ✅ Background appearance changes after creation (`SetBackgroundAppearance`, below). n/a: touch (GPUI has no touch
  events on Linux), cursor animation (Rust shows a themed cursor's first frame only), window icons (Rust has none on
  Wayland).
  Untested here: KDE/GNOME compositors, real IMEs (IBus/Fcitx), blur protocols.
  ✅ Appearance, file dialogs and OpenUrl via the shared XDG portal client (🧪 on Wayland: covered by the X11 portal tests;
  dialogs get the focused window's xdg-foreign handle as parent).
- Native views (core, `src/Gpui/Window/NativeView.cs`): ✅ `NativeView.TryCreate`/`ReserveAction`/`SetBackground`/
  `Detach`, the element (hitbox + `Scene.NativeViews` paint record, first paint wins), focus sync, platform focus,
  hit testing and Rust's reserved/pending key rule before the view; the `IPlatformWindow` seam defaults to "can't
  composite" (Linux and Windows, as in Rust; Rust's Windows backend has no native views); the test window attaches them
  (`NativeViewTests`). ✅ The paint record carries the element's own bounds, not its hitbox's (the port's hitboxes are
  clipped to the content mask, Rust's aren't), so a clipped view keeps its size and the platform clips it
  (`MovingAndClippingTheElementMovesAndClipsTheView`, failed before the fix); a new background reaches a reused cached
  view's record (`ANewBackgroundReachesTheNativeViewOfAReusedCachedView`). 🧪 macOS backend (see Platforms → macOS). ✅ A reused cached view
  replays its native views' paint records (`PaintIndex.NativeViews`; Rust replays them as scene primitives), and the
  scene keeps only each view's first paint when it finishes (`keep_first_painted_native_views`;
  `AReusedCachedViewKeepsItsNativeView`, mutation-checked). ✅ Focusing a native view ends the window content's IME
  composition, deferred until the current update ends (Rust's `end_composition_before_focusing_native_view`;
  `FocusingANativeViewEndsAComposition`, port of `focusing_a_native_view_ends_a_composition`; failed before the fix).
- Linux windowing modes: ✅ `LinuxPlatform` (`src/Gpui.Platform/LinuxPlatform.cs`, `Application.Linux(WindowingModes)`,
  `WithWindowing`, `WithQuitMode`), Rust's `LinuxPlatform`/`DisplayConnection`: one main-thread queue, and a headless,
  X11 or Wayland connection whose loop runs in turn; `App.RequestWindowing`/`GraphicalEnvironment`/`CompositorName`
  with Rust's refusals (already in the mode, windowed→windowed, open windows, mode not allowed, no/unreachable display
  server — which leaves the current connection running). Tested in `WindowingModeTests` (headless⇄X11 under Xvfb) and
  `WaylandWindowingModeTests` (headless⇄Weston); toggle_headless verified on X11 and Sway. ✅ `Application.Create()` on Linux is a
  `LinuxPlatform` with every mode, as Rust's `application()` (`GPUI_PLATFORM=wayland|x11` limits it to that server;
  `PlatformKind.Headless`/`GPUI_HEADLESS` stay the plain headless platform, which can't switch either way); an
  unreachable compositor still falls back to X11 (a port extension: Rust panics). System notifications live in the
  `LinuxPlatform`, as Rust's `LinuxCommon` (shown headless too, responses survive switches). A requested environment's
  `ActivationToken` goes to the new Wayland connection's first window. Tests: `WindowingModeTests.ApplicationCreate…`,
  `…AnUnreachableCompositorFallsBackToX11`, `NotificationTests.TheLinuxPlatformShowsNotificationsInEveryMode`,
  `WaylandWindowingModeTests` (token).
- Linux accessibility (`src/Gpui.Platform.Linux/Accessibility/`, shared by X11 and Wayland): ✅ `AtSpiBridge`, a pure C#
  AT-SPI2 adapter on the D-Bus client (what `accesskit_unix` does for Rust). Lazy start: the first window asks the session
  bus's `org.a11y.Status` (IsEnabled/ScreenReaderEnabled, followed through `PropertiesChanged`, so a screen reader starting
  later turns it on and off) — or `GPUI_A11Y=1`/`X11PlatformOptions.Accessibility`, `AT_SPI_BUS_ADDRESS` — and only then
  connects to the accessibility bus (`org.a11y.Bus.GetAddress`), embeds the app in the registry (`Socket.Embed`) and
  exports `Accessible`, `Application`, `Component` (extents in screen/window/parent coordinates, hit test, GrabFocus),
  `Action` (DoAction → `A11yCallbacks.Action` → foreground executor), `Text` (basic: text, characters, char boundaries),
  `Value` (incl. setting it → SetValue), `Properties`, `Introspectable`, an empty `Cache`. The window trees are mirrored
  under a lock (D-Bus calls arrive on reader threads) and changes are announced in order: `ChildrenChanged`,
  `PropertyChange` (name/description/value), `StateChanged` (focused, checked, expanded, selected, enabled, …), window
  `Activate`/`Deactivate`. Tests (`Gpui.Platform.Linux.Tests/AccessibilityTests`, mutation-checked): a real at-spi2-core
  stack (`at-spi-bus-launcher` + `at-spi2-registryd` on a private session bus, `GSETTINGS_BACKEND=memory`) with an X11 app
  under Xvfb, walked and driven by a C# AT-SPI client (roles, names, states, extents, hit test, actions, focus, events) and
  by libatspi through python3-pyatspi when installed; lazy start/stop through `IsEnabled`. ✅ Wayland automated:
  `WaylandAccessibilityTests` (headless Weston + the real at-spi2-core stack: tree, extents, click action; window and
  screen extents agree because Wayland hides window positions). ✅ `Selection` as accesskit_atspi_common implements it
  (ComboBox/Grid/ListBox/Menu/MenuBar/RadioGroup/TabList/Toolbar/Tree containers, item-like descendants as items,
  select/deselect = click a selectable child, select-all/clear unsupported, `SelectionChanged` from the container;
  `ListBoxesExposeTheirSelection`, mutation-checked). n/a for parity: text caret/selection/attributes, `Text` change
  events and `EditableText` (GPUI builds no AccessKit text runs, so AccessKit exposes no `Text` for GPUI nodes; the port's
  basic `Text` is an extension), `Table` and `Cache.GetItems` (AccessKit's Unix adapter implements neither), relations
  (GPUI sets no labelled-by/controls), registered-event filtering (AccessKit doesn't filter either).
  🧪 against Orca itself (not installed here).
- Windows: 🧪 see checklist above (and its "Checked under Wine 9.0" note). 🧪 DirectWrite text system, the default (checklist item 10). 🧪 `RequestFrame` now passes `RequestFrameOptions` (default; compiled, not run here). 🧪 Direct3D 11 through DirectComposition, the default renderer (Renderers; checklist item 11). ⬜ TSF/IMM32, IFileDialog, dark mode, per-monitor displays.
  🧪 System notifications (`Notifications/`, `Win32Platform.Notifications.cs`): Rust's toasts. `SetAppIdentity` sets
  `SetCurrentProcessExplicitAppUserModelID` unless the process has package identity (`GetCurrentPackageFullName`);
  one dedicated `system-notifications` session in the MTA owns the notifier and runs show/dismiss in order;
  `CreateToastNotifier` (packaged) or `CreateToastNotifierWithId` after registering `HKCU\Software\Classes\
  AppUserModelId\<id>\DisplayName` (unpackaged; no identity → Rust's warning, nothing shown); the toast XML is Rust's
  DOM (ToastGeneric title/body, one `action` per button with the id as `arguments`, silent audio) loaded with
  `IXmlDocumentIO.LoadXml`; the toast tag is a 16-hex-digit hash; a toast with the tag of a shown one hides it first;
  `Activated` → `IToastActivatedEventArgs.Arguments` (empty = body) → main thread, kept until a handler is set. WinRT
  through `RoGetActivationFactory`/`RoActivateInstance` and hand-written vtables (no projection), the handler a native
  COM object (IUnknown/IAgileObject/its pinterface IID). Tested on Linux: XML and escaping, tags, the handler IID
  derivation (`ToastTests`). ⬜ `RequestWindowing` (Rust checks `GraphicalEnvironment.SessionId`
  against the process's session).
  🧪 `StartWindowMove` (caption drag via `WM_NCLBUTTONDOWN`/`HTCAPTION`) skipped when `IsMovable` is false. ⬜ the rest of
  Rust's `is_movable` handling needs the custom-titlebar hit test (`WM_NCHITTEST`) and the system menu's `SC_MOVE`.
  🧪 Accessibility (`src/Gpui.Platform.Windows/Accessibility`, compiled, not run; checklist item 8): `UiaAdapter` answers
  `WM_GETOBJECT` for `UiaRootObjectId` with the window's fragment root (`UiaReturnRawElementProvider`), activating the tree
  on that first request as AccessKit does; `OBJID_TITLEBAR` of client-decorated windows gets `E_NOINTERFACE` (Rust's
  `hidden_titlebar_getobject_result`). `UiaNode`, one provider per node, implements `IRawElementProviderSimple`/
  `Fragment`/`FragmentRoot` and the Invoke, Toggle, Value, RangeValue, ExpandCollapse, SelectionItem and Selection
  patterns, declared with `[GeneratedComInterface]`/`[GeneratedComClass]` (StrategyBasedComWrappers, AOT safe; a
  blittable `Variant` instead of `ComVariant`, which would need runtime marshalling disabled assembly-wide). Providers
  read the `A11yMirror` under a lock from UIA's threads; actions go through `A11yCallbacks.Action` to the foreground
  executor. Properties: control type, localized type (switch, heading, dialog), name, accelerator key, automation id
  (`AriaId`), help text (description, else placeholder), enabled, focusable, keyboard focus, offscreen, orientation,
  position/size of set, level, heading level, password, dialog, framework id `GPUI`. Updates raise property changes,
  structure changes (`ChildAdded`/`ChildRemoved` for one child, else `ChildrenInvalidated`; `ChildrenReordered`),
  `ElementSelected` and focus (only while the window has focus, and again on `WM_SETFOCUS`) after the lock is released;
  closing disconnects every provider and calls `UiaReturnRawElementProvider(hwnd, 0, 0, null)`. Not done: the Scroll
  pattern (GPUI's nodes carry no scroll offsets or ranges) and the Text pattern (GPUI builds no text runs; Value covers
  text fields), multi-select `Selection` (`CanSelectMultiple` is false), `LabeledBy`/`ControlledBy` (GPUI sets no relations).
- Apple shared (`src/Gpui.Platform.Apple`, Rust's `gpui_platform_apple`): 🧪 the objc runtime helpers (`ObjC`,
  `ObjCBlocks`, CoreGraphics/CoreFoundation shapes; AppKit's own shapes stayed in the macOS backend as `AppKit`) and the
  CoreText text system moved here from `Gpui.Platform.MacOS`, unchanged but for namespaces and macOS-only dilation. New,
  from Rust: `AppleDispatcher` (a `MainThreadDispatcher` draining on GCD's main queue, one coalesced drain at a time with
  an 8 ms budget), `Keychain` (internet passwords keyed by server, Rust's status handling), `ProcessInfo` (thermal state,
  Low Power Mode, deferred change observers), `NotificationObserver` (NSNotificationCenter without heap blocks). Tested
  on Linux: keychain statuses (ported), drain coalescing and budget, process-info mapping (`Gpui.Platform.Apple.Tests`).
- iOS (`src/Gpui.Platform.iOS`, Rust's `gpui_platform_ios`): 🧪 written on Linux, never launched; see "Next session on
  macOS: iOS simulator". A plain net11.0 library over the objc runtime (no Microsoft.iOS bindings), picked by
  `Application.Create()` when `OperatingSystem.IsIOS()`. `IosPlatform`/`IosApplication`: `UIApplicationMain` with
  `GPUIIosAppDelegate`/`GPUIIosSceneDelegate`, one window scene, a `CADisplayLink` (paused in the background) asking
  every window for a frame, lifecycle phases, memory warnings, URL contexts and universal links, displays (`UIScreen`),
  clipboard (text), Safari for web links, keychain credentials, thermal state and Low Power Mode, App Nap prevention
  (`AppleActivity`, as Rust), status bar style; file pickers fail as Rust's do. `IosWindow`: full-screen `UIWindow` + `GPUIViewController` + `GPUIMetalView` (`+layerClass` = `CAMetalLayer`, drawn by
  `MetalLayerRenderer.TryCreateForLayer`); touches (force, sample timestamps; every finger, so the core's port-only pinch
  works when an app turns it on) into GPUI's recognizer, each touch's newest sample only as in Rust unless the port-only
  `Window.TouchSampleReplay` asks for UIKit's coalesced and predicted samples (`IosEvents.AppendTouchSamples`); trackpad/wheel
  scrolling through a scroll-type pan recognizer; the leading-edge back gesture, which begins only when an element claims
  it; safe-area, keyboard and (iOS 26) display-corner insets; rotation; appearance changes; swipe-down keyboard
  dismissal. `IosTextInputView` + `TextInputSession`: `UIKeyInput`, `UITextInputTraits` and `UITextInput` over GPUI's
  input handler in UTF-16, positions and ranges stamped with a session (indexed ivars) so stale ones are rejected,
  deferred first-responder reconciliation and input-delegate notifications. UIKit callbacks record native state and
  defer GPUI's part to the main queue (the back gesture's begin decision and the display link's frame are synchronous).
  Deviation: composed character sequences come from .NET's UAX #29 segmentation, not `NSString`. Tested on Linux: event
  mapping, coalesced/predicted sample replay, back-gesture commit rules, keyboard insets and dismissal, the text input
  session (Rust's text-input tests and the UIKit-free half of its protocol smoke test), application state (Rust's
  tests), `CallbackSlot`, struct layouts; `NSActivityOptions` values (`Gpui.Platform.Apple.Tests`).
- Android (`src/Gpui.Platform.Android`, `src/Gpui.Platform.Android.Host`; Rust has no Android backend, so this follows
  the iOS backend's model): 🟡 ran in the emulator, not on a device; see "Next session on an Android device".
  - Design: .NET for Android (`net11.0-android`) for the Java side, because input methods need a real `View` with
    `onCreateInputConnection` (NativeActivity has no IME, GameActivity needs its C glue and the NDK). That side is thin
    (`GpuiActivity`, `GpuiSurfaceView`, `GpuiInputConnection`, `ActivityHost`), outside `Gpui.slnx`; everything else is
    plain net11.0 behind `IAndroidHost` and tested on Linux with a fake activity. The UI thread is GPUI's foreground
    thread and the looper its run loop (`IPlatform.Run` launches and returns, as on iOS); Java callbacks queue their work
    for a looper message of their own (`AndroidPlatform.Defer`); the dispatcher drains in coalesced `Handler.post`s with
    an 8 ms budget; `Choreographer` frame callbacks are the vsync, requested only while a window wants a frame. The app
    outlives activities: a destroyed-not-finishing activity hands it to the next (`AttachHost`), and the activity handles
    rotation, density, dark mode and keyboard changes itself (`GpuiActivity.HandledConfigurationChanges`). GPUI windows
    form a stack on the one activity window (the newest has the surface).
  - Rendering: Vulkan through `VK_KHR_android_surface` (`VulkanSurfacePresenter.CreateAndroid`) by default from API 29
    (Android 10's CDD requires Vulkan 1.1 of 64-bit devices; below it Vulkan is optional and often buggy), else the
    software renderer copied into `ANativeWindow_lock` buffers (RGBA_8888, red/blue swizzled with SIMD), which Android
    guarantees everywhere. A Vulkan presenter that can't be created or fails later falls back to software with a full
    re-render. `GPUI_RENDERER` or `adb shell setprop debug.gpui.renderer vulkan|software` forces one;
    `debug.gpui.trace 1` logs frame timings.
  - Text: HarfBuzz.Net over `/system/fonts` (`/product/fonts`), with `system-ui`, the generic families and the fallback
    order from `/system/etc/fonts.xml` (`font_fallback.xml` on 15+; `AndroidFontConfig`, `SystemFontSettings` in
    `Gpui.Text`). Symbolic links (`DroidSans.ttf` → `Roboto-Regular.ttf`) are skipped: HarfBuzz.Net indexes them but
    fails to load them on Android, so "Roboto" matched the link and fell back to `AndroidClock.ttf`. ⬜ report upstream
    (curiosity-ai/harfbuzz): loading a symlinked font fails on Android, and `MatchFace` returns null instead of trying
    the next candidate when the best match fails to load.
  - Input: touches as raw `TouchEvent`s (fresh `TouchId`s, sample times dated by age onto the dispatcher's clock) for the
    core's recognizer, one per finger, tuned from `ViewConfiguration` with `ScrollPhysics.Android` (`AndroidGestures`);
    pinches come from the core's port-only pinch, which Android turns on (`AndroidGestures.TouchPinchEnabledByDefault`;
    it recognized them natively, `GestureKinds.Pinch`, until the core could; same feel: a second finger on an unclaimed
    touch cancels what it began, then `PinchEvent`s by distance ratio at the midpoint); mouse and
    touchpad (`MouseTranslator`: buttons, click counts, wheel lines); hardware keys (`AndroidKeyMap`, the other backends'
    key names, modifiers as `ModifiersChangedEvent`); the back gesture as `BackGestureEvent`s (API 34+ predictive back
    with start position and progress, API 33 `OnBackInvokedCallback`, `onBackPressed` below; unclaimed back moves the task
    to the background as Android does for a root activity).
  - Text input: `ImeSession` mirrors the text around the selection for the `InputConnection` (its queries need answers at
    once, GPUI's edits must not run inside the Java callback): edits change the mirror and are replayed on the input
    handler from a looper message, then `InputMethodManager.updateSelection`/`restartInput` report what changed.
    `TextInputStateChanged` focus changes start and end the session and show or hide the keyboard; selection and content
    changes the app reports are synced; `SetSelectedTextRange`, `TextInputEditableRange` and
    `QueryAcceptsFocusedTextInput` are honoured; `TextInputConfiguration` becomes `EditorInfo.inputType`/`imeOptions`
    (`EditorAttributes`). Committed text with no focused input is typed as key presses. Tapping the focused input brings
    back a dismissed keyboard. The input method's select-all/cut/copy/paste become the ctrl shortcuts.
    `getExtractedText` with `GET_EXTRACTED_TEXT_MONITOR` makes every later text or selection change (the input method's
    own edits included) reach it through `updateExtractedText`. `requestCursorUpdates` (both forms; API 33's filters are
    ignored, everything is sent) answers with `CursorAnchorInfo` at once and, while monitored, whenever it changes after
    input or a frame: selection, composing text and each composing character's bounds (`BoundsForRange`, at most 64),
    the caret as the insertion marker, the selection's lines from `SelectionBoundsForRange` (API 34
    `addVisibleLineBounds`; the caret's line when the handler gives none) and the view's place on screen as the matrix
    (`ImeCursorAnchor`). Not sent: `EditorBoundsInfo` (API 33; the input handler doesn't know its element's bounds), so
    stylus handwriting into GPUI fields isn't started (it would also need `View.setAutoHandwritingEnabled`).
  - Window services: insets (system bars ∪ display cutout as the safe area, the IME) through `InsetsChanged`; edge to edge
    with `adjustNothing`; the display's rounded corners (`WindowInsets.getRoundedCorner`, API 31) as
    `WindowInsets.CornerRadii`, as the iOS backend reports UIKit's; `ShowSoftKeyboard`/`HideSoftKeyboard`; lifecycle
    (`onStart`/`onResume`/`onPause`/`onStop`, and `Disconnected` for an activity destroyed without finishing) and
    `onTrimMemory`/`onLowMemory` as memory warnings; `OpenUrl` (`ACTION_VIEW`), dark mode, density and font scale.
    `VisualViewportBounds` keeps the default (the layout size): native views have no visual viewport apart from the
    layout (no page zoom; `adjustNothing` keeps the layout), and the keyboard is already an inset, which
    `FullyVisibleBounds` and `KeepFocusedInputVisible` subtract; a smaller viewport would count it twice.
  - Displays: `cx.Displays` is the activity's display first (the activity's size, the safe area as `VisibleBounds`), then
    the others `DisplayManager` lists (real metrics, density, refresh rate; each at the origin, as iOS's screens are); a
    `DisplayListener` calls `OnDisplaysChanged`, and the activity moving to another display raises `DisplayChanged`.
  - Clipboard: text, and images both ways. A clip whose item URI offers an image type (the provider's
    `ContentResolver.getType` first, then the description's types, ranked by `ClipboardImagePreferences`) is read through
    `ContentResolver` (64 MiB at most) into `ClipboardItem.Image`, with the item's text. An image written is kept in the
    app's cache (`cache/gpui-clipboard`, the previous one deleted) and served by `GpuiClipboardProvider` (read-only, not
    exported, `grantUriPermissions`, authority `<app id>.gpui.clipboard`; its manifest entry comes from its
    `[ContentProvider]` attribute), the clip carrying the item's text too.
  - File prompts (Storage Access Framework, `AndroidDocuments`): `PromptForPaths` starts `ACTION_OPEN_DOCUMENT`
    (`EXTRA_ALLOW_MULTIPLE`), `PromptForNewPath` `ACTION_CREATE_DOCUMENT` (`EXTRA_TITLE`, a MIME type from the extension),
    with `startActivityForResult`; `GpuiActivity.onActivityResult` hands GPUI's request codes (from 0x6770) to the platform
    and others to the base class, also after the activity was recreated. Rust's iOS and web backends fail both prompts,
    so this is the port's choice: GPUI hands apps paths, so picked documents are copied off the UI thread into
    `cache/gpui-documents/<n>/<display name>` (made safe; copies from earlier runs are deleted) and those paths returned
    (read-only snapshots); a new document is an empty cache file of its name, copied back into the document whenever it
    changed: right after the awaiting code's synchronous part runs, on pause, stop and quit, and on
    `AndroidPlatform.FlushSavedDocuments`. Directory prompts (`ACTION_OPEN_DOCUMENT_TREE`) are refused with
    `NotSupportedException`: a tree URI is no path, and copying one could be arbitrarily large. `directory` is ignored.
  - Accessibility (`Accessibility/`): `AndroidA11yAdapter` mirrors the window's tree (`A11yMirror`, like the UI Automation
    and NSAccessibility bridges) for the view's `AccessibilityNodeProvider` (`GpuiAccessibilityNodeProvider`, which only
    copies `AndroidA11yNodeInfo` into `AccessibilityNodeInfo`): the root is the GPUI view, every other node a virtual view
    with an id assigned on first use (plain containers lifted, as on macOS). Node infos carry an Android widget class per
    role (`AndroidA11yMapping.ClassName`, after Chromium's `BrowserAccessibilityAndroid`), text for text roles and fields
    (passwords masked), the name as content description otherwise, a field's label and placeholder as hint (API 26), the
    description as tooltip (API 28), heading (API 28), "partially checked" as state description (API 30), the author id
    as view id, checkable/checked, enabled, focusable/focused, selected, clickable, long-clickable, editable, password,
    multi-line, scrollable, collection and collection-item info (row/column counts and indices, else the set position),
    range info, and bounds in screen pixels (`getLocationOnScreen`) and in the parent, visible-to-user when on screen.
    Actions: click, long click and context click (ShowContextMenu), focus and clear focus (Focus/Blur), set text and set
    progress (SetValue), expand/collapse (or a click that toggles, as on macOS), scroll forward/backward (increment or
    decrement, else down/up, else right/left) and up/down/left/right, show on screen (ScrollIntoView), show/hide
    tooltip; each goes to the core's accessibility actions from a looper message of its own. Accessibility focus and
    TalkBack's explore by touch (hover events while touch exploration is on: `TYPE_VIEW_HOVER_ENTER`/`EXIT` under the
    finger, as `ExploreByTouchHelper` does) belong to the adapter. Tree updates send `TYPE_VIEW_FOCUSED` for input focus,
    `TYPE_VIEW_SELECTED` for a newly selected item, `TYPE_VIEW_TEXT_CHANGED` for text fields, and
    `TYPE_WINDOW_CONTENT_CHANGED` (text, content description, state description or subtree; more than 16 structure
    changes collapse to one subtree change on the view), only while a service listens. The tree activates on the first
    query, as on Windows and macOS: the first answer has only the root, the full tree follows a frame later.
  - Touch samples: a one-finger move's `MotionEvent` history becomes moves of their own, dated by each sample's age, so
    velocity and pans see every sample (120 Hz+ digitizers batch several per frame); `MotionPredictor` (API 34, where
    `isPredictionAvailable`) gives the move's `TouchEvent.PredictedPosition` one refresh interval ahead. Pinches are
    untouched (no history or prediction while two fingers are down).
  - ⬜ Not done: haptics (the core has no haptics API to feed); stylus handwriting (above); directory prompts (above).
  - NativeAOT: `dotnet publish examples/HelloWorld.Android -c Release -p:RuntimeIdentifier=android-x64 -p:PublishAot=true`
    builds with no trimming or AOT warnings from GPUI (only .NET for Android's XA1040 "experimental" warning), an 11 MB
    APK. It starts in the emulator (below): the demo opens its window, draws (software, after Vulkan fails as with the
    default runtime), takes taps, answers `uiautomator dump` through the node provider and round-trips a clipboard image.
    Its console lines go to logcat under the tag `NativeAotFromAndroid`, not `DOTNET`, so the emulator script (which
    reads `DOTNET`) can't drive a NativeAOT build as it is. Not checked on a device (checklist item 8).
  - **Checked in the Android emulator** (2027-01-01, same emulator and AVD, started `-read-only -port 5558`): the script's
    15 steps all passed, including the new one (`uiautomator dump` lists the demo's heading as a `TextView`, its
    buttons, check box, `EditText` with the typed text, the list and its rows with screen bounds; rows a scroll moved
    out of the list are clipped or not visible). By hand: Copy image then Paste logged `pasted image image/png 82 bytes`
    (through `GpuiClipboardProvider` and `ContentResolver`); Open… showed DocumentsUI's picker, and picking a pushed
    `Download/gpui-test.txt` logged `opened gpui-test.txt (24 bytes)` (DocumentsUI ignored `input tap` on its items under
    TCG; D-pad and Enter picked it); Save… showed the create dialog with `gpui-note.txt`, and after SAVE the document in
    `Download/` held what the app wrote to its path (`Saved by GPUI: Hi`). The NativeAOT APK ran as described above.
    TalkBack isn't on the image, so explore by touch and actions from a screen reader weren't exercised (checklist 9);
    IME monitors, predicted touches, corner radii and displays weren't either (LatinIME doesn't monitor; no
    `MotionPredictor` on API 30; no rounded corners; one display).
  - **Checked in the Android emulator** (2026-12-27, this container, no `/dev/kvm`; the script passed all 14 steps: emulator 37.3.10 with
    `ANDROID_I_WANT_MY_TCG=yes -accel off -gpu swiftshader_indirect -feature -GLDirectMem`, `system-images;android-30;default;x86_64`
    at 720x1280/280 dpi; boots in about 5 minutes; `scripts/android-emulator-test.sh`): the APK installs and starts;
    the HarfBuzz.Net text system finds Roboto through fonts.xml; frames draw with the software renderer (2 to 15 s each
    under TCG, so Android shows "isn't responding" dialogs; the script answers Wait); a tap clicks a button (the core's
    recognizer); tapping the text input focuses it, shows LatinIME with sentence caps and a Done key, and the IME's
    insets reach the window (`keyboard 343`); typing on the soft keyboard composes and commits ("Hi "), its backspace
    deletes; back hides the keyboard, then a claimed `BackGestureEvent` leaves the field, then unclaimed back sends the
    app to the background (lifecycle Inactive → Background), and launching it again resumes it (Foreground → Active, a
    new surface, a full redraw); a swipe scrolls the list; rotation relayouts at 1280x720 keeping state, with the
    navigation bar's inset on the right.
    Vulkan: gfxstream's guest Vulkan (host SwiftShader) is found and its surface and swapchain created, but with direct
    memory (the default) mapping host memory fails without KVM and `vkMapMemory`'s pointer faults (an emulator limit:
    the app crashes in the first upload); with `-feature -GLDirectMem` no memory type is host-visible, presenting fails
    and the window falls back to software as designed. So the Vulkan renderer has not drawn on Android yet.
    Port bugs found by running: symlinked fonts (above); `TimeSpan.MinValue` arithmetic overflowed on the first tap
    (caught by the Linux tests first).
  - **Checked in the Android emulator with a real app** (2026-12-27, same emulator and AVD): Tesserae's samples gallery
    (curiosity-ai/tesserae-gpui, `samples/Tesserae.Samples.Android`, on the `0.1.0-local.9` packages of this branch, including
    `Gpui.Platform.Android.Host`) ran in mobile mode: `PlatformInfo.Os` is Android, the window's insets (status bar 30, navigation
    bar 48 at 280 dpi) reach the app, frames draw with the software renderer (Vulkan falls back as above), taps through the core
    recognizer press buttons and sidebar rows, a slow drag scrolls (with a fling), tapping a Tesserae text field shows LatinIME,
    back (`BackGestureEvent` claimed by the app's layers and shell; unclaimed on its sidebar, to the background, then resumed)
    and rotation (the window relays out at 1280x720 with the navigation bar's inset at the side) behave as with the demo. Its
    script (tesserae-gpui's `scripts/android-emulator-test.sh`) follows this one's approach, 21 of 23 steps passing on its last
    full run (two script mistakes, fixed); see its TODO.md, "Mobile". Not a GPUI defect but worth knowing: a tap leaves the
    synthesized pointer where it was (as in Rust GPUI), so `:hover` styles stay on whatever is under the last tap. GPUI didn't
    scroll a focused field the soft keyboard covers into view (Rust GPUI leaves it to apps; Chrome does it for a page): the
    port-only `Window.KeepFocusedInputVisible` (Port-only extensions) does now. Rerun on `0.1.0-local.10` (2026-12-28, same
    emulator, Tesserae's script 24 of 24 steps): a text box tapped at y≈940 of 1280, under LatinIME's frame (from y=680),
    ends at y=666 once the keyboard is up, and typing into it keeps it there; on `0.1.0-local.9` the keyboard covered it.
    No GPUI library bug was found by it. The emulator script answered "isn't responding" with keys (down, down, Enter), which
    could close the app: with "Close app" focused, keys sent as the dialog went away reached the busy app, timed out, and the
    next dialog took the Enter (`am_kill … user request after error`). It now taps the dialog's Wait button, found with
    `uiautomator dump` (which works on the dialog's window though not on the busy app's), and checks for the dialog before
    every tap, key and swipe (`tap`/`key`/`swipe`); the skill says why. Rerun on the demo after that change: all 15 steps
    passed (2026-12-27, same emulator).
- macOS: 🧪 see checklist above (and its "Checked under Darling" note). 🧪 CoreText text system, the default (checklist item 13). 🧪 Metal by default (`MacWindow.Metal.cs`): the view's backing layer is the renderer's
  CAMetalLayer (`makeBackingLayer`, as Rust; NSView's own otherwise), with Rust's top-left contents placement and
  redraw-during-resize policy; `GPUI_RENDERER=software`, no Metal device, or a view that doesn't take the layer keep the
  software path; a Metal failure later switches the window to software and forces a full re-render (`ForceRender`).
  `GpuSpecs`, `RenderToImage` implemented. 🧪 `TitlebarOptions.AppearsTransparent` (or no titlebar) → full-size content view, transparent titlebar, hidden title (Rust's window creation); `Window.SetNativeTitlebarVisibility(false)` hides the titlebar container, traffic lights included (Rust's `set_native_titlebar_visibility`, re-applied on resize). Compiled, not run here. Rust's macOS backend ignores `WindowDecorations.Client`, so the port does too. 🧪 `RequestFrame` now passes `RequestFrameOptions` (default; compiled, not run here). ⬜ menus, CVDisplayLink pacing, NSTextInputClient, open/save panels.
  🧪 `IsMovable=false` → `setMovable:NO`; pressure events (`pressureChangeWithEvent:`, NSEventTypePressure →
  `MousePressureEvent`). 🧪 Titlebar (`MacWindow.Titlebar.cs`, Rust's `move_traffic_light` and friends): the style mask
  follows `Titlebar`/`IsResizable`/`IsMinimizable` (no titlebar = titled + full-size content only); the traffic lights
  move to `TrafficLightPosition` (container `button + 2y` tall at the window top, buttons keep their spacing) and are put
  back to AppKit's frames in full screen (`windowWillEnterFullScreen:` … `windowDidExitFullScreen:`, opaque full-screen
  titlebar from macOS 15.3); `move_traffic_light`, which also re-hides a hidden native titlebar, runs where Rust runs it:
  creation, resize, activation (deferred, as Rust spawns it), occlusion → visible, title, `SetEdited` (now
  `setDocumentEdited:`), `viewDidChangeEffectiveAppearance` (which now also raises `AppearanceChanged`).
  `AppOwnsTitlebarDrag` → `_opaqueRectForWindowMoveWhenInTitlebar` returns the view's bounds (else empty);
  `StartWindowMove` → `performWindowDragWithEvent:` with the current event; `TitlebarDoubleClick` reads
  `AppleActionOnDoubleClick` (None/Minimize/Maximize/Fill → `_zoomFill:`), gated by resizable/minimizable. Pure parts
  tested (`TitlebarTests`); compiled, not run here.
  🧪 Native views (`MacWindow.NativeViews.cs`, Rust's `window/native_views.rs`): the window is now a `GpuiWindow`
  (NSWindow subclass) whose content view is a plain NSView holding the GPUI view (as in Rust); `AttachNativeView`
  retains the `NSView` in a clipping `GpuiNativeViewContainer` (which refuses key equivalents) below the GPUI view;
  after each frame the scene's `NativeViews` place each container (visible part) and view (whole, in the container),
  hide the ones not painted, restack shown ones in paint order between hidden ones and the GPUI view
  (`sortSubviewsUsingFunction:context:`, other subviews keep their side), and set an opaque window's background to the
  last painted view background; detach gives first responder back and removes both. Keyboard: `SetFocusedNativeView` +
  `makeFirstResponder:` override reconcile first responder with GPUI focus (a view that declines isn't asked again; a
  page can't take focus on its own; a click, GPUI focus or VoiceOver can), `OnNativeViewFocused` on a click into a view.
  Mouse: the GPUI view's `hitTest:` falls through where GPUI's hit test says a native view is; `sendEvent:` gives GPUI
  the press first (synchronously, after the queued input) and lets an element in front keep it, owes GPUI the release of
  presses that went to a view, tracks the pointer over views (cursor left to the view). Keys: `sendEvent:`,
  `performKeyEquivalent:` and `keyDown:` overrides offer GPUI reserved/pending keys first (`OnKeyDownBeforeNativeView`),
  route key equivalents to the view with keyboard input, pass unused keys (and key-ups of taken keys, and modifier
  changes) to GPUI. Not ported (no NSTextInputClient/accessibility yet): unmarking text on resign, the accessibility
  focus update. The examples create a `WKWebView` (and the AppKitField corner `NSTextView`) through
  `examples/Shared/AppKitViews.cs`; TODO(port): the page-background reporter script. Pure decisions tested
  (`NativeViewRoutingTests`, ports of Rust's tests).
  🧪 System notifications (`Notifications/MacSystemNotifications.cs`, Rust's `system_notifications.rs`): lazy (nothing
  touches the center until the first show/dismiss/response handler); no `bundleIdentifier` → disabled with Rust's
  message, as UserNotifications aborts outside a bundle; the response delegate is installed at that point (main thread),
  a dedicated `system-notifications` session owns the center and runs commands in order, each in an autorelease pool;
  authorization (alert + sound) is requested once, on the first show; one category per distinct button list
  (`gpui-system-notification-N`, the union re-registered each time, `NotificationCategories`); the tag is the request
  identifier (a newer one replaces it); dismiss removes pending and delivered requests; responses map the default
  action to no id and go to the main thread (dropped while no handler is set, as in Rust); `willPresentNotification:`
  answers banner + list. Completion handlers are global blocks (`ObjCBlocks`). Category/response logic tested
  (`NotificationTests`). ⬜ `RequestWindowing`/`WithWindowing` (Rust: headless = `Accessory` activation policy, no Dock
  icon or menu bar; windowed = `Regular`).
  🧪 Accessibility (`src/Gpui.Platform.MacOS/Accessibility`, compiled, not run; checklist item 8): `MacA11yAdapter`, after
  AccessKit's `SubclassingAdapter`: the GPUI content view answers `accessibilityChildren`/`accessibilityFocusedUIElement`/
  `accessibilityHitTest:` for the root node (the first of them activates the tree), and every other node is a
  `GpuiAccessibilityElement` (an `NSAccessibilityElement` subclass registered with `objc_allocateClassPair`/
  `class_addMethod` and `[UnmanagedCallersOnly]` methods), made on first use and released when its node goes or the
  window closes. Role/subrole, label (none for text roles, whose text is their value), value (check state 0/1/2,
  selected tab/radio 1/0, numbers, text), help, placeholder, identifier, min/max, orientation, frame (device pixels →
  screen points, flipped), parent (nearest exposed ancestor or the view; generic containers are lifted out), children,
  window, enabled/focused/selected/expanded; press, increment, decrement, show menu, set focused/value/expanded, with
  `isAccessibilitySelectorAllowed:` offering only supported actions. Updates post `AXValueChanged`, `AXTitleChanged`,
  `AXSelectedChildrenChanged`, `AXRowExpanded`/`AXRowCollapsed`, one `AXLayoutChanged`, `AXUIElementDestroyed` and
  `AXFocusedUIElementChanged` (key window only, and again on `windowDidBecomeKey:`). Not done: text ranges
  (`accessibilityVisibleCharacterRange` etc.; GPUI builds no text runs), tables' row/column attributes, `AXLinkedUIElements`.

## Samples (`samples/`)
- ✅ Five apps in a shared macOS-like style (`samples/Shared`: theme tokens, window chrome, launcher, Inter), each
  ported in part from an MIT Rust GPUI app in `.references/samples`: DatabaseExplorer (cellar; SQLite via
  Microsoft.Data.Sqlite), FileExplorer (rustyfiles), DiskUsage (disk-usage-analyzer; sunburst + treemap),
  VideoEditor (Cut; ffmpeg when present, generated media otherwise), Paint (petit-paint). Tests:
  `tests/Gpui.Samples.*.Tests` (404 with the gallery). Linux validated (headless + X11/Xvfb); Windows/macOS paths (trash, reveal,
  dialogs) untested.
- ✅ Shared controls (`samples/Shared/Controls`, namespace `Gpui.Samples.Ui`, guide in `samples/Shared/README.md`):
  Button (kinds, sizes), IconButton, Segmented<T>, Toggle, Checkbox, RadioButton, Slider and DragArea (window-level
  drag tracking), ProgressBar, TextField (box/search/bare), Menu/ContextMenu, Popover, Tooltip, Sheet/Dialog and
  `PromptSheet` (installed as the prompt builder, so `window.Prompt` is themed), ListRow, NavItem, Sidebar, Card,
  Badge, Swatch, SectionHeader, Separator, the `Symbol` icon set. Theme tokens added: inactive selection, alternate row,
  scrim, canvas, card, popover, input, recess, track, knob, strong border, disabled text, accent pressed; metrics per
  style; cached shadows. `SampleApp`: `--style`, `--state`, `ScreenshotWhen` (settled-wait instead of a fixed delay),
  `PositionalArguments`, `Install` for tests.
- ✅ Windows 11 style: `UiStyle { MacOS, Windows11 }` × light/dark (four token sets; Fluent 2 colors, 4/8 px radii,
  32 px controls, elevation strokes, ToggleSwitch, slider thumb, segmented with the accent pill, NavigationView items,
  ContentDialog, caption row with 46 × 32 caption buttons and a command bar). `--style macos|windows`, default the
  host OS. Segoe UI Variable when installed, else Inter (Segoe is never bundled). `samples/Controls`: the gallery
  (tests: `tests/Gpui.Samples.Controls.Tests`, 59). DiskUsage migrated (both styles, Windows screenshots and test).
- ✅ Phase 2: DatabaseExplorer, FileExplorer, VideoEditor and Paint migrated onto the shared controls (below), with
  Windows 11 screenshots and tests. ✅ The Windows style hides the native titlebar: `WindowChrome.Frame` calls
  `Window.SetNativeTitlebarVisibility(false)` (true again for the macOS style), so AppKit's traffic lights don't show
  over the caption row (gallery test on `TestWindow.NativeTitlebarVisible`; 🧪 not run on macOS). Rust has no other
  mechanism for app-drawn window controls on macOS (it ignores `WindowDecorations.Client` and `WindowControlArea`
  there): `set_native_titlebar_visibility(false)` hides the titlebar container, and `move_traffic_light` re-hides it
  each time AppKit lays the titlebar out again. The port re-applied it only on resize, so AppKit's re-layout on
  activation (and title/appearance changes) brought the traffic lights back over the Windows caption row; it now
  re-applies it everywhere Rust does (🧪). The samples' titlebar double click calls `TitlebarDoubleClick` on macOS
  (the system setting), `Zoom` elsewhere.
  ✅ Shared suggestions from the migrations, in both styles and appearances, in the gallery and tested
  (`SharedAdditionsTests`): `TreeRow` + `Disclosure` (indent, chevron with a toggle, icon color, trailing content shown
  always or on hover, list selection rules), `Pivot<T>`, `Dialog(width, DialogLayout.Form)` with macOS stacking of more
  than two buttons, `TextField.CharacterFilter`/`MaxLength`, `Menu(header:)` + `MenuIconRow`,
  `Sidebar(padding: SidebarPadding.None)`, `Swatch(SwatchStyle.Flat, onSecondaryClick)`, `theme.Folder`;
  `Controls.Attached` now hangs the popover below the trigger (it sat at the trigger's top-left); caption-row slots
  don't report as the drag area (`WindowChrome.CaptionContent`, `Draggable`, `CaptionBar`). Adopted: DatabaseExplorer's
  schema tree, FileExplorer's navigation pane, context-menu icon row, conflict alert and folder color, VideoEditor's
  pivot and export dialog, Paint's field filters, swatches, attached menus and caption row, DiskUsage's disclosure.
- ✅ DatabaseExplorer migrated (shared controls, both styles; Windows: caption row, command bar, TreeView-style schema
  pane, Fluent grid selection) with cell editing (double-click/Return, pending edits, Commit/Revert in one
  transaction keyed by primary key or rowid, rolled back on error, prompts before discarding or closing), CSV export
  (`PromptForNewPath`), a results filter, history saved as JSON (source-generated), and OS file drop to open. Tests: 68. The grid
  re-renders when the cell editor takes focus (`OnFocusIn`), since `ContainsFocused` lags a frame for an element shown
  and focused in one update, as in GPUI.
  Untested on Windows/macOS: the save dialog and the native close prompt path.
- ✅ FileExplorer migrated (both styles; Windows 11: tabs in the caption row, address row, File Explorer command bar,
  navigation pane with Quick access / This PC, Details view columns and formats, icon-row context menu). New: copy/cut/
  paste with keep both / replace / skip, chunked copies with status-bar progress and Stop on the background executor,
  undo (move, copy, rename, trash, new folder), drag and drop between folders, onto sidebar places, breadcrumb segments
  and tabs (move on one volume, copy across; Alt/Ctrl copies), OS file drops (`ExternalPaths`: copy, Shift moves),
  outbound drags (`ExternalDragPayload`), tabs, editable address bar. Tests: 91 in `tests/Gpui.Samples.FileExplorer.Tests`.
  Row clicks use `OnClick` (with the framework's GPUI click order a drag ending on the pressed row is not a click:
  `ClickingASelectedItemCollapsesTheSelectionButDraggingDoesNot`, `InteractionTests.ADragThatEndsBackOnTheSourceIsNotAClick`).
  ⬜ Not run on Windows/macOS (Recycle Bin can't be undone: no path back); copies don't keep permissions or ACLs.
- ✅ Framework gaps the samples hit: ✅ in-place image pixel updates (`RenderImage.WritePixels`, see Core), public
  `PathBuilder.StrokeOutline` and stroke API, custom prompts via `SetPromptBuilder` (verified with a themed sheet),
  `OnWindowShouldClose` + later `Window.Close` (Linux backends + headless), OS file drops as `ExternalPaths`
  (X11/Wayland), `Window.RequestClose` for app-drawn close buttons — adopted by the samples (Paint's tiles and close
  prompt, VideoEditor's preview and drop import, the themed sheet). ✅ DiskUsage's selection outline is a 2 px
  round-join stroke (`PathBuilder.Stroke` + `WithStyle(StrokeOptions)`), tessellated once per selection and painted
  without allocating (`ChartTests`).
  VideoEditor brings its own audio output (`samples/VideoEditor/Audio`: PulseAudio ✅ Linux, waveOut / AudioQueue 🧪
  compiled, untested on Windows/macOS); GPUI itself still has none.
- ✅ Paint migrated (shared controls, both styles; Windows 11 style after Windows 11 Paint: caption row with File/Edit/View
  menus and Save/Undo/Redo, a command bar of labelled groups, Fluent slider/wells/flyouts, zoom slider). Adopted the
  framework gaps: one long-lived `RenderImage` per tile written in place (dirty rect only, 0 bytes allocated per redraw,
  `RendererTests`), Save / Don't Save / Cancel on close (`OnWindowShouldClose` + `window.Prompt` + `Window.Close`),
  `OnDrop<ExternalPaths>` with a `DragOver` frame. Added rotate 90°/180° and flip (canvas or selection, undoable).
  ✅ App-drawn close buttons (Windows caption, macOS traffic lights) call `Window.RequestClose()`, which asks
  `OnWindowShouldClose` like the OS close. Windows/macOS untested.
- ✅ VideoEditor migrated: shared controls (local Controls/TextField gone), both styles (Windows 11: caption row,
  Clipchamp-like command bar, pivot inspector, Fluent sliders/swatches, ContentDialog export; Windows screenshots),
  `.vproj` project files (source-generated JSON, relative media paths, dirty title, Save/Don't Save/Cancel on close,
  New/Open), OS file drops onto the bin or the timeline at the drop position (with a drop indicator), audio playback
  with the audio clock driving the playhead, the preview composited in place into one `RenderImage`. Tests: 63.
  🧪 Windows/macOS: waveOut/AudioQueue output, native panels and drops untested.

## Infrastructure

- ⬜ Flaky under load: `WindowPropertyTests.DialogsAreModalTransientsThatBlockTheirParent` (X11) timed out at 30 s once in
  a full-suite run on a loaded machine; it passes alone (3/3).
- ⬜ One unreproduced crash: in one full-suite run (machine heavily loaded by parallel agents) the
  `Gpui.Platform.Linux.Tests` process exited with SIGSEGV (139) after 177 of its tests passed. 12 further runs of
  the project and every later full run passed. If it recurs, capture a dump with `DOTNET_DbgEnableMiniDump=1
  DOTNET_DbgMiniDumpType=2 DOTNET_DbgMiniDumpName=<dir>/core.%p` and open it with `dotnet-dump analyze`.
- 🟡 CI for the .NET port: Azure DevOps pipeline `.devops/build-nuget.yml` (layout of the other curiosity-ai `.devops`
  pipelines, e.g. hnsw-sharp): on main, a Windows agent builds every `src/*` library, packs it with a CalVer
  `yy.M.<build id>` version and pushes it through the `nuget-curiosity-org` service connection. By the user's decision
  it runs no tests (they run locally and in the platform sessions). Not yet run in Azure DevOps (YAML parses). Gpui.Text
  depends on HarfBuzz.Net from nuget.org. The disabled GitHub
  workflow (`.github/workflows/dotnet.yml.disabled`) still lists what a test run needs (Linux packages, Xvfb). The
  original Rust workflows stay disabled (`*.yml.disabled`).
- ✅ Visual regression tests (`tests/Gpui.VisualTests`, see its README): every scene of `gpui_visual_tests` on the test
  platform with the bundled fonts, software-rendered and compared with `References/*.png` (±2 per channel);
  `GPUI_UPDATE_VISUAL_REFERENCES=1` rewrites them. Each scene is also Vulkan-rendered (lavapipe) and compared with
  the same references (±3, ≤0.2% of pixels). Not ported: Rust's translation/cached-view/atlas-pressure
  invariants (only "render twice → identical"), the comparison site. Fonts as in Rust, including `GpuiVisualTofu`
  and Noto Sans CJK SC (gitignored download, `fetch-cjk-font.sh`, run by CI; `text_scripts` skips without it).
  Known differences the references record: no font-feature toggling.
  ✅ Cross-implementation check: `Original/` has the Rust renders at 1x light (`scripts/render-original-scenes.sh`);
  `OriginalParityTests` fails when a scene's share of pixels differing by > 32 grows 0.1% beyond `OriginalBudgets`
  (every scene but text_scripts 0.57%, text_shaping 0.07%, paths 0.03% and gradients 0.01% is at 0.00%; see the
  parity entry under Text for why those remain). Not ported on purpose: Rust's visual-order wrapping of right-to-left
  paragraphs (text_scripts' wrapped Arabic card).
  ✅ Paths: curves and arcs were ~0.25 px inside the original's (chords of a quarter-pixel flattening; the original
  covers quadratics exactly), now flattened within 0.02 px; filled cubics go through lyon's quadratic
  approximation (0.25 px) first, as `Outline::cubic_to` does; `LineJoin.MiterClip` (tiny-skia's clipped miter, also
  SVG `miter-clip`). `paths` 0.54% → 0.16%, `path_geometry` 0.24% → 0.16% (left: dash ends, miter tips). Tests:
  `PathBuilderAccuracyTests`.
  ✅ SVG `<text>` (`Gpui.Svg/Text`, ported from usvg 0.51's text-to-path conversion): white space rules (`xml:space`,
  `tref`, `a`), chunks at absolute positions, spans per styled `tspan`, x/y/dx/dy/rotate lists, `text-anchor`,
  HarfBuzz.Net shaping per bidi run with usvg's per-span font merging and fallback (all glyphs replaced when a
  fallback covers everything), letter/word spacing, baselines (`baseline-shift`, `dominant-`/`alignment-baseline`),
  decorations, kerning/small-caps, variable `wght`. Fonts come from an `ISvgFontResolver` (`SvgOptions`); GPUI's
  `SvgFonts` resolves through the platform text system as Rust's does (generic families, the families after the
  match as its first fallbacks, system UI font last) via new `IPlatformTextSystem.FindFontId`/`FontData`/
  `FallbackFont`/`GenericFontFamily`. `sprites` 1.11% → 0.17%. Fixtures `text_*.svg` match resvg 0.51 renders
  (`Fixtures/gen_resvg.sh`, with the repository's fonts); `SvgTextTests` port Rust's font tests. Not ported:
  vertical writing modes, color/bitmap glyphs in SVG text.
  ✅ SVG `textPath` (usvg's text flow: `href` to any shape with its transform, SVG 2 `path`, `startOffset` with
  percentages and `pathLength`, anchors, `dx`/`dy`/`rotate` and baselines per cluster, clusters past either end
  hidden, decorations broken per glyph; arc lengths with a port of kurbo 0.13's Gauss-Legendre quadrature and ITP
  inverse, `CubicArclen.cs`) and `textLength`/`lengthAdjust` (spacing and glyph scaling). Fixture `text_path.svg`
  matches resvg; `TextPathTests`.
  ✅ SVG `<image>` (`ImageElement.cs`, usvg's placement: intrinsic/one-sided sizes, `preserveAspectRatio` with the
  slice clip): data URLs by MIME type (or sniffed for text/plain), raster images decoded with Gpui.Imaging and
  sampled with tiny-skia's bicubic filter (nearest for `optimizeSpeed`/`pixelated`), nested SVGs drawn unclipped
  (clipped to their box under a group layer, as resvg's layer bounds do). Paths go through `ISvgImageResolver`:
  none by default (Rust's `parse_svg`); SVG files loaded from paths get `SvgFileImages` (Rust's `load_svg`: next to
  the document, ≤ 64 files, ≤ 128 MiB). `SvgDocument.ContainsRasterImage` keeps such SVG images as bitmaps.
  Fixture `image.svg` matches resvg; tests in `SvgImageRasterTests`.
  ✅ SVG filters (`Gpui.Svg/Filters`): resvg 0.51 renders filters with the `filtra` 0.1.1 crates, ported here
  (graph types, planner, every kernel, scalar with the original's 16-bit integer and fused float arithmetic): all
  primitives (`feGaussianBlur` — filtra's decimated Gaussian; resvg no longer has the box-blur approximation —,
  `feOffset`, `feFlood`, `feMerge`, `feColorMatrix`, `feComponentTransfer`, `feComposite` incl. arithmetic,
  `feBlend` all 16 modes, `feMorphology`, `feTile`, `feImage` (elements, placed at the subregion's corner as resvg
  does, and data/file images), `feDropShadow`, `feTurbulence` incl. stitching, `feDisplacementMap`,
  `feConvolveMatrix`, diffuse/specular lighting with distant/point/spot lights), CSS filter functions, filter region
  and `filterUnits`/`primitiveUnits`, subregions, `href` inheritance, `color-interpolation-filters` (filtra's exact
  conversion tables), usvg's invalid-reference rules, and resvg's layer (content rendered without rotation/skew,
  clipped to the region and ≤ 5× the canvas, drawn back through the rest). Solid paints round their alpha to 8 bits
  as resvg does. Fixtures `Fixtures/exact/f_*.svg` (pixel-aligned shapes, rendered at 1x by `gen_resvg.sh`) match
  resvg byte for byte (`ExactRenderTests`; one fixture ±1 from group-opacity rounding). Differences: the oracle binary
  uses filtra 0.1.0, which differs from GPUI's 0.1.1 only in `feConvolveMatrix`'s bias (0.1.1, ported, scales it
  by alpha); BackgroundImage/FillPaint inputs act as SourceGraphic and `kernelUnitLength`/blur `edgeMode` are
  ignored, as in filtra.
  ✅ SVG patterns (`SvgRenderer.Patterns.cs`): usvg's conversion (`patternUnits`/`patternContentUnits`, `viewBox` +
  `preserveAspectRatio`, `patternTransform`, `href` inheritance of attributes and children, the fallback for invalid
  patterns and shapes without a bounding box, self-references) and resvg's tile pixmap (size rounded from the
  scale of the transform, nothing painted when it rounds to 0) sampled with tiny-skia's repeating bicubic filter,
  nearest when the pattern is only translated (now also for images, as tiny-skia does). Nested patterns, strokes.
  Fixtures `exact/p_*.svg` match resvg byte for byte; `patterns.svg` at 3x.
  ✅ SVG markers (`SvgRenderer.Markers.cs`, usvg's marker.rs): `marker-start`/`-mid`/`-end` (inherited, and the CSS
  `marker` shorthand) on every basic shape, `orient` (`auto`, `auto-start-reverse`, angles with units) with usvg's
  vertex-angle rules (closed subpaths, zero-length segments, quadratics raised to cubics), `markerUnits`, `refX`/`refY`,
  `viewBox` (its scale only, as usvg) + `preserveAspectRatio`, the `overflow` clip, `context-fill`/`context-stroke`
  in marker content, self-reference guard; and `paint-order` (svgtypes' parsing) for fill, stroke and markers.
  Fixtures `exact/m_*.svg` match resvg within ±1 (layer compositing rounding); `markers.svg` at 3x. Differences:
  arcs are split into cubics differently from kurbo, so mid markers on arcs can differ; `context-fill` outside
  markers (on `use`) isn't supported.
  ✅ SVG CSS (`Css.cs`, a port of simplecss 0.2.2 as usvg uses it): type/universal/class/id/attribute selectors
  (`=`, `~=`, `|=`, presence), `:first-child` (`:link`/`:hover`/`:focus`/… and `:lang()` parse but never match;
  unsupported pseudo-classes drop their selector), descendant/child/adjacent-sibling combinators, stable
  specificity order across all `<style>` sheets (only `text/css` or untyped ones), `!important` with usvg's rule
  (a later declaration never replaces an important one), the `style` attribute parsed up to its first error,
  only presentation properties (incl. CSS `transform`), the `marker` shorthand; at-rules (`@media`, `@import`,
  `@font-face`, …) are skipped whole, as usvg does. Fixtures `exact/c_*.svg` match resvg byte for byte.
  Difference: foreign (non-SVG) elements aren't in the tree, so they don't count as siblings for `:first-child`/`+`.
  ✅ Fixed the Vulkan slash-pattern decode precision: the packed width/gap float is decoded on the CPU with the
  software renderer's math (`SlashPatternsDecodeExactly`); `patterns` no longer has a special allowance.
- ✅ Port-vs-Rust benchmarks (`benchmarks/`, see its README for results). Path-heavy `port_only/*_render_paths_1280x800`
  and parallel software rows added with the renderer work (before/after in the README). After the Taffy 0.16.1
  port and painting text lines in layers: `frame/boxes_1000` 0.84× Rust, `frame/labels_200` 0.98×,
  `labels_200_cached` 1.04×. After the layout/rasterization round (store-forwarding stalls and copies in the
  flexbox code, HarfBuzz.Net 0.1.0-preview.5): `layout/flex_grid` 1.83× → 1.16× and `nested_wrap` 1.86× → 1.28×
  (both compute bit-identical layouts to Rust's, checked with `GPUI_BENCH_CHECK=1` digests), glyph rasterization
  1.38× → 1.06×. Style-copy and harness round: `LayoutStyle` holds three object references instead of four (the JIT
  copies structs with four or more through the bulk write-barrier helper), `flex_grid` 1.16× → 0.86×; `run.sh`
  runs each C# benchmark in its own process and warms up until the JIT settles, `nested_wrap` 0.99× in its own
  process. ⬜ Layout: `nested_wrap` after `flex_grid` in one process is still 1.25× (tiered PGO compiles the shared
  flexbox code for the grid's profile); the remaining per-call cost is spread over the flexbox passes. Candidates:
  reusing style-derived flex item data across a container's many uncached layouts (15,601 for 1,365 nodes per
  `nested_wrap` iteration). A NaN-sentinel `OptionF32` instead of `float?` was tried and was no faster (README).
  Measured again (3 fresh processes each): `nested_wrap` 5.6 ms alone, 7.3 ms after `flex_grid` (1.30×); with
  `DOTNET_TieredPGO=0` both are 7.8 ms, so the shared process runs code whose dynamic profile came from `flex_grid`,
  nearly as slow as no PGO. The Tier1 code of `ComputeFlexPreliminary`, `DetermineFlexBaseSize`, `ComputeLeafLayout`,
  `IntrinsicFlexMainSize` and `GenerateAnonymousFlexItems` differs most between the two (`DOTNET_JitDisasmSummary`,
  300–500 bytes each); making them `AggressiveOptimization` (no PGO, same code in every process) was tried and dropped:
  6.5 ms alone, still 7.3 ms shared. No single inlining decision explains it.
  ✅ `frame/labels_200` regressed 0.98× → 1.43× with subpixel text: tiered PGO inlined `PaintGlyph` only in some
  processes. It is now `AggressiveInlining` (miss path and subpixel sprite out of line): 0.98× Rust again.
  ✅ Since the upstream sync of 9b5c8f9 (test apps draw only on display ticks) the `frame/*` benchmarks timed only the
  notify (~0.1 µs). Both sides now deliver the frame after the notify (`cx.RunFrame()` / `cx.run_frame()`, asserted),
  and the Rust side builds against 9b5c8f9's `TestAppContext::builder()`.
  ✅ Since then text frames were slower relative to Rust (`labels_200` 1.03× → 1.17×, `labels_200_cached` 0.94× →
  1.11×). Not the upstream sync (Rust's frames moved exactly with the machine; frame delivery on display ticks measured
  no difference) but the port-only extensions merged before it: bisected over 9463df0..7465af1, larger primitives and
  styles with object references (gradient stops in `Background`, fills in `MonochromeSprite`) cost prologue zeroing,
  per-frame clearing of the scene's lists and write barriers. Fixed (`[module: SkipLocalsInit]` in `Gpui`, scene
  lists reset without clearing, `SpriteFillId`, reference fields refined only when set, a lock-free test clock for the
  profiler, smaller glyph-path items; benchmarks/README.md "Frames after the port-only extensions"): `labels_200`
  0.94×, `labels_200_cached` 0.89×, `boxes_1000` 0.80× Rust. ⬜ `boxes_1000` is still ~15% above 9463df0: `Quad` is
  256 bytes (160 before the extensions) and `Style` 888 bytes with a dozen references; moving the port-only fields
  out of line would recover it (an API change).
- ⏸ Benchmarks in CI (disabled with the workflow): the `benchmarks` job of `dotnet.yml.disabled` runs the C# side (`SKIP_RUST=1 RUNS=3 benchmarks/run.sh`)
  on ubuntu-24.04 with lavapipe, writes the table to the job summary and uploads the JSON lines as `benchmarks`.
  Validated here: the same command and the YAML. Not yet run on GitHub. ⬜ Regression tracking across commits
  (compare with the previous run's artifact), the Rust side in CI, scroll/hover/input-latency scenarios.
- 🧪 NuGet packaging: every `src/` library is a package (`src/Directory.Build.props`: id = project name, one
  `GpuiVersion` (0.1.0-preview.1), Apache-2.0, README + license, snupkg symbols; a description per project).
  `scripts/pack.sh [version]` writes `artifacts/packages`; CI packs on Linux and uploads `nuget-packages`. Gpui.Text
  depends on HarfBuzz.Net, published on nuget.org (first 26.12.9695).
  Validated here: a console app restoring Gpui.Platform/Gpui.Text/Gpui.Renderer.Software from the two feeds builds
  and runs. Nothing is published. ⬜ Publishing (nuget.org key, signing), XML docs in the packages.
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
  ActiveStateBug (tests in `AnimationExampleTests`), ViewExample (view_example/: `Editor` entity with cursor, 500 ms blink,
  focus/blur, keyboard actions, IME handler and its own line renderer, composed into `Input`/`TextArea` `IView`s from a
  string entity (`StringBuilder` for Rust's `String`) or an editor, with `CursorReadout` beside; the four Rust tests plus
  blink timing on the dispatcher clock, blur, graphemes, the input handler and clicking/typing in the composed window, in
  `ViewExampleTests`; typing/clicking verified on X11 under Xvfb; offsets are UTF-16, so the Rust "clamp to a char
  boundary" test is adapted), Testing (testing.rs: the counter app and its whole testing walkthrough (basic, window,
  async, allow_parking, iterations, distributed apps on a shared dispatcher, random interleaving) via `GpuiTest`, in
  `TestingExampleTests`; keys and buttons verified on X11). Known differences: SvgAnimation's render counter climbs in timed
  mode too (no retained-scene sprite animation); Painting omits lyon's Rust logo (path data not ported); WindowDemo doesn't log
  `observe_window_bounds` and has no macOS "Hide Application" button; WindowShadow doesn't refresh on appearance
  changes (no observer yet); Text's emoji/CJK fall back to tofu without system fonts.
  ✅ Also ported (tests in `WindowingExampleTests`): OnWindowCloseQuit (`App.OnWindowClosed`), OwnershipPost (also
  opens a window showing the counts, so the screenshot harness has a frame; the check runs after the launch update
  because the port's launch callback is itself an update), MoveEntityBetweenWindows (`SpawnIn`/`SubscribeIn`/
  `UpdateIn` follow the entity to its new window), WindowPositioning (nine pop-ups per display; X11/Wayland
  placement of pop-ups is up to the backends), SetMenus (menus are stored and re-installed on toggle; no visible
  menu bar on Linux).
  ✅ Also ported (tests in `PlatformExampleTests`): PathsBench (2,000 gradient stars repainted every frame),
  WindowMovable (`WindowOptions.IsMovable`/`AppOwnsTitlebarDrag`; as in Rust both are ignored on Linux, verified on
  X11 under Openbox), MousePressure (`MousePressureEvent`/`PressureStage`, `Div.OnMousePressure`/`CaptureMousePressure`;
  only macOS produces pressure events, so on Linux the labels stay at Zero/0.00 as in Rust).
  ImageGallery (`ImageCacheItem`, `App.DropImage`, `RetainAllImageCache.New`/`Clear(window, cx)` drop images from the
  atlases, `ImageCaches.FromEntity`; the example's LRU cache and fake HTTP client; tests in `ImageExampleTests` also
  load the gallery on the real-time headless platform from a loopback `HttpListener` through the default client;
  verified on X11), ImageLoading (custom `IAsset` with loading/fallback elements, click to reload; needed GPUI's
  redraw when a clickable element with an id is pressed/released, and `ImageCacheErrorKind.Other`; verified on X11).
  SystemNotifications (`App.SetAppIdentity`/`ShowSystemNotification`/`DismissSystemNotification`/
  `OnSystemNotificationResponse`, recorded by the test platform like Rust's; on Linux `FreedesktopNotifications` posts
  to `org.freedesktop.Notifications` as notify-rust does — `default` + `gpui-action-N` actions, first
  `ActionInvoked`/`NotificationClosed` wins, tags don't replace and dismiss is a no-op, as in Rust; tested against a
  fake daemon on a private bus (`NotificationTests`, also through an X11 app), round trip verified on X11).
  LayerShell (a clock on a transparent layer surface; verified on headless Sway with grim, see `WaylandLayerShellTests`).
  ToggleHeadless (terminal-driven todos that switch between headless and X11/Wayland, see Linux windowing modes;
  `--screenshot` shows the window with two todos on the headless platform; on macOS/Windows `open` fails until their
  backends can switch).
  NativeView, NativeViewAppKitField (tests in `NativeViewExampleTests`): the GPUI side of both runs everywhere; where
  `NativeView.TryCreate` fails — Linux, Windows and headless as in Rust — the page
  area says "Native views are only composited on macOS." (Rust prints that and exits off macOS). On the test platform,
  which attaches native views like Rust's, the tests drive the palette, reserved key, divider and hit testing around a
  fake view. Needed: deferred elements dispatch keys through the deferring element's ancestors (Rust's `parent_node`).
  ✅ Checked against the original: with nothing focused, both dispatch from the window's root node only (Rust's root
  is the root view element's node; the root div's listeners sit on a child node), so a root div's `OnAction` sees
  neither keys nor dispatched actions (`UnfocusedDispatchTests`; the same test on Rust GPUI gets 0 hits).
- ✅ Imaging: WebP (`WebPDecoder`, `WebPLossless`, `Vp8Decoder`, ported from the `image-webp` crate GPUI's `image`
  uses): VP8L (all transforms, color cache, meta Huffman codes), lossy VP8 key frames (segments, partitions, all
  intra modes, normal/simple loop filter, libwebp's fancy upsampling), `ALPH` (raw/lossless, all filters),
  animation (`ANIM`/`ANMF`, offsets, blend/no-blend, dispose to transparent). Fixtures from Pillow/libwebp
  (`Fixtures/generate_webp.py`) decode bit-exactly; `WebPSyntheticTests` builds streams for every VP8L predictor,
  every alpha filter and frame blending. ✅ VP8 SIMD: the normal loop filter runs 8 pixels along an edge at once in
  16-bit lanes (every scalar branch a lane mask; vertical edges gather/scatter their rows), and YUV → RGBA converts
  8 pixels at a time after a scalar fancy-upsampling pass per row (`r = 3·near + far` per chroma column). Bit-identical
  to the scalar code (`VectorizedLoopFilterMatchesTheScalarOne`, `VectorizedColorConversionMatchesTheScalarOne`,
  mutation-checked; the libwebp fixtures still match). A 1920×1080 q80 lossy image decodes in 34 ms instead of 48 ms,
  a noisier 1280×800 q60 one in 25 ms instead of 35 ms (medians of 15×5 decodes, 3 processes each, interleaved).
  Left scalar: the boolean decoder, IDCT and prediction (the simple loop filter too).
- ✅ Imaging: APNG (`PngDecoder.DecodeAnimation`, the `image` crate's `ApngDecoder` over png 0.18: fcTL/fdAT sequence
  and bounds checks, blend source/over in straight RGBA8 with `Rgba::blend`'s float truncation, dispose
  none/background/previous, delays, `num_plays` as the loop count, frames until the first error; 16-bit APNGs are
  an error as there). PNG chunk CRCs are checked like png (critical chunks fail, bad ancillary chunks are
  skipped); 16-bit samples go to 8 bits as `(v + 128) / 257`. Matched to a Rust oracle
  (`tests/Gpui.Imaging.Tests/tools/imgoracle`, image 0.25.10): GIF and PNG fixtures are exact. Tests: `ApngTests`,
  `JpegProcessesMatchZuneJpeg`.
  Not done, because image 0.25.10 doesn't either (matched, not exceeded): PNG `gAMA`/`cHRM`/`sRGB`/`iCCP` are
  ignored (pixels are presumed sRGB); JPEG ICC profiles (CMYK included) are not applied; zune-jpeg 0.5 decodes
  only 8-bit SOF0/SOF1/SOF2, so 12-bit, arithmetic-coded (SOF9–11), lossless (SOF3) and hierarchical JPEGs are
  errors here too.
  ✅ JPEG pixels are bit-exact with zune-jpeg 0.5.15 (what image 0.25.10 decodes JPEGs with for GPUI): its integer
  IDCT (`idct/scalar.rs`, with the DC-only shortcut), its upsampler over the MCU-padded planes (vertical neighbors
  across MCU rows, padding samples as the right/bottom neighbors, 2×2 as vertical then horizontal, `+2` rounding
  both ways) and its 14-bit fixed-point BT.601 conversion (vectorized with integer AVX lanes). References
  `Fixtures/*.zune.z` from the imgoracle tool (`generate_zune.py`, which also makes `jpeg_420_large.jpg`: several MCUs,
  even size so the padding matters); `JpegFixturesMatchZuneJpegExactly` covers 4:4:4/4:2:2/4:2:0, progressive, restart
  intervals, gray, CMYK and EXIF-rotated files (mutation-checked: IDCT constant, padded neighbors). The libjpeg
  cross-check now allows the upsampling differences (max 10 at even edges, mean < 0.35). The oracle ran with zune's
  AVX2 paths; its scalar and NEON paths compute the same values by construction (🧪 not compared on arm64 here).


## Upstream sync (edf25d5 → 9b5c8f9)

- ✅ All 72 upstream commits are handled (ported, already in the port, or not applicable, one line each below). Open:
  433c830 `VisualTestAppContext` (not ported), the `App.Quit` platform hook, running the native-window cases against
  `TestPlatform`, headless appearance and frame pacing; Windows/macOS fixes marked 🧪 are untested.
- ➖ 0ca3173 (#840) release notes only (linear gradient stops listed under breaking changes); nothing to port.
- ✅ 660c7d3 (#846) `Units.Degrees/Gradians/Turns` (+ `Radians` arithmetic); `Percentage`/`Units.Percentage` are
  `[Obsolete]` (use `Turns`) (`AngleTests`).
- ✅ 3b72814 (#890) the port has no `reserve_entity`/`insert_entity` (so no skipped creation effect); ported the other
  half: a creation window that closed before `ObserveNew` delivery reaches observers as null and isn't seeded as the
  entity's current window (`EntityCreationSurvivesWindowCloseBeforeDelivery`).
- ➖ 6ef1bd8 (#753) touch pan slop: the port has no `TouchGestureRecognizer` (no touch input yet, see Gestures above).
- ✅ 3c84fe6 (#799) already effectively in the port: `NotifyCore` keeps no per-entity invalidator map (windows are
  asked directly) and the pending-notify set drains on flush; added the upstream test (`AssetNotifyTests`).
- ➖ 129e703 (#845) uniform list height hint: the port's `ListState` has no `with_uniform_item_height` (#756 isn't
  ported; it estimates unmeasured rows from the measured ones), so there's no hint to preserve bounds against.
- ✅ f144392 (#950) already effectively in the port: `KeyContext.Parse` throws `FormatException` on a key that
  doesn't start with an identifier character; added the upstream cases (`ParseContextRejectsUnexpectedCharacters`).
- ✅ a7f939a (#980) `KeyBindingContextPredicate.ToString()` now formats keymap syntax like Rust's `Display` (it was
  the record default), with parentheses around `>` inside `&&`/`||` and around a nested `>` child
  (`PredicatesFormatAsTextThatParsesBack`, Rust's `test_context_display` cases).
- ✅ f7f7955 (#981) already effectively in the port: `Keystroke.TryParse` fails when a non-final component isn't a
  modifier, so `ctrl-k-` never became `ctrl--`; added the upstream tests (`ParsesDashAsAKey`, `RejectsADashAfterTheKey`).
- ✅ 83375ca (#942) already effectively in the port: `FontMetrics.DescentFor`/`TextSystem.Descent` return the positive
  distance (Rust's `descent` stays negative, so the sign of that accessor differs from Rust as before) and
  `BaselineOffset` matches where text is painted; the test platform's layout descent is positive. Added both upstream
  tests (`BaselineOffsetTests`).
- ✅ 3b15555 (#948) ported with the keyboard input modality it builds on, which the port lacked: a key down switches
  `Window` to keyboard modality (mouse move/down/up and file drags in switch back; key up, scroll, modifiers keep it;
  a change refreshes the window), `Hitbox.IsHovered` is false under keyboard modality unless captured (internal
  `IsHoveredIgnoringLastInput` for file-drop exit), and `Div` hover/group-hover styles taken from element state
  (layout: text color, sizes) are suppressed too. Before, the port kept hover styles after key presses and set
  keyboard modality on key up as well (`HoverAfterKeyPressTests`, Rust's 4 cases). The Paint sample's zoom test now moves the pointer before pinching, since a pinch
  (which keeps the modality, as in Rust) after shortcuts finds nothing hovered.
- ✅ 098bfb0 (#759) a held (`IsHeld`) Enter/Space repeat no longer arms keyboard activation on the newly focused
  element (`KeyboardActivationIgnoresRepeatsAfterFocusChange` and the two companion tests).
- ➖ 53c61a4 (#986) `is_window_hovered` on the web only (cfg wasm); the port has no web backend.
- ✅ d83d473 (#982) the port had no `combine_highlights`; added `HighlightStyle.Combine(a, b)` with the fix
  (overlapping highlights apply in the order given, `b` over `a`) (`CombineHighlightsTests`, both Rust tests).
- ✅ 32502e5 (#933) the port had no `group_drag_over`; added `Div.GroupDragOver<T>(group, style)` with the fix (it
  counts as interactivity, so the element gets a hitbox). Types match with `IsAssignableFrom` like the port's
  `DragOver` (Rust: exact `TypeId`) (`GroupDragOverAppliesToElementsWithoutOtherInteractivity`).
- ✅ cd1eb2e (#930) glyph sprites (grayscale, subpixel, shadow, transformed) floor the quantized origin instead of
  truncating, so glyphs left of (or above) the window keep their subpixel variant (`GlyphSubpixelPositionTests`).
- ✅ 16d3468 (#929) `Img` paints with `ObjectFit.Fit(bounds, RenderSize)` (the display size; an SVG's raster is
  larger), as its layout already did; `GetBounds(Size<DevicePixels>)` stays (`SvgImageObjectFitUsesTheDisplaySize`).
- ✅ d259dfb (#928) shadow spread changes corner radii as CSS does, by default (Rust has no opt-out): drop shadows use
  `BoxShadow.SpreadCornerRadius(r, spread)` (same formula as Rust's `spread_corner_radius`, which matched the port's),
  inset holes `SpreadCornerRadius(r, -spread)` (was `max(r - spread, 0)`: a negative inset spread no longer rounds
  square corners). The port-only opt-in `BoxShadowCorners` and `BoxShadow.Corners` are `[Obsolete]` and ignored
  (callers such as Tesserae's `Corners: BoxShadowCorners.Spread` keep compiling with a warning; drop the argument).
  `port_extensions_3`'s shadow row now shows CSS rings and inset shadows (references regenerated); no other
  reference changed, `shadows` stays within its original-parity budget (`ShadowSpreadKeepsTheShapeOfCorners`).
- ✅ 174d02e (#924) `Rgba.ToRgbaHex` already rounded; it now rounds half away from zero and saturates like Rust's
  `as u8` (1.5 → 0xff, -0.5 → 0x00; before, out-of-range channels overflowed into their neighbours)
  (`ColorChannelRoundingTests`). The unpremultiply half doesn't apply: the port keeps SVG and color-glyph pixels
  premultiplied for the atlas and never unpremultiplies them. `ToRgbaHex` only feeds `ToString`, so no rendered pixel
  changed (all visual references match unchanged).
- ✅ 103068c `ClipboardKind` (#965): `IPlatform.ReadClipboard/WriteClipboard/ReadClipboardAsync(ClipboardKind)` replace the
  per-clipboard methods; `App.ReadClipboard/ReadClipboardAsync/WriteClipboard`, with the old `App` methods `[Obsolete]`.
  Every kind exists on every OS (C# has no per-target variants); a backend without one reads null and ignores writes.
  macOS gains the find pasteboard (🧪).
- ✅ 2bb35aa window-control hit testing as an optional callback (#935): already the port's shape
  (`PlatformWindowCallbacks.HitTestWindowControl`, set for every window, used only by Win32); nothing to change.
- ✅ 53ff7df backends decide hover, default quit and typed characters (#994): `QuitMode.Default` (now the default, as in
  Rust) asks the new required `IPlatform.QuitsAfterLastWindowByDefault` (Linux/Windows true, macOS false, TestPlatform
  `!PlatformInfo.IsMac`; `TestPlatform.PlatformInfo` is settable); `Keystroke.Matches` uses Rust's single rule (Control
  is part of the shortcut unless Alt is held); X11 and Wayland report no `KeyChar` for ctrl-alt. Window hover already
  came from the backend. `KeybindingKeystroke` display fields: n/a (the port has no `KeybindingKeystroke`).
  Left: `Window.DispatchTextInput` still checks the OS for which modifiers block typing.
- ✅ 1c98be3 desktop-entry hint on notifications (#867): `SetAppIdentity`'s identifier is sent as the `desktop-entry` hint
  (`FreedesktopNotifications.AppId`/`BuildHints`); an empty name falls back to the executable's, as notify-rust does.
- ✅ 66dc689 latest pointer position for Wayland file drops (#914): the drag state moved into `FileDragState` (Rust's
  `DragState`), which keeps the position from motion while the file list is still being read; `Entered` and the drop use
  it. Unit-tested (`FileDragStateTests`), and the Weston drag-and-drop test still passes.
- ✅ e73b3fa keep the selection when an empty XIM preedit arrives late (#944): `X11Window.ApplyPreedit` empties marked
  text only when there is some; unit-tested with a fake field (`X11PreeditTests`); the uim-xim test still passes.
- ✅ 8a482b4 reported position for X11 file drops (#947): already the port's behaviour (`HandleXdndPosition` translates
  the root position packed in `XdndPosition`; `IntegrationTests` drops at positions the pointer never visits).
- ✅ 19c545e swapped angle brackets on non-Latin layouts (#940): Wayland's copy of `guess_ascii` had them swapped (X11's
  didn't); both backends now share `UsKeyboardLayout.GuessAscii`. Tests: shift+comma/period on `ru` (xkb and X11Keys),
  and every guessed key against the `us` layout.
- ✅ 80d8fa0 fractional X11 scroll deltas at large positions (#836): already right in the port (libXi hands valuators
  over as doubles and the delta was taken in double); the subtraction is now `X11XInput2.AxisDelta`, with Rust's
  regression test ported.
- 🧪 e78bede check bitmap offsets when reading clipboard images (#844): the Win32 backend read text only; it now reads a
  `CF_DIB` bitmap as a BMP image when there's no text (the minimal feature), through the pure
  `Win32Clipboard.DibToBmp` with Rust's checked header/palette/size arithmetic. The conversion is unit-tested here (new
  `tests/Gpui.Platform.Windows.Tests`, runs on every OS); the clipboard read is unrun. PNG/GIF formats and image
  preferences are still Linux-only.
- ➖ 9294268 keep the dock menu when recent items are off (#915): the Win32 backend has no jump list
  (`ICustomDestinationList`); when it gets one, skip the "Recent Folders" category on `E_ACCESSDENIED` and still add the
  tasks and commit.
- ✅ 6a3233f quote recent folders in the jump list (#923): no jump list yet (above), but its argument quoting, Rust's
  `encode_arguments`, is ported as `Win32CommandLine.EncodeArguments` and tested (Rust's cases, root-of-drive folders,
  and a round trip through `CommandLineToArgvW`'s rules) for the jump list and `Restart` to use.
- 🧪 dcda181 no mouse leave for a closed window (#858): Win32 events are recorded and applied after the message; applying
  now stops once an earlier event closed the window (and `Dispose` drops the rest), so a mouse leave recorded behind the
  closing click isn't reported for a removed window.
- ✅ b0a2d07 skip window-control hit testing for closed windows (#969): nothing to change; the port unregisters the HWND
  and destroys it together in `Dispose`, so no `WM_NCHITTEST` reaches a window GPUI removed.
- 🧪 18a2ce5 keep maximized windows maximized when launched from Explorer (#582): the Win32 backend ignored
  `WindowBounds.Maximized` at open; it now shows such windows with `SW_SHOWMAXIMIZED` (which the launcher's show command
  doesn't replace) — the minimal feature with the fix. Unrun.
- ➖ b8b138d "Best power efficiency" as balanced (#847): the Win32 backend doesn't report the effective power mode
  (`PowerMode` stays the default); recorded under Windows.
- ➖ b3503fc no logging of stale monitor handles when restoring bounds (#856): no restore frames or monitor-scale lookup
  in the Win32 backend yet.
- ➖ 34e7c1c settled restore position after drag-to-maximize (#955): the Win32 backend always reports
  `WindowBounds.Windowed`; when it reports `Maximized`, take the restore frame from `GetWindowPlacement` on demand.
- ➖ 520ce4d page-scroll wheel setting (#822): the Win32 backend doesn't read `SPI_GETWHEELSCROLLLINES` (one notch is
  one line), so it doesn't have the bug; porting the setting needs `ScrollDelta.Pages` and its consumers in core.
- ➖ 7e1c85d `ImmGetCompositionStringW` errors (#988): no IME in the Win32 backend.
- 🧪 e173ff5 high-contrast appearances stay light or dark (#818): the AppKit backend always reported `Light`; it now
  reads the app's and window's `effectiveAppearance` through `MacAppearance` (the minimal feature), mapping the
  high-contrast names to their side and asking AppKit for unknown ones. The name mapping is unit-tested here (new
  `tests/Gpui.Platform.MacOS.Tests`); the AppKit calls are unrun.
- ➖ 5aede63 leak in `attributedSubstringForProposedRange` (#959): the AppKit backend has no `NSTextInputClient`;
  recorded under macOS.
- ✅ 9b5c8f9 position combining marks above the baseline (#1002): CoreText-only in Rust; the port shapes with HarfBuzz.Net
  on every OS and already negated the y offset. Rust's test (`X\u0301` in IBM Plex Sans has a negative accent y) is
  ported to `BidiTextTests` and passes here.
- ✅ b145184 report why each GPU adapter was rejected (#919): Vulkan device selection now fails with one line per
  rejected device and its reason (`VulkanDevice.NoDeviceMessage`; the port's only rejection is no graphics queue), and
  an empty device list says the loader found no driver. Unit-tested; the Vulkan suite (lavapipe) still passes.
- ➖ cdd4e3f (web backend): the port has no web backend.

### App lifecycle, test infrastructure and scheduler

- ✅ acc8063 (#888) test observation streams unsubscribe when dropped: `TestAppContext.Notifications`/`Events`
  return `Observation<T>` (`Gpui.Testing`; `IAsyncEnumerable<T>` + `TryRead`/`WaitToReadAsync`/`IsTerminated`,
  `Dispose` unsubscribes, buffered items stay readable after entity release or app quit), `Condition` (3 s virtual
  timeout, cancellable through its token, removes its observer); subscriptions hold their registry weakly; a release
  listener can now unsubscribe other listeners of the same entity.
- ✅ a923622 (#893) look up simulated windows through `TestPlatform`: `cx.Platform.Window(handle)` (null once closed),
  `ExpectWindow`, `VisualTestContext.PlatformWindow` looks the window up (throws `simulated test window not found:
  WindowId(n)` once closed) instead of caching it; a closed `TestWindow` unregisters (`IsClosed`) and leaves
  `OpenWindows` (now read-only), so a kept inspection handle doesn't keep it discoverable; `SimulateEvent` skips a window an
  earlier event closed. ➖ `PlatformWindow::as_test`, `Window::simulate_mouse_move` and the per-benchmark registries:
  the port never had them (C# lookups don't borrow the app).
- ✅ eda90bc (#920) construct `App` at launch, scoped app access: the context traits map to interfaces —
  `IAppContext` (`ReadApp`/`UpdateApp`, Rust's `AppContext`) implemented by `AppContextBase` (so `App`, `Context<T>`,
  the test contexts), `AsyncApp` and `ApplicationHandle`; `IWindowContext` (`WindowId`, `UpdateContextWindow`, Rust's
  `WindowContext`, ex-`VisualContext`) implemented by `VisualTestContext`; `AppContextExtensions` gives any
  `IAppContext` `New`, `entity.Update/ReadWith`, `entity.UpdateIn` (window contexts) and the typed `WindowHandle`
  helpers (`Update(cx, (view, window, vcx) => …)`, `ReadWith`, `Entity`; root reads never start an update). New
  `ApplicationHandle` (`Read`/`Update`/`TryRead`/`TryUpdate`, synchronous `OpenWindow` that fails with
  `AppAccessError.Borrowed` during an update), `AppAccessError`/`AppAccessException`, `AsyncApp.TryRead`/`TryUpdate`/
  `TryReadGlobal`; `AsyncApp.Update` now flushes effects at its end. `Application.Run` and the new `RunEmbedded` share
  `ApplicationHandle.Launch`, which constructs the app from the collected configuration, reads the displays again at
  launch (Rust's `displays_changed` in `run`) and flushes the launch callback's effects. ➖ `GlobalContext`
  (`BorrowAppContext`): globals stay on `AppContextBase`; `Entity::as_mut`/`BorrowMut<App>`, derive macros: no
  counterpart; display-change and subscription flushing already happened in the port (tests added).
- ✅ e1e207f (#921) test and benchmark apps run the embedded lifecycle: `TestAppContext` launches its app through
  `ApplicationHandle.Launch` (exposed as `cx.ApplicationHandle`) with `QuitMode.Explicit`, as Rust's
  `start_test_app` does (closing the last window no longer quits a test app); `cx.Quit()` is a platform request the app
  processes on the foreground executor (call `RunUntilParked` after it; `GpuiTest` teardown does); `cx.OnQuit` is
  `[Obsolete]` (forwards to `App.OnQuit`). The benchmark harness uses `TestAppContext`, so it follows. ➖ owned visual
  contexts (`into_mut`) and raw `AppCell` borrows: C# contexts were always owned handles. Gap: `App.Quit()` itself still
  runs the quit handlers synchronously before telling the platform (Rust routes it through the platform's quit
  callback too); that needs an `IPlatform` quit hook (platform interface work).
- ✅ 6aa42c9 (#922) drive test sessions directly with the scheduler: `TestAppContext.Builder()` → `TestAppBuilder`
  (`WithSeed`, `WithScheduler` — last call wins —, `WithTextSystem`, `WithAssets`, `Build`), `Single()`, hidden
  `ForTest(scheduler, name)` (used by `GpuiTest`), `NewAppBuilder()`; `cx.Scheduler` replaces `cx.Dispatcher`
  (`[Obsolete]` alias); `NewApp()` now starts with the default text system, as Rust's does (use `NewAppBuilder()` to
  pass one). Each app already had its own foreground session. ➖ clones keeping their session (contexts aren't cloned
  in C#), `TestDispatcher` wrapper removal (the port's `TestDispatcher` *is* the scheduler), native visual waits (no
  `VisualTestAppContext` yet, see 433c830).
- ✅ 4abea03 (#925) one test context for standalone and headless tests: `TestAppBuilder.WithRendererFactory`
  (per-window `TestWindowRenderer(Atlas, Render)`, Rust's `PlatformHeadlessRenderer`), `cx.OpenWindow(size, build)`
  (typed `WindowHandle`, Rust's shape), `OpenHeadlessWindow` (hidden, unfocused), `CaptureScreenshot`; app-level
  `SimulateKeystrokes(window, …)`, `SimulateInput(window, …)`, `DispatchKeystroke` sharing `TestInput`; `SimulateInput`
  now types literal characters (key = typed text = the character, no Shift: `"A -é"` is four keystrokes) and the
  keystroke helpers drain tasks after the whole sequence, not between keys; `VisualTestContext` gains
  `SimulateModifiersChange`, `SimulateCapslockChange`, `SimulateResize`, `SimulateScaleFactorChange`,
  `SimulateVisibilityChange`, `SimulateClose` (asks only, via new `TestWindow.SimulateShouldClose`) and `WindowTitle`.
  ➖ `TestApp`/`TestAppWindow`/`HeadlessAppContext` never existed in the port; the port's `TestWindowHandle` (its
  `TestAppWindow` analogue) stays as a convenience.
- ✅ 31cacde (#926) simulated display ticks are separate from task draining: test apps no longer draw while effects
  flush (the port's `IsTest` draw is gone); windows only schedule a frame, as on every platform. Opening a window draws
  its root once (`App.OpenWindowCore`, Rust's `open_window_sync`; this applies to every platform). New
  `cx.RunFrame()` (one tick to each scheduled window, no task draining), `RunUntilParkedWithFrame()`,
  `TestPlatform.DispatchPendingFrames`, `TestWindow.FrameScheduled`/`SimulateFrameRequest`/`SimulateScheduledFrame`/
  `ForceFrame`; `RequestFrameOptions.BypassInactiveThrottling`/`RequirePresentation` (no backend throttles inactive
  windows yet, so nothing reads them). `VisualTestContext.SimulateEvent` delivers a pending frame before the input;
  `RunUntilParked` (both contexts) only drains tasks; `AddWindowView`/`AddEmptyWindow` no longer drain; action and
  keystroke helpers redraw a dirty window first; `CaptureScreenshot` delivers the pending frame. Port-only, opt-in:
  `cx.FrameDelivery = TestFrameDelivery.AfterEveryUpdate` restores drawing after every update, and the port's
  `TestWindowHandle` input helpers end with a frame (`RunFrame()` there too). ~30 repo tests now drive frames explicitly.
- ✅ 204a8c3 (#931) lifecycle coverage restored: teardown shutdown runs for seeds 0 and 3085; an `AsyncApp` inserts,
  reads and observes entities after its window closed. ➖ deprecating `App::clear_globals`/`Window::set_modifiers`: the
  port never had them (use `RemoveGlobal`, `NewApp()` or `SimulateModifiersChange`).
- ➖ 4eed2f9 (#937) release notes only (their content is folded into the lines above).
- ➖ b07581d (#936) `open_window_sync` private: the port's synchronous path (`App.OpenWindowCore`) was already
  internal; tests open windows through `App.OpenWindow`, `ApplicationHandle.OpenWindow` or the test helpers; the nested
  draw arena regression has no counterpart (the port has no frame arena).
- ✅ 3a887c8 (#938) ownership coverage: two visual contexts share the app after their parent context is gone (root
  reads work during either window's update, where Rust's borrow rules make the updated window's own read fail), and
  dropping a sibling context doesn't request quit while quitting through its `ApplicationHandle` does.
- ✅ f5fe999 (#957) `TestWindow` behaves like the native windows for app-requested geometry: `Resize`/`SetBounds`
  (from `Window.Resize`/`SetBounds`) change the bounds now and notify GPUI from the foreground executor (resize, or
  moved for an origin-only change), as the backends do; the synchronous user-resize simulation is the new
  `TestWindow.SimulateResize` (Rust's `simulate_resize`; `VisualTestContext.SimulateResize` uses it). Gap: the shared
  `gpui_platform/tests/native` cases aren't run against `TestPlatform` (the port's native window tests live per backend
  in `Gpui.Platform.Linux.Tests`/`Gpui.Platform.Wayland.Tests`).
- ✅ 9003a59 (#960) working headless windows everywhere: the port's `HeadlessPlatform` (all OSes, and the headless
  mode of `LinuxPlatform`) already redraws on request, runs next-frame callbacks, applies resizes, shapes text with the
  real `OpenTypeTextSystem`, runs quit handlers and returns from `Run`; regression test
  `HeadlessWindowsDrawResizeShapeTextAndQuit` added. Gaps: headless windows always report `Light` (Rust reports the
  platform appearance), there's no `inactive_frame_interval` pacing, and Windows has no `RequestWindowing(Headless)` opt-in
  (`Application.Create(PlatformKind.Headless)` is the port's way).
- ✅ 0eaaee3 (#961) simulated hover and key releases: `TestWindow.SimulateInput` hovers the window on the first mouse
  move and leaves it on `MouseExitEvent`, through `HoverStatusChange` as native windows do (presses and scrolls don't
  hover); `VisualTestContext.SimulateClick` is now a press and release only, like Rust's (it used to move the mouse
  there first; the port's `TestWindowHandle.SimulateClick` still moves first). Key releases were already sent.
- ⬜ 433c830 (#962) `VisualTestAppContext` on Windows and Linux: not ported — the port has no `VisualTestAppContext`
  (real native windows on the deterministic scheduler) on any OS yet, nor `visual_test_platform()`; X11/Wayland
  `render_to_image` belongs to the platform backends. Native rendering is covered by `Gpui.Platform.Linux.Tests` /
  `Gpui.Platform.Wayland.Tests` instead.
- ✅ 4292f0c (#963) `TestPlatform`/`TestWindow` track what native backends track: pointer position, modifiers and
  capslock from simulated input (so resizing or activating no longer resets them), maximized/fullscreen state from the
  open options (`WindowBounds` reports it; `Zoom` toggles maximized, `ToggleFullscreen` fullscreen; `SetBounds` is
  ignored while either), `MinimizeCount`, `WindowMenuPosition`, and credentials kept in memory per key. Already there:
  window move counts, revealed paths, the open-URLs callback.
- ➖ ba01c61 (#966) test controls gated by module: a Rust compile-time split (benchmarks mustn't enable
  `test-support`). The port has no cargo features; `TestPlatform`/`TestWindow` already keep their simulation
  controls in partial files (`TestPlatform.*.cs`, `TestWindow.*.cs`) in `Gpui.Testing`, which benchmarks use as is.
- ✅ d36fde6 (#968) predictable cancellation at test end: new `TestRuntime` (`Gpui.Scheduler`) owns a test's
  `TestDispatcher`; `Dispose` drops every pending runnable and timer and from then on drops whatever is queued, from any
  thread, without running it (a task parked on an outside wake can't resume in the waker's call or on the wrong thread),
  `Finish()` also reports non-determinism. `GpuiTest`/`GpuiTest.Property` own their scheduler through it (disposed even
  when the test throws); `TestDispatcher.EndTest`/`DrainTasks` are `[Obsolete]` (Rust removed them).
  ➖ the dedicated-session half: .NET tasks can't be cancelled from outside, `SpawnDedicated` already returns its task
  without waiting for the thread, and exceptions already reach the awaiter.
- ➖ 0f8c8a7 (#972) test scheduler behind `test-support`: no cargo features in .NET. `TestDispatcher`/`TestRuntime`
  stay public in `Gpui.Scheduler` (as `Gpui.Testing` stays in `Gpui`): nothing in a shipped app references them, so the
  trimmer/AOT compiler removes them, which is what the Rust gate buys (no test code or test-only dependencies in apps).
- ➖ b734f0a (#991) `async-task` re-exports: the port schedules .NET `Task`s, it has no `async-task` dependency.
- ✅ 818683e (#993) thread spawning is no longer a dispatcher method: `IDispatcher.SpawnDedicatedThread` is gone
  (the test dispatcher implemented it by throwing); a dedicated session gets its thread spawner when it starts
  (`DedicatedSession.SpawnThread`). ➖ `spawn_realtime`, `test_scheduler_created`: the port never had them.
- ✅ 2769a90 (#995) drive the test scheduler through the context: `TestAppContext.Tick()` added (with `AdvanceClock`,
  `RunUntilParked`); `BackgroundExecutor.RunUntilParked`/`AdvanceClock` are `[Obsolete]` (an executor can reach any
  thread, these only work on the test's). No repo callers used them. `AllowParking` & co. stay on the executor.
- ✅ d2e8375 (#998) real text system in headless Linux apps: already so in the port (`Application.CreatePlatform` gives
  `HeadlessPlatform` and `LinuxPlatform`'s headless mode the `OpenTypeTextSystem`; there are no cargo features to
  forget); `HeadlessWindowsDrawResizeShapeTextAndQuit` checks proportional shaping.
- 🧪 9c2b72f (#956) collision-free macOS test pasteboards: `MacPlatform.TestPasteboardName` (internal) and
  `UniqueTestPasteboardName()` (UUID names instead of AppKit's clock-derived `pasteboardWithUniqueName`). Compiles only;
  untested on macOS (see "Next session on macOS"), and the port has no macOS pasteboard tests yet to use it.
