using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace SteamEdgeHide
{
    [DataContract]
    public sealed class HiddenWindowRecord
    {
        [DataMember(Name = "hwnd", Order = 1)]
        public long Hwnd { get; set; }

        [DataMember(Name = "pid", Order = 2)]
        public uint Pid { get; set; }

        [DataMember(Name = "processName", Order = 3)]
        public string ProcessName { get; set; }

        public HiddenWindowRecord()
        {
            ProcessName = string.Empty;
        }

        [DataMember(Name = "restoreLeft", Order = 4)]
        public int RestoreLeft { get; set; }

        [DataMember(Name = "restoreTop", Order = 5)]
        public int RestoreTop { get; set; }

        [DataMember(Name = "restoreRight", Order = 6)]
        public int RestoreRight { get; set; }

        [DataMember(Name = "restoreBottom", Order = 7)]
        public int RestoreBottom { get; set; }

        [DataMember(Name = "wasTaskbarHidden", Order = 8)]
        public bool WasTaskbarHidden { get; set; }

        [DataMember(Name = "wasEdgeHidden", Order = 9)]
        public bool WasEdgeHidden { get; set; }

        [DataMember(Name = "wasHiddenForFullscreen", Order = 10)]
        public bool WasHiddenForFullscreen { get; set; }

        [DataMember(Name = "wasTopMostApplied", Order = 11)]
        public bool WasTopMostApplied { get; set; }

        [DataMember(Name = "isHiddenByEdgeStudio", Order = 12)]
        public bool IsHiddenByEdgeStudio { get; set; }

        [DataMember(Name = "hadLayeredBeforeHide", Order = 13, EmitDefaultValue = false)]
        public bool HadLayeredBeforeHide { get; set; }

        [DataMember(Name = "wasOffscreenKeepAlive", Order = 14, EmitDefaultValue = false)]
        public bool WasOffscreenKeepAlive { get; set; }
    }

    [DataContract]
    public sealed class HiddenTrayIconRecord
    {
        [DataMember(Name = "hwnd", Order = 1)]
        public long Hwnd { get; set; }

        [DataMember(Name = "uId", Order = 2)]
        public uint UId { get; set; }

        [DataMember(Name = "guid", Order = 3)]
        public string Guid { get; set; }

        [DataMember(Name = "pid", Order = 4)]
        public uint Pid { get; set; }

        [DataMember(Name = "processName", Order = 5)]
        public string ProcessName { get; set; }

        public HiddenTrayIconRecord()
        {
            Guid = string.Empty;
            ProcessName = string.Empty;
        }

        [DataMember(Name = "isWin11Mode", Order = 6)]
        public bool IsWin11Mode { get; set; }

        [DataMember(Name = "viaToolbar", Order = 7)]
        public bool ViaToolbar { get; set; }

        [DataMember(Name = "toolbarHwnd", Order = 8)]
        public long ToolbarHwnd { get; set; }

        [DataMember(Name = "commandId", Order = 9)]
        public int CommandId { get; set; }
    }

    [DataContract]
    public sealed class RuntimeStateSnapshot
    {
        [DataMember(Name = "hostPid", Order = 1)]
        public int HostPid { get; set; }

        [DataMember(Name = "updatedAtUtc", Order = 2)]
        public string UpdatedAtUtc { get; set; }

        [DataMember(Name = "hiddenWindows", Order = 3)]
        public List<HiddenWindowRecord> HiddenWindows { get; set; }

        [DataMember(Name = "hiddenTrayIcons", Order = 4)]
        public List<HiddenTrayIconRecord> HiddenTrayIcons { get; set; }

        [DataMember(Name = "hiddenSystemTaskbars", Order = 5)]
        public List<long> HiddenSystemTaskbars { get; set; }

        public RuntimeStateSnapshot()
        {
            UpdatedAtUtc = string.Empty;
            HiddenWindows = new List<HiddenWindowRecord>();
            HiddenTrayIcons = new List<HiddenTrayIconRecord>();
            HiddenSystemTaskbars = new List<long>();
        }
    }

    public static class RuntimeStateStore
    {
        private const uint MOVEFILE_REPLACE_EXISTING = 0x00000001;
        private const uint MOVEFILE_WRITE_THROUGH = 0x00000008;
        private const int MaxCrashLogBytes = 64 * 1024;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

        private static readonly object s_stateLock = new object();
        private static readonly object s_fileLock = new object();
        private static readonly DataContractJsonSerializer s_serializer = new DataContractJsonSerializer(typeof(RuntimeStateSnapshot));
        private static readonly int s_currentPid = Process.GetCurrentProcess().Id;
        private static string s_customStateFilePath = string.Empty;
        private static List<HiddenWindowRecord> s_windows = new List<HiddenWindowRecord>();
        private static List<HiddenTrayIconRecord> s_trayIcons = new List<HiddenTrayIconRecord>();
        private static List<long> s_systemTaskbars = new List<long>();
        private static string s_lastPayloadSignature = string.Empty;
        private static long s_flushVersion = 0;
        private static int s_flushScheduled = 0;

        public static string StateFilePath
        {
            get
            {
                if (!string.IsNullOrEmpty(s_customStateFilePath))
                {
                    return s_customStateFilePath;
                }
                return Path.Combine(ResolveDefaultStateDirectory(), "runtime_state.json");
            }
        }

        private static string ResolveDefaultStateDirectory()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? string.Empty;
                string trimmed = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (trimmed.Length == 2 && trimmed[1] == ':')
                {
                    trimmed = trimmed + Path.DirectorySeparatorChar;
                }

                string rootDir = trimmed;
                if (string.Equals(Path.GetFileName(trimmed), "app", StringComparison.OrdinalIgnoreCase) &&
                    !Directory.Exists(Path.Combine(trimmed, "app")))
                {
                    string parent = Path.GetDirectoryName(trimmed) ?? string.Empty;
                    if (!string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, "EdgeStudio.exe")))
                    {
                        rootDir = parent;
                    }
                }

                if (!string.IsNullOrEmpty(rootDir) && File.Exists(Path.Combine(rootDir, "portable.flag")))
                {
                    return rootDir;
                }
            }
            catch
            {
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "EdgeStudio");
        }

        public static string BuildScopedStatePathForConfig(string configFilePath)
        {
            if (string.IsNullOrEmpty(configFilePath))
            {
                return string.Empty;
            }
            try
            {
                string full = Path.GetFullPath(configFilePath.Trim());
                string norm = full.TrimEnd('\\', '/').ToUpperInvariant();
                uint hash = 2166136261u;
                for (int i = 0; i < norm.Length; i++)
                {
                    hash ^= norm[i];
                    hash *= 16777619u;
                }
                string dir = Path.GetDirectoryName(full) ?? string.Empty;
                if (string.IsNullOrEmpty(dir))
                {
                    dir = ResolveDefaultStateDirectory();
                }
                return Path.Combine(dir, string.Format("runtime_state_{0}.json", hash.ToString("X8")));
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string CrashLogFilePath
        {
            get
            {
                string dir = Path.GetDirectoryName(StateFilePath) ?? string.Empty;
                if (string.IsNullOrEmpty(dir))
                {
                    dir = AppDomain.CurrentDomain.BaseDirectory;
                }
                return Path.Combine(dir, "crash_recovery.log");
            }
        }

        public static void SetCustomStateFilePath(string path)
        {
            lock (s_stateLock)
            {
                lock (s_fileLock)
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        s_customStateFilePath = Path.GetFullPath(path);
                    }
                    else
                    {
                        s_customStateFilePath = string.Empty;
                    }
                    s_lastPayloadSignature = string.Empty;
                }
            }
        }

        public static void UpdateWindows(List<HiddenWindowRecord> windows, List<long> hiddenSystemTaskbars)
        {
            lock (s_stateLock)
            {
                s_windows = windows != null ? new List<HiddenWindowRecord>(windows) : new List<HiddenWindowRecord>();
                s_systemTaskbars = hiddenSystemTaskbars != null ? new List<long>(hiddenSystemTaskbars) : new List<long>();
                s_flushVersion++;
            }
            ScheduleBackgroundFlush();
        }

        public static void UpdateTrayIcons(List<HiddenTrayIconRecord> icons)
        {
            lock (s_stateLock)
            {
                s_trayIcons = icons != null ? new List<HiddenTrayIconRecord>(icons) : new List<HiddenTrayIconRecord>();
                s_flushVersion++;
            }
            ScheduleBackgroundFlush();
        }

        private static void ScheduleBackgroundFlush()
        {
            if (Interlocked.CompareExchange(ref s_flushScheduled, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(delegate { DrainBackgroundFlush(); });
            }
        }

        private static void DrainBackgroundFlush()
        {
            while (true)
            {
                long ver;
                string target;
                List<HiddenWindowRecord> windowsCopy;
                List<HiddenTrayIconRecord> traysCopy;
                List<long> taskbarsCopy;

                lock (s_stateLock)
                {
                    ver = s_flushVersion;
                    target = StateFilePath;
                    windowsCopy = new List<HiddenWindowRecord>(s_windows);
                    traysCopy = new List<HiddenTrayIconRecord>(s_trayIcons);
                    taskbarsCopy = new List<long>(s_systemTaskbars);
                }

                lock (s_fileLock)
                {
                    FlushSnapshotLocked(target, windowsCopy, traysCopy, taskbarsCopy);
                }

                long latestVer;
                lock (s_stateLock)
                {
                    latestVer = s_flushVersion;
                }
                if (latestVer != ver)
                {
                    continue;
                }

                Interlocked.Exchange(ref s_flushScheduled, 0);

                lock (s_stateLock)
                {
                    if (s_flushVersion != ver && Interlocked.CompareExchange(ref s_flushScheduled, 1, 0) == 0)
                    {
                        continue;
                    }
                }
                break;
            }
        }

        public static bool TryLoad(out RuntimeStateSnapshot snapshot)
        {
            return TryLoad(string.Empty, out snapshot);
        }

        public static bool TryLoad(string path, out RuntimeStateSnapshot snapshot)
        {
            snapshot = new RuntimeStateSnapshot();
            string target = string.IsNullOrEmpty(path) ? StateFilePath : path;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!File.Exists(target))
                    {
                        return false;
                    }
                    byte[] bytes = File.ReadAllBytes(target);
                    if (bytes == null || bytes.Length == 0)
                    {
                        return false;
                    }
                    var serializer = new DataContractJsonSerializer(typeof(RuntimeStateSnapshot));
                    using (var ms = new MemoryStream(bytes))
                    {
                        var obj = serializer.ReadObject(ms);
                        if (!(obj is RuntimeStateSnapshot))
                        {
                            return false;
                        }
                        var parsed = (RuntimeStateSnapshot)obj;
                        if (parsed.HiddenWindows == null) parsed.HiddenWindows = new List<HiddenWindowRecord>();
                        if (parsed.HiddenTrayIcons == null) parsed.HiddenTrayIcons = new List<HiddenTrayIconRecord>();
                        if (parsed.HiddenSystemTaskbars == null) parsed.HiddenSystemTaskbars = new List<long>();
                        if (parsed.UpdatedAtUtc == null) parsed.UpdatedAtUtc = string.Empty;
                        snapshot = parsed;
                        return true;
                    }
                }
                catch (IOException)
                {
                    if (attempt < 2)
                    {
                        System.Threading.Thread.Sleep(15);
                        continue;
                    }
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt < 2)
                    {
                        System.Threading.Thread.Sleep(15);
                        continue;
                    }
                    return false;
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        public static void Clear()
        {
            Clear(string.Empty);
        }

        public static void Clear(string path)
        {
            lock (s_stateLock)
            {
                s_windows.Clear();
                s_trayIcons.Clear();
                s_systemTaskbars.Clear();
                s_flushVersion++;
            }
            lock (s_fileLock)
            {
                s_lastPayloadSignature = string.Empty;
                string target = string.IsNullOrEmpty(path) ? StateFilePath : path;
                TryDeleteFile(target);
                TryDeleteFile(target + ".tmp");
            }
        }

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0)
            {
                return false;
            }
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return !p.HasExited;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Win32Exception)
            {
                // AccessDenied 等权限受限场景保守视为存活，避免误伤高权限进程
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void AppendRecoveryLog(string message)
        {
            try
            {
                string logPath = CrashLogFilePath;
                string dir = Path.GetDirectoryName(logPath) ?? string.Empty;
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                lock (s_fileLock)
                {
                    if (File.Exists(logPath))
                    {
                        var info = new FileInfo(logPath);
                        if (info.Length > MaxCrashLogBytes)
                        {
                            string existing = File.ReadAllText(logPath, Encoding.UTF8);
                            int half = existing.Length / 2;
                            int nextLine = existing.IndexOf('\n', half);
                            string trimmed = nextLine >= 0 && nextLine + 1 < existing.Length
                                ? existing.Substring(nextLine + 1)
                                : existing.Substring(half);
                            File.WriteAllText(logPath, trimmed, new UTF8Encoding(false));
                        }
                    }

                    string line = string.Format(
                        "[{0} | UTC {1}] {2}{3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                        DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                        message ?? string.Empty,
                        Environment.NewLine);
                    File.AppendAllText(logPath, line, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        private static void FlushSnapshotLocked(
            string target,
            List<HiddenWindowRecord> windows,
            List<HiddenTrayIconRecord> trays,
            List<long> taskbars)
        {
            if (windows.Count == 0 && trays.Count == 0 && taskbars.Count == 0)
            {
                if (!string.IsNullOrEmpty(s_lastPayloadSignature) || File.Exists(target))
                {
                    s_lastPayloadSignature = string.Empty;
                    TryDeleteFile(target);
                    TryDeleteFile(target + ".tmp");
                }
                return;
            }

            try
            {
                var bodyOnly = new RuntimeStateSnapshot
                {
                    HostPid = s_currentPid,
                    UpdatedAtUtc = string.Empty,
                    HiddenWindows = windows,
                    HiddenTrayIcons = trays,
                    HiddenSystemTaskbars = taskbars
                };

                string signature = SerializeToJsonString(bodyOnly);
                if (string.Equals(signature, s_lastPayloadSignature, StringComparison.Ordinal) && File.Exists(target))
                {
                    return;
                }

                bodyOnly.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
                string fullJson = SerializeToJsonString(bodyOnly);

                string dir = Path.GetDirectoryName(target) ?? string.Empty;
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmp = target + ".tmp";
                File.WriteAllText(tmp, fullJson, new UTF8Encoding(false));
                if (!MoveFileExW(tmp, target, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
                {
                    File.Copy(tmp, target, true);
                    TryDeleteFile(tmp);
                }
                s_lastPayloadSignature = signature;
            }
            catch
            {
            }
        }

        private static string SerializeToJsonString(RuntimeStateSnapshot snap)
        {
            using (var ms = new MemoryStream())
            {
                s_serializer.WriteObject(ms, snap);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
