using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace SteamEdgeHide.UIEffects;

/// <summary>
/// WinUI 3 统一交互跟手性与 Composition 物理动效辅助库（100% 兼容 Win10 1809+ 与 Win11）。
/// 核心约束：
/// 1. 按钮/卡片触感反馈严禁修改外层 Visual.Translation，仅做中心点可中断 Scale 弹簧，杜绝命中边界震荡；
/// 2. 统一监听系统 UISettings.AnimationsEnabled，关闭动画时自动无感降级；
/// 3. 使用 handledEventsToo: true 捕获 Button 内部吞掉的按压/释放事件，并安全处理 Loaded/Unloaded 生命周期。
/// </summary>
public static class InteractionMotionHelper
{
    private const float TactileDampingRatio = 0.82f;
    private static readonly TimeSpan TactilePeriod = TimeSpan.FromMilliseconds(38);
    private const float SlideIndicatorDampingRatio = 0.85f;
    private static readonly TimeSpan SlideIndicatorPeriod = TimeSpan.FromMilliseconds(42);

    private static readonly UISettings? s_uiSettings;
    private static volatile bool s_animationsEnabled = true;

    private static readonly ConditionalWeakTable<UIElement, TactileState> s_tactileStates = new();

    /// <summary>系统“动画效果”开关实时状态（异常或不可用时默认 true）。</summary>
    public static bool AnimationsEnabled => s_animationsEnabled;

    /// <summary>主动同步一次系统“动画效果”状态（用于窗口恢复或系统设置变更兜底）。</summary>
    public static bool RefreshAnimationsEnabled()
    {
        if (s_uiSettings != null)
        {
            try
            {
                s_animationsEnabled = s_uiSettings.AnimationsEnabled;
            }
            catch
            {
                // Keep cached value
            }
        }
        return s_animationsEnabled;
    }

    /// <summary>系统“动画效果”开关变化通知（可能在非 UI 线程触发）。</summary>
    public static event Action<bool>? AnimationsEnabledChanged;

