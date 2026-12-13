<#
.SYNOPSIS
    Packages BlankCast Release|x64 into:
      - dist/BlankCast-v<Version>-win-x64.zip (portable)
      - dist/BlankCast-v<Version>-win-x64-Setup.exe (NSIS x64 installer)
#>
[CmdletBinding()]
param(
    [string]$Version = "1.1.0",
    [string]$MsysRoot = "C:\msys64"
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$AppOutDir = Join-Path $RepoRoot "BlankCast.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64"
$DistDir = Join-Path $RepoRoot "dist"
$StageRoot = Join-Path $DistDir "staging"
$StageDir = Join-Path $StageRoot "BlankCast-v$Version-win-x64"
$ZipPath = Join-Path $DistDir "BlankCast-v$Version-win-x64.zip"
$ExePath = Join-Path $DistDir "BlankCast-v$Version-win-x64-Setup.exe"
$NsiScript = Join-Path $RepoRoot "installer\BlankCast.nsi"
$BashExe = Join-Path $MsysRoot "usr\bin\bash.exe"
$MakensisExe = Join-Path $MsysRoot "ucrt64\bin\makensis.exe"

if (-not (Test-Path (Join-Path $AppOutDir "BlankCast.App.exe"))) {
    throw "BlankCast.App.exe not found at $AppOutDir. Run scripts/build_all.ps1 first."
}

# 1. Ensure NSIS is installed in MSYS2 UCRT64
if (-not (Test-Path $MakensisExe)) {
    Write-Host "==> Installing mingw-w64-ucrt-x86_64-nsis via MSYS2..." -ForegroundColor Cyan
    $env:MSYSTEM = "UCRT64"
    $env:CHERE_INVOKING = "1"
    & $BashExe -lc "pacman -S --needed --noconfirm mingw-w64-ucrt-x86_64-nsis"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $MakensisExe)) {
        throw "Failed to install NSIS in MSYS2 UCRT64."
    }
}

# 2. Clean staging & dist outputs
Write-Host "==> Staging portable release folder..." -ForegroundColor Cyan
if (Test-Path $StageRoot) { Remove-Item -Recurse -Force $StageRoot }
if (Test-Path $ZipPath) { Remove-Item -Force $ZipPath }
if (Test-Path $ExePath) { Remove-Item -Force $ExePath }

New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
Copy-Item -Path (Join-Path $AppOutDir "*") -Destination $StageDir -Recurse -Force

# Strip debug symbols / test / import libs and non-en-US localization satellite folders not needed at runtime
Get-ChildItem -Path $StageDir -Recurse -File | Where-Object {
    $_.Extension -eq ".pdb" -or
    $_.Name -eq "test_uxplay_bridge.exe" -or
    $_.Name -eq "libuxplay_core.dll.a"
} | Remove-Item -Force

Get-ChildItem -Path $StageDir -Directory | Where-Object {
    $_.Name -match '^[a-z]{2}(-[A-Za-z0-9]+)+$' -and $_.Name -ne 'en-US'
} | Remove-Item -Recurse -Force

# 3. Create portable ZIP
Write-Host "==> Creating $ZipPath ..." -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StageDir,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true)

# 4. Build single-file NSIS Setup.exe
Write-Host "==> Building NSIS installer $ExePath ..." -ForegroundColor Cyan
$IconFile = Join-Path $RepoRoot "BlankCast.App\Assets\blankcast.ico"
$nsisArgs = @("/DAPP_VERSION=$Version", "/DSTAGE_DIR=$StageDir", "/DOUT_FILE=$ExePath")
if (Test-Path $IconFile) {
    $nsisArgs += "/DICON_FILE=$IconFile"
}
$nsisArgs += $NsiScript
& $MakensisExe @nsisArgs
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $ExePath)) {
    throw "makensis.exe failed with exit code $LASTEXITCODE"
}

# 5. Sanity checks + SHA-256 summary
$zipArchive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $hasExe = $zipArchive.Entries | Where-Object { $_.FullName -match "BlankCast\.App\.exe$" } | Select-Object -First 1
    $hasCore = $zipArchive.Entries | Where-Object { $_.FullName -match "uxplay_core\.dll$" } | Select-Object -First 1
    if (-not $hasExe -or -not $hasCore) {
        throw "ZIP sanity check failed: missing BlankCast.App.exe or uxplay_core.dll"
    }
}
finally {
    $zipArchive.Dispose()
}

$mzHeader = [System.IO.File]::ReadAllBytes($ExePath)[0..1]
if ($mzHeader[0] -ne 0x4D -or $mzHeader[1] -ne 0x5A) {
    throw "Installer sanity check failed: missing PE MZ header."
}

$zipHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash
$exeHash = (Get-FileHash -Path $ExePath -Algorithm SHA256).Hash
$zipMB = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
$exeMB = [math]::Round((Get-Item $ExePath).Length / 1MB, 2)

Write-Host "`n==> Release Packaging Complete:" -ForegroundColor Green
Write-Host "  EXE: $ExePath ($exeMB MB) SHA256=$exeHash"
Write-Host "  ZIP: $ZipPath ($zipMB MB) SHA256=$zipHash"
