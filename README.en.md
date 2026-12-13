<div align="center">

<img src="assets/icon-256.png" alt="Portglass icon" width="128" height="128">

# Portglass

**iPhone Mirroring, but for Android on Windows.**

A native window that shows your USB-connected Android phone, live, and lets you use it with
your mouse and keyboard.

<a href="../../releases/latest/download/Portglass.exe">
  <img src="https://img.shields.io/badge/download-Windows_x64_single_exe-1D1D1F?style=for-the-badge&labelColor=3A3A3C" alt="Download for Windows">
</a>

<sub>~92 MB · the first launch unpacks the runtime locally · unsigned, so SmartScreen needs "More info → Run anyway"</sub>

<a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache_2.0-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="Apache 2.0"></a> <img src="https://img.shields.io/badge/platform-Windows_10%2F11-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="Windows 10/11"> <img src="https://img.shields.io/badge/runtime-.NET_8-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt=".NET 8"> <img src="https://img.shields.io/badge/status-prototype-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="prototype">

<sub>A tribute to <a href="https://github.com/wangzan101/Porthole">Porthole</a> — same protocol, same design, rewritten for Windows</sub>

[中文](README.md) · English

</div>

## What it is

- **Your phone, on your desktop.** Plug in a cable, the screen shows up in a native window,
  and you drive it with the mouse and keyboard instead of picking it up.
- **A real device, not an emulator.** Every tap happens on the phone in your pocket — it
  uses its own battery, its own network, its own notifications.
- **Small text stays readable.** 652×1440 at 60 fps, with software or D3D11VA decoding.
- **Clipboard goes across.** Copy Chinese on the PC, press <kbd>Ctrl</kbd>+<kbd>V</kbd> in the
  window, and it lands on the phone.

## What Portglass adds over Porthole

