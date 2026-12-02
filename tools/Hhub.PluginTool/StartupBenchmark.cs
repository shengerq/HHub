using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Hhub.PluginContracts;
using Hhub.UnifiedHost;

internal static class StartupBenchmark
{
    public static async Task RunAsync(string profile, string worker, int iterations, string[] signers)
    {
        if (!Path.IsPathFullyQualified(profile) || !Path.IsPathFullyQualified(worker) || iterations is < 1 or > 300)
            throw new ArgumentException("Use absolute profile and worker paths, with 1–300 iterations.");
        var store = new PluginStore(profile, new CertificationPolicy(signers));
        var manifest = store.DiscoverManifests();
        if (manifest.Errors.Length != 0 || manifest.Plugins.Length == 0)
            throw new InvalidDataException("Benchmark profile is empty or invalid. " + string.Join(" ", manifest.Errors));
        var packages = manifest.Plugins.OrderBy(package => package.Definition.Id).ToArray();
        foreach (var package in packages) _ = store.VerifyInstalled(package);
        var results = packages.ToDictionary(package => package.Definition.Id, _ => new List<Attempt>(), StringComparer.Ordinal);
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            foreach (var package in packages)
                results[package.Definition.Id].Add(await MeasureAsync(store, package, worker).ConfigureAwait(false));
        }

        foreach (var package in packages)
        {
            var samples = results[package.Definition.Id];
            double[] usable = samples.Where(sample => sample.Error is null).Select(sample => sample.Milliseconds).Order().ToArray();
            var output = new
            {
                package.Definition.Id, package.Definition.Version, Iterations = iterations,
                Failures = iterations - usable.Length,
                P50Milliseconds = Percentile(usable, 0.50),
                P95Milliseconds = Percentile(usable, 0.95),
                MaximumMilliseconds = usable.Length == 0 ? (double?)null : usable[^1],
                OnlineSamples = samples.Count(sample => sample.Online == true),
                OfflineSamples = samples.Count(sample => sample.Online == false),
                Samples = samples
            };
            Console.WriteLine(JsonSerializer.Serialize(output, PluginApi.Json));
        }
    }

    private sealed record Attempt(double Milliseconds, bool? Online, string? Error);

    private static async Task<Attempt> MeasureAsync(PluginStore store, InstalledPackage package, string worker)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var session = await PluginSession.StartAsync(store, package, worker,
                timeout: TimeSpan.FromSeconds(8), operationTimeout: TimeSpan.FromSeconds(10), cancellationToken: deadline.Token);
            var target = session.Targets.FirstOrDefault(item => item.Online && !item.Simulated);
            if (target is not null) await session.ReadAsync(target.Id, deadline.Token);
            else if (package.Definition.Kind != "device") throw new InvalidDataException("No online function target.");
            return new(Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2), target is not null, null);
        }
        catch (Exception error)
        {
            return new(Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2), null, error.Message);
        }
    }

    private static double? Percentile(double[] values, double percentile) =>
        values.Length == 0 ? null : values[(int)Math.Ceiling(values.Length * percentile) - 1];

    public static void CertifyLocal(string output, string[] directories)
    {
        Directory.CreateDirectory(output);
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=HHub Local Refactor QA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMonths(3));
        foreach (string directory in directories)
        {
            var manifest = PluginApi.Read<PluginDefinition>(File.ReadAllText(Path.Combine(directory, "plugin.json")));
            PluginApi.Validate(manifest);
            CertifiedPackages.CertifyDirectory(directory, Path.Combine(output, $"{manifest.Id}-{manifest.Version}.hhub"), cert);
        }
        File.WriteAllBytes(Path.Combine(output, "local-qa.cer"), cert.Export(X509ContentType.Cert));
        Console.WriteLine(cert.GetCertHashString(HashAlgorithmName.SHA256));
    }
}
