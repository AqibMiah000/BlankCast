<#
.SYNOPSIS
    Full end-to-end x64 build & verification pipeline for BlankCast:
      1. Native C/C++20 UxPlay + Direct3D/WASAPI2 core (uxplay_core.dll)
      2. Native C++ bridge test suite (test_uxplay_bridge.exe)
      3. .NET 8 xUnit tests (BlankCast.Tests)
      4. WinUI 3 / C# (.NET 8) x64 desktop application (BlankCast.App.exe)
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

$LocalDotnetDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
if (Test-Path (Join-Path $LocalDotnetDir "dotnet.exe")) {
    $env:Path = "$LocalDotnetDir;$env:Path"
    $env:DOTNET_ROOT = $LocalDotnetDir
}

Write-Host "`n=== [1/4] Building Native UxPlay Core (uxplay_core.dll) ===" -ForegroundColor Cyan
$nativeArgs = @{ Configuration = $Configuration }
if ($Clean) { $nativeArgs["Clean"] = $true }
& (Join-Path $PSScriptRoot "build_native.ps1") @nativeArgs

Write-Host "`n=== [2/4] Running Native Bridge Verification ===" -ForegroundColor Cyan
$nativeBin = Join-Path $RepoRoot "build\native"
$env:Path = "$nativeBin;$env:Path"
$env:GST_PLUGIN_PATH = Join-Path $nativeBin "gstreamer-1.0"
& (Join-Path $nativeBin "test_uxplay_bridge.exe")
if ($LASTEXITCODE -ne 0) {
    throw "test_uxplay_bridge.exe failed with exit code $LASTEXITCODE"
}

Write-Host "`n=== [3/4] Running .NET xUnit Tests (BlankCast.Tests) ===" -ForegroundColor Cyan
& dotnet test (Join-Path $RepoRoot "BlankCast.Tests\BlankCast.Tests.csproj") -c $Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) {
    throw "BlankCast.Tests failed with exit code $LASTEXITCODE"
}

Write-Host "`n=== [4/4] Building BlankCast WinUI 3 Desktop App (x64) ===" -ForegroundColor Cyan
& dotnet build (Join-Path $RepoRoot "BlankCast.App\BlankCast.App.csproj") -c $Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) {
    throw "BlankCast.App build failed with exit code $LASTEXITCODE"
}

Write-Host "`n=== BlankCast Full x64 Build & Verification SUCCEEDED ===" -ForegroundColor Green
