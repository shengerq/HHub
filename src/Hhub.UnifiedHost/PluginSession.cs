using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text;
using System.Text.Json;
using Hhub.PluginContracts;

namespace Hhub.UnifiedHost;

// Sequential per-session RPC; a timeout invalidates the session instead of replaying a write.
public sealed class PluginSession : IPluginSession, IAsyncDisposable
{
    [EventSource(Name = "Hhub-PluginStartup")]
    private sealed class StartupEvents : EventSource
    {
        public static readonly StartupEvents Log = new();

        [Event(1, Level = EventLevel.Informational)]
        public void Stage(string pluginId, bool overviewOnly, string stage, double elapsedMilliseconds, bool succeeded) =>
            WriteEvent(1, pluginId, overviewOnly, stage, elapsedMilliseconds, succeeded);
    }

    private readonly Process _process;
    private readonly InstalledPackage _plugin;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Task _stderr;
    private readonly CancellationTokenSource _observation = new();
    private Task? _watch;
    private readonly IDisposable? _lease;
    private readonly TimeSpan _operationTimeout;
    private readonly bool _overviewOnly;
    private bool _closed;
    private bool _disposed;
    private int _firstReadRecorded;
    public long Revision { get; private set; }
    public bool BackgroundActivity { get; private set; }
    public bool IsRunning => !Volatile.Read(ref _closed) && !_process.HasExited;
    public string? LastDiagnostic { get; private set; }
    public PluginTarget[] Targets { get; private set; } = [];
    private readonly ConcurrentDictionary<string, long> _revisions = new(StringComparer.Ordinal);
    private sealed record Snapshot(string? Target, IReadOnlyDictionary<string, JsonElement> Values);
    private volatile Snapshot _snapshot = new(null, new Dictionary<string, JsonElement>());
    public string? SelectedTargetId => _snapshot.Target;
    public IReadOnlyDictionary<string, JsonElement> Values => _snapshot.Values;

    public (string? Target, IReadOnlyDictionary<string, JsonElement> Values) CaptureSnapshot()
    {
        var current = _snapshot;
        return (current.Target, current.Values);
    }

    private PluginSession(Process process, InstalledPackage plugin, IDisposable? lease, TimeSpan? operationTimeout, bool overviewOnly)
    {
        _process = process; _plugin = plugin; _lease = lease;
        _overviewOnly = overviewOnly;
        _operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(5);
        _stderr = DrainErrorAsync();
    }

    public static async Task<PluginSession> StartAsync(PluginStore store, InstalledPackage plugin, string dotnetPath,
        TimeSpan? timeout = null, TimeSpan? operationTimeout = null, bool overviewOnly = false, Action<Process>? configureProcess = null, Func<Process, CancellationToken, Task>? observeProcess = null, CancellationToken cancellationToken = default, string? hostAccess = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lease = await AcquireLeaseAsync(store, plugin, cancellationToken).ConfigureAwait(false);
        try { return await StartCoreAsync(store, plugin, dotnetPath, timeout, lease, operationTimeout, overviewOnly, configureProcess, observeProcess, cancellationToken, hostAccess); }
        catch { lease.Dispose(); throw; }
    }

    public static void RecordStartupMilestone(string pluginId, bool overviewOnly, string stage, long started, bool succeeded = true)
    {
        var events = StartupEvents.Log;
        if (events.IsEnabled()) events.Stage(pluginId, overviewOnly, stage, Stopwatch.GetElapsedTime(started).TotalMilliseconds, succeeded);
    }

