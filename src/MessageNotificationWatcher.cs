using System.Collections.Concurrent;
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
/// - 双源彻底隔离：微信与 QQ 拥有独立的 AppWatcherContext、独立后台线程、独立 COM 实例与异常退避边界；
/// - 三层漏斗过滤：总未读数门控（1200ms 单节点）→ 前 8 条局部定向扫描 + 免打扰识别 + @我放行 → MutedSenders 黑名单兜底。
/// </summary>
internal sealed class MessageNotificationWatcher : IDisposable
{
    private const int NormalPollIntervalMs = 1200;
    private const int BackoffTier1Ms = 4000;
    private const int BackoffTier2Ms = 12000;
    private const long FallbackTargetScanCooldownMs = 8000;
    private const int MaxSessionScanCount = 8;

    private const int CoInitMultiThreaded = 0x0;
    private const int CoENotInitialized = unchecked((int)0x800401F0);
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private const int TreeScopeChildren = 2;
    private const int TreeScopeDescendants = 4;
    private const int UiaButtonControlTypeId = 50000;
    private const int UiaListControlTypeId = 50008;
    private const int UiaListItemControlTypeId = 50007;
    private const int UiaTextControlTypeId = 50020;
    private const int UiaGroupControlTypeId = 50026;
    private const int UiaPaneControlTypeId = 50033;

    private static readonly Regex s_unreadCountRegex = new(
        @"^(?:\[)?(?<cnt>\d+)\+?(?:条未读|条新消息|条消息|条|未读)(?:\])?$",
        RegexOptions.Compiled);

    private static readonly Regex s_navUnreadRegex = new(
        @"(?<cnt>\d+)\+?\s*(?:条未读|条新消息|条消息|未读)?",
        RegexOptions.Compiled);

    private static readonly Regex s_pureTimeRegex = new(
        @"^(?:刚刚|\d+\s*分钟前|昨天(?:\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?)?|前天(?:\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?)?|(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?|星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}/\d{1,2}|\d{2,4}/\d{1,2}/\d{1,2}|\d{4}-\d{1,2}-\d{1,2}|\d{4}年\d{1,2}月\d{1,2}日|\d{1,2}月\d{1,2}日)$",
        RegexOptions.Compiled);

    private static readonly Regex s_trailingTimeRegex = new(
        @"(?:\s+(?:刚刚|\d+\s*分钟前|(?:昨天|前天)?\s*(?:上午|下午|凌晨|中午|晚上)?\s*\d{1,2}:\d{2}(?::\d{2})?|星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}/\d{1,2}|\d{2,4}/\d{1,2}/\d{1,2}|\d{4}-\d{1,2}-\d{1,2}))+$",
        RegexOptions.Compiled);

    private static readonly string[] s_atMentionMarkers =
    [
        "[有人@我]",
        "[有人@你]",
        "[全体成员]",
        "[@所有人]"
    ];

    private readonly Func<IReadOnlyList<NotificationTargetWindow>> _getManagedTargets;
    private readonly object _settingsLock = new();
    private readonly AppWatcherContext _wechatContext;
    private readonly AppWatcherContext _qqContext;
    private readonly ConcurrentDictionary<string, (bool Healthy, string StatusText)> _diagnostics = new(StringComparer.OrdinalIgnoreCase);

    // 扩展办公与国际 IM 轻量巡检通道（企业微信 / 钉钉 / 飞书 / TIM / Telegram / Discord）及全平台 Windows Toast 通知库通道
    private readonly ManualResetEventSlim _extWakeSignal = new(false);
    private readonly object _extThreadLock = new();
    private Thread? _extWorkerThread;
    private readonly Dictionary<string, (int LastCount, string LastTitle, long LastEmitTick)> _extTitleTrackers = new(StringComparer.OrdinalIgnoreCase);

    private readonly WindowsToastNotificationSource _toastSource = new();
    private readonly WeChatVisualNotificationFallback _wechatVisualFallback = new();
    private readonly object _emitDedupLock = new();
    private readonly Dictionary<string, long> _recentEmitDedup = new(StringComparer.Ordinal);
    private const long CrossChannelDedupMs = 4000;

    private NotificationHubSettings _settings = new();
    private volatile bool _disposed;

    public event Action<IncomingMessageNotification>? MessageReceived;

    private static readonly (string AppKey, string Label, string[] ProcessNames)[] s_extendedApps =
    [
        ("wecom", "企业微信", ["WXWork"]),
        ("dingtalk", "钉钉", ["DingTalk"]),
        ("feishu", "飞书 / Lark", ["Feishu", "Lark"]),
        ("tim", "TIM", ["TIM"]),
        ("telegram", "Telegram", ["Telegram"]),
        ("discord", "Discord", ["Discord"])
    ];

