using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace SteamEdgeHide;

public partial class App : Application
{
    private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "EdgeStudio";
    private const string LegacyAutoStartValueName = "SteamEdgeHide";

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
    private MediaMiniPlayerOverlay? _mediaMiniPlayerOverlay;
    private MediaControlService? _mediaControlService;
    private LyricProviderService? _lyricProviderService;
    private DesktopLyricOverlay? _desktopLyricOverlay;
    private MessageNotificationWatcher? _notificationWatcher;
    private NotificationToastOverlay? _notificationOverlay;
    private volatile IReadOnlyList<NotificationTargetWindow> _notificationTargetsSnapshot = [];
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
        ThemeManager.ApplyApplicationTheme(_config.Personalization);

        _controller = new EdgeHideController(_config, _dispatcher, SaveConfigInternal);
        _trayActionService = new TrayIconActionService(_dispatcher);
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
        SystemTrayManager.HiddenStateChanged += () => _dispatcher.TryEnqueue(RefreshTrayStatusAndBadge);

        _trayIcon.SetVisible(true);
        RefreshTrayStatusAndBadge();
        InitializeMediaServices();
        InitializeNotificationHubServices();

        if (!_hotkeyManager.ApplyHotkeys(_config.Hotkeys, out var hkErrors) && hkErrors.Count > 0 && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification("快捷键冲突提示", string.Join("；", hkErrors), warning: true);
        }
        _hotkeyManager.ApplySlotHotkeys(
            _config.Bookmark.EnableSlotHotkeys,
            _config.Bookmark.SlotHotkeyModifiers,
            _config.Bookmark.EnableFullscreenSlotHotkeys,
            _config.Bookmark.FullscreenSlotHotkeyModifiers,
            _dispatcher,
            out _);

        _trayManager.Reconcile();
        SetupConfigWatcher();
        SetupCrossProcessSignals();
        EnsureAutoStartSilentArgument();

        if (Program.SilentLaunch)
        {
            // Keep WinUI 3 message loop alive in background without showing or flashing any window
            _mainWindow = new MainWindow(startHidden: true);
        }
        else
        {
            ShowMainWindow();
        }

