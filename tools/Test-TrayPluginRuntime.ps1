param(
    [Parameter(Mandatory)][string]$HostExecutable,
    [Parameter(Mandatory)][string]$ValidationRoot,
    [ValidateRange(1, 300)][int]$Iterations = 1,
    [switch]$Lifecycle,
    [ValidateRange(0, 3600)][int]$IdleSeconds = 0,
    [ValidatePattern('^[A-Za-z0-9]{1,32}$')][string]$Instance,
    [string]$RetainedPlugin,
    [switch]$NativeBattery
)

$ErrorActionPreference = 'Stop'
$HostExecutable = (Resolve-Path -LiteralPath $HostExecutable).ProviderPath
$ValidationRoot = (Resolve-Path -LiteralPath $ValidationRoot).ProviderPath
$normalProfile = Join-Path $env:LOCALAPPDATA 'Hhub-Rebuild'
if ($ValidationRoot.TrimEnd('\') -ieq $normalProfile -or $ValidationRoot.StartsWith($normalProfile + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Supply an isolated validation profile.'
}
$packageRoot = Join-Path $ValidationRoot 'installed-plugins/plugins'
$validationClass = if ($Instance) { "Hhub.Validation.Tray.$Instance" } else { 'Hhub.Validation.Tray' }
if (!(Test-Path -LiteralPath $packageRoot -PathType Container)) { throw 'Install signed fixtures in the isolated profile first.' }

if (!('HhubTrayQa.Native' -as [type])) {
    Add-Type -Namespace HhubTrayQa -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="FindWindowW", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
public static extern System.IntPtr FindWindow(string className, string name);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint processId);
[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="PostMessageW")]
public static extern bool PostMessage(System.IntPtr window, uint message, System.IntPtr wParam, System.IntPtr lParam);
public static byte[] ReadFrame(System.IO.Stream pipe) {
    using var deadline = new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(30));
    var header = new byte[4];
    pipe.ReadExactlyAsync(header, deadline.Token).AsTask().GetAwaiter().GetResult();
    int length = System.BitConverter.ToInt32(header);
    if (length <= 0 || length > 1052672) throw new System.IO.InvalidDataException("Invalid broker reply length.");
    var body = new byte[length];
    pipe.ReadExactlyAsync(body, deadline.Token).AsTask().GetAwaiter().GetResult();
    return body;
}
'@
}

function Wait-Condition([scriptblock]$Condition, [string]$Failure, [int]$Seconds = 10) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 100
    } while ($clock.Elapsed.TotalSeconds -lt $Seconds)
    throw $Failure
}

function New-Connection {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $script:pipeName, [IO.Pipes.PipeDirection]::InOut)
    try { $pipe.Connect(4000); return $pipe }
    catch { $pipe.Dispose(); throw }
}

function Send-Request($Pipe, [hashtable]$Request) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Request | ConvertTo-Json -Depth 32 -Compress))
    $header = [BitConverter]::GetBytes([int]$bytes.Length)
    $Pipe.Write($header, 0, $header.Length)
    $Pipe.Write($bytes, 0, $bytes.Length)
    $body = [HhubTrayQa.Native]::ReadFrame($Pipe)
    $reply = [Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json -AsHashtable
    if ($reply.error) { throw $reply.error }
    return $reply
}

function Send-Control([hashtable]$Request) {
    $connection = New-Connection
    try { $null = Send-Request $connection $Request }
    finally { $connection.Dispose() }
}

function Open-Lease($Package, [bool]$KeepActive = $false) {
    $connection = New-Connection
    try {
        $ready = Send-Request $connection @{ action='lease'; pluginId=$Package.Id; packageHash=$Package.Hash; keepActive=$KeepActive }
        return @{ Pipe=$connection; Target=@($ready.targets | Where-Object { $_.online -and !$_.simulated } | Select-Object -First 1)[0].id }
    }
    catch { $connection.Dispose(); throw }
}

