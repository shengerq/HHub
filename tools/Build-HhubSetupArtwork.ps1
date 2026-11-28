param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$IconPath,
    [string]$AccentColor = '#0078D4'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null

$Width = 800
$CompactHeight = 500
$ExpandedHeight = 560
$Logo = $null
$LogoStream = $null
$P = $null
$Out = $null

function Html([string]$Value) { [Drawing.ColorTranslator]::FromHtml($Value) }

function Blend-Color([string]$From, [string]$To, [double]$Amount) {
    $start = Html $From
    $end = Html $To
    $red = [int][Math]::Round($start.R + ($end.R - $start.R) * $Amount)
    $green = [int][Math]::Round($start.G + ($end.G - $start.G) * $Amount)
    $blue = [int][Math]::Round($start.B + ($end.B - $start.B) * $Amount)
    return ('#{0:X2}{1:X2}{2:X2}' -f $red, $green, $blue)
}

function New-Canvas([int]$SizeWidth, [int]$SizeHeight) {
    $bitmap = [Drawing.Bitmap]::new($SizeWidth, $SizeHeight, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    return @($bitmap, $graphics)
}

function Flatten-Bitmap([Drawing.Bitmap]$Bitmap) {
    $flat = [Drawing.Bitmap]::new($Bitmap.Width, $Bitmap.Height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [Drawing.Graphics]::FromImage($flat)
    $graphics.Clear([Drawing.Color]::White)
    $graphics.DrawImage($Bitmap, 0, 0, $Bitmap.Width, $Bitmap.Height)
    $graphics.Dispose()
    return $flat
}

function Save-Canvas([Drawing.Bitmap]$Bitmap, [Drawing.Graphics]$Graphics, [string]$Name) {
    $Graphics.Dispose()
    $flat = Flatten-Bitmap $Bitmap
    $flat.Save((Join-Path $Out $Name), [Drawing.Imaging.ImageFormat]::Bmp)
    $flat.Dispose()
    $Bitmap.Dispose()
}

function New-RoundedPath([single]$X, [single]$Y, [single]$SizeWidth, [single]$SizeHeight, [single]$Radius) {
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = $Radius * 2
    $path.AddArc($X, $Y, $diameter, $diameter, 180, 90)
    $path.AddArc($X + $SizeWidth - $diameter, $Y, $diameter, $diameter, 270, 90)
    $path.AddArc($X + $SizeWidth - $diameter, $Y + $SizeHeight - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($X, $Y + $SizeHeight - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function Fill-Rounded($Graphics, [single]$X, [single]$Y, [single]$SizeWidth, [single]$SizeHeight, [single]$Radius, [Drawing.Color]$Color) {
    $path = New-RoundedPath $X $Y $SizeWidth $SizeHeight $Radius
    $brush = [Drawing.SolidBrush]::new($Color)
    try { $Graphics.FillPath($brush, $path) } finally { $brush.Dispose(); $path.Dispose() }
}

function Stroke-Rounded($Graphics, [single]$X, [single]$Y, [single]$SizeWidth, [single]$SizeHeight, [single]$Radius, [Drawing.Color]$Color, [single]$Thickness) {
    $path = New-RoundedPath $X $Y $SizeWidth $SizeHeight $Radius
    $pen = [Drawing.Pen]::new($Color, $Thickness)
    try { $Graphics.DrawPath($pen, $path) } finally { $pen.Dispose(); $path.Dispose() }
}

function Draw-Label($Graphics, [string]$Text, [string]$FontName, [single]$Size, [string]$Style,
    [string]$Color, [int]$X, [int]$Y, [int]$SizeWidth, [int]$SizeHeight, [string]$Align) {
    $fontStyle = [Drawing.FontStyle]::Regular
    if ($Style -eq 'Bold') { $fontStyle = [Drawing.FontStyle]::Bold }
    $font = [Drawing.Font]::new($FontName, $Size, $fontStyle, [Drawing.GraphicsUnit]::Pixel)
    $brush = [Drawing.SolidBrush]::new((Html $Color))
    $format = [Drawing.StringFormat]::new()
    $format.Alignment = [Drawing.StringAlignment]::$Align
    $format.LineAlignment = [Drawing.StringAlignment]::Center
    try {
        $Graphics.DrawString($Text, $font, $brush, [Drawing.RectangleF]::new($X, $Y, $SizeWidth, $SizeHeight), $format)
    }
    finally {
        $format.Dispose()
        $brush.Dispose()
        $font.Dispose()
    }
}

function Paint-Gradient([Drawing.Graphics]$Graphics, [int]$SizeWidth, [int]$SizeHeight) {
    # 纵向渐变：同一行的颜色完全一致，标题栏取 GradA 即可与客户区无缝衔接
    $rect = [Drawing.Rectangle]::new(0, 0, $SizeWidth, $SizeHeight)
    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new($rect, (Html $P.GradA), (Html $P.GradB), [single]90)
    try { $Graphics.FillRectangle($brush, 0, 0, $SizeWidth, $SizeHeight) } finally { $brush.Dispose() }
}

function Paint-AreaFade([Drawing.Graphics]$Graphics, [int]$SizeWidth, [int]$SizeHeight, [int]$StartY, [int]$EndY) {
    if ($EndY -gt $SizeHeight) { $EndY = $SizeHeight }
    $length = $EndY - $StartY
    $area = Html $P.Area
    if ($length -gt 0) {
        $shade = [Drawing.Bitmap]::new(1, $length, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        for ($offset = 0; $offset -lt $length; $offset++) {
            $alpha = [int][Math]::Round(255 * $offset / [Math]::Max(1, $length - 1))
            $shade.SetPixel(0, $offset, [Drawing.Color]::FromArgb($alpha, $area.R, $area.G, $area.B))
        }
        $Graphics.DrawImage($shade, [Drawing.Rectangle]::new(0, $StartY, $SizeWidth, $length))
        $shade.Dispose()
    }
    if ($EndY -lt $SizeHeight) {
        $brush = [Drawing.SolidBrush]::new($area)
        try { $Graphics.FillRectangle($brush, 0, $EndY, $SizeWidth, $SizeHeight - $EndY) } finally { $brush.Dispose() }
    }
}

function Paint-Bevel([Drawing.Graphics]$Graphics, [int]$SizeWidth, [int]$SizeHeight) {
    # 上/左亮边 + 下/右暗边：经典凸起倒角，配合圆角与描边让窗口“浮”起来
    $light = [Drawing.Pen]::new([Drawing.Color]::FromArgb(38, 255, 255, 255), 1)
    $dark = [Drawing.Pen]::new([Drawing.Color]::FromArgb(52, 0, 0, 0), 1)
    try {
        $Graphics.DrawLine($light, 12, 1.5, $SizeWidth - 12, 1.5)
        $Graphics.DrawLine($light, 1.5, 12, 1.5, $SizeHeight - 12)
        $Graphics.DrawLine($dark, 12, $SizeHeight - 1.5, $SizeWidth - 12, $SizeHeight - 1.5)
        $Graphics.DrawLine($dark, $SizeWidth - 1.5, 12, $SizeWidth - 1.5, $SizeHeight - 12)
    }
    finally { $light.Dispose(); $dark.Dispose() }
}

function Paint-TopHighlight([Drawing.Graphics]$Graphics, [int]$SizeWidth, [int]$SizeHeight) {
    # 顶部高光：营造“从上打光”的浮起感，避免看起来像凹陷
    $rect = [Drawing.Rectangle]::new(0, 0, $SizeWidth, 120)
    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new($rect,
        [Drawing.Color]::FromArgb(12, 255, 255, 255),
        [Drawing.Color]::FromArgb(0, 255, 255, 255), [single]90)
    try { $Graphics.FillRectangle($brush, 0, 0, $SizeWidth, 120) } finally { $brush.Dispose() }
}

function Paint-Plate([Drawing.Graphics]$Graphics, [single]$X, [single]$Y, [single]$SizeWidth, [single]$SizeHeight, [single]$Radius) {
    # 实色衬底：脚本里的不透明标签和勾选位图都按同一色填充，必须与之完全一致
    $plate = Html $P.Plate
    $path = New-RoundedPath $X $Y $SizeWidth $SizeHeight $Radius
    $brush = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb($P.PlateAlpha, $plate.R, $plate.G, $plate.B))
    try { $Graphics.FillPath($brush, $path) } finally { $brush.Dispose() }
    $pen = [Drawing.Pen]::new((Html $P.PlateBorder), 1)
    try { $Graphics.DrawPath($pen, $path) } finally { $pen.Dispose(); $path.Dispose() }
}

function Draw-Branding([Drawing.Graphics]$Graphics) {
    $Graphics.DrawImage($Logo, [Drawing.Rectangle]::new(356, 84, 88, 88))
    Draw-Label $Graphics 'HHub' 'Segoe UI' 46 'Bold' $P.Text 0 178 $Width 58 'Center'
}

function Draw-Card([Drawing.Graphics]$Graphics, [int]$X, [int]$Y, [int]$SizeWidth, [int]$SizeHeight) {
    Fill-Rounded $Graphics ($X + 2) ($Y + 10) $SizeWidth $SizeHeight 16 ([Drawing.Color]::FromArgb($P.ShadowAlpha, 0, 0, 0))
    Fill-Rounded $Graphics $X $Y $SizeWidth $SizeHeight 16 (Html $P.Card)
    Stroke-Rounded $Graphics $X $Y $SizeWidth $SizeHeight 16 (Html $P.CardBorder) 1
}

function Draw-WindowChrome([Drawing.Graphics]$Graphics, [int]$X, [int]$Y, [int]$SizeWidth, [int]$HeaderHeight) {
    Fill-Rounded $Graphics $X $Y $SizeWidth ($HeaderHeight + 16) 16 (Html $P.Chrome)
    $chromeBrush = [Drawing.SolidBrush]::new((Html $P.Chrome))
    try {
        $Graphics.FillRectangle($chromeBrush, $X, $Y + $HeaderHeight - 8, $SizeWidth, 16)
    } finally { $chromeBrush.Dispose() }
    $Graphics.DrawImage($Logo, [Drawing.Rectangle]::new($X + 16, $Y + 11, 22, 22))
    Draw-Label $Graphics 'HHub' 'Segoe UI' 14 'Bold' $P.Text ($X + 44) ($Y + 8) 80 28 'Near'
    foreach ($dot in 0..2) {
        $brush = [Drawing.SolidBrush]::new((Html $P.CardBorder))
        try { $Graphics.FillEllipse($brush, $X + $SizeWidth - 54 + 16 * $dot, $Y + 17, 6, 6) } finally { $brush.Dispose() }
    }
}

function Draw-DeviceRow([Drawing.Graphics]$Graphics, [int]$X, [int]$Y, [int]$SizeWidth, [string]$Accent, [int]$Battery) {
    Fill-Rounded $Graphics $X $Y $SizeWidth 54 10 (Html $P.Card)
    Stroke-Rounded $Graphics $X $Y $SizeWidth 54 10 (Html $P.CardBorder) 1
    $brush = [Drawing.SolidBrush]::new((Html $Accent))
    try { $Graphics.FillEllipse($brush, $X + 12, $Y + 13, 28, 28) } finally { $brush.Dispose() }
    Draw-Label $Graphics 'H' 'Segoe UI' 13 'Bold' '#FFFFFF' ($X + 12) ($Y + 13) 28 28 'Center'
    Fill-Rounded $Graphics ($X + 52) ($Y + 15) 92 8 4 (Html $P.Bar)
    Fill-Rounded $Graphics ($X + 52) ($Y + 31) 62 6 3 (Html $P.BarSoft)
    Fill-Rounded $Graphics ($X + $SizeWidth - 76) ($Y + 21) 48 12 6 (Html $P.TrackSoft)
    Fill-Rounded $Graphics ($X + $SizeWidth - 74) ($Y + 23) ([single]($Battery * 0.44)) 8 4 (Html $P.Accent)
    Draw-Label $Graphics "$Battery%" 'Segoe UI' 9 'Regular' $P.SubText ($X + $SizeWidth - 74) ($Y + 34) 44 12 'Center'
}

function Draw-SlideFrame([Drawing.Graphics]$Graphics, [string]$Title, [string]$Subtitle) {
    Draw-Label $Graphics $Title 'Microsoft YaHei UI' 30 'Bold' $P.Text 0 42 $Width 42 'Center'
    Draw-Label $Graphics $Subtitle 'Microsoft YaHei UI' 13 'Regular' $P.SubText 0 88 $Width 24 'Center'
}

function Read-IconImage([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $count = [BitConverter]::ToUInt16($bytes, 4)
    $bestOffset = 0
    $bestLength = 0
    $bestSize = -1
    for ($index = 0; $index -lt $count; $index++) {
        $entry = 6 + 16 * $index
        $size = [int]$bytes[$entry]
        if ($size -eq 0) { $size = 256 }
        if ($size -ge $bestSize) {
            $bestSize = $size
            $bestLength = [BitConverter]::ToUInt32($bytes, $entry + 8)
            $bestOffset = [BitConverter]::ToUInt32($bytes, $entry + 12)
        }
    }
    $script:LogoStream = [IO.MemoryStream]::new($bytes, $bestOffset, $bestLength, $false)
    return [Drawing.Image]::FromStream($script:LogoStream)
}

function New-PrimaryButton([string]$BasePath, [int]$X, [int]$Y, [int]$SizeWidth, [int]$SizeHeight,
    [string]$Text, [string]$Name) {
    $base = [Drawing.Bitmap]::FromFile($BasePath)
    $crop = $base.Clone([Drawing.Rectangle]::new($X, $Y, $SizeWidth, $SizeHeight), $base.PixelFormat)
    $base.Dispose()
    $graphics = [Drawing.Graphics]::FromImage($crop)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $path = New-RoundedPath 0 0 $SizeWidth $SizeHeight 9
    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.Rectangle]::new(0, 0, $SizeWidth, $SizeHeight),
        (Html $P.ButtonA), (Html $P.ButtonB), [single]90)
    try {
        $graphics.FillPath($brush, $path)
        Draw-Label $graphics $Text 'Microsoft YaHei UI' 14 'Bold' '#FFFFFF' 0 0 $SizeWidth $SizeHeight 'Center'
    }
    finally {
        $brush.Dispose()
        $path.Dispose()
        $graphics.Dispose()
    }
    $flat = Flatten-Bitmap $crop
    $flat.Save((Join-Path $Out $Name), [Drawing.Imaging.ImageFormat]::Bmp)
    $flat.Dispose()
    $crop.Dispose()
}

function Get-Palette([bool]$Dark) {
    $accent = $AccentColor
    $accentLight = Blend-Color $accent '#FFFFFF' 0.24
    $accentDark = Blend-Color $accent '#000000' 0.24
    $accentSoft = if ($Dark) { Blend-Color $accent '#1B1D22' 0.80 } else { Blend-Color $accent '#FFFFFF' 0.86 }
    $buttonA = Blend-Color $accent '#FFFFFF' 0.10
    $buttonB = Blend-Color $accent '#000000' 0.12
    if ($Dark) {
        return @{
            GradA = (Blend-Color $accent '#010306' 0.90); GradB = (Blend-Color $accent '#010306' 0.955)
            Area = '#040B12'; Text = '#FFFFFF'; SubText = '#C9D3DF'; Hint = '#BFC9D5'
            Card = '#22262D'; CardBorder = '#333A44'; Chrome = '#1D2128'
            Track = '#2A2F38'
            CheckBorder = '#7C8794'; Sidebar = '#1C2026'; Bar = '#3A4250'; BarSoft = '#2F3540'
            Chip = '#262B32'; Grid = '#333A45'; TrackSoft = '#2C313A'; ShadowAlpha = 70
            Plate = '#1B2631'; PlateAlpha = 255; PlateBorder = '#2C3A48'
            PlateSurface = '#1B2631'; InputBorder = '#33506C'
            Accent = $accent; AccentLight = $accentLight; AccentDark = $accentDark; AccentSoft = $accentSoft
            ButtonA = $buttonA; ButtonB = $buttonB
        }
    }
    return @{
        GradA = (Blend-Color $accent '#FFFFFF' 0.90); GradB = (Blend-Color $accent '#FFFFFF' 0.76)
        Area = '#FFFFFF'; Text = '#101214'; SubText = '#4F5A68'; Hint = '#5F6B7A'
        Card = '#FFFFFF'; CardBorder = '#E2EAF3'; Chrome = '#F7FAFD'
        Track = '#E9F0F7'
        CheckBorder = '#A9B2BE'; Sidebar = '#F4F8FC'; Bar = '#DDE7F0'; BarSoft = '#EDF3F9'
        Chip = '#F2F7FC'; Grid = '#EAF0F7'; TrackSoft = '#E7EFF7'; ShadowAlpha = 14
        Plate = '#F6F7F8'; PlateAlpha = 255; PlateBorder = '#DFE7EF'
        PlateSurface = '#F6F7F8'; InputBorder = '#C9D7E5'
        Accent = $accent; AccentLight = $accentLight; AccentDark = $accentDark; AccentSoft = $accentSoft
        ButtonA = $buttonA; ButtonB = $buttonB
    }
}

$Logo = Read-IconImage $IconPath

foreach ($dark in @($false, $true)) {
    $P = Get-Palette $dark
    $prefix = if ($dark) { 'dark-' } else { 'light-' }
    $Out = $OutputDirectory
    [IO.Directory]::CreateDirectory($Out) | Out-Null

    # 欢迎页（普通）
    $pair = New-Canvas $Width $CompactHeight
    $bitmap = $pair[0]; $graphics = $pair[1]
    Paint-Gradient $graphics $Width $CompactHeight
    Paint-AreaFade $graphics $Width $CompactHeight 250 380
    Paint-TopHighlight $graphics $Width $CompactHeight
    Draw-Branding $graphics
    Paint-Plate $graphics 18 446 764 40 10
    Draw-Label $graphics '一个可以统一多品牌的驱动平台' 'Microsoft YaHei UI' 14 'Regular' $P.SubText 0 384 800 28 'Center'
    Paint-Bevel $graphics $Width $CompactHeight
    $closeCrop = $bitmap.Clone([Drawing.Rectangle]::new(762, 16, 24, 24), $bitmap.PixelFormat)
    Save-Canvas $bitmap $graphics ($prefix + 'welcome.bmp')
    $welcomePath = Join-Path $Out ($prefix + 'welcome.bmp')

    # 关闭按钮（×）：背景裁自同一位置的渐变，和页面无缝
    $closePair = New-Canvas 24 24
    $closeBmp = $closePair[0]; $closeG = $closePair[1]
    $closeG.DrawImage($closeCrop, 0, 0, 24, 24)
    $closePen = [Drawing.Pen]::new((Html $P.Hint), 1.6)
    try {
        $closeG.DrawLine($closePen, 7, 7, 17, 17)
        $closeG.DrawLine($closePen, 17, 7, 7, 17)
    }
    finally { $closePen.Dispose(); $closeCrop.Dispose() }
    Save-Canvas $closeBmp $closeG ($prefix + 'close.bmp')

    # 欢迎页（展开选项）
    $pair = New-Canvas $Width $ExpandedHeight
    $bitmap = $pair[0]; $graphics = $pair[1]
    Paint-Gradient $graphics $Width $ExpandedHeight
    Paint-AreaFade $graphics $Width $ExpandedHeight 250 380
    Paint-TopHighlight $graphics $Width $ExpandedHeight
    Draw-Branding $graphics
    Paint-Plate $graphics 18 366 764 172 14
    Stroke-Rounded $graphics 26.5 382.5 687 31 8 (Html $P.InputBorder) 1
    Paint-Bevel $graphics $Width $ExpandedHeight
    Save-Canvas $bitmap $graphics ($prefix + 'welcome-expanded.bmp')
    $expandedPath = Join-Path $Out ($prefix + 'welcome-expanded.bmp')

    # 完成页
    $pair = New-Canvas $Width $CompactHeight
    $bitmap = $pair[0]; $graphics = $pair[1]
    Paint-Gradient $graphics $Width $CompactHeight
    Paint-AreaFade $graphics $Width $CompactHeight 250 380
    Paint-TopHighlight $graphics $Width $CompactHeight
    $graphics.DrawImage($Logo, [Drawing.Rectangle]::new(360, 74, 80, 80))
    Draw-Label $graphics 'HHub' 'Segoe UI' 42 'Bold' $P.Text 0 162 $Width 52 'Center'
    Draw-Label $graphics '安装完成，可以开始使用' 'Microsoft YaHei UI' 13 'Regular' $P.SubText 0 224 $Width 24 'Center'
    Paint-Bevel $graphics $Width $CompactHeight
    Save-Canvas $bitmap $graphics ($prefix + 'finished.bmp')
    $finishedPath = Join-Path $Out ($prefix + 'finished.bmp')

    # 进度页轮播图
    $slides = @(
        @('外设一屏统管', '设备、电量与插件，都在同一个窗口', 0),
        @('实时系统监测', 'CPU、显卡、内存与网络，随时掌握', 1),
        @('轻量原生托盘', '关窗后仍在托盘提供设备状态', 2)
    )
    foreach ($slide in $slides) {
        $pair = New-Canvas $Width $CompactHeight
        $bitmap = $pair[0]; $graphics = $pair[1]
        Paint-Gradient $graphics $Width $CompactHeight
        Paint-AreaFade $graphics $Width $CompactHeight 250 380
        Paint-TopHighlight $graphics $Width $CompactHeight
        Draw-SlideFrame $graphics $slide[0] $slide[1]
        $cardX = 118; $cardY = 132; $cardW = 564; $cardH = 286
        Draw-Card $graphics $cardX $cardY $cardW $cardH
        Draw-WindowChrome $graphics $cardX $cardY $cardW 44
        $sidebarBrush = [Drawing.SolidBrush]::new((Html $P.Sidebar))
        switch ($slide[2]) {
            0 {
                $graphics.FillRectangle($sidebarBrush, $cardX + 1, $cardY + 44, 74, $cardH - 45)
                foreach ($row in 0..2) {
                    $accent = if ($row -eq 0) { $P.Accent } else { $P.Bar }
                    Fill-Rounded $graphics ($cardX + 20) ($cardY + 62 + 44 * $row) 34 30 8 (Html $accent)
                }
                Draw-Label $graphics '设备' 'Microsoft YaHei UI' 11 'Bold' $P.Text ($cardX + 92) ($cardY + 54) 160 20 'Near'
                Draw-DeviceRow $graphics ($cardX + 92) ($cardY + 80) ($cardW - 116) $P.Accent 86
                Draw-DeviceRow $graphics ($cardX + 92) ($cardY + 144) ($cardW - 116) $P.AccentLight 64
                Draw-DeviceRow $graphics ($cardX + 92) ($cardY + 208) ($cardW - 116) $P.AccentDark 38
            }
            1 {
                $graphics.FillRectangle($sidebarBrush, $cardX + 1, $cardY + 44, 74, $cardH - 45)
                Fill-Rounded $graphics ($cardX + 20) ($cardY + 62) 34 30 8 (Html $P.Accent)
                Fill-Rounded $graphics ($cardX + 20) ($cardY + 100) 34 30 8 (Html $P.Bar)
                Draw-Label $graphics '性能' 'Microsoft YaHei UI' 11 'Bold' $P.Text ($cardX + 92) ($cardY + 54) 160 20 'Near'
                $chartX = $cardX + 92; $chartY = $cardY + 82; $chartW = 300; $chartH = 174
                foreach ($line in 0..3) {
                    $pen = [Drawing.Pen]::new((Html $P.Grid), 1)
                    try { $graphics.DrawLine($pen, $chartX, $chartY + 34 * $line, $chartX + $chartW, $chartY + 34 * $line) } finally { $pen.Dispose() }
                }
                $heights = 46, 92, 64, 118, 88, 132, 104
                $points = @()
                foreach ($index in 0..($heights.Count - 1)) {
                    $points += [Drawing.PointF]::new([single]($chartX + 46 * $index), [single]($chartY + $chartH - $heights[$index]))
                }
                $area = @([Drawing.PointF]::new([single]$chartX, [single]($chartY + $chartH))) + $points +
                    @([Drawing.PointF]::new([single]($chartX + 46 * ($heights.Count - 1)), [single]($chartY + $chartH)))
                $chartAccent = Html $P.Accent
                $areaBrush = [Drawing.Drawing2D.LinearGradientBrush]::new(
                    [Drawing.Rectangle]::new($chartX, $chartY, $chartW, $chartH),
                    [Drawing.Color]::FromArgb(86, $chartAccent.R, $chartAccent.G, $chartAccent.B),
                    [Drawing.Color]::FromArgb(6, $chartAccent.R, $chartAccent.G, $chartAccent.B), [single]90)
                try { $graphics.FillPolygon($areaBrush, [Drawing.PointF[]]$area) } finally { $areaBrush.Dispose() }
                $pen = [Drawing.Pen]::new((Html $P.Accent), 2.4)
                try { $graphics.DrawLines($pen, [Drawing.PointF[]]$points) } finally { $pen.Dispose() }
                $stats = @(@('CPU', '28%', $P.Accent), @('GPU', '46%', $P.AccentLight), @('内存', '52%', $P.AccentDark), @('网络', '1.2 MB/s', $P.Accent))
                foreach ($index in 0..3) {
                    $sx = $cardX + 410 + 72 * ($index % 2)
                    $sy = $cardY + 82 + 92 * [Math]::Floor($index / 2)
                    Fill-Rounded $graphics $sx $sy 62 78 10 (Html $P.Chip)
                    Stroke-Rounded $graphics $sx $sy 62 78 10 (Html $P.CardBorder) 1
                    Fill-Rounded $graphics ($sx + 16) ($sy + 14) 30 5 3 (Html $stats[$index][2])
                    Draw-Label $graphics $stats[$index][0] 'Microsoft YaHei UI' 8 'Regular' $P.Hint $sx ($sy + 24) 62 12 'Center'
                    Draw-Label $graphics $stats[$index][1] 'Segoe UI' 10 'Bold' $P.Text $sx ($sy + 38) 62 18 'Center'
                }
            }
            2 {
                Fill-Rounded $graphics ($cardX + 18) ($cardY + 58) 300 208 12 (Html $P.Card)
                Stroke-Rounded $graphics ($cardX + 18) ($cardY + 58) 300 208 12 (Html $P.CardBorder) 1
                Fill-Rounded $graphics ($cardX + 34) ($cardY + 76) 110 9 4 (Html $P.Bar)
                Fill-Rounded $graphics ($cardX + 34) ($cardY + 98) 250 8 4 (Html $P.BarSoft)
                Fill-Rounded $graphics ($cardX + 34) ($cardY + 116) 210 8 4 (Html $P.BarSoft)
                Fill-Rounded $graphics ($cardX + 34) ($cardY + 134) 230 8 4 (Html $P.BarSoft)
                Fill-Rounded $graphics ($cardX + 34) ($cardY + 168) 250 62 10 (Html $P.Chip)
                Fill-Rounded $graphics ($cardX + 294) ($cardY + 56) 246 176 14 (Html $P.Card)
                Stroke-Rounded $graphics ($cardX + 294) ($cardY + 56) 246 176 14 (Html $P.CardBorder) 1
                Draw-Label $graphics 'HHub 托盘' 'Microsoft YaHei UI' 10 'Bold' $P.Text ($cardX + 312) ($cardY + 64) 200 22 'Near'
                foreach ($row in 0..2) {
                    $rx = $cardX + 310; $ry = $cardY + 96 + 42 * $row
                    $accent = @($P.Accent, $P.AccentLight, $P.AccentDark)[$row]
                    $brush = [Drawing.SolidBrush]::new((Html $accent))
                    try { $graphics.FillEllipse($brush, $rx, $ry, 24, 24) } finally { $brush.Dispose() }
                    Fill-Rounded $graphics ($rx + 34) ($ry + 4) 88 7 3 (Html $P.Bar)
                    Fill-Rounded $graphics ($rx + 34) ($ry + 16) 54 6 3 (Html $P.BarSoft)
                    Fill-Rounded $graphics ($rx + 140) ($ry + 7) 52 11 5 (Html $P.TrackSoft)
                    Fill-Rounded $graphics ($rx + 142) ($ry + 9) 32 7 3 (Html $P.Accent)
                }
                Fill-Rounded $graphics ($cardX + 18) ($cardY + 240) 522 22 6 (Html $P.Chip)
            }
        }
        $sidebarBrush.Dispose()
        Paint-Plate $graphics 18 442 764 40 10
        Paint-Bevel $graphics $Width $CompactHeight
        Save-Canvas $bitmap $graphics ($prefix + "progress-$($slide[2]).bmp")
    }

    # 主按钮，底图取自对应主题的实际背景
    New-PrimaryButton $welcomePath 327 300 146 46 '立即安装' ($prefix + 'button-install.bmp')
    New-PrimaryButton $finishedPath 327 286 146 46 '完成安装' ($prefix + 'button-finish.bmp')

    # 展开/收起箭头
    foreach ($direction in @('down', 'up')) {
        $pair = New-Canvas 12 8
        $bitmap = $pair[0]; $graphics = $pair[1]
        $graphics.Clear((Html $P.PlateSurface))
        $pen = [Drawing.Pen]::new((Html $P.Hint), 1.6)
        try {
            if ($direction -eq 'down') {
                $graphics.DrawLines($pen, [Drawing.PointF[]]@(
                    [Drawing.PointF]::new(2.5, 2.5), [Drawing.PointF]::new(6, 6), [Drawing.PointF]::new(9.5, 2.5)))
            }
            else {
                $graphics.DrawLines($pen, [Drawing.PointF[]]@(
                    [Drawing.PointF]::new(2.5, 5.5), [Drawing.PointF]::new(6, 2), [Drawing.PointF]::new(9.5, 5.5)))
            }
        }
        finally { $pen.Dispose() }
        Save-Canvas $bitmap $graphics ($prefix + "chevron-$direction.bmp")
    }

    # 勾选框（选中 / 未选中）
    foreach ($state in @('on', 'off')) {
        $pair = New-Canvas 18 18
        $bitmap = $pair[0]; $graphics = $pair[1]
        $graphics.Clear((Html $P.PlateSurface))
        if ($state -eq 'on') {
            Fill-Rounded $graphics 0.5 0.5 17 17 4 (Html $P.Accent)
            $pen = [Drawing.Pen]::new([Drawing.Color]::White, 2)
            try {
                $graphics.DrawLines($pen, [Drawing.PointF[]]@(
                    [Drawing.PointF]::new(4.5, 9), [Drawing.PointF]::new(7.5, 12), [Drawing.PointF]::new(13.5, 5.5)))
            }
            finally { $pen.Dispose() }
        }
        else {
            Fill-Rounded $graphics 0.5 0.5 17 17 4 (Html $P.PlateSurface)
            Stroke-Rounded $graphics 0.5 0.5 17 17 4 (Html $P.CheckBorder) 1.2
        }
        Save-Canvas $bitmap $graphics ($prefix + "check-$state.bmp")
    }

    # 浏览按钮（强调色实心按钮，13px 文字保证清晰）
    $pair = New-Canvas 56 32
    $bitmap = $pair[0]; $graphics = $pair[1]
    $graphics.Clear((Html $P.PlateSurface))
    $browsePath = New-RoundedPath 0 0 56 32 8
    $browseBrush = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.Rectangle]::new(0, 0, 56, 32), (Html $P.ButtonA), (Html $P.ButtonB), [single]90)
    try {
        $graphics.FillPath($browseBrush, $browsePath)
        Draw-Label $graphics '浏览' 'Microsoft YaHei UI' 13 'Bold' '#FFFFFF' 0 0 56 32 'Center'
    }
    finally {
        $browseBrush.Dispose()
        $browsePath.Dispose()
    }
    Save-Canvas $bitmap $graphics ($prefix + 'button-browse.bmp')
}

if ($LogoStream) { $LogoStream.Dispose() }
if ($Logo) { $Logo.Dispose() }
Get-ChildItem -LiteralPath $OutputDirectory -Directory | ForEach-Object {
    Get-ChildItem -LiteralPath $_.FullName -File | Select-Object @{n='Theme';e={$_.Directory.Name}}, Name, Length
}
