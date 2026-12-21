using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using WinUI3Starter.Accounts;

namespace WinUI3Starter.Updates;

/// <summary>应用级更新状态机。控制并发、自动检查、下载、待安装包与退出重启的交接。</summary>
internal sealed class UpdateService : IDisposable
{
    private readonly UpdatePaths _paths = new(AppContext.BaseDirectory);
    private readonly UpdateCredentials _credentials;
    private readonly string _preferencesFile;
    private readonly GitHubReleaseClient _github = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _exclusive = new(1, 1);
    private CancellationTokenSource? _operation;
    private DateTimeOffset? _lastCheck;
    private bool _disposed;
    private UpdateRelease? _release;
    private PendingUpdate? _pending;
    private InstallationResult? _result;
    private Task _background = Task.CompletedTask;

    internal UpdatePreferences Preferences { get; private set; }
    internal UpdateSnapshot Snapshot { get; private set; } = new(UpdatePhase.Idle, "等待检查更新。");
    internal string CurrentVersion => ReleaseVersion.Current.ToString();
    internal bool CanInstall => _paths.CanInstall;
    internal bool HasToken => _credentials.HasToken;
    internal PendingUpdate? Pending => _pending;
    internal InstallationResult? Result => _result;
    internal bool CanRollback => _paths.CanInstall && _result?.Backup is { } backup && _paths.IsBackup(backup) &&
        UpdatePaths.Read<InstallationMarker>(Path.Combine(backup, UpdatePaths.MarkerName)) is { } marker && marker.Version != CurrentVersion;
    internal event Action? Changed;
    internal event Action? InstallRequested;

    internal UpdateService()
    {
        var data = Path.Combine(HoyolabAccounts.DataDirectory, "updates");
        _preferencesFile = Path.Combine(data, "preferences.json");
        _credentials = new(data);
        Preferences = UpdatePaths.Read<UpdatePreferences>(_preferencesFile) ?? new();
        if (_paths.CanInstall) _result = UpdatePaths.Read<InstallationResult>(_paths.ResultFile);
    }

    internal void Start() => _background = StartAsync();

