<#
.SYNOPSIS
    Builds uxplay_core.dll and test_uxplay_bridge.exe using MSYS2 UCRT64 (CMake + Ninja + GCC),
    and stages uxplay_core.dll, runtime DLL dependencies, and GStreamer plugins into build/native/.
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug", "RelWithDebInfo")]
    [string]$Configuration = "Release",
    [string]$MsysRoot = "C:\msys64",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$CoreDir = Join-Path $RepoRoot "core"
$CmakeBuildDir = Join-Path $RepoRoot "build\cmake-ucrt64"
$NativeOutDir = Join-Path $RepoRoot "build\native"
$BashExe = Join-Path $MsysRoot "usr\bin\bash.exe"

if (-not (Test-Path $BashExe)) {
    throw "MSYS2 bash not found at $BashExe. Run scripts/setup_windows_deps.ps1 first."
}

function Convert-ToMsysPath {
    param([string]$WinPath)
    $full = [System.IO.Path]::GetFullPath($WinPath)
    $drive = $full.Substring(0, 1).ToLowerInvariant()
    $rest = $full.Substring(2).Replace('\', '/')
    return "/$drive$rest"
}

if ($Clean -and (Test-Path $CmakeBuildDir)) {
    Remove-Item -Recurse -Force $CmakeBuildDir
}

$msysCore = Convert-ToMsysPath $CoreDir
$msysBuild = Convert-ToMsysPath $CmakeBuildDir

$env:MSYSTEM = "UCRT64"
$env:CHERE_INVOKING = "1"

Write-Host "==> Configuring CMake ($Configuration)..." -ForegroundColor Cyan
$configureCmd = "export PATH=/ucrt64/bin:`$PATH && cmake -S '$msysCore' -B '$msysBuild' -G Ninja -DCMAKE_BUILD_TYPE=$Configuration -DNO_MARCH_NATIVE=ON"
& $BashExe -lc $configureCmd
if ($LASTEXITCODE -ne 0) {
    throw "CMake configure failed (exit code $LASTEXITCODE)."
}

Write-Host "==> Building uxplay_core.dll & test_uxplay_bridge.exe..." -ForegroundColor Cyan
$buildCmd = "export PATH=/ucrt64/bin:`$PATH && cmake --build '$msysBuild' --parallel"
& $BashExe -lc $buildCmd
if ($LASTEXITCODE -ne 0) {
    throw "Native build failed (exit code $LASTEXITCODE)."
}

Write-Host "==> Staging build/native/ bundle..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $NativeOutDir | Out-Null
$ucrtBin = Join-Path $MsysRoot "ucrt64\bin"
$gstPluginSrc = Join-Path $MsysRoot "ucrt64\lib\gstreamer-1.0"
$gstPluginDst = Join-Path $NativeOutDir "gstreamer-1.0"
New-Item -ItemType Directory -Force -Path $gstPluginDst | Out-Null

# Purge stale DLLs and removed plugins from previous builds
Get-ChildItem -Path $NativeOutDir -Filter "*.dll" -File -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -Path $gstPluginDst -Filter "*.dll" -File -ErrorAction SilentlyContinue | Remove-Item -Force

$binDir = Join-Path $CmakeBuildDir "bin"
Copy-Item -Path (Join-Path $binDir "uxplay_core.dll") -Destination $NativeOutDir -Force
if (Test-Path (Join-Path $binDir "test_uxplay_bridge.exe")) {
    Copy-Item -Path (Join-Path $binDir "test_uxplay_bridge.exe") -Destination $NativeOutDir -Force
}

$libDir = Join-Path $CmakeBuildDir "lib"
if (Test-Path (Join-Path $libDir "libuxplay_core.dll.a")) {
    Copy-Item -Path (Join-Path $libDir "libuxplay_core.dll.a") -Destination $NativeOutDir -Force
}

# Collect all UCRT64 DLL dependencies required by uxplay_core.dll + its GStreamer plugins
# Copy only essential GStreamer plugins for BlankCast (D3D11/D3D12, WASAPI2, core, app, videoparsersbad, libav, audioconvert/resample, volume, videoconvertscale, png)
$pluginPrefixes = @(
    "libgstcoreelements",
    "libgstapp",
    "libgstd3d11",
    "libgstd3d12",
    "libgstwasapi",
    "libgstwasapi2",
    "libgstvideoparsersbad",
    "libgstlibav",
    "libgstaudioconvert",
    "libgstaudioresample",
    "libgstvolume",
    "libgstvideoconvertscale",
    "libgstpng"
)

$copiedPlugins = New-Object System.Collections.Generic.List[string]
Get-ChildItem -Path $gstPluginSrc -Filter "*.dll" | ForEach-Object {
    $base = [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
    if ($pluginPrefixes -contains $base) {
        $dst = Join-Path $gstPluginDst $_.Name
        Copy-Item -Path $_.FullName -Destination $dst -Force
        $copiedPlugins.Add($dst)
    }
}

# Recursively resolve non-system DLL dependencies via ldd inside UCRT64
$msysNativeOut = Convert-ToMsysPath $NativeOutDir
$lddScript = @"
export PATH=/ucrt64/bin:`$PATH
{
  ldd '$msysNativeOut/uxplay_core.dll' 2>/dev/null
  for f in '$msysNativeOut/gstreamer-1.0/'*.dll; do
    ldd "`$f" 2>/dev/null
  done
} | awk '/=> \/ucrt64\/bin\// {print `$3}' | sort -u
"@

$dllPaths = & $BashExe -lc $lddScript
if ($LASTEXITCODE -eq 0 -and $dllPaths) {
    foreach ($msysDll in $dllPaths) {
        $trimmed = $msysDll.Trim()
        if ($trimmed -match "^/ucrt64/bin/(.+)$") {
            $dllName = $Matches[1]
            $srcFile = Join-Path $ucrtBin $dllName
            if (Test-Path $srcFile) {
                Copy-Item -Path $srcFile -Destination (Join-Path $NativeOutDir $dllName) -Force
            }
        }
    }
}

Write-Host "==> Native build & staging complete: $NativeOutDir" -ForegroundColor Green
