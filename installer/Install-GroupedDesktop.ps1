[CmdletBinding()]
param([switch]$InstallPawnIO, [switch]$InstallMouse)

$ErrorActionPreference = 'Stop'
$release = '0.7.3'
$appName = 'HHub.Desktop'
$packageVersion = [version]'0.7.3.0'
$certificate = Join-Path $PSScriptRoot 'HHub-Local-Publisher.cer'
$package = Join-Path $PSScriptRoot "HHub-$release-net11-Setup-x64.msix"
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$profile = Join-Path $env:LOCALAPPDATA 'Hhub-Rebuild\installed-plugins'
$windowsPowerShell = Join-Path $PSHOME 'powershell.exe'
$restartRequired = $false
$progressFile = Join-Path $PSScriptRoot 'hhub-install-progress.txt'

function Set-InstallProgress([int]$Percent) {
    [IO.File]::WriteAllText($progressFile, [string]$Percent)
}

function Quote-PowerShellLiteral([string]$Value) {
    "'" + $Value.Replace("'", "''") + "'"
}

function Invoke-SetupPrerequisites([bool]$TrustPublisher, [bool]$InstallRuntime, [bool]$InstallDriver) {
    if (!$TrustPublisher -and !$InstallRuntime -and !$InstallDriver) { return 0 }
    $parameters = @(
        '$directory = ' + (Quote-PowerShellLiteral $PSScriptRoot)
        '$installRuntime = $' + $InstallRuntime.ToString().ToLowerInvariant()
        '$installDriver = $' + $InstallDriver.ToString().ToLowerInvariant()
        '$trustPublisher = $' + $TrustPublisher.ToString().ToLowerInvariant()
        '$expectedThumbprint = ' + (Quote-PowerShellLiteral $publisher.Thumbprint)
    )
    $body = @'
$ErrorActionPreference = 'Stop'
$restart = $false
try {
    if ($installRuntime) {
        $runtime = Join-Path $directory 'dotnet-runtime-11.0.0-win-x64.exe'
        $signature = Get-AuthenticodeSignature -LiteralPath $runtime
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|,\s*)O=Microsoft Corporation(?:,|$)') {
            throw 'Invalid Microsoft .NET runtime signature.'
        }
        $process = Start-Process -FilePath $runtime -ArgumentList '/install','/quiet','/norestart' -Wait -PassThru
        if ($process.ExitCode -notin 0,3010) { throw "The .NET runtime installer returned $($process.ExitCode)." }
        $restart = $process.ExitCode -eq 3010
    }
    if ($installDriver) {
        $driver = Join-Path $directory 'PawnIO_setup.exe'
        $signature = Get-AuthenticodeSignature -LiteralPath $driver
        $expected = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'
        if ($signature.Status -ne 'Valid' -or (Get-FileHash -LiteralPath $driver -Algorithm SHA256).Hash -ne $expected) {
            throw 'Invalid PawnIO 2.2.0 signature or checksum.'
        }
        $process = Start-Process -FilePath $driver -ArgumentList '-install','-silent' -Wait -PassThru
        if ($process.ExitCode -notin 0,3010) { throw "The PawnIO installer returned $($process.ExitCode)." }
        $restart = $restart -or $process.ExitCode -eq 3010
    }
    if ($trustPublisher) {
        $cer = Join-Path $directory 'HHub-Local-Publisher.cer'
        if ((Get-PfxCertificate -FilePath $cer).Thumbprint -ne $expectedThumbprint) { throw 'HHub certificate changed.' }
        Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    }
    if ($restart) { exit 3010 }
    exit 0
} catch {
    [IO.File]::WriteAllText((Join-Path $directory 'hhub-install-error.txt'), $_.Exception.Message)
    exit 1
}
'@
    $source = ($parameters -join [Environment]::NewLine) + [Environment]::NewLine + $body
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($source))
    $process = Start-Process -FilePath $windowsPowerShell -Verb RunAs -ArgumentList '-NoProfile','-NonInteractive','-EncodedCommand',$encoded -Wait -PassThru -WindowStyle Hidden
    $process.ExitCode
}

