using System.IO;
using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using WinUI3Starter.Accounts;
using WinUI3Starter.Wallpapers;

namespace WinUI3Starter;

/// <summary>登录以后共用的导航与背景。切换内容页时保留首页实例和壁纸引擎。</summary>
public sealed partial class DashboardShell : Page
{
    private static readonly string LayoutPath = Path.Combine(HoyolabAccounts.DataDirectory, "home-layout.txt");
    private HomePage? _home;
    private CharacterShowcasePage? _showcase;
    private CharacterPanelPage? _characterPanel;
    private bool _stopped;
    private Task<bool> _layoutWrite = Task.FromResult(true);
    private Task _wallpaperWork = Task.CompletedTask;

    public DashboardShell()
    {
        InitializeComponent();
        DashboardFrame.Navigated += OnDashboardNavigated;
        Loaded += StartDashboard;
    }

    internal PassportBindingView Binding { get; private set; } = null!;
    internal bool FusedLayout { get; private set; }
    internal Task Ready { get; private set; } = Task.CompletedTask;
    internal event Action? SwitchAccountRequested;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Binding = (PassportBindingView)e.Parameter;
        Ready = ReadPreferencesAsync();
        HomeRoute.IsChecked = true;
    }

    private void ShowHome(object sender, RoutedEventArgs args) => Navigate(typeof(HomePage));
    private void ShowCharacters(object sender, RoutedEventArgs args) => Navigate(typeof(CharacterShowcasePage));
    private void ShowSettings(object sender, RoutedEventArgs args) => Navigate(typeof(SettingsPage));

    private void Navigate(Type target)
    {
        if (_stopped || DashboardFrame.CurrentSourcePageType == target) return;
        DashboardFrame.Navigate(target, this, new SuppressNavigationTransitionInfo());
    }

    internal void OpenCharacter(ShowcaseCharacterView character)
    {
        if (_stopped || DashboardFrame.Content is not CharacterShowcasePage) return;
        DashboardFrame.Navigate(typeof(CharacterPanelPage), new CharacterPanelRoute(this, character), new SuppressNavigationTransitionInfo());
    }

    internal void ReturnToShowcase() => Navigate(typeof(CharacterShowcasePage));

    private void OnDashboardNavigated(object sender, NavigationEventArgs args)
    {
        if (args.Content is HomePage home) _home = home;
        if (args.Content is CharacterShowcasePage showcase) _showcase = showcase;
        if (args.Content is CharacterPanelPage panel) _characterPanel = panel;
        UpdateWallpaperActivity();
    }

    private async void StartDashboard(object sender, RoutedEventArgs args)
    {
        Loaded -= StartDashboard;
        Wallpaper.WallpaperChanged += OnWallpaperChanged;
        await (_wallpaperWork = RestoreWallpaperAsync());
    }

    private async Task ReadPreferencesAsync()
    {
        var (fused, options) = await Task.Run(() => (ReadLayout(), WallpaperLibrary.ReadOptions()));
        if (_stopped) return;
        FusedLayout = fused;
        _wallpaperOptions = options;
        _home?.SetLayout(fused);
    }

    internal Task<bool> SetLayoutAsync(bool fused)
    {
        if (_stopped) return Task.FromResult(false);
        FusedLayout = fused;
        _home?.SetLayout(fused);
        // 串行持久化。快速来回切换时，较早的异步写入不能覆盖最后一次选择。
        return _layoutWrite = SaveLayoutAfterAsync(_layoutWrite, fused);
    }

    private static bool ReadLayout()
    {
        try { return File.ReadAllText(LayoutPath) == "fusion"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<bool> SaveLayoutAfterAsync(Task<bool> previous, bool fused)
    {
        await previous.ConfigureAwait(false);
        return await Task.Run(() =>
        {
            string temporary = LayoutPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(HoyolabAccounts.DataDirectory);
                File.WriteAllText(temporary, fused ? "fusion" : "separate");
                File.Move(temporary, LayoutPath, overwrite: true);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }).ConfigureAwait(false);
    }

    internal Task<string?> RefreshGameDataAsync()
    {
        _showcase?.InvalidateRosters();
        return _home?.RefreshAsync() ?? Task.FromResult<string?>(null);
    }
    internal Task<string?> OpenLoginReportAsync() => _home?.OpenLoginReportAsync() ?? Task.FromResult<string?>(null);
    internal void SwitchAccount() => SwitchAccountRequested?.Invoke();

    internal async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        Wallpaper.WallpaperChanged -= OnWallpaperChanged;
        Wallpaper.Stop();
        await Task.WhenAll(_home?.StopAsync() ?? Task.CompletedTask, _showcase?.StopAsync() ?? Task.CompletedTask,
            _characterPanel?.StopAsync() ?? Task.CompletedTask,
            Ready, _layoutWrite, _wallpaperWork);
    }
}
