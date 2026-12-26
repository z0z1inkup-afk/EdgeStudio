using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SteamEdgeHide;

/// <summary>
/// 统一处理「二级托盘区」与「右键微舱」的图标点击交互：
/// - 左键：零闪烁直唤受管/隐藏主窗，或补启未运行软件；
/// - 右键：Win10 原地消息转发 / Win11 UIA 自动代点+菜单关闭自动收回 / 智能临时放出兜底；
/// - 中键 / Shift+右键：弹出 EdgeStudio 快捷管理菜单。
/// </summary>
public sealed class TrayIconActionService : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly List<PendingAutoRehide> _pendingRehides = [];
    private readonly DispatcherQueueTimer _fallbackWatchTimer;

    private NativeMethods.WinEventDelegate? _win11MenuHookDelegate;
    private IntPtr _win11MenuHook;
    private IntPtr _win11FgHook;
    private SecondaryTrayItem? _win11HookItem;
    private long _win11HookStartTick;
    private bool _win11SawMenu;
    private DispatcherQueueTimer? _win11RehideDelayTimer;
    private DispatcherQueueTimer? _win11SafetyTimeoutTimer;

    private uint _menuClampTargetPid;
    private IntPtr _menuClampTargetMainHwnd;
    private IntPtr _menuClampTargetOwnerHwnd;
    private NativeMethods.RECT _menuClampWorkArea;
    private NativeMethods.WinEventDelegate? _menuClampHookDelegate;
    private IntPtr _menuClampShowHook;
    private IntPtr _menuClampLocHook;
    private IntPtr _menuClampPopupHook;
    private DispatcherQueueTimer? _menuClampTimeoutTimer;
    private DispatcherQueueTimer? _menuClampEndDelayTimer;
    private bool _menuClampSawMenu;
    private long _menuClampStartTick;
    private int _menuClampSessionId;
    private readonly Dictionary<IntPtr, (int X, int Y)> _clampedMenuPositions = [];

    private sealed class PendingAutoRehide
    {
        public required SecondaryTrayItem Item { get; init; }
        public long LastActiveTick { get; set; }
    }

    public event Action<SecondaryTrayItem>? ToggleEdgeDockRequested;

    public TrayIconActionService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _fallbackWatchTimer = _dispatcher.CreateTimer();
        _fallbackWatchTimer.Interval = TimeSpan.FromMilliseconds(500);
        _fallbackWatchTimer.Tick += OnFallbackWatchTick;
    }

    public void ExecuteLeftClick(SecondaryTrayItem item, Action? closeFlyout = null)
    {
        closeFlyout?.Invoke();

        if (!item.IsRunning)
        {
            LaunchApplication(item.ExePath, item.DisplayName);
            return;
        }

        if (App.Current.Controller.TryActivateManagedProcess(item.Pid, item.ProcessName))
            return;

        IntPtr targetHwnd = FindProcessMainWindow(item.Pid, item.ProcessName);
        if (targetHwnd != IntPtr.Zero)
        {
            if (NativeMethods.IsIconic(targetHwnd))
            {
                NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_RESTORE);
            }
            else if (!NativeMethods.IsWindowVisible(targetHwnd))
            {
                NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_SHOW);
            }
            EdgeHideController.BringWindowToFrontPublic(targetHwnd, activateInput: true, keepTopMost: false);
            return;
        }

        if (Environment.OSVersion.Version.Build < 22621 &&
            item.OwnerHwnd != IntPtr.Zero &&
            NativeMethods.IsWindow(item.OwnerHwnd) &&
            item.CallbackMessage != 0)
        {
            NativeMethods.AllowSetForegroundWindow(item.Pid);
            if (item.IconVersion >= 4)
            {
                NativeMethods.GetCursorPos(out var pt);
                NativeMethods.PostMessageW(
                    item.OwnerHwnd,
                    item.CallbackMessage,
                    MakeLParam(pt.X, pt.Y),
                    MakeLParam((int)NativeMethods.NIN_SELECT, unchecked((int)item.UId)));
            }
            else
            {
                NativeMethods.PostMessageW(
                    item.OwnerHwnd,
                    item.CallbackMessage,
                    new IntPtr(item.UId),
                    new IntPtr(NativeMethods.WM_LBUTTONUP));
            }
            return;
        }

        if (!string.IsNullOrWhiteSpace(item.ExePath) && File.Exists(item.ExePath))
        {
            LaunchApplication(item.ExePath, item.DisplayName);
        }
    }

    internal async Task ExecuteRightClickAsync(SecondaryTrayItem item, NativeMethods.POINT screenCursor, Action? closeFlyout = null)
    {
        if (!item.IsRunning)
        {
            ExecuteLeftClick(item, closeFlyout);
            return;
        }

        closeFlyout?.Invoke();

        // 分支 A：Windows 10 原地零延迟消息转发
        if (Environment.OSVersion.Version.Build < 22621)
        {
            StartMenuPositionClamp(item, screenCursor);
            if (TryForwardWin10ContextMenu(item, screenCursor))
                return;

            StopMenuPositionClamp();
            // UIPI 拦截或句柄失效：降级走分支 C（单图标临时放出 + 离开 5s 自动收回）
            StartFallbackTempRelease(
                item,
                LocalizationService.IsEnglish
                    ? $"\"{item.DisplayName}\" was temporarily restored to the system tray and will re-hide automatically."
                    : $"「{item.DisplayName}」已临时放回系统托盘，操作完成后自动收回。");
            return;
        }

        // 分支 B：Windows 11 22H2+（单图标瞬时放出 -> UIA 定位 -> SendInput 右键 -> 菜单关闭 300ms 自动收回）
        if (!SystemTrayManager.TemporarilyReleaseSingleIcon(item))
        {
            return;
        }

        NativeMethods.POINT iconPt = default;
        bool foundVisible = false;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(30);
            if (App.Current.IsExiting) return;
            if (Win11TrayEnumerator.TryFindVisibleTrayIconPoint(item.ProcessName, item.Tooltip, out iconPt))
            {
                foundVisible = true;
                break;
            }
        }

        if (!foundVisible)
        {
            // 分支 C：图标位于 ^ 溢出区，保持单图标临时放出并在离开任务栏 5 秒后自动收回
            StartFallbackTempRelease(
                item,
                LocalizationService.IsEnglish
                    ? $"\"{item.DisplayName}\" was temporarily restored to the tray overflow area and will re-hide automatically."
                    : $"「{item.DisplayName}」已临时放回系统托盘溢出区，操作后将自动收回。");
            return;
        }

        var prevHookItem = _win11HookItem;
        CleanupWin11Hook();
        if (prevHookItem != null &&
            (prevHookItem.OwnerHwnd != item.OwnerHwnd || prevHookItem.UId != item.UId))
        {
            SystemTrayManager.RehideSingleIcon(prevHookItem);
        }
        _win11HookItem = item;
        _win11HookStartTick = Environment.TickCount64;
        _win11SawMenu = false;

        InstallWin11MenuCloseHook();
        NativeMethods.SetCursorPos(iconPt.X, iconPt.Y);
        StartMenuPositionClamp(item, iconPt);
        SendRightClickInput();
    }

    public void ShowMiddleClickMenu(
        SecondaryTrayItem item,
        FrameworkElement anchor,
        Action<bool>? onMenuOpenChanged = null,
        Action? closeFlyout = null)
    {
        var menu = new MenuFlyout();
        string lang = LocalizationService.IsEnglish ? "en-US" : "zh-CN";
        FontFamily font = Application.Current.Resources.TryGetValue("AppFontRegular", out object? fontObj) && fontObj is FontFamily appFont
            ? appFont
            : new FontFamily("Microsoft YaHei UI");

        if (item.IsRunning)
        {
            var miOpen = new MenuFlyoutItem
            {
                Text = LocalizationService.Tr("打开主窗口", "Open Main Window"),
                FontFamily = font,
                Language = lang
            };
            miOpen.Click += (_, _) => ExecuteLeftClick(item, closeFlyout);
            menu.Items.Add(miOpen);

            if (item.IsTemporarilyReleased)
            {
                var miRehide = new MenuFlyoutItem
                {
                    Text = LocalizationService.Tr("立即重新隐藏", "Re-hide Immediately"),
                    FontFamily = font,
                    Language = lang
                };
                miRehide.Click += (_, _) =>
                {
                    SystemTrayManager.RehideSingleIcon(item);
                    RemoveFallbackRehide(item);
                };
                menu.Items.Add(miRehide);
            }
            else
            {
                var miTempRelease = new MenuFlyoutItem
                {
                    Text = LocalizationService.Tr("临时放回系统托盘", "Temporarily Show in System Tray"),
                    FontFamily = font,
                    Language = lang
                };
                miTempRelease.Click += (_, _) =>
                {
                    closeFlyout?.Invoke();
                    StartFallbackTempRelease(
                        item,
                        LocalizationService.IsEnglish
                            ? $"\"{item.DisplayName}\" was temporarily restored to the system tray and will re-hide automatically."
                            : $"「{item.DisplayName}」已临时放回系统托盘，操作后自动收回。");
                };
                menu.Items.Add(miTempRelease);
            }
        }
        else
        {
            var miLaunch = new MenuFlyoutItem
            {
                Text = LocalizationService.Tr("启动此软件", "Launch Application"),
                FontFamily = font,
                Language = lang
            };
            miLaunch.Click += (_, _) => ExecuteLeftClick(item, closeFlyout);
            menu.Items.Add(miLaunch);
        }

        if (!string.IsNullOrWhiteSpace(item.ProcessName) &&
            !string.Equals(item.ProcessName, "EdgeStudio", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(item.ProcessName, "SteamEdgeHide", StringComparison.OrdinalIgnoreCase))
        {
            bool isDocked = App.Current.Config.Targets.Any(r =>
                r.Enabled && string.Equals(r.ProcessName, item.ProcessName, StringComparison.OrdinalIgnoreCase));
            var miDock = new MenuFlyoutItem
            {
                Text = isDocked
                    ? LocalizationService.Tr("移出边缘贴边隐藏", "Remove from Edge Auto-Hide")
                    : LocalizationService.Tr("加入边缘贴边隐藏", "Add to Edge Auto-Hide"),
                FontFamily = font,
                Language = lang
            };
            miDock.Click += (_, _) =>
            {
                closeFlyout?.Invoke();
                ToggleEdgeDockRequested?.Invoke(item);
            };
            menu.Items.Add(miDock);
        }

        var miRemove = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("移出隐藏列表（永久恢复）", "Remove from Hidden Tray List"),
            FontFamily = font,
            Language = lang
        };
        miRemove.Click += (_, _) =>
        {
            closeFlyout?.Invoke();
            App.Current.RemoveProcessFromTrayHide(item.ProcessName);
        };
        menu.Items.Add(miRemove);

        if (item.IsRunning && item.Pid != 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var miKill = new MenuFlyoutItem
            {
                Text = LocalizationService.Tr("结束进程", "End Process"),
                FontFamily = font,
                Language = lang
            };
            miKill.Click += (_, _) =>
            {
                closeFlyout?.Invoke();
                TryTerminateProcess(item.Pid);
            };
            menu.Items.Add(miKill);
        }

        menu.Opened += (_, _) => onMenuOpenChanged?.Invoke(true);
        menu.Closed += (_, _) => onMenuOpenChanged?.Invoke(false);
        menu.ShowAt(anchor);
    }

    private static bool TryForwardWin10ContextMenu(SecondaryTrayItem item, NativeMethods.POINT screenCursor)
    {
        if (item.OwnerHwnd == IntPtr.Zero || !NativeMethods.IsWindow(item.OwnerHwnd) || item.CallbackMessage == 0)
            return false;

        NativeMethods.AllowSetForegroundWindow(item.Pid);
        NativeMethods.SetForegroundWindow(item.OwnerHwnd);

        bool posted;
        if (item.IconVersion >= 4)
        {
            posted = NativeMethods.PostMessageW(
                item.OwnerHwnd,
                item.CallbackMessage,
                MakeLParam(screenCursor.X, screenCursor.Y),
                MakeLParam((int)NativeMethods.WM_CONTEXTMENU, unchecked((int)item.UId)));
        }
        else
        {
            posted = NativeMethods.PostMessageW(
                item.OwnerHwnd,
                item.CallbackMessage,
                new IntPtr(item.UId),
                new IntPtr(NativeMethods.WM_RBUTTONUP));
        }

        if (!posted)
            return false;

        return true;
    }

    private void StartFallbackTempRelease(SecondaryTrayItem item, string toastMessage)
    {
        SystemTrayManager.TemporarilyReleaseSingleIcon(item);
        App.Current.ShowTrayToast(LocalizationService.Tr("二级托盘提示", "Secondary Tray"), toastMessage);

        long now = Environment.TickCount64;
        var existing = _pendingRehides.FirstOrDefault(p =>
            p.Item.OwnerHwnd == item.OwnerHwnd && p.Item.UId == item.UId);
        if (existing != null)
        {
            existing.LastActiveTick = now;
        }
        else
        {
            _pendingRehides.Add(new PendingAutoRehide { Item = item, LastActiveTick = now });
        }

        if (!_fallbackWatchTimer.IsRunning)
        {
            _fallbackWatchTimer.Start();
        }
    }

    private void RemoveFallbackRehide(SecondaryTrayItem item)
    {
        _pendingRehides.RemoveAll(p => p.Item.OwnerHwnd == item.OwnerHwnd && p.Item.UId == item.UId);
        if (_pendingRehides.Count == 0 && _fallbackWatchTimer.IsRunning)
        {
            _fallbackWatchTimer.Stop();
        }
    }

    private void OnFallbackWatchTick(DispatcherQueueTimer sender, object args)
    {
        if (_pendingRehides.Count == 0 || App.Current.IsExiting)
        {
            _fallbackWatchTimer.Stop();
            return;
        }

        long now = Environment.TickCount64;
        bool cursorInTaskbar = IsCursorOverTaskbarArea();
        bool menuOpen = HasActivePopupMenuOrProcessMenu();

        var done = new List<PendingAutoRehide>();
        foreach (var p in _pendingRehides)
        {
            if (cursorInTaskbar || menuOpen)
            {
                p.LastActiveTick = now;
                continue;
            }

            if (now - p.LastActiveTick >= 5000)
            {
                done.Add(p);
            }
        }

        foreach (var p in done)
        {
            _pendingRehides.Remove(p);
            SystemTrayManager.RehideSingleIcon(p.Item);
        }

        if (_pendingRehides.Count == 0)
        {
            _fallbackWatchTimer.Stop();
        }
    }

    private void InstallWin11MenuCloseHook()
    {
        _win11MenuHookDelegate ??= OnWin11WinEvent;
        _win11MenuHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MENUSTART,
            NativeMethods.EVENT_SYSTEM_MENUPOPUPEND,
            IntPtr.Zero,
            _win11MenuHookDelegate,
            0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _win11FgHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _win11MenuHookDelegate,
            0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        if (_win11SafetyTimeoutTimer == null)
        {
            _win11SafetyTimeoutTimer = _dispatcher.CreateTimer();
            _win11SafetyTimeoutTimer.IsRepeating = false;
            _win11SafetyTimeoutTimer.Interval = TimeSpan.FromSeconds(15);
            _win11SafetyTimeoutTimer.Tick += OnWin11SafetyTimeoutTick;
        }
        _win11SafetyTimeoutTimer.Stop();
        _win11SafetyTimeoutTimer.Start();
    }

    private void OnWin11SafetyTimeoutTick(DispatcherQueueTimer sender, object args)
    {
        var target = _win11HookItem;
        if (target != null)
        {
            CleanupWin11Hook();
            SystemTrayManager.RehideSingleIcon(target);
        }
    }

    private void OnWin11WinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_win11HookItem == null) return;

        if (eventType is NativeMethods.EVENT_SYSTEM_MENUSTART or NativeMethods.EVENT_SYSTEM_MENUPOPUPSTART)
        {
            _win11SawMenu = true;
            return;
        }

        if (eventType is NativeMethods.EVENT_SYSTEM_MENUEND or NativeMethods.EVENT_SYSTEM_MENUPOPUPEND)
        {
            ScheduleWin11Rehide(delayMs: 300);
            return;
        }

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND &&
            Environment.TickCount64 - _win11HookStartTick > 450 &&
            _win11SawMenu)
        {
            ScheduleWin11Rehide(delayMs: 300);
        }
    }

    private void ScheduleWin11Rehide(int delayMs)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_win11HookItem == null) return;
            if (_win11RehideDelayTimer == null)
            {
                _win11RehideDelayTimer = _dispatcher.CreateTimer();
                _win11RehideDelayTimer.IsRepeating = false;
                _win11RehideDelayTimer.Tick += OnWin11RehideDelayTick;
            }
            _win11RehideDelayTimer.Stop();
            _win11RehideDelayTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            _win11RehideDelayTimer.Start();
        });
    }

    private void OnWin11RehideDelayTick(DispatcherQueueTimer sender, object args)
    {
        var target = _win11HookItem;
        CleanupWin11Hook();
        if (target != null)
        {
            SystemTrayManager.RehideSingleIcon(target);
        }
    }

    private void CleanupWin11Hook()
    {
        _win11HookItem = null;
        _win11RehideDelayTimer?.Stop();
        _win11SafetyTimeoutTimer?.Stop();
        if (_win11MenuHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_win11MenuHook);
            _win11MenuHook = IntPtr.Zero;
        }
        if (_win11FgHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_win11FgHook);
            _win11FgHook = IntPtr.Zero;
        }
    }

    private void StartMenuPositionClamp(SecondaryTrayItem item, NativeMethods.POINT anchorPoint)
    {
        StopMenuPositionClamp();
        if (item.Pid == 0)
            return;

        var areas = NativeMethods.GetWorkAreaFromPoint(anchorPoint);
        if (areas == null)
            return;

        _menuClampSessionId++;
        _menuClampTargetPid = item.Pid;
        _menuClampTargetMainHwnd = FindProcessMainWindow(item.Pid, item.ProcessName);
        _menuClampTargetOwnerHwnd = item.OwnerHwnd;
        _menuClampWorkArea = areas.Value.WorkArea;
        _menuClampSawMenu = false;
        _menuClampStartTick = Environment.TickCount64;
        _clampedMenuPositions.Clear();

        _menuClampHookDelegate ??= OnMenuClampWinEvent;
        const uint hookFlags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
        _menuClampShowHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_SHOW,
            NativeMethods.EVENT_OBJECT_SHOW,
            IntPtr.Zero,
            _menuClampHookDelegate,
            item.Pid, 0,
            hookFlags);
        _menuClampLocHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _menuClampHookDelegate,
            item.Pid, 0,
            hookFlags);
        _menuClampPopupHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MENUPOPUPSTART,
            NativeMethods.EVENT_SYSTEM_MENUPOPUPEND,
            IntPtr.Zero,
            _menuClampHookDelegate,
            item.Pid, 0,
            hookFlags);

        if (_menuClampTimeoutTimer == null)
        {
            _menuClampTimeoutTimer = _dispatcher.CreateTimer();
            _menuClampTimeoutTimer.IsRepeating = false;
            _menuClampTimeoutTimer.Interval = TimeSpan.FromSeconds(10);
            _menuClampTimeoutTimer.Tick += (_, _) => StopMenuPositionClamp();
        }
        _menuClampTimeoutTimer.Stop();
        _menuClampTimeoutTimer.Start();
    }

    private void StopMenuPositionClamp()
    {
        _menuClampSessionId++;
        _menuClampTimeoutTimer?.Stop();
        _menuClampEndDelayTimer?.Stop();

        if (_menuClampShowHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_menuClampShowHook);
            _menuClampShowHook = IntPtr.Zero;
        }
        if (_menuClampLocHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_menuClampLocHook);
            _menuClampLocHook = IntPtr.Zero;
        }
        if (_menuClampPopupHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_menuClampPopupHook);
            _menuClampPopupHook = IntPtr.Zero;
        }

        _menuClampTargetPid = 0;
        _menuClampTargetMainHwnd = IntPtr.Zero;
        _menuClampTargetOwnerHwnd = IntPtr.Zero;
        _menuClampSawMenu = false;
        _menuClampStartTick = 0;
        _clampedMenuPositions.Clear();
    }

    private void OnMenuClampWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_menuClampTargetPid == 0 || App.Current.IsExiting)
            return;

        if (eventType == NativeMethods.EVENT_SYSTEM_MENUPOPUPEND)
        {
            if (_menuClampSawMenu || Environment.TickCount64 - _menuClampStartTick > 200)
            {
                int endSessionId = _menuClampSessionId;
                _dispatcher.TryEnqueue(() =>
                {
                    if (endSessionId != _menuClampSessionId || _menuClampTargetPid == 0)
                        return;

                    if (_menuClampEndDelayTimer == null)
                    {
                        _menuClampEndDelayTimer = _dispatcher.CreateTimer();
                        _menuClampEndDelayTimer.IsRepeating = false;
                        _menuClampEndDelayTimer.Interval = TimeSpan.FromMilliseconds(300);
                        _menuClampEndDelayTimer.Tick += (_, _) =>
                        {
                            if (!HasAnyVisibleClampableMenuForTargetPid())
                            {
                                StopMenuPositionClamp();
                            }
                        };
                    }
                    _menuClampEndDelayTimer.Stop();
                    _menuClampEndDelayTimer.Start();
                });
            }
            return;
        }

        if (idObject != NativeMethods.OBJID_WINDOW || hwnd == IntPtr.Zero)
            return;

        if (eventType is NativeMethods.EVENT_SYSTEM_MENUPOPUPSTART
            or NativeMethods.EVENT_OBJECT_SHOW
            or NativeMethods.EVENT_OBJECT_LOCATIONCHANGE)
        {
            int sessionId = _menuClampSessionId;
            TryClampPopupWindow(hwnd);

            if (eventType is NativeMethods.EVENT_OBJECT_SHOW or NativeMethods.EVENT_SYSTEM_MENUPOPUPSTART)
            {
                _ = ScheduleMenuClampRecheckAsync(hwnd, sessionId, 35);
                _ = ScheduleMenuClampRecheckAsync(hwnd, sessionId, 90);
            }
        }
    }

    private async Task ScheduleMenuClampRecheckAsync(IntPtr hwnd, int sessionId, int delayMs)
    {
        await Task.Delay(delayMs);
        if (sessionId != _menuClampSessionId || App.Current.IsExiting)
            return;

        _dispatcher.TryEnqueue(() =>
        {
            if (sessionId != _menuClampSessionId || App.Current.IsExiting)
                return;
            TryClampPopupWindow(hwnd);
        });
    }

    private bool IsClampableMenuWindow(IntPtr hwnd, out NativeMethods.RECT rect, out string cls)
    {
        rect = default;
        cls = string.Empty;

        if (_menuClampTargetPid == 0 ||
            hwnd == IntPtr.Zero ||
            !NativeMethods.IsWindow(hwnd) ||
            !NativeMethods.IsWindowVisible(hwnd))
        {
            return false;
        }

        if (hwnd == _menuClampTargetMainHwnd || hwnd == _menuClampTargetOwnerHwnd)
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint winPid);
        if (winPid != _menuClampTargetPid)
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out rect))
            return false;

        if (rect.Width < 60 || rect.Height < 36)
            return false;

        long workAreaSize = (long)Math.Max(1, _menuClampWorkArea.Width) * Math.Max(1, _menuClampWorkArea.Height);
        long winAreaSize = (long)rect.Width * rect.Height;
        if (winAreaSize > workAreaSize * 85 / 100)
            return false;

        cls = NativeMethods.GetWindowClass(hwnd);
        int style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);

        bool classMatched =
            string.Equals(cls, "#32768", StringComparison.Ordinal) ||
            string.Equals(cls, "Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Popup", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("DropShadow", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Menu", StringComparison.OrdinalIgnoreCase);

        bool styleMatched =
            ((uint)style & NativeMethods.WS_POPUP) != 0 ||
            (exStyle & (NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW)) != 0;

        return classMatched || styleMatched;
    }

    private void TryClampPopupWindow(IntPtr hwnd)
    {
        if (!IsClampableMenuWindow(hwnd, out var rect, out var cls))
            return;

        _menuClampSawMenu = true;
        const int margin = 8;
        var rcWork = _menuClampWorkArea;

        if (rect.Bottom <= rcWork.Bottom - margin &&
            rect.Top >= rcWork.Top + margin &&
            rect.Left >= rcWork.Left + margin &&
            rect.Right <= rcWork.Right - margin)
        {
            return;
        }

        int maxLeft = Math.Max(rcWork.Left + margin, rcWork.Right - rect.Width - margin);
        int newX = Math.Clamp(rect.Left, rcWork.Left + margin, maxLeft);
        int newY = rect.Top;
        if (rect.Bottom > rcWork.Bottom - margin)
        {
            newY = Math.Max(rcWork.Top + margin, rcWork.Bottom - rect.Height - margin);
        }
        if (newY < rcWork.Top + margin)
        {
            newY = rcWork.Top + margin;
        }

        if (newX == rect.Left && newY == rect.Top)
            return;

        if (_clampedMenuPositions.TryGetValue(hwnd, out var prev) && prev.X == newX && prev.Y == newY)
            return;

        _clampedMenuPositions[hwnd] = (newX, newY);

        bool isStdMenu = string.Equals(cls, "#32768", StringComparison.Ordinal);
        uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS;
        IntPtr zOrder;
        if (isStdMenu)
        {
            flags |= NativeMethods.SWP_NOZORDER;
            zOrder = IntPtr.Zero;
        }
        else
        {
            zOrder = NativeMethods.HWND_TOPMOST;
        }

        try
        {
            NativeMethods.SetWindowPos(hwnd, zOrder, newX, newY, 0, 0, flags);
        }
        catch
        {
        }
    }

    private bool HasAnyVisibleClampableMenuForTargetPid()
    {
        if (_menuClampTargetPid == 0)
            return false;

        bool found = false;
        NativeMethods.EnumWindows((h, lParam) =>
        {
            if (IsClampableMenuWindow(h, out _, out _))
            {
                found = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static void SendRightClickInput()
    {
        var inputs = new NativeMethods.INPUT[2];
        inputs[0].type = NativeMethods.INPUT_MOUSE;
        inputs[0].mi.dwFlags = NativeMethods.MOUSEEVENTF_RIGHTDOWN;
        inputs[1].type = NativeMethods.INPUT_MOUSE;
        inputs[1].mi.dwFlags = NativeMethods.MOUSEEVENTF_RIGHTUP;
        NativeMethods.SendInput(2, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static bool IsCursorOverTaskbarArea()
    {
        NativeMethods.GetCursorPos(out var pt);
        foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" })
        {
            IntPtr h = NativeMethods.FindWindowW(cls, null);
            if (h != IntPtr.Zero && NativeMethods.IsWindowVisible(h) && NativeMethods.GetWindowRect(h, out var r) && r.Contains(pt, inflate: 8))
                return true;
        }
        return false;
    }

    private static bool HasActivePopupMenuOrProcessMenu()
    {
        IntPtr menu = NativeMethods.FindWindowW("#32768", null);
        return menu != IntPtr.Zero && NativeMethods.IsWindowVisible(menu);
    }

    private static IntPtr FindProcessMainWindow(uint pid, string processName)
    {
        IntPtr visibleBest = IntPtr.Zero;
        IntPtr hiddenBest = IntPtr.Zero;
        uint selfPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out uint winPid);
            if (winPid == 0 || winPid == selfPid) return true;

            bool match = (pid != 0 && winPid == pid) ||
                         (!string.IsNullOrWhiteSpace(processName) &&
                          string.Equals(NativeMethods.GetProcessExeName(winPid), processName, StringComparison.OrdinalIgnoreCase));
            if (!match) return true;

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

            string cls = NativeMethods.GetWindowClass(hWnd);
            if (NativeMethods.IsSystemIgnoredClass(cls)) return true;

            if (!NativeMethods.GetWindowRect(hWnd, out var rect)) return true;
            if (rect.Width < 120 || rect.Height < 80) return true;

            if (NativeMethods.IsWindowVisible(hWnd))
            {
                if (visibleBest == IntPtr.Zero) visibleBest = hWnd;
            }
            else if (hiddenBest == IntPtr.Zero && !string.IsNullOrWhiteSpace(NativeMethods.GetWindowTitle(hWnd)))
            {
                hiddenBest = hWnd;
            }
            return true;
        }, IntPtr.Zero);

        return visibleBest != IntPtr.Zero ? visibleBest : hiddenBest;
    }

    private static void LaunchApplication(string exePath, string displayName)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            App.Current.ShowTrayToast(
                LocalizationService.Tr("无法启动软件", "Cannot Launch Application"),
                LocalizationService.IsEnglish
                    ? $"Executable path for \"{displayName}\" was not found. Please launch it manually once."
                    : $"未找到「{displayName}」的可执行文件路径，请手动启动一次。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Current.ShowTrayToast(
                LocalizationService.Tr("启动失败", "Launch Failed"),
                LocalizationService.IsEnglish
                    ? $"Failed to launch \"{displayName}\": {ex.Message}"
                    : $"无法启动「{displayName}」：{ex.Message}");
        }
    }

    private static void TryTerminateProcess(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            p.Kill();
        }
        catch { }
    }

    private static IntPtr MakeLParam(int loWord, int hiWord) =>
        new((IntPtr.Size == 8)
            ? ((long)(hiWord & 0xFFFF) << 16) | (uint)(loWord & 0xFFFF)
            : ((hiWord << 16) | (loWord & 0xFFFF)));

    public void Dispose()
    {
        _fallbackWatchTimer.Stop();
        CleanupWin11Hook();
        StopMenuPositionClamp();
    }
}
