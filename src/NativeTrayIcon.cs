using System.Runtime.InteropServices;

namespace SteamEdgeHide;

public enum TrayBadgeState
{
    None,
    AllReadyGreen,
    MissingAmber
}

public sealed class NativeTrayIcon : IDisposable
{
    private const string WindowClassName = "EdgeStudio_TrayHost_Wnd";
    private const uint WM_TRAYCALLBACK = NativeMethods.WM_APP + 42;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;

    private const uint NIIF_INFO = 0x00000001;
    private const uint NIIF_WARNING = 0x00000002;

    private const uint WM_NCDESTROY = 0x0082;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_DPICHANGED = 0x02E0;
    private const int SM_CXSMICON = 49;
    private const uint BI_BITFIELDS = 3;
    private const uint LCS_sRGB = 0x73524742;
    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_staticDefProc;
    private static IntPtr s_staticDefProcPtr;

    private readonly NativeMethods.WndProcDelegate _wndProc;
    private readonly uint _wmTaskbarCreated;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private int _iconPixelSize;
    private TrayBadgeState _badgeState = TrayBadgeState.None;
    private bool _isAdded;
    private string _tooltip = "EdgeStudio · 窗口贴边隐藏与置顶";

    public event Action<int, int>? LeftClickRequested;
    public event Action? LeftDoubleClickRequested;
    public event Action<int, int>? ContextMenuRequested;
    public event Action? TaskbarCreated;

    public bool IsVisible => _isAdded;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CIEXYZ
    {
        public int ciexyzX;
        public int ciexyzY;
        public int ciexyzZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CIEXYZTRIPLE
    {
        public CIEXYZ ciexyzRed;
        public CIEXYZ ciexyzGreen;
        public CIEXYZ ciexyzBlue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPV5HEADER
    {
        public uint bV5Size;
        public int bV5Width;
        public int bV5Height;
        public ushort bV5Planes;
        public ushort bV5BitCount;
        public uint bV5Compression;
        public uint bV5SizeImage;
        public int bV5XPelsPerMeter;
        public int bV5YPelsPerMeter;
        public uint bV5ClrUsed;
        public uint bV5ClrImportant;
        public uint bV5RedMask;
        public uint bV5GreenMask;
        public uint bV5BlueMask;
        public uint bV5AlphaMask;
        public uint bV5CSType;
        public CIEXYZTRIPLE bV5Endpoints;
        public uint bV5GammaRed;
        public uint bV5GammaGreen;
        public uint bV5GammaBlue;
        public uint bV5Intent;
        public uint bV5ProfileData;
        public uint bV5ProfileSize;
        public uint bV5Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPV5HEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    public NativeTrayIcon()
    {
        _wndProc = WndProc;
        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);

        if (!s_classRegistered)
        {
            s_staticDefProc = NativeMethods.DefWindowProcW;
            s_staticDefProcPtr = Marshal.GetFunctionPointerForDelegate(s_staticDefProc);
            var wc = new NativeMethods.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
                lpfnWndProc = s_staticDefProcPtr,
                hInstance = hInst,
                lpszClassName = WindowClassName
            };
            NativeMethods.RegisterClassExW(ref wc);
            s_classRegistered = true;
        }

        _hwnd = NativeMethods.CreateWindowExW(
            0, WindowClassName, "EdgeStudioTrayHost", 0,
            0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowLongPtr(
                _hwnd,
                NativeMethods.GWLP_WNDPROC,
                Marshal.GetFunctionPointerForDelegate(_wndProc));
        }

        RebuildIcon(force: true);
    }

    private static int ResolveTrayIconPixelSize()
    {
        uint dpi = 0;
        try
        {
            IntPtr shellTray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero)
            {
                dpi = NativeMethods.GetDpiForWindow(shellTray);
            }
        }
        catch { }

        if (dpi == 0)
        {
            try { dpi = GetDpiForSystem(); }
            catch { dpi = 96u; }
        }
        if (dpi == 0) dpi = 96u;

        int size;
        try
        {
            size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        }
        catch
        {
            size = (int)Math.Round(16.0 * dpi / 96.0);
        }
        return Math.Clamp(size, 16, 64);
    }

