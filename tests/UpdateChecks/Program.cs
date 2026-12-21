using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinUI3Starter.Updates;
using WinUI3Starter.CheckIns;

// 独立于 WinUI 运行，确定性验证 GitHub 版本选择、私库附件重定向、断点续传和校验。
static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static ReleaseVersion Version(string value)
{
    Require(ReleaseVersion.TryParse(value, out var version), $"Invalid fixture version {value}");
    return version;
}

Require(Version("v2.0.0").CompareTo(Version("2.0.0-rc.9")) > 0, "正式版优先级错误");
Require(Version("1.1.0-beta.10").CompareTo(Version("1.1.0-beta.2")) > 0, "预发布数字排序错误");
Require(Version("1.1.0+build.7").CompareTo(Version("1.1.0+build.8")) == 0, "构建元数据影响版本优先级");
Require(!ReleaseVersion.TryParse("1.01.0", out _) && !ReleaseVersion.TryParse("1.0.0-01", out _), "非法版本号被接受");

// 本机签到边界：本地 05:30、迟到启动、用户手动签到、跨日及失败重试。
var zone = TimeZoneInfo.CreateCustomTimeZone("QA-UTC+8", TimeSpan.FromHours(8), "QA", "QA");
var before = new DateTimeOffset(2026, 12, 20, 21, 29, 0, TimeSpan.Zero);
var due = before.AddMinutes(1);
Require(!DailyCheckInPolicy.IsDue(before, zone) && DailyCheckInPolicy.IsDue(due, zone), "本机签到时间边界错误");
Require(DailyCheckInPolicy.ShouldAttempt(due, zone, DailyCheckInState.Waiting, before), "到时未补签");
Require(DailyCheckInPolicy.ShouldAttempt(due.AddHours(5), zone, null, null), "迟到启动未立即补签");
Require(DailyCheckInPolicy.Complete(DailyCheckInState.AlreadySigned), "用户手动签到被视为失败");
Require(DailyCheckInPolicy.ShouldAttempt(due, zone, DailyCheckInState.AlreadySigned, before), "到达计划时间未确认官方签到日");
Require(!DailyCheckInPolicy.ShouldAttempt(due.AddMinutes(1), zone, DailyCheckInState.AlreadySigned, due, true), "当天已签到仍重复请求");
Require(DailyCheckInPolicy.ShouldAttempt(due.AddDays(1), zone, DailyCheckInState.Signed, due), "跨日未重新签到");
Require(!DailyCheckInPolicy.ShouldAttempt(due.AddMinutes(14), zone, DailyCheckInState.Failed, due)
    && DailyCheckInPolicy.ShouldAttempt(due.AddMinutes(15), zone, DailyCheckInState.Failed, due), "失败退避时间错误");
Console.WriteLine("Local check-in scheduling policy passed.");

var root = Path.Combine(Directory.GetCurrentDirectory(), ".local", "update-tests", "engine-" + Guid.NewGuid().ToString("N"));
var install = Path.Combine(root, "app");
Directory.CreateDirectory(install);
File.WriteAllText(Path.Combine(install, UpdatePaths.EntryPoint), "fixture only");
UpdatePaths.Write(Path.Combine(install, UpdatePaths.MarkerName), new InstallationMarker(1, UpdatePaths.Product,
    ReleaseVersion.Current.ToString(), UpdatePaths.Runtime, UpdatePaths.EntryPoint));
