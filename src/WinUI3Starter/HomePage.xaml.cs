using System.IO;
using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage;
using Windows.System;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

/// <summary>渲染同一个 HoYoLAB 数据快照的两种首页布局。</summary>
public sealed partial class HomePage : Page
{
    private readonly CancellationTokenSource _lifetime = new();
    private PassportBindingView? _binding;
    private HomeOverview? _overview;
    private HomeProfileView? _profile;
    private HomeGameView[]? _games;
    private bool _fused;
    private Task<string?> _reportWork = Task.FromResult<string?>(null);
    private Task<string?> _overviewWork = Task.FromResult<string?>(null);

    public HomePage()
    {
        InitializeComponent();
        Loaded += HomeLoaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var shell = (DashboardShell)e.Parameter;
        SetLayout(shell.FusedLayout);
        if (_binding is not null) return;
        _binding = shell.Binding;
        UpdateOverview(loading: true);
    }

    private void HomeLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= HomeLoaded;
        // Frame 缓存首页。回到首页不再执行本入口，也不会重复读取游戏数据或头像。
        _reportWork = PrepareReportAsync(open: false);
        _ = RefreshAsync();
    }

    internal void SetLayout(bool fused)
    {
        if (_fused == fused) return;
        _fused = fused;
        PresentLayout();
    }

    private void UpdateOverview(bool loading)
    {
        if (_binding is not { } binding) return;
        _profile = new HomeProfileView(binding, _overview?.Profile ?? binding.Profile);
        _games = Enum.GetValues<Game>().Select(game => new HomeGameView(game,
            _overview?.Games.FirstOrDefault(item => item.Game == game),
            binding.Roles.Any(role => role.Game == game), loading)).ToArray();
        PresentLayout();
    }

    private void PresentLayout()
    {
        // 两种版式共享视图模型和已解码的头像。释放隐藏版式的绑定，避免重复创建卡片控件。
        SeparatedLayout.Visibility = _fused ? Visibility.Collapsed : Visibility.Visible;
        FusedLayout.Visibility = _fused ? Visibility.Visible : Visibility.Collapsed;
        SeparateProfile.Content = _fused ? null : _profile;
        FusedProfile.Content = _fused ? _profile : null;
        SeparateStatus.ItemsSource = SeparateShowcase.ItemsSource = _fused ? null : _games;
        FusedGames.ItemsSource = _fused ? _games : null;
    }

    internal Task<string?> RefreshAsync()
    {
        if (_binding is { } binding && _overviewWork.IsCompleted && !_lifetime.IsCancellationRequested)
            _overviewWork = ReadOverviewAsync(binding);
        return _overviewWork;
    }

    private async Task<string?> ReadOverviewAsync(PassportBindingView binding)
    {
        try
        {
            var overview = await ((App)Application.Current).Accounts.ReadOverviewAsync(binding.AccountNo, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return null;
            // 资料查询暂时失败时，可沿用本次会话里已核验的同账号昵称和头像。
            // 游戏状态始终来自新响应，缺项明确显示为暂无状态。
            if (string.IsNullOrWhiteSpace(overview.Profile.Nickname) &&
                _overview?.Profile is { Nickname.Length: > 0 } previous &&
                previous.HoyolabId == overview.Profile.HoyolabId)
                overview = overview with { Profile = previous };
            _overview = overview;
            UpdateOverview(loading: false);
            return overview.Games.Any(game => game.Role is not null &&
                (game.Stamina is null || game.Signed is null || game.Companion is null || game.Showcase is null))
                ? "已刷新可用数据，部分接口暂未返回。" : null;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is HoyolabException or IOException or UnauthorizedAccessException)
        {
            if (!_lifetime.IsCancellationRequested) UpdateOverview(loading: false);
            return "暂时无法读取首页数据，请稍后重试。";
        }
    }

    internal Task<string?> OpenLoginReportAsync()
    {
        if (!_lifetime.IsCancellationRequested)
            _reportWork = OpenReportAfterAsync(_reportWork);
        return _reportWork;
    }

    private async Task<string?> OpenReportAfterAsync(Task<string?> previous)
    {
        await previous;
        return _lifetime.IsCancellationRequested ? null : await PrepareReportAsync(open: true);
    }

    private async Task<string?> PrepareReportAsync(bool open)
    {
        if (_binding is not { } binding) return null;
        try
        {
            await HoyolabAccounts.WriteLoginReportAsync(
                binding with { Profile = _overview?.Profile ?? binding.Profile }, _lifetime.Token);
            if (open)
            {
                var file = await StorageFile.GetFileFromPathAsync(HoyolabAccounts.LoginReportPath);
                if (!_lifetime.IsCancellationRequested && !await Launcher.LaunchFileAsync(file))
                    return "已生成登录结果，可在应用数据目录中打开 hoyolab-login.json。";
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "账号已保存，暂时无法打开或写入登录结果。";
        }
        return null;
    }

    internal async Task StopAsync()
    {
        _lifetime.Cancel();
        await Task.WhenAll(_reportWork, _overviewWork);
        _lifetime.Dispose();
    }
}
