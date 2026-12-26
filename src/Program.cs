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
        else if (!string.IsNullOrWhiteSpace(customConfig))
        {
            string derivedState = RuntimeStateStore.BuildScopedStatePathForConfig(customConfig);
            if (!string.IsNullOrWhiteSpace(derivedState))
            {
                RuntimeStateStore.SetCustomStateFilePath(derivedState);
            }
        }

        string? diagLog = TryGetArgValue(args, "--diag-log");
        if (!string.IsNullOrWhiteSpace(diagLog))
        {
            DiagLogPath = Path.GetFullPath(diagLog);
        }

        string? waitPidRaw = TryGetArgValue(args, "--wait-for-pid");
        if (int.TryParse(waitPidRaw, out int waitPid) && waitPid > 0)
        {
            try
            {
                using var oldProc = System.Diagnostics.Process.GetProcessById(waitPid);
                oldProc.WaitForExit(5000);
                Thread.Sleep(120);
            }
            catch
            {
                // Old instance already exited
            }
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
}
