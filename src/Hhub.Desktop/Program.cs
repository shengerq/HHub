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
        if (HostInstallation.UsesUnifiedExecutable && arguments is [var entry, ..] &&
            Path.IsPathFullyQualified(entry) && entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return PluginEntry.RunAsync(arguments).GetAwaiter().GetResult();

        if (!HasPackageIdentity())
            _ = SetCurrentProcessExplicitAppUserModelID(HostInstallation.UsesUnifiedExecutable ? "Hhub" : "HHub.Desktop");
        if (arguments is ["--tray-services", var stopEvent, var trayMode, .. var trayArguments])
        {
            InitializeTrayServicesAsync(trayArguments, stopEvent, trayMode == "--background").GetAwaiter().GetResult();
            return 0;
        }
        if (arguments is not ["--from-tray", _, ..])
        {
            if (HostInstallation.UsesUnifiedExecutable) return RunHhubTray();
            if (StartTray(arguments)) return 0;
        }
        StartDesktop();
        return 0;
    }

    [DllImport("Hhub.Tray.Native.dll", ExactSpelling = true)]
    private static extern int RunHhubTray();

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
        PluginActivation.SyncDefaults(preferences);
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

    private static async Task InitializeTrayServicesAsync(string[] arguments, string stopEvent, bool background)
    {
        try
        {
            using var stop = EventWaitHandle.OpenExisting(stopEvent);
            using var lifetime = new CancellationTokenSource();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = ThreadPool.RegisterWaitForSingleObject(stop, (_, _) => stopped.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
            var cancel = CancelWhenStoppedAsync();
            PluginLab? lab = null;
            try
            {
                var preferences = PluginPreferences.Load();
                SyncPreferences(preferences);
                TrayBattery.LoadVisibility();
                lab = GetPluginLab(arguments);
                var tasks = new List<Task>();
                if (lab is not null)
                {
                    lab.SetEfficiencyMode(preferences.EfficiencyInTray);
                    try
                    {
                        if (await FindBatteryProviderAsync(lab).WaitAsync(lifetime.Token) is { } provider)
                            TrayBattery.Register(provider.Entry, provider.Id, provider.Name, provider.Data);
                    }
                    catch (Exception error) when (error is not OperationCanceledException) { Trace.WriteLine(error); }
                    if (background) tasks.Add(lab.MaintainLongRunningAsync(lifetime.Token));
                    tasks.Add(TrayDeviceStatus.PublishAsync(lab, lifetime.Token));
                }
                if (background && preferences.AutomaticUpdates) tasks.Add(CheckUpdatesInTrayAsync(lifetime.Token));
                await Task.WhenAll(tasks);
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
        catch (OperationCanceledException) { }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    private static async Task CheckUpdatesInTrayAsync(CancellationToken token)
    {
        using var updates = new HostUpdates();
        using var cancel = token.Register(updates.Dispose);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await updates.CheckScheduledAsync(PluginPreferences.Load()); }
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
        string entry = Path.Combine(provider.Directory, "tray-battery.exe");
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