    private void RebuildIcon(bool force)
    {
        int desiredSize = ResolveTrayIconPixelSize();
        if (!force && _hIcon != IntPtr.Zero && _iconPixelSize == desiredSize)
            return;

        IntPtr nextIcon = CreateMinimalistHighContrastIcon(_badgeState, desiredSize);
        if (nextIcon == IntPtr.Zero) return;

        IntPtr prev = _hIcon;
        _hIcon = nextIcon;
        _iconPixelSize = desiredSize;
        if (_isAdded && _hwnd != IntPtr.Zero)
        {
            var data = CreateBaseData(NIF_ICON);
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
        if (prev != IntPtr.Zero)
        {
            DestroyIcon(prev);
        }
    }

    internal bool TryGetIconRect(out NativeMethods.RECT rect)
    {
        rect = default;
        if (!_isAdded || _hwnd == IntPtr.Zero) return false;
        var id = new NativeMethods.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = 1,
            guidItem = Guid.Empty
        };
        return NativeMethods.Shell_NotifyIconGetRect(ref id, out rect) == 0 && rect.Width > 0 && rect.Height > 0;
    }

    public void SetBadgeState(TrayBadgeState state)
    {
        if (_badgeState == state) return;
        _badgeState = state;
        RebuildIcon(force: true);
    }

    public void SetVisible(bool visible)
    {
        if (_hwnd == IntPtr.Zero) return;

        if (visible && !_isAdded)
        {
            var data = CreateBaseData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
            _isAdded = Shell_NotifyIconW(NIM_ADD, ref data);
        }
        else if (!visible && _isAdded)
        {
            var data = CreateBaseData(0);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _isAdded = false;
        }
    }

