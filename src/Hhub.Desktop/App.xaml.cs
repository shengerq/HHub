using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace Hhub.Desktop;

public sealed partial class App : Application
{
    private DesktopWindow? _window;
    internal Window? MainWindow => _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] argsList = Environment.GetCommandLineArgs()[1..];
        int? restoredPage = null;
        string? trayService = null;
        bool fromTray = false;
        if (argsList is ["--from-tray", var page, var service, .. var desktopArgs])
        {
            fromTray = true;
            argsList = desktopArgs;
            trayService = service;
            if (int.TryParse(page, out int position) && position is >= 0 and <= 3)
                restoredPage = position;
        }

        bool previewPlugins = argsList.Contains("--preview-plugins", StringComparer.Ordinal);
        var lab = Program.GetPluginLab(argsList);
        if (lab is not null && trayService is not null)
            lab.TrayConnection = new(trayService);
        var window = new DesktopWindow(previewPlugins, lab, restoredPage);
        _window = window;
        _window.Closed += async (_, _) =>
        {
            _window = null;
            try
            {
                if (lab is not null)
                {
                    try
                    {
                        TimeSpan drain = lab.HasTrayConnection ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(3);
                        await lab.WaitForPageSessionsAsync().WaitAsync(drain);
                    }
                    finally { await lab.StopWorkersAsync(); }
                }
            }
            catch (Exception error) { Trace.WriteLine(error); }
            finally
            {
                if (fromTray && window.ExitWithWindow) DesktopWindow.RequestTrayExit();
                Exit();
            }
        };
        _window.Activate();
    }

}
