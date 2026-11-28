using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

internal static class Launcher
{
    [STAThread]
    private static void Main(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string targetExe = Path.Combine(baseDir, "app", "SteamEdgeHide.exe");
        if (!File.Exists(targetExe)) return;

        string argStr = string.Join(" ", args.Select(a => "\"" + a.Replace("\"", "\\\"") + "\""));
        var psi = new ProcessStartInfo
        {
            FileName = targetExe,
            Arguments = argStr,
            WorkingDirectory = Path.Combine(baseDir, "app"),
            UseShellExecute = true
        };
        Process.Start(psi);
    }
}
