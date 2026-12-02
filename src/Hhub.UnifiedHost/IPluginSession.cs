using System.Text.Json;
using Hhub.PluginContracts;

namespace Hhub.UnifiedHost;

public interface IPluginSession
{
    bool IsRunning { get; }
    PluginTarget[] Targets { get; }
    string? SelectedTargetId { get; }
    IReadOnlyDictionary<string, JsonElement> Values { get; }

    Task<RpcResponse> DiscoverAsync(CancellationToken token = default);
    Task<RpcResponse> ReadAsync(string? targetId = null, CancellationToken token = default);
    Task<RpcResponse> SetAsync(string capabilityId, JsonElement value, string? targetId = null);
    Task<RpcResponse> ApplyPresetAsync(PresetDocument preset, string? targetId = null);
}
