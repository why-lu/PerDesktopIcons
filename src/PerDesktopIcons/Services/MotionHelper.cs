using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace PerDesktopIcons.Services;

/// <summary>
/// GPU 合成层动效助手：
/// - 统一强 ease-out 曲线 cubic-bezier(0.23, 1, 0.32, 1) 与亚 300ms 时长；
/// - 尊重系统“动画效果”辅助功能开关（关闭时自动跳过位移与缩放，保留无闪烁状态切换）；
/// - 全部直接操作 Composition Visual 的 Opacity / Translation / Scale，不触发布局重排且可随时打断重定位。
/// </summary>
public static class MotionHelper
{
    private static readonly UISettings UiSettings = new();

    public const int MicroMs = 120;
    public const int PanelMs = 140;
    public const int ToastInMs = 200;
    public const int ToastOutMs = 140;
    public const int HoverZoomMs = 160;
    public const int PressMs = 100;

    public static bool AnimationsEnabled
    {
        get
        {
            try
            {
                return UiSettings.AnimationsEnabled;
            }
            catch
            {
                return true;
            }
        }
    }

    private static CompositionEasingFunction CreateEaseOut(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));

    /// <summary>确保元素启用 Composition Translation 附加属性。</summary>
    public static Visual PrepareVisual(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        return ElementCompositionPreview.GetElementVisual(element);
    }

    /// <summary>更新 Visual 缩放中心到当前元素几何中心，防止缩放偏离左上角。</summary>
    public static void UpdateCenterPoint(UIElement element)
    {
        if (element is FrameworkElement fe)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new Vector3((float)(fe.ActualWidth * 0.5), (float)(fe.ActualHeight * 0.5), 0f);
        }
    }

    /// <summary>绑定 SizeChanged 自动同步 CenterPoint，保证悬停/按压缩放围绕几何中心。</summary>
    public static void BindCenterPoint(FrameworkElement element)
    {
        UpdateCenterPoint(element);
        element.SizeChanged -= OnElementSizeChangedForCenter;
        element.SizeChanged += OnElementSizeChangedForCenter;
    }

    private static void OnElementSizeChangedForCenter(object sender, SizeChangedEventArgs e)
    {
        if (sender is UIElement el)
        {
            UpdateCenterPoint(el);
        }
    }

    /// <summary>纯透明度 GPU 过渡，尊重系统动画开关。</summary>
    public static void AnimateOpacity(UIElement target, float toOpacity, int durationMs = MicroMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        if (!AnimationsEnabled || durationMs <= 0)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = toOpacity;
            return;
        }

        var compositor = visual.Compositor;
        var anim = compositor.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(1f, toOpacity, CreateEaseOut(compositor));
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        visual.StartAnimation("Opacity", anim);
    }

    /// <summary>同级页面 / 面板切换：轻量纵深淡入（无横向滑动）。</summary>
    public static void AnimatePeerEnter(UIElement target)
    {
        var visual = PrepareVisual(target);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateEaseOut(compositor);
        var duration = TimeSpan.FromMilliseconds(PanelMs);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = duration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 6f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
    }

    /// <summary>纯透明度交叉淡入（用于壁纸四源切换与英雄预览切图）。</summary>
    public static void AnimateFadeIn(UIElement target, int durationMs = PanelMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = 1f;
            return;
        }

        var compositor = visual.Compositor;
        var anim = compositor.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(0f, 0f);
        anim.InsertKeyFrame(1f, 1f, CreateEaseOut(compositor));
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        visual.StartAnimation("Opacity", anim);
    }

    /// <summary>底部悬浮 Toast 进入：scale(0.95) + translateY(8) + opacity(0) 强 ease-out 滑入。</summary>
    public static void AnimateToastIn(FrameworkElement target)
    {
        target.Visibility = Visibility.Visible;
        var visual = PrepareVisual(target);
        UpdateCenterPoint(target);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.StopAnimation("Scale");
            visual.Opacity = 1f;
            visual.Scale = Vector3.One;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateEaseOut(compositor);
        var duration = TimeSpan.FromMilliseconds(ToastInMs);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = duration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 8f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = duration;

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.95f, 0.95f, 1f));
        scaleAnim.InsertKeyFrame(1f, Vector3.One, ease);
        scaleAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
        visual.StartAnimation("Scale", scaleAnim);
    }

    /// <summary>底部悬浮 Toast 退出：140ms 快速退出（快于进入），结束后回调隐藏。</summary>
    public static void AnimateToastOut(FrameworkElement target, Action onCompleted)
    {
        var visual = PrepareVisual(target);
        UpdateCenterPoint(target);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = 0f;
            onCompleted();
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateEaseOut(compositor);
        var duration = TimeSpan.FromMilliseconds(ToastOutMs);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, 0f, ease);
        opacityAnim.Duration = duration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(1f, new Vector3(0f, 4f, 0f), ease);
        slideAnim.Duration = duration;

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(1f, new Vector3(0.97f, 0.97f, 1f), ease);
        scaleAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
        visual.StartAnimation("Scale", scaleAnim);

        batch.End();
        batch.Completed += (_, _) =>
        {
            batch.Dispose();
            onCompleted();
        };
    }

    /// <summary>缩放微交互（用于壁纸缩略图内图悬停放大或按钮按压反馈）。</summary>
    public static void AnimateScale(FrameworkElement target, float scale, int durationMs = HoverZoomMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        UpdateCenterPoint(target);

        var targetScale = new Vector3(scale, scale, 1f);
        if (!AnimationsEnabled || durationMs <= 0)
        {
            visual.StopAnimation("Scale");
            visual.Scale = targetScale;
            return;
        }

        var compositor = visual.Compositor;
        var anim = compositor.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(1f, targetScale, CreateEaseOut(compositor));
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        visual.StartAnimation("Scale", anim);
    }
}
