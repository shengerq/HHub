param([Parameter(Mandatory)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
function Paint([string]$Name, [int]$Width, [int]$Height, [scriptblock]$Draw) {
    $canvas = [Drawing.Bitmap]::new($Width, $Height)
    $graphics = [Drawing.Graphics]::FromImage($canvas)
    try {
        $graphics.SmoothingMode = 'AntiAlias'
        & $Draw $graphics $Width $Height
        $format = if ($Name.EndsWith('.bmp')) { [Drawing.Imaging.ImageFormat]::Bmp } else { [Drawing.Imaging.ImageFormat]::Png }
        $canvas.Save((Join-Path $OutputDirectory $Name), $format)
    } finally {
        $graphics.Dispose()
        $canvas.Dispose()
    }
}

function Fill($Graphics, [string]$Color, [int]$X, [int]$Y, [int]$Width, [int]$Height) {
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Color))
    try { $Graphics.FillRectangle($brush, $X, $Y, $Width, $Height) } finally { $brush.Dispose() }
}

Paint 'hhub-wizard-background.png' 1000 720 {
    param($g, $width, $height)
    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.Rectangle]::new(0, 0, $width, $height),
        [Drawing.ColorTranslator]::FromHtml('#E8F5FC'),
        [Drawing.ColorTranslator]::FromHtml('#FBFDFF'), [single]80)
    try { $g.FillRectangle($brush, 0, 0, $width, $height) } finally { $brush.Dispose() }
}

foreach ($slide in 0..2) {
    Paint "hhub-slide-$slide.bmp" 820 184 {
        param($g, $width, $height)
        $g.Clear([Drawing.ColorTranslator]::FromHtml('#F2F9FF'))
        Fill $g '#D7E8F7' 1 1 818 182
        Fill $g '#FFFFFF' 3 3 814 178
        Fill $g '#E6F4FE' 3 3 814 28
        Fill $g '#1787D3' 14 14 37 6
        switch ($slide) {
            0 {
                foreach ($column in 0..2) {
                    $x = 34 + 259 * $column
                    Fill $g '#EBF6FD' $x 52 234 101
                    Fill $g '#38A7E5' ($x + 18) 71 106 7
                    Fill $g '#B9D9F0' ($x + 18) 92 161 5
                    Fill $g '#B9D9F0' ($x + 18) 110 110 5
                }
            }
            1 {
                foreach ($column in 0..8) {
                    $x = 52 + 79 * $column
                    $height = @(38,63,48,89,60,97,71,103,87)[$column]
                    Fill $g '#45A6E9' $x (151 - $height) 45 $height
                }
            }
            2 {
                Fill $g '#EAF6FD' 82 55 656 89
                Fill $g '#B9DBF4' 117 84 475 31
                Fill $g '#1588D4' 123 90 339 19
                Fill $g '#B9DBF4' 592 92 10 14
                Fill $g '#D6E9FA' 632 95 64 8
            }
        }
    }
}
