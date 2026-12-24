$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir
$icoPath = Join-Path $rootDir 'QuotaGlass.ico'
$previewPath = Join-Path $rootDir 'assets\icon-256.png'
New-Item -ItemType Directory -Path (Split-Path -Parent $previewPath) -Force | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-MasterIcon([int]$sz) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = $sz * 0.065
    $box = $sz - ($pad * 2)
    $radius = $box * 0.24

    $rectPath = New-RoundedRectPath $pad $pad $box $box $radius

    # Obsidian dark glass background gradient
    $bgRect = New-Object System.Drawing.RectangleF($pad, $pad, $box, $box)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $bgRect,
        [System.Drawing.Color]::FromArgb(255, 28, 32, 44),
        [System.Drawing.Color]::FromArgb(255, 10, 12, 18),
        135.0
    )
    $bgBrush.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    $g.FillPath($bgBrush, $rectPath)
    $bgBrush.Dispose()

    # Clip inside squircle for inner glass glow & top specular sheen
    $state = $g.Save()
    $g.SetClip($rectPath)

    # Subtle ambient emerald-cyan radial glow in top-left
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([float]($sz * -0.10), [float]($sz * -0.15), [float]($sz * 1.05), [float]($sz * 1.05))
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(38, 52, 211, 153)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 52, 211, 153))
    $g.FillPath($pgb, $glowPath)
    $pgb.Dispose()
    $glowPath.Dispose()

    # Smooth full-height top specular sheen (no mid-card seam!)
    $sheenBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $bgRect,
        [System.Drawing.Color]::FromArgb(30, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(0, 255, 255, 255),
        90.0
    )
    $sheenBrush.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
    $blend.Colors = @(
        [System.Drawing.Color]::FromArgb(28, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(4, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(0, 255, 255, 255)
    )
    $blend.Positions = @(0.0, 0.42, 1.0)
    $sheenBrush.InterpolationColors = $blend
    $g.FillRectangle($sheenBrush, $bgRect)
    $sheenBrush.Dispose()

    $g.Restore($state)

    # Crisp subtle glass rim border
    $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(48, 255, 255, 255), [float]([Math]::Max(1.2, $sz * 0.012)))
    $g.DrawPath($rimPen, $rectPath)
    $rimPen.Dispose()
    $rectPath.Dispose()

    # Outer gauge track (Antigravity / Gemini)
    $oMargin = $sz * 0.215
    $oSize = $sz - ($oMargin * 2)
    $oThick = [float]([Math]::Max(2.0, $sz * 0.082))
    $oTrackPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(30, 255, 255, 255), $oThick)
    $g.DrawEllipse($oTrackPen, [float]$oMargin, [float]$oMargin, [float]$oSize, [float]$oSize)
    $oTrackPen.Dispose()

    # Outer luminous emerald -> cyan progress arc (245 deg)
    $arcRect = New-Object System.Drawing.RectangleF($oMargin, $oMargin, $oSize, $oSize)
    $arcGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $arcRect,
        [System.Drawing.Color]::FromArgb(255, 52, 211, 153),
        [System.Drawing.Color]::FromArgb(255, 56, 189, 248),
        35.0
    )
    $arcGrad.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    $arcPen = New-Object System.Drawing.Pen($arcGrad, $oThick)
    $arcPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arcPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($arcPen, $arcRect, -90.0, 245.0)
    $arcPen.Dispose()
    $arcGrad.Dispose()

    # Inner gauge track + warm amber-gold arc (Codex)
    $iMargin = $sz * 0.36
    $iSize = $sz - ($iMargin * 2)
    $iThick = [float]([Math]::Max(1.6, $sz * 0.068))
    $iTrackPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(24, 255, 255, 255), $iThick)
    $g.DrawEllipse($iTrackPen, [float]$iMargin, [float]$iMargin, [float]$iSize, [float]$iSize)
    $iTrackPen.Dispose()

    $iRect = New-Object System.Drawing.RectangleF($iMargin, $iMargin, $iSize, $iSize)
    $iGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $iRect,
        [System.Drawing.Color]::FromArgb(255, 252, 211, 77),
        [System.Drawing.Color]::FromArgb(255, 245, 158, 11),
        45.0
    )
    $iGrad.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    $iPen = New-Object System.Drawing.Pen($iGrad, $iThick)
    $iPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $iPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($iPen, $iRect, -90.0, 175.0)
    $iPen.Dispose()
    $iGrad.Dispose()

    # Crisp luminous center dot
    $dotSz = $sz * 0.088
    $dotPos = ($sz - $dotSz) / 2.0
    $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(225, 241, 245, 249))
    $g.FillEllipse($dotBrush, [float]$dotPos, [float]$dotPos, [float]$dotSz, [float]$dotSz)
    $dotBrush.Dispose()

    $g.Dispose()
    return $bmp
}

function Resize-Bitmap([System.Drawing.Bitmap]$src, [int]$targetSize) {
    $dst = New-Object System.Drawing.Bitmap($targetSize, $targetSize, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($dst)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($src, 0, 0, $targetSize, $targetSize)
    $g.Dispose()
    return $dst
}

# Render 512x512 master and downsample cleanly to all ICO sizes
$master = Render-MasterIcon 512
$preview = Resize-Bitmap $master 256
$preview.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

$sizes = @(16, 32, 48, 64, 128, 256)
$pngBlobs = @()
foreach ($s in $sizes) {
    $resized = Resize-Bitmap $master $s
    $ms = New-Object System.IO.MemoryStream
    $resized.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBlobs += ,($ms.ToArray())
    $ms.Dispose()
    $resized.Dispose()
}
$master.Dispose()

# Assemble standard PNG-in-ICO binary
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([uint16]0)             # Reserved
$bw.Write([uint16]1)             # Type = ICO
$bw.Write([uint16]$sizes.Count)  # Image count

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $blob = $pngBlobs[$i]
    $dimByte = if ($s -ge 256) { [byte]0 } else { [byte]$s }
    $bw.Write($dimByte)          # Width
    $bw.Write($dimByte)          # Height
    $bw.Write([byte]0)           # Palette
    $bw.Write([byte]0)           # Reserved
    $bw.Write([uint16]1)         # Color planes
    $bw.Write([uint16]32)        # Bits per pixel
    $bw.Write([uint32]$blob.Length)
    $bw.Write([uint32]$offset)
    $offset += $blob.Length
}
foreach ($blob in $pngBlobs) {
    $bw.Write($blob)
}
$bw.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $out.ToArray())
$bw.Dispose()
$out.Dispose()

Write-Output "Generated ICO: $icoPath ($((Get-Item $icoPath).Length) bytes)"
Write-Output "Generated PNG: $previewPath ($((Get-Item $previewPath).Length) bytes)"
