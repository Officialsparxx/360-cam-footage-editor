# 360 Footage Editor (MVP Base)

This repository now contains a lightweight desktop editor base for old 360 camera footage that can:

- import a single source clip
- show a timeline-style segment list
- split a segment at the playhead
- delete segments
- reorder segments left/right
- define 360 orientation keyframes (`time`, `yaw`, `pitch`, `roll`)
- export an edited clip through `ffmpeg`
- auto-build a compatibility preview proxy when legacy codecs (for example HEVC footage) fail to render in WPF

## Why C# (for this phase)

C# with WPF is a good base for this first version because it gets us to a usable desktop editor quickly, while still giving direct low-level control over the media pipeline through explicit `ffmpeg` filter graph generation.

## Current 360 Modes

- `Regular360`: re-orients equirectangular output (keeps 360 projection)
- `SmallWorld`: flat projection with high pitch for a tiny-planet style
- `BigWorld`: inverted tiny-planet style

## Requirements

1. Windows
2. .NET SDK 8+
3. `ffmpeg` and `ffprobe` available on `PATH`

Quick verification:

```powershell
ffmpeg -version
ffprobe -version
```

## Run

```powershell
cd .\Cam360Editor
dotnet run
```

## Notes on Keyframes

- Keyframes are interpreted as hold values between keys (step changes).
- Keyframe time is on the **edited output timeline** (not raw source timestamp).

## Preview Compatibility

On import, the app tries to create a cached H.264 preview proxy in the temp directory:

- cache path root: `%TEMP%\Cam360Editor\preview-cache`
- source export is still generated from the original clip, not the preview proxy

If `ffmpeg` is not available, the app falls back to original-stream preview.

## Next Milestones

1. Add canvas-based visual timeline with drag handles and segment thumbnails.
2. Add interactive reframing preview (live panning/tilt controls).
3. Add keyframe interpolation (linear/smooth) instead of hold-only.
4. Add multi-clip bin and true multi-track NLE behavior.
