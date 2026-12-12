using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SteamEdgeHide;

public sealed class IncomingMessageNotification
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string AppKey { get; init; } = "";          // "wechat" | "qq"
    public string ProcessName { get; init; } = "";     // e.g. "Weixin" / "QQ"
    public string ExePath { get; init; } = "";
    public uint ProcessId { get; init; }
    public IntPtr SourceHwnd { get; init; }
    public string SenderName { get; init; } = "";      // 联系人或群名
    public string MessagePreview { get; init; } = "";  // 最新消息预览
    public int UnreadCount { get; init; } = 1;
    public DateTime ReceivedAt { get; init; } = DateTime.Now;
}

internal readonly record struct NotificationTargetWindow(
    IntPtr Hwnd,
    uint Pid,
    string ProcessName,
    string ExePath,
    string AppKey);

/// <summary>
/// 微信 / QQ 桌面消息监听引擎（零注入、零内存读取、原生 COM VTable IUIAutomation）。
/// 仅在目标窗口处于非前台时低频增量轮询（1300ms），通过会话快照 Diff 去重派发新消息通知。
/// </summary>
internal sealed class MessageNotificationWatcher : IDisposable
{
    private const int PollIntervalMs = 1300;
    private const int CoInitMultiThreaded = 0x0;
    private const int CoENotInitialized = unchecked((int)0x800401F0);
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private const int TreeScopeChildren = 2;
    private const int TreeScopeDescendants = 4;
    private const int UiaListControlTypeId = 50008;
    private const int UiaListItemControlTypeId = 50007;
    private const int UiaTextControlTypeId = 50020;
    private const int UiaGroupControlTypeId = 50026;
    private const int UiaPaneControlTypeId = 50033;

    private static readonly Regex s_unreadCountRegex = new(
        @"^(?:\[)?(?<cnt>\d+)\+?(?:条未读|条新消息|条消息|条|未读)(?:\])?$",
        RegexOptions.Compiled);

    private static readonly Regex s_pureTimeRegex = new(
        @"^(?:刚刚|\d+\s*分钟前|昨天(?:\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?)?|前天(?:\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?)?|(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?|星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}/\d{1,2}|\d{2,4}/\d{1,2}/\d{1,2}|\d{4}-\d{1,2}-\d{1,2}|\d{4}年\d{1,2}月\d{1,2}日|\d{1,2}月\d{1,2}日)$",
        RegexOptions.Compiled);

    private static readonly Regex s_trailingTimeRegex = new(
        @"(?:\s+(?:刚刚|\d+\s*分钟前|(?:昨天|前天)?\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?|星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}/\d{1,2}|\d{2,4}/\d{1,2}/\d{1,2}|\d{4}-\d{1,2}-\d{1,2}))+$",
        RegexOptions.Compiled);

    private readonly Func<IReadOnlyList<NotificationTargetWindow>> _getManagedTargets;
    private readonly ManualResetEventSlim _wakeSignal = new(false);
    private readonly object _settingsLock = new();
    private readonly Dictionary<string, ChatSessionSnapshot> _baselineSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NotifiedSnapshot> _lastNotifiedSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _zeroUnreadStreak = new(StringComparer.Ordinal);
    private readonly HashSet<string> _initializedApps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _wasForegroundByApp = new(StringComparer.Ordinal);

    private NotificationHubSettings _settings = new();
    private Thread? _workerThread;
    private volatile bool _disposed;

    public event Action<IncomingMessageNotification>? MessageReceived;

    private sealed record ChatSessionSnapshot(
        string ConversationName,
        string Preview,
        int UnreadCount,
        bool IsMuted);

    private sealed record NotifiedSnapshot(
        string LastPreview,
        int LastUnreadCount);

    private sealed record ParsedSessionItem(
        string ConversationKey,
        string SenderName,
        string MessagePreview,
        int UnreadCount,
        bool IsMuted);

    private sealed class QqSessionDraft(bool isSelected)
    {
        public bool IsSelected { get; } = isSelected;
        public string SenderName { get; set; } = "";
        public int UnreadCount { get; set; }
        public bool IsMuted { get; set; }
        public bool ExpectingBadgeText { get; set; }
        private readonly System.Text.StringBuilder _preview = new();

