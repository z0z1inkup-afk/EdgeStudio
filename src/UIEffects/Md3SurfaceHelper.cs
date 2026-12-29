using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using PathShape = Microsoft.UI.Xaml.Shapes.Path;

namespace SteamEdgeHide.UIEffects;

/// <summary>
/// Material Design 3 底层视觉基础设施（100% 兼容 Windows 10 19045+）：
/// 1. 三次贝塞尔超椭圆连续圆角（Squircle，平滑系数 0.6）；
/// 2. 基于 Shape.GetAlphaMask() 与双层 DropShadow 的 MD3 弥散阴影；
/// 3. SpringVector3NaturalMotionAnimation 弹簧物理微交互。
/// </summary>
public static class Md3SurfaceHelper
{
    private sealed class SurfaceState
    {
        public required Canvas ShadowHost;
        public required Canvas SurfaceHost;
        public required PathShape SurfacePath;
        public required ContainerVisual ShadowContainer;
        public required SpriteVisual AmbientVisual;
        public required DropShadow AmbientShadow;
        public required SpriteVisual KeyVisual;
        public required DropShadow KeyShadow;
        public FrameworkElement? ClipTarget;
        public CompositionRoundedRectangleGeometry? ClipGeometry;
        public CornerRadius CornerRadius;
        public double Smoothing;
        public double StrokeThickness;
        public double LastWidth = -1;
        public double LastHeight = -1;
        public double LastStrokeThickness = -1;
        public CornerRadius LastCornerRadius;
        public bool EnableHoverElevation;
        public bool IsMajorPanel;
        public bool IsHovered;
        public bool IsDisposed;
        public Brush? IdleFillBrush;
        public Brush? HoverFillBrush;
        public Brush? IdleStrokeBrush;
        public Brush? HoverStrokeBrush;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, SurfaceState> s_surfaceStates = new();

    /// <summary>
    /// 生成基于三次贝塞尔曲线的超椭圆连续圆角几何路径（Squircle）。
    /// </summary>
    public static PathGeometry CreateSquircleGeometry(double width, double height, double radius, double smoothing = 0.6, double inset = 0.0)
        => CreateSquircleGeometry(width, height, new CornerRadius(radius), smoothing, inset);

