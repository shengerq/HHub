using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hhub.Core;
using Hhub.Desktop.Pages;
using Hhub.PluginContracts;
using Hhub.UnifiedHost;
using DeviceOverview = Hhub.PluginContracts.DeviceOverview;
using DeviceOverviewRow = Hhub.PluginContracts.DeviceOverviewRow;

namespace Hhub.Desktop;

internal sealed partial class PluginLab
{
    private sealed record AccessRequest(string Key, string Action, bool Monitor = false,
        string? PluginId = null, string? Target = null, string? Capability = null,
        JsonElement? Expected = null, JsonElement? Value = null);
    private sealed record AccessReply(object? Result = null, string? Error = null);
    private readonly CancellationTokenSource _hostAccessLifetime = new();
    private readonly object _hostAccessGate = new();
    private readonly string _hostAccessPipe = "Hhub.HostAccess.V1." + Guid.NewGuid().ToString("N");
    private readonly string _hostAccessKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private Task? _hostAccessServer;
    private (long Captured, string[] Inventory, DeviceIdentity[] Identities) _hostDeviceIdentities = (0, [], []);
    private sealed record DeviceIdentity(string Id,
        IReadOnlyDictionary<string, (string Name, string Connection, string? Artwork, string? Category, string? OverviewProvider)> Targets,
        Dictionary<string, string> PhysicalConnections, HashSet<string> Alternates);

    private string? GetHostAccess(PluginDefinition definition)
    {
        if (!definition.Permissions.Contains("host.remote.access.v1", StringComparer.Ordinal)) return null;
        lock (_hostAccessGate)
        {
            if (_hostAccessLifetime.IsCancellationRequested) return null;
            _hostAccessServer ??= Task.Run(() => RunHostAccessAsync(_hostAccessLifetime.Token));
        }
        return _hostAccessPipe + ":" + _hostAccessKey;
    }

    private async Task StopHostAccessAsync()
    {
        Task? server;
        lock (_hostAccessGate)
        {
            _hostAccessLifetime.Cancel();
            server = _hostAccessServer;
        }
        if (server is not null) await server.ConfigureAwait(false);
    }

