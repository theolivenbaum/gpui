# Video Editor

A small timeline video editor built with the C# GPUI port: a media bin, a framed preview canvas, an inspector, and a
multi-track timeline (titles, overlay, video, audio) with real playback, editing, undo/redo and export.

| | |
|---|---|
| ![macOS light](screenshot-light.png) | ![Windows 11 light](screenshot-windows-light.png) |
| ![macOS dark](screenshot-dark.png) | ![Windows 11 dark](screenshot-windows-dark.png) |

Built from the shared controls (`samples/Shared`) in both styles: **macOS** (a unified toolbar with the traffic lights,
segmented inspector tabs, round swatches) and **Windows 11** (`--style windows`: a caption row with the app icon,
title and caption buttons; a Clipchamp-like command bar — File, Import media, Title, Generate, undo/redo, the project
name and an accent **Export**; the "Your media" pane on Mica; the editor on the content layer; a Fluent pivot in the
inspector; Fluent sliders, rounded-square swatches, an accent play button, a ContentDialog for export).

```sh
dotnet run --project samples/VideoEditor                      # the demo project ("Weekend Trip")
dotnet run --project samples/VideoEditor -- clip.mp4 song.m4a # a new project with these files on the timeline
dotnet run --project samples/VideoEditor -- trip.vproj        # a saved project
dotnet run --project samples/VideoEditor -- --no-ffmpeg       # force the fallbacks (generated media, PNG export)
dotnet run --project samples/VideoEditor -- --no-audio        # preview silently
dotnet run --project samples/VideoEditor -- --style windows   # the Windows 11 style (default: the host's)
dotnet run --project samples/VideoEditor -- --screenshot shot.png [--dark] [--style windows] [--state canvas|export|file-menu|drop|unsaved]
```

## What it does

- **Media bin**: video, titles and audio, with thumbnails and durations. Import files (images always; video and audio
  through ffmpeg), add titles, generate clips. Drag an item onto a track, double-click it or press its **+** to add it
  at the playhead.
- **Drop files from the OS file manager**: onto the media bin to import them, or straight onto the timeline to import
  them and place them at the drop position, one after another, on the track under the pointer (or the first track
  that takes them). While files are dragged over the window the bin shows a drop zone, and the timeline tints the
  target track and draws a line with the file name at the drop time (bin items dragged to the timeline get the same
  indicator).
- **Projects**: File menu (in the window; also the app menu bar on macOS) and shortcuts — New (⌘/Ctrl-N), Open…
  (⌘/Ctrl-O), Save (⌘/Ctrl-S), Save As… (⌘/Ctrl-Shift-S), Import Media… (⌘/Ctrl-I). Projects are JSON (`.vproj`,
  System.Text.Json source-generated, so trimming/AOT-safe) with media paths relative to the project file when the
  media is in its folder (or a sibling), so a project folder can move. The title shows unsaved changes
  ("Name — Edited" on macOS, "*Name - Video Editor" on Windows; undoing back to the saved state clears it), and
  closing the window, New or Open with unsaved changes ask Save / Don't Save / Cancel in the themed prompt sheet.
- **Audio playback**: the preview plays the project's sound — the same mixer as export (audio tracks, the sound of
  video files, clip volume, short fades, mute/hide) renders ahead into a small ring buffer (≈ 200 ms) on the background
  executor, and a dedicated audio thread feeds the output device. While sound plays, the playhead follows the audio
  clock (what has been heard), so picture and sound stay in sync; pause and seek flush the device; edits (volume,
  mute) are heard within the buffer's length. Output: PulseAudio's simple API on Linux (`libpulse-simple.so.0`, also
  PipeWire's pulse server; loaded at runtime, so the app runs silently without it), waveOut on Windows, an AudioQueue
  on macOS. GPUI itself has no audio output; this lives in the sample (`Audio/`).
- **Timeline**: titles, overlay, video and audio tracks. Drag clips to move them (also to another track that takes
  them), drag their edges to trim, with snapping to clip edges and the playhead (the magnet toggles it; Shift inverts
  it while dragging) and a guide line. Split at the playhead (S), delete (⌫), ripple delete (⇧⌫). Zoom with the
  slider, ⌘/Ctrl +/−, or ⌘/Ctrl-scroll; scroll to pan. Filmstrip thumbnails for visual clips, waveforms for audio,
  hide/mute per track.
- **Playback**: a real clock. A foreground-executor timer ticks once per frame and the playhead follows the
  executor's clock (slow frames drop, they don't slow time down). Each frame is composited at the preview's
  device-pixel size; the timeline pages to keep the playhead in view. Space plays/pauses, ←/→ step a frame, ↑/↓ jump
  between edits, Home/End.
