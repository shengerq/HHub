namespace Hhub.Core;

public sealed record PresetApplication(string SceneId, string Name, string ProcessName);
public sealed record ScenePresetPlan(List<SceneProfile> Profiles, List<SceneRule> Rules, string DailySceneId);

public static class ScenePresets
{
    public const int Version = 1;
    public static IReadOnlyList<PresetApplication> Applications { get; } = Array.AsReadOnly(new[]
    {
        new PresetApplication("music", "QQ 音乐", "QQMusic"),
        new PresetApplication("music", "网易云音乐", "cloudmusic"),
        new PresetApplication("music", "酷狗音乐", "KuGou"),
        new PresetApplication("music", "酷我音乐", "KwMusic"),
        new PresetApplication("music", "Spotify", "Spotify"),
        new PresetApplication("music", "Apple Music", "AppleMusic"),
        new PresetApplication("music", "iTunes", "iTunes"),
        new PresetApplication("music", "foobar2000", "foobar2000"),
        new PresetApplication("music", "MusicBee", "MusicBee"),
        new PresetApplication("music", "AIMP", "AIMP"),
        new PresetApplication("music", "MediaMonkey", "MediaMonkey"),
        new PresetApplication("music", "Audacious", "audacious"),
        new PresetApplication("gaming", "Counter-Strike 2", "cs2"),
        new PresetApplication("gaming", "Apex Legends", "r5apex"),
        new PresetApplication("gaming", "Apex Legends (DX12)", "r5apex_dx12"),
        new PresetApplication("gaming", "无畏契约", "VALORANT-Win64-Shipping"),
        new PresetApplication("gaming", "英雄联盟", "League of Legends"),
        new PresetApplication("gaming", "Dota 2", "dota2"),
        new PresetApplication("gaming", "守望先锋", "Overwatch"),
        new PresetApplication("gaming", "堡垒之夜", "FortniteClient-Win64-Shipping"),
        new PresetApplication("gaming", "绝地求生", "TslGame"),
        new PresetApplication("gaming", "彩虹六号：围攻", "RainbowSix"),
        new PresetApplication("gaming", "使命召唤", "cod"),
        new PresetApplication("gaming", "战地 2042", "BF2042"),
        new PresetApplication("gaming", "命运 2", "destiny2"),
        new PresetApplication("gaming", "Warframe", "Warframe.x64"),
        new PresetApplication("gaming", "火箭联盟", "RocketLeague"),
        new PresetApplication("gaming", "艾尔登法环", "eldenring"),
        new PresetApplication("gaming", "赛博朋克 2077", "Cyberpunk2077"),
        new PresetApplication("gaming", "荒野大镖客 2", "RDR2"),
        new PresetApplication("gaming", "极限竞速：地平线 5", "ForzaHorizon5"),
        new PresetApplication("gaming", "泰拉瑞亚", "Terraria"),
        new PresetApplication("gaming", "星露谷物语", "Stardew Valley"),
        new PresetApplication("gaming", "黑神话：悟空", "b1-Win64-Shipping"),
        new PresetApplication("gaming", "怪物猎人：荒野", "MonsterHunterWilds")
    });

    public static string ProcessName(string application)
    {
        string name = Path.GetFileName(application.Trim().Trim('"'));
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public static string DisplayName(string application) => Applications.FirstOrDefault(item =>
        item.ProcessName.Equals(ProcessName(application), StringComparison.OrdinalIgnoreCase))?.Name ?? application;

    public static ScenePresetPlan Create(IEnumerable<SceneProfile> profiles, IEnumerable<SceneRule> rules)
    {
        var existing = profiles.ToList();
        var result = new List<SceneProfile>();
        var targets = new Dictionary<string, string>();
        foreach (var (id, name) in new[] { ("daily", "日常"), ("music", "音乐"), ("gaming", "游戏") })
        {
            var available = existing.Where(item => !result.Any(chosen => chosen.Id == item.Id));
            var profile = available.FirstOrDefault(item => item.Id == id) ?? available.FirstOrDefault(item => item.Name == name);
            profile ??= new SceneProfile(existing.Concat(result).Any(item => item.Id == id) ? Guid.NewGuid().ToString("N") : id, name);
            targets[id] = profile.Id; result.Add(profile);
        }
        result.AddRange(existing.Where(item => !result.Any(preset => preset.Id == item.Id)));
        var configured = rules.ToList();
        foreach (var app in Applications)
        {
            string id = "preset.v1." + app.SceneId + "." + app.ProcessName.ToLowerInvariant();
            if (configured.Any(rule => rule.Id == id || rule.SceneId is not null
                && ProcessName(rule.Application).Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase))) continue;
            configured.Add(new SceneRule { Id = id, Name = app.Name + " → " + result.First(item => item.Id == targets[app.SceneId]).Name,
                Application = app.ProcessName, Condition = "foreground", Priority = 0, SceneId = targets[app.SceneId] });
        }
        return new(result, configured, targets["daily"]);
    }
}
