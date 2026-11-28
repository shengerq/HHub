using System.Collections.Concurrent;
using System.Diagnostics;
using Hhub.UnifiedHost;

namespace Hhub.Desktop;

internal sealed partial class PluginLab
{
    private readonly ConcurrentDictionary<string, WorkerSlot> _slots = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _backgroundStarts = new(2, 2);
    private int _stopping;
    private static readonly TimeSpan PageHandoff = TimeSpan.FromSeconds(3);

    internal sealed class WorkerSlot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Worker? Current;
        public long RetryAfter;
    }

    internal sealed class Worker(PluginSession session, string hash, bool overviewOnly)
    {
        public readonly PluginSession Session = session;
        public readonly string Hash = hash;
        public readonly bool OverviewOnly = overviewOnly;
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Users;
        public bool KeepActive;
        public bool AllowPageHandoff;
        public long IdleSince;
    }

    internal sealed class WorkerLease(PluginLab owner, string id, WorkerSlot slot, Worker worker) : IAsyncDisposable
    {
        private int _released;
        public PluginSession Session => worker.Session;
        public bool OverviewOnly => worker.OverviewOnly;

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 0
            ? owner.ReleaseWorkerAsync(id, slot, worker) : ValueTask.CompletedTask;
    }

    public bool HasBackgroundActivity => _slots.Values.Any(slot =>
        Volatile.Read(ref slot.Current) is { OverviewOnly: false } worker &&
        worker.Session.IsRunning && worker.Session.BackgroundActivity);

    public bool HasLivePageWorker(InstalledPackage plugin) =>
        _slots.TryGetValue(plugin.Definition.Id, out var slot) &&
        Volatile.Read(ref slot.Current) is { OverviewOnly: false } worker &&
        worker.Hash == plugin.PackageHash && worker.Session.IsRunning &&
        (worker.IdleSince == 0 || ShouldKeep(plugin.Definition.Id, worker));

    public async Task<WorkerLease> LeaseWorkerAsync(PluginStore store, InstalledPackage plugin, CancellationToken token,
        TimeSpan? operationTimeout = null, bool overviewOnly = false, bool keepActive = false, bool background = false, bool pageHandoff = false)
    {
        string id = plugin.Definition.Id;
        var slot = _slots.GetOrAdd(id, static _ => new());
        while (true)
        {
            Task wait;
            await slot.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _stopping) != 0 || !PluginActivation.Enabled(id))
                    throw new PluginRejectedException("plugin.disabled");
                if (background && PluginActivation.Read(id) != PluginActivation.Mode.LongRunning)
                    throw new PluginRejectedException("plugin.not-long-running");
                var worker = slot.Current;
                if (worker is { } existing && existing.Session.IsRunning && existing.Hash == plugin.PackageHash &&
                    (overviewOnly || !existing.OverviewOnly) && (existing.IdleSince == 0 || ShouldKeep(id, existing)))
                {
                    existing.Users++;
                    existing.KeepActive |= keepActive;
                    existing.AllowPageHandoff |= pageHandoff;
                    existing.IdleSince = 0;
                    return new(this, id, slot, existing);
                }
                if (worker is { Users: > 0 } active)
                {
                    wait = active.Released.Task;
                }
                else
                {
                    if (background && Stopwatch.GetTimestamp() < slot.RetryAfter)
                        throw new PluginRejectedException("plugin.retry-deferred");
                    await StopWorkerAsync(slot).ConfigureAwait(false);
                    if (background && !_backgroundStarts.Wait(0)) throw new PluginRejectedException("plugin.start-deferred");
                    try
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                        deadline.CancelAfter(overviewOnly ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(12));
                        var session = await Task.Run(() =>
                        {
                            if (PluginProtection.IsBlocked(plugin)) throw new PluginRejectedException("plugin.antivirus-blocked");
                            return PluginSession.StartAsync(store, plugin, ManagedHostPath,
                                operationTimeout: operationTimeout ?? (overviewOnly ? TimeSpan.FromSeconds(3) : plugin.Definition.Kind == "device"
                                    ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(5)),
                                overviewOnly: overviewOnly,
                                configureProcess: process => ConfigureProcess(id, process),
                                observeProcess: (process, cancellation) => PluginProtection.WatchAsync(process, plugin, cancellation),
                                cancellationToken: deadline.Token);
                        }, deadline.Token).ConfigureAwait(false);
                        worker = new(session, plugin.PackageHash, overviewOnly) { Users = 1, KeepActive = keepActive, AllowPageHandoff = pageHandoff };
                        Volatile.Write(ref slot.Current, worker);
                        slot.RetryAfter = 0;
                        return new(this, id, slot, worker);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        DelayBackgroundRetry(slot);
                        throw new TimeoutException("插件启动超时");
                    }
                    catch (Exception error) when (!token.IsCancellationRequested)
                    {
                        DelayBackgroundRetry(slot);
                        if (error is InvalidDataException or TimeoutException or System.ComponentModel.Win32Exception ||
                            error is IOException { Message: "plugin.output-closed" or "plugin.start-failed" })
                            _ = PluginProtection.ReportAsync(plugin, "插件启动或协议握手异常");
                        throw;
                    }
                    finally { if (background) _backgroundStarts.Release(); }
                }
            }
            finally { slot.Gate.Release(); }
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private static void DelayBackgroundRetry(WorkerSlot slot) =>
        slot.RetryAfter = Stopwatch.GetTimestamp() + 15 * Stopwatch.Frequency;

    private async ValueTask ReleaseWorkerAsync(string id, WorkerSlot slot, Worker worker)
    {
        await slot.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (--worker.Users != 0) return;
            worker.IdleSince = Stopwatch.GetTimestamp();
            if (ReferenceEquals(slot.Current, worker) && !ShouldKeep(id, worker))
                await StopWorkerAsync(slot).ConfigureAwait(false);
        }
        finally { slot.Gate.Release(); }
    }

    private bool ShouldKeep(string id, Worker worker) =>
        Volatile.Read(ref _stopping) == 0 && !worker.OverviewOnly && worker.Session.IsRunning && PluginActivation.Enabled(id) &&
        (PluginActivation.Read(id) == PluginActivation.Mode.LongRunning || worker.KeepActive && worker.Session.BackgroundActivity
            || worker.AllowPageHandoff && worker.Session.Values.Count != 0 && worker.IdleSince != 0
                && Stopwatch.GetElapsedTime(worker.IdleSince) < PageHandoff);

    private static async Task StopWorkerAsync(WorkerSlot slot)
    {
        var worker = slot.Current;
        if (worker is null) return;
        Volatile.Write(ref slot.Current, null);
        try { await worker.Session.DisposeAsync().ConfigureAwait(false); }
        finally { worker.Released.TrySetResult(); }
    }

    private async Task ChangeWorkerAsync(string id, Func<Task> change)
    {
        var slot = _slots.GetOrAdd(id, static _ => new());
        await slot.Gate.WaitAsync();
        try
        {
            await StopWorkerAsync(slot);
            await change();
        }
        finally { slot.Gate.Release(); }
    }

    private async Task ReleaseIdleWorkerAsync(string id)
    {
        if (!_slots.TryGetValue(id, out var slot)) return;
        await slot.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (slot.Current is { Users: 0 } worker && !ShouldKeep(id, worker))
                await StopWorkerAsync(slot).ConfigureAwait(false);
        }
        finally { slot.Gate.Release(); }
    }

    public async Task StopWorkersAsync()
    {
        Interlocked.Exchange(ref _stopping, 1);
        await Task.WhenAll(_slots.Keys.Select(id => ChangeWorkerAsync(id, () => Task.CompletedTask)));
    }

    public async Task MaintainLongRunningAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            do
            {
                var (store, sources, _) = await _catalog.Value.WaitAsync(token).ConfigureAwait(false);
                await Task.WhenAll(sources.Select(async source =>
                {
                    string id = source.Candidate.Definition.Id;
                    try
                    {
                        if (PluginActivation.Read(id) != PluginActivation.Mode.LongRunning)
                        {
                            await ReleaseIdleWorkerAsync(id).ConfigureAwait(false);
                            return;
                        }

                        var plugin = await source.Registration.Value.WaitAsync(token).ConfigureAwait(false);
                        await using var lease = await LeaseWorkerAsync(store, plugin, token, background: true).ConfigureAwait(false);
                    }
                    catch (PluginRejectedException) { }
                    catch (Exception error) when (error is not OperationCanceledException) { Trace.WriteLine(error); }
                })).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Trace.WriteLine(error); }
    }
}