        public void AddPreviewPart(string part)
        {
            if (string.IsNullOrWhiteSpace(part)) return;
            if (_preview.Length > 0)
            {
                char last = _preview[^1];
                if (last != '：' && last != ':')
                    _preview.Append(' ');
            }
            _preview.Append(part);
        }

        public ParsedSessionItem? Build()
        {
            if (string.IsNullOrWhiteSpace(SenderName))
                return null;
            string preview = _preview.ToString().Trim();
            if (preview.StartsWith("[草稿]", StringComparison.Ordinal))
                return null;

            return new ParsedSessionItem(
                ConversationKey: SenderName,
                SenderName: SenderName,
                MessagePreview: preview,
                UnreadCount: UnreadCount,
                IsMuted: IsMuted);
        }
    }

    private static bool TryParseBadgeInt(string text, out int count)
    {
        count = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim().TrimEnd('+');
        if (int.TryParse(t, out int n) && n > 0 && n <= 9999)
        {
            count = n;
            return true;
        }
        return TryParseUnreadNumber(text, out count);
    }

    public MessageNotificationWatcher(Func<IReadOnlyList<NotificationTargetWindow>> getManagedTargets)
    {
        _getManagedTargets = getManagedTargets ?? throw new ArgumentNullException(nameof(getManagedTargets));
    }

