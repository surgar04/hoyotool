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

/// <summary>读取三款游戏的真实角色名单及面板明细。</summary>
internal sealed class CharacterDataClient(HoyolabSdk sdk) : IDisposable
{
    private const string StarRailOrigin = "https://sg-act-public-api.hoyolab.com/event/game_record/hkrpg/api";
    // 星铁国际服战绩使用参考插件中的旧版 DS 签名。
    private const string StarRailRecordSalt = "6s25p5ox5y14umn1p61aqyyvbvvl3lrt";
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    /// <summary>读取游戏角色的完整自有名单，以已绑定的国际服账号角色为准。</summary>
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

    private sealed record CharacterLabel(string? Name, string? Icon);
    private Task<Dictionary<string, CharacterLabel>>? _zenlessLabels;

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
        var path = Path.Combine(ResourceLibrary.Root, "Assets", "GameData", "ZenlessNames.json");
        using var file = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, CharacterLabel>>(file, cancellationToken: ct)
            .ConfigureAwait(false) ?? [];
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
