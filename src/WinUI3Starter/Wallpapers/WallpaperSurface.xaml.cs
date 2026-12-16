using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinUI3Starter.Wallpapers;

/// <summary>按壁纸类型依次使用静态图、Windows 播放器或 WebView2 渲染。</summary>
public sealed partial class WallpaperSurface : UserControl
{
    private WallpaperItem? _item;
    private WallpaperOptions _options = new();
    private MediaPlayer? _player;
    private MediaSource? _videoSource;
    private IRandomAccessStream? _videoStream;
    private WebView2? _browser;
    private bool _active;
    private bool _webStarted;
    private bool _visual;
    private long _generation;
    private long _lastPointer;
    private int _slide;
    private readonly DispatcherTimer _slides = new();
    private readonly DispatcherTimer _webWatchdog = new() { Interval = TimeSpan.FromSeconds(50) };
    private CoreWebView2Environment? _environment;

    internal event Action<bool, string>? WallpaperChanged;

    public WallpaperSurface()
    {
        InitializeComponent();
        _slides.Tick += AdvanceSlide;
        _webWatchdog.Tick += async (_, _) =>
        {
            _webWatchdog.Stop();
            await RecoverAsync("壁纸未能及时出图", _generation);
        };
    }

    internal async Task ShowAsync(WallpaperItem? item, WallpaperOptions options, string? assetsRoot)
    {
        // 切换编号用来隔离异步回调，旧项目的加载结果不能覆盖当前壁纸。
        Stop();
        long generation = _generation;
        _item = item;
        _options = options;
        _slide = 0;
        if (item is null)
            return;

        string? preview = item.Kind == WallpaperKind.Image ? item.Entry : item.Preview;
        if (await ShowImageAsync(preview, generation))
            Notify(true, item.Kind == WallpaperKind.Image ? item.Label : $"{item.Title} · 正在加载");
        if (_generation != generation)
            return;

        try
        {
            switch (item.Kind)
            {
                case WallpaperKind.Video:
                    await StartVideoAsync(item.EntryPath, generation);
                    break;
                case WallpaperKind.Scene or WallpaperKind.Web:
                    await StartWebAsync(item, assetsRoot, generation);
                    break;
                case WallpaperKind.Image:
                    UpdatePlayback();
                    if (!_visual) Fallback("图片无法打开");
                    break;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_generation == generation)
                await RecoverAsync("壁纸加载失败", generation);
        }
    }

    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        UpdatePlayback();
    }

    internal void SendPointer(double x, double y)
    {
        // 合并鼠标移动消息，避免高采样率设备持续占用 WebView 消息队列。
        long now = Stopwatch.GetTimestamp();
        if (!_webStarted || !_active || Stopwatch.GetElapsedTime(_lastPointer, now).TotalMilliseconds < 33)
            return;
        _lastPointer = now;
        Post(new { type = "pointer", x, y });
    }

    internal void PointerLeft()
    {
        if (_webStarted) Post(new { type = "pointerleave" });
    }

    internal void Stop()
    {
        _generation++;
        _slides.Stop();
        _item = null;
        CloseVideo();
        CloseWeb();
        Still.Source = null;
        Still.Opacity = 1;
        Notify(false, "壁纸");
    }

    private async Task<bool> ShowImageAsync(string? relative, long generation)
    {
        if (_item is null || relative is null)
            return false;
        try
        {
            if (WallpaperLibrary.Resolve(_item.Root, relative) is not { } path)
                return false;
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            int longestEdge = (int)Math.Clamp(Math.Max(ActualWidth, ActualHeight) *
                (XamlRoot?.RasterizationScale ?? 1), 768, 1920);
            var image = new BitmapImage { AutoPlay = false };
            if (decoder.PixelWidth >= decoder.PixelHeight && decoder.PixelWidth > longestEdge)
                image.DecodePixelWidth = longestEdge;
            else if (decoder.PixelHeight > longestEdge)
                image.DecodePixelHeight = longestEdge;
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            if (_generation != generation)
                return false;
            Still.Source = image;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
    }

    private async void AdvanceSlide(object? sender, object args)
    {
        _slides.Stop();
        if (_item?.Slides is not { Length: > 1 } slides)
            return;
        long generation = _generation;
        _slide = (_slide + 1) % slides.Length;
        await ShowImageAsync(slides[_slide], generation);
        if (_generation == generation)
            UpdatePlayback();
    }

    private async Task StartVideoAsync(string path, long generation, SceneVideo? embedded = null)
    {
        if (embedded is null)
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (_generation != generation) return;
            _videoSource = MediaSource.CreateFromStorageFile(file);
        }
        else
        {
            var input = new FileStream(embedded.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            _videoStream = new WallpaperResources.FileWindowStream(input, embedded.Offset, embedded.Length).AsRandomAccessStream();
            _videoSource = MediaSource.CreateFromStream(_videoStream, "video/mp4");
        }
        var player = new MediaPlayer { IsMuted = _options.Muted, IsLoopingEnabled = true, AutoPlay = false };
        _player = player;
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_generation != generation || !ReferenceEquals(player, _player)) return;
            Video.Visibility = Visibility.Visible;
            Still.Opacity = 0;
            Notify(true, embedded is null ? _item!.Label : $"{_item!.Title} · 内嵌视频");
            UpdatePlayback();
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_generation == generation && ReferenceEquals(player, _player))
                Fallback("视频无法解码");
        });
        Video.SetMediaPlayer(player);
        player.Source = _videoSource;
        UpdatePlayback();
    }

    private async Task StartWebAsync(WallpaperItem item, string? assetsRoot, long generation)
    {
        var browser = new WebView2 { IsHitTestVisible = false, IsTabStop = false, Opacity = 0 };
        _browser = browser;
        WebHost.Content = browser;
        _webWatchdog.Start();
        var cache = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HoYoTool", "WallpaperWebView");
        _environment ??= await CoreWebView2Environment.CreateWithOptionsAsync(null, cache, null);
        if (!ReferenceEquals(browser, _browser)) return;
        await browser.EnsureCoreWebView2Async(_environment);
        if (!ReferenceEquals(browser, _browser)) return;

        var core = browser.CoreWebView2;
        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        var resources = new WallpaperResources(_environment, item, assetsRoot);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += resources.OnRequest;
        core.NavigationStarting += (_, args) => args.Cancel = args.Uri != WallpaperResources.EnginePage;
        core.FrameNavigationStarting += (_, args) =>
            args.Cancel = args.Uri is not ("about:blank" or "about:srcdoc") && !resources.IsWebEntry(args.Uri);
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (core.ContainsFullScreenElement)
                _ = core.ExecuteScriptAsync("document.exitFullscreen().catch(() => {});");
        };
        core.NavigationCompleted += async (_, args) =>
        {
            if (ReferenceEquals(browser, _browser) && !args.IsSuccess)
                await RecoverAsync("无法打开壁纸渲染页", generation);
        };
        core.ProcessFailed += async (_, _) =>
        {
            if (ReferenceEquals(browser, _browser))
                await RecoverAsync("壁纸渲染已中断", generation);
        };
        core.WebMessageReceived += async (_, args) =>
        {
            if (!ReferenceEquals(browser, _browser) || args.Source != WallpaperResources.EnginePage ||
                core.Source != WallpaperResources.EnginePage)
                return;
            switch (args.WebMessageAsJson)
            {
                case "\"boot\"" when !_webStarted:
                    _webStarted = true;
                    Post(new
                    {
                        type = "load", baseUrl = resources.ProjectUrl, active = _active,
                        fps = Math.Clamp(_options.SceneFps, 15, 60), muted = _options.Muted,
                        sceneScripts = _options.SceneScripts, localAssets = assetsRoot is not null,
                    });
                    break;
                case "\"ready\"" when _webStarted:
                    _webWatchdog.Stop();
                    browser.Opacity = 1;
                    Still.Opacity = 0;
                    Notify(true, item.Label);
                    break;
                case "\"failed\"" when _webStarted:
                    await RecoverAsync("实时渲染不可用", generation);
                    break;
            }
        };
        core.Navigate(WallpaperResources.EnginePage);
    }

    private void UpdatePlayback()
    {
        if (_active) _player?.Play();
        else _player?.Pause();
        if (_webStarted) Post(new { type = "active", active = _active });
        if (_active && _item?.Slides is { Length: > 1 })
        {
            _slides.Interval = TimeSpan.FromSeconds(_item.SlideSeconds);
            _slides.Start();
        }
        else _slides.Stop();
        if (_item?.Kind == WallpaperKind.Image && Still.Source is BitmapImage image && image.IsAnimatedBitmap)
        {
            if (_active) image.Play();
            else image.Stop();
        }
    }

    private void Post<T>(T message) => _browser?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));

    private void Fallback(string reason)
    {
        CloseVideo();
        CloseWeb();
        Still.Opacity = 1;
        Notify(Still.Source is not null, Still.Source is not null ? $"{reason}，已显示静态预览" : reason);
    }

    private async Task RecoverAsync(string reason, long generation)
    {
        if (_generation != generation) return;
        CloseWeb();
        Still.Opacity = 1;
        if (_item is { Kind: WallpaperKind.Scene } item)
        {
            try
            {
                var embedded = await Task.Run(() => SceneVideo.Find(item));
                if (_generation != generation) return;
                if (embedded is not null)
                {
                    await StartVideoAsync(embedded.Path, generation, embedded);
                    return;
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }
        if (_generation == generation) Fallback(reason);
    }

    private void CloseVideo()
    {
        Video.Visibility = Visibility.Collapsed;
        if (_player is not null)
        {
            Video.SetMediaPlayer(null);
            _player.Dispose();
            _player = null;
        }
        _videoSource?.Dispose();
        _videoSource = null;
        _videoStream?.Dispose();
        _videoStream = null;
    }

    private void CloseWeb()
    {
        _webWatchdog.Stop();
        var browser = _browser;
        _browser = null;
        _webStarted = false;
        WebHost.Content = null;
        browser?.Close();
    }

    private void Notify(bool visual, string status)
    {
        _visual = visual;
        WallpaperChanged?.Invoke(visual, status);
    }
}
