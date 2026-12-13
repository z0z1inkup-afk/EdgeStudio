using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;
using Windows.UI;

namespace SteamEdgeHide.UIEffects;

internal enum OrganicParticleKind
{
    SmallDot,
    MediumDot,
    LargeDot,
    MicroCapsule
}

internal readonly record struct OrganicParticleSample(
    float X,
    float Y,
    float Width,
    float Height,
    float RotationDegrees,
    OrganicParticleKind Kind);

internal readonly record struct ChipPlacement(float X, float Y);

/// <summary>
/// Bridson 泊松圆盘采样器（严禁规则网格），生成互不重叠、自然有机分布的粒子与悬浮胶囊坐标。
/// </summary>
internal static class BridsonPoissonDiskSampler
{
    public static List<OrganicParticleSample> Generate(
        float width,
        float height,
        float minDistance,
        int maxAttempts = 30,
        int seed = 2026,
        bool edgeFade = true)
    {
        var result = new List<OrganicParticleSample>();
        if (width < minDistance || height < minDistance || minDistance <= 4f)
            return result;

        var rng = new Random(seed);
        float cellSize = minDistance / MathF.Sqrt(2f);
        int cols = Math.Max(1, (int)MathF.Ceiling(width / cellSize));
        int rows = Math.Max(1, (int)MathF.Ceiling(height / cellSize));
        var grid = new int[cols * rows];
        Array.Fill(grid, -1);

        var points = new List<Vector2>();
        var active = new List<int>();

        // 优先在画布中内区取首个种子，避免起点卡边
        var first = new Vector2(
            width * (0.25f + (float)rng.NextDouble() * 0.5f),
            height * (0.25f + (float)rng.NextDouble() * 0.5f));
        points.Add(first);
        active.Add(0);
        grid[GridIndex(first.X, first.Y, cellSize, cols, rows)] = 0;

        while (active.Count > 0)
        {
            int activePick = rng.Next(active.Count);
            int pIdx = active[activePick];
            Vector2 center = points[pIdx];
            bool found = false;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
                float radius = minDistance * (1.0f + (float)rng.NextDouble());
                float cx = center.X + MathF.Cos(angle) * radius;
                float cy = center.Y + MathF.Sin(angle) * radius;

                if (cx < 20f || cx > width - 20f || cy < 20f || cy > height - 20f)
                    continue;

                if (!IsFarEnough(points, grid, cols, rows, cellSize, minDistance, cx, cy))
                    continue;

                int newIdx = points.Count;
                points.Add(new Vector2(cx, cy));
                active.Add(newIdx);
                grid[GridIndex(cx, cy, cellSize, cols, rows)] = newIdx;
                found = true;
                break;
            }

            if (!found)
            {
                active.RemoveAt(activePick);
            }
        }

        // 叠加轻微 Jitter 与边缘渐疏，产生自然呼吸感
        foreach (var pt in points)
        {
            float nx = MathF.Abs((pt.X / width) - 0.5f) * 2f;
            float ny = MathF.Abs((pt.Y / height) - 0.5f) * 2f;
            float edgeDist = MathF.Max(nx, ny);
            if (edgeFade && edgeDist > 0.76f && rng.NextDouble() < (edgeDist - 0.72f) * 1.45f)
                continue;

            float jx = Math.Clamp(pt.X + ((float)rng.NextDouble() - 0.5f) * minDistance * 0.14f, 16f, width - 16f);
            float jy = Math.Clamp(pt.Y + ((float)rng.NextDouble() - 0.5f) * minDistance * 0.14f, 16f, height - 16f);

            double roll = rng.NextDouble();
            OrganicParticleKind kind;
            float pw, ph, rot = 0f;
            if (roll < 0.30)
            {
                kind = OrganicParticleKind.SmallDot;
                pw = ph = 4.5f;
            }
            else if (roll < 0.62)
            {
                kind = OrganicParticleKind.MediumDot;
                pw = ph = 10.5f;
            }
            else if (roll < 0.78)
            {
                kind = OrganicParticleKind.LargeDot;
                pw = ph = 17f;
            }
            else
            {
                kind = OrganicParticleKind.MicroCapsule;
                pw = 24f;
                ph = 11f;
                rot = ((float)rng.NextDouble() - 0.5f) * 70f;
            }

            result.Add(new OrganicParticleSample(jx, jy, pw, ph, rot, kind));
        }

