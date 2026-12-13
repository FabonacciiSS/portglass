#!/usr/bin/env python3
"""Porthole-Win 协议验证 spike。

不依赖 UI，只验证一条链路是否在目标手机上跑得通：
    adb push -> 本地监听 -> adb reverse -> spawn scrcpy-server -> accept
    -> 读设备名/codec -> 读帧 -> 落盘 annex-b（可用 ffmpeg 解码验证）

用法：
    python tools/spike.py                    # 自动挑一台在线设备
    python tools/spike.py --serial ABC123    # 指定设备
    python tools/spike.py --seconds 8        # 采集时长
    python tools/spike.py --codec h265
"""

from __future__ import annotations

import argparse
import os
import shutil
import socket
import struct
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VENDOR = ROOT / "vendor"
SCRCPY_VERSION = "5.0.1"
REMOTE_JAR = "/data/local/tmp/scrcpy-server.jar"

CODEC_H264 = 0x68323634  # "h264"
CODEC_H265 = 0x68323635  # "h265"


def log(msg: str) -> None:
    print(msg, flush=True)


def find_adb() -> Path:
    for p in (VENDOR / "adb.exe", VENDOR / "adb", Path(shutil.which("adb") or "")):
        if p and Path(p).exists():
            return Path(p)
    sys.exit("找不到 adb：放到 vendor/adb.exe 里，或把 platform-tools 加进 PATH")


def adb(args: list[str], serial: str | None = None, timeout: int = 60) -> tuple[int, str]:
    exe = find_adb()
    cmd = [str(exe)] + (["-s", serial] if serial else []) + args
    p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout, errors="replace")
    return p.returncode, (p.stdout or "") + (p.stderr or "")


def list_devices() -> list[tuple[str, str]]:
    rc, out = adb(["devices", "-l"])
    if rc != 0:
        sys.exit(f"adb devices 失败：{out}")
    devs: list[tuple[str, str]] = []
    for line in out.splitlines()[1:]:
        line = line.strip()
        if not line or line.startswith("*"):
            continue
        parts = line.split()
        if len(parts) >= 2:
            devs.append((parts[0], parts[1]))
    return devs


def pick_device(want: str | None) -> str:
    devs = list_devices()
    if not devs:
        sys.exit(
            "没有在线设备。请确认：\n"
            "  1) 手机已打开「USB 调试」\n"
            "  2) 插线后手机上点了「允许」\n"
            "  3) USB 连接方式为「传输文件」\n"
            f"adb 路径：{find_adb()}"
        )
    if want:
        for serial, state in devs:
            if serial == want:
                if state != "device":
                    sys.exit(f"{serial} 状态为 {state}，不是 device")
                return serial
        sys.exit(f"没找到设备 {want}，在线：{devs}")
    for serial, state in devs:
        if state == "device":
            return serial
    sys.exit(f"设备都不在 device 状态：{devs}")


def probe_device(serial: str) -> dict[str, str]:
    props = {
        "model": "ro.product.model",
        "brand": "ro.product.brand",
        "release": "ro.build.version.release",
        "sdk": "ro.build.version.sdk",
        "serialno": "ro.serialno",
        "abi": "ro.product.cpu.abi",
    }
    out: dict[str, str] = {}
    for k, prop in props.items():
        rc, txt = adb(["shell", "getprop", prop], serial, timeout=20)
        out[k] = txt.strip() if rc == 0 else "?"
    return out


class VideoStats:
    def __init__(self) -> None:
        self.packets = 0
        self.bytes = 0
        self.configs = 0
        self.keyframes = 0
        self.session_packets = 0
        self.width = 0
        self.height = 0
        self.first_pts: int | None = None
        self.last_pts: int | None = None

    def summary(self) -> str:
        span = ""
        if self.first_pts is not None and self.last_pts is not None and self.last_pts > self.first_pts:
            secs = (self.last_pts - self.first_pts) / 1_000_000
            secs = secs if secs > 0 else 0
            if secs:
                span = f"  时长≈{secs:.2f}s  帧率≈{self.packets / secs:.1f}fps"
        return (
            f"包={self.packets}  字节={self.bytes / 1024:.0f}KB  "
            f"config={self.configs}  keyframe={self.keyframes}  "
            f"session={self.session_packets}  分辨率={self.width}x{self.height}{span}"
        )