    static InteractionMotionHelper()
    {
        try
        {
            var settings = new UISettings();
            s_animationsEnabled = settings.AnimationsEnabled;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                settings.AnimationsEnabledChanged += OnSystemAnimationsEnabledChanged;
            }
            s_uiSettings = settings;
        }
        catch
        {
            s_animationsEnabled = true;
            s_uiSettings = null;
        }
    }

    [SupportedOSPlatform("windows10.0.19041.0")]
    private static void OnSystemAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args)
    {
        try
        {
            bool next = sender.AnimationsEnabled;
            if (s_animationsEnabled != next)
            {
                s_animationsEnabled = next;
                AnimationsEnabledChanged?.Invoke(next);
            }
        }
        catch
        {
            // Ignore WinRT settings read race
        }
    }

    private sealed class TactileState
    {
        public required UIElement Target;
        public required Visual Visual;
        public required Compositor Compositor;
        public float HoverScale;
        public float PressScale;
        public bool IsHovered;
        public bool IsPressed;
        public bool IsWired;
        public float LastTargetScale = 1f;
        public WeakReference<Window>? OwnerWindowRef;

        public required PointerEventHandler EnteredHandler;
        public required PointerEventHandler ExitedHandler;
        public required PointerEventHandler PressedHandler;
        public required PointerEventHandler ReleasedHandler;
        public required PointerEventHandler CanceledHandler;
        public required PointerEventHandler CaptureLostHandler;
        public SizeChangedEventHandler? SizeChangedHandler;
        public RoutedEventHandler? LoadedHandler;
        public RoutedEventHandler? UnloadedHandler;
        public TypedEventHandler<object, WindowActivatedEventArgs>? WindowActivatedHandler;
    }

    /// <summary>
    /// 为按钮、微舱或交互卡片挂载可中断中心点缩放触感反馈（不修改 Visual.Translation，零命中震荡）。
    /// 支持重复幂等调用，以及列表复用时的 Unloaded/Loaded 自动解绑与重挂载。
    /// </summary>
    public static void AttachTactilePressFeedback(
        UIElement target,
        float hoverScale = 1.0f,
        float pressScale = 0.97f,
        Window? ownerWindow = null)
    {
        float clampedHover = Math.Clamp(hoverScale, 1.0f, 1.03f);
        float clampedPress = Math.Clamp(pressScale, 0.92f, 0.995f);

        if (s_tactileStates.TryGetValue(target, out var existing))
        {
            existing.HoverScale = clampedHover;
            existing.PressScale = clampedPress;
            if (ownerWindow != null)
            {
                RebindOwnerWindow(existing, ownerWindow);
            }
            if (!existing.IsWired)
            {
                WireTactileHandlers(existing);
            }
            UpdateCenterPoint(existing);
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(target);
        var compositor = visual.Compositor;

        TactileState state = null!;
        state = new TactileState
        {
            Target = target,
            Visual = visual,
            Compositor = compositor,
            HoverScale = clampedHover,
            PressScale = clampedPress,
            EnteredHandler = (_, _) =>
            {
                state.IsHovered = true;
                if (!state.IsPressed)
                {
                    ApplyScaleTarget(state, state.HoverScale);
                }
            },
            ExitedHandler = (_, _) =>
            {
                state.IsHovered = false;
                state.IsPressed = false;
                ApplyScaleTarget(state, 1f);
            },
            PressedHandler = (_, e) =>
            {
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
                {
                    var props = e.GetCurrentPoint(target).Properties;
                    if (!props.IsLeftButtonPressed)
                        return;
                }
                state.IsPressed = true;
                ApplyScaleTarget(state, state.PressScale);
            },
            ReleasedHandler = (_, _) =>
            {
                if (!state.IsPressed) return;
                state.IsPressed = false;
                ApplyScaleTarget(state, state.IsHovered ? state.HoverScale : 1f);
            },
            CanceledHandler = (_, _) =>
            {
                state.IsHovered = false;
                state.IsPressed = false;
                ApplyScaleTarget(state, 1f);
            },
            CaptureLostHandler = (_, _) =>
            {
                if (!state.IsPressed) return;
                state.IsPressed = false;
                ApplyScaleTarget(state, state.IsHovered ? state.HoverScale : 1f);
            }
        };

        if (target is FrameworkElement fe)
        {
            state.SizeChangedHandler = (_, _) => UpdateCenterPoint(state);
            state.LoadedHandler = (_, _) =>
            {
                if (!state.IsWired)
                {
                    WireTactileHandlers(state);
                }
                UpdateCenterPoint(state);
            };
            state.UnloadedHandler = (_, _) =>
            {
                UnwireTactileHandlers(state);
                ResetScaleImmediate(state);
            };
            fe.Loaded += state.LoadedHandler;
            fe.Unloaded += state.UnloadedHandler;
        }

        s_tactileStates.Add(target, state);

        if (ownerWindow != null)
        {
            RebindOwnerWindow(state, ownerWindow);
        }

        WireTactileHandlers(state);
        UpdateCenterPoint(state);
    }

    /// <summary>
    /// 主动复位目标控件的悬停/按压缩放态（如浮窗隐藏时防止状态残留）。
    /// </summary>
    public static void ResetTactileState(UIElement target)
    {
        if (s_tactileStates.TryGetValue(target, out var state))
        {
            ResetScaleImmediate(state);
        }
    }

    /// <summary>
    /// 浮窗弹出微位移淡入过渡（±8px Translation.Y + Opacity 0→1，150ms CubicBezier）。
    /// </summary>
    public static void AnimateFlyoutEntrance(UIElement rootElement, bool fromBottom = true)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(rootElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(rootElement);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1f;
            return;
        }

        var comp = visual.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
        var duration = TimeSpan.FromMilliseconds(150);
        float startY = fromBottom ? 8f : -8f;

        var transAnim = comp.CreateVector3KeyFrameAnimation();
        transAnim.InsertKeyFrame(0f, new Vector3(0f, startY, 0f));
        transAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        transAnim.Duration = duration;

        var opAnim = comp.CreateScalarKeyFrameAnimation();
        opAnim.InsertKeyFrame(0f, 0f);
        opAnim.InsertKeyFrame(1f, 1f, ease);
        opAnim.Duration = duration;

        visual.StartAnimation("Translation", transAnim);
        visual.StartAnimation("Opacity", opAnim);
    }

    /// <summary>
    /// 列表项轻量交错入场动画（前 maxItems 项依次延迟 stepMs 毫秒，4px 微位移 + 淡入）。
    /// </summary>
    public static void AnimateStaggeredItems(IEnumerable<UIElement> items, int maxItems = 8, int stepMs = 22)
    {
        bool animate = AnimationsEnabled;
        int limit = Math.Max(0, maxItems);
        int delayStep = Math.Max(0, stepMs);
        int index = 0;

        foreach (var item in items)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(item, true);
            var visual = ElementCompositionPreview.GetElementVisual(item);

            if (!animate || index >= limit)
            {
                visual.StopAnimation("Translation");
                visual.StopAnimation("Opacity");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = 1f;
                index++;
                continue;
            }

            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
            var delay = TimeSpan.FromMilliseconds(index * delayStep);

            var transAnim = comp.CreateVector3KeyFrameAnimation();
            transAnim.InsertKeyFrame(0f, new Vector3(0f, 4f, 0f));
            transAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
            transAnim.Duration = TimeSpan.FromMilliseconds(160);
            transAnim.DelayTime = delay;
            transAnim.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var opAnim = comp.CreateScalarKeyFrameAnimation();
            opAnim.InsertKeyFrame(0f, 0f);
            opAnim.InsertKeyFrame(1f, 1f, ease);
            opAnim.Duration = TimeSpan.FromMilliseconds(150);
            opAnim.DelayTime = delay;
            opAnim.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation", transAnim);
            visual.StartAnimation("Opacity", opAnim);
            index++;
        }
    }

    /// <summary>
    /// 分段控件 / Tab 物理滑动指示条驱动（~180ms 轻快可中断弹簧，关闭动画时瞬切）。
    /// </summary>
    public static void AnimateSlideIndicator(UIElement indicator, float targetX, bool immediate = false)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(indicator, true);
        var visual = ElementCompositionPreview.GetElementVisual(indicator);

        if (immediate || !AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", new Vector3(targetX, 0f, 0f));
            return;
        }

        var anim = visual.Compositor.CreateSpringVector3Animation();
        anim.DampingRatio = SlideIndicatorDampingRatio;
        anim.Period = SlideIndicatorPeriod;
        anim.FinalValue = new Vector3(targetX, 0f, 0f);
        visual.StartAnimation("Translation", anim);
    }

    /// <summary>
    /// 折叠面板箭头图标平滑旋转（0° ↔ 180°，160ms CubicBezier）。
    /// </summary>
    public static void AnimateChevronRotation(UIElement chevron, bool expanded, bool immediate = false)
    {
        var visual = ElementCompositionPreview.GetElementVisual(chevron);
        var sz = chevron.ActualSize;
        if (sz.X > 0f && sz.Y > 0f)
        {
            visual.CenterPoint = new Vector3(sz.X * 0.5f, sz.Y * 0.5f, 0f);
        }
        else if (chevron is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
        {
            visual.CenterPoint = new Vector3((float)fe.ActualWidth * 0.5f, (float)fe.ActualHeight * 0.5f, 0f);
        }

        float targetDeg = expanded ? 180f : 0f;
        if (immediate || !AnimationsEnabled)
        {
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = targetDeg;
            return;
        }

        var comp = visual.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
        var anim = comp.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(1f, targetDeg, ease);
        anim.Duration = TimeSpan.FromMilliseconds(160);
        visual.StartAnimation("RotationAngleInDegrees", anim);
    }

    /// <summary>
    /// 设置区 / 折叠区展开时的轻量淡入与 4px 微位移过渡。
    /// </summary>
    public static void AnimateSectionReveal(UIElement section)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(section, true);
        var visual = ElementCompositionPreview.GetElementVisual(section);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1f;
            return;
        }

        var comp = visual.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
        var dur = TimeSpan.FromMilliseconds(150);

        var transAnim = comp.CreateVector3KeyFrameAnimation();
        transAnim.InsertKeyFrame(0f, new Vector3(0f, -4f, 0f));
        transAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        transAnim.Duration = dur;

        var opAnim = comp.CreateScalarKeyFrameAnimation();
        opAnim.InsertKeyFrame(0f, 0f);
        opAnim.InsertKeyFrame(1f, 1f, ease);
        opAnim.Duration = dur;

        visual.StartAnimation("Translation", transAnim);
        visual.StartAnimation("Opacity", opAnim);
    }

    private static void WireTactileHandlers(TactileState state)
    {
        if (state.IsWired) return;
        state.IsWired = true;

        var target = state.Target;
        target.AddHandler(UIElement.PointerEnteredEvent, state.EnteredHandler, handledEventsToo: true);
        target.AddHandler(UIElement.PointerExitedEvent, state.ExitedHandler, handledEventsToo: true);
        target.AddHandler(UIElement.PointerPressedEvent, state.PressedHandler, handledEventsToo: true);
        target.AddHandler(UIElement.PointerReleasedEvent, state.ReleasedHandler, handledEventsToo: true);
        target.AddHandler(UIElement.PointerCanceledEvent, state.CanceledHandler, handledEventsToo: true);
        target.AddHandler(UIElement.PointerCaptureLostEvent, state.CaptureLostHandler, handledEventsToo: true);

        if (target is FrameworkElement fe && state.SizeChangedHandler != null)
        {
            fe.SizeChanged += state.SizeChangedHandler;
        }

        if (state.OwnerWindowRef != null &&
            state.OwnerWindowRef.TryGetTarget(out var wnd) &&
            state.WindowActivatedHandler != null)
        {
            wnd.Activated += state.WindowActivatedHandler;
        }
    }

    private static void UnwireTactileHandlers(TactileState state)
    {
        if (!state.IsWired) return;
        state.IsWired = false;

        var target = state.Target;
        target.RemoveHandler(UIElement.PointerEnteredEvent, state.EnteredHandler);
        target.RemoveHandler(UIElement.PointerExitedEvent, state.ExitedHandler);
        target.RemoveHandler(UIElement.PointerPressedEvent, state.PressedHandler);
        target.RemoveHandler(UIElement.PointerReleasedEvent, state.ReleasedHandler);
        target.RemoveHandler(UIElement.PointerCanceledEvent, state.CanceledHandler);
        target.RemoveHandler(UIElement.PointerCaptureLostEvent, state.CaptureLostHandler);

        if (target is FrameworkElement fe && state.SizeChangedHandler != null)
        {
            fe.SizeChanged -= state.SizeChangedHandler;
        }

        if (state.OwnerWindowRef != null &&
            state.OwnerWindowRef.TryGetTarget(out var wnd) &&
            state.WindowActivatedHandler != null)
        {
            wnd.Activated -= state.WindowActivatedHandler;
        }
    }

    private static void RebindOwnerWindow(TactileState state, Window ownerWindow)
    {
        if (state.OwnerWindowRef != null &&
            state.OwnerWindowRef.TryGetTarget(out var prevWnd))
        {
            if (ReferenceEquals(prevWnd, ownerWindow))
                return;

            if (state.IsWired && state.WindowActivatedHandler != null)
            {
                prevWnd.Activated -= state.WindowActivatedHandler;
            }
        }

        state.OwnerWindowRef = new WeakReference<Window>(ownerWindow);
        state.WindowActivatedHandler ??= (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                ResetScaleImmediate(state);
            }
        };

        if (state.IsWired)
        {
            ownerWindow.Activated += state.WindowActivatedHandler;
        }
    }

    private static void UpdateCenterPoint(TactileState state)
    {
        var sz = state.Target.ActualSize;
        if (sz.X > 0.5f && sz.Y > 0.5f)
        {
            state.Visual.CenterPoint = new Vector3(sz.X * 0.5f, sz.Y * 0.5f, 0f);
            return;
        }

        if (state.Target is FrameworkElement fe && fe.ActualWidth > 0.5 && fe.ActualHeight > 0.5)
        {
            state.Visual.CenterPoint = new Vector3((float)fe.ActualWidth * 0.5f, (float)fe.ActualHeight * 0.5f, 0f);
        }
    }

    private static void ApplyScaleTarget(TactileState state, float targetScale)
    {
        if (!AnimationsEnabled)
        {
            if (MathF.Abs(state.LastTargetScale - 1f) > 0.0001f || state.Visual.Scale != Vector3.One)
            {
                state.Visual.StopAnimation("Scale");
                state.Visual.Scale = Vector3.One;
                state.LastTargetScale = 1f;
            }
            return;
        }

        if (MathF.Abs(state.LastTargetScale - targetScale) < 0.0005f)
            return;

        state.LastTargetScale = targetScale;
        UpdateCenterPoint(state);

        var anim = state.Compositor.CreateSpringVector3Animation();
        anim.DampingRatio = TactileDampingRatio;
        anim.Period = TactilePeriod;
        anim.FinalValue = new Vector3(targetScale, targetScale, 1f);
        state.Visual.StartAnimation("Scale", anim);
    }

    private static void ResetScaleImmediate(TactileState state)
    {
        state.IsHovered = false;
        state.IsPressed = false;
        state.LastTargetScale = 1f;
        state.Visual.StopAnimation("Scale");
        state.Visual.Scale = Vector3.One;
    }
}