    public void Start(NotificationHubSettings initialSettings)
    {
        UpdateSettings(initialSettings);
        if (_workerThread != null) return;

        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "EdgeStudio.NotificationWatcher"
        };
        _workerThread.Start();
    }

    public void UpdateSettings(NotificationHubSettings settings)
    {
        lock (_settingsLock)
        {
            bool wasEnabled = _settings.Enabled;
            bool wasWeChat = _settings.EnableWeChat;
            bool wasQq = _settings.EnableQQ;

            _settings = settings.Clone();
            _settings.Normalize();

            if (!wasEnabled && _settings.Enabled)
            {
                _baselineSnapshots.Clear();
                _lastNotifiedSnapshots.Clear();
                _zeroUnreadStreak.Clear();
                _initializedApps.Clear();
                _wasForegroundByApp.Clear();
            }
            else
            {
                if (!wasWeChat && _settings.EnableWeChat)
                {
                    ClearAppSnapshots("wechat");
                }
                if (!wasQq && _settings.EnableQQ)
                {
                    ClearAppSnapshots("qq");
                }
            }
        }
        _wakeSignal.Set();
    }

    private void ClearAppSnapshots(string appKey)
    {
        string prefix = appKey + "::";
        foreach (string k in _baselineSnapshots.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            _baselineSnapshots.Remove(k);
        foreach (string k in _lastNotifiedSnapshots.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            _lastNotifiedSnapshots.Remove(k);
        foreach (string k in _zeroUnreadStreak.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            _zeroUnreadStreak.Remove(k);

        _initializedApps.Remove(appKey);
        _wasForegroundByApp.Remove(appKey);
    }

    private NotificationHubSettings GetSettingsSnapshot()
    {
        lock (_settingsLock)
        {
            return _settings.Clone();
        }
    }

    private void WorkerLoop()
    {
        bool comInitializedHere = false;
        IntPtr pUia = IntPtr.Zero;
        IntPtr pTrueCond = IntPtr.Zero;

        try
        {
            int initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
            if (initHr == 0 || initHr == 1)
                comInitializedHere = true;

            EnsureUiaReady(ref pUia, ref pTrueCond);

            while (!_disposed)
            {
                var cfg = GetSettingsSnapshot();
                if (!cfg.Enabled || (!cfg.EnableWeChat && !cfg.EnableQQ))
                {
                    _wakeSignal.Wait(PollIntervalMs);
                    _wakeSignal.Reset();
                    continue;
                }

                if (pUia == IntPtr.Zero || pTrueCond == IntPtr.Zero)
                {
                    EnsureUiaReady(ref pUia, ref pTrueCond);
                }

                if (pUia != IntPtr.Zero && pTrueCond != IntPtr.Zero)
                {
                    try
                    {
                        PollOnce(pUia, pTrueCond, cfg);
                    }
                    catch
                    {
                        // 忽略单次目标窗口瞬时销毁或跨进程超时异常
                    }
                }

                _wakeSignal.Wait(PollIntervalMs);
                _wakeSignal.Reset();
            }
        }
        finally
        {
            ReleaseCom(pTrueCond);
            ReleaseCom(pUia);
            if (comInitializedHere)
            {
                try { Win32.CoUninitialize(); } catch { }
            }
        }
    }

    private static void EnsureUiaReady(ref IntPtr pUia, ref IntPtr pTrueCond)
    {
        if (pUia == IntPtr.Zero)
        {
            Guid clsidUia = new("ff48dba4-60ef-4201-aa87-54103eef594e"); // CLSID_CUIAutomation
            Guid iidUia = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");   // IID_IUIAutomation
            int hr = Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
            if (hr == CoENotInitialized)
            {
                int initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
                if (initHr != RpcEChangedMode)
                {
                    Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
                }
            }
        }

        if (pUia != IntPtr.Zero && pTrueCond == IntPtr.Zero)
        {
            IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
            var createTrueCond = Marshal.GetDelegateForFunctionPointer<UiaCreateTrueConditionDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 21 * IntPtr.Size)); // Slot 21: CreateTrueCondition
            if (createTrueCond(pUia, out pTrueCond) != 0)
            {
                pTrueCond = IntPtr.Zero;
            }
        }
    }

    private void PollOnce(IntPtr pUia, IntPtr pTrueCond, NotificationHubSettings cfg)
    {
        var targets = ResolveTargets(cfg);
        if (targets.Count == 0)
            return;

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgPid = 0;
        if (fgHwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);
        }

        IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
        var elementFromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
            Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size)); // Slot 6: ElementFromHandle

        foreach (var target in targets)
        {
            if (_disposed) return;

            bool isForeground = target.Hwnd == fgHwnd || (fgPid != 0 && fgPid == target.Pid);
            if (isForeground)
            {
                _wasForegroundByApp[target.AppKey] = true;
                continue;
            }

            bool returnedFromForeground = _wasForegroundByApp.TryGetValue(target.AppKey, out bool wasFg) && wasFg;
            if (returnedFromForeground)
            {
                _wasForegroundByApp[target.AppKey] = false;
            }

            var items = ReadTargetSessionItems(pUia, elementFromHandle, pTrueCond, target, out string currentChatName, out int activeUnreadBarCount);
            if (items == null)
                continue;

            bool baselineReady = _initializedApps.Contains(target.AppKey) && !returnedFromForeground;

            // 同轮按 (AppKey, SenderName) 聚合去重，避免微信置顶与非置顶同名会话相互覆盖
            var aggregated = new Dictionary<string, ParsedSessionItem>(StringComparer.Ordinal);
            foreach (var rawItem in items)
            {
                string senderKey = $"{target.AppKey}::{rawItem.SenderName}";
                if (!aggregated.TryGetValue(senderKey, out var existing))
                {
                    aggregated[senderKey] = rawItem;
                }
                else if (rawItem.UnreadCount > 0 && existing.UnreadCount <= 0)
                {
                    aggregated[senderKey] = rawItem;
                }
            }

            foreach (var kv in aggregated)
            {
                string fullKey = kv.Key;
                var item = kv.Value;

                string normPreview = NormalizePreviewForDiff(item.MessagePreview);
                int effectiveUnread = item.UnreadCount;
                bool isCurrentActiveChat = !string.IsNullOrWhiteSpace(currentChatName) &&
                    string.Equals(item.SenderName, currentChatName, StringComparison.Ordinal);

                _baselineSnapshots.TryGetValue(fullKey, out var prevBaseline);

                if (isCurrentActiveChat && activeUnreadBarCount > 0)
                {
                    effectiveUnread = Math.Max(effectiveUnread, activeUnreadBarCount);
                }
                else if ((isCurrentActiveChat || target.AppKey == "qq") && baselineReady && !item.IsMuted &&
                         !string.IsNullOrWhiteSpace(normPreview) &&
                         prevBaseline != null &&
                         !string.Equals(prevBaseline.Preview, normPreview, StringComparison.Ordinal))
                {
                    effectiveUnread = Math.Max(effectiveUnread, 1);
                }

                _baselineSnapshots[fullKey] = new ChatSessionSnapshot(item.SenderName, normPreview, effectiveUnread, item.IsMuted);

                if (!baselineReady)
                {
                    // 首轮初始化或刚从前台切回后台首轮：同步写入已播报基线，绝不补发历史未读
                    if (effectiveUnread > 0 && !item.IsMuted)
                    {
                        _lastNotifiedSnapshots[fullKey] = new NotifiedSnapshot(normPreview, effectiveUnread);
                        _zeroUnreadStreak[fullKey] = 0;
                    }
                    else
                    {
                        _lastNotifiedSnapshots.Remove(fullKey);
                        _zeroUnreadStreak.Remove(fullKey);
                    }
                    continue;
                }

                if (effectiveUnread <= 0)
                {
                    // 仅当会话在 UIA 中明确已读归零（连续 2 轮为 0）后才清除播报快照
                    int streak = _zeroUnreadStreak.TryGetValue(fullKey, out int s) ? s + 1 : 1;
                    _zeroUnreadStreak[fullKey] = streak;
                    if (streak >= 2)
                    {
                        _lastNotifiedSnapshots.Remove(fullKey);
                    }
                    continue;
                }

                _zeroUnreadStreak[fullKey] = 0;

                if (item.IsMuted)
                    continue;

                bool shouldNotify = !_lastNotifiedSnapshots.TryGetValue(fullKey, out var prevNotified) ||
                                    !string.Equals(normPreview, prevNotified.LastPreview, StringComparison.Ordinal) ||
                                    effectiveUnread > prevNotified.LastUnreadCount;

                if (!shouldNotify)
                    continue;

                _lastNotifiedSnapshots[fullKey] = new NotifiedSnapshot(normPreview, effectiveUnread);

                MessageReceived?.Invoke(new IncomingMessageNotification
                {
                    AppKey = target.AppKey,
                    ProcessName = target.ProcessName,
                    ExePath = target.ExePath,
                    ProcessId = target.Pid,
                    SourceHwnd = target.Hwnd,
                    SenderName = item.SenderName,
                    MessagePreview = string.IsNullOrWhiteSpace(normPreview) ? "发来一条新消息" : normPreview,
                    UnreadCount = effectiveUnread,
                    ReceivedAt = DateTime.Now
                });
            }

            if (!_initializedApps.Contains(target.AppKey))
            {
                _initializedApps.Add(target.AppKey);
            }
        }
    }

    private static string NormalizePreviewForDiff(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string collapsed = Regex.Replace(raw.Trim(), @"\s+", " ");
        string stripped = s_trailingTimeRegex.Replace(collapsed, "").Trim();
        return s_pureTimeRegex.IsMatch(stripped) ? string.Empty : stripped;
    }

    private List<NotificationTargetWindow> ResolveTargets(NotificationHubSettings cfg)
    {
        var result = new List<NotificationTargetWindow>(2);
        var coveredApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var managed = _getManagedTargets();
            foreach (var t in managed)
            {
                if (t.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(t.Hwnd)) continue;
                if (t.AppKey == "wechat" && !cfg.EnableWeChat) continue;
                if (t.AppKey == "qq" && !cfg.EnableQQ) continue;

                if (coveredApps.Add(t.AppKey))
                {
                    result.Add(t);
                }
            }
        }
        catch { }

        bool needWeChat = cfg.EnableWeChat && !coveredApps.Contains("wechat");
        bool needQq = cfg.EnableQQ && !coveredApps.Contains("qq");
        if (!needWeChat && !needQq)
            return result;

        var fallbackByApp = new Dictionary<string, (NotificationTargetWindow Win, long Area)>(StringComparer.OrdinalIgnoreCase);
        var pidMap = new Dictionary<uint, (string ProcName, string AppKey)>();

        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    string pn = p.ProcessName;
                    if (needWeChat && (pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ||
                                       pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase)))
                    {
                        pidMap[(uint)p.Id] = (pn, "wechat");
                    }
                    else if (needQq && pn.Equals("QQ", StringComparison.OrdinalIgnoreCase))
                    {
                        pidMap[(uint)p.Id] = (pn, "qq");
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }

        if (pidMap.Count == 0)
            return result;

        NativeMethods.EnumWindows((h, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (!pidMap.TryGetValue(pid, out var info))
                return true;

            if (!NativeMethods.GetWindowRect(h, out var rect))
                return true;
            if (rect.Width < 300 || rect.Height < 240)
                return true;

            var clsSb = new System.Text.StringBuilder(128);
            int clsLen = NativeMethods.GetClassName(h, clsSb, clsSb.Capacity);
            string cls = clsLen > 0 ? clsSb.ToString() : "";
            if (string.IsNullOrWhiteSpace(cls) ||
                cls.Contains("TrayIconMessageWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("IME", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("Chrome_WidgetWin_0", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            long area = (long)rect.Width * rect.Height;
            bool isVisible = NativeMethods.IsWindowVisible(h);
            long score = (isVisible ? 1_000_000_000L : 0L) + area;
            if (!fallbackByApp.TryGetValue(info.AppKey, out var cur) || score > cur.Area)
            {
                string exe = NativeMethods.GetProcessFullPath(pid) ?? "";
                fallbackByApp[info.AppKey] = (new NotificationTargetWindow(h, pid, info.ProcName, exe, info.AppKey), score);
            }
            return true;
        }, IntPtr.Zero);

        foreach (var kv in fallbackByApp)
        {
            result.Add(kv.Value.Win);
        }

        return result;
    }

    private static List<ParsedSessionItem>? ReadTargetSessionItems(
        IntPtr pUia,
        UiaElementFromHandleDelegate elementFromHandle,
        IntPtr pTrueCond,
        NotificationTargetWindow target,
        out string currentChatName,
        out int activeUnreadBarCount)
    {
        currentChatName = "";
        activeUnreadBarCount = 0;

        IntPtr pRoot = IntPtr.Zero;
        IntPtr pAll = IntPtr.Zero;

        try
        {
            if (elementFromHandle(pUia, target.Hwnd, out pRoot) != 0 || pRoot == IntPtr.Zero)
                return null;

            IntPtr rootVtbl = Marshal.ReadIntPtr(pRoot);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(rootVtbl, 6 * IntPtr.Size)); // Slot 6: FindAll

            if (findAll(pRoot, TreeScopeDescendants, pTrueCond, out pAll) != 0 || pAll == IntPtr.Zero)
                return null;

            IntPtr arrVtbl = Marshal.ReadIntPtr(pAll);
            var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));

            if (getLen(pAll, out int totalLen) != 0 || totalLen <= 0)
                return null;

            int cap = Math.Min(totalLen, 750);
            var wechat4Items = new List<ParsedSessionItem>();
            var qqNtItems = new List<ParsedSessionItem>();
            var genericListItems = new List<ParsedSessionItem>();
            bool insideWeChatSessionList = false;
            bool insideQqSessionList = false;
            QqSessionDraft? currentQqDraft = null;

            void FlushCurrentQqDraft()
            {
                if (currentQqDraft == null) return;
                var built = currentQqDraft.Build();
                if (built != null)
                    qqNtItems.Add(built);
                currentQqDraft = null;
            }

            for (int i = 0; i < cap; i++)
            {
                IntPtr pEl = IntPtr.Zero;
                try
                {
                    if (getEl(pAll, i, out pEl) != 0 || pEl == IntPtr.Zero)
                        continue;

                    IntPtr elVtbl = Marshal.ReadIntPtr(pEl);
                    var getCtrlType = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(elVtbl, 21 * IntPtr.Size));
                    if (getCtrlType(pEl, out int ctrlType) != 0)
                        continue;

                    string autoId = ReadBstrProperty(pEl, elVtbl, 29);
                    string cls = ReadBstrProperty(pEl, elVtbl, 30);

                    if (target.AppKey == "qq")
                    {
                        if (!insideQqSessionList &&
                            (cls.Contains("recent-contact-list", StringComparison.OrdinalIgnoreCase) ||
                             (ctrlType == UiaPaneControlTypeId &&
                              ReadBstrProperty(pEl, elVtbl, 23).Trim().Equals("会话列表", StringComparison.Ordinal))))
                        {
                            insideQqSessionList = true;
                            continue;
                        }

                        if (cls.Contains("chat-header__contact-name", StringComparison.OrdinalIgnoreCase))
                        {
                            FlushCurrentQqDraft();
                            insideQqSessionList = false;
                            string cur = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                            if (!string.IsNullOrWhiteSpace(cur))
                                currentChatName = cur;
                            continue;
                        }

                        if (autoId.Equals("ml-root", StringComparison.OrdinalIgnoreCase))
                        {
                            FlushCurrentQqDraft();
                            insideQqSessionList = false;
                            continue;
                        }

                        if (insideQqSessionList)
                        {
                            if (ctrlType == UiaGroupControlTypeId &&
                                cls.Contains("recent-contact-item", StringComparison.OrdinalIgnoreCase))
                            {
                                FlushCurrentQqDraft();
                                bool isSel = cls.Contains("recent-contact-item--selected", StringComparison.OrdinalIgnoreCase);
                                currentQqDraft = new QqSessionDraft(isSel);
                                string itemNm = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                                if (TryParseUnreadNumber(itemNm, out int itemCnt))
                                    currentQqDraft.UnreadCount = Math.Max(currentQqDraft.UnreadCount, itemCnt);
                                continue;
                            }

                            if (currentQqDraft != null)
                            {
                                if (cls.Contains("no-disturb-icon", StringComparison.OrdinalIgnoreCase) ||
                                    cls.Contains("q-badge__grey", StringComparison.OrdinalIgnoreCase))
                                {
                                    currentQqDraft.IsMuted = true;
                                    continue;
                                }

                                if (cls.Contains("q-badge", StringComparison.OrdinalIgnoreCase))
                                {
                                    currentQqDraft.ExpectingBadgeText = true;
                                    currentQqDraft.UnreadCount = Math.Max(currentQqDraft.UnreadCount, 1);
                                    string bNm = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                                    if (TryParseBadgeInt(bNm, out int bCnt))
                                        currentQqDraft.UnreadCount = Math.Max(currentQqDraft.UnreadCount, bCnt);
                                    continue;
                                }

                                if (ctrlType == UiaGroupControlTypeId)
                                {
                                    string gNm = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                                    if (gNm.Equals("免打扰", StringComparison.Ordinal))
                                    {
                                        currentQqDraft.IsMuted = true;
                                    }
                                    continue;
                                }

                                if (ctrlType == UiaTextControlTypeId)
                                {
                                    string txt = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                                    if (string.IsNullOrWhiteSpace(txt))
                                        continue;

                                    if (currentQqDraft.ExpectingBadgeText)
                                    {
                                        currentQqDraft.ExpectingBadgeText = false;
                                        if (TryParseBadgeInt(txt, out int bCnt))
                                        {
                                            currentQqDraft.UnreadCount = Math.Max(currentQqDraft.UnreadCount, bCnt);
                                            continue;
                                        }
                                    }

                                    if (string.IsNullOrEmpty(currentQqDraft.SenderName))
                                    {
                                        currentQqDraft.SenderName = txt;
                                        if (currentQqDraft.IsSelected && string.IsNullOrWhiteSpace(currentChatName))
                                            currentChatName = txt;
                                        continue;
                                    }

                                    if (s_pureTimeRegex.IsMatch(txt))
                                        continue;

                                    if (TryParseUnreadNumber(txt, out int uCnt))
                                    {
                                        currentQqDraft.UnreadCount = Math.Max(currentQqDraft.UnreadCount, uCnt);
                                        continue;
                                    }

                                    currentQqDraft.AddPreviewPart(txt);
                                    continue;
                                }
                            }
                        }
                    }

                    if (target.AppKey == "wechat")
                    {
                        if (ctrlType == UiaTextControlTypeId &&
                            autoId.EndsWith("current_chat_name_label", StringComparison.OrdinalIgnoreCase))
                        {
                            string cur = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                            if (!string.IsNullOrWhiteSpace(cur))
                                currentChatName = cur;
                            continue;
                        }

                        if (cls.Equals("mmui::UnreadBarView", StringComparison.OrdinalIgnoreCase))
                        {
                            string barTxt = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                            if (TryParseUnreadNumber(barTxt, out int cnt))
                                activeUnreadBarCount = Math.Max(activeUnreadBarCount, cnt);
                            else if (!string.IsNullOrWhiteSpace(barTxt))
                                activeUnreadBarCount = Math.Max(activeUnreadBarCount, 1);
                            continue;
                        }

                        if (ctrlType == UiaListControlTypeId &&
                            (autoId.Equals("session_list", StringComparison.OrdinalIgnoreCase) ||
                             cls.Equals("mmui::XTableView", StringComparison.OrdinalIgnoreCase)))
                        {
                            insideWeChatSessionList = true;
                            continue;
                        }

                        if (ctrlType == UiaListItemControlTypeId &&
                            (cls.Equals("mmui::ChatSessionCell", StringComparison.OrdinalIgnoreCase) ||
                             autoId.StartsWith("session_item_", StringComparison.OrdinalIgnoreCase)))
                        {
                            string rawName = ReadBstrProperty(pEl, elVtbl, 23);
                            var parsed = ParseWeChat4SessionCell(autoId, rawName);
                            if (parsed != null)
                                wechat4Items.Add(parsed);
                            continue;
                        }

                        if (insideWeChatSessionList && ctrlType != UiaListItemControlTypeId &&
                            cls.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
                        {
                            insideWeChatSessionList = false;
                        }
                    }

                    // 通用解析（兼容微信 3.x 与经典 ListItem）
                    if (ctrlType == UiaListItemControlTypeId)
                    {
                        string rawName = ReadBstrProperty(pEl, elVtbl, 23);
                        if (!string.IsNullOrWhiteSpace(rawName))
                        {
                            var parsed = ParseGenericSessionItem(rawName, target.AppKey, pEl, elVtbl, pTrueCond);
                            if (parsed != null)
                                genericListItems.Add(parsed);
                        }
                    }
                }
                finally
                {
                    ReleaseCom(pEl);
                }
            }

            FlushCurrentQqDraft();

            if (wechat4Items.Count > 0)
                return wechat4Items;
            if (qqNtItems.Count > 0)
                return qqNtItems;
            if (genericListItems.Count > 0)
                return genericListItems;

            return [];
        }
        finally
        {
            ReleaseCom(pAll);
            ReleaseCom(pRoot);
        }
    }

    private static ParsedSessionItem? ParseWeChat4SessionCell(string autoId, string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName) && string.IsNullOrWhiteSpace(autoId))
            return null;

        var lines = rawName
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        string sender = autoId.StartsWith("session_item_", StringComparison.OrdinalIgnoreCase)
            ? autoId["session_item_".Length..].Trim()
            : (lines.Count > 0 ? lines[0] : "");

        if (string.IsNullOrWhiteSpace(sender))
            return null;

        bool isMuted = false;
        int unreadCount = 0;
        var contentLines = new List<string>();

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (i == 0 && string.Equals(line, sender, StringComparison.Ordinal))
                continue;

            if (line.Equals("已置顶", StringComparison.Ordinal))
                continue;

            if (line.Equals("消息免打扰", StringComparison.Ordinal) || line.Equals("免打扰", StringComparison.Ordinal))
            {
                isMuted = true;
                continue;
            }

            if (TryParseUnreadNumber(line, out int cnt))
            {
                unreadCount = Math.Max(unreadCount, cnt);
                continue;
            }

            if (s_pureTimeRegex.IsMatch(line))
                continue;

            contentLines.Add(line);
        }

        string preview = string.Join(" ", contentLines).Trim();
        if (preview.StartsWith("[草稿]", StringComparison.Ordinal))
            return null;

        return new ParsedSessionItem(
            ConversationKey: sender,
            SenderName: sender,
            MessagePreview: preview,
            UnreadCount: unreadCount,
            IsMuted: isMuted);
    }

    private static ParsedSessionItem? ParseGenericSessionItem(
        string rawName,
        string appKey,
        IntPtr pItem,
        IntPtr itemVtbl,
        IntPtr pTrueCond)
    {
        var tokens = new List<string>();
        tokens.AddRange(rawName
            .Replace("\r\n", "\n")
            .Split(['\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.IsNullOrWhiteSpace(t)));

        // 若单条 Name 字段过少，补充读取直接子 Text 控件
        if (tokens.Count <= 1)
        {
            IntPtr pKids = IntPtr.Zero;
            try
            {
                var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                    Marshal.ReadIntPtr(itemVtbl, 6 * IntPtr.Size));
                if (findAll(pItem, TreeScopeDescendants, pTrueCond, out pKids) == 0 && pKids != IntPtr.Zero)
                {
                    IntPtr arrVtbl = Marshal.ReadIntPtr(pKids);
                    var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                        Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
                    var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                        Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));

                    if (getLen(pKids, out int len) == 0 && len > 0)
                    {
                        int cap = Math.Min(len, 16);
                        for (int i = 0; i < cap; i++)
                        {
                            IntPtr pKid = IntPtr.Zero;
                            try
                            {
                                if (getEl(pKids, i, out pKid) != 0 || pKid == IntPtr.Zero) continue;
                                string txt = ReadBstrProperty(pKid, Marshal.ReadIntPtr(pKid), 23).Trim();
                                if (!string.IsNullOrWhiteSpace(txt) && !tokens.Contains(txt))
                                    tokens.Add(txt);
                            }
                            finally
                            {
                                ReleaseCom(pKid);
                            }
                        }
                    }
                }
            }
            finally
            {
                ReleaseCom(pKids);
            }
        }

        if (tokens.Count < 2)
            return null;

        string sender = tokens[0];
        if (sender.Length > 80 || s_pureTimeRegex.IsMatch(sender))
            return null;

        bool isMuted = false;
        int unread = 0;
        var previewParts = new List<string>();

        for (int i = 1; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t.Equals("已置顶", StringComparison.Ordinal) || t.Equals("置顶", StringComparison.Ordinal))
                continue;
            if (t.Contains("免打扰", StringComparison.Ordinal) || t.Contains("屏蔽", StringComparison.Ordinal))
            {
                isMuted = true;
                continue;
            }
            if (TryParseUnreadNumber(t, out int cnt))
            {
                unread = Math.Max(unread, cnt);
                continue;
            }
            if (int.TryParse(t, out int badgeNum) && badgeNum > 0 && badgeNum <= 999 && i >= tokens.Count - 2)
            {
                unread = Math.Max(unread, badgeNum);
                continue;
            }
            if (s_pureTimeRegex.IsMatch(t))
                continue;
            if (t.StartsWith("[草稿]", StringComparison.Ordinal))
                return null;

            previewParts.Add(t);
        }

        string preview = string.Join(" ", previewParts).Trim();
        return new ParsedSessionItem(
            ConversationKey: $"{appKey}:{sender}",
            SenderName: sender,
            MessagePreview: preview,
            UnreadCount: unread,
            IsMuted: isMuted);
    }

    private static bool TryParseUnreadNumber(string text, out int count)
    {
        count = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var m = s_unreadCountRegex.Match(text.Trim());
        if (m.Success && int.TryParse(m.Groups["cnt"].Value, out int parsed))
        {
            count = Math.Max(1, parsed);
            return true;
        }

        if (text.Contains("条未读", StringComparison.Ordinal) || text.Contains("条新消息", StringComparison.Ordinal))
        {
            var digits = Regex.Match(text, @"\d+");
            if (digits.Success && int.TryParse(digits.Value, out int d))
            {
                count = Math.Max(1, d);
                return true;
            }
            count = 1;
            return true;
        }

        return false;
    }

    private static string ReadBstrProperty(IntPtr pElement, IntPtr vtbl, int slot)
    {
        IntPtr bstr = IntPtr.Zero;
        try
        {
            var getter = Marshal.GetDelegateForFunctionPointer<UiaGetBstrDelegate>(
                Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
            if (getter(pElement, out bstr) == 0 && bstr != IntPtr.Zero)
            {
                return Marshal.PtrToStringBSTR(bstr) ?? string.Empty;
            }
        }
        catch { }
        finally
        {
            if (bstr != IntPtr.Zero)
            {
                Marshal.FreeBSTR(bstr);
            }
        }
        return string.Empty;
    }

    private static void ReleaseCom(IntPtr pUnk)
    {
        if (pUnk == IntPtr.Zero) return;
        try
        {
            IntPtr vtbl = Marshal.ReadIntPtr(pUnk);
            var release = Marshal.GetDelegateForFunctionPointer<ComReleaseDelegate>(
                Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size));
            release(pUnk);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wakeSignal.Set();
        try
        {
            _workerThread?.Join(600);
        }
        catch { }
        _workerThread = null;
        _wakeSignal.Dispose();
    }

    // ───────────────────────── 原生 COM VTable 委托与 Win32 ─────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComReleaseDelegate(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaElementFromHandleDelegate(IntPtr pThis, IntPtr hwnd, out IntPtr element);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaCreateTrueConditionDelegate(IntPtr pThis, out IntPtr newCondition);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaFindAllDelegate(IntPtr pThis, int scope, IntPtr condition, out IntPtr found);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaArrayLengthDelegate(IntPtr pThis, out int length);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaArrayGetElementDelegate(IntPtr pThis, int index, out IntPtr element);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaGetIntDelegate(IntPtr pThis, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaGetBstrDelegate(IntPtr pThis, out IntPtr bstr);

    private static class Win32
    {
        [DllImport("ole32.dll")]
        public static extern int CoInitializeEx(IntPtr pvReserved, int dwCoInit);

        [DllImport("ole32.dll")]
        public static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        public static extern int CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            ref Guid riid,
            out IntPtr ppv);
    }
}
