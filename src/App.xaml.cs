using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace SteamEdgeHide;

public partial class App : Application
{
    private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "EdgeStudio";
    private const string LegacyAutoStartValueName = "SteamEdgeHide";
    private const string AutoStartTaskName = "EdgeStudio_AutoStart";

    public static bool IsRunningAsAdministrator { get; } = DetectIsAdministrator();

    private static bool DetectIsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static new App Current => (App)Application.Current;

    private AppConfig _config = null!;
    private EdgeHideController _controller = null!;
    private HotkeyManager _hotkeyManager = null!;
    private SystemTrayManager _trayManager = null!;
    private DesktopDoubleClickWatcher _desktopDblClickWatcher = null!;
    private NativeTrayIcon _trayIcon = null!;
    private DispatcherQueue _dispatcher = null!;
    private FileSystemWatcher? _configWatcher;
    private DispatcherQueueTimer? _reloadDebounceTimer;
    private RegisteredWaitHandle? _showWaitHandle;
    private RegisteredWaitHandle? _quitWaitHandle;
    private string _lastSelfSavedJson = string.Empty;
    private int _isExiting;
    private string _notifiedUpdateVersion = string.Empty;

    private MainWindow? _mainWindow;
    private TrayFlyoutWindow? _trayFlyout;
    private SecondaryTrayFlyout? _secondaryTrayFlyout;
    private BookmarkQuickFlyout? _bookmarkQuickFlyout;
    private BookmarkContextMenuFlyout? _bookmarkContextMenuFlyout;
    private MediaMiniPlayerOverlay? _mediaMiniPlayerOverlay;
    private MediaControlService? _mediaControlService;
    private LyricProviderService? _lyricProviderService;
    private DesktopLyricOverlay? _desktopLyricOverlay;
    private MessageNotificationWatcher? _notificationWatcher;
    private NotificationToastOverlay? _notificationOverlay;
    private volatile IReadOnlyList<NotificationTargetWindow> _notificationTargetsSnapshot = [];
    private readonly object _recentNotifyGate = new();
    private readonly LinkedList<IncomingMessageNotification> _recentNotifications = new();
    private const int MaxRecentNotificationHistory = 50;
    private TrayIconActionService _trayActionService = null!;
    private long _secondaryTrayUnlockedUntilTick;
    private IntPtr _mediaHoverCandidateHwnd;
    private long _mediaHoverCandidateSinceTick;
    private IntPtr _activeMediaTargetHwnd;
    private string _activeMediaProcessName = string.Empty;
    private string _activeMediaExePath = string.Empty;
    private long _mediaLeaveSinceTick;
    private bool _lyricConsumerStateInitialized;
    private bool _lastLyricMiniPlayerVisible;
    private bool _lastLyricDesktopLyricsEnabled;
    private long _lastIdleTrimTick;
    private long _lastResidentMonitorScanTick;
    private (bool Enabled, int TotalExpected, int RunningCount, List<string> MissingDisplayNames) _cachedResidentSummary;
    public bool IsModalDialogOpen { get; set; }

    public AppConfig Config => _config;
    public EdgeHideController Controller => _controller;
    public HotkeyManager Hotkeys => _hotkeyManager;
    public SystemTrayManager TrayManager => _trayManager;
    public TrayIconActionService TrayActionService => _trayActionService;
    public bool IsSecondaryTraySessionUnlocked =>
        Environment.TickCount64 <= _secondaryTrayUnlockedUntilTick || (_secondaryTrayFlyout?.IsVisible ?? false);
    public UpdateService Updater { get; } = new();
    public UpdateCheckResult? LatestUpdateResult { get; private set; }
    public bool IsExiting => Volatile.Read(ref _isExiting) != 0;

    public event Action? UiStateChanged;
    public event Action<UpdateCheckResult?>? UpdateStatusChanged;

    public App()
    {
        InitializeComponent();
        this.UnhandledException += (_, _) =>
        {
            EmergencyRestoreSync("WinUI3.UnhandledException");
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            EmergencyRestoreSync("AppDomain.ProcessExit");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            EmergencyRestoreSync("AppDomain.UnhandledException");
        };

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _config = AppConfig.Load();
        _config.HideTrayIcon = false;
        LocalizationService.SetLanguage(_config.Personalization.Language, raiseEvent: false);
        LocalizationService.LanguageChanged += _ => _dispatcher.TryEnqueue(ApplyLanguageToOpenWindows);
        ThemeManager.ApplyApplicationTheme(_config.Personalization);

        _controller = new EdgeHideController(_config, _dispatcher, SaveConfigInternal);
        _trayActionService = new TrayIconActionService(_dispatcher);
        _trayActionService.ToggleEdgeDockRequested += item => _dispatcher.TryEnqueue(() => ToggleProcessEdgeDockFromTray(item));
        _controller.StateChanged += () =>
        {
            RefreshNotificationTargetsSnapshot();
            RefreshTrayStatusAndBadge();
            UiStateChanged?.Invoke();
        };
        _controller.OpenRuleSettingsRequested += ruleId => _dispatcher.TryEnqueue(() =>
        {
            ShowMainWindow();
            if (_mainWindow != null)
                _ = _mainWindow.OpenRuleEditDialogByRuleIdAsync(ruleId);
        });
        _controller.OpenNotificationHistoryRequested += () => _dispatcher.TryEnqueue(OpenNotificationHistoryFromTray);
        _controller.OpenQuickPanelRequested += (rect, edge) => _dispatcher.TryEnqueue(() => ToggleBookmarkQuickFlyout(rect, edge));
        _controller.OpenContextMenuRequested += req => _dispatcher.TryEnqueue(() => ShowBookmarkContextMenu(req));
        _controller.ToggleProcessTrayIconRequested += (pid, procName) => _dispatcher.TryEnqueue(() => _ = ToggleProcessTrayIconAsync(pid, procName));
        _controller.OpenMainWindowRequested += () => _dispatcher.TryEnqueue(ShowMainWindow);
        _controller.IsInternalFlyoutHwnd = h =>
            (_bookmarkQuickFlyout != null && _bookmarkQuickFlyout.WindowHandle == h) ||
            (_bookmarkContextMenuFlyout != null && _bookmarkContextMenuFlyout.WindowHandle == h);

        _desktopDblClickWatcher = new DesktopDoubleClickWatcher(_dispatcher);
        _desktopDblClickWatcher.DesktopBlankDoubleClicked += () => _controller.HandleDesktopDoubleClick();
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);

        _hotkeyManager = new HotkeyManager();
        _hotkeyManager.HotkeyPressed += action => _dispatcher.TryEnqueue(() => OnHotkeyPressed(action));
        _hotkeyManager.SlotHotkeyHoldReached += (idx, allowFs) => _dispatcher.TryEnqueue(() => _controller.HandleSlotHotkeyHoldPeek(idx, allowFs));
        _hotkeyManager.SlotHotkeyReleased += (idx, wasHold, allowFs) => _dispatcher.TryEnqueue(() => _controller.HandleSlotHotkeyReleased(idx, wasHold, allowFs));
        _hotkeyManager.SessionEnding += () =>
        {
            ExitApplicationCleanly("WindowsSessionEnding", terminateProcess: false);
        };

