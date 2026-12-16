using System.IO;
using HadalBot.HoYoLab;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace WinUI3Starter;

public sealed partial class MainWindow : Window
{
    private const double DesignWidth = 992;
    private const double DesignHeight = 705;

    private bool _active;
    private Task _previousPage = Task.CompletedTask;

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
            if (args.Content is MainPage login)
                login.LoginCompleted += OpenHome;
            else if (args.Content is DashboardShell home)
            {
                home.SwitchAccountRequested += SwitchAccount;
                home.SetWallpaperActive(_active);
            }
        };
        Activated += (_, args) =>
        {
            _active = args.WindowActivationState != WindowActivationState.Deactivated;
            (RootFrame.Content as DashboardShell)?.SetWallpaperActive(_active);
        };
        RootFrame.Navigate(typeof(MainPage));
    }

    private void OpenHome(PassportBindingView binding)
    {
        if (RootFrame.Content is not MainPage login) return;
        login.LoginCompleted -= OpenHome;
        _previousPage = login.StopLoginAsync();
        RootFrame.Navigate(typeof(DashboardShell), binding);
    }

    private void SwitchAccount()
    {
        if (RootFrame.Content is not DashboardShell home) return;
        home.SwitchAccountRequested -= SwitchAccount;
        _previousPage = home.StopAsync();
        RootFrame.Navigate(typeof(MainPage), true);
    }

    internal Task StopAsync() => Task.WhenAll(_previousPage, RootFrame.Content switch
    {
        MainPage login => login.StopLoginAsync(),
        DashboardShell home => home.StopAsync(),
        _ => Task.CompletedTask,
    });

    private void WindowLayoutChanged(object sender, SizeChangedEventArgs e)
    {
        double scale = Math.Min(e.NewSize.Width / DesignWidth, e.NewSize.Height / DesignHeight);
        AppTitleBar.Height = Math.Round(38 * Math.Clamp(scale, 1, 1.5));
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredHeightOption = AppTitleBar.Height >= 48
                ? TitleBarHeightOption.Tall
                : TitleBarHeightOption.Standard;
        }
    }

    private void SizeInitialWindow(object sender, RoutedEventArgs e)
    {
        RootFrame.Loaded -= SizeInitialWindow;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = RootFrame.XamlRoot.RasterizationScale;
        double fit = Math.Min(scale, Math.Min(area.Width * 0.94 / DesignWidth, area.Height * 0.94 / DesignHeight));
        int width = (int)Math.Round(DesignWidth * fit);
        int height = (int)Math.Round(DesignHeight * fit);
        // 扩展标题栏占用 XAML 可视区域。把目标的逻辑尺寸换算为窗口的物理像素。
        var initial = AppWindow.Size;
        var content = RootFrame.XamlRoot.Size;
        AppWindow.Resize(new SizeInt32(initial.Width + width - (int)Math.Round(content.Width * scale),
                                       initial.Height + height - (int)Math.Round(content.Height * scale)));
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + (area.Width - size.Width) / 2,
                                      area.Y + (area.Height - size.Height) / 2));
    }
}
