using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Hhub.Desktop;

internal static class StarterPlugins
{
    private static readonly (string Option, string Id)[] Packages =
    [
        ("monitor=1", "hhub.system-monitor"),
        ("discovery=1", "hhub.device-discovery"),
        ("phone=1", "hhub.phone-remote")
    ];

    internal static async Task<int> InstallAsync()
    {
        if (!HostInstallation.IsInstalled) return 1;
        var lab = HostInstallation.LoadPlugins();
        try
        {
            string directory = AppContext.BaseDirectory;
            var selections = File.ReadAllLines(Path.Combine(directory, "hhub-components.txt")).ToHashSet(StringComparer.Ordinal);
            int failures = 0;
            foreach (var (option, id) in Packages)
            {
                if (!selections.Contains(option) || PluginActivation.Read(id) == PluginActivation.Mode.Removed) continue;
                try
                {
                    string path = Path.Combine(directory, "starter-plugins", id + ".hhub");
                    var package = await lab.InspectPackageAsync(path).ConfigureAwait(false);
                    if (package.Definition.Id != id || package.Definition.Kind != "function")
                        throw new InvalidDataException("初始插件包身份不匹配。");
                    var (_, installed) = await lab.DiscoverManifestsAsync().ConfigureAwait(false);
                    var current = installed.FirstOrDefault(plugin => plugin.Definition.Id == id);
                    if (current is not null && Version.Parse(current.Definition.Version) >= Version.Parse(package.Definition.Version))
                        continue;
                    await lab.InstallPackageAsync(path, id, package.Definition.Version, package.Sha256,
                        preventDowngrade: true, trayOwner: true).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or CryptographicException or JsonException or InvalidOperationException)
                {
                    Trace.WriteLine(error);
                    failures++;
                }
            }
            return failures;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error);
            return 1;
        }
        finally { await lab.StopWorkersAsync().ConfigureAwait(false); }
    }
}
