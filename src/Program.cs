using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace SteamEdgeHide;

internal static class Program
{
    private const string MutexName = @"Local\EdgeStudio_SingleInstance_Mutex";
    private const string ShowTrayEventName = @"Local\EdgeStudio_ShowTray_Event";
    private const string QuitEventName = @"Local\EdgeStudio_Quit_Event";

    private static Mutex? s_singleInstanceMutex;

    public static EventWaitHandle? ShowSignal { get; private set; }
    public static EventWaitHandle? QuitSignal { get; private set; }
    public static bool ForceShowTray { get; private set; }
    public static bool ForceHideTray { get; private set; }
    public static bool SilentLaunch { get; private set; }
    public static string? DiagLogPath { get; private set; }

    public static void AppendDiagLog(string message)
    {
        string? path = DiagLogPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    public static void ReleaseSingleInstanceMutex()
    {
        try
        {
            s_singleInstanceMutex?.ReleaseMutex();
        }
        catch { }
        try
        {
            s_singleInstanceMutex?.Dispose();
        }
        catch { }
        s_singleInstanceMutex = null;
        try { ShowSignal?.Dispose(); } catch { }
        ShowSignal = null;
        try { QuitSignal?.Dispose(); } catch { }
        QuitSignal = null;
    }

    private static string NormalizeScopePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        try
        {
            return Path.GetFullPath(raw.Trim()).TrimEnd('\\', '/').ToUpperInvariant();
        }
        catch
        {
            return raw.Trim().ToUpperInvariant();
        }
    }

    private static string? TryGetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string? customConfig = TryGetArgValue(args, "--config");
        if (!string.IsNullOrWhiteSpace(customConfig))
        {
            AppConfig.SetCustomConfigFilePath(customConfig);
        }

        string? customState = TryGetArgValue(args, "--state");
        if (!string.IsNullOrWhiteSpace(customState))
        {
            RuntimeStateStore.SetCustomStateFilePath(customState);
        }

        string? diagLog = TryGetArgValue(args, "--diag-log");
        if (!string.IsNullOrWhiteSpace(diagLog))
        {
            DiagLogPath = Path.GetFullPath(diagLog);
        }

        string? selfTestOut = TryGetArgValue(args, "--selftest-silent-dock");
        if (!string.IsNullOrWhiteSpace(selfTestOut))
        {
            int exitCode = RunSilentDockSelfTest(selfTestOut);
            Environment.Exit(exitCode);
            return;
        }

        if (args.Any(a => a.Equals("--restore-all", StringComparison.OrdinalIgnoreCase)))
        {
            WindowRestoreHelper.RestoreFromDiskSnapshot("CliRestoreAll", 0, false, true);
            return;
        }

