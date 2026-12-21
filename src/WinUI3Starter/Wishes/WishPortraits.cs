using System.IO;
using System.Text.Json;
using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static WinUI3Starter.Wishes.WishAnalysis;

namespace WinUI3Starter.Wishes;

/// <summary>头像、武器图和名称按物品 ID 在已有素材库解析，抽卡结果本身始终来自记录。</summary>
internal sealed class WishPortraits
{
    internal static Lazy<WishPortraits> Shared { get; } = new(() => new());
    private static readonly string Root = ResourceLibrary.Root;
    private static readonly string Vendor = Path.Combine(Root, "PanelEngine", "vendor");
    private readonly Dictionary<(Game Game, string Id), string> _names = [];
    private readonly Dictionary<(Game Game, string Id), int> _ranks = [];
    private readonly Dictionary<(Game Game, string Name), string?> _idsByName = [];

    private WishPortraits()
    {
        var manifest = Read(Path.Combine(Root, "Assets", "Characters", "manifest.json")).Field("games");
        foreach (var (game, code) in new[] { (Game.Genshin, "gs"), (Game.StarRail, "sr") })
        {
            Index(game, manifest.Field(code));
            Index(game, Read(Path.Combine(Vendor, "miao-plugin", "resources", "meta-" + code, "character", "data.json")));
            var directory = Path.Combine(Vendor, "miao-plugin", "resources", "meta-" + code, "weapon");
            if (Directory.Exists(directory))
                foreach (var path in Directory.EnumerateFiles(directory, "data.json", SearchOption.AllDirectories))
                    Index(game, Read(path));
        }
        Index(Game.ZenlessZoneZero, Read(Path.Combine(Root, "Assets", "GameData", "ZenlessNames.json")));
        foreach (var name in new[] { "BangbooId2Data.json", "WeaponId2Data.json", "PartnerId2Data.json" })
            Index(Game.ZenlessZoneZero, Read(Path.Combine(Vendor, "zzz-plugin", "map", name)));
    }

    private void Index(Game game, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return;
        foreach (var item in data.EnumerateObject())
        {
            var name = item.Value.Text("name") ?? item.Value.Text("Name") ?? item.Value.Text("CHS");
            var id = item.Value.Text("id") ?? item.Name;
            if (id.Length == 0 || !id.All(char.IsAsciiDigit)) continue;
            if (name is { Length: > 0 })
            {
                _names.TryAdd((game, id), name);
                if (!_idsByName.TryAdd((game, name), id) && _idsByName[(game, name)] != id)
                    _idsByName[(game, name)] = null;
            }
            var rank = game == Game.ZenlessZoneZero
                ? (item.Value.Text("Rarity") ?? item.Value.Text("rank")) switch
                {
                    "S" or "4" => 5, "A" or "3" => 4, "B" or "2" => 3, _ => 0,
                }
                : (item.Value.Text("star") ?? item.Value.Text("rank")) switch
                {
                    "5" => 5, "4" => 4, "3" => 3, _ => 0,
                };
            if (rank > 0) _ranks.TryAdd((game, id), rank);
        }
    }

    private static JsonElement Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.Clone();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return default;
        }
    }

    internal string Name(Game game, WishPull pull) => _names.GetValueOrDefault((game, pull.ItemId)) ??
        (pull.Name.Length > 0 ? pull.Name : pull.ItemId.Length > 0 ? $"物品 {pull.ItemId}" : "未知物品");

    internal int? Rank(Game game, string id) => _ranks.TryGetValue((game, id), out var rank) ? rank : null;

    internal Uri? Resolve(Game game, WishPull pull)
    {
        var id = pull.ItemId;
        if (id.Length == 0)
        {
            // 游戏内旧版记录有时只带官方名称。仅在本地找到唯一同名条目时匹配。
            id = _idsByName.GetValueOrDefault((game, pull.Name)) ?? "";
        }
        if (id.Length > 0 && id.All(char.IsAsciiDigit))
        {
            var code = game is Game.Genshin ? "gs" : game is Game.StarRail ? "sr" : "zzz";
            var candidates = game == Game.ZenlessZoneZero
                ? new[] { $"Assets/PanelMedia/zzz/bangboo/bangboo-{id}.png", $"Assets/PanelMedia/zzz/wish/avatar-{id}.png",
                    $"Assets/PanelMedia/zzz/wish/weapon-{id}.png" }
                : [$"Assets/Characters/{code}/{id}/face.png", $"Assets/PanelMedia/{code}/weapons/{id}.png"];
            var path = candidates.FirstOrDefault(asset => File.Exists(Path.Combine(Root, asset)));
            if (path is not null) return ResourcePackStore.Image(path);
        }
        return Image(pull.Icon) is { } icon ? new(icon) : null;
    }
}

