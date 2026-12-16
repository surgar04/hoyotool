using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace WinUI3Starter.Wallpapers;

public sealed partial class WallpaperPicker : UserControl
{
    private static readonly int[] FrameRates = [15, 30, 60];
    private readonly ObservableCollection<WallpaperItem> _items;
    private readonly nint _owner;

    internal WallpaperPicker(WallpaperItem[] items, WallpaperItem? selected, WallpaperOptions options, nint owner)
    {
        InitializeComponent();
        _owner = owner;
        _items = new(items);
        Projects.ItemsSource = _items;
        FrameRate.SelectedIndex = options.SceneFps switch { 15 => 0, 60 => 2, _ => 1 };
        Muted.IsChecked = options.Muted;
        SceneScripts.IsChecked = options.SceneScripts;
        Status.Text = items.Length == 0 ? "没有找到 Steam 壁纸。可以打开本机文件或项目文件夹。" :
            $"已找到 {items.Length} 个本机壁纸项目。";
        if (selected is not null)
            Select(selected);
    }

    internal WallpaperItem? Selected => Projects.SelectedItem as WallpaperItem;
    internal void ClearSelection() => Projects.SelectedIndex = -1;
    internal WallpaperOptions SelectedOptions => new(
        Selected is { } item ? (item.IsProject ? item.Root : item.EntryPath) : null,
        FrameRates[Math.Max(0, FrameRate.SelectedIndex)], Muted.IsChecked == true, SceneScripts.IsChecked == true);

    private async void PickFile(object sender, RoutedEventArgs args)
    {
        var picker = new FileOpenPicker();
        foreach (string extension in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif",
                     ".mp4", ".m4v", ".mov", ".webm", ".wmv", ".mkv", ".json" })
            picker.FileTypeFilter.Add(extension);
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _owner);
            if (await picker.PickSingleFileAsync() is { } file)
                await ImportAsync(file.Path);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status.Text = "无法打开文件选择器。"; }
    }

    private async void PickFolder(object sender, RoutedEventArgs args)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _owner);
            if (await picker.PickSingleFolderAsync() is { } folder)
                await ImportAsync(folder.Path);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status.Text = "无法打开文件夹选择器。"; }
    }

    private async Task ImportAsync(string path)
    {
        var item = await Task.Run(() => WallpaperLibrary.TryOpen(path));
        if (item is null)
            Status.Text = "无法读取此壁纸。请检查媒体格式或项目中的 project.json。";
        else
        {
            Select(item);
            Status.Text = item.Label;
        }
    }

    private void Select(WallpaperItem item)
    {
        var previous = _items.FirstOrDefault(candidate => candidate.IsProject == item.IsProject &&
            candidate.EntryPath.Equals(item.EntryPath, StringComparison.OrdinalIgnoreCase));
        if (previous is null)
            _items.Insert(0, item);
        Projects.SelectedItem = previous ?? item;
    }
}
