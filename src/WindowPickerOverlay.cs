using System.Runtime.InteropServices;

namespace SteamEdgeHide;

public sealed record PickedWindowInfo(
    IntPtr Hwnd,
    uint ProcessId,
    string ProcessName,
    string ExePath,
    string FriendlyName,
    string ClassName,
    string Title,
    int Width,
    int Height);

/// <summary>
/// 零侵入可视化十字准星取窗器：
/// - 顶部轻量捕获胶囊负责鼠标捕获与十字准星光标（不遮挡屏幕下方的 WindowFromPoint 命中）；
/// - 独立 32bpp 鼠标穿透分层高亮框实时勾勒鼠标下方顶层窗口并显示「进程名 · 类名 · 标题」；
/// - 左键松开/按下即选中目标窗口，右键或 Esc 立即取消。
/// </summary>
public static class WindowPickerOverlay
{
    private const string CaptureClassName = "EdgeStudio_WndPicker_Cap";
    private const string HighlightClassName = "EdgeStudio_WndPicker_Box";
    private const int PixelFormat32bppPARGB = 0xE200B;
    private const uint GA_ROOT = 2;
    private const int IDC_CROSS = 32515;
    private const int SW_MINIMIZE = 6;
    private const uint WM_RBUTTONDOWN = 0x0204;

    private static bool s_registered;
    private static NativeMethods.WndProcDelegate? s_wndProc;
    private static PickerSession? s_activeSession;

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

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT Point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGraphicsClear(IntPtr graphics, uint color);

    private sealed class PickerSession
    {
        public IntPtr CaptureHwnd;
        public IntPtr HighlightHwnd;
        public IntPtr CurrentTargetHwnd;
        public PickedWindowInfo? CurrentCandidate;
        public TaskCompletionSource<PickedWindowInfo?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Completed;
    }

    private static void EnsureRegistered()
    {
        if (s_registered) return;
        s_wndProc = StaticWndProc;
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);

