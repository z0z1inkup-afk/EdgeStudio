using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SteamEdgeHide;

internal readonly record struct VisualDetectedMessage(
    string SenderName,
    string MessagePreview,
    int UnreadCount,
    bool IsMuted);

/// <summary>
/// 微信 4.1.12+ / 4.2.x（MMUIRenderSubWindow 自绘隐藏 UIA 树）零注入后台视觉离线监听兜底通道。
/// - 常态低功耗：PrintWindow(PW_RENDERFULLCONTENT) 仅扫描左侧栏未读红点像素与文字区 FNV-1a 哈希（&lt;2ms，0 次 OCR）；
/// - 按需触发：仅当新红点出现或红点行文字像素变化时，对该单行执行 2× 放大 + 暗色反色 + Windows.Media.Ocr 离线识别；
/// - 透明驻留态（Alpha=0）实测可用，零注入、零内存读取、零联网。
/// </summary>
internal sealed class WeChatVisualNotificationFallback : IDisposable
{
    private const uint PW_RENDERFULLCONTENT = 2;
    private const int BI_RGB = 0;
    private const int MaxOcrPerPoll = 3;

    private static readonly Regex s_trailingTimeRegex = new(
        @"(?:\s*(?:刚刚|\d+\s*分钟前|(?:昨天|前天)?\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}[:：]\d{2}|星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}/\d{1,2}|\d{2,4}/\d{1,2}/\d{1,2}))+$",
        RegexOptions.Compiled);

    private readonly Dictionary<int, (ulong TextHash, bool IsMuted)> _rowBaselines = new();
    private bool _baselineInitialized;
    private IntPtr _lastHwnd;
    private byte[]? _frameBuffer;
    private bool[]? _visitedBuffer;
    private readonly Queue<(int X, int Y)> _bfsQueue = new(64);
    private OcrEngine? _ocrEngine;
    private bool _ocrInitAttempted;
    private bool _disposed;

    public static IntPtr FindWeChatRenderSubWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return IntPtr.Zero;

