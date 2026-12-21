using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinUI3Starter.Calculations;

namespace WinUI3Starter;

/// <summary>从展柜进入的横屏面板。退出页面时取消查询和运算，避免旧角色覆盖新页面。</summary>
public sealed partial class CharacterPanelPage : Page
{
    private readonly CharacterCalculationEngine _calculator = new();
    private CharacterPanelRoute? _route;
    private CharacterPanelView? _view;
    private CancellationTokenSource? _request;
    private Task _work = Task.CompletedTask;

    public CharacterPanelPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _route = (CharacterPanelRoute)e.Parameter;
        _work = LoadAsync(_route);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _request?.Cancel();
        base.OnNavigatedFrom(e);
    }

    internal async Task StopAsync()
    {
        _request?.Cancel();
        await _work;
    }

    private void Return(object sender, RoutedEventArgs args) => _route?.Shell.ReturnToShowcase();

    private void Retry(object sender, RoutedEventArgs args)
    {
        if (_route is not null && _work.IsCompleted) _work = LoadAsync(_route);
    }

    private async Task LoadAsync(CharacterPanelRoute route)
    {
        using var request = new CancellationTokenSource();
        _request = request;
        var ct = request.Token;
        ShareButton.IsEnabled = false;
        ExportInfo.IsOpen = false;
        PanelScroller.Visibility = Visibility.Collapsed;
        StatePanel.Visibility = Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        Busy.Visibility = Visibility.Visible;
        Busy.IsActive = true;
        StateText.Text = $"正在读取 {route.Character.Name} 的角色面板…";
        try
        {
            var accounts = ((App)Application.Current).Accounts;
            var input = await accounts.ReadCharacterPanelAsync(route.Shell.Binding.AccountNo, route.Character.Game, route.Character.Id, ct);
            CharacterPanelCalculation? result = null;
            string? calculationError = null;
            try { result = await _calculator.CalculateAsync(input, cancellationToken: ct); }
            catch (Exception error) when (error is InvalidOperationException or TimeoutException or IOException or System.Text.Json.JsonException)
            {
                // 计算模块异常时继续展示官方面板和装备实况，伤害区域单独报告状态。
                calculationError = "暂时无法计算伤害，角色详情仍来自 HoYoLAB。";
            }
            ct.ThrowIfCancellationRequested();
            _view = CharacterPanelPresenter.Create(route.Character, input, result, calculationError);
            Board.Show(_view);
            StatePanel.Visibility = Visibility.Collapsed;
            PanelScroller.Visibility = Visibility.Visible;
            Motion.Reveal(Board, 0, 12);
            ShareButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (HoyolabException error)
        {
            ShowLoadError(error.Code is ErrorCode.Expired or ErrorCode.Verification
                ? "账号需要重新验证，请点击右上角切换账号重新登录。" : "HoYoLAB 暂未返回这个角色的面板，请重试。", ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            ShowLoadError("暂时无法读取角色面板，请重试。", ct);
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                Busy.IsActive = false;
                Busy.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowLoadError(string text, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        StateText.Text = text;
        RetryButton.Visibility = Visibility.Visible;
    }

    private void ResizePanel(object sender, SizeChangedEventArgs args)
    {
        // 常用横屏宽度沿用三列设计。仅在窄窗口重排内容，窗口仍保持桌面布局并可滚动。
        var compact = args.NewSize.Width > 0 && args.NewSize.Width < 870;
        Board.Width = compact ? 760 : 1496;
        Board.SetPortrait(compact);
    }

    private async void Share(object sender, RoutedEventArgs args)
    {
        if (_view is not { } model || XamlRoot is null) return;
        ShareButton.IsEnabled = false;
        ExportInfo.IsOpen = false;
        try
        {
            // 预览连在当前窗口的可视树上，整张竖版报告使用同一批实际加载的图片和数据。
            var report = new CharacterPanelContent { Width = 760 };
            report.SetPortrait(true);
            report.Show(model);
            var viewport = new ScrollViewer
            {
                MaxHeight = Math.Max(220, XamlRoot.Size.Height - 190),
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new Viewbox { Child = report, StretchDirection = StretchDirection.DownOnly, MaxWidth = 660 },
            };
            var exportIssue = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(viewport);
            stack.Children.Add(exportIssue);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "分享分析图",
                Content = stack,
                PrimaryButtonText = "保存 PNG",
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Primary,
                Resources = { ["ContentDialogMaxWidth"] = 732.0 },
            };
            bool saved = false;
            dialog.PrimaryButtonClick += async (_, eventArgs) =>
            {
                var deferral = eventArgs.GetDeferral();
                eventArgs.Cancel = true;
                try
                {
                    saved = await SaveAnalysisAsync(report, model.Name);
                    eventArgs.Cancel = !saved;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    exportIssue.Text = "保存未完成，请换一个位置后重试。";
                    exportIssue.Visibility = Visibility.Visible;
                }
                finally { deferral.Complete(); }
            };
            await dialog.ShowAsync();
            if (saved)
            {
                ExportInfo.Severity = InfoBarSeverity.Success;
                ExportInfo.Message = "已保存竖版角色分析图。";
                ExportInfo.IsOpen = true;
            }
        }
        finally { ShareButton.IsEnabled = _view is not null; }
    }

    private static async Task<bool> SaveAnalysisAsync(FrameworkElement report, string characterName)
    {
        if (report.ActualWidth <= 0 || report.ActualHeight <= 0) throw new InvalidOperationException("分析图还未排版完成。");
        var bitmap = new RenderTargetBitmap();
        double scale = Math.Min(1320 / report.ActualWidth, 4096 / report.ActualHeight);
        await bitmap.RenderAsync(report, (int)Math.Round(report.ActualWidth * scale), (int)Math.Round(report.ActualHeight * scale));
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        if (pixels.Length == 0) throw new InvalidOperationException("未能渲染角色分析图。");

        var fileName = string.Concat(characterName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var owner = ((App)Application.Current).MainWindowHandle;
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(owner))
        {
            SuggestedFileName = $"{fileName}-角色分析图",
        };
        picker.FileTypeChoices.Add("PNG 图片", [".png"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return false;

        using var content = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, content);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        content.Seek(0);
        // 先写入同目录临时文件。编码或磁盘操作失败时不会破坏已有分析图。
        var temp = file.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(temp))
                await content.AsStreamForRead().CopyToAsync(stream);
            File.Move(temp, file.Path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return true;
    }
}