        return result;
    }

    /// <summary>
    /// 为互不重叠、错落有致的悬浮胶囊（如已隐藏托盘软件）计算泊松圆盘有机坐标。
    /// </summary>
    public static (List<ChipPlacement> Placements, float TotalHeight) GenerateChipLayout(
        float canvasWidth,
        IReadOnlyList<(float Width, float Height)> chipSizes,
        float minGap = 14f,
        float padding = 16f,
        int seed = 7331)
    {
        var placements = new List<ChipPlacement>(chipSizes.Count);
        if (chipSizes.Count == 0 || canvasWidth <= padding * 2f + 40f)
            return (placements, Math.Max(92f, padding * 2f + 44f));

        var rng = new Random(seed);
        float maxH = 0f;
        var placedRects = new List<(float X, float Y, float W, float H)>(chipSizes.Count);

        // 估算画布起始高度，并在需要时自然向下扩展
        float estHeight = Math.Max(118f, chipSizes.Count * 30f + padding * 2f);

        for (int i = 0; i < chipSizes.Count; i++)
        {
            var (cw, ch) = chipSizes[i];
            float usableW = Math.Max(20f, canvasWidth - padding * 2f - cw);

            bool placed = false;
            float bestX = padding;
            float bestY = padding;

            for (int expand = 0; expand < 4 && !placed; expand++)
            {
                float curH = estHeight + expand * 54f;
                float usableH = Math.Max(20f, curH - padding * 2f - ch);

                // 基于已有胶囊做环形候选采样（Bridson 思想）+ 随机泊松尝试
                int totalAttempts = 48;
                for (int a = 0; a < totalAttempts; a++)
                {
                    float cx, cy;
                    if (placedRects.Count > 0 && a < 32)
                    {
                        var anchor = placedRects[rng.Next(placedRects.Count)];
                        float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
                        float distX = (anchor.W + cw) * 0.5f + minGap + (float)rng.NextDouble() * 34f;
                        float distY = (anchor.H + ch) * 0.5f + minGap + (float)rng.NextDouble() * 24f;
                        cx = anchor.X + anchor.W * 0.5f + MathF.Cos(angle) * distX - cw * 0.5f;
                        cy = anchor.Y + anchor.H * 0.5f + MathF.Sin(angle) * distY - ch * 0.5f;
                    }
                    else
                    {
                        cx = padding + (float)rng.NextDouble() * usableW;
                        cy = padding + (float)rng.NextDouble() * usableH;
                    }

                    cx = Math.Clamp(cx, padding, padding + usableW);
                    cy = Math.Clamp(cy, padding, padding + usableH);

                    if (!OverlapsAny(placedRects, cx, cy, cw, ch, minGap))
                    {
                        bestX = cx;
                        bestY = cy;
                        placed = true;
                        break;
                    }
                }
            }

            if (!placed)
            {
                // 确定性兜底：紧接当前最低行向下错位排列，确保永不重叠
                bestX = padding + (float)(rng.NextDouble() * Math.Min(40f, usableW));
                bestY = maxH > 0 ? maxH + minGap : padding;
            }

            placedRects.Add((bestX, bestY, cw, ch));
            placements.Add(new ChipPlacement(bestX, bestY));
            maxH = Math.Max(maxH, bestY + ch);
        }

        return (placements, Math.Max(108f, maxH + padding));
    }

    private static bool OverlapsAny(
        List<(float X, float Y, float W, float H)> rects,
        float x,
        float y,
        float w,
        float h,
        float gap)
    {
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            if (x < r.X + r.W + gap &&
                x + w + gap > r.X &&
                y < r.Y + r.H + gap &&
                y + h + gap > r.Y)
            {
                return true;
            }
        }
        return false;
    }

    private static int GridIndex(float x, float y, float cellSize, int cols, int rows)
    {
        int gx = Math.Clamp((int)(x / cellSize), 0, cols - 1);
        int gy = Math.Clamp((int)(y / cellSize), 0, rows - 1);
        return gy * cols + gx;
    }

    private static bool IsFarEnough(
        List<Vector2> points,
        int[] grid,
        int cols,
        int rows,
        float cellSize,
        float minDist,
        float cx,
        float cy)
    {
        int gx = Math.Clamp((int)(cx / cellSize), 0, cols - 1);
        int gy = Math.Clamp((int)(cy / cellSize), 0, rows - 1);
        float minDistSq = minDist * minDist;

        for (int yy = Math.Max(0, gy - 2); yy <= Math.Min(rows - 1, gy + 2); yy++)
        {
            for (int xx = Math.Max(0, gx - 2); xx <= Math.Min(cols - 1, gx + 2); xx++)
            {
                int idx = grid[yy * cols + xx];
                if (idx < 0) continue;
                var p = points[idx];
                float dx = p.X - cx;
                float dy = p.Y - cy;
                if (dx * dx + dy * dy < minDistSq)
                    return false;
            }
        }
        return true;
    }
}

