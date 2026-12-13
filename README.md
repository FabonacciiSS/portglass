# PortholeWin (working name)

A Windows port of [Porthole](https://github.com/wangzan101/Porthole) — a native Android
screen-mirroring and control app. Upstream is macOS-only (AppKit / VideoToolbox / Metal);
this fork rebuilds the client for Windows.

> **Name is temporary.** The upstream is Apache-2.0, whose trademark clause does not allow
> reusing the "Porthole" name or logo for a derived product. A new name will be picked
> before the first public release. Protocol and design credit stays with Porthole and scrcpy.

## Status

Early prototype. The wire protocol is validated end-to-end against a real device; no UI yet.

| Piece | State |
|---|---|
| adb push / reverse / server spawn | ✅ working (`tools/spike.py`) |
| Video stream parsing (session / config / key / PTS) | ✅ working |
| H.264 decode check via ffmpeg | ✅ working (652×1440, Constrained Baseline) |
| C# protocol core (`VideoHeader`, `Scid`, `VideoStreamFramer`) | ✅ 31 unit tests green |
| H.264 decode via libavcodec (D3D11VA + software) | ✅ 39/39 packets decoded from a real capture |
| Live session in C# (push → reverse → spawn → handshake) | ✅ working against a real device |
| Avalonia window showing live frames | ✅ MVP |
| Input forwarding (touch, scroll, keys, back/home/recents, Ctrl+V paste) | ✅ verified on device |
| Multi-device, wireless, tray, settings | ⬜ not started |

Verified against: **HUAWEI Mate 40 Pro (OCE-AN10), HarmonyOS 4 / Android 12 base (SDK 31)**,
over USB on Windows 11.

## Layout

```
src/            C# projects
  PortholeWin.Core/      protocol: VideoHeader, Scid, VideoStreamFramer
  PortholeWin.Adb/       adb wrapper, scrcpy server session (push/reverse/spawn/handshake)
  PortholeWin.Media/     libavcodec decoder (D3D11VA + software), BGRA frames
  PortholeWin.App/       Avalonia window showing the live mirror
  PortholeWin.Probe/     console tool: replay a capture or stream live, no UI
tests/          PortholeWin.Core.Tests (31 xunit tests)
tools/          spike.py, driver helper, vendor fetcher, run-app.ps1
docs/           protocol notes, decoding notes, Windows setup notes
vendor/         adb.exe, scrcpy-server.jar, ffmpeg DLLs (gitignored, fetched by script)
```

## Quick start (protocol spike)

Requires Python 3.10+, an authorized USB device, and ffmpeg on PATH.

```powershell
.\tools\fetch-vendor.ps1          # downloads adb + scrcpy-server 5.0.1 into vendor/
python tools\spike.py --seconds 8
```

Expected output:

```
设备    HUAWEI OCE-AN10  Android/HarmonyOS 12 (SDK 31)  arm64-v8a
5/6 等待视频/控制通道 …
      设备名='OCE-AN10'  codec=h264
6/6 采集 8s 视频流 …
      session packet: 652x1440
解码验证  成功，产出 3 帧
```

## Run the app

```powershell
.\tools\fetch-vendor.ps1          # adb + scrcpy-server
# FFmpeg shared DLLs go to vendor\ffmpeg\bin (see docs/decoding.md)
.\tools\run-app.ps1               # builds and launches the Avalonia window
```

Plug in a phone with USB debugging authorized; the window connects to the first online
device and starts mirroring.

## Package a build

```powershell
.\tools\publish.ps1 -Zip
```

Produces `publish\PortholeWin\` (~230 MB, self-contained — no .NET install needed) and
`publish\PortholeWin-win-x64.zip` (~99 MB). The script copies `vendor\` next to the exe,
because the app resolves adb, the scrcpy jar and the FFmpeg DLLs relative to its own
directory.

## Icon

`assets\app.ico` (7 sizes, 16-256) is generated from code by `tools\make-icon.ps1` and
embedded both in the exe and in the window chrome.

The mark is drawn from primitives: a black disc with eight white dots on its band, a black
phone, and a ring on the screen (the porthole). It is a code rebuild of the concept in
`C:\Users\SSS\Downloads\Win-Andriod.png`, not a downscale of that bitmap — the eight dots
are 0.055 of the canvas, i.e. under one pixel at 16 px, and the screen ring's stroke goes
sub-pixel too. Below 32 px the generator therefore drops the dots and the ring and keeps
only the disc plus the phone silhouette, which is what actually reads in a taskbar.

It is **not** the upstream Porthole logo. Apache-2.0 covers source code, not trademarks;
reusing the name or logo of the original project is not permitted, and sharing an icon
between two implementations would also mislead users.

To use a different bitmap instead, convert it with:

```powershell
.\tools\png-to-ico.ps1 -Source path\to\art.png -Destination assets\app.ico
```

The converter resamples per size (a 2048 px source scaled straight to 16 px turns to mush)
and keeps alpha.

Useful environment variables:

| Variable | Effect |
|---|---|
| `PORTHOLE_HW=1` | use D3D11VA hardware decoding (slower while frames are read back to the CPU) |
| `PORTHOLE_SNAPSHOT=path.png` | render the window to a PNG two seconds after the first frame |
| `PORTHOLE_ADB` | explicit adb.exe path |
| `PORTHOLE_FFMPEG` | directory containing avcodec-*.dll |

Headless check without the UI:

```powershell
dotnet run --project src\PortholeWin.Probe -- --live --seconds 6 --frames 3
dotnet run --project src\PortholeWin.Probe -- --live --send-key back --seconds 2
dotnet run --project src\PortholeWin.Probe -- --live --tap 348,894 --seconds 2
```

## Controls

| Input | Sent to the device |
|---|---|
| Left click / drag | `INJECT_TOUCH_EVENT` (down / move / up) |
| Right click | `KEYCODE_BACK` |
| Middle click | `KEYCODE_HOME` |
| Wheel | `INJECT_SCROLL_EVENT` |
| Text keys | `INJECT_KEYCODE` with Shift/Ctrl/Alt/Meta translated to meta state |
| Ctrl+V | `SET_CLIPBOARD` with `paste=true` — the only practical way to type Chinese |
| Bottom-left buttons | back / home / recents |

Clicks that land on the letterbox bars are ignored rather than clamped to the edge, so you
cannot accidentally tap the phone by clicking outside the picture.

## Architecture

```
video socket ──► VideoStreamFramer ──► FfmpegVideoDecoder ──► DecodedFrame (BGRA)
                                                                    │
                                                          WriteableBitmap (UI thread)
control socket ◄── ControlMessageWriter ◄── mouse/keyboard/buttons ─┘
```

## Windows setup

Two things bite on Windows and are not obvious:

1. **Devices bound to the generic `winusb.inf` driver are invisible to adb.** adb only
   enumerates the device interface GUID `{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}`. Some OEM
   builds (Huawei/HarmonyOS confirmed) do not advertise it, so `adb devices` stays empty
   even though Device Manager shows a healthy "ADB Interface".
   Fix: `tools\fix-adb-driver.ps1` (adds the GUID, restarts the device node).
   See `docs/windows-setup.md`.

2. **Wireless debugging is not always available.** `adb tcpip 5555` needs one USB session
   first; Android 11+ pairing is missing on some EMUI builds. Details in the same doc.

## Roadmap

1. C# protocol core (`VideoStreamParser`, `ControlMessage`, `HidKeymap`, `CoordinateMapper`)
   ported from Porthole's Swift `PortholeCore`, with unit tests.
2. Avalonia window + FFmpeg (D3D11VA) decode + D3D11 render.
3. Input forwarding (touch, scroll, keyboard, clipboard).
4. Multi-device, reconnect state machine, first-frame watchdog.
5. Wireless (`adb connect`), tray, settings, MSIX packaging.

## License

Apache-2.0, inherited from upstream. See `LICENSE`.
