using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Hhub.PluginContracts;
using Hhub.UnifiedHost;

namespace Hhub.Desktop;

internal sealed class TrayPluginConnection(string name)
{
    internal sealed record Request(
        string Action, string? PluginId = null, string? PackageHash = null,
        bool OverviewOnly = false, bool KeepActive = false, bool PageHandoff = false, int? TimeoutMilliseconds = null,
        string? Target = null, string? Capability = null, JsonElement? Value = null, PresetDocument? Preset = null,
        string? Path = null, string? Version = null, bool PreventDowngrade = false, PluginActivation.Mode? Mode = null, bool? Enabled = null);

    internal sealed record Reply(
        RpcResponse? Result = null, string? Error = null, bool Fatal = false,
        PluginTarget[]? Targets = null, string? SelectedTargetId = null, Dictionary<string, JsonElement>? Snapshot = null,
        bool OverviewOnly = false);

    internal const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int MaximumBytes = PluginApi.MaxMessageCharacters * 4 + 4096;

    public async Task<Session> LeaseAsync(Request request, CancellationToken token)
    {
        var pipe = await ConnectAsync(token).ConfigureAwait(false);
        try
        {
            var reply = await ExchangeAsync(pipe, request, token).ConfigureAwait(false);
            return new Session(pipe, reply);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task SendAsync(Request request, CancellationToken token = default)
    {
        await using var pipe = await ConnectAsync(token).ConfigureAwait(false);
        var reply = await ExchangeAsync(pipe, request, token).ConfigureAwait(false);
        if (reply.Error is not null) throw new PluginRejectedException(reply.Error);
    }

    private async Task<NamedPipeClientStream> ConnectAsync(CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
        try
        {
            await pipe.ConnectAsync(3000, token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<Reply> ExchangeAsync(Stream pipe, Request request, CancellationToken token)
    {
        await WriteAsync(pipe, request, token).ConfigureAwait(false);
        return await ReadAsync<Reply>(pipe, token).ConfigureAwait(false) ?? throw new IOException("plugin.service-disconnected");
    }

    internal static async Task<T?> ReadAsync<T>(Stream pipe, CancellationToken token) where T : class
    {
        byte[] header = new byte[sizeof(int)];
        if (await pipe.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false) == 0) return null;
        await pipe.ReadExactlyAsync(header.AsMemory(1), token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaximumBytes) throw new InvalidDataException("plugin.service-frame-invalid");
        byte[] body = new byte[length];
        await pipe.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, PluginApi.Json) ?? throw new InvalidDataException("plugin.service-frame-invalid");
    }

    internal static async Task WriteAsync<T>(Stream pipe, T message, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, PluginApi.Json);
        if (body.Length > MaximumBytes) throw new InvalidDataException("plugin.service-frame-too-large");
        byte[] header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await pipe.WriteAsync(header, token).ConfigureAwait(false);
        await pipe.WriteAsync(body, token).ConfigureAwait(false);
    }

    internal sealed class Session : IPluginSession, IAsyncDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private int _closed;

        public bool IsRunning => Volatile.Read(ref _closed) == 0 && _pipe.IsConnected;
        public bool OverviewOnly { get; }
        public PluginTarget[] Targets { get; private set; }
        public string? SelectedTargetId { get; private set; }
        public IReadOnlyDictionary<string, JsonElement> Values { get; private set; }

        public Session(NamedPipeClientStream pipe, Reply reply)
        {
            if (reply.Error is not null) throw new PluginRejectedException(reply.Error);
            _pipe = pipe;
            OverviewOnly = reply.OverviewOnly;
            Targets = reply.Targets ?? [];
            SelectedTargetId = reply.SelectedTargetId;
            Values = reply.Snapshot ?? [];
        }

        public Task<RpcResponse> DiscoverAsync(CancellationToken token = default) =>
            CallAsync(new("discover"), token);

        public Task<RpcResponse> ReadAsync(string? targetId = null, CancellationToken token = default) =>
            CallAsync(new("read", Target: targetId ?? SelectedTargetId), token);

        public Task<RpcResponse> SetAsync(string capabilityId, JsonElement value, string? targetId = null) =>
            CallAsync(new("set", Target: targetId ?? SelectedTargetId, Capability: capabilityId, Value: value));

        public Task<RpcResponse> ApplyPresetAsync(PresetDocument preset, string? targetId = null) =>
            CallAsync(new("apply", Target: targetId ?? SelectedTargetId, Preset: preset));

        private async Task<RpcResponse> CallAsync(Request request, CancellationToken token = default)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!IsRunning) throw new IOException("plugin.session-ended");
                // Cancel before sending. Drain one response once sent to keep the lease framed.
                token.ThrowIfCancellationRequested();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                Reply reply;
                try { reply = await ExchangeAsync(_pipe, request, deadline.Token).ConfigureAwait(false); }
                catch
                {
                    await DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                if (reply.Fatal) await DisposeAsync().ConfigureAwait(false);
                if (reply.Error is not null) throw new PluginRejectedException(reply.Error);
                var result = reply.Result ?? throw new InvalidDataException("plugin.service-response-invalid");
                if (result.Targets is { } targets)
                {
                    Targets = targets;
                    if (SelectedTargetId is { } id && !targets.Any(target => target.Id == id && target.Online))
                    {
                        SelectedTargetId = null;
                        Values = new Dictionary<string, JsonElement>();
                    }
                }
                if (result.Values is { } values)
                {
                    SelectedTargetId = result.TargetId;
                    Values = values;
                }
                token.ThrowIfCancellationRequested();
                return result;
            }
            finally { _gate.Release(); }
        }

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _closed, 1) == 0 ? _pipe.DisposeAsync() : ValueTask.CompletedTask;
    }
}
