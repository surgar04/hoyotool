using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WinUI3Starter.Wallpapers;

namespace WinUI3Starter;

/// <summary>布局、壁纸和账号操作的设置页。首页数据和播放器仍由登录后的外壳持有。</summary>
public sealed partial class SettingsPage : Page
{
    private DashboardShell? _shell;
    private WallpaperPicker? _picker;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += LoadSettings;
    }

    private void ArrangeSettings(object sender, SizeChangedEventArgs args)
    {
        // 以设置页实际内容宽度为准，只在跨过断点时重排。窄窗口按阅读顺序纵向堆叠。
        bool wide = args.NewSize.Width >= 680;
        if (wide == (Grid.GetColumn(WallpaperCard) == 1)) return;
        Grid.SetColumnSpan(LeftColumn, wide ? 1 : 2);
        Grid.SetRow(WallpaperCard, wide ? 0 : 1);
        Grid.SetColumn(WallpaperCard, wide ? 1 : 0);
        Grid.SetColumnSpan(WallpaperCard, wide ? 1 : 2);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _shell = (DashboardShell)e.Parameter;
        _shell.WallpaperStatusChanged += ShowWallpaperStatus;
        ShowWallpaperStatus(_shell.WallpaperStatus);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_shell is { } shell)
            shell.WallpaperStatusChanged -= ShowWallpaperStatus;
        // 目录扫描可能仍在进行。离开后只让外壳缓存列表，避免更新已经离开的控件。
        _shell = null;
        base.OnNavigatedFrom(e);
    }

    private async void LoadSettings(object sender, RoutedEventArgs args)
    {
        Loaded -= LoadSettings;
        if (_shell is not { } shell) return;
        await shell.Ready;
        if (!ReferenceEquals(_shell, shell)) return;
        LayoutFusion.IsOn = shell.FusedLayout;
        LayoutFusion.IsEnabled = true;

        try
        {
            var picker = await shell.CreateWallpaperPickerAsync();
            if (!ReferenceEquals(_shell, shell)) return;
            _picker = picker;
            PickerHost.Content = picker;
            SetWallpaperControls(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(_shell, shell)) ShowWallpaperStatus("暂时无法读取壁纸库。");
        }
        finally
        {
            if (ReferenceEquals(_shell, shell))
            {
                WallpaperLoading.IsActive = false;
                WallpaperLoading.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async void ChangeLayout(object sender, RoutedEventArgs args)
    {
        if (_shell is not { } shell || !LayoutFusion.IsEnabled || LayoutFusion.IsOn == shell.FusedLayout) return;
        LayoutStatus.Visibility = Visibility.Collapsed;
        bool fused = LayoutFusion.IsOn;
        var saved = await shell.SetLayoutAsync(fused);
        if (!saved && ReferenceEquals(_shell, shell) && shell.FusedLayout == fused)
        {
            LayoutStatus.Text = "已切换布局，暂时无法保存偏好。";
            LayoutStatus.Visibility = Visibility.Visible;
        }
    }

    private async void ApplySelectedWallpaper(object sender, RoutedEventArgs args) => await ChangeWallpaperAsync(restore: false);
    private async void RestoreDefaultWallpaper(object sender, RoutedEventArgs args) => await ChangeWallpaperAsync(restore: true);

    private async Task ChangeWallpaperAsync(bool restore)
    {
        if (_shell is not { } shell || _picker is not { } picker) return;
        var item = restore ? null : picker.Selected;
        if (!restore && item is null)
        {
            ShowWallpaperStatus("请先选择壁纸。");
            return;
        }
        if (restore) picker.ClearSelection();
        SetWallpaperControls(false);
        try { await shell.ChangeWallpaperAsync(item, picker.SelectedOptions); }
        finally
        {
            if (ReferenceEquals(_shell, shell)) SetWallpaperControls(true);
        }
    }

    private void SetWallpaperControls(bool enabled)
    {
        ApplyWallpaper.IsEnabled = ResetWallpaper.IsEnabled = enabled;
        if (_picker is not null) _picker.IsEnabled = enabled;
    }

    private void ShowWallpaperStatus(string status) => CurrentWallpaper.Text = status;

    private async void RefreshOverview(object sender, RoutedEventArgs args)
    {
        if (_shell is not { } shell) return;
        RefreshData.IsEnabled = false;
        ShowAccountStatus("正在刷新游戏数据…");
        var message = await shell.RefreshGameDataAsync();
        if (!ReferenceEquals(_shell, shell)) return;
        ShowAccountStatus(message ?? "游戏数据已刷新。");
        RefreshData.IsEnabled = true;
    }

    private async void OpenLoginReport(object sender, RoutedEventArgs args)
    {
        if (_shell is not { } shell) return;
        LoginReport.IsEnabled = false;
        var message = await shell.OpenLoginReportAsync();
        if (!ReferenceEquals(_shell, shell)) return;
        if (message is not null) ShowAccountStatus(message);
        LoginReport.IsEnabled = true;
    }

    private void SwitchAccount(object sender, RoutedEventArgs args) => _shell?.SwitchAccount();

    private void ShowAccountStatus(string message)
    {
        AccountStatus.Text = message;
        AccountStatus.Visibility = Visibility.Visible;
    }
}
