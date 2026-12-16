using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HadalBot.HoYoLab;
using WinUI3Starter.Calculations;

namespace WinUI3Starter.Accounts;

internal sealed record HomeCharacter(string Name, long? Level, Uri? Portrait, byte[]? PortraitData);
internal sealed record HomeCompanion(string Name, bool Today, bool Available);
internal sealed record HomeGame(Game Game, GameRole? Role, CombinedStaminaNote? Stamina,
    bool? Signed, HomeCompanion? Companion, IReadOnlyList<HomeCharacter>? Showcase);
internal sealed record HomeOverview(PublicProfile Profile, HomeGame[] Games, DateTimeOffset FetchedAt);

/// <summary>汇总当前绑定账号的实时资料，各游戏和各项接口独立处理失败。</summary>
internal sealed class HomeOverviewClient(HoyolabSdk sdk) : IDisposable
{
    private const string StarRailOrigin = "https://sg-act-public-api.hoyolab.com/event/game_record/hkrpg/api";
    private const string CommunityOrigin = "https://bbs-api-os.hoyolab.com/community";
    // 星铁国际服战绩和角色陪伴使用参考插件中的旧版 DS 签名。
    private const string StarRailRecordSalt = "6s25p5ox5y14umn1p61aqyyvbvvl3lrt";
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal async Task<HomeOverview> ReadAsync(AuthorizedAccount account, CancellationToken ct)
    {
        var profile = TryReadAsync(() => ReadProfileAsync(account.Profile.HoyolabId, ct), ct);
        var catalog = TryReadAsync(() => ReadCompanionCatalogAsync(account, ct), ct);
        // 先核验社区身份，再并发读取三个游戏的资料。
        await Task.WhenAll(profile, catalog).ConfigureAwait(false);
        var games = await Task.WhenAll(Enum.GetValues<Game>().Select(game => ReadGameAsync(game, account, catalog, ct)))
            .ConfigureAwait(false);
        return new(await profile.ConfigureAwait(false) ?? account.Profile, games, DateTimeOffset.Now);
    }

    private async Task<PublicProfile> ReadProfileAsync(string id, CancellationToken ct)
    {
        try { return await sdk.Account.GetProfileAsync(id, ct).ConfigureAwait(false); }
        catch (HoyolabException error) when (error.Code is ErrorCode.Network or ErrorCode.Response ||
                                              error.HttpStatus is 403 or >= 500)
        {
            using var reply = await GetAsync("https://bbs-api-os.hoyolab.com/community/user/wapi/getUserFullInfo?uid=" +
                Uri.EscapeDataString(id), ct).ConfigureAwait(false);
            var payload = await ReadJsonAsync(reply, ct).ConfigureAwait(false);
            var profile = Field(Field(payload, "data"), "user_info");
            if (Value(Field(payload, "retcode")) != "0" || Value(Field(profile, "uid")) != id)
                throw new HoyolabException(ErrorCode.Response, "公开资料与账号 ID 不一致。");
            return new PublicProfile(id, Value(Field(profile, "nickname")) ?? "",
                OfficialImage(Value(Field(profile, "avatar_url")))?.AbsoluteUri);
        }
    }

