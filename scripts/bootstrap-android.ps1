[CmdletBinding()]
param(
    [string]$LocalPropertiesSdkRoot
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $projectRoot '.tools'
$downloadRoot = Join-Path $toolsRoot 'downloads'
$androidProject = Join-Path $projectRoot 'src\android'
$jdkRoot = Join-Path $toolsRoot 'jdk17'
$sdkRoot = Join-Path $toolsRoot 'android-sdk'
$wrapperJar = Join-Path $androidProject 'gradle\wrapper\gradle-wrapper.jar'

$jdkUrl = 'https://github.com/adoptium/temurin17-binaries/releases/download/jdk-17.0.20.1%2B1/OpenJDK17U-jdk_x64_windows_hotspot_17.0.20.1_1.zip'
$jdkSha256 = 'e53a79c3c3d86865bd7e787903884331068e71321714ffd44f145785affc7cb0'
$jdkArchive = Join-Path $downloadRoot 'OpenJDK17U-jdk_x64_windows_hotspot_17.0.20.1_1.zip'
$commandLineToolsUrl = 'https://dl.google.com/android/repository/commandlinetools-win-15859902_latest.zip'
$commandLineToolsSha256 = '90ae805d20434428bffcb699c290860f19bb5f66a67e6b330067e3de801fb04a'
$commandLineToolsArchive = Join-Path $downloadRoot 'commandlinetools-win-15859902_latest.zip'
$wrapperUrl = 'https://raw.githubusercontent.com/gradle/gradle/v9.4.1/gradle/wrapper/gradle-wrapper.jar'
$wrapperSha256 = '55243ef57851f12b070ad14f7f5bb8302daceeebc5bce5ece5fa6edb23e1145c'

function Get-VerifiedArchive {
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][string]$Sha256
    )

    $existingLength = 0
    if (Test-Path -LiteralPath $Destination -PathType Leaf) {
        $existingHash = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($existingHash -eq $Sha256) {
            return
        }
        $existingLength = (Get-Item -LiteralPath $Destination).Length
    }
    Write-Output "Downloading $(Split-Path -Leaf $Destination) from byte $existingLength..."
    & curl.exe --location --fail --show-error --retry 5 --retry-all-errors --continue-at - --output $Destination $Url
    if ($LASTEXITCODE -ne 0) {
        throw "Download failed for $Url with curl exit code $LASTEXITCODE."
    }

    $actual = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256) {
        throw "Checksum mismatch for $Destination. Expected $Sha256 but received $actual."
    }
}

function Remove-ProjectToolDirectory {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $resolvedTools = (Resolve-Path -LiteralPath $toolsRoot).Path
    $resolvedPath = (Resolve-Path -LiteralPath $Path).Path
    if (-not $resolvedPath.StartsWith($resolvedTools + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove a directory outside the project tool root: $resolvedPath"
    }
    Remove-Item -LiteralPath $resolvedPath -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $downloadRoot | Out-Null

if (-not (Test-Path -LiteralPath (Join-Path $jdkRoot 'bin\java.exe') -PathType Leaf)) {
    Get-VerifiedArchive -Url $jdkUrl -Destination $jdkArchive -Sha256 $jdkSha256
    $temporaryJdk = Join-Path $toolsRoot ("jdk-extract-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temporaryJdk | Out-Null
    try {
        Expand-Archive -LiteralPath $jdkArchive -DestinationPath $temporaryJdk
        $java = Get-ChildItem -LiteralPath $temporaryJdk -Filter 'java.exe' -Recurse -File |
            Where-Object { $_.FullName -match '\\bin\\java\.exe$' } |
            Select-Object -First 1
        if ($null -eq $java) { throw 'Verified JDK archive does not contain bin\java.exe.' }
        Remove-ProjectToolDirectory -Path $jdkRoot
        New-Item -ItemType Directory -Path $jdkRoot | Out-Null
        Copy-Item -Path (Join-Path $java.Directory.Parent.FullName '*') -Destination $jdkRoot -Recurse -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporaryJdk) { Remove-Item -LiteralPath $temporaryJdk -Recurse -Force }
    }
}

$sdkManager = Join-Path $sdkRoot 'cmdline-tools\latest\bin\sdkmanager.bat'
if (-not (Test-Path -LiteralPath $sdkManager -PathType Leaf)) {
    Get-VerifiedArchive -Url $commandLineToolsUrl -Destination $commandLineToolsArchive -Sha256 $commandLineToolsSha256
    $temporarySdk = Join-Path $toolsRoot ("android-extract-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temporarySdk | Out-Null
    try {
        Expand-Archive -LiteralPath $commandLineToolsArchive -DestinationPath $temporarySdk
        $sourceTools = Join-Path $temporarySdk 'cmdline-tools'
        if (-not (Test-Path -LiteralPath (Join-Path $sourceTools 'bin\sdkmanager.bat'))) {
            throw 'Verified Android tools archive does not contain sdkmanager.bat.'
        }
        Remove-ProjectToolDirectory -Path $sdkRoot
        $latestTools = Join-Path $sdkRoot 'cmdline-tools\latest'
        New-Item -ItemType Directory -Force -Path $latestTools | Out-Null
        Copy-Item -Path (Join-Path $sourceTools '*') -Destination $latestTools -Recurse -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporarySdk) { Remove-Item -LiteralPath $temporarySdk -Recurse -Force }
    }
}

Get-VerifiedArchive -Url $wrapperUrl -Destination $wrapperJar -Sha256 $wrapperSha256

$env:JAVA_HOME = $jdkRoot
$env:ANDROID_SDK_ROOT = $sdkRoot
$env:ANDROID_HOME = $sdkRoot
$licenseInput = (1..30 | ForEach-Object { 'y' }) -join [Environment]::NewLine
$licenseInput | & $sdkManager --sdk_root=$sdkRoot --licenses | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Android SDK license acceptance failed.' }

& $sdkManager --sdk_root=$sdkRoot 'platform-tools' 'platforms;android-36' 'build-tools;36.0.0'
if ($LASTEXITCODE -ne 0) { throw 'Android SDK package installation failed.' }

if ([string]::IsNullOrWhiteSpace($LocalPropertiesSdkRoot)) {
    $LocalPropertiesSdkRoot = $sdkRoot
}
$escapedSdkPath = $LocalPropertiesSdkRoot.Replace('\', '/').Replace(':', '\:')
$localProperties = Join-Path $androidProject 'local.properties'
[IO.File]::WriteAllText($localProperties, "sdk.dir=$escapedSdkPath`n", [Text.UTF8Encoding]::new($false))

& (Join-Path $jdkRoot 'bin\java.exe') -version
& (Join-Path $sdkRoot 'platform-tools\adb.exe') version
Write-Output "Android toolchain is ready: $sdkRoot"
