using System.Text.Json;
using Hhub.PluginContracts;

namespace Hhub.Desktop.Pages;

internal static class DevicePresentationCache
{
    internal sealed record Target(string Name, string Connection, string? Category, string? OverviewProvider);
    internal sealed record Snapshot(string PackageHash, Dictionary<string, Target> Targets,
        Dictionary<string, string> PhysicalConnections, string[] Alternates);

    private static string FilePath(string id) => Path.Combine(PluginPreferences.Root, "device-presentations", id + ".json");

    internal static Snapshot? Load(string id, string packageHash)
    {
        try
        {
            var file = new FileInfo(FilePath(id));
            if (!file.Exists || file.Length > 64 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var snapshot = PluginApi.Read<Snapshot>(File.ReadAllText(file.FullName));
            if (snapshot.PackageHash != packageHash || snapshot.Targets is null || snapshot.PhysicalConnections is null
                || snapshot.Alternates is null || snapshot.Targets.Count > 128 || snapshot.PhysicalConnections.Count > 256
                || snapshot.Targets.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Key.Length > 128
                    || entry.Value is not { Name.Length: > 0 and <= 256, Connection.Length: <= 128 }
                    || entry.Value.Category?.Length > 128 || entry.Value.OverviewProvider is { } provider && provider != id)
                || snapshot.PhysicalConnections.Any(entry => entry.Key.Length != 64 || !entry.Key.All(Uri.IsHexDigit)
                    || entry.Value is null || !snapshot.Targets.ContainsKey(entry.Value) || entry.Key != entry.Value && snapshot.Targets.ContainsKey(entry.Key))
                || snapshot.Alternates.Any(alternate => alternate is null || !snapshot.Targets.ContainsKey(alternate)))
                return null;
            return snapshot;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { System.Diagnostics.Trace.WriteLine(error); return null; }
    }

    internal static void Save(string id, Snapshot snapshot)
    {
        string path = FilePath(id);
        try
        {
            string json = JsonSerializer.Serialize(snapshot, PluginApi.Json);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 64 * 1024) return;
            var current = new FileInfo(path);
            if (current.Exists && current.Length <= 64 * 1024 && File.ReadAllText(path) == json) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Trace.WriteLine(error); }
    }
}
