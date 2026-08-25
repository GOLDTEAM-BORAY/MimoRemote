[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$assetDownloadUrl = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-08-24-13-10/ffmpeg-N-126262-g1019f8f036-win64-lgpl-shared.zip'
$expectedSha256 = '8a0996a0973bb60153dffa72c0c6ee8147011e193ae393edcfc5976219755a74'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $projectRoot '.tools'
$downloadRoot = Join-Path $toolsRoot 'downloads'
$targetRoot = Join-Path $toolsRoot 'ffmpeg'
$archivePath = Join-Path $downloadRoot 'ffmpeg-N-126262-g1019f8f036-win64-lgpl-shared.zip'
$ffmpegPath = Join-Path $targetRoot 'ffmpeg.exe'
$markerPath = Join-Path $targetRoot '.asset-sha256'

function Test-FfmpegCapability {
    param([Parameter(Mandatory)][string]$Executable)

    if (-not (Test-Path -LiteralPath $Executable -PathType Leaf)) {
        return $false
    }

    $encoders = & $Executable -hide_banner -encoders 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $encoders -notmatch '\bh264_mf\b') {
        return $false
    }

    $devices = & $Executable -hide_banner -devices 2>&1 | Out-String
    return $LASTEXITCODE -eq 0 -and $devices -match '\bgdigrab\b'
}

if ((Test-Path -LiteralPath $markerPath -PathType Leaf) -and
    ((Get-Content -LiteralPath $markerPath -Raw).Trim() -eq $expectedSha256) -and
    (Test-FfmpegCapability -Executable $ffmpegPath)) {
    Write-Output "FFmpeg is ready: $ffmpegPath"
    exit 0
}

New-Item -ItemType Directory -Force -Path $downloadRoot | Out-Null

if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
    Write-Output 'Downloading pinned LGPL FFmpeg build (about 65 MiB)...'
    Invoke-WebRequest -Uri $assetDownloadUrl -Headers @{ 'User-Agent' = 'LanScreen-Bootstrap' } -OutFile $archivePath
}

$actualSha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha256 -ne $expectedSha256) {
    throw "FFmpeg archive checksum mismatch. Expected $expectedSha256 but received $actualSha256."
}

$temporaryRoot = Join-Path $toolsRoot ("ffmpeg-extract-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporaryRoot | Out-Null
try {
    Expand-Archive -LiteralPath $archivePath -DestinationPath $temporaryRoot
    $extractedExecutable = Get-ChildItem -LiteralPath $temporaryRoot -Filter 'ffmpeg.exe' -Recurse -File |
        Select-Object -First 1
    if ($null -eq $extractedExecutable) {
        throw 'The verified FFmpeg archive does not contain ffmpeg.exe.'
    }

    $sourceBin = $extractedExecutable.Directory.FullName
    if (Test-Path -LiteralPath $targetRoot) {
        $resolvedTools = (Resolve-Path -LiteralPath $toolsRoot).Path
        $resolvedTarget = (Resolve-Path -LiteralPath $targetRoot).Path
        if (-not $resolvedTarget.StartsWith($resolvedTools + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to replace FFmpeg outside the project tool directory: $resolvedTarget"
        }
        Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
    }

    New-Item -ItemType Directory -Path $targetRoot | Out-Null
    Copy-Item -Path (Join-Path $sourceBin '*') -Destination $targetRoot -Recurse -Force
    Set-Content -LiteralPath $markerPath -Value $expectedSha256 -Encoding ASCII -NoNewline
}
finally {
    if (Test-Path -LiteralPath $temporaryRoot) {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force
    }
}

if (-not (Test-FfmpegCapability -Executable $ffmpegPath)) {
    throw 'FFmpeg was extracted, but gdigrab or h264_mf is unavailable in this build.'
}

Write-Output "FFmpeg is ready: $ffmpegPath"
