using System.Net;
using System.Net.Http;
using Hhub.Core;

namespace Hhub.Desktop;

internal static class OfficialPluginLibrary
{
    internal const string LegacySource = "https://raw.githubusercontent.com/shengerq/HHub-Plugins/main/catalog.json";
    internal const string DeviceSource = "https://raw.githubusercontent.com/shengerq/HHub-Device-Plugins/main/catalog.json";
    internal const string FunctionSource = "https://raw.githubusercontent.com/shengerq/HHub-Function-Plugins/main/catalog.json";
    internal static IReadOnlyList<string> Sources { get; } = [DeviceSource, FunctionSource];
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(30) };

    private static string? Repository(string source) => source switch
    {
        DeviceSource => "HHub-Device-Plugins",
        FunctionSource => "HHub-Function-Plugins",
        LegacySource => "HHub-Plugins",
        _ => null
    };

    internal static bool IsOfficial(string source) => Repository(source) is not null;

    internal static string ReadError(string error)
    {
        foreach (string source in Sources.Append(LegacySource))
            if (error.StartsWith(source + "：", StringComparison.Ordinal)) return error[(source.Length + 1)..];
        return "一个自定义插件源无法读取。";
    }

    internal static Task<MarketPlugin[]> ReadAsync(string source, CancellationToken token) =>
        PluginMarket.ReadAsync(source, token);

    internal static async Task DownloadAsync(MarketPlugin plugin, string path, CancellationToken token)
    {
        if (Repository(plugin.SourceUrl) is not { } repository)
        {
            await PluginMarket.DownloadVerifiedArchiveAsync(plugin, path, token);
            return;
        }
        var uri = new Uri(plugin.PackageUrl);
        if (plugin.Bytes is not (> 0 and <= 268435456)
            || uri.Host != "github.com" || uri.Scheme != "https" || !uri.IsDefaultPort
            || !uri.AbsolutePath.StartsWith($"/shengerq/{repository}/releases/download/", StringComparison.Ordinal))
            throw new InvalidDataException("此插件缺少有效的官方安装包。");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.CancelAfter(TimeSpan.FromMinutes(3));
        using var origin = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, linked.Token);
        var release = new HostReleaseFeed.Release(plugin.Version, "", plugin.Bytes.Value, plugin.AssetId ?? 0, plugin.Sha256);
        if (origin.StatusCode != HttpStatusCode.Found)
        {
            await HostReleaseFeed.SaveVerifiedAsync(origin, release, path, linked.Token);
            return;
        }
        if (origin.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } redirect
            || redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            throw new InvalidDataException("插件下载地址无效。");
        using var payload = await Client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, linked.Token);
        await HostReleaseFeed.SaveVerifiedAsync(payload, release, path, linked.Token);
    }
}
