# Windows setup notes

Two Windows-specific problems cost us hours; both are documented here so they don't cost
them again.

## 1. `adb devices` is empty although Device Manager looks fine

### Symptom

```
> adb devices
List of devices attached          <- empty, not "unauthorized"

PS> Get-PnpDevice | ? FriendlyName -eq 'ADB Interface'
Status  Class      FriendlyName   InstanceId
------  -----      ------------   ----------
OK      USBDevice  ADB Interface  USB\VID_12D1&PID_107E&MI_02\...
```

The phone is in "USB debugging" mode, the composite device exposes a healthy `ff/42/01`
interface, but adb still sees nothing.

### Cause

adb's Windows backend enumerates device interfaces by a fixed GUID:

```
{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}   // ANDROID_USB_CLASS_ID
```

AOSP's `adbd` advertises that GUID in its MS OS descriptor, so Windows binds `winusb.inf`
and registers the interface. Some OEM builds (Huawei / HarmonyOS confirmed) advertise a
different GUID or none at all: Windows still auto-binds the generic `winusb.inf`
(`USB\MS_COMP_WINUSB`), the device looks healthy, but **no `DeviceInterfaceGUIDs` value is
written** and therefore no interface exists for adb to open.

Check:

```powershell
Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Enum\$instanceId\Device Parameters"
# DeviceInterfaceGUIDs missing -> this is the bug
```

### Fix

Run elevated:

```powershell
.\tools\fix-adb-driver.ps1
```

It writes `DeviceInterfaceGUIDs = {F72FE0D4-...}` (REG_MULTI_SZ) into the device instance's
`Device Parameters`, restarts the device node with `pnputil /restart-device`, then retries
`adb devices`. The phone must be unlocked to accept the "Allow USB debugging" prompt.

Notes:

- The fix is bound to the **USB port** the phone was on (the instance id encodes the port).
  Moving the cable may require running the script again.
- It is safe to re-run; it is idempotent.
- Reinstalling the driver from Device Manager wipes it — re-run afterwards.
- Devices that do advertise the GUID (Pixel, Samsung, most AOSP builds) need none of this.

## 2. Wireless debugging

### Huawei / Honor: adbd leaves TCP mode when the cable is unplugged

Symptom: `adb tcpip 5555` succeeds, `adb connect <ip>:5555` works, but the moment the USB
cable is pulled the port stops answering (`connection refused`, not a timeout) and the
mirror dies.

This is a platform behaviour, not a Portglass bug: on these ROMs adbd is torn down when the
USB gadget disconnects, so the TCP listener goes with it. The fix is a developer option:

1. Settings → System & updates → Developer options
2. enable **「仅充电模式下允许 ADB 调试」** (Allow ADB debugging in charge-only mode)
3. disable **「连接 USB 时总是提示」** (Always prompt when connecting to USB)
4. set the USB mode to **「仅充电」** (charge only), plug in, press <kbd>⇄</kbd>, unplug

If the option is unavailable, there is no cable-free path on that ROM without root —
`persist.adb.tcp.port` needs root, and Android 11 wireless debugging (which does survive a
reboot) is hidden on EMUI.

### Option A — `adb tcpip` (works everywhere)In the app, press the <kbd>⇄</kbd> button in the status bar: it reads the phone's Wi-Fi
address, runs `adb tcpip 5555`, then `adb connect <ip>:5555`, and only switches the mirror to
the network endpoint if the connect actually succeeded. On client-isolated Wi-Fi it reports
the failure and leaves the USB session untouched.

The same thing by hand:

```powershell
adb tcpip 5555          # needs one USB session, resets on reboot
adb connect 192.0.2.10:5555
adb devices
adb usb                 # switch back to USB
```

The device then listens on `[::]:5555`.

### Option B — Android 11+ pairing (TLS)

Developer options → Wireless debugging → Pair device with pairing code, then

```powershell
adb pair 192.0.2.10:<pairing-port>   # enter the 6-digit code
adb connect 192.0.2.10:<connect-port>
```

**Not available on every EMUI/HarmonyOS build.** On the Mate 40 Pro used for testing
(`EmotionUI_14.2.0`, SDK 31) `dumpsys package com.android.settings` has no wireless-debugging
activity, so only option A works. The global setting `adb_wifi_enabled` exists but is inert
without the UI.

### Option C — over a VPN (debug from anywhere)

`adb` needs an inbound TCP path to the phone; behind carrier NAT there is none, so use an
overlay network (Tailscale / ZeroTier / WireGuard) on both ends:

```powershell
tailscale up                      # both devices, same tailnet
adb tcpip 5555                    # one USB session
adb connect 100.x.y.z:5555        # from any network
```

Security:

- Port 5555 is **plaintext and unauthenticated at the transport level** (adb still requires
  the host's RSA key to be authorized on the device). Never expose it to the internet —
  ADB.Miner (2018) scanned for open 5555 and mined on infected boxes.
- Restrict access with tailnet ACLs, or use an SSH reverse tunnel with key auth instead.

### Option D — cable-free, same location only

Phone hotspot + `adb connect <phone-gateway-ip>:5555`. Bypasses client-isolated Wi-Fi
(e.g. apartment/guest networks) but obviously requires the PC to be next to the phone.

## 3. Lock screen

Android blocks **all** injected input while a secure keyguard is showing, and
`adb shell wm dismiss-keyguard` is refused (`secure=true` in `dumpsys window`). That is why a
mirror window cannot type your PIN: the restriction is in the OS, and scrcpy has the same
limit.

What Portglass does:

- sends `KEYCODE_WAKEUP` when a session starts, so at least the screen turns on
- reads `mDreamingLockscreen` from `dumpsys window` and prefixes the status bar with
  "已锁屏（请在手机上解锁）", re-checking every few seconds so the hint clears itself after
  you unlock the phone by hand

Ways to avoid the situation on the device side: Smart Lock (trusted device or location), no
lock screen at all, or keep the cable in so `stay_awake` holds the screen on.

## 4. Toolchain

| Tool | Version used | Notes |
|---|---|---|
| .NET SDK | 8.0.428 | `dotnetcli.azureedge.net` was the only reachable fast mirror |
| adb | 37.0.1 | ship `AdbWinApi.dll` + `AdbWinUsbApi.dll` alongside |
| scrcpy-server | 5.0.1 | sha256 `764eb6f7…e53bc536` |
| ffmpeg | 7.1 | decode verification only |

Corporate/China networks: `builds.dotnet.microsoft.com` timed out (>1200 s) while
`dotnetcli.azureedge.net` served at ~7 MB/s; the official `dotnet-install.ps1` uses
`Invoke-WebRequest`, which ignores `HTTP_PROXY` env vars on PowerShell 5.1 — download the
zip with `curl` instead.
