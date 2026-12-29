using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamEdgeHide
{
    public sealed class RestoreSummary
    {
        public int WindowsRestored { get; set; }
        public int WindowsSkipped { get; set; }
        public int TrayIconsRestored { get; set; }
        public int SystemTaskbarsRestored { get; set; }
        public int Failures { get; set; }
        public List<string> Notes { get; private set; }

        public RestoreSummary()
        {
            Notes = new List<string>();
        }
    }

    public static class WindowRestoreHelper
    {
        private const uint WM_NULL = 0x0000;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_SHOW = 5;
        private const int SW_RESTORE = 9;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;
        private const int DWMWA_NCRENDERING_POLICY = 2;
        private const int DWMNCRP_USEWINDOWSTYLE = 0;
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_LAYERED = 0x00080000;
        private const uint LWA_ALPHA = 0x00000002;
        private const uint RDW_INVALIDATE = 0x0001;
        private const uint RDW_ERASE = 0x0004;
        private const uint RDW_ALLCHILDREN = 0x0080;
        private const uint RDW_FRAME = 0x0400;

        private static readonly IntPtr HWND_TOP = IntPtr.Zero;
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        private const uint MONITOR_DEFAULTTONULL = 0x00000000;
        private const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_QUERY = 0x0008;
        private const int TokenElevation = 20;

        private const uint TB_HIDEBUTTON = 0x0404;
        private const uint NIM_MODIFY = 0x00000001;
        private const uint NIF_STATE = 0x00000008;
        private const uint NIF_GUID = 0x00000020;
        private const uint NIS_HIDDEN = 0x00000001;

        private const uint COINIT_APARTMENTTHREADED = 0x2;
        private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
        private const int CO_E_NOTINITIALIZED = unchecked((int)0x800401F0);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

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
        private struct TOKEN_ELEVATION
        {
            public int TokenIsElevated;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TaskbarHrInitDelegate(IntPtr pThis);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TaskbarTabDelegate(IntPtr pThis, IntPtr hWnd);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ComReleaseDelegate(IntPtr pThis);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowW(string lpClassName, IntPtr lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string lpszClass, IntPtr lpszWindow);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(
            IntPtr TokenHandle,
            int TokenInformationClass,
            IntPtr TokenInformation,
            int TokenInformationLength,
            out int ReturnLength);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            ref Guid riid,
            out IntPtr ppv);

        private static int s_selfElevatedState = -1;

        public static bool IsWindowHung(IntPtr hwnd, uint timeoutMs)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                return false;
            }
            IntPtr result;
            IntPtr ok = SendMessageTimeoutW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, timeoutMs, out result);
            return ok == IntPtr.Zero;
        }

        public static bool IsHandleOwnedBy(IntPtr hwnd, uint expectedPid, string expectedProcessName)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                return false;
            }

            uint currentPid;
            GetWindowThreadProcessId(hwnd, out currentPid);
            if (currentPid == 0)
            {
                return false;
            }
            if (expectedPid != 0 && currentPid != expectedPid)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(expectedProcessName))
            {
                string actualName = TryGetProcessExeName(currentPid);
                if (!string.IsNullOrEmpty(actualName))
                {
                    if (!string.Equals(actualName, expectedProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        public static bool IsCurrentProcessElevated()
        {
            int cached = s_selfElevatedState;
            if (cached >= 0)
            {
                return cached == 1;
            }

            bool elevated = CheckProcessElevated(Process.GetCurrentProcess().Handle);
            s_selfElevatedState = elevated ? 1 : 0;
            return elevated;
        }

        public static bool IsProcessElevatedOrInaccessible(uint pid)
        {
            if (pid == 0 || IsCurrentProcessElevated())
            {
                return false;
            }

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                // 无法以受限权限打开目标进程句柄，保守视作受 UIPI / 保护机制隔离
                return true;
            }

            try
            {
                return CheckProcessElevated(hProc);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private static bool CheckProcessElevated(IntPtr hProcess)
        {
            IntPtr hToken;
            if (!OpenProcessToken(hProcess, TOKEN_QUERY, out hToken))
            {
                return false;
            }

            try
            {
                int size = Marshal.SizeOf(typeof(TOKEN_ELEVATION));
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int returned;
                    if (GetTokenInformation(hToken, TokenElevation, buffer, size, out returned))
                    {
                        var raw = Marshal.PtrToStructure(buffer, typeof(TOKEN_ELEVATION));
                        if (!(raw is TOKEN_ELEVATION)) return false;
                        TOKEN_ELEVATION elevation = (TOKEN_ELEVATION)raw;
                        return elevation.TokenIsElevated != 0;
                    }
                    return false;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(hToken);
            }
        }

        private static string TryGetProcessExeName(uint pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                return string.Empty;
            }

            try
            {
                var sb = new StringBuilder(512);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref size) && size > 0)
                {
                    return Path.GetFileNameWithoutExtension(sb.ToString(0, size)) ?? string.Empty;
                }
                return string.Empty;
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private sealed class TaskbarListScope : IDisposable
        {
            private IntPtr _ptr;
            private bool _comInitialized;
            private bool _initialized;

            public bool TryAddTab(IntPtr hwnd)
            {
                if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                {
                    return false;
                }

                if (!_initialized)
                {
                    _initialized = true;
                    InitCom();
                }

                if (_ptr == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    IntPtr vtbl = Marshal.ReadIntPtr(_ptr);
                    // Slot 4 = ITaskbarList::AddTab
                    TaskbarTabDelegate addTab = (TaskbarTabDelegate)Marshal.GetDelegateForFunctionPointer(
                        Marshal.ReadIntPtr(vtbl, 4 * IntPtr.Size), typeof(TaskbarTabDelegate));
                    return addTab(_ptr, hwnd) == 0;
                }
                catch
                {
                    return false;
                }
            }

            private void InitCom()
            {
                Guid clsid = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090");
                Guid iid = new Guid("56FDF342-FD6D-11d0-958A-006097C9A090");

                IntPtr ptr;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out ptr);
                if (hr == CO_E_NOTINITIALIZED)
                {
                    int initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
                    if (initHr == 0 || initHr == 1)
                    {
                        _comInitialized = true;
                    }
                    if (initHr == 0 || initHr == 1 || initHr == RPC_E_CHANGED_MODE)
                    {
                        hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out ptr);
                    }
                }

                if (hr != 0 || ptr == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    IntPtr vtbl = Marshal.ReadIntPtr(ptr);
                    TaskbarHrInitDelegate hrInit = (TaskbarHrInitDelegate)Marshal.GetDelegateForFunctionPointer(
                        Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size), typeof(TaskbarHrInitDelegate));
                    if (hrInit(ptr) != 0)
                    {
                        ReleasePtr(ptr);
                        return;
                    }

                    _ptr = ptr;
                }
                catch
                {
                    ReleasePtr(ptr);
                }
            }

            private static void ReleasePtr(IntPtr ptr)
            {
                if (ptr == IntPtr.Zero) return;
                try
                {
                    IntPtr vtbl = Marshal.ReadIntPtr(ptr);
                    ComReleaseDelegate release = (ComReleaseDelegate)Marshal.GetDelegateForFunctionPointer(
                        Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size), typeof(ComReleaseDelegate));
                    release(ptr);
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                if (_ptr != IntPtr.Zero)
                {
                    ReleasePtr(_ptr);
                    _ptr = IntPtr.Zero;
                }
                if (_comInitialized)
                {
                    _comInitialized = false;
                    try { CoUninitialize(); }
                    catch { }
                }
            }
        }

        public static bool TryAddTaskbarTab(IntPtr hwnd)
        {
            using (var scope = new TaskbarListScope())
            {
                return scope.TryAddTab(hwnd);
            }
        }

        public static void ComputeSafeVisibleRect(
            int left, int top, int right, int bottom,
            out int outX, out int outY, out int outW, out int outH)
        {
            int w = Math.Max(200, right - left);
            int h = Math.Max(150, bottom - top);

            RECT targetRc = new RECT
            {
                Left = left,
                Top = top,
                Right = left + w,
                Bottom = top + h
            };

            IntPtr hMon = MonitorFromRect(ref targetRc, MONITOR_DEFAULTTONULL);
            if (hMon != IntPtr.Zero)
            {
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (GetMonitorInfo(hMon, ref mi))
                {
                    RECT work = mi.rcWork;
                    int interLeft = Math.Max(targetRc.Left, work.Left);
                    int interTop = Math.Max(targetRc.Top, work.Top);
                    int interRight = Math.Min(targetRc.Right, work.Right);
                    int interBottom = Math.Min(targetRc.Bottom, work.Bottom);
                    int interW = Math.Max(0, interRight - interLeft);
                    int interH = Math.Max(0, interBottom - interTop);

                    bool titleBarReachable = targetRc.Top >= work.Top - 16 && targetRc.Top <= work.Bottom - 48;
                    if (interW >= Math.Min(120, w / 2) && interH >= Math.Min(80, h / 2) && titleBarReachable)
                    {
                        outX = targetRc.Left;
                        outY = targetRc.Top;
                        outW = w;
                        outH = h;
                        return;
                    }
                }
            }

            // 目标副屏已断开或坐标落在工作区外：钳位至主屏工作区居中可见位置
            POINT zeroPt = new POINT { X = 0, Y = 0 };
            IntPtr primaryMon = MonitorFromPoint(zeroPt, MONITOR_DEFAULTTOPRIMARY);
            MONITORINFO pmi = new MONITORINFO();
            pmi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (primaryMon != IntPtr.Zero && GetMonitorInfo(primaryMon, ref pmi))
            {
                RECT pw = pmi.rcWork;
                int pwWidth = Math.Max(320, pw.Right - pw.Left);
                int pwHeight = Math.Max(240, pw.Bottom - pw.Top);

                outW = Math.Min(w, pwWidth);
                outH = Math.Min(h, pwHeight);
                outX = pw.Left + Math.Max(0, (pwWidth - outW) / 2);
                outY = pw.Top + Math.Max(0, (pwHeight - outH) / 2);
                return;
            }

            outX = 80;
            outY = 80;
            outW = w;
            outH = h;
        }

        public static void RestoreDwmTransitions(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                return;
            }
            try
            {
                int disabled = 0;
                DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));
            }
            catch
            {
            }
        }

        public static void RestoreTransparentPassThrough(IntPtr hwnd)
        {
            RestoreTransparentPassThrough(hwnd, false, false);
        }

        public static void RestoreTransparentPassThrough(IntPtr hwnd, bool hadLayeredBeforeHide, bool forceAsync)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                return;
            }
            try
            {
                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                bool hasLayered = (exStyle & WS_EX_LAYERED) != 0;
                bool hasTransparent = (exStyle & WS_EX_TRANSPARENT) != 0;
                bool lowAlpha = false;

                if (hasLayered)
                {
                    uint crKey;
                    byte alpha;
                    uint flags;
                    if (GetLayeredWindowAttributes(hwnd, out crKey, out alpha, out flags))
                    {
                        if ((flags & LWA_ALPHA) != 0 && alpha < 255)
                        {
                            lowAlpha = true;
                        }
                    }
                }

                // 严格按顺序还原：先剥离点击穿透，再恢复不透明度，随后按原窗状态决定是否移除分层属性并异步请求重绘
                if (hasTransparent)
                {
                    exStyle = exStyle & ~WS_EX_TRANSPARENT;
                    SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
                }

                if (hasLayered && (lowAlpha || hasTransparent))
                {
                    SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
                }

                // 同步恢复可能被透明驻留静音的 DWM 非客户区渲染与 Win11 边框色
                if (hasTransparent || lowAlpha)
                {
                    try
                    {
                        int ncPolicy = DWMNCRP_USEWINDOWSTYLE;
                        DwmSetWindowAttribute(hwnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(int));
                    }
                    catch { }
                    try
                    {
                        int borderColor = DWMWA_COLOR_DEFAULT;
                        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
                    }
                    catch { }
                }

                if (hasTransparent || lowAlpha)
                {
                    int cleaned = hadLayeredBeforeHide
                        ? (exStyle & ~WS_EX_TRANSPARENT)
                        : (exStyle & ~WS_EX_TRANSPARENT & ~WS_EX_LAYERED);
                    if (cleaned != exStyle)
                    {
                        SetWindowLong(hwnd, GWL_EXSTYLE, cleaned);
                    }
                    bool hung = forceAsync || IsHungAppWindow(hwnd);
                    uint asyncBit = hung ? SWP_ASYNCWINDOWPOS : 0u;
                    SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | asyncBit);
                    if (!hung)
                    {
                        // 仅异步标记失效区与框架重绘，严禁 RDW_UPDATENOW 跨进程同步发送 WM_PAINT 阻塞看门狗
                        RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN);
                    }
                }
            }
            catch
            {
            }
        }

        private static bool RestoreSingleWindowCore(
            HiddenWindowRecord rec,
            bool forceAsync,
            TaskbarListScope sharedTaskbarScope,
            out string note)
        {
            note = string.Empty;
            if (rec == null || rec.Hwnd == 0)
            {
                return true;
            }

            try
            {
                IntPtr hwnd = new IntPtr(rec.Hwnd);
                if (!IsHandleOwnedBy(hwnd, rec.Pid, rec.ProcessName))
                {
                    note = "skip stale hwnd=" + rec.Hwnd;
                    return true;
                }

                RestoreDwmTransitions(hwnd);
                bool hung = forceAsync || IsWindowHung(hwnd, 300);
                uint asyncBit = hung ? SWP_ASYNCWINDOWPOS : 0u;
                RestoreTransparentPassThrough(hwnd, rec.HadLayeredBeforeHide, hung);

                bool needReposition = rec.WasEdgeHidden || rec.IsHiddenByEdgeStudio || rec.WasOffscreenKeepAlive;
                if (rec.WasOffscreenKeepAlive && IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SW_RESTORE);
                }

                if (needReposition)
                {
                    int safeX, safeY, safeW, safeH;
                    ComputeSafeVisibleRect(
                        rec.RestoreLeft, rec.RestoreTop, rec.RestoreRight, rec.RestoreBottom,
                        out safeX, out safeY, out safeW, out safeH);

                    int origW = Math.Max(200, rec.RestoreRight - rec.RestoreLeft);
                    int origH = Math.Max(150, rec.RestoreBottom - rec.RestoreTop);
                    if (safeW < origW || safeH < origH)
                    {
                        SetWindowPos(
                            hwnd,
                            HWND_NOTOPMOST,
                            safeX,
                            safeY,
                            safeW,
                            safeH,
                            SWP_NOACTIVATE | asyncBit);
                    }
                    else
                    {
                        SetWindowPos(
                            hwnd,
                            HWND_NOTOPMOST,
                            safeX,
                            safeY,
                            0,
                            0,
                            SWP_NOSIZE | SWP_NOACTIVATE | asyncBit);
                    }

                    // 脱离 HWND_BOTTOM 沉底态：先取消 TopMost，再以 HWND_TOP + SWP_NOACTIVATE 抬升出最底层
                    SetWindowPos(
                        hwnd,
                        HWND_TOP,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | asyncBit);
                }
                else if (rec.WasTopMostApplied)
                {
                    SetWindowPos(
                        hwnd,
                        HWND_NOTOPMOST,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | asyncBit);
                }

                if (rec.IsHiddenByEdgeStudio || rec.WasHiddenForFullscreen || rec.WasEdgeHidden || rec.WasOffscreenKeepAlive || !IsWindowVisible(hwnd))
                {
                    if (rec.IsHiddenByEdgeStudio || rec.WasEdgeHidden || rec.WasOffscreenKeepAlive)
                    {
                        ShowWindow(hwnd, SW_SHOW);
                    }
                    else
                    {
                        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                    }
                }

                if (rec.WasTaskbarHidden || rec.IsHiddenByEdgeStudio || rec.WasEdgeHidden || rec.WasOffscreenKeepAlive)
                {
                    sharedTaskbarScope.TryAddTab(hwnd);
                }

                if (hung)
                {
                    note = "async-restored hung window proc=" + (rec.ProcessName ?? "");
                }
                return true;
            }
            catch (Exception ex)
            {
                note = "window restore error: " + ex.Message;
                return false;
            }
        }

        public static bool RestoreSingleTrayIcon(HiddenTrayIconRecord rec)
        {
            if (rec == null)
            {
                return true;
            }

            try
            {
                if (rec.ViaToolbar)
                {
                    IntPtr toolbar = new IntPtr(rec.ToolbarHwnd);
                    if (toolbar != IntPtr.Zero && IsWindow(toolbar))
                    {
                        IntPtr res;
                        SendMessageTimeoutW(toolbar, TB_HIDEBUTTON, new IntPtr(rec.CommandId), IntPtr.Zero, SMTO_ABORTIFHUNG, 300, out res);
                    }
                    return true;
                }

                IntPtr hwnd = new IntPtr(rec.Hwnd);
                if (!IsHandleOwnedBy(hwnd, rec.Pid, rec.ProcessName))
                {
                    return true;
                }

                Guid parsedGuid = Guid.Empty;
                if (!string.IsNullOrEmpty(rec.Guid))
                {
                    try { parsedGuid = new Guid(rec.Guid); }
                    catch { parsedGuid = Guid.Empty; }
                }

                bool ok = SendShellNotifyIconUnhide(hwnd, rec.UId, parsedGuid);
                if (!ok && parsedGuid != Guid.Empty)
                {
                    SendShellNotifyIconUnhide(hwnd, rec.UId, Guid.Empty);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool SendShellNotifyIconUnhide(IntPtr hwnd, uint uid, Guid guidItem)
        {
            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATAW)),
                hWnd = hwnd,
                uID = uid,
                uFlags = guidItem != Guid.Empty ? (NIF_STATE | NIF_GUID) : NIF_STATE,
                dwState = 0u,
                dwStateMask = NIS_HIDDEN,
                guidItem = guidItem,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty
            };
            return Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }

        public static int RestoreSystemTaskbars(List<long> recordedHwnds)
        {
            int count = 0;
            bool hadAny = recordedHwnds != null && recordedHwnds.Count > 0;
            if (recordedHwnds != null)
            {
                for (int i = 0; i < recordedHwnds.Count; i++)
                {
                    try
                    {
                        IntPtr h = new IntPtr(recordedHwnds[i]);
                        if (h != IntPtr.Zero && IsWindow(h))
                        {
                            ShowWindow(h, SW_SHOWNOACTIVATE);
                            count++;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (hadAny)
            {
                try
                {
                    IntPtr primary = FindWindowW("Shell_TrayWnd", IntPtr.Zero);
                    if (primary != IntPtr.Zero && IsWindow(primary) && !IsWindowVisible(primary))
                    {
                        ShowWindow(primary, SW_SHOWNOACTIVATE);
                        count++;
                    }
                    IntPtr sec = IntPtr.Zero;
                    while ((sec = FindWindowExW(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", IntPtr.Zero)) != IntPtr.Zero)
                    {
                        if (!IsWindowVisible(sec))
                        {
                            ShowWindow(sec, SW_SHOWNOACTIVATE);
                            count++;
                        }
                    }
                }
                catch
                {
                }
            }

            return count;
        }

        public static RestoreSummary RestoreFromSnapshot(RuntimeStateSnapshot snapshot, int maxTotalMs)
        {
            var summary = new RestoreSummary();
            if (snapshot == null)
            {
                return summary;
            }

            Stopwatch sw = Stopwatch.StartNew();

            summary.SystemTaskbarsRestored = RestoreSystemTaskbars(snapshot.HiddenSystemTaskbars);

            if (snapshot.HiddenWindows != null)
            {
                using (var taskbarScope = new TaskbarListScope())
                {
                    for (int i = 0; i < snapshot.HiddenWindows.Count; i++)
                    {
                        HiddenWindowRecord rec = snapshot.HiddenWindows[i];
                        bool forceAsync = sw.ElapsedMilliseconds >= maxTotalMs;
                        string note;
                        if (RestoreSingleWindowCore(rec, forceAsync, taskbarScope, out note))
                        {
                            if (note != null && note.StartsWith("skip ", StringComparison.Ordinal))
                            {
                                summary.WindowsSkipped++;
                            }
                            else
                            {
                                summary.WindowsRestored++;
                            }
                        }
                        else
                        {
                            summary.Failures++;
                        }

                        if (!string.IsNullOrEmpty(note))
                        {
                            summary.Notes.Add(note);
                        }
                    }
                }
            }

            if (snapshot.HiddenTrayIcons != null)
            {
                for (int i = 0; i < snapshot.HiddenTrayIcons.Count; i++)
                {
                    if (RestoreSingleTrayIcon(snapshot.HiddenTrayIcons[i]))
                    {
                        summary.TrayIconsRestored++;
                    }
                    else
                    {
                        summary.Failures++;
                    }
                }
            }

            return summary;
        }

        public static RestoreSummary RestoreFromDiskSnapshot(
            string reason,
            int requiredHostPid,
            bool requireHostDead,
            bool clearAfter)
        {
            RuntimeStateSnapshot snap;
            if (!RuntimeStateStore.TryLoad(out snap))
            {
                return new RestoreSummary();
            }

            if (requiredHostPid > 0 && snap.HostPid != requiredHostPid)
            {
                return new RestoreSummary();
            }

            if (requireHostDead && RuntimeStateStore.IsProcessAlive(snap.HostPid))
            {
                return new RestoreSummary();
            }

            RestoreSummary summary = RestoreFromSnapshot(snap, 2000);
            RuntimeStateStore.AppendRecoveryLog(string.Format(
                "reason={0} hostPid={1} winRestored={2} winSkipped={3} trayRestored={4} taskbarRestored={5} failures={6}",
                reason ?? "unknown",
                snap.HostPid,
                summary.WindowsRestored,
                summary.WindowsSkipped,
                summary.TrayIconsRestored,
                summary.SystemTaskbarsRestored,
                summary.Failures));

            if (clearAfter && summary.Failures == 0)
            {
                RuntimeStateStore.Clear();
            }

            return summary;
        }
    }
}
