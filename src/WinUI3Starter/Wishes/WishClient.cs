using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HadalBot.HoYoLab;
using static WinUI3Starter.Wishes.WishAnalysis;

namespace WinUI3Starter.Wishes;

internal sealed record WishUpdate(WishSummary Summary, string? Target = null, bool Official = true, bool InGame = false)
{
    internal string Label => Summary.SummaryOnly ? "官方五星摘要" : !Official ? "本机记录" : InGame ? "游戏内记录" : "官方记录";
}

/// <summary>沿用 HadalBot 的国际服官方读取流程。短期授权、徽章会话和账号 Cookie 只在请求内使用。</summary>
internal sealed class WishClient(HoyolabSdk sdk)
{
    private const string Act = "https://sg-act-public-api.hoyolab.com";
    private const string Zzz = Act + "/event/game_record_zzz/api/zzz";
    private const string GenshinHistory = "https://public-operation-hk4e-sg.hoyoverse.com/gacha_info/api/getGachaLog";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(25),
        MaxResponseContentBufferSize = 4 * 1024 * 1024,
    };

    internal async Task<WishUpdate> UpdateAsync(AuthorizedAccount account, GameRole role, WishPool pool,
        string? link, CancellationToken ct)
    {
        if (link is not null)
            link = WishAuthorization.Normalize(link, role) ??
                throw new HoyolabException(ErrorCode.Validation, "记录链接与当前国际服游戏或角色不符。");
        if (role.Game == Game.StarRail && link is null)
            return new(await WithRenewalAsync(account,
                current => ReadStarRailSummaryAsync(current, role, pool, ct), ct).ConfigureAwait(false));

        IReadOnlyList<WishPull> records;
        string? target = null;
        if (role.Game == Game.ZenlessZoneZero && link is not null)
            records = await ReadZenlessGameHistoryAsync(role, pool, link, ct).ConfigureAwait(false);
        else if (role.Game == Game.ZenlessZoneZero)
        {
            var detail = await sdk.Games.RecordAsync(account, role, "currentGacha", ct).ConfigureAwait(false);
            var type = detail.Field("record_show_gachas").Items().Select(value => value.Text())
                .Concat(detail.Field("gacha_info_list").Items().Select(row => row.Text("gacha_type")))
                .OfType<string>().FirstOrDefault(value => WishCatalog.Canonical(role.Game, value) == pool.Code);
            if (type is null)
                throw new InvalidDataException("官方未公布此频段的查询入口。");
            records = await ReadZenlessAsync(account, role, type, ct).ConfigureAwait(false);
            if (pool.Code == "GACHA_TYPE_BANGBOO")
                target = ReadBangbooTarget(detail, type);
        }
        else
        {
            records = link is null
                ? await WithRenewalAsync(account, current => ReadAuthorizedGenshinAsync(current, role, pool, ct), ct)
                    .ConfigureAwait(false)
                : await ReadHistoryAsync(account, role, pool, link, ct).ConfigureAwait(false);
        }
        var saved = await WishStore.MergeAsync(account.Profile.HoyolabId, role, pool, records, ct).ConfigureAwait(false);
        return new(Build(saved), target, records.Count > 0 || saved.Length == 0, InGame: link is not null);
    }

    private async Task<T> WithRenewalAsync<T>(AuthorizedAccount account, Func<AuthorizedAccount, Task<T>> read,
        CancellationToken ct)
    {
        try { return await read(account).ConfigureAwait(false); }
        catch (HoyolabException error) when (error.Code == ErrorCode.Expired)
        {
            // HadalBot 仅续期当前请求的凭证，原有绑定交给统一登录流程维护。
            var renewed = await sdk.Account.RefreshCredentialsAsync(account.Credentials, ct).ConfigureAwait(false);
            return await read(account with { Credentials = renewed }).ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<WishPull>> ReadAuthorizedGenshinAsync(AuthorizedAccount account, GameRole role,
        WishPool pool, CancellationToken ct)
    {
        var key = await RequestGenshinKeyAsync(account, role, ct).ConfigureAwait(false);
        var rows = new Dictionary<string, WishPull>(StringComparer.Ordinal);
        foreach (var code in pool.Code == "301" ? new[] { "301", "400" } : [pool.Code])
        {
            var cursor = "0";
            var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
            for (var page = 1; ; page++)
            {
                await Task.Delay(400, ct).ConfigureAwait(false);
                var query = Query(("authkey", key), ("authkey_ver", "1"), ("sign_type", "2"),
                    ("game_biz", role.GameBiz), ("region", role.Region), ("gacha_type", code),
                    ("page", page.ToString(CultureInfo.InvariantCulture)), ("size", "20"), ("end_id", cursor),
                    ("lang", "zh-cn"), ("device_type", "pc"), ("plat_type", "windows"));
                var data = await RespectRateLimitAsync(async () =>
                {
                    using var request = CreateRequest(GenshinHistory + "?" + query, account.Credentials, "https://webstatic.hoyoverse.com");
                    Sign(request, query, "");
                    return (await SendAsync(request, ct).ConfigureAwait(false)).Data;
                }, ct).ConfigureAwait(false);
                var list = data.Field("list");
                if (list.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("原神官方祈愿接口返回了无法识别的分页数据。");
                var batch = list.Items().ToArray();
                foreach (var row in batch)
                {
                    if (row.Text("uid") != role.Uid)
                        throw new InvalidDataException("祈愿记录与当前游戏角色不符。");
                    var pull = ReadPull(row, role.Game);
                    rows[pull.Id] = pull;
                }
                if (batch.Length < 20) break;
                cursor = NextCursor(batch[^1].Text("id"), seen);
            }
        }
        return rows.Values.ToArray();
    }

    private async Task<IReadOnlyList<WishPull>> ReadHistoryAsync(AuthorizedAccount account, GameRole role,
        WishPool pool, string link, CancellationToken ct)
    {
        var rows = new Dictionary<string, WishPull>(StringComparer.Ordinal);
        // 角色活动-2 与主池互通。历史服务可能按 301 归一，也可能分页返回 400。
        var codes = role.Game == Game.Genshin && pool.Code == "301" ? new[] { "301", "400" } : [pool.Code];
        foreach (var code in codes)
        {
            var cursor = "0";
            var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
            while (true)
            {
                await Task.Delay(400, ct).ConfigureAwait(false);
                var page = await RespectRateLimitAsync(
                    () => sdk.History.GachaPageAsync(account, role, link, code, cursor, ct), ct).ConfigureAwait(false);
                foreach (var row in page.Records)
                {
                    var record = ReadPull(row, role.Game);
                    rows[record.Id] = record;
                }
                if (!page.HasMore) break;
                cursor = NextCursor(page.NextCursor, seen);
            }
        }
        return rows.Values.ToArray();
    }

    private static async Task<IReadOnlyList<WishPull>> ReadZenlessAsync(AuthorizedAccount account, GameRole role,
        string type, CancellationToken ct)
    {
        var rows = new List<WishPull>();
        var cursor = "0";
        var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
        while (true)
        {
            var query = Query(("uid", role.Uid), ("region", role.Region), ("gacha_type", type), ("end_id", cursor));
            using var request = CreateRequest(Zzz + "/gacha_record?" + query, account.Credentials, "https://act.hoyolab.com");
            var (data, _) = await SendAsync(request, ct).ConfigureAwait(false);
            var list = data.Field("gacha_item_list");
            var more = data.Flag("has_more");
            if (list.ValueKind != JsonValueKind.Array || more is null)
                throw new InvalidDataException("官方调频接口返回了无法识别的分页数据。");
            var page = list.Items().Select(row => ReadPull(row, role.Game)).ToArray();
            rows.AddRange(page);
            if (more == false) return rows;
            cursor = NextCursor(page.LastOrDefault()?.Id, seen);
        }
    }

    private static async Task<IReadOnlyList<WishPull>> ReadZenlessGameHistoryAsync(GameRole role, WishPool pool,
        string link, CancellationToken ct)
    {
        // 游戏 WebView 以 real_gacha_type 切换实际频段，沿用缓存中已给出的基础 gacha_type。
        var type = pool.Code switch
        {
            "GACHA_TYPE_PERMANENT" => "1", "GACHA_TYPE_CHARACTER_UP" => "2",
            "GACHA_TYPE_WEAPON_UP" => "3", "GACHA_TYPE_BANGBOO" => "5",
            "GACHA_TYPE_CHARACTER_RETURN" => "102", "GACHA_TYPE_WEAPON_RETURN" => "103",
            _ => throw new HoyolabException(ErrorCode.Validation, "无法识别当前调频频段。"),
        };
        var rows = new List<WishPull>();
        var cursor = "0";
        var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
        for (var page = 1; ; page++)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var url = WishAuthorization.Extend(link, ("real_gacha_type", type), ("size", "20"),
                ("page", page.ToString(CultureInfo.InvariantCulture)), ("end_id", cursor));
            var data = await RespectRateLimitAsync(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/json");
                return (await SendAsync(request, ct).ConfigureAwait(false)).Data;
            }, ct).ConfigureAwait(false);
            var list = data.Field("list");
            if (list.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("游戏内调频接口返回了无法识别的记录。");
            var batch = list.Items().ToArray();
            foreach (var entry in batch)
            {
                if (entry.Text("uid") != role.Uid)
                    throw new HoyolabException(ErrorCode.Verification, "缓存中的调频记录属于其他游戏角色。");
                rows.Add(ReadPull(entry, role.Game, gameClientFormat: true));
            }
            if (batch.Length < 20) return rows;
            cursor = NextCursor(batch[^1].Text("id"), seen);
        }
    }

    private static string? ReadBangbooTarget(JsonElement detail, string type)
    {
        // 仅使用明确标记为本期选定的物品，不能用历史最后一次 S 级结果推断。
        var pool = detail.Field("gacha_info_list").Items().FirstOrDefault(row => row.Text("gacha_type") == type);
        var item = pool.Field("selected_bangboo");
        return item.Text("name") ?? item.Text("item_name") ?? pool.Text("selected_bangboo_name");
    }

    private static async Task<string> RequestGenshinKeyAsync(AuthorizedAccount account, GameRole role, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            auth_appid = "webview_gacha", game_biz = role.GameBiz, game_uid = role.Uid, region = role.Region,
        });
        using var request = CreateRequest("https://api-os-takumi.hoyoverse.com/binding/api/genAuthKey",
            account.Credentials, "https://webstatic.hoyoverse.com", body);
        Sign(request, "", body);
        var (data, _) = await SendAsync(request, ct).ConfigureAwait(false);
        if (data.Text("authkey") is not { Length: > 0 } key)
            throw new InvalidDataException("官方接口未返回祈愿授权，请改用游戏内记录链接。");
        return key;
    }

    private static void Sign(HttpRequestMessage request, string query, string body)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 6);
        // DS2 的查询串和正文必须与实际发送内容一致。
        var digest = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(
            $"salt=6cqshh5dhw73bzxn20oexa9k516chk7s&t={timestamp}&r={nonce}&b={body}&q={query}")));
        Header(request, "DS", $"{timestamp},{nonce},{digest}");
    }

    private static async Task<WishSummary> ReadStarRailSummaryAsync(AuthorizedAccount account, GameRole role,
        WishPool pool, CancellationToken ct)
    {
        var credential = account.Credentials;
        var cookieJar = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in credential.Cookie.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            UpdateCookie(cookieJar, pair);
        cookieJar.Remove("e_hkrpg_token");
        var body = JsonSerializer.Serialize(new { game_biz = role.GameBiz, lang = "zh-cn", region = role.Region, uid = role.Uid });
        using var badge = CreateRequest(Act + "/common/badge/v1/login/account", CurrentSession(),
            "https://act.hoyolab.com", body);
        var (session, cookies) = await SendAsync(badge, ct).ConfigureAwait(false);
        if (session.Text("game_uid") != role.Uid || session.Text("region") != role.Region || session.Text("game_biz") != role.GameBiz)
            throw new InvalidDataException("星铁跃迁授权与当前游戏角色不符。");
        foreach (var cookie in cookies) UpdateCookie(cookieJar, cookie);
        if (!cookieJar.ContainsKey("e_hkrpg_token"))
            throw new InvalidDataException("星铁官方接口未签发跃迁会话。");

        var roleQuery = Query(("game_biz", role.GameBiz), ("badge_region", role.Region), ("badge_uid", role.Uid),
            ("region", role.Region), ("uid", role.Uid));
        // 官方分析页先读取摘要初始化徽章会话，再按卡池查询五星列表。
        await ReadAsync("brief", roleQuery).ConfigureAwait(false);
        var rows = new List<(WishPull Pull, int? Interval)>();
        int? pity = null;
        var version = "";
        var cursor = "";
        var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
        while (true)
        {
            var query = roleQuery + "&" + Query(("gacha_type", pool.OfficialType ?? ""));
            if (cursor.Length > 0) query += "&" + Query(("version_id", version), ("max_id", cursor));
            var data = await ReadAsync("five_star_list", query).ConfigureAwait(false);
            var list = data.Field("list");
            var more = data.Flag("has_more");
            if (list.ValueKind != JsonValueKind.Array || more is null)
                throw new InvalidDataException("星铁官方接口返回了无法识别的五星摘要。");
            foreach (var entry in list.Items())
            {
                int? count = int.TryParse(entry.Text("gacha_count"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
                var item = entry.Field("item");
                if (item.ValueKind != JsonValueKind.Object)
                {
                    pity ??= count;
                    continue;
                }
                rows.Add((new WishPull(entry.Text("id") ?? entry.Text("uuid") ?? "",
                    item.Text("name") ?? "", item.Text("item_id") ?? item.Text("id") ?? "",
                    item.Text("item_type") ?? "", 5, null, entry.Flag("is_up"),
                    Image(item.Text("icon") ?? item.Text("icon_url"))), count is > 0 ? count : null));
            }
            if (more == false) break;
            version = data.Text("version_id") ?? version;
            cursor = NextCursor(data.Text("next_max_id"), seen);
        }

        // 官方摘要给的是每次出金计数，不包含逐抽序号和时间。它们在界面中显示为缺失。
        var gold = rows.Select(row => new WishRow(row.Pull, 0, row.Interval, row.Interval.HasValue, null)).ToArray();
        return new(rows.Sum(row => row.Interval ?? 0) + (pity ?? 0), [], gold, pity, false, true);

        SessionCredentials CurrentSession() => credential with
        {
            Cookie = string.Join("; ", cookieJar.Select(pair => pair.Key + "=" + pair.Value)),
        };

        async Task<JsonElement> ReadAsync(string endpoint, string query)
        {
            using var request = CreateRequest(Act + "/event/rpg_gacha_record/" + endpoint + "?" + query,
                CurrentSession(), "https://act.hoyolab.com");
            Header(request, "x-rpc-jump_source", "2");
            Header(request, "x-rpc-lang", "zh-cn");
            Header(request, "x-rpc-platform", "pc");
            var (data, nextCookies) = await SendAsync(request, ct).ConfigureAwait(false);
            foreach (var cookie in nextCookies) UpdateCookie(cookieJar, cookie);
            return data;
        }
    }

    private static void UpdateCookie(Dictionary<string, string> jar, string header)
    {
        var parts = header.Split(';', StringSplitOptions.TrimEntries);
        var pair = parts[0].Split('=', 2);
        if (pair.Length != 2 || pair[0].Length == 0 || pair.Any(value => value.Any(char.IsControl))) return;
        if (pair[1].Length == 0 || parts.Contains("Max-Age=0", StringComparer.OrdinalIgnoreCase))
            jar.Remove(pair[0]);
        else
            jar[pair[0]] = pair[1];
    }

    private static string NextCursor(string? cursor, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(cursor) || !seen.Add(cursor) || seen.Count > 1000)
            throw new InvalidDataException("官方接口未完成分页，已保留先前记录。");
        return cursor;
    }

    private static async Task<T> RespectRateLimitAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await read().ConfigureAwait(false); }
            catch (HoyolabException error) when (attempt < 3 && (error.Retcode == -110 || error.HttpStatus == 429))
            {
                // 等待后重试同一页，成功前不推进游标。
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static HttpRequestMessage CreateRequest(string url, SessionCredentials credentials, string origin, string? body = null)
    {
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        request.Headers.Referrer = new Uri(origin + "/");
        Header(request, "Origin", origin);
        Header(request, "Cookie", credentials.Cookie);
        Header(request, "x-rpc-app_version", "2.54.0");
        Header(request, "x-rpc-client_type", "4");
        Header(request, "x-rpc-device_id", credentials.DeviceId);
        Header(request, "x-rpc-device_fp", credentials.DeviceFingerprint);
        Header(request, "x-rpc-language", "zh-cn");
        return request;
    }

    private static void Header(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value) && !value.Any(char.IsControl))
            request.Headers.TryAddWithoutValidation(name, value);
    }

    private static async Task<(JsonElement Data, string[] Cookies)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var envelope = document.RootElement;
        var result = envelope.Text("retcode");
        if (!response.IsSuccessStatusCode || result != "0" || envelope.Field("data").ValueKind != JsonValueKind.Object)
            throw new HoyolabException(result is "-100" or "-101" ||
                string.Equals(envelope.Text("message"), "authkey timeout", StringComparison.OrdinalIgnoreCase) ? ErrorCode.Expired : ErrorCode.Upstream,
                "官方服务未能返回有效记录。", (int)response.StatusCode,
                int.TryParse(result, out var code) ? code : null);
        return (envelope.Field("data").Clone(), response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.ToArray() : []);
    }

    private static string Query(params (string Key, string Value)[] parameters) =>
        string.Join("&", parameters.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));
}