        bool wantQuit = args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase));
        ForceShowTray = args.Any(a => a.Equals("--show-tray", StringComparison.OrdinalIgnoreCase));
        ForceHideTray = args.Any(a => a.Equals("--hide-tray", StringComparison.OrdinalIgnoreCase));
        SilentLaunch = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        string scopeSuffix = string.Empty;
        if (!string.IsNullOrWhiteSpace(customConfig) || !string.IsNullOrWhiteSpace(customState))
        {
            string seed = NormalizeScopePath(customConfig) + "|" + NormalizeScopePath(customState);
            uint hash = 2166136261u;
            foreach (char ch in seed)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            scopeSuffix = "_" + hash.ToString("X8");
        }

        ShowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowTrayEventName + scopeSuffix);
        QuitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName + scopeSuffix);
        s_singleInstanceMutex = new Mutex(true, MutexName + scopeSuffix, out bool createdNew);

        if (!createdNew)
        {
            if (wantQuit)
            {
                QuitSignal.Set();
            }
            else if (!SilentLaunch)
            {
                ShowSignal.Set();
            }
            s_singleInstanceMutex.Dispose();
            s_singleInstanceMutex = null;
            try { ShowSignal.Dispose(); } catch { }
            ShowSignal = null;
            try { QuitSignal.Dispose(); } catch { }
            QuitSignal = null;
            return;
        }

        if (wantQuit)
        {
            ReleaseSingleInstanceMutex();
            return;
        }

        // 启动自愈：若上次异常/断电残留了快照且原宿主进程已死亡，在初始化窗口前同步还原
        if (RuntimeStateStore.TryLoad(out var staleSnap) &&
            !RuntimeStateStore.IsProcessAlive(staleSnap.HostPid))
        {
            WindowRestoreHelper.RestoreFromDiskSnapshot(
                "StartupSelfHeal",
                staleSnap.HostPid,
                requireHostDead: true,
                clearAfter: true);
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var app = new App();
        });

        ReleaseSingleInstanceMutex();
    }

    private static int RunSilentDockSelfTest(string outPath)
    {
        var lines = new List<string>();
        bool allPass = true;
        var dqController = Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
        try
        {
            var dq = dqController.DispatcherQueue;
            // Case 1: 显式 TargetHwnd == IntPtr.Zero + SlotState == TrayResident 直接渲染 MiniDock + 图标提取
            using (var bm = new EdgeBookmarkManager())
            {
                IntPtr mon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var style = new BookmarkStyleSettings { ShapeStyle = BookmarkShapeStyle.MiniDock, ShowIcon = true, ShowName = false };
                string notepadExe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                var reqs = new List<BookmarkRenderRequest>
                {
                    new(
                        TargetHwnd: IntPtr.Zero,
                        Pid: 0,
                        ProcessName: "notepad",
                        AppName: "Notepad ZeroHwnd",
                        Edge: DockEdge.Top,
                        WindowRect: new NativeMethods.RECT { Left = 200, Top = 100, Right = 900, Bottom = 700 },
                        MonitorHandle: mon,
                        Style: style,
                        RuleId: "test-zero-hwnd",
                        RuleOrder: 0,
                        SlotState: BookmarkSlotState.TrayResident,
                        ExePath: notepadExe)
                };
                bm.SyncBookmarks(reqs, new PersonalizationSettings(), new BookmarkGlobalSettings(), isPaused: false, IntPtr.Zero, isBookmarkTopmost: true);
                var snaps = bm.GetMiniDockDebugSnapshot();
                bool c1 = snaps.Count == 1 && snaps[0].IsShown && snaps[0].Slots.Count == 1 &&
                          snaps[0].Slots[0].TargetHwnd == 0 && snaps[0].Slots[0].HasVisual;
                lines.Add($"CASE1_ZERO_HWND_TRAY_RESIDENT={(c1 ? "PASS" : "FAIL")} docks={snaps.Count} shown={(snaps.Count > 0 && snaps[0].IsShown)} slots={(snaps.Count > 0 ? snaps[0].Slots.Count : 0)} hasVisual={(snaps.Count > 0 && snaps[0].Slots.Count > 0 && snaps[0].Slots[0].HasVisual)}");
                if (!c1) allPass = false;
            }

            // Case 2 & 3: 真实 EdgeHideController 发现无可见窗后台进程 + 本机 GeminiAppLauncher 伴生进程
            var cfg = new AppConfig();
            cfg.Normalize();
            cfg.Targets.Clear();

            string? headlessProcName = Environment.GetEnvironmentVariable("EDGESTUDIO_TEST_HEADLESS_PROC");
            if (!string.IsNullOrWhiteSpace(headlessProcName))
            {
                cfg.Targets.Add(new BindTargetRule
                {
                    Id = "test-headless",
                    DisplayName = "Headless Test",
                    ProcessName = headlessProcName,
                    LastEdge = DockEdge.Top,
                    AutoRedock = true,
                    Enabled = true
                });
            }

            cfg.Targets.Add(new BindTargetRule
            {
                Id = "test-gemini",
                DisplayName = "Gemini",
                ProcessName = "Gemini",
                LastEdge = DockEdge.Top,
                AutoRedock = true,
                Enabled = true
            });

            using (var ctrl = new EdgeHideController(cfg, dq, () => { }))
            {
                var snaps = ctrl.RunSilentDiscoveryAndSyncForTest();
                var topDock = snaps.FirstOrDefault(d => d.Edge == DockEdge.Top);
                bool hasHeadless = string.IsNullOrWhiteSpace(headlessProcName) ||
                                   (topDock != null && topDock.Slots.Any(s => string.Equals(s.RuleId, "test-headless", StringComparison.OrdinalIgnoreCase)));
                var geminiSlot = topDock?.Slots.FirstOrDefault(s => string.Equals(s.RuleId, "test-gemini", StringComparison.OrdinalIgnoreCase));
                bool hasGemini = geminiSlot != null && geminiSlot.SlotState == BookmarkSlotState.TrayResident && geminiSlot.HasVisual;
                bool c2 = topDock != null && topDock.IsShown && hasHeadless;
                lines.Add($"CASE2_HEADLESS_PROCESS={(c2 ? "PASS" : "FAIL")} proc='{headlessProcName ?? ""}' topDockShown={(topDock?.IsShown ?? false)} slotCount={(topDock?.Slots.Count ?? 0)}");
                lines.Add($"CASE3_GEMINI_SILENT_OR_COMPANION={(hasGemini ? "PASS" : "FAIL")} found={(geminiSlot != null)} targetHwnd={(geminiSlot?.TargetHwnd ?? -1)} hasVisual={(geminiSlot?.HasVisual ?? false)} resolvedExe='{cfg.Targets.First(t => t.Id == "test-gemini").ExePath}'");
                if (!c2) allPass = false;
            }
        }
        catch (Exception ex)
        {
            allPass = false;
            lines.Add($"EXCEPTION={ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                string? dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(outPath, lines);
            }
            catch { }
        }
        return allPass ? 0 : 1;
    }
}
