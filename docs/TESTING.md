# 测试与实机验收

## 自动化验证记录

验证日期：2026-08-25

| 项目 | 结果 | 证据 |
|---|---|---|
| Windows 协议测试 | PASS | 3/3，通过固定二进制向量、字节序和非法包检查 |
| Windows 核心测试 | PASS | 31/31，通过配对、限流、局域网地址、H.264 解析、主机和状态测试 |
| Android JVM 测试 | PASS | 8/8，通过连接参数、协议、连接状态和积压丢帧测试 |
| Android Lint | PASS | 0 errors；固定版本依赖存在 4 条升级提示 |
| Windows self-contained x64 publish | PASS | `LanScreen.Server.exe` 和随包 FFmpeg 已生成 |
| FFmpeg 能力检查 | PASS | 随包构建包含 `gdigrab` 与 `h264_mf` |
| Android Debug/Release APK | PASS | Debug 已签名可安装；Release 已生成但未签名 |
| APK 元数据 | PASS | 包名 `com.boray.lanscreen`、minSdk 26、targetSdk 36、启动 Activity 正确 |
| Debug APK 签名 | PASS | `apksigner verify` 通过 APK Signature Scheme v2 |
| SHA-256 清单 | PASS | `artifacts/checksums.sha256` 已生成 |

Windows 桌面冒烟检查已确认交付目录中的程序可启动，主窗口标题为“局域网投屏”、进程响应正常，窗口关闭后程序保留在托盘，以及退出测试后没有残留的 `ffmpeg.exe` 子进程。由于本次环境的桌面自动化连接不可用，没有生成窗口截图或完成基于截图的视觉验收。

## Android 实机状态

`NOT RUN — no connected Android device`

`adb devices -l` 未发现设备，因此不能把 JVM 测试或 APK 构建当作真机解码、热点网络或 30 分钟稳定性验收。

## 真机安装

手机开启“开发者选项”和 USB 调试并连接电脑后执行：

```powershell
.\.tools\android-sdk\platform-tools\adb.exe devices -l
.\.tools\android-sdk\platform-tools\adb.exe install -r .\artifacts\android\LanScreen-debug.apk
```

也可以把 APK 复制到手机后手动安装。Android 可能要求临时允许当前文件管理器“安装未知应用”。

## 热点实机验收清单

测试拓扑：Android 手机开启热点，Windows 笔记本连接该热点；Windows 仅使用一个主显示器。

| 验收项 | 操作与通过标准 | 当前结果 |
|---|---|---|
| 基本连接 | Windows 点击“开始投屏”，手机输入显示的 IP、51900 和六位码，进入播放页 | NOT RUN |
| 清晰度 | Windows 桌面文字、浏览器和常用软件界面在手机横屏可辨认 | NOT RUN |
| 画面参数 | 默认 1920 × 1080、15 FPS、目标码率约 6 Mbps | NOT RUN |
| 只读边界 | 手机触摸只显示/隐藏控制栏，不影响电脑鼠标键盘 | NOT RUN |
| 比例与旋转 | 横竖屏切换后完整保留画面比例，无拉伸 | NOT RUN |
| 无互联网 | 关闭手机移动数据、保持热点开启，投屏仍持续工作 | NOT RUN |
| 错误配对码 | 错误码无法观看；同一来源五次错误后被限制 60 秒 | NOT RUN |
| 单观看端 | 第二台手机连接时显示“已有其他手机正在观看” | NOT RUN |
| 热点中断 | 关闭热点后 App 明确显示断开；恢复热点后可重新配对 | NOT RUN |
| 后台释放 | App 切到后台后连接关闭，Windows 回到等待状态 | NOT RUN |
| 托盘生命周期 | 关闭 Windows 主窗口后继续运行；托盘“退出”后服务和 FFmpeg 全部结束 | NOT RUN |
| 30 分钟稳定性 | 连续观看 30 分钟，无中断、持续延时增长或明显内存泄漏 | NOT RUN |

30 分钟测试期间建议每 5 分钟记录 Windows `LanScreen.Server.exe`/`ffmpeg.exe` 的 CPU 和工作集，以及 Android App 的内存。任何解码错误、持续花屏、延时单向增长或进程残留都应判定为失败并保留时间点和日志。

## 防火墙与日志检查

- 连接可信手机热点后，先把 Windows 当前 Wi-Fi 的“网络配置文件类型”设为“专用网络”；防火墙首次提示只选择“专用网络”。程序不会关闭防火墙或自动开放公共网络。
- Android 和 Windows 的诊断信息不得包含完整会话令牌、屏幕截图或视频负载。
- 应用层视频流未额外加密，安全性依赖手机热点 WPA2/WPA3 和六位配对码；不要在开放热点使用。
