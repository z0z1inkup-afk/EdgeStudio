using System.Runtime.InteropServices;

namespace SteamEdgeHide;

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

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_staticDefProc;

    private readonly NativeMethods.WndProcDelegate _wndProc;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _isAdded;
    private string _tooltip = "EdgeStudio · 窗口贴边隐藏与置顶";

    public event Action? OpenMainRequested;
    public event Action<int, int>? ContextMenuRequested;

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

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, IntPtr lpBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    public NativeTrayIcon()
    {
        _wndProc = WndProc;
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);

        if (!s_classRegistered)
        {
            s_staticDefProc = NativeMethods.DefWindowProcW;
            var wc = new NativeMethods.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_staticDefProc),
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

        _hIcon = CreateMinimalistHighContrastIcon();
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
            if (mouseMsg is NativeMethods.WM_LBUTTONUP or NativeMethods.WM_LBUTTONDBLCLK)
            {
                OpenMainRequested?.Invoke();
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
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Procedurally renders a crisp 32x32 ARGB minimalist monochrome icon (#09090B squircle + white dock bar).
    /// </summary>
    public static IntPtr CreateMinimalistHighContrastIcon()
    {
        const int size = 32;
        var bih = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hbmColor = CreateDIBSection(IntPtr.Zero, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hbmColor == IntPtr.Zero || bits == IntPtr.Zero)
            return IntPtr.Zero;

        IntPtr hbmMask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
        try
        {
            int[] pixels = new int[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float cov = RoundedRectCoverage(x + 0.5f, y + 0.5f, 2f, 2f, 28f, 28f, 7.5f);
                    if (cov <= 0f) continue;

                    // Base obsidian ink #111114
                    byte r = 17, g = 17, b = 20;

                    // Crisp white docked rail on right (x in 21..25.5, y in 7..25)
                    float railCov = RoundedRectCoverage(x + 0.5f, y + 0.5f, 21f, 7f, 4.5f, 18f, 2f);
                    // Minimalist chevron pointing left (center at x=12, y=16)
                    float dy = MathF.Abs((y + 0.5f) - 16f);
                    float chevronX = 11.2f + dy * 0.85f;
                    float distChevron = dy <= 5.2f ? MathF.Abs((x + 0.5f) - chevronX) : 99f;
                    float chevCov = Math.Clamp(1.65f - distChevron, 0f, 1f);

                    float whiteMix = MathF.Max(railCov, chevCov);
                    r = (byte)Math.Round(r + (255 - r) * whiteMix);
                    g = (byte)Math.Round(g + (255 - g) * whiteMix);
                    b = (byte)Math.Round(b + (255 - b) * whiteMix);

                    byte a = (byte)Math.Round(255 * cov);
                    // Premultiplied ARGB
                    byte pr = (byte)(r * a / 255);
                    byte pg = (byte)(g * a / 255);
                    byte pb = (byte)(b * a / 255);
                    pixels[y * size + x] = (a << 24) | (pr << 16) | (pg << 8) | pb;
                }
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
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

    private static float RoundedRectCoverage(float px, float py, float rx, float ry, float rw, float rh, float radius)
    {
        float cx = rx + rw * 0.5f;
        float cy = ry + rh * 0.5f;
        float hx = rw * 0.5f - radius;
        float hy = rh * 0.5f - radius;
        float dx = MathF.Max(MathF.Abs(px - cx) - hx, 0f);
        float dy = MathF.Max(MathF.Abs(py - cy) - hy, 0f);
        float dist = MathF.Sqrt(dx * dx + dy * dy) - radius;
        return Math.Clamp(0.5f - dist, 0f, 1f);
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
            NativeMethods.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