        _trayManager = new SystemTrayManager(_dispatcher, () => _config.TrayDeepHide);
        _controller.RestoreProcessTrayRequested += (pid, procName, clearConfigIfUnprotected) =>
        {
            if (clearConfigIfUnprotected && !_config.TrayDeepHide.IsProtected && !string.IsNullOrWhiteSpace(procName))
            {
                int removed = _config.TrayDeepHide.ProcessNames.RemoveAll(n =>
                    string.Equals(n, procName, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    SaveConfigInternal();
                    _trayManager.Reconcile();
                    UiStateChanged?.Invoke();
                }
            }

            bool temporaryBypass = !clearConfigIfUnprotected || _config.TrayDeepHide.IsProtected;
            _trayManager.RestoreForProcess(pid, procName, temporaryBypass);
        };
        _controller.SessionReturnedToDockRequested += procName =>
        {
            SystemTrayManager.ClearTemporaryBypass(procName);
        };
        _controller.SilentProcessDiscoveredRequested += procName =>
        {
            _trayManager.ApplyHidingForProcessIfConfigured(procName);
        };
        _trayIcon = new NativeTrayIcon();
        _trayIcon.LeftClickRequested += (x, y) => _dispatcher.TryEnqueue(() => HandleTrayLeftClick(x, y));
        _trayIcon.LeftDoubleClickRequested += () => _dispatcher.TryEnqueue(HandleTrayLeftDoubleClick);
        _trayIcon.ContextMenuRequested += (x, y) => _dispatcher.TryEnqueue(() =>
        {
            _secondaryTrayFlyout?.HideFlyout();
            ShowTrayFlyoutAt(x, y);
        });
        SystemTrayManager.HiddenStateChanged += () => _dispatcher.TryEnqueue(() => RefreshTrayStatusAndBadge(force: true));

        _trayIcon.SetVisible(true);
        RefreshTrayStatusAndBadge();

        var startupHotkeyErrors = new List<string>();
        if (!_hotkeyManager.ApplyHotkeys(_config.Hotkeys, out var hkErrors) && hkErrors.Count > 0)
            startupHotkeyErrors.AddRange(hkErrors);
        if (!_hotkeyManager.ApplySlotHotkeys(_config.Bookmark, _dispatcher, out var slotErrors) && slotErrors.Count > 0)
            startupHotkeyErrors.AddRange(slotErrors);
        if (startupHotkeyErrors.Count > 0 && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification(
                LocalizationService.Tr("快捷键冲突提示", "Hotkey Conflict"),
                string.Join("；", startupHotkeyErrors),
                warning: true);
        }

        SetupConfigWatcher();
        SetupCrossProcessSignals();

        if (Program.SilentLaunch)
        {
            // Keep WinUI 3 message loop alive in background without showing or flashing any window
            _mainWindow = new MainWindow(startHidden: true);
        }
        else
        {
            ShowMainWindow();
        }

        // 错峰异步初始化后台服务，彻底消除打开软件瞬间的剧烈卡顿
        _ = Task.Run(async () =>
        {
            await Task.Delay(300).ConfigureAwait(false);
            if (IsExiting) return;
            _ = GdiFontProvider.WarmupAsync(() => _dispatcher.TryEnqueue(() =>
            {
                if (IsExiting) return;
                _controller?.InvalidateBookmarkRenderCaches();
                _notificationOverlay?.InvalidateAllSurfaces();
                _mediaMiniPlayerOverlay?.InvalidateRenderCache();
                _desktopLyricOverlay?.InvalidateRenderCache();
            }));

            await Task.Delay(250).ConfigureAwait(false);
            if (IsExiting) return;
            _dispatcher.TryEnqueue(() => { if (!IsExiting) _trayManager?.Reconcile(); });

            await Task.Delay(300).ConfigureAwait(false);
            if (IsExiting) return;
            _dispatcher.TryEnqueue(() =>
            {
                if (IsExiting) return;
                InitializeMediaServices();
                InitializeNotificationHubServices();
            });

            await Task.Delay(900).ConfigureAwait(false);
            if (IsExiting) return;
            EnsureAutoStartSilentArgument();
            _dispatcher.TryEnqueue(() => { if (!IsExiting) _ = InitializeUpdateWorkflowAsync(); });
        });
    }

    private async Task InitializeUpdateWorkflowAsync()
    {
        _ = Task.Run(UpdateService.CleanupStaleUpdateFiles);

        string? lastErr = UpdateService.ConsumeLastUpdateError();
        if (!string.IsNullOrWhiteSpace(lastErr) && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification(
                LocalizationService.Tr("EdgeStudio 更新已回滚", "EdgeStudio Update Rolled Back"),
                LocalizationService.IsEnglish
                    ? $"Automatically restored previous version: {lastErr}"
                    : $"已自动恢复旧版本：{lastErr}",
                warning: true);
        }

        if (!_config.Update.AutoCheckOnStartup)
            return;

        if (_config.Update.LastCheckedUtc is { } lastChecked &&
            DateTimeOffset.UtcNow - lastChecked < TimeSpan.FromHours(24))
        {
            return;
        }

        await Task.Delay(4000);
        if (IsExiting) return;

        try
        {
            var result = await Updater.CheckForUpdateAsync();
            if (IsExiting) return;

            PublishUpdateCheckResult(result);

            if (result.Success &&
                result.HasUpdate &&
                result.LatestRelease is { } rel &&
                !string.Equals(_config.Update.IgnoredVersion, rel.TagName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(_notifiedUpdateVersion, rel.TagName, StringComparison.OrdinalIgnoreCase))
            {
                _notifiedUpdateVersion = rel.TagName;
                if (_trayIcon.IsVisible)
                {
                    _trayIcon.ShowNotification(
                        LocalizationService.IsEnglish ? $"Update {rel.TagName} Available" : $"发现新版本 {rel.TagName}",
                        LocalizationService.Tr(
                            "打开 EdgeStudio 主界面点击顶部版本徽章即可一键在线更新。",
                            "Open EdgeStudio and click the top version badge to install the update."));
                }
            }
        }
        catch
        {
            // Silent startup check never surfaces background exceptions
        }
    }

    public void PublishUpdateCheckResult(UpdateCheckResult result)
    {
        LatestUpdateResult = result;
        if (result.Success)
        {
            _config.Update.LastCheckedUtc = result.CheckedAtUtc;
            SaveConfigInternal();
        }
        _dispatcher.TryEnqueue(() => UpdateStatusChanged?.Invoke(result));
    }

    private void EnsureAutoStartSilentArgument()
    {
        try
        {
            QueryElevatedTaskState(out bool taskExists, out bool pathMatchesCurrentExe);
            if (taskExists)
            {
                if (!pathMatchesCurrentExe)
                {
                    if (IsRunningAsAdministrator)
                    {
                        if (CreateOrUpdateElevatedScheduledTask(out _))
                        {
                            _cachedTaskAutoStart = true;
                            _lastTaskAutoStartCheckTick = Environment.TickCount64;
                            pathMatchesCurrentExe = true;
                        }
                    }
                    else
                    {
                        // 软件目录已被移动且当前非管理员，不静默弹 UAC；回退写入最新路径到当前用户注册表自启防开机失联
                        using var fallbackKey = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
                        fallbackKey?.SetValue(AutoStartValueName, $"\"{AppConfig.AutoStartExecutablePath}\" --silent");
                        return;
                    }
                }

                if (pathMatchesCurrentExe)
                {
                    // 若任务计划程序高权限自启已激活且路径匹配当前软件，移除注册表重复项防止开机双启动
                    using var cleanKey = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
                    cleanKey?.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
                    cleanKey?.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
                    return;
                }
            }

            using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
            if (key == null) return;

            string desired = $"\"{AppConfig.AutoStartExecutablePath}\" --silent";
            string? legacyVal = key.GetValue(LegacyAutoStartValueName) as string;
            string? currentVal = key.GetValue(AutoStartValueName) as string;

            if (!string.IsNullOrWhiteSpace(legacyVal))
            {
                if (string.IsNullOrWhiteSpace(currentVal))
                {
                    key.SetValue(AutoStartValueName, desired);
                }
                key.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
            }
            else if (!string.IsNullOrWhiteSpace(currentVal) &&
                     !string.Equals(currentVal, desired, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(AutoStartValueName, desired);
            }
        }
        catch
        {
            // Ignore registry errors
        }
    }

    private void SetupConfigWatcher()
    {
        _reloadDebounceTimer = _dispatcher.CreateTimer();
        _reloadDebounceTimer.Interval = TimeSpan.FromMilliseconds(300);
        _reloadDebounceTimer.IsRepeating = false;
        _reloadDebounceTimer.Tick += (_, _) => ReloadExternalConfig();

        try
        {
            string watchDir = Path.GetDirectoryName(AppConfig.ConfigFilePath) ?? AppConfig.ConfigDir;
            Directory.CreateDirectory(watchDir);
            _configWatcher = new FileSystemWatcher(watchDir, Path.GetFileName(AppConfig.ConfigFilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler handler = (_, _) => _dispatcher.TryEnqueue(() =>
            {
                _reloadDebounceTimer?.Stop();
                _reloadDebounceTimer?.Start();
            });
            _configWatcher.Changed += handler;
            _configWatcher.Created += handler;
            _configWatcher.Renamed += (_, _) => _dispatcher.TryEnqueue(() =>
            {
                _reloadDebounceTimer?.Stop();
                _reloadDebounceTimer?.Start();
            });
        }
        catch
        {
            // Ignore watcher init failure
        }
    }

    private void SetupCrossProcessSignals()
    {
        if (Program.ShowSignal != null)
        {
            _showWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                Program.ShowSignal,
                (_, _) => _dispatcher.TryEnqueue(() =>
                {
                    if (_config.HideTrayIcon)
                    {
                        SetTrayHidden(false, notify: false);
                    }
                    ShowMainWindow();
                }),
                null,
                -1,
                executeOnlyOnce: false);
        }

        if (Program.QuitSignal != null)
        {
            _quitWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                Program.QuitSignal,
                (_, _) =>
                {
                    bool enqueued = _dispatcher.TryEnqueue(() => ExitApplicationCleanly("CliQuitSignal"));
                    // 兜底：若 UI 线程未接收入队或 1.5 秒内未进入退出收口，直接同步执行纯 Win32 还原并退出
                    if (enqueued)
                    {
                        Thread.Sleep(1500);
                    }
                    if (!IsExiting)
                    {
                        EmergencyRestoreSync("CliQuitSignalTimeout");
                        Program.ReleaseSingleInstanceMutex();
                        Environment.Exit(0);
                        return;
                    }
                    // 若已进入退出收口但 WinUI 关闭流程在 1.5 秒内仍未结束进程，强制收口防止 --quit 超时
                    Thread.Sleep(1500);
                    RuntimeStateStore.AppendRecoveryLog("CliQuitSignal forced Environment.Exit after ExitApplicationCleanly timeout");
                    Program.ReleaseSingleInstanceMutex();
                    Environment.Exit(0);
                },
                null,
                -1,
                executeOnlyOnce: false);
        }
    }

    private void ReloadExternalConfig()
    {
        if (IsModalDialogOpen) return;

        try
        {
            if (File.Exists(AppConfig.ConfigFilePath))
            {
                string currentRaw = File.ReadAllText(AppConfig.ConfigFilePath);
                if (!string.IsNullOrEmpty(_lastSelfSavedJson) &&
                    string.Equals(currentRaw, _lastSelfSavedJson, StringComparison.Ordinal))
                {
                    return;
                }
            }
        }
        catch
        {
            // Continue to Load()
        }

        bool wasTrayProtected = _config.TrayDeepHide.IsProtected;
        _config = AppConfig.Load();
        _config.HideTrayIcon = false;

        if (wasTrayProtected && !_config.TrayDeepHide.IsProtected)
        {
            // 防外部篡改：若旧状态受隐私密码锁保护而外部重载配置丢失了有效加密锁，强制先还原所有隐藏图标并关闭深隐
            _config.TrayDeepHide.Enabled = false;
            _secondaryTrayUnlockedUntilTick = 0;
            _trayManager.RestoreAll();
        }

        LocalizationService.SetLanguage(_config.Personalization.Language);
        ThemeManager.ApplyApplicationTheme(_config.Personalization);
        _mainWindow?.ApplyCurrentTheme();
        _trayFlyout?.ApplyCurrentTheme();
        _secondaryTrayFlyout?.ApplyCurrentTheme();
        _bookmarkQuickFlyout?.ApplyCurrentTheme();
        _bookmarkContextMenuFlyout?.ApplyCurrentTheme();
        _mediaMiniPlayerOverlay?.ApplyTheme(_config.Personalization);
        _lyricProviderService?.ApplyBookmarkSettings(_config.Bookmark);
        _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
        _notificationOverlay?.ApplyTheme(_config.Personalization);
        _notificationOverlay?.UpdateSettings(_config.NotificationHub);
        _notificationWatcher?.UpdateSettings(_config.NotificationHub);
        _controller.SyncWeChatOffscreenHideMode();
        _controller.UpdateConfig(_config);
        SyncMediaAndLyricsState();
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);
        _hotkeyManager.ApplyHotkeys(_config.Hotkeys, out _);
        _hotkeyManager.ApplySlotHotkeys(_config.Bookmark, _dispatcher, out _);
        _trayManager.Reconcile();
        _trayIcon.SetVisible(true);
        RefreshTrayStatusAndBadge();
        UiStateChanged?.Invoke();
    }

    public void ApplyThemeSettings(PersonalizationSettings settings)
    {
        ThemeManager.ApplyApplicationTheme(settings);
        _mainWindow?.ApplyCurrentTheme(settings);
        _trayFlyout?.ApplyCurrentTheme(settings);
        _secondaryTrayFlyout?.ApplyCurrentTheme(settings);
        _bookmarkQuickFlyout?.ApplyCurrentTheme(settings);
        _bookmarkContextMenuFlyout?.ApplyCurrentTheme(settings);
        _mediaMiniPlayerOverlay?.ApplyTheme(settings);
        _desktopLyricOverlay?.ApplySettings(_config.Bookmark, settings);
        _notificationOverlay?.ApplyTheme(settings);
        _controller.UpdateConfig(_config);
        UiStateChanged?.Invoke();
    }

    public void TrimIdleMemory()
    {
        if (IsExiting || IsModalDialogOpen)
            return;

        long now = Environment.TickCount64;
        if (_lastIdleTrimTick != 0 && (now - _lastIdleTrimTick) < 20_000)
            return;
        _lastIdleTrimTick = now;

        _ = Task.Run(() =>
        {
            if (IsExiting) return;
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                    System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
                NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        });
    }

    public void SaveConfigInternal()
    {
        _lastSelfSavedJson = _config.Save();
    }

    public void NotifyRulesMutated()
    {
        SaveConfigInternal();
        _trayManager.Reconcile();
        _controller.UpdateConfig(_config);
        _lyricProviderService?.ApplyBookmarkSettings(_config.Bookmark);
        _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
        _notificationOverlay?.UpdateSettings(_config.NotificationHub);
        _notificationWatcher?.UpdateSettings(_config.NotificationHub);
        _controller?.SyncWeChatOffscreenHideMode();
        if (!_config.Bookmark.EnableHoverMediaWidget)
        {
            HideMediaMiniPlayer();
        }
        SyncMediaAndLyricsState();
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);
        if (!_hotkeyManager.ApplySlotHotkeys(_config.Bookmark, _dispatcher, out var slotErrs) &&
            slotErrs.Count > 0 &&
            _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification(
                LocalizationService.Tr("槽位快捷键冲突", "Slot Hotkey Conflict"),
                string.Join("；", slotErrs),
                warning: true);
        }
        RefreshTrayStatusAndBadge();
        UiStateChanged?.Invoke();
    }

