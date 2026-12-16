using Microsoft.UI.Xaml;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

public partial class App : Application
{
    private MainWindow? _window;
    internal HoyolabAccounts Accounts { get; } = new();
    internal nint MainWindowHandle => _window is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(_window);

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Closed += CloseAccounts;
        _window.Activate();
    }

    private async void CloseAccounts(object sender, WindowEventArgs args)
    {
        if (_window is { } window)
            await window.StopAsync();
        Accounts.Dispose();
    }
}
