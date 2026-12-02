using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hhub.Core;
using Hhub.PluginExecution;
using Hhub.Desktop.Pages;

namespace Hhub.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        if (arguments is ["--install-starter-plugins"])
            return StarterPlugins.InstallAsync().GetAwaiter().GetResult();
        if (HostInstallation.UsesUnifiedExecutable && arguments is [var entry, ..] &&
            Path.IsPathFullyQualified(entry) && entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return PluginEntry.RunAsync(arguments).GetAwaiter().GetResult();

        if (!HasPackageIdentity())
            _ = SetCurrentProcessExplicitAppUserModelID(HostInstallation.UsesUnifiedExecutable ? "Hhub" : "HHub.Desktop");
        if (arguments is ["--tray-services", var stopEvent, .. var trayArguments])
            return InitializeTrayServicesAsync(trayArguments, stopEvent).GetAwaiter().GetResult();
        if (arguments is not ["--from-tray", _, ..])
        {
            if (StartTray(arguments)) return 0;
        }
        StartDesktop();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartDesktop()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }

    internal static void SyncPreferences(UserPreferences preferences)
    {
        if (PluginPreferences.Isolated) return;
        try
        {
            PluginPreferences.MigrateStartup(HostInstallation.TrayExecutable, preferences);
            if (PluginPreferences.SaveTrayEfficiency(preferences.EfficiencyInTray)) TrayBattery.RefreshEfficiency();
        }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, nint packageFullName);

    internal static bool HasPackageIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, 0) == 122; // ERROR_INSUFFICIENT_BUFFER
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    internal static PluginLab? GetPluginLab(string[] arguments)
    {
        if (arguments is ["--startup-profile"])
        {
            try { arguments = PluginPreferences.LoadStartupProfile(); }
            catch (Exception error) { Trace.WriteLine(error); return null; }
        }
        if (arguments is ["--preview-plugins"]) return null;
        return arguments is ["--plugin-lab", var profile, var package, var fingerprint, ..]
            ? new PluginLab(profile, [package, .. arguments.Skip(4)], fingerprint) : HostInstallation.LoadPlugins();
    }

    private static async Task<int> InitializeTrayServicesAsync(string[] arguments, string stopEvent)
    {
        try
        {
            using var stop = EventWaitHandle.OpenExisting("Local\\" + stopEvent);
            using var status = EventWaitHandle.OpenExisting("Local\\" + stopEvent + ".Status");
            using var desktopPresent = EventWaitHandle.OpenExisting("Local\\" + stopEvent + ".Desktop");
            using var idleRequest = EventWaitHandle.OpenExisting("Local\\" + stopEvent + ".Idle");
            using var lifetime = new CancellationTokenSource();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = ThreadPool.RegisterWaitForSingleObject(stop, (_, _) => stopped.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
            var cancel = CancelWhenStoppedAsync();
            PluginLab? lab = null;
            using var updates = new HostUpdates();
            int statusBusy = 0;
            try
            {
                var preferences = PluginPreferences.Load();
                SyncPreferences(preferences);
                TrayBattery.LoadVisibility();
                lab = GetPluginLab(arguments);
                var tasks = new List<Task>();
                var server = new TrayPluginServer();
                if (lab is not null)
                {
                    lab.SetEfficiencyMode(preferences.EfficiencyInTray);
                    tasks.Add(server.RunAsync(lab, stopEvent, lifetime.Token));
                    tasks.Add(lab.MaintainLongRunningAsync(lifetime.Token));
                    tasks.Add(PublishTrayStatusAsync(lab, status, busy => Volatile.Write(ref statusBusy, busy ? 1 : 0), lifetime.Token));
                }
                if (!PluginPreferences.Isolated && preferences.AutomaticUpdates)
                    tasks.Add(CheckUpdatesInTrayAsync(updates, desktopPresent, lifetime.Token));
                var idle = WaitForTrayIdleAsync(lab, idleRequest, () => desktopPresent.WaitOne(0) || server.HasRecentClients
                    || Volatile.Read(ref statusBusy) != 0 || updates.Checking, lifetime.Token);
                var completed = await Task.WhenAny(tasks.Append(idle)).ConfigureAwait(false);
                await completed.ConfigureAwait(false);
                await lifetime.CancelAsync().ConfigureAwait(false);
                try { await Task.WhenAll(tasks).ConfigureAwait(false); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                if (completed == idle && !stop.WaitOne(0))
                {
                    ScheduleTrayWake();
                    return 16;
                }
                return 0;
            }
            finally
            {
                wait.Unregister(null);
                stopped.TrySetResult();
                try { await cancel; }
                finally { if (lab is not null) await lab.StopWorkersAsync(); }
            }

            async Task CancelWhenStoppedAsync()
            {
                await stopped.Task;
                await lifetime.CancelAsync();
            }
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception error) { Trace.WriteLine(error); return 1; }
    }

    private static async Task WaitForTrayIdleAsync(PluginLab? lab, EventWaitHandle request, Func<bool> busy, CancellationToken token)
    {
        var requests = new SemaphoreSlim(0, 1);
        var wait = ThreadPool.RegisterWaitForSingleObject(request, (_, _) =>
        {
            try { requests.Release(); }
            catch (SemaphoreFullException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            while (true)
            {
                await requests.WaitAsync(token).ConfigureAwait(false);
                if (!busy() && (lab is null || !await lab.IsRequiredInTrayAsync(token).ConfigureAwait(false)))
                    return;
            }
        }
        finally { wait.Unregister(null); }
    }

    private static void ScheduleTrayWake()
    {
        if (PluginPreferences.Isolated) return;
        try
        {
            var delay = HostUpdates.DelayUntilScheduledCheck(PluginPreferences.Load());
            if (delay is null) return;
            nint window = FindWindow(HostInstallation.TrayWindowClass, null);
            if (window == 0) return;
            nint milliseconds = (int)Math.Clamp(Math.Ceiling(delay.Value.TotalMilliseconds), 1000, int.MaxValue);
            PostMessage(window, 0x8007, (nuint)Environment.ProcessId, milliseconds);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Trace.WriteLine(error); }
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? name);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);

    private static async Task PublishTrayStatusAsync(PluginLab lab, EventWaitHandle request, Action<bool> setBusy, CancellationToken token)
    {
        var requests = new SemaphoreSlim(0, 1);
        var wait = ThreadPool.RegisterWaitForSingleObject(request, (_, _) =>
        {
            try { requests.Release(); }
            catch (SemaphoreFullException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            await PublishAsync(includeDeviceStatus: false).ConfigureAwait(false);
            while (true)
            {
                await requests.WaitAsync(token).ConfigureAwait(false);
                await PublishAsync(includeDeviceStatus: true).ConfigureAwait(false);
            }
        }
        finally { wait.Unregister(null); }

        async Task PublishAsync(bool includeDeviceStatus)
        {
            setBusy(true);
            try
            {
                if (await FindBatteryProviderAsync(lab).WaitAsync(token).ConfigureAwait(false) is { } provider)
                    TrayBattery.Register(provider.Entry, provider.Id, provider.Name, provider.Data);
                if (includeDeviceStatus) await TrayDeviceStatus.PublishAsync(lab, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException) { Trace.WriteLine(error); }
            finally { setBusy(false); }
        }
    }

    private static async Task CheckUpdatesInTrayAsync(HostUpdates updates, EventWaitHandle desktopPresent, CancellationToken token)
    {
        using var cancel = token.Register(updates.Dispose);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                if (!desktopPresent.WaitOne(0))
                    await updates.CheckScheduledAsync(PluginPreferences.Load());
            }
            catch (Exception error) { Trace.WriteLine(error); }
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    internal static async Task<(string Entry, string Id, string Name, string? Data)?> FindBatteryProviderAsync(PluginLab lab)
    {
        var (store, plugins) = await lab.DiscoverManifestsAsync().ConfigureAwait(false);
        var candidates = plugins.Where(plugin => PluginActivation.Enabled(plugin.Definition.Id) && plugin.Definition.Permissions.Contains("device.battery.read")
            && plugin.Definition.Provides.Any(service => service.Contract == "tray.battery" && service.Version is "1.0" or "1.1"))
            .Take(2).ToArray();
        if (candidates.Length != 1) return null;
        var (_, registered) = await lab.RegisterAsync(definition => definition.Id == candidates[0].Definition.Id).ConfigureAwait(false);
        if (registered is not [var provider]) return null;
        string entry = Path.Combine(provider.Directory, "tray-battery.dll");
        if (!HostInstallation.UsesUnifiedExecutable || !File.Exists(entry))
            entry = Path.Combine(provider.Directory, "tray-battery.exe");
        bool withTarget = provider.Definition.Provides.Any(service => service.Contract == "tray.battery" && service.Version == "1.1");
        if (!File.Exists(entry)) return null;
        string? data = withTarget ? Directory.CreateDirectory(store.DataDirectory(provider.Definition.Id)).FullName : null;
        return (entry, provider.Definition.Id, provider.Definition.Name, data);
    }

    private static bool StartTray(string[] arguments)
    {
        string executable = HostInstallation.TrayExecutable;
        if (!File.Exists(executable)) return false;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var tray = Process.Start(start);
            return tray is not null;
        }
        catch (Win32Exception error)
        {
            Trace.WriteLine(error);
            return false;
        }
    }
}
