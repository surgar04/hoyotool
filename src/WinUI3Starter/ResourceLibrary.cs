using System.IO;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

internal sealed record ResourceFile(string Path, long Bytes, string Hash);

/// <summary>业务资源的路径与已有头像覆盖兼容。下载包的版本和校验由 ResourcePackStore 统一维护。</summary>
internal static class ResourceLibrary
{
    internal static string Root => ResourcePackStore.Root;
    private static string OverrideRoot => Path.Combine(HoyolabAccounts.DataDirectory, "Resources", "overrides");

    // 资源路径必须位于给定根目录，拒绝绝对路径、目录穿越及重解析点。
    internal static string SafePath(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new IOException("无效的资源路径。");
        string basePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(basePath, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("无效的资源路径。");
        for (string? part = path; part is not null && part.StartsWith(basePath, StringComparison.OrdinalIgnoreCase); part = Path.GetDirectoryName(part))
            if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("不支持链接形式的资源路径。");
        return path;
    }

    // 已有的用户头像覆盖保留在独立数据目录，应用精简不会删除用户素材。
    internal static Uri? Override(string relative)
    {
        if (!Directory.Exists(OverrideRoot)) return null;
        try
        {
            var file = SafePath(OverrideRoot, relative);
            return File.Exists(file) ? new Uri(file) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1073741824d:F2} GB" :
        bytes >= 1024 * 1024 ? $"{bytes / 1048576d:F2} MB" : $"{bytes / 1024d:F1} KB";
}