    public static string ResolveAppKeyForProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return "";
        string pn = BindTargetRule.CleanProcessName(processName);
        if (pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) || pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase))
            return "wechat";
        if (pn.Equals("QQ", StringComparison.OrdinalIgnoreCase))
            return "qq";
        foreach (var ext in s_extendedApps)
        {
            foreach (string candidate in ext.ProcessNames)
            {
                if (pn.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    return ext.AppKey;
            }
        }
        return "";
    }

    public IReadOnlyList<(string AppKey, string AppLabel, bool Enabled, bool Healthy, string StatusText)> GetDiagnosticsSnapshot()
    {
        var cfg = GetSettingsSnapshot();
        var list = new List<(string, string, bool, bool, string)>(8);

        void AddDiag(string key, string label, bool enabled)
        {
            if (!cfg.Enabled || !enabled)
            {
                list.Add((key, label, false, true, LocalizationService.Tr("未开启监听", "Disabled")));
                return;
            }
            if (_diagnostics.TryGetValue(key, out var diag))
            {
                list.Add((key, label, true, diag.Healthy, diag.StatusText));
            }
            else
            {
                list.Add((key, label, true, true, LocalizationService.Tr("初始化检测中...", "Initializing...")));
            }
        }

        AddDiag("wechat", LocalizationService.Tr("微信", "WeChat"), cfg.EnableWeChat);
        AddDiag("qq", "QQ", cfg.EnableQQ);
        AddDiag("wecom", LocalizationService.Tr("企业微信", "WeCom"), cfg.EnableWeCom);
        AddDiag("dingtalk", LocalizationService.Tr("钉钉", "DingTalk"), cfg.EnableDingTalk);
        AddDiag("feishu", LocalizationService.Tr("飞书 / Lark", "Feishu / Lark"), cfg.EnableFeishu);
        AddDiag("tim", "TIM", cfg.EnableTIM);
        AddDiag("telegram", "Telegram", cfg.EnableTelegram);
        AddDiag("discord", "Discord", cfg.EnableDiscord);
        return list;
    }

    private sealed record ChatSessionSnapshot(
        string ConversationName,
        string Preview,
        int UnreadCount,
        bool IsMuted);

    private sealed record NotifiedSnapshot(
        string LastPreview,
        int LastUnreadCount);

    private sealed record ParsedSessionItem(
        string SenderName,
        string MessagePreview,
        int UnreadCount,
        bool IsMuted);

    /// <summary>
    /// 单个应用监听源的完全隔离运行时上下文。
    /// </summary>
    private sealed class AppWatcherContext(string appKey, string threadName)
    {
        public string AppKey { get; } = appKey;
        public string ThreadName { get; } = threadName;
        public ManualResetEventSlim WakeSignal { get; } = new(false);
        public Thread? WorkerThread { get; set; }

        // 独立 COM 缓存（仅在本上下文所属工作线程内读写）
        public IntPtr CachedHwnd { get; set; }
        public IntPtr CachedNavTabElement { get; set; }
        public IntPtr CachedNavBadgeElement { get; set; }
        public IntPtr CachedSessionListElement { get; set; }

        // 独立门控与去重状态机
        public int LastTotalUnread { get; set; } = -1;
        public bool TotalUnreadGateConfirmed { get; set; }
        public bool BaselineInitialized { get; set; }
        public bool WasForeground { get; set; }
        public long LastForegroundTick { get; set; }
        public long LastFallbackScanTick { get; set; }
        public NotificationTargetWindow? CachedFallbackTarget { get; set; }
        public int ConsecutiveFailureCount { get; set; }
        public int ResetVersionField;
        public object ThreadStartLock { get; } = new();

        public Dictionary<string, ChatSessionSnapshot> BaselineSnapshots { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, NotifiedSnapshot> LastNotifiedSnapshots { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> ZeroUnreadStreak { get; } = new(StringComparer.Ordinal);
        public HashSet<string> InferredMutedSenders { get; } = new(StringComparer.Ordinal);

        public void ReleaseCachedElements()
        {
            if (CachedNavTabElement != IntPtr.Zero)
            {
                ReleaseCom(CachedNavTabElement);
                CachedNavTabElement = IntPtr.Zero;
            }
            if (CachedNavBadgeElement != IntPtr.Zero)
            {
                ReleaseCom(CachedNavBadgeElement);
                CachedNavBadgeElement = IntPtr.Zero;
            }
            if (CachedSessionListElement != IntPtr.Zero)
            {
                ReleaseCom(CachedSessionListElement);
                CachedSessionListElement = IntPtr.Zero;
            }
        }

        public void ResetAllStateOnWorkerThread()
        {
            ReleaseCachedElements();
            CachedHwnd = IntPtr.Zero;
            LastTotalUnread = -1;
            TotalUnreadGateConfirmed = false;
            BaselineInitialized = false;
            WasForeground = false;
            LastForegroundTick = 0;
            LastFallbackScanTick = 0;
            CachedFallbackTarget = null;
            ConsecutiveFailureCount = 0;
            BaselineSnapshots.Clear();
            LastNotifiedSnapshots.Clear();
            ZeroUnreadStreak.Clear();
            InferredMutedSenders.Clear();
        }
    }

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
                SenderName: SenderName,
                MessagePreview: preview,
                UnreadCount: UnreadCount,
                IsMuted: IsMuted);
        }
    }

    public MessageNotificationWatcher(Func<IReadOnlyList<NotificationTargetWindow>> getManagedTargets)
    {
        _getManagedTargets = getManagedTargets ?? throw new ArgumentNullException(nameof(getManagedTargets));
        _wechatContext = new AppWatcherContext("wechat", "EdgeStudio.NotifyWatcher.WeChat");
        _qqContext = new AppWatcherContext("qq", "EdgeStudio.NotifyWatcher.QQ");
    }

    public void Start(NotificationHubSettings initialSettings)
    {
        UpdateSettings(initialSettings);
    }

    private void EnsureWorkerStarted(AppWatcherContext ctx)
    {
        if (_disposed) return;
        lock (ctx.ThreadStartLock)
        {
            if (_disposed || ctx.WorkerThread != null) return;

            ctx.WorkerThread = new Thread(() => AppWorkerLoop(ctx))
            {
                IsBackground = true,
                Name = ctx.ThreadName
            };
            ctx.WorkerThread.Start();
        }
    }

    public void UpdateSettings(NotificationHubSettings settings)
    {
        if (_disposed) return;

        bool enableWeChat;
        bool enableQq;
        lock (_settingsLock)
        {
            if (_disposed) return;

            bool wasEnabled = _settings.Enabled;
            bool wasWeChat = _settings.EnableWeChat;
            bool wasQq = _settings.EnableQQ;

            _settings = settings.Clone();
            _settings.Normalize();

            if ((!wasEnabled && _settings.Enabled) || (!wasWeChat && _settings.EnableWeChat))
            {
                Interlocked.Increment(ref _wechatContext.ResetVersionField);
            }
            if ((!wasEnabled && _settings.Enabled) || (!wasQq && _settings.EnableQQ))
            {
                Interlocked.Increment(ref _qqContext.ResetVersionField);
            }

            enableWeChat = _settings.Enabled && _settings.EnableWeChat;
            enableQq = _settings.Enabled && _settings.EnableQQ;
        }

        // 惰性按需启动：仅在对应监听源真正启用时才创建后台线程与 COM UIA 实例
        if (enableWeChat)
            EnsureWorkerStarted(_wechatContext);
        if (enableQq)
            EnsureWorkerStarted(_qqContext);

        bool enableAnySource = _settings.Enabled &&
                               (_settings.EnableWeChat || _settings.EnableQQ ||
                                _settings.EnableWeCom || _settings.EnableDingTalk || _settings.EnableFeishu ||
                                _settings.EnableTIM || _settings.EnableTelegram || _settings.EnableDiscord);
        if (enableAnySource)
            EnsureExtendedWorkerStarted();

        if (!_disposed)
        {
            try { _wechatContext.WakeSignal.Set(); } catch (ObjectDisposedException) { }
            try { _qqContext.WakeSignal.Set(); } catch (ObjectDisposedException) { }
            try { _extWakeSignal.Set(); } catch (ObjectDisposedException) { }
        }
    }

    private void EnsureExtendedWorkerStarted()
    {
        if (_disposed) return;
        lock (_extThreadLock)
        {
            if (_disposed || _extWorkerThread != null) return;
            _extWorkerThread = new Thread(ExtendedAppsWorkerLoop)
            {
                IsBackground = true,
                Name = "EdgeStudio.NotifyWatcher.ExtIM"
            };
            _extWorkerThread.Start();
        }
    }

    private NotificationHubSettings GetSettingsSnapshot()
    {
        lock (_settingsLock)
        {
            return _settings.Clone();
        }
    }

    private bool IsAppEnabled(NotificationHubSettings cfg, string appKey) =>
        cfg.Enabled && (appKey == "wechat" ? cfg.EnableWeChat : cfg.EnableQQ);

    private void AppWorkerLoop(AppWatcherContext ctx)
    {
        bool comInitializedHere = false;
        IntPtr pUia = IntPtr.Zero;
        IntPtr pTrueCond = IntPtr.Zero;
        int observedResetVersion = -1;

        try
        {
            int initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
            if (initHr == 0 || initHr == 1)
                comInitializedHere = true;

            EnsureUiaReady(ref pUia, ref pTrueCond);

            while (!_disposed)
            {
                var cfg = GetSettingsSnapshot();
                if (!IsAppEnabled(cfg, ctx.AppKey))
                {
                    if (ctx.CachedHwnd != IntPtr.Zero || ctx.BaselineInitialized)
                    {
                        ctx.ResetAllStateOnWorkerThread();
                    }
                    // 关闭态彻底无限休眠（0 唤醒、0% CPU），仅由 UpdateSettings/Dispose 信号唤醒
                    if (!WaitForSignalSafely(ctx.WakeSignal, Timeout.Infinite))
                        break;
                    continue;
                }

                int currentResetVer = Volatile.Read(ref ctx.ResetVersionField);
                if (observedResetVersion != currentResetVer)
                {
                    observedResetVersion = currentResetVer;
                    ctx.ResetAllStateOnWorkerThread();
                }

                if (pUia == IntPtr.Zero || pTrueCond == IntPtr.Zero)
                {
                    EnsureUiaReady(ref pUia, ref pTrueCond);
                }

                int waitMs = NormalPollIntervalMs;
                if (pUia != IntPtr.Zero && pTrueCond != IntPtr.Zero)
                {
                    try
                    {
                        if (PollContextOnce(ctx, pUia, pTrueCond, cfg))
                        {
                            ctx.ConsecutiveFailureCount = 0;
                        }
                        else
                        {
                            ctx.ConsecutiveFailureCount++;
                            waitMs = ctx.ConsecutiveFailureCount >= 6
                                ? BackoffTier2Ms
                                : (ctx.ConsecutiveFailureCount >= 3 ? BackoffTier1Ms : NormalPollIntervalMs);
                        }
                    }
                    catch
                    {
                        ctx.ConsecutiveFailureCount++;
                        ctx.ReleaseCachedElements();
                        waitMs = ctx.ConsecutiveFailureCount >= 6
                            ? BackoffTier2Ms
                            : (ctx.ConsecutiveFailureCount >= 3 ? BackoffTier1Ms : NormalPollIntervalMs);
                    }
                }
                else
                {
                    waitMs = BackoffTier1Ms;
                }

                if (!WaitForSignalSafely(ctx.WakeSignal, waitMs))
                    break;
            }
        }
        finally
        {
            ctx.ReleaseCachedElements();
            ReleaseCom(pTrueCond);
            ReleaseCom(pUia);
            if (comInitializedHere)
            {
                try { Win32.CoUninitialize(); } catch { }
            }
        }
    }

    private bool WaitForSignalSafely(ManualResetEventSlim signal, int timeoutMs)
    {
        if (_disposed) return false;
        try
        {
            if (timeoutMs == Timeout.Infinite)
            {
                signal.Wait();
            }
            else
            {
                signal.Wait(timeoutMs);
            }
            if (_disposed) return false;
            signal.Reset();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private bool PollContextOnce(
        AppWatcherContext ctx,
        IntPtr pUia,
        IntPtr pTrueCond,
        NotificationHubSettings cfg)
    {
        var target = ResolveSingleTarget(ctx);
        if (target == null)
        {
            _diagnostics[ctx.AppKey] = (true, LocalizationService.Tr("软件未运行", "App not running"));
            if (ctx.CachedHwnd != IntPtr.Zero)
            {
                ctx.ResetAllStateOnWorkerThread();
            }
            return true;
        }

        // 前台激活态仅暂停当前应用自身
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgPid = 0;
        if (fgHwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);
        }
        if (target.Value.Hwnd == fgHwnd || (fgPid != 0 && fgPid == target.Value.Pid))
        {
            _diagnostics[ctx.AppKey] = (true, LocalizationService.Tr("监听就绪（当前正在前台使用）", "Ready (Active in foreground)"));
            ctx.WasForeground = true;
            ctx.LastForegroundTick = Environment.TickCount64;
            if (ctx.AppKey == "wechat")
            {
                _wechatVisualFallback.ResetBaseline();
            }
            return true;
        }

        if (ctx.LastForegroundTick > 0 && Environment.TickCount64 - ctx.LastForegroundTick < 700)
        {
            return true;
        }

        if (NativeMethods.IsHungAppWindow(target.Value.Hwnd))
        {
            return false;
        }

        bool returnedFromForeground = ctx.WasForeground;
        if (returnedFromForeground)
        {
            ctx.WasForeground = false;
            ctx.InferredMutedSenders.Clear();
        }

        if (ctx.CachedHwnd != target.Value.Hwnd)
        {
            ctx.ResetAllStateOnWorkerThread();
            ctx.CachedHwnd = target.Value.Hwnd;
            if (ctx.AppKey == "wechat")
            {
                _wechatVisualFallback.ResetBaseline();
            }
        }

        if (ctx.CachedSessionListElement == IntPtr.Zero)
        {
            LocateAndCacheAppElements(ctx, pUia, pTrueCond, target.Value);
        }

        if (ctx.CachedSessionListElement == IntPtr.Zero)
        {
            if (ctx.AppKey == "wechat")
            {
                _wechatVisualFallback.Poll(
                    target.Value,
                    cfg,
                    returnedFromForeground,
                    out bool visualHealthy,
                    out string visualStatus,
                    out var visualItems);
                _diagnostics[ctx.AppKey] = (visualHealthy, visualStatus);

                foreach (var vItem in visualItems)
                {
                    if (cfg.IsSenderMuted("wechat", vItem.SenderName))
                        continue;

                    EmitNotificationDeduplicated(new IncomingMessageNotification
                    {
                        AppKey = "wechat",
                        ProcessName = target.Value.ProcessName,
                        ExePath = target.Value.ExePath,
                        ProcessId = target.Value.Pid,
                        SourceHwnd = target.Value.Hwnd,
                        SenderName = vItem.SenderName,
                        MessagePreview = vItem.MessagePreview,
                        UnreadCount = Math.Max(1, vItem.UnreadCount),
                        ReceivedAt = DateTime.Now
                    });
                }
                return visualHealthy;
            }

            _diagnostics[ctx.AppKey] = (false, LocalizationService.Tr(
                "未定位到会话列表（请确认客户端已登录并停留在聊天页）",
                "Chat session list not detected (ensure logged in on Chat tab)"));
            return false;
        }
        _diagnostics[ctx.AppKey] = (true, LocalizationService.Tr("监听正常（已连接聊天会话树）", "Healthy (Session tree connected)"));

        // 第一层：总未读数门控（常态 1200ms 仅读 1 个导航节点）
        int totalUnread = ReadTotalUnreadCount(ctx);
        bool gatePassed = true;
        bool syncReadOnly = false;

        if (ctx.AppKey == "qq")
        {
            if (totalUnread >= 0 && ctx.BaselineInitialized && !returnedFromForeground)
            {
                if (totalUnread <= ctx.LastTotalUnread)
                {
                    if (totalUnread == 0 && ctx.LastTotalUnread > 0)
                    {
                        // 从有未读变为 0 时做一次已读同步清理，绝不弹窗
                        syncReadOnly = true;
                    }
                    else
                    {
                        gatePassed = false;
                    }
                }
                ctx.LastTotalUnread = totalUnread;
            }
            else if (totalUnread >= 0)
            {
                ctx.LastTotalUnread = totalUnread;
            }
        }
        else if (ctx.AppKey == "wechat")
        {
            if (totalUnread > 0)
            {
                ctx.TotalUnreadGateConfirmed = true;
            }
            if (ctx.TotalUnreadGateConfirmed && totalUnread >= 0 && ctx.BaselineInitialized && !returnedFromForeground)
            {
                if (totalUnread <= ctx.LastTotalUnread)
                {
                    if (totalUnread == 0 && ctx.LastTotalUnread > 0)
                        syncReadOnly = true;
                    else
                        gatePassed = false;
                }
                ctx.LastTotalUnread = totalUnread;
            }
            else if (totalUnread >= 0)
            {
                ctx.LastTotalUnread = totalUnread;
            }
        }

        if (!gatePassed)
            return true;

        // 第二层：仅扫描会话列表前 8 条直接子项
        var items = ReadTopSessionItems(ctx, pTrueCond, out bool listCallFailed);
        if (listCallFailed)
        {
            ctx.ReleaseCachedElements();
            throw new InvalidOperationException("Session list UIA element invalidated.");
        }

        bool baselineReady = ctx.BaselineInitialized && !returnedFromForeground;

        // 同轮按 SenderName 聚合去重（避免置顶与非置顶同名项相互覆盖）
        var aggregated = new Dictionary<string, ParsedSessionItem>(StringComparer.Ordinal);
        foreach (var rawItem in items)
        {
            if (!aggregated.TryGetValue(rawItem.SenderName, out var existing))
            {
                aggregated[rawItem.SenderName] = rawItem;
            }
            else if (rawItem.UnreadCount > 0 && existing.UnreadCount <= 0)
            {
                aggregated[rawItem.SenderName] = rawItem;
            }
        }

        foreach (var kv in aggregated)
        {
            var item = kv.Value;
            string normPreview = NormalizePreviewForDiff(item.MessagePreview);
            int effectiveUnread = item.UnreadCount;
            bool isMuted = item.IsMuted;

            // QQ 灰点免打扰自动学习：当总未读数为 0 或首次建基线时，仍带未读数字的会话必为免打扰群
            if (ctx.AppKey == "qq")
            {
                if (!isMuted && effectiveUnread > 0 && (!baselineReady || totalUnread == 0))
                {
                    ctx.InferredMutedSenders.Add(item.SenderName);
                }
                if (ctx.InferredMutedSenders.Contains(item.SenderName))
                {
                    isMuted = true;
                }
            }

            ctx.BaselineSnapshots.TryGetValue(item.SenderName, out var prevBaseline);
            ctx.BaselineSnapshots[item.SenderName] = new ChatSessionSnapshot(item.SenderName, normPreview, effectiveUnread, isMuted);

            if (!baselineReady)
            {
                // 首轮初始化或从前台切回后台首轮：同步写入基线，绝不补发历史未读
                if (effectiveUnread > 0 && (!isMuted || (cfg.AllowAtMentionInMutedGroup && HasAtMentionMarker(normPreview))))
                {
                    ctx.LastNotifiedSnapshots[item.SenderName] = new NotifiedSnapshot(normPreview, effectiveUnread);
                    ctx.ZeroUnreadStreak[item.SenderName] = 0;
                }
                else
                {
                    ctx.LastNotifiedSnapshots.Remove(item.SenderName);
                    ctx.ZeroUnreadStreak.Remove(item.SenderName);
                }
                continue;
            }

            if (effectiveUnread <= 0 || syncReadOnly)
            {
                int streak = ctx.ZeroUnreadStreak.TryGetValue(item.SenderName, out int s) ? s + 1 : 1;
                ctx.ZeroUnreadStreak[item.SenderName] = streak;
                if (streak >= 2 || syncReadOnly)
                {
                    ctx.LastNotifiedSnapshots.Remove(item.SenderName);
                }
                continue;
            }

            ctx.ZeroUnreadStreak[item.SenderName] = 0;

            // 免打扰过滤 + @我高优先级特例放行
            if (isMuted)
            {
                bool allowMention = cfg.AllowAtMentionInMutedGroup && HasAtMentionMarker(normPreview);
                if (!allowMention)
                    continue;
            }

            // 第三层：本地黑名单兜底
            if (cfg.IsSenderMuted(ctx.AppKey, item.SenderName))
                continue;

            bool shouldNotify = !ctx.LastNotifiedSnapshots.TryGetValue(item.SenderName, out var prevNotified) ||
                                !string.Equals(normPreview, prevNotified.LastPreview, StringComparison.Ordinal) ||
                                effectiveUnread > prevNotified.LastUnreadCount;

            if (!shouldNotify)
                continue;

            ctx.LastNotifiedSnapshots[item.SenderName] = new NotifiedSnapshot(normPreview, effectiveUnread);

            EmitNotificationDeduplicated(new IncomingMessageNotification
            {
                AppKey = target.Value.AppKey,
                ProcessName = target.Value.ProcessName,
                ExePath = target.Value.ExePath,
                ProcessId = target.Value.Pid,
                SourceHwnd = target.Value.Hwnd,
                SenderName = item.SenderName,
                MessagePreview = string.IsNullOrWhiteSpace(normPreview) ? "发来一条新消息" : normPreview,
                UnreadCount = effectiveUnread,
                ReceivedAt = DateTime.Now
            });
        }

        if (!ctx.BaselineInitialized)
        {
            ctx.BaselineInitialized = true;
        }
        return true;
    }

    private NotificationTargetWindow? ResolveSingleTarget(AppWatcherContext ctx)
    {
        string appKey = ctx.AppKey;
        try
        {
            var managed = _getManagedTargets();
            foreach (var t in managed)
            {
                if (t.AppKey == appKey && t.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(t.Hwnd))
                {
                    ctx.CachedFallbackTarget = t;
                    return t;
                }
            }
        }
        catch { }

        // 若上次缓存的目标窗口依然有效且属于原进程，直接复用，避免每 1.2s 全量 Process.GetProcesses()
        var cached = ctx.CachedFallbackTarget;
        if (cached != null && cached.Value.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(cached.Value.Hwnd))
        {
            NativeMethods.GetWindowThreadProcessId(cached.Value.Hwnd, out uint livePid);
            if (livePid == cached.Value.Pid)
            {
                return cached;
            }
        }

        // 未命中或目标已关闭时，限制回退全系统进程扫描频率（至少间隔 8s）
        long now = Environment.TickCount64;
        if (ctx.LastFallbackScanTick != 0 && (now - ctx.LastFallbackScanTick) < FallbackTargetScanCooldownMs)
        {
            return null;
        }
        ctx.LastFallbackScanTick = now;

        var pidMap = new Dictionary<uint, string>();
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    string pn = p.ProcessName;
                    if (appKey == "wechat" && (pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ||
                                               pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase)))
                    {
                        pidMap[(uint)p.Id] = pn;
                    }
                    else if (appKey == "qq" && pn.Equals("QQ", StringComparison.OrdinalIgnoreCase))
                    {
                        pidMap[(uint)p.Id] = pn;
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
            return null;

        NotificationTargetWindow? best = null;
        long bestScore = long.MinValue;

        NativeMethods.EnumWindows((h, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (!pidMap.TryGetValue(pid, out string? procName))
                return true;

            if (!NativeMethods.GetWindowRect(h, out var rect))
                return true;
            if (rect.Width < 360 || rect.Height < 280)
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

            string title = NativeMethods.GetWindowTitle(h);
            if (appKey == "qq" && title.Equals("资料卡", StringComparison.Ordinal))
                return true;

            long area = (long)rect.Width * rect.Height;
            bool isVisible = NativeMethods.IsWindowVisible(h);
            long titleBonus = (appKey == "qq" && title.Equals("QQ", StringComparison.Ordinal)) ||
                              (appKey == "wechat" && title.Equals("微信", StringComparison.Ordinal))
                ? 500_000_000L
                : 0L;
            long score = (isVisible ? 1_000_000_000L : 0L) + titleBonus + area;
            if (score > bestScore)
            {
                bestScore = score;
                string exe = NativeMethods.GetProcessFullPath(pid) ?? "";
                best = new NotificationTargetWindow(h, pid, procName, exe, appKey);
            }
            return true;
        }, IntPtr.Zero);

        ctx.CachedFallbackTarget = best;
        return best;
    }

    private static void LocateAndCacheAppElements(
        AppWatcherContext ctx,
        IntPtr pUia,
        IntPtr pTrueCond,
        NotificationTargetWindow target)
    {
        ctx.ReleaseCachedElements();

        IntPtr pRoot = IntPtr.Zero;
        IntPtr pAll = IntPtr.Zero;
        try
        {
            IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
            var elementFromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size));

            if (elementFromHandle(pUia, target.Hwnd, out pRoot) != 0 || pRoot == IntPtr.Zero)
                return;

            IntPtr rootVtbl = Marshal.ReadIntPtr(pRoot);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(rootVtbl, 6 * IntPtr.Size));

            if (findAll(pRoot, TreeScopeDescendants, pTrueCond, out pAll) != 0 || pAll == IntPtr.Zero)
                return;

            IntPtr arrVtbl = Marshal.ReadIntPtr(pAll);
            var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));

            if (getLen(pAll, out int totalLen) != 0 || totalLen <= 0)
                return;

            int cap = Math.Min(totalLen, 500);
            bool expectingWeChatBadge = false;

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

                    if (ctx.AppKey == "qq")
                    {
                        if (ctx.CachedNavTabElement == IntPtr.Zero &&
                            ctrlType == UiaButtonControlTypeId &&
                            cls.Contains("nav-item", StringComparison.OrdinalIgnoreCase))
                        {
                            string nm = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                            if (nm.StartsWith("消息", StringComparison.Ordinal))
                            {
                                AddRefCom(pEl);
                                ctx.CachedNavTabElement = pEl;
                            }
                        }

                        if (ctx.CachedSessionListElement == IntPtr.Zero &&
                            (cls.Contains("recent-contact-list", StringComparison.OrdinalIgnoreCase) ||
                             (ctrlType == UiaPaneControlTypeId &&
                              ReadBstrProperty(pEl, elVtbl, 23).Trim().Equals("会话列表", StringComparison.Ordinal))))
                        {
                            AddRefCom(pEl);
                            ctx.CachedSessionListElement = pEl;
                        }
                    }
                    else
                    {
                        if (ctx.CachedNavTabElement == IntPtr.Zero &&
                            ctrlType == UiaButtonControlTypeId &&
                            cls.Equals("mmui::XTabBarItem", StringComparison.OrdinalIgnoreCase))
                        {
                            string nm = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                            if (nm.StartsWith("微信", StringComparison.Ordinal) ||
                                nm.StartsWith("聊天", StringComparison.Ordinal))
                            {
                                AddRefCom(pEl);
                                ctx.CachedNavTabElement = pEl;
                                expectingWeChatBadge = true;
                            }
                        }
                        else if (expectingWeChatBadge &&
                                 ctx.CachedNavBadgeElement == IntPtr.Zero &&
                                 cls.Equals("mmui::XBadge", StringComparison.OrdinalIgnoreCase))
                        {
                            AddRefCom(pEl);
                            ctx.CachedNavBadgeElement = pEl;
                            expectingWeChatBadge = false;
                        }
                        else if (expectingWeChatBadge &&
                                 cls.Equals("mmui::XTabBarItem", StringComparison.OrdinalIgnoreCase))
                        {
                            expectingWeChatBadge = false;
                        }

                        if (ctx.CachedSessionListElement == IntPtr.Zero &&
                            ctrlType == UiaListControlTypeId &&
                            (autoId.Equals("session_list", StringComparison.OrdinalIgnoreCase) ||
                             cls.Equals("mmui::XTableView", StringComparison.OrdinalIgnoreCase)))
                        {
                            AddRefCom(pEl);
                            ctx.CachedSessionListElement = pEl;
                        }
                    }

                    if (ctx.CachedNavTabElement != IntPtr.Zero &&
                        ctx.CachedSessionListElement != IntPtr.Zero &&
                        (ctx.AppKey == "qq" || ctx.CachedNavBadgeElement != IntPtr.Zero))
                    {
                        break;
                    }
                }
                finally
                {
                    ReleaseCom(pEl);
                }
            }
        }
        finally
        {
            ReleaseCom(pAll);
            ReleaseCom(pRoot);
        }
    }

    private static int ReadTotalUnreadCount(AppWatcherContext ctx)
    {
        if (ctx.CachedNavTabElement == IntPtr.Zero)
            return -1;

        try
        {
            IntPtr tabVtbl = Marshal.ReadIntPtr(ctx.CachedNavTabElement);
            string tabName = ReadBstrProperty(ctx.CachedNavTabElement, tabVtbl, 23).Trim();
            if (string.IsNullOrEmpty(tabName))
                return -1;

            if (ctx.AppKey == "qq")
            {
                if (tabName.Equals("消息", StringComparison.Ordinal))
                    return 0;
                var m = s_navUnreadRegex.Match(tabName);
                if (m.Success && int.TryParse(m.Groups["cnt"].Value, out int cnt))
                    return Math.Max(0, cnt);
                return tabName.Contains("未读", StringComparison.Ordinal) ? 1 : -1;
            }
            else
            {
                var m = s_navUnreadRegex.Match(tabName);
                if (m.Success && int.TryParse(m.Groups["cnt"].Value, out int tabCnt))
                    return Math.Max(0, tabCnt);

                if (ctx.CachedNavBadgeElement != IntPtr.Zero)
                {
                    IntPtr badgeVtbl = Marshal.ReadIntPtr(ctx.CachedNavBadgeElement);
                    string badgeText = ReadBstrProperty(ctx.CachedNavBadgeElement, badgeVtbl, 23).Trim();
                    if (!string.IsNullOrEmpty(badgeText))
                    {
                        if (TryParseBadgeInt(badgeText, out int badgeCnt))
                            return badgeCnt;
                    }
                }

                // 微信 4.0 XBadge 无未读时 Name 为空，无法区分“0未读”还是“数字不暴露在Name中”
                return ctx.TotalUnreadGateConfirmed ? 0 : -1;
            }
        }
        catch
        {
            ctx.ReleaseCachedElements();
            return -1;
        }
    }

    private static List<ParsedSessionItem> ReadTopSessionItems(
        AppWatcherContext ctx,
        IntPtr pTrueCond,
        out bool listCallFailed)
    {
        listCallFailed = false;
        var results = new List<ParsedSessionItem>(MaxSessionScanCount);
        IntPtr pChildren = IntPtr.Zero;

        try
        {
            IntPtr listVtbl = Marshal.ReadIntPtr(ctx.CachedSessionListElement);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(listVtbl, 6 * IntPtr.Size));

            if (findAll(ctx.CachedSessionListElement, TreeScopeChildren, pTrueCond, out pChildren) != 0 ||
                pChildren == IntPtr.Zero)
            {
                listCallFailed = true;
                return results;
            }

            IntPtr arrVtbl = Marshal.ReadIntPtr(pChildren);
            var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));

            if (getLen(pChildren, out int totalLen) != 0)
            {
                listCallFailed = true;
                return results;
            }

            if (totalLen <= 0)
                return results;

            int cap = Math.Min(totalLen, MaxSessionScanCount);
            for (int i = 0; i < cap; i++)
            {
                IntPtr pItem = IntPtr.Zero;
                try
                {
                    if (getEl(pChildren, i, out pItem) != 0 || pItem == IntPtr.Zero)
                        continue;

                    IntPtr itemVtbl = Marshal.ReadIntPtr(pItem);
                    var getCtrlType = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(itemVtbl, 21 * IntPtr.Size));
                    if (getCtrlType(pItem, out int ctrlType) != 0)
                        continue;

                    string autoId = ReadBstrProperty(pItem, itemVtbl, 29);
                    string cls = ReadBstrProperty(pItem, itemVtbl, 30);

                    if (ctx.AppKey == "qq")
                    {
                        if (ctrlType == UiaGroupControlTypeId &&
                            cls.Contains("recent-contact-item", StringComparison.OrdinalIgnoreCase))
                        {
                            var parsed = ParseQqSessionItem(pItem, itemVtbl, cls, pTrueCond);
                            if (parsed != null)
                                results.Add(parsed);
                        }
                    }
                    else
                    {
                        if (ctrlType == UiaListItemControlTypeId)
                        {
                            string rawName = ReadBstrProperty(pItem, itemVtbl, 23);
                            string helpText = ReadBstrProperty(pItem, itemVtbl, 31);
                            if (cls.Equals("mmui::ChatSessionCell", StringComparison.OrdinalIgnoreCase) ||
                                autoId.StartsWith("session_item_", StringComparison.OrdinalIgnoreCase))
                            {
                                var parsed = ParseWeChat4SessionCell(autoId, rawName, helpText);
                                if (parsed != null)
                                    results.Add(parsed);
                            }
                            else if (!string.IsNullOrWhiteSpace(rawName))
                            {
                                var parsed = ParseGenericSessionItem(rawName, helpText, pItem, itemVtbl, pTrueCond);
                                if (parsed != null)
                                    results.Add(parsed);
                            }
                        }
                    }
                }
                finally
                {
                    ReleaseCom(pItem);
                }
            }
        }
        finally
        {
            ReleaseCom(pChildren);
        }

        return results;
    }

    private static ParsedSessionItem? ParseQqSessionItem(
        IntPtr pItem,
        IntPtr itemVtbl,
        string itemClass,
        IntPtr pTrueCond)
    {
        bool isSelected = itemClass.Contains("recent-contact-item--selected", StringComparison.OrdinalIgnoreCase);
        var draft = new QqSessionDraft(isSelected);

        string itemName = ReadBstrProperty(pItem, itemVtbl, 23).Trim();
        string itemHelp = ReadBstrProperty(pItem, itemVtbl, 31).Trim();
        if (itemName.Contains("免打扰", StringComparison.Ordinal) ||
            itemName.Contains("已静音", StringComparison.Ordinal) ||
            itemHelp.Contains("免打扰", StringComparison.Ordinal) ||
            itemHelp.Contains("已静音", StringComparison.Ordinal))
        {
            draft.IsMuted = true;
        }
        if (TryParseUnreadNumber(itemName, out int itemCnt))
            draft.UnreadCount = Math.Max(draft.UnreadCount, itemCnt);

        IntPtr pKids = IntPtr.Zero;
        try
        {
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(itemVtbl, 6 * IntPtr.Size));
            if (findAll(pItem, TreeScopeDescendants, pTrueCond, out pKids) != 0 || pKids == IntPtr.Zero)
                return draft.Build();

            IntPtr arrVtbl = Marshal.ReadIntPtr(pKids);
            var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));

            if (getLen(pKids, out int len) != 0 || len <= 0)
                return draft.Build();

            int cap = Math.Min(len, 24);
            for (int i = 0; i < cap; i++)
            {
                IntPtr pKid = IntPtr.Zero;
                try
                {
                    if (getEl(pKids, i, out pKid) != 0 || pKid == IntPtr.Zero)
                        continue;

                    IntPtr kidVtbl = Marshal.ReadIntPtr(pKid);
                    var getCtrlType = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(kidVtbl, 21 * IntPtr.Size));
                    if (getCtrlType(pKid, out int ctrlType) != 0)
                        continue;

                    string cls = ReadBstrProperty(pKid, kidVtbl, 30);
                    string txt = ReadBstrProperty(pKid, kidVtbl, 23).Trim();
                    string help = ReadBstrProperty(pKid, kidVtbl, 31).Trim();

                    if (cls.Contains("no-disturb-icon", StringComparison.OrdinalIgnoreCase) ||
                        cls.Contains("q-badge__grey", StringComparison.OrdinalIgnoreCase) ||
                        txt.Contains("免打扰", StringComparison.Ordinal) ||
                        txt.Contains("已静音", StringComparison.Ordinal) ||
                        help.Contains("免打扰", StringComparison.Ordinal) ||
                        help.Contains("已静音", StringComparison.Ordinal))
                    {
                        draft.IsMuted = true;
                        continue;
                    }

                    if (cls.Contains("q-badge", StringComparison.OrdinalIgnoreCase))
                    {
                        draft.ExpectingBadgeText = true;
                        draft.UnreadCount = Math.Max(draft.UnreadCount, 1);
                        if (TryParseBadgeInt(txt, out int bCnt))
                            draft.UnreadCount = Math.Max(draft.UnreadCount, bCnt);
                        continue;
                    }

                    if (ctrlType == UiaGroupControlTypeId)
                    {
                        if (TryParseUnreadNumber(txt, out int gCnt))
                        {
                            draft.ExpectingBadgeText = true;
                            draft.UnreadCount = Math.Max(draft.UnreadCount, gCnt);
                        }
                        continue;
                    }

                    if (ctrlType == UiaTextControlTypeId)
                    {
                        if (string.IsNullOrWhiteSpace(txt))
                            continue;

                        if (draft.ExpectingBadgeText)
                        {
                            draft.ExpectingBadgeText = false;
                            if (TryParseBadgeInt(txt, out int bCnt))
                            {
                                draft.UnreadCount = Math.Max(draft.UnreadCount, bCnt);
                                continue;
                            }
                        }

                        if (string.IsNullOrEmpty(draft.SenderName))
                        {
                            draft.SenderName = txt;
                            continue;
                        }

                        if (s_pureTimeRegex.IsMatch(txt))
                            continue;

                        if (TryParseUnreadNumber(txt, out int uCnt))
                        {
                            draft.UnreadCount = Math.Max(draft.UnreadCount, uCnt);
                            continue;
                        }

                        draft.AddPreviewPart(txt);
                    }
                }
                finally
                {
                    ReleaseCom(pKid);
                }
            }
        }
        finally
        {
            ReleaseCom(pKids);
        }

        return draft.Build();
    }

    private static ParsedSessionItem? ParseWeChat4SessionCell(string autoId, string rawName, string helpText)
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

        bool isMuted = helpText.Contains("免打扰", StringComparison.Ordinal) ||
                       helpText.Contains("已静音", StringComparison.Ordinal);
        int unreadCount = 0;
        var contentLines = new List<string>();

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (i == 0 && string.Equals(line, sender, StringComparison.Ordinal))
                continue;

            if (line.Equals("已置顶", StringComparison.Ordinal))
                continue;

            if (line.Equals("消息免打扰", StringComparison.Ordinal) ||
                line.Equals("免打扰", StringComparison.Ordinal) ||
                line.Equals("已静音", StringComparison.Ordinal))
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
            SenderName: sender,
            MessagePreview: preview,
            UnreadCount: unreadCount,
            IsMuted: isMuted);
    }

    private static ParsedSessionItem? ParseGenericSessionItem(
        string rawName,
        string helpText,
        IntPtr pItem,
        IntPtr itemVtbl,
        IntPtr pTrueCond)
    {
        var tokens = new List<string>();
        tokens.AddRange(rawName
            .Replace("\r\n", "\n")
            .Split(['\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.IsNullOrWhiteSpace(t)));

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

        bool isMuted = helpText.Contains("免打扰", StringComparison.Ordinal) ||
                       helpText.Contains("已静音", StringComparison.Ordinal);
        int unread = 0;
        bool sawTimeToken = false;
        var previewParts = new List<string>();

        for (int i = 1; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t.Equals("已置顶", StringComparison.Ordinal) || t.Equals("置顶", StringComparison.Ordinal))
                continue;
            if (t.Contains("免打扰", StringComparison.Ordinal) ||
                t.Contains("已静音", StringComparison.Ordinal) ||
                t.Contains("屏蔽", StringComparison.Ordinal))
            {
                isMuted = true;
                continue;
            }
            if (TryParseUnreadNumber(t, out int cnt))
            {
                unread = Math.Max(unread, cnt);
                continue;
            }
            if (s_pureTimeRegex.IsMatch(t))
            {
                sawTimeToken = true;
                continue;
            }
            // 仅当已提取出消息正文与时间戳且该纯数字位于末尾独立角标节点时才视为未读数，杜绝纯数字聊天内容（如 "1" / "666"）误报未读
            if (sawTimeToken && previewParts.Count > 0 && i == tokens.Count - 1 &&
                int.TryParse(t, out int badgeNum) && badgeNum > 0 && badgeNum <= 99)
            {
                unread = Math.Max(unread, badgeNum);
                continue;
            }
            if (t.StartsWith("[草稿]", StringComparison.Ordinal))
                return null;

            previewParts.Add(t);
        }

        string preview = string.Join(" ", previewParts).Trim();
        return new ParsedSessionItem(
            SenderName: sender,
            MessagePreview: preview,
            UnreadCount: unread,
            IsMuted: isMuted);
    }

    private static bool HasAtMentionMarker(string preview)
    {
        if (string.IsNullOrWhiteSpace(preview))
            return false;
        for (int i = 0; i < s_atMentionMarkers.Length; i++)
        {
            if (preview.Contains(s_atMentionMarkers[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string NormalizePreviewForDiff(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string collapsed = Regex.Replace(raw.Trim(), @"\s+", " ");
        string stripped = s_trailingTimeRegex.Replace(collapsed, "").Trim();
        return s_pureTimeRegex.IsMatch(stripped) ? string.Empty : stripped;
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

    private static void AddRefCom(IntPtr pUnk)
    {
        if (pUnk == IntPtr.Zero) return;
        try
        {
            IntPtr vtbl = Marshal.ReadIntPtr(pUnk);
            var addRef = Marshal.GetDelegateForFunctionPointer<ComAddRefDelegate>(
                Marshal.ReadIntPtr(vtbl, 1 * IntPtr.Size));
            addRef(pUnk);
        }
        catch { }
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
        MessageReceived = null;

        try { _wechatContext.WakeSignal.Set(); } catch (ObjectDisposedException) { }
        try { _qqContext.WakeSignal.Set(); } catch (ObjectDisposedException) { }
        try { _extWakeSignal.Set(); } catch (ObjectDisposedException) { }

        bool wechatExited = true;
        bool qqExited = true;
        bool extExited = true;
        try
        {
            var t = _wechatContext.WorkerThread;
            if (t != null) wechatExited = t.Join(500);
        }
        catch { wechatExited = false; }

        try
        {
            var t = _qqContext.WorkerThread;
            if (t != null) qqExited = t.Join(500);
        }
        catch { qqExited = false; }

        try
        {
            var t = _extWorkerThread;
            if (t != null) extExited = t.Join(400);
        }
        catch { extExited = false; }

        _wechatContext.WorkerThread = null;
        _qqContext.WorkerThread = null;
        _extWorkerThread = null;

        // 仅当后台线程已确认退出时才释放 ManualResetEventSlim，防止慢跨进程 UIA 返回后撞 ObjectDisposedException
        if (wechatExited)
        {
            try { _wechatContext.WakeSignal.Dispose(); } catch { }
        }
        if (qqExited)
        {
            try { _qqContext.WakeSignal.Dispose(); } catch { }
        }
        if (extExited)
        {
            try { _extWakeSignal.Dispose(); } catch { }
            _wechatVisualFallback.Dispose();
            _toastSource.Dispose();
        }
    }

    private void EmitNotificationDeduplicated(IncomingMessageNotification msg)
    {
        if (_disposed) return;

        long now = Environment.TickCount64;
        string key = $"{msg.AppKey}|{msg.SenderName.Trim()}|{msg.MessagePreview.Trim()}";
        lock (_emitDedupLock)
        {
            if (_recentEmitDedup.Count > 64)
            {
                var expired = _recentEmitDedup.Where(kv => now - kv.Value > CrossChannelDedupMs * 2).Select(kv => kv.Key).ToList();
                foreach (string ek in expired) _recentEmitDedup.Remove(ek);
            }

            if (_recentEmitDedup.TryGetValue(key, out long lastTick) && (now - lastTick) < CrossChannelDedupMs)
            {
                return;
            }
            _recentEmitDedup[key] = now;
        }

        MessageReceived?.Invoke(msg);
    }

    // ───────────────────────── 扩展 IM 监听与点击通知自动定位会话 ─────────────────────────

    private static readonly Regex s_titleBadgeRegex = new(
        @"^(?:\s*[•\*]?\s*)(?:\((?<c1>\d{1,3})\+?\)|\[(?<c2>\d{1,3})\+?\]|（(?<c3>\d{1,3})\+?）)|(?:\((?<c4>\d{1,3})\+?\)|\[(?<c5>\d{1,3})\+?\]|（(?<c6>\d{1,3})\+?）)\s*$",
        RegexOptions.Compiled);

    private bool IsExtAppEnabled(NotificationHubSettings cfg, string appKey) => cfg.Enabled && appKey switch
    {
        "wecom" => cfg.EnableWeCom,
        "dingtalk" => cfg.EnableDingTalk,
        "feishu" => cfg.EnableFeishu,
        "tim" => cfg.EnableTIM,
        "telegram" => cfg.EnableTelegram,
        "discord" => cfg.EnableDiscord,
        _ => false
    };

    private bool IsAppKeyEnabled(NotificationHubSettings cfg, string appKey) => cfg.Enabled && appKey switch
    {
        "wechat" => cfg.EnableWeChat,
        "qq" => cfg.EnableQQ,
        _ => IsExtAppEnabled(cfg, appKey)
    };

    private void ExtendedAppsWorkerLoop()
    {
        bool comInit = false;
        IntPtr pUia = IntPtr.Zero;
        IntPtr pTrueCond = IntPtr.Zero;
        try
        {
            int hr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
            if (hr == 0 || hr == 1) comInit = true;
            EnsureUiaReady(ref pUia, ref pTrueCond);

            while (!_disposed)
            {
                var cfg = GetSettingsSnapshot();
                bool anySourceOn = cfg.Enabled &&
                                   (cfg.EnableWeChat || cfg.EnableQQ ||
                                    cfg.EnableWeCom || cfg.EnableDingTalk || cfg.EnableFeishu ||
                                    cfg.EnableTIM || cfg.EnableTelegram || cfg.EnableDiscord);
                if (!anySourceOn)
                {
                    _extTitleTrackers.Clear();
                    if (!WaitForSignalSafely(_extWakeSignal, Timeout.Infinite))
                        break;
                    continue;
                }

                try
                {
                    PollWindowsToastSourceOnce(cfg);
                    PollExtendedAppsOnce(cfg, pUia, pTrueCond);
                }
                catch { }

                if (!WaitForSignalSafely(_extWakeSignal, 1500))
                    break;
            }
        }
        finally
        {
            if (pTrueCond != IntPtr.Zero) ReleaseCom(pTrueCond);
            if (pUia != IntPtr.Zero) ReleaseCom(pUia);
            if (comInit) Win32.CoUninitialize();
        }
    }

    private void PollWindowsToastSourceOnce(NotificationHubSettings cfg)
    {
        var items = _toastSource.PollNewToasts();
        if (items.Count == 0)
            return;

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgPid = 0;
        if (fgHwnd != IntPtr.Zero)
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);

        var managed = _getManagedTargets();

        foreach (var item in items)
        {
            if (!IsAppKeyEnabled(cfg, item.AppKey))
                continue;

            if (cfg.IsSenderMuted(item.AppKey, item.SenderName))
                continue;

            NotificationTargetWindow? target = null;
            foreach (var m in managed)
            {
                if (m.AppKey == item.AppKey && m.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(m.Hwnd))
                {
                    target = m;
                    break;
                }
            }

            if (target == null)
            {
                string[] procs = item.AppKey switch
                {
                    "wechat" => ["Weixin", "WeChat"],
                    "qq" => ["QQ"],
                    _ => s_extendedApps.FirstOrDefault(e => e.AppKey == item.AppKey).ProcessNames ?? []
                };
                if (procs.Length > 0)
                    target = FindExtendedAppMainWindow(item.AppKey, procs);
            }

            // 如果对应软件正在前台使用，跳过不打扰
            if (target != null && (target.Value.Hwnd == fgHwnd || (fgPid != 0 && fgPid == target.Value.Pid)))
                continue;

            string fallbackProc = item.AppKey switch
            {
                "wechat" => "Weixin",
                "qq" => "QQ",
                _ => s_extendedApps.FirstOrDefault(e => e.AppKey == item.AppKey).ProcessNames?.FirstOrDefault() ?? item.AppKey
            };

            EmitNotificationDeduplicated(new IncomingMessageNotification
            {
                AppKey = item.AppKey,
                ProcessName = target?.ProcessName ?? fallbackProc,
                ExePath = target?.ExePath ?? "",
                ProcessId = target?.Pid ?? 0,
                SourceHwnd = target?.Hwnd ?? IntPtr.Zero,
                SenderName = item.SenderName,
                MessagePreview = item.MessagePreview,
                UnreadCount = 1,
                ReceivedAt = item.ReceivedAt
            });
        }
    }

    private void PollExtendedAppsOnce(NotificationHubSettings cfg, IntPtr pUia, IntPtr pTrueCond)
    {
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgPid = 0;
        if (fgHwnd != IntPtr.Zero)
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out fgPid);

        // 收集当前候选窗口
        var managed = _getManagedTargets();
        foreach (var ext in s_extendedApps)
        {
            if (!IsExtAppEnabled(cfg, ext.AppKey))
                continue;

            NotificationTargetWindow? target = null;
            foreach (var m in managed)
            {
                if (m.AppKey == ext.AppKey && m.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(m.Hwnd))
                {
                    target = m;
                    break;
                }
            }

            if (target == null)
            {
                target = FindExtendedAppMainWindow(ext.AppKey, ext.ProcessNames);
            }

            if (target == null)
            {
                _diagnostics[ext.AppKey] = (true, LocalizationService.Tr("软件未运行", "App not running"));
                _extTitleTrackers.Remove(ext.AppKey);
                continue;
            }

            if (target.Value.Hwnd == fgHwnd || (fgPid != 0 && fgPid == target.Value.Pid))
            {
                _diagnostics[ext.AppKey] = (true, LocalizationService.Tr("监听就绪（当前正在前台使用）", "Ready (Active in foreground)"));
                string fgTitle = NativeMethods.GetWindowTitle(target.Value.Hwnd);
                _extTitleTrackers[ext.AppKey] = (ExtractTitleUnreadCount(fgTitle), fgTitle, Environment.TickCount64);
                continue;
            }

            string title = NativeMethods.GetWindowTitle(target.Value.Hwnd);
            int badgeCount = ExtractTitleUnreadCount(title);
            bool hasDiscordDot = ext.AppKey == "discord" && (title.StartsWith("•", StringComparison.Ordinal) || title.StartsWith("*", StringComparison.Ordinal));
            if (badgeCount == 0 && hasDiscordDot)
                badgeCount = 1;

            // 若标题本身没有计数，轻量探测前排 UIA 会话项未读角标（兼容企业微信/钉钉/飞书/TIM）
            string detectedSender = ext.Label;
            string detectedPreview = LocalizationService.Tr("收到一条新消息，点击卡片唤出查看", "New unread message received");
            string stateSignature = title;
            if (badgeCount <= 0 && pUia != IntPtr.Zero && pTrueCond != IntPtr.Zero &&
                ext.AppKey is "wecom" or "dingtalk" or "feishu" or "tim")
            {
                if (TryProbeGenericUiaUnread(pUia, pTrueCond, target.Value.Hwnd, out int uiaCnt, out string uiaSender, out string uiaPreview, out string uiaSig))
                {
                    badgeCount = uiaCnt;
                    if (!string.IsNullOrWhiteSpace(uiaSender)) detectedSender = uiaSender;
                    if (!string.IsNullOrWhiteSpace(uiaPreview)) detectedPreview = uiaPreview;
                    stateSignature = $"{title}||{uiaSig}";
                }
            }
            else if (badgeCount > 0 && !string.IsNullOrWhiteSpace(title))
            {
                detectedPreview = CleanTitleForPreview(title, ext.Label);
            }

            _diagnostics[ext.AppKey] = (true, _toastSource.IsAvailable
                ? LocalizationService.Tr("监听正常（系统通知 + 窗口未读双通道）", "Healthy (System Toast + Window unread)")
                : LocalizationService.Tr("监听正常（窗口与未读跟踪已就绪）", "Healthy (Unread & title watcher active)"));

            long now = Environment.TickCount64;
            if (!_extTitleTrackers.TryGetValue(ext.AppKey, out var prev))
            {
                // 首次建立基线，不补弹历史未读
                _extTitleTrackers[ext.AppKey] = (badgeCount, stateSignature, now);
                continue;
            }

            bool increased = badgeCount > prev.LastCount && badgeCount > 0;
            bool changedWhileUnread = badgeCount > 0 &&
                                      !string.Equals(stateSignature, prev.LastTitle, StringComparison.Ordinal) &&
                                      (now - prev.LastEmitTick >= 3500);
            _extTitleTrackers[ext.AppKey] = (badgeCount, stateSignature, increased || changedWhileUnread ? now : prev.LastEmitTick);

            if ((increased || changedWhileUnread) && !cfg.IsSenderMuted(ext.AppKey, detectedSender))
            {
                EmitNotificationDeduplicated(new IncomingMessageNotification
                {
                    AppKey = ext.AppKey,
                    ProcessName = target.Value.ProcessName,
                    ExePath = target.Value.ExePath,
                    ProcessId = target.Value.Pid,
                    SourceHwnd = target.Value.Hwnd,
                    SenderName = detectedSender,
                    MessagePreview = detectedPreview,
                    UnreadCount = Math.Max(1, badgeCount),
                    ReceivedAt = DateTime.Now
                });
            }
        }
    }

    private static int ExtractTitleUnreadCount(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return 0;
        var m = s_titleBadgeRegex.Match(title);
        if (!m.Success) return 0;
        for (int g = 1; g <= 6; g++)
        {
            var grp = m.Groups[$"c{g}"];
            if (grp.Success && int.TryParse(grp.Value, out int cnt) && cnt > 0)
                return cnt;
        }
        return 0;
    }

    private static string CleanTitleForPreview(string title, string fallbackLabel)
    {
        string cleaned = s_titleBadgeRegex.Replace(title, "").Trim(' ', '•', '*', '-', '|', '—');
        return string.IsNullOrWhiteSpace(cleaned)
            ? LocalizationService.Tr($"{fallbackLabel} 有新未读消息", $"New unread message in {fallbackLabel}")
            : cleaned;
    }

    private static NotificationTargetWindow? FindExtendedAppMainWindow(string appKey, string[] processNames)
    {
        var pidMap = new Dictionary<uint, string>();
        foreach (string pn in processNames)
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(pn))
                {
                    try { pidMap[(uint)p.Id] = p.ProcessName; } catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
        if (pidMap.Count == 0) return null;

        NotificationTargetWindow? best = null;
        long bestArea = 0;
        NativeMethods.EnumWindows((h, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (!pidMap.TryGetValue(pid, out string? procName))
                return true;
            if (!NativeMethods.GetWindowRect(h, out var rect) || rect.Width < 320 || rect.Height < 240)
                return true;
            string cls = NativeMethods.GetWindowClass(h);
            if (string.IsNullOrWhiteSpace(cls) || cls.Contains("TrayIcon", StringComparison.OrdinalIgnoreCase))
                return true;
            long area = (long)rect.Width * rect.Height + (NativeMethods.IsWindowVisible(h) ? 500_000_000L : 0L);
            if (area > bestArea)
            {
                bestArea = area;
                best = new NotificationTargetWindow(h, pid, procName, NativeMethods.GetProcessFullPath(pid) ?? "", appKey);
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static bool TryProbeGenericUiaUnread(
        IntPtr pUia,
        IntPtr pTrueCond,
        IntPtr hwnd,
        out int unreadCount,
        out string senderName,
        out string preview,
        out string unreadSignature)
    {
        unreadCount = 0;
        senderName = "";
        preview = "";
        unreadSignature = "";
        IntPtr pRoot = IntPtr.Zero;
        IntPtr pAll = IntPtr.Zero;
        try
        {
            IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
            var fromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size));
            if (fromHandle(pUia, hwnd, out pRoot) != 0 || pRoot == IntPtr.Zero)
                return false;

            IntPtr rootVtbl = Marshal.ReadIntPtr(pRoot);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(rootVtbl, 6 * IntPtr.Size));
            if (findAll(pRoot, TreeScopeDescendants, pTrueCond, out pAll) != 0 || pAll == IntPtr.Zero)
                return false;

            IntPtr arrVtbl = Marshal.ReadIntPtr(pAll);
            var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));
            if (getLen(pAll, out int len) != 0 || len <= 0)
                return false;

            int cap = Math.Min(len, 120);
            int matchedSessions = 0;
            var sigParts = new List<string>(4);
            for (int i = 0; i < cap && matchedSessions < MaxSessionScanCount; i++)
            {
                IntPtr pEl = IntPtr.Zero;
                try
                {
                    if (getEl(pAll, i, out pEl) != 0 || pEl == IntPtr.Zero) continue;
                    IntPtr elVtbl = Marshal.ReadIntPtr(pEl);
                    var getCtrl = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(elVtbl, 21 * IntPtr.Size));
                    if (getCtrl(pEl, out int ctrl) != 0 || ctrl != UiaListItemControlTypeId)
                        continue;

                    string rawName = ReadBstrProperty(pEl, elVtbl, 23);
                    string help = ReadBstrProperty(pEl, elVtbl, 31);
                    if (string.IsNullOrWhiteSpace(rawName)) continue;

                    var parsed = ParseGenericSessionItem(rawName, help, pEl, elVtbl, pTrueCond);
                    if (parsed != null && parsed.UnreadCount > 0 && !parsed.IsMuted)
                    {
                        if (matchedSessions == 0)
                        {
                            senderName = parsed.SenderName;
                            preview = parsed.MessagePreview;
                        }
                        unreadCount += parsed.UnreadCount;
                        matchedSessions++;
                        sigParts.Add($"{parsed.SenderName}:{parsed.UnreadCount}:{NormalizePreviewForDiff(parsed.MessagePreview)}");
                    }
                }
                finally
                {
                    if (pEl != IntPtr.Zero) ReleaseCom(pEl);
                }
            }

            if (unreadCount > 0)
            {
                unreadSignature = string.Join("|", sigParts);
                return true;
            }
        }
        catch { }
        finally
        {
            if (pAll != IntPtr.Zero) ReleaseCom(pAll);
            if (pRoot != IntPtr.Zero) ReleaseCom(pRoot);
        }
        return false;
    }

    /// <summary>
    /// 点击桌面通知卡片或历史记录后，在已唤出的聊天窗口内异步定位并选中目标联系人/群会话（零鼠标抢占、超时安全退让）。
    /// </summary>
    public static void TryFocusConversationBySenderAsync(IntPtr hwnd, string? appKey, string? senderName)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(senderName))
            return;

        string cleanSender = senderName.Trim();
        _ = Task.Run(() =>
        {
            bool comInit = false;
            IntPtr pUia = IntPtr.Zero;
            IntPtr pTrueCond = IntPtr.Zero;
            IntPtr pRoot = IntPtr.Zero;
            IntPtr pAll = IntPtr.Zero;
            try
            {
                // 等待贴边滑出动画与窗口前台稳定
                Thread.Sleep(150);
                if (!NativeMethods.IsWindow(hwnd)) return;

                int hr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
                if (hr == 0 || hr == 1) comInit = true;
                EnsureUiaReady(ref pUia, ref pTrueCond);
                if (pUia == IntPtr.Zero || pTrueCond == IntPtr.Zero) return;

                IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
                var fromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
                    Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size));
                if (fromHandle(pUia, hwnd, out pRoot) != 0 || pRoot == IntPtr.Zero)
                    return;

                IntPtr rootVtbl = Marshal.ReadIntPtr(pRoot);
                var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                    Marshal.ReadIntPtr(rootVtbl, 6 * IntPtr.Size));
                if (findAll(pRoot, TreeScopeDescendants, pTrueCond, out pAll) != 0 || pAll == IntPtr.Zero)
                    return;

                IntPtr arrVtbl = Marshal.ReadIntPtr(pAll);
                var getLen = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                    Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
                var getEl = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                    Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));
                if (getLen(pAll, out int len) != 0 || len <= 0)
                    return;

                long deadline = Environment.TickCount64 + 320;
                int cap = Math.Min(len, 240);
                for (int i = 0; i < cap; i++)
                {
                    if (Environment.TickCount64 > deadline) break;
                    IntPtr pEl = IntPtr.Zero;
                    try
                    {
                        if (getEl(pAll, i, out pEl) != 0 || pEl == IntPtr.Zero) continue;
                        IntPtr elVtbl = Marshal.ReadIntPtr(pEl);
                        var getCtrl = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                            Marshal.ReadIntPtr(elVtbl, 21 * IntPtr.Size));
                        if (getCtrl(pEl, out int ctrl) != 0) continue;

                        if (ctrl != UiaListItemControlTypeId && ctrl != UiaGroupControlTypeId)
                            continue;

                        string name = ReadBstrProperty(pEl, elVtbl, 23).Trim();
                        string cls = ReadBstrProperty(pEl, elVtbl, 30);
                        if (cls.Contains("message", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("chat-msg", StringComparison.OrdinalIgnoreCase) ||
                            cls.Contains("bubble", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        bool match = !string.IsNullOrWhiteSpace(name) &&
                                     (name.Equals(cleanSender, StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith(cleanSender + " ", StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith(cleanSender + "\n", StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith(cleanSender + "\r", StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith(cleanSender + "\t", StringComparison.OrdinalIgnoreCase));

                        if (!match && appKey == "qq" && cls.Contains("recent-contact-item", StringComparison.OrdinalIgnoreCase))
                        {
                            var parsed = ParseQqSessionItem(pEl, elVtbl, cls, pTrueCond);
                            match = parsed != null && string.Equals(parsed.SenderName, cleanSender, StringComparison.OrdinalIgnoreCase);
                        }
                        else if (!match && ctrl == UiaListItemControlTypeId && !string.IsNullOrWhiteSpace(name))
                        {
                            string firstLine = name.Split(['\r', '\n', '\t'], 2)[0].Trim();
                            match = string.Equals(firstLine, cleanSender, StringComparison.OrdinalIgnoreCase);
                        }

                        if (!match) continue;

                        if (TryTriggerUiaSelectionOrInvoke(pEl, elVtbl))
                            return;
                    }
                    finally
                    {
                        if (pEl != IntPtr.Zero) ReleaseCom(pEl);
                    }
                }
            }
            catch { }
            finally
            {
                if (pAll != IntPtr.Zero) ReleaseCom(pAll);
                if (pRoot != IntPtr.Zero) ReleaseCom(pRoot);
                if (pTrueCond != IntPtr.Zero) ReleaseCom(pTrueCond);
                if (pUia != IntPtr.Zero) ReleaseCom(pUia);
                if (comInit) Win32.CoUninitialize();
            }
        });
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaGetCurrentPatternDelegate(IntPtr pThis, int patternId, out IntPtr patternObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaPatternNoArgDelegate(IntPtr pThis);

    private static bool TryTriggerUiaSelectionOrInvoke(IntPtr pEl, IntPtr elVtbl)
    {
        var getPattern = Marshal.GetDelegateForFunctionPointer<UiaGetCurrentPatternDelegate>(
            Marshal.ReadIntPtr(elVtbl, 16 * IntPtr.Size));

        // 1) SelectionItemPattern (10010) -> Select (Slot 3)
        if (getPattern(pEl, 10010, out IntPtr pSel) == 0 && pSel != IntPtr.Zero)
        {
            try
            {
                IntPtr v = Marshal.ReadIntPtr(pSel);
                var selectFn = Marshal.GetDelegateForFunctionPointer<UiaPatternNoArgDelegate>(Marshal.ReadIntPtr(v, 3 * IntPtr.Size));
                if (selectFn(pSel) == 0) return true;
            }
            finally { ReleaseCom(pSel); }
        }

        // 2) InvokePattern (10000) -> Invoke (Slot 3)
        if (getPattern(pEl, 10000, out IntPtr pInv) == 0 && pInv != IntPtr.Zero)
        {
            try
            {
                IntPtr v = Marshal.ReadIntPtr(pInv);
                var invokeFn = Marshal.GetDelegateForFunctionPointer<UiaPatternNoArgDelegate>(Marshal.ReadIntPtr(v, 3 * IntPtr.Size));
                if (invokeFn(pInv) == 0) return true;
            }
            finally { ReleaseCom(pInv); }
        }

        // 3) LegacyIAccessiblePattern (10018) -> DoDefaultAction (Slot 4)
        if (getPattern(pEl, 10018, out IntPtr pAcc) == 0 && pAcc != IntPtr.Zero)
        {
            try
            {
                IntPtr v = Marshal.ReadIntPtr(pAcc);
                var doDefFn = Marshal.GetDelegateForFunctionPointer<UiaPatternNoArgDelegate>(Marshal.ReadIntPtr(v, 4 * IntPtr.Size));
                if (doDefFn(pAcc) == 0) return true;
            }
            finally { ReleaseCom(pAcc); }
        }

        return false;
    }

    // ───────────────────────── 原生 COM VTable 委托与 Win32 ─────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComAddRefDelegate(IntPtr pThis);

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
