using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUI3Starter.Calculations;

namespace WinUI3Starter;

internal sealed record CharacterPanelRoute(DashboardShell Shell, ShowcaseCharacterView Character);
internal sealed record PanelDisplaySkill(string Name, string Level, BitmapImage? Image)
{
    public Visibility Fallback => Image is null ? Visibility.Visible : Visibility.Collapsed;
}
internal sealed record PanelDisplayStat(string Name, string Value, string Glyph)
{
    public Uri? Icon { get; } = PanelPictures.StatIcon(Name);
    public Visibility ShowFallback => Icon is null ? Visibility.Visible : Visibility.Collapsed;
}
internal sealed record PanelDisplayDamage(string Name, string Critical, string Average);
internal sealed record PanelDisplayGear(string Slot, string Name, BitmapImage? Image, string Level,
    string Grade, string Score, string Main, string MainValue, IReadOnlyList<PanelDisplayStat> Substats);

/// <summary>将三款游戏的官方详情和计算结果转成屏幕与分享图共用的显示数据。</summary>
internal sealed record CharacterPanelView(
    string Name, string Level, string Element, string Path, string Rank, BitmapImage? Portrait,
    IReadOnlyList<PanelDisplaySkill> Skills, IReadOnlyList<PanelDisplayStat> Stats,
    string DamageTarget, IReadOnlyList<PanelDisplayDamage> Damages, string DamageStatus, string DamageSource,
    string WeaponKind, string WeaponName, string WeaponMeta, BitmapImage? WeaponImage,
    string Grade, string Score, string Hits, string EquipmentKind, string MissingSlots,
    IReadOnlyList<PanelDisplayGear> Pieces)
{
    // 游戏装备类别共用独立图标，装备本身仍使用对应的官方资源图。
    public Uri EquipmentIcon => Iconography.AssetUri(EquipmentKind switch
    {
        "圣遗物" => "equipment-artifact",
        "遗器" => "equipment-relic",
        _ => "equipment-disc",
    });
    public Visibility ShowDamage => Damages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ShowDamageStatus => Damages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowMissing => MissingSlots.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowElement => Element.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowPath => Path.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    // 绝区零官方长幅立绘完整适配，防止横向裁剪把人物主体留在报告之外。
    public Stretch PortraitStretch => EquipmentKind == "驱动盘" ? Stretch.Uniform : Stretch.UniformToFill;
    public AlignmentX PortraitAlignmentX => EquipmentKind == "驱动盘" ? AlignmentX.Center : AlignmentX.Right;
    public AlignmentY PortraitAlignmentY => EquipmentKind == "驱动盘" ? AlignmentY.Center : AlignmentY.Top;
    public Uri? ElementIcon { get; } = PanelPictures.StatIcon(Element);
    public Brush ElementColor { get; } = UiPalette.Brush(Element switch
    {
        "冰" => 0x20A7E5, "火" => 0xCC5B45, "风" => 0x288F80, "雷" or "电" => 0x7956BD, _ => 0x516388,
    });
}

internal static class CharacterPanelPresenter
{
    private const string Unknown = "—";
    private static readonly Lazy<Dictionary<string, string>> ZenlessWeapons = new(() => ZenlessNames("WeaponId2Data", "Name"));
    private static readonly Lazy<Dictionary<string, string>> ZenlessSets = new(() => ZenlessNames("SuitData", "name"));
    private static readonly string[] GenshinSlots = ["生之花", "死之羽", "时之沙", "空之杯", "理之冠"];
    private static readonly string[] RailSlots = ["头部", "手部", "躯干", "脚部", "位面球", "连结绳"];
    private static readonly string[] ZenlessSlots = ["1号位", "2号位", "3号位", "4号位", "5号位", "6号位"];

