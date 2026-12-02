using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Hhub.Desktop;

internal sealed partial class DesktopWindow
{
    private const int MaxPendingPluginPackages = 16;
    private const uint CopyDataMessage = 0x004a;
    private const int OpenPluginPackageMessage = 10;
    private readonly List<string> _pendingPluginPackages = [];
    private readonly HashSet<string> _queuedPluginPackages = new(StringComparer.OrdinalIgnoreCase);
    private bool _importingPluginPackages;
    private ExplorerPluginDrop? _explorerPluginDrop;

    private void EnablePluginDrop()
    {
        if (_pluginLab is not { AcceptsImports: true }) return;
        nint window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        PackageWindowProcedure receivePackage = ReceivePluginPackage;
        bool subclassed = SetWindowSubclass(window, receivePackage, 1, 0);
        if (!subclassed)
            System.Diagnostics.Trace.WriteLine("无法注册插件包快捷打开入口。");
        _layout.Loaded += (_, _) => StartPluginPackageImport();
        _layout.AllowDrop = true;
        void AcceptFiles(object sender, DragEventArgs args)
        {
            if (_closing || _queuedPluginPackages.Count >= MaxPendingPluginPackages
                || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = "识别 HHub 插件包";
            args.Handled = true;
        }
        _layout.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(AcceptFiles), handledEventsToo: true);
        _layout.AddHandler(UIElement.DragOverEvent, new DragEventHandler(AcceptFiles), handledEventsToo: true);
        _layout.AddHandler(UIElement.DropEvent, new DragEventHandler(PluginDropped), handledEventsToo: true);
        _explorerPluginDrop = ExplorerPluginDrop.TryRegister(window, paths =>
            !_closing && DispatcherQueue.TryEnqueue(() => QueuePluginPackages(paths)));
        Closed += (_, _) =>
        {
            if (subclassed) RemoveWindowSubclass(window, receivePackage, 1);
            _explorerPluginDrop?.Dispose();
            _pendingPluginPackages.Clear();
            _queuedPluginPackages.Clear();
        };
    }

