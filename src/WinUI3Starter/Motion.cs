using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace WinUI3Starter;

/// <summary>统一的 WinUI Composition 动效。使用系统动画偏好，避免在关闭动画时增加无意义的等待。</summary>
internal static class Motion
{
    private static readonly UISettings Settings = new();
    internal static bool Enabled => Settings.AnimationsEnabled;

    internal static NavigationTransitionInfo Navigation() => Enabled
        ? new EntranceNavigationTransitionInfo()
        : new SuppressNavigationTransitionInfo();

    // 平移与透明度由合成器执行，不逐帧触发布局或占用 UI 线程。
    internal static void Reveal(UIElement element, int delay = 0, float offset = 10)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        visual.StopAnimation("Opacity");
        visual.Properties.StopAnimation("Translation");
        if (!Enabled)
        {
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1));
        using var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, 0.15f);
        opacity.InsertKeyFrame(1, 1, easing);
        opacity.Duration = TimeSpan.FromMilliseconds(240);
        opacity.DelayTime = TimeSpan.FromMilliseconds(delay);
        using var translation = compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0, new Vector3(0, offset, 0));
        translation.InsertKeyFrame(1, Vector3.Zero, easing);
        translation.Duration = TimeSpan.FromMilliseconds(280);
        translation.DelayTime = opacity.DelayTime;
        visual.StartAnimation("Opacity", opacity);
        visual.Properties.StartAnimation("Translation", translation);
    }

    // 短促的缩放确认用于明确操作已被接收，保留焦点与布局尺寸。
    internal static void Confirm(FrameworkElement element)
    {
        if (!Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        using var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, Vector3.One);
        animation.InsertKeyFrame(.38f, new Vector3(.975f, .975f, 1));
        animation.InsertKeyFrame(1, Vector3.One);
        animation.Duration = TimeSpan.FromMilliseconds(180);
        visual.StartAnimation("Scale", animation);
    }
}
