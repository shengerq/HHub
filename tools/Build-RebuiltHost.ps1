param(
    [string]$Dotnet = 'dotnet',
    [string]$CppCompiler = 'g++.exe',
    [switch]$Package,
    [switch]$UnifiedRelease,
    [string]$RuntimeDirectory,
    [string]$ReleasePluginSigner,
    [string]$ValidationPluginSigner,
    [string]$UnifiedOutputDirectory
)

$ErrorActionPreference = 'Stop'

function Export-AppManifest([string]$AppHost, [string]$Destination) {
    if (!('Hhub.Build.ResourceReader' -as [type])) {
        Add-Type -TypeDefinition @'
namespace Hhub.Build {
    using System;
    using System.Runtime.InteropServices;

    public static class ResourceReader {
        [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", EntryPoint = "FindResourceW")]
        private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern uint SizeofResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        public static byte[] ReadManifest(string path) {
            IntPtr module = LoadLibraryEx(path, IntPtr.Zero, 2);
            if (module == IntPtr.Zero) throw new InvalidOperationException("Cannot open the published app host resources.");
            try {
                IntPtr resource = FindResource(module, new IntPtr(1), new IntPtr(24));
                if (resource == IntPtr.Zero) throw new InvalidOperationException("The published app host has no manifest.");
                IntPtr data = LockResource(LoadResource(module, resource));
                int size = checked((int)SizeofResource(module, resource));
                if (data == IntPtr.Zero || size == 0) throw new InvalidOperationException("Cannot read the published app manifest.");
                byte[] manifest = new byte[size];
                Marshal.Copy(data, manifest, 0, size);
                return manifest;
            }
            finally { FreeLibrary(module); }
        }
    }
}
'@
    }
    [IO.File]::WriteAllBytes($Destination, [Hhub.Build.ResourceReader]::ReadManifest($AppHost))
}

$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\Hhub.Desktop\Hhub.Desktop.csproj'
$output = Join-Path $repo 'src\Hhub.Desktop\bin\x64\Release\net11.0-windows10.0.22621.0\win-x64'
$buildOutput = $output
$traySource = Join-Path $repo 'src\Hhub.Tray'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($UnifiedRelease -and (!$Package -or !$RuntimeDirectory)) {
    throw 'Unified release requires -Package and a local -RuntimeDirectory.'
}
$compiler = (Get-Command $CppCompiler -CommandType Application).Source
$windres = Join-Path (Split-Path -Parent $compiler) 'windres.exe'
$staging = $null
try {
    if ($Package) {
        $staging = [IO.Directory]::CreateTempSubdirectory('hhub-host-package-').FullName
        $output = Join-Path $staging 'app'
        $buildOutput = Join-Path $staging 'build'
        $resource = Join-Path $staging 'Hhub.Tray.res'
        $publish = @('publish', $project, '-c', 'Release', '-p:Platform=x64', '-p:DebugType=None',
            '-p:DebugSymbols=false', "-p:OutDir=$buildOutput/", '-o', $output, '--nologo')
        if ($UnifiedRelease) {
            $publish += @('-p:SelfContained=false', '-p:AppHostRelativeDotNet=dotnet')
            if ($ReleasePluginSigner) { $publish += "-p:HhubReleasePluginSigner=$ReleasePluginSigner" }
            if ($ValidationPluginSigner) { $publish += "-p:HhubValidationPluginSigner=$ValidationPluginSigner" }
        }
        & $Dotnet @publish
    }
    else {
        $resource = Join-Path $repo 'src\Hhub.Desktop\obj\Hhub.Tray.res'
        & $Dotnet build $project -c Release -p:Platform=x64 --nologo
    }
    if ($LASTEXITCODE) { throw "WinUI build failed ($LASTEXITCODE)." }

    if ($Package) {
        # WinUI generates the app PRI and XAML binaries in the build directory.
        foreach ($resourceName in 'Hhub.Desktop.pri', 'App.xbf') {
            Copy-Item -LiteralPath (Join-Path $buildOutput $resourceName) -Destination $output -Force
        }
    }

    $trayName = if ($UnifiedRelease) { 'Hhub.exe' } else { 'Hhub.Tray.exe' }
    $tray = Join-Path $output $trayName
    if ($UnifiedRelease) {
        $config = Get-Content -LiteralPath (Join-Path $output 'Hhub.Desktop.runtimeconfig.json') -Raw | ConvertFrom-Json
        $runtime = $config.runtimeOptions.framework.version
        if ($runtime -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected bundled runtime version: $runtime" }
        Export-AppManifest (Join-Path $output 'Hhub.Desktop.exe') (Join-Path $staging 'Hhub.WinUI.manifest')
    }
    Push-Location $traySource
    $previousPath = $env:Path
    try {
        $env:Path = (Split-Path -Parent $compiler) + [IO.Path]::PathSeparator + $previousPath
        $versionParts = [version]($version -split '-', 2)[0]
        $fileVersion = "$($versionParts.Major),$($versionParts.Minor),$($versionParts.Build),0"
        $resourceFlags = @("-DHHUB_FILE_VERSION=$fileVersion", "-DHHUB_PRODUCT_VERSION=$version")
        if ($UnifiedRelease) { $resourceFlags += '-DHHUB_UNIFIED_EXE', '-I', $staging }
        & $windres @resourceFlags 'Tray.rc' -O coff -o $resource
        if ($LASTEXITCODE) { throw "Tray resource build failed ($LASTEXITCODE)." }
        $flags = '-std=c++17', '-Os', '-s', '-static', '-Wall', '-Wextra', '-municode', '-mwindows'
        $sources = @('Tray.cpp')
        if ($UnifiedRelease) {
            $flags += '-DHHUB_UNIFIED_EXE', "-DHHUB_HOSTFXR_VERSION=$runtime"
            $sources += 'Launcher.cpp'
        }
        & $compiler @sources $resource @flags -o $tray -lshell32 -luser32 -lcomctl32 -ladvapi32
        if ($LASTEXITCODE) { throw "Tray build failed ($LASTEXITCODE)." }
    }
    finally {
        $env:Path = $previousPath
        Pop-Location
    }

    if (!$Package) {
        Get-Item -LiteralPath $tray
        return
    }

    $hostName = 'Hhub.Desktop.exe'
    if ($UnifiedRelease) {
        $hostName = 'Hhub.exe'
        Remove-Item -LiteralPath (Join-Path $output 'Hhub.Desktop.exe')
        $winUiFiles = Split-Path -Parent (Resolve-Path -LiteralPath $RuntimeDirectory).ProviderPath
        $sourceXaml = Join-Path $winUiFiles 'Microsoft.UI.Xaml.dll'
        $publishedXaml = Join-Path $output 'Microsoft.UI.Xaml.dll'
        if ((Get-FileHash -LiteralPath $sourceXaml).Hash -ne (Get-FileHash -LiteralPath $publishedXaml).Hash) {
            throw 'WinUI resource source does not match the published runtime.'
        }
        Copy-Item -LiteralPath (Join-Path $winUiFiles 'resources.pri') -Destination $output
        Get-ChildItem -LiteralPath $winUiFiles -File -Filter 'resources.language-*.pri' | Copy-Item -Destination $output
        Copy-Item -LiteralPath $RuntimeDirectory -Destination (Join-Path $output 'dotnet') -Recurse
        foreach ($required in "dotnet/host/fxr/$runtime/hostfxr.dll", "dotnet/shared/Microsoft.NETCore.App/$runtime/coreclr.dll") {
            if (!(Test-Path -LiteralPath (Join-Path $output $required) -PathType Leaf)) { throw "Missing local runtime file: $required" }
        }
    }
    foreach ($file in $hostName, 'Hhub.Desktop.dll', 'Hhub.Desktop.pri', 'Hhub.Desktop.deps.json',
        'Hhub.Desktop.runtimeconfig.json', 'App.xbf', 'Assets/Hhub.ico', $trayName) {
        if (!(Test-Path -LiteralPath (Join-Path $output $file) -PathType Leaf)) {
            throw "Missing host resource: $file"
        }
    }

    $dependencies = Get-Content -LiteralPath (Join-Path $output 'Hhub.Desktop.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    foreach ($library in $dependencies.libraries.GetEnumerator()) {
        if ($library.Value.type -eq 'project' -and ($library.Key -split '/', 2)[0] -notin
            'Hhub.Desktop', 'Hhub.Core', 'Hhub.UnifiedHost', 'Hhub.PluginContracts', 'Hhub.PluginUi') {
            throw "Unexpected project in the host package: $($library.Key)"
        }
    }

    $extensionPayload = Get-ChildItem -LiteralPath $output -Recurse -Force | Where-Object {
        ($_.PSIsContainer -and $_.Name -in 'plugins', 'bundled-plugins') -or
        (!$_.PSIsContainer -and ($_.Name -in 'plugin.json', 'bundle.json' -or $_.Extension -in '.hhub', '.sys', '.cat' -or
            $_.Name -match '(?i)LibreHardwareMonitor|NAudio|QRCoder|PawnIO|Hhub\.(SystemMonitor|DeviceDiscovery|PhoneRemote|FxSound)'))
    } | Select-Object -First 1
    if ($extensionPayload) { throw "Unexpected extension payload: $($extensionPayload.FullName)" }

    $artifacts = Join-Path $repo 'artifacts'
    if ($UnifiedRelease) {
        $release = if ($UnifiedOutputDirectory) { [IO.Path]::GetFullPath($UnifiedOutputDirectory) }
                   else { Join-Path $artifacts "release/$version" }
        $destination = Join-Path $release 'Hhub'
        if (Test-Path -LiteralPath $destination) { throw "Release payload already exists: $destination" }
        [IO.Directory]::CreateDirectory($release) | Out-Null
        Move-Item -LiteralPath $output -Destination $destination
        Get-Item -LiteralPath $destination
        return
    }
    [IO.Directory]::CreateDirectory($artifacts) | Out-Null
    $packagePath = Join-Path $artifacts 'HHub-Host-win-x64.zip'
    $archive = Join-Path $staging 'HHub-Host-win-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($output, $archive, [IO.Compression.CompressionLevel]::SmallestSize, $false)
    [IO.File]::Move($archive, $packagePath, $true)
    Get-Item -LiteralPath $packagePath
    $hash = Get-FileHash -LiteralPath $packagePath -Algorithm SHA256
    [IO.File]::WriteAllText($packagePath + '.sha256', "$($hash.Hash.ToLowerInvariant())  HHub-Host-win-x64.zip" + [Environment]::NewLine)
    $hash
}
finally {
    if ($staging) {
        $resolved = (Resolve-Path -LiteralPath $staging).ProviderPath
        $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
        if ((Split-Path -Parent $resolved) -ne $expectedParent -or
            (Split-Path -Leaf $resolved) -notlike 'hhub-host-package-*') {
            throw "Unexpected host staging directory: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
