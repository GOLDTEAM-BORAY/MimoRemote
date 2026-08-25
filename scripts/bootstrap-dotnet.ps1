[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$runtimeVersion = '8.0.26'
$downloadUrl = 'https://builds.dotnet.microsoft.com/dotnet/aspnetcore/Runtime/8.0.26/aspnetcore-runtime-8.0.26-win-x64.zip'
$expectedSha512 = '8160ddae719afb55450cbd594aecfcfb61dc631bb79136529855bcfdd76f283a8c8d6518e9ddd45c47d8fef76ebec908877a5ef10fd37b831e3c6b639205edf8'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $projectRoot '.tools'
$downloadRoot = Join-Path $toolsRoot 'downloads'
$targetRoot = Join-Path $toolsRoot 'dotnet8'
$archivePath = Join-Path $downloadRoot "aspnetcore-runtime-$runtimeVersion-win-x64.zip"
$dotnetPath = Join-Path $targetRoot 'dotnet.exe'

function Test-LocalRuntime {
    if (-not (Test-Path -LiteralPath $dotnetPath -PathType Leaf)) {
        return $false
    }

    $runtimes = & $dotnetPath --list-runtimes 2>&1 | Out-String
    return $LASTEXITCODE -eq 0 -and $runtimes -match "Microsoft\.AspNetCore\.App $([Regex]::Escape($runtimeVersion))"
}

if (Test-LocalRuntime) {
    Write-Output "Local ASP.NET Core runtime is ready: $dotnetPath"
    exit 0
}

New-Item -ItemType Directory -Force -Path $downloadRoot | Out-Null
if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
    Write-Output "Downloading Microsoft ASP.NET Core runtime $runtimeVersion..."
    Invoke-WebRequest -Uri $downloadUrl -OutFile $archivePath
}

$actualSha512 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash.ToLowerInvariant()
if ($actualSha512 -ne $expectedSha512) {
    throw "ASP.NET Core runtime checksum mismatch. Expected $expectedSha512 but received $actualSha512."
}

if (Test-Path -LiteralPath $targetRoot) {
    $resolvedTools = (Resolve-Path -LiteralPath $toolsRoot).Path
    $resolvedTarget = (Resolve-Path -LiteralPath $targetRoot).Path
    if (-not $resolvedTarget.StartsWith($resolvedTools + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to replace a runtime outside the project tool directory: $resolvedTarget"
    }
    Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
}

New-Item -ItemType Directory -Path $targetRoot | Out-Null
Expand-Archive -LiteralPath $archivePath -DestinationPath $targetRoot

if (-not (Test-LocalRuntime)) {
    throw "Microsoft.AspNetCore.App $runtimeVersion was not found after extracting the verified runtime."
}

Write-Output "Local ASP.NET Core runtime is ready: $dotnetPath"