/// <summary>
/// 泊松圆盘有机粒子场背景画布：
/// - Bridson 采样生成非规则有机粒子；
/// - GPU Composition 正弦波呼吸漂浮 + 120px 鼠标磁吸/水波互动；
/// - 联动 AppIconColorExtractor 主色调平滑呼吸渐变；
/// - 窗口隐藏或最小化时彻底停止动画，后台 CPU/GPU 占用 0%。
/// </summary>
public sealed class PoissonParticleCanvas : Grid
{
    public static readonly Color[] DefaultPaletteColors =
    [
        Color.FromArgb(255, 37, 99, 235),   // 深邃蓝 #2563EB (主冷色)
        Color.FromArgb(255, 124, 58, 237),  // 电光紫 #7C3AED (过渡色)
        Color.FromArgb(255, 225, 29, 72),   // 珊瑚红 #E11D48 (视觉焦点)
        Color.FromArgb(255, 245, 158, 11)   // 暖琥珀 #F59E0B (高亮尾音)
    ];

    private static readonly int[] s_colorMixSequence = [0, 1, 2, 0, 3, 1, 0, 2, 1, 3, 0, 2, 1, 0, 3, 2];

    private sealed class ParticleNode
    {
        public required ContainerVisual OuterVisual;
        public required ShapeVisual InnerShape;
        public required CompositionColorBrush Brush;
        public required ScalarKeyFrameAnimation FloatAnimation;
        public required Vector2 Anchor;
        public required float PhaseWeight;
        public required OrganicParticleKind Kind;
        public bool IsDisplaced;
    }

    private readonly ContainerVisual _rootContainer;
    private readonly Compositor _compositor;
    private readonly SpringVector3NaturalMotionAnimation _pointerSpring;
    private readonly List<ParticleNode> _nodes = [];
    private List<Color> _palette = [.. DefaultPaletteColors];
    private string _paletteSignature = string.Empty;
    private bool _isDark;
    private bool _requestedActive;
    private bool _animationsActive;
    private double _lastBuildWidth;
    private double _lastBuildHeight;
    private long _lastPointerTick;
    private bool _isUnloaded;

    public PoissonParticleCanvas()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var hostVisual = ElementCompositionPreview.GetElementVisual(this);
        _compositor = hostVisual.Compositor;
        _pointerSpring = _compositor.CreateSpringVector3Animation();
        _pointerSpring.DampingRatio = 0.72f;
        _rootContainer = _compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(this, _rootContainer);