    /// <summary>
    /// 生成支持独立四角半径的超椭圆连续圆角几何路径（Squircle）。
    /// </summary>
    public static PathGeometry CreateSquircleGeometry(double width, double height, CornerRadius cr, double smoothing = 0.6, double inset = 0.0)
    {
        var geo = new PathGeometry();
        double ox = Math.Max(0.0, inset);
        double oy = ox;
        double effW = width - ox * 2.0;
        double effH = height - oy * 2.0;
        if (effW <= 0.5 || effH <= 0.5 || double.IsNaN(width) || double.IsNaN(height))
            return geo;

        double maxR = Math.Min(effW, effH) * 0.5;
        double s = Math.Clamp(smoothing, 0.0, 1.0);
        // 三次贝塞尔平滑控制系数：0.55228475 为标准圆弧，叠加 smoothing*0.12 实现连续曲率过渡
        double k = 0.55228475 + s * 0.12;
        double ext = 1.0 + s * 0.42;

        double rTL = Math.Clamp(cr.TopLeft - ox, 0.0, maxR);
        double rTR = Math.Clamp(cr.TopRight - ox, 0.0, maxR);
        double rBR = Math.Clamp(cr.BottomRight - ox, 0.0, maxR);
        double rBL = Math.Clamp(cr.BottomLeft - ox, 0.0, maxR);

        // 防止相邻角的延展切入点相互重叠
        static void FitEdge(double edgeLen, double extFactor, ref double r1, ref double r2)
        {
            double need = (r1 + r2) * extFactor;
            if (need > edgeLen && need > 0.001)
            {
                double scale = edgeLen / need;
                r1 *= scale;
                r2 *= scale;
            }
        }

        double pTL_Top = rTL * ext;
        double pTR_Top = rTR * ext;
        double pTR_Right = rTR * ext;
        double pBR_Right = rBR * ext;
        double pBR_Bottom = rBR * ext;
        double pBL_Bottom = rBL * ext;
        double pBL_Left = rBL * ext;
        double pTL_Left = rTL * ext;

        FitEdge(effW, 1.0, ref pTL_Top, ref pTR_Top);
        FitEdge(effH, 1.0, ref pTR_Right, ref pBR_Right);
        FitEdge(effW, 1.0, ref pBR_Bottom, ref pBL_Bottom);
        FitEdge(effH, 1.0, ref pBL_Left, ref pTL_Left);

        double right = ox + effW;
        double bottom = oy + effH;

        var fig = new PathFigure
        {
            IsClosed = true,
            IsFilled = true,
            StartPoint = new Point(ox + pTL_Top, oy)
        };

        // Top edge -> TopRight corner
        fig.Segments.Add(new LineSegment { Point = new Point(right - pTR_Top, oy) });
        if (rTR > 0.25)
        {
            double c1 = pTR_Top * (1.0 - k);
            double c2 = pTR_Right * (1.0 - k);
            fig.Segments.Add(new BezierSegment
            {
                Point1 = new Point(right - c1, oy),
                Point2 = new Point(right, oy + c2),
                Point3 = new Point(right, oy + pTR_Right)
            });
        }
        else
        {
            fig.Segments.Add(new LineSegment { Point = new Point(right, oy) });
        }

        // Right edge -> BottomRight corner
        fig.Segments.Add(new LineSegment { Point = new Point(right, bottom - pBR_Right) });
        if (rBR > 0.25)
        {
            double c1 = pBR_Right * (1.0 - k);
            double c2 = pBR_Bottom * (1.0 - k);
            fig.Segments.Add(new BezierSegment
            {
                Point1 = new Point(right, bottom - c1),
                Point2 = new Point(right - c2, bottom),
                Point3 = new Point(right - pBR_Bottom, bottom)
            });
        }
        else
        {
            fig.Segments.Add(new LineSegment { Point = new Point(right, bottom) });
        }

        // Bottom edge -> BottomLeft corner
        fig.Segments.Add(new LineSegment { Point = new Point(ox + pBL_Bottom, bottom) });
        if (rBL > 0.25)
        {
            double c1 = pBL_Bottom * (1.0 - k);
            double c2 = pBL_Left * (1.0 - k);
            fig.Segments.Add(new BezierSegment
            {
                Point1 = new Point(ox + c1, bottom),
                Point2 = new Point(ox, bottom - c2),
                Point3 = new Point(ox, bottom - pBL_Left)
            });
        }
        else
        {
            fig.Segments.Add(new LineSegment { Point = new Point(ox, bottom) });
        }

        // Left edge -> TopLeft corner
        fig.Segments.Add(new LineSegment { Point = new Point(ox, oy + pTL_Left) });
        if (rTL > 0.25)
        {
            double c1 = pTL_Left * (1.0 - k);
            double c2 = pTL_Top * (1.0 - k);
            fig.Segments.Add(new BezierSegment
            {
                Point1 = new Point(ox, oy + c1),
                Point2 = new Point(ox + c2, oy),
                Point3 = new Point(ox + pTL_Top, oy)
            });
        }
        else
        {
            fig.Segments.Add(new LineSegment { Point = new Point(ox, oy) });
        }

        geo.Figures.Add(fig);
        return geo;
    }

    /// <summary>
    /// 为已有 Grid 容器幂等挂载超椭圆连续圆角表面与 MD3 双层弥散阴影（不占用 Tag 属性）。
    /// </summary>
    public static void AttachToGrid(
        Grid host,
        double cornerRadius = 20,
        Brush? fillBrush = null,
        bool enableHoverElevation = false,
        bool enableSpring = false,
        float hoverLiftY = -2.5f,
        FrameworkElement? clipTarget = null,
        Brush? strokeBrush = null,
        double strokeThickness = 0.0,
        bool isMajorPanel = false,
        Brush? hoverFillBrush = null,
        Brush? hoverStrokeBrush = null)
    {
        var resolvedIdleFill = fillBrush ?? ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        double resolvedStrokeThickness = (strokeBrush != null || hoverStrokeBrush != null) ? Math.Max(0.0, strokeThickness) : 0.0;

        if (s_surfaceStates.TryGetValue(host, out var existing))
        {
            existing.IdleFillBrush = resolvedIdleFill;
            existing.HoverFillBrush = hoverFillBrush;
            existing.IdleStrokeBrush = strokeBrush;
            existing.HoverStrokeBrush = hoverStrokeBrush;
            existing.SurfacePath.Fill = (existing.IsHovered && hoverFillBrush != null) ? hoverFillBrush : resolvedIdleFill;
            existing.SurfacePath.Stroke = (existing.IsHovered && hoverStrokeBrush != null) ? hoverStrokeBrush : strokeBrush;
            existing.SurfacePath.StrokeThickness = resolvedStrokeThickness;
            existing.StrokeThickness = resolvedStrokeThickness;
            existing.IsMajorPanel = isMajorPanel;
            existing.CornerRadius = new CornerRadius(cornerRadius);
            UpdateSurfaceGeometry(host, existing, force: true);
            ApplyShadowOpacities(host, existing, existing.IsHovered, animate: false);
            if (enableSpring)
            {
                AttachSpringInteraction(host, hoverLiftY: hoverLiftY);
            }
            return;
        }

        var hostVisual = ElementCompositionPreview.GetElementVisual(host);
        var compositor = hostVisual.Compositor;

        var pad = host.Padding;
        var negMargin = new Thickness(-pad.Left, -pad.Top, 0, 0);

        var shadowHost = new Canvas
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = negMargin
        };

