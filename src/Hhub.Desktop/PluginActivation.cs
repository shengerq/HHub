using Hhub.Core;
using Hhub.Desktop.Pages;

namespace Hhub.Desktop;

internal static class PluginActivation
{
    internal enum Mode { Default, OnDemand, Disabled, Removed, LongRunning }
    private static readonly AppStorage Storage = new(Path.Combine(PluginPreferences.Root, "plugin-activation"));

    public static Mode Read(string id)
    {
        try
        {
            var mode = Storage.Load(id + ".json", Mode.Default);
            return Enum.IsDefined(mode) ? mode : Mode.Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { System.Diagnostics.Trace.WriteLine(error); return Mode.Default; }
    }
    public static void Save(string id, Mode mode) => Storage.Save(id + ".json", mode);
    public static Mode Effective(string id) => Effective(Read(id));

    public static Mode Effective(Mode configured) => configured != Mode.Default ? configured
        : PluginPreferences.ReadDefaultPluginMode() == "disabled" ? Mode.Disabled : Mode.OnDemand;

    public static bool Enabled(string id) => Effective(id) is Mode.OnDemand or Mode.LongRunning;
}