        IntPtr foundHwnd = IntPtr.Zero;
        var clsSb = new StringBuilder(64);
        EnumChildWindows(hwnd, (child, _) =>
        {
            clsSb.Clear();
            int len = NativeMethods.GetClassName(child, clsSb, clsSb.Capacity);
            if (len > 0)
            {
                string cls = clsSb.ToString();
                if (cls.Equals("MMUIRenderSubWindow", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("MMUIRenderSubWindowHW", StringComparison.OrdinalIgnoreCase))
                {
                    foundHwnd = child;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return foundHwnd;
    }

    private static bool IsWindowTransparentZero(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return false;
        int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((ex & NativeMethods.WS_EX_LAYERED) == 0)
            return false;
        if (NativeMethods.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags))
        {
            return (flags & NativeMethods.LWA_ALPHA) != 0 && alpha == 0;
        }
        return false;
    }

    public void ResetBaseline()
    {
        _rowBaselines.Clear();
        _baselineInitialized = false;
    }

    public bool Poll(
        NotificationTargetWindow target,
        NotificationHubSettings cfg,
        bool resetBaselineOnly,
        out bool healthy,
        out string statusText,
        out List<VisualDetectedMessage> detected)
    {
        detected = new List<VisualDetectedMessage>();
        healthy = false;
        statusText = LocalizationService.Tr(
            "未定位到会话列表（请确认客户端已登录并停留在聊天页，或开启微信透明驻留）",
            "Chat session list not detected (ensure logged in on Chat tab)");

        if (_disposed || target.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(target.Hwnd))
            return false;

        IntPtr renderSubHwnd = FindWeChatRenderSubWindow(target.Hwnd);
        bool hasRenderSub = renderSubHwnd != IntPtr.Zero;

        if (!NativeMethods.IsWindowVisible(target.Hwnd))
        {
            healthy = false;
            statusText = LocalizationService.Tr(
                "请开启「微信透明驻留」以支持微信 4.2 后台视觉监听",
                "Enable WeChat Transparent Keep-Alive for WeChat 4.2 background visual monitoring");
            return false;
        }

        if (NativeMethods.IsIconic(target.Hwnd))
        {
            healthy = false;
            statusText = LocalizationService.Tr(
                "微信当前已最小化（展开或贴边透明驻留后恢复视觉监听）",
                "WeChat is minimized (restore or use transparent dock for visual monitoring)");
            return false;
        }

        // 安全铁律：若顶层窗口处于 Alpha=0 透明驻留态且未定位到无边框自绘子窗口，
        // 严禁对顶层窗口调用 PrintWindow（会触发 Win11 DWM 重绘 1px 幽灵空框与投影残影）
        bool isTopLevelTransparent = IsWindowTransparentZero(target.Hwnd);
        if (renderSubHwnd == IntPtr.Zero && isTopLevelTransparent)
        {
            healthy = false;
            statusText = LocalizationService.Tr(
                "未定位到微信渲染子窗口（跳过抓帧以防止桌面残影）",
                "WeChat render subwindow not found (capture skipped to avoid DWM ghost frame)");
            return false;
        }

        IntPtr captureHwnd = renderSubHwnd != IntPtr.Zero ? renderSubHwnd : target.Hwnd;

        if (_lastHwnd != target.Hwnd)
        {
            _lastHwnd = target.Hwnd;
            ResetBaseline();
        }

        if (!NativeMethods.GetWindowRect(captureHwnd, out var rect) || rect.Width < 300 || rect.Height < 260)
            return false;

        if (!TryCaptureWindow(captureHwnd, rect.Width, rect.Height, out int winW, out int winH, out byte[] bgra))
        {
            healthy = false;
            statusText = hasRenderSub
                ? LocalizationService.Tr("微信 4.2 后台画面捕获失败（可能处于系统休眠或驱动受限）", "WeChat 4.2 frame capture failed")
                : statusText;
            return false;
        }

        if (!IsFrameNonBlack(bgra, winW, winH))
        {
            healthy = false;
            statusText = LocalizationService.Tr("等待微信画面渲染就绪...", "Waiting for WeChat frame...");
            return false;
        }

        uint dpi = NativeMethods.GetDpiForWindow(target.Hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        int scanW = Math.Min(winW, Math.Max(260, (int)Math.Round(460 * scale)));
        int scanH = Math.Min(winH, Math.Max(240, (int)Math.Round(680 * scale)));

        DetectSidebarGeometry(bgra, winW, winH, scanW, scale, out int navRightX, out int listRightX, out bool isDark);

        int bandX0 = Math.Clamp(navRightX + (int)Math.Round(6 * scale), 0, scanW - 1);
        int bandX1 = Math.Clamp(navRightX + (int)Math.Round(76 * scale), bandX0 + 1, scanW);
        int bandY0 = Math.Clamp((int)Math.Round(56 * scale), 0, scanH - 1);
        int bandY1 = Math.Clamp(scanH - 12, bandY0 + 1, scanH);

        var clusters = FindRedBadgeClusters(bgra, winW, bandX0, bandY0, bandX1, bandY1, scale);

        int textLeft = Math.Clamp(navRightX + (int)Math.Round(56 * scale), navRightX + 4, Math.Max(navRightX + 5, listRightX - 16));
        int textRight = Math.Clamp(listRightX - (int)Math.Round(6 * scale), textLeft + 24, winW);
        int rowHeight = Math.Max(34, (int)Math.Round(54 * scale));
        int bucketStep = Math.Max(28, (int)Math.Round(44 * scale));

        var currentRows = new Dictionary<int, (int BadgeCy, ulong TextHash, bool IsMuted)>();
        foreach (var c in clusters)
        {
            int badgeCy = (c.MinY + c.MaxY) / 2;
            int rowY0 = Math.Clamp(badgeCy - (int)Math.Round(14 * scale), 0, winH - 8);
            int rowY1 = Math.Clamp(rowY0 + rowHeight, rowY0 + 8, winH);
            ulong hash = ComputeQuantizedRegionHash(bgra, winW, textLeft, rowY0, textRight, rowY1);
            int bucket = badgeCy / bucketStep;
            if (!currentRows.ContainsKey(bucket))
            {
                currentRows[bucket] = (badgeCy, hash, c.IsMuted);
            }
        }

        healthy = true;
        bool hasOcr = EnsureOcrEngine() != null;
        statusText = hasOcr
            ? LocalizationService.Tr("监听正常（微信 4.2 视觉离线 OCR 通道）", "Healthy (WeChat 4.2 Visual + Offline OCR)")
            : LocalizationService.Tr("监听正常（微信 4.2 视觉红点通道）", "Healthy (WeChat 4.2 Visual Badge)");

        if (!_baselineInitialized || resetBaselineOnly)
        {
            _rowBaselines.Clear();
            foreach (var kv in currentRows)
            {
                _rowBaselines[kv.Key] = (kv.Value.TextHash, kv.Value.IsMuted);
            }
            _baselineInitialized = true;
            return true;
        }

        int ocrBudget = MaxOcrPerPoll;
        var nextBaselines = new Dictionary<int, (ulong TextHash, bool IsMuted)>();

        foreach (var kv in currentRows.OrderBy(k => k.Value.BadgeCy))
        {
            int bucket = kv.Key;
            var info = kv.Value;
            nextBaselines[bucket] = (info.TextHash, info.IsMuted);

            bool changed = !_rowBaselines.TryGetValue(bucket, out var prev) ||
                           prev.TextHash != info.TextHash ||
                           prev.IsMuted != info.IsMuted;

            if (!changed)
                continue;

            if (info.IsMuted && !cfg.AllowAtMentionInMutedGroup)
                continue;

            if (ocrBudget <= 0)
                continue;

            ocrBudget--;
            int rowY0 = Math.Clamp(info.BadgeCy - (int)Math.Round(14 * scale), 0, winH - 8);
            int rowY1 = Math.Clamp(rowY0 + rowHeight, rowY0 + 8, winH);

            var (sender, preview) = RecognizeRowText(bgra, winW, textLeft, rowY0, textRight, rowY1, isDark);

            if (info.IsMuted)
            {
                bool hasMention = preview.Contains("@我", StringComparison.Ordinal) ||
                                  preview.Contains("@你", StringComparison.Ordinal) ||
                                  preview.Contains("全体成员", StringComparison.Ordinal) ||
                                  preview.Contains("@所有人", StringComparison.Ordinal);
                if (!hasMention)
                    continue;
            }

            detected.Add(new VisualDetectedMessage(
                string.IsNullOrWhiteSpace(sender) ? LocalizationService.Tr("微信", "WeChat") : sender,
                string.IsNullOrWhiteSpace(preview) ? LocalizationService.Tr("收到一条新消息", "New message received") : preview,
                1,
                info.IsMuted));
        }

        _rowBaselines.Clear();
        foreach (var kv in nextBaselines)
            _rowBaselines[kv.Key] = kv.Value;

        return true;
    }

    private bool TryCaptureWindow(IntPtr hwnd, int width, int height, out int outW, out int outH, out byte[] bgra)
    {
        outW = width;
        outH = height;
        bgra = [];
        int required = checked(width * height * 4);
        if (_frameBuffer == null || _frameBuffer.Length < required)
        {
            _frameBuffer = new byte[required];
        }

        IntPtr hdcScr = IntPtr.Zero;
        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hbmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            hdcScr = GetDC(IntPtr.Zero);
            if (hdcScr == IntPtr.Zero)
                return false;
            hdcMem = CreateCompatibleDC(hdcScr);
            if (hdcMem == IntPtr.Zero)
                return false;

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            };

            hbmp = CreateDIBSection(hdcMem, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hbmp == IntPtr.Zero || bits == IntPtr.Zero)
                return false;

            oldObj = SelectObject(hdcMem, hbmp);
            bool ok = PrintWindow(hwnd, hdcMem, PW_RENDERFULLCONTENT);
            if (!ok)
                return false;

            Marshal.Copy(bits, _frameBuffer, 0, required);
            bgra = _frameBuffer;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, oldObj);
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            if (hdcScr != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScr);
        }
    }

    private static bool IsFrameNonBlack(byte[] bgra, int width, int height)
    {
        int nonBlack = 0;
        int total = 0;
        int yMax = Math.Min(height, 560);
        int xMax = Math.Min(width, 360);
        for (int y = 40; y < yMax; y += 16)
        {
            int row = y * width * 4;
            for (int x = 20; x < xMax; x += 16)
            {
                int i = row + x * 4;
                total++;
                if (bgra[i] > 8 || bgra[i + 1] > 8 || bgra[i + 2] > 8)
                    nonBlack++;
            }
        }
        return total > 0 && nonBlack * 20 >= total; // >= 5% 非黑像素
    }

    private static void DetectSidebarGeometry(
        byte[] bgra,
        int width,
        int height,
        int scanW,
        double scale,
        out int navRightX,
        out int listRightX,
        out bool isDark)
    {
        int yStart = Math.Clamp((int)Math.Round(110 * scale), 0, height - 1);
        int yEnd = Math.Clamp((int)Math.Round(480 * scale), yStart + 8, height);
        int yStep = Math.Max(4, (int)Math.Round(4 * scale));

        int SampleLuma(int x)
        {
            long sum = 0;
            int cnt = 0;
            for (int y = yStart; y < yEnd; y += yStep)
            {
                int i = (y * width + x) * 4;
                sum += bgra[i + 2] + bgra[i + 1] + bgra[i];
                cnt++;
            }
            return cnt > 0 ? (int)(sum / cnt) : 0; // 0..765
        }

        // 导航栏与会话列表分割线（适配无边框子窗口坐标系，默认约 60 * scale）
        navRightX = Math.Clamp((int)Math.Round(60 * scale), 30, scanW - 100);
        int x0 = Math.Clamp((int)Math.Round(30 * scale), 4, scanW - 120);
        int x1 = Math.Clamp((int)Math.Round(88 * scale), x0 + 4, scanW - 100);
        int bestNavDiff = 0;
        int prevLuma = SampleLuma(x0);
        for (int x = x0 + 2; x <= x1; x += 2)
        {
            int cur = SampleLuma(x);
            int diff = Math.Abs(cur - prevLuma);
            if (diff > bestNavDiff && diff >= 14)
            {
                bestNavDiff = diff;
                navRightX = x;
            }
            prevLuma = cur;
        }

        // 会话列表与右侧聊天区分割线（默认约 navRightX + 190 * scale）
        listRightX = Math.Clamp(navRightX + (int)Math.Round(190 * scale), navRightX + 120, width - 20);
        int lx0 = Math.Clamp(navRightX + (int)Math.Round(125 * scale), navRightX + 80, width - 24);
        int lx1 = Math.Clamp(navRightX + (int)Math.Round(340 * scale), lx0 + 4, width - 20);
        int bestListDiff = 0;
        int prevList = SampleLuma(lx0);
        for (int x = lx0 + 2; x <= lx1; x += 2)
        {
            int cur = SampleLuma(x);
            int diff = Math.Abs(cur - prevList);
            if (diff > bestListDiff && diff >= 16)
            {
                bestListDiff = diff;
                listRightX = x;
            }
            prevList = cur;
        }

        // 检测会话列表区主题明暗
        int sampleX = Math.Clamp(navRightX + (listRightX - navRightX) / 2, 0, width - 1);
        isDark = SampleLuma(sampleX) < 330; // 平均单通道 < 110
    }

    private readonly record struct BadgeCluster(int MinX, int MinY, int MaxX, int MaxY, int Area, bool IsMuted);

    private List<BadgeCluster> FindRedBadgeClusters(
        byte[] bgra,
        int width,
        int x0,
        int y0,
        int x1,
        int y1,
        double scale)
    {
        int bw = x1 - x0;
        int bh = y1 - y0;
        int total = bw * bh;
        if (total <= 0)
            return [];

        if (_visitedBuffer == null || _visitedBuffer.Length < total)
            _visitedBuffer = new bool[total];
        else
            Array.Clear(_visitedBuffer, 0, total);

        static bool IsWeChatRed(byte[] buf, int idx)
        {
            byte b = buf[idx];
            byte g = buf[idx + 1];
            byte r = buf[idx + 2];
            return r >= 195 && g <= 105 && b <= 105 && (r - g) >= 105 && (r - b) >= 100;
        }

        var result = new List<BadgeCluster>(8);
        int minArea = Math.Max(10, (int)Math.Round(12 * scale * scale));
        int maxArea = Math.Max(1200, (int)Math.Round(1600 * scale * scale));
        int maxW = Math.Max(32, (int)Math.Round(42 * scale));
        int maxH = Math.Max(18, (int)Math.Round(24 * scale));
        int bigDim = Math.Max(11, (int)Math.Round(13 * scale));

        for (int ly = 0; ly < bh; ly++)
        {
            int py = y0 + ly;
            int rowOff = py * width * 4;
            int vRow = ly * bw;
            for (int lx = 0; lx < bw; lx++)
            {
                int vIdx = vRow + lx;
                if (_visitedBuffer[vIdx])
                    continue;
                int px = x0 + lx;
                if (!IsWeChatRed(bgra, rowOff + px * 4))
                    continue;

                _bfsQueue.Clear();
                _bfsQueue.Enqueue((lx, ly));
                _visitedBuffer[vIdx] = true;

                int minX = px, maxX = px, minY = py, maxY = py, area = 0;
                while (_bfsQueue.Count > 0)
                {
                    var (cx, cy) = _bfsQueue.Dequeue();
                    int wx = x0 + cx;
                    int wy = y0 + cy;
                    area++;
                    if (wx < minX) minX = wx;
                    if (wx > maxX) maxX = wx;
                    if (wy < minY) minY = wy;
                    if (wy > maxY) maxY = wy;

                    if (cx > 0 && !_visitedBuffer[cy * bw + (cx - 1)] && IsWeChatRed(bgra, (wy * width + (wx - 1)) * 4))
                    {
                        _visitedBuffer[cy * bw + (cx - 1)] = true;
                        _bfsQueue.Enqueue((cx - 1, cy));
                    }
                    if (cx + 1 < bw && !_visitedBuffer[cy * bw + (cx + 1)] && IsWeChatRed(bgra, (wy * width + (wx + 1)) * 4))
                    {
                        _visitedBuffer[cy * bw + (cx + 1)] = true;
                        _bfsQueue.Enqueue((cx + 1, cy));
                    }
                    if (cy > 0 && !_visitedBuffer[(cy - 1) * bw + cx] && IsWeChatRed(bgra, ((wy - 1) * width + wx) * 4))
                    {
                        _visitedBuffer[(cy - 1) * bw + cx] = true;
                        _bfsQueue.Enqueue((cx, cy - 1));
                    }
                    if (cy + 1 < bh && !_visitedBuffer[(cy + 1) * bw + cx] && IsWeChatRed(bgra, ((wy + 1) * width + wx) * 4))
                    {
                        _visitedBuffer[(cy + 1) * bw + cx] = true;
                        _bfsQueue.Enqueue((cx, cy + 1));
                    }
                }

                int cw = maxX - minX + 1;
                int ch = maxY - minY + 1;
                if (area < minArea || area > maxArea || cw > maxW || ch > maxH)
                    continue;

                // 判断内部是否存在白色未读数字像素（区分带数字红标 vs 免打扰实心小红圆点）
                int whitePixels = 0;
                for (int wy = minY; wy <= maxY; wy++)
                {
                    int wRow = wy * width * 4;
                    for (int wx = minX; wx <= maxX; wx++)
                    {
                        int idx = wRow + wx * 4;
                        if (bgra[idx] >= 200 && bgra[idx + 1] >= 200 && bgra[idx + 2] >= 200)
                            whitePixels++;
                    }
                }

                bool isMuted = whitePixels < 3 && Math.Max(cw, ch) < bigDim;
                result.Add(new BadgeCluster(minX, minY, maxX, maxY, area, isMuted));
            }
        }

        return result;
    }

    private static ulong ComputeQuantizedRegionHash(byte[] bgra, int width, int x0, int y0, int x1, int y1)
    {
        const ulong FnvOffset = 14695981039346656037UL;
        const ulong FnvPrime = 1099511628211UL;
        ulong hash = FnvOffset;

        for (int y = y0; y < y1; y += 3)
        {
            int row = y * width * 4;
            for (int x = x0; x < x1; x += 3)
            {
                int i = row + x * 4;
                int luma = (bgra[i + 2] * 30 + bgra[i + 1] * 59 + bgra[i] * 11) / 100;
                // 量化到 8 阶粗灰阶，容忍微弱抗锯齿/渐变抖动
                byte q = (byte)(luma >> 5);
                hash ^= q;
                hash *= FnvPrime;
            }
        }
        return hash;
    }

    private OcrEngine? EnsureOcrEngine()
    {
        if (_ocrInitAttempted)
            return _ocrEngine;
        _ocrInitAttempted = true;
        try
        {
            var lang = new Language("zh-Hans-CN");
            if (OcrEngine.IsLanguageSupported(lang))
            {
                _ocrEngine = OcrEngine.TryCreateFromLanguage(lang);
            }
            _ocrEngine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            _ocrEngine = null;
        }
        return _ocrEngine;
    }

    private (string Sender, string Preview) RecognizeRowText(
        byte[] bgra,
        int width,
        int x0,
        int y0,
        int x1,
        int y1,
        bool isDark)
    {
        var engine = EnsureOcrEngine();
        if (engine == null)
            return ("", "");

        int cw = x1 - x0;
        int ch = y1 - y0;
        if (cw < 16 || ch < 12)
            return ("", "");

        try
        {
            // 2× 双线性放大 + 暗色模式自动反色为白底黑字 + 适度对比度拉伸
            const int factor = 2;
            int outW = cw * factor;
            int outH = ch * factor;
            byte[] ocrBuf = new byte[outW * outH * 4];

            for (int oy = 0; oy < outH; oy++)
            {
                float sy = oy / (float)factor;
                int sy0 = Math.Min((int)sy, ch - 1);
                int sy1 = Math.Min(sy0 + 1, ch - 1);
                float fy = sy - sy0;
                int row0 = (y0 + sy0) * width * 4;
                int row1 = (y0 + sy1) * width * 4;

                for (int ox = 0; ox < outW; ox++)
                {
                    float sx = ox / (float)factor;
                    int sx0 = Math.Min((int)sx, cw - 1);
                    int sx1 = Math.Min(sx0 + 1, cw - 1);
                    float fx = sx - sx0;

                    int i00 = row0 + (x0 + sx0) * 4;
                    int i10 = row0 + (x0 + sx1) * 4;
                    int i01 = row1 + (x0 + sx0) * 4;
                    int i11 = row1 + (x0 + sx1) * 4;

                    float b = Lerp2D(bgra[i00], bgra[i10], bgra[i01], bgra[i11], fx, fy);
                    float g = Lerp2D(bgra[i00 + 1], bgra[i10 + 1], bgra[i01 + 1], bgra[i11 + 1], fx, fy);
                    float r = Lerp2D(bgra[i00 + 2], bgra[i10 + 2], bgra[i01 + 2], bgra[i11 + 2], fx, fy);

                    float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                    if (isDark) lum = 255f - lum;

                    // 轻微对比度拉伸（保留抗锯齿灰度）
                    lum = Math.Clamp((lum - 128f) * 1.45f + 128f, 0f, 255f);
                    byte v = (byte)lum;

                    int dst = (oy * outW + ox) * 4;
                    ocrBuf[dst] = v;
                    ocrBuf[dst + 1] = v;
                    ocrBuf[dst + 2] = v;
                    ocrBuf[dst + 3] = 255;
                }
            }

            using var sb = new SoftwareBitmap(BitmapPixelFormat.Bgra8, outW, outH, BitmapAlphaMode.Premultiplied);
            sb.CopyFromBuffer(ocrBuf.AsBuffer());

            var task = engine.RecognizeAsync(sb).AsTask();
            if (!task.Wait(1500))
                return ("", "");

            var ocrResult = task.Result;
            if (ocrResult == null || ocrResult.Lines.Count == 0)
                return ("", "");

            var topParts = new List<string>(2);
            var botParts = new List<string>(2);
            double splitY = outH * 0.48;

            foreach (var line in ocrResult.Lines)
            {
                string txt = line.Text?.Trim() ?? "";
                if (string.IsNullOrEmpty(txt))
                    continue;
                double cy = 0;
                if (line.Words.Count > 0)
                {
                    var wb = line.Words[0].BoundingRect;
                    cy = wb.Y + wb.Height * 0.5;
                }
                if (cy < splitY)
                    topParts.Add(txt);
                else
                    botParts.Add(txt);
            }

            string sender = s_trailingTimeRegex.Replace(string.Join(" ", topParts), "").Trim();
            string preview = string.Join(" ", botParts).Trim();
            if (string.IsNullOrWhiteSpace(sender) && !string.IsNullOrWhiteSpace(preview) && ocrResult.Lines.Count >= 2)
            {
                sender = ocrResult.Lines[0].Text?.Trim() ?? "";
                preview = string.Join(" ", ocrResult.Lines.Skip(1).Select(l => l.Text?.Trim() ?? "")).Trim();
            }
            return (sender, preview);
        }
        catch
        {
            return ("", "");
        }
    }

    private static float Lerp2D(byte v00, byte v10, byte v01, byte v11, float fx, float fy)
    {
        float top = v00 + (v10 - v00) * fx;
        float bot = v01 + (v11 - v01) * fx;
        return top + (bot - top) * fy;
    }

    public void Dispose()
    {
        _disposed = true;
        _ocrEngine = null;
        _frameBuffer = null;
        _visitedBuffer = null;
    }

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public int biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }
}
