using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinUI3Starter;

/// <summary>独立的软件更新入口，共用已有自动更新、下载、安装和回滚服务。</summary>
public sealed partial class SoftwareUpdatePage : Page
{
    public SoftwareUpdatePage()
    {
        InitializeComponent();
        Loaded += (_, _) => Motion.Reveal(UpdateCard);
    }
}
