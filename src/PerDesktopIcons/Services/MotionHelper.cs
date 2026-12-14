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
    public const int ToastInMs = 160;
    public const int ToastOutMs = 120;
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

    /// <summary>按导航顺序从右或左轻滑入场，重访时打断上一次动画。</summary>
    public static void AnimatePeerEnter(UIElement target, bool forward)
    {
        var visual = PrepareVisual(target);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        if (!AnimationsEnabled)
        {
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
        slideAnim.InsertKeyFrame(0f, new Vector3(forward ? 8f : -8f, 0f, 0f));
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

    /// <summary>首次显示轻微上移并淡入，打断淡出时沿用当前透明度与位置。</summary>
    public static void AnimateToastIn(FrameworkElement target)
    {
        var fromHidden = target.Visibility == Visibility.Collapsed;
        target.Visibility = Visibility.Visible;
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
        var duration = TimeSpan.FromMilliseconds(fromHidden ? ToastInMs : MicroMs);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        if (fromHidden)
        {
            opacityAnim.InsertKeyFrame(0f, 0f);
            slideAnim.InsertKeyFrame(0f, new Vector3(0f, 4f, 0f));
        }
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = duration;
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
    }

    /// <summary>底部提示条原地淡出，结束后由调用方检查消息是否仍然有效。</summary>
    public static void AnimateToastOut(FrameworkElement target, Action onCompleted)
    {
        var visual = PrepareVisual(target);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 0f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            onCompleted();
            return;
        }

        var compositor = visual.Compositor;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            batch.Dispose();
            onCompleted();
        };
        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, 0f, CreateEaseOut(compositor));
        opacityAnim.Duration = TimeSpan.FromMilliseconds(ToastOutMs);
        visual.StartAnimation("Opacity", opacityAnim);
        batch.End();
    }

    /// <summary>缩放微交互（用于壁纸缩略图内图悬停放大或按钮按压反馈）。</summary>
    public static void AnimateScale(FrameworkElement target, float scale, int durationMs = HoverZoomMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        UpdateCenterPoint(target);

        var enabled = AnimationsEnabled;
        var targetScale = enabled ? new Vector3(scale, scale, 1f) : Vector3.One;
        if (!enabled || durationMs <= 0)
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
