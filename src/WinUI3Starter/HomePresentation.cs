using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

/// <summary>向首页提供可展示的账号资料，不包含原始凭证。</summary>
internal sealed class HomeProfileView
{
    public HomeProfileView(PassportBindingView binding, PublicProfile profile)
    {
        Name = string.IsNullOrWhiteSpace(profile.Nickname) ? "HoYoLAB 账号" : profile.Nickname;
        Id = $"HoYoLAB ID {profile.HoyolabId}";
        if (Uri.TryCreate(profile.AvatarUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https")
        {
            // CDN 缩略图转换可能强制使用 WebP。读取原图可兼容缺少该解码器的 Windows。
            if (uri.IdnHost == "upload-os-bbs.hoyolab.com" && uri.Query.Contains("x-oss-process", StringComparison.OrdinalIgnoreCase))
                uri = new(uri.GetLeftPart(UriPartial.Path));
            Avatar = HomeGameView.Image(uri, 224);
        }
        var status = binding.CredentialStatus;
        bool complete = status.Stoken && status.Ltoken && status.CookieToken;
        Credential = complete ? "凭证齐全" : "凭证不完整";
        CredentialGlyph = complete ? "\uE73E" : "\uE7BA";
        CredentialInk = HomeGameView.Brush(complete ? 0x126821u : 0x885100u);
        CredentialFill = HomeGameView.Brush(complete ? 0xD9EFE0u : 0xFAEBCD);
        ExchangedAt = status.ExchangedAt?.ToOffset(TimeSpan.FromHours(8))
            .ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) ?? "暂无交换记录";
    }

    public string Name { get; }
    public string Id { get; }
    public BitmapImage? Avatar { get; }
    public string Credential { get; }
    public string CredentialGlyph { get; }
    public Brush CredentialInk { get; }
    public Brush CredentialFill { get; }
    public string ExchangedAt { get; }
}

/// <summary>把上游的真实状态转换为两套首页共用的文本、进度和视觉资源。</summary>
internal sealed class HomeGameView
{
    public HomeGameView(Game game, HomeGame? value, bool bound, bool loading)
    {
        var theme = game switch
        {
            Game.Genshin => ("原神", "原粹树脂", "Genshin", 0x2CA8AEu, 0xE6F5F7u, 0xD3EBF5u, 0xDDF0EFu, 290, 474),
            Game.StarRail => ("崩坏：星穹铁道", "开拓力", "StarRail", 0x637FF3u, 0xE8EDFCu, 0xD4DEFCu, 0xE3E8FBu, 162, 464),
            _ => ("绝区零", "电量", "Zenless", 0xDB9E4Au, 0xF4F0EDu, 0xF3E5D9u, 0xF2E8DDu, 264, 477),
        };
        (Title, Resource, _, _, _, _, _, BannerWidth, FusedWidth) = theme;
        Logo = Image(new($"ms-appx:///Assets/Home/{theme.Item3}Logo.png"));
        Banner = Image(new($"ms-appx:///Assets/Home/{theme.Item3}Banner.png"));
        EnergyIcon = Image(new($"ms-appx:///Assets/Home/Energy{theme.Item3}.png"));
        Accent = Brush(theme.Item4);
        Tint = Brush(theme.Item5);
        FusedTint = Brush(theme.Item6);
        PortraitTint = Brush(theme.Item7);
        LevelTint = Brush(theme.Item4, 58);
        var note = value?.Stamina;
        Current = note?.Current?.ToString(CultureInfo.InvariantCulture) ?? "—";
        Maximum = note?.Maximum is { } max ? $"/ {max}" : "";
        var percent = note?.Current is { } current && note.Maximum is > 0
            ? Math.Clamp((double)current / note.Maximum.Value, 0, 1) : 0;
        BarWidth = 418 * percent;
        FusedBarWidth = 420 * percent;
        Recovery = loading ? "读取中…" : !bound ? "未绑定游戏角色" : note is null ? "暂时无法读取" :
            note.Current >= note.Maximum ? "已回满" :
            TimeSpan.TryParseExact(note.RecoveryRemaining, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var remaining)
                ? $"{(int)remaining.TotalHours}小时{remaining.Minutes:00}分后回满" : note.State;
        // SDK 返回累计小时数。游戏恢复时间超过一天时仍应按总小时数显示。
        if (note is { State: "恢复中" } && Recovery == note.State)
        {
            var parts = note.RecoveryRemaining.Split(':');
            if (parts.Length == 3 && int.TryParse(parts[0], out int hours) && int.TryParse(parts[1], out int minutes))
                Recovery = $"{hours}小时{minutes:00}分后回满";
        }
        var signed = value?.Signed;
        Signed = signed switch { true => "已签到", false => "待签到", null => loading ? "读取中" : "暂无状态" };
        SignInk = Brush(signed switch { true => 0x146A21u, false => 0x935300u, _ => 0x53627Au });
        SignFill = Brush(signed switch { true => 0xD8EDDEu, false => 0xF8ECD7u, _ => 0xE7ECF6u });
        var companion = value?.Companion;
        Companion = companion is null ? (loading ? "读取中…" : "暂无状态") :
            $"{companion.Name} · {(companion.Today ? "已陪伴" : companion.Available ? "待陪伴" : "暂不可陪伴")}";
        CompanionInk = Brush(companion is null ? 0x53627Au : companion.Today ? 0x36517Bu : 0x935300u);
        Portraits = value?.Showcase?.Select(character => new HomeCharacterView(character, PortraitTint, LevelTint)).ToArray() ?? [];
        ShowcaseStatus = loading ? "正在读取角色展柜…" : !bound ? "未绑定游戏角色" :
            value?.Showcase is null ? "角色展柜暂不可用" : "暂无公开角色";
    }

