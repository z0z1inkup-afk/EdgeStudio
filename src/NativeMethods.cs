using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamEdgeHide;

public sealed record DesktopWindowCandidate(
    IntPtr Hwnd,
    uint Pid,
    string ProcessName,
    string? ExecutablePath,
    string ClassName,
    string Title,
    int Width,
    int Height);

internal static class NativeMethods
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    public delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;
    public const uint SWP_DEFERERASE = 0x2000;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_SYSMENU = 0x00080000;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_MAXIMIZEBOX = 0x00010000;
    public const int WS_MAXIMIZE = 0x01000000;
    public const int WS_DISABLED = 0x08000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_MINIMIZE = 0x20000000;
    public const uint WS_POPUP = 0x80000000;

    /// <summary>
    /// 仅保留决定窗口可缩放形态的结构样式位，剔除 WS_VISIBLE / WS_MINIMIZE / WS_MAXIMIZE / WS_DISABLED 等瞬态显示位，
    /// 防止窗口在 SW_HIDE 与可见态切换时误判为形态改变。
    /// </summary>
    public static int NormalizeWindowFormStyle(int style) =>
        style & ~(WS_VISIBLE | WS_MINIMIZE | WS_MAXIMIZE | WS_DISABLED);
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int WH_MOUSE_LL = 14;
    public const int SM_CXICON = 11;
    public const int SM_CXSMICON = 49;
    public const int SM_CXDOUBLECLK = 36;
    public const int SM_CYDOUBLECLK = 37;
    public const uint LVM_GETSELECTEDCOUNT = 0x1032;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const int DWMWA_NCRENDERING_POLICY = 2;
    public const int DWMNCRP_USEWINDOWSTYLE = 0;
    public const int DWMNCRP_DISABLED = 1;
    public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    public const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    public const uint ULW_ALPHA = 0x00000002;
    public const uint LWA_ALPHA = 0x00000002;
    public const byte AC_SRC_OVER = 0x00;
    public const byte AC_SRC_ALPHA = 0x01;

    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;

    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint GA_ROOT = 2;

    public const uint WM_CLOSE = 0x0010;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_MOUSEACTIVATE = 0x0021;
    public const uint WM_SETICON = 0x0080;
    public const uint WM_GETICON = 0x007F;
    public const int MA_NOACTIVATE = 3;
    public const int GCLP_HICON = -14;
    public const int GCLP_HICONSM = -34;
    public const uint IMAGE_ICON = 1;
    public const uint LR_LOADFROMFILE = 0x00000010;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_APP = 0x8000;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_LBUTTONDBLCLK = 0x0203;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_MBUTTONUP = 0x0208;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_XBUTTONDOWN = 0x020B;
    public const uint WM_XBUTTONUP = 0x020C;
    public const uint WM_CAPTURECHANGED = 0x0215;
    public const uint WM_MOUSELEAVE = 0x02A3;
    public const uint WM_NULL = 0x0000;
    public const uint WM_CONTEXTMENU = 0x007B;

    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_SYSTEM_MENUSTART = 0x0004;
    public const uint EVENT_SYSTEM_MENUEND = 0x0005;
    public const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
    public const uint EVENT_SYSTEM_MENUPOPUPEND = 0x0007;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_FOCUS = 0x8005;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint RDW_INVALIDATE = 0x0001;
    public const uint RDW_ERASE = 0x0004;
    public const uint RDW_ALLCHILDREN = 0x0080;
    public const uint RDW_FRAME = 0x0400;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;
    public const int OBJID_WINDOW = 0;
    public const int OBJID_CLIENT = -4;
    public const int CHILDID_SELF = 0;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    public const uint NIN_SELECT = 0x0400;
    public const uint INPUT_MOUSE = 0;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;

    public const uint WM_QUERYENDSESSION = 0x0011;
    public const uint WM_ENDSESSION = 0x0016;
    public const uint WM_SIZE = 0x0005;
    public const uint WM_SHOWWINDOW = 0x0018;
    public const uint WM_GETMINMAXINFO = 0x0024;
    public const uint WM_NCHITTEST = 0x0084;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;
    public const uint WM_SETTINGCHANGE = 0x001A;
    public const uint WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWCP_ROUND = 2;
    public const uint TME_LEAVE = 0x00000002;
    public const int IDC_HAND = 32649;
    public const int IDC_ARROW = 32512;
    public const int IDC_SIZEALL = 32646;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    private static readonly HashSet<string> SystemIgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow",
        "EdgeStudio_PinBorder_Wnd",
        "EdgeStudio_Bookmark_Wnd",
        "EdgeStudio_TrayHost_Wnd",
        "EdgeStudio_HotkeySink_Wnd"
    };

    [StructLayout(LayoutKind.Sequential)]
    public struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;

        public bool Contains(POINT pt, int inflate = 0) =>
            pt.X >= Left - inflate && pt.X <= Right + inflate &&
            pt.Y >= Top - inflate && pt.Y <= Bottom + inflate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("shell32.dll")]
    public static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public const int SW_HIDE = 0;
    public const int SW_MAXIMIZE = 3;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;
    private const uint STILL_ACTIVE = 259;
    private const int ERROR_ACCESS_DENIED = 5;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    private static readonly object s_taskbarSyncLock = new();
    private static readonly HashSet<IntPtr> s_hiddenSystemTaskbars = [];

    public static List<long> GetHiddenSystemTaskbarHandlesSnapshot()
    {
        lock (s_taskbarSyncLock)
        {
            var list = new List<long>(s_hiddenSystemTaskbars.Count);
            foreach (IntPtr h in s_hiddenSystemTaskbars)
            {
                list.Add(h.ToInt64());
            }
            return list;
        }
    }

    public static bool IsTargetWindowElevatedBlocked(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return WindowRestoreHelper.IsProcessElevatedOrInaccessible(pid);
    }

    public static bool SyncSystemTaskbarsForFullscreen(IntPtr activeFullscreenMonitor)
    {
        bool changed = false;
        lock (s_taskbarSyncLock)
        {
            if (s_hiddenSystemTaskbars.Count > 0)
            {
                var toRestore = new List<IntPtr>();
                foreach (IntPtr tb in s_hiddenSystemTaskbars)
                {
                    if (!IsWindow(tb))
                    {
                        toRestore.Add(tb);
                        continue;
                    }

                    IntPtr tbMon = MonitorFromWindow(tb, MONITOR_DEFAULTTONEAREST);
                    if (activeFullscreenMonitor == IntPtr.Zero || tbMon != activeFullscreenMonitor)
                    {
                        ShowWindow(tb, SW_SHOWNOACTIVATE);
                        toRestore.Add(tb);
                    }
                }

                foreach (IntPtr tb in toRestore)
                {
                    if (s_hiddenSystemTaskbars.Remove(tb))
                        changed = true;
                }
            }

            if (activeFullscreenMonitor == IntPtr.Zero)
                return changed;

            IntPtr primaryTray = FindWindowW("Shell_TrayWnd", null);
            if (primaryTray != IntPtr.Zero &&
                MonitorFromWindow(primaryTray, MONITOR_DEFAULTTONEAREST) == activeFullscreenMonitor &&
                IsWindowVisible(primaryTray))
            {
                ShowWindow(primaryTray, SW_HIDE);
                if (s_hiddenSystemTaskbars.Add(primaryTray))
                    changed = true;
            }

            IntPtr secTray = IntPtr.Zero;
            while ((secTray = FindWindowExW(IntPtr.Zero, secTray, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                if (MonitorFromWindow(secTray, MONITOR_DEFAULTTONEAREST) == activeFullscreenMonitor &&
                    IsWindowVisible(secTray))
                {
                    ShowWindow(secTray, SW_HIDE);
                    if (s_hiddenSystemTaskbars.Add(secTray))
                        changed = true;
                }
            }
        }
        return changed;
    }

    public static void RestoreHiddenSystemTaskbars() =>
        SyncSystemTaskbarsForFullscreen(IntPtr.Zero);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT Point);

    public const uint GW_OWNER = 4;

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    public static bool IsWindowCloaked(IntPtr hWnd) =>
        DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    public static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    public static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        ref MINMAXINFO lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref POINT pptDst,
        ref SIZE psize,
        IntPtr hdcSrc,
        ref POINT pptSrc,
        uint crKey,
        ref BLENDFUNCTION pblend,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr ho);

    public const int RGN_ERROR = 0;
    public const int NULLREGION = 1;
    public const int SIMPLEREGION = 2;
    public const int COMPLEXREGION = 3;

    [DllImport("user32.dll")]
    public static extern int GetWindowRgnBox(IntPtr hWnd, out RECT lprc);

    [DllImport("user32.dll")]
    public static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);

    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    public static extern int OffsetRgn(IntPtr hrgn, int x, int y);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetObjectW(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbm,
        uint start,
        uint cLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFOHEADER lpbmi,
        uint usage);

    [DllImport("user32.dll")]
    public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    public static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll")]
    public static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    public static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        IntPtr[]? phiconLarge,
        IntPtr[]? phiconSmall,
        uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr ExtractAssociatedIconW(
        IntPtr hInst,
        StringBuilder lpIconPath,
        ref ushort lpiIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFOW psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetColorizationColor(out uint pcrColorization, out bool pfOpaqueBlend);

    public static void SetWindowImmersiveDarkMode(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return;
        try
        {
            int useDark = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch
        {
            // Ignore on unsupported configurations
        }
    }

    public static void SetDwmTransitionsDisabled(IntPtr hwnd, bool disabled)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return;
        try
        {
            int val = disabled ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref val, sizeof(int));
        }
        catch
        {
            // Ignore on unsupported/elevated windows
        }
    }

    /// <summary>
    /// 透明驻留隐藏期间静音/恢复 DWM 非客户区渲染与 Win11 边框色，彻底杜绝幽灵空框与阴影残留。
    /// </summary>
    public static void SetDwmTransparentHideVisualMuted(IntPtr hwnd, bool muted)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return;
        try
        {
            int ncPolicy = muted ? DWMNCRP_DISABLED : DWMNCRP_USEWINDOWSTYLE;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(int));
        }
        catch { }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            try
            {
                int borderColor = muted ? DWMWA_COLOR_NONE : DWMWA_COLOR_DEFAULT;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            }
            catch { }
        }
    }

    public static void SetWindowCornerPreference(IntPtr hwnd, int preference)
    {
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        try
        {
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch
        {
            // Ignore on unsupported configurations
        }
    }

    public static uint GetMonitorDpi(IntPtr hMonitor)
    {
        if (hMonitor != IntPtr.Zero)
        {
            try
            {
                if (GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                {
                    return dpiX;
                }
            }
            catch
            {
                // Fallback below
            }
        }
        return 96;
    }

    public static (RECT WorkArea, RECT MonitorArea)? GetMonitorAreas(IntPtr hMonitor)
    {
        if (hMonitor == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(hMonitor, ref mi) ? (mi.rcWork, mi.rcMonitor) : null;
    }

    public static RECT? GetMonitorWorkArea(IntPtr hWnd)
    {
        IntPtr hMon = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(hMon, ref mi) ? mi.rcWork : null;
    }

    public const int GWLP_WNDPROC = -4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    public static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        uint dwFlags,
        StringBuilder lpExeName,
        ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    public static bool IsProcessAlive(uint pid)
    {
        if (pid == 0) return false;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        }
        try
        {
            return GetExitCodeProcess(hProc, out uint exitCode) && exitCode == STILL_ACTIVE;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW lpofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAMEW lpofn);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TaskbarHrInitDelegate(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TaskbarTabDelegate(IntPtr pThis, IntPtr hWnd);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComReleaseDelegate(IntPtr pThis);

    public static bool SetTaskbarIconVisible(IntPtr hWnd, bool visible)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return false;

        Guid clsid = new("56FDF344-FD6D-11d0-958A-006097C9A090");
        Guid iid = new("56FDF342-FD6D-11d0-958A-006097C9A090");

        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out IntPtr ptr);
        if (hr != 0 || ptr == IntPtr.Zero)
            return false;

        try
        {
            IntPtr vtbl = Marshal.ReadIntPtr(ptr);
            var hrInit = Marshal.GetDelegateForFunctionPointer<TaskbarHrInitDelegate>(Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size));
            if (hrInit(ptr) != 0)
                return false;

            int slot = visible ? 4 : 5; // Slot 4 = AddTab, Slot 5 = DeleteTab
            var tabFn = Marshal.GetDelegateForFunctionPointer<TaskbarTabDelegate>(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
            return tabFn(ptr, hWnd) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            IntPtr vtbl = Marshal.ReadIntPtr(ptr);
            var release = Marshal.GetDelegateForFunctionPointer<ComReleaseDelegate>(Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size));
            release(ptr);
        }
    }

    public static bool IsSystemIgnoredClass(string className) =>
        string.IsNullOrWhiteSpace(className) || SystemIgnoredClasses.Contains(className);

    public static bool IsLeftMouseButtonDown() =>
        (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    public static bool IsKeyDown(int vk) =>
        (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static string GetWindowTitle(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        int len = GetWindowText(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public static string GetWindowClass(IntPtr hWnd)
    {
        var sb = new StringBuilder(128);
        int len = GetClassName(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public static RECT? GetMonitorBounds(IntPtr hWnd)
    {
        IntPtr hMon = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(hMon, ref mi) ? mi.rcMonitor : null;
    }

    public static (RECT WorkArea, RECT MonitorArea)? GetWorkAreaFromPoint(POINT pt)
    {
        IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(hMon, ref mi) ? (mi.rcWork, mi.rcMonitor) : null;
    }

    public static string? GetProcessFullPath(uint pid)
    {
        if (pid == 0) return null;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0
                ? sb.ToString(0, size)
                : null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static readonly ConcurrentDictionary<string, string?> s_exeDescCache = new(StringComparer.OrdinalIgnoreCase);

    public static string? GetExecutableFriendlyDescription(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;

        return s_exeDescCache.GetOrAdd(exePath, static path =>
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                var info = FileVersionInfo.GetVersionInfo(path);
                string? desc = info.FileDescription?.Trim();
                if (string.IsNullOrWhiteSpace(desc) || IsGenericSystemProductName(desc))
                {
                    desc = info.ProductName?.Trim();
                }
                if (string.IsNullOrWhiteSpace(desc) || IsGenericSystemProductName(desc))
                    return null;

                if (desc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    desc = desc[..^4].Trim();

                return string.IsNullOrWhiteSpace(desc) ? null : desc;
            }
            catch
            {
                return null;
            }
        });
    }

    private static bool IsGenericSystemProductName(string text) =>
        text.Contains("Windows", StringComparison.OrdinalIgnoreCase) &&
        text.Contains("Operating System", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeCompactToken(string text) =>
        new(text.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '_')).ToArray());

    private static bool LooksLikeShortPureAppName(string? title, string procName)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;
        string t = title.Trim();
        if (t.Length > 10 || t.Contains("...") || t.Contains(" - ") || t.Contains(" — ") ||
            t.Contains('\\') || t.Contains('/') || t.Contains(':'))
        {
            return false;
        }
        return !string.Equals(t, procName, StringComparison.OrdinalIgnoreCase) &&
               t.Any(c => c > 127);
    }

    /// <summary>
    /// 解析软件主体友好名称（First Read 主标题）：
    /// - 名称与进程名一致或仅空格/连字符差异时直接返回软件名（如 Antigravity、Clash Verge、哔哩哔哩）；
    /// - 中文/产品名与英文进程名互补时返回组合名（如 微信 (Weixin)、Windows 资源管理器 (explorer)、Google Chrome (chrome)）。
    /// </summary>
    public static string ResolveAppFriendlyName(string processName, string? exePath = null, string? windowTitle = null)
    {
        string cleanProc = BindTargetRule.CleanProcessName(processName);
        if (string.IsNullOrWhiteSpace(cleanProc))
            return "未知应用";

        string? desc = GetExecutableFriendlyDescription(exePath);

        if (!string.IsNullOrWhiteSpace(desc))
        {
            if (string.Equals(NormalizeCompactToken(desc), NormalizeCompactToken(cleanProc), StringComparison.OrdinalIgnoreCase))
            {
                if (LooksLikeShortPureAppName(windowTitle, cleanProc))
                {
                    return $"{windowTitle!.Trim()} ({cleanProc})";
                }
                return desc;
            }

            return $"{desc} ({cleanProc})";
        }

        if (LooksLikeShortPureAppName(windowTitle, cleanProc))
        {
            return $"{windowTitle!.Trim()} ({cleanProc})";
        }

        return cleanProc;
    }

    public static string? GetProcessExeName(uint pid)
    {
        string? full = GetProcessFullPath(pid);
        return full != null ? Path.GetFileNameWithoutExtension(full) : null;
    }

    public static string? ShowOpenExeOrShortcutDialog(IntPtr ownerHwnd)
    {
        const int maxChars = 1024;
        IntPtr fileBuffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            Marshal.WriteInt16(fileBuffer, 0, 0);
            var ofn = new OPENFILENAMEW
            {
                lStructSize = Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = ownerHwnd,
                lpstrFilter = "应用程序或桌面快捷方式 (*.exe;*.lnk)\0*.exe;*.lnk\0可执行程序 (*.exe)\0*.exe\0所有文件 (*.*)\0*.*\0\0",
                nFilterIndex = 1,
                lpstrFile = fileBuffer,
                nMaxFile = maxChars,
                lpstrTitle = "选择要绑定贴边隐藏的软件 (.exe 或快捷方式 .lnk)",
                // OFN_EXPLORER (0x00080000) | OFN_FILEMUSTEXIST (0x00001000) | OFN_PATHMUSTEXIST (0x00000800) | OFN_NOCHANGEDIR (0x00000008)
                Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008
            };

            if (GetOpenFileNameW(ref ofn))
            {
                return Marshal.PtrToStringUni(fileBuffer);
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
        }
    }

    public static string? ResolveShortcutTarget(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        if (!filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return filePath;

        object? shell = null;
        object? shortcut = null;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            shell = Activator.CreateInstance(shellType);
            if (shell == null) return null;

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                [filePath]);
            if (shortcut == null) return null;

            string? target = shortcut.GetType().InvokeMember(
                "TargetPath",
                BindingFlags.GetProperty,
                null,
                shortcut,
                null) as string;

            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut))
                Marshal.FinalReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }

    public static List<DesktopWindowCandidate> EnumDesktopApplicationWindows(bool includeMinimized = false)
    {
        var results = new List<DesktopWindowCandidate>();
        uint selfPid = (uint)Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;

            bool isMinimized = IsIconic(hWnd);
            if (isMinimized && !includeMinimized)
                return true;

            int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TRANSPARENT) != 0 || (exStyle & WS_EX_TOOLWINDOW) != 0)
                return true;

            // 过滤 Windows 10/11 被 DWM 隐藏的 UWP 挂起进程、小组件及非当前虚拟桌面“幽灵窗口”
            if (IsWindowCloaked(hWnd))
                return true;

            string cls = GetWindowClass(hWnd);
            if (IsSystemIgnoredClass(cls))
                return true;

            string title = GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;

            RECT rect;
            if (isMinimized)
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!GetWindowPlacement(hWnd, ref wp))
                    return true;
                rect = wp.rcNormalPosition;
            }
            else if (!GetWindowRect(hWnd, out rect))
            {
                return true;
            }

            if (rect.Width < 100 || rect.Height < 80)
                return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            string? fullPath = GetProcessFullPath(pid);
            string? procName = fullPath != null ? Path.GetFileNameWithoutExtension(fullPath) : null;
            if (string.IsNullOrWhiteSpace(procName) ||
                string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && rect.Width < 120)
            {
                return true;
            }

            results.Add(new DesktopWindowCandidate(
                hWnd,
                pid,
                procName,
                fullPath,
                cls,
                title,
                rect.Width,
                rect.Height));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public static HashSet<string> GetRunningProcessNamesSnapshot()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int selfPid = Environment.ProcessId;
        System.Diagnostics.Process[] procs;
        try
        {
            procs = System.Diagnostics.Process.GetProcesses();
        }
        catch
        {
            return names;
        }

        foreach (var p in procs)
        {
            try
            {
                if (p.Id == selfPid || p.Id == 0)
                    continue;
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                {
                    names.Add(p.ProcessName);
                }
            }
            catch
            {
                // Ignore transient/protected processes
            }
            finally
            {
                p.Dispose();
            }
        }
        return names;
    }

    public static bool TryGetVisibleWindowFrameBounds(IntPtr hWnd, out RECT bounds)
    {
        bounds = default;
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd) || !IsWindowVisible(hWnd) || IsIconic(hWnd))
            return false;

        if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0 &&
            dwmRect.Width > 8 && dwmRect.Height > 8)
        {
            bounds = dwmRect;
            return true;
        }

        return GetWindowRect(hWnd, out bounds) && bounds.Width > 8 && bounds.Height > 8;
    }

    public static bool IsPointOnDesktopBlankArea(POINT pt)
    {
        IntPtr hit = WindowFromPoint(pt);
        if (hit == IntPtr.Zero)
            return false;

        IntPtr root = GetAncestor(hit, GA_ROOT);
        if (root == IntPtr.Zero) root = hit;

        string rootCls = GetWindowClass(root);
        if (rootCls is not ("Progman" or "WorkerW"))
            return false;

        GetWindowThreadProcessId(root, out uint pid);
        string? proc = GetProcessExeName(pid);
        if (!string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase))
            return false;

        string hitCls = GetWindowClass(hit);
        if (string.Equals(hitCls, "SysListView32", StringComparison.OrdinalIgnoreCase))
        {
            IntPtr ok = SendMessageTimeoutW(
                hit,
                LVM_GETSELECTEDCOUNT,
                IntPtr.Zero,
                IntPtr.Zero,
                SMTO_ABORTIFHUNG,
                60,
                out IntPtr selectedCount);
            if (ok != IntPtr.Zero && selectedCount.ToInt64() > 0)
            {
                // An icon on the desktop is selected under the click — never interfere with opening desktop icons
                return false;
            }
            return true;
        }

        return hitCls is "SHELLDLL_DefView" or "Progman" or "WorkerW";
    }

    public readonly record struct WindowResizabilityProbe(
        bool IsResizable,
        bool HasThickFrame,
        bool HasMaximizeBox,
        int Style,
        int MinTrackWidth,
        int MinTrackHeight,
        int MaxTrackWidth,
        int MaxTrackHeight,
        bool? NcHitTestResizable,
        string Reason);

    public static WindowResizabilityProbe ProbeWindowResizability(
        IntPtr hwnd,
        bool? cachedVisibleResizable = null,
        int cachedStyle = 0)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return new WindowResizabilityProbe(false, false, false, 0, 0, 0, 0, 0, null, "invalid");

        int rawStyle = GetWindowLong(hwnd, GWL_STYLE);
        int style = NormalizeWindowFormStyle(rawStyle);
        int normCachedStyle = NormalizeWindowFormStyle(cachedStyle);
        bool hasThickFrame = (style & WS_THICKFRAME) != 0;
        bool hasMaxBox = (style & WS_MAXIMIZEBOX) != 0;

        if (!hasThickFrame)
        {
            return new WindowResizabilityProbe(false, false, hasMaxBox, style, 0, 0, 0, 0, null, "no-thickframe");
        }

        int minW = 0, minH = 0, maxW = 0, maxH = 0;
        try
        {
            var mmi = new MINMAXINFO
            {
                ptMinTrackSize = new POINT { X = 0, Y = 0 },
                ptMaxTrackSize = new POINT { X = 100000, Y = 100000 }
            };
            if (SendMessageTimeoutW(hwnd, WM_GETMINMAXINFO, IntPtr.Zero, ref mmi, SMTO_ABORTIFHUNG, 80, out _) != IntPtr.Zero)
            {
                if (mmi.ptMinTrackSize.X > 0 && mmi.ptMinTrackSize.X < 100000) minW = mmi.ptMinTrackSize.X;
                if (mmi.ptMinTrackSize.Y > 0 && mmi.ptMinTrackSize.Y < 100000) minH = mmi.ptMinTrackSize.Y;
                if (mmi.ptMaxTrackSize.X > 0 && mmi.ptMaxTrackSize.X < 100000) maxW = mmi.ptMaxTrackSize.X;
                if (mmi.ptMaxTrackSize.Y > 0 && mmi.ptMaxTrackSize.Y < 100000) maxH = mmi.ptMaxTrackSize.Y;

                if (maxW > 0 && maxH > 0 && minW > 0 && minH > 0 &&
                    maxW <= minW + 8 && maxH <= minH + 8)
                {
                    return new WindowResizabilityProbe(false, hasThickFrame, hasMaxBox, style, minW, minH, maxW, maxH, null, "mmi-fixed");
                }
            }
        }
        catch
        {
        }

        // 具备 WS_THICKFRAME 且有 WS_MAXIMIZEBOX 且未被 MINMAXINFO 锁死的主窗口直接视为可缩放，
        // 避免 CEF/Electron/自绘无边框窗口（如网易云音乐 OrpheusBrowserHost）对 WM_NCHITTEST 返回 HTCLIENT 时被误判为固定弹窗。
        if (hasMaxBox)
        {
            return new WindowResizabilityProbe(true, hasThickFrame, true, style, minW, minH, maxW, maxH, null, "thickframe-maxbox");
        }

        bool isVisible = IsWindowVisible(hwnd);
        if (isVisible && !IsIconic(hwnd) && !IsZoomed(hwnd) && GetWindowRect(hwnd, out var raw))
        {
            RECT ext = raw;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0 &&
                dwmRect.Width > 8 && dwmRect.Height > 8)
            {
                ext = dwmRect;
            }

            if (ext.Width >= 40 && ext.Height >= 40)
            {
                Span<(int X, int Y)> pts =
                [
                    (ext.Right - 1, ext.Bottom - 1),
                    (ext.Right - 2, ext.Bottom - 2),
                    (raw.Right - 2, raw.Bottom - 2),
                    (ext.Right - 1, ext.Top + ext.Height / 2),
                    (ext.Left + ext.Width / 2, ext.Bottom - 1)
                ];

                bool anyResponded = false;
                foreach (var pt in pts)
                {
                    IntPtr lParam = new(unchecked((int)(((uint)(ushort)(short)pt.Y << 16) | (ushort)(short)pt.X)));
                    if (SendMessageTimeoutW(hwnd, WM_NCHITTEST, IntPtr.Zero, lParam, SMTO_ABORTIFHUNG, 50, out IntPtr hitRes) != IntPtr.Zero)
                    {
                        anyResponded = true;
                        long hit = hitRes.ToInt64();
                        if (hit >= HTLEFT && hit <= HTBOTTOMRIGHT)
                        {
                            return new WindowResizabilityProbe(true, hasThickFrame, hasMaxBox, style, minW, minH, maxW, maxH, true, "nchittest-resizable");
                        }
                    }
                }

                if (anyResponded)
                {
                    return new WindowResizabilityProbe(false, hasThickFrame, hasMaxBox, style, minW, minH, maxW, maxH, false, "nchittest-fixed");
                }
            }
        }

        if (!isVisible && cachedVisibleResizable.HasValue && normCachedStyle == style)
        {
            return new WindowResizabilityProbe(cachedVisibleResizable.Value, hasThickFrame, hasMaxBox, style, minW, minH, maxW, maxH, null, "cached-visible");
        }

        return new WindowResizabilityProbe(false, hasThickFrame, false, style, minW, minH, maxW, maxH, null, "no-maxbox");
    }

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    // ───────────────────────── 通用文件打开/保存对话框、多显示器枚举与 DPAPI 加密 ─────────────────────────

    public static string? ShowOpenFileDialog(IntPtr ownerHwnd, string title, string filter)
    {
        const int maxChars = 1024;
        IntPtr fileBuffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            Marshal.WriteInt16(fileBuffer, 0, 0);
            var ofn = new OPENFILENAMEW
            {
                lStructSize = Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = ownerHwnd,
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile = fileBuffer,
                nMaxFile = maxChars,
                lpstrTitle = title,
                Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008
            };
            return GetOpenFileNameW(ref ofn) ? Marshal.PtrToStringUni(fileBuffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
        }
    }

    public static string? ShowSaveFileDialog(IntPtr ownerHwnd, string title, string filter, string defaultFileName, string defaultExt)
    {
        const int maxChars = 1024;
        IntPtr fileBuffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            string seed = string.IsNullOrWhiteSpace(defaultFileName) ? "" : defaultFileName.Trim();
            if (seed.Length >= maxChars - 1) seed = seed[..(maxChars - 2)];
            byte[] seedBytes = Encoding.Unicode.GetBytes(seed + "\0");
            Marshal.Copy(seedBytes, 0, fileBuffer, seedBytes.Length);

            var ofn = new OPENFILENAMEW
            {
                lStructSize = Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = ownerHwnd,
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile = fileBuffer,
                nMaxFile = maxChars,
                lpstrTitle = title,
                lpstrDefExt = defaultExt,
                // OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
                Flags = 0x00080000 | 0x00000002 | 0x00000800 | 0x00000008
            };
            return GetSaveFileNameW(ref ofn) ? Marshal.PtrToStringUni(fileBuffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
        }
    }

    public readonly record struct MonitorDisplayInfo(
        int Index,
        IntPtr Handle,
        bool IsPrimary,
        RECT MonitorArea,
        RECT WorkArea,
        uint Dpi);

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    public static List<MonitorDisplayInfo> GetAllMonitorsInfo()
    {
        var raw = new List<(IntPtr Handle, bool IsPrimary, RECT Mon, RECT Work, uint Dpi)>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    bool primary = (mi.dwFlags & 1u) != 0;
                    uint dpi = GetMonitorDpi(hMon);
                    raw.Add((hMon, primary, mi.rcMonitor, mi.rcWork, dpi));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        raw.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            int cmpX = a.Mon.Left.CompareTo(b.Mon.Left);
            return cmpX != 0 ? cmpX : a.Mon.Top.CompareTo(b.Mon.Top);
        });

        var result = new List<MonitorDisplayInfo>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            var item = raw[i];
            result.Add(new MonitorDisplayInfo(i, item.Handle, item.IsPrimary, item.Mon, item.Work, item.Dpi));
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string DpapiProtectString(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        byte[] bytes = Encoding.UTF8.GetBytes(plainText);
        IntPtr inPtr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, inPtr, bytes.Length);
            var inBlob = new DATA_BLOB { cbData = bytes.Length, pbData = inPtr };
            if (!CryptProtectData(ref inBlob, "EdgeStudio.TrayPrivacy", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob) ||
                outBlob.pbData == IntPtr.Zero || outBlob.cbData <= 0)
            {
                return string.Empty;
            }

            try
            {
                byte[] cipher = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, cipher, 0, outBlob.cbData);
                return Convert.ToBase64String(cipher);
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }

    public static string? DpapiUnprotectString(string? base64Cipher)
    {
        if (string.IsNullOrWhiteSpace(base64Cipher))
            return null;

        byte[] cipher;
        try
        {
            cipher = Convert.FromBase64String(base64Cipher.Trim());
        }
        catch
        {
            return null;
        }

        if (cipher.Length == 0)
            return null;

        IntPtr inPtr = Marshal.AllocHGlobal(cipher.Length);
        try
        {
            Marshal.Copy(cipher, 0, inPtr, cipher.Length);
            var inBlob = new DATA_BLOB { cbData = cipher.Length, pbData = inPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob) ||
                outBlob.pbData == IntPtr.Zero || outBlob.cbData < 0)
            {
                return null;
            }

            try
            {
                if (outBlob.cbData == 0) return string.Empty;
                byte[] plain = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }
}
