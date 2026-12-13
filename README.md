<div align="center">

<img src="assets/icon-256.png" alt="Portglass 图标" width="128" height="128">

# Portglass

**把「iPhone 镜像」的体验搬到 Windows，用来操作安卓真机。**

在一台 Windows 电脑上开一个原生窗口，实时看到并操作通过 USB 连接的安卓手机。

<a href="../../releases/latest/download/Portglass.exe">
  <img src="https://img.shields.io/badge/%E4%B8%8B%E8%BD%BD-Windows_x64_%E5%8D%95%E6%96%87%E4%BB%B6-1D1D1F?style=for-the-badge&labelColor=3A3A3C" alt="下载 Windows 版">
</a>

<sub>约 92 MB · 首次运行会把运行环境解压到本地 · 未签名，SmartScreen 提示时选「更多信息 → 仍要运行」</sub>

<a href="LICENSE"><img src="https://img.shields.io/badge/%E5%BC%80%E6%BA%90-Apache_2.0-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="Apache 2.0"></a> <img src="https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows_10%2F11-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="Windows 10/11"> <img src="https://img.shields.io/badge/%E8%BF%90%E8%A1%8C%E6%97%B6-.NET_8-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt=".NET 8"> <img src="https://img.shields.io/badge/%E7%8A%B6%E6%80%81-%E5%8E%9F%E5%9E%8B-1D1D1F?labelColor=3A3A3C&color=1D1D1F" alt="原型阶段">

<sub>致敬 <a href="https://github.com/wangzan101/Porthole">Porthole</a>：沿用它的协议与设计，为 Windows 重新实现客户端</sub>

中文版 · [English](README.en.md)

</div>

## 这是什么

- **手机就在电脑上**：插上数据线，手机画面出现在一个原生窗口里，鼠标键盘直接操作，不用抬手去拿手机。
- **真机，不是模拟器**：操作发生在你裤兜里那台手机上——它耗电、走它的网络、推它的通知。
- **看得见的小字**：H.264 硬解/软解自己选，652×1440 的屏幕上连聊天界面小字都清楚。
- **剪贴板能过去**：电脑上复制一段中文，窗口里按 <kbd>Ctrl</kbd>+<kbd>V</kbd> 就粘到手机上。

## 相比 Porthole 的改进