        var shadowContainer = compositor.CreateContainerVisual();

        var ambientShadow = compositor.CreateDropShadow();
        ambientShadow.Color = Colors.Black;
        ambientShadow.BlurRadius = 6f;
        ambientShadow.Offset = new Vector3(0f, 1f, 0f);

        var ambientVisual = compositor.CreateSpriteVisual();
        ambientVisual.Shadow = ambientShadow;

        var keyShadow = compositor.CreateDropShadow();
        keyShadow.Color = Colors.Black;
        keyShadow.BlurRadius = 18f;
        keyShadow.Offset = new Vector3(0f, 6f, 0f);

        var keyVisual = compositor.CreateSpriteVisual();
        keyVisual.Shadow = keyShadow;

        shadowContainer.Children.InsertAtBottom(keyVisual);
        shadowContainer.Children.InsertAtBottom(ambientVisual);
        ElementCompositionPreview.SetElementChildVisual(shadowHost, shadowContainer);

        var surfacePath = new PathShape
        {
            IsHitTestVisible = false,
            Stretch = Stretch.None,
            Fill = resolvedIdleFill,
            Stroke = strokeBrush,
            StrokeThickness = resolvedStrokeThickness,
            StrokeLineJoin = PenLineJoin.Round
        };

        // 使用独立 Canvas 承载 Path，避免 Path.Data 参与父 Grid Measure 导致 LayoutCycle 与无法收缩
        var surfaceHost = new Canvas
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = negMargin
        };
        surfaceHost.Children.Add(surfacePath);

        CompositionRoundedRectangleGeometry? clipGeo = null;
        if (clipTarget != null)
        {
            var clipVisual = ElementCompositionPreview.GetElementVisual(clipTarget);
            clipGeo = compositor.CreateRoundedRectangleGeometry();
            clipVisual.Clip = compositor.CreateGeometricClip(clipGeo);
        }

        var state = new SurfaceState
        {
            ShadowHost = shadowHost,
            SurfaceHost = surfaceHost,
            SurfacePath = surfacePath,
            ShadowContainer = shadowContainer,
            AmbientVisual = ambientVisual,
            AmbientShadow = ambientShadow,
            KeyVisual = keyVisual,
            KeyShadow = keyShadow,
            ClipTarget = clipTarget,
            ClipGeometry = clipGeo,
            CornerRadius = new CornerRadius(cornerRadius),
            Smoothing = 0.6,
            StrokeThickness = resolvedStrokeThickness,
            EnableHoverElevation = enableHoverElevation,
            IsMajorPanel = isMajorPanel,
            IdleFillBrush = resolvedIdleFill,
            HoverFillBrush = hoverFillBrush,
            IdleStrokeBrush = strokeBrush,
            HoverStrokeBrush = hoverStrokeBrush
        };
        s_surfaceStates.Add(host, state);

        // 插入到最底层，保证不遮挡任何子控件
        host.Children.Insert(0, surfaceHost);
        host.Children.Insert(0, shadowHost);

        ApplyShadowOpacities(host, state, hovered: false, animate: false);