    public void SetFullscreenBlock(bool enabled)
    {
        if (_config.BlockOnFullscreen == enabled) return;
        _config.BlockOnFullscreen = enabled;
        SaveConfigInternal();
        _controller.UpdateConfig(_config);
        UiStateChanged?.Invoke();
    }

    public void SetDesktopDoubleClickEnabled(bool enabled)
    {
        if (_config.DesktopDoubleClick.Enabled == enabled) return;
        _config.DesktopDoubleClick.Enabled = enabled;
        SaveConfigInternal();
        _controller.UpdateConfig(_config);
        _desktopDblClickWatcher.SetEnabled(enabled);
        UiStateChanged?.Invoke();
    }

    public void SetPinBorderEnabled(bool enabled)
    {
        if (_config.PinBorder.Enabled == enabled) return;
        _config.PinBorder.Enabled = enabled;
        SaveConfigInternal();
        _controller.UpdateConfig(_config);
        UiStateChanged?.Invoke();
    }

    public void SetNotificationHubEnabled(bool enabled)
    {
        if (_config.NotificationHub.Enabled == enabled) return;
        _config.NotificationHub.Enabled = enabled;
        SaveConfigInternal();
        _notificationOverlay?.UpdateSettings(_config.NotificationHub);
        _notificationWatcher?.UpdateSettings(_config.NotificationHub);
        _controller.SyncWeChatOffscreenHideMode();
        _controller.UpdateConfig(_config);
        UiStateChanged?.Invoke();
    }

    public void SetTrayHidden(bool hidden, bool notify)
    {
        _config.HideTrayIcon = hidden;
        SaveConfigInternal();
        _trayIcon.SetVisible(!hidden);
        UiStateChanged?.Invoke();

        if (!hidden && notify)
        {
            _trayIcon.ShowNotification("贴边工作台", "托盘图标已恢复显示。");
        }
    }

    private bool _cachedTaskAutoStart;
    private long _lastTaskAutoStartCheckTick;

    private static void QueryElevatedTaskState(out bool taskExists, out bool pathMatchesCurrentExe)
    {
        taskExists = false;
        pathMatchesCurrentExe = false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{AutoStartTaskName}\" /XML",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null)
                return;