    private static async Task<IDisposable> AcquireLeaseAsync(PluginStore store, InstalledPackage plugin, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return store.AcquireSessionLease(plugin); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                    throw new PluginRejectedException("plugin.busy");
                await Task.Delay(75, token).ConfigureAwait(false);
            }
        }
    }

    internal static async Task ProbeCandidateAsync(PluginStore store, InstalledPackage plugin, string managedHostPath)
    {
        // InstallTransaction holds the exclusive mutation and plugin leases here.
        await using var session = await StartCoreAsync(store, plugin, managedHostPath, TimeSpan.FromSeconds(5), null);
        foreach (var target in session.Targets.Where(target => target.Online)) await session.ReadAsync(target.Id);
    }

    private static async Task<PluginSession> StartCoreAsync(PluginStore store, InstalledPackage plugin, string dotnetPath,
        TimeSpan? timeout, IDisposable? lease, TimeSpan? operationTimeout = null, bool overviewOnly = false, Action<Process>? configureProcess = null, Func<Process, CancellationToken, Task>? observeProcess = null, CancellationToken cancellationToken = default, string? hostAccess = null)
    {
        var events = StartupEvents.Log;
        string pluginId = plugin.Definition.Id;
        long stageStarted = Stopwatch.GetTimestamp();
        string stage = "verify";
        PluginSession? session = null;
        try
        {
            plugin = store.VerifyInstalled(plugin);
            RecordStage(true);
            stage = "process";
            cancellationToken.ThrowIfCancellationRequested();
            string entry = Path.Combine(plugin.Directory, plugin.Definition.EntryPoint.Replace('/', Path.DirectorySeparatorChar));
            bool managed = entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            string data = store.DataDirectory(plugin.Definition.Id); Directory.CreateDirectory(data);
            var info = new ProcessStartInfo(managed ? dotnetPath : entry)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = plugin.Directory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            if (managed) info.ArgumentList.Add(entry);
            foreach (string argument in plugin.Definition.Arguments) info.ArgumentList.Add(argument);
            info.ArgumentList.Add("--hhub-plugin-v1");
            info.Environment["HHUB_PLUGIN_DATA"] = data;
            info.Environment.Remove("HHUB_PLUGIN_HOST_ACCESS_V1");
            if (hostAccess is not null) info.Environment["HHUB_PLUGIN_HOST_ACCESS_V1"] = hostAccess;
            if (overviewOnly) info.Environment["HHUB_PLUGIN_OVERVIEW_ONLY"] = "1";
            else info.Environment.Remove("HHUB_PLUGIN_OVERVIEW_ONLY");
            var process = Process.Start(info) ?? throw new IOException("plugin.start-failed");
            session = new PluginSession(process, plugin, lease, operationTimeout, overviewOnly);
            configureProcess?.Invoke(process);
            if (observeProcess is not null) session._watch = observeProcess(process, session._observation.Token);
            RecordStage(true);
            stage = "hello";
            await session.CallAsync("hello", timeout: timeout, cancellationToken: cancellationToken, cancelInFlight: true).ConfigureAwait(false);
            RecordStage(true);
            stage = "discover";
            await session.CallAsync("discover", timeout: timeout, cancellationToken: cancellationToken, cancelInFlight: true).ConfigureAwait(false);
            RecordStage(true);
            return session;
        }
        catch
        {
            RecordStage(false);
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        void RecordStage(bool succeeded)
        {
            long now = Stopwatch.GetTimestamp();
            if (events.IsEnabled())
                events.Stage(pluginId, overviewOnly, stage, Stopwatch.GetElapsedTime(stageStarted, now).TotalMilliseconds, succeeded);
            stageStarted = now;
        }
    }

    public Task<RpcResponse> DiscoverAsync(CancellationToken token = default) => CallAsync("discover", cancellationToken: token);
    private string SelectTarget(string? targetId)
    {
        string? id = targetId ?? SelectedTargetId;
        var online = Targets.Where(target => target.Online).ToArray();
        if (id is null) id = online.Length == 1 ? online[0].Id : throw new InvalidDataException("target.selection-required");
        if (!online.Any(target => target.Id == id)) throw new InvalidDataException("target.not-available");
        return id;
    }
    public Task<RpcResponse> ReadAsync(string? targetId = null, CancellationToken token = default) =>
        ReadCoreAsync(SelectTarget(targetId), token);

    private async Task<RpcResponse> ReadCoreAsync(string target, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        var result = await CallAsync("read", targetId: target, cancellationToken: token).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _firstReadRecorded, 1) == 0)
            RecordStartupMilestone(_plugin.Definition.Id, _overviewOnly, "first-read", started);
        return result;
    }
    public Task<RpcResponse> SetAsync(string capabilityId, JsonElement value, string? targetId = null) =>
        SetAtRevisionAsync(capabilityId, value, targetId, null);

    public Task<RpcResponse> SetAtRevisionAsync(string capabilityId, JsonElement value, string? targetId, long? requiredRevision)
    {
        var capability = _plugin.Definition.Capabilities.SingleOrDefault(item => item.Id == capabilityId);
        if (capability is null || !capability.Writable || !capability.Value.Accepts(value))
            throw new InvalidDataException("capability.write-invalid");
        string target = SelectTarget(targetId);
        if (!_revisions.ContainsKey(target)) throw new InvalidDataException("transaction.state-unknown");
        return CallAsync("set", capabilityId, value, targetId: target, requiredRevision: requiredRevision);
    }

    public Task<RpcResponse> ApplyPresetAsync(PresetDocument preset, string? targetId = null)
    {
        string target = SelectTarget(targetId);
        if (preset.SchemaVersion != 1 || preset.PluginId != _plugin.Definition.Id || preset.TargetId != target)
            throw new InvalidDataException("preset.identity-mismatch");
        if (preset.Values.Count is 0 or > 128 || preset.Values.Any(pair =>
            _plugin.Definition.Capabilities.SingleOrDefault(item => item.Id == pair.Key) is not { } capability
            || !capability.Writable || capability.Persistence == "session" || !capability.Value.Accepts(pair.Value)))
            throw new InvalidDataException("preset.values-invalid");
        if (!_revisions.ContainsKey(target)) throw new InvalidDataException("transaction.state-unknown");
        var changes = preset.Values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
        return CallAsync("apply", targetId: target, changes: changes);
    }

    private async Task<RpcResponse> CallAsync(string type, string? capabilityId = null, JsonElement? value = null,
        TimeSpan? timeout = null, string? targetId = null,
        Dictionary<string, JsonElement>? changes = null, CancellationToken cancellationToken = default, bool cancelInFlight = false,
        long? requiredRevision = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsRunning) throw new IOException("plugin.session-ended");
            long? expectedRevision = null;
            if (type is "set" or "apply")
            {
                if (!_revisions.TryGetValue(targetId!, out long revision)) throw new PluginRejectedException("transaction.state-unknown");
                if (requiredRevision is { } required && required != revision) throw new PluginRejectedException("transaction.revision-conflict");
                expectedRevision = revision;
            }
            // Cancel queued calls with their consumer. Once sent, drain the frame under a
            // transport deadline so closing one page cannot kill a worker leased by another.
            using var deadline = cancelInFlight ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : new CancellationTokenSource();
            deadline.CancelAfter(timeout ?? _operationTimeout);
            string id = Guid.NewGuid().ToString("N");
            var request = new RpcRequest(type, id, PluginApi.Protocol, _plugin.Definition.Id, capabilityId, value, expectedRevision, targetId, changes);
            string message = JsonSerializer.Serialize(request, PluginApi.Json);
            if (message.Length > PluginApi.MaxMessageCharacters) throw new InvalidDataException("plugin.request-too-large");
            await _process.StandardInput.WriteLineAsync(message.AsMemory(), deadline.Token).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(deadline.Token).ConfigureAwait(false);
            string line = await ReadResponseAsync(deadline.Token).ConfigureAwait(false);
            var response = PluginApi.Read<RpcResponse>(line);
            if (response.Type != "result" || response.RequestId != id || response.Protocol != PluginApi.Protocol
                || response.PluginId != _plugin.Definition.Id || response.TargetId != targetId
                || type is "read" or "set" or "apply" && response.Revision < _revisions.GetValueOrDefault(targetId!))
                throw new InvalidDataException("plugin.response-invalid");
            if (!response.Success)
            {
                if (targetId is not null && response.ErrorCode == "transaction.state-unknown") _revisions.TryRemove(targetId, out _);
                throw new PluginRejectedException(response.ErrorCode ?? "plugin.rejected");
            }
            if (type == "discover")
            {
                var targets = response.Targets ?? throw new InvalidDataException("target.discovery-missing");
                if (targets.Length > 128 || targets.Any(target => target is null || string.IsNullOrWhiteSpace(target.Id)
                    || target.Id.Length > 256 || target.Kind != _plugin.Definition.Kind || string.IsNullOrWhiteSpace(target.Name))
                    || targets.Select(target => target.Id).Distinct(StringComparer.Ordinal).Count() != targets.Length)
                    throw new InvalidDataException("target.discovery-invalid");
                Targets = targets;
                foreach (string target in _revisions.Keys.Where(target => !targets.Any(item => item.Id == target && item.Online)).ToArray()) _revisions.TryRemove(target, out _);
                if (SelectedTargetId is { } selected && !_revisions.ContainsKey(selected))
                { _snapshot = new(null, new Dictionary<string, JsonElement>()); Revision = 0; }
            }
            if (type is "read" or "set" or "apply")
            {
                var values = response.Values ?? throw new InvalidDataException("plugin.state-missing");
                if (values.Count != _plugin.Definition.Capabilities.Length || _plugin.Definition.Capabilities.Any(item =>
                    !values.TryGetValue(item.Id, out var actual) || !item.Value.Accepts(actual)))
                    throw new InvalidDataException("plugin.state-invalid");
                if (type == "set" && (!JsonElement.DeepEquals(values[capabilityId!], value!.Value) || response.Revision <= _revisions.GetValueOrDefault(targetId!)))
                    throw new InvalidDataException("plugin.write-unconfirmed");
                if (type == "apply" && (changes!.Any(pair => !JsonElement.DeepEquals(values[pair.Key], pair.Value))
                    || response.Revision <= _revisions.GetValueOrDefault(targetId!)))
                    throw new InvalidDataException("plugin.write-unconfirmed");
                _revisions[targetId!] = response.Revision; Revision = response.Revision; _snapshot = new(targetId, values);
            }
            BackgroundActivity = response.BackgroundActivity;
            return response;
        }
        catch (PluginRejectedException) { throw; }
        catch
        {
            _closed = true; await KillAndWaitAsync().ConfigureAwait(false); throw;
        }
        finally { _gate.Release(); }
    }

    private readonly char[] _stdoutBuffer = new char[4096];
    private int _stdoutOffset, _stdoutLength;

    private async Task<string> ReadResponseAsync(CancellationToken token)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (_stdoutOffset == _stdoutLength)
            {
                _stdoutLength = await _process.StandardOutput.ReadAsync(_stdoutBuffer.AsMemory(), token).ConfigureAwait(false);
                _stdoutOffset = 0;
                if (_stdoutLength == 0) throw new IOException("plugin.output-closed");
            }
            int end = Array.IndexOf(_stdoutBuffer, '\n', _stdoutOffset, _stdoutLength - _stdoutOffset);
            int length = (end >= 0 ? end : _stdoutLength) - _stdoutOffset;
            if (length > PluginApi.MaxMessageCharacters - line.Length)
                throw new InvalidDataException("plugin.message-too-large");
            line.Append(_stdoutBuffer, _stdoutOffset, length);
            _stdoutOffset += length;
            if (end >= 0)
            {
                _stdoutOffset++;
                return line.ToString().TrimEnd('\r');
            }
        }
    }

    public static async Task<string> ReadBoundedLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = new StringBuilder(); char[] character = new char[1];
        while (await reader.ReadAsync(character, cancellationToken).ConfigureAwait(false) != 0)
        {
            if (character[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length >= PluginApi.MaxMessageCharacters) throw new InvalidDataException("plugin.message-too-large");
            line.Append(character[0]);
        }
        throw new IOException("plugin.output-closed");
    }

    private async Task DrainErrorAsync()
    {
        try
        {
            if (_disposed) return;
            char[] buffer = new char[4096]; int count;
            while ((count = await _process.StandardError.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                LastDiagnostic = new string(buffer, 0, count);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task KillAndWaitAsync()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            if (!_closed)
            {
                _closed = true;
                if (!_process.HasExited)
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        var request = new RpcRequest("shutdown", Guid.NewGuid().ToString("N"), PluginApi.Protocol, _plugin.Definition.Id);
                        await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, PluginApi.Json).AsMemory(), deadline.Token);
                        await _process.StandardInput.FlushAsync(deadline.Token);
                        await _process.WaitForExitAsync(deadline.Token);
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException) { }
                }
                await KillAndWaitAsync();
            }
            _observation.Cancel();
            if (_watch is not null)
            {
                // An antivirus provider may still be scanning, independent of the process handle.
                try { await _watch.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
            _observation.Dispose();
            await _stderr.ConfigureAwait(false);
            _process.Dispose(); _lease?.Dispose(); _disposed = true;
        }
        finally { _gate.Release(); }
    }

}

public sealed class PluginRejectedException(string code) : IOException(code);