try {
    Set-InstallProgress 12
    $publisher = Get-PfxCertificate -FilePath $certificate
    $signature = Get-AuthenticodeSignature -LiteralPath $package
    if ($signature.SignerCertificate.Thumbprint -ne $publisher.Thumbprint) { throw 'HHub package certificate mismatch.' }
    $installed = Get-AppxPackage -Name $appName
    $trusted = Test-Path -LiteralPath ("Cert:\LocalMachine\TrustedPeople\" + $publisher.Thumbprint)
    $hasRuntime = (Test-Path -LiteralPath $dotnet) -and (@(& $dotnet --list-runtimes) -match '^Microsoft\.NETCore\.App 11\.')
    $hasDriver = $null -ne (Get-Service -Name PawnIO -ErrorAction SilentlyContinue)
    $exitCode = Invoke-SetupPrerequisites (!$trusted) (!$hasRuntime) ($InstallPawnIO -and !$hasDriver)
    if ($exitCode -notin 0,3010) {
        if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'hhub-install-error.txt')) { exit 1 }
        throw "HHub prerequisites returned $exitCode."
    }
    $restartRequired = $exitCode -eq 3010
    Set-InstallProgress 38

    $shutdown = Join-Path $PSScriptRoot 'HHubCloseForSetup.exe'
    $legacy = Join-Path $env:LOCALAPPDATA 'Programs\HHub'
    if (Test-Path -LiteralPath (Join-Path $legacy 'Hhub.Tray.exe')) {
        & $shutdown --close-installation $legacy
        if ($LASTEXITCODE) { throw 'The previous EXE installation could not be closed.' }
    }
    if ($installed -and $installed.Version -lt $packageVersion) {
        & $shutdown --close-installation $installed.InstallLocation
        if ($LASTEXITCODE) { throw 'The previous HHub package could not be closed.' }
    }
    if (!$installed -or $installed.Version -lt $packageVersion) { Add-AppxPackage -Path $package }
    $installed = Get-AppxPackage -Name $appName
    if (!$installed -or $installed.Version -lt $packageVersion) { throw 'HHub MSIX registration did not finish.' }
    Set-InstallProgress 70
    $appIdentity = $installed.PackageFamilyName + '!HHub'
    $oldShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'HHub.lnk'
    if (Test-Path -LiteralPath $oldShortcut) {
        $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($oldShortcut)
        if ($shortcut.TargetPath -eq (Join-Path $legacy 'Hhub.Tray.exe') -or
            ($shortcut.TargetPath -eq (Join-Path $env:windir 'explorer.exe') -and
             $shortcut.Arguments -eq "shell:AppsFolder\$appIdentity")) {
            Remove-Item -LiteralPath $oldShortcut
        }
    }

    $tool = Join-Path $PSScriptRoot 'Hhub.PluginTool.dll'
    $plugins = @('hhub.system-monitor-0.1.6-net11-win-x64.hhub','hhub.device-discovery-0.1.3-net11-win-x64.hhub')
    if ($InstallMouse) { $plugins += 'hhub.mouse-1.0.12-net11-win-x64.hhub' }
    $previousSigners = @(
        '97B2D696AAD22003AA5B4E788DC172A5D84675B6B53B65D423E7FC5C0522F207'
        'C4A3F00FF1A966CFD80D9AF535757E1980A22AF33863283C5DA4E307'
        'C66C8C4C25BC2040053AD251A6B8250C702346AAF2ACD754EC2FE1ACEB16766D'
    )
    $env:DOTNET_HOST_PATH = $dotnet
    $completed = 0
    foreach ($plugin in $plugins) {
        $result = & $dotnet $tool install (Join-Path $PSScriptRoot $plugin) $certificate $profile @previousSigners
        if ($LASTEXITCODE) { throw "Could not install $plugin. $result" }
        $completed++
        Set-InstallProgress (70 + [int](22 * $completed / $plugins.Count))
    }
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'hhub-appid.txt'), $appIdentity)
    Set-InstallProgress 96
    if ($restartRequired) { exit 3010 }
} catch {
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'hhub-install-error.txt'), $_.Exception.Message)
    exit 1
}
