using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Windows.System;

namespace SteamEdgeHide;

public enum HotkeyAction
{
    ToggleTray = 1,
    ToggleSlide = 2,
    TogglePause = 3,
    ToggleBindWindow = 4,
    TogglePinWindow = 5,
    ToggleDeepHideTray = 6,
    ToggleMainWindow = 7,
    ToggleSecondaryTray = 8
}

public readonly record struct HotkeySpec(uint Modifiers, uint VirtualKey)
{
    public bool IsEmpty => VirtualKey == 0;

    public override string ToString() => HotkeyManager.Format(Modifiers, VirtualKey);
}

public sealed class HotkeyManager : IDisposable
{
    private const string WindowClassName = "EdgeStudio_HotkeySink_Wnd";
    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_staticDefProc;

    private readonly NativeMethods.WndProcDelegate _wndProcDelegate;
    private IntPtr _hwnd;
    private readonly HashSet<int> _registeredIds = [];
    private readonly Dictionary<HotkeySpec, string> _registeredGlobalSpecs = [];
    private readonly HashSet<int> _registeredSlotIds = [];
    private readonly HashSet<int> _registeredFullscreenSlotIds = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _slotHoldTimer;
    private int _activeSlotIndex = -1;
    private uint _activeSlotVk;
    private uint _activeSlotModifiers = NativeMethods.MOD_ALT;
    private uint _fullscreenSlotModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
    private bool _activeSlotAllowInFullscreen;
    private long _activeSlotDownTick;
    private bool _activeSlotHoldFired;

    public event Action<HotkeyAction>? HotkeyPressed;
    public event Action? SessionEnding;
    public event Action<int, bool>? SlotHotkeyHoldReached;
    public event Action<int, bool, bool>? SlotHotkeyReleased;