    public string Title { get; }
    public string Resource { get; }
    public BitmapImage? Logo { get; }
    public BitmapImage? Banner { get; }
    public BitmapImage? EnergyIcon { get; }
    public int BannerWidth { get; }
    public int FusedWidth { get; }
    public int FusedInnerWidth => FusedWidth - 2;
    public Brush Accent { get; }
    public Brush Tint { get; }
    public Brush FusedTint { get; }
    public Brush PortraitTint { get; }
    public Brush LevelTint { get; }
    public string Current { get; }
    public string Maximum { get; }
    public string Recovery { get; }
    public double BarWidth { get; }
    public double FusedBarWidth { get; }
    public string Signed { get; }
    public Brush SignInk { get; }
    public Brush SignFill { get; }
    public string Companion { get; }
    public Brush CompanionInk { get; }
    public HomeCharacterView[] Portraits { get; }
    public string ShowcaseStatus { get; }
    public Visibility Empty => Portraits.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    internal static SolidColorBrush Brush(uint rgb, byte alpha = 255) => new(Color.FromArgb(
        alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    internal static BitmapImage? Image(Uri? uri, int width = 0) =>
        uri is null ? null : new BitmapImage(uri) { DecodePixelWidth = width };
}

internal sealed class HomeCharacterView(HomeCharacter character, Brush tint, Brush levelTint)
{
    public string Name => character.Name;
    public string Level => character.Level is { } level ? $"Lv.{level}" : "等级未知";
    public BitmapImage? Portrait { get; } = CreatePortrait(character);
    public Brush Tint => tint;
    public Brush LevelTint => levelTint;

    private static BitmapImage? CreatePortrait(HomeCharacter character)
    {
        if (character.PortraitData is not { Length: > 0 } data) return HomeGameView.Image(character.Portrait, 224);
        var image = new BitmapImage { DecodePixelWidth = 224 };
        _ = LoadPortraitAsync(image, data, character.Portrait);
        return image;
    }

    private static async Task LoadPortraitAsync(BitmapImage image, byte[] data, Uri? fallback)
    {
        // 头像已经在后台下载。按卡片所需大小解码，供两个版式复用。
        try
        {
            using var buffer = new MemoryStream(data, writable: false);
            using var stream = buffer.AsRandomAccessStream();
            await image.SetSourceAsync(stream);
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException)
        {
            image.UriSource = fallback;
        }
    }
}
