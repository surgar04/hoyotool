using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinUI3Starter.Updates;

/// <summary>固定使用项目自身的 GitHub Release API。附件重定向不携带私库授权头。</summary>
internal sealed class GitHubReleaseClient : IDisposable
{
    internal const string Repository = "surgar04/hoyotool";
    internal static readonly Uri ReleasePage = new($"https://github.com/{Repository}/releases");
    private const string Api = "https://api.github.com/repos/" + Repository;
    private readonly HttpClient _http;

    internal GitHubReleaseClient(HttpMessageHandler? handler = null)
    {
        _http = new(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        }) { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("HoYoTool-Updater/1.0");
    }

    internal async Task<UpdateRelease?> FindAsync(ReleaseVersion current, bool prerelease, string? credential, CancellationToken ct)
    {
        UpdateRelease? best = null;
        for (var page = 1; ; page++)
        {
            using var response = await SendAsync(new Uri($"{Api}/releases?per_page=100&page={page}"), credential, "application/vnd.github+json", 0, ct);
            using var document = await ReadJsonAsync(response, 12 * 1024 * 1024, ct);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new UpdateException("GitHub 返回了无效的版本列表。");
            var count = document.RootElement.GetArrayLength();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (Flag(entry, "draft") || !ReleaseVersion.TryParse(Text(entry, "tag_name"), out var version) || version.CompareTo(current) <= 0) continue;
                if (!prerelease && (Flag(entry, "prerelease") || version.IsPrerelease)) continue;
                if (best is not null && version.CompareTo(best.Version) <= 0) continue;
                var tag = Text(entry, "tag_name")!;
                var name = $"hoyotool-v{version}-win-x64";
                var assets = entry.TryGetProperty("assets", out var array) && array.ValueKind == JsonValueKind.Array
                    ? array.EnumerateArray().Where(item => Text(item, "state") == "uploaded").Select(item =>
                        new ReleaseAsset(Number(item, "id"), Text(item, "name") ?? "", Number(item, "size"), Text(item, "digest"))).ToArray() : [];
                var package = assets.FirstOrDefault(asset => asset.Id > 0 && asset.Size > 0 && asset.Name == name + ".zip");
                if (package is null) continue; // 仅考虑存在完整 Windows x64 附件的已发布版本。
                var manifest = assets.FirstOrDefault(asset => asset.Id > 0 && asset.Size is > 0 and <= 32768 && asset.Name == name + ".update.json");
                DateTimeOffset? published = DateTimeOffset.TryParse(Text(entry, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;
                best = new(version, tag, Text(entry, "body") ?? "", published, package, manifest, version.IsPrerelease || Flag(entry, "prerelease"));
            }
            if (count < 100 || !response.Headers.TryGetValues("Link", out var links) || !links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal))) break;
        }
        return best;
    }

    internal async Task<PendingUpdate> DownloadAsync(UpdateRelease release, UpdatePaths paths, string? credential,
        Action<long, long> progress, Action verifying, CancellationToken ct)
    {
        paths.Prepare();
        var hash = Digest(release.Package.Digest);
        if (release.Manifest is { } manifestAsset)
        {
            using var response = await SendAsync(AssetUri(manifestAsset.Id), credential, "application/octet-stream", 0, ct);
            var bytes = await ReadBytesAsync(response, 32768, ct);
            if (Digest(manifestAsset.Digest) is { } expected && !EqualHash(Convert.ToHexString(SHA256.HashData(bytes)), expected))
                throw new UpdateException("发布清单校验失败，请稍后重试。");
            // Windows PowerShell 产生的 UTF-8 清单可能带 BOM，解析时忽略其编码标记。
            var start = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(bytes.AsSpan(start), UpdatePaths.Json);
            if (manifest is not { SchemaVersion: 1, Product: UpdatePaths.Product, Runtime: UpdatePaths.Runtime } ||
                manifest.Version != release.Version.ToString() || manifest.Asset != release.Package.Name || manifest.Size != release.Package.Size ||
                Digest(manifest.Sha256) is not { } manifestHash || hash is not null && !EqualHash(hash, manifestHash))
                throw new UpdateException("发布清单与 GitHub 附件不一致，已拒绝更新。");
            hash = manifestHash;
        }
        if (hash is null) throw new UpdateException("此版本没有可验证的 SHA-256 摘要，请等待完整的发布包。");

        var archive = Path.Combine(paths.DownloadRoot, $"{release.Package.Id}-{hash[..12].ToLowerInvariant()}.zip");
        var partial = archive + ".part";
        if (!paths.IsArchive(archive) || !UpdatePaths.NoReparsePoints(partial)) throw new UpdateException("更新缓存路径无效。");
        if (File.Exists(archive))
        {
            verifying();
            if (await CheckFileAsync(archive, release.Package.Size, hash, ct))
            {
                await Task.Run(() => ValidatePackage(archive, release.Version), ct);
                return new(release.Version.ToString(), release.Tag, archive, release.Package.Size, hash, release.Notes, release.Prerelease);
            }
            File.Delete(archive);
        }

        // 由附件 ID 与摘要共同命名续传文件，避免把另一个版本的部分内容拼接到当前附件。
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                if (offset > release.Package.Size) { File.Delete(partial); offset = 0; }
                progress(offset, release.Package.Size);
                if (offset < release.Package.Size)
                    await TransferAsync(release.Package, credential, partial, offset, progress, ct);
                break;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && attempt < 2 &&
                (error is IOException or HttpRequestException || error is UpdateException { Retryable: true }))
            { await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct); }
        }
        verifying();
        if (!await CheckFileAsync(partial, release.Package.Size, hash, ct))
        {
            File.Delete(partial);
            throw new UpdateException("下载包大小或 SHA-256 校验失败，已清理无效文件。" );
        }
        await Task.Run(() => ValidatePackage(partial, release.Version), ct);
        File.Move(partial, archive, overwrite: true);
        return new(release.Version.ToString(), release.Tag, archive, release.Package.Size, hash, release.Notes, release.Prerelease);
    }

    /// <summary>下载内容寻址的独立资源附件，复用更新器的 Range 续传、重定向保护与摘要校验。</summary>
    internal async Task DownloadResourceAsync(string tag, string name, long size, string hash, string archive,
        string? credential, Action<long, long> progress, Action verifying, CancellationToken ct)
    {
        if (Digest(hash) is not { } expected || size <= 0 || !UpdatePaths.NoReparsePoints(archive) ||
            !UpdatePaths.NoReparsePoints(archive + ".part")) throw new UpdateException("资源下载路径或摘要无效。");
        if (File.Exists(archive))
        {
            verifying();
            if (await CheckFileAsync(archive, size, expected, ct)) return;
            File.Delete(archive);
        }
        using var response = await SendAsync(new Uri($"{Api}/releases/tags/{Uri.EscapeDataString(tag)}"), credential,
            "application/vnd.github+json", 0, ct);
        using var document = await ReadJsonAsync(response, 2 * 1024 * 1024, ct);
        var entry = document.RootElement;
        if (Flag(entry, "draft") || Text(entry, "tag_name") != tag || !entry.TryGetProperty("assets", out var assets))
            throw new UpdateException("所需资源版本尚未发布。");
        var asset = assets.EnumerateArray().Where(item => Text(item, "state") == "uploaded" && Text(item, "name") == name)
            .Select(item => new ReleaseAsset(Number(item, "id"), name, Number(item, "size"), Text(item, "digest"))).FirstOrDefault();
        if (asset is null || asset.Id <= 0 || asset.Size != size ||
            Digest(asset.Digest) is { } remoteHash && !EqualHash(remoteHash, expected))
            throw new UpdateException("GitHub 资源附件与本版本清单不一致。");
        string partial = archive + ".part";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                if (offset > size) { File.Delete(partial); offset = 0; }
                progress(offset, size);
                if (offset < size) await TransferAsync(asset, credential, partial, offset, progress, ct);
                break;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && attempt < 2 &&
                (error is IOException or HttpRequestException || error is UpdateException { Retryable: true }))
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
        verifying();
        if (!await CheckFileAsync(partial, size, expected, ct))
        {
            File.Delete(partial);
            throw new UpdateException("资源下载包校验失败，请重新下载。");
        }
        File.Move(partial, archive, true);
    }

    private async Task TransferAsync(ReleaseAsset asset, string? credential, string partial, long offset,
        Action<long, long> progress, CancellationToken ct)
    {
        using var response = await SendAsync(AssetUri(asset.Id), credential, "application/octet-stream", offset, ct);
        if (offset > 0 && response.StatusCode == HttpStatusCode.OK) offset = 0; // 服务端忽略 Range 时，重新下载。
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.From != offset || range.Length != asset.Size) throw new UpdateException("服务器返回的续传区间无效。" );
        }
        else if (response.StatusCode != HttpStatusCode.OK) throw new UpdateException("服务器没有返回完整的发布附件。", retryable: true);
        await using var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write,
            FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0 && output.Length != offset) throw new UpdateException("更新缓存正在被其他程序使用，请重试。");
        output.Position = offset;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[128 * 1024];
        long received = offset;
        var last = Environment.TickCount64;
        using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            while (true)
            {
                inactivity.CancelAfter(TimeSpan.FromSeconds(45));
                var length = await input.ReadAsync(buffer, inactivity.Token);
                if (length == 0) break;
                received += length;
                if (received > asset.Size) throw new UpdateException("下载数据超过发布附件的声明大小。" );
                await output.WriteAsync(buffer.AsMemory(0, length), ct);
                if (Environment.TickCount64 - last >= 250) { progress(received, asset.Size); last = Environment.TickCount64; }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("下载连接超时，正在尝试续传。", retryable: true); }
        await output.FlushAsync(ct);
        progress(received, asset.Size);
        if (received != asset.Size) throw new UpdateException("下载中断，正在尝试续传。", retryable: true);
    }

    internal static async Task<bool> CheckFileAsync(string path, long size, string sha256, CancellationToken ct)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != size || Digest(sha256) is not { } expected) return false;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return EqualHash(Convert.ToHexString(await SHA256.HashDataAsync(file, ct)), expected);
    }

    internal static void ValidatePackage(string path, ReleaseVersion version)
    {
        using var archive = ZipFile.OpenRead(path);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') || name.Contains('\0') ||
                name.TrimEnd('/').Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsReservedName(part)) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & 0x400) != 0 ||
                !names.Add(name.TrimEnd('/')))
                throw new UpdateException("发布 ZIP 含有不安全或重复的路径。" );
        }
        var marker = archive.GetEntry(UpdatePaths.MarkerName);
        if (marker is null || marker.Length > 16384 || archive.GetEntry(UpdatePaths.EntryPoint) is not { Length: > 0 })
            throw new UpdateException("发布包缺少安装清单或应用入口。" );
        using var stream = marker.Open();
        using var reader = new StreamReader(stream);
        var installation = JsonSerializer.Deserialize<InstallationMarker>(reader.ReadToEnd(), UpdatePaths.Json);
        if (!UpdatePaths.ValidMarker(installation) || installation!.Version != version.ToString())
            throw new UpdateException("发布包内部版本与 GitHub 标签不一致。" );
    }

    private static bool IsReservedName(string part)
    {
        var name = part.Split('.')[0].ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" ||
            name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) && name[3] is >= '1' and <= '9';
    }

    private static Uri AssetUri(long id) => new($"{Api}/releases/assets/{id}");
    private async Task<HttpResponseMessage> SendAsync(Uri uri, string? credential, string accept, long offset, CancellationToken ct)
    {
        for (int hop = 0; hop < 6; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) ||
                !(uri.IdnHost == "api.github.com" || uri.IdnHost == "github.com" || uri.IdnHost.EndsWith(".githubusercontent.com", StringComparison.Ordinal)))
                throw new UpdateException("GitHub 返回了不受信任的附件地址。" );
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd(accept);
            if (uri.IdnHost == "api.github.com")
            {
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                if (!string.IsNullOrEmpty(credential)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            }
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub 连接超时，请重试。", retryable: true); }
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new UpdateException("GitHub 附件重定向缺少目标。" );
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = (int)response.StatusCode;
            var rateLimited = status == 429 || response.Headers.TryGetValues("X-RateLimit-Remaining", out var quota) && quota.Contains("0");
            response.Dispose();
            if (rateLimited) throw new UpdateException("GitHub API 请求频率受限，请稍后重试。" );
            if (status is 401 or 403 or 404) throw new UpdateException("无法访问私有仓库的发布版本，请检查 GitHub 登录、令牌有效期及版本读取权限。", authorization: true);
            throw new UpdateException($"GitHub 请求失败（HTTP {status}），请稍后重试。", retryable: status >= 500);
        }
        throw new UpdateException("GitHub 附件重定向次数过多。" );
    }

    private static async Task<byte[]> ReadBytesAsync(HttpResponseMessage response, int maximum, CancellationToken ct)
    {
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        using var data = new MemoryStream();
        byte[] buffer = new byte[8192];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        while (await source.ReadAsync(buffer, timeout.Token) is var count && count > 0)
        {
            if (data.Length + count > maximum) throw new UpdateException("GitHub 返回的数据超过预期大小。" );
            data.Write(buffer, 0, count);
        }
        return data.ToArray();
    }
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, int maximum, CancellationToken ct) =>
        JsonDocument.Parse(await ReadBytesAsync(response, maximum, ct));
    private static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long Number(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.TryGetInt64(out var number) ? number : 0;
    private static bool Flag(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    internal static string? Digest(string? input)
    {
        if (input?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true) input = input[7..];
        return input is { Length: 64 } && input.All(Uri.IsHexDigit) ? input.ToUpperInvariant() : null;
    }
    private static bool EqualHash(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    public void Dispose() => _http.Dispose();
}
