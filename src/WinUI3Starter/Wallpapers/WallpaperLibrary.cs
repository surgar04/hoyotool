using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinUI3Starter.Wallpapers;

internal enum WallpaperKind { Image, Video, Scene, Web }

internal sealed record WallpaperItem(string Title, WallpaperKind Kind, string Root, string Entry,
    string? Preview = null, string[]? Slides = null, int SlideSeconds = 60)
{
    internal string EntryPath => Path.Combine(Root, Entry);
    internal bool IsProject { get; init; }
    public string Label => $"{Title} · {Kind switch
    {
        WallpaperKind.Scene => "场景",
        WallpaperKind.Web => "网页",
        WallpaperKind.Video => "视频",
        _ => Slides is { Length: > 1 } ? "幻灯片" : "图片",
    }}";
}

internal sealed record WallpaperOptions(string? Path = null, int SceneFps = 30, bool Muted = true, bool SceneScripts = false);

/// <summary>读取本机壁纸清单和播放偏好，扫描阶段不加载媒体文件。</summary>
internal static class WallpaperLibrary
{
    private const string WorkshopId = "431960";
    private static readonly string[] Images = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];
    private static readonly string[] Videos = [".mp4", ".m4v", ".webm", ".mov", ".wmv", ".mkv"];
    private static readonly EnumerationOptions Files = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
        IgnoreInaccessible = true,
    };
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HoYoTool", "wallpaper.json");

    internal static WallpaperOptions ReadOptions()
    {
        try
        {
            using var input = File.OpenRead(SettingsPath);
            if (input.Length <= 65536)
                return JsonSerializer.Deserialize<WallpaperOptions>(input) ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal static void SaveOptions(WallpaperOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(options));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static (WallpaperItem[] Items, string? AssetsRoot) Discover()
    {
        var roots = SteamLibraries();
        var projects = new Dictionary<string, WallpaperItem>(StringComparer.OrdinalIgnoreCase);
        string? assets = null;
        foreach (var root in roots)
        {
            string installation = Path.Combine(root, "steamapps", "common", "wallpaper_engine");
            string candidate = Path.Combine(installation, "assets");
            if (Directory.Exists(candidate))
                assets ??= candidate;

            foreach (var library in new[] { Path.Combine(root, "steamapps", "workshop", "content", WorkshopId),
                         Path.Combine(installation, "projects", "defaultprojects"),
                         Path.Combine(installation, "projects", "myprojects") })
            {
                if (!Directory.Exists(library))
                    continue;
                try
                {
                    foreach (string directory in Directory.EnumerateDirectories(library, "*", Files))
                    {
                        if (TryOpen(directory) is { } item)
                            projects.TryAdd(item.Root, item);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return (projects.Values.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(), assets);
    }

    internal static WallpaperItem? TryOpen(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            path = Path.GetFullPath(path);
            if (Directory.Exists(path))
                return ReadProject(path);
            if (!File.Exists(path))
                return null;
            if (Path.GetFileName(path).Equals("project.json", StringComparison.OrdinalIgnoreCase))
                return ReadProject(Path.GetDirectoryName(path)!);

            var kind = Identify(path);
            return kind is WallpaperKind.Image or WallpaperKind.Video
                ? new(Path.GetFileNameWithoutExtension(path), kind.Value, Path.GetDirectoryName(path)!, Path.GetFileName(path))
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
    }

    private static WallpaperItem? ReadProject(string root)
    {
        var manifest = Resolve(root, "project.json");
        if (manifest is null || !File.Exists(manifest))
            return null;
        using var file = File.OpenRead(manifest);
        if (file.Length > 2 * 1024 * 1024)
            return null;
        using var json = JsonDocument.Parse(file);
        var project = json.RootElement;
        if (project.ValueKind != JsonValueKind.Object)
            return null;

        string title = GetString(project, "title") ?? Path.GetFileName(root);
        string? entry = GetString(project, "file");
        string? preview = GetString(project, "preview");
        if (Identify(preview) != WallpaperKind.Image || Resolve(root, preview) is not { } image || !File.Exists(image))
            preview = null;

        var kind = GetString(project, "type")?.ToLowerInvariant() switch
        {
            "scene" => WallpaperKind.Scene,
            "web" => WallpaperKind.Web,
            "video" => WallpaperKind.Video,
            "picture" or "image" or "gif" => WallpaperKind.Image,
            "application" => null,
            _ => Identify(entry),
        };
        if (GetString(project, "type")?.Equals("application", StringComparison.OrdinalIgnoreCase) == true)
            return null;
        if ((kind is null or WallpaperKind.Image) && project.TryGetProperty("preset", out var preset) &&
            preset.ValueKind == JsonValueKind.Object && ReadSlides(root, preset) is { Length: > 0 } slides)
        {
            int seconds = GetInt(preset, "imageswitchtimes") switch { 2 => 300, 3 => 600, 4 => 1800, 5 => 3600, _ => 60 };
            return new(title, WallpaperKind.Image, root, slides[0], preview, slides, seconds) { IsProject = true };
        }
        if (kind == WallpaperKind.Scene)
            entry = new[] { entry, "scene.pkg", "scene.json" }.FirstOrDefault(value =>
                Identify(value) == WallpaperKind.Scene && Resolve(root, value) is { } filePath && File.Exists(filePath));
        else if (kind == WallpaperKind.Web)
            entry ??= "index.html";
        if (kind is null || Identify(entry) != kind || Resolve(root, entry) is not { } resolved || !File.Exists(resolved))
            return null;
        return new(title, kind.Value, root, entry!, preview) { IsProject = true };
    }

    private static string[] ReadSlides(string root, JsonElement preset)
    {
        if (GetInt(preset, "wallpapermode") is 1 or 2 &&
            Resolve(root, GetString(preset, "customdirectory")) is { } folder && Directory.Exists(folder))
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = 3,
                IgnoreInaccessible = true, AttributesToSkip = Files.AttributesToSkip,
            };
            return Directory.EnumerateFiles(folder, "*", options)
                .Where(file => Identify(file) == WallpaperKind.Image).Take(2000)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(file => Path.GetRelativePath(root, file)).ToArray();
        }
        var image = GetString(preset, "image");
        return Identify(image) == WallpaperKind.Image && Resolve(root, image) is { } path && File.Exists(path)
            ? [image!] : [];
    }

    internal static WallpaperKind? Identify(string? file)
    {
        string extension = Path.GetExtension(file)?.ToLowerInvariant() ?? "";
        if (Images.Contains(extension)) return WallpaperKind.Image;
        if (Videos.Contains(extension)) return WallpaperKind.Video;
        if (extension is ".html" or ".htm") return WallpaperKind.Web;
        if (extension is ".pkg" or ".json") return WallpaperKind.Scene;
        return null;
    }

    // 壁纸项目可能来自工坊。资源路径须位于项目目录，且不能使用流名、盘符或重解析点。
    internal static string? Resolve(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
            return null;
        var pieces = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        if (pieces.Length == 0 || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            return null;
        foreach (string part in pieces)
        {
            if (part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return null;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }
        return current;
    }

    private static HashSet<string> SteamLibraries()
    {
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string configured)
            libraries.Add(Path.GetFullPath(configured));
        libraries.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        foreach (string steam in libraries.ToArray())
        {
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            try
            {
                if (!File.Exists(vdf) || new FileInfo(vdf).Length > 1024 * 1024) continue;
                foreach (Match entry in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string value = entry.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal);
                    if (Path.IsPathFullyQualified(value)) libraries.Add(Path.GetFullPath(value));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return libraries;
    }

    private static string? GetString(JsonElement value, string key) =>
        value.TryGetProperty(key, out var result) && result.ValueKind == JsonValueKind.String ? result.GetString() : null;

    private static int GetInt(JsonElement value, string key) =>
        value.TryGetProperty(key, out var result) && int.TryParse(result.ToString(), out int parsed) ? parsed : 0;
}