function Get-Group {
    $processes = @(Get-CimInstance Win32_Process)
    $ids = [Collections.Generic.HashSet[uint32]]::new()
    [void]$ids.Add([uint32]$script:coordinator.Id)
    do {
        $added = $false
        foreach ($process in $processes) {
            if ($ids.Contains($process.ParentProcessId) -and $ids.Add($process.ProcessId)) { $added = $true }
        }
    } while ($added)
    $processes | Where-Object { $ids.Contains($_.ProcessId) }
}

function Get-PluginProcess([string]$Id) {
    Get-Group | Where-Object { $_.CommandLine -like "*\plugins\$Id\*" -and $_.CommandLine -like '*--hhub-plugin-v1*' }
}

function Save-IdleSamples([int]$Seconds) {
    $started = [Diagnostics.Stopwatch]::StartNew()
    $samplePath = Join-Path $ValidationRoot 'tray-idle.csv'
    $append = $false
    do {
        if ($script:coordinator.HasExited) { throw 'Validation tray exited during resource sampling.' }
        $group = @(Get-Group)
        $rows = @(Get-CimInstance Win32_PerfFormattedData_PerfProc_Process | Where-Object { $_.IDProcess -in $group.ProcessId })
        [pscustomobject]@{
            ElapsedSeconds=[math]::Round($started.Elapsed.TotalSeconds, 2)
            Processes=($group.ProcessId -join ',')
            PrivateBytes=($rows | Measure-Object PrivateBytes -Sum).Sum
            PrivateWorkingSet=($rows | Measure-Object WorkingSetPrivate -Sum).Sum
            CpuPercentage=($rows | Measure-Object PercentProcessorTime -Sum).Sum
        } | Export-Csv -LiteralPath $samplePath -NoTypeInformation -Append:$append
        $append = $true
        Start-Sleep -Seconds 5
    } while ($started.Elapsed.TotalSeconds -lt $Seconds)
}

if ([HhubTrayQa.Native]::FindWindow($validationClass, $null) -ne [IntPtr]::Zero) {
    throw 'A validation tray is already running.'
}
$packages = @(foreach ($directory in Get-ChildItem -LiteralPath $packageRoot -Directory) {
    $receipt = Get-Content -LiteralPath (Join-Path $directory.FullName 'current.json') -Raw | ConvertFrom-Json
    $manifest = Get-Content -LiteralPath (Join-Path $directory.FullName ($receipt.hash + '/plugin.json')) -Raw | ConvertFrom-Json
    [pscustomobject]@{ Id=$manifest.id; Hash=$receipt.hash; Version=$manifest.version; Kind=$manifest.kind }
})
$previousRoot = $env:HHUB_VALIDATION_ROOT
$previousInstance = $env:HHUB_VALIDATION_INSTANCE
try {
    $env:HHUB_VALIDATION_ROOT = $ValidationRoot
    $env:HHUB_VALIDATION_INSTANCE = $Instance
    $script:coordinator = Start-Process -FilePath $HostExecutable -ArgumentList '--tray' -WindowStyle Hidden -PassThru
}
finally {
    $env:HHUB_VALIDATION_ROOT = $previousRoot
    $env:HHUB_VALIDATION_INSTANCE = $previousInstance
}
$script:pipeName = "Hhub.TrayServices.$($script:coordinator.Id)"

