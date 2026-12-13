<#
.SYNOPSIS
    Generates BlankCast's crisp multi-resolution monochrome icon at BlankCast.App/Assets/blankcast.ico
    containing 16, 24, 32, 48, 64, 128, and 256 px PNG frames.
#>
[CmdletBinding()]
param(
    [string]$OutputPath
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $RepoRoot = Split-Path -Parent $PSScriptRoot
    $OutputPath = Join-Path $RepoRoot "BlankCast.App\Assets\blankcast.ico"
}

$outDir = Split-Path -Parent $OutputPath
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}

Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath {
    param([float]$X, [float]$Y, [float]$W, [float]$H, [float]$R)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Max(1.0, $R * 2.0)
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-IconPng {
    param([int]$Size)

    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$Size
    $margin = [Math]::Max(1.0, $s * 0.04)
    $tileSize = $s - ($margin * 2.0)
    $tileRadius = $tileSize * 0.22

    # Pure OLED #000000 rounded square tile with subtle #2A2A2A 1px border
    $tilePath = New-RoundedRectPath -X $margin -Y $margin -W $tileSize -H $tileSize -R $tileRadius
    $blackBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0, 0, 0))
    $g.FillPath($blackBrush, $tilePath)

    $borderWidth = [Math]::Max(1.0, $s * 0.03)
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 42, 42, 42), $borderWidth)
    $g.DrawPath($borderPen, $tilePath)

    # Outer sleek monitor/mirror frame in pure #FFFFFF
    $frameW = $s * 0.62
    $frameH = $s * 0.44
    $frameX = ($s - $frameW) * 0.5
    $frameY = ($s - $frameH) * 0.5 - ($s * 0.015)
    $frameRadius = [Math]::Max(1.5, $s * 0.07)
    $strokeW = [Math]::Max(1.4, $s * 0.07)

    $whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $strokeW)
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)

    $framePath = New-RoundedRectPath -X $frameX -Y $frameY -W $frameW -H $frameH -R $frameRadius
    $g.DrawPath($whitePen, $framePath)

    # Centered nested iPhone silhouette spanning vertically across the bezel
    $phoneW = $s * 0.26
    $phoneH = $s * 0.52
    $phoneX = ($s - $phoneW) * 0.5
    $phoneY = ($s - $phoneH) * 0.5
    $phoneRadius = [Math]::Max(1.5, $s * 0.06)
    $phonePath = New-RoundedRectPath -X $phoneX -Y $phoneY -W $phoneW -H $phoneH -R $phoneRadius

    # Cutout gap behind the phone for crisp separation
    $cutPad = [Math]::Max(1.2, $s * 0.04)
    $cutPath = New-RoundedRectPath -X ($phoneX - $cutPad) -Y ($phoneY - $cutPad) -W ($phoneW + $cutPad * 2.0) -H ($phoneH + $cutPad * 2.0) -R ($phoneRadius + $cutPad * 0.5)
    $g.FillPath($blackBrush, $cutPath)

    $g.FillPath($whiteBrush, $phonePath)

    # Inner black screen inside phone on larger icons (>= 24px) for geometric elegance
    if ($Size -ge 24) {
        $screenInset = [Math]::Max(1.5, $s * 0.04)
        $scrW = $phoneW - $screenInset * 2.0
        $scrH = $phoneH - $screenInset * 2.0
        if ($scrW -gt 2.0 -and $scrH -gt 4.0) {
            $scrPath = New-RoundedRectPath -X ($phoneX + $screenInset) -Y ($phoneY + $screenInset) -W $scrW -H $scrH -R ([Math]::Max(1.0, $phoneRadius - $screenInset * 0.5))
            $g.FillPath($blackBrush, $scrPath)

            # Dynamic Island / speaker pill at top of phone screen
            $pillW = $scrW * 0.48
            $pillH = [Math]::Max(1.2, $s * 0.032)
            $pillX = $phoneX + ($phoneW - $pillW) * 0.5
            $pillY = $phoneY + $screenInset + ($s * 0.03)
            $pillPath = New-RoundedRectPath -X $pillX -Y $pillY -W $pillW -H $pillH -R ($pillH * 0.5)
            $g.FillPath($whiteBrush, $pillPath)
        }
    }

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose()
    if ($null -ne $pillPath) { $pillPath.Dispose() }
    if ($null -ne $scrPath) { $scrPath.Dispose() }
    $cutPath.Dispose()
    $phonePath.Dispose()
    $framePath.Dispose()
    $tilePath.Dispose()
    $whitePen.Dispose()
    $whiteBrush.Dispose()
    $borderPen.Dispose()
    $blackBrush.Dispose()
    $g.Dispose()
    $bmp.Dispose()

    return $bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($sz in $sizes) {
    $frames += ,(@{ Size = $sz; Data = (Render-IconPng -Size $sz) })
}

$fs = [System.IO.File]::Open($OutputPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    # ICONDIR header: Reserved(2)=0, Type(2)=1, Count(2)
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$frames.Count)

    $offset = 6 + (16 * $frames.Count)
    foreach ($f in $frames) {
        $sz = [int]$f.Size
        $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $bw.Write($dimByte)                 # bWidth
        $bw.Write($dimByte)                 # bHeight
        $bw.Write([byte]0)                  # bColorCount
        $bw.Write([byte]0)                  # bReserved
        $bw.Write([uint16]1)                # wPlanes
        $bw.Write([uint16]32)               # wBitCount
        $bw.Write([uint32]$f.Data.Length)   # dwBytesInRes
        $bw.Write([uint32]$offset)          # dwImageOffset
        $offset += $f.Data.Length
    }

    foreach ($f in $frames) {
        $bw.Write([byte[]]$f.Data)
    }
}
finally {
    $bw.Dispose()
    $fs.Dispose()
}

Write-Host "Generated monochrome icon: $OutputPath ($([math]::Round((Get-Item $OutputPath).Length / 1KB, 1)) KB)" -ForegroundColor Green
