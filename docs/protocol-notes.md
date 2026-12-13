# scrcpy wire protocol notes (server 5.0.1)

Everything below was verified against scrcpy **v5.0.1** source and a live capture from a
HUAWEI Mate 40 Pro (HarmonyOS 4 / Android 12 base). Upstream Porthole pins the same server
version, so the layouts are identical.

## 1. Connection sequence

```
adb push vendor/scrcpy-server.jar /data/local/tmp/
listen on 127.0.0.1:0                        # OS picks a port
adb reverse localabstract:scrcpy_<scid> tcp:<port>
adb shell CLASSPATH=/data/local/tmp/scrcpy-server.jar app_process / \
    com.genymobile.scrcpy.Server 5.0.1 \
    scid=<scid> log_level=info audio=false stay_awake=true \
    video_codec=h264 max_size=1440 video_bit_rate=8000000 max_fps=45
accept() -> video socket
accept() -> control socket (10 s timeout upstream)
```

### scid constraints

`Options.parse` does `Integer.parseInt(value, 0x10)` and stores a **31-bit non-negative**
int (`scid = -1` means "pick randomly"). Therefore:

- scid is 8 lowercase hex chars, value must be `<= 0x7FFFFFFF`
- `0x9cce89be` throws `NumberFormatException` on the device — a real bug we hit

## 2. Video socket handshake

| Field | Size | Notes |
|---|---|---|
| device name | 64 bytes | UTF-8, NUL padded. Observed `OCE-AN10` |
| codec id | 4 bytes | big-endian uint32 |

Codec ids: `0x68323634` = `h264`, `0x68323635` = `h265`, `0x68323631` = `av1`
(literal ASCII "h264" / "h265" / "av1").

## 3. Packet header (12 bytes, big-endian)

Verified against `Streamer.writeFrameMeta` / `writeSessionMeta`:

```java
PACKET_FLAG_SESSION   = 1L << 63   // byte0 bit7
PACKET_FLAG_CONFIG    = 1L << 62   // byte0 bit6
PACKET_FLAG_KEY_FRAME = 1L << 61   // byte0 bit5
// pts occupies the remaining 61 bits: (byte0 & 0x1F) << 56 | bytes[1..7]
```

### Session packet (sent when the display size changes, including the first frame)

```
[0..3]  flags: 0x80000000, plus bit0 = isClientResize
[4..7]  width   (uint32 BE)
[8..11] height  (uint32 BE)
```

No payload follows. Observed: `80 00 00 00 00 00 02 8c 00 00 05 a0` → 652 × 1440.

### Media packet

```
[0..7]  ptsAndFlags (uint64 BE)
[8..11] payload size (uint32 BE)
```

Payload is raw **Annex-B** (start codes `00 00 00 01`) for h264/h265 — it can be written
straight to a `.h264` file and decoded by ffmpeg.

- config packet: `pts = 0`, `size = 30` for h264 SPS/PPS
- keyframe: `0x20` in byte0, pts = microseconds since boot
- inter frame: byte0 high bits clear, pts increases monotonically

Observed capture:

```
80 00 00 00 00 00 02 8c 00 00 05 a0   session 652x1440
40 00 00 00 00 00 00 00 00 00 00 1e   config, 30 bytes, pts 0
20 00 00 02 8f 55 e5 e1 00 01 53 51   keyframe, pts 0x28f55e5e1, 86 865 bytes
00 00 00 02 8f 56 73 32 00 00 01 e3   frame,    pts 0x28f567332, 483 bytes
```

Delta between the two pts values is `0x9751` µs ≈ 38.7 ms → ~26 fps on a mostly static
screen (scrcpy only encodes when the screen changes).

## 4. Control socket (client → device)

Control messages are a 4-byte type + type-specific big-endian fields.
Types in 5.0.1 (`ControlMessage.java`):

| # | Type | # | Type |
|---|---|---|---|
| 0 | INJECT_KEYCODE | 12 | UHID_CREATE |
| 1 | INJECT_TEXT | 13 | UHID_INPUT |
| 2 | INJECT_TOUCH_EVENT | 14 | UHID_DESTROY |
| 3 | INJECT_SCROLL_EVENT | 15 | OPEN_HARD_KEYBOARD_SETTINGS |
| 4 | BACK_OR_SCREEN_ON | 16 | START_APP |
| 5 | EXPAND_NOTIFICATION_PANEL | 17 | RESET_VIDEO |
| 6 | EXPAND_SETTINGS_PANEL | 18 | CAMERA_SET_TORCH |
| 7 | COLLAPSE_PANELS | 19 | CAMERA_ZOOM_IN |
| 8 | GET_CLIPBOARD | 20 | CAMERA_ZOOM_OUT |
| 9 | SET_CLIPBOARD | 21 | RESIZE_DISPLAY |
| 10 | SET_DISPLAY_POWER | 22 | SCAN_FILE |
| 11 | ROTATE_DEVICE | | |

