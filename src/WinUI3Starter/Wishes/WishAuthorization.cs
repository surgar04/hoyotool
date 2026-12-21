using System.Globalization;
using System.Net;
using HadalBot.HoYoLab;

namespace WinUI3Starter.Wishes;

/// <summary>只保留当前国际服角色读取记录所需的授权参数，统一重建到固定官方端点。</summary>
internal static class WishAuthorization
{
    private const string GenshinHost = "public-operation-hk4e-sg.hoyoverse.com";
    private const string StarRailHost = "public-operation-hkrpg-sg.hoyoverse.com";
    internal const string ZenlessHost = "public-operation-nap-sg.hoyoverse.com";
    private const string HistoryPath = "/common/gacha_record/api/getGachaLog";
    private const string GenshinPath = "/gacha_info/api/getGachaLog";

    internal static string? Normalize(string value, GameRole role)
    {
        value = WebUtility.HtmlDecode(value.Trim());
        if (value.Length > 8192 || !Uri.TryCreate(value, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0)
            return null;

        var host = role.Game switch { Game.Genshin => GenshinHost, Game.StarRail => StarRailHost, _ => ZenlessHost };
        var officialApi = url.IdnHost == host && (url.AbsolutePath == (role.Game == Game.Genshin ? GenshinPath : HistoryPath) ||
            (role.Game == Game.StarRail && url.AbsolutePath == "/common/gacha_record/api/getLdGachaLog"));
        var officialWeb = url.IdnHost is "webstatic.hoyoverse.com" or "webstatic-sea.hoyoverse.com";
        if ((!officialApi && !officialWeb) || role.GameBiz != Games.Business(role.Game)) return null;

        // 有的游戏在普通 Query 中写参数，有的记录页路由在 Fragment 内附加 Query。
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!AddQuery(fields, url.Query)) return null;
        var question = url.Fragment.IndexOf('?');
        if (question >= 0 && !AddQuery(fields, url.Fragment[(question + 1)..])) return null;
        if (!fields.TryGetValue("authkey", out var key) || key.Length is 0 or > 4096 ||
            key.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            return null;

        if ((fields.TryGetValue("game_biz", out var business) && business != role.GameBiz) ||
            (fields.TryGetValue("region", out var region) && region != role.Region) ||
            (fields.TryGetValue("game_uid", out var uid) && uid != role.Uid) ||
            (fields.TryGetValue("uid", out var legacyUid) && legacyUid != role.Uid) ||
            (fields.TryGetValue("auth_appid", out var scope) && scope != "webview_gacha"))
            return null;

        // 网页域名由多个国际服游戏共用，需要 game_biz 或游戏自己的记录路径来区分。
        var routePrefix = role.Game switch { Game.Genshin => "/hk4e/", Game.StarRail => "/hkrpg/", _ => "/nap/" };
        if (officialWeb && !fields.ContainsKey("game_biz") && !url.AbsolutePath.StartsWith(routePrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var version = fields.GetValueOrDefault("authkey_ver", "1");
        var sign = fields.GetValueOrDefault("sign_type", "2");
        if (!int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !int.TryParse(sign, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return null;
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["authkey"] = key,
            ["authkey_ver"] = version,
            ["sign_type"] = sign,
            ["auth_appid"] = "webview_gacha",
            ["game_biz"] = role.GameBiz,
            ["region"] = role.Region,
            ["lang"] = "zh-cn",
        };
        if (role.Game == Game.ZenlessZoneZero && fields.TryGetValue("gacha_type", out var type) &&
            int.TryParse(type, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            query.Add("gacha_type", type);
        return $"https://{host}{(role.Game == Game.Genshin ? GenshinPath : HistoryPath)}?{Encode(query)}";
    }

    internal static string Extend(string normalized, params (string Key, string Value)[] parameters) =>
        normalized + "&" + Encode(parameters
            .Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value)));

    private static string Encode(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("&", values.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));

    private static bool AddQuery(Dictionary<string, string> fields, string query)
    {
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var fieldsInPart = part.Split('=', 2);
            if (fieldsInPart.Length != 2) continue;
            var key = Uri.UnescapeDataString(fieldsInPart[0]);
            var value = Uri.UnescapeDataString(fieldsInPart[1]);
            if (!fields.TryAdd(key, value) && !string.Equals(fields[key], value, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
