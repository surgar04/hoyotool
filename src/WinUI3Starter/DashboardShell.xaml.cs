using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace WinUI3Starter;

/// <summary>登录后从角色展柜开始，统一导航负责角色面板、祈愿、本机签到与版本更新。</summary>
public sealed partial class DashboardShell : Page
{
    private CharacterShowcasePage? _showcase;
    private CharacterPanelPage? _characterPanel;
    private WishAnalysisPage? _wishes;
    private bool _stopped;

    public DashboardShell()
    {
        InitializeComponent();
        DashboardFrame.Navigated += OnDashboardNavigated;
    }

    internal PassportBindingView Binding { get; private set; } = null!;
    internal event Action? SwitchAccountRequested;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Binding = (PassportBindingView)e.Parameter;
        ShowcaseRoute.IsChecked = true;
        Navigate(typeof(CharacterShowcasePage));
    }

    private void ShowCharacters(object sender, RoutedEventArgs args) => Navigate(typeof(CharacterShowcasePage));
    private void ShowWishes(object sender, RoutedEventArgs args) => Navigate(typeof(WishAnalysisPage));
    private void ShowCheckIns(object sender, RoutedEventArgs args) => Navigate(typeof(DailyCheckInPage));
    private void ShowUpdates(object sender, RoutedEventArgs args) => Navigate(typeof(SoftwareUpdatePage));
    private void SwitchAccount(object sender, RoutedEventArgs args) => SwitchAccountRequested?.Invoke();

    private void SizeNavigation(object sender, SizeChangedEventArgs args)
    {
        // 大窗口适度增加导航高度，窄窗口仍给切换账号入口保留空间。
        double scale = Math.Clamp(args.NewSize.Width / 1100, 1, 1.25);
        NavigationBar.Height = Math.Round(63 * scale);
        NavigationBar.Padding = new Thickness(Math.Round(23 * scale), 0, Math.Round(23 * scale), 0);
    }

    private void Navigate(Type target)
    {
        if (_stopped || DashboardFrame.CurrentSourcePageType == target) return;
        DashboardFrame.Navigate(target, this, Motion.Navigation());
    }

    internal void OpenCharacter(ShowcaseCharacterView character)
    {
        if (_stopped || DashboardFrame.Content is not CharacterShowcasePage) return;
        DashboardFrame.Navigate(typeof(CharacterPanelPage), new CharacterPanelRoute(this, character), Motion.Navigation());
    }

    internal void ReturnToShowcase() => Navigate(typeof(CharacterShowcasePage));

    private void OnDashboardNavigated(object sender, NavigationEventArgs args)
    {
        if (args.Content is CharacterShowcasePage showcase) _showcase = showcase;
        if (args.Content is CharacterPanelPage panel) _characterPanel = panel;
        if (args.Content is WishAnalysisPage wishes) _wishes = wishes;
    }

    internal async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        _wishes?.Stop();
        await Task.WhenAll(_showcase?.StopAsync() ?? Task.CompletedTask, _characterPanel?.StopAsync() ?? Task.CompletedTask);
    }
}
