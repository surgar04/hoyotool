using System.IO;
using System.Text.Json;
using HadalBot.HoYoLab;
using WinUI3Starter.Accounts;

namespace WinUI3Starter.Wishes;

/// <summary>只存抽卡记录与连续区间标记。按 HoYoLAB 账号、游戏、区服、UID 隔离。</summary>
internal static class WishStore
{
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    internal static async Task<WishPull[]> ReadAsync(string accountId, GameRole role, WishPool pool, CancellationToken ct)
    {
        var file = PathFor(accountId, role, pool);
        try
        {
            await using var stream = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<WishPull[]>(stream, cancellationToken: ct).ConfigureAwait(false) ?? [];
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    internal static async Task<WishPull[]> MergeAsync(string accountId, GameRole role, WishPool pool,
        IReadOnlyList<WishPull> incoming, CancellationToken ct)
    {
        await WriteLock.WaitAsync(ct).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var existing = await ReadAsync(accountId, role, pool, ct).ConfigureAwait(false);
            if (incoming.Count == 0) return existing;

            // 只有两份记录拥有同一抽时才连接区间。没有交集时保留历史断档。
            var ids = incoming.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            var linked = existing.Where(row => ids.Contains(row.Id)).Select(row => row.Segment).ToHashSet(StringComparer.Ordinal);
            var segment = linked.FirstOrDefault() ?? Guid.NewGuid().ToString("N");
            var merged = existing.ToDictionary(row => row.Id, row => linked.Contains(row.Segment) ? row with { Segment = segment } : row,
                StringComparer.Ordinal);
            foreach (var row in incoming)
            {
                merged.TryGetValue(row.Id, out var prior);
                merged[row.Id] = row with
                {
                    Segment = segment,
                    Name = row.Name.Length > 0 ? row.Name : prior?.Name ?? "",
                    IsUp = row.IsUp ?? prior?.IsUp,
                    Icon = row.Icon ?? prior?.Icon,
                };
            }

            var destination = PathFor(accountId, role, pool);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var records = merged.Values.ToArray();
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, records, cancellationToken: ct).ConfigureAwait(false);
            File.Move(temporary, destination, overwrite: true);
            return records;
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            WriteLock.Release();
        }
    }

    internal static async Task<int> ImportAsync(string accountId, GameRole role, Stream stream, CancellationToken ct)
    {
        const int maximumBytes = 24 * 1024 * 1024;
        if (stream.Length > maximumBytes) throw new InvalidDataException("UIGF 文件超过 24 MB。");
        // Windows 导出的 JSON 可能含 BOM。按文本读取，同时保留 UI 所需的源记录时间。
        using var reader = new StreamReader(stream, leaveOpen: true);
        using var document = JsonDocument.Parse(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
        var archive = document.RootElement;
        if (archive.Field("info").Text("version") is not ("v4.0" or "v4.1" or "v4.2"))
            throw new InvalidDataException("请选择 UIGF v4.0 到 v4.2 的 JSON 文件。");
        var key = role.Game switch { Game.Genshin => "hk4e", Game.StarRail => "hkrpg", _ => "nap" };
        var rows = archive.Field(key).Items().Where(owner => owner.Text("uid") == role.Uid)
            .SelectMany(owner => owner.Field("list").Items()).ToArray();
        if (rows.Length == 0)
            throw new InvalidDataException("文件中没有当前游戏角色的抽卡记录。请检查游戏和 UID。");
        if (rows.Any(row => row.Text("uid") is { } uid && uid != role.Uid))
            throw new InvalidDataException("文件包含与所选游戏角色不符的记录。");

        var groups = rows.Select(row =>
        {
            var code = row.Text("gacha_type") ?? row.Text("uigf_gacha_type") ?? "";
            return (Code: WishCatalog.Canonical(role.Game, code), Pull: WishAnalysis.ReadPull(row, role.Game, gameClientFormat: true));
        }).GroupBy(row => row.Code).ToDictionary(group => group.Key, group => group.Select(row => row.Pull).ToArray());
        var pools = WishCatalog.For(role.Game);
        if (groups.Keys.Any(code => pools.All(pool => pool.Code != code)))
            throw new InvalidDataException("文件包含尚未识别的卡池编号，无法安全合并垫抽。");
        foreach (var pool in pools)
            if (groups.TryGetValue(pool.Code, out var incoming))
                await MergeAsync(accountId, role, pool, incoming, ct).ConfigureAwait(false);
        return rows.Length;
    }

    private static string PathFor(string accountId, GameRole role, WishPool pool) =>
        Path.Combine(HoyolabAccounts.DataDirectory, "wish-history", Safe(accountId), role.Game.ToString(),
            Safe(role.Region) + "-" + Safe(role.Uid), Safe(pool.Code) + ".json");

    private static string Safe(string value) => value.Length is > 0 and <= 80 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-') ? value :
        throw new InvalidDataException("无法识别当前账号、区服或卡池。");
}