    // 元素、命途与职业使用官方 ID。缺失值留空或用横线呈现，不将未知字段当成数值零。
    internal static CharacterPanelView Create(ShowcaseCharacterView selection, CharacterPanelInput input,
        CharacterPanelCalculation? calculation, string? calculatorError)
    {
        var game = input.Game;
        var gs = game == PanelGame.Genshin;
        var sr = game == PanelGame.StarRail;
        var detail = input.Detail;
        var profile = gs ? Field(detail, "base") : detail;
        var weapon = Field(detail, sr ? "equip" : "weapon");
        var localGame = gs ? "gs" : sr ? "sr" : "zzz";
        var modelId = calculation?.CharacterId > 0 ? calculation.CharacterId.ToString(CultureInfo.InvariantCulture) : selection.Id;
        var characterFolder = $"{localGame}/characters/{modelId}";
        var element = selection.Element;
        var path = gs ? Text(weapon, "type_name") ?? "" : sr ? RailPath(Int(detail, "base_type")) : ZenlessPath(Int(detail, "avatar_profession"));
        var rank = Int(profile, gs ? "actived_constellation_num" : "rank");
        var weaponId = Text(weapon, "id");
        var weaponName = Text(weapon, "name") ?? Text(weapon, "name_mi18n");
        if (!gs && !sr && weaponId is not null && ZenlessWeapons.Value.TryGetValue(weaponId, out var localizedWeapon))
            weaponName = localizedWeapon;
        var refine = Int(weapon, gs ? "affix_level" : sr ? "rank" : "star");
        var weaponRank = gs ? "精炼" : sr ? "叠影" : "改装";
        var weaponMeta = string.Join(" · ", new[] { Level(Int(weapon, "level"), false),
            refine is { } value ? $"{weaponRank} {value}" : "" }.Where(part => part.Length > 0));

        var score = calculation?.Score?.Value;
        var damage = calculation?.Damage?.Value;
        var damageRows = damage?.Damages.Select(row => new PanelDisplayDamage(row.Title,
            !gs && !sr && row.Critical == 0 && row.Average > 0 ? Unknown : Format(row.Critical), Format(row.Average))).ToArray() ?? [];
        var detailIssue = damage?.Notes.FirstOrDefault();
        var damageStatus = calculation?.Damage?.Error ?? detailIssue ?? calculatorError ?? "暂无伤害结果";
        var damageTarget = damage?.EnemyLevel is { } enemyLevel ? $"{damage.EnemyName} · Lv.{enemyLevel}" :
            damage?.RuleType switch { "estimate" => "伤害估算", "reference" => "参考倍率", _ => "" };
        var damageSource = damage?.RuleAuthor is { Length: > 0 } author ? $"规则：{author}  ·  数据来源：HoYoLAB" :
            damageRows.Length > 0 ? "绝区零兼容规则  ·  数据来源：HoYoLAB" : "数据来源：HoYoLAB";
        var equipment = BuildEquipment(detail, game, localGame, score);
        var portrait = PanelPictures.Create(460,
            PanelPictures.Local($"{characterFolder}/portrait.png"),
            !gs && !sr ? PanelPictures.Official(Text(detail, "role_vertical_painting_url")) : null,
            PanelPictures.Local($"{localGame}/characters/{selection.Id}/portrait.png"),
            PanelPictures.Official(Text(profile, "figure_path") ?? Text(profile, "image") ?? Text(profile, "role_square_url")),
            PanelPictures.Official(Text(profile, "icon"))) ?? selection.Portrait;

        return new(selection.Name, Level(Int(profile, "level") ?? selection.Level), element, path,
            rank is { } r ? $"{(gs ? "命座" : sr ? "星魂" : "影画")} {r}" : "", portrait,
            BuildSkills(detail, game, characterFolder), BuildStats(detail, game, element, calculation), damageTarget,
            damageRows, damageStatus, damageSource, gs ? "武器" : sr ? "光锥" : "音擎",
            weaponName ?? "暂无装备数据", weaponMeta,
            PanelPictures.Create(130, PanelPictures.Local($"{localGame}/weapons/{weaponId}.png"), PanelPictures.Official(Text(weapon, "icon"))),
            score?.ScoreClass ?? Unknown, score is null ? Unknown : $"{score.TotalScore:0.0}分",
            score?.TotalHits.ToString(CultureInfo.InvariantCulture) ?? Unknown,
            gs ? "圣遗物" : sr ? "遗器" : "驱动盘", equipment.Missing, equipment.Pieces);
    }

