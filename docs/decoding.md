# Video decoding on Windows

## Stack

| Piece | Choice | Why |
|---|---|---|
| Decoder | libavcodec (FFmpeg 8.1, LGPL shared build) | one API for h264/h265/av1, both hardware and software paths |
| Bindings | `FFmpeg.AutoGen` 8.1.0 | complete generated bindings, no hand-written struct layouts |
| Demuxer | none | scrcpy already gives us framed access units; libavformat would only add buffering |
| Output | BGRA | what `DXGI_FORMAT_B8G8R8A8_UNORM` and Avalonia `WriteableBitmap` expect |

DLLs live in `vendor/ffmpeg/bin` (gitignored, fetched by `tools/fetch-ffmpeg.ps1`). The
decoder resolves them by walking up from the executable looking for `vendor/ffmpeg/bin`, or
via `PORTGLASS_FFMPEG`.

### Which DLLs are actually needed

| Library | Size | Why |
|---|---|---|
| `avcodec-62.dll` | 89.5 MB | the decoder itself |
| `avutil-60.dll` | 2.9 MB | core helpers, required by everything |
| `swscale-9.dll` | 12.4 MB | NV12/yuv420p → BGRA |
| `swresample-6.dll` | 0.7 MB | **not called directly**, but the shared `avcodec` build links against it |

`avformat`, `avfilter` and `avdevice` are not shipped: the app never calls them, and
`avformat` alone is 19 MB. Removing `swresample` instead breaks every decode call with a bare
`NotSupportedException`, because the DLL load fails at `avcodec_find_decoder` time — that is
how the dependency was discovered.

## Verified

Capture: HUAWEI Mate 40 Pro, 652×1440, h264 Constrained Baseline, 39 packets / 5.98 s.

```
decoder  h264  hw=d3d11va
session  652x1440
frames   39          (39 packets, 1 config)
span     5.98s  ~6.5 fps
```

Visual check of the decoded PNGs: orientation correct (status bar top, dock bottom), no
channel swap, no chroma artifacts, full-frame geometry.

## Measured cost per packet

| Path | ms/packet | Notes |
|---|---|---|
| Software | **3.83** | yuv420p → `sws_scale` → BGRA |
| D3D11VA | **8.57** | decode on GPU, then `av_hwframe_transfer_data` back to CPU + `sws_scale` |

### Hardware is slower here — and that is expected

The measured hardware path still round-trips every frame through system memory:

```
GPU decode → ID3D11Texture2D → av_hwframe_transfer_data (GPU→CPU) → NV12 → sws_scale → BGRA
```

The transfer costs more than decoding a 652×1440 frame in software. Hardware only pays off
when the frame is **never** read back — i.e. the renderer samples the D3D11 texture directly.

## Decision

- **MVP: software decode.** Simpler, faster on the readback path, no GPU texture lifetime to
  manage. 3.8 ms/frame leaves plenty of headroom for a 60 fps UI thread budget.
- **The Avalonia app therefore defaults to software decoding.** Measured live in the window:
  `652×1440 · 13.0 fps · 解码 5.8 ms/包` with software vs `12.3 ms/包` with D3D11VA.
  Set `PORTGLASS_HW=1` to force the hardware path for experiments.
- **Later: zero-copy D3D11 render.** Keep the `AVFrame`'s `ID3D11Texture2D` (in
  `frame->data[0]`, index in `data[1]`), hand it to the compositor, skip BGRA entirely.
  That is where the 8.57 ms disappears.

The `--software` flag on `Portglass.Probe` exists to reproduce both measurements.

## Gotchas hit while building this

1. **Config packets are not access units.** scrcpy sends SPS/PPS as a separate 30-byte
   packet. Feeding it alone to `avcodec_send_packet` returns `AVERROR_INVALIDDATA`
   (`-1094995529`) and libavcodec logs `no frame!`. Hold the config bytes and prepend them
   to the next frame's payload.
2. **Hardware frames are not pixel buffers.** For `AV_PIX_FMT_D3D11`, `data[0]` is an
   `ID3D11Texture2D*` and `data[1]` is the array index, not a pointer to samples. Anything
   that assumes `data[0]` is BGRA/NV12 will crash.
3. **`AVFrame->pts` can be `AV_NOPTS_VALUE`.** Fall back to the PTS from the scrcpy header,
   otherwise timestamps become garbage.
4. **`sws_getContext` is expensive** — create it once per resolution, and recreate it when a
   session packet reports a new size.
5. **FFmpeg.AutoGen 8.1.0 does not expose `SWS_BILINEAR` or
   `AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX` as constants.** They are spelled out in
   `FfmpegVideoDecoder` with comments referencing the C headers.