var paths = new UpdatePaths(install);
Require(paths.CanInstall, "发布清单未被识别");
var target = Version("99.0.0");
var zipName = $"hoyotool-v{target}-win-x64.zip";
var manifestName = $"hoyotool-v{target}-win-x64.update.json";
byte[] zip;
using (var buffer = new MemoryStream())
{
    using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
    {
        void Write(string name, string value)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(value);
        }
        Write(UpdatePaths.MarkerName, JsonSerializer.Serialize(new InstallationMarker(1, UpdatePaths.Product, target.ToString(), UpdatePaths.Runtime, UpdatePaths.EntryPoint), UpdatePaths.Json));
        Write(UpdatePaths.EntryPoint, "fixture executable content");
        Write("Updates/install-update.ps1", "fixture script");
    }
    zip = buffer.ToArray();
}
var hash = Convert.ToHexString(SHA256.HashData(zip));
var metadata = JsonSerializer.SerializeToUtf8Bytes(new UpdateManifest(1, UpdatePaths.Product, target.ToString(), UpdatePaths.Runtime, zipName, zip.Length, hash), UpdatePaths.Json);
var manifestHash = Convert.ToHexString(SHA256.HashData(metadata));
var fixture = new ReleaseFixture(zip, metadata, hash, manifestHash, zipName, manifestName);
using var client = new GitHubReleaseClient(fixture);
var stable = await client.FindAsync(Version("0.1.0"), false, "fixture-token", CancellationToken.None);
Require(stable?.Version.CompareTo(target) == 0, "正式频道没有选择最高正式版本");
var beta = await client.FindAsync(Version("0.1.0"), true, "fixture-token", CancellationToken.None);
Require(beta?.Version.CompareTo(Version("100.0.0-beta.1")) == 0, "预发布频道选择错误");
paths.Prepare();
var partial = Path.Combine(paths.DownloadRoot, $"21-{hash[..12].ToLowerInvariant()}.zip.part");
await File.WriteAllBytesAsync(partial, zip[..(zip.Length / 2)]);
var pending = await client.DownloadAsync(stable!, paths, "fixture-token", (_, _) => { }, () => { }, CancellationToken.None);
Require(fixture.Resumed && !fixture.LeakedAuthorization, "断点续传或跨主机授权处理错误");
Require(await GitHubReleaseClient.CheckFileAsync(pending.Archive, zip.Length, hash, CancellationToken.None), "完整包校验失败");
Require(!File.Exists(partial), "已完成的部分文件没有提交为 ZIP");
Require(await client.FindAsync(target, false, "fixture-token", CancellationToken.None) is null, "允许重复安装同版本");

fixture.Deny = true;
try { await client.FindAsync(Version("0.1.0"), false, null, CancellationToken.None); throw new InvalidOperationException("未授权请求被接受"); }
catch (UpdateException error) when (error.Authorization) { }
fixture.Deny = false;
var bad = Path.Combine(paths.DownloadRoot, "invalid.zip");
using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create)) archive.CreateEntry("../escape.txt");
try { GitHubReleaseClient.ValidatePackage(bad, target); throw new InvalidOperationException("不安全 ZIP 被接受"); }
catch (UpdateException) { }
Require(!await GitHubReleaseClient.CheckFileAsync(pending.Archive, zip.Length, new string('0', 64), CancellationToken.None), "错误摘要被接受");
// 业务包与程序安装包使用独立标签和附件。验证同一私库下载器的续传以及离线重用。
string resourceTag = "resources-" + hash[..24].ToLowerInvariant();
Require(!ReleaseVersion.TryParse(resourceTag, out _), "资源标签被识别为应用版本");
var resourceArchive = Path.Combine(root, "resources.zip");
await File.WriteAllBytesAsync(resourceArchive + ".part", zip[..(zip.Length / 3)]);
await client.DownloadResourceAsync(resourceTag, "hoyotool-resources.zip", zip.Length, hash, resourceArchive,
    "fixture-token", (_, _) => { }, () => { }, CancellationToken.None);
Require(fixture.Resumed && !fixture.LeakedAuthorization && !File.Exists(resourceArchive + ".part") &&
    await GitHubReleaseClient.CheckFileAsync(resourceArchive, zip.Length, hash, CancellationToken.None), "独立资源包续传校验失败");
