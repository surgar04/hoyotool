using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinUI3Starter.Updates;

/// <summary>设置页的更新入口。独立服务持有下载任务，离开页面不会中断正在进行的更新。</summary>
public sealed partial class UpdateSettingsCard : UserControl
{
    private readonly UpdateService _service = ((App)Application.Current).Updates;
    private bool _rendering = true;

    public UpdateSettingsCard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _service.Changed += Refresh;
        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _rendering = true;
        _service.Changed -= Refresh;
        TokenBox.Password = "";
    }

    private void Refresh()
    {
        if (DispatcherQueue.HasThreadAccess) Render();
        else DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        if (!IsLoaded) return;
        _rendering = true;
        try
        {
            var state = _service.Snapshot;
            var preferences = _service.Preferences;
            var busy = state.Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Installing;
            var latest = _service.Pending?.Version ?? state.Release?.Version.ToString();
            CurrentVersion.Text = "v" + _service.CurrentVersion;
            BuildKind.Text = _service.CanInstall ? "Windows x64" : "开发构建";
            Status.Text = state.Message;
            Latest.Text = latest is null ? "" : "可用版本  v" + latest;
            Latest.Visibility = Visible(latest is not null);
            LastCheck.Text = state.LastChecked is { } checkedAt ? $"上次检查 {checkedAt:yyyy/MM/dd HH:mm:ss}" : "尚未完成版本检查";
            Progress.Visibility = Visible(busy);
            Progress.IsIndeterminate = state.Phase != UpdatePhase.Downloading || state.Total <= 0;
            Progress.Value = state.Total > 0 ? Math.Clamp(100d * state.Downloaded / state.Total, 0, 100) : 0;
            ProgressLabel.Visibility = Visible(state.Phase == UpdatePhase.Downloading && state.Total > 0);
            ProgressLabel.Text = $"{Size(state.Downloaded)} / {Size(state.Total)}  ·  {Progress.Value:F1}%";
            CheckButton.IsEnabled = !busy;
            DownloadButton.IsEnabled = !busy && _service.CanInstall && state.Release is not null &&
                _service.Pending?.Version != state.Release.Version.ToString();
            InstallButton.Visibility = Visible(_service.Pending is not null);
            InstallButton.IsEnabled = !busy;
            CancelButton.Visibility = Visible(state.Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Verifying);
            RollbackButton.Visibility = Visible(_service.CanRollback);
            RollbackButton.IsEnabled = !busy;
            Notes.Text = _service.Pending?.Notes ?? state.Release?.Notes ?? "";
            ReleaseNotes.Visibility = Visible(Notes.Text.Length > 0);
            InstallResult.Text = _service.Result?.Message ?? "";
            InstallResult.Visibility = Visible(InstallResult.Text.Length > 0);
            AutoCheck.IsOn = preferences.AutoCheck;
            AutoDownload.IsOn = preferences.AutoDownload;
            AutoInstall.IsOn = preferences.InstallOnNextLaunch;
            Channel.SelectedIndex = preferences.IncludePrerelease ? 1 : 0;
            UseGitCredential.IsOn = preferences.UseGitCredential;
            CredentialStatus.Text = _service.HasToken ? "已保存加密的访问令牌。" : preferences.UseGitCredential ? "将尝试读取本机已有 GitHub 登录。" : "此项目为私有仓库，需要授权后读取发布版本。";
            ClearTokenButton.IsEnabled = _service.HasToken;
        }
        finally { _rendering = false; }
    }

    private static string Size(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):F2} GB" : $"{bytes / (1024d * 1024):F1} MB";
    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private async void CheckClicked(object sender, RoutedEventArgs args) => await _service.CheckAsync();
    private async void DownloadClicked(object sender, RoutedEventArgs args) => await _service.DownloadAsync();
    private async void InstallClicked(object sender, RoutedEventArgs args) => await _service.InstallAsync();
    private void CancelClicked(object sender, RoutedEventArgs args) => _service.Cancel();

    private async void RollbackClicked(object sender, RoutedEventArgs args)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "恢复上一版本", Content = "应用将恢复备份中的上一版本并重新启动。",
            PrimaryButtonText = "恢复并重启", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await _service.RollbackAsync();
    }

    private void PreferencesChanged(object sender, RoutedEventArgs args) => SavePreferences();
    private void ChannelChanged(object sender, SelectionChangedEventArgs args) => SavePreferences();
    private void SavePreferences()
    {
        if (_rendering || !IsLoaded) return;
        _service.SetPreferences(new(AutoCheck.IsOn, AutoDownload.IsOn, AutoInstall.IsOn, Channel.SelectedIndex == 1, UseGitCredential.IsOn));
    }

    private async void SaveTokenClicked(object sender, RoutedEventArgs args)
    {
        var token = TokenBox.Password;
        TokenBox.Password = "";
        if (_service.SaveToken(token)) await _service.CheckAsync();
    }
    private void ClearTokenClicked(object sender, RoutedEventArgs args) { TokenBox.Password = ""; _service.ClearToken(); }
}
