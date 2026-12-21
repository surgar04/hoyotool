using Microsoft.UI.Xaml;
using WinUI3Starter.Accounts;
using WinUI3Starter.CheckIns;
using WinUI3Starter.Updates;

namespace WinUI3Starter;

public partial class App : Application
{
    private MainWindow? _window;
    internal HoyolabAccounts Accounts { get; } = new();
    internal UpdateService Updates { get; } = new();
    internal DailyCheckInService CheckIns { get; }
    internal nint MainWindowHandle => _window is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(_window);

    public App()
    {
        InitializeComponent();
        CheckIns = new(Accounts);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Environment.GetCommandLineArgs().Contains("--daily-checkin", StringComparer.Ordinal))
        {
            // 计划任务仅执行签到，不启动窗口、不下载素材，也不检查应用更新。
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
                Environment.ExitCode = await CheckIns.RunScheduledAsync(deadline.Token) ? 0 : 1;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { Environment.ExitCode = 1; }
            finally
            {
                Updates.Dispose();
                Accounts.Dispose();
                Exit();
            }
            return;
        }
        _window = new MainWindow();
        _window.Closed += CloseAccounts;
        Updates.InstallRequested += CloseForUpdate;
        _window.Activate();
    }

    private async void CloseForUpdate()
    {
        if (_window is not { } window) return;
        // 安装器等待本进程结束。先停止本地签到和账号请求，再关闭主窗口。
        try { await window.StopAsync(); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
        finally { window.Close(); }
    }

    private async void CloseAccounts(object sender, WindowEventArgs args)
    {
        Updates.InstallRequested -= CloseForUpdate;
        Updates.Dispose();
        if (_window is { } window)
            await window.StopAsync();
        Accounts.Dispose();
    }
}
