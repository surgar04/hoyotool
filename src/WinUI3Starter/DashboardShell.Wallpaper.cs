using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using WinUI3Starter.Wallpapers;

namespace WinUI3Starter;

public sealed partial class DashboardShell
{
    private WallpaperItem? _wallpaperItem;
    private WallpaperOptions _wallpaperOptions = new();
    private Task<(WallpaperItem[] Items, string? AssetsRoot)>? _wallpaperLibrary;
    private DateTimeOffset _wallpaperLibraryExpires;
    private bool _windowActive;
    private bool _pointerOnWallpaper;
    private bool _wallpaperIsChanging;
    private string _wallpaperStatus = "默认云层背景";

    internal string WallpaperStatus => _wallpaperStatus;
    internal event Action<string>? WallpaperStatusChanged;

    private async Task RestoreWallpaperAsync()
    {
        await Ready;
        if (_stopped || _wallpaperOptions.Path is not { } path) return;
        var item = await Task.Run(() => WallpaperLibrary.TryOpen(path));
        // 读取旧配置期间，设置页可能已经应用了另一张壁纸。
        if (_stopped || _wallpaperIsChanging || path != _wallpaperOptions.Path) return;
        if (item is null)
        {
            OnWallpaperChanged(false, "上次的壁纸文件已不可用");
            return;
        }
        _wallpaperItem = item;
        await RenderWallpaperAsync(item, _wallpaperOptions);
    }

    private Task<(WallpaperItem[] Items, string? AssetsRoot)> GetWallpaperLibraryAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_wallpaperLibrary is null || (_wallpaperLibrary.IsCompleted && now >= _wallpaperLibraryExpires))
        {
            // 列表只是项目清单，目录扫描和壁纸解码分开，页面切换时也复用正在扫描的任务。
            _wallpaperLibrary = Task.Run(WallpaperLibrary.Discover);
            _wallpaperLibraryExpires = now.AddMinutes(1);
        }
        return _wallpaperLibrary;
    }

    internal async Task<WallpaperPicker> CreateWallpaperPickerAsync()
    {
        await Ready;
        var library = await GetWallpaperLibraryAsync();
        var item = _wallpaperItem;
        if (item is null && _wallpaperOptions.Path is { } path)
            item = await Task.Run(() => WallpaperLibrary.TryOpen(path));
        return new WallpaperPicker(library.Items, item, _wallpaperOptions, ((App)Application.Current).MainWindowHandle);
    }

    internal Task ChangeWallpaperAsync(WallpaperItem? item, WallpaperOptions options)
    {
        if (_stopped || _wallpaperIsChanging) return Task.CompletedTask;
        return _wallpaperWork = SaveWallpaperAsync(item, options);
    }

    private async Task SaveWallpaperAsync(WallpaperItem? item, WallpaperOptions options)
    {
        _wallpaperIsChanging = true;
        _wallpaperItem = item;
        _wallpaperOptions = options;
        UpdateWallpaperActivity();
        try
        {
            await RenderWallpaperAsync(item, options);
            await Task.Run(() => WallpaperLibrary.SaveOptions(options));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetWallpaperStatus("已应用壁纸，暂时无法保存选择。");
        }
        finally
        {
            _wallpaperIsChanging = false;
            UpdateWallpaperActivity();
        }
    }

    private async Task RenderWallpaperAsync(WallpaperItem? item, WallpaperOptions options)
    {
        string? assets = item?.Kind == WallpaperKind.Scene ? (await GetWallpaperLibraryAsync()).AssetsRoot : null;
        if (!_stopped && ReferenceEquals(item, _wallpaperItem) && options == _wallpaperOptions)
            await Wallpaper.ShowAsync(item, options, assets);
    }

    private void OnWallpaperChanged(bool visible, string status)
    {
        WallpaperScrim.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SetWallpaperStatus(status == "壁纸" ? "默认云层背景" : status);
    }

    private void SetWallpaperStatus(string status)
    {
        _wallpaperStatus = status;
        WallpaperStatusChanged?.Invoke(status);
    }

    internal void SetWallpaperActive(bool active)
    {
        _windowActive = active;
        UpdateWallpaperActivity();
    }

    private void UpdateWallpaperActivity()
    {
        // 设置页保留壁纸预览帧，动态渲染只在前台首页运行。
        if (!_stopped)
            Wallpaper.SetActive(_windowActive && !_wallpaperIsChanging && DashboardFrame.Content is HomePage);
    }

    private void WallpaperPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (DashboardFrame.Content is not HomePage || _wallpaperItem?.Kind is not (WallpaperKind.Scene or WallpaperKind.Web))
            return;
        var position = args.GetCurrentPoint(Wallpaper).Position;
        if (Wallpaper.ActualWidth > 0 && Wallpaper.ActualHeight > 0)
        {
            _pointerOnWallpaper = true;
            Wallpaper.SendPointer(position.X / Wallpaper.ActualWidth, position.Y / Wallpaper.ActualHeight);
        }
        else if (_pointerOnWallpaper)
            WallpaperPointerExited(sender, args);
    }

    private void WallpaperPointerExited(object sender, PointerRoutedEventArgs args)
    {
        _pointerOnWallpaper = false;
        Wallpaper.PointerLeft();
    }
}