        _ = GdiFontProvider.WarmupAsync(() => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            _controller?.InvalidateBookmarkRenderCaches();
            _notificationOverlay?.InvalidateAllSurfaces();
            _mediaMiniPlayerOverlay?.InvalidateRenderCache();
            _desktopLyricOverlay?.InvalidateRenderCache();
        }));

        _ = InitializeUpdateWorkflowAsync();
    }

    private async Task InitializeUpdateWorkflowAsync()
    {
        _ = Task.Run(UpdateService.CleanupStaleUpdateFiles);

        string? lastErr = UpdateService.ConsumeLastUpdateError();
        if (!string.IsNullOrWhiteSpace(lastErr) && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification("EdgeStudio 更新已回滚", $"已自动恢复旧版本：{lastErr}", warning: true);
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
                        $"发现新版本 {rel.TagName}",
                        "打开 EdgeStudio 主界面点击顶部版本徽章即可一键在线更新。");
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

        _config = AppConfig.Load();
        _config.HideTrayIcon = false;
        ThemeManager.ApplyApplicationTheme(_config.Personalization);
        _mainWindow?.ApplyCurrentTheme();
        _trayFlyout?.ApplyCurrentTheme();
        _secondaryTrayFlyout?.ApplyCurrentTheme();
        _mediaMiniPlayerOverlay?.ApplyTheme(_config.Personalization);
        _desktopLyricOverlay?.ApplySettings(_config.Bookmark, _config.Personalization);
        _notificationOverlay?.ApplyTheme(_config.Personalization);
        _notificationOverlay?.UpdateSettings(_config.NotificationHub);
        _notificationWatcher?.UpdateSettings(_config.NotificationHub);
        _controller.SyncWeChatOffscreenHideMode();
        _controller.UpdateConfig(_config);
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);
        _hotkeyManager.ApplyHotkeys(_config.Hotkeys, out _);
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
        _hotkeyManager.ApplySlotHotkeys(
            _config.Bookmark.EnableSlotHotkeys,
            _config.Bookmark.SlotHotkeyModifiers,
            _config.Bookmark.EnableFullscreenSlotHotkeys,
            _config.Bookmark.FullscreenSlotHotkeyModifiers,
            _dispatcher,
            out _);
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

    public bool IsAutoStartEnabled()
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

    public void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, writable: true);
            if (key != null)
            {
                if (enable)
                {
                    key.SetValue(AutoStartValueName, $"\"{AppConfig.AutoStartExecutablePath}\" --silent");
                    key.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
                }
                else
                {
                    key.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
                    key.DeleteValue(LegacyAutoStartValueName, throwOnMissingValue: false);
                }
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
        UiStateChanged?.Invoke();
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
                _trayIcon.ShowNotification(changed ? "贴边绑定已更新" : "贴边绑定提示", msg, warning: !changed);
                break;
            case HotkeyAction.ToggleDeepHideTray:
                _ = ToggleTrayDeepHideAsync();
                break;
            case HotkeyAction.TogglePinWindow:
                var (pinChanged, _, pinMsg) = _controller.TogglePinWindowUnderCursor();
                UiStateChanged?.Invoke();
                _trayIcon.ShowNotification(pinChanged ? "窗口置顶已更新" : "窗口置顶提示", pinMsg, warning: !pinChanged);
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

    public void RefreshTrayStatusAndBadge()
    {
        if (_trayIcon == null) return;
        var resident = SystemTrayManager.GetResidentMonitorSummary(_config.TrayDeepHide);
        if (!resident.Enabled)
        {
            _trayIcon.SetBadgeState(TrayBadgeState.None);
            _trayIcon.UpdateTooltip(_controller.GetStatusDescription());
            return;
        }

        if (resident.MissingDisplayNames.Count == 0)
        {
            _trayIcon.SetBadgeState(TrayBadgeState.AllReadyGreen);
            _trayIcon.UpdateTooltip($"全部 {resident.TotalExpected} 个常驻软件运行正常并已收纳");
        }
        else
        {
            _trayIcon.SetBadgeState(TrayBadgeState.MissingAmber);
            _trayIcon.UpdateTooltip($"未运行：{string.Join("、", resident.MissingDisplayNames)}");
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

    public void ShowMainWindow()
    {
        if (IsExiting) return;
        _secondaryTrayFlyout?.HideFlyout();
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
                "一键还原完成",
                "已还原全部贴边窗口、任务栏图标与深度隐藏的系统托盘图标（规则配置已保留）。");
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
        _desktopLyricOverlay = new DesktopLyricOverlay();

        _desktopLyricOverlay.PositionCommitted += (x, y) => _dispatcher.TryEnqueue(() =>
        {
            _config.Bookmark.DesktopLyricsX = x;
            _config.Bookmark.DesktopLyricsY = y;
            SaveConfigInternal();
        });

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
            _desktopLyricOverlay.UpdateLyric(lyricText, lyricSnap);
        }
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
            _controller.TryActivateNotificationTarget(msg.SourceHwnd, msg.ProcessName);
        });
        _notificationOverlay.CardMuteRequested += msg => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            if (_config.NotificationHub.AddMutedSender(msg.AppKey, msg.SenderName))
            {
                _config.NotificationHub.Normalize();
                SaveConfigInternal();
                _notificationWatcher?.UpdateSettings(_config.NotificationHub);
            }
        });

        RefreshNotificationTargetsSnapshot();

        _notificationWatcher = new MessageNotificationWatcher(() => _notificationTargetsSnapshot);
        _notificationWatcher.MessageReceived += msg => _dispatcher.TryEnqueue(() =>
        {
            if (IsExiting) return;
            _notificationOverlay?.PushNotification(msg);
        });
        _notificationWatcher.Start(_config.NotificationHub);
        _controller.SyncWeChatOffscreenHideMode();
    }

    public void SendTestNotification(NotificationHubSettings previewSettings)
    {
        if (IsExiting || _notificationOverlay == null) return;
        _notificationOverlay.ApplyTheme(_config.Personalization);
        _notificationOverlay.ShowTestNotifications(previewSettings);
    }
}
