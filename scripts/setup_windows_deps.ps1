<#
.SYNOPSIS
    Idempotent dependency installer for BlankCast (Windows 10/11 x64).
    Installs .NET 8 SDK, MSYS2 (UCRT64) + UxPlay/GStreamer/OpenSSL/libplist packages,
    and clones FDH2/UxPlay into core/third_party/UxPlay.
#>
[CmdletBinding()]
param(
    [switch]$SkipMsysUpdate,
    [string]$MsysRoot = "C:\msys64"
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$UxPlayDir = Join-Path $RepoRoot "core\third_party\UxPlay"

function Write-Step {
    param([string]$Message)
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

function Refresh-SessionPath {
    $machinePath = [Environment]::GetEnvironmentVariable("Path", "Machine")
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $env:Path = "$machinePath;$userPath"
}

# 1. Ensure .NET 8 SDK is installed (prefer existing, else user-local dotnet-install.ps1 without UAC)
Write-Step "Checking .NET 8 SDK..."
$LocalDotnetDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
if (Test-Path (Join-Path $LocalDotnetDir "dotnet.exe")) {
    $env:Path = "$LocalDotnetDir;$env:Path"
    $env:DOTNET_ROOT = $LocalDotnetDir
}

$hasNet8Sdk = $false
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $sdks = & $dotnetCmd.Source --list-sdks 2>$null
    if ($sdks -match "^8\.") {
        $hasNet8Sdk = $true
        Write-Host "Found .NET 8 SDK:" ($sdks | Where-Object { $_ -match "^8\." } | Select-Object -First 1)
    }
}

if (-not $hasNet8Sdk) {
    Write-Host "Installing .NET 8 SDK to $LocalDotnetDir via Microsoft dotnet-install.ps1..."
    $installScript = Join-Path $env:TEMP "dotnet-install.ps1"
    Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installScript -UseBasicParsing
    & powershell -NoProfile -ExecutionPolicy Bypass -File $installScript -Channel 8.0 -Architecture x64 -InstallDir $LocalDotnetDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-install.ps1 failed with exit code $LASTEXITCODE."
    }

    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if ($userPath -notlike "*$LocalDotnetDir*") {
        [Environment]::SetEnvironmentVariable("Path", "$LocalDotnetDir;$userPath", "User")
    }
    $env:Path = "$LocalDotnetDir;$env:Path"
    $env:DOTNET_ROOT = $LocalDotnetDir

    $sdks = & (Join-Path $LocalDotnetDir "dotnet.exe") --list-sdks 2>$null
    if (-not ($sdks -match "^8\.")) {
        throw ".NET 8 SDK installation completed but 'dotnet --list-sdks' did not report 8.x."
    }
    Write-Host "Installed .NET 8 SDK:" ($sdks | Where-Object { $_ -match "^8\." } | Select-Object -First 1)
}

# 2. Ensure MSYS2 is installed (winget first, fallback to portable sfx.exe without UAC)
Write-Step "Checking MSYS2 at $MsysRoot..."
$BashExe = Join-Path $MsysRoot "usr\bin\bash.exe"
if (-not (Test-Path $BashExe)) {
    Write-Host "Attempting MSYS2.MSYS2 install via winget..."
    winget install --id MSYS2.MSYS2 --exact --accept-package-agreements --accept-source-agreements --silent | Out-Null
    if (-not (Test-Path $BashExe)) {
        Write-Host "Downloading official MSYS2 base archive (no elevation required)..."
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/msys2/msys2-installer/releases/latest" -Headers @{ "User-Agent" = "BlankCast-Setup" }
        $asset = $rel.assets | Where-Object { $_.name -match "^msys2-base-x86_64-.*\.sfx\.exe$" } | Select-Object -First 1
        if (-not $asset) {
            throw "Could not find msys2-base-x86_64-*.sfx.exe in latest MSYS2 release."
        }
        $sfxPath = Join-Path $env:TEMP $asset.name
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $sfxPath -UseBasicParsing
        $targetParent = Split-Path -Parent $MsysRoot
        if (-not (Test-Path $targetParent)) { New-Item -ItemType Directory -Force -Path $targetParent | Out-Null }
        & $sfxPath -y "-o$targetParent"
        if ($LASTEXITCODE -ne 0 -and -not (Test-Path $BashExe)) {
            throw "MSYS2 extraction failed (exit code $LASTEXITCODE)."
        }
        # First-run initialization for portable MSYS2
        & $BashExe -lc "echo 'MSYS2 initialized'"
    }
}

