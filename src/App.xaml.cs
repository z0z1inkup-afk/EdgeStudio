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
    private string _lastSelfSavedJson = string.Empty;
    private bool _isExiting;
    private string _notifiedUpdateVersion = string.Empty;

    private MainWindow? _mainWindow;
    private TrayFlyoutWindow? _trayFlyout;
    public bool IsModalDialogOpen { get; set; }

    public AppConfig Config => _config;
    public EdgeHideController Controller => _controller;
    public HotkeyManager Hotkeys => _hotkeyManager;
    public SystemTrayManager TrayManager => _trayManager;
    public UpdateService Updater { get; } = new();
    public UpdateCheckResult? LatestUpdateResult { get; private set; }
    public bool IsExiting => _isExiting;

    public event Action? UiStateChanged;
    public event Action<UpdateCheckResult?>? UpdateStatusChanged;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            SystemTrayManager.RestoreAllStatic();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            SystemTrayManager.RestoreAllStatic();
        };

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _config = AppConfig.Load();
        _config.HideTrayIcon = false;
        ThemeManager.ApplyApplicationTheme(_config.Personalization);

        _controller = new EdgeHideController(_config, _dispatcher, SaveConfigInternal);
        _controller.StateChanged += () =>
        {
            _trayIcon?.UpdateTooltip(_controller.GetStatusDescription());
            UiStateChanged?.Invoke();
        };

        _desktopDblClickWatcher = new DesktopDoubleClickWatcher(_dispatcher);
        _desktopDblClickWatcher.DesktopBlankDoubleClicked += () => _controller.HandleDesktopDoubleClick();
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);

        _hotkeyManager = new HotkeyManager();
        _hotkeyManager.HotkeyPressed += action => _dispatcher.TryEnqueue(() => OnHotkeyPressed(action));
        _hotkeyManager.SessionEnding += () =>
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            _controller.RestoreAllWindows(removeTopMost: true, keepPinned: false);
            _trayManager.RestoreAll();
        };

        _trayManager = new SystemTrayManager(_dispatcher, () => _config.TrayDeepHide);
        _trayIcon = new NativeTrayIcon();
        _trayIcon.OpenMainRequested += () => _dispatcher.TryEnqueue(() =>
        {
            _trayFlyout?.HideFlyout();
            ShowMainWindow();
        });
        _trayIcon.ContextMenuRequested += (x, y) => _dispatcher.TryEnqueue(() => ShowTrayFlyoutAt(x, y));

        _trayIcon.SetVisible(true);
        _trayIcon.UpdateTooltip(_controller.GetStatusDescription());

        if (!_hotkeyManager.ApplyHotkeys(_config.Hotkeys, out var hkErrors) && hkErrors.Count > 0 && _trayIcon.IsVisible)
        {
            _trayIcon.ShowNotification("快捷键冲突提示", string.Join("；", hkErrors), warning: true);
        }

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
        if (_isExiting) return;

        try
        {
            var result = await Updater.CheckForUpdateAsync();
            if (_isExiting) return;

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
            Directory.CreateDirectory(AppConfig.ConfigDir);
            _configWatcher = new FileSystemWatcher(AppConfig.ConfigDir, Path.GetFileName(AppConfig.ConfigFilePath))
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
            ThreadPool.RegisterWaitForSingleObject(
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
            ThreadPool.RegisterWaitForSingleObject(
                Program.QuitSignal,
                (_, _) => _dispatcher.TryEnqueue(ExitCleanly),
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
        _controller.UpdateConfig(_config);
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);
        _hotkeyManager.ApplyHotkeys(_config.Hotkeys, out _);
        _trayManager.Reconcile();
        _trayIcon.SetVisible(true);
        UiStateChanged?.Invoke();
    }

    public void ApplyThemeSettings(PersonalizationSettings settings)
    {
        ThemeManager.ApplyApplicationTheme(settings);
        _mainWindow?.ApplyCurrentTheme();
        _trayFlyout?.ApplyCurrentTheme();
        _controller.UpdateConfig(_config);
        UiStateChanged?.Invoke();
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
        _desktopDblClickWatcher.SetEnabled(_config.DesktopDoubleClick.Enabled);
        UiStateChanged?.Invoke();
    }

    public void ToggleFavoritePreference(string? key)
    {
        if (!PreferenceKeys.IsValid(key)) return;
        string canonical = PreferenceKeys.DefaultMainOrder.First(
            k => string.Equals(k, key!.Trim(), StringComparison.OrdinalIgnoreCase));

        int existingIdx = _config.FavoritePreferences.FindIndex(
            k => string.Equals(k, canonical, StringComparison.OrdinalIgnoreCase));

        if (existingIdx >= 0)
        {
            _config.FavoritePreferences.RemoveAt(existingIdx);
        }
        else
        {
            _config.FavoritePreferences.Add(canonical);
        }

        SaveConfigInternal();
        UiStateChanged?.Invoke();
    }

    public bool IsPreferenceFavorite(string key) =>
        _config.FavoritePreferences.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    public void SetDesktopDoubleClickEnabled(bool enabled)
    {
        if (_config.DesktopDoubleClick.Enabled == enabled) return;
        _config.DesktopDoubleClick.Enabled = enabled;
        SaveConfigInternal();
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

    public void SetEdgeBookmarkEnabled(bool enabled)
    {
        if (_config.Bookmark.Enabled == enabled) return;
        _config.Bookmark.Enabled = enabled;
        SaveConfigInternal();
        _controller.UpdateConfig(_config);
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
        }
    }

    public Task ToggleTrayDeepHideAsync() => SetTrayDeepHideAsync(!_config.TrayDeepHide.Enabled);

    /// <summary>开启 / 关闭托盘图标深度隐藏；关闭且已启用验证保护时，必须先通过密码或手势验证。</summary>
    public async Task SetTrayDeepHideAsync(bool enable)
    {
        if (_isExiting) return;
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
        if (_isExiting) return;
        _trayFlyout ??= new TrayFlyoutWindow();
        _trayFlyout.ToggleOrShowAt(screenX, screenY);
    }

    public void ShowMainWindow()
    {
        if (_isExiting) return;
        _trayFlyout?.HideFlyout();

        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow();
        }
        _mainWindow.ShowAndActivate();
    }

    /// <summary>快捷唤出或隐藏 EdgeStudio 主界面（隐藏/最小化/非前台时唤醒置前，已在前台时隐藏回后台）。</summary>
    public void ToggleMainWindowVisibility()
    {
        if (_isExiting) return;
        _trayFlyout?.HideFlyout();

        if (_mainWindow != null && _mainWindow.IsVisibleAndForeground)
        {
            _mainWindow.HideToTray();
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

    public async void OpenDesktopDblDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenDesktopDblDialogAsync();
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

    public async void OpenGlobalSpacingDialogFromTray()
    {
        ShowMainWindow();
        if (_mainWindow != null)
        {
            await _mainWindow.OpenGlobalSpacingDialogAsync();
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

    public void ExitCleanly()
    {
        if (_isExiting) return;
        _isExiting = true;

        _reloadDebounceTimer?.Stop();
        _configWatcher?.Dispose();
        _desktopDblClickWatcher.Dispose();
        _hotkeyManager.Dispose();
        _controller.Dispose();
        _trayManager.Dispose();
        _trayIcon.Dispose();
        AppIconColorExtractor.ClearCache();

        if (_trayFlyout != null)
        {
            _trayFlyout.CloseForReal();
            _trayFlyout = null;
        }

        if (_mainWindow != null)
        {
            _mainWindow.CloseForReal();
            _mainWindow = null;
        }

        Exit();
        Environment.Exit(0);
    }
}
