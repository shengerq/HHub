using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Hhub.Core;
using Hhub.Desktop.Pages;

namespace Hhub.Desktop;

internal sealed class HostUpdates : IDisposable
{
    private static readonly string[] ScheduleValues = ["off", "halfHour", "hour", "day", "week", "month"];
    internal static readonly string[] ScheduleLabels = ["关闭", "半小时一次", "一小时一次", "一天一次", "一周一次", "一月一次"];
    private static readonly AppStorage ScheduleStorage = new(PluginPreferences.Root);
    private const string ScheduleFile = "update-check.json";
    private sealed record ScheduledCheck(string Channel, DateTimeOffset At, HostReleaseFeed.Release? Offer, string Status);

    internal static int ScheduleIndex(UserPreferences preferences)
    {
        if (!preferences.AutomaticUpdates) return 0;
        int index = Array.IndexOf(ScheduleValues, preferences.UpdateCheckInterval);
        return index > 0 ? index : 3;
    }

    internal static string ScheduleValue(int index) => ScheduleValues[index];

    internal static TimeSpan? DelayUntilScheduledCheck(UserPreferences preferences)
    {
        int index = ScheduleIndex(preferences);
        if (index == 0) return null;
        var last = ScheduleStorage.Load<ScheduledCheck?>(ScheduleFile, null);
        if (last is null || last.Channel != preferences.UpdateChannel) return TimeSpan.Zero;
        return NextCheck(last.At, index) - DateTimeOffset.UtcNow;
    }

    private static DateTimeOffset NextCheck(DateTimeOffset last, int interval) => interval switch
    {
        1 => last.AddMinutes(30),
        2 => last.AddHours(1),
        4 => last.AddDays(7),
        5 => last.AddMonths(1),
        _ => last.AddDays(1)
    };

    internal async Task CheckScheduledAsync(UserPreferences preferences)
    {
        int index = ScheduleIndex(preferences);
        if (index == 0 || Checking || Downloading) return;
        var last = ScheduleStorage.Load<ScheduledCheck?>(ScheduleFile, null);
        var now = DateTimeOffset.UtcNow;
        if (last is not null && last.Channel == preferences.UpdateChannel)
        {
            var next = NextCheck(last.At, index);
            if (now < next)
            {
                if (Offer is null && last.Offer is { } offer &&
                    Version.TryParse(offer.Tag.TrimStart('v').Split('-')[0], out var version) &&
                    version > typeof(HostUpdates).Assembly.GetName().Version)
                {
                    Offer = offer;
                    Status = last.Status;
                    Changed?.Invoke();
                }
                return;
            }
        }
        await CheckAsync(preferences.UpdateChannel);
        if (Volatile.Read(ref _disposed)) return;
        ScheduleStorage.Save(ScheduleFile, new ScheduledCheck(preferences.UpdateChannel, now, Offer, Status));
    }

    private CancellationTokenSource? _request;
    private CancellationTokenSource? _download;
    private DateTimeOffset _retryAt;
    private bool _disposed;
    public bool Checking { get; private set; }
    public string Status { get; private set; } = "尚未检查更新";
    public string DownloadStatus { get; private set; } = "";
    public bool Downloading => _download is not null;
    public HostReleaseFeed.Release? Offer { get; private set; }
    public event Action? Changed;

    public async Task CheckAsync(string channel)
    {
        if (Downloading || Checking) return;
        if (_retryAt > DateTimeOffset.UtcNow)
        {
            Status = RateLimitStatus(_retryAt);
            Changed?.Invoke();
            return;
        }
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        Checking = true;
        Status = "正在检查更新…";
        DownloadStatus = "";
        Offer = null;
        Changed?.Invoke();
        try
        {
            var release = await HostReleaseFeed.CheckAsync(channel, request.Token);
            if (request.IsCancellationRequested) return;
            Offer = release;
            Status = release is null ? "当前渠道没有更新的 Windows x64 版本" : $"可更新到 {release.Tag.TrimStart('v')}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (HostReleaseFeed.RateLimited error)
        {
            if (request.IsCancellationRequested) return;
            _retryAt = error.RetryAt;
            Status = RateLimitStatus(_retryAt);
        }
        catch (Exception error)
        {
            if (request.IsCancellationRequested) return;
            Status = error is HttpRequestException http ? http.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "暂时无法读取更新，请稍后重试。",
                HttpStatusCode.TooManyRequests => "更新查询已达到限额，请稍后重试。",
                _ => "无法检查更新，请检查网络后重试。"
            } : error is OperationCanceledException ? "检查更新超时，请重试。" : "暂时无法读取更新信息。";
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                Checking = false;
                Changed?.Invoke();
            }
        }
    }

    private static string RateLimitStatus(DateTimeOffset retryAt) =>
        $"更新服务请求额度已用完，可在 {retryAt.LocalDateTime:HH:mm} 后重试。";

    public void Reset()
    {
        _request?.Cancel();
        _request = null;
        Checking = false;
        Offer = null;
        Status = "尚未检查更新";
        DownloadStatus = "";
        Changed?.Invoke();
    }

    public async Task DownloadAsync(HostReleaseFeed.Release release, string? directory = null, bool install = false)
    {
        if (Downloading || release != Offer) return;
        using var download = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _download = download;
        DownloadStatus = "正在下载并校验…";
        Changed?.Invoke();
        try
        {
            directory ??= GetDownloadsDirectory();
            string version = release.Tag.TrimStart('v');
            string name = release.Installer ? $"HHub-{version}-Setup-x64" : $"HHub-Host-{version}-win-x64";
            string extension = release.Installer ? ".exe" : ".zip";
            string target = Path.Combine(directory, name + extension);
            for (int number = 2; File.Exists(target); number++)
                target = Path.Combine(directory, $"{name} ({number}){extension}");
            await HostReleaseFeed.DownloadAsync(release, target, download.Token);
            DownloadStatus = $"下载完成，已校验并保存为 {Path.GetFileName(target)}";
            if (install && release.Installer)
            {
                try
                {
                    using var setup = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target)
                    {
                        UseShellExecute = true
                    });
                    DownloadStatus = "更新安装程序已启动。";
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    DownloadStatus = $"未启动安装。可从下载目录打开 {Path.GetFileName(target)}。";
                }
            }
        }
        catch (InvalidDataException) { DownloadStatus = "下载包校验失败，请重试。"; }
        catch (OperationCanceledException) { DownloadStatus = "下载已取消或超时。"; }
        catch (Exception) { DownloadStatus = "无法下载更新包，请重试。"; }
        finally
        {
            _download = null;
            Changed?.Invoke();
        }
    }

    private static string GetDownloadsDirectory()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in downloads, 0x8000, 0, out nint path);
        try
        {
            Marshal.ThrowExceptionForHR(result);
            return Marshal.PtrToStringUni(path) ?? throw new IOException("Windows Downloads folder is unavailable.");
        }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);

    public void Dispose() { Volatile.Write(ref _disposed, true); _request?.Cancel(); _request = null; _download?.Cancel(); Changed = null; }
}