[Porthole](https://github.com/wangzan101/Porthole) is the macOS-native implementation this
project takes its protocol and interaction design from. Portglass builds on that with:

- **A native Windows window** — Avalonia, no browser shell, no WSL.
- **A choice of decode paths** — libavcodec software and D3D11VA hardware both work;
  measured 3.8 ms/frame at 652×1440 in software.
- **Chinese input through the clipboard** — <kbd>Ctrl</kbd>+<kbd>V</kbd> on the PC writes
  straight into the phone, without touching the phone's IME.
- **No-install distribution** — the published folder bundles the .NET runtime; unzip and run.
- **Protocol regression tests** — 62 unit tests pin the frame header, control messages and
  coordinate mapping, so changes cannot silently break them.

Thanks to the original author for open-sourcing the protocol details and the interaction
design; this project would have taken far longer without them.

## Status

A working prototype, not a shippable product.

| Capability | State |
|---|---|
| USB connect, push, reverse tunnel, spawn server | ✅ |
| Stream parsing (session / config / keyframe / PTS) | ✅ |
| H.264 decode (libavcodec, software + D3D11VA) | ✅ |
| Live native window (Avalonia + WriteableBitmap) | ✅ |
| Mouse, keyboard, back/home/recents | ✅ |
| Clipboard: PC → phone | ✅ |
| Clipboard: phone → PC | ✅ |
| Reconnect and first-frame watchdog | ✅ |
| Multi-device: device console, one window per phone | ✅ |
| Tray icon, per-device window geometry | ✅ |
| MSIX package (unsigned, `tools\build-msix.ps1`) | ✅ |

Tested on: **HUAWEI Mate 40 Pro (OCE-AN10, HarmonyOS 4 / Android 12 base, SDK 31)** at 652×1440.

## Controls

| Input | Effect |
|---|---|
| Left click / drag | tap / swipe |
| Right click | back |
| Middle click | home |
| Wheel | scroll |
| <kbd>Ctrl</kbd>+<kbd>V</kbd> | paste the PC clipboard into the phone |
| <kbd>Ctrl</kbd>+<kbd>C</kbd> | copy the phone selection back to the PC |
| Bottom <kbd>‹</kbd> <kbd>⌂</kbd> <kbd>▢</kbd> | back / home / recents |
| Bottom <kbd>⇄</kbd> | switch to wireless (adb tcpip + adb connect) |

## Requirements

- Windows 10 1809+ (tested on Windows 11)
- An Android phone with USB debugging enabled and this computer authorized (Android 5.0+;
  HarmonyOS 4 works)
- .NET 8 SDK to build; the published build needs no runtime installed

## Build and run

```powershell
.\tools\fetch-vendor.ps1    # adb + scrcpy-server 5.0.1 into vendor\
.\tools\run-app.ps1         # build and launch
```

Self-contained **single-file exe** (~92 MB):

```powershell
.\tools\publish.ps1
```

It bundles adb, scrcpy-server and FFmpeg into the exe and unpacks them to
`%LOCALAPPDATA%\Portglass\runtime` on first launch. Use `-Folder` for the old layout when
debugging.

The FFmpeg shared libraries are fetched by a script that keeps only the four DLLs the app
loads (~105 MB):

```powershell
.\tools\fetch-ffmpeg.ps1
```

## Troubleshooting

**`adb devices` is empty although Device Manager shows a healthy "ADB Interface"?**

Some OEM builds (Huawei/HarmonyOS confirmed) do not advertise the device interface GUID adb
looks for, so Windows binds the generic WinUSB driver and the device becomes invisible to adb.
Run `tools\fix-adb-driver.ps1` once. Details in [docs/windows-setup.md](docs/windows-setup.md).

**Can it work without a cable?**

Yes. Press <kbd>⇄</kbd> in the status bar: it runs `adb tcpip 5555`, connects to the phone's
Wi-Fi address, and remembers it. On the next launch, if no USB device is found, the console
tries the remembered endpoint first.

A **reboot** clears `adb tcpip` on the device. Plug the cable in once and the console
re-provisions the wireless link automatically — no button needed.

**Huawei/Honor quirk:** by default adbd leaves TCP mode when the cable is unplugged, and the
port starts refusing connections. Enable **"Allow ADB debugging in charge-only mode"** in
Developer options, turn off **"Always prompt when connecting to USB"**, and set the USB mode
to charge-only. Details in [docs/windows-setup.md](docs/windows-setup.md).

Across networks you need an overlay network such as Tailscale: run
`adb connect 100.x.y.z:5555` by hand and the console will list it like any other device.
Options compared in [docs/windows-setup.md](docs/windows-setup.md).

**Can I type my lock-screen PIN from the PC?**

No. Android refuses all injected input on a **secure** keyguard (PIN/pattern/password), and
`wm dismiss-keyguard` is rejected too (`secure=true`). scrcpy and the macOS original have the
same limit — it is an OS security boundary, not a client bug.

Portglass does what it can: it sends `KEYCODE_WAKEUP` to turn the screen on and shows
"已锁屏（请在手机上解锁）" in the status bar.

If you need to unlock remotely, the only options are on the device:

- enable Smart Lock (trusted device or location) so the phone stays unlocked when near
- set the lock screen to none (weaker security, your call)
- keep the cable connected: `stay_awake` holds the screen on while charging

**Why is hardware decoding slower than software here?**

Because frames are read back to the CPU for `WriteableBitmap`, and
`av_hwframe_transfer_data` costs more than decoding a 652×1440 frame in software. Measured
3.8 ms/frame software vs 8.6 ms/frame with D3D11VA, so software is the default. Hardware only
wins once rendering samples the D3D11 texture directly, without a readback.

**`Portglass.exe` says "You must install .NET"?**

The apphost cannot find a runtime installed outside the default location. Launch through
`tools\run-app.ps1` or set `DOTNET_ROOT`; published builds bundle the runtime.

## Roadmap

- [x] Clipboard in both directions
- [x] Multi-device: one window per phone, a console to manage them
- [x] Wireless debugging in the UI (one click; success depends on whether the router isolates clients)
- [~] Slim down FFmpeg: unused `avformat` dropped (19 MB); going further needs a custom build
- [x] First-frame watchdog and automatic reconnect
- [~] MSIX: unsigned package builds (86 MB); signing needs a certificate

## Technical notes

```
adb push scrcpy-server.jar -> adb reverse -> app_process starts the device server
        |
        +-- video socket ----> 12-byte header parser -> libavcodec -> BGRA -> WriteableBitmap
        |
        +-- control socket <--- touch / keys / scroll / clipboard (big-endian binary)
```

- Protocol, byte by byte: [docs/protocol-notes.md](docs/protocol-notes.md)
- Decode measurements and FFmpeg ABI notes: [docs/decoding.md](docs/decoding.md)
- Windows driver and wireless quirks: [docs/windows-setup.md](docs/windows-setup.md)

Layout:

```
src/Portglass.Core/   protocol: headers, scid, control messages, coordinate mapping
src/Portglass.Adb/    adb wrapper and scrcpy session (push / reverse / handshake / cleanup)
src/Portglass.Media/  libavcodec decoder producing BGRA
src/Portglass.App/    Avalonia window
src/Portglass.Probe/  CLI: replay a capture or stream live
tests/                  62 unit tests
tools/                  spike, driver fix, icon generator, packaging
```

## Contributing

Issues and pull requests are welcome. Please make sure `dotnet test` is green — the protocol
layer asserts exact bytes, so regressions surface quickly.

## The name

**Portglass** — the glass in a porthole.

Porthole is named after the round window in a ship's hull. This Windows client takes the
glass from the same window: same idea, same framing, a different screen. The icon follows
the metaphor — a riveted porthole ring, a phone inside it, and another round window on that
phone's screen.

## License

[Apache-2.0](LICENSE), same as Porthole. Third-party components and attribution are listed
in [NOTICE](NOTICE).

**On the name and icon:** Apache-2.0 licenses code, not trademarks. This project does not use
the "Porthole" name or logo; the icon is an independent drawing. It is an independent
implementation inspired by Porthole, and grateful to it.

**Credits:** [Porthole](https://github.com/wangzan101/Porthole) (protocol, connection
lifecycle and design reference), [scrcpy](https://github.com/Genymobile/scrcpy) (device
server and protocol), [FFmpeg](https://ffmpeg.org/), [Avalonia](https://avaloniaui.net/).
