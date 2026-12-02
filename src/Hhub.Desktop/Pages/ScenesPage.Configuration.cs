using Hhub.PluginContracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hhub.Desktop.Pages;

internal sealed partial class ScenesPage
{
    private void AddRunningApplications(Action<string> addApplication, Button browse, CancellationToken token)
    {
        var foreground = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        void ShowForeground(string? application) =>
            foreground.Text = application is null ? "当前前台应用未识别" : $"当前前台应用　{application}.exe";
        _showForeground = ShowForeground;
        _foreground.ForegroundApplicationChanged += ShowForeground;
        ShowForeground(_foreground.ForegroundApplication);

        var choices = new ComboBox { PlaceholderText = "选择运行中的应用", HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = nameof(ForegroundScenes.RunningApplication.Label), MaxDropDownHeight = 260 };
        AutomationProperties.SetName(choices, "运行中的应用");
        var add = PageLayout.AccentButton("添加"); add.IsEnabled = false;
        var refresh = new Button { Content = "刷新" };
        var row = ControlsRow(choices, add, refresh, browse);
        var picker = new StackPanel { Spacing = 6 };
        add.Click += (_, _) =>
        {
            if (choices.SelectedItem is ForegroundScenes.RunningApplication application)
                addApplication(application.Executable);
        };
        choices.SelectionChanged += (_, _) => add.IsEnabled = choices.SelectedItem is not null;
        choices.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter || choices.IsDropDownOpen
                || choices.SelectedItem is not ForegroundScenes.RunningApplication application) return;
            addApplication(application.Executable);
            args.Handled = true;
        };
        async Task RefreshAsync()
        {
            refresh.IsEnabled = false;
            try
            {
                var running = await Task.Run(ForegroundScenes.ReadRunningApplications, token);
                if (token.IsCancellationRequested) return;
                string? selected = (choices.SelectedItem as ForegroundScenes.RunningApplication)?.Executable;
                choices.ItemsSource = running;
                choices.SelectedItem = running.FirstOrDefault(application => application.Executable == selected)
                    ?? running.FirstOrDefault(application => string.Equals(application.Executable,
                        _foreground.ForegroundApplication + ".exe", StringComparison.OrdinalIgnoreCase));
                choices.PlaceholderText = running.Length == 0 ? "没有运行中的窗口应用" : "选择运行中的应用";
                choices.IsEnabled = running.Length > 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (SceneDeviceConfigurations.IsDeviceError(error))
            {
                System.Diagnostics.Trace.WriteLine(error);
                if (!token.IsCancellationRequested) choices.PlaceholderText = "无法读取应用，请刷新";
            }
            finally { if (!token.IsCancellationRequested) refresh.IsEnabled = true; }
        }
        refresh.Click += async (_, _) => await RefreshAsync();
        picker.Children.Add(foreground);
        picker.Children.Add(row);
        _body.Children.Add(PageLayout.CardRow(picker, null));
        _ = RefreshAsync();
    }

    private const double ConfigurationButtonWidth = 96;

    private Border ConfigurationDeviceRow(ConnectedPeripheral device,
        Dictionary<string, SceneDeviceBinding>? bindings, Action? bindingChanged, CancellationToken token)
    {
        string target = device.Id;
        string? provider = device.DeviceProvider;
        bool preview = false;
#if DEBUG
        preview = PeripheralInventory.IsLayoutPreviewEnabled && target is "preview:mouse" or "preview:keyboard";
#endif
        if (provider is null && !device.HasDevicePlugin && !preview) return DeviceRow(device);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var choices = new ScrollViewer
        {
            Content = buttons, FlowDirection = FlowDirection.RightToLeft,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var actions = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { choices, status } };
        var card = DeviceRow(device, actions);
        var configurationButtons = new List<(Button Button, SceneConfiguration? Configuration)>();
        SceneConfiguration[] options = [];
        SceneConfiguration? applied = null;
        bool busy = false;
        bool canCapture = preview;
        bool canRetry = false;

        void ShowStatus(string? message)
        {
            status.Text = message ?? "";
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdateSelection()
        {
            foreach (var (button, configuration) in configurationButtons)
            {
                string style = configuration is not null && applied is not null
                    && SceneDeviceConfigurations.Matches(applied, configuration)
                    ? "AccentButtonStyle" : "DefaultButtonStyle";
                button.Style = (Style)Application.Current.Resources[style];
            }
        }

        void AddChoice(string label, SceneConfiguration? configuration)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                Width = ConfigurationButtonWidth, Padding = new Thickness(6, 6, 6, 6),
                FlowDirection = FlowDirection.LeftToRight,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, $"{device.Name} · {label}");
            if (configuration is not null)
            {
                string source = configuration.PresetId is not null ? "插件配置"
                    : configuration.Selector is "mouse.onboard.active" or "keyboard.profile" ? "板载配置" : "插件配置";
                ToolTipService.SetToolTip(button, $"{source} · {label}");
                if (bindings is null && (provider is not null || preview))
                    EnableConfigurationDrag(button, target, new(provider ?? "", device.Name, configuration), preview, token);
            }
            button.Click += async (_, _) => await SetConfigurationAsync(configuration, capture: false);
            buttons.Children.Add(button);
            configurationButtons.Add((button, configuration));
        }

        void ShowChoices()
        {
            buttons.Children.Clear();
            configurationButtons.Clear();
            if (canCapture || options.Length == 0 && !canRetry)
            {
                var add = new Button
                {
                    Content = "+", Width = ConfigurationButtonWidth, VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)Application.Current.Resources["DefaultButtonStyle"]
                };
                AutomationProperties.SetName(add, $"为 {device.Name} 添加配置");
                add.Click += async (_, _) => await SetConfigurationAsync(null, capture: true);
                buttons.Children.Add(add);
            }
            if (canRetry)
            {
                var retry = new Button { Content = "重试", Width = ConfigurationButtonWidth,
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(retry, $"重新读取 {device.Name} 的配置");
                retry.Click += async (_, _) => await ReadOptionsAsync();
                buttons.Children.Add(retry);
            }
            foreach (var option in options) AddChoice(SceneDeviceConfigurations.MenuLabel(option), option);
            if (bindings is not null && (options.Length != 0 || bindings.ContainsKey(target)))
                AddChoice("不加入场景", null);
            UpdateSelection();
        }

        async Task SetConfigurationAsync(SceneConfiguration? configuration, bool capture)
        {
            if (busy || token.IsCancellationRequested) return;
            UpdateSelection();
            busy = true;
            choices.IsEnabled = false;
            ShowStatus(null);
            try
            {
                if (capture)
                {
                    if (!canCapture)
                    {
                        _openDevice(device);
                        return;
                    }
                    if (choices.XamlRoot is not { } root) return;
                    string? name = await DeviceConfigurationMenu.AskNameAsync(root, options.Select(SceneDeviceConfigurations.MenuLabel));
                    if (name is null || token.IsCancellationRequested) return;
                    configuration = preview ? new SceneConfiguration(name, PresetId: Guid.NewGuid().ToString("N"))
                        : await _configurations.CaptureAsync(provider!, target, name, token);
                    options = [.. options, configuration];
                    ShowChoices();
                }
                if (token.IsCancellationRequested) return;
                if (bindings is not null)
                {
                    if (capture) applied = configuration;
                    if (!preview)
                    {
                        if (configuration is null) bindings.Remove(target);
                        else if (provider is not null) bindings[target] = new(provider, device.Name, configuration);
                        bindingChanged?.Invoke();
                    }
                }
                else if (configuration is not null)
                {
                    if (!capture && !preview)
                        await _configurations.ApplyAsync(target, new(provider!, device.Name, configuration), token);
                    applied = configuration;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (SceneDeviceConfigurations.IsDeviceError(error))
            {
                System.Diagnostics.Trace.WriteLine(error);
                ShowStatus(capture ? "无法保存配置，请确认设备已连接并唤醒。" : "无法切换配置，请确认设备已连接并唤醒。");
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested)
                {
                    choices.IsEnabled = true;
                    UpdateSelection();
                }
            }
        }

        async Task ReadOptionsAsync()
        {
            if (busy || token.IsCancellationRequested) return;
            var previousOptions = options;
            bool previousCapture = canCapture, previousRetry = canRetry;
            busy = true;
            choices.IsEnabled = false;
            ShowStatus("正在读取设备配置…");
            try
            {
                var result = await _configurations.ListAsync(provider!, target, token);
                if (token.IsCancellationRequested) return;
                options = result.Configurations;
                applied = result.Active;
                canCapture = result.CanCapture;
                canRetry = result.Notice is not null;
                ShowStatus(result.Notice);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (SceneDeviceConfigurations.IsDeviceError(error))
            {
                System.Diagnostics.Trace.WriteLine(error);
                canRetry = true;
                ShowStatus("暂时无法读取插件配置。");
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested)
                {
                    choices.IsEnabled = true;
                    if (buttons.Children.Count == 0 || previousCapture != canCapture || previousRetry != canRetry
                        || !previousOptions.SequenceEqual(options))
                        ShowChoices();
                    else UpdateSelection();
                }
            }
        }

        if (preview)
        {
            if (target == "preview:mouse")
            {
                options = [new("板载 1", Selector: "mouse.onboard.active", SelectorValue: 1),
                    new("低延迟", PresetId: "preview:low-latency")];
                applied = options[0];
            }
            ShowChoices();
        }
        else if (provider is not null) _ = ReadOptionsAsync();
        else ShowChoices();
        return card;
    }

    private static Grid ControlsRow(FrameworkElement first, params FrameworkElement[] actions)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new());
        first.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(first);
        foreach (var action in actions)
        {
            Grid.SetColumn(action, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            action.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(action);
        }
        return row;
    }
}
