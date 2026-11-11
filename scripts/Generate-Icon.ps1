Add-Type -AssemblyName System.Drawing

$assetsDir = "C:\Antigravity\TNLaunch\Assets"
if (!(Test-Path $assetsDir)) {
    New-Item -ItemType Directory -Path $assetsDir -Force | Out-Null
}

function Draw-TNLauncherIcon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size / 256.0

    # 1. Rounded square background (TNBuilder professional light surface)
    $bgRect = New-Object System.Drawing.RectangleF((12 * $s), (12 * $s), (232 * $s), (232 * $s))
    $radius = 42 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($bgRect.X, $bgRect.Y, $d, $d, 180, 90)
    $path.AddArc($bgRect.Right - $d, $bgRect.Y, $d, $d, 270, 90)
    $path.AddArc($bgRect.Right - $d, $bgRect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($bgRect.X, $bgRect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF(0, $size)),
        [System.Drawing.Color]::FromArgb(255, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(255, 238, 241, 245)
    )
    $g.FillPath($bgBrush, $path)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 184, 196, 212), [Math]::Max(1.5, 4 * $s))
    $g.DrawPath($borderPen, $path)

    # 2. TechNapa Orange Gear (#ea670c) + Isometric 3D Cube in top-left
    $gearColor = [System.Drawing.Color]::FromArgb(255, 234, 103, 12)
    $gearBrush = New-Object System.Drawing.SolidBrush($gearColor)
    $cx = 92.0 * $s
    $cy = 92.0 * $s
    $outerR = 54.0 * $s
    $innerR = 40.0 * $s
    $holeR = 22.0 * $s

    for ($i = 0; $i -lt 8; $i++) {
        $angle = $i * 45.0
        $state = $g.Save()
        $g.TranslateTransform($cx, $cy)
        $g.RotateTransform($angle)
        $toothRect = New-Object System.Drawing.RectangleF((-10 * $s), (-$outerR), (20 * $s), ($outerR * 2))
        $g.FillRectangle($gearBrush, $toothRect)
        $g.Restore($state)
    }
    $g.FillEllipse($gearBrush, ($cx - $innerR), ($cy - $innerR), ($innerR * 2), ($innerR * 2))
    $holeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
    $g.FillEllipse($holeBrush, ($cx - $holeR), ($cy - $holeR), ($holeR * 2), ($holeR * 2))

    # Small 3D cube outline inside gear center
    $cubePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 28, 36, 48), [Math]::Max(1.2, 3.0 * $s))
    $rCube = 14.0 * $s
    $ptsCube = @(
        (New-Object System.Drawing.PointF($cx, ($cy - $rCube))),
        (New-Object System.Drawing.PointF(($cx + $rCube * 0.86), ($cy - $rCube * 0.5))),
        (New-Object System.Drawing.PointF(($cx + $rCube * 0.86), ($cy + $rCube * 0.5))),
        (New-Object System.Drawing.PointF($cx, ($cy + $rCube))),
        (New-Object System.Drawing.PointF(($cx - $rCube * 0.86), ($cy + $rCube * 0.5))),
        (New-Object System.Drawing.PointF(($cx - $rCube * 0.86), ($cy - $rCube * 0.5)))
    )
    $g.DrawPolygon($cubePen, $ptsCube)

    # 3. Foreground Launcher Command Bar / Quick-Launch Card (#0f62fe)
    $cardX = 76.0 * $s
    $cardY = 98.0 * $s
    $cardW = 144.0 * $s
    $cardH = 114.0 * $s
    $cardR = 22.0 * $s
    $cd = $cardR * 2

    $cPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cPath.AddArc($cardX, $cardY, $cd, $cd, 180, 90)
    $cPath.AddArc($cardX + $cardW - $cd, $cardY, $cd, $cd, 270, 90)
    $cPath.AddArc($cardX + $cardW - $cd, $cardY + $cardH - $cd, $cd, $cd, 0, 90)
    $cPath.AddArc($cardX, $cardY + $cardH - $cd, $cd, $cd, 90, 90)
    $cPath.CloseFigure()

    $whiteHaloPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(2.0, 7 * $s))
    $g.DrawPath($whiteHaloPen, $cPath)

    $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 15, 98, 254))
    $g.FillPath($accentBrush, $cPath)

    # Search input bar representation at top of blue card
    $searchBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 224, 237, 255))
    $g.FillRectangle($searchBrush, ($cardX + 18 * $s), ($cardY + 20 * $s), (108 * $s), [Math]::Max(3.0, 18 * $s))

    # Launch chevron ">" and list items in crisp white
    $whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1.8, 7 * $s))
    $whitePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $whitePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $whitePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $chevPts = @(
        (New-Object System.Drawing.PointF(($cardX + 24 * $s), ($cardY + 56 * $s))),
        (New-Object System.Drawing.PointF(($cardX + 42 * $s), ($cardY + 72 * $s))),
        (New-Object System.Drawing.PointF(($cardX + 24 * $s), ($cardY + 88 * $s)))
    )
    $g.DrawLines($whitePen, $chevPts)

    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillRectangle($whiteBrush, ($cardX + 56 * $s), ($cardY + 58 * $s), (70 * $s), [Math]::Max(2.0, 10 * $s))
    $g.FillRectangle($whiteBrush, ($cardX + 56 * $s), ($cardY + 78 * $s), (48 * $s), [Math]::Max(2.0, 10 * $s))

    # Small orange accent indicator dot on active row
    $g.FillEllipse($gearBrush, ($cardX + 112 * $s), ($cardY + 76 * $s), (14 * $s), (14 * $s))

    $g.Dispose()
    return $bmp
}

$bmp256 = Draw-TNLauncherIcon 256
$pngPath = Join-Path $assetsDir "app.png"
$bmp256.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp256.Dispose()

# Build multi-resolution .ico (16, 32, 48, 64, 128, 256)
$sizes = @(16, 32, 48, 64, 128, 256)
$pngBuffers = @()
foreach ($sz in $sizes) {
    $b = Draw-TNLauncherIcon $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBuffers += ,($ms.ToArray())
    $ms.Dispose()
    $b.Dispose()
}

$icoPath = Join-Path $assetsDir "app.ico"
$fs = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICONDIR header
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngBuffers[$i]
    $wByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $hByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($wByte)
    $bw.Write($hByte)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngBuffers[$i])
}

$bw.Flush()
$bw.Close()
$fs.Close()
Write-Host "Generated $pngPath and $icoPath successfully."
