using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

internal sealed record ResourcePackDescriptor(int SchemaVersion, string Product, string Revision, string Tag,
    string Asset, long Size, string Sha256, ResourceFile[] Files);

/// <summary>版本绑定的业务资源目录。程序更新、回滚与资源安装相互独立，同一资源版本可跨应用版本复用。</summary>
internal static class ResourcePackStore
{
    private static readonly Lazy<ResourcePackDescriptor> Catalog = new(ReadDescriptor);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static ResourcePackDescriptor Descriptor => Catalog.Value;
    private static string StoreRoot => Path.Combine(HoyolabAccounts.DataDirectory, "Resources", "packs");
    internal static string Root => Path.Combine(StoreRoot, Descriptor.Revision);
    internal static string Archive => Path.Combine(HoyolabAccounts.DataDirectory, "Resources", "downloads", Descriptor.Sha256 + ".zip");
    internal static bool Ready { get; private set; }
    private const string ReadyMarker = ".verified";

    private static ResourcePackDescriptor ReadDescriptor()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "resource-pack.json"));
        if (stream.Length > 6 * 1024 * 1024) throw new IOException("资源清单过大。");
        var pack = JsonSerializer.Deserialize<ResourcePackDescriptor>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (pack is not { SchemaVersion: 1, Product: "HoYoTool", Asset: "hoyotool-resources.zip", Size: > 0, Files.Length: > 0 } ||
            !ValidHash(pack.Revision) || !ValidHash(pack.Sha256) || pack.Tag != "resources-" + pack.Sha256[..24].ToLowerInvariant() ||
            pack.Files.Any(file => file.Bytes < 0 || !ValidHash(file.Hash)) ||
            pack.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pack.Files.Length)
            throw new IOException("资源清单无效，请重新下载安装包。");
        return pack;
    }

    private static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    /// <summary>启动时校验安装标记和各文件大小。首次安装完整校验每个文件的 SHA-256，设置页可随时重新检查。</summary>
    internal static Task<bool> CheckReadyAsync(CancellationToken ct) => Task.Run(() =>
    {
        Ready = CheckReady();
        return Ready;
    }, ct);

    private static bool CheckReady()
    {
        try
        {
            if (!File.Exists(Path.Combine(Root, ReadyMarker)) || File.ReadAllText(Path.Combine(Root, ReadyMarker)) != Descriptor.Revision)
                return false;
            foreach (var entry in Descriptor.Files)
            {
                var file = new FileInfo(ResourceLibrary.SafePath(Root, entry.Path));
                if (!file.Exists || file.Length != entry.Bytes) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>本地 ZIP 与联网下载共用安装事务。拒绝路径穿越、额外文件、缺失文件及内容不符的资源。</summary>
    internal static async Task InstallAsync(string archive, Action<int, int> progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(StoreRoot);
            using var installLock = await AcquireLockAsync(ct);
            if (CheckReady()) { Ready = true; return; }
            await Task.Run(() => Extract(archive, progress, ct), ct);
            Ready = true;
        }
        finally { Gate.Release(); }
    }

    private static async Task<FileStream> AcquireLockAsync(CancellationToken ct)
    {
        string path = ResourceLibrary.SafePath(StoreRoot, Descriptor.Revision + ".lock");
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 120) { await Task.Delay(500, ct); }
        }
    }

    private static void Extract(string archive, Action<int, int> progress, CancellationToken ct)
    {
        var pack = Descriptor;
        using var stream = File.OpenRead(archive);
        if (stream.Length != pack.Size || !Convert.ToHexString(SHA256.HashData(stream)).Equals(pack.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("资源包大小或 SHA-256 不匹配。");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var expected = pack.Files.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        if (zip.Entries.Count != expected.Count) throw new IOException("资源归档文件数量与清单不一致。");
        string staging = ResourceLibrary.SafePath(StoreRoot, pack.Revision + ".stage-" + Guid.NewGuid().ToString("N"));
        string backup = ResourceLibrary.SafePath(StoreRoot, pack.Revision + ".old-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            int completed = 0;
            byte[] buffer = new byte[128 * 1024];
            foreach (var item in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!expected.Remove(item.FullName, out var entry) || item.Length != entry.Bytes ||
                    (item.ExternalAttributes >> 16 & 0xF000) == 0xA000) throw new IOException("资源归档中存在异常文件。");
                string path = ResourceLibrary.SafePath(staging, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var input = item.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                long written = 0;
                int count;
                while ((count = input.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    written += count;
                    if (written > entry.Bytes) throw new IOException("资源文件超过清单大小。");
                    output.Write(buffer, 0, count);
                    hash.AppendData(buffer, 0, count);
                }
                if (written != entry.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(entry.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("资源文件摘要不一致。");
                progress(++completed, pack.Files.Length);
            }
            if (expected.Count != 0) throw new IOException("资源包文件缺失。");
            File.WriteAllText(Path.Combine(staging, ReadyMarker), pack.Revision);
            ct.ThrowIfCancellationRequested();
            // 完整验证成功后再切换目录，失败时原目录仍可回滚。
            if (Directory.Exists(Root)) Directory.Move(Root, backup);
            try { Directory.Move(staging, Root); }
            catch
            {
                if (Directory.Exists(backup) && !Directory.Exists(Root)) Directory.Move(backup, Root);
                throw;
            }
            TryRemoveDirectory(backup);
        }
        finally { TryRemoveDirectory(staging); }
    }

    private static void TryRemoveDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static Uri? Image(string relative)
    {
        try
        {
            if (ResourceLibrary.Override(relative) is { } custom) return custom;
            string path = ResourceLibrary.SafePath(Root, relative);
            return File.Exists(path) ? new Uri(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