        var wcCap = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = hInst,
            hCursor = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(IDC_CROSS)),
            lpszClassName = CaptureClassName
        };
        NativeMethods.RegisterClassExW(ref wcCap);

        var wcHi = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = hInst,
            lpszClassName = HighlightClassName
        };
        NativeMethods.RegisterClassExW(ref wcHi);
        s_registered = true;
    }

    public static async Task<PickedWindowInfo?> PickWindowAsync(IntPtr callerWindowToHide = default)
    {
        if (s_activeSession != null)
            return null;

        EnsureRegistered();
        bool hidCaller = false;
        if (callerWindowToHide != IntPtr.Zero && NativeMethods.IsWindowVisible(callerWindowToHide))
        {
            NativeMethods.ShowWindow(callerWindowToHide, SW_MINIMIZE);
            hidCaller = true;
            await Task.Delay(140);
        }

        var session = new PickerSession();
        s_activeSession = session;

        try
        {
            IntPtr hInst = NativeMethods.GetModuleHandleW(null);
            uint baseEx = (uint)(NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST);

            session.CaptureHwnd = NativeMethods.CreateWindowExW(
                baseEx,
                CaptureClassName,
                "EdgeStudioWindowPickerBanner",
                NativeMethods.WS_POPUP,
                0, 0, 1, 1,
                IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

            session.HighlightHwnd = NativeMethods.CreateWindowExW(
                baseEx | (uint)NativeMethods.WS_EX_TRANSPARENT | (uint)NativeMethods.WS_EX_NOACTIVATE,
                HighlightClassName,
                "EdgeStudioWindowPickerBox",
                NativeMethods.WS_POPUP,
                0, 0, 1, 1,
                IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

            if (session.CaptureHwnd == IntPtr.Zero || session.HighlightHwnd == IntPtr.Zero)
            {
                FinishSession(session, null);
                return null;
            }

            RenderBannerWindow(session.CaptureHwnd, null);
            NativeMethods.ShowWindow(session.CaptureHwnd, NativeMethods.SW_SHOW);
            NativeMethods.SetForegroundWindow(session.CaptureHwnd);
            SetCapture(session.CaptureHwnd);
            NativeMethods.SetCursor(NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(IDC_CROSS)));

            UpdateHoveredTarget(session);
            return await session.Tcs.Task;
        }
        finally
        {
            CleanupWindows(session);
            if (ReferenceEquals(s_activeSession, session))
                s_activeSession = null;

            if (hidCaller && callerWindowToHide != IntPtr.Zero && NativeMethods.IsWindow(callerWindowToHide))
            {
                NativeMethods.ShowWindow(callerWindowToHide, NativeMethods.SW_RESTORE);
                NativeMethods.SetForegroundWindow(callerWindowToHide);
            }
        }
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var session = s_activeSession;
        if (session != null && hWnd == session.CaptureHwnd)
        {
            switch (msg)
            {
                case NativeMethods.WM_SETCURSOR:
                    NativeMethods.SetCursor(NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(IDC_CROSS)));
                    return new IntPtr(1);

                case NativeMethods.WM_MOUSEMOVE:
                    NativeMethods.SetCursor(NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(IDC_CROSS)));
                    UpdateHoveredTarget(session);
                    return IntPtr.Zero;

                case NativeMethods.WM_LBUTTONDOWN:
                case NativeMethods.WM_LBUTTONUP:
                    UpdateHoveredTarget(session);
                    if (session.CurrentCandidate != null)
                    {
                        FinishSession(session, session.CurrentCandidate);
                    }
                    else if (msg == NativeMethods.WM_LBUTTONDOWN)
                    {
                        FinishSession(session, null);
                    }
                    return IntPtr.Zero;

                case WM_RBUTTONDOWN:
                case NativeMethods.WM_RBUTTONUP:
                    FinishSession(session, null);
                    return IntPtr.Zero;

                case 0x0100: // WM_KEYDOWN
                    if (wParam.ToInt32() == 0x1B) // VK_ESCAPE
                    {
                        FinishSession(session, null);
                        return IntPtr.Zero;
                    }
                    break;

                case NativeMethods.WM_CAPTURECHANGED:
                    if (!session.Completed)
                        FinishSession(session, null);
                    return IntPtr.Zero;
            }
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void FinishSession(PickerSession session, PickedWindowInfo? picked)
    {
        if (session.Completed) return;
        session.Completed = true;
        try { ReleaseCapture(); } catch { }
        session.Tcs.TrySetResult(picked);
    }

    private static void CleanupWindows(PickerSession session)
    {
        if (session.HighlightHwnd != IntPtr.Zero)
        {
            if (NativeMethods.IsWindow(session.HighlightHwnd))
                NativeMethods.DestroyWindow(session.HighlightHwnd);
            session.HighlightHwnd = IntPtr.Zero;
        }
        if (session.CaptureHwnd != IntPtr.Zero)
        {
            if (NativeMethods.IsWindow(session.CaptureHwnd))
                NativeMethods.DestroyWindow(session.CaptureHwnd);
            session.CaptureHwnd = IntPtr.Zero;
        }
    }

    private static void UpdateHoveredTarget(PickerSession session)
    {
        if (session.Completed) return;
        if (!NativeMethods.GetCursorPos(out var pt)) return;

        IntPtr hit = WindowFromPoint(pt);
        IntPtr root = hit != IntPtr.Zero ? GetAncestor(hit, GA_ROOT) : IntPtr.Zero;
        if (root == IntPtr.Zero) root = hit;

        PickedWindowInfo? candidate = TryInspectCandidateWindow(root);
        if (root == session.CurrentTargetHwnd)
            return;

        session.CurrentTargetHwnd = root;
        session.CurrentCandidate = candidate;
        RenderBannerWindow(session.CaptureHwnd, candidate);

        if (candidate != null && NativeMethods.GetWindowRect(candidate.Hwnd, out var rect) && rect.Width > 20 && rect.Height > 20)
        {
            RenderHighlightBox(session.HighlightHwnd, rect);
            NativeMethods.ShowWindow(session.HighlightHwnd, NativeMethods.SW_SHOWNOACTIVATE);
        }
        else if (session.HighlightHwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(session.HighlightHwnd, NativeMethods.SW_HIDE);
        }
    }

    private static PickedWindowInfo? TryInspectCandidateWindow(IntPtr root)
    {
        if (root == IntPtr.Zero || !NativeMethods.IsWindow(root) || !NativeMethods.IsWindowVisible(root))
            return null;

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return null;

        string cls = NativeMethods.GetWindowClass(root);
        if (string.IsNullOrWhiteSpace(cls) ||
            cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ||
            NativeMethods.IsSystemIgnoredClass(cls))
        {
            return null;
        }

        string? exePath = NativeMethods.GetProcessFullPath(pid);
        string procName = !string.IsNullOrWhiteSpace(exePath)
            ? BindTargetRule.CleanProcessName(exePath)
            : (NativeMethods.GetProcessExeName(pid) ?? "");
        if (string.IsNullOrWhiteSpace(procName) ||
            procName.Equals("EdgeStudio", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("SteamEdgeHide", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!NativeMethods.GetWindowRect(root, out var rect) || rect.Width < 60 || rect.Height < 40)
            return null;

        string title = NativeMethods.GetWindowTitle(root);
        string friendly = NativeMethods.ResolveAppFriendlyName(procName, exePath, title);
        return new PickedWindowInfo(root, pid, procName, exePath ?? "", friendly, cls, title, rect.Width, rect.Height);
    }

    private static void RenderBannerWindow(IntPtr hwnd, PickedWindowInfo? cand)
    {
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.GetCursorPos(out var pt);
        IntPtr mon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var areas = NativeMethods.GetMonitorAreas(mon);
        var work = areas?.WorkArea ?? new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        float sc = Math.Max(1.0f, NativeMethods.GetMonitorDpi(mon) / 96f);

        int w = (int)Math.Round(Math.Min(640 * sc, work.Width - 40 * sc));
        int h = (int)Math.Round(54 * sc);
        int x = work.Left + (work.Width - w) / 2;
        int y = work.Top + (int)Math.Round(18 * sc);

        string line1 = cand != null
            ? $"{cand.FriendlyName}  ·  {cand.ProcessName}.exe  [{cand.ClassName}]"
            : LocalizationService.Tr("移动十字准星指向任意目标软件窗口...", "Move crosshair over any target window...");
        string line2 = cand != null
            ? LocalizationService.Tr(
                $"标题：{(string.IsNullOrWhiteSpace(cand.Title) ? "(无标题)" : cand.Title)}  —  左键选中 · 右键或 Esc 取消",
                $"Title: {(string.IsNullOrWhiteSpace(cand.Title) ? "(Untitled)" : cand.Title)}  —  Left-click to pick · Right-click / Esc to cancel")
            : LocalizationService.Tr("左键点击选中目标窗口 · 右键或按 Esc 键取消", "Left-click to select window · Right-click or Esc to cancel");

        DrawLayeredSurface(hwnd, x, y, w, h, g =>
        {
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 4);
            IntPtr path = BookmarkGdiPlus.CreateDockedRoundedPath(1f, 1f, w - 2f, h - 2f, 12f * sc, 12f * sc, 12f * sc, 12f * sc);
            if (path != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(236, 17, 24, 39), out IntPtr bg) == 0 && bg != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, bg, path);
                    BookmarkGdiPlus.GdipDeleteBrush(bg);
                }
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(230, 16, 185, 129), 1.6f * sc, 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, pen, path);
                    BookmarkGdiPlus.GdipDeletePen(pen);
                }
                BookmarkGdiPlus.GdipDeletePath(path);
            }

            BookmarkGdiPlus.DrawSingleLineText(g, line1, 14f * sc, 5f * sc, w - 28f * sc, 23f * sc, 12.5f * sc, BookmarkGdiPlus.ToArgb(255, 248, 250, 252), centerAlign: true, bold: true, dpiScale: sc);
            BookmarkGdiPlus.DrawSingleLineText(g, line2, 14f * sc, 27f * sc, w - 28f * sc, 21f * sc, 11f * sc, BookmarkGdiPlus.ToArgb(255, 167, 243, 208), centerAlign: true, bold: false, dpiScale: sc);
        });
    }

    private static void RenderHighlightBox(IntPtr hwnd, NativeMethods.RECT targetRect)
    {
        if (hwnd == IntPtr.Zero) return;
        int w = Math.Max(20, targetRect.Width);
        int h = Math.Max(20, targetRect.Height);

        DrawLayeredSurface(hwnd, targetRect.Left, targetRect.Top, w, h, g =>
        {
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 4);
            IntPtr path = BookmarkGdiPlus.CreateDockedRoundedPath(2f, 2f, w - 4f, h - 4f, 8f, 8f, 8f, 8f);
            if (path != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(26, 16, 185, 129), out IntPtr fill) == 0 && fill != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, fill, path);
                    BookmarkGdiPlus.GdipDeleteBrush(fill);
                }
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(245, 16, 185, 129), 3.0f, 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, pen, path);
                    BookmarkGdiPlus.GdipDeletePen(pen);
                }
                BookmarkGdiPlus.GdipDeletePath(path);
            }
        });
    }

    private static void DrawLayeredSurface(IntPtr hwnd, int x, int y, int w, int h, Action<IntPtr> render)
    {
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized || w <= 0 || h <= 0) return;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hDib = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            var bih = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            hDib = CreateDIBSection(memDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bits == IntPtr.Zero) return;
            oldBmp = NativeMethods.SelectObject(memDc, hDib);

            if (GdipCreateBitmapFromScan0(w, h, w * 4, PixelFormat32bppPARGB, bits, out IntPtr gdipBmp) == 0 && gdipBmp != IntPtr.Zero)
            {
                if (GdipGetImageGraphicsContext(gdipBmp, out IntPtr g) == 0 && g != IntPtr.Zero)
                {
                    GdipGraphicsClear(g, 0x00000000);
                    render(g);
                    BookmarkGdiPlus.GdipDeleteGraphics(g);
                }
                BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
            }

            var dstPt = new NativeMethods.POINT { X = x, Y = y };
            var size = new NativeMethods.SIZE { cx = w, cy = h };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };
            NativeMethods.UpdateLayeredWindow(hwnd, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, NativeMethods.ULW_ALPHA);
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBmp);
            if (hDib != IntPtr.Zero) DeleteObject(hDib);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