    public HotkeyManager()
    {
        _wndProcDelegate = WndProc;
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
            0, WindowClassName, "EdgeStudioHotkeySink", 0,
            0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowLongPtr(
                _hwnd,
                NativeMethods.GWLP_WNDPROC,
                Marshal.GetFunctionPointerForDelegate(_wndProcDelegate));
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id is >= 101 and <= 110)
            {
                OnSlotHotkeyDown(id - 101, allowInFullscreen: false);
                return IntPtr.Zero;
            }
            if (id is >= 201 and <= 210)
            {
                OnSlotHotkeyDown(id - 201, allowInFullscreen: true);
                return IntPtr.Zero;
            }
            if (Enum.IsDefined(typeof(HotkeyAction), id))
            {
                HotkeyPressed?.Invoke((HotkeyAction)id);
                return IntPtr.Zero;
            }
        }
        else if (msg is NativeMethods.WM_QUERYENDSESSION or NativeMethods.WM_ENDSESSION)
        {
            SessionEnding?.Invoke();
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public bool ApplyHotkeys(HotkeySettings settings, out List<string> errors)
    {
        errors = [];
        UnregisterAll();

        if (_hwnd == IntPtr.Zero)
            return false;

        var items = new (HotkeyAction Action, string Label, string Raw)[]
        {
            (HotkeyAction.ToggleSlide, "手动呼出/收起窗口", settings.ToggleSlide),
            (HotkeyAction.TogglePause, "暂停/恢复贴边隐藏", settings.TogglePause),
            (HotkeyAction.ToggleBindWindow, "绑定/解绑鼠标指向窗口", settings.ToggleBindWindow),
            (HotkeyAction.TogglePinWindow, "钉在最前端/取消置顶窗口", settings.TogglePinWindow),
            (HotkeyAction.ToggleDeepHideTray, "隐藏/恢复选中托盘图标", settings.ToggleDeepHideTray),
            (HotkeyAction.ToggleMainWindow, "唤出/隐藏 EdgeStudio 主界面", settings.ToggleMainWindow),
            (HotkeyAction.ToggleSecondaryTray, "呼出/收起二级托盘区", settings.ToggleSecondaryTray)
        };

        var seenSpecs = new Dictionary<HotkeySpec, string>();

        foreach (var (action, label, raw) in items)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            if (!TryParse(raw, out var spec) || spec.IsEmpty)
            {
                errors.Add($"「{label}」快捷键格式无效：{raw}");
                continue;
            }

            if (seenSpecs.TryGetValue(spec, out string? existingLabel))
            {
                errors.Add($"「{label}」与「{existingLabel}」使用了相同的快捷键 ({spec})");
                continue;
            }
            seenSpecs[spec] = label;

            int id = (int)action;
            uint flags = spec.Modifiers | NativeMethods.MOD_NOREPEAT;
            if (NativeMethods.RegisterHotKey(_hwnd, id, flags, spec.VirtualKey))
            {
                _registeredIds.Add(id);
                _registeredGlobalSpecs[spec] = label;
            }
            else
            {
                errors.Add(LocalizationService.Tr(
                    $"「{label}」({spec}) 注册失败，可能已被其他软件占用",
                    $"'{label}' ({spec}) could not be registered (already in use by another app)"));
            }
        }

        return errors.Count == 0;
    }

    public void UnregisterAll()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (int id in _registeredIds)
            {
                NativeMethods.UnregisterHotKey(_hwnd, id);
            }
        }
        _registeredIds.Clear();
        _registeredGlobalSpecs.Clear();
    }

    public static string NormalizeString(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        return TryParse(text, out var spec) && !spec.IsEmpty ? spec.ToString() : string.Empty;
    }

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        string trimmed = text.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
            return true;

        uint mods = 0;
        uint mainVk = 0;

        string[] tokens = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            switch (token.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= NativeMethods.MOD_CONTROL;
                    continue;
                case "ALT":
                    mods |= NativeMethods.MOD_ALT;
                    continue;
                case "SHIFT":
                    mods |= NativeMethods.MOD_SHIFT;
                    continue;
                case "WIN":
                case "WINDOWS":
                case "LWIN":
                case "RWIN":
                    mods |= NativeMethods.MOD_WIN;
                    continue;
            }

            if (TryParseVkToken(token, out uint vk) && vk != 0)
            {
                mainVk = vk;
            }
            else
            {
                return false;
            }
        }

        if (mainVk == 0)
            return false;

        spec = new HotkeySpec(mods, mainVk);
        return true;
    }

    private static bool TryParseVkToken(string token, out uint vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z')
            {
                vk = c;
                return true;
            }
            if (c is >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
            vk = c switch
            {
                '`' or '~' => 0xC0,
                '-' or '_' => 0xBD,
                '=' => 0xBB,
                '[' or '{' => 0xDB,
                ']' or '}' => 0xDD,
                '\\' or '|' => 0xDC,
                ';' or ':' => 0xBA,
                '\'' or '"' => 0xDE,
                ',' or '<' => 0xBC,
                '.' or '>' => 0xBE,
                '/' or '?' => 0xBF,
                _ => 0u
            };
            if (vk != 0) return true;
        }

        string upper = token.ToUpperInvariant();
        if (upper.Length is 2 or 3 && upper[0] == 'D' && char.IsDigit(upper[1]) && upper.Length == 2)
        {
            vk = upper[1];
            return true;
        }

        vk = upper switch
        {
            "ESC" or "ESCAPE" => 0x1B,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "SPACE" or "SPACEBAR" => 0x20,
            "BACKSPACE" or "BACK" => 0x08,
            "DEL" or "DELETE" => 0x2E,
            "INS" or "INSERT" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PGUP" or "PAGEUP" or "PRIOR" => 0x21,
            "PGDN" or "PAGEDOWN" or "NEXT" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "PAUSE" => 0x13,
            "CAPSLOCK" or "CAPITAL" => 0x14,
            "OEMTILDE" => 0xC0,
            "OEMMINUS" => 0xBD,
            "OEMPLUS" => 0xBB,
            "OEMOPENBRACKETS" or "OEM4" => 0xDB,
            "OEMCLOSEBRACKETS" or "OEM6" => 0xDD,
            "OEM5" or "OEMPIPE" => 0xDC,
            "OEM1" or "OEMSEMICOLON" => 0xBA,
            "OEM7" or "OEMQUOTES" => 0xDE,
            "OEMCOMMA" => 0xBC,
            "OEMPERIOD" => 0xBE,
            "OEM2" or "OEMQUESTION" => 0xBF,
            _ => 0u
        };
        if (vk != 0) return true;

        if (upper.StartsWith('F') && int.TryParse(upper[1..], out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + fNum - 1);
            return true;
        }

        if (upper.StartsWith("NUMPAD") && int.TryParse(upper[6..], out int np) && np is >= 0 and <= 9)
        {
            vk = (uint)(0x60 + np);
            return true;
        }

        if (Enum.TryParse<VirtualKey>(token, true, out var parsedVk))
        {
            uint candidate = (uint)parsedVk;
            if (!IsModifierOnlyVk(candidate) && candidate > 0)
            {
                vk = candidate;
                return true;
            }
        }

        return false;
    }

    public static bool IsModifierOnlyVk(uint vk) =>
        vk is 0 or 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    public static string Format(uint modifiers, uint vk)
    {
        if (vk == 0 || IsModifierOnlyVk(vk))
            return string.Empty;

        var parts = new List<string>(5);
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatVkName(vk));
        return string.Join("+", parts);
    }

    public static string FormatModifierPreview(uint modifiers)
    {
        var parts = new List<string>(5);
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        return parts.Count > 0 ? string.Join("+", parts) + " + ..." : string.Empty;
    }

    public static string FormatVkName(uint vk)
    {
        if (vk is >= 'A' and <= 'Z') return ((char)vk).ToString();
        if (vk is >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x70 + 1}";
        if (vk is >= 0x60 and <= 0x69) return $"NumPad{vk - 0x60}";

        return vk switch
        {
            0xC0 => "`",
            0xBD => "-",
            0xBB => "=",
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xBA => ";",
            0xDE => "'",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0x0D => "Enter",
            0x1B => "Esc",
            0x09 => "Tab",
            0x20 => "Space",
            0x08 => "Backspace",
            0x2E => "Delete",
            0x2D => "Insert",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            _ => ((VirtualKey)vk).ToString()
        };
    }

    public static uint ParseModifiers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return NativeMethods.MOD_ALT;

        uint mods = 0;
        string[] tokens = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            switch (token.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= NativeMethods.MOD_CONTROL;
                    break;
                case "ALT":
                    mods |= NativeMethods.MOD_ALT;
                    break;
                case "SHIFT":
                    mods |= NativeMethods.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                case "LWIN":
                case "RWIN":
                    mods |= NativeMethods.MOD_WIN;
                    break;
            }
        }
        return mods == 0 ? NativeMethods.MOD_ALT : mods;
    }

    public static string FormatModifiers(uint modifiers)
    {
        var parts = new List<string>(4);
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        return parts.Count > 0 ? string.Join("+", parts) : "Alt";
    }

    public static int CountModifiers(uint modifiers)
    {
        int count = 0;
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) count++;
        if ((modifiers & NativeMethods.MOD_ALT) != 0) count++;
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) count++;
        if ((modifiers & NativeMethods.MOD_WIN) != 0) count++;
        return count;
    }

    public static uint ParseModifiersExact(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 0;

        uint mods = 0;
        string[] tokens = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            switch (token.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= NativeMethods.MOD_CONTROL;
                    break;
                case "ALT":
                    mods |= NativeMethods.MOD_ALT;
                    break;
                case "SHIFT":
                    mods |= NativeMethods.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                case "LWIN":
                case "RWIN":
                    mods |= NativeMethods.MOD_WIN;
                    break;
            }
        }
        return mods;
    }

    public static string NormalizeTwoModifiersString(string? raw, string fallback = "Ctrl+Alt")
    {
        uint mods = ParseModifiersExact(raw);
        return CountModifiers(mods) == 2 ? FormatModifiers(mods) : fallback;
    }

    public static string NormalizeModifiersString(string? raw) =>
        FormatModifiers(ParseModifiers(raw));

    public bool ApplySlotHotkeys(
        BookmarkGlobalSettings bookmark,
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher,
        out List<string> errors) =>
        ApplySlotHotkeys(
            bookmark.EnableSlotHotkeys,
            bookmark.SlotHotkeyModifiers,
            bookmark.EnableFullscreenSlotHotkeys,
            bookmark.FullscreenSlotHotkeyModifiers,
            dispatcher,
            out errors);

    public bool ApplySlotHotkeys(
        bool enabled,
        string? modifiersRaw,
        bool fullscreenEnabled,
        string? fullscreenModifiersRaw,
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher,
        out List<string> errors)
    {
        errors = [];
        UnregisterSlotHotkeys();
        if ((!enabled && !fullscreenEnabled) || _hwnd == IntPtr.Zero)
            return true;

        if (_slotHoldTimer == null)
        {
            _slotHoldTimer = dispatcher.CreateTimer();
            _slotHoldTimer.Interval = TimeSpan.FromMilliseconds(16);
            _slotHoldTimer.Tick += OnSlotHoldTimerTick;
        }

        uint mods = ParseModifiers(modifiersRaw);
        _activeSlotModifiers = mods;
        string modLabel = FormatModifiers(mods);

        if (enabled)
        {
            for (int i = 0; i < 10; i++)
            {
                int id = 101 + i;
                uint vk = i == 9 ? (uint)'0' : (uint)('1' + i);
                string keyName = i == 9 ? "0" : (i + 1).ToString();
                var slotSpec = new HotkeySpec(mods, vk);
                if (_registeredGlobalSpecs.TryGetValue(slotSpec, out string? conflictGlobal))
                {
                    errors.Add(LocalizationService.Tr(
                        $"槽位热键「{modLabel}+{keyName}」与本软件全局热键「{conflictGlobal}」冲突",
                        $"Slot hotkey '{modLabel}+{keyName}' conflicts with '{conflictGlobal}'"));
                }
                else if (NativeMethods.RegisterHotKey(_hwnd, id, mods | NativeMethods.MOD_NOREPEAT, vk))
                {
                    _registeredSlotIds.Add(id);
                }
                else
                {
                    string msg = LocalizationService.Tr(
                        $"「{modLabel}+{keyName}」槽位热键注册失败，可能已被其他软件占用",
                        $"Slot hotkey '{modLabel}+{keyName}' failed to register (in use by another app)");
                    errors.Add(msg);
                    Program.AppendDiagLog($"SlotHotkey register failed: {modLabel}+{keyName}");
                }
            }
        }

        if (fullscreenEnabled)
        {
            uint fsMods = ParseModifiersExact(fullscreenModifiersRaw);
            if (CountModifiers(fsMods) != 2)
            {
                errors.Add("全屏穿透槽位热键必须包含且仅包含 2 个不同的修饰键");
            }
            else if (enabled && fsMods == _activeSlotModifiers)
            {
                errors.Add("全屏穿透槽位热键不能与常规槽位热键使用相同的修饰键组合");
            }
            else
            {
                _fullscreenSlotModifiers = fsMods;
                string fsLabel = FormatModifiers(fsMods);
                for (int i = 0; i < 10; i++)
                {
                    int id = 201 + i;
                    uint vk = i == 9 ? (uint)'0' : (uint)('1' + i);
                    string keyName = i == 9 ? "0" : (i + 1).ToString();
                    if (NativeMethods.RegisterHotKey(_hwnd, id, fsMods | NativeMethods.MOD_NOREPEAT, vk))
                    {
                        _registeredFullscreenSlotIds.Add(id);
                    }
                    else
                    {
                        string msg = $"「{fsLabel}+{keyName}」全屏穿透槽位热键注册失败，可能已被其他软件占用";
                        errors.Add(msg);
                        Program.AppendDiagLog($"FullscreenSlotHotkey register failed: {fsLabel}+{keyName}");
                    }
                }
            }
        }

        return errors.Count == 0;
    }

    public void UnregisterSlotHotkeys()
    {
        _slotHoldTimer?.Stop();
        if (_activeSlotIndex >= 0 && _activeSlotHoldFired)
        {
            int prevIdx = _activeSlotIndex;
            bool prevAllowFs = _activeSlotAllowInFullscreen;
            _activeSlotIndex = -1;
            _activeSlotHoldFired = false;
            _activeSlotAllowInFullscreen = false;
            SlotHotkeyReleased?.Invoke(prevIdx, true, prevAllowFs);
        }
        else
        {
            _activeSlotIndex = -1;
            _activeSlotHoldFired = false;
            _activeSlotAllowInFullscreen = false;
        }
        if (_hwnd != IntPtr.Zero)
        {
            foreach (int id in _registeredSlotIds)
            {
                NativeMethods.UnregisterHotKey(_hwnd, id);
            }
            foreach (int id in _registeredFullscreenSlotIds)
            {
                NativeMethods.UnregisterHotKey(_hwnd, id);
            }
        }
        _registeredSlotIds.Clear();
        _registeredFullscreenSlotIds.Clear();
    }

    private void OnSlotHotkeyDown(int slotIndex, bool allowInFullscreen)
    {
        if (_activeSlotIndex >= 0 && (_activeSlotIndex != slotIndex || _activeSlotAllowInFullscreen != allowInFullscreen))
        {
            int prevIdx = _activeSlotIndex;
            bool prevWasHold = _activeSlotHoldFired;
            bool prevAllowFs = _activeSlotAllowInFullscreen;
            _activeSlotIndex = -1;
            _activeSlotHoldFired = false;
            _activeSlotAllowInFullscreen = false;
            SlotHotkeyReleased?.Invoke(prevIdx, prevWasHold, prevAllowFs);
        }

        _activeSlotIndex = slotIndex;
        _activeSlotVk = slotIndex == 9 ? (uint)'0' : (uint)('1' + slotIndex);
        _activeSlotAllowInFullscreen = allowInFullscreen;
        _activeSlotDownTick = Environment.TickCount64;
        _activeSlotHoldFired = false;
        _slotHoldTimer?.Start();
    }

    private bool AreActiveSlotModifiersDown()
    {
        uint mods = _activeSlotAllowInFullscreen ? _fullscreenSlotModifiers : _activeSlotModifiers;
        if ((mods & NativeMethods.MOD_CONTROL) != 0 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) == 0)
            return false;
        if ((mods & NativeMethods.MOD_ALT) != 0 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) == 0)
            return false;
        if ((mods & NativeMethods.MOD_SHIFT) != 0 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) == 0)
            return false;
        if ((mods & NativeMethods.MOD_WIN) != 0 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) == 0 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) == 0)
            return false;
        return true;
    }

    private void OnSlotHoldTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_activeSlotIndex < 0)
        {
            sender.Stop();
            return;
        }

        bool modsDown = AreActiveSlotModifiersDown();
        bool keyDown = (NativeMethods.GetAsyncKeyState((int)_activeSlotVk) & 0x8000) != 0;
        if (!modsDown || !keyDown)
        {
            int idx = _activeSlotIndex;
            bool wasHold = _activeSlotHoldFired;
            bool allowFs = _activeSlotAllowInFullscreen;
            _activeSlotIndex = -1;
            _activeSlotHoldFired = false;
            _activeSlotAllowInFullscreen = false;
            sender.Stop();
            SlotHotkeyReleased?.Invoke(idx, wasHold, allowFs);
            return;
        }

        if (!_activeSlotHoldFired && Environment.TickCount64 - _activeSlotDownTick >= 220)
        {
            _activeSlotHoldFired = true;
            SlotHotkeyHoldReached?.Invoke(_activeSlotIndex, _activeSlotAllowInFullscreen);
        }
    }

    public void Dispose()
    {
        UnregisterAll();
        UnregisterSlotHotkeys();
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr hwnd = _hwnd;
            _hwnd = IntPtr.Zero;
            if (!NativeMethods.DestroyWindow(hwnd))
            {
                NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }
}
