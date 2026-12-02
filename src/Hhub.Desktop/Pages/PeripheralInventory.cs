using Hhub.PluginContracts;

namespace Hhub.Desktop.Pages;

internal sealed class PeripheralInventory(PluginLab? lab) : IDisposable
{
    internal sealed record Snapshot(ConnectedPeripheral[] Devices, string? Message, bool Available,
        IReadOnlyDictionary<string, Peripherals.BatteryReading> Battery);

    private CancellationTokenSource? _observation;
    private readonly Dictionary<string, Func<string, string?>> _artwork = new(StringComparer.Ordinal);
    private bool _idleStopPending;
    private bool _disposed;
    private Snapshot? _current;
    public event Action<Snapshot>? Changed;

#if DEBUG
    internal static bool IsLayoutPreviewEnabled { get; } =
        Environment.GetCommandLineArgs().Contains("--preview-devices", StringComparer.Ordinal);
#endif

    public void SubscribeForDeviceLayout(Action<Snapshot> display)
    {
#if DEBUG
        if (IsLayoutPreviewEnabled)
        {
            display(new(
                [
                    new("preview:mouse", "雷柏 VT3S MAX（模拟）", "鼠标", "2.4G"),
                    new("preview:keyboard", "ROG 魔导士 Ace HFX（模拟）", "键盘", "USB"),
                    new("preview:headset", "无线耳机（模拟）", "耳机", "蓝牙"),
                    new("preview:controller", "Xbox 无线手柄（模拟）", "手柄", "蓝牙"),
                    new("preview:speaker", "桌面扬声器（模拟）", "扬声器", "USB")
                ],
                null, true, new Dictionary<string, Peripherals.BatteryReading>
                {
                    ["preview:mouse"] = new(76, false),
                    ["preview:headset"] = new(94, true),
                    ["preview:controller"] = new(48, false)
                }));
            return;
        }
#endif
        Subscribe(display);
    }

    public void Subscribe(Action<Snapshot> display)
    {
        if (_disposed) return;
        Changed += display;
        if (_current is { } snapshot) display(snapshot);
        if (_observation is { IsCancellationRequested: false }) return;
        _observation = new CancellationTokenSource();
        _ = ObserveAsync(_observation);
    }

    public void Unsubscribe(Action<Snapshot> display)
    {
        Changed -= display;
        if (_disposed || Changed is not null || _idleStopPending || _observation is null) return;
        _idleStopPending = true;
        _ = StopIfIdleAsync();
    }

    private async Task StopIfIdleAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        _idleStopPending = false;
        if (_disposed || Changed is not null) return;
        _observation?.Cancel();
        _current = null;
    }

    public void RefreshArtwork(string pluginId, string directory, string dataDirectory)
    {
        try
        {
            if (DevicePluginSettings.ReadOverview(directory, dataDirectory).Artwork is not { } resolve) return;
            _artwork[pluginId] = resolve;
            if (_current is { } snapshot) Publish(snapshot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { System.Diagnostics.Trace.WriteLine(error); }
    }

    private void Publish(Snapshot snapshot)
    {
        if (_artwork.Count > 0)
            snapshot = snapshot with { Devices = snapshot.Devices.Select(device =>
                device.DeviceProvider is { } provider && _artwork.TryGetValue(provider, out var resolve)
                    ? device with { Artwork = resolve(device.Id) } : device).ToArray() };
        _current = snapshot;
        Changed?.Invoke(snapshot);
    }

    private async Task ObserveAsync(CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        IReadOnlyDictionary<string, Peripherals.BatteryReading> battery = new Dictionary<string, Peripherals.BatteryReading>();
        try
        {
            await Peripherals.ObserveAsync(lab, (devices, message, available) =>
            {
                if (token.IsCancellationRequested) return;
                Publish(new(devices, message, available, battery));
            }, token, includeArtwork: true, showBattery: values => battery = values);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
            if (token.IsCancellationRequested) return;
            _current ??= new([], "无法读取外设", false, battery);
            Changed?.Invoke(_current);
        }
        finally
        {
            if (ReferenceEquals(_observation, lifetime)) _observation = null;
            lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Changed = null;
        _observation?.Cancel();
        _current = null;
        _artwork.Clear();
    }
}