    private static IReadOnlyList<PanelDisplaySkill> BuildSkills(JsonElement detail, PanelGame game, string folder)
    {
        var skills = Items(Field(detail, "skills")).ToArray();
        if (game == PanelGame.ZenlessZoneZero)
            return skills.Where(s => Int(s, "level") is not null).Select(skill =>
            {
                var type = Int(skill, "skill_type");
                var (title, icon) = type switch
                {
                    0 => ("普攻", "basic"), 1 => ("闪避", "dodge"), 2 => ("支援", "assist"),
                    3 => ("特殊", "special"), 4 => ("连携", "chain"), 5 => ("连携", "chain"),
                    6 => ("核心技", "core"), _ => ("技能", "core"),
                };
                return new PanelDisplaySkill(title, Text(skill, "level") ?? Unknown,
                    PanelPictures.Create(62, PanelPictures.Local($"zzz/skills/{icon}.png")));
            }).ToArray();

        string[] names = game == PanelGame.Genshin ? ["普攻", "战技", "爆发"] : ["普攻", "战技", "终结技", "天赋"];
        var active = skills.Where(skill => Int(skill, "skill_type") == 1).ToArray();
        return names.Select((name, index) =>
        {
            var skill = game == PanelGame.Genshin ? active.ElementAtOrDefault(index) :
                skills.FirstOrDefault(s => Text(s, "point_id")?.EndsWith($"00{index + 1}", StringComparison.Ordinal) == true);
            var level = Text(skill, "level");
            var url = Text(skill, "icon") ?? Text(skill, "item_url");
            return new PanelDisplaySkill(name, level ?? Unknown, PanelPictures.Create(70,
                PanelPictures.Local($"{folder}/{"aeqt"[index]}.png"), PanelPictures.Official(url)));
        }).ToArray();
    }

    private static IReadOnlyList<PanelDisplayStat> BuildStats(JsonElement detail, PanelGame game, string element,
        CharacterPanelCalculation? calculation)
    {
        var gs = game == PanelGame.Genshin;
        var list = Items(Field(detail, gs ? "selected_properties" : "properties")).ToArray();
        if (game == PanelGame.ZenlessZoneZero)
            return list.Select(x => new PanelDisplayStat(ZenlessStat(Int(x, "property_id"), Text(x, "property_name")),
                Text(x, "final") ?? Text(x, "base") ?? Unknown, Glyph(Text(x, "property_name") ?? ""))).ToArray();

        int elementId = (gs, element) switch
        {
            (true, "火") => 40, (true, "雷") => 41, (true, "水") => 42, (true, "草") => 43,
            (true, "风") => 44, (true, "岩") => 45, (true, "冰") => 46,
            (false, "物理") => 12, (false, "火") => 14, (false, "冰") => 16, (false, "雷") => 18,
            (false, "风") => 20, (false, "量子") => 22, (false, "虚数") => 24, _ => -1,
        };
        var elementName = element.Length == 0 ? "属性伤害" : $"{element}伤加成";
        (string Name, string Key, int Id, bool Percent)[] rows = gs
            ? [("生命值", "hp", 2000, false), ("攻击力", "atk", 2001, false), ("防御力", "def", 2002, false),
                ("元素精通", "mastery", 28, false), ("暴击率", "cpct", 20, true), ("暴击伤害", "cdmg", 22, true),
                ("元素充能效率", "recharge", 23, true), (elementName, "dmg", elementId, true)]
            : [("生命值", "hp", 1, false), ("攻击力", "atk", 2, false), ("防御力", "def", 3, false),
                ("速度", "speed", 4, false), ("暴击率", "cpct", 5, true), ("暴击伤害", "cdmg", 6, true),
                (elementName, "dmg", elementId, true), ("效果命中", "effPct", 10, true),
                ("效果抵抗", "effDef", 11, true), ("治疗加成", "heal", 7, true),
                ("能量恢复", "recharge", 9, true), ("击破特攻", "stance", 58, true)];
        return rows.Select(row =>
        {
            var raw = list.FirstOrDefault(stat => Int(stat, "property_type") == row.Id || row.Id == 58 && Int(stat, "property_type") == 59);
            string value = Text(raw, "final") ?? Text(raw, "value") ?? Unknown;
            // 喵喵的属性来自同一份装备与面板规则，充能基准则保留官方详情中的总值。
            if (row.Key != "recharge" && calculation?.Attributes.TryGetValue(row.Key, out var derived) == true)
                value = row.Percent ? $"{derived:0.0}%" : Format(derived);
            return new PanelDisplayStat(row.Name, value, Glyph(row.Name));
        }).ToArray();
    }