        SizeChanged += OnCanvasSizeChanged;
        Unloaded += OnCanvasUnloaded;
        InteractionMotionHelper.AnimationsEnabledChanged += OnSystemAnimationsEnabledChanged;
    }

    private void OnSystemAnimationsEnabledChanged(bool enabled)
    {
        if (_isUnloaded) return;
        DispatcherQueue?.TryEnqueue(ApplyEffectiveAnimationState);
    }

    private void ApplyEffectiveAnimationState()
    {
        bool targetActive = !_isUnloaded && _requestedActive && InteractionMotionHelper.AnimationsEnabled;
        if (_animationsActive == targetActive) return;
        _animationsActive = targetActive;

        foreach (var node in _nodes)
        {
            if (targetActive)
            {
                node.InnerShape.StartAnimation("Offset.Y", node.FloatAnimation);
            }
            else
            {
                node.InnerShape.StopAnimation("Offset.Y");
                node.OuterVisual.StopAnimation("Offset");
                node.OuterVisual.Offset = new Vector3(node.Anchor.X, node.Anchor.Y, 0f);
                node.IsDisplaced = false;
            }
        }
    }

    public void UpdatePalette(IReadOnlyList<Color> sourceColors, bool isDark)
    {
        var rawList = sourceColors.Count > 0 ? sourceColors : DefaultPaletteColors;
        string sig = $"{isDark}:" + string.Join("|", rawList.Select(c => $"{c.A},{c.R},{c.G},{c.B}"));
        if (string.Equals(sig, _paletteSignature, StringComparison.Ordinal))
            return;

        _paletteSignature = sig;
        _palette = [.. rawList];
        _isDark = isDark;

        if (_nodes.Count == 0) return;

        var ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f));
        for (int i = 0; i < _nodes.Count; i++)
        {
            var raw = _palette[s_colorMixSequence[i % s_colorMixSequence.Length] % _palette.Count];
            var targetColor = SoftenParticleColor(raw, isDark, i, _nodes[i].Kind);
            if (_animationsActive)
            {
                var anim = _compositor.CreateColorKeyFrameAnimation();
                anim.InsertKeyFrame(1f, targetColor, ease);
                anim.Duration = TimeSpan.FromMilliseconds(900);
                _nodes[i].Brush.StartAnimation("Color", anim);
            }
            else
            {
                _nodes[i].Brush.Color = targetColor;
            }
        }
    }

    public void SetAnimationsActive(bool active)
    {
        _requestedActive = active;
        ApplyEffectiveAnimationState();
    }

    public void HandlePointerMoved(Point pt)
    {
        if (!_animationsActive || _nodes.Count == 0) return;

        long now = Environment.TickCount64;
        if (now - _lastPointerTick < 28) return;
        _lastPointerTick = now;

        const float maxRadius = 150f;
        const float maxRadiusSq = maxRadius * maxRadius;
        float mx = (float)pt.X;
        float my = (float)pt.Y;

        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            float dx = node.Anchor.X - mx;
            float dy = node.Anchor.Y - my;
            float distSq = dx * dx + dy * dy;

            if (distSq < maxRadiusSq && distSq > 1f)
            {
                float dist = MathF.Sqrt(distSq);
                float falloff = 1f - dist / maxRadius;
                float strength = falloff * falloff * 18.0f;
                // 交替微磁吸/水波排斥，形成灵动的有机呼吸感
                float dir = node.PhaseWeight > 0.4f ? 1f : -0.65f;
                Vector3 target = new(
                    node.Anchor.X + dx / dist * strength * dir,
                    node.Anchor.Y + dy / dist * strength * dir,
                    0f);

                _pointerSpring.Period = TimeSpan.FromMilliseconds(55);
                _pointerSpring.FinalValue = target;
                node.OuterVisual.StartAnimation("Offset", _pointerSpring);
                node.IsDisplaced = true;
            }
            else if (node.IsDisplaced)
            {
                ResetNodeTranslation(node);
            }
        }
    }

    public void HandlePointerExited()
    {
        if (_nodes.Count == 0) return;
        foreach (var node in _nodes)
        {
            if (node.IsDisplaced)
            {
                ResetNodeTranslation(node);
            }
        }
    }

    private void ResetNodeTranslation(ParticleNode node)
    {
        node.IsDisplaced = false;
        var anchor = new Vector3(node.Anchor.X, node.Anchor.Y, 0f);
        if (!_animationsActive)
        {
            node.OuterVisual.StopAnimation("Offset");
            node.OuterVisual.Offset = anchor;
            return;
        }

        _pointerSpring.Period = TimeSpan.FromMilliseconds(60);
        _pointerSpring.FinalValue = anchor;
        node.OuterVisual.StartAnimation("Offset", _pointerSpring);
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isUnloaded) return;
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 120 || h < 120) return;

        if (Math.Abs(w - _lastBuildWidth) < 28 && Math.Abs(h - _lastBuildHeight) < 28 && _nodes.Count > 0)
            return;

        _lastBuildWidth = w;
        _lastBuildHeight = h;
        RebuildParticles((float)w, (float)h);
    }

    private void OnCanvasUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        InteractionMotionHelper.AnimationsEnabledChanged -= OnSystemAnimationsEnabledChanged;
        SetAnimationsActive(false);
        SizeChanged -= OnCanvasSizeChanged;
        Unloaded -= OnCanvasUnloaded;
    }

    private void RebuildParticles(float width, float height)
    {
        foreach (var node in _nodes)
        {
            node.InnerShape.StopAnimation("Offset.Y");
            node.OuterVisual.StopAnimation("Offset");
        }
        _nodes.Clear();
        _rootContainer.Children.RemoveAll();
        _rootContainer.Size = new Vector2(width, height);

        // 自适应间距，确保大小反差粒子在留白与边缘区域自然铺陈且互不重叠
        float area = width * height;
        float minDist = Math.Clamp(MathF.Sqrt(area / 72f), 68f, 114f);
        var samples = BridsonPoissonDiskSampler.Generate(width, height, minDist, maxAttempts: 30, seed: 2026, edgeFade: false);
        if (samples.Count > 68)
        {
            samples.RemoveRange(68, samples.Count - 68);
        }

        var rng = new Random(9012);
        var sineEase = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0.05f), new Vector2(0.55f, 0.95f));

        for (int i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var outer = _compositor.CreateContainerVisual();
            outer.Offset = new Vector3(sample.X, sample.Y, 0f);

            // 预留外接旋转安全画框，防止旋转胶囊被 ShapeVisual 边界裁剪
            float box = MathF.Ceiling(MathF.Sqrt(sample.Width * sample.Width + sample.Height * sample.Height)) + 4f;
            float baseOffsetX = -box * 0.5f;
            float baseOffsetY = -box * 0.5f;

            var shapeVisual = _compositor.CreateShapeVisual();
            shapeVisual.Size = new Vector2(box, box);
            shapeVisual.Offset = new Vector3(baseOffsetX, baseOffsetY, 0f);

            var rawColor = _palette[s_colorMixSequence[i % s_colorMixSequence.Length] % _palette.Count];
            var color = SoftenParticleColor(rawColor, _isDark, i, sample.Kind);
            var brush = _compositor.CreateColorBrush(color);

            CompositionGeometry geo;
            if (sample.Kind == OrganicParticleKind.MicroCapsule)
            {
                var rrect = _compositor.CreateRoundedRectangleGeometry();
                rrect.Size = new Vector2(sample.Width, sample.Height);
                rrect.Offset = new Vector2((box - sample.Width) * 0.5f, (box - sample.Height) * 0.5f);
                rrect.CornerRadius = new Vector2(sample.Height * 0.5f, sample.Height * 0.5f);
                geo = rrect;
            }
            else
            {
                var ellipse = _compositor.CreateEllipseGeometry();
                ellipse.Radius = new Vector2(sample.Width * 0.5f, sample.Height * 0.5f);
                ellipse.Center = new Vector2(box * 0.5f, box * 0.5f);
                geo = ellipse;
            }

            var spriteShape = _compositor.CreateSpriteShape(geo);
            spriteShape.FillBrush = brush;
            if (Math.Abs(sample.RotationDegrees) > 0.1f)
            {
                spriteShape.CenterPoint = new Vector2(box * 0.5f, box * 0.5f);
                spriteShape.RotationAngleInDegrees = sample.RotationDegrees;
            }

            shapeVisual.Shapes.Add(spriteShape);
            outer.Children.InsertAtTop(shapeVisual);
            _rootContainer.Children.InsertAtTop(outer);

            float amp = 2.5f + (float)rng.NextDouble() * 2.5f; // 2.5px ~ 5.0px
            double durSec = 3.8 + rng.NextDouble() * 2.0;       // 3.8s ~ 5.8s
            var floatAnim = _compositor.CreateScalarKeyFrameAnimation();
            floatAnim.InsertKeyFrame(0f, baseOffsetY, sineEase);
            floatAnim.InsertKeyFrame(0.5f, baseOffsetY - amp, sineEase);
            floatAnim.InsertKeyFrame(1f, baseOffsetY, sineEase);
            floatAnim.Duration = TimeSpan.FromSeconds(durSec);
            floatAnim.DelayTime = TimeSpan.FromMilliseconds(rng.Next(0, 2800));
            floatAnim.IterationBehavior = AnimationIterationBehavior.Forever;

            if (_animationsActive)
            {
                shapeVisual.StartAnimation("Offset.Y", floatAnim);
            }

            _nodes.Add(new ParticleNode
            {
                OuterVisual = outer,
                InnerShape = shapeVisual,
                Brush = brush,
                FloatAnimation = floatAnim,
                Anchor = new Vector2(sample.X, sample.Y),
                PhaseWeight = (float)rng.NextDouble(),
                Kind = sample.Kind
            });
        }
    }

    private static Color SoftenParticleColor(Color raw, bool isDark, int index, OrganicParticleKind kind = OrganicParticleKind.MediumDot)
    {
        float r = raw.R / 255f;
        float g = raw.G / 255f;
        float b = raw.B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float l = (max + min) * 0.5f;
        float d = max - min;
        float h = 0f, s = 0f;

        if (d > 0.0001f)
        {
            s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6f : 0f);
            else if (max == g) h = (b - r) / d + 2f;
            else h = (r - g) / d + 4f;
            h /= 6f;
        }

        float targetS = Math.Clamp(s * 0.90f, 0.52f, 0.92f);
        float targetL = isDark ? Math.Clamp(l, 0.56f, 0.74f) : Math.Clamp(l, 0.44f, 0.60f);

        static float Hue2Rgb(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }

        float q = targetL < 0.5f ? targetL * (1f + targetS) : targetL + targetS - targetL * targetS;
        float p = 2f * targetL - q;
        byte outR = (byte)Math.Clamp(MathF.Round(Hue2Rgb(p, q, h + 1f / 3f) * 255f), 0, 255);
        byte outG = (byte)Math.Clamp(MathF.Round(Hue2Rgb(p, q, h) * 255f), 0, 255);
        byte outB = (byte)Math.Clamp(MathF.Round(Hue2Rgb(p, q, h - 1f / 3f) * 255f), 0, 255);
        byte baseAlpha = kind == OrganicParticleKind.LargeDot
            ? (byte)(isDark ? 82 : 78)
            : (byte)(isDark ? 112 : 106);
        byte spread = kind == OrganicParticleKind.LargeDot ? (byte)27 : (byte)43;
        byte alpha = (byte)(baseAlpha + ((index * 11) % spread));
        return Color.FromArgb(alpha, outR, outG, outB);
    }
}
