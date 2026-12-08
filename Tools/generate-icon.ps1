$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$outPath = Join-Path $repo 'icon.png'

Add-Type -AssemblyName System.Drawing

$size = 256
$bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
try {
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic

    # Deep maritime night sky gradient
    $skyRect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $skyBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 0)),
        (New-Object System.Drawing.Point(0, $size)),
        [System.Drawing.Color]::FromArgb(255, 8, 16, 36),
        [System.Drawing.Color]::FromArgb(255, 19, 44, 78))
    $g.FillRectangle($skyBrush, $skyRect)
    $skyBrush.Dispose()

    # Subtle stars
    $starBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(145, 220, 232, 255))
    foreach ($pt in @(@(26, 34, 2), @(62, 22, 2), @(94, 54, 1), @(214, 30, 2), @(234, 68, 2), @(196, 86, 1), @(38, 92, 1), @(164, 24, 1))) {
        [float]$sx = $pt[0]
        [float]$sy = $pt[1]
        [float]$sd = [float]$pt[2] * 1.4
        $g.FillEllipse($starBrush, $sx, $sy, $sd, $sd)
    }
    $starBrush.Dispose()

    # Flare glow center
    [float]$fx = 146.0
    [float]$fy = 96.0

    # Outer radial bloom
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse($fx - 86, $fy - 86, 172, 172)
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(215, 255, 92, 48)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 50, 30))
    $g.FillEllipse($pgb, $fx - 86, $fy - 86, 172, 172)
    $pgb.Dispose()
    $glowPath.Dispose()

    # Warm inner bloom
    $innerPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $innerPath.AddEllipse($fx - 38, $fy - 38, 76, 76)
    $innerPgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($innerPath)
    $innerPgb.CenterColor = [System.Drawing.Color]::FromArgb(255, 255, 236, 195)
    $innerPgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 110, 50))
    $g.FillEllipse($innerPgb, $fx - 38, $fy - 38, 76, 76)
    $innerPgb.Dispose()
    $innerPath.Dispose()

    # Smoke plume curving from boat below up to the burning flare
    $smokePen1 = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 210, 190, 185), [float]9.0)
    $smokePen1.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $smokePen1.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawBezier($smokePen1, [float]58, [float]196, [float]86, [float]170, [float]128, [float]138, $fx, [float]($fy + 6))
    $smokePen1.Dispose()

    $smokePen2 = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(145, 255, 185, 145), [float]3.6)
    $smokePen2.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $smokePen2.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawBezier($smokePen2, [float]62, [float]192, [float]90, [float]168, [float]130, [float]136, $fx, [float]($fy + 4))
    $smokePen2.Dispose()

    # Parachute canopy above the flare
    $cordPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(185, 240, 224, 196), [float]1.6)
    $g.DrawLine($cordPen, $fx, [float]($fy - 6), [float]($fx - 26), [float]($fy - 36))
    $g.DrawLine($cordPen, $fx, [float]($fy - 6), $fx, [float]($fy - 40))
    $g.DrawLine($cordPen, $fx, [float]($fy - 6), [float]($fx + 26), [float]($fy - 36))
    $cordPen.Dispose()

    $canopyPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $canopyPath.AddArc([float]($fx - 30), [float]($fy - 62), [float]60, [float]48, [float]180, [float]180)
    $canopyPath.CloseFigure()
    $canopyBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF($fx, [float]($fy - 62))),
        (New-Object System.Drawing.PointF($fx, [float]($fy - 32))),
        [System.Drawing.Color]::FromArgb(245, 232, 218, 192),
        [System.Drawing.Color]::FromArgb(245, 255, 135, 92))
    $g.FillPath($canopyBrush, $canopyPath)
    $canopyOutline = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 62, 32, 24), [float]1.8)
    $g.DrawPath($canopyOutline, $canopyPath)
    $canopyBrush.Dispose()
    $canopyOutline.Dispose()
    $canopyPath.Dispose()

    # 4-point crisp glare star + hot center
    $starPts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($fx, [float]($fy - 24))),
        (New-Object System.Drawing.PointF([float]($fx + 4.5), [float]($fy - 4.5))),
        (New-Object System.Drawing.PointF([float]($fx + 24), $fy)),
        (New-Object System.Drawing.PointF([float]($fx + 4.5), [float]($fy + 4.5))),
        (New-Object System.Drawing.PointF($fx, [float]($fy + 24))),
        (New-Object System.Drawing.PointF([float]($fx - 4.5), [float]($fy + 4.5))),
        (New-Object System.Drawing.PointF([float]($fx - 24), $fy)),
        (New-Object System.Drawing.PointF([float]($fx - 4.5), [float]($fy - 4.5)))
    )
    $coreBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 250, 232))
    $g.FillPolygon($coreBrush, $starPts)
    $g.FillEllipse($coreBrush, [float]($fx - 7), [float]($fy - 7), [float]14, [float]14)
    $coreBrush.Dispose()

    # Dark ocean surface
    $seaBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 188)),
        (New-Object System.Drawing.Point(0, $size)),
        [System.Drawing.Color]::FromArgb(255, 14, 34, 58),
        [System.Drawing.Color]::FromArgb(255, 6, 15, 28))
    $seaPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $seaPath.AddBezier(0, 198, 60, 188, 118, 206, 178, 194)
    $seaPath.AddBezier(178, 194, 212, 188, 236, 196, 256, 194)
    $seaPath.AddLine(256, 256, 0, 256)
    $seaPath.CloseFigure()
    $g.FillPath($seaBrush, $seaPath)
    $seaBrush.Dispose()
    $seaPath.Dispose()

    # Warm flare reflection on water
    $reflBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(95, 255, 92, 52))
    $g.FillEllipse($reflBrush, [float]($fx - 28), [float]196, [float]56, [float]10)
    $g.FillEllipse($reflBrush, [float]($fx - 18), [float]212, [float]36, [float]7)
    $reflBrush.Dispose()

    # Sailing vessel silhouette on the left swell
    $boatBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 12, 18, 30))
    $hullPts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF([float]34, [float]194)),
        (New-Object System.Drawing.PointF([float]88, [float]194)),
        (New-Object System.Drawing.PointF([float]79, [float]204)),
        (New-Object System.Drawing.PointF([float]42, [float]204))
    )
    $g.FillPolygon($boatBrush, $hullPts)
    $sailPts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF([float]58, [float]192)),
        (New-Object System.Drawing.PointF([float]58, [float]154)),
        (New-Object System.Drawing.PointF([float]80, [float]186))
    )
    $g.FillPolygon($boatBrush, $sailPts)
    $jibPts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF([float]55, [float]190)),
        (New-Object System.Drawing.PointF([float]55, [float]162)),
        (New-Object System.Drawing.PointF([float]38, [float]190))
    )
    $g.FillPolygon($boatBrush, $jibPts)
    $boatBrush.Dispose()

    $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "Generated $outPath (${size}x${size})"
}
finally {
    $g.Dispose()
    $bmp.Dispose()
}
