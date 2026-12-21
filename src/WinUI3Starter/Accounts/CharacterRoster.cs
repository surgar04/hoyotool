using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HadalBot.HoYoLab;

namespace WinUI3Starter.Accounts;

internal sealed record OwnedCharacter(string Id, string Name, long? Level, string Element, Uri? OfficialPortrait,
    bool IsHighRarityMaxRank);

internal sealed record CharacterRoster(GameRole? Role, IReadOnlyList<OwnedCharacter> Characters);

/// <summary>只索引公开素材。是否拥有角色、等级和属性仍取自当前账号的官方角色列表。</summary>
internal sealed class CharacterPortraitLibrary
{
    private readonly string _directory = Path.Combine(ResourceLibrary.Root, "Assets", "Characters");
    private readonly Dictionary<string, Dictionary<string, CharacterAsset>> _games;

    private CharacterPortraitLibrary(Dictionary<string, Dictionary<string, CharacterAsset>> games)
    {
        _games = games;
    }

    internal static CharacterPortraitLibrary Load()
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(ResourceLibrary.Root, "Assets", "Characters", "manifest.json"));
            var catalog = JsonSerializer.Deserialize<PortraitManifest>(file);
            if (catalog is { Schema: 1, Games: not null })
                return new(catalog.Games);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new([]);
    }

    internal string? Element(Game game, string id) => Find(game, id)?.Element;

    internal Uri[] Candidates(Game game, OwnedCharacter character)
    {
        var result = new List<Uri>(4);
        if (GameKey(game) is { } gameKey && character.Id.Length > 0 && character.Id.All(char.IsAsciiDigit))
        {
            var folder = $"{gameKey}/{character.Id}";
            var portraits = Find(game, character.Id)?.Portraits;
            if (ResourceLibrary.Override($"Assets/Characters/{folder}/face-q.png") is { } customQ) result.Add(customQ);
            AddIfPresent(result, IndexedPath(portraits, "face-q", $"{folder}/face-q.png"));
            // 本地补图按游戏和角色 ID 寻址。即使上游索引尚未收录该角色，也能直接使用。
            AddIfPresent(result, $"overrides/{folder}/face-q.png");
            if (ResourceLibrary.Override($"Assets/Characters/{folder}/face.png") is { } customFace) result.Add(customFace);
            AddIfPresent(result, IndexedPath(portraits, "face", $"{folder}/face.png"));
        }
        if (character.OfficialPortrait is { } official)
            result.Add(official);
        return result.ToArray();
    }

    private void AddIfPresent(List<Uri> result, string? path)
    {
        if (path is null) return;
        if (ResourceLibrary.Override($"Assets/Characters/{path}") is { } custom) result.Add(custom);
        if (File.Exists(Path.Combine(_directory, path)))
            result.Add(new Uri(Path.Combine(_directory, path)));
    }

    private static string? IndexedPath(Dictionary<string, PortraitAsset>? portraits, string variant, string expected) =>
        portraits?.TryGetValue(variant, out var entry) == true && entry.Path == expected ? expected : null;

    private CharacterAsset? Find(Game game, string id)
    {
        var key = GameKey(game);
        return key is not null && _games.TryGetValue(key, out var entries) &&
            entries.TryGetValue(id, out var entry) ? entry : null;
    }

    private static string? GameKey(Game game) => game switch
    {
        Game.Genshin => "gs",
        Game.StarRail => "sr",
        _ => null,
    };

    private sealed record PortraitManifest([property: JsonPropertyName("schema")] int Schema,
        [property: JsonPropertyName("games")] Dictionary<string, Dictionary<string, CharacterAsset>>? Games);
    private sealed record CharacterAsset([property: JsonPropertyName("element")] string? Element,
        [property: JsonPropertyName("portraits")] Dictionary<string, PortraitAsset>? Portraits);
    private sealed record PortraitAsset([property: JsonPropertyName("path")] string Path);
}
