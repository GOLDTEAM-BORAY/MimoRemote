[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$mappedDrive = $null

function Invoke-Checked {
    param(
        [Parameter(Mandatory)][string]$Executable,
        [Parameter()][string[]]$Arguments = @()
    )

    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable failed with exit code $LASTEXITCODE."
    }
}

function Test-AsciiPath {
    param([Parameter(Mandatory)][string]$Path)
    return $Path -cmatch '^[\x00-\x7F]+$'
}

function New-AsciiDriveMapping {
    param([Parameter(Mandatory)][string]$Target)

    foreach ($code in [int][char]'Z'..[int][char]'T') {
        $drive = ([char]$code).ToString() + ':'
        if (-not (Test-Path -LiteralPath ($drive + '\'))) {
            Invoke-Checked -Executable 'subst.exe' -Arguments @($drive, $Target)
            return $drive
        }
    }
    throw 'No free drive letter from T: through Z: is available for the Android ASCII-path build.'
}

function Assert-ProjectChildPath {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$Path
    )

    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $pathFull = [IO.Path]::GetFullPath($Path)
    if (-not $pathFull.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to modify a path outside the project: $pathFull"
    }
}

try {
    $buildRoot = $projectRoot
    if (-not (Test-AsciiPath -Path $projectRoot)) {
        $mappedDrive = New-AsciiDriveMapping -Target $projectRoot
        $buildRoot = $mappedDrive + '\'
        Write-Output "Android build uses temporary ASCII path $buildRoot"
    }

    Invoke-Checked -Executable 'powershell.exe' -Arguments @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        (Join-Path $buildRoot 'scripts\bootstrap-dotnet.ps1')
    )
    Invoke-Checked -Executable 'powershell.exe' -Arguments @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        (Join-Path $buildRoot 'scripts\bootstrap-ffmpeg.ps1')
    )
    Invoke-Checked -Executable 'powershell.exe' -Arguments @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        (Join-Path $buildRoot 'scripts\bootstrap-android.ps1'),
        '-LocalPropertiesSdkRoot', (Join-Path $projectRoot '.tools\android-sdk')
    )

    $required = @(
        (Join-Path $buildRoot '.tools\dotnet8\dotnet.exe'),
        (Join-Path $buildRoot '.tools\ffmpeg\ffmpeg.exe'),
        (Join-Path $buildRoot '.tools\jdk17\bin\java.exe'),
        (Join-Path $buildRoot '.tools\android-sdk\platform-tools\adb.exe')
    )
    $missing = $required | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) }
    if ($missing) {
        throw "Missing bootstrapped tools: $($missing -join ', ')"
    }

    $artifactRoot = Join-Path $buildRoot 'artifacts'
    $windowsArtifacts = Join-Path $artifactRoot 'windows'
    $androidArtifacts = Join-Path $artifactRoot 'android'
    Assert-ProjectChildPath -Root $buildRoot -Path $artifactRoot
    if (Test-Path -LiteralPath $artifactRoot) {
        Remove-Item -LiteralPath $artifactRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $windowsArtifacts, $androidArtifacts | Out-Null

    Push-Location $buildRoot
    try {
        $localTestHost = Join-Path $buildRoot '.tools\dotnet8\dotnet.exe'
        Invoke-Checked -Executable 'dotnet.exe' -Arguments @(
            'test', 'LanScreen.sln', '--configuration', 'Release', '--',
            "RunConfiguration.DotNetHostPath=$localTestHost"
        )
        Invoke-Checked -Executable 'dotnet.exe' -Arguments @(
            'publish', 'src\windows\LanScreen.Server\LanScreen.Server.csproj',
            '--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'true',
            "-p:PublishDir=$windowsArtifacts"
        )

        $env:JAVA_HOME = Join-Path $buildRoot '.tools\jdk17'
        $env:ANDROID_SDK_ROOT = Join-Path $buildRoot '.tools\android-sdk'
        $env:ANDROID_HOME = $env:ANDROID_SDK_ROOT
        Push-Location (Join-Path $buildRoot 'src\android')
        try {
            Invoke-Checked -Executable '.\gradlew.bat' -Arguments @(
                'testDebugUnitTest', 'lintDebug', 'assembleDebug', 'assembleRelease',
                '--no-configuration-cache'
            )
        }
        finally {
            Pop-Location
        }
    }
    finally {
        Pop-Location
    }

    $serverExecutable = Join-Path $windowsArtifacts 'LanScreen.Server.exe'
    $publishedFfmpeg = Join-Path $windowsArtifacts 'ffmpeg\ffmpeg.exe'
    $debugApk = Join-Path $buildRoot 'src\android\app\build\outputs\apk\debug\app-debug.apk'
    $releaseApk = Join-Path $buildRoot 'src\android\app\build\outputs\apk\release\app-release-unsigned.apk'
    foreach ($path in @($serverExecutable, $publishedFfmpeg, $debugApk, $releaseApk)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Expected build output is missing: $path"
        }
    }

    $ffmpegEncoders = & $publishedFfmpeg -hide_banner -encoders 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $ffmpegEncoders -notmatch '\bh264_mf\b') {
        throw 'Published FFmpeg does not expose h264_mf.'
    }

    Copy-Item -LiteralPath $debugApk -Destination (Join-Path $androidArtifacts 'LanScreen-debug.apk')
    Copy-Item -LiteralPath $releaseApk -Destination (Join-Path $androidArtifacts 'LanScreen-release-unsigned.apk')

    $windowsArchive = Join-Path $artifactRoot 'LanScreen-Windows-x64.zip'
    Compress-Archive -Path (Join-Path $windowsArtifacts '*') -DestinationPath $windowsArchive -CompressionLevel Optimal

    $checksumPath = Join-Path $artifactRoot 'checksums.sha256'
    $artifactRootFull = [IO.Path]::GetFullPath($artifactRoot).TrimEnd('\')
    $checksumLines = Get-ChildItem -LiteralPath $artifactRoot -Recurse -File |
        Where-Object { $_.FullName -ne $checksumPath } |
        Sort-Object FullName |
        ForEach-Object {
            $relative = $_.FullName.Substring($artifactRootFull.Length).TrimStart('\').Replace('\', '/')
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $relative"
        }
    Set-Content -LiteralPath $checksumPath -Value $checksumLines -Encoding ASCII

    Write-Output ''
    Write-Output 'Build complete.'
    Write-Output "Windows: $serverExecutable"
    Write-Output "Android: $(Join-Path $androidArtifacts 'LanScreen-debug.apk')"
    Write-Output "Checksums: $checksumPath"
}
finally {
    if ($null -ne $mappedDrive) {
        & subst.exe $mappedDrive /D | Out-Null
    }
}