[Porthole](https://github.com/wangzan101/Porthole) 是 macOS 上的原生实现，也是这个项目协议与交互设计的来源。Portglass 在它的基础上做了这些改动：

- **Windows 原生窗口**：Avalonia 实现，不是浏览器套壳，也不依赖 WSL。
- **解码路径可选**：libavcodec 软解与 D3D11VA 硬解都能跑，实测 652×1440 下软解 3.8 ms/帧。
- **中文输入走剪贴板**：电脑上 <kbd>Ctrl</kbd>+<kbd>V</kbd> 直接写进手机，不必碰手机输入法。
- **免安装分发**：发布目录自带 .NET 运行时，解压即用，不用先装框架。
- **协议层有回归测试**：62 个单元测试锁住帧头、控制消息和坐标换算，改动不容易悄悄改坏。

感谢原作者把协议细节与交互设计开源出来，这个项目因此少走了很多弯路。

## 当前状态

这是一个**能跑起来的原型**，不是可发布的成品。

| 能力 | 状态 |
|---|---|
| USB 连接、推包、反向隧道、拉起手机端服务 | ✅ |
| 视频流解析（会话/配置/关键帧/PTS） | ✅ |
| H.264 解码（libavcodec，软解 + D3D11VA） | ✅ |
| 原生窗口实时显示（Avalonia + WriteableBitmap） | ✅ |
| 鼠标点击/拖动/滚轮、键盘、返回/主页/多任务 | ✅ |
| 剪贴板：电脑 → 手机 | ✅ |
| 剪贴板：手机 → 电脑 | ✅ |
| 断线重连、首帧看门狗 | ✅ |
| 多设备：设备控制台 + 一窗口一台 | ✅ |
| 托盘图标、窗口尺寸/位置记忆 | ✅ |
| MSIX 包（未签名，`tools\build-msix.ps1`） | ✅ |

真机实测：**HUAWEI Mate 40 Pro（OCE-AN10，HarmonyOS 4 / Android 12 基底，SDK 31）**，652×1440。

## 快捷键

| 操作 | 效果 |
|---|---|
| 左键点击 / 拖动 | 点击 / 滑动 |
| 右键 | 返回 |
| 中键 | 主页 |
| 滚轮 | 上下滚动 |
| <kbd>Ctrl</kbd>+<kbd>V</kbd> | 把电脑剪贴板粘贴到手机（中文只能靠这条） |
| <kbd>Ctrl</kbd>+<kbd>C</kbd> | 把手机上的选中内容复制回电脑 |
| 窗口底部 <kbd>‹</kbd> <kbd>⌂</kbd> <kbd>▢</kbd> | 返回 / 主页 / 多任务 |
| 窗口底部 <kbd>⇄</kbd> | 切换到无线调试（adb tcpip + adb connect） |

## 环境要求

- Windows 10 1809 以上（Windows 11 实测）
- 一台开了「USB 调试」并授权过本机的安卓手机（Android 5.0+，HarmonyOS 4 可用）
- 构建需要 .NET 8 SDK；运行发布版不需要装 .NET

## 构建与运行

```powershell
.\tools\fetch-vendor.ps1    # 下载 adb 与 scrcpy-server 5.0.1 到 vendor\
.\tools\run-app.ps1         # 构建并启动窗口
```

打包成可下载的**单文件 exe**（约 92 MB）：

```powershell
.\tools\publish.ps1
```

它会把 adb、scrcpy-server 和 FFmpeg 打进 exe，首次运行时解压到 `%LOCALAPPDATA%\Portglass\runtime`。需要旧的目录版（便于调试）时加 `-Folder`。

FFmpeg 共享库用脚本拉取，只取需要的四个 DLL（约 105 MB）：

```powershell
.\tools\fetch-ffmpeg.ps1
```

## 常见问题

**`adb devices` 是空的，但设备管理器里「ADB 接口」正常？**

部分 OEM（华为/HarmonyOS 已确认）没有注册 adb 认的那个设备接口 GUID，Windows 用通用 WinUSB 驱动接管后就「看得见设备、adb 看不见」。跑一次 `tools\fix-adb-driver.ps1` 即可。详见 [docs/windows-setup.md](docs/windows-setup.md)。

**能不能不插线？**

可以。点状态栏的 <kbd>⇄</kbd>，它会自动完成 `adb tcpip 5555` + `adb connect`，之后拔线也能用。

地址会被记住：下次启动时如果没检测到 USB 设备，控制台会先尝试上次的无线地址。

手机**重启**会让 `adb tcpip` 失效。这时插一次线，控制台会自动重新开启无线并连回来——不需要再点按钮。

**华为/荣耀特有**：默认情况下拔掉数据线后 adbd 会退出 TCP 模式，表现是端口变成「连接被拒绝」。去「开发者选项」打开 **「仅充电模式下允许 ADB 调试」**、关掉 **「连接 USB 时总是提示」**，再把 USB 模式设为「仅充电」重试即可。详见 [docs/windows-setup.md](docs/windows-setup.md)。

跨网络（异地）需要 Tailscale 这类组网，先手工 `adb connect 100.x.y.z:5555`，控制台会把它当成一台普通设备列出来，方案对比见 [docs/windows-setup.md](docs/windows-setup.md)。

**锁屏时能在电脑上输入密码解锁吗？**

不能。Android 不允许对**安全锁屏**（PIN / 图案 / 密码）注入任何输入，`wm dismiss-keyguard` 也会被系统拒绝（`secure=true`）。scrcpy、macOS 版 Porthole 都一样，这是系统安全边界，不是客户端的缺陷。

Portglass 能做的是：自动发送唤醒（`KEYCODE_WAKEUP`）把屏幕点亮，并在状态栏提示「已锁屏（请在手机上解锁）」。

如果你的使用场景需要远程解锁，可行的方向只有：

- 开启「智能解锁」（蓝牙设备、可信地点），让手机在特定条件下保持解锁
- 把锁屏方式改为「无」（安全性下降，自行权衡）
- 插着线时 `stay_awake` 会让屏幕保持常亮，减少锁屏发生

**为什么硬解反而更慢？**

因为当前是把像素读回 CPU 再画到 `WriteableBitmap`，`av_hwframe_transfer_data` 的搬运成本超过了硬解省下的时间。实测软解 3.8 ms/帧、D3D11VA 8.6 ms/帧，所以默认走软解。等渲染改成零拷贝采样 D3D11 纹理后，硬解才会真正占优。

**`Portglass.exe` 提示「You must install .NET」？**

SDK 装在非默认目录时 apphost 找不到运行时。用 `tools\run-app.ps1` 启动，或设 `DOTNET_ROOT`；发布版自带运行时，无此问题。

## 路线图

- [x] 剪贴板双向（解析手机端推送的消息）
- [x] 多设备：一台一个窗口，控制台统一管理
- [x] 无线调试接入 UI（一键切换；能否成功取决于路由器是否隔离客户端）
- [~] 精简 FFmpeg：已去掉未使用的 `avformat`（省 19 MB）；再往下需要自行编译裁剪版
- [x] 首帧看门狗、断线自动重连
- [~] MSIX：可生成未签名包（86 MB）；签名需要证书

## 技术细节

### 实现原理

```
adb push scrcpy-server.jar → adb reverse → app_process 启动手机端服务
        │                                          │
        ├── 视频 socket ──► 12 字节帧头解析 ──► libavcodec 解码 ──► BGRA ──► WriteableBitmap
        │
        └── 控制 socket ◄── 触摸 / 按键 / 滚动 / 剪贴板（大端二进制协议）
```

协议逐字节记录在 [docs/protocol-notes.md](docs/protocol-notes.md)，解码实测数据在 [docs/decoding.md](docs/decoding.md)，Windows 环境坑位在 [docs/windows-setup.md](docs/windows-setup.md)。

### 源码与结构

```
src/Portglass.Core/   协议：帧头、scid、控制消息、坐标换算
src/Portglass.Adb/    adb 封装、scrcpy 会话（推送/反向/握手/清理）
src/Portglass.Media/  libavcodec 解码，BGRA 输出
src/Portglass.App/    Avalonia 窗口
src/Portglass.Probe/  命令行工具：回放抓包或实时串流
tests/                  62 个单元测试
tools/                  spike、驱动修复、图标生成、打包
```

### 参与贡献

欢迎 issue 和 PR。提交前请确保 `dotnet test` 全绿——协议层有逐字节断言，改动很容易被发现。

## 名称

**Portglass** = 舷窗玻璃（porthole glass）。

Porthole 取名自船舱上的圆形舷窗，这个 Windows 客户端取「同一扇窗上的玻璃」之意：同一个意象、同一个视角，只是换了一块屏幕。图标也延续了这个隐喻——外圈是带铆钉的舷窗环，中间是手机，屏幕里仍是一扇圆窗。

## 许可

[Apache-2.0](LICENSE)，与 Porthole 相同。第三方组件与出处声明见 [NOTICE](NOTICE)。

**关于名称与图标**：Apache-2.0 授权代码，不授权商标。本项目不使用 Porthole 的名称与 Logo，图标按独立概念重新绘制。它是受 Porthole 启发的独立第三方实现，在此向原作者致谢。

**致谢**：[Porthole](https://github.com/wangzan101/Porthole)（协议、连接流程与设计参考）、[scrcpy](https://github.com/Genymobile/scrcpy)（手机端服务与协议）、[FFmpeg](https://ffmpeg.org/)、[Avalonia](https://avaloniaui.net/)。