    private static (PanelDisplayGear[] Pieces, string Missing) BuildEquipment(JsonElement detail, PanelGame game,
        string localGame, PanelEquipmentScore? score)
    {
        var gs = game == PanelGame.Genshin;
        var sr = game == PanelGame.StarRail;
        var slots = gs ? GenshinSlots : sr ? RailSlots : ZenlessSlots;
        var source = gs || sr ? Items(Field(detail, "relics")).Concat(Items(Field(detail, "ornaments"))) : Items(Field(detail, "equip"));
        var equipped = source.Where(item => Int(item, gs || sr ? "pos" : "equipment_type") is > 0)
            .ToLookup(item => Int(item, gs || sr ? "pos" : "equipment_type")!.Value);
        var pieces = new List<PanelDisplayGear>(slots.Length);
        var missing = new List<string>();
        for (int position = 1; position <= slots.Length; position++)
        {
            var slot = slots[position - 1];
            var item = equipped[position].FirstOrDefault();
            if (item.ValueKind != JsonValueKind.Object)
            {
                missing.Add($"{slot} · 暂无数据");
                continue;
            }
            var scored = score?.Pieces.FirstOrDefault(piece => piece.Position == position);
            var id = Text(item, "id");
            var name = Text(item, "name") ?? scored?.Name ?? slot;
            if (!gs && !sr && Text(Field(item, "equip_suit"), "suit_id") is { } suitId)
                name = ZenlessSets.Value.GetValueOrDefault(suitId, name);
            var rawMain = gs || sr ? Field(item, "main_property") : Items(Field(item, "main_properties")).FirstOrDefault();
            var rawSubstats = Items(Field(item, gs ? "sub_property_list" : "properties"));
            var mainName = scored?.Main.Title ?? RawTitle(rawMain, game);
            var mainValue = scored?.Main.Value ?? RawValue(rawMain);
            var substats = scored is null ? rawSubstats.Select(sub => new PanelDisplayStat(RawTitle(sub, game), Signed(RawValue(sub)), Glyph(RawTitle(sub, game)))).ToArray() :
                scored.Attributes.Select(sub => new PanelDisplayStat(sub.Title, Signed(sub.Value), Glyph(sub.Title))).ToArray();
            var artwork = PanelPictures.Create(115, PanelPictures.Local($"{localGame}/gear/{id}.png"),
                PanelPictures.Official(Text(item, "icon") ?? scored?.Icon));
            pieces.Add(new(slot, name, artwork, Level(Int(item, "level") ?? scored?.Level),
                scored?.ScoreClass ?? Unknown, scored is null ? "" : $"{scored.Score:0.0}", mainName, mainValue, substats));
        }
        return (pieces.ToArray(), string.Join("　/　", missing));
    }

    private static string RawTitle(JsonElement property, PanelGame game)
    {
        if (game == PanelGame.ZenlessZoneZero) return ZenlessStat(Int(property, "property_id"), Text(property, "property_name"));
        int? type = Int(property, "property_type");
        return (game, type) switch
        {
            (PanelGame.Genshin, 2) or (PanelGame.StarRail, 1) => "生命值",
            (PanelGame.Genshin, 3) or (PanelGame.StarRail, 32) => "生命值百分比",
            (PanelGame.Genshin, 5) or (PanelGame.StarRail, 2) => "攻击力",
            (PanelGame.Genshin, 6) or (PanelGame.StarRail, 33) => "攻击力百分比",
            (PanelGame.Genshin, 8) or (PanelGame.StarRail, 3) => "防御力",
            (PanelGame.Genshin, 9) or (PanelGame.StarRail, 34) => "防御力百分比",
            (PanelGame.Genshin, 20) or (PanelGame.StarRail, 5 or 52) => "暴击率",
            (PanelGame.Genshin, 22) or (PanelGame.StarRail, 6 or 53) => "暴击伤害",
            (PanelGame.Genshin, 23) or (PanelGame.StarRail, 9 or 54) => "充能效率",
            (PanelGame.Genshin, 28) => "元素精通",
            (PanelGame.StarRail, 4 or 51) => "速度",
            (PanelGame.StarRail, 11 or 57) => "效果抵抗",
            (PanelGame.StarRail, 10 or 56) => "效果命中",
            (PanelGame.StarRail, 58 or 59) => "击破特攻",
            _ => Text(property, "name") ?? (type is { } id ? $"属性 {id}" : "暂无词条"),
        };
    }

    private static string ZenlessStat(int? id, string? title) => id switch
    {
        1 or 11101 or 11103 => "生命值", 11102 => "生命值百分比",
        2 or 12101 or 12103 => "攻击力", 12102 => "攻击力百分比",
        3 or 13101 or 13103 => "防御力", 13102 => "防御力百分比",
        4 or 12201 or 12202 => "冲击力", 5 or 20101 or 20103 => "暴击率", 6 or 21101 or 21103 => "暴击伤害",
        7 or 31401 => "异常掌控", 8 or 31201 or 31203 => "异常精通", 9 or 23101 or 23103 => "穿透率",
        11 or 30501 or 30502 => "能量自动回复", 19 => "贯穿力", 20 => "肾上腺素自动积蓄",
        21301 => "锐暴伤害", 232 or 23203 => "穿透值", 315 or 31503 => "物理伤害加成",
        316 or 31603 => "火伤加成", 317 or 31703 => "冰伤加成", 318 or 31803 => "电伤加成",
        319 or 31903 => "以太伤害加成", 323 or 32303 => "风伤加成",
        _ => title ?? (id is { } value ? $"属性 {value}" : "暂无词条"),
    };