            string xmlOutput = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(2500))
            {
                try { p.Kill(); } catch { }
                return;
            }

            if (p.ExitCode != 0)
                return;

            taskExists = true;
            int cmdOpen = xmlOutput.IndexOf("<Command>", StringComparison.OrdinalIgnoreCase);
            int cmdClose = cmdOpen >= 0
                ? xmlOutput.IndexOf("</Command>", cmdOpen + 9, StringComparison.OrdinalIgnoreCase)
                : -1;
            if (cmdOpen >= 0 && cmdClose > cmdOpen + 9)
            {
                string rawCmd = System.Net.WebUtility.HtmlDecode(xmlOutput[(cmdOpen + 9)..cmdClose]).Trim().Trim('"');
                try
                {
                    string normTaskPath = Path.GetFullPath(rawCmd);
                    string normCurPath = Path.GetFullPath(AppConfig.AutoStartExecutablePath);
                    pathMatchesCurrentExe = string.Equals(normTaskPath, normCurPath, StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    pathMatchesCurrentExe = string.Equals(rawCmd, AppConfig.AutoStartExecutablePath, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            taskExists = false;
            pathMatchesCurrentExe = false;
        }
    }

    public bool IsElevatedTaskAutoStartActive(bool forceRefresh = false)
    {
        long now = Environment.TickCount64;
        if (!forceRefresh && _lastTaskAutoStartCheckTick != 0 && now - _lastTaskAutoStartCheckTick < 4000)
            return _cachedTaskAutoStart;

        QueryElevatedTaskState(out bool exists, out bool matchesPath);
        bool active = exists && matchesPath;
        _cachedTaskAutoStart = active;
        _lastTaskAutoStartCheckTick = now;
        return active;
    }

    public bool IsRegistryAutoStartActive()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: false);
            string? val = key?.GetValue(AutoStartValueName) as string;
            if (!string.IsNullOrWhiteSpace(val)) return true;
            string? legacyVal = key?.GetValue(LegacyAutoStartValueName) as string;
            return !string.IsNullOrWhiteSpace(legacyVal);
        }
        catch
        {
            return false;
        }
    }

    public bool IsAutoStartEnabled() =>
        IsRegistryAutoStartActive() || IsElevatedTaskAutoStartActive();

    public void SetAutoStart(bool enable)
    {
        bool preferElevated = _config.UseElevatedAutoStart || IsRunningAsAdministrator;
        if (!ConfigureAutoStartMode(enable, preferElevated, out _) && enable && preferElevated)
        {
            // 若用户拒绝了 UAC 提权创建计划任务，回退为标准注册表自启
            ConfigureAutoStartMode(true, useElevatedTask: false, out _);
        }
    }

    public bool ConfigureAutoStartMode(bool enable, bool useElevatedTask, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (!enable)
            {
                QueryElevatedTaskState(out bool taskExists, out _);
                if (taskExists &&
                    !RemoveScheduledTaskAutoStart(allowUacPrompt: !IsRunningAsAdministrator, out errorMessage))
                {
                    return false;
                }
                RemoveRegistryAutoStart();
                _cachedTaskAutoStart = false;
                _lastTaskAutoStartCheckTick = Environment.TickCount64;
                UiStateChanged?.Invoke();
                return true;
            }

            if (useElevatedTask)
            {
                if (!CreateOrUpdateElevatedScheduledTask(out errorMessage))
                    return false;

                RemoveRegistryAutoStart();
                _config.UseElevatedAutoStart = true;
                SaveConfigInternal();
                _cachedTaskAutoStart = true;
                _lastTaskAutoStartCheckTick = Environment.TickCount64;
                UiStateChanged?.Invoke();
                return true;
            }
            else
            {
                QueryElevatedTaskState(out bool taskExists, out _);
                if (taskExists &&
                    !RemoveScheduledTaskAutoStart(allowUacPrompt: !IsRunningAsAdministrator, out errorMessage))
                {
                    return false;
                }
                using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
                if (key != null)
                {
                    key.SetValue(AutoStartValueName, $"\"{AppConfig.AutoStartExecutablePath}\" --silent");
                    key.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
                }
                _config.UseElevatedAutoStart = false;
                SaveConfigInternal();
                _cachedTaskAutoStart = false;
                _lastTaskAutoStartCheckTick = Environment.TickCount64;
                UiStateChanged?.Invoke();
                return true;
            }
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static void RemoveRegistryAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
            key?.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
            key?.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
        }
        catch { }
    }

    private static bool RemoveScheduledTaskAutoStart(bool allowUacPrompt, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Delete /TN \"{AutoStartTaskName}\" /F",
                UseShellExecute = allowUacPrompt,
                CreateNoWindow = !allowUacPrompt,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (allowUacPrompt)
                psi.Verb = "runas";

            using var p = Process.Start(psi);
            if (p == null)
            {
                errorMessage = LocalizationService.Tr("无法启动 schtasks.exe。", "Failed to start schtasks.exe.");
                return false;
            }

            if (!p.WaitForExit(allowUacPrompt ? 15000 : 4000))
            {
                errorMessage = LocalizationService.Tr("移除高权限计划任务超时。", "Timed out waiting for schtasks.exe.");
                return false;
            }

            if (p.ExitCode != 0)
            {
                // 若任务刚好已被移除则视为成功
                QueryElevatedTaskState(out bool stillExists, out _);
                if (!stillExists)
                    return true;
                errorMessage = LocalizationService.IsEnglish
                    ? $"Failed to remove elevated scheduled task (ExitCode {p.ExitCode})."
                    : $"移除高权限自启计划任务失败（退出码 {p.ExitCode}）。";
                return false;
            }
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = LocalizationService.Tr(
                "已取消管理员授权，未能移除原高权限计划任务自启。",
                "Administrator authorization was canceled; existing elevated scheduled task was kept.");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool CreateOrUpdateElevatedScheduledTask(out string? errorMessage)
    {
        errorMessage = null;
        string xmlPath = Path.Combine(Path.GetTempPath(), $"EdgeStudio_Task_{Guid.NewGuid():N}.xml");
        try
        {
            string userId = WindowsIdentity.GetCurrent().Name;
            string rawExe = AppConfig.AutoStartExecutablePath;
            string commandForTask = rawExe.Contains(' ') && !rawExe.StartsWith('"')
                ? $"\"{rawExe}\""
                : rawExe;
            string exePath = SecurityElement.Escape(commandForTask);
            string workDir = SecurityElement.Escape(AppConfig.BaseDir);
            string escapedUser = SecurityElement.Escape(userId);

            string taskXml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>EdgeStudio Elevated Silent Auto-Start (bypasses UAC prompt at sign-in)</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escapedUser}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{escapedUser}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{exePath}</Command>
      <Arguments>--silent</Arguments>
      <WorkingDirectory>{workDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
            File.WriteAllText(xmlPath, taskXml, System.Text.Encoding.Unicode);

            bool needRunAs = !IsRunningAsAdministrator;
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Create /TN \"{AutoStartTaskName}\" /XML \"{xmlPath}\" /F",
                UseShellExecute = needRunAs,
                CreateNoWindow = !needRunAs,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (needRunAs)
                psi.Verb = "runas";

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                errorMessage = LocalizationService.Tr("无法启动 schtasks.exe。", "Failed to start schtasks.exe.");
                return false;
            }
            if (!proc.WaitForExit(needRunAs ? 15000 : 8000))
            {
                errorMessage = LocalizationService.Tr("创建高权限自启计划任务超时。", "Timed out waiting for schtasks.exe.");
                return false;
            }
            if (proc.ExitCode != 0)
            {
                errorMessage = LocalizationService.IsEnglish
                    ? $"Failed to create elevated scheduled task (ExitCode {proc.ExitCode})."
                    : $"创建高权限自启计划任务失败（退出码 {proc.ExitCode}）。";
                return false;
            }
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = LocalizationService.Tr(
                "已取消管理员授权，未启用高权限计划任务自启。",
                "Administrator elevation was canceled; elevated Task Scheduler auto-start was not enabled.");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
        }
    }

    public bool RestartAsAdministrator(out string? errorMessage)
    {
        errorMessage = null;
        if (IsRunningAsAdministrator)
            return true;

        try
        {
            SaveConfigInternal();
            var psi = new ProcessStartInfo
            {
                FileName = AppConfig.AutoStartExecutablePath,
                Arguments = $"--wait-for-pid {Environment.ProcessId}",
                WorkingDirectory = AppConfig.BaseDir,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            ExitApplicationCleanly("RestartAsAdministrator", terminateProcess: true);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = LocalizationService.Tr("已取消管理员权限授权。", "Administrator elevation was canceled.");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public void ResetForgottenTrayProtectionAndRestoreAll()
    {
        _config.TrayDeepHide.ClearProtection();
        _config.TrayDeepHide.Enabled = false;
        SaveConfigInternal();
        _trayManager.RestoreAll();
        RefreshTrayStatusAndBadge();
        UiStateChanged?.Invoke();
        ShowTrayToast(
            LocalizationService.Tr("托盘隐私锁已重置", "Tray Privacy Lock Reset"),
            LocalizationService.Tr("已清除忘记的验证密码，并将所有被隐藏的托盘图标还原回系统托盘。", "Cleared forgotten lock and restored all hidden tray icons."));
    }

    private void ApplyLanguageToOpenWindows()
    {
        UiStateChanged?.Invoke();
        RefreshTrayStatusAndBadge();
        _controller?.InvalidateBookmarkRenderCaches();
        _notificationOverlay?.InvalidateAllSurfaces();
        _mediaMiniPlayerOverlay?.InvalidateRenderCache();
        _desktopLyricOverlay?.InvalidateRenderCache();

        if (_mainWindow?.Content is DependencyObject mainRoot)
            LocalizationService.ApplyToVisualTree(mainRoot);
        if (_trayFlyout?.Content is DependencyObject trayRoot)
            LocalizationService.ApplyToVisualTree(trayRoot);
        if (_secondaryTrayFlyout?.Content is DependencyObject secRoot)
            LocalizationService.ApplyToVisualTree(secRoot);
        _bookmarkQuickFlyout?.ApplyCurrentTheme();
        _bookmarkContextMenuFlyout?.ApplyCurrentTheme();
    }

    public void RefreshConfigWatcherPath()
    {
        try
        {
            _configWatcher?.Dispose();
            _configWatcher = null;
        }
        catch { }
        SetupConfigWatcher();
    }

    private void OnHotkeyPressed(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.ToggleSlide:
                _controller.ToggleSlideManual();
                break;
            case HotkeyAction.TogglePause:
                _controller.TogglePause();
                UiStateChanged?.Invoke();
                break;
            case HotkeyAction.ToggleBindWindow:
                var (changed, msg) = _controller.ToggleBindWindowUnderCursor();
                UiStateChanged?.Invoke();
                _trayIcon.ShowNotification(
                    changed
                        ? LocalizationService.Tr("贴边绑定已更新", "Edge Binding Updated")
                        : LocalizationService.Tr("贴边绑定提示", "Edge Binding"),
                    msg,
                    warning: !changed);
                break;
            case HotkeyAction.ToggleDeepHideTray:
                _ = ToggleTrayDeepHideAsync();
                break;
            case HotkeyAction.TogglePinWindow:
                var (pinChanged, _, pinMsg) = _controller.TogglePinWindowUnderCursor();
                UiStateChanged?.Invoke();
                _trayIcon.ShowNotification(
                    pinChanged
                        ? LocalizationService.Tr("窗口置顶已更新", "Always-on-Top Updated")
                        : LocalizationService.Tr("窗口置顶提示", "Always-on-Top"),
                    pinMsg,
                    warning: !pinChanged);
                break;
            case HotkeyAction.ToggleMainWindow:
                ToggleMainWindowVisibility();
                break;
            case HotkeyAction.ToggleSecondaryTray:
                _ = ToggleSecondaryTrayFromHotkeyAsync();
                break;
        }
    }

    public void ShowTrayToast(string title, string message, bool warning = false)
    {
        if (_trayIcon != null && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification(title, message, warning);
        }
    }

    public void RemoveProcessFromTrayHide(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        _config.TrayDeepHide.ProcessNames.RemoveAll(n => string.Equals(n, processName, StringComparison.OrdinalIgnoreCase));
        SaveConfigInternal();
        _trayManager.Reconcile();
        RefreshTrayStatusAndBadge();
        UiStateChanged?.Invoke();
    }

    private void ToggleProcessEdgeDockFromTray(SecondaryTrayItem item)
    {
        string procName = BindTargetRule.CleanProcessName(item.ProcessName);
        if (string.IsNullOrWhiteSpace(procName) ||
            string.Equals(procName, "EdgeStudio", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(procName, "SteamEdgeHide", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string appLabel = string.IsNullOrWhiteSpace(item.DisplayName) ? procName : item.DisplayName;
        var matchingRules = _config.Targets
            .Where(r => string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingRules.Any(r => r.Enabled))
        {
            foreach (var r in matchingRules)
                r.Enabled = false;
            NotifyRulesMutated();
            ShowTrayToast(
                LocalizationService.Tr("已移出边缘贴边", "Removed from Edge Auto-Hide"),
                LocalizationService.IsEnglish
                    ? $"Disabled edge auto-hide for \"{appLabel}\"."
                    : $"已关闭「{appLabel}」的边缘自动贴边收纳。");
            return;
        }

        var liveWin = NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true)
            .Where(w => string.Equals(w.ProcessName, procName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => (long)w.Width * w.Height)
            .FirstOrDefault();

        if (liveWin != null && NativeMethods.IsTargetWindowElevatedBlocked(liveWin.Hwnd))
        {
            ShowTrayToast(
                LocalizationService.Tr("需要管理员权限", "Administrator Required"),
                LocalizationService.IsEnglish
                    ? $"\"{appLabel}\" runs as Administrator. Please restart EdgeStudio as Administrator to dock it."
                    : $"「{appLabel}」以管理员权限运行，请先以管理员身份重启 EdgeStudio 后再贴边。",
                warning: true);
            return;
        }

        if (matchingRules.Count > 0)
        {
            var primaryRule = matchingRules[0];
            primaryRule.Enabled = true;
            if (primaryRule.LastEdge == DockEdge.None)
                primaryRule.LastEdge = DockEdge.Right;
            if (string.IsNullOrWhiteSpace(primaryRule.ExePath) && !string.IsNullOrWhiteSpace(item.ExePath))
                primaryRule.ExePath = item.ExePath;

            if (liveWin != null)
                _controller.BindAndHideWindowImmediately(liveWin);
            else
                NotifyRulesMutated();
        }
        else if (liveWin != null)
        {
            _controller.BindAndHideWindowImmediately(liveWin);
        }
        else
        {
            _config.Targets.Add(new BindTargetRule
            {
                DisplayName = appLabel,
                ProcessName = procName,
                ExePath = item.ExePath ?? "",
                RememberSize = true,
                EnableMultiFormMemory = true,
                AutoRedock = true,
                LastEdge = DockEdge.Right,
                Enabled = true
            });
            NotifyRulesMutated();
        }

        ShowTrayToast(
            LocalizationService.Tr("已加入边缘贴边", "Added to Edge Auto-Hide"),
            LocalizationService.IsEnglish
                ? $"\"{appLabel}\" is now linked with Edge Auto-Hide."
                : $"「{appLabel}」已联动加入边缘贴边隐藏。");
    }

    public void RefreshTrayStatusAndBadge(bool force = false)
    {
        if (_trayIcon == null) return;
        var traySettings = _config.TrayDeepHide;
        if (!traySettings.Enabled || !traySettings.EnableResidentMonitor || traySettings.ProcessNames.Count == 0)
        {
            _lastResidentMonitorScanTick = 0;
            _trayIcon.SetBadgeState(TrayBadgeState.None);
            _trayIcon.UpdateTooltip(_controller.GetStatusDescription());
            return;
        }

        long nowTick = Environment.TickCount64;
        if (force || _lastResidentMonitorScanTick == 0 || nowTick - _lastResidentMonitorScanTick >= 1500)
        {
            _cachedResidentSummary = SystemTrayManager.GetResidentMonitorSummary(traySettings);
            _lastResidentMonitorScanTick = nowTick;
        }

        var resident = _cachedResidentSummary;
        if (!resident.Enabled)
        {
            _trayIcon.SetBadgeState(TrayBadgeState.None);
            _trayIcon.UpdateTooltip(_controller.GetStatusDescription());
            return;
        }

        if (resident.MissingDisplayNames.Count == 0)
        {
            _trayIcon.SetBadgeState(TrayBadgeState.AllReadyGreen);
            _trayIcon.UpdateTooltip(
                LocalizationService.IsEnglish
                    ? $"All {resident.TotalExpected} resident app(s) running & tucked in tray"
                    : $"全部 {resident.TotalExpected} 个常驻软件运行正常并已收纳");
        }
        else
        {
            _trayIcon.SetBadgeState(TrayBadgeState.MissingAmber);
            _trayIcon.UpdateTooltip(
                LocalizationService.IsEnglish
                    ? $"Offline: {string.Join(", ", resident.MissingDisplayNames)}"
                    : $"未运行：{string.Join("、", resident.MissingDisplayNames)}");
        }
    }

    private async void HandleTrayLeftClick(int x, int y)
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();

        if (_secondaryTrayFlyout is { IsVisible: true })
        {
            _secondaryTrayFlyout.HideFlyout();
            return;
        }

        await OpenSecondaryTrayAtCursorOrIconAsync(x, y);
    }

    private void HandleTrayLeftDoubleClick()
    {
        if (IsExiting) return;
        _secondaryTrayFlyout?.HideFlyout();
        _trayFlyout?.HideFlyout();
        ShowMainWindow();
    }

    private async Task ToggleSecondaryTrayFromHotkeyAsync()
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();
        if (_secondaryTrayFlyout is { IsVisible: true })
        {
            _secondaryTrayFlyout.HideFlyout();
            return;
        }
        NativeMethods.GetCursorPos(out var pt);
        await OpenSecondaryTrayAtCursorOrIconAsync(pt.X, pt.Y);
    }

    public async Task OpenSecondaryTrayAtCursorOrIconAsync(int fallbackX, int fallbackY)
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();

        int count = SystemTrayManager.GetTotalManagedTrayItemCount(_config.TrayDeepHide);
        if (count == 0)
        {
            ShowMainWindow();
            return;
        }

        if (_config.TrayDeepHide.IsProtected && !IsSecondaryTraySessionUnlocked)
        {
            ShowMainWindow();
            if (_mainWindow == null || !await _mainWindow.VerifyTrayProtectionAsync())
                return;
            _secondaryTrayUnlockedUntilTick = Environment.TickCount64 + 30_000;
        }

        NativeMethods.RECT? iconRect = _trayIcon.TryGetIconRect(out var rect) ? rect : null;
        _secondaryTrayFlyout ??= new SecondaryTrayFlyout();
        _secondaryTrayFlyout.ShowAnchored(fallbackX, fallbackY, iconRect);
    }

    public Task ToggleTrayDeepHideAsync() => SetTrayDeepHideAsync(!_config.TrayDeepHide.Enabled);

    /// <summary>开启 / 关闭托盘图标深度隐藏；关闭且已启用验证保护时，必须先通过密码或手势验证。</summary>
    public async Task SetTrayDeepHideAsync(bool enable)
    {
        if (IsExiting) return;
        var s = _config.TrayDeepHide;

        if (enable)
        {
            if (s.ProcessNames.Count == 0)
            {
                // 尚未选择任何软件：直接进入管理面板选择
                await OpenTrayManagerAsync();
                UiStateChanged?.Invoke();
                return;
            }

            s.Enabled = true;
            SaveConfigInternal();
            _trayManager.Reconcile();
            UiStateChanged?.Invoke();
            return;
        }

        if (s.Enabled && s.IsProtected)
        {
            ShowMainWindow();
            if (_mainWindow == null || !await _mainWindow.VerifyTrayProtectionAsync())
            {
                UiStateChanged?.Invoke();
                return;
            }
        }

        s.Enabled = false;
        SaveConfigInternal();
        _trayManager.Reconcile();
        UiStateChanged?.Invoke();
    }

    public async Task OpenTrayManagerAsync()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenTrayManagerDialogAsync();
        }
    }

    public void ShowTrayFlyoutAt(int screenX, int screenY)
    {
        if (IsExiting) return;
        _secondaryTrayFlyout?.HideFlyout();
        _trayFlyout ??= new TrayFlyoutWindow();
        _trayFlyout.ToggleOrShowAt(screenX, screenY);
    }

    internal void ShowBookmarkContextMenu(BookmarkContextMenuRequest req)
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();
        _secondaryTrayFlyout?.HideFlyout();
        _bookmarkQuickFlyout?.HideFlyout();

        _bookmarkContextMenuFlyout ??= new BookmarkContextMenuFlyout();
        _bookmarkContextMenuFlyout.ShowForRequest(req, ev =>
        {
            _controller.DispatchExternalBookmarkInteraction(ev);
        });
    }

    private async Task ToggleProcessTrayIconAsync(uint pid, string procName)
    {
        string clean = BindTargetRule.CleanProcessName(procName);
        if (string.IsNullOrWhiteSpace(clean)) return;

        bool currentlyHidden = _config.TrayDeepHide.Enabled &&
                               _config.TrayDeepHide.ProcessNames.Any(p =>
                                   string.Equals(BindTargetRule.CleanProcessName(p), clean, StringComparison.OrdinalIgnoreCase));

        if (currentlyHidden)
        {
            if (_config.TrayDeepHide.IsProtected && !IsSecondaryTraySessionUnlocked)
            {
                ShowMainWindow();
                if (_mainWindow == null || !await _mainWindow.VerifyTrayProtectionAsync())
                    return;
                _secondaryTrayUnlockedUntilTick = Environment.TickCount64 + 30_000;
            }
            _config.TrayDeepHide.ProcessNames.RemoveAll(n =>
                string.Equals(BindTargetRule.CleanProcessName(n), clean, StringComparison.OrdinalIgnoreCase));
            SaveConfigInternal();
            _trayManager.RestoreForProcess(pid, clean, temporaryBypass: false);
            _trayManager.Reconcile();
            UiStateChanged?.Invoke();
        }
        else
        {
            _config.TrayDeepHide.Enabled = true;
            if (!_config.TrayDeepHide.ProcessNames.Any(p =>
                    string.Equals(BindTargetRule.CleanProcessName(p), clean, StringComparison.OrdinalIgnoreCase)))
            {
                _config.TrayDeepHide.ProcessNames.Add(clean);
            }
            SystemTrayManager.ClearTemporaryBypass(clean);
            SaveConfigInternal();
            _trayManager.Reconcile();
            UiStateChanged?.Invoke();
        }
    }

    internal void ToggleBookmarkQuickFlyout(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();
        _secondaryTrayFlyout?.HideFlyout();
        _bookmarkContextMenuFlyout?.HideFlyout();

        if (_bookmarkQuickFlyout is { IsVisible: true })
        {
            _bookmarkQuickFlyout.HideFlyout();
            return;
        }

        _bookmarkQuickFlyout ??= new BookmarkQuickFlyout();
        _bookmarkQuickFlyout.ShowAnchored(anchorRect, edge);
    }

    public async Task OpenBookmarkQuickCustomizeAsync()
    {
        if (IsExiting) return;
        _bookmarkQuickFlyout?.HideFlyout();
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenBookmarkSettingsDialogAsync(initialTabIndex: 1, scrollToQuickPanel: true);
        }
    }

    public void NotifyUiStateOnly()
    {
        UiStateChanged?.Invoke();
    }

    public void ShowMainWindow()
    {
        if (IsExiting) return;
        _secondaryTrayFlyout?.HideFlyout();
        _bookmarkQuickFlyout?.HideFlyout();
        _bookmarkContextMenuFlyout?.HideFlyout();
        _trayFlyout?.HideFlyout();
        _trayIcon?.SetVisible(true);

        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow();
        }
        _mainWindow.ShowAndActivate();
    }

    /// <summary>快捷唤出或隐藏 EdgeStudio 主界面（隐藏/最小化/非前台时唤醒置前并恢复托盘图标，已在前台时隐藏主界面与本软件托盘图标）。</summary>
    public void ToggleMainWindowVisibility()
    {
        if (IsExiting) return;
        _trayFlyout?.HideFlyout();

        if (_mainWindow != null && _mainWindow.IsVisibleAndForeground)
        {
            _mainWindow.HideToTray();
            _trayIcon?.SetVisible(false);
            return;
        }

        ShowMainWindow();
    }

    public async void OpenHotkeysDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenHotkeysDialogAsync();
        }
    }

    public async void OpenPinBorderDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenPinBorderDialogAsync();
        }
    }

    public async void OpenBookmarkSettingsDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenBookmarkSettingsDialogAsync();
        }
    }

    public async void OpenPersonalizationDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenPersonalizationDialogAsync();
        }
    }

    public async Task RestoreAllHiddenItemsAsync()
    {
        if (IsExiting) return;

        bool rulesDisabled = false;
        foreach (var rule in _config.Targets)
        {
            if (rule.Enabled)
            {
                rule.Enabled = false;
                rulesDisabled = true;
            }
        }

        if (rulesDisabled)
        {
            SaveConfigInternal();
            _controller.UpdateConfig(_config);
        }

        _controller.RestoreAllHiddenNow();

        if (_config.TrayDeepHide.Enabled)
        {
            await SetTrayDeepHideAsync(false);
        }
        else
        {
            _trayManager.RestoreAll();
        }

        RefreshTrayStatusAndBadge();
        UiStateChanged?.Invoke();
        if (_trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification(
                LocalizationService.Tr("一键还原完成", "All Items Restored"),
                LocalizationService.Tr(
                    "已还原全部贴边窗口、任务栏图标与深度隐藏的系统托盘图标（规则配置已保留）。",
                    "Restored all docked windows, taskbar tabs, and hidden system tray icons (rules preserved)."));
        }
    }

    public void ExitCleanly() => ExitApplicationCleanly("ExitCleanly", terminateProcess: true);

    public void ExitApplicationCleanly(string reason = "UserRequest", bool terminateProcess = true)
    {
        if (Interlocked.Exchange(ref _isExiting, 1) != 0)
            return;

        try { _showWaitHandle?.Unregister(null); } catch { }
        _showWaitHandle = null;
        try { _quitWaitHandle?.Unregister(null); } catch { }
        _quitWaitHandle = null;
        try { _reloadDebounceTimer?.Stop(); } catch { }
        try { _configWatcher?.Dispose(); } catch { }
        try { _desktopDblClickWatcher?.Dispose(); } catch { }
        try { _hotkeyManager?.Dispose(); } catch { }

        bool windowsOk = true;
        bool trayOk = true;
        try
        {
            windowsOk = _controller != null ? _controller.RestoreAllManagedWindowsSync(maxTotalMs: 1500) : true;
        }
        catch
        {
            windowsOk = false;
        }
        try { _controller?.Dispose(); } catch { }

        try
        {
            trayOk = _trayManager != null ? _trayManager.RestoreAllHiddenTrayIconsSync() : true;
        }
        catch
        {
            trayOk = false;
        }
        try { _trayManager?.Dispose(); } catch { }

        if (windowsOk && trayOk)
        {
            RuntimeStateStore.Clear();
        }
        else
        {
            RuntimeStateStore.AppendRecoveryLog($"ExitApplicationCleanly partial failure ({reason}): windowsOk={windowsOk}, trayOk={trayOk}");
        }

        try { _trayActionService?.Dispose(); } catch { }
        try { _trayIcon?.Dispose(); } catch { }
        try { AppIconColorExtractor.ClearCache(); } catch { }

        if (_secondaryTrayFlyout != null)
        {
            try { _secondaryTrayFlyout.CloseForReal(); } catch { }
            _secondaryTrayFlyout = null;
        }
        if (_bookmarkQuickFlyout != null)
        {
            try { _bookmarkQuickFlyout.CloseForReal(); } catch { }
            _bookmarkQuickFlyout = null;
        }
        if (_bookmarkContextMenuFlyout != null)
        {
            try { _bookmarkContextMenuFlyout.CloseForReal(); } catch { }
            _bookmarkContextMenuFlyout = null;
        }

        if (_mediaMiniPlayerOverlay != null)
        {
            try { _mediaMiniPlayerOverlay.Dispose(); } catch { }
            _mediaMiniPlayerOverlay = null;
        }
        try { _desktopLyricOverlay?.Dispose(); } catch { }
        _desktopLyricOverlay = null;
        try { _lyricProviderService?.Dispose(); } catch { }
        _lyricProviderService = null;
        try { _mediaControlService?.Dispose(); } catch { }
        _mediaControlService = null;
        try { _notificationWatcher?.Dispose(); } catch { }
        _notificationWatcher = null;
        try { _notificationOverlay?.Dispose(); } catch { }
        _notificationOverlay = null;
        try { GdiFontProvider.Shutdown(); } catch { }

        if (_trayFlyout != null)
        {
            try { _trayFlyout.CloseForReal(); } catch { }
            _trayFlyout = null;
        }

        if (_mainWindow != null)
        {
            try { _mainWindow.CloseForReal(); } catch { }
            _mainWindow = null;
        }

        Program.ReleaseSingleInstanceMutex();

        if (terminateProcess)
        {
            try { NativeMethods.PostQuitMessage(0); } catch { }
            try { Exit(); } catch { }
            Environment.Exit(0);
        }
    }

    private void EmergencyRestoreSync(string reason)
    {
        try
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
        }
        catch { }

        try
        {
            if (Interlocked.Exchange(ref _isExiting, 1) == 0)
            {
                try { _desktopDblClickWatcher?.Dispose(); } catch { }
                try { _hotkeyManager?.Dispose(); } catch { }
                try { _notificationWatcher?.Dispose(); } catch { }

                bool wOk = _controller == null || _controller.RestoreAllManagedWindowsSync(maxTotalMs: 1500);
                bool tOk = _trayManager == null || _trayManager.RestoreAllHiddenTrayIconsSync();
                if (wOk && tOk)
                {
                    RuntimeStateStore.Clear();
                }
                else
                {
                    WindowRestoreHelper.RestoreFromDiskSnapshot(reason, Environment.ProcessId, false, true);
                }
                try { _trayActionService?.Dispose(); } catch { }
                try { _trayIcon?.Dispose(); } catch { }
                Program.ReleaseSingleInstanceMutex();
                return;
            }
        }
        catch { }

        WindowRestoreHelper.RestoreFromDiskSnapshot(reason, Environment.ProcessId, false, true);
    }

    private void InitializeMediaServices()
    {
        _mediaControlService = new MediaControlService();
        _lyricProviderService = new LyricProviderService(_dispatcher);
        _lyricProviderService.ApplyBookmarkSettings(_config.Bookmark);
        _desktopLyricOverlay = new DesktopLyricOverlay();

        _desktopLyricOverlay.PositionCommitted += (x, y) => _dispatcher.TryEnqueue(() =>
        {
            _config.Bookmark.DesktopLyricsX = x;
            _config.Bookmark.DesktopLyricsY = y;
            SaveConfigInternal();
        });
        _desktopLyricOverlay.MenuActionRequested += act => _dispatcher.TryEnqueue(() => HandleDesktopLyricMenuAction(act));

        _mediaControlService.MediaStateChanged += () => _dispatcher.TryEnqueue(SyncMediaAndLyricsState);
        _lyricProviderService.CurrentLyricChanged += _ => _dispatcher.TryEnqueue(UpdateMediaViewsWithCurrentLyric);
        _lyricProviderService.ProgressUpdated += () => _dispatcher.TryEnqueue(UpdateMediaViewsWithCurrentLyric);

        _controller.MediaHoverTick += HandleMediaHoverTick;
        _controller.MediaFlyoutDismissRequested += () => HideMediaMiniPlayer(animated: false);
        _controller.HasActiveMediaSessionForProcess = proc =>
            _config.Bookmark.EnableHoverMediaWidget &&
            !string.IsNullOrWhiteSpace(proc) &&
            _mediaControlService != null &&
            _mediaControlService.TryMatchSessionForProcess(proc, out var snap) &&
            snap != null;

        _desktopLyricOverlay.ApplySettings(_config.Bookmark, _config.Personalization);
        _mediaControlService.Start();
    }

    private void HandleMediaHoverTick(MediaHoverTickInfo info)
    {
        if (IsExiting || _mediaControlService == null || _lyricProviderService == null)
            return;

        bool suppressed = info.IsPaused || info.IsFullscreenActive;
        _desktopLyricOverlay?.SetSuppressed(suppressed);
        _notificationOverlay?.SetFullscreenSuppressed(info.IsFullscreenActive);

        if (!_config.Bookmark.EnableHoverMediaWidget || suppressed)
        {
            _mediaHoverCandidateHwnd = IntPtr.Zero;
            _mediaHoverCandidateSinceTick = 0;
            HideMediaMiniPlayer(animated: false);
            SyncLyricConsumerState(false, _config.Bookmark.EnableDesktopLyrics && !suppressed);
            return;
        }

        var hov = info.HoveredBookmark;
        bool flyoutVisible = _mediaMiniPlayerOverlay?.IsVisible ?? false;

        if (hov != null && !info.IsMouseDown)
        {
            if (_mediaHoverCandidateHwnd != hov.TargetHwnd)
            {
                _mediaHoverCandidateHwnd = hov.TargetHwnd;
                _mediaHoverCandidateSinceTick = info.NowTick;
            }

            bool matched = _mediaControlService.TryMatchSessionForProcess(hov.ProcessName, out var snap) && snap != null;
            if (matched && (!flyoutVisible || _activeMediaTargetHwnd != hov.TargetHwnd))
            {
                if (info.NowTick - _mediaHoverCandidateSinceTick >= 160)
                {
                    ShowMediaMiniPlayer(hov, snap!);
                }
            }
        }
        else if (!flyoutVisible)
        {
            _mediaHoverCandidateHwnd = IntPtr.Zero;
            _mediaHoverCandidateSinceTick = 0;
        }

        if (_mediaMiniPlayerOverlay is { IsVisible: true })
        {
            bool insideBookmark = hov != null && hov.TargetHwnd == _activeMediaTargetHwnd;
            bool insideFlyoutOrBridge = _mediaMiniPlayerOverlay.IsCursorInsideSelfOrBridge(info.Cursor);
            if (insideBookmark || insideFlyoutOrBridge)
            {
                _mediaLeaveSinceTick = 0;
            }
            else
            {
                if (_mediaLeaveSinceTick == 0)
                    _mediaLeaveSinceTick = info.NowTick;
                else if (info.NowTick - _mediaLeaveSinceTick >= 240)
                    HideMediaMiniPlayer(animated: true);
            }
        }

        SyncLyricConsumerState(
            _mediaMiniPlayerOverlay?.IsVisible ?? false,
            _config.Bookmark.EnableDesktopLyrics && !suppressed);
    }

    private void SyncLyricConsumerState(bool miniPlayerVisible, bool desktopLyricsEnabled)
    {
        if (_lyricProviderService == null) return;
        if (_lyricConsumerStateInitialized &&
            _lastLyricMiniPlayerVisible == miniPlayerVisible &&
            _lastLyricDesktopLyricsEnabled == desktopLyricsEnabled)
        {
            return;
        }

        _lyricConsumerStateInitialized = true;
        _lastLyricMiniPlayerVisible = miniPlayerVisible;
        _lastLyricDesktopLyricsEnabled = desktopLyricsEnabled;
        _lyricProviderService.SetConsumerState(miniPlayerVisible, desktopLyricsEnabled);
    }

    private void ShowMediaMiniPlayer(BookmarkHoverSnapshot hov, MediaTrackSnapshot snap)
    {
        if (IsExiting) return;
        _controller?.HideSiblingVisibleSessionsForMediaOverlay(hov.MonitorHandle, hov.Edge, hov.TargetHwnd);

        if (_mediaMiniPlayerOverlay == null)
        {
            _mediaMiniPlayerOverlay = new MediaMiniPlayerOverlay(_dispatcher);
            _mediaMiniPlayerOverlay.ApplyTheme(_config.Personalization);
            _mediaMiniPlayerOverlay.PreviousClicked += sessionKey => _ = _mediaControlService?.TrySkipPreviousAsync(sessionKey);
            _mediaMiniPlayerOverlay.PlayPauseClicked += sessionKey => _ = _mediaControlService?.TryTogglePlayPauseAsync(sessionKey);
            _mediaMiniPlayerOverlay.NextClicked += sessionKey => _ = _mediaControlService?.TrySkipNextAsync(sessionKey);
            _mediaMiniPlayerOverlay.ToggleDesktopLyricsClicked += () =>
            {
                _config.Bookmark.EnableDesktopLyrics = !_config.Bookmark.EnableDesktopLyrics;
                SaveConfigInternal();
                _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
                SyncMediaAndLyricsState();
                UiStateChanged?.Invoke();
            };
            _mediaMiniPlayerOverlay.ToggleDesktopLyricsLockClicked += () =>
            {
                _config.Bookmark.DesktopLyricsLocked = !_config.Bookmark.DesktopLyricsLocked;
                SaveConfigInternal();
                _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
                UpdateMediaViewsWithCurrentLyric();
                UiStateChanged?.Invoke();
            };
            _mediaMiniPlayerOverlay.OpenDesktopLyricMenuRequested += (sx, sy) =>
            {
                _desktopLyricOverlay?.ShowQuickContextMenuAt(sx, sy);
            };
            _mediaMiniPlayerOverlay.VolumeWheelScrolled += delta =>
            {
                if (!string.IsNullOrWhiteSpace(_activeMediaProcessName) &&
                    PerAppVolumeService.TryAdjustProcessVolume(_activeMediaProcessName, delta, out int pct, out bool muted))
                {
                    _mediaMiniPlayerOverlay?.ShowVolumeHud(pct, muted);
                }
            };
        }

        _activeMediaTargetHwnd = hov.TargetHwnd;
        _activeMediaProcessName = hov.ProcessName;
        _activeMediaExePath = hov.ExePath;
        _mediaLeaveSinceTick = 0;

        SyncLyricConsumerState(true, _config.Bookmark.EnableDesktopLyrics);
        _lyricProviderService?.UpdatePlaybackSnapshot(snap);
        _mediaMiniPlayerOverlay.UpdateState(
            snap,
            _lyricProviderService?.CurrentLyricText ?? "",
            _lyricProviderService?.CurrentProgressRatio ?? 0.0,
            _activeMediaExePath,
            _config.Bookmark.EnableDesktopLyrics,
            _config.Bookmark.DesktopLyricsLocked);
        _controller.SetActiveMediaFlyoutTarget(hov.TargetHwnd);
        _mediaMiniPlayerOverlay.ShowForAnchor(hov);
        _mediaControlService?.RequestRefreshForProcess(hov.ProcessName);
    }

    private void HideMediaMiniPlayer(bool animated = false)
    {
        _mediaLeaveSinceTick = 0;
        _activeMediaTargetHwnd = IntPtr.Zero;
        _activeMediaProcessName = string.Empty;
        _controller.SetActiveMediaFlyoutTarget(IntPtr.Zero);
        if (animated)
            _mediaMiniPlayerOverlay?.HideFlyoutAnimated();
        else
            _mediaMiniPlayerOverlay?.HideImmediate();
        SyncLyricConsumerState(false, _config.Bookmark.EnableDesktopLyrics);
    }

    private void SyncMediaAndLyricsState()
    {
        if (IsExiting || _mediaControlService == null || _lyricProviderService == null)
            return;

        _controller?.UpdateActiveMediaPlayingProcesses(_mediaControlService.GetCurrentlyPlayingProcessHints());

        MediaTrackSnapshot? flyoutSnap = null;
        if (_mediaMiniPlayerOverlay is { IsVisible: true } && !string.IsNullOrWhiteSpace(_activeMediaProcessName))
        {
            _mediaControlService.TryMatchSessionForProcess(_activeMediaProcessName, out flyoutSnap);
            if (flyoutSnap == null)
            {
                HideMediaMiniPlayer(animated: false);
            }
        }

        var lyricSnap = flyoutSnap ?? _mediaControlService.GetBestActiveSnapshot(
            string.IsNullOrWhiteSpace(_activeMediaProcessName) ? null : _activeMediaProcessName);
        _lyricProviderService.UpdatePlaybackSnapshot(lyricSnap);
        UpdateMediaViewsWithCurrentLyric();
    }

    private void UpdateMediaViewsWithCurrentLyric()
    {
        if (IsExiting || _mediaControlService == null || _lyricProviderService == null)
            return;

        string lyricText = _lyricProviderService.CurrentLyricText;
        double progressRatio = _lyricProviderService.CurrentProgressRatio;

        if (_mediaMiniPlayerOverlay is { IsVisible: true } && !string.IsNullOrWhiteSpace(_activeMediaProcessName))
        {
            if (_mediaControlService.TryMatchSessionForProcess(_activeMediaProcessName, out var snap) && snap != null)
            {
                _mediaMiniPlayerOverlay.UpdateState(
                    snap,
                    lyricText,
                    progressRatio,
                    _activeMediaExePath,
                    _config.Bookmark.EnableDesktopLyrics,
                    _config.Bookmark.DesktopLyricsLocked);
            }
            else
            {
                HideMediaMiniPlayer(animated: false);
            }
        }

        if (_desktopLyricOverlay != null)
        {
            var lyricSnap = _mediaControlService.GetBestActiveSnapshot(
                string.IsNullOrWhiteSpace(_activeMediaProcessName) ? null : _activeMediaProcessName);
            _desktopLyricOverlay.UpdateLyric(
                lyricText,
                lyricSnap,
                _lyricProviderService.CurrentLyricTranslation,
                _lyricProviderService.CurrentLineProgress);
        }
    }

    private void HandleDesktopLyricMenuAction(DesktopLyricMenuAction action)
    {
        if (IsExiting) return;
        switch (action)
        {
            case DesktopLyricMenuAction.LockLyrics:
                _config.Bookmark.DesktopLyricsLocked = true;
                break;
            case DesktopLyricMenuAction.ToggleLockLyrics:
                _config.Bookmark.DesktopLyricsLocked = !_config.Bookmark.DesktopLyricsLocked;
                break;
            case DesktopLyricMenuAction.ToggleTranslation:
                _config.Bookmark.LyricShowTranslation = !_config.Bookmark.LyricShowTranslation;
                break;
            case DesktopLyricMenuAction.OffsetEarlierHalfSec:
                _config.Bookmark.LyricOffsetSeconds = Math.Clamp(Math.Round(_config.Bookmark.LyricOffsetSeconds + 0.5, 2), -10.0, 10.0);
                break;
            case DesktopLyricMenuAction.OffsetLaterHalfSec:
                _config.Bookmark.LyricOffsetSeconds = Math.Clamp(Math.Round(_config.Bookmark.LyricOffsetSeconds - 0.5, 2), -10.0, 10.0);
                break;
            case DesktopLyricMenuAction.OffsetReset:
                _config.Bookmark.LyricOffsetSeconds = 0.0;
                break;
            case DesktopLyricMenuAction.CycleNextCandidate:
                _lyricProviderService?.CycleCandidateAndRefetch();
                return;
            case DesktopLyricMenuAction.BindLocalLrcFile:
            {
                string? lrcPath = NativeMethods.ShowOpenFileDialog(
                    IntPtr.Zero,
                    LocalizationService.Tr("选择当前播放歌曲的本地 .lrc 歌词文件", "Select local .lrc lyric file for current track"),
                    "LRC 歌词文件 (*.lrc)\0*.lrc\0所有文件 (*.*)\0*.*\0\0");
                if (!string.IsNullOrWhiteSpace(lrcPath))
                {
                    _lyricProviderService?.BindLocalLrcForCurrentTrack(lrcPath, _config.Bookmark);
                    SaveConfigInternal();
                }
                return;
            }
            case DesktopLyricMenuAction.DisableDesktopLyrics:
                _config.Bookmark.EnableDesktopLyrics = false;
                break;
        }

        _config.Bookmark.Normalize();
        SaveConfigInternal();
        _lyricProviderService?.ApplyBookmarkSettings(_config.Bookmark);
        _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
        UpdateMediaViewsWithCurrentLyric();
        UiStateChanged?.Invoke();
    }

    private void RefreshNotificationTargetsSnapshot()
    {
        if (_controller == null) return;
        _notificationTargetsSnapshot = _controller.GetTrackedTargetWindowsForNotification();
    }

    private void InitializeNotificationHubServices()
    {
        _notificationOverlay = new NotificationToastOverlay(_dispatcher);
        _notificationOverlay.ApplyTheme(_config.Personalization);
        _notificationOverlay.UpdateSettings(_config.NotificationHub);
        _notificationOverlay.CardActivated += msg => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            _controller.TryActivateNotificationTarget(msg.SourceHwnd, msg.ProcessName, msg.AppKey, msg.SenderName);
        });
        _notificationOverlay.CardMuteRequested += msg => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            MuteNotificationSender(msg.AppKey, msg.SenderName);
        });
        _notificationOverlay.SummaryCardActivated += () => _dispatcher.TryEnqueue(OpenNotificationHistoryFromTray);

        RefreshNotificationTargetsSnapshot();

        _notificationWatcher = new MessageNotificationWatcher(() => _notificationTargetsSnapshot);
        _notificationWatcher.MessageReceived += msg => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            RecordRecentNotification(msg);
            _controller?.NotifyIncomingMessage(
                msg.ProcessName,
                msg.SourceHwnd,
                msg.AppKey,
                msg.SenderName,
                msg.MessagePreview,
                msg.UnreadCount,
                _config.NotificationHub.PrivacyMode);
            _notificationOverlay?.PushNotification(msg);
        });
        _notificationWatcher.Start(_config.NotificationHub);
        _controller.SyncWeChatOffscreenHideMode();
    }

    private void RecordRecentNotification(IncomingMessageNotification msg)
    {
        lock (_recentNotifyGate)
        {
            _recentNotifications.AddFirst(msg);
            while (_recentNotifications.Count > MaxRecentNotificationHistory)
                _recentNotifications.RemoveLast();
        }
    }

    public List<IncomingMessageNotification> GetRecentNotificationsSnapshot()
    {
        lock (_recentNotifyGate)
        {
            return _recentNotifications.ToList();
        }
    }

    public void ClearRecentNotifications()
    {
        lock (_recentNotifyGate)
        {
            _recentNotifications.Clear();
        }
    }

    public void MuteNotificationSender(string appKey, string senderName)
    {
        if (_config.NotificationHub.AddMutedSender(appKey, senderName))
        {
            _config.NotificationHub.Normalize();
            SaveConfigInternal();
            _notificationWatcher?.UpdateSettings(_config.NotificationHub);
            UiStateChanged?.Invoke();
        }
    }

    public IReadOnlyList<(string AppKey, string AppLabel, bool Enabled, bool Healthy, string StatusText)> GetNotificationDiagnostics() =>
        _notificationWatcher?.GetDiagnosticsSnapshot() ?? [];

    public void OpenNotificationHistoryFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            _ = _mainWindow.OpenNotificationHistoryDialogAsync();
        }
    }

    public void SendTestNotification(NotificationHubSettings previewSettings)
    {
        if (IsExiting || _notificationOverlay == null) return;
        _notificationOverlay.ApplyTheme(_config.Personalization);
        _notificationOverlay.ShowTestNotifications(previewSettings);
    }
}