    private async Task<HomeGame> ReadGameAsync(Game game, AuthorizedAccount account,
        Task<AccompanyCharacter[]?> catalog, CancellationToken ct)
    {
        // 同一游戏绑定多个区服时，沿用等级最高的游戏角色作为首页默认角色。
        var role = account.Roles.Where(item => item.Game == game).OrderByDescending(item => item.Level).FirstOrDefault();
        if (role is null) return new(game, null, null, null, null, []);

        var stamina = TryReadAsync(() => ReadStaminaAsync(account, role, ct), ct);
        var sign = TryReadAsync(async () =>
        {
            var result = await sdk.Games.CheckInStatusAsync(account, role, ct).ConfigureAwait(false);
            return new SignStatus(Field(result, "is_sign").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            });
        }, ct);
        var companion = TryReadAsync(() => ReadCompanionAsync(account, game, catalog, ct), ct);
        var showcase = TryReadAsync(() => ReadShowcaseAsync(account, role, ct), ct);
        await Task.WhenAll(stamina, sign, companion, showcase).ConfigureAwait(false);
        return new(game, role, await stamina.ConfigureAwait(false), (await sign.ConfigureAwait(false))?.Signed,
            await companion.ConfigureAwait(false), await showcase.ConfigureAwait(false));
    }

    private sealed record SignStatus(bool? Signed);

    private async Task<CombinedStaminaNote> ReadStaminaAsync(AuthorizedAccount account, GameRole role, CancellationToken ct)
    {
        var data = role.Game == Game.StarRail
            ? await StarRailRecordAsync(account, role, "note", ct).ConfigureAwait(false)
            : await sdk.Games.RecordAsync(account, role, "dailyNote", ct).ConfigureAwait(false);
        var endpoints = new Dictionary<string, RecordResult> { ["dailyNote"] = new(true, data) };
        return StaminaAnalysis.FromSnapshot(role.Game, role.Uid, new GameSnapshot(role, DateTimeOffset.UtcNow, endpoints));
    }

    private async Task<HomeCompanion?> ReadCompanionAsync(AuthorizedAccount account, Game game,
        Task<AccompanyCharacter[]?> catalog, CancellationToken ct)
    {
        var actors = await catalog.ConfigureAwait(false);
        int gameId = game switch { Game.Genshin => 2, Game.StarRail => 6, _ => 8 };
        (string zh, string en)[] picks = game switch
        {
            Game.Genshin => [("芙宁娜", "Furina")],
            Game.StarRail => [("流萤", "Firefly")],
            _ => [("朱鸢", "Zhu Yuan")],
        };
        var available = actors?.Where(actor => actor.GameId == gameId).ToArray();
        if (available is not { Length: > 0 }) return null;
        var target = available.FirstOrDefault(actor => picks.Any(pair => pair.zh == actor.Name || pair.en == actor.Name))
            ?? available[0];
        var label = picks.FirstOrDefault(pair => pair.zh == target.Name || pair.en == target.Name).zh ?? target.Name;
        // 只读取角色话题状态，不调用会实际完成陪伴的上游操作接口。
        var data = await CommunityReadAsync($"/painter/api/topic/info?topic_id={Uri.EscapeDataString(target.TopicId)}&scene=SceneAll",
            account, ct).ConfigureAwait(false);
        var role = Field(Field(data, "info"), "role_info");
        var status = Field(role, "accompany_info");
        var today = Field(status, "is_accompany_today");
        var canAccompany = Field(status, "can_accompany");
        if (Value(Field(Field(role, "basic"), "role_id")) != target.RoleId ||
            today.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            canAccompany.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;
        return new(label, today.GetBoolean(), canAccompany.GetBoolean());
    }

    private async Task<AccompanyCharacter[]> ReadCompanionCatalogAsync(AuthorizedAccount account, CancellationToken ct)
    {
        var user = await CommunityReadAsync("/painter/api/user/full", account, ct).ConfigureAwait(false);
        if (Value(Field(Field(user, "user_info"), "uid")) != account.Profile.HoyolabId)
            throw new HoyolabException(ErrorCode.Verification, "陪伴查询账号与当前绑定不一致。");
        var directory = await CommunityReadAsync("/painter/api/getChannelRoleList", null, ct).ConfigureAwait(false);
        var actors = new List<AccompanyCharacter>();
        foreach (var game in Items(Field(directory, "game_roles_list")))
        foreach (var item in Items(Field(game, "role_list")))
        {
            var actor = Field(item, "basic");
            string? id = Value(Field(actor, "role_id"));
            string? topic = Value(Field(actor, "topic_id"));
            string? name = Value(Field(actor, "name"));
            if (id is null || topic is null || string.IsNullOrEmpty(name) ||
                !int.TryParse(Value(Field(actor, "game_id")) ?? Value(Field(game, "game_id")), out var gameId))
                continue;
            actors.Add(new(id, topic, gameId, name, null));
        }
        return actors.ToArray();
    }

    private async Task<JsonElement> CommunityReadAsync(string path, AuthorizedAccount? account, CancellationToken ct)
    {
        bool isCatalog = path == "/painter/api/getChannelRoleList";
        var request = new HttpRequestMessage(isCatalog ? HttpMethod.Post : HttpMethod.Get, CommunityOrigin + path);
        if (isCatalog) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/130.0.0.0 Mobile Safari/537.36 miHoYoBBSOversea/4.13.0");
        request.Headers.Referrer = new Uri("https://www.hoyolab.com/");
        request.Headers.TryAddWithoutValidation("x-rpc-app_version", "4.13.0");
        request.Headers.TryAddWithoutValidation("x-rpc-client_type", "5");
        request.Headers.TryAddWithoutValidation("x-rpc-language", "zh-cn");
        request.Headers.TryAddWithoutValidation("x-rpc-lang", "zh-cn");
        request.Headers.TryAddWithoutValidation("DS", LegacySignature());
        if (account is not null)
        {
            // 社区客户端只需要 SToken、HoYoLAB ID 和可选的 MID，其他凭证不随请求发送。
            var credentials = account.Credentials;
            var fields = credentials.Cookie.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string? Cookie(string name)
            {
                var prefix = name + "=";
                var field = fields.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.Ordinal));
                return field is null ? null : field[prefix.Length..];
            }
            string? token = Cookie("stoken") ?? Cookie("stoken_v2");
            if (string.IsNullOrEmpty(token) || !credentials.HoyolabId.All(char.IsAsciiDigit))
                throw new HoyolabException(ErrorCode.Validation, "缺少角色陪伴查询凭证。");
            string? mid = Cookie("mid") ?? credentials.Mid;
            string cookie = $"stoken={token}; stuid={credentials.HoyolabId}";
            if (!string.IsNullOrEmpty(mid)) cookie += $"; mid={mid}";
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
            request.Headers.TryAddWithoutValidation("x-rpc-device_id", credentials.DeviceId);
            if (credentials.DeviceFingerprint is { Length: > 0 } fingerprint)
                request.Headers.TryAddWithoutValidation("x-rpc-device_fp", fingerprint);
        }
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        var payload = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        if (Value(Field(payload, "retcode")) != "0" || Field(payload, "data") is not { ValueKind: JsonValueKind.Object } result)
            throw new HoyolabException(ErrorCode.Upstream, "角色陪伴状态暂不可用。");
        return result;
    }

    private async Task<IReadOnlyList<HomeCharacter>> ReadShowcaseAsync(AuthorizedAccount account, GameRole role, CancellationToken ct)
    {
        var route = role.Game switch { Game.Genshin => "api/uid", Game.StarRail => "api/hsr/uid", _ => "api/zzz/uid" };
        var request = $"https://enka.network/{route}/{Uri.EscapeDataString(role.Uid)}";
        using var reply = await GetAsync(request, ct).ConfigureAwait(false);
        // 公开展柜接口不携带 HoYoLAB 凭证。404 表示这个 UID 没有可读取的公开展柜。
        if (reply.StatusCode == HttpStatusCode.NotFound) return [];
        var data = await ReadJsonAsync(reply, ct).ConfigureAwait(false);
        var display = role.Game switch
        {
            Game.Genshin => Field(data, "avatarInfoList"),
            Game.StarRail => Field(Field(data, "detailInfo"), "avatarDetailList"),
            _ => Field(Field(Field(data, "PlayerInfo"), "ShowcaseDetail"), "AvatarList"),
        };
        // 保留公开展柜顺序，跳过星铁的支援角色，最多显示三张卡片。
        var slots = Items(display).Where(item => Field(item, "_assist").ValueKind != JsonValueKind.True).Take(3).ToArray();
        if (slots.Length == 0) return [];
        var owned = await TryReadAsync(async () => new Payload(await ReadOwnedListAsync(account, role, ct)
            .ConfigureAwait(false)), ct).ConfigureAwait(false);
        var idField = role.Game == Game.ZenlessZoneZero ? "Id" : "avatarId";
        var portraits = owned is null ? [] : Items(owned.Data).ToArray();
        var labels = role.Game == Game.ZenlessZoneZero
            ? await TryReadAsync(() => ReadZenlessLabelsAsync(ct), ct).ConfigureAwait(false) : null;
        var costumes = role.Game == Game.Genshin && slots.Any(slot => Value(Field(slot, "costumeId")) is not null)
            ? await TryReadAsync(() => ReadGenshinCostumesAsync(ct), ct).ConfigureAwait(false) : null;
        return await Task.WhenAll(slots.Select(async slot =>
        {
            var id = Value(Field(slot, idField));
            var portrait = portraits.FirstOrDefault(character => Value(Field(character, "id")) == id);
            var name = Value(Field(portrait, role.Game == Game.ZenlessZoneZero ? "name_mi18n" : "name"));
            if (id is not null && labels?.TryGetValue(id, out var localized) == true)
                name = localized.Name ?? name;
            var picture = Value(Field(portrait, role.Game == Game.ZenlessZoneZero ? "role_square_url" : "icon"));
            var fallback = OfficialImage(picture);
            if (costumes is not null && id is not null && Value(Field(slot, "costumeId")) is { } costumeId)
            {
                var costume = Field(Field(Field(costumes.Data, id), "Costumes"), costumeId);
                if (Value(Field(costume, "icon")) is { } icon && icon.StartsWith("UI_AvatarIcon_", StringComparison.Ordinal))
                    picture = "https://enka.network/ui/" + Uri.EscapeDataString(icon) + ".png";
            }
            if (picture is null && id is not null && labels?.TryGetValue(id, out var label) == true)
                picture = label.Icon;
            var level = role.Game switch
            {
                Game.Genshin => Field(Field(Field(slot, "propMap"), "4001"), "val"),
                Game.StarRail => Field(slot, "level"),
                _ => Field(slot, "Level"),
            };
            var uri = OfficialImage(picture);
            var image = uri is null ? null : await TryReadAsync(() => ReadPortraitAsync(uri, ct), ct).ConfigureAwait(false);
            if (image is null && fallback is not null && fallback != uri)
            {
                uri = fallback;
                image = await TryReadAsync(() => ReadPortraitAsync(fallback, ct), ct).ConfigureAwait(false);
            }
            return new HomeCharacter(name ?? (id is null ? "角色资料暂不可用" : $"角色 {id}"),
                long.TryParse(Value(level), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null,
                uri, image);
        })).ConfigureAwait(false);
    }

    /// <summary>读取游戏角色的完整自有名单，保持与首页公开展柜各自的查询语义。</summary>
    internal async Task<CharacterRoster> ReadRosterAsync(AuthorizedAccount account, Game game, CancellationToken ct)
    {
        var role = account.Roles.Where(item => item.Game == game).OrderByDescending(item => item.Level).FirstOrDefault();
        if (role is null) return new(null, []);
        JsonElement owned;
        try { owned = await ReadOwnedListAsync(account, role, ct).ConfigureAwait(false); }
        catch (Exception error) when (IsTransient(error, ct))
        {
            // 角色名单为只读。短暂断线时重试一次，权限错误保留给页面处理。
            await Task.Delay(400, ct).ConfigureAwait(false);
            owned = await ReadOwnedListAsync(account, role, ct).ConfigureAwait(false);
        }
        var isZenless = game == Game.ZenlessZoneZero;
        var labels = isZenless ? await TryReadAsync(() => ReadZenlessLabelsAsync(ct), ct).ConfigureAwait(false) : null;
        var characters = new Dictionary<string, OwnedCharacter>(StringComparer.Ordinal);
        foreach (var row in Items(owned))
        {
            var id = Value(Field(row, "id"));
            if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit) || Field(row, "is_owned").ValueKind == JsonValueKind.False)
                continue;
            string? name = Value(Field(row, isZenless ? "name_mi18n" : "name"));
            if (labels?.TryGetValue(id, out var localization) == true)
                name = localization.Name ?? name;
            long? level = long.TryParse(Value(Field(row, "level")), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number : null;
            var portrait = OfficialImage(Value(Field(row, isZenless ? "role_square_url" : "icon")));
            if (isZenless && portrait?.IdnHost == "enka.network") portrait = null;
            var element = Value(Field(row, isZenless ? "element_type" : "element")) ??
                Value(Field(row, "element_id")) ?? "";
            // 原神和星铁使用五星稀有度。绝区零的对应稀有度为 S 级，旧响应也可用 0 表示。
            var rarity = Value(Field(row, "rarity"));
            var isHighRarity = isZenless ? rarity is "S" or "0" : rarity == "5";
            var rank = game == Game.Genshin ? Value(Field(row, "actived_constellation_num")) :
                Value(Field(row, "rank")) ?? Value(Field(row, "eidolon"));
            characters.TryAdd(id, new(id, string.IsNullOrWhiteSpace(name) ? $"角色 {id}" : name, level, element, portrait,
                isHighRarity && rank == "6"));
        }
        return new(role, characters.Values.ToArray());
    }

    /// <summary>原神和绝区零按 ID 请求详情，星铁读取带签名的完整详情并取出同一角色的推荐词条。</summary>
    internal async Task<CharacterPanelInput> ReadCharacterPanelAsync(
        AuthorizedAccount account, Game game, string characterId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        if (!characterId.All(char.IsAsciiDigit)) throw new ArgumentException("角色 ID 必须为数字。", nameof(characterId));
        var role = account.Roles.Where(item => item.Game == game).OrderByDescending(item => item.Level).FirstOrDefault()
            ?? throw new HoyolabException(ErrorCode.Validation, "当前账号没有绑定对应游戏角色。");
        var panelGame = game switch
        {
            Game.Genshin => PanelGame.Genshin,
            Game.StarRail => PanelGame.StarRail,
            Game.ZenlessZoneZero => PanelGame.ZenlessZoneZero,
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };
        var data = game == Game.StarRail
            ? await StarRailRecordAsync(account, role, "avatar/info", ct).ConfigureAwait(false)
            : await sdk.Games.CharacterDetailsAsync(account, role, [characterId], ct).ConfigureAwait(false);
        var rows = Field(data, game == Game.Genshin ? "list" : "avatar_list");
        var detail = Items(rows).FirstOrDefault(item =>
            (Value(Field(Field(item, "base"), "id")) ?? Value(Field(item, "id"))) == characterId);
        if (detail.ValueKind != JsonValueKind.Object)
            throw new HoyolabException(ErrorCode.Response, "HoYoLAB 未返回该角色的面板详情。");
        var suggestion = game == Game.StarRail ? Field(Field(data, "recommend_property"), characterId) : default;
        return new(panelGame, detail, suggestion.ValueKind == JsonValueKind.Object ? suggestion : null);
    }

    private async Task<JsonElement> ReadOwnedListAsync(AuthorizedAccount account, GameRole role, CancellationToken ct)
    {
        var response = role.Game == Game.StarRail
            ? await StarRailRecordAsync(account, role, "avatar/info", ct).ConfigureAwait(false)
            : await sdk.Games.RecordAsync(account, role, "characters", ct).ConfigureAwait(false);
        var characters = Field(response, role.Game == Game.Genshin ? "list" : "avatar_list");
        if (characters.ValueKind != JsonValueKind.Array)
            throw new HoyolabException(ErrorCode.Response, "角色接口返回了无效的名单。");
        return characters;
    }

    private sealed record Payload(JsonElement Data);
    private sealed record CharacterLabel(string? Name, string? Icon);
    private Task<Dictionary<string, CharacterLabel>>? _zenlessLabels;
    private Task<Payload>? _genshinCostumes;

    private Task<Payload> ReadGenshinCostumesAsync(CancellationToken ct)
    {
        if (_genshinCostumes is null || _genshinCostumes.IsFaulted || _genshinCostumes.IsCanceled)
            _genshinCostumes = FetchGenshinCostumesAsync(ct);
        return _genshinCostumes;
    }

    private async Task<Payload> FetchGenshinCostumesAsync(CancellationToken ct)
    {
        using var response = await GetAsync("https://raw.githubusercontent.com/EnkaNetwork/API-docs/master/store/characters.json", ct)
            .ConfigureAwait(false);
        return new(await ReadJsonAsync(response, ct).ConfigureAwait(false));
    }

    private async Task<Dictionary<string, CharacterLabel>> ReadZenlessLabelsAsync(CancellationToken ct)
    {
        // 绝区零国际服即使请求简体中文，也可能返回英文角色名。
        if (_zenlessLabels is null || _zenlessLabels.IsFaulted || _zenlessLabels.IsCanceled)
            _zenlessLabels = FetchZenlessLabelsAsync(ct);
        return await _zenlessLabels.ConfigureAwait(false);
    }

    private async Task<Dictionary<string, CharacterLabel>> FetchZenlessLabelsAsync(CancellationToken ct)
    {
        // 只用公开字典翻译实时角色 ID。字典不包含玩家的展柜或账号数据。
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Home", "ZenlessNames.json");
        using var file = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, CharacterLabel>>(file, cancellationToken: ct)
            .ConfigureAwait(false) ?? [];
    }

    private async Task<byte[]?> ReadPortraitAsync(Uri uri, CancellationToken ct)
    {
        // 用统一 HTTP 客户端下载头像。限制尺寸，并让两套布局共用同一份图片内容。
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("image/png, image/jpeg, image/webp, image/*");
        if (uri.IdnHost == "enka.network")
            request.Headers.UserAgent.ParseAdd("HoYoTool/1.0 (public showcase)");
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 2 * 1024 * 1024 ||
            response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
            return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return bytes.Length <= 2 * 1024 * 1024 ? bytes : null;
    }

    private Task<HttpResponseMessage> GetAsync(string uri, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (request.RequestUri?.Host == "enka.network")
            request.Headers.UserAgent.ParseAdd("HoYoTool/1.0 (public showcase)");
        return SendAsync(request, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            if (request.Headers.UserAgent.Count == 0)
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
            if (request.Headers.Accept.Count == 0)
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
            return await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
    }

    private async Task<JsonElement> StarRailRecordAsync(AuthorizedAccount account, GameRole role, string path, CancellationToken ct)
    {
        var query = $"role_id={Uri.EscapeDataString(role.Uid)}&server={Uri.EscapeDataString(role.Region)}";
        if (path == "avatar/info") query += "&need_wiki=true";
        var request = new HttpRequestMessage(HttpMethod.Get, $"{StarRailOrigin}/{path}?{query}");
        var credentials = account.Credentials;
        request.Headers.TryAddWithoutValidation("Cookie", credentials.Cookie);
        request.Headers.TryAddWithoutValidation("x-rpc-device_id", credentials.DeviceId);
        if (credentials.DeviceFingerprint is { Length: > 0 } fingerprint)
            request.Headers.TryAddWithoutValidation("x-rpc-device_fp", fingerprint);
        request.Headers.TryAddWithoutValidation("x-rpc-app_version", "1.5.0");
        request.Headers.TryAddWithoutValidation("x-rpc-client_type", "5");
        request.Headers.TryAddWithoutValidation("x-rpc-language", "zh-cn");
        request.Headers.TryAddWithoutValidation("origin", "https://act.hoyolab.com");
        request.Headers.Referrer = new Uri("https://act.hoyolab.com/");
        request.Headers.TryAddWithoutValidation("DS", LegacySignature());
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        var payload = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        if (Value(Field(payload, "retcode")) != "0" || Field(payload, "data") is not { ValueKind: JsonValueKind.Object } data)
            throw new HoyolabException(ErrorCode.Upstream, "星穹铁道战绩暂不可用。");
        return data;
    }

    private static string LegacySignature()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 6);
        var digest = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(
            $"salt={StarRailRecordSalt}&t={timestamp}&r={nonce}")));
        return $"{timestamp},{nonce},{digest}";
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage reply, CancellationToken ct)
    {
        reply.EnsureSuccessStatusCode();
        using var input = await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(input, cancellationToken: ct).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    private static async Task<T?> TryReadAsync<T>(Func<Task<T>> read, CancellationToken ct) where T : class?
    {
        // 首页请求均为只读。瞬时故障只重试一次，授权失败等业务错误直接交给界面显示。
        try { return await read().ConfigureAwait(false); }
        catch (Exception error) when (IsTransient(error, ct))
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            try { return await read().ConfigureAwait(false); }
            catch (Exception failure) when (IsReadFailure(failure, ct)) { return null; }
        }
        catch (Exception error) when (IsReadFailure(error, ct)) { return null; }
    }

    private static bool IsTransient(Exception error, CancellationToken ct) => error switch
    {
        OperationCanceledException => !ct.IsCancellationRequested,
        HttpRequestException http => http.StatusCode is null or HttpStatusCode.Forbidden or >= HttpStatusCode.InternalServerError,
        HoyolabException upstream => upstream.Code == ErrorCode.Network || upstream.HttpStatus is 403 or >= 500,
        _ => false,
    };

    private static bool IsReadFailure(Exception error, CancellationToken ct) =>
        error is HoyolabException or HttpRequestException or System.IO.IOException or JsonException ||
        error is OperationCanceledException && !ct.IsCancellationRequested;

    private static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    private static IEnumerable<JsonElement> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static string? Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    private static Uri? OfficialImage(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;
        var host = uri.IdnHost;
        return host == "enka.network" || host.EndsWith(".hoyolab.com", StringComparison.Ordinal) ||
            host.EndsWith(".hoyoverse.com", StringComparison.Ordinal) ||
            host.EndsWith(".mihoyo.com", StringComparison.Ordinal) ? uri : null;
    }

    public void Dispose() => _http.Dispose();
}
