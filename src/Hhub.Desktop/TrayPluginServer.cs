using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Hhub.PluginContracts;
using Hhub.UnifiedHost;
using static Hhub.Desktop.TrayPluginConnection;

namespace Hhub.Desktop;

internal sealed class TrayPluginServer
{
    private int _clients;
    private long _lastClient;
    public bool HasRecentClients => Volatile.Read(ref _clients) != 0
        || Stopwatch.GetElapsedTime(Volatile.Read(ref _lastClient)) < TimeSpan.FromSeconds(2);

    public async Task RunAsync(PluginLab lab, string name, CancellationToken token)
    {
        var clients = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                clients.RemoveAll(client => client.IsCompleted);
                if (clients.Count >= 24)
                {
                    await Task.WhenAny(clients).WaitAsync(token).ConfigureAwait(false);
                    continue;
                }

                var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, Options);
                try { await pipe.WaitForConnectionAsync(token).ConfigureAwait(false); }
                catch { await pipe.DisposeAsync().ConfigureAwait(false); throw; }
                clients.Add(ServeConnectionAsync(lab, pipe, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { await Task.WhenAll(clients).ConfigureAwait(false); }
    }

    private async Task ServeConnectionAsync(PluginLab lab, NamedPipeServerStream pipe, CancellationToken token)
    {
        Interlocked.Increment(ref _clients);
        await using var connection = pipe;
        try
        {
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
            opening.CancelAfter(TimeSpan.FromSeconds(5));
            var request = await ReadAsync<Request>(pipe, opening.Token).ConfigureAwait(false);
            if (request is null) return;
            if (request.Action == "lease")
            {
                await ServeLeaseAsync(lab, pipe, request, token).ConfigureAwait(false);
                return;
            }
            await RunControlAsync(lab, request, token).ConfigureAwait(false);
            await WriteAsync(pipe, new Reply(), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            try { await WriteAsync(pipe, ErrorReply(error), token).ConfigureAwait(false); }
            catch (Exception replyError) when (replyError is IOException or InvalidOperationException or OperationCanceledException)
            { Trace.WriteLine(replyError); }
        }
        finally
        {
            Volatile.Write(ref _lastClient, Stopwatch.GetTimestamp());
            Interlocked.Decrement(ref _clients);
        }
    }

    private static async Task RunControlAsync(PluginLab lab, Request request, CancellationToken token)
    {
        switch (request.Action)
        {
            case "detach":
                await lab.ReleasePageHandoffsAsync().ConfigureAwait(false);
                break;
            case "efficiency" when request.Enabled is { } enabled:
                lab.SetEfficiencyMode(enabled);
                break;
            case "install" when request.Path is { } path && Path.IsPathFullyQualified(path)
                && request.Version is { } version && request.PackageHash is { Length: 64 } hash:
                await lab.InstallPackageAsync(path, RequirePluginId(request), version, hash, request.PreventDowngrade,
                    token, trayOwner: true).ConfigureAwait(false);
                break;
            case "activate" when request.Mode is { } mode && Enum.IsDefined(mode):
                await lab.SetActivationAsync(RequirePluginId(request), mode, trayOwner: true).ConfigureAwait(false);
                break;
            default:
                throw new InvalidDataException("plugin.service-request-invalid");
        }
    }

    private static async Task ServeLeaseAsync(PluginLab lab, Stream pipe, Request request, CancellationToken token)
    {
        string id = RequirePluginId(request);
        var (store, candidate) = await lab.ResolveWorkerAsync(id, token).ConfigureAwait(false);
        if (candidate is null) throw new PluginRejectedException("plugin.disabled");
        if (!string.Equals(candidate.PackageHash, request.PackageHash, StringComparison.Ordinal))
            throw new PluginRejectedException("plugin.version-changed");

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var incoming = ReadAsync<Request>(pipe, lifetime.Token);
        PluginLab.WorkerLease? lease = null;
        try
        {
            var pending = AcquireAsync();
            if (await Task.WhenAny(incoming, pending).ConfigureAwait(false) == incoming)
            {
                await lifetime.CancelAsync().ConfigureAwait(false);
                lease = await pending.ConfigureAwait(false);
                return;
            }
            lease = await pending.ConfigureAwait(false);
            var session = lease.Session;
            var (selected, snapshot) = ((PluginSession)session).CaptureSnapshot();
            await WriteAsync(pipe, new Reply(Targets: session.Targets, SelectedTargetId: selected,
                Snapshot: snapshot.Count > 0 ? new(snapshot, StringComparer.Ordinal) : null, OverviewOnly: lease.OverviewOnly),
                token).ConfigureAwait(false);

            while (await incoming.ConfigureAwait(false) is { } call)
            {
                incoming = ReadAsync<Request>(pipe, lifetime.Token);
                Reply reply;
                try
                {
                    var target = call.Target ?? selected;
                    var result = call.Action switch
                    {
                        "discover" => await session.DiscoverAsync(token).ConfigureAwait(false),
                        "read" when target is not null || session.Targets.Count(item => item.Online) == 1 =>
                            await session.ReadAsync(target ?? session.Targets.First(item => item.Online).Id, token).ConfigureAwait(false),
                        "read" => throw new PluginRejectedException("target.selection-required"),
                        "set" when !request.OverviewOnly && call.Capability is { } capability && call.Value is { } value && target is not null =>
                            await session.SetAsync(capability, value, target).ConfigureAwait(false),
                        "apply" when !request.OverviewOnly && call.Preset is { } preset && target is not null =>
                            await session.ApplyPresetAsync(preset, target).ConfigureAwait(false),
                        _ => throw new InvalidDataException("plugin.service-request-invalid")
                    };
                    if (result.Values is not null) selected = result.TargetId;
                    else if (result.Targets is { } targets && !targets.Any(item => item.Id == selected && item.Online)) selected = null;
                    reply = new(Result: result);
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    bool fatal = !session.IsRunning;
                    reply = fatal && call.Action is "set" or "apply"
                        ? new(Error: "transaction.state-unknown", Fatal: true) : ErrorReply(error, fatal);
                }
                await WriteAsync(pipe, reply, token).ConfigureAwait(false);
                if (reply.Fatal) break;
            }
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            try { await incoming.ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or IOException or JsonException)
            { Trace.WriteLine(error); }
            finally { if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false); }
        }

        Task<PluginLab.WorkerLease> AcquireAsync() => lab.LeaseWorkerAsync(store, candidate, lifetime.Token,
            request.TimeoutMilliseconds is > 0 and <= 20000 ? TimeSpan.FromMilliseconds(request.TimeoutMilliseconds.Value) : null,
            overviewOnly: request.OverviewOnly, keepActive: request.KeepActive, pageHandoff: request.PageHandoff);
    }

    private static string RequirePluginId(Request request) =>
        request.PluginId is { } id && PluginApi.ValidId(id)
            ? id : throw new InvalidDataException("plugin.service-request-invalid");

    private static Reply ErrorReply(Exception error, bool fatal = false) =>
        new(Error: error is OperationCanceledException ? "plugin.operation-timeout" : error.Message, Fatal: fatal);
}
