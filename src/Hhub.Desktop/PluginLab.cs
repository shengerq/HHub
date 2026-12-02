using System.Text.Json;
using System.Diagnostics;
using Hhub.Core;
using Hhub.Desktop.Pages;
using Hhub.PluginContracts;
using Hhub.UnifiedHost;

namespace Hhub.Desktop;

internal sealed partial class PluginLab(string profile, string[] packages, string fingerprint, string[]? previousSigners = null)
{
    private static readonly string ManagedHostPath = ResolveManagedHostPath();

    private static string ResolveManagedHostPath()
    {
        if (HostInstallation.UsesUnifiedExecutable) return Environment.ProcessPath!;
        string worker = Path.Combine(AppContext.BaseDirectory, "Hhub.PluginHost.exe");
        return File.Exists(worker) ? worker : "dotnet";
    }

    private static string[] Signers(string fingerprint, string[]? previous) => [fingerprint, .. previous ?? []];

    private Lazy<Task<(PluginStore Store, Source[] Sources, SemaphoreSlim StartupGate)>> _catalog =
        MakeCatalog(profile, packages, Signers(fingerprint, previousSigners), new SemaphoreSlim(1, 1));

    private static Lazy<Task<(PluginStore Store, Source[] Sources, SemaphoreSlim StartupGate)>> MakeCatalog(string profile, string[] packages, string[] signers, SemaphoreSlim startupGate) => new(() => Task.Run(async () =>
    {
        var policy = new CertificationPolicy(signers);
        var store = await OpenStoreAsync(profile, policy).ConfigureAwait(false);
        var installed = store.DiscoverManifests().Plugins.ToDictionary(plugin => plugin.Definition.Id, StringComparer.Ordinal);
        var sources = packages.Select(package =>
        {
            string path = Path.GetFullPath(package);
            var reference = CertifiedPackages.ReadCertifiedReference(path, policy);
            var existing = installed.GetValueOrDefault(reference.Definition.Id);
            bool matches = existing?.PackageHash == reference.ContentHash;
            var candidate = new InstalledPackage(reference.Definition,
                Path.Combine(store.Root, "plugins", reference.Definition.Id, reference.ContentHash), reference.ContentHash);
            return new Source(candidate, new(() => Task.Run(async () =>
            {
                if (matches)
                {
                    try { return store.VerifyInstalled(candidate); }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                        or System.Security.Cryptography.CryptographicException or JsonException) { Trace.WriteLine(error); }
                }
                await startupGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    long queued = Stopwatch.GetTimestamp();
                    while (true)
                    {
                        try { return await store.InstallAsync(path, expectedArchiveHash: reference.Sha256,
                            reuseIdenticalPackage: true).ConfigureAwait(false); }
                        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 &&
                            Stopwatch.GetElapsedTime(queued) < TimeSpan.FromSeconds(5))
                        { await Task.Delay(100).ConfigureAwait(false); }
                    }
                }
                finally { startupGate.Release(); }
            })));
        }).ToDictionary(source => source.Candidate.Definition.Id, StringComparer.Ordinal);
        foreach (var package in installed.Values)
            sources.TryAdd(package.Definition.Id, new Source(package,
                new(() => Task.Run(() => store.VerifyInstalled(package))), RequiresRegistration: false));
        return (store, sources.Values.ToArray(), startupGate);
    }));

    private static async Task<PluginStore> OpenStoreAsync(string profile, CertificationPolicy policy)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try { return new PluginStore(Path.GetFullPath(profile), policy, ManagedHostPath); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 &&
                Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private sealed record Source(InstalledPackage Candidate, Lazy<Task<InstalledPackage>> Registration,
        bool RequiresRegistration = true)
    {
        // Installed manifests are enough to select a worker. PluginSession validates the
        // active receipt and complete payload under the session lease before execution.
        public Task<InstalledPackage> PrepareWorkerAsync(CancellationToken token) => RequiresRegistration
            ? Registration.Value.WaitAsync(token) : Task.FromResult(Candidate);
    }

    public string Profile => Path.GetFullPath(profile);
    public bool AcceptsImports => packages.Length == 0;
    public bool CanReinstall => packages.Length > 0;

    public Task<VerifiedPackage> InspectPackageAsync(string path) => Task.Run(() =>
        CertifiedPackages.ReadCertifiedReference(path, new CertificationPolicy(Signers(fingerprint, previousSigners))));

    public async Task InstallPackageAsync(string path, string? expectedId = null, string? expectedVersion = null, string? expectedHash = null,
        bool preventDowngrade = false, CancellationToken cancellationToken = default, bool trayOwner = false)
    {
        var (store, _, startupGate) = await _catalog.Value.WaitAsync(cancellationToken);
        await startupGate.WaitAsync(cancellationToken);
        try
        {
            var verified = await InspectPackageAsync(path);
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedId is not null && (verified.Definition.Id != expectedId || verified.Definition.Version != expectedVersion))
                throw new InvalidDataException("下载的插件与库中的身份或版本不一致。");
            string id = verified.Definition.Id;
            if (TrayConnection is { } connection)
            {
                try
                {
                    await connection.SendAsync(new("install", id, expectedHash ?? verified.Sha256,
                        Path: Path.GetFullPath(path), Version: verified.Definition.Version, PreventDowngrade: preventDowngrade),
                        cancellationToken);
                    NativePluginPage.ReleaseModule(id);
                }
                finally { RefreshCatalog(startupGate); }
                return;
            }
            if (preventDowngrade && store.DiscoverManifests().Plugins.FirstOrDefault(item => item.Definition.Id == id) is { } current
                && Version.Parse(current.Definition.Version) >= Version.Parse(verified.Definition.Version))
                throw new InvalidDataException("已安装相同或更新版本的插件。");
            await ChangeWorkerAsync(id, async () =>
            {
                var plugin = await Task.Run(() => store.InstallAsync(path, expectedArchiveHash: expectedHash ?? verified.Sha256));
                if (!trayOwner) NativePluginPage.ReleaseModule(id);
                if (PluginActivation.Read(plugin.Definition.Id) == PluginActivation.Mode.Removed)
                    PluginActivation.Save(plugin.Definition.Id, PluginActivation.Mode.Default);
                RefreshCatalog(startupGate);
            });
        }
        finally { startupGate.Release(); }
    }

    private void RefreshCatalog(SemaphoreSlim startupGate) =>
        _catalog = MakeCatalog(profile, packages, Signers(fingerprint, previousSigners), startupGate);

    public async Task SetActivationAsync(string id, PluginActivation.Mode mode, bool trayOwner = false)
    {
        var (store, _, startupGate) = await _catalog.Value;
        await startupGate.WaitAsync();
        try
        {
            if (TrayConnection is { } connection)
            {
                try
                {
                    await connection.SendAsync(new("activate", id, Mode: mode));
                    if (mode == PluginActivation.Mode.Removed) NativePluginPage.ReleaseModule(id);
                }
                finally { RefreshCatalog(startupGate); }
                return;
            }
            if (mode is PluginActivation.Mode.Disabled or PluginActivation.Mode.Removed)
            {
                await ChangeWorkerAsync(id, async () =>
                {
                    var previous = PluginActivation.Read(id);
                    PluginActivation.Save(id, mode);
                    if (mode != PluginActivation.Mode.Removed) return;
                    try
                    {
                        await Task.Run(() => store.UninstallAsync(id, preserveData: true));
                        if (!trayOwner) NativePluginPage.ReleaseModule(id);
                        RefreshCatalog(startupGate);
                    }
                    catch { PluginActivation.Save(id, previous); throw; }
                });
            }
            else
            {
                PluginActivation.Save(id, mode);
                await ReleaseIdleWorkerAsync(id);
            }
        }
        finally { startupGate.Release(); }
    }

    public async Task<(PluginStore Store, InstalledPackage[] Plugins)> RegisterAsync(Func<PluginDefinition, bool>? include = null)
    {
        var (store, sources, _) = await _catalog.Value.ConfigureAwait(false);
        var plugins = await Task.WhenAll(sources.Where(source => PluginActivation.Enabled(source.Candidate.Definition.Id) && include?.Invoke(source.Candidate.Definition) != false)
            .Select(source => source.Registration.Value)).ConfigureAwait(false);
        return (store, plugins);
    }

    public async Task<(PluginStore Store, InstalledPackage? Plugin)> ResolveWorkerAsync(string id, CancellationToken token)
    {
        var (store, sources, _) = await _catalog.Value.WaitAsync(token).ConfigureAwait(false);
        var source = sources.FirstOrDefault(item => item.Candidate.Definition.Id == id);
        return (store, source is not null && PluginActivation.Enabled(id)
            ? await source.PrepareWorkerAsync(token).ConfigureAwait(false) : null);
    }

    public async Task<(PluginStore Store, InstalledPackage[] Plugins)> DiscoverManifestsAsync()
    {
        var (store, sources, _) = await _catalog.Value.ConfigureAwait(false);
        return (store, sources.Select(source => source.Candidate).ToArray());
    }

    internal sealed record LicenseNotice(string Name, string Text, string? Directory);

    public async Task<LicenseNotice[]> ReadLicensesAsync()
    {
        var (store, _, _) = await _catalog.Value.ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var notices = new List<LicenseNotice>();
            foreach (var plugin in store.DiscoverManifests().Plugins.OrderBy(plugin => plugin.Definition.Name))
            {
                string file = Path.Combine(plugin.Directory, "THIRD-PARTY-NOTICES.md");
                string directory = Path.Combine(plugin.Directory, "licenses");
                if (!File.Exists(file) && !Directory.Exists(directory)) continue;
                try
                {
                    var verified = store.VerifyInstalled(plugin);
                    var info = new FileInfo(file);
                    string text = info.Exists && info.Length <= 256 * 1024 ? File.ReadAllText(file) : "";
                    string? files = Directory.Exists(directory) ? directory : null;
                    if (text.Length != 0 || files is not null) notices.Add(new(verified.Definition.Name, text, files));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                    or InvalidDataException or System.Security.Cryptography.CryptographicException or JsonException)
                { Trace.WriteLine(error); }
            }
            return notices.ToArray();
        }).ConfigureAwait(false);
    }

    private readonly object _efficiencyGate = new();
    private sealed class ProcessDemand(string id, Process process, bool background)
    {
        public string Id { get; } = id;
        public WeakReference<Process> Process { get; } = new(process);
        public bool Background { get; set; } = background;
    }

    private readonly List<ProcessDemand> _workers = [];
    private bool _efficiencyMode;

    public void SetEfficiencyMode(bool enabled)
    {
        if (TrayConnection is { } connection)
        {
            _ = SendEfficiencyAsync(connection, enabled);
            return;
        }
        lock (_efficiencyGate)
        {
            _efficiencyMode = enabled;
            _workers.RemoveAll(worker => !worker.Process.TryGetTarget(out var process) || !ApplyEfficiency(process, enabled && worker.Background));
        }
    }

    private static async Task SendEfficiencyAsync(TrayPluginConnection connection, bool enabled)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await connection.SendAsync(new("efficiency", Enabled: enabled), deadline.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
        { Trace.WriteLine(error); }
    }

    private void ConfigureProcess(string id, Process process, bool background)
    {
        lock (_efficiencyGate)
        {
            _workers.RemoveAll(worker => !worker.Process.TryGetTarget(out var active) || !IsLive(active));
            if (ApplyEfficiency(process, _efficiencyMode && background)) _workers.Add(new(id, process, background));
        }
    }

    private void UpdateProcessDemand(string id, bool background)
    {
        lock (_efficiencyGate)
            foreach (var worker in _workers)
            {
                if (worker.Id != id || worker.Background == background || !worker.Process.TryGetTarget(out var process))
                    continue;
                worker.Background = background;
                ApplyEfficiency(process, _efficiencyMode && background);
            }
    }

    private static bool IsLive(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool ApplyEfficiency(Process process, bool enabled)
    {
        if (!OperatingSystem.IsWindows() || !IsLive(process)) return false;
        try { ProcessEfficiency.SetWindowsMode(process, enabled); }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception error) { Trace.WriteLine(error); }
        return true;
    }

    public async Task ReadServiceAsync(ServiceRequirement requirement,
        Action<IReadOnlyDictionary<string, JsonElement>, TimeSpan> display, CancellationToken token, TimeSpan? interval = null,
        IReadOnlyCollection<string>? optionalReadouts = null, bool pageHandoff = false,
        Func<IReadOnlyDictionary<string, JsonElement>, int, TimeSpan?>? initialRetry = null)
    {
        long opened = Stopwatch.GetTimestamp();
        var (store, sources, _) = await _catalog.Value.WaitAsync(token);
        var service = ServiceCatalog.Resolve(requirement, sources.Where(source => PluginActivation.Enabled(source.Candidate.Definition.Id)).Select(source => source.Candidate));
        if (service is null) throw new InvalidDataException("service.required-provider-missing");
        var plugin = await sources.Single(item => item.Candidate.Definition.Id == service.ProviderId).PrepareWorkerAsync(token);
        var exposed = service.CapabilityIds.ToHashSet(StringComparer.Ordinal);
        if (optionalReadouts is not null)
            foreach (var capability in plugin.Definition.Capabilities)
                if (!capability.Writable && optionalReadouts.Contains(capability.Id)) exposed.Add(capability.Id);
        await RunPageAsync(plugin, async () =>
        {
            await using var worker = await LeaseWorkerAsync(store, plugin, token, pageHandoff: pageHandoff);
            var session = worker.Session;
            using var timer = new PeriodicTimer(interval ?? TimeSpan.FromSeconds(1));
            bool initial = true;
            int attempts = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long started = Stopwatch.GetTimestamp();
                if (!PluginActivation.Enabled(plugin.Definition.Id)) break;
                var reply = await session.ReadAsync(token: token);
                var elapsed = Stopwatch.GetElapsedTime(started);
                token.ThrowIfCancellationRequested();
                var values = reply.Values!.Where(pair => exposed.Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                display(values, elapsed);
                if (initial)
                {
                    initial = false;
                    PluginSession.RecordStartupMilestone(plugin.Definition.Id, false, "service-first-usable", opened);
                }
                if (initialRetry?.Invoke(values, attempts) is { } delay)
                {
                    attempts++;
                    await Task.Delay(delay, token);
                    continue;
                }
                initialRetry = null;
                if (!await timer.WaitForNextTickAsync(token)) break;
            }
        }, token);
    }

    private sealed record PageSession(Task Work, CancellationTokenSource? Background);
    private readonly Dictionary<string, PageSession> _pageSessions = new(StringComparer.Ordinal);

    public Task WaitForPageSessionsAsync()
    {
        foreach (var session in _pageSessions.Values)
            CancelBackground(session);
        return Task.WhenAll(_pageSessions.Values.Select(session => session.Work).Where(task => !task.IsCompleted));
    }

    public Task? TryRunIdlePageAsync(InstalledPackage plugin, Func<CancellationToken, Task> run, CancellationToken token)
    {
        string id = plugin.Definition.Id;
        if (_pageSessions.GetValueOrDefault(id)?.Work.IsCompleted == false) return null;
        var background = CancellationTokenSource.CreateLinkedTokenSource(token);
        var work = RunAfterCurrentAsync(null, run, background.Token);
        TrackPageSession(id, new(work, background));
        return work;
    }

    private static void CancelBackground(PageSession? session)
    {
        if (session?.Work.IsCompleted != false || session.Background is not { } background) return;
        try { background.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void TrackPageSession(string id, PageSession session)
    {
        _pageSessions[id] = session;
        _ = ReleasePageSessionAsync(id, session);
    }

    private async Task ReleasePageSessionAsync(string id, PageSession session)
    {
        try { await session.Work; }
        catch (Exception error) { Trace.WriteLine(error); }
        finally
        {
            if (ReferenceEquals(_pageSessions.GetValueOrDefault(id), session)) _pageSessions.Remove(id);
            session.Background?.Dispose();
        }
    }

    public Task RunPageAsync(InstalledPackage plugin, Func<Task> run, CancellationToken token)
    {
        string id = plugin.Definition.Id;
        var previous = _pageSessions.GetValueOrDefault(id);
        CancelBackground(previous);
        var work = RunAfterCurrentAsync(previous?.Work, _ => run(), token);
        TrackPageSession(id, new(work, null));
        return work;
    }

    private static async Task RunAfterCurrentAsync(Task? previous, Func<CancellationToken, Task> run, CancellationToken token)
    {
        if (previous is not null)
        {
            try { await previous.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { Trace.WriteLine(error); }
        }
        try
        {
            token.ThrowIfCancellationRequested();
            await run(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