if (-not (Test-Path $BashExe)) {
    throw "MSYS2 bash not found at $BashExe after installation."
}

# 3. Initialize / update MSYS2 and install UCRT64 build + runtime dependencies
Write-Step "Installing MSYS2 UCRT64 toolchain, OpenSSL, libplist, and GStreamer..."
$env:MSYSTEM = "UCRT64"
$env:CHERE_INVOKING = "1"

if (-not $SkipMsysUpdate) {
    & $BashExe -lc "pacman -Sy --noconfirm"
    if ($LASTEXITCODE -ne 0) {
        throw "pacman -Sy failed with exit code $LASTEXITCODE"
    }
}

$packages = @(
    "mingw-w64-ucrt-x86_64-gcc",
    "mingw-w64-ucrt-x86_64-cmake",
    "mingw-w64-ucrt-x86_64-ninja",
    "mingw-w64-ucrt-x86_64-pkgconf",
    "mingw-w64-ucrt-x86_64-openssl",
    "mingw-w64-ucrt-x86_64-libplist",
    "mingw-w64-ucrt-x86_64-gstreamer",
    "mingw-w64-ucrt-x86_64-gst-plugins-base",
    "mingw-w64-ucrt-x86_64-gst-plugins-good",
    "mingw-w64-ucrt-x86_64-gst-plugins-bad",
    "mingw-w64-ucrt-x86_64-gst-libav"
) -join " "

& $BashExe -lc "pacman -S --needed --noconfirm $packages"
if ($LASTEXITCODE -ne 0) {
    throw "pacman package installation failed with exit code $LASTEXITCODE"
}

# 4. Verify GStreamer plugins inside UCRT64
Write-Step "Verifying GStreamer UCRT64 plugins (d3d11, wasapi2, libav, videoparsersbad)..."
& $BashExe -lc "export PATH=/ucrt64/bin:`$PATH; gst-inspect-1.0 d3d11videosink >/dev/null && gst-inspect-1.0 d3d11h264dec >/dev/null && gst-inspect-1.0 wasapi2sink >/dev/null && gst-inspect-1.0 avdec_aac >/dev/null && echo 'GStreamer plugins verified OK'"
if ($LASTEXITCODE -ne 0) {
    Write-Warning "One or more expected GStreamer plugins could not be inspected; check output below:"
    & $BashExe -lc "export PATH=/ucrt64/bin:`$PATH; for p in d3d11videosink d3d11h264dec d3d12videosink wasapi2sink wasapisink avdec_aac avdec_alac; do echo -n `$p': '; gst-inspect-1.0 `$p >/dev/null 2>&1 && echo OK || echo MISSING; done"
    throw "GStreamer plugin verification failed."
}

# 5. Clone FDH2/UxPlay
Write-Step "Checking FDH2/UxPlay source at $UxPlayDir..."
if (-not (Test-Path (Join-Path $UxPlayDir "CMakeLists.txt"))) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $UxPlayDir) | Out-Null
    git clone --depth 1 https://github.com/FDH2/UxPlay.git $UxPlayDir
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to clone FDH2/UxPlay."
    }
} else {
    Write-Host "FDH2/UxPlay already present at $UxPlayDir"
}

# 6. Check optional Apple Bonjour SDK
Write-Step "Checking DNS-SD / Bonjour SDK..."
$bonjourHome = if ($env:BONJOUR_SDK_HOME) { $env:BONJOUR_SDK_HOME } else { "C:\Program Files\Bonjour SDK" }
$bonjourHeader = Join-Path $bonjourHome "Include\dns_sd.h"
$bonjourLib = Join-Path $bonjourHome "Lib\x64\dnssd.lib"

if ((Test-Path $bonjourHeader) -and (Test-Path $bonjourLib)) {
    Write-Host "Apple Bonjour SDK detected at: $bonjourHome"
} else {
    Write-Host "Apple Bonjour SDK headers/import lib not installed ($bonjourHome)."
    Write-Host "Using UxPlay's built-in lib/mdnsd responder (zero external SDK required)." -ForegroundColor Yellow
}

Write-Step "Dependency setup complete!"
