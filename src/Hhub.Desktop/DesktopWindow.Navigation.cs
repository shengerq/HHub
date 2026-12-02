using System.Diagnostics;
using System.Text.Json;
using Hhub.Core;
using Hhub.Desktop.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Hhub.Desktop;

internal interface IDesktopPage
{
    void ClosePage();
    int SelectedTab => 0;
}

internal sealed partial class DesktopWindow
{
    private sealed record Route(int Parent, string Kind = "", string? Id = null);
    private sealed record ViewPosition(double Offset, int Tab, string? Focus);
    private sealed record ResumeNavigation(Route Route, ViewPosition Position);
    private readonly Dictionary<Route, ViewPosition> _positions = [];
    private Route? _route;
    private int _routeRevision;
    private Action? _cancelPositionRestore;
    private const string NavigationFile = "desktop-navigation.json";

    private static ResumeNavigation? LoadNavigation(int? page)
    {
        if (page is null) return null;
        try
        {
            var saved = new AppStorage(PluginPreferences.Root).Load<ResumeNavigation?>(NavigationFile, null);
            if (saved?.Route.Parent != page || !double.IsFinite(saved.Position.Offset)) return null;
            return saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { Trace.WriteLine(error); return null; }
    }

    private void SaveNavigation()
    {
        if (_route is not { } route) return;
        RememberPosition();
        if (!_positions.TryGetValue(route, out var position)) return;
        try { new AppStorage(PluginPreferences.Root).Save(NavigationFile, new ResumeNavigation(route, position)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { Trace.WriteLine(error); }
    }

    private void RememberPosition()
    {
        if (_route is not { } route || _viewport.Content is not FrameworkElement current) return;
        string? focus = null;
        if (current.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is FrameworkElement selected)
            for (DependencyObject? item = selected; item is not null; item = VisualTreeHelper.GetParent(item))
                if (ReferenceEquals(item, current))
                {
                    focus = FocusKey(selected);
                    break;
                }
        _positions.Remove(route);
        _positions.Add(route, new(_viewport.VerticalOffset, (current as IDesktopPage)?.SelectedTab ?? 0, focus));
        if (_positions.Count > 16) _positions.Remove(_positions.Keys.First());
    }

    private static string? FocusKey(FrameworkElement element)
    {
        string id = AutomationProperties.GetAutomationId(element);
        if (id.Length > 0) return id;
        if (element.Name is { Length: > 0 } name) return name;
        return AutomationProperties.GetName(element) is { Length: > 0 } label ? label : null;
    }

    private void MountPage(Route route, Func<int, FrameworkElement> create, int direction = 0)
    {
        RemoveCurrentPage();
        _route = route;
        _routeRevision++;
        var position = _positions.GetValueOrDefault(route);
        var view = create(position?.Tab ?? 0);
        _viewport.Content = view;
        nint tray = FindWindow(TrayWindowClass, null);
        if (tray != 0) PostMessage(tray, RememberPage, (nuint)Environment.ProcessId, route.Parent);
        FinishNavigation(direction);
        if (position is not null) RestorePosition(view, position);
    }

    private void RestorePosition(FrameworkElement view, ViewPosition position)
    {
        if (position.Offset <= 0 && position.Focus is null) return;
        bool focused = position.Focus is null;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(3);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Stop();
        view.LayoutUpdated += Restore;
        timer.Start();
        _cancelPositionRestore = Stop;

        void Restore(object? sender, object args)
        {
            if (_closing || !ReferenceEquals(_viewport.Content, view)) { Stop(); return; }
            if (!focused && FindFocusedControl(view, position.Focus!) is { } control)
                focused = control.Focus(FocusState.Programmatic);
            if (_viewport.ScrollableHeight + 1 < position.Offset) return;
            if (position.Offset > 0 && Math.Abs(_viewport.VerticalOffset - position.Offset) > 1)
                _viewport.ChangeView(null, position.Offset, null, disableAnimation: true);
            if (focused) Stop();
        }

        void Stop()
        {
            view.LayoutUpdated -= Restore;
            timer.Stop();
            _cancelPositionRestore = null;
        }
    }

    private static Control? FindFocusedControl(DependencyObject parent, string key)
    {
        if (parent is Control { IsEnabled: true, Visibility: Visibility.Visible } control && FocusKey(control) == key)
            return control;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindFocusedControl(VisualTreeHelper.GetChild(parent, i), key) is { } child) return child;
        return null;
    }

    private async Task RestoreChildAsync(ResumeNavigation resume, ListBox shortcuts, Task shortcutsLoaded)
    {
        int revision = _routeRevision;
        var route = resume.Route;
        var token = _windowLifetime.Token;
        bool Current() => !_closing && revision == _routeRevision;
        try
        {
            switch (route.Kind)
            {
                case "devices" when route.Parent == 0:
                    ShowDevicesPage();
                    break;
                case "monitor" when route.Parent is 0 or 2:
                    ShowMonitorDetails(route.Id);
                    break;
                case "plugin" when route.Parent == 2 && route.Id is { } id && _pluginLab is not null:
                    await shortcutsLoaded;
                    if (!Current()) return;
                    int index = shortcuts.Items.OfType<ListBoxItem>().ToList().FindIndex(item => Equals(item.Tag, id));
                    if (index >= 0 && PluginActivation.Enabled(id))
                        shortcuts.SelectedIndex = index;
                    break;
                case "device" when route.Parent is 0 or 1 && route.Id is { } target:
                    var loaded = new TaskCompletionSource<Hhub.PluginContracts.ConnectedPeripheral?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _inventory.Subscribe(ObserveDevices);
                    try
                    {
                        var device = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                        if (Current() && device is not null) ShowDevicePlugin(device);
                    }
                    finally { _inventory.Unsubscribe(ObserveDevices); }
                    void ObserveDevices(PeripheralInventory.Snapshot snapshot)
                    {
                        if (snapshot.Available)
                            loaded.TrySetResult(snapshot.Devices.FirstOrDefault(device => device.Id == target));
                    }
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TimeoutException) { }
    }
}
