using System.IO;
using System.Text.Json;

namespace WinUI3Starter.Calculations;

public enum PanelAssetKind { Character, Equipment, Set }

public sealed record PanelPieceAsset(string Name, int Slot, int? Rarity, string? Icon);

public sealed record PanelAsset(string Name, string Directory, string[] Images, string[] Rules,
    IReadOnlyDictionary<string, PanelPieceAsset>? Pieces);

/// <summary>在版本固定的素材库中，以游戏、类型和数字 ID 查找原图与规则文件。</summary>
public sealed class PanelAssetLibrary
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root;
    private readonly AssetIndex _index;
    private readonly HashSet<string> _files;

    public PanelAssetLibrary(string libraryRoot)
    {
        _root = Path.GetFullPath(libraryRoot);
        using var indexFile = File.OpenRead(Path.Combine(_root, "catalog.json"));
        _index = JsonSerializer.Deserialize<AssetIndex>(indexFile, Json)
            ?? throw new InvalidDataException("面板素材索引为空。");
        using var manifestFile = File.OpenRead(Path.Combine(_root, "manifest.json"));
        var manifest = JsonSerializer.Deserialize<AssetManifest>(manifestFile, Json)
            ?? throw new InvalidDataException("面板素材清单为空。");
        if (_index.Schema != 1 || manifest.Schema != 1 || _index.Revision != manifest.Revision)
            throw new InvalidDataException("面板素材索引与清单版本不匹配。");
        _files = manifest.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
    }

    public string Revision => _index.Revision;

    public PanelAsset? Find(PanelGame game, PanelAssetKind kind, string id)
    {
        var gameKey = game switch
        {
            PanelGame.Genshin => "gs",
            PanelGame.StarRail => "sr",
            PanelGame.ZenlessZoneZero => "zzz",
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };
        if (!_index.Games.TryGetValue(gameKey, out var items)) return null;
        var lookup = kind switch
        {
            PanelAssetKind.Character => items.Characters,
            PanelAssetKind.Equipment => items.Equipment,
            PanelAssetKind.Set => items.Sets,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        return lookup.GetValueOrDefault(id);
    }

    /// <summary>仅读取版本清单中登记的相对路径，方便角色面板按需解码而无需加载整套素材。</summary>
    public Stream OpenAsset(string relativePath)
    {
        if (!_files.Contains(relativePath) || Path.IsPathFullyQualified(relativePath))
            throw new FileNotFoundException("此素材路径未在面板素材清单中登记。", relativePath);
        var fullPath = Path.GetFullPath(relativePath, _root);
        var relative = Path.GetRelativePath(_root, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("面板素材路径超出了素材库目录。");
        return File.OpenRead(fullPath);
    }

    private sealed record AssetIndex(int Schema, string Revision, Dictionary<string, GameAssetIndex> Games);
    private sealed record GameAssetIndex(Dictionary<string, PanelAsset> Characters,
        Dictionary<string, PanelAsset> Equipment, Dictionary<string, PanelAsset> Sets);
    private sealed record AssetManifest(int Schema, string Revision, ManifestFile[] Files);
    private sealed record ManifestFile(string Path);
}
