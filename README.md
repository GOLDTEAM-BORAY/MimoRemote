# BorayMstsc

把 Windows 笔记本主屏幕通过手机热点形成的局域网投到 Android 手机。手机端只观看，不支持鼠标、键盘或触控反向控制。

默认画质为 1920 × 1080、15 FPS、约 6 Mbps。系统使用 H.264、WebSocket 和 Android `MediaCodec`，允许少量延时并优先保持文字清晰。

## 直接使用

1. 将 [BorayMstsc-Windows-x64.zip](artifacts/BorayMstsc-Windows-x64.zip) 解压到独立文件夹。电脑先连接自己的手机热点，并在 Windows 当前 Wi-Fi 属性中把“网络配置文件类型”设为“专用网络”，然后运行 `BorayMstsc.exe`。
2. 点击“开始投屏”。Windows 首次询问防火墙权限时，只允许“专用网络”，不要允许公共网络。
3. 在 Android 手机安装 [BorayMstsc-debug.apk](artifacts/android/BorayMstsc-debug.apk)，输入电脑端显示的 IPv4、端口 `51900` 和六位配对码，然后点击“开始观看”。

关闭 Windows 主窗口只会隐藏到系统托盘；要真正退出，请使用托盘菜单中的“退出”。手机 App 进入后台会主动断开，返回后需要重新连接。

## 网络与安全边界

- 视频在手机热点局域网内直接传输，不依赖云服务器，也不需要移动数据或互联网。
- 应用层没有额外加密。请为手机热点设置 WPA2/WPA3 强密码，并且只允许可信设备连接。
- 六位配对码每次启动 Windows 程序都会更新；五次错误尝试会限制该来源 60 秒。
- 会话令牌只保存在内存中，不保存配对码、视频画面或屏幕截图。

## 当前范围

- Windows 10/11 x64；Android 8.0（API 26）及以上。
- 单个主显示器、单个 Android 观看端、无音频。
- 不含公网穿透、云中继、录制、文件传输、剪贴板同步和开机自启。

源码结构、构建命令和验证记录分别见 [BUILD.md](docs/BUILD.md) 与 [TESTING.md](docs/TESTING.md)。
