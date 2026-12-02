using System.Reflection;
using Hhub.Desktop.Pages;

namespace Hhub.Desktop;

internal static class HostInstallation
{
    public static bool UsesUnifiedExecutable =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), "HHub.exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, "Hhub.Desktop.runtimeconfig.json"));

    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "hhub-installed.marker"));
    public static string TrayExecutable => UsesUnifiedExecutable ? Environment.ProcessPath! :
        Path.Combine(AppContext.BaseDirectory, "Hhub.Tray.exe");
    public static string TrayWindowClass => PluginPreferences.Isolated ? ValidationTrayWindowClass() :
        UsesUnifiedExecutable ? "Hhub.Unified.Tray" :
        IsInstalled ? "Hhub.Rebuild.Tray.Installed" : "Hhub.Rebuild.Tray";

    private static string ValidationTrayWindowClass()
    {
        string? instance = Environment.GetEnvironmentVariable("HHUB_VALIDATION_INSTANCE");
        return instance is { Length: > 0 and <= 32 } && instance.All(char.IsAsciiLetterOrDigit)
            ? "Hhub.Validation.Tray." + instance : "Hhub.Validation.Tray";
    }

    private static string[] Signers(string key) => typeof(HostInstallation).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Where(attribute => attribute.Key == key && attribute.Value is { Length: 64 })
        .Select(attribute => attribute.Value!)
        .ToArray();

    // Publisher keys used by previously distributed signed plugins and their standalone packages.
    public static PluginLab LoadPlugins() => new(Path.Combine(PluginPreferences.Root, "installed-plugins"), [],
        "97B2D696AAD22003AA5B4E788DC172A5D84675B6B53B65D423E7FC5C0522F207",
        ["C4A3F00FF1A966CFD80D9AF535757E1980A22AF338632CCB804FD84F4DA4E307",
            "C66C8C4C25BC2040053AD251A6B8250C702346AAF2ACD754EC2FE1ACEB16766D", .. Signers("Hhub.ReleasePluginSigner"),
            .. (PluginPreferences.Isolated ? Signers("Hhub.ValidationPluginSigner") : [])]);
}