internal sealed class WishRecordView
{
    private static readonly SolidColorBrush GoldFill = Color(0xF6DDA8);
    private static readonly SolidColorBrush GoldInk = Color(0x70480B);
    private static readonly SolidColorBrush PurpleFill = Color(0xDED1F8);
    private static readonly SolidColorBrush PurpleInk = Color(0x5D3D89);
    private static readonly SolidColorBrush BlueFill = Color(0xD0E2F9);
    private static readonly SolidColorBrush BlueInk = Color(0x2B527B);

    internal WishRecordView(WishRow record, Game game, int? limit, WishPortraits portraits)
    {
        Record = record;
        _zenless = game == Game.ZenlessZoneZero;
        var pull = record.Pull;
        Name = portraits.Name(game, pull);
        _portraitUri = new(() => portraits.Resolve(game, pull));
        Badge = pull.Rank == 5 ? pull.IsUp switch
        {
            true => "当期 UP", false => "非当期 UP", _ when _zenless => "S 级", _ => "",
        } : "";
        Rank = game == Game.ZenlessZoneZero ? pull.Rank switch { 5 => "S 级", 4 => "A 级", _ => "B 级" } : $"{pull.Rank} 星";
        Progress = record.Interval is { } count && limit is > 0 ? Math.Min(100, 100.0 * count / limit.Value) : 0;
    }

    private readonly Lazy<Uri?> _portraitUri;
    private readonly bool _zenless;
    private BitmapImage? _portrait;
    internal WishRow Record { get; }
    public string Name { get; }
    public string Badge { get; }
    public string Rank { get; }
    private double Progress { get; }
    internal double ProgressFraction => Progress / 100;
    public ImageSource? Portrait => _portraitUri.Value is not { } uri ? null : _portrait ??= new()
    {
        DecodePixelWidth = 192,
        UriSource = uri,
    };
    public Visibility PortraitVisibility => _portraitUri.Value is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BadgeVisibility => Badge.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ProgressVisibility => Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Position => Record.Number > 0 ? $"第 {Record.Number} 抽" : "";
    public string ShortPosition => Record.Number > 0 ? $"#{Record.Number}" : "—";
    public string Time => Record.Pull.Time?.ToString("yyyy-MM-dd HH:mm:ss") ?? "";
    public string Interval => Record.Interval is { } value ? $"{(Record.Complete ? "" : "≥ ")}{value} 抽" : "—";
    public SolidColorBrush BadgeFill => Record.Pull.IsUp == true || Badge == "S 级" ? GoldFill : BlueFill;
    public SolidColorBrush BadgeInk => Record.Pull.IsUp == true || Badge == "S 级" ? GoldInk : BlueInk;
    public SolidColorBrush RankFill => Record.Pull.Rank switch { 5 => GoldFill, 4 when !_zenless => PurpleFill, _ => BlueFill };
    public SolidColorBrush RankInk => Record.Pull.Rank switch { 5 => GoldInk, 4 when !_zenless => PurpleInk, _ => BlueInk };
    public SolidColorBrush PortraitFill => BlueFill;

    private static SolidColorBrush Color(uint rgb) =>
        new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
