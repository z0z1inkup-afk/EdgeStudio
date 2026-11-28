using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

public sealed class DesktopDoubleClickWatcher : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly NativeMethods.LowLevelMouseProc _hookProc;
    private IntPtr _hookHandle;

    private uint _lastClickTime;
    private NativeMethods.POINT _lastClickPt;

    public event Action? DesktopBlankDoubleClicked;

    public bool IsEnabled => _hookHandle != IntPtr.Zero;

    public DesktopDoubleClickWatcher(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _hookProc = HookCallback;
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled && _hookHandle == IntPtr.Zero)
        {
            IntPtr hMod = NativeMethods.GetModuleHandleW(null);
            _hookHandle = NativeMethods.SetWindowsHookExW(NativeMethods.WH_MOUSE_LL, _hookProc, hMod, 0);
            _lastClickTime = 0;
        }
        else if (!enabled && _hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
            _lastClickTime = 0;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN && lParam != IntPtr.Zero)
        {
            var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            uint maxInterval = NativeMethods.GetDoubleClickTime();
            if (maxInterval is 0 or > 2000) maxInterval = 500;

            int maxDx = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDOUBLECLK) / 2 + 2);
            int maxDy = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDOUBLECLK) / 2 + 2);

            uint dt = unchecked(info.time - _lastClickTime);
            if (_lastClickTime != 0 &&
                dt > 25 &&
                dt <= maxInterval &&
                Math.Abs(info.pt.X - _lastClickPt.X) <= maxDx &&
                Math.Abs(info.pt.Y - _lastClickPt.Y) <= maxDy)
            {
                _lastClickTime = 0;
                var capturedPt = info.pt;
                _dispatcher.TryEnqueue(() => VerifyAndDispatch(capturedPt));
            }
            else
            {
                _lastClickTime = info.time;
                _lastClickPt = info.pt;
            }
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void VerifyAndDispatch(NativeMethods.POINT pt)
    {
        if (NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL) ||
            NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT) ||
            NativeMethods.IsKeyDown(NativeMethods.VK_MENU))
        {
            return;
        }

        if (NativeMethods.IsPointOnDesktopBlankArea(pt))
        {
            DesktopBlankDoubleClicked?.Invoke();
        }
    }

    public void Dispose()
    {
        SetEnabled(false);
    }
}
