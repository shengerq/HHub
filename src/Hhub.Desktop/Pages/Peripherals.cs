using Microsoft.UI.Xaml.Media.Imaging;
using Hhub.PluginContracts;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hhub.Desktop.Pages;

internal static class Peripherals
{
    private static readonly TimeSpan FirstIdentityWindow = TimeSpan.FromMilliseconds(650);

    internal readonly record struct BatteryReading(int Percent, bool Charging);

    public static async Task ObserveAsync(PluginLab? lab, Action<ConnectedPeripheral[], string?, bool> display, CancellationToken token,
        bool includeArtwork = false, Action<IReadOnlyDictionary<string, BatteryReading>>? showBattery = null)
    {
        if (lab is null)
        {
            display(ManagedDevices.Apply([]), "未连接设备发现插件", false);
            return;
        }

        ConnectedPeripheral[] devices = [];
        string? message = null;
        bool available = false;
        bool waitingForFirstIdentities = true;
        bool firstInventoryDelayScheduled = false;
        int inventoryRevision = 0;
        using var identityRefresh = new SemaphoreSlim(0, 1);
        var details = new Dictionary<string, IReadOnlyDictionary<string, (string Name, string Connection,
            string? Artwork, string? Category, string? OverviewProvider)>>(StringComparer.Ordinal);
        var batteryReadings = new Dictionary<string, (long Captured, Dictionary<string, BatteryReading> Values)>(StringComparer.Ordinal);
        var alternateConnections = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var physicalConnections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var observedTargets = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Show()
        {
            if (token.IsCancellationRequested) return;
            if (available && waitingForFirstIdentities)
            {
                if (!firstInventoryDelayScheduled)
                {
                    firstInventoryDelayScheduled = true;
                    _ = ShowAfterIdentityWindowAsync();
                }
                return;
            }
            var mapped = ResolveDevices(devices, details, alternateConnections, physicalConnections);
            if (showBattery is not null)
            {
                var percentages = new Dictionary<string, BatteryReading>(StringComparer.Ordinal);
                foreach (var device in mapped)
                    if (device.OverviewProvider is { } provider && batteryReadings.TryGetValue(provider, out var readings)
                        && readings.Values.TryGetValue(device.Id, out var reading))
                        percentages[device.Id] = reading;
                showBattery(percentages);
            }
            display(ManagedDevices.Apply(mapped), message, available);
        }

        async Task ShowAfterIdentityWindowAsync()
        {
            try { await Task.Delay(FirstIdentityWindow, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            if (!waitingForFirstIdentities) return;
            waitingForFirstIdentities = false;
            Show();
        }

        Action changed = Show;
        ManagedDevices.Changed += changed;
        try { await Task.WhenAll(ObserveInventory(), ObserveDevicePlugins()); }
        finally { ManagedDevices.Changed -= changed; }

        async Task ObserveInventory()
        {
            try
            {
                await lab.ReadServiceAsync(new(PeripheralDiscovery.Service, PeripheralDiscovery.MajorVersion), (values, _) =>
                {
                    var next = values[PeripheralDiscovery.Connected].Deserialize<ConnectedPeripheral[]>(PluginApi.Json)
                        ?? throw new InvalidDataException("devices.inventory-invalid");
                    if (!next.Select(device => device.Id).SequenceEqual(devices.Select(device => device.Id)))
                    {
                        inventoryRevision++;
                        if (identityRefresh.CurrentCount == 0) identityRefresh.Release();
                    }
                    devices = next;
                    message = devices.Length == 0 ? "未发现已连接的外设" : null;
                    available = true;
                    Show();
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine(error);
                if (!token.IsCancellationRequested)
                {
                    devices = [];
                    message = "无法读取外设";
                    available = false;
                    Show();
                }
            }
        }

        async Task ObserveDevicePlugins()
        {
            try
            {
                var knownPackages = new Dictionary<string, string>(StringComparer.Ordinal);
                var scans = new Dictionary<string, (int Revision, long At)>(StringComparer.Ordinal);
                HashSet<string>? initialProviders = null;
                while (!token.IsCancellationRequested)
                {
                    var (_, definitions) = await lab.DiscoverManifestsAsync().WaitAsync(token);
                    var providers = definitions.Where(plugin => plugin.Definition.Kind == "device"
                        && PluginActivation.Enabled(plugin.Definition.Id)).ToArray();
                    if (waitingForFirstIdentities)
                        initialProviders = providers.Select(plugin => plugin.Definition.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (string id in knownPackages.Keys.Where(id => !providers.Any(plugin => plugin.Definition.Id == id)).ToArray())
                    {
                        knownPackages.Remove(id);
                        ClearPresentation(id);
                    }
                    await Task.WhenAll(providers.Select(ScanPluginAsync));
                    if (waitingForFirstIdentities)
                    {
                        waitingForFirstIdentities = false;
                        if (available) Show();
                    }
                    await identityRefresh.WaitAsync(TimeSpan.FromSeconds(3), token);
                }

                async Task ScanPluginAsync(Hhub.UnifiedHost.InstalledPackage definition)
                {
                    token.ThrowIfCancellationRequested();
                    string id = definition.Definition.Id;
                    bool changedPackage = !knownPackages.TryGetValue(id, out var hash) || hash != definition.PackageHash;
                    if (changedPackage)
                    {
                        ClearPresentation(id);
                        knownPackages[id] = definition.PackageHash;
                    }
                    int revision = inventoryRevision;
                    bool liveBattery = showBattery is not null && details.GetValueOrDefault(id)?.Count > 0
                        && definition.Definition.Provides.Any(service => service.Contract == DeviceOverview.Service
                            && service.CapabilityIds.Contains(DeviceOverview.BatteryPercent));
                    if (scans.TryGetValue(id, out var scan) && scan.Revision == revision
                        && System.Diagnostics.Stopwatch.GetElapsedTime(scan.At) < TimeSpan.FromSeconds(liveBattery ? 15 : 45)) return;
                    try
                    {
                        var (store, plugin) = await lab.ResolveWorkerAsync(id, token);
                        if (plugin is null || plugin.PackageHash != definition.PackageHash) return;
                        if (changedPackage && DevicePresentationCache.Load(id, plugin.PackageHash) is { } saved)
                        {
                            // A cached name must still belong to a verified installed package.
                            // With a cold cache, the worker lease verifies the package before discovering targets.
                            var (_, verified) = await lab.RegisterAsync(item => item.Id == id).WaitAsync(token);
                            if (verified is not [var current] || current.PackageHash != plugin.PackageHash) return;
                            details[id] = saved.Targets.ToDictionary(pair => pair.Key,
                                pair => (pair.Value.Name, pair.Value.Connection, (string?)null, pair.Value.Category, pair.Value.OverviewProvider),
                                StringComparer.Ordinal);
                            physicalConnections[id] = saved.PhysicalConnections;
                            alternateConnections[id] = saved.Alternates.ToHashSet(StringComparer.Ordinal);
                            observedTargets[id] = saved.Targets.Select(pair => pair.Key + "\n" + pair.Value.Connection).ToArray();
                            CompleteInitialIdentity(id);
                            if (available) Show();
                        }
                        bool finished = false;
                        var scanTask = lab.TryRunIdlePageAsync(plugin, async scanToken =>
                        {
                            await using var worker = await lab.LeaseWorkerAsync(store, plugin, scanToken, overviewOnly: true);
                            var session = worker.Session;
                            if (!worker.OverviewOnly) await session.DiscoverAsync(scanToken);
                            scanToken.ThrowIfCancellationRequested();
                            string data = store.DataDirectory(id);
                            var overview = DevicePluginSettings.ReadOverview(plugin.Directory, data);
                            string? overviewProvider = includeArtwork && DeviceOverview.IsProvidedBy(plugin.Definition) ? id : null;
                            details[id] = session.Targets.Where(target => target.Online && !target.Simulated)
                                .ToDictionary(target => target.Id, target => (target.Name, target.Connection,
                                    includeArtwork ? overview.Artwork?.Invoke(target.Id) : null, overview.Category, overviewProvider),
                                    StringComparer.Ordinal);
                            var targets = details[id];
                            var capabilities = plugin.Definition.Provides.Where(service => service.Contract == DeviceOverview.Service
                                && Version.TryParse(service.Version, out var version) && version.Major == 1)
                                .SelectMany(service => service.CapabilityIds).ToHashSet(StringComparer.Ordinal);
                            bool readBattery = showBattery is not null && overviewProvider is not null && capabilities.Contains(DeviceOverview.BatteryPercent);
                            bool readAlternates = capabilities.Contains(DeviceOverview.AlternateConnections) && targets.Count > 1;
                            bool readPhysical = capabilities.Contains(DeviceOverview.PhysicalConnections);
                            var routes = targets.Select(target => target.Key + "\n" + target.Value.Connection).ToArray();
                            bool unchanged = observedTargets.TryGetValue(id, out var prior) && prior.SequenceEqual(routes);
                            if (!unchanged && prior is not null)
                            {
                                alternateConnections.Remove(id);
                                physicalConnections.Remove(id);
                                batteryReadings.Remove(id);
                            }
                            var presentation = readPhysical ? ReadPhysicalPresentation(data, targets.Keys) : null;
                            if (presentation is not null)
                            {
                                physicalConnections[id] = presentation;
                                readPhysical = false;
                            }
                            CompleteInitialIdentity(id);
                            if (available) Show();
                            if (!readBattery && !readAlternates && !readPhysical)
                            {
                                observedTargets[id] = routes;
                                SavePresentation(plugin.PackageHash);
                                finished = true;
                                return;
                            }
                            if (unchanged && batteryReadings.TryGetValue(id, out var previous)
                                && System.Diagnostics.Stopwatch.GetElapsedTime(previous.Captured) < TimeSpan.FromSeconds(15))
                            { finished = true; return; }
                            var percentages = new Dictionary<string, BatteryReading>(StringComparer.Ordinal);
                            var trayRows = new Dictionary<string, string>(StringComparer.Ordinal);
                            var alternatives = new HashSet<string>(StringComparer.Ordinal);
                            var physical = new Dictionary<string, string>(StringComparer.Ordinal);
                            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
                            bool reportedPhysical = false;
                            bool reportedAlternates = false;
                            foreach (string target in targets.Keys)
                            {
                                if (alternatives.Contains(target)) continue;
                                scanToken.ThrowIfCancellationRequested();
                                try
                                {
                                    var response = await session.ReadAsync(target, scanToken);
                                    if (readBattery && response.Values is { } telemetry)
                                        trayRows[target] = TrayDeviceStatus.Row(target, targets[target].Name, plugin.Definition, capabilities, telemetry);
                                    if (readPhysical && response.Values?.TryGetValue(DeviceOverview.PhysicalConnections, out var connections) == true
                                        && connections.ValueKind == System.Text.Json.JsonValueKind.Array)
                                    {
                                        reportedPhysical = true;
                                        foreach (var connection in connections.EnumerateArray())
                                            if (connection.ValueKind == System.Text.Json.JsonValueKind.String && connection.GetString() is { } physicalId
                                                && (physicalId == target || !targets.ContainsKey(physicalId)) && !physical.TryAdd(physicalId, target))
                                                ambiguous.Add(physicalId);
                                    }
                                    if (readAlternates && response.Values?.TryGetValue(DeviceOverview.AlternateConnections, out var links) == true
                                        && links.ValueKind == System.Text.Json.JsonValueKind.Array)
                                    {
                                        reportedAlternates = true;
                                        foreach (var link in links.EnumerateArray())
                                            if (link.ValueKind == System.Text.Json.JsonValueKind.String && link.GetString() is { } other
                                                && other != target && targets.ContainsKey(other)) alternatives.Add(other);
                                    }
                                    if (readBattery && response.Values?.TryGetValue(DeviceOverview.BatteryPercent, out var value) == true
                                        && value.ValueKind == System.Text.Json.JsonValueKind.Array && value.GetArrayLength() == 1
                                        && value[0].ValueKind == System.Text.Json.JsonValueKind.Number
                                        && value[0].TryGetInt32(out int percent) && percent is >= 0 and <= 100)
                                    {
                                        bool charging = response.Values.TryGetValue(DeviceOverview.BatteryCharging, out var state)
                                            && state.ValueKind == System.Text.Json.JsonValueKind.Array && state.GetArrayLength() == 1
                                            && state[0].ValueKind == System.Text.Json.JsonValueKind.True;
                                        percentages[target] = new(percent, charging);
                                    }
                                }
                                catch (Exception error) when (!scanToken.IsCancellationRequested && error is not OperationCanceledException)
                                { System.Diagnostics.Trace.WriteLine(error); }
                            }
                            foreach (string conflict in ambiguous) physical.Remove(conflict);
                            observedTargets[id] = routes;
                            if (reportedAlternates || !readAlternates) alternateConnections[id] = alternatives;
                            if (reportedPhysical) physicalConnections[id] = physical;
                            batteryReadings[id] = (System.Diagnostics.Stopwatch.GetTimestamp(), percentages);
                            if (!scanToken.IsCancellationRequested && readBattery)
                                TrayBattery.PublishStatus(id, trayRows.Where(row => !alternatives.Contains(row.Key)).Select(row => row.Value));
                            if (!scanToken.IsCancellationRequested && available) Show();
                            finished = !scanToken.IsCancellationRequested;
                            if (finished) SavePresentation(plugin.PackageHash);
                        }, token);
                        if (scanTask is null) return;
                        await scanTask;
                        if (finished)
                            scans[id] = (revision, System.Diagnostics.Stopwatch.GetTimestamp());
                    }
                    catch (OperationCanceledException) { }
                    catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
                    {
                        System.Diagnostics.Trace.WriteLine(error);
                    }
                    catch (Exception error)
                    {
                        System.Diagnostics.Trace.WriteLine(error);
                        if (error is InvalidDataException or System.Security.Cryptography.CryptographicException
                            || error is Hhub.UnifiedHost.PluginRejectedException { Message: "plugin.antivirus-blocked" or "plugin.version-changed" })
                            ClearPresentation(id);
                    }
                    finally { CompleteInitialIdentity(id); }

                    void SavePresentation(string packageHash)
                    {
                        var targets = details[id].ToDictionary(pair => pair.Key,
                            pair => new DevicePresentationCache.Target(pair.Value.Name, pair.Value.Connection, pair.Value.Category, pair.Value.OverviewProvider),
                            StringComparer.Ordinal);
                        var aliases = (physicalConnections.GetValueOrDefault(id) ?? [])
                            .Where(pair => targets.ContainsKey(pair.Value)).ToDictionary(StringComparer.Ordinal);
                        var alternates = (alternateConnections.GetValueOrDefault(id) ?? []).Where(targets.ContainsKey).ToArray();
                        DevicePresentationCache.Save(id, new(packageHash, targets, aliases, alternates));
                    }
                }

                void CompleteInitialIdentity(string id)
                {
                    if (!waitingForFirstIdentities || initialProviders is null) return;
                    initialProviders.Remove(id);
                    if (initialProviders.Count != 0) return;
                    waitingForFirstIdentities = false;
                    if (available) Show();
                }

                void ClearPresentation(string id)
                {
                    scans.Remove(id);
                    batteryReadings.Remove(id);
                    alternateConnections.Remove(id);
                    physicalConnections.Remove(id);
                    observedTargets.Remove(id);
                    if (details.Remove(id) && available) Show();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
            finally
            {
                if (waitingForFirstIdentities && !token.IsCancellationRequested) { waitingForFirstIdentities = false; Show(); }
            }
        }
    }

    internal static ConnectedPeripheral[] ResolveDevices(ConnectedPeripheral[] devices,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, (string Name, string Connection,
            string? Artwork, string? Category, string? OverviewProvider)>> details,
        IReadOnlyDictionary<string, HashSet<string>> alternateConnections,
        IReadOnlyDictionary<string, Dictionary<string, string>> physicalConnections)
    {
        return devices.Where(device => !alternateConnections.Any(provider => provider.Value.Contains(device.Id)
            && details.TryGetValue(provider.Key, out var targets) && targets.ContainsKey(device.Id))).Select(device =>
        {
            var matches = details.Select(provider =>
            {
                string id = physicalConnections.GetValueOrDefault(provider.Key)?.GetValueOrDefault(device.Id) ?? device.Id;
                return (Id: id, Provider: provider.Key, Details: provider.Value.GetValueOrDefault(id));
            }).Where(match => !string.IsNullOrWhiteSpace(match.Details.Name)).Take(2).ToArray();
            var match = matches.FirstOrDefault();
            return matches.Length == 1 ? device with
            {
                Id = match.Id,
                Name = match.Details.Name,
                Connection = string.IsNullOrWhiteSpace(match.Details.Connection) ? device.Connection : match.Details.Connection,
                Category = device.Category == "扬声器" ? device.Category : match.Details.Category ?? device.Category,
                Artwork = match.Details.Artwork,
                DeviceProvider = match.Provider,
                OverviewProvider = match.Details.OverviewProvider,
                IsPreciselyIdentified = match.Details.Category is not null,
                HasDevicePlugin = true
            } : device with { Artwork = null, DeviceProvider = null, OverviewProvider = null, IsPreciselyIdentified = false, HasDevicePlugin = matches.Length > 0 };
        }).DistinctBy(device => device.Id, StringComparer.Ordinal).ToArray();
    }

    public static async Task ObserveOverviewAsync(PluginLab lab, ConnectedPeripheral device,
        Action<DeviceOverviewRow[]> display, CancellationToken token)
    {
        var (store, plugins) = await lab.RegisterAsync(item => item.Id == device.OverviewProvider).WaitAsync(token);
        var plugin = plugins.FirstOrDefault(candidate => DeviceOverview.IsProvidedBy(candidate.Definition));
        if (plugin is null) return;
        await using var worker = await lab.LeaseWorkerAsync(store, plugin, token, pageHandoff: true);
        var session = worker.Session;
        if (!session.Targets.Any(target => target.Id == device.Id && target.Online && !target.Simulated)) return;
        var values = session.SelectedTargetId == device.Id && session.Values.Count != 0
            ? session.Values : (await session.ReadAsync(device.Id, token)).Values!;
        token.ThrowIfCancellationRequested();
        if (!values.TryGetValue(DeviceOverview.Parameters, out var rows)) return;
        display(PluginApi.Read<DeviceOverviewRow[]>(rows.GetRawText()));
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }

    public static string Glyph(ConnectedPeripheral device) => device.Category switch
    {
        "鼠标" => "\uE962",
        "键盘" => "\uE765",
        "扬声器" => "\uE7F5",
        "耳机" => "\uE7F6",
        "音频" => "\uE8D6",
        "手柄" => "\uE7FC",
        "摄像头" => "\uE722",
        "打印机" => "\uE749",
        "磁盘" => "\uEDA2",
        _ => "\uE772"
    };

    public static string ConnectionLabel(ConnectedPeripheral device)
    {
        string connection = device.Connection.Trim();
        if (device.Category is not ("鼠标" or "键盘")) return connection;
        string compact = string.Concat(connection.Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();
        return compact switch
        {
            "2.4" or "2.4G" or "2.4GHZ" or "2.4G无线" or "2.4GHZ无线" => "2.4G",
            "USB" or "有线" or "USB有线" or "有线USB" or "WIRED" => "USB",
            "蓝牙" or "BLUETOOTH" or "BT" or "BLE" => "蓝牙",
            _ => connection
        };
    }

    public static FrameworkElement ConnectionIndicator(ConnectedPeripheral device)
    {
        string connection = ConnectionLabel(device);
        if (connection != "蓝牙")
            return new TextBlock { Text = connection, VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["DashboardDetailStyle"] };
        var icon = new FontIcon { Glyph = "\uE702", FontSize = 14, FontFamily = new FontFamily("Segoe Fluent Icons"),
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(icon, connection);
        ToolTipService.SetToolTip(icon, connection);
        return icon;
    }

    public static StackPanel DeviceConnectionDetails(ConnectedPeripheral device)
    {
        var details = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        details.Children.Add(new TextBlock { Text = device.Category,
            Style = (Style)Application.Current.Resources["DashboardDetailStyle"] });
        details.Children.Add(ConnectionIndicator(device));
        return details;
    }

    private const int ThumbnailCacheLimit = 6;
    private static readonly Dictionary<(string Path, int Height, long Stamp), Task<BitmapImage>> ThumbnailImages = [];

    private static async Task<BitmapImage> ReadThumbnailAsync(string path, int height)
    {
        var key = (path, height, File.GetLastWriteTimeUtc(path).Ticks);
        if (!ThumbnailImages.TryGetValue(key, out var decode))
        {
            if (ThumbnailImages.Count >= ThumbnailCacheLimit)
                ThumbnailImages.Remove(ThumbnailImages.Keys.First());
            ThumbnailImages.Add(key, decode = DecodeThumbnailAsync(path, height));
        }
        try { return await decode; }
        catch
        {
            if (ReferenceEquals(ThumbnailImages.GetValueOrDefault(key), decode)) ThumbnailImages.Remove(key);
            throw;
        }
    }

    private static async Task<BitmapImage> DecodeThumbnailAsync(string path, int height)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var bitmap = new BitmapImage { DecodePixelHeight = height, DecodePixelType = DecodePixelType.Logical };
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    public static FrameworkElement DeviceThumbnail(ConnectedPeripheral device, double size)
    {
        var fallback = new FontIcon { Glyph = Glyph(device), FontSize = size * 0.72, FontFamily = new FontFamily("Segoe Fluent Icons") };
        var frame = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        frame.Children.Add(fallback);
        if (device.Artwork is not { } path) return frame;
        var image = new Image { Stretch = Stretch.Uniform };
        frame.Children.Add(image);
        image.Unloaded += (_, _) => image.Source = null;
        image.Loaded += async (_, _) =>
        {
            try
            {
                var bitmap = await ReadThumbnailAsync(path, (int)Math.Ceiling(size));
                if (!image.IsLoaded) return;
                image.Source = bitmap;
                fallback.Visibility = Visibility.Collapsed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { System.Diagnostics.Trace.WriteLine(error); }
        };
        return frame;
    }

    internal static Dictionary<string, string>? ReadPhysicalPresentation(string data, IEnumerable<string> online)
    {
        try
        {
            var file = new FileInfo(Path.Combine(data, "device-connections.json"));
            if (!file.Exists || file.Length > 64 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var values = PluginApi.Read<Dictionary<string, string[]>>(File.ReadAllText(file.FullName));
            var targets = online.ToHashSet(StringComparer.Ordinal);
            if (!targets.SetEquals(values.Keys)) return null;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (target, connections) in values)
            {
                if (connections is null || connections.Length > 16) return null;
                foreach (string id in connections)
                    if (id is not { Length: 64 } || !id.All(Uri.IsHexDigit) || id != target && targets.Contains(id)
                        || !result.TryAdd(id, target)) return null;
            }
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { System.Diagnostics.Trace.WriteLine(error); return null; }
    }
}