    private async Task RunHostAccessAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(_hostAccessPipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, TrayPluginConnection.Options);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    using var opening = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    opening.CancelAfter(TimeSpan.FromSeconds(2));
                    var request = await TrayPluginConnection.ReadAsync<AccessRequest>(pipe, opening.Token).ConfigureAwait(false);
                    if (request?.Key?.Length != _hostAccessKey.Length || !CryptographicOperations.FixedTimeEquals(
                            Encoding.ASCII.GetBytes(request.Key), Encoding.ASCII.GetBytes(_hostAccessKey))) continue;
                    AccessReply reply;
                    try { reply = new(await DispatchAccessAsync(request, deadline.Token).ConfigureAwait(false)); }
                    catch (PluginRejectedException error) { reply = new(Error: error.Message); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Trace.WriteLine(error);
                        reply = new(Error: "host.operation-failed");
                    }
                    await TrayPluginConnection.WriteAsync(pipe, reply, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or JsonException or OperationCanceledException)
                { Trace.WriteLine(error); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task<object> DispatchAccessAsync(AccessRequest request, CancellationToken token)
    {
        if (request.Action == "state.read") return await ReadRemoteHomeAsync(request.Monitor, token).ConfigureAwait(false);
        if (request.Action == "scene.select" && request.Target is { Length: > 0 and <= 120 } sceneName)
            return await SelectRemoteSceneAsync(sceneName, token).ConfigureAwait(false);
        if (request.Action is not ("device.read" or "device.set" or "device.artwork") || request.PluginId is not { } id || !PluginApi.ValidId(id))
            throw new PluginRejectedException("host.request-invalid");

        var (store, plugin) = await ResolveWorkerAsync(id, token).ConfigureAwait(false);
        if (plugin?.Definition.Kind != "device" || !PluginActivation.Enabled(id))
            throw new PluginRejectedException("plugin.disabled");
        await using var worker = await LeaseWorkerAsync(store, plugin, token, pageHandoff: true,
            overviewOnly: request.Action == "device.artwork").ConfigureAwait(false);
        var session = (PluginSession)worker.Session;
        var targets = (await session.DiscoverAsync(token).ConfigureAwait(false)).Targets!
            .Where(target => target.Online && !target.Simulated).ToArray();
        if (request.Target is null)
        {
            if (request.Action != "device.read") throw new PluginRejectedException("host.request-invalid");
            return new { targets };
        }
        if (!targets.Any(target => target.Id == request.Target)) throw new PluginRejectedException("target.offline");
        var presentation = DevicePluginSettings.ReadOverview(plugin.Directory, store.DataDirectory(id));
        string? artwork = presentation.Artwork?.Invoke(request.Target);
        if (request.Action == "device.artwork")
        {
            if (artwork is null) return new { };
            var image = await File.ReadAllBytesAsync(artwork, token).ConfigureAwait(false);
            if (image.Length is < 8 or > 384 * 1024 || !image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                return new { };
            return new { png = Convert.ToBase64String(image) };
        }
        var settings = DevicePluginSettings.ReadRemoteRows(plugin.Directory, plugin.Definition);
        var setting = settings.FirstOrDefault(item => item.Id == request.Capability);
        var capability = plugin.Definition.Capabilities.FirstOrDefault(item => item.Id == request.Capability);
        if (request.Action == "device.set" && (request.Expected is null || request.Value is not { } input
            || setting is not { DeviceWritable: true } || capability is null || !capability.Value.Accepts(input)))
            throw new PluginRejectedException("capability.write-invalid");
        var result = await session.ReadAsync(request.Target, token).ConfigureAwait(false);
        var requested = setting is null ? settings.Where(item => item.DeviceWritable).ToArray() : [setting];
        // A worker may discover a device before its asynchronous settings read completes.
        foreach (int delay in new[] { 150, 250, 400, 650, 1000, 1500 })
        {
            if (requested.Length == 0 || requested.Any(item => result.Values!.TryGetValue(item.Id, out var value)
                && (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 0))) break;
            await Task.Delay(delay, token).ConfigureAwait(false);
            result = await session.ReadAsync(request.Target, token).ConfigureAwait(false);
        }
        if (request.Action == "device.set")
        {
            if (!setting!.CanWrite(result.Values!)) throw new PluginRejectedException("capability.write-invalid");
            var proposed = request.Value!.Value;
            var sample = setting.Wrapped && proposed is { ValueKind: JsonValueKind.Array } && proposed.GetArrayLength() == 1 ? proposed[0] : proposed;
            if (setting.Control == "choice" && (sample.ValueKind != JsonValueKind.Number || !sample.TryGetInt32(out int option)
                || !setting.CurrentOptions(result.Values!).Any(item => item.Value == option)))
                throw new PluginRejectedException("capability.write-invalid");
            if (setting.Control == "slider" && (sample.ValueKind != JsonValueKind.Number || !sample.TryGetDouble(out double number)
                || (number < setting.Minimum || number > setting.Maximum) && number != setting.Alternate?.Value))
                throw new PluginRejectedException("capability.write-invalid");
            if (!result.Values!.TryGetValue(capability!.Id, out var current)
                || !JsonElement.DeepEquals(current, request.Expected!.Value))
                throw new PluginRejectedException("transaction.revision-conflict");
            token.ThrowIfCancellationRequested();
            if (!PluginActivation.Enabled(id)) throw new PluginRejectedException("plugin.disabled");
            if (!JsonElement.DeepEquals(current, request.Value!.Value))
                result = await session.SetAtRevisionAsync(capability.Id, request.Value.Value, request.Target, result.Revision).ConfigureAwait(false);
        }
        var values = result.Values!;
        return new
        {
            targets,
            artwork = artwork is not null,
            message = values.GetValueOrDefault("device.status") is { ValueKind: JsonValueKind.String } status
                ? status.GetString() : null,
            overview = values.GetValueOrDefault(DeviceOverview.Parameters) is { ValueKind: JsonValueKind.Array } summary
                ? summary : JsonSerializer.SerializeToElement(Array.Empty<DeviceOverviewRow>(), PluginApi.Json),
            settings = settings.Where(item => values.ContainsKey(item.Id)).Select(item => new
            {
                item.Id, item.Name, item.Section, item.Control, item.Wrapped, item.Minimum, item.Maximum, item.Step, item.Alternate, item.Unit,
                writable = item.CanWrite(values), options = item.CurrentOptions(values), value = values[item.Id]
            }).ToArray()
        };
    }

    private async Task<object> ReadRemoteHomeAsync(bool monitor, CancellationToken token)
    {
        var catalog = new SceneCatalog();
        var scenes = await catalog.LoadAsync(token).ConfigureAwait(false);
        string? currentScene = catalog.ReadCurrent() ?? scenes.FirstOrDefault()?.Name;
        var (_, installed) = await DiscoverManifestsAsync().WaitAsync(token).ConfigureAwait(false);
        var plugins = installed.Select(plugin => new
        {
            plugin.Definition.Id, plugin.Definition.Name, plugin.Definition.Version, plugin.Definition.Kind,
            mode = PluginActivation.Effective(plugin.Definition.Id) is PluginActivation.Mode.Disabled or PluginActivation.Mode.Removed
                ? "disabled" : "on-demand",
            running = HasLivePageWorker(plugin)
        }).ToArray();

        var metrics = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        IReadOnlyList<DiskReading> disks = [];
        string? monitorMessage = null, devicesMessage = null;
        ConnectedPeripheral[] devices = [];
        if (monitor) await Task.WhenAll(ReadMonitorAsync(), ReadDevicesAsync()).ConfigureAwait(false);
        return new
        {
            currentScene, scenes = scenes.Select(scene => new { id = scene.Name, name = scene.Name }), canSelectScene = scenes.Count > 0,
            metrics, disks, devices = devices.Select(device =>
            {
                var power = TrayBattery.Read(device.Id, allowCached: false);
                return new
                {
                    device.Id, device.Name, device.Category, connection = Peripherals.ConnectionLabel(device), pluginId = device.DeviceProvider,
                    artwork = device.Artwork is not null, battery = power.Percent, charging = power.Charging
                };
            }),
            monitorMessage, devicesMessage, plugins,
            sceneConfigurations = scenes.Find(scene => scene.Name == currentScene)?.DeviceConfigurations?.Values
                .Select(binding => new { device = binding.DeviceName, preset = binding.Configuration.Name }).ToArray(),
        };

        async Task ReadMonitorAsync()
        {
            try
            {
                var values = await ReadHostServiceAsync(new(HomeMonitor.Service, HomeMonitor.MajorVersion), token).ConfigureAwait(false);
                foreach (var (key, value) in values)
                {
                    if (value.ValueKind == JsonValueKind.String) metrics[key] = value;
                    else if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1 && value[0].ValueKind == JsonValueKind.Number)
                        metrics[key] = value[0];
                }
                disks = MonitoringData.Disks(values);
                monitorMessage = MonitorStatus.Error(MonitorStatus.Authorization(values));
            }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            { Trace.WriteLine(error); monitorMessage = MonitorStatus.ReadError(error); }
        }

        async Task ReadDevicesAsync()
        {
            try
            {
                var values = await ReadHostServiceAsync(new(PeripheralDiscovery.Service, PeripheralDiscovery.MajorVersion), token).ConfigureAwait(false);
                var detected = values[PeripheralDiscovery.Connected].Deserialize<ConnectedPeripheral[]>(PluginApi.Json) ?? [];
                devices = await ResolveRemoteDevicesAsync(detected, installed, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            { Trace.WriteLine(error); devicesMessage = "无法读取外设"; devices = ManagedDevices.Apply([]); }
        }
    }

    private async Task<object> SelectRemoteSceneAsync(string name, CancellationToken token)
    {
        var catalog = new SceneCatalog();
        var scenes = await catalog.LoadAsync(token).ConfigureAwait(false);
        var scene = scenes.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal))
            ?? throw new PluginRejectedException("scene.not-found");
        string[] failures = scene.DeviceConfigurations is { Count: > 0 } bindings
            ? await new SceneDeviceConfigurations(this).ApplyAllAsync(bindings, token).ConfigureAwait(false) : [];
        token.ThrowIfCancellationRequested();
        catalog.SetRemoteSelection(scene.Name, failures.Length == 0);
        return new { currentScene = scene.Name, applied = failures.Length == 0, failures };
    }

    private async Task<ConnectedPeripheral[]> ResolveRemoteDevicesAsync(ConnectedPeripheral[] detected, InstalledPackage[] installed, CancellationToken token)
    {
        if (detected.Length == 0) return ManagedDevices.Apply([]);
        var enabled = installed.Where(plugin => plugin.Definition.Kind == "device" && PluginActivation.Enabled(plugin.Definition.Id)).ToArray();
        var inventory = detected.Select(device => device.Id)
            .Concat(enabled.Select(plugin => plugin.Definition.Id + ":" + plugin.PackageHash)).Order(StringComparer.Ordinal).ToArray();
        if (!_hostDeviceIdentities.Inventory.SequenceEqual(inventory) ||
            Stopwatch.GetElapsedTime(_hostDeviceIdentities.Captured) >= TimeSpan.FromSeconds(10))
        {
            var identities = await Task.WhenAll(enabled.Select(ReadIdentityAsync)).ConfigureAwait(false);
            _hostDeviceIdentities = (Stopwatch.GetTimestamp(), inventory, identities.OfType<DeviceIdentity>().ToArray());
        }
        var sources = _hostDeviceIdentities.Identities;
        return ManagedDevices.Apply(Peripherals.ResolveDevices(detected, sources.ToDictionary(item => item.Id, item => item.Targets),
            sources.ToDictionary(item => item.Id, item => item.Alternates), sources.ToDictionary(item => item.Id, item => item.PhysicalConnections)));

        async Task<DeviceIdentity?> ReadIdentityAsync(InstalledPackage candidate)
        {
            string id = candidate.Definition.Id;
            try
            {
                var (store, plugin) = await ResolveWorkerAsync(id, token).ConfigureAwait(false);
                if (plugin is null || plugin.PackageHash != candidate.PackageHash) return null;
                await using var worker = await LeaseWorkerAsync(store, plugin, token, overviewOnly: true).ConfigureAwait(false);
                var session = worker.Session;
                if (!worker.OverviewOnly) await session.DiscoverAsync(token).ConfigureAwait(false);
                string data = store.DataDirectory(id);
                var overview = DevicePluginSettings.ReadOverview(plugin.Directory, data);
                var targets = session.Targets.Where(target => target.Online && !target.Simulated)
                    .ToDictionary(target => target.Id, target => (target.Name, target.Connection, overview.Artwork?.Invoke(target.Id),
                        overview.Category, (string?)null), StringComparer.Ordinal);
                var saved = DevicePresentationCache.Load(id, plugin.PackageHash);
                var physical = Peripherals.ReadPhysicalPresentation(data, targets.Keys) ??
                    saved?.PhysicalConnections.Where(pair => targets.ContainsKey(pair.Value)).ToDictionary(StringComparer.Ordinal) ??
                    new Dictionary<string, string>(StringComparer.Ordinal);
                var alternates = saved?.Alternates.Where(targets.ContainsKey).ToHashSet(StringComparer.Ordinal) ?? [];
                return new(id, targets, physical, alternates);
            }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            { Trace.WriteLine(error); return null; }
        }
    }

    private async Task<Dictionary<string, JsonElement>> ReadHostServiceAsync(ServiceRequirement requirement, CancellationToken token)
    {
        var (store, sources, _) = await _catalog.Value.WaitAsync(token).ConfigureAwait(false);
        var service = ServiceCatalog.Resolve(requirement, sources.Where(source => PluginActivation.Enabled(source.Candidate.Definition.Id))
            .Select(source => source.Candidate)) ?? throw new InvalidDataException("service.required-provider-missing");
        var plugin = await sources.Single(item => item.Candidate.Definition.Id == service.ProviderId).PrepareWorkerAsync(token).ConfigureAwait(false);
        await using var worker = await LeaseWorkerAsync(store, plugin, token, pageHandoff: true).ConfigureAwait(false);
        var response = await worker.Session.ReadAsync(token: token).ConfigureAwait(false);
        return response.Values!.Where(pair => service.CapabilityIds.Contains(pair.Key)
            || pair.Key == HomeMonitor.AuthorizationStatus && requirement.Contract == HomeMonitor.Service)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }
}
