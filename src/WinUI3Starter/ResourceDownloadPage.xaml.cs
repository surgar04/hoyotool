using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinUI3Starter.Accounts;
using WinUI3Starter.Updates;

namespace WinUI3Starter;

/// <summary>登录前的资源准备页。下载可暂停续传，离线包与联网包采用同样的完整性校验。</summary>
public sealed partial class ResourceDownloadPage : Page
{
    private CancellationTokenSource? _operation;
    private Task _work = Task.CompletedTask;
    private bool _completed;
    private long _lastUpdate;
    private long _baseBytes;
    private long _started;
    private UpdateService Updates => ((App)Application.Current).Updates;
    internal event Action? ResourcesReady;

    public ResourceDownloadPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        Motion.Reveal(DownloadCard, 0, 16);
        Start();
    }

    private void Start(string? localArchive = null)
    {
        if (_completed || !_work.IsCompleted || _operation is not null) return;
        _operation = new CancellationTokenSource();
        _work = PrepareAsync(localArchive, _operation);
    }

    private async Task PrepareAsync(string? localArchive, CancellationTokenSource operation)
    {
        var ct = operation.Token;
        SetBusy(true);
        AuthPanel.Visibility = Visibility.Collapsed;
        Stage.Text = "检查本地资源…";
        DownloadProgress.IsIndeterminate = true;
        Percentage.Text = "";
        Speed.Text = "";
        string? cachedArchive = null;
        try
        {
            var pack = ResourcePackStore.Descriptor;
            ResourceDetails.Text = $"{pack.Files.Length:N0} 个文件 · {ResourceLibrary.FormatSize(pack.Size)} 下载包";
            if (!await ResourcePackStore.CheckReadyAsync(ct))
            {
                string archive = localArchive ?? ResourcePackStore.Archive;
                if (localArchive is null)
                {
                    cachedArchive = archive;
                    Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                    bool cached = File.Exists(archive) && await GitHubReleaseClient.CheckFileAsync(archive, pack.Size, pack.Sha256, ct);
                    if (!cached)
                    {
                        Stage.Text = "连接 GitHub，准备下载";
                        var credentials = new UpdateCredentials(Path.Combine(HoyolabAccounts.DataDirectory, "updates"));
                        var credential = await credentials.ReadAsync(Updates.Preferences.UseGitCredential, ct);
                        using var client = new GitHubReleaseClient();
                        _lastUpdate = 0;
                        _started = Stopwatch.GetTimestamp();
                        _baseBytes = -1;
                        await client.DownloadResourceAsync(pack.Tag, pack.Asset, pack.Size, pack.Sha256, archive, credential,
                            (done, total) => ShowTransfer(operation, done, total),
                            () => Dispatch(operation, () => { Stage.Text = "校验下载包"; DownloadProgress.IsIndeterminate = true; Speed.Text = ""; }), ct);
                    }
                }
                Stage.Text = "校验并安装资源";
                DownloadProgress.IsIndeterminate = false;
                DownloadProgress.Value = 0;
                Speed.Text = "";
                _lastUpdate = 0;
                await ResourcePackStore.InstallAsync(archive, (done, total) =>
                {
                    if (done != total && !ShouldUpdate()) return;
                    Dispatch(operation, () =>
                    {
                        DownloadProgress.Value = done * 100.0 / total;
                        Percentage.Text = $"{DownloadProgress.Value:F0}%";
                        Transfer.Text = $"已校验并安装 {done:N0} / {total:N0} 个文件";
                    });
                }, ct);
            }
            ct.ThrowIfCancellationRequested();
            _completed = true;
            PauseButton.IsEnabled = false;
            Stage.Text = "资源准备完成";
            Percentage.Text = "100%";
            DownloadProgress.IsIndeterminate = false;
            DownloadProgress.Value = 100;
            Transfer.Text = "即将进入登录界面";
            await Task.Delay(Motion.Enabled ? 250 : 0, ct);
            ResourcesReady?.Invoke();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _completed = false;
            Stage.Text = "已暂停";
            Message.Text = "点击重新下载即可继续。已下载的部分会保留。";
        }
        catch (UpdateException error)
        {
            Stage.Text = error.Authorization ? "需要 GitHub 授权" : "资源下载暂未完成";
            Message.Text = error.Message;
            AuthPanel.Visibility = error.Authorization ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or System.Text.Json.JsonException)
        {
            Stage.Text = "资源准备暂未完成";
            Message.Text = error is HttpRequestException ? "无法连接 GitHub，请检查网络后重试。" : "资源读取、校验或写入失败，请重试或导入匹配版本的资源包。";
            // 缓存归档若校验失败，下次重试由下载器重新校验并恢复。
            if (cachedArchive is not null && File.Exists(cachedArchive))
            {
                try
                {
                    var pack = ResourcePackStore.Descriptor;
                    if (!await GitHubReleaseClient.CheckFileAsync(cachedArchive, pack.Size, pack.Sha256, CancellationToken.None))
                        File.Delete(cachedArchive);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            _operation = null;
            operation.Dispose();
            if (!_completed) { SetBusy(false); DownloadProgress.IsIndeterminate = false; Speed.Text = ""; }
        }
    }

    private bool ShouldUpdate()
    {
        long now = Stopwatch.GetTimestamp();
        long previous = Interlocked.Read(ref _lastUpdate);
        if (previous != 0 && Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds < 120) return false;
        return Interlocked.CompareExchange(ref _lastUpdate, now, previous) == previous;
    }

    private void ShowTransfer(CancellationTokenSource operation, long done, long total)
    {
        if (Interlocked.Read(ref _baseBytes) < 0) Interlocked.CompareExchange(ref _baseBytes, done, -1);
        if (done != total && !ShouldUpdate()) return;
        double elapsed = Math.Max(0.2, Stopwatch.GetElapsedTime(_started).TotalSeconds);
        long rate = Math.Max(0, (long)((done - Interlocked.Read(ref _baseBytes)) / elapsed));
        Dispatch(operation, () =>
        {
            Stage.Text = "正在下载资源";
            DownloadProgress.IsIndeterminate = false;
            DownloadProgress.Value = done * 100.0 / total;
            Percentage.Text = $"{DownloadProgress.Value:F1}%";
            Transfer.Text = $"{ResourceLibrary.FormatSize(done)} / {ResourceLibrary.FormatSize(total)}";
            Speed.Text = $"{ResourceLibrary.FormatSize(rate)}/s";
        });
    }

    private void Dispatch(CancellationTokenSource operation, Action render)
    {
        void Apply() { if (ReferenceEquals(_operation, operation) && !operation.IsCancellationRequested) render(); }
        if (DispatcherQueue.HasThreadAccess) Apply();
        else DispatcherQueue.TryEnqueue(Apply);
    }

    private void SetBusy(bool busy)
    {
        RetryButton.IsEnabled = ImportButton.IsEnabled = !busy;
        PauseButton.IsEnabled = busy;
    }

    private void Retry(object sender, RoutedEventArgs args) => Start();
    private void Pause(object sender, RoutedEventArgs args) => _operation?.Cancel();

    private void SaveToken(object sender, RoutedEventArgs args)
    {
        if (!Updates.SaveToken(Token.Password)) { Message.Text = Updates.Snapshot.Message; return; }
        Token.Password = "";
        Start();
    }

    private void UseGit(object sender, RoutedEventArgs args)
    {
        Updates.ClearToken();
        Updates.SetPreferences(Updates.Preferences with { UseGitCredential = true });
        Start();
    }

    private async void Import(object sender, RoutedEventArgs args)
    {
        if (_operation is not null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, ((App)Application.Current).MainWindowHandle);
        try
        {
            if (await picker.PickSingleFileAsync() is { } file) Start(file.Path);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Message.Text = "无法打开文件选择器。"; }
    }

    internal async Task StopAsync()
    {
        _operation?.Cancel();
        await _work;
    }
}