fixture.Deny = true;
await client.DownloadResourceAsync(resourceTag, "hoyotool-resources.zip", zip.Length, hash, resourceArchive,
    null, (_, _) => { }, () => { }, CancellationToken.None);
fixture.Deny = false;
try
{
    await client.DownloadResourceAsync(resourceTag, "hoyotool-resources.zip", zip.Length, new string('0', 64),
        Path.Combine(root, "bad-resource.zip"), "fixture-token", (_, _) => { }, () => { }, CancellationToken.None);
    throw new InvalidOperationException("资源附件摘要不符仍被接受");
}
catch (UpdateException) { }
Console.WriteLine("PASS: version channels, authenticated private assets, safe redirect, resume, SHA-256, archive validation.");
Console.WriteLine("PASS: standalone resources, resume, digest mismatch rejection, offline archive reuse.");

internal sealed class ReleaseFixture(byte[] zip, byte[] metadata, string hash, string manifestHash, string zipName, string manifestName) : HttpMessageHandler
{
    internal bool Resumed { get; private set; }
    internal bool LeakedAuthorization { get; private set; }
    internal bool Deny { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host == "api.github.com" && Deny) return Reply(HttpStatusCode.NotFound);
        if (uri.Host == "api.github.com") RequireAuthorization(request);
        if (uri.AbsolutePath.Contains("/releases/tags/resources-", StringComparison.Ordinal))
        {
            var release = new
            {
                tag_name = uri.Segments.Last(), draft = false,
                assets = new[] { new { id = 21, name = "hoyotool-resources.zip", size = zip.Length, state = "uploaded", digest = "sha256:" + hash } }
            };
            return Reply(HttpStatusCode.OK, JsonSerializer.SerializeToUtf8Bytes(release));
        }
        if (uri.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
        {
            object Release(string version, bool preview, bool draft, object[] assets) => new { tag_name = "v" + version, prerelease = preview, draft, body = "fixture notes", assets };
            object Asset(int id, string name, int size, string digest) => new { id, name, size, state = "uploaded", digest = "sha256:" + digest };
            var stableAssets = new[] { Asset(21, zipName, zip.Length, hash), Asset(22, manifestName, metadata.Length, manifestHash) };
            var list = new[] {
                Release("200.0.0", false, true, [Asset(9, "hoyotool-v200.0.0-win-x64.zip", zip.Length, hash)]),
                Release("100.0.0-beta.1", true, false, [Asset(10, "hoyotool-v100.0.0-beta.1-win-x64.zip", zip.Length, hash)]),
                Release("99.0.0", false, false, stableAssets), Release("98.9.0", false, false, [Asset(12, "hoyotool-v98.9.0-win-x64.zip", zip.Length, hash)]),
            };
            return Reply(HttpStatusCode.OK, JsonSerializer.SerializeToUtf8Bytes(list));
        }
        if (uri.AbsolutePath.EndsWith("/22", StringComparison.Ordinal)) return Reply(HttpStatusCode.OK, metadata);
        if (uri.AbsolutePath.EndsWith("/21", StringComparison.Ordinal))
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://release-assets.githubusercontent.com/fixture.zip");
            return Task.FromResult(response);
        }
        if (uri.IdnHost == "release-assets.githubusercontent.com")
        {
            LeakedAuthorization |= request.Headers.Authorization is not null;
            var offset = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
            Resumed = offset > 0;
            var response = new HttpResponseMessage(offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            { Content = new ByteArrayContent(zip[(int)offset..]) };
            if (offset > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, zip.Length - 1, zip.Length);
            return Task.FromResult(response);
        }
        throw new InvalidOperationException("Unexpected HTTP test request");
    }

    private static void RequireAuthorization(HttpRequestMessage request)
    {
        if (request.Headers.Authorization?.Parameter != "fixture-token") throw new InvalidOperationException("Missing fixture authentication");
    }

    private static Task<HttpResponseMessage> Reply(HttpStatusCode status, byte[]? body = null) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body ?? []) });
}