    private async Task StartAsync()
    {
        // 等主窗口完成首帧，避免更新检查和登录恢复争抢启动时间。
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), _lifetime.Token);
            if (_paths.CanInstall)
            {
                _result = UpdatePaths.Read<InstallationResult>(_paths.ResultFile);
                _pending = ReadPending();
            }
            if (_pending is not null)
            {
                Publish(UpdatePhase.Ready, $"新版本 v{_pending.Version} 已准备好。");
                // 新进程用于健康确认时不再触发安装，防止更新循环。
                if (Preferences.InstallOnNextLaunch && Environment.GetEnvironmentVariable("HOYOTOOL_UPDATE_HEALTH") is null &&
                    !WasFailed(_pending.Version))
                {
                    await InstallAsync();
                    if (Snapshot.Phase == UpdatePhase.Installing) return;
                }
            }
            else if (_result is { Status: "success", Version: var installed } && installed == CurrentVersion)
                Publish(UpdatePhase.Current, $"已成功更新至 v{CurrentVersion}。");
            else if (_result is { Status: "failed" or "rolledBack" })
                Publish(UpdatePhase.Error, _result.Message ?? "上次更新未完成，旧版本可继续使用。");

            if (Preferences.AutoCheck && _pending is null) await CheckAsync(automatic: true);
            while (!_lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromHours(6), _lifetime.Token);
                if (Preferences.AutoCheck && Snapshot.Phase != UpdatePhase.Installing) await CheckAsync(automatic: true);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    internal void SetPreferences(UpdatePreferences preferences)
    {
        try
        {
            UpdatePaths.Write(_preferencesFile, preferences);
            Preferences = preferences;
            if (!preferences.IncludePrerelease && _pending is { Prerelease: true })
            {
                _pending = null;
                File.Delete(_paths.PendingFile);
                if (Snapshot.Phase == UpdatePhase.Ready) Publish(UpdatePhase.Idle, "已切换正式版更新频道。");
            }
            if (!preferences.IncludePrerelease && _release is { Prerelease: true })
            {
                _release = null;
                if (Snapshot.Phase == UpdatePhase.Available) Publish(UpdatePhase.Idle, "已切换正式版更新频道。");
            }
            Changed?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Publish(UpdatePhase.Error, "暂时无法保存更新偏好，请重试。"); }
    }

    internal bool SaveToken(string token)
    {
        try { _credentials.Save(token); Changed?.Invoke(); return true; }
        catch (UpdateException error) { Publish(UpdatePhase.Authorization, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { Publish(UpdatePhase.Authorization, "无法加密保存 GitHub 令牌，请重试。"); }
        return false;
    }

    internal void ClearToken()
    {
        try { _credentials.Clear(); Changed?.Invoke(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Publish(UpdatePhase.Authorization, "无法清除已保存的令牌。"); }
    }

    internal Task CheckAsync(bool automatic = false) => RunAsync(async ct =>
    {
        Publish(UpdatePhase.Checking, "正在检查 GitHub Releases…");
        var preferences = Preferences;
        var credential = await _credentials.ReadAsync(preferences.UseGitCredential, ct);
        var found = await _github.FindAsync(ReleaseVersion.Current, preferences.IncludePrerelease, credential, ct);
        _lastCheck = DateTimeOffset.Now;
        _release = !Preferences.IncludePrerelease && found is { Prerelease: true } ? null : found;
        if (_pending is { } pending && (_release is null ||
            ReleaseVersion.TryParse(pending.Version, out var pendingVersion) && pendingVersion.CompareTo(_release.Version) >= 0))
        {
            Publish(UpdatePhase.Ready, $"v{pending.Version} 已验证，可安装。");
            return;
        }
        if (_release is null)
        {
            Publish(UpdatePhase.Current, "当前没有可用的新发布版本。");
            return;
        }
        Publish(UpdatePhase.Available, $"发现新版本 v{_release.Version}。" + (CanInstall ? "" : "当前为开发构建，仅支持版本检测。"));
        if (Preferences.AutoDownload && CanInstall && (!automatic || !WasFailed(_release.Version.ToString())))
            await DownloadCoreAsync(_release, credential, ct);
    });

    internal Task DownloadAsync() => RunAsync(async ct =>
    {
        if (_release is not { } release) return;
        if (!Preferences.IncludePrerelease && release.Prerelease) throw new UpdateException("当前频道仅接收正式版。");
        var credential = await _credentials.ReadAsync(Preferences.UseGitCredential, ct);
        await DownloadCoreAsync(release, credential, ct);
    });

    private async Task DownloadCoreAsync(UpdateRelease release, string? credential, CancellationToken ct)
    {
        _paths.Prepare();
        Publish(UpdatePhase.Downloading, $"正在下载 v{release.Version}…", 0, release.Package.Size);
        var pending = await _github.DownloadAsync(release, _paths, credential,
            (received, total) => Publish(UpdatePhase.Downloading, $"正在下载 v{release.Version}…", received, total),
            () => Publish(UpdatePhase.Verifying, "正在校验下载包的 SHA-256 与版本清单…"), ct);
        ct.ThrowIfCancellationRequested();
        // 下载期间如果用户切换频道，已验证的附件仍留在缓存，但不再成为自动安装候选。
        if (!Preferences.IncludePrerelease && pending.Prerelease)
        { Publish(UpdatePhase.Idle, "预发布版已下载，当前频道仅接收正式版。"); return; }
        UpdatePaths.Write(_paths.PendingFile, pending);
        _pending = pending;
        Publish(UpdatePhase.Ready, $"v{pending.Version} 下载和校验完成，可安装。" );
    }

    internal Task InstallAsync() => RunAsync(async ct =>
    {
        var pending = _pending ?? ReadPending();
        if (pending is null) throw new UpdateException("没有可安装的已验证更新包，请先下载。" );
        _paths.Prepare();
        Publish(UpdatePhase.Verifying, "正在确认待安装包…" );
        if (!await GitHubReleaseClient.CheckFileAsync(pending.Archive, pending.Size, pending.Sha256, ct))
        {
            _pending = null;
            File.Delete(_paths.PendingFile);
            throw new UpdateException("待安装的文件已损坏或发生变化，请重新下载。" );
        }
        ct.ThrowIfCancellationRequested();
        LaunchInstaller(pending.Version, pending.Archive, pending.Sha256, null);
        Publish(UpdatePhase.Installing, "正在交接给独立安装器，即将重新启动…" );
        InstallRequested?.Invoke();
    });

    internal Task RollbackAsync() => RunAsync(ct =>
    {
        if (!CanRollback || _result?.Backup is not { } backup ||
            UpdatePaths.Read<InstallationMarker>(Path.Combine(backup, UpdatePaths.MarkerName)) is not { } marker)
            throw new UpdateException("找不到可恢复的上一版本。" );
        _paths.Prepare();
        ct.ThrowIfCancellationRequested();
        LaunchInstaller(marker.Version, null, null, backup);
        Publish(UpdatePhase.Installing, "正在恢复上一版本并重新启动…" );
        InstallRequested?.Invoke();
        return Task.CompletedTask;
    });

    private PendingUpdate? ReadPending()
    {
        if (!_paths.CanInstall || UpdatePaths.Read<PendingUpdate>(_paths.PendingFile) is not { } pending || pending.Size <= 0 ||
            !ReleaseVersion.TryParse(pending.Version, out var version) || version.CompareTo(ReleaseVersion.Current) <= 0 ||
            (!Preferences.IncludePrerelease && (pending.Prerelease || version.IsPrerelease)) || GitHubReleaseClient.Digest(pending.Sha256) is null ||
            !_paths.IsArchive(pending.Archive) || !File.Exists(pending.Archive) || new FileInfo(pending.Archive).Length != pending.Size) return null;
        return pending;
    }

    private bool WasFailed(string version) => _result is { Status: "failed", Version: var failed } && failed == version ||
        _result is { Status: "rolledBack", PreviousVersion: var restored } && restored == version;

    private void LaunchInstaller(string version, string? archive, string? sha256, string? backup)
    {
        // 安装器在应用目录之外运行，应用彻底退出后才能交换完整目录。命令行中没有任何凭证。
        var script = Path.Combine(_paths.InstallRoot, "Updates", "install-update.ps1");
        if (!File.Exists(script)) throw new UpdateException("当前发布包缺少独立更新安装器。");
        var helper = Path.Combine(_paths.WorkRoot, "installer-" + Guid.NewGuid().ToString("N") + ".ps1");
        // Windows PowerShell 5.1 需要 BOM 才能明确识别含中文文案的 UTF-8 脚本。
        File.WriteAllText(helper, File.ReadAllText(script), new System.Text.UTF8Encoding(true));
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell)
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _paths.WorkRoot };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Sta", "-File", helper,
            "-InstallRoot", _paths.InstallRoot, "-WorkRoot", _paths.WorkRoot, "-OwnerPid", Environment.ProcessId.ToString(), "-ExpectedVersion", version })
            start.ArgumentList.Add(arg);
        if (archive is not null && sha256 is not null)
        { start.ArgumentList.Add("-Archive"); start.ArgumentList.Add(archive); start.ArgumentList.Add("-Sha256"); start.ArgumentList.Add(sha256); }
        if (backup is not null) { start.ArgumentList.Add("-RollbackBackup"); start.ArgumentList.Add(backup); }
        using var process = Process.Start(start) ?? throw new UpdateException("无法启动独立更新安装器。" );
    }

    /// <summary>仅认可安装器生成的随机握手文件。主窗口成功呈现之后写入，安装器才会提交更新。</summary>
    internal void AcknowledgeHealthy()
    {
        var nonce = Environment.GetEnvironmentVariable("HOYOTOOL_UPDATE_HEALTH");
        if (!_paths.CanInstall || !Guid.TryParseExact(nonce, "N", out _)) return;
        try
        {
            if (!UpdatePaths.NoReparsePoints(_paths.WorkRoot)) return;
            UpdatePaths.Write(Path.Combine(_paths.WorkRoot, $"health-{nonce}.json"), new { version = CurrentVersion, pid = Environment.ProcessId });
            Environment.SetEnvironmentVariable("HOYOTOOL_UPDATE_HEALTH", null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal void Cancel()
    {
        if (Snapshot.Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Verifying) _operation?.Cancel();
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_disposed || !await _exclusive.WaitAsync(0)) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = request;
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        { if (!_lifetime.IsCancellationRequested) Publish(_pending is not null ? UpdatePhase.Ready : _release is not null ? UpdatePhase.Available : UpdatePhase.Idle, "已取消操作，已下载部分会在下次继续使用。"); }
        catch (UpdateException error) { Publish(error.Authorization ? UpdatePhase.Authorization : UpdatePhase.Error, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or HttpRequestException or
            System.ComponentModel.Win32Exception or OperationCanceledException or System.Security.Cryptography.CryptographicException)
        { Publish(UpdatePhase.Error, "更新操作未完成，请检查网络、磁盘空间和安装目录权限后重试。"); }
        finally { _operation = null; _exclusive.Release(); Changed?.Invoke(); }
    }

    private void Publish(UpdatePhase phase, string message, long received = 0, long total = 0)
    {
        Snapshot = new(phase, message, _release, received, total, _lastCheck);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _github.Dispose();
        // 请求正在取消时仍可能访问锁和令牌，进程退出后由运行时回收。
    }
}