def read_exact(sock: socket.socket, n: int) -> bytes | None:
    buf = bytearray()
    while len(buf) < n:
        try:
            chunk = sock.recv(n - len(buf))
        except socket.timeout:
            return None
        except OSError:
            return None
        if not chunk:
            return None
        buf += chunk
    return bytes(buf)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--serial")
    ap.add_argument("--seconds", type=float, default=8.0)
    ap.add_argument("--codec", choices=["h264", "h265"], default="h264")
    ap.add_argument("--max-size", type=int, default=1440)
    ap.add_argument("--bit-rate", type=int, default=8_000_000)
    ap.add_argument("--max-fps", type=int, default=45)
    ap.add_argument("--out", default=str(ROOT / "build" / "spike"))
    ap.add_argument("--dump-headers", action="store_true")
    ap.add_argument("--capture-raw", action="store_true",
                    help="把完整的 12 字节头+负载原样落盘到 raw.bin，供 C# 侧回放")
    args = ap.parse_args()

    jar = VENDOR / "scrcpy-server.jar"
    if not jar.exists():
        sys.exit(f"缺少 {jar}")

    serial = pick_device(args.serial)
    info = probe_device(serial)
    log(f"设备    {info['brand']} {info['model']}  Android/HarmonyOS {info['release']} (SDK {info['sdk']})  {info['abi']}")
    log(f"序列号  {info['serialno']}")

    outdir = Path(args.out)
    outdir.mkdir(parents=True, exist_ok=True)
    h264_path = outdir / "stream.h264"
    h265_path = outdir / "stream.h265"
    stream_path = h265_path if args.codec == "h265" else h264_path
    stream_path.write_bytes(b"")

    # 1) push
    log("1/6 推送 scrcpy-server.jar …")
    rc, txt = adb(["push", str(jar), REMOTE_JAR], serial, timeout=120)
    if rc != 0:
        sys.exit(f"push 失败：{txt}")

    # 2) 本地监听（系统分配端口，只绑回环）
    log("2/6 打开本地监听 …")
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind(("127.0.0.1", 0))
    listener.listen(2)
    listener.settimeout(15)
    port = listener.getsockname()[1]
    log(f"      127.0.0.1:{port}")

    # scid 必须是 31 位以内（scrcpy 用 Integer.parseInt(value, 16) 解析）
    scid_num = int.from_bytes(os.urandom(4), "big") & 0x7FFFFFFF
    if scid_num == 0:
        scid_num = 1
    scid = f"{scid_num:08x}"
    log(f"      scid={scid}")

    # 3) reverse
    log("3/6 建立 adb reverse 通道 …")
    rc, txt = adb(["reverse", f"localabstract:scrcpy_{scid}", f"tcp:{port}"], serial, timeout=30)
    if rc != 0:
        sys.exit(f"reverse 失败：{txt}")

    # 4) spawn server
    log("4/6 启动手机端 server …")
    cmd = (
        f"CLASSPATH={REMOTE_JAR} app_process / com.genymobile.scrcpy.Server {SCRCPY_VERSION} "
        f"scid={scid} log_level=info audio=false stay_awake=true "
        f"video_codec={args.codec} max_size={args.max_size} "
        f"video_bit_rate={args.bit_rate} max_fps={args.max_fps}"
    )
    exe = find_adb()
    server = subprocess.Popen(
        [str(exe), "-s", serial, "shell", cmd],
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        errors="replace",
    )

    control_sock = None
    video_sock = None
    try:
        # 5) accept video + control
        log("5/6 等待视频/控制通道 …")
        try:
            video_sock, _ = listener.accept()
        except socket.timeout:
            log("      accept 超时，server 没有回连。server 输出：")
            try:
                server.terminate()
            except Exception:
                pass
            try:
                out = server.communicate(timeout=5)[0] or ""
            except Exception:
                out = ""
            for line in out.splitlines()[-20:]:
                log(f"        {line}")
            return 3
        try:
            control_sock, _ = listener.accept()
        except socket.timeout:
            log("      control accept 超时，先按单通道继续")
            control_sock = None

        video_sock.settimeout(10)

        name_raw = read_exact(video_sock, 64)
        if not name_raw:
            sys.exit("读设备名失败（没有画面数据）")
        device_name = name_raw.rstrip(b"\x00").decode("utf-8", "replace")
        codec_raw = read_exact(video_sock, 4)
        if not codec_raw:
            sys.exit("读 codec id 失败")
        codec_id = struct.unpack(">I", codec_raw)[0]
        codec_name = {CODEC_H264: "h264", CODEC_H265: "h265"}.get(codec_id, hex(codec_id))
        log(f"      设备名={device_name!r}  codec={codec_name}")

        # 6) 读流
        log(f"6/6 采集 {args.seconds:g}s 视频流 …")
        stats = VideoStats()
        deadline = time.time() + args.seconds
        raw_fp = None
        if args.capture_raw:
            raw_path = outdir / "raw.bin"
            raw_path.write_bytes(b"")
            raw_fp = raw_path.open("wb")
            log(f"      原始抓包 -> {raw_path}")
        with stream_path.open("ab") as fp:
            while time.time() < deadline:
                header = read_exact(video_sock, 12)
                if header is None:
                    log("      流结束或超时")
                    break
                b0 = header[0]
                if args.dump_headers and stats.packets + stats.session_packets < 8:
                    log(f"      hdr={header.hex()}  b0=0x{b0:02x}")
                if b0 & 0x80:
                    if raw_fp:
                        raw_fp.write(header)
                    w, h = struct.unpack(">II", header[4:12])
                    stats.session_packets += 1
                    stats.width, stats.height = w, h
                    if stats.height < h or stats.width < w:
                        stats.width, stats.height = w, h
                    log(f"      session packet: {w}x{h}")
                    continue
                is_config = bool(b0 & 0x40)
                is_key = bool(b0 & 0x20)
                pts = int.from_bytes(bytes([b0 & 0x1F]) + header[1:8], "big")
                size = struct.unpack(">I", header[8:12])[0]
                if size == 0 or size > 64 * 1024 * 1024:
                    log(f"      包长异常 {size}，停止")
                    break
                payload = read_exact(video_sock, size)
                if payload is None:
                    log("      读取负载失败，流结束")
                    break
                # server 发的是 annex-b；原样落盘即可被 ffmpeg 解码
                fp.write(payload)
                if raw_fp:
                    raw_fp.write(header)
                    raw_fp.write(payload)
                stats.packets += 1
                stats.bytes += size
                if is_config:
                    stats.configs += 1
                if is_key:
                    stats.keyframes += 1
                # config 包的 pts 恒为 0，不能计入时间跨度
                if not is_config:
                    if stats.first_pts is None:
                        stats.first_pts = pts
                    stats.last_pts = pts

        if raw_fp:
            raw_fp.close()

        log(f"采集结果  {stats.summary()}")
        log(f"落盘      {stream_path}  ({stream_path.stat().st_size / 1024:.0f} KB)")

        if stats.packets == 0:
            log("没有收到任何视频包")
            return 2

        # 用 ffmpeg 验证能否解码出帧
        ff = shutil.which("ffmpeg")
        if ff:
            frame_dir = outdir / "frames"
            frame_dir.mkdir(exist_ok=True)
            for old in frame_dir.glob("*.jpg"):
                old.unlink()
            rc = subprocess.run(
                [ff, "-y", "-v", "error", "-i", str(stream_path),
                 "-frames:v", "3", "-q:v", "2", str(frame_dir / "f_%02d.jpg")],
                capture_output=True, text=True, errors="replace",
            )
            made = sorted(frame_dir.glob("*.jpg"))
            if made:
                log(f"解码验证  成功，产出 {len(made)} 帧 -> {frame_dir}")
                for f in made:
                    log(f"          {f.name}  {f.stat().st_size / 1024:.0f} KB")
            else:
                log(f"解码验证  失败（rc={rc.returncode}）{(rc.stderr or '')[:300]}")
                log("          多半是编码不受支持，试试 --codec h264")
        else:
            log("本机没有 ffmpeg，跳过解码验证")

        return 0
    finally:
        if control_sock is not None:
            try:
                control_sock.close()
            except OSError:
                pass
        try:
            video_sock.close()
        except Exception:
            pass
        listener.close()
        log("清理  reverse / server …")
        adb(["reverse", "--remove", f"localabstract:scrcpy_{scid}"], serial, timeout=20)
        adb(["shell", "pkill", "-f", f"scid={scid}"], serial, timeout=20)
        try:
            server.terminate()
        except Exception:
            pass


if __name__ == "__main__":
    raise SystemExit(main())