        void OnSizeChanged(object s, SizeChangedEventArgs e) => UpdateSurfaceGeometry(host, state);
        void OnThemeChanged(FrameworkElement s, object args) => ApplyShadowOpacities(host, state, state.IsHovered, animate: false);
        void OnEntered(object s, PointerRoutedEventArgs e)
        {
            if (!state.EnableHoverElevation || state.IsHovered) return;
            state.IsHovered = true;
            if (state.HoverFillBrush != null) state.SurfacePath.Fill = state.HoverFillBrush;
            if (state.HoverStrokeBrush != null) state.SurfacePath.Stroke = state.HoverStrokeBrush;
            ApplyShadowOpacities(host, state, hovered: true, animate: true);
        }
        void OnExited(object s, PointerRoutedEventArgs e)
        {
            if (!state.EnableHoverElevation || !state.IsHovered) return;
            state.IsHovered = false;
            if (state.IdleFillBrush != null) state.SurfacePath.Fill = state.IdleFillBrush;
            state.SurfacePath.Stroke = state.IdleStrokeBrush;
            ApplyShadowOpacities(host, state, hovered: false, animate: true);
        }
        void OnUnloaded(object s, RoutedEventArgs e)
        {
            state.IsDisposed = true;
            host.SizeChanged -= OnSizeChanged;
            host.ActualThemeChanged -= OnThemeChanged;
            if (enableHoverElevation)
            {
                host.PointerEntered -= OnEntered;
                host.PointerExited -= OnExited;
                host.PointerCanceled -= OnExited;
                host.PointerCaptureLost -= OnExited;
            }
            host.Unloaded -= OnUnloaded;
            ElementCompositionPreview.SetElementChildVisual(shadowHost, null);
            host.Children.Remove(shadowHost);
            host.Children.Remove(surfaceHost);
            s_surfaceStates.Remove(host);
        }

        host.SizeChanged += OnSizeChanged;
        host.ActualThemeChanged += OnThemeChanged;
        if (enableHoverElevation)
        {
            host.PointerEntered += OnEntered;
            host.PointerExited += OnExited;
            host.PointerCanceled += OnExited;
            host.PointerCaptureLost += OnExited;
        }
        host.Unloaded += OnUnloaded;

        if (host.ActualWidth > 0 && host.ActualHeight > 0)
        {
            UpdateSurfaceGeometry(host, state);
        }

