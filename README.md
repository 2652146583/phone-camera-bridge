# 手机摄像头桥接到 OBS

Android 手机画面通过局域网传到 Windows 电脑，供 OBS 作为“浏览器”来源采集。默认使用 WebRTC 实时传输；旧版逐帧 JPEG 方式保留为兼容模式。此程序目前**尚未安装独立的 Windows 摄像头设备**。如需会议软件识别为摄像头，可在 OBS 中启动「OBS Virtual Camera」。

独立摄像头版本的实现步骤和验收标准见 [产品路线](docs/PRODUCT_PLAN.md)。

## Windows 软件版

双击 [PhoneCameraBridge.exe](dist/0.3.3/PhoneCameraBridge.exe) 即可运行。此版本为 **Windows x64** 单文件程序，不需要另外安装 Node.js 或 .NET。窗口会自动启动服务，显示手机连接地址、OBS 地址和实时画面预览。实时预览使用系统 WebView2 运行时；若缺少该运行时，窗口会显示低帧率预览，OBS 采集仍可使用。关闭窗口即停止服务。

从旧版升级时，先退出正在运行的程序，再运行 0.3.3；两个版本不能同时占用默认端口。若旧版窗口关闭后仍未退出，可在任务管理器结束旧版 `PhoneCameraBridge.exe`。新链接首次复制到手机后加入书签，以后重启软件也可继续使用。

1. 电脑和手机连接同一局域网。电脑接网线、手机接同一路由器的 Wi-Fi 也可以。如果电脑有多个网卡，在程序顶部选择手机能访问的电脑 IPv4 地址。
2. Windows 防火墙首次弹窗时，允许此程序访问**专用网络**。Android 手机浏览器打开程序显示的完整手机地址，确认这是自己电脑的局域网 IP 后，在本地证书警告页选择继续访问。允许摄像头权限，保持「WebRTC 实时」模式，点击“开始发送”。把页面加入手机书签；此后断开或重启软件，直接打开书签即可，无需重新复制地址。
3. 在 OBS 中添加“浏览器”来源，填程序显示的 OBS 地址，宽设为 `1280`、高设为 `720`。
4. 若会议软件也要使用该画面，在 OBS 点击“启动虚拟摄像头”，然后在会议软件中选择 **OBS Virtual Camera**。

手机页面需保持打开，尽量让屏幕常亮。当前版本只传视频；麦克风可直接在 OBS 中添加电脑音频输入采集。网络不稳定时可在手机页面降为 640 宽、20 FPS，或优先使用 5 GHz Wi-Fi。

## 分享给其他人

发送 [PhoneCameraBridge-0.3.3-win-x64.zip](dist/PhoneCameraBridge-0.3.3-win-x64.zip) 即可。对方解压后运行其中的 EXE，按 `Readme.txt` 设置手机和 OBS。不需要发送整个 `dist` 文件夹；其中混有旧版本和本机运行缓存。每台电脑都会自行生成证书及手机配对密钥，分享包不包含这些个人数据。需要重新生成分享包时，运行 `powershell.exe -ExecutionPolicy Bypass -File .\scripts\Build-SharePackage.ps1`。

## 从源码运行或重新打包

原来的 Node.js 原型仍可使用：安装 Node.js 20 或更新版本，在项目目录运行 `powershell.exe -ExecutionPolicy Bypass -File .\Start-Bridge.ps1`。此方式需要保持 PowerShell 窗口打开。

桌面版使用 .NET 9 SDK 构建。在项目目录运行 `powershell.exe -ExecutionPolicy Bypass -File .\scripts\Build-Desktop.ps1`，生成 `dist\PhoneCameraBridge.exe`。网页发送端位于 `public`，桌面程序源码位于 `desktop\PhoneCameraBridge`。

## 限制与排查

- 手机网页采集摄像头需要 HTTPS。软件会生成本地自签名证书，首次访问有浏览器警告。部分手机浏览器可能仍拒绝给未信任证书的网页授予摄像头权限；如遇此情况，需使用受信任的证书或开发手机原生发送端。
- WebRTC 模式默认请求 1280 宽、30 FPS，但实际帧率由手机摄像头、浏览器、Wi-Fi 和电脑解码能力决定。JPEG 兼容模式会有更高的延迟。
- 当前 Android 端是浏览器页面，尚无原生 APK、USB 传输或手机麦克风接入。真正独立的 Windows 虚拟摄像头组件也尚未完成；OBS 中的「浏览器」来源不是系统摄像头设备。
- 手机打不开地址时，检查两台设备的网络、所选 IP、Windows 防火墙的专用网络权限，以及 Wi-Fi 是否启用了客户端隔离。
- OBS 没画面时，先看软件窗口是否显示“正在接收手机画面”，再核对 OBS 来源地址。
- 电脑 IP 改变时，停止服务，选择新地址，再启动服务。桌面版证书保存在当前用户的 `%LOCALAPPDATA%\PhoneCameraBridge`；源码版保存在项目 `.local` 目录。
- 手机链接包含保存在当前 Windows 用户 `%LOCALAPPDATA%\PhoneCameraBridge\pairing-token.txt` 的配对密钥，请勿公开分享。重启软件后密钥保持不变，手机页面在电脑短暂离线后会自动重连。首次从旧版本升级仍需复制一次新地址。若电脑局域网 IP 变化，书签中的地址也需更新；可在路由器为电脑保留固定 IP。
