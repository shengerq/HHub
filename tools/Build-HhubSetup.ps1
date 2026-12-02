param(
    [string]$PayloadDirectory,
    [string]$OutputDirectory,
    [string]$Version,
    [string]$AccentColor,
    [string]$CompilerPath,
    [string]$StarterPackagesDirectory
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\Hhub.Desktop\Hhub.Desktop.csproj'
$installer = Join-Path $repo 'installer\HhubSetup.iss'
$artworkScript = Join-Path $PSScriptRoot 'Build-HhubSetupArtwork.ps1'
$icon = Join-Path $repo 'src\Hhub.App\Assets\Hhub.ico'

function Read-AccentColor {
    try {
        $dwm = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\DWM' -ErrorAction Stop
        $value = [uint32]$dwm.AccentColor
        $red = $value -band 0xFF
        $green = ($value -shr 8) -band 0xFF
        $blue = ($value -shr 16) -band 0xFF
        return ('#{0:X2}{1:X2}{2:X2}' -f $red, $green, $blue)
    }
    catch {
        return '#0078D4'
    }
}

function ConvertTo-Bgr([int]$Red, [int]$Green, [int]$Blue) {
    return (($Blue -shl 16) -bor ($Green -shl 8) -bor $Red)
}

function Blend-Hex([string]$From, [string]$To, [double]$Amount) {
    $start = [Drawing.ColorTranslator]::FromHtml($From)
    $end = [Drawing.ColorTranslator]::FromHtml($To)
    $red = [int][Math]::Round($start.R + ($end.R - $start.R) * $Amount)
    $green = [int][Math]::Round($start.G + ($end.G - $start.G) * $Amount)
    $blue = [int][Math]::Round($start.B + ($end.B - $start.B) * $Amount)
    return ('#{0:X2}{1:X2}{2:X2}' -f $red, $green, $blue)
}

function Read-PixelBgr([string]$Path, [int]$X, [int]$Y) {
    # 采样页面右上角附近的实际像素，作为叉号按钮 2px 内边距的填充色，避免出现色块边框
    $bitmap = [Drawing.Bitmap]::FromFile($Path)
    try {
        $pixel = $bitmap.GetPixel($X, $Y)
        return ConvertTo-Bgr $pixel.R $pixel.G $pixel.B
    }
    finally { $bitmap.Dispose() }
}

if (-not $Version) {
    $match = Select-String -Path $project -Pattern '<Version>([^<]+)</Version>'
    if (-not $match) { throw "无法从 $project 读取版本号。" }
    $Version = $match.Matches[0].Groups[1].Value.Trim()
}
if (-not $PayloadDirectory) { $PayloadDirectory = Join-Path $repo "artifacts\release\$Version\Hhub" }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo "artifacts\release\$Version" }
if (-not $AccentColor) { $AccentColor = Read-AccentColor }
if (-not $CompilerPath) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $CompilerPath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $CompilerPath -or -not (Test-Path $CompilerPath)) { throw '未找到 Inno Setup 6 编译器（ISCC.exe）。' }

foreach ($required in 'Hhub.exe', 'Hhub.Desktop.dll', 'Assets\Hhub.ico', 'dotnet\host') {
    if (-not (Test-Path (Join-Path $PayloadDirectory $required))) {
        throw "主体包不完整，缺少 $required：$PayloadDirectory"
    }
}

$starterDefine = @()
if ($StarterPackagesDirectory) {
    $starterFullPath = (Resolve-Path -LiteralPath $StarterPackagesDirectory).ProviderPath
    foreach ($id in 'hhub.system-monitor', 'hhub.device-discovery', 'hhub.phone-remote') {
        if (!(Test-Path -LiteralPath (Join-Path $starterFullPath "$id.hhub") -PathType Leaf)) {
            throw "Missing starter plugin package: $id.hhub"
        }
    }
    $starterDefine += "/DStarterPackagesDir=$starterFullPath"
}

Add-Type -AssemblyName System.Drawing
if ($AccentColor -notmatch '^#[0-9A-Fa-f]{6}$') { throw "强调色格式应为 #RRGGBB：$AccentColor" }
$accentRgb = [Drawing.ColorTranslator]::FromHtml($AccentColor)
$linkLight = $AccentColor
$linkDark = Blend-Hex $AccentColor '#FFFFFF' 0.42
$linkLightBgr = ConvertTo-Bgr $accentRgb.R $accentRgb.G $accentRgb.B
$linkDarkRgb = [Drawing.ColorTranslator]::FromHtml($linkDark)
$linkDarkBgr = ConvertTo-Bgr $linkDarkRgb.R $linkDarkRgb.G $linkDarkRgb.B
# 文字衬底合成后的实色，脚本里的不透明标签用它作为背景色，才能与图片上的半透明衬底无缝
$plateRgb = [Drawing.ColorTranslator]::FromHtml('#1B2631')
$plateBgr = ConvertTo-Bgr $plateRgb.R $plateRgb.G $plateRgb.B
$plateLightRgb = [Drawing.ColorTranslator]::FromHtml('#F6F7F8')
$plateLightBgr = ConvertTo-Bgr $plateLightRgb.R $plateLightRgb.G $plateLightRgb.B

$stamp = [Guid]::NewGuid().ToString('N')
$artworkDir = Join-Path $env:TEMP "hhub-setup-artwork-$stamp"
$outputTemp = Join-Path $env:TEMP "hhub-setup-out-$stamp"

try {
    Write-Host "生成安装界面资源（强调色 $AccentColor）..."
    & $artworkScript -OutputDirectory $artworkDir -IconPath $icon -AccentColor $AccentColor | Out-Null
    $pageTopBgr = Read-PixelBgr (Join-Path $artworkDir 'dark-welcome.bmp') 774 28
    $pageTopLightBgr = Read-PixelBgr (Join-Path $artworkDir 'light-welcome.bmp') 774 28

    Write-Host "编译安装包（HHub $Version）..."
    & $CompilerPath /Qp `
        "/DPayloadDir=$PayloadDirectory" `
        "/DInstallerOutputDir=$outputTemp" `
        "/DArtworkDir=$artworkDir" `
        "/DHhubVersion=$Version" `
        "/DAccentLinkBgr=$linkLightBgr" `
        "/DAccentLinkDarkBgr=$linkDarkBgr" `
        "/DPlateBgr=$plateBgr" `
        "/DPlateLightBgr=$plateLightBgr" `
        "/DPageTopBgr=$pageTopBgr" `
        "/DPageTopLightBgr=$pageTopLightBgr" `
        @starterDefine $installer
    if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败，退出码 $LASTEXITCODE。" }

    $built = Join-Path $outputTemp "HHub-$Version-Setup-x64.exe"
    if (-not (Test-Path $built)) { throw "未找到编译产物：$built" }
    [IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
    $destination = Join-Path $OutputDirectory "HHub-$Version-Setup-x64.exe"
    Copy-Item -LiteralPath $built -Destination $destination -Force
    $hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "安装包：$destination"
    Write-Host "SHA256：$hash"
    Write-Host "系统强调色：$AccentColor"
}
finally {
    if (Test-Path $artworkDir) { Remove-Item -LiteralPath $artworkDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $outputTemp) { Remove-Item -LiteralPath $outputTemp -Recurse -Force -ErrorAction SilentlyContinue }
}