Device → client messages (clipboard push, acks) arrive on the **same** control socket and
must be drained continuously, otherwise the socket buffer eventually blocks the device.

### Device → client layout (verified against `DeviceMessageWriter`)

| Message | Layout |
|---|---|
| CLIPBOARD (0) | `type(1) length(4) utf8` (max 256 KiB - 5) |
| ACK_CLIPBOARD (1) | `type(1) sequence(8)` |
| UHID_OUTPUT (2) | `type(1) id(2) length(2) data` |

Clipboard is therefore fully bidirectional: `SET_CLIPBOARD` writes the device clipboard,
and the device pushes `CLIPBOARD` whenever it changes (the server runs with
`clipboard_autosync` on by default). Ignore an incoming text that equals the one you just
pushed, or a paste will ping-pong forever.

### Byte layouts (verified against `ControlMessageReader` in 5.0.1)

All integers big-endian. A lone type byte is a whole message for `EXPAND_*`, `COLLAPSE_PANELS`,
`ROTATE_DEVICE`, `OPEN_HARD_KEYBOARD_SETTINGS`, `RESET_VIDEO`.

| Message | Layout | Size |
|---|---|---|
| INJECT_KEYCODE | `type(1) action(1) keycode(4) repeat(4) metaState(4)` | 14 |
| INJECT_TEXT | `type(1) length(4) utf8` | 5+N |
| INJECT_TOUCH_EVENT | `type(1) action(1) pointerId(8) x(4) y(4) w(2) h(2) pressure(2) actionButton(4) buttons(4)` | 32 |
| INJECT_SCROLL_EVENT | `type(1) x(4) y(4) w(2) h(2) hScroll(2) vScroll(2) buttons(4)` | 21 |
| BACK_OR_SCREEN_ON | `type(1) action(1)` | 2 |
| GET_CLIPBOARD | `type(1) copyKey(1)` | 2 |
| SET_CLIPBOARD | `type(1) sequence(8) paste(1) length(4) utf8` | 14+N |
| SET_DISPLAY_POWER | `type(1) on(1)` | 2 |

Details that are easy to get wrong:

- **pointerId is `-1` for the mouse** (`POINTER_ID_MOUSE`), and it is 8 bytes, not 4.
- **pressure** is u16 fixed point: `0xFFFF` = 1.0, `0` for the release.
- **scroll** is i16 fixed point where the server computes `value / 32768 * 16`, so one
  "unit" of scrolling is `2048`. Sending 1 would be a 1/2048 nudge and appears to do nothing.
- **screenWidth/screenHeight are u16**, so they are the *video* size, not necessarily the
  physical display size — the server scales them.
- `(w, h)` in touch/scroll must be the dimensions the video stream reported in its session
  packet, otherwise the tap lands in the wrong place.

## 5. Pitfalls worth keeping

1. **PTS units are microseconds**, not nanoseconds; values are since boot, so they can be
   large (`~1.1e10` after 3 hours of uptime).
2. **Config packets have pts = 0.** Exclude them from timing/average-fps math or you will
   compute a multi-hour span.
3. **`video_bit_rate`, not `bit_rate`** — the option was renamed in scrcpy 2.x.
4. **`stay_awake` defaults to false** on the server side; pass `stay_awake=true` explicitly.
5. **Clean up by scid only**: `adb shell pkill -f scid=<scid>`. Never `pkill -f scrcpy` —
   it kills other sessions on the same device.
6. **Reconnect after unplug is a full teardown**: reverse rule, server process, sockets,
   parser state. There is no partial recovery.
7. **Texture coordinate flip**: scrcpy renders top-down; when sampling into a D3D/Vulkan
   texture the V axis must be inverted (`1.0 - v`), or the image is upside down.
8. **The first frame may be delayed** by several hundred ms; upstream uses a first-frame
   watchdog and retries the whole session rather than showing a black window forever.

## 6. Windows-specific notes

- `adb.exe` must ship with `AdbWinApi.dll` and `AdbWinUsbApi.dll` next to it.
- adb only enumerates devices exposing device interface GUID
  `{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}`. See `windows-setup.md`.
- `adb reverse` works identically over USB and over TCP (`adb connect host:port`), so the
  protocol layer needs no changes for wireless.