- **Inspector**: Clip / Canvas tabs (segmented on macOS, a pivot on Windows). Clip: position, scale, opacity (and volume for clips with sound); text,
  size and color swatches for titles. Canvas: solid or gradient background with presets and angle, padding and
  rounded corners for the video area, aspect ratio (16:9, 4:3, 1:1, 9:16).
- **Undo/redo** for every edit (⌘/Ctrl-Z, ⌘/Ctrl-Shift-Z); a whole drag, slider gesture or typing session is one step.
- **Export**: a sheet with format, resolution and destination, a progress bar and cancel. MP4 (H.264 + AAC with the
  audio tracks and video files' sound mixed in) through the `ffmpeg` command-line tool, or a PNG image sequence when
  ffmpeg isn't installed. Frames are composited by the same compositor as the preview, in parallel batches on the
  background executor.

## Media without ffmpeg

ffmpeg and ffprobe are optional. When they're on `PATH`, files are probed with ffprobe, preview frames are decoded by
an ffmpeg process piping raw BGRA frames at the preview size (asynchronously, on the background executor, restarting
when you seek elsewhere), and thumbnails and waveform peaks are extracted once and cached. Without them (or with
`--no-ffmpeg`), the demo project still works fully: its clips are **generated** — procedural animations (a sunset,
northern lights, waves, orbits) rendered at whatever size they're drawn — and its titles are rasterized by GPUI's own
text system (HarfBuzz.Net shaping and glyph rasterization of the embedded Inter font), so the preview, the timeline
thumbnails and exports all show real frames.

## Code

- `Model/` — pure C#, no UI: the immutable project (`Project`, `Track`, `Clip`, `MediaAsset`, `CanvasSettings`), the
  edit operations with validation (`Edits`), snapshot undo with gesture coalescing (`EditHistory`), snapping, timeline
  scale and timecodes, and the demo project.
- `Media/` — BGRA frames and raster operations, generators, the `Compositor`, ffmpeg glue (`Ffmpeg`), preview media
  services and caches (`MediaLibrary`), title text masks (`TextMasks`) and the `Exporter`.
- `Audio/` — the sound output: `IAudioSink` and its PulseAudio, waveOut and AudioQueue implementations
  (`AudioOutput.TryOpen` picks one), the `AudioMixer` shared with export, the `AudioRingBuffer` and `AudioPlayback`
  (the producer/consumer and the audio clock).
- `Model/ProjectFile.cs` — the `.vproj` format.
- `Views/` — the editor window (`EditorView`, split by area: document commands, media bin, preview and toolbar,
  inspector, timeline, export) and the editor's own icons. Controls come from `samples/Shared`: the inspector's tabs
  are `Controls.Pivot` (a Fluent pivot on Windows, a segmented control on macOS) and the export dialog is
  `Controls.Dialog(layout: DialogLayout.Form)`.
- The preview is one `RenderImage` per preview size: each new frame is composited straight into its pixels and
  marked changed (`MarkPixelsChanged`), so playback re-uploads into the same atlas tile and doesn't allocate.
- Tests: `tests/Gpui.Samples.VideoEditor.Tests` (model, media, export, project files, audio mixing/ring buffer/clock
  with a fake sink, drops, the close prompt, both styles, and the window driven through simulated mouse and keyboard
  input on the test platform).

## Platform status

Linux is validated: headless tests and screenshots, the window under Xvfb, and sound through PulseAudio (checked
against a null sink's monitor). The waveOut (Windows) and AudioQueue (macOS) outputs compile but are **untested**, as
are the native open/save panels and drag and drop there.

## What was ported from Cut

From [Cut](https://github.com/yakushevhk/Cut) (MIT, see [NOTICE.md](NOTICE.md)): the project model (canvas, track
kinds, clips with source in-points and transforms, the media pool as the bin), the editing commands and their rules
(`MoveClip`, `TrimClip` moving the source in-point with the start edge, `SplitClip`, `DeleteClip`, `RippleDeleteClip`,
`first_free_start` placement, overlap validation that rejects an edit instead of corrupting the project), the
whole-project snapshot undo with coalescing keys, snapping to clip edges and the playhead, and driving `ffmpeg` /
`ffprobe` as command-line tools with raw frames on pipes.

Left out: Cut's effects, masks, blend modes, keyframes, transitions, speed ramps, motion tracking, captions,
interchange formats (EDL, FCPXML, OTIO), proxies, markers and the GPU (wgpu) renderer. The project file format is this
sample's own JSON, not Cut's. The look is the shared theme (macOS or Windows 11) instead of Cut's black studio theme.
