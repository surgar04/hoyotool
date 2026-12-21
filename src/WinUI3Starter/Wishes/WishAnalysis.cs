using System.Globalization;
using System.IO;
using System.Text.Json;
using HadalBot.HoYoLab;

namespace WinUI3Starter.Wishes;

internal sealed record WishPool(string Code, string Label, int? Limit, bool Additional = false, string? OfficialType = null);
internal sealed record WishPull(string Id, string Name, string ItemId, string ItemType, int Rank, DateTime? Time,
    bool? IsUp, string? Icon, string Segment = "");
internal sealed record WishRow(WishPull Pull, int Number, int? Interval, bool Complete, int? Previous);
internal sealed record WishSummary(int Count, IReadOnlyList<WishRow> Rows, IReadOnlyList<WishRow> Gold,
    int? Pity, bool PityIsMinimum, bool SummaryOnly = false)
{
    internal int[] Intervals { get; } = Gold.Where(row => row.Complete && row.Interval.HasValue)
        .Select(row => row.Interval!.Value).ToArray();
}

internal static class WishCatalog
{
    private static readonly WishPool[] Genshin =
    [
        new("301", "角色活动", 90), new("302", "武器活动", 80), new("200", "常驻", 90),
        new("500", "集录 / 溯光", 90), new("100", "新手", null, true),
    ];
    private static readonly WishPool[] StarRail =
    [
        new("11", "角色活动", 90, OfficialType: "GachaType_AvatarUp"),
        new("12", "光锥活动", 80, OfficialType: "GachaType_EquipmentUp"),
        new("1", "群星", 90, OfficialType: "GachaType_Standard"),
        new("2", "始发", 50, OfficialType: "GachaType_Newbie"),
        new("21", "联动角色", 90, true, "GachaType_CollabAvatarUp"),
        new("22", "联动光锥", 80, true, "GachaType_CollabEquipmentUp"),
    ];
    private static readonly WishPool[] Zenless =
    [
        new("GACHA_TYPE_CHARACTER_UP", "独家频段", 90), new("GACHA_TYPE_WEAPON_UP", "音擎频段", 80),
        new("GACHA_TYPE_PERMANENT", "常驻频段", 90), new("GACHA_TYPE_BANGBOO", "邦布频段", 80),
        new("GACHA_TYPE_CHARACTER_RETURN", "独家重映", 90, true),
        new("GACHA_TYPE_WEAPON_RETURN", "音擎回响", 80, true),
    ];

    internal static IReadOnlyList<WishPool> For(Game game) => game switch
    {
        Game.Genshin => Genshin,
        Game.StarRail => StarRail,
        _ => Zenless,
    };

    internal static string Canonical(Game game, string code) => (game, code) switch
    {
        (Game.Genshin, "400") => "301",
        (Game.ZenlessZoneZero, "2" or "101") => "GACHA_TYPE_CHARACTER_UP",
        (Game.ZenlessZoneZero, "3") => "GACHA_TYPE_WEAPON_UP",
        (Game.ZenlessZoneZero, "1" or "100") => "GACHA_TYPE_PERMANENT",
        (Game.ZenlessZoneZero, "5" or "300") => "GACHA_TYPE_BANGBOO",
        (Game.ZenlessZoneZero, "102") => "GACHA_TYPE_CHARACTER_RETURN",
        (Game.ZenlessZoneZero, "103") => "GACHA_TYPE_WEAPON_RETURN",
        _ => code,
    };

    internal static string Verb(Game game) => game switch
    {
        Game.Genshin => "祈愿", Game.StarRail => "跃迁", _ => "调频",
    };
}

internal static class WishAnalysis
{
    /// <summary>首金和断档后的首金只提供可见抽数下限。每个完整出金区间包含本次出金的一抽。</summary>
    internal static WishSummary Build(IReadOnlyList<WishPull> records)
    {
        var ordered = records.OrderBy(row => row.Time).ThenBy(row => ulong.Parse(row.Id, CultureInfo.InvariantCulture));
        var rows = new List<WishRow>(records.Count);
        var gold = new List<WishRow>();
        string? segment = null;
        int? previous = null;
        var consecutive = 0;
        foreach (var pull in ordered)
        {
            if (pull.Segment != segment)
            {
                segment = pull.Segment;
                previous = null;
                consecutive = 0;
            }
            consecutive++;
            var number = rows.Count + 1;
            var row = new WishRow(pull, number, pull.Rank == 5 ? consecutive : null, pull.Rank == 5 && previous.HasValue, previous);
            rows.Add(row);
            if (pull.Rank != 5) continue;
            gold.Add(row);
            previous = number;
            consecutive = 0;
        }
        rows.Reverse();
        gold.Reverse();
        return new(records.Count, rows, gold, rows.Count == 0 ? null : consecutive, previous is null);
    }

    internal static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    internal static string? Text(this JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetRawText(), _ => null,
    };

    internal static string? Text(this JsonElement value, string key) => value.Field(key).Text();

    internal static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    internal static bool? Flag(this JsonElement value, string key) => value.Field(key).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null,
    };

    internal static string? Image(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 &&
        (uri.IdnHost.EndsWith(".hoyoverse.com", StringComparison.OrdinalIgnoreCase) ||
         uri.IdnHost.EndsWith(".hoyolab.com", StringComparison.OrdinalIgnoreCase)) ? uri.AbsoluteUri : null;

    internal static WishPull ReadPull(JsonElement row, Game game, bool gameClientFormat = false)
    {
        var id = row.Text("id");
        var rarity = (row.Text("rarity") ?? row.Text("rank_type"))?.ToUpperInvariant();
        // 绝区零游戏内记录与 UIGF 使用数字 2/3/4，HoYoLAB 调频记录使用 B/A/S。
        if (game == Game.ZenlessZoneZero && gameClientFormat && row.Text("rarity") is null)
            rarity = rarity switch { "2" => "B", "3" => "A", "4" => "S", _ => rarity };
        var rank = rarity switch
        {
            "5" or "S" => 5, "4" or "A" => 4, "3" or "B" => 3,
            _ when gameClientFormat => WishPortraits.Shared.Value.Rank(game, row.Text("item_id") ?? "") ?? 0,
            _ => 0,
        };
        var time = row.Text("time");
        if (time is null && row.Field("date") is { ValueKind: JsonValueKind.Object } date)
        {
            var parts = new[] { "year", "month", "day", "hour", "minute", "second" }
                .Select(key => date.Text(key)).ToArray();
            if (parts.Take(3).All(part => !string.IsNullOrEmpty(part)))
                time = $"{parts[0]}-{parts[1]!.PadLeft(2, '0')}-{parts[2]!.PadLeft(2, '0')} " +
                    $"{(parts[3] ?? "0").PadLeft(2, '0')}:{(parts[4] ?? "0").PadLeft(2, '0')}:{(parts[5] ?? "0").PadLeft(2, '0')}";
        }
        if (id is null || !ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _) || rank == 0 ||
            !DateTime.TryParseExact(time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime))
            throw new InvalidDataException("记录缺少有效的抽卡 ID、稀有度或时间。");

        return new(id, row.Text("name") ?? row.Text("item_name") ?? "", row.Text("item_id") ?? "",
            row.Text("item_type") ?? "", rank, dateTime, row.Flag("is_up"),
            Image(row.Text("icon") ?? row.Text("item_icon") ?? row.Text("icon_url")));
    }
}
