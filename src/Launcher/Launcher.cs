using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using SteamEdgeHide;

internal static class Launcher
{
    [STAThread]
    private static void Main(string[] args)
    {
        string customState = TryGetArgValue(args, "--state");
        if (!string.IsNullOrEmpty(customState))
        {
            RuntimeStateStore.SetCustomStateFilePath(customState);
        }
        else
        {
            string customConfig = TryGetArgValue(args, "--config");
            if (!string.IsNullOrEmpty(customConfig))
            {
                string derivedState = RuntimeStateStore.BuildScopedStatePathForConfig(customConfig);
                if (!string.IsNullOrEmpty(derivedState))
                {
                    RuntimeStateStore.SetCustomStateFilePath(derivedState);
                }
            }
        }

        // 本地直通逃生：无需拉起 WinUI 3 主程序，毫秒级执行全部窗口/托盘/任务栏还原
        if (HasFlag(args, "--restore-all"))
        {
            WindowRestoreHelper.RestoreFromDiskSnapshot("LauncherCliRestoreAll", 0, false, true);
            return;
        }

        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string appDir = Path.Combine(baseDir, "app");
        string targetExe = Path.Combine(appDir, "EdgeStudio.exe");
        if (!File.Exists(targetExe))
        {
            return;
        }

        bool isQuitCommand = HasFlag(args, "--quit");
        string argStr = BuildArguments(args);

        var psi = new ProcessStartInfo
        {
            FileName = targetExe,
            Arguments = argStr,
            WorkingDirectory = appDir,
            UseShellExecute = false
        };

        Process child = null;
        try
        {
            child = Process.Start(psi);
        }
        catch
        {
            return;
        }

        if (child == null)
        {
            return;
        }

        using (child)
        {
            int childPid = child.Id;

            if (isQuitCommand)
            {
                child.WaitForExit(5000);
                return;
            }

            // 内核态阻塞等待主进程结束（0% CPU，极低内存常驻）
            child.WaitForExit();

            RuntimeStateSnapshot snap;
            if (!RuntimeStateStore.TryLoad(out snap))
            {
                return;
            }

            // 严格防误伤校验：仅当快照宿主 PID 与当前守护的子进程 PID 一致且该进程已死亡时才执行崩溃拉回
            if (snap.HostPid == childPid && !RuntimeStateStore.IsProcessAlive(childPid))
            {
                WindowRestoreHelper.RestoreFromDiskSnapshot("LauncherWatchdog", childPid, true, true);
            }
        }
    }

    private static bool HasFlag(string[] args, string flag)
    {
        if (args == null) return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string TryGetArgValue(string[] args, string flag)
    {
        if (args == null) return string.Empty;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1] ?? string.Empty;
            }
        }
        return string.Empty;
    }

    private static string BuildArguments(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            return string.Empty;
        }
        var sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            string a = args[i] ?? string.Empty;
            sb.Append('"');
            int backslashes = 0;
            for (int j = 0; j < a.Length; j++)
            {
                char ch = a[j];
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(ch);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
        }
        return sb.ToString();
    }
}