    private async void PluginDropped(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)
            || _closing) return;

        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.Copy;
        try
        {
            var paths = await ReadDropPathsAsync(args);
            if (!paths.Any(path => Path.GetExtension(path).Equals(".hhub", StringComparison.OrdinalIgnoreCase))
                && !_closing && _layout.XamlRoot is { } root)
                await ShowImportResultAsync(root, "请选择本地 .hhub 插件包。");
            else
                QueuePluginPackages(paths);
        }
        catch (Exception error) when (IsPackageError(error) || error is COMException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            if (!_closing && _layout.XamlRoot is { } root)
                await ShowImportResultAsync(root, "无法读取所选的插件包。");
        }
    }

    private nint ReceivePluginPackage(nint window, uint message, nuint sender, nint data, nuint id, nuint reference)
    {
        if (message != CopyDataMessage || data == 0) return DefSubclassProc(window, message, sender, data);
        var payload = Marshal.PtrToStructure<PackageCopyData>(data);
        if (payload.Type != OpenPluginPackageMessage) return DefSubclassProc(window, message, sender, data);
        if (_closing || sender == 0 || (nint)sender != FindWindow(TrayWindowClass, null)
            || payload.Value == 0 || payload.Size is < 4 or > 65534 || payload.Size % sizeof(char) != 0) return 0;
        int length = payload.Size / sizeof(char) - 1;
        if (Marshal.ReadInt16(payload.Value, length * sizeof(char)) != 0) return 0;
        string? path = Marshal.PtrToStringUni(payload.Value, length);
        return path is not null && !path.Contains('\0') && QueuePluginPackages(new[] { path }) ? 1 : 0;
    }

    private bool QueuePluginPackages(IEnumerable<string> paths)
    {
        if (_closing) return false;
        bool accepted = false;
        foreach (string path in paths)
        {
            if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".hhub", StringComparison.OrdinalIgnoreCase)) continue;
            if (_queuedPluginPackages.Contains(path)) { accepted = true; continue; }
            if (_queuedPluginPackages.Count >= MaxPendingPluginPackages) break;
            _queuedPluginPackages.Add(path);
            _pendingPluginPackages.Add(path);
            accepted = true;
        }
        if (accepted) DispatcherQueue.TryEnqueue(StartPluginPackageImport);
        return accepted;
    }

    private void StartPluginPackageImport()
    {
        if (!_closing && !_importingPluginPackages && _pendingPluginPackages.Count > 0 && _layout.IsLoaded
            && _layout.XamlRoot is { } root && _pluginLab is { AcceptsImports: true } lab)
            _ = ImportPluginPackagesAsync(root, lab);
    }

    private async Task ImportPluginPackagesAsync(XamlRoot root, PluginLab lab)
    {
        var paths = _pendingPluginPackages.ToArray();
        _pendingPluginPackages.Clear();
        _importingPluginPackages = true;
        try
        {
            var recognized = new List<(string Path, Hhub.UnifiedHost.VerifiedPackage Package)>();
            var errors = new List<string>();
            foreach (var path in paths)
            {
                try { recognized.Add((path, await lab.InspectPackageAsync(path))); }
                catch (Exception error) when (IsPackageError(error))
                { errors.Add($"{Path.GetFileName(path)}：{PackageError(error)}"); }
            }

            if (recognized.Count > 0 && !_closing)
            {
                string summary = string.Join("\n\n", recognized.Select(item =>
                {
                    var definition = item.Package.Definition;
                    return $"{definition.Name} {definition.Version}\n权限：{string.Join("、", definition.Permissions)}";
                }).Concat(errors));
                var confirm = new ContentDialog
                {
                    XamlRoot = root, Title = "安装或更新插件", PrimaryButtonText = "安装", CloseButtonText = "取消",
                    Content = new ScrollViewer { MaxHeight = 320, Content = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap } }
                };
                if (!await WaitForPluginDialogAsync(root) || await confirm.ShowAsync() != ContentDialogResult.Primary || _closing) return;
            }

            int installed = 0;
            foreach (var item in recognized)
            {
                try
                {
                    var definition = item.Package.Definition;
                    await lab.InstallPackageAsync(item.Path, definition.Id, definition.Version, item.Package.Sha256);
                    installed++;
                }
                catch (Exception error) when (IsPackageError(error))
                { errors.Add($"{item.Package.Definition.Name}：{PackageError(error)}"); }
            }
            if (_closing) return;
            if (_viewport.Content is Pages.PluginsPage plugins && installed > 0)
                await plugins.RefreshManagedPluginsAsync();
            string text = installed == 0 ? "未安装插件。" : $"已安装 {installed} 个插件。";
            if (errors.Count > 0) text += "\n\n" + string.Join("\n", errors);
            await ShowImportResultAsync(root, text);
        }
        catch (Exception error) when (IsPackageError(error) || error is System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            if (!_closing) await ShowImportResultAsync(root, "无法读取所选的插件包。");
        }
        finally
        {
            foreach (string path in paths) _queuedPluginPackages.Remove(path);
            _importingPluginPackages = false;
            if (_pendingPluginPackages.Count > 0) DispatcherQueue.TryEnqueue(StartPluginPackageImport);
        }
    }

    private static async Task<string[]> ReadDropPathsAsync(DragEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var items = await args.DataView.GetStorageItemsAsync();
            return items.OfType<StorageFile>().Select(file => file.Path).Where(path => path.Length > 0).ToArray();
        }
        finally { deferral.Complete(); }
    }

    private async Task<bool> WaitForPluginDialogAsync(XamlRoot root)
    {
        try
        {
            while (!_closing && VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                .Any(popup => popup.IsOpen && popup.Child is ContentDialog))
                await Task.Delay(150, _windowLifetime.Token);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        return !_closing;
    }

    private async Task ShowImportResultAsync(XamlRoot root, string text)
    {
        try
        {
            if (!await WaitForPluginDialogAsync(root)) return;
            await new ContentDialog
            {
                XamlRoot = root, Title = "插件安装结果", CloseButtonText = "关闭",
                Content = new ScrollViewer { MaxHeight = 320, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } }
            }.ShowAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        { System.Diagnostics.Trace.WriteLine(error); }
    }

    private static bool IsPackageError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException
        or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception;

    private static string PackageError(Exception error) => error.Message switch
    {
        "package.signer-untrusted" => "此插件签名的发布者不受信任。",
        "package.not-certified" => "此插件包缺少签名。",
        "package.revoked" => "此插件包已被撤销。",
        "plugin.version-not-newer" => "已安装相同或更新版本。",
        "plugin.archive-changed" => "确认后文件发生了变化，请重新打开。",
        _ when error is FileNotFoundException => "找不到此插件包。",
        _ when error is InvalidDataException => "插件包格式无效、内容不完整或校验失败。",
        _ => "安装失败，请检查插件包和运行状态。"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct PackageCopyData
    {
        public nint Type;
        public int Size;
        public nint Value;
    }

    private delegate nint PackageWindowProcedure(nint window, uint message, nuint sender, nint data, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, PackageWindowProcedure procedure, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, PackageWindowProcedure procedure, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint sender, nint data);
}