        if (enableSpring)
        {
            AttachSpringInteraction(host, hoverLiftY: hoverLiftY);
        }
    }

    private static void UpdateSurfaceGeometry(Grid host, SurfaceState state, bool force = false)
    {
        if (state.IsDisposed) return;
        double w = host.ActualWidth;
        double h = host.ActualHeight;
        if (w <= 1 || h <= 1) return;

        var pad = host.Padding;
        var negMargin = new Thickness(-pad.Left, -pad.Top, 0, 0);
        if (state.ShadowHost.Margin != negMargin)
        {
            state.ShadowHost.Margin = negMargin;
            state.SurfaceHost.Margin = negMargin;
        }

        if (!force &&
            Math.Abs(w - state.LastWidth) < 0.25 &&
            Math.Abs(h - state.LastHeight) < 0.25 &&
            Math.Abs(state.StrokeThickness - state.LastStrokeThickness) < 0.01 &&
            state.LastCornerRadius.Equals(state.CornerRadius))
        {
            return;
        }

        state.LastWidth = w;
        state.LastHeight = h;
        state.LastStrokeThickness = state.StrokeThickness;
        state.LastCornerRadius = state.CornerRadius;

        state.SurfacePath.Width = w;
        state.SurfacePath.Height = h;
        state.SurfacePath.Data = CreateSquircleGeometry(w, h, state.CornerRadius, state.Smoothing, inset: state.StrokeThickness * 0.5);

        var size = new Vector2((float)w, (float)h);
        state.ShadowContainer.Size = size;
        state.AmbientVisual.Size = size;
        state.KeyVisual.Size = size;

        var mask = state.SurfacePath.GetAlphaMask();
        state.AmbientShadow.Mask = mask;
        state.KeyShadow.Mask = mask;

        if (state.ClipGeometry != null && state.ClipTarget != null)
        {
            float cw = (float)Math.Max(1.0, state.ClipTarget.ActualWidth > 0 ? state.ClipTarget.ActualWidth : w);
            float ch = (float)Math.Max(1.0, state.ClipTarget.ActualHeight > 0 ? state.ClipTarget.ActualHeight : h);
            float cr = (float)Math.Min(state.CornerRadius.TopLeft, Math.Min(cw, ch) * 0.5f);
            state.ClipGeometry.Size = new Vector2(cw, ch);
            state.ClipGeometry.CornerRadius = new Vector2(cr, cr);
        }
    }

    private static void ApplyShadowOpacities(FrameworkElement host, SurfaceState state, bool hovered, bool animate)
    {
        if (state.IsDisposed) return;
        bool isDark = host.ActualTheme == ElementTheme.Dark;
        Color shadowColor = isDark ? Colors.Black : Color.FromArgb(255, 15, 23, 42);
        state.AmbientShadow.Color = shadowColor;
        state.KeyShadow.Color = shadowColor;

        float targetAmbOp;
        float targetAmbBlur;
        Vector3 targetAmbOffset;
        float targetKeyOp;
        float targetKeyBlur;
        Vector3 targetKeyOffset;

        if (state.IsMajorPanel)
        {
            targetAmbOp = isDark ? 0.24f : 0.11f;
            targetAmbBlur = 10f;
            targetAmbOffset = new Vector3(0f, 2f, 0f);
            targetKeyOp = isDark ? 0.42f : 0.17f;
            targetKeyBlur = 28f;
            targetKeyOffset = new Vector3(0f, 10f, 0f);
        }
        else
        {
            targetAmbOp = isDark ? (hovered ? 0.22f : 0.16f) : (hovered ? 0.09f : 0.05f);
            targetAmbBlur = 6f;
            targetAmbOffset = new Vector3(0f, 1f, 0f);
            targetKeyOp = isDark ? (hovered ? 0.38f : 0.28f) : (hovered ? 0.15f : 0.08f);
            targetKeyBlur = hovered ? 22f : 14f;
            targetKeyOffset = hovered ? new Vector3(0f, 8f, 0f) : new Vector3(0f, 4f, 0f);
        }

        if (!animate || !InteractionMotionHelper.AnimationsEnabled)
        {
            state.AmbientShadow.Opacity = targetAmbOp;
            state.AmbientShadow.BlurRadius = targetAmbBlur;
            state.AmbientShadow.Offset = targetAmbOffset;
            state.KeyShadow.Opacity = targetKeyOp;
            state.KeyShadow.BlurRadius = targetKeyBlur;
            state.KeyShadow.Offset = targetKeyOffset;
            return;
        }

        state.AmbientShadow.BlurRadius = targetAmbBlur;
        state.AmbientShadow.Offset = targetAmbOffset;

        var comp = state.KeyShadow.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));
        var dur = TimeSpan.FromMilliseconds(220);

        var ambOpAnim = comp.CreateScalarKeyFrameAnimation();
        ambOpAnim.InsertKeyFrame(1f, targetAmbOp, ease);
        ambOpAnim.Duration = dur;
        state.AmbientShadow.StartAnimation("Opacity", ambOpAnim);

        var keyOpAnim = comp.CreateScalarKeyFrameAnimation();
        keyOpAnim.InsertKeyFrame(1f, targetKeyOp, ease);
        keyOpAnim.Duration = dur;
        state.KeyShadow.StartAnimation("Opacity", keyOpAnim);

        var blurAnim = comp.CreateScalarKeyFrameAnimation();
        blurAnim.InsertKeyFrame(1f, targetKeyBlur, ease);
        blurAnim.Duration = dur;
        state.KeyShadow.StartAnimation("BlurRadius", blurAnim);

        var offsetAnim = comp.CreateVector3KeyFrameAnimation();
        offsetAnim.InsertKeyFrame(1f, targetKeyOffset, ease);
        offsetAnim.Duration = dur;
        state.KeyShadow.StartAnimation("Offset", offsetAnim);
    }

    /// <summary>
    /// 为交互控件附加轻快弹簧按压微交互（兼容旧调用签名；为消除边缘命中震荡，已禁用外层 Translation 抬升与磁吸偏移，
    /// 统一交由 InteractionMotionHelper 驱动可中断中心点 Scale 弹簧并尊重系统动画开关）。
    /// </summary>
    public static void AttachSpringInteraction(
        FrameworkElement target,
        float hoverLiftY = 0f,
        float pressScale = 0.97f,
        float magnetRange = 0f)
    {
        _ = hoverLiftY;
        _ = magnetRange;
        float resolvedPressScale = target is Panel ? Math.Clamp(pressScale, 0.985f, 0.995f) : Math.Clamp(pressScale, 0.94f, 0.99f);
        InteractionMotionHelper.AttachTactilePressFeedback(
            target,
            hoverScale: 1.0f,
            pressScale: resolvedPressScale);
    }
}
