using Hhub.Core;

namespace Hhub.Desktop.Pages;

internal sealed record DeviceDisplayOptions(bool HomeDetails = true, bool TrayBattery = true);

internal static class PluginPreferences
{
    private static readonly string? ValidationRoot = Environment.GetEnvironmentVariable("HHUB_VALIDATION_ROOT");
    public static bool Isolated => !string.IsNullOrEmpty(ValidationRoot);
    public static readonly string Root = Isolated
        ? Path.IsPathFullyQualified(ValidationRoot!) ? Path.GetFullPath(ValidationRoot!) : throw new InvalidDataException("Invalid validation profile.")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hhub-Rebuild");
    private const string FileName = "preferences.json";
    private const string StartupProfileFile = "startup-profile.json";
    public static readonly int[] StartupDelays = [0, 5];

    public static UserPreferences Load()
    {
        var preferences = new AppStorage(Root).Load(FileName, new UserPreferences());
        int delay = StartupDelay(preferences);
        var normalized = preferences.WatchDevices || preferences.StartupDelaySeconds != delay
            ? preferences with { WatchDevices = false, StartupDelaySeconds = delay } : preferences;
        string[] sources = PluginMarkets.Configured(preferences);
        if (!preferences.OfficialPluginMarketAdded || sources.Contains(OfficialPluginLibrary.LegacySource, StringComparer.OrdinalIgnoreCase))
        {
            var configured = sources.Where(source => !source.Equals(OfficialPluginLibrary.LegacySource, StringComparison.OrdinalIgnoreCase))
                .Concat(OfficialPluginLibrary.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (configured.Length <= 32)
                normalized = normalized with { OfficialPluginMarketAdded = true, PluginMarketUrls = configured };
        }
        if (ReferenceEquals(normalized, preferences)) return preferences;
        try { new AppStorage(Root).Save(FileName, normalized); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
        return normalized;
    }

    public static void Save(UserPreferences preferences) => new AppStorage(Root).Save(FileName, preferences);

    private static string _lastDefaultPluginMode = "onDemand";

    internal static string ReadDefaultPluginMode()
    {
        try
        {
            using var input = File.Open(Path.Combine(Root, FileName), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var preferences = System.Text.Json.JsonSerializer.Deserialize<UserPreferences>(input, JsonFormat.Options);
            string mode = PluginPolicies.UnifiedMode(preferences?.DefaultPluginMode);
            Volatile.Write(ref _lastDefaultPluginMode, mode);
            return mode;
        }
        catch (FileNotFoundException) { return "onDemand"; }
        catch (DirectoryNotFoundException) { return "onDemand"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            return Volatile.Read(ref _lastDefaultPluginMode);
        }
    }

    private const string DeviceDisplayFile = "device-display.json";

    private static Dictionary<string, DeviceDisplayOptions> ReadDeviceDisplay() =>
        new AppStorage(Root).Load(DeviceDisplayFile, new Dictionary<string, DeviceDisplayOptions>(StringComparer.Ordinal));

    public static Dictionary<string, DeviceDisplayOptions> LoadDeviceDisplay()
    {
        try { return ReadDeviceDisplay(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            return new(StringComparer.Ordinal);
        }
    }

    public static void SaveDeviceDisplay(string pluginId, DeviceDisplayOptions options)
    {
        var current = ReadDeviceDisplay();
        current[pluginId] = options;
        new AppStorage(Root).Save(DeviceDisplayFile, current);
    }

    private static readonly string PackagedLauncher = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HHub", "HHubLaunch.exe");
    private static string? PackagedAppId => Program.HasPackageIdentity() && File.Exists(PackagedLauncher)
        ? Windows.ApplicationModel.Package.Current.Id.FamilyName + "!HHub" : null;
    private static string StartupExecutable(string tray) => PackagedAppId is null ? tray : PackagedLauncher;
    private static StartupRegistration Startup(string arguments) => new(StartupRegistration.RunKey, "Hhub.Rebuild",
        PackagedAppId is { } id ? $"\"{id}\" \"{arguments}\"" : arguments);

    private static StartupRegistration Startup(UserPreferences preferences, int seconds) => Startup(
        $"--startup --startup-delay {seconds}{(preferences.StartToTray ? " --tray" : "")} --startup-profile");

    public static int StartupDelay(UserPreferences preferences) => preferences.StartupDelaySeconds > 0 ? 5 : 0;

    private static bool IsLegacyStartupEnabled(string tray, UserPreferences preferences)
    {
        if (PackagedAppId is null)
            return Startup(preferences.StartToTray ? "--tray" : "").IsEnabled(tray)
                || Startup(preferences, 10).IsEnabled(tray) || Startup(preferences, 15).IsEnabled(tray)
                || Startup(preferences, 30).IsEnabled(tray) || Startup(preferences, 60).IsEnabled(tray);
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupRegistration.RunKey);
        if (key?.GetValue("Hhub.Rebuild") is not string entry || !entry.StartsWith('"')) return false;
        int end = entry.IndexOf('"', 1);
        if (end < 0) return false;
        string path = entry[1..end];
        return string.Equals(path, Path.Combine(Path.GetDirectoryName(PackagedLauncher)!, "Hhub.Tray.exe"), StringComparison.OrdinalIgnoreCase)
            || (path.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", "HHub.Desktop_"), StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("\\Hhub.Tray.exe", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsStartupEnabled(string tray, UserPreferences preferences) =>
        !Isolated && (Startup(preferences, StartupDelay(preferences)).IsEnabled(StartupExecutable(tray)) || IsLegacyStartupEnabled(tray, preferences));

    public static void MigrateStartup(string tray, UserPreferences preferences)
    {
        if (File.Exists(tray) && IsLegacyStartupEnabled(tray, preferences))
            Startup(preferences, StartupDelay(preferences)).SetEnabled(StartupExecutable(tray), true);
    }

    public static void SetStartup(string tray, UserPreferences preferences, bool enabled)
    {
        if (Isolated) return;
        if (enabled)
        {
            var arguments = Environment.GetCommandLineArgs()[1..];
            if (arguments is ["--from-tray", _, _, .. var rest]) arguments = rest;
            if (!HostInstallation.IsInstalled && arguments is not ["--startup-profile"])
                new AppStorage(Root).Save(StartupProfileFile, arguments is ["--plugin-lab", ..] ? arguments : []);
        }
        Startup(preferences, StartupDelay(preferences)).SetEnabled(StartupExecutable(tray), enabled);
    }

    public static string[] LoadStartupProfile() => new AppStorage(Root).Load(StartupProfileFile, Array.Empty<string>());

    public static bool SaveTrayEfficiency(bool enabled)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\HHub\Desktop");
        int value = enabled ? 1 : 0;
        if (key.GetValue("TrayEfficiency") is int current && value == current) return false;
        key.SetValue("TrayEfficiency", value, Microsoft.Win32.RegistryValueKind.DWord);
        return true;
    }

    public static TimeSpan MonitorInterval()
    {
        try
        {
            int seconds = Load().MonitorRefreshSeconds;
            return TimeSpan.FromSeconds(seconds is 1 or 2 or 5 or 10 ? seconds : 1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidDataException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            return TimeSpan.FromSeconds(1);
        }
    }
}
