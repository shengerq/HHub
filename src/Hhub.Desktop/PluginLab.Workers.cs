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
        public int ForegroundWaiters;
        public int Failures;
    }

    internal sealed class Worker(PluginSession session, string hash, bool overviewOnly)
    {
        public readonly PluginSession Session = session;
        public readonly string Hash = hash;
        public readonly bool OverviewOnly = overviewOnly;
        public TaskCompletionSource LeaseEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Users;
        public bool KeepActive;
        public bool AllowPageHandoff;
        public long IdleSince;
        public readonly long StartedAt = Stopwatch.GetTimestamp();
        public bool FailureRecorded;
    }

    internal sealed class WorkerLease(IPluginSession session, bool overviewOnly, Func<ValueTask> release) : IAsyncDisposable
    {
        private int _released;
        public IPluginSession Session => session;
        public bool OverviewOnly => overviewOnly;

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 0
            ? release() : ValueTask.CompletedTask;
    }

    public TrayPluginConnection? TrayConnection { private get; set; }
    public bool HasTrayConnection => TrayConnection is not null;

    public bool HasBackgroundActivity => _slots.Values.Any(slot =>
        Volatile.Read(ref slot.Current) is { OverviewOnly: false } worker &&
        worker.Session.IsRunning && worker.Session.BackgroundActivity);

    public async Task<bool> IsRequiredInTrayAsync(CancellationToken token)
    {
        if (_slots.Values.Any(slot => Volatile.Read(ref slot.Current) is { Session.IsRunning: true })) return true;
        var (_, sources, _) = await _catalog.Value.WaitAsync(token).ConfigureAwait(false);
        return sources.Any(source => PluginActivation.Read(source.Candidate.Definition.Id) == PluginActivation.Mode.LongRunning);
    }

    public bool HasLivePageWorker(InstalledPackage plugin) =>
        _slots.TryGetValue(plugin.Definition.Id, out var slot) &&
        Volatile.Read(ref slot.Current) is { OverviewOnly: false } worker &&
        worker.Hash == plugin.PackageHash && worker.Session.IsRunning &&
        (worker.IdleSince == 0 || ShouldKeep(plugin.Definition.Id, worker));

    public async Task<WorkerLease> LeaseWorkerAsync(PluginStore store, InstalledPackage plugin, CancellationToken token,
        TimeSpan? operationTimeout = null, bool overviewOnly = false, bool keepActive = false, bool background = false, bool pageHandoff = false)
    {
        if (TrayConnection is { } connection)
        {
            var remote = await connection.LeaseAsync(new("lease", plugin.Definition.Id, plugin.PackageHash,
                overviewOnly, keepActive, pageHandoff, (int?)operationTimeout?.TotalMilliseconds), token).ConfigureAwait(false);
            return new(remote, remote.OverviewOnly, remote.DisposeAsync);
        }

        return await LeaseLocalWorkerAsync(store, plugin, token, operationTimeout, overviewOnly, keepActive, background, pageHandoff)
            .ConfigureAwait(false);
    }

    private async Task<WorkerLease> LeaseLocalWorkerAsync(PluginStore store, InstalledPackage plugin, CancellationToken token,
        TimeSpan? operationTimeout, bool overviewOnly, bool keepActive, bool background, bool pageHandoff)
    {
        string id = plugin.Definition.Id;
        var slot = _slots.GetOrAdd(id, static _ => new());
        bool lowPriority = background || overviewOnly;
        if (!lowPriority) Interlocked.Increment(ref slot.ForegroundWaiters);
        try { return await AcquireWorkerAsync().ConfigureAwait(false); }
        finally { if (!lowPriority) Interlocked.Decrement(ref slot.ForegroundWaiters); }

        async Task<WorkerLease> AcquireWorkerAsync()
        {
            while (true)
            {
                Task wait;
                await slot.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var mode = PluginActivation.Effective(id);
                    if (Volatile.Read(ref _stopping) != 0 || mode is PluginActivation.Mode.Disabled or PluginActivation.Mode.Removed)
                        throw new PluginRejectedException("plugin.disabled");
                    if (background && mode != PluginActivation.Mode.LongRunning)
                        throw new PluginRejectedException("plugin.not-long-running");
                    var worker = slot.Current;
                    if (worker is { } failed && !failed.Session.IsRunning) RecordWorkerFailure(slot, failed);
                    // The running session holds the active package lease. A different hash is stale.
                    if (worker is { } running && running.Session.IsRunning && running.Hash != plugin.PackageHash)
                        throw new PluginRejectedException("plugin.version-changed");
                    if (worker is { } existing && existing.Session.IsRunning &&
                        (overviewOnly || !existing.OverviewOnly) && (existing.IdleSince == 0 || ShouldKeep(mode, existing)))
                    {
                        if (existing.Users == 0)
                            existing.LeaseEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        existing.Users++;
                        existing.KeepActive |= keepActive;
                        existing.AllowPageHandoff |= pageHandoff;
                        existing.IdleSince = 0;
                        if (!lowPriority) UpdateProcessDemand(id, background: false);
                        return new(existing.Session, existing.OverviewOnly, () => ReleaseWorkerAsync(id, slot, existing));
                    }
                    if (worker is { Users: > 0 } active)
                    {
                        wait = active.LeaseEnded.Task;
                    }
                    else if (lowPriority && Stopwatch.GetTimestamp() < slot.RetryAfter)
                        throw new PluginRejectedException("plugin.retry-deferred");
                    else if (lowPriority && Volatile.Read(ref slot.ForegroundWaiters) > 0)
                        throw new PluginRejectedException("plugin.foreground-priority");
                    else if (lowPriority && !_backgroundStarts.Wait(0))
                        wait = WaitForBackgroundCapacityAsync(token);
                    else
                    {
                        try
                        {
                            await StopWorkerAsync(slot).ConfigureAwait(false);
                            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                            deadline.CancelAfter(overviewOnly ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(12));
                            var session = await Task.Run(() =>
                            {
                                if (PluginProtection.IsBlocked(plugin)) throw new PluginRejectedException("plugin.antivirus-blocked");
                                return PluginSession.StartAsync(store, plugin, ManagedHostPath,
                                    operationTimeout: operationTimeout ?? (overviewOnly ? TimeSpan.FromSeconds(3) : plugin.Definition.Kind == "device"
                                        ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(5)),
                                    overviewOnly: overviewOnly,
                                    configureProcess: process => ConfigureProcess(id, process, lowPriority),
                                    observeProcess: (process, cancellation) => PluginProtection.WatchAsync(process, plugin, cancellation),
                                    cancellationToken: deadline.Token, hostAccess: GetHostAccess(plugin.Definition));
                            }, deadline.Token).ConfigureAwait(false);
                            var currentMode = PluginActivation.Effective(id);
                            if (Volatile.Read(ref _stopping) != 0 || currentMode is PluginActivation.Mode.Disabled or PluginActivation.Mode.Removed
                                || background && currentMode != PluginActivation.Mode.LongRunning)
                            {
                                await session.DisposeAsync().ConfigureAwait(false);
                                throw new PluginRejectedException("plugin.activation-changed");
                            }
                            worker = new(session, plugin.PackageHash, overviewOnly) { Users = 1, KeepActive = keepActive, AllowPageHandoff = pageHandoff };
                            Volatile.Write(ref slot.Current, worker);
                            slot.RetryAfter = 0;
                            var started = worker;
                            return new(started.Session, started.OverviewOnly, () => ReleaseWorkerAsync(id, slot, started));
                        }
                        catch (PluginRejectedException error) when (error.Message == "plugin.activation-changed") { throw; }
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
                        finally { if (lowPriority) _backgroundStarts.Release(); }
                    }
                }
                finally { slot.Gate.Release(); }
                await wait.WaitAsync(token).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitForBackgroundCapacityAsync(CancellationToken token)
    {
        // The slot is rechecked before claiming capacity. Another caller may have started it.
        await _backgroundStarts.WaitAsync(token).ConfigureAwait(false);
        _backgroundStarts.Release();
    }

    private static void DelayBackgroundRetry(WorkerSlot slot)
    {
        int seconds = Math.Min(15, 2 << Math.Min(slot.Failures, 3));
        slot.Failures = Math.Min(4, slot.Failures + 1);
        slot.RetryAfter = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
    }

    private static void RecordWorkerFailure(WorkerSlot slot, Worker worker)
    {
        if (worker.FailureRecorded) return;
        worker.FailureRecorded = true;
        if (Stopwatch.GetElapsedTime(worker.StartedAt) >= TimeSpan.FromSeconds(30)) slot.Failures = 0;
        DelayBackgroundRetry(slot);
    }

    private async ValueTask ReleaseWorkerAsync(string id, WorkerSlot slot, Worker worker)
    {
        await slot.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (--worker.Users != 0) return;
            worker.IdleSince = Stopwatch.GetTimestamp();
            worker.LeaseEnded.TrySetResult();
            if (ReferenceEquals(slot.Current, worker))
            {
                if (!worker.Session.IsRunning) RecordWorkerFailure(slot, worker);
                if (!ShouldKeep(id, worker)) await StopWorkerAsync(slot).ConfigureAwait(false);
                else UpdateProcessDemand(id, background: true);
            }
        }
        finally { slot.Gate.Release(); }
    }

    private bool ShouldKeep(string id, Worker worker) => ShouldKeep(PluginActivation.Effective(id), worker);

    private bool ShouldKeep(PluginActivation.Mode mode, Worker worker) =>
        Volatile.Read(ref _stopping) == 0 && !worker.OverviewOnly && worker.Session.IsRunning &&
        (mode == PluginActivation.Mode.LongRunning || mode == PluginActivation.Mode.OnDemand &&
         (worker.KeepActive && worker.Session.BackgroundActivity
            || worker.AllowPageHandoff && worker.Session.Values.Count != 0 && worker.IdleSince != 0
                && Stopwatch.GetElapsedTime(worker.IdleSince) < PageHandoff));

    private static async Task StopWorkerAsync(WorkerSlot slot)
    {
        var worker = slot.Current;
        if (worker is null) return;
        Volatile.Write(ref slot.Current, null);
        try { await worker.Session.DisposeAsync().ConfigureAwait(false); }
        finally { worker.LeaseEnded.TrySetResult(); }
    }

    private async Task ChangeWorkerAsync(string id, Func<Task> change)
    {
        var slot = _slots.GetOrAdd(id, static _ => new());
        await slot.Gate.WaitAsync();
        try
        {
            await StopWorkerAsync(slot);
            await change();
            slot.RetryAfter = 0;
            slot.Failures = 0;
        }
        finally { slot.Gate.Release(); }
    }

    private async Task ReleaseIdleWorkerAsync(string id, bool endPageHandoff = false)
    {
        if (!_slots.TryGetValue(id, out var slot)) return;
        await slot.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var mode = PluginActivation.Effective(id);
            if (slot.Current is not { } worker) return;
            if (endPageHandoff) worker.AllowPageHandoff = false;
            if (mode is PluginActivation.Mode.Disabled or PluginActivation.Mode.Removed
                || worker.Users == 0 && !ShouldKeep(mode, worker))
                await StopWorkerAsync(slot).ConfigureAwait(false);
        }
        finally { slot.Gate.Release(); }
    }

    public async Task StopWorkersAsync()
    {
        if (TrayConnection is { } connection)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await connection.SendAsync(new("detach"), timeout.Token).ConfigureAwait(false);
            return;
        }
        Interlocked.Exchange(ref _stopping, 1);
        await StopHostAccessAsync().ConfigureAwait(false);
        await Task.WhenAll(_slots.Keys.Select(id => ChangeWorkerAsync(id, () => Task.CompletedTask)));
    }

    public Task ReleasePageHandoffsAsync() =>
        Task.WhenAll(_slots.Keys.Select(id => ReleaseIdleWorkerAsync(id, endPageHandoff: true)));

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

                        var plugin = await source.PrepareWorkerAsync(token).ConfigureAwait(false);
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