    private static string Glyph(string stat) => stat switch
    {
        var s when s.Contains("生命") => "\uEB51",
        var s when s.Contains("防御") || s.Contains("抵抗") => "\uE72E",
        var s when s.Contains("速度") => "\uE9FC",
        var s when s.Contains("攻击") => "\uEBE8",
        var s when s.Contains("暴击") => "\uE734",
        var s when s.Contains("充能") || s.Contains("恢复") => "\uE945",
        var s when s.Contains("治疗") => "\uE710",
        _ => "\uE9D9",
    };

    private static string RailPath(int? key) => key switch
    {
        1 => "毁灭", 2 => "巡猎", 3 => "智识", 4 => "同谐", 5 => "虚无", 6 => "存护", 7 => "丰饶", 8 => "记忆", 9 => "欢愉", _ => "",
    };

    internal static string ZenlessPath(int? key) => key switch
    {
        1 => "强攻", 2 => "击破", 3 => "异常", 4 => "支援", 5 => "防护", 6 => "命破", 7 => "锋御", _ => "",
    };

    private static Dictionary<string, string> ZenlessNames(string asset, string field)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(ResourceLibrary.Root, "PanelEngine", "vendor", "zzz-plugin", "map", asset + ".json"));
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.EnumerateObject().Where(entry => Text(entry.Value, field) is not null)
                .ToDictionary(entry => entry.Name, entry => Text(entry.Value, field)!, StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var result) ? result : default;
    private static string? Text(JsonElement value, string key) => Field(value, key) switch
    {
        { ValueKind: JsonValueKind.String } field when field.GetString() is { Length: > 0 } text => text,
        { ValueKind: JsonValueKind.Number } field => field.GetRawText(),
        _ => null,
    };
    private static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static int? Int(JsonElement value, string key) => int.TryParse(Text(value, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
    private static string Level(long? level, bool placeholder = true) => level is { } v ? $"Lv.{v}" : placeholder ? Unknown : "";
    private static string Format(double value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string RawValue(JsonElement value) => Text(value, "final") ?? Text(value, "value") ?? Text(value, "base") ?? Unknown;
    private static string Signed(string value) => value.Length > 0 && char.IsAsciiDigit(value[0]) ? "+" + value : value;
}

internal static class PanelPictures
{
    // 属性图标复用本地规则库中的原始轮廓。没有同义图标的游戏专有属性使用系统符号。
    internal static Uri? StatIcon(string name)
    {
        var key = name switch
        {
            var s when s.Contains("生命") => "hp",
            var s when s.Contains("攻击") => "atk",
            var s when s.Contains("防御") => "def",
            var s when s.Contains("速度") => "speed",
            var s when s.Contains("暴击伤害") => "cdmg",
            var s when s.Contains("暴击率") => "cpct",
            var s when s.Contains("效果命中") => "effPct",
            var s when s.Contains("效果抵抗") => "effDef",
            var s when s.Contains("治疗") => "heal",
            var s when s.Contains("能量") || s.Contains("充能") => "recharge",
            var s when s.Contains("击破") => "stance",
            var s when s.StartsWith("冰", StringComparison.Ordinal) => "ice",
            _ => null,
        };
        return key is null ? null : Local($"stats/{key}.png");
    }

    internal static Uri? Local(string path) => ResourcePackStore.Image($"Assets/PanelMedia/{path}");

    internal static Uri? Official(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;
        return uri.IdnHost.EndsWith(".hoyoverse.com", StringComparison.Ordinal) || uri.IdnHost.EndsWith(".hoyolab.com", StringComparison.Ordinal)
            || uri.IdnHost.EndsWith(".mihoyo.com", StringComparison.Ordinal) ? uri : null;
    }

    internal static BitmapImage? Create(int width, params Uri?[] alternatives)
    {
        var sources = alternatives.OfType<Uri>().Distinct().ToArray();
        if (sources.Length == 0) return null;
        var bitmap = new BitmapImage { DecodePixelWidth = width };
        var index = 0;
        bitmap.ImageFailed += (_, _) => { if (++index < sources.Length) bitmap.UriSource = sources[index]; };
        bitmap.UriSource = sources[index];
        return bitmap;
    }
}
