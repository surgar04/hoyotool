using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinUI3Starter.Updates;

/// <summary>按 SemVer 2.0 比较正式版及预发布版。构建元数据不参与版本优先级。</summary>
internal sealed record ReleaseVersion(int Major, int Minor, int Patch, string[] Prerelease) : IComparable<ReleaseVersion>
{
    private static readonly Regex Pattern = new(@"^[vV]?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$", RegexOptions.CultureInvariant);
    internal bool IsPrerelease => Prerelease.Length > 0;
    internal static ReleaseVersion Current { get; } = ParseCurrent();

    internal static bool TryParse(string? input, out ReleaseVersion version)
    {
        version = null!;
        if (input is null || input.Length > 128) return false;
        var match = Pattern.Match(input.Trim());
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)) return false;
        var prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        if (prerelease.Any(item => item.Length > 1 && item[0] == '0' && item.All(char.IsAsciiDigit))) return false;
        version = new(major, minor, patch, prerelease);
        return true;
    }

    private static ReleaseVersion ParseCurrent()
    {
        var assembly = typeof(ReleaseVersion).Assembly;
        return TryParse(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, out var version)
            ? version : new(assembly.GetName().Version?.Major ?? 0, assembly.GetName().Version?.Minor ?? 0,
                Math.Max(0, assembly.GetName().Version?.Build ?? 0), []);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0) return core;
        if (!IsPrerelease || !other.IsPrerelease) return other.IsPrerelease.CompareTo(IsPrerelease);
        for (var index = 0; index < Math.Min(Prerelease.Length, other.Prerelease.Length); index++)
        {
            var left = Prerelease[index]; var right = other.Prerelease[index];
            var leftNumeric = left.All(char.IsAsciiDigit); var rightNumeric = right.All(char.IsAsciiDigit);
            var comparison = leftNumeric && rightNumeric ? left.Length.CompareTo(right.Length) :
                leftNumeric != rightNumeric ? (leftNumeric ? -1 : 1) : 0;
            if (comparison == 0) comparison = string.CompareOrdinal(left, right);
            if (comparison != 0) return comparison;
        }
        return Prerelease.Length.CompareTo(other.Prerelease.Length);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPrerelease ? "-" + string.Join('.', Prerelease) : "");
}

internal sealed record UpdatePreferences(bool AutoCheck = true, bool AutoDownload = true,
    bool InstallOnNextLaunch = true, bool IncludePrerelease = false, bool UseGitCredential = false);
internal sealed record ReleaseAsset(long Id, string Name, long Size, string? Digest);
internal sealed record UpdateRelease(ReleaseVersion Version, string Tag, string Notes, DateTimeOffset? PublishedAt,
    ReleaseAsset Package, ReleaseAsset? Manifest, bool Prerelease);
internal sealed record UpdateManifest(int SchemaVersion, string Product, string Version, string Runtime,
    string Asset, long Size, string Sha256);
internal sealed record InstallationMarker(int SchemaVersion, string Product, string Version, string Runtime, string EntryPoint);
internal sealed record PendingUpdate(string Version, string Tag, string Archive, long Size, string Sha256,
    string Notes, bool Prerelease = false);
internal sealed record InstallationResult(string Status, string? Version, string? PreviousVersion, string? Backup, string? Message);

internal enum UpdatePhase { Idle, Checking, Current, Available, Downloading, Verifying, Ready, Installing, Error, Authorization }
internal sealed record UpdateSnapshot(UpdatePhase Phase, string Message, UpdateRelease? Release = null,
    long Downloaded = 0, long Total = 0, DateTimeOffset? LastChecked = null);

internal sealed class UpdateException(string message, bool authorization = false, bool retryable = false) : Exception(message)
{
    internal bool Authorization { get; } = authorization;
    internal bool Retryable { get; } = retryable;
}

/// <summary>发布目录与更新工作区在同一个卷上，目录替换可回滚。开发构建没有安装标记，禁止原地替换。</summary>
internal sealed class UpdatePaths
{
    internal const string MarkerName = ".hoyotool-install.json";
    internal const string EntryPoint = "WinUI3Starter.exe";
    internal const string Product = "HoYoTool";
    internal const string Runtime = "win-x64";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal string InstallRoot { get; }
    internal string WorkRoot { get; }
    internal string PendingFile => Path.Combine(WorkRoot, "pending.json");
    internal string ResultFile => Path.Combine(WorkRoot, "result.json");
    internal string DownloadRoot => Path.Combine(WorkRoot, "downloads");
    internal bool CanInstall { get; }

    internal UpdatePaths(string root)
    {
        InstallRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parent = Path.GetDirectoryName(InstallRoot);
        WorkRoot = parent is null ? "" : Path.Combine(parent, "." + Path.GetFileName(InstallRoot) + ".hoyotool-update");
        var marker = Read<InstallationMarker>(Path.Combine(InstallRoot, MarkerName));
        CanInstall = parent is not null && ValidMarker(marker) && ReleaseVersion.TryParse(marker!.Version, out var version) &&
            version.CompareTo(ReleaseVersion.Current) == 0 && File.Exists(Path.Combine(InstallRoot, EntryPoint)) &&
            NoReparsePoints(InstallRoot);
    }

    internal static bool ValidMarker(InstallationMarker? marker) => marker is { SchemaVersion: 1, Product: Product, Runtime: Runtime, EntryPoint: EntryPoint } &&
        ReleaseVersion.TryParse(marker.Version, out _);

    internal void Prepare()
    {
        if (!CanInstall) throw new UpdateException("当前是开发构建或安装目录不完整，请使用正式发布包。" );
        if (!NoReparsePoints(InstallRoot) || !NoReparsePoints(WorkRoot)) throw new UpdateException("安装目录或更新目录包含重解析点，无法安全更新。");
        Directory.CreateDirectory(WorkRoot);
        Directory.CreateDirectory(DownloadRoot);
        if (!NoReparsePoints(DownloadRoot)) throw new UpdateException("更新缓存目录无效。");
    }

    internal bool IsArchive(string path) => IsDirectChild(DownloadRoot, path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && NoReparsePoints(path);
    internal bool IsBackup(string path) => IsDirectChild(WorkRoot, path) && Path.GetFileName(path).StartsWith("backup-", StringComparison.Ordinal) &&
        NoReparsePoints(path) && ValidMarker(Read<InstallationMarker>(Path.Combine(path, MarkerName)));

    internal static bool IsDirectChild(string parent, string path)
    {
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try { return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    internal static bool NoReparsePoints(string path)
    {
        try
        {
            for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static T? Read<T>(string path) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
