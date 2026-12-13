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
| C# protocol core (`VideoHeader`, `Scid`, `VideoStreamFramer`) | ✅ 24 unit tests green |
| H.264 decode via libavcodec (D3D11VA + software) | ✅ 39/39 packets decoded from a real capture |
| Control channel (touch / key / clipboard) | ⬜ not started |
| Windows client (Avalonia + FFmpeg) | ⬜ not started |
| Multi-device, wireless, tray, settings | ⬜ not started |

Verified against: **HUAWEI Mate 40 Pro (OCE-AN10), HarmonyOS 4 / Android 12 base (SDK 31)**,
over USB on Windows 11.

## Layout

```
src/            C# projects
  PortholeWin.Core/      protocol: VideoHeader, Scid, VideoStreamFramer
  PortholeWin.App/       Avalonia client                [not created yet]
tests/          PortholeWin.Core.Tests (xunit)
tools/          spike.py, driver helper, vendor fetcher
docs/           protocol notes, Windows setup notes
vendor/         adb.exe + scrcpy-server.jar (gitignored, fetched by script)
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
