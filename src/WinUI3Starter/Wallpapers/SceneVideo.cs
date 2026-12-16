using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace WinUI3Starter.Wallpapers;

internal sealed record SceneVideo(string Path, long Offset, long Length)
{
    private const int MaxEntries = 65536;
    private const int MaxIndexBytes = 16 * 1024 * 1024;

    // 仅在实时渲染失败后读取 PKG 索引和候选视频前缀，再把选中的区间交给 MediaPlayer。
    internal static SceneVideo? Find(WallpaperItem item)
    {
        if (!System.IO.Path.GetExtension(item.Entry).Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            return null;
        using var stream = new FileStream(item.EntryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != 8 || !Encoding.ASCII.GetString(reader.ReadBytes(8)).StartsWith("PKGV", StringComparison.Ordinal))
            return null;
        int count = reader.ReadInt32();
        if (count is <= 0 or > MaxEntries)
            return null;

        var candidates = new List<(uint Offset, uint Length)>();
        for (int i = 0; i < count; i++)
        {
            int size = reader.ReadInt32();
            if (size is <= 0 or > 1024 || stream.Position + size + 8 > stream.Length || stream.Position > MaxIndexBytes)
                return null;
            var name = Encoding.UTF8.GetString(reader.ReadBytes(size));
            uint offset = reader.ReadUInt32();
            uint length = reader.ReadUInt32();
            if (length > 32 && (name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ||
                                name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)))
                candidates.Add((offset, length));
        }

        long data = stream.Position;
        Span<byte> prefix = stackalloc byte[208];
        foreach (var entry in candidates.OrderByDescending(candidate => candidate.Length))
        {
            long start = data + entry.Offset;
            long end = start + entry.Length;
            if (end > stream.Length) continue;
            stream.Position = start;
            int prefixSize = (int)Math.Min(prefix.Length, entry.Length);
            int read = stream.ReadAtLeast(prefix[..prefixSize], prefixSize, throwOnEndOfStream: false);
            for (int i = 4; i <= read - 8; i++)
            {
                if (!prefix.Slice(i, 4).SequenceEqual("ftyp"u8)) continue;
                uint size = BinaryPrimitives.ReadUInt32BigEndian(prefix.Slice(i - 4, 4));
                long video = start + i - 4;
                if (size < 16 || size > 1024 || video + size > end) continue;
                return new(item.EntryPath, video, end - video);
            }
        }
        return null;
    }
}
