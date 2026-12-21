using Microsoft.UI.Xaml.Media.Imaging;

namespace WinUI3Starter;

/// <summary>蓝金星徽图标的统一资源入口，供动态绑定、状态切换及目录等运行时生成的控件使用。</summary>
internal static class Iconography
{
    internal static Uri AssetUri(string name) => new($"ms-appx:///Assets/Icons/{name}.png");

    internal static BitmapImage Image(string name) => new(AssetUri(name));

    internal static Uri WikiDirectory(string symbol) => AssetUri(symbol switch
    {
        "overview" => "nav-home",
        "characters" => "nav-characters",
        "items" => "feature-chest",
        "enemies" => "directory-enemies",
        "quests" => "directory-quests",
        "modes" => "directory-modes",
        "events" => "wish-gold",
        "all" => "directory-all",
        _ => "nav-wiki",
    });
}