    public void UpdateTooltip(string statusText)
    {
        string next = string.IsNullOrWhiteSpace(statusText)
            ? "EdgeStudio · 窗口贴边隐藏与置顶"
            : $"EdgeStudio · {statusText}";
        if (next.Length > 120) next = next[..120];
        if (string.Equals(_tooltip, next, StringComparison.Ordinal))
            return;

        _tooltip = next;
        if (_isAdded && _hwnd != IntPtr.Zero)
        {
            var data = CreateBaseData(NIF_TIP);
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
    }

    public void ShowNotification(string title, string message, bool warning = false)
    {
        if (!_isAdded || _hwnd == IntPtr.Zero) return;
        var data = CreateBaseData(NIF_INFO);
        data.szInfoTitle = title.Length > 60 ? title[..60] : title;
        data.szInfo = message.Length > 240 ? message[..240] : message;
        data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private NOTIFYICONDATAW CreateBaseData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_TRAYCALLBACK,
        hIcon = _hIcon,
        szTip = _tooltip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAYCALLBACK)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == NativeMethods.WM_LBUTTONUP)
            {
                NativeMethods.GetCursorPos(out var pt);
                LeftClickRequested?.Invoke(pt.X, pt.Y);
                return IntPtr.Zero;
            }
            if (mouseMsg == NativeMethods.WM_LBUTTONDBLCLK)
            {
                LeftDoubleClickRequested?.Invoke();
                return IntPtr.Zero;
            }
            if (mouseMsg is NativeMethods.WM_RBUTTONUP or NativeMethods.WM_CONTEXTMENU)
            {
                NativeMethods.GetCursorPos(out var pt);
                NativeMethods.SetForegroundWindow(_hwnd);
                ContextMenuRequested?.Invoke(pt.X, pt.Y);
                return IntPtr.Zero;
            }
        }
        if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
        {
            // 资源管理器或 MyDockFinder 重启后按当前任务栏 DPI 校验图标尺寸并重建本软件自身托盘图标
            RebuildIcon(force: false);
            if (_isAdded && _hwnd != IntPtr.Zero)
            {
                var data = CreateBaseData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
                Shell_NotifyIconW(NIM_ADD, ref data);
            }
            TaskbarCreated?.Invoke();
            SystemTrayManager.NotifyTaskbarCreated();
            return IntPtr.Zero;
        }
        if (msg is WM_DPICHANGED or WM_DISPLAYCHANGE)
        {
            RebuildIcon(force: false);
        }
        if (msg == WM_NCDESTROY)
        {
            if (s_staticDefProcPtr != IntPtr.Zero)
            {
                NativeMethods.SetWindowLongPtr(hWnd, NativeMethods.GWLP_WNDPROC, s_staticDefProcPtr);
            }
            if (_hwnd == hWnd)
            {
                _hwnd = IntPtr.Zero;
            }
            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// 按任务栏真实像素尺寸（如 100% 缩放 16x16）1:1 像素对齐 + 4x4 超采样绘制高对比度单色托盘图标。
    /// 使用 BITMAPV5HEADER + Straight (非预乘) BGRA 与显式初始化的 1bpp hbmMask，避免 Win10 任务栏发糊发黑。
    /// </summary>
    public static IntPtr CreateMinimalistHighContrastIcon(TrayBadgeState badge = TrayBadgeState.None, int? targetSize = null)
    {
        int size = Math.Clamp(targetSize ?? ResolveTrayIconPixelSize(), 16, 64);
        var bvh = new BITMAPV5HEADER
        {
            bV5Size = (uint)Marshal.SizeOf<BITMAPV5HEADER>(),
            bV5Width = size,
            bV5Height = -size, // top-down DIB
            bV5Planes = 1,
            bV5BitCount = 32,
            bV5Compression = BI_BITFIELDS,
            bV5RedMask = 0x00FF0000,
            bV5GreenMask = 0x0000FF00,
            bV5BlueMask = 0x000000FF,
            bV5AlphaMask = 0xFF000000,
            bV5CSType = LCS_sRGB
        };

        IntPtr hbmColor = CreateDIBSection(IntPtr.Zero, ref bvh, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hbmColor == IntPtr.Zero || bits == IntPtr.Zero)
            return IntPtr.Zero;

        int maskStride = ((size + 15) / 16) * 2;
        byte[] maskBits = new byte[maskStride * size];
        IntPtr hbmMask = IntPtr.Zero;
        try
        {
            // 与全新桌面图标统一：深空液态玻璃超椭圆（无外圈硬灰描边）+ 左侧冰蓝磁吸轨道 + 右侧磨砂浮窗框 + 右上置顶星点
            float center = size * 0.5f;
            float baseHalf = size * (size <= 20 ? 0.46f : 0.45f);

            // 左侧垂直冰蓝渐变磁吸轨道
            float railCx = size * 0.252f;
            float railCy = center;
            float railHw = MathF.Max(1.05f, size * 0.062f);
            float railHh = size * 0.255f;

            // 右侧圆角磨砂玻璃窗口框
            float cardCx = size * 0.596f;
            float cardCy = size * 0.520f;
            float cardHw = size * 0.218f;
            float cardHh = size * 0.210f;
            float cardR = Math.Clamp(size * 0.078f, 1.4f, 4.8f);
            float cardStroke = MathF.Max(0.95f, size * 0.045f);

            // 右上角冰白置顶星点
            float pinCx = size * 0.752f;
            float pinCy = size * 0.305f;
            float pinR = MathF.Max(1.15f, size * 0.066f);

            // 右下角状态徽标（深色抠空隔离，避免浅灰白环糊化右下角）
            float dotR = MathF.Max(2.25f, size * 2.35f / 16f);
            float cutoutR = dotR + MathF.Max(0.85f, size * 0.9f / 16f);
            float dotCx = size - size * 0.08f - dotR * 0.85f;
            float dotCy = size - size * 0.08f - dotR * 0.85f;
            byte dotRCol = badge == TrayBadgeState.AllReadyGreen ? (byte)16 : (byte)245;
            byte dotGCol = badge == TrayBadgeState.AllReadyGreen ? (byte)185 : (byte)158;
            byte dotBCol = badge == TrayBadgeState.AllReadyGreen ? (byte)129 : (byte)11;

            const int ss = 4;
            const float invSamples = 1f / (ss * ss);
            int[] pixels = new int[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float sumA = 0f, sumR = 0f, sumG = 0f, sumB = 0f;

                    for (int sy = 0; sy < ss; sy++)
                    {
                        float py = y + (sy + 0.5f) / ss;
                        for (int sx = 0; sx < ss; sx++)
                        {
                            float px = x + (sx + 0.5f) / ss;

                            float baseSdf = SquircleSdf(px, py, center, center, baseHalf, 4.6f);
                            bool inBase = baseSdf <= 0f;
                            float sA = 0f, sR = 0f, sG = 0f, sB = 0f;

                            if (inBase)
                            {
                                // 深曜石蓝黑垂直渐变 #1A2540 -> #0A101E
                                float vt = Math.Clamp((py - (center - baseHalf)) / (baseHalf * 2f), 0f, 1f);
                                sA = 1f;
                                sR = (26f + (10f - 26f) * vt) / 255f;
                                sG = (37f + (16f - 37f) * vt) / 255f;
                                sB = (64f + (30f - 64f) * vt) / 255f;

                                // 顶部内部柔和冷白高光（底部归零，无外圈硬边）
                                float innerEdge = -baseSdf;
                                float topRimBand = MathF.Max(0.8f, size * 0.045f);
                                if (innerEdge < topRimBand && vt < 0.45f)
                                {
                                    float rimFade = (1f - vt / 0.45f) * (1f - innerEdge / topRimBand) * 0.22f;
                                    sR += (0.90f - sR) * rimFade;
                                    sG += (0.96f - sG) * rimFade;
                                    sB += (1.00f - sB) * rimFade;
                                }

                                // 左侧磁吸轨道背后柔和冰蓝环境晕光
                                float gdx = (px - railCx) / (size * 0.30f);
                                float gdy = (py - railCy) / (size * 0.40f);
                                float glow = MathF.Exp(-(gdx * gdx + gdy * gdy) * 1.9f) * 0.30f;
                                sR += (56f / 255f - sR) * glow;
                                sG += (189f / 255f - sG) * glow;
                                sB += (248f / 255f - sB) * glow;

                                // 右侧圆角磨砂玻璃窗口框（半透冷蓝内填充 + 亮冰白/冰青内描边）
                                float cardSdf = RoundedRectSdf(px, py, cardCx - cardHw, cardCy - cardHh, cardHw * 2f, cardHh * 2f, cardR);
                                if (cardSdf <= 0f)
                                {
                                    float fillA = 0.20f;
                                    sR += (0.68f - sR) * fillA;
                                    sG += (0.85f - sG) * fillA;
                                    sB += (1.00f - sB) * fillA;

                                    if (-cardSdf <= cardStroke)
                                    {
                                        float ct = Math.Clamp(((px - (cardCx - cardHw)) + (py - (cardCy - cardHh))) / ((cardHw + cardHh) * 2f), 0f, 1f);
                                        float br = 0.96f + (0.49f - 0.96f) * ct;
                                        float bg = 0.98f + (0.83f - 0.98f) * ct;
                                        float bb = 1.00f + (0.99f - 1.00f) * ct;
                                        float ba = 0.94f + (0.72f - 0.94f) * ct;
                                        sR += (br - sR) * ba;
                                        sG += (bg - sG) * ba;
                                        sB += (bb - sB) * ba;
                                    }
                                }

                                // 左侧冰蓝渐变磁吸轨道（#7DD3FC -> #38BDF8 -> #6366F1）
                                if (RoundedRectSdf(px, py, railCx - railHw, railCy - railHh, railHw * 2f, railHh * 2f, railHw) <= 0f)
                                {
                                    float rt = Math.Clamp((py - (railCy - railHh)) / (railHh * 2f), 0f, 1f);
                                    if (rt < 0.5f)
                                    {
                                        float t2 = rt * 2f;
                                        sR = (125f + (56f - 125f) * t2) / 255f;
                                        sG = (211f + (189f - 211f) * t2) / 255f;
                                        sB = (252f + (248f - 252f) * t2) / 255f;
                                    }
                                    else
                                    {
                                        float t2 = (rt - 0.5f) * 2f;
                                        sR = (56f + (99f - 56f) * t2) / 255f;
                                        sG = (189f + (102f - 189f) * t2) / 255f;
                                        sB = (248f + (241f - 248f) * t2) / 255f;
                                    }
                                }

                                // 右上角置顶星点
                                float pdx = px - pinCx;
                                float pdy = py - pinCy;
                                if (pdx * pdx + pdy * pdy <= pinR * pinR)
                                {
                                    sR = 0.96f;
                                    sG = 0.99f;
                                    sB = 1.00f;
                                }
                            }

                            if (badge != TrayBadgeState.None)
                            {
                                float dx = px - dotCx;
                                float dy = py - dotCy;
                                float distDot = MathF.Sqrt(dx * dx + dy * dy);
                                if (distDot <= dotR)
                                {
                                    sA = 1f;
                                    sR = dotRCol / 255f;
                                    sG = dotGCol / 255f;
                                    sB = dotBCol / 255f;
                                }
                                else if (distDot <= cutoutR && inBase)
                                {
                                    sA = 1f;
                                    sR = 12f / 255f;
                                    sG = 18f / 255f;
                                    sB = 34f / 255f;
                                }
                            }

                            if (sA > 0f)
                            {
                                sumA += sA;
                                sumR += sR * sA;
                                sumG += sG * sA;
                                sumB += sB * sA;
                            }
                        }
                    }

                    byte a = (byte)Math.Clamp((int)MathF.Round(sumA * invSamples * 255f), 0, 255);
                    byte r = 0, g = 0, b = 0;
                    if (a > 0 && sumA > 0f)
                    {
                        // Windows HICON 要求 Straight (非预乘) BGRA
                        r = (byte)Math.Clamp((int)MathF.Round(sumR / sumA * 255f), 0, 255);
                        g = (byte)Math.Clamp((int)MathF.Round(sumG / sumA * 255f), 0, 255);
                        b = (byte)Math.Clamp((int)MathF.Round(sumB / sumA * 255f), 0, 255);
                    }
                    else
                    {
                        maskBits[y * maskStride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }

                    pixels[y * size + x] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
            hbmMask = CreateBitmap(size, size, 1, 1, maskBits);
            var ii = new ICONINFO
            {
                fIcon = true,
                hbmMask = hbmMask,
                hbmColor = hbmColor
            };
            return CreateIconIndirect(ref ii);
        }
        finally
        {
            if (hbmMask != IntPtr.Zero) DeleteObject(hbmMask);
            if (hbmColor != IntPtr.Zero) DeleteObject(hbmColor);
        }
    }

    private static float SquircleSdf(float px, float py, float cx, float cy, float half, float power)
    {
        float nx = MathF.Abs(px - cx) / half;
        float ny = MathF.Abs(py - cy) / half;
        if (nx == 0f && ny == 0f) return -half;
        float s = MathF.Pow(MathF.Pow(nx, power) + MathF.Pow(ny, power), 1f / power);
        return (s - 1f) * half;
    }

    private static float RoundedRectSdf(float px, float py, float rx, float ry, float rw, float rh, float radius)
    {
        float cx = rx + rw * 0.5f;
        float cy = ry + rh * 0.5f;
        float hx = MathF.Max(rw * 0.5f - radius, 0f);
        float hy = MathF.Max(rh * 0.5f - radius, 0f);
        float dx = MathF.Max(MathF.Abs(px - cx) - hx, 0f);
        float dy = MathF.Max(MathF.Abs(py - cy) - hy, 0f);
        return MathF.Sqrt(dx * dx + dy * dy) - radius;
    }

    public void Dispose()
    {
        SetVisible(false);
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr hwnd = _hwnd;
            _hwnd = IntPtr.Zero;
            // 销毁前恢复静态默认窗口过程，杜绝非 UI 线程延迟销毁时触发悬空委托回调
            if (s_staticDefProcPtr != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
            {
                NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWLP_WNDPROC, s_staticDefProcPtr);
            }
            if (!NativeMethods.DestroyWindow(hwnd))
            {
                NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }
}
