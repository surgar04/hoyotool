using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HadalBot.HoYoLab;
using Microsoft.Win32;

namespace WinUI3Starter.Wishes;

/// <summary>只从本机国际服游戏自身的日志和网页缓存读取记录授权，文件全程以只读方式打开。</summary>
internal static partial class GameHistoryDiscovery
{
    private const int ChunkSize = 256 * 1024;
    private const int UrlLimit = 8192;
    private static readonly EnumerationOptions LocalDirectories = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
    };
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "WinSxS", "$Recycle.Bin", "System Volume Information", "WindowsApps", "Recovery",
        "Windows.old", ".git", "node_modules", "Cache_Data", "webCaches", "StreamingAssets",
    };

    private sealed record Installation(string Executable, string DataFolder, string[] ProductNames, string[] LogFolders);
    private static readonly Dictionary<Game, Installation> Installations = new()
    {
        [Game.Genshin] = new("GenshinImpact.exe", "GenshinImpact_Data",
            ["Genshin Impact"], ["miHoYo/Genshin Impact", "Cognosphere/Genshin Impact"]),
        [Game.StarRail] = new("StarRail.exe", "StarRail_Data",
            ["Honkai Star Rail", "Honkai: Star Rail", "Star Rail"], ["Cognosphere/Star Rail"]),
        [Game.ZenlessZoneZero] = new("ZenlessZoneZero.exe", "ZenlessZoneZero_Data",
            ["ZenlessZoneZero", "Zenless Zone Zero"], ["miHoYo/ZenlessZoneZero", "Cognosphere/ZenlessZoneZero"]),
    };

    internal static IReadOnlyList<string> Find(GameRole role, string? chosenFolder, CancellationToken ct,
        Action? startDeepSearch = null)
    {
        var game = Installations[role.Game];
        var logs = GetGameLogs(game).OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
        var urls = new List<string>();
        var seenLinks = new HashSet<string>(StringComparer.Ordinal);
        var seenInstalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Read(string file)
        {
            foreach (var candidate in ReadUrls(file, ct))
            {
                var query = WishAuthorization.Normalize(candidate, role);
                if (query is not null && seenLinks.Add(query)) urls.Add(query);
                if (urls.Count >= 8) break;
            }
        }

        void ReadInstallation(string path)
        {
            ct.ThrowIfCancellationRequested();
            if (urls.Count >= 8 || !seenInstalls.Add(path)) return;
            foreach (var file in CacheFiles(path, game))
            {
                Read(file);
                if (urls.Count >= 8) break;
            }
        }

        if (chosenFolder is not null)
        {
            foreach (var install in CandidateDirectories(chosenFolder, game))
                ReadInstallation(install);
            if (seenInstalls.Count == 0)
                throw new InvalidDataException("所选文件夹未找到游戏程序和资源目录。请选择游戏目录。");
        }
        else
        {
            // Unity 启动日志指向实际安装位置，包括迁移后的路径和自定义盘符。
            foreach (var log in logs)
            {
                Read(log);
                foreach (var install in ReadLogDirectories(log, game))
                    ReadInstallation(install);
            }

            if (urls.Count == 0)
            {
                var hints = RunningGamePaths(game).Concat(RegistryPaths(game)).Concat(EpicPaths(game)).Concat(SteamPaths());
                foreach (var hint in hints)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var install in CandidateDirectories(hint, game))
                        ReadInstallation(install);
                    if (urls.Count >= 8) break;
                }
            }

            if (urls.Count == 0)
            {
                startDeepSearch?.Invoke();
                // 仅遍历本机固定卷的目录名，并用程序和资源目录双重确认安装。
                foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
                {
                    foreach (var install in Walk(drive.RootDirectory.FullName, game, ct))
                    {
                        ReadInstallation(install);
                        if (urls.Count >= 8) break;
                    }
                    if (urls.Count >= 8) break;
                }
            }
        }

        if (urls.Count == 0)
            throw new InvalidDataException(seenInstalls.Count > 0
                ? "找到游戏目录，尚未读到国际服记录链接。请在游戏里打开记录页后重试。"
                : "未定位到国际服游戏缓存。可在导入菜单手动选择游戏目录。");
        return urls;
    }

    private static IEnumerable<string> GetGameLogs(Installation game)
    {
        var localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        foreach (var folder in game.LogFolders)
        foreach (var file in new[] { "Player.log", "Player-prev.log", "output_log.txt", "output_log-prev.txt" })
        {
            var path = Path.Combine(localLow, folder, file);
            if (File.Exists(path)) yield return path;
        }
    }

    private static IReadOnlyList<string> ReadLogDirectories(string file, Installation game)
    {
        try
        {
            using var stream = Open(file);
            using var reader = new StreamReader(stream);
            var text = new char[ChunkSize];
            var length = reader.ReadBlock(text, 0, text.Length);
            return DataDirectoryPath().Matches(new string(text, 0, length)).Select(match => match.Value)
                .Where(path => Path.GetFileName(path.TrimEnd('/', '\\')).Equals(game.DataFolder, StringComparison.OrdinalIgnoreCase))
                .SelectMany(path => CandidateDirectories(path, game)).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> RegistryPaths(Installation game)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var app = OpenRegistry(root, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + game.Executable);
            if (app?.GetValue(null) is string exe) yield return exe;
            if (app?.GetValue("Path") is string path) yield return path;
            using var uninstall = OpenRegistry(root, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null) continue;
            foreach (var entry in uninstall.GetSubKeyNames())
            {
                using var product = OpenRegistry(uninstall, entry);
                if (product?.GetValue("DisplayName") is not string display ||
                    (!game.ProductNames.Any(name => display.StartsWith(name, StringComparison.OrdinalIgnoreCase)) &&
                     !display.StartsWith("HoYoPlay", StringComparison.OrdinalIgnoreCase))) continue;
                if (product.GetValue("InstallLocation") is string install) yield return install;
                if (product.GetValue("DisplayIcon") is string icon) yield return icon;
            }
        }
    }

    private static RegistryKey? OpenRegistry(RegistryKey root, string name)
    {
        try { return root.OpenSubKey(name, writable: false); }
        catch (Exception error) when (error is SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static IEnumerable<string> RunningGamePaths(Installation game)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(game.Executable)))
        {
            using (process)
            {
                string? executable;
                try { executable = process.MainModule?.FileName; }
                catch (System.ComponentModel.Win32Exception) { continue; }
                catch (InvalidOperationException) { continue; }
                if (executable is not null) yield return executable;
            }
        }
    }

    private static IEnumerable<string> EpicPaths(Installation game)
    {
        var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) yield break;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item", LocalDirectories))
        {
            string? path = null;
            try
            {
                using var stream = Open(file);
                if (stream.Length > ChunkSize) continue;
                using var manifest = JsonDocument.Parse(stream);
                var root = manifest.RootElement;
                if (game.ProductNames.Contains(root.Text("DisplayName"), StringComparer.OrdinalIgnoreCase) ||
                    (root.Text("LaunchExecutable")?.EndsWith(game.Executable, StringComparison.OrdinalIgnoreCase) ?? false))
                    path = root.Text("InstallLocation");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            if (path is not null) yield return path;
        }
    }

    private static IEnumerable<string> SteamPaths()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        using var steam = OpenRegistry(root, @"SOFTWARE\Valve\Steam");
        if (steam?.GetValue("SteamPath") is not string installed) yield break;
        yield return Path.Combine(installed, "steamapps", "common");
        var list = Path.Combine(installed, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(list)) yield break;
        string manifest;
        try
        {
            using var stream = Open(list);
            if (stream.Length > ChunkSize) yield break;
            using var reader = new StreamReader(stream);
            manifest = reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { yield break; }
        foreach (Match match in SteamLibraryPath().Matches(manifest))
            yield return Path.Combine(match.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common");
    }

    private static IEnumerable<string> CandidateDirectories(string input, Installation game)
    {
        var path = input.Trim();
        if (path.EndsWith(",0", StringComparison.Ordinal)) path = path[..^2];
        path = Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(path.Trim('"')));
        if (path.Length == 0 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) yield break;
        if (File.Exists(path) || Path.GetFileName(path).Equals(game.DataFolder, StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path) ?? path;
        if (!Directory.Exists(path)) yield break;

        if (IsGame(path, game)) yield return path;
        foreach (var directory in Children(path))
        {
            if (IsGame(directory, game)) yield return directory;
            if (Path.GetFileName(directory).Equals("games", StringComparison.OrdinalIgnoreCase) ||
                game.ProductNames.Any(name => Path.GetFileName(directory).StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                foreach (var gameFolder in Children(directory))
                    if (IsGame(gameFolder, game)) yield return gameFolder;
        }
    }

    private static IEnumerable<string> Walk(string root, Installation game, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            if (IsGame(directory, game))
            {
                yield return directory;
                continue;
            }
            foreach (var child in Children(directory))
                pending.Push(child);
        }
    }

    private static bool IsGame(string directory, Installation game) =>
        File.Exists(Path.Combine(directory, game.Executable)) && Directory.Exists(Path.Combine(directory, game.DataFolder));

    private static IReadOnlyList<string> Children(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory, "*", LocalDirectories)
                .Where(path => !ExcludedDirectories.Contains(Path.GetFileName(path))).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> CacheFiles(string install, Installation game)
    {
        var roots = new[] { Path.Combine(install, game.DataFolder, "webCaches"), Path.Combine(install, "webCaches") };
        var folders = roots.Where(Directory.Exists)
            .SelectMany(root => Children(root).Where(path => Version.TryParse(Path.GetFileName(path), out _)).Prepend(root));
        return folders.SelectMany(folder => new[] { Path.Combine(folder, "Cache", "Cache_Data"), Path.Combine(folder, "Cache_Data") })
            .Where(Directory.Exists).SelectMany(CacheEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(File.GetLastWriteTimeUtc);
    }

    private static IEnumerable<string> CacheEntries(string directory) =>
        new[] { "data_2", "data_1", "data_3", "data_0" }.Select(name => Path.Combine(directory, name)).Where(File.Exists);

    private static IEnumerable<string> ReadUrls(string file, CancellationToken ct)
    {
        FileStream stream;
        try { stream = Open(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { yield break; }
        using (stream)
        {
            var bytes = new byte[ChunkSize + UrlLimit];
            // 从文件末尾向前扫描。块间留出完整 URL 的重叠长度，兼容二进制缓存的记录边界。
            for (long end = stream.Length; end > 0;)
            {
                ct.ThrowIfCancellationRequested();
                var start = Math.Max(0, end - ChunkSize);
                var length = (int)Math.Min(bytes.Length, stream.Length - start);
                try
                {
                    stream.Seek(start, SeekOrigin.Begin);
                    length = stream.ReadAtLeast(bytes.AsSpan(0, length), length, throwOnEndOfStream: false);
                }
                catch (IOException) { yield break; }
                var data = Encoding.Latin1.GetString(bytes, 0, length);
                foreach (Match match in HistoryUrl().Matches(data).Reverse())
                {
                    if (match.Length < UrlLimit && match.Index < end - start &&
                        match.Value.Contains("authkey=", StringComparison.OrdinalIgnoreCase))
                        yield return match.Value;
                }
                end = start;
            }
        }
    }

    private static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    [GeneratedRegex("""[A-Za-z]:[\\/][^\r\n"<>|]+?[\\/](?:GenshinImpact_Data|StarRail_Data|ZenlessZoneZero_Data)(?=[\\/])""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataDirectoryPath();

    [GeneratedRegex("""https://[a-zA-Z0-9.-]+/[A-Za-z0-9._~!$&'()*+,;=:@/?%#\[\]-]{1,8100}""", RegexOptions.CultureInvariant)]
    private static partial Regex HistoryUrl();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SteamLibraryPath();
}
