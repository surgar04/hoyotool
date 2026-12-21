using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinUI3Starter;

/// <summary>角色展柜与面板共享的蓝金界面颜色。</summary>
internal static class UiPalette
{
    internal static SolidColorBrush Brush(uint rgb, byte alpha = 255) =>
        new(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
