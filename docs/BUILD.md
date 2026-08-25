# 构建与交付

## 一键构建

在 Windows PowerShell 中进入项目根目录后执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1
```

脚本会完成以下工作：

1. 下载并校验固定版本的 ASP.NET Core 8 运行时、FFmpeg、Temurin JDK 17、Android Command-line Tools 和 Gradle Wrapper。
2. 安装 Android API 36 与 Build Tools 36.0.0。
3. 运行全部 Windows 和 Android 单元测试以及 Android Lint。
4. 发布自包含 Windows x64 程序，并构建 Debug/Release Android APK。
5. 生成 Windows ZIP、可安装 Debug APK、未签名 Release APK 和 SHA-256 清单。

首次构建需要互联网下载工具与 Maven/NuGet 依赖；软件实际投屏时不需要互联网。工具缓存在 `.tools/`，构建产物写入 `artifacts/`。

项目路径可以包含中文。脚本会在构建期间创建一个空闲的临时盘符映射，让 Android/Gradle 使用纯 ASCII 路径，并在结束后移除该映射。

## 构建要求

- Windows 10/11 x64。
- PowerShell 5.1 或更高版本。
- 可用的 .NET SDK，能够构建 `net8.0` 和 WPF 项目。
- 首次下载约需要数百 MB 空间；Windows 自包含交付包解压后约 300 MB。

固定工具版本与校验值保存在以下脚本中：

- `scripts/bootstrap-dotnet.ps1`
- `scripts/bootstrap-ffmpeg.ps1`
- `scripts/bootstrap-android.ps1`
- `src/android/gradle/wrapper/gradle-wrapper.properties`

FFmpeg 使用 LGPL shared 构建；许可证和来源随 Windows 交付包保存在 `third-party/`。

## 交付文件

```text
artifacts/
├─ BorayMstsc-Windows-x64.zip
├─ android/
│  ├─ BorayMstsc-debug.apk
│  └─ BorayMstsc-release-unsigned.apk
├─ windows/
│  ├─ BorayMstsc.exe
│  ├─ ffmpeg/
│  └─ third-party/
└─ checksums.sha256
```

`BorayMstsc-debug.apk` 使用 Android 自动生成的 Debug 证书签名，可以直接安装测试。`BorayMstsc-release-unsigned.apk` 未签名，正式分发前必须使用自己的安全密钥签名；不要把签名私钥或密码提交到仓库。

## 校验交付文件

```powershell
Get-Content .\artifacts\checksums.sha256
Get-FileHash .\artifacts\android\BorayMstsc-debug.apk -Algorithm SHA256
Get-FileHash .\artifacts\BorayMstsc-Windows-x64.zip -Algorithm SHA256
```

输出应与 `checksums.sha256` 中对应条目一致。

## 分端验证命令

Windows：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-dotnet.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-ffmpeg.ps1
$localHost = (Resolve-Path .\.tools\dotnet8\dotnet.exe).Path
dotnet test .\LanScreen.sln --configuration Release -- "RunConfiguration.DotNetHostPath=$localHost"
dotnet publish .\src\windows\LanScreen.Server\LanScreen.Server.csproj --configuration Release --runtime win-x64 --self-contained true
```

Android 项目位于中文路径时，建议直接使用一键脚本。若项目位于纯 ASCII 路径，可执行：

```powershell
$env:JAVA_HOME = (Resolve-Path .\.tools\jdk17).Path
$env:ANDROID_SDK_ROOT = (Resolve-Path .\.tools\android-sdk).Path
$env:ANDROID_HOME = $env:ANDROID_SDK_ROOT
Push-Location .\src\android
.\gradlew.bat testDebugUnitTest lintDebug assembleDebug assembleRelease --no-configuration-cache
Pop-Location
```
