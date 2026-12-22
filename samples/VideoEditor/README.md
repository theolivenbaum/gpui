# Video Editor

A small timeline video editor built with the C# GPUI port: a media bin, a framed preview canvas, an inspector, and a
multi-track timeline (titles, overlay, video, audio) with real playback, editing, undo/redo and export.

![Video Editor, light](screenshot-light.png)
![Video Editor, dark](screenshot-dark.png)

```sh
dotnet run --project samples/VideoEditor                      # the demo project ("Weekend Trip")
dotnet run --project samples/VideoEditor -- clip.mp4 song.m4a # a new project with these files on the timeline
dotnet run --project samples/VideoEditor -- --no-ffmpeg       # force the fallbacks (generated media, PNG export)
dotnet run --project samples/VideoEditor -- --demo --screenshot shot.png [--dark]   # headless screenshot
```

## What it does

- **Media bin**: video, titles and audio, with thumbnails and durations. Import files (images always; video and audio
  through ffmpeg), add titles, generate clips. Drag an item onto a track, double-click it or press its **+** to add it
  at the playhead.
- **Timeline**: titles, overlay, video and audio tracks. Drag clips to move them (also to another track that takes
  them), drag their edges to trim, with snapping to clip edges and the playhead (the magnet toggles it; Shift inverts
  it while dragging) and a guide line. Split at the playhead (S), delete (⌫), ripple delete (⇧⌫). Zoom with the
  slider, ⌘/Ctrl +/−, or ⌘/Ctrl-scroll; scroll to pan. Filmstrip thumbnails for visual clips, waveforms for audio,
  hide/mute per track.
- **Playback**: a real clock. A foreground-executor timer ticks once per frame and the playhead follows the
  executor's clock (slow frames drop, they don't slow time down). Each frame is composited at the preview's
  device-pixel size; the timeline pages to keep the playhead in view. Space plays/pauses, ←/→ step a frame, ↑/↓ jump
  between edits, Home/End.
- **Inspector**: segmented Clip / Canvas tabs. Clip: position, scale, opacity (and volume for clips with sound); text,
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
- `Views/` — the editor window (`EditorView`, split by area), controls, icons and the title text field.
- Tests: `tests/Gpui.Samples.VideoEditor.Tests` (model, media, export, and the window driven through simulated
  mouse and keyboard input on the test platform).

## What was ported from Cut

From [Cut](https://github.com/yakushevhk/Cut) (MIT, see [NOTICE.md](NOTICE.md)): the project model (canvas, track
kinds, clips with source in-points and transforms, the media pool as the bin), the editing commands and their rules
(`MoveClip`, `TrimClip` moving the source in-point with the start edge, `SplitClip`, `DeleteClip`, `RippleDeleteClip`,
`first_free_start` placement, overlap validation that rejects an edit instead of corrupting the project), the
whole-project snapshot undo with coalescing keys, snapping to clip edges and the playhead, and driving `ffmpeg` /
`ffprobe` as command-line tools with raw frames on pipes.

Left out: Cut's effects, masks, blend modes, keyframes, transitions, speed ramps, motion tracking, captions,
interchange formats (EDL, FCPXML, OTIO), proxies, markers, the GPU (wgpu) renderer and project files (the project
lives in memory). There's no audio playback in the preview (GPUI has no audio output); audio is mixed into exports.
The look is the shared macOS-like theme instead of Cut's black studio theme.