try {
    Wait-Condition { [HhubTrayQa.Native]::FindWindow($validationClass, $null) -ne [IntPtr]::Zero } 'Validation tray did not start.'
    $results = [Collections.Generic.List[object]]::new()
    for ($attempt = 1; $attempt -le $Iterations; $attempt++) {
        foreach ($package in $packages) {
            $stopwatch = [Diagnostics.Stopwatch]::StartNew()
            $lease = $null
            try {
                $lease = Open-Lease $package
                if ($lease.Target) { $null = Send-Request $lease.Pipe @{ action='read'; target=$lease.Target } }
                elseif ($package.Kind -ne 'device') { throw 'No online function target.' }
                $stopwatch.Stop()
                $results.Add([pscustomobject]@{ Id=$package.Id; Version=$package.Version; Attempt=$attempt
                    Milliseconds=[math]::Round($stopwatch.Elapsed.TotalMilliseconds, 2); Online=[bool]$lease.Target; Error=$null })
            }
            catch {
                $results.Add([pscustomobject]@{ Id=$package.Id; Version=$package.Version; Attempt=$attempt
                    Milliseconds=[math]::Round($stopwatch.Elapsed.TotalMilliseconds, 2); Online=$null; Error=$_.Exception.Message })
            }
            finally {
                if ($lease) { $lease.Pipe.Dispose() }
                Send-Control @{ action='detach' }
            }
        }
    }
    $results | Export-Csv (Join-Path $ValidationRoot 'broker-startup.csv') -NoTypeInformation
    if ($results.Error | Where-Object { $_ }) { throw 'One or more cold broker attempts failed. See broker-startup.csv.' }

    if ($NativeBattery) {
        Wait-Condition { @(Get-Group | Where-Object { $_.CommandLine -match '--tray-battery' }).Count -eq 1 } 'No unified battery worker started.'
        $battery = Get-Group | Where-Object { $_.CommandLine -match '--tray-battery' }
        if ($battery.ExecutablePath -ine $HostExecutable -or $battery.ParentProcessId -ne $script:coordinator.Id) {
            throw 'The battery worker is outside the unified executable or tray process tree.'
        }
        $modules = @((Get-Process -Id $battery.ProcessId).Modules.ModuleName)
        if ($modules -notcontains 'tray-battery.dll' -or $modules -contains 'coreclr.dll') {
            throw 'The battery worker did not use the native plugin module without CLR.'
        }
        if ((Get-Process -Id $script:coordinator.Id).Modules.ModuleName -contains 'coreclr.dll') {
            throw 'The native tray unexpectedly loaded CLR.'
        }
        Wait-Condition { !(Get-Group | Where-Object { $_.CommandLine -match ' --tray-services ' }) } 'The managed coordinator stayed resident with only the battery provider active.' 25
        if (!(Get-Process -Id $battery.ProcessId -ErrorAction SilentlyContinue)) {
            throw 'The battery worker stopped with the managed coordinator.'
        }
        'PASS: the tray and battery use the same Hhub.exe, both without CLR. The managed coordinator exits while the battery stays alive.'
    }

    if ($Lifecycle) {
        $monitor = $packages | Where-Object Id -eq 'hhub.system-monitor'
        $first = Open-Lease $monitor
        try {
            $second = Open-Lease $monitor
            try {
                $firstRead = Send-Request $first.Pipe @{ action='read'; target=$first.Target }
                $secondRead = Send-Request $second.Pipe @{ action='read'; target=$second.Target }
                if ($firstRead.result.values.'memory.total' -le 0 -or $secondRead.result.values.'memory.total' -le 0) {
                    throw 'The shared monitor did not return real memory data.'
                }
                if (@(Get-PluginProcess $monitor.Id).Count -ne 1) { throw 'Expected exactly one worker for both leases.' }
            }
            finally { $second.Pipe.Dispose() }
        }
        finally { $first.Pipe.Dispose() }
        Wait-Condition { @(Get-PluginProcess $monitor.Id).Count -eq 0 } 'On-demand monitor was retained after both leases closed.'
        Send-Control @{ action='activate'; pluginId=$monitor.Id; mode=4 }
        try {
            Wait-Condition { @(Get-PluginProcess $monitor.Id).Count -eq 1 } 'Long-running monitor did not start.'
            $before = (Get-PluginProcess $monitor.Id).ProcessId
            $tray = [HhubTrayQa.Native]::FindWindow($validationClass, $null)
            [void][HhubTrayQa.Native]::PostMessage($tray, 0x8002, 0, 0)
            Wait-Condition { (Get-Group).CommandLine -like '*--from-tray*' } 'Validation desktop did not open.'
            $desktop = Get-Group | Where-Object CommandLine -Like '*--from-tray*' | Select-Object -First 1
            Wait-Condition { (Get-Process -Id $desktop.ProcessId -ErrorAction SilentlyContinue).MainWindowHandle -gt 0 } 'Validation desktop rendered no window.'
            $window = (Get-Process -Id $desktop.ProcessId).MainWindowHandle
            [void][HhubTrayQa.Native]::PostMessage($window, 0x0010, 0, 0)
            Wait-Condition { !(Get-Process -Id $desktop.ProcessId -ErrorAction SilentlyContinue) } 'Closing the desktop did not release the UI process.'
            if ((Get-PluginProcess $monitor.Id).ProcessId -ne $before) { throw 'The long-running worker restarted across desktop open and close.' }
            Stop-Process -Id $before
            Wait-Condition { (Get-PluginProcess $monitor.Id).ProcessId -and (Get-PluginProcess $monitor.Id).ProcessId -ne $before } 'Unexpected worker exit was not recovered.'
        }
        finally { Send-Control @{ action='activate'; pluginId=$monitor.Id; mode=2 } }
        Wait-Condition { @(Get-PluginProcess $monitor.Id).Count -eq 0 } 'Disabling a plugin did not release its worker.'
        Send-Control @{ action='activate'; pluginId=$monitor.Id; mode=1 }
        'PASS: shared monitor, on-demand release, desktop close, long-running continuity, crash recovery and disable.'
    }
    if ($IdleSeconds -gt 0) {
        if ($RetainedPlugin) {
            Send-Control @{ action='activate'; pluginId=$RetainedPlugin; mode=4 }
            Wait-Condition { @(Get-PluginProcess $RetainedPlugin).Count -eq 1 } 'The retained plugin did not start.'
        }
        Save-IdleSamples $IdleSeconds
    }
    if ($NativeBattery) {
        $tray = [HhubTrayQa.Native]::FindWindow($validationClass, $null)
        [void][HhubTrayQa.Native]::PostMessage($tray, 0x8002, 0, 0)
        Wait-Condition { (Get-Group).CommandLine -like '*--from-tray*' } 'Desktop did not start after coordinator retirement.'
        $desktop = Get-Group | Where-Object CommandLine -Like '*--from-tray*' | Select-Object -First 1
        Wait-Condition { (Get-Process -Id $desktop.ProcessId -ErrorAction SilentlyContinue).MainWindowHandle -gt 0 } 'Native entry point did not load the desktop.'
        $window = (Get-Process -Id $desktop.ProcessId).MainWindowHandle
        [void][HhubTrayQa.Native]::PostMessage($window, 0x0010, 0, 0)
        Wait-Condition { !(Get-Process -Id $desktop.ProcessId -ErrorAction SilentlyContinue) } 'Closing the desktop did not release its process.'
        if (!(Get-Process -Id $battery.ProcessId -ErrorAction SilentlyContinue)) {
            throw 'Reopening the desktop restarted the battery worker.'
        }
        'PASS: the desktop reopens through the same native entry point while the battery worker keeps its PID.'
    }
}
finally {
    $tray = [HhubTrayQa.Native]::FindWindow($validationClass, $null)
    [uint32]$owner = 0
    if ($tray -ne [IntPtr]::Zero) {
        [void][HhubTrayQa.Native]::GetWindowThreadProcessId($tray, [ref]$owner)
        if ($owner -eq $script:coordinator.Id) { [void][HhubTrayQa.Native]::PostMessage($tray, 0x0010, 0, 0) }
    }
    $script:coordinator.Dispose()
}
