using System.IO;
using HadalBot.HoYoLab;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

public sealed partial class MainWindow : Window
{
    private const double DesignWidth = 992;
    private const double DesignHeight = 705;
    private Task _previousPage = Task.CompletedTask;
    private Task? _stopTask;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Light;
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        RootFrame.Loaded += SizeInitialWindow;
        RootFrame.Navigated += (_, args) =>
        {
            RootFrame.BackStack.Clear();
            if (args.Content is ResourceDownloadPage resources) resources.ResourcesReady += OpenLogin;
            else if (args.Content is MainPage login) login.LoginCompleted += OpenShowcase;
            else if (args.Content is DashboardShell dashboard) dashboard.SwitchAccountRequested += SwitchAccount;
        };
        RootFrame.Navigate(typeof(ResourceDownloadPage));
    }

    private void OpenLogin()
    {
        if (RootFrame.Content is not ResourceDownloadPage setup) return;
        setup.ResourcesReady -= OpenLogin;
        RootFrame.Navigate(typeof(MainPage), null, Motion.Navigation());
        ((App)Application.Current).Updates.Start();
    }

    private void OpenShowcase(PassportBindingView binding)
    {
        if (RootFrame.Content is not MainPage login) return;
        login.LoginCompleted -= OpenShowcase;
        _previousPage = Task.WhenAll(login.StopLoginAsync(), WriteLoginReportAsync(binding));
        var app = (App)Application.Current;
        app.CheckIns.Bind(binding, app.Updates.CanInstall);
        RootFrame.Navigate(typeof(DashboardShell), binding, Motion.Navigation());
    }

    private static async Task WriteLoginReportAsync(PassportBindingView binding)
    {
        // 保留登录诊断文件，实际凭证仍由加密账号库管理。
        try { await HoyolabAccounts.WriteLoginReportAsync(binding, CancellationToken.None); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void SwitchAccount()
    {
        if (RootFrame.Content is not DashboardShell dashboard) return;
        dashboard.SwitchAccountRequested -= SwitchAccount;
        _previousPage = Task.WhenAll(dashboard.StopAsync(), ((App)Application.Current).CheckIns.UnbindAsync());
        RootFrame.Navigate(typeof(MainPage), true, Motion.Navigation());
    }

    internal Task StopAsync() => _stopTask ??= Task.WhenAll(_previousPage, ((App)Application.Current).CheckIns.UnbindAsync(), RootFrame.Content switch
    {
        ResourceDownloadPage setup => setup.StopAsync(),
        MainPage login => login.StopLoginAsync(),
        DashboardShell dashboard => dashboard.StopAsync(),
        _ => Task.CompletedTask,
    });

    private void WindowLayoutChanged(object sender, SizeChangedEventArgs e)
    {
        double scale = Math.Min(e.NewSize.Width / DesignWidth, e.NewSize.Height / DesignHeight);
        AppTitleBar.Height = Math.Round(38 * Math.Clamp(scale, 1, 1.5));
        if (AppWindowTitleBar.IsCustomizationSupported())
            AppWindow.TitleBar.PreferredHeightOption = AppTitleBar.Height >= 48 ? TitleBarHeightOption.Tall : TitleBarHeightOption.Standard;
    }

    private void SizeInitialWindow(object sender, RoutedEventArgs e)
    {
        RootFrame.Loaded -= SizeInitialWindow;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = RootFrame.XamlRoot.RasterizationScale;
        double fit = Math.Min(scale, Math.Min(area.Width * 0.94 / DesignWidth, area.Height * 0.94 / DesignHeight));
        int width = (int)Math.Round(DesignWidth * fit);
        int height = (int)Math.Round(DesignHeight * fit);
        var initial = AppWindow.Size;
        var content = RootFrame.XamlRoot.Size;
        AppWindow.Resize(new SizeInt32(initial.Width + width - (int)Math.Round(content.Width * scale),
                                       initial.Height + height - (int)Math.Round(content.Height * scale)));
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2));
        // 资源下载失败有独立恢复入口，启动握手仅验证新应用可正常呈现首帧。
        ((App)Application.Current).Updates.AcknowledgeHealthy();
    }
}
