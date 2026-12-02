using System.Runtime.InteropServices;
using Hhub.Core;
using Hhub.Desktop.Pages;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Hhub.Desktop;

internal sealed partial class DesktopWindow : Window, ISettingsHost
{
    private const uint RememberPage = 0x8004;
    private const uint ExitWithDesktop = 0x8005;
    private static string TrayWindowClass => HostInstallation.TrayWindowClass;
    private const string TrayExitProperty = "Hhub.Rebuild.Tray.Exiting";
    private const string DesktopProperty = "Hhub.Rebuild.Desktop";
    private const double SidebarLeftInset = 6;
    private const double SidebarRightInset = 2;
    private const double SidebarIconSlot = 36;
    private const double SidebarNavigationIconSize = 18;
    private const double SidebarLogoSize = 28;
    private const double SidebarLabelGap = 6;
    private const double SidebarExpandedWidth = 204;
    private const double SidebarMinimumWidth = 160;
    private const double SidebarMaximizedWidth = 280;
    private const double SidebarExpandedWidthRatio = 0.20;
    private const double SidebarRowHeight = 40;
    private const double SidebarCompactWidth = 49;
    private const double SidebarLabelOffset = SidebarLeftInset + SidebarIconSlot + SidebarLabelGap;
    private readonly Grid _layout = new();
    private readonly bool _previewPlugins;
    private readonly PluginLab? _pluginLab;
    private PluginPreview? _pluginPreview;
    private readonly ScrollViewer _viewport = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly ColumnDefinition _sidebarColumn = new() { Width = new GridLength(SidebarExpandedWidth) };
    private readonly List<TextBlock> _navigationLabels = [];
    private readonly TextBlock _brand = new() { Text = "HHub", VerticalAlignment = VerticalAlignment.Center };
    private readonly string _settingsPath = Path.Combine(PluginPreferences.Root, "theme.txt");
    private bool _closing;
    private readonly CancellationTokenSource _windowLifetime = new();
    private bool _sidebarCollapsed;
    private bool _minimizingToTray;
    private bool _closeToTray = true;
    private bool _minimizeToTray = true;
    private bool _efficiencyInTray = true;
    private bool _translucentBackground = true;
    private bool _automaticScenes = true;
    private Button? _sidebarToggle;
    private IReadOnlyList<ScenePreview> _scenePreviews = [];
    private readonly TextBlock _currentScene = new()
    {
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private string _currentSceneName = SceneCatalog.DefaultScene;
    private readonly SceneCatalog _scenes = new();
    private readonly ForegroundScenes _foregroundScenes;
    private readonly FileSystemWatcher? _remoteSceneWatcher;
    private Guid _lastRemoteScene;
    private readonly SceneDeviceConfigurations _sceneConfigurations;
    private CancellationTokenSource? _sceneActivation;
    private string? _sceneStatus;
    private readonly PeripheralInventory _inventory;
    private readonly HostUpdates _updates = new();
    private int _sceneRevision;

    public bool ExitWithWindow => !_minimizingToTray && !_closeToTray;

    public DesktopWindow(bool previewPlugins, PluginLab? pluginLab, int? restoredPage)
    {
        _previewPlugins = previewPlugins;
        _pluginLab = pluginLab;
        _foregroundScenes = new(SetCurrentScene);
        _sceneConfigurations = new(pluginLab);
        _inventory = new(pluginLab);
        Title = "HHub";
        nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetProp(windowHandle, DesktopProperty, 1);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Hhub.ico"));
        uint dpi = GetDpiForWindow(windowHandle);
        double scale = dpi == 0 ? 1 : dpi / 96.0;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Resize(new SizeInt32(
            Math.Min((int)Math.Round(1120 * scale), workArea.Width),
            Math.Min((int)Math.Round(760 * scale), workArea.Height)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(640 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(520 * scale);
        }
        _layout.RequestedTheme = ReadTheme();
        try
        {
            var preferences = PluginPreferences.Load();
            _closeToTray = preferences.CloseToTray;
            _minimizeToTray = preferences.MinimizeToTray;
            _efficiencyInTray = preferences.EfficiencyInTray;
            _translucentBackground = preferences.TranslucentBackground;
            _sidebarCollapsed = preferences.SidebarCollapsed;
            _automaticScenes = preferences.AutomaticScenes;
            Program.SyncPreferences(preferences);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidDataException) { System.Diagnostics.Trace.WriteLine(error); }
        ApplyEfficiencyMode();
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        _layout.RowDefinitions.Add(new RowDefinition());
        _layout.ColumnDefinitions.Add(_sidebarColumn);
        _layout.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_viewport, 1);
        Grid.SetRow(_viewport, 1);
        _layout.Children.Add(_viewport);
        _viewport.SizeChanged += (_, _) => UpdateViewport();

        var navigation = NavigationList("页面");
        navigation.Items.Add(NavigationItem("首页", "\uE770"));
        navigation.Items.Add(NavigationItem("场景", "\uE7B8"));
        navigation.Items.Add(NavigationItem("插件", "\uE71D"));
        var shortcuts = NavigationList("插件快捷方式");
        shortcuts.Visibility = Visibility.Collapsed;
        ScrollViewer.SetVerticalScrollMode(shortcuts, ScrollMode.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(shortcuts, ScrollBarVisibility.Auto);
        var settings = NavigationList("设置");
        var settingsItem = NavigationItem("设置", "\uE713");
        settings.Items.Add(settingsItem);
        var updateIcon = new FontIcon
        {
            Glyph = "\uE896", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(29, 0, 0, 15),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        ((Grid)settingsItem.Content).Children.Add(updateIcon);
        var readNotes = new Button { Content = "更新提示" };
        var updateNotice = new InfoBar
        {
            Severity = InfoBarSeverity.Informational, IsClosable = true, ActionButton = readNotes,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 680, Margin = new Thickness(16, 4, 16, 0)
        };
        Grid.SetColumn(updateNotice, 1);
        Grid.SetRow(updateNotice, 1);
        _layout.Children.Add(updateNotice);
        readNotes.Click += async (_, _) =>
        {
            updateNotice.IsOpen = false;
            if (_updates.Offer is { } offer && _layout.XamlRoot is { } root)
            {
                if (await SettingsPage.ShowUpdateNotesAsync(root, HostReleaseFeed.CurrentVersion, offer.Tag,
                    offer.Changes ?? [new(offer.Tag, offer.Notes)]) == ContentDialogResult.Primary)
                {
                    if (settings.SelectedIndex == 0) ShowPage(3, showUpdates: true);
                    else settings.SelectedIndex = 0;
                    await _updates.DownloadAsync(offer, install: HostInstallation.IsInstalled);
                }
            }
        };
        string? shownVersion = null;
        void ShowUpdateIndicator()
        {
            bool available = _updates.Offer is not null;
            updateIcon.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            string label = available ? "设置，有可用更新" : "设置";
            ToolTipService.SetToolTip(settingsItem, label);
            AutomationProperties.SetName(settingsItem, label);
            if (_updates.Offer is not { } offer)
            {
                updateNotice.IsOpen = false;
                return;
            }
            if (shownVersion == offer.Tag) return;
            shownVersion = offer.Tag;
            updateNotice.Title = $"HHub {offer.Tag.TrimStart('v')} 可用";
            updateNotice.IsOpen = true;
        }
        _updates.Changed += ShowUpdateIndicator;
        var sidebar = new Grid { Margin = new Thickness(SidebarLeftInset, 0, SidebarRightInset, PageLayout.Inset.Bottom / 2) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition());
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _currentScene.Style = (Style)Application.Current.Resources["DashboardDetailStyle"];
        _currentScene.Margin = new Thickness(8, 0, 8, 0);
        _currentScene.MinHeight = 24;
        SetCurrentScene(SceneCatalog.DefaultScene);
        Grid.SetRow(navigation, 0);
        sidebar.Children.Add(navigation);
        Grid.SetRow(shortcuts, 1);
        sidebar.Children.Add(shortcuts);
        Grid.SetRow(_currentScene, 2);
        sidebar.Children.Add(_currentScene);
        Grid.SetRow(settings, 3);
        sidebar.Children.Add(settings);
        var divider = (Style)Application.Current.Resources["SidebarDividerStyle"];
        sidebar.Children.Add(new Border { Style = divider, VerticalAlignment = VerticalAlignment.Bottom });
        var settingsDivider = new Border { Style = divider, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetRow(settingsDivider, 3);
        sidebar.Children.Add(settingsDivider);
        Grid.SetRow(sidebar, 1);
        _layout.Children.Add(sidebar);

        navigation.SelectionChanged += (_, _) =>
        {
            int index = navigation.SelectedIndex;
            if (index < 0) return;
            shortcuts.SelectedIndex = -1;
            settings.SelectedIndex = -1;
            ShowPage(index);
        };
        shortcuts.SelectionChanged += (_, _) =>
        {
            int index = shortcuts.SelectedIndex;
            if (index < 0) return;
            navigation.SelectedIndex = -1;
            settings.SelectedIndex = -1;
            if (shortcuts.Items[index] is ListBoxItem { Tag: string pluginId }) ShowPluginPage(pluginId);
        };
        settings.SelectionChanged += (_, _) =>
        {
            if (settings.SelectedIndex < 0) return;
            navigation.SelectedIndex = -1;
            shortcuts.SelectedIndex = -1;
            ShowPage(3, showUpdates: _updates.Offer is not null);
        };

        ExtendsContentIntoTitleBar = true;
        var dragRegion = AddTitleBar();
        Content = _layout;
        if (Environment.GetCommandLineArgs().Contains("--preview-update-notice", StringComparer.Ordinal))
        {
            _layout.Loaded += ShowPreview;
        }

        async void ShowPreview(object sender, RoutedEventArgs args)
        {
            _layout.Loaded -= ShowPreview;
            await SettingsPage.ShowUpdateNotesAsync(_layout.XamlRoot, HostReleaseFeed.CurrentVersion, "0.7.7",
            [
                new("0.7.7", "• 更新提示按版本汇总日志。\n• 改善长日志的滚动阅读体验。"),
                new("0.7.6", "• 优化设备页的设置行对齐。\n• 修复插件列表状态刷新。"),
                new("0.7.5", "• 调整设置卡片间距。\n• 将开源许可和协议文件归入同一区域。")
            ], preview: true);
        }
        EnablePluginDrop();
        ApplyBackdrop();
        SetTitleBar(dragRegion);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        ApplyCaptionTheme();
        var resume = LoadNavigation(restoredPage);
        if (resume is not null) _positions.Add(resume.Route, resume.Position);
        int initialPage = restoredPage ?? (previewPlugins ? 2 : 0);
        if (initialPage == 3) settings.SelectedIndex = 0;
        else navigation.SelectedIndex = initialPage;
        SetSidebarCollapsed(_sidebarCollapsed, save: false);
        _foregroundScenes.SetEnabled(_automaticScenes);
        _remoteSceneWatcher = WatchRemoteScenes();
        _ = LoadSceneRulesAsync();
        var shortcutsLoaded = LoadPluginShortcutsAsync(shortcuts);
        if (resume is { Route.Kind.Length: > 0 }) _ = RestoreChildAsync(resume, shortcuts, shortcutsLoaded);
        if (!PluginPreferences.Isolated) _ = CheckUpdatesWhileOpenAsync(_windowLifetime.Token);
        if (_pluginLab is { HasTrayConnection: false } lab)
            _ = lab.MaintainLongRunningAsync(_windowLifetime.Token);

        AppWindow.Changed += (_, args) =>
        {
            if (_closing) return;
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            {
                if (!_minimizeToTray) { _minimizingToTray = false; return; }
                _minimizingToTray = true;
                if (TrayAvailable())
                {
                    _closing = true;
                    DispatcherQueue.TryEnqueue(Close);
                    return;
                }
                _closing = true;
                DispatcherQueue.TryEnqueue(Close);
            }
            else if (args.DidPresenterChange || args.DidSizeChange)
            {
                _minimizingToTray = false;
                UpdateViewport();
            }
        };
        AppWindow.Closing += (_, args) =>
        {
            if (_closing || !_closeToTray || !TrayAvailable()) return;
            args.Cancel = true;
            _closing = true;
            DispatcherQueue.TryEnqueue(Close);
        };
        Closed += (_, _) =>
        {
            _closing = true;
            SaveNavigation();
            _windowLifetime.Cancel();
            _foregroundScenes.Dispose();
            _remoteSceneWatcher?.Dispose();
            _sceneActivation?.Cancel();
            RemoveCurrentPage();
            _inventory.Dispose();
            _updates.Dispose();
        };
    }

    private static bool TrayAvailable()
    {
        nint tray = FindWindow(TrayWindowClass, null);
        return tray != 0 && GetProp(tray, TrayExitProperty) == 0;
    }

    private void ApplyEfficiencyMode()
    {
        _pluginLab?.SetEfficiencyMode(_efficiencyInTray);
    }

    private void ApplyBackdrop()
    {
        SystemBackdrop = _translucentBackground ? new MicaBackdrop() : null;
        _layout.Background = _translucentBackground
            ? new SolidColorBrush(Colors.Transparent)
            : (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
    }

    private void SetTranslucentBackground(bool translucent)
    {
        _translucentBackground = translucent;
        ApplyBackdrop();
    }

    private void SetAutomaticScenes(bool enabled)
    {
        _automaticScenes = enabled;
        _foregroundScenes.SetEnabled(enabled);
    }

    private void SetMinimizeToTray(bool enabled) => _minimizeToTray = enabled;

    void ISettingsHost.SaveTheme(ElementTheme theme) => SetTheme(theme);
    void ISettingsHost.ChangeCloseBehavior(bool toTray) => _closeToTray = toTray;
    void ISettingsHost.SetTranslucentBackground(bool translucent) => SetTranslucentBackground(translucent);
    void ISettingsHost.SetSidebarCollapsed(bool collapsed) => SetSidebarCollapsed(collapsed, save: false);
    void ISettingsHost.SetAutomaticScenes(bool enabled) => SetAutomaticScenes(enabled);
    void ISettingsHost.SetMinimizeToTray(bool enabled) => SetMinimizeToTray(enabled);
    void ISettingsHost.SetEfficiencyInTray(bool enabled) => SetEfficiencyInTray(enabled);

    void ISettingsHost.OpenPluginDirectory()
    {
        string directory = _pluginLab is { } lab
            ? Path.Combine(lab.Profile, "plugins")
            : Path.Combine(PluginPreferences.Root, "plugins");
        try
        {
            Directory.CreateDirectory(directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",
                "\"" + directory + "\"") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
    }

    private void SetEfficiencyInTray(bool enabled)
    {
        _efficiencyInTray = enabled;
        ApplyEfficiencyMode();
        TrayBattery.RefreshEfficiency();
    }

    private void SetSidebarCollapsed(bool collapsed, bool save)
    {
        _sidebarCollapsed = collapsed;
        var visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _brand.Visibility = visibility;
        foreach (var label in _navigationLabels) label.Visibility = visibility;
        _currentScene.TextAlignment = collapsed ? TextAlignment.Center : TextAlignment.Left;
        _currentScene.Margin = collapsed ? new Thickness(0) : new Thickness(8, 0, 8, 0);
        UpdateSceneLabel();
        if (_sidebarToggle is { } toggle) SetToggleLabel(toggle);
        UpdateViewport();
        if (!save) return;
        try
        {
            var preferences = PluginPreferences.Load();
            PluginPreferences.Save(preferences with { SidebarCollapsed = collapsed });
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    private Grid AddTitleBar()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarLabelOffset) });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var toggle = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Width = SidebarIconSlot,
            Height = SidebarIconSlot,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SidebarLeftInset, 0, 0, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            Content = new Image
            {
                Width = SidebarLogoSize,
                Height = SidebarLogoSize,
                IsHitTestVisible = false,
                Source = new BitmapImage
                {
                    DecodePixelWidth = 96,
                    UriSource = new Uri("ms-appx:///Assets/Hhub.png")
                }
            }
        };
        _sidebarToggle = toggle;
        SetToggleLabel(toggle);
        toggle.Click += (_, _) => SetSidebarCollapsed(!_sidebarCollapsed, save: true);
        header.Children.Add(toggle);
        var drag = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        drag.Children.Add(_brand);
        Grid.SetColumn(drag, 1);
        header.Children.Add(drag);
        Grid.SetColumnSpan(header, 2);
        _layout.Children.Add(header);
        return drag;
    }

    private void SetToggleLabel(Button toggle)
    {
        var label = _sidebarCollapsed ? "展开侧栏" : "收起侧栏";
        AutomationProperties.SetName(toggle, label);
    }

    private static ListBox NavigationList(string name)
    {
        var list = new ListBox
        {
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(0)
        };
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        AutomationProperties.SetName(list, name);
        return list;
    }

    private ListBoxItem NavigationItem(string name, string glyph, string? pathData = null)
    {
        var label = new TextBlock
        {
            Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible
        };
        var row = new Grid { ColumnSpacing = SidebarLabelGap };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarIconSlot) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(label, 1);
        _navigationLabels.Add(label);
        row.Children.Add(NavigationIcon(pathData, glyph));
        row.Children.Add(label);
        var item = new ListBoxItem
        {
            Content = row,
            Height = SidebarRowHeight,
            Style = (Style)Application.Current.Resources["SidebarItemStyle"]
        };
        AutomationProperties.SetName(item, name);
        ToolTipService.SetToolTip(item, name);
        return item;
    }

    private static Grid NavigationIcon(string? pathData, string glyph)
    {
        var slot = new Grid { Width = SidebarIconSlot, Height = 32 };
        if (!string.IsNullOrWhiteSpace(pathData))
        {
            try
            {
                slot.Children.Add(new PathIcon
                {
                    Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), pathData),
                    Width = SidebarNavigationIconSize,
                    Height = SidebarNavigationIconSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                return slot;
            }
            catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
            { /* Invalid optional artwork does not prevent access to the plugin. */ }
        }
        slot.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = SidebarNavigationIconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return slot;
    }

    private async Task LoadPluginShortcutsAsync(ListBox shortcuts)
    {
        if (_pluginLab is null) return;
        try
        {
            var (_, plugins) = await _pluginLab.DiscoverManifestsAsync();
            var ordered = await Task.Run(() => plugins.Where(plugin => plugin.Definition.Navigation is not null)
                .OrderBy(plugin => DevicePluginSettings.ReadShortcutOrder(plugin.Directory)).ToArray());
            if (_closing) return;
            foreach (var plugin in ordered)
            {
                if (plugin.Definition.Navigation is not { } navigation) continue;
                string name = string.IsNullOrWhiteSpace(navigation.Title) ? plugin.Definition.Name : navigation.Title!;
                string glyph = string.IsNullOrWhiteSpace(navigation.Glyph) ? "\uEA86" : navigation.Glyph!;
                var item = NavigationItem(name, glyph, pathData: navigation.PathData);
                item.Tag = plugin.Definition.Id;
                shortcuts.Items.Add(item);
            }
            shortcuts.Visibility = shortcuts.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or InvalidOperationException)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
    }

    private void ShowPluginPage(string pluginId)
    {
        var route = new Route(2, "plugin", pluginId);
        if (_closing || _pluginLab is null || route == _route) return;
        MountPage(route, tab => new PluginsPage(null, _viewport, _pluginLab, openPluginId: pluginId, inventory: _inventory, initialTab: tab));
    }

    private void ApplyCaptionTheme()
    {
        AppWindow.TitleBar.PreferredTheme = _layout.RequestedTheme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode
        };
    }

    private void ShowPage(int index, int direction = 0, bool showUpdates = false, ScenesPage.EditorDraft? sceneDraft = null)
    {
        if (_closing) return;
        var route = new Route(index);
        if (_route == route && _viewport.Content is not PluginsPage { HasLivePage: true })
        {
            if (showUpdates && _viewport.Content is SettingsPage settings) settings.ShowUpdates();
            return;
        }
        MountPage(route, tab => index switch
        {
            0 => new SystemPage(_pluginLab, _inventory, () => ShowMonitorDetails(), ShowDevicePlugin, ApplyDeviceScene, ShowDevicesPage),
            1 => new ScenesPage(() => _viewport.ChangeView(null, 0, null, disableAnimation: true), _inventory,
                _scenes, UpdateSceneRules, _foregroundScenes, _sceneConfigurations, ShowDevicePlugin,
                windowHandle: WinRT.Interop.WindowNative.GetWindowHandle(this), resumeDraft: sceneDraft),
            2 => new PluginsPage(_previewPlugins ? _pluginPreview ??= new PluginPreview() : null, _viewport, _pluginLab,
                openMonitor: provider => ShowMonitorDetails(provider), inventory: _inventory, initialTab: tab),
            3 => new SettingsPage(_layout.RequestedTheme, this, _updates, _pluginLab, showUpdates, tab),
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        }, direction);
        if (_viewport.Content is ScenesPage scenes) scenes.ShowActivationStatus(_sceneStatus);
    }

    private void ShowDevicesPage()
    {
        if (_closing) return;
        MountPage(new(0, "devices"), _ => new DeviceManagementPage(_inventory, () => ShowPage(0, direction: -1)), direction: 1);
    }

    private void ShowMonitorDetails(string? provider = null)
    {
        int parent = provider is null ? 0 : 2;
        if (_closing || _pluginLab is null || (parent == 0 ? _viewport.Content is not SystemPage : _viewport.Content is not PluginsPage))
            return;
        MountPage(new(parent, "monitor", provider), tab =>
            new MonitorDetailsPage(_pluginLab, () => ShowPage(parent, direction: -1), provider, tab), direction: 1);
    }

    private void ShowDevicePlugin(Hhub.PluginContracts.ConnectedPeripheral device)
    {
        if (_closing || _pluginLab is null || _viewport.Content is not (SystemPage or ScenesPage)) return;
        int parent = _viewport.Content is ScenesPage ? 1 : 0;
        var sceneDraft = (_viewport.Content as ScenesPage)?.CaptureDraft();
        MountPage(new(parent, "device", device.Id), tab => new PluginsPage(null, _viewport, _pluginLab, device,
            () => ShowPage(parent, direction: -1, sceneDraft: sceneDraft), inventory: _inventory,
            deviceParent: parent == 0 ? "首页" : "场景", initialTab: tab), direction: 1);
    }

    private void FinishNavigation(int direction = 0)
    {
        UpdateViewport();
        _viewport.ChangeView(null, 0, null, disableAnimation: true);
        if (_viewport.IsLoaded && _viewport.Content is UIElement page) PageLayout.AnimateEntry(page, direction);
    }

    private async Task CheckUpdatesWhileOpenAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            do
            {
                try { await _updates.CheckScheduledAsync(PluginPreferences.Load()); }
                catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void RemoveCurrentPage()
    {
        _cancelPositionRestore?.Invoke();
        if (!_closing) RememberPosition();
        if (_viewport.Content is IDesktopPage current) current.ClosePage();
        _viewport.Content = null;
    }

    private void UpdateViewport()
    {
        if (_closing) return;
        var presenter = AppWindow.Presenter;
        bool maximized = presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized }
            || presenter.Kind == AppWindowPresenterKind.FullScreen;
        double limit = maximized ? SidebarMaximizedWidth : SidebarExpandedWidth;
        double expanded = _layout.ActualWidth > 0
            ? Math.Clamp(Math.Round(_layout.ActualWidth * SidebarExpandedWidthRatio), SidebarMinimumWidth, limit) : SidebarExpandedWidth;
        double sidebarWidth = _sidebarCollapsed ? SidebarCompactWidth : expanded;
        if (_sidebarColumn.Width.Value != sidebarWidth)
            _sidebarColumn.Width = new GridLength(sidebarWidth);

        if (_viewport.Content is ScenesPage scenes) scenes.ResizeToViewport(_viewport.ActualWidth);
        if (_viewport.Content is PluginsPage plugins) plugins.ResizeToViewport(_viewport.ActualWidth);
        if (_viewport.Content is SettingsPage settings) settings.ResizeToViewport(_viewport.ActualWidth);
        if (_viewport.Content is MonitorDetailsPage monitor) monitor.ResizeToViewport(_viewport.ActualWidth);
        if (_viewport.Content is DeviceManagementPage devices) devices.ResizeToViewport(_viewport.ActualWidth);
        if (_viewport.Content is SystemPage page) page.ResizeToViewport(_viewport.ActualWidth, _viewport.ActualHeight);
    }

    private ElementTheme ReadTheme()
    {
        try
        {
            if (File.Exists(_settingsPath) && Enum.TryParse(File.ReadAllText(_settingsPath), out ElementTheme theme)
                && Enum.IsDefined(theme))
                return theme;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return ElementTheme.Default;
    }

    private async Task LoadSceneRulesAsync()
    {
        int revision = _sceneRevision;
        try
        {
            var scenes = await _scenes.LoadAsync(CancellationToken.None);
            if (!_closing && revision == _sceneRevision) UpdateSceneRules(scenes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidDataException) { System.Diagnostics.Trace.WriteLine(error); }
    }

    private FileSystemWatcher? WatchRemoteScenes()
    {
        try
        {
            Directory.CreateDirectory(PluginPreferences.Root);
            var watcher = new FileSystemWatcher(PluginPreferences.Root, SceneCatalog.RemoteSelectionFile)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            watcher.Created += (_, _) => DispatcherQueue.TryEnqueue(SyncRemoteScene);
            watcher.Changed += (_, _) => DispatcherQueue.TryEnqueue(SyncRemoteScene);
            watcher.Renamed += (_, _) => DispatcherQueue.TryEnqueue(SyncRemoteScene);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine(error); return null; }
    }

    private void SyncRemoteScene()
    {
        if (_closing) return;
        try
        {
            var selection = _scenes.ReadRemoteSelection();
            if (selection is null || _lastRemoteScene == selection.Id || _scenes.ReadCurrent() != selection.Name) return;
            _lastRemoteScene = selection.Id;
            _sceneActivation?.Cancel();
            _foregroundScenes.Select(selection.Name, notify: false);
            _currentSceneName = selection.Name;
            SetSceneStatus(selection.Applied ? "已从手机切换场景。" : "已从手机切换场景，部分设备配置未应用。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { System.Diagnostics.Trace.WriteLine(error); }
    }

    private void UpdateSceneRules(IReadOnlyList<ScenePreview> scenes, string? select = null)
    {
        _sceneRevision++;
        _scenePreviews = scenes.ToArray();
        _foregroundScenes.Update(_scenePreviews, select ?? _scenes.ReadCurrent(), selectPreferred: select is not null);
    }

    private void ApplyDeviceScene(Hhub.PluginContracts.ConnectedPeripheral device)
    {
        bool enabled;
        try { enabled = PluginPreferences.Load().SwitchSceneOnDeviceSelect; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
            return;
        }
        if (!enabled) return;
        var matches = _scenePreviews.Where(item => item.DeviceConfigurations?.ContainsKey(device.Id) == true
            || item.Bindings.ContainsKey(device.Id)).Take(2).ToArray();
        if (matches is not [var scene] || scene.Name == _currentSceneName) return;
        try
        {
            _scenes.SetCurrent(scene.Name);
            _foregroundScenes.Select(scene.Name);
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
    }

    private void SetCurrentScene(string? name)
    {
        string scene = name ?? SceneCatalog.DefaultScene;
        _currentSceneName = scene;
        UpdateSceneLabel();
        _sceneActivation?.Cancel();
        _sceneActivation = null;
        var configurations = _scenePreviews.FirstOrDefault(item => item.Name == scene)?.DeviceConfigurations;
        if (configurations is null || configurations.Count == 0)
        {
            SetSceneStatus(null);
            return;
        }
        var activation = new CancellationTokenSource();
        _sceneActivation = activation;
        _ = ApplySceneConfigurationsAsync(scene, configurations, activation);
    }

    private async Task ApplySceneConfigurationsAsync(string scene,
        IReadOnlyDictionary<string, SceneDeviceBinding> configurations, CancellationTokenSource activation)
    {
        using (activation)
        {
            CancellationToken token = activation.Token;
            SetSceneStatus($"正在应用「{scene}」的设备配置…");
            try
            {
                var failed = await _sceneConfigurations.ApplyAllAsync(configurations, token);
                SetSceneStatus(failed.Length == 0 ? $"已应用「{scene}」的设备配置"
                    : $"「{scene}」未能应用以下设备的配置：{string.Join("、", failed)}。确认设备已连接并唤醒后，可重新应用。");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { if (ReferenceEquals(_sceneActivation, activation)) _sceneActivation = null; }
        }
    }

    private void SetSceneStatus(string? message)
    {
        _sceneStatus = message;
        UpdateSceneLabel();
        if (_viewport.Content is ScenesPage page) page.ShowActivationStatus(message);
    }

    private void UpdateSceneLabel()
    {
        string description = $"当前场景 {_currentSceneName}";
        _currentScene.Text = _sidebarCollapsed ? _currentSceneName : description;
        AutomationProperties.SetName(_currentScene, description);
        ToolTipService.SetToolTip(_currentScene, _sceneStatus is null ? description : $"{description}\n{_sceneStatus}");
    }

    internal static void RequestTrayExit()
    {
        nint tray = FindWindow(TrayWindowClass, null);
        if (tray != 0) PostMessage(tray, ExitWithDesktop, (nuint)Environment.ProcessId, 0);
    }

    private void SetTheme(ElementTheme theme)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        string temporaryPath = _settingsPath + ".tmp";
        File.WriteAllText(temporaryPath, theme.ToString());
        File.Move(temporaryPath, _settingsPath, overwrite: true);
        _layout.RequestedTheme = theme;
        ApplyCaptionTheme();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(nint window, string name, nint value);

    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint window, string name);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);

}
