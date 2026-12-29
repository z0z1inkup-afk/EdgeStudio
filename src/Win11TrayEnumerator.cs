using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SteamEdgeHide;

/// <summary>
/// Windows 11 (22H2+ Build &gt;= 22621) 系统托盘图标枚举器：
/// 1. 严格遵循 WinUI 3 / .NET 10 COM 红线，通过原生 VTable 调用 IUIAutomation 遍历 XAML 任务栏外显区与折叠区；
/// 2. 结合 HKCU\Control Panel\NotifyIconSettings、运行中进程顶层及 HWND_MESSAGE 窗口枚举定位候选句柄与 uID；
/// 3. 100% 使用纯只读的 Shell_NotifyIconGetRect（零副作用、严禁发送 NIM_MODIFY）锁定有效 (hWnd, uID)，兼容 MyDockFinder 等托盘 Hook 软件。
/// </summary>
public sealed class Win11TrayEnumerator : ITrayIconEnumerator
{
    private const int TreeScopeDescendants = 4;
    private const int UiaControlTypePropertyId = 30003;
    private const int UiaButtonControlTypeId = 50000;
    private const int CoInitMultiThreaded = 0;
    private const int CoInitApartmentThreaded = 2;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const int CoENotInitialized = unchecked((int)0x800401F0);
    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly ConcurrentDictionary<string, (string FileDesc, string ProdName)> s_versionInfoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<Guid, string> s_knownFolderCache = new();
    private static readonly HashSet<string> s_ignoredSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "conhost", "csrss", "dwm", "winlogon", "fontdrvhost",
        "sihost", "ctfmon", "dllhost", "RuntimeBroker", "SearchHost", "SearchApp",
        "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "LockApp",
        "ApplicationFrameHost", "SystemSettings", "WmiPrvSE", "backgroundTaskHost",
        "MsMpEng", "smartscreen", "CompPkgSrv", "WidgetService", "Widgets",
        "msedgewebview2", "Taskmgr", "audiodg", "spoolsv", "SearchIndexer",
        "AggregatorHost", "ShellHost"
    };

    // 高频 Tray uID 探测集（优先尝试注册表读取的精确 UID，未命中时再扫描常用值，含经典 MFC IDR_MAINFRAME=128 及传感器监控递增值 0..32）
    private static readonly uint[] CommonProbeUIds =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10,
        11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
        21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
        64, 100, 101, 102,
        128, 129, 130, 131, 132, 133, 134, 135,
        200, 1000, 1001, 1024, 1025, 1026,
        2000, 3000, 4096, 5000
    ];

    private static readonly uint[] ReadOnlyFallbackUIds = [0, 1, 128];

    private sealed record UiaTrayButton(string Name, string AutomationId, bool InOverflow);

    private sealed record RegistryTrayMeta(
        string ProcessName,
        string ExePath,
        string InitialTooltip,
        uint? UId,
        bool IsPromoted,
        Guid GuidItem);

    private sealed class ProcessWindowGroup
    {
        private bool _versionLoaded;
        private string _fileDescription = "";
        private string _productName = "";

        public required uint Pid { get; init; }
        public required string ProcessName { get; init; }
        public required string ExePath { get; init; }
        public string MainTitle { get; init; } = "";
        public List<IntPtr> Hwnds { get; } = [];

        public string FileDescription
        {
            get { EnsureVersionInfoLoaded(); return _fileDescription; }
        }

        public string ProductName
        {
            get { EnsureVersionInfoLoaded(); return _productName; }
        }

        private void EnsureVersionInfoLoaded()
        {
            if (_versionLoaded) return;
            _versionLoaded = true;
            if (string.IsNullOrWhiteSpace(ExePath)) return;

            if (s_versionInfoCache.TryGetValue(ExePath, out var cachedMeta))
            {
                _fileDescription = cachedMeta.FileDesc;
                _productName = cachedMeta.ProdName;
                return;
            }

            if (File.Exists(ExePath))
            {
                try
                {
                    var fvi = FileVersionInfo.GetVersionInfo(ExePath);
                    _fileDescription = fvi.FileDescription?.Trim() ?? "";
                    _productName = fvi.ProductName?.Trim() ?? "";
                }
                catch { }

                if (s_versionInfoCache.Count > 256)
                    s_versionInfoCache.Clear();
                s_versionInfoCache[ExePath] = (_fileDescription, _productName);
            }
        }
    }

    public IEnumerable<TrayIconInfo> GetTrayIcons(bool withIcons = true, IReadOnlySet<string>? processFilter = null)
    {
        var results = new List<TrayIconInfo>();
        var matchedKeys = new HashSet<(long Hwnd, uint UId)>();
        var matchedGuids = new HashSet<Guid>();

        // 1. 先纳入本程序已深度隐藏且窗口仍存活的图标（已隐藏图标的 Shell_NotifyIconGetRect 会返回 E_FAIL，优先合并快照防止从列表消失）
        foreach (var item in SystemTrayManager.GetHiddenEntriesSnapshot())
        {
            if (item.Entry.GuidItem != Guid.Empty && !matchedGuids.Add(item.Entry.GuidItem))
                continue;
            if (!matchedKeys.Add((item.Hwnd.ToInt64(), item.UId)))
                continue;
            if (processFilter != null && !processFilter.Contains(item.Entry.Proc))
                continue;

            int iw = 0, ih = 0;
            byte[]? bgra = null;
            if (withIcons)
            {
                SystemTrayManager.TryGetIconPixels(IntPtr.Zero, item.Entry.Pid, out iw, out ih, out bgra);
            }

            results.Add(new TrayIconInfo
            {
                ProcessName = item.Entry.Proc,
                DisplayText = string.IsNullOrWhiteSpace(item.Entry.DisplayText) ? item.Entry.Proc : item.Entry.DisplayText,
                Pid = item.Entry.Pid,
                OwnerHwnd = item.Hwnd,
                UId = item.UId,
                CommandId = item.Entry.Cmd,
                Toolbar = IntPtr.Zero,
                GuidItem = item.Entry.GuidItem,
                RealUId = item.Entry.RealUId,
                InOverflow = item.Entry.InOverflow,
                IsHidden = true,
                IconWidth = iw,
                IconHeight = ih,
                IconBgra = bgra
            });
        }

        // 2 & 3. 并行读取 Win11 NotifyIconSettings、运行中进程窗口集合与原生 VTable IUIAutomation 按钮
        var regTask = Task.Run(ReadNotifyIconSettings);
        var procTask = Task.Run(() => CollectRunningProcessWindows(processFilter));
        var uiaTask = Task.Run(ReadUiaTrayButtons);
        Task.WhenAll(regTask, procTask, uiaTask).GetAwaiter().GetResult();

        List<RegistryTrayMeta> regEntries = regTask.Result;
        Dictionary<uint, ProcessWindowGroup> procGroups = procTask.Result;
        List<UiaTrayButton> uiaButtons = uiaTask.Result;

        var regNonGuidUIdsByProc = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        var regExePathByProc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in regEntries)
        {
            if (r.GuidItem == Guid.Empty && r.UId.HasValue)
            {
                if (!regNonGuidUIdsByProc.TryGetValue(r.ProcessName, out var uidList))
                {
                    uidList = [];
                    regNonGuidUIdsByProc[r.ProcessName] = uidList;
                }
                if (!uidList.Contains(r.UId.Value))
                    uidList.Add(r.UId.Value);
            }

            if (!regExePathByProc.ContainsKey(r.ProcessName) &&
                !string.IsNullOrWhiteSpace(r.ExePath) &&
                File.Exists(r.ExePath))
            {
                regExePathByProc[r.ProcessName] = r.ExePath;
            }
        }

        if (procGroups.Count == 0)
            return results;

        var usedUiaIndices = new HashSet<int>();

        var byProcName = new Dictionary<string, List<ProcessWindowGroup>>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in procGroups.Values)
        {
            if (!byProcName.TryGetValue(grp.ProcessName, out var list))
            {
                list = [];
                byProcName[grp.ProcessName] = list;
            }
            list.Add(grp);
        }

        // 4. 第一轮：以 NotifyIconSettings 为线索精准试探运行中软件的 (hWnd, uID / GuidItem)
        var regByProc = regEntries
            .Where(r => processFilter == null || processFilter.Contains(r.ProcessName))
            .GroupBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase);

        foreach (var group in regByProc)
        {
            string procName = group.Key;
            if (!byProcName.TryGetValue(procName, out var runningGroups) || runningGroups.Count == 0)
                continue;

            var nonGuidRegUIds = new List<uint>();
            var candidateUIds = new List<uint>();
            var candidateGuids = new List<Guid>();
            var guidToRegUIds = new Dictionary<Guid, List<uint>>();
            bool allRegHaveGuid = true;
            foreach (var reg in group)
            {
                if (reg.GuidItem != Guid.Empty)
                {
                    if (!candidateGuids.Contains(reg.GuidItem))
                        candidateGuids.Add(reg.GuidItem);
                    if (reg.UId.HasValue)
                    {
                        if (!guidToRegUIds.TryGetValue(reg.GuidItem, out var uidList))
                        {
                            uidList = [];
                            guidToRegUIds[reg.GuidItem] = uidList;
                        }
                        if (!uidList.Contains(reg.UId.Value))
                            uidList.Add(reg.UId.Value);
                    }
                }
                else
                {
                    allRegHaveGuid = false;
                    if (reg.UId.HasValue && !nonGuidRegUIds.Contains(reg.UId.Value))
                        nonGuidRegUIds.Add(reg.UId.Value);
                }
            }
            foreach (uint u in nonGuidRegUIds)
            {
                if (!candidateUIds.Contains(u))
                    candidateUIds.Add(u);
            }
            foreach (uint u in CommonProbeUIds)
            {
                if (!candidateUIds.Contains(u))
                    candidateUIds.Add(u);
            }

            foreach (var pGroup in runningGroups)
            {
                var foundHits = ProbeProcessIcons(
                    pGroup,
                    candidateUIds,
                    candidateGuids,
                    matchedKeys,
                    matchedGuids,
                    guidToRegUIds,
                    skipCommonProbeIfGuidHit: allRegHaveGuid,
                    nonGuidRegUIds: nonGuidRegUIds);

                if (foundHits.Count == 0 &&
                    !(allRegHaveGuid && candidateGuids.Count > 0 && candidateGuids.All(matchedGuids.Contains)))
                {
                    List<IntPtr> childHwnds = CollectChildWindowsForGroup(pGroup, maxNewHwnds: 64);
                    if (childHwnds.Count > 0)
                    {
                        pGroup.Hwnds.AddRange(childHwnds);
                        foundHits = ProbeProcessIcons(
                            pGroup,
                            candidateUIds,
                            candidateGuids,
                            matchedKeys,
                            matchedGuids,
                            guidToRegUIds,
                            skipCommonProbeIfGuidHit: allRegHaveGuid,
                            nonGuidRegUIds: nonGuidRegUIds,
                            targetHwnds: childHwnds);
                    }
                }

                string effectiveExePath = !string.IsNullOrWhiteSpace(pGroup.ExePath)
                    ? pGroup.ExePath
                    : (group.Select(r => r.ExePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                        ?? (regExePathByProc.TryGetValue(pGroup.ProcessName, out var fallbackRegExe) ? fallbackRegExe : ""));

                foreach (var (hwnd, uid, guid, realUid) in foundHits)
                {
                    matchedKeys.Add((hwnd.ToInt64(), uid));

                    // 尝试与 UIA 实时按钮匹配以获取最新 Tooltip 与所在区域
                    int uiaIdx = FindBestMatchingUiaIndex(uiaButtons, usedUiaIndices, pGroup, group.FirstOrDefault());
                    string display = string.Empty;
                    bool inOverflow = !group.Any(r => r.IsPromoted);

                    if (uiaIdx >= 0)
                    {
                        usedUiaIndices.Add(uiaIdx);
                        display = uiaButtons[uiaIdx].Name;
                        inOverflow = uiaButtons[uiaIdx].InOverflow;
                    }
                    else
                    {
                        display = group
                            .Select(r => r.InitialTooltip)
                            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
                            ?? (!string.IsNullOrWhiteSpace(pGroup.FileDescription) ? pGroup.FileDescription : pGroup.ProcessName);
                    }

                    display = CleanTip(display, pGroup.ProcessName);

                    int iw = 0, ih = 0;
                    byte[]? bgra = null;
                    if (withIcons)
                    {
                        if (string.IsNullOrWhiteSpace(effectiveExePath) ||
                            !SystemTrayManager.TryGetExeIconPixels(effectiveExePath, out iw, out ih, out bgra))
                        {
                            SystemTrayManager.TryGetIconPixels(IntPtr.Zero, pGroup.Pid, out iw, out ih, out bgra);
                        }
                    }

                    results.Add(new TrayIconInfo
                    {
                        ProcessName = pGroup.ProcessName,
                        DisplayText = display,
                        Pid = pGroup.Pid,
                        OwnerHwnd = hwnd,
                        UId = uid,
                        CommandId = 0,
                        Toolbar = IntPtr.Zero,
                        GuidItem = guid,
                        RealUId = realUid,
                        InOverflow = inOverflow,
                        IsHidden = false,
                        IconWidth = iw,
                        IconHeight = ih,
                        IconBgra = bgra,
                        ExePath = effectiveExePath
                    });
                }
            }
        }

        // 5. 第二轮：针对尚未被注册表命中的 UIA 实时按钮（例如刚启动的新软件），按名称反向匹配存活进程并探测 uID
        for (int i = 0; i < uiaButtons.Count; i++)
        {
            if (usedUiaIndices.Contains(i)) continue;
            var btn = uiaButtons[i];

            var rankedProcs = RankProcessesForUiaName(btn.Name, procGroups.Values);
            foreach (var pGroup in rankedProcs.Take(3))
            {
                IReadOnlyList<uint> secondRoundUIds = CommonProbeUIds;
                if (regNonGuidUIdsByProc.TryGetValue(pGroup.ProcessName, out var regUIds) && regUIds.Count > 0)
                {
                    var merged = new List<uint>(regUIds.Count + CommonProbeUIds.Length);
                    foreach (uint u in regUIds)
                    {
                        if (!merged.Contains(u)) merged.Add(u);
                    }
                    foreach (uint u in CommonProbeUIds)
                    {
                        if (!merged.Contains(u)) merged.Add(u);
                    }
                    secondRoundUIds = merged;
                }

                var foundHits = ProbeProcessIcons(pGroup, secondRoundUIds, [], matchedKeys, matchedGuids, stopAtFirstHit: true);
                if (foundHits.Count == 0) continue;

                var (hwnd, uid, guid, realUid) = foundHits[0];
                matchedKeys.Add((hwnd.ToInt64(), uid));
                usedUiaIndices.Add(i);

                string effectiveExePath = !string.IsNullOrWhiteSpace(pGroup.ExePath)
                    ? pGroup.ExePath
                    : (regExePathByProc.TryGetValue(pGroup.ProcessName, out var regExe) ? regExe : "");

                int iw = 0, ih = 0;
                byte[]? bgra = null;
                if (withIcons)
                {
                    if (string.IsNullOrWhiteSpace(effectiveExePath) ||
                        !SystemTrayManager.TryGetExeIconPixels(effectiveExePath, out iw, out ih, out bgra))
                    {
                        SystemTrayManager.TryGetIconPixels(IntPtr.Zero, pGroup.Pid, out iw, out ih, out bgra);
                    }
                }

                results.Add(new TrayIconInfo
                {
                    ProcessName = pGroup.ProcessName,
                    DisplayText = CleanTip(btn.Name, pGroup.ProcessName),
                    Pid = pGroup.Pid,
                    OwnerHwnd = hwnd,
                    UId = uid,
                    CommandId = 0,
                    Toolbar = IntPtr.Zero,
                    GuidItem = guid,
                    RealUId = realUid,
                    InOverflow = btn.InOverflow,
                    IsHidden = false,
                    IconWidth = iw,
                    IconHeight = ih,
                    IconBgra = bgra,
                    ExePath = effectiveExePath
                });
                break;
            }
        }

        // 6. 第三轮：并发只读 Shell_NotifyIconGetRect 轻量化兜底（覆盖注册表缺失/旧 HWND UID 失效且折叠区未展开的进程，如 nid.uID == (uint)hwnd）
        var foundProcs = new HashSet<string>(results.Select(r => r.ProcessName), StringComparer.OrdinalIgnoreCase);
        var remainingGroups = procGroups.Values
            .Where(p => !foundProcs.Contains(p.ProcessName))
            .ToList();

        if (remainingGroups.Count > 0)
        {
            var matchedKeysSnapshot = matchedKeys.ToArray();
            var matchedGuidsSnapshot = matchedGuids.ToArray();
            var parallelHits = new ConcurrentBag<(ProcessWindowGroup Group, List<(IntPtr Hwnd, uint UId, Guid GuidItem, uint? RealUId)> Hits)>();

            Parallel.ForEach(remainingGroups, new ParallelOptions { MaxDegreeOfParallelism = 2 }, pGroup =>
            {
                var localMatchedKeys = new HashSet<(long Hwnd, uint UId)>(matchedKeysSnapshot);
                var localMatchedGuids = new HashSet<Guid>(matchedGuidsSnapshot);
                var foundHits = ProbeProcessIcons(
                    pGroup,
                    ReadOnlyFallbackUIds,
                    [],
                    localMatchedKeys,
                    localMatchedGuids,
                    stopAtFirstHit: false,
                    probeHwndAsUId: true);
                if (foundHits.Count > 0)
                {
                    parallelHits.Add((pGroup, foundHits));
                }
            });

            foreach (var (pGroup, foundHits) in parallelHits)
            {
                if (foundProcs.Contains(pGroup.ProcessName))
                    continue;
                foundProcs.Add(pGroup.ProcessName);
                string effectiveExePath = !string.IsNullOrWhiteSpace(pGroup.ExePath)
                    ? pGroup.ExePath
                    : (regExePathByProc.TryGetValue(pGroup.ProcessName, out var regExe) ? regExe : "");

                foreach (var (hwnd, uid, guid, realUid) in foundHits)
                {
                    if (!matchedKeys.Add((hwnd.ToInt64(), uid)))
                        continue;

                    int uiaIdx = FindBestMatchingUiaIndex(uiaButtons, usedUiaIndices, pGroup, null);
                    string display;
                    bool inOverflow = true;
                    if (uiaIdx >= 0)
                    {
                        usedUiaIndices.Add(uiaIdx);
                        display = uiaButtons[uiaIdx].Name;
                        inOverflow = uiaButtons[uiaIdx].InOverflow;
                    }
                    else
                    {
                        display = !string.IsNullOrWhiteSpace(pGroup.FileDescription)
                            ? pGroup.FileDescription
                            : pGroup.ProcessName;
                    }

                    int iw = 0, ih = 0;
                    byte[]? bgra = null;
                    if (withIcons)
                    {
                        if (string.IsNullOrWhiteSpace(effectiveExePath) ||
                            !SystemTrayManager.TryGetExeIconPixels(effectiveExePath, out iw, out ih, out bgra))
                        {
                            SystemTrayManager.TryGetIconPixels(IntPtr.Zero, pGroup.Pid, out iw, out ih, out bgra);
                        }
                    }

                    results.Add(new TrayIconInfo
                    {
                        ProcessName = pGroup.ProcessName,
                        DisplayText = CleanTip(display, pGroup.ProcessName),
                        Pid = pGroup.Pid,
                        OwnerHwnd = hwnd,
                        UId = uid,
                        CommandId = 0,
                        Toolbar = IntPtr.Zero,
                        GuidItem = guid,
                        RealUId = realUid,
                        InOverflow = inOverflow,
                        IsHidden = false,
                        IconWidth = iw,
                        IconHeight = ih,
                        IconBgra = bgra,
                        ExePath = effectiveExePath
                    });
                }
            }
        }

        return results;
    }

    private static List<(IntPtr Hwnd, uint UId, Guid GuidItem, uint? RealUId)> ProbeProcessIcons(
        ProcessWindowGroup pGroup,
        IReadOnlyList<uint> candidateUIds,
        IReadOnlyList<Guid> candidateGuids,
        HashSet<(long Hwnd, uint UId)> alreadyMatched,
        HashSet<Guid> matchedGuids,
        Dictionary<Guid, List<uint>>? guidToRegUIds = null,
        bool skipCommonProbeIfGuidHit = false,
        IReadOnlyList<uint>? nonGuidRegUIds = null,
        bool stopAtFirstHit = false,
        IReadOnlyList<IntPtr>? targetHwnds = null,
        bool probeHwndAsUId = true)
    {
        var hits = new List<(IntPtr Hwnd, uint UId, Guid GuidItem, uint? RealUId)>();
        IReadOnlyList<IntPtr> hwnds = targetHwnds ?? pGroup.Hwnds;

        // 1. 优先按 GuidItem 为外层探测：Shell_NotifyIconGetRect(guidItem) 按 guidItem 全局匹配并忽略具体 hwnd，
        // 优先绑定非可见后台消息/宿主窗口（如 HWND_MESSAGE），防止用户关闭主界面退入后台时宿主句柄失效导致图标脱管。
        foreach (Guid guid in candidateGuids)
        {
            if (guid == Guid.Empty || matchedGuids.Contains(guid))
                continue;

            uint syntheticUid = (uint)guid.GetHashCode();
            IntPtr preferredHost = IntPtr.Zero;
            IntPtr fallbackHost = IntPtr.Zero;
            foreach (IntPtr hwnd in hwnds)
            {
                if (!NativeMethods.IsWindow(hwnd)) continue;
                if (alreadyMatched.Contains((hwnd.ToInt64(), syntheticUid)))
                    continue;
                if (fallbackHost == IntPtr.Zero)
                    fallbackHost = hwnd;
                if (!NativeMethods.IsWindowVisible(hwnd))
                {
                    preferredHost = hwnd;
                    break;
                }
            }

            IntPtr bindHwnd = preferredHost != IntPtr.Zero ? preferredHost : fallbackHost;
            if (bindHwnd != IntPtr.Zero && SystemTrayManager.ProbeIconExists(bindHwnd, 0, guid))
            {
                matchedGuids.Add(guid);
                alreadyMatched.Add((bindHwnd.ToInt64(), syntheticUid));
                uint? realUid = null;
                if (guidToRegUIds != null && guidToRegUIds.TryGetValue(guid, out var assocUids))
                {
                    if (assocUids.Count > 0)
                        realUid = assocUids[0];
                    foreach (uint u in assocUids)
                    {
                        alreadyMatched.Add((bindHwnd.ToInt64(), u));
                    }
                }
                hits.Add((bindHwnd, syntheticUid, guid, realUid));
                if (stopAtFirstHit) return hits;
            }
        }

        // 2. 若该进程在注册表中的条目全部为 GUID 图标且已全部命中（含已隐藏去重跳过），则不再探测普通 uID
        if (skipCommonProbeIfGuidHit &&
            candidateGuids.Count > 0 &&
            candidateGuids.All(matchedGuids.Contains) &&
            (nonGuidRegUIds == null || nonGuidRegUIds.Count == 0))
        {
            return hits;
        }

        IReadOnlyList<uint> uidsToProbe = (skipCommonProbeIfGuidHit && hits.Count > 0)
            ? (nonGuidRegUIds ?? [])
            : candidateUIds;

        if (uidsToProbe.Count == 0 && !probeHwndAsUId)
            return hits;

        foreach (IntPtr hwnd in hwnds)
        {
            if (!NativeMethods.IsWindow(hwnd)) continue;

            if (probeHwndAsUId)
            {
                uint hwndAsUid = unchecked((uint)hwnd.ToInt64());
                if (hwndAsUid != 0 && !alreadyMatched.Contains((hwnd.ToInt64(), hwndAsUid)))
                {
                    bool exists = SystemTrayManager.ProbeIconExists(hwnd, hwndAsUid);
                    if (exists)
                    {
                        alreadyMatched.Add((hwnd.ToInt64(), hwndAsUid));
                        hits.Add((hwnd, hwndAsUid, Guid.Empty, null));
                        if (stopAtFirstHit) return hits;
                    }
                }
            }

            foreach (uint uid in uidsToProbe)
            {
                if (alreadyMatched.Contains((hwnd.ToInt64(), uid)))
                {
                    continue;
                }

                bool exists = SystemTrayManager.ProbeIconExists(hwnd, uid);
                if (exists)
                {
                    alreadyMatched.Add((hwnd.ToInt64(), uid));
                    hits.Add((hwnd, uid, Guid.Empty, null));
                    if (stopAtFirstHit) return hits;
                }
            }
        }

        return hits;
    }

    private static List<IntPtr> CollectChildWindowsForGroup(ProcessWindowGroup pGroup, int maxNewHwnds = 64)
    {
        var childHwnds = new List<IntPtr>();
        if (pGroup.Hwnds.Count == 0 || maxNewHwnds <= 0)
            return childHwnds;

        var existing = new HashSet<IntPtr>(pGroup.Hwnds);
        var added = new HashSet<IntPtr>();
        var parentSnapshot = pGroup.Hwnds.ToArray();

        foreach (IntPtr parentHwnd in parentSnapshot)
        {
            if (childHwnds.Count >= maxNewHwnds)
                break;
            if (parentHwnd == IntPtr.Zero || !NativeMethods.IsWindow(parentHwnd))
                continue;

            NativeMethods.EnumChildWindows(parentHwnd, (child, _) =>
            {
                if (child == IntPtr.Zero || !NativeMethods.IsWindow(child))
                    return true;
                NativeMethods.GetWindowThreadProcessId(child, out uint childPid);
                if (childPid != pGroup.Pid)
                    return true;

                if (!existing.Contains(child) && added.Add(child))
                {
                    childHwnds.Add(child);
                    if (childHwnds.Count >= maxNewHwnds)
                        return false;
                }
                return true;
            }, IntPtr.Zero);
        }

        return childHwnds;
    }

    private static int FindBestMatchingUiaIndex(
        List<UiaTrayButton> buttons,
        HashSet<int> usedIndices,
        ProcessWindowGroup pGroup,
        RegistryTrayMeta? regMeta)
    {
        int bestIdx = -1;
        int bestScore = 0;
        for (int i = 0; i < buttons.Count; i++)
        {
            if (usedIndices.Contains(i)) continue;
            int score = ScoreNameMatch(buttons[i].Name, pGroup, regMeta?.InitialTooltip);
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }
        return bestScore >= 2 ? bestIdx : -1;
    }

    private static IEnumerable<ProcessWindowGroup> RankProcessesForUiaName(
        string uiaName,
        IEnumerable<ProcessWindowGroup> groups)
    {
        return groups
            .Select(g => (Group: g, Score: ScoreNameMatch(uiaName, g, null)))
            .Where(x => x.Score >= 2)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Group);
    }

    private static int ScoreNameMatch(string uiaName, ProcessWindowGroup pGroup, string? regTooltip)
    {
        if (string.IsNullOrWhiteSpace(uiaName)) return 0;

        if (!string.IsNullOrWhiteSpace(regTooltip))
        {
            if (string.Equals(uiaName, regTooltip, StringComparison.OrdinalIgnoreCase)) return 10;
            if (uiaName.Contains(regTooltip, StringComparison.OrdinalIgnoreCase) ||
                regTooltip.Contains(uiaName, StringComparison.OrdinalIgnoreCase)) return 7;
        }

        if (!string.IsNullOrWhiteSpace(pGroup.FileDescription))
        {
            if (string.Equals(uiaName, pGroup.FileDescription, StringComparison.OrdinalIgnoreCase)) return 9;
            if (uiaName.Contains(pGroup.FileDescription, StringComparison.OrdinalIgnoreCase) ||
                pGroup.FileDescription.Contains(uiaName, StringComparison.OrdinalIgnoreCase)) return 6;
        }

        if (!string.IsNullOrWhiteSpace(pGroup.ProductName))
        {
            if (string.Equals(uiaName, pGroup.ProductName, StringComparison.OrdinalIgnoreCase)) return 8;
            if (uiaName.Contains(pGroup.ProductName, StringComparison.OrdinalIgnoreCase) ||
                pGroup.ProductName.Contains(uiaName, StringComparison.OrdinalIgnoreCase)) return 5;
        }

        if (uiaName.Contains(pGroup.ProcessName, StringComparison.OrdinalIgnoreCase))
            return 4;

        if (!string.IsNullOrWhiteSpace(pGroup.MainTitle) &&
            (uiaName.Contains(pGroup.MainTitle, StringComparison.OrdinalIgnoreCase) ||
             pGroup.MainTitle.Contains(uiaName, StringComparison.OrdinalIgnoreCase)))
            return 3;

        string compactUia = CompactToken(uiaName);
        if (compactUia.Length >= 3)
        {
            string compactDesc = CompactToken(pGroup.FileDescription);
            if (compactDesc.Length >= 3 &&
                (compactUia.Contains(compactDesc, StringComparison.OrdinalIgnoreCase) ||
                 compactDesc.Contains(compactUia, StringComparison.OrdinalIgnoreCase)))
                return 6;

            string compactProd = CompactToken(pGroup.ProductName);
            if (compactProd.Length >= 3 &&
                (compactUia.Contains(compactProd, StringComparison.OrdinalIgnoreCase) ||
                 compactProd.Contains(compactUia, StringComparison.OrdinalIgnoreCase)))
                return 5;

            string compactProc = CompactToken(pGroup.ProcessName);
            if (compactProc.Length >= 3 &&
                compactUia.Contains(compactProc, StringComparison.OrdinalIgnoreCase))
                return 4;
        }

        return 0;
    }

    private static string CompactToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return new string(text.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '_' or '.')).ToArray());
    }

    private static string CleanTip(string raw, string fallbackProc)
    {
        string tip = (raw ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (tip.Length > 80) tip = tip[..80];
        return string.IsNullOrWhiteSpace(tip) ? fallbackProc : tip;
    }

    // ───────────────────────── 运行中进程与窗口枚举（含 HWND_MESSAGE） ─────────────────────────

    private static Dictionary<uint, ProcessWindowGroup> CollectRunningProcessWindows(IReadOnlySet<string>? processFilter)
    {
        var map = new Dictionary<uint, ProcessWindowGroup>();
        var skippedPids = new HashSet<uint>();
        uint selfPid = (uint)Environment.ProcessId;

        void AddHwnd(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == selfPid || skippedPids.Contains(pid)) return;

            if (!map.TryGetValue(pid, out var grp))
            {
                string? exePath = NativeMethods.GetProcessFullPath(pid);
                string? proc = !string.IsNullOrWhiteSpace(exePath)
                    ? Path.GetFileNameWithoutExtension(exePath)
                    : SystemTrayManager.ResolveProcessName(pid);

                if (string.IsNullOrWhiteSpace(proc) ||
                    string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase) ||
                    (processFilter == null && s_ignoredSystemProcesses.Contains(proc)) ||
                    (processFilter != null && !processFilter.Contains(proc)))
                {
                    skippedPids.Add(pid);
                    return;
                }

                grp = new ProcessWindowGroup
                {
                    Pid = pid,
                    ProcessName = proc,
                    ExePath = exePath ?? "",
                    MainTitle = NativeMethods.GetWindowTitle(hwnd)
                };
                map[pid] = grp;
            }

            if (!grp.Hwnds.Contains(hwnd))
            {
                grp.Hwnds.Add(hwnd);
            }
        }

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            AddHwnd(hWnd);
            return true;
        }, IntPtr.Zero);

        // 很多托盘软件使用 HWND_MESSAGE 消息窗口作为 NotifyIcon 宿主，EnumWindows 无法扫到
        IntPtr msgHwnd = IntPtr.Zero;
        int guard = 0;
        while (guard++ < 4096)
        {
            msgHwnd = NativeMethods.FindWindowExW(HwndMessage, msgHwnd, null, null);
            if (msgHwnd == IntPtr.Zero) break;
            AddHwnd(msgHwnd);
        }

        return map;
    }

    // ───────────────────────── Win11 NotifyIconSettings 注册表读取 ─────────────────────────

    private static List<RegistryTrayMeta> ReadNotifyIconSettings()
    {
        var list = new List<RegistryTrayMeta>();
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
            if (root == null) return list;

            foreach (string subName in root.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? sub = root.OpenSubKey(subName, writable: false);
                    if (sub == null) continue;

                    string? rawExe = sub.GetValue("ExecutablePath") as string;
                    if (string.IsNullOrWhiteSpace(rawExe)) continue;

                    string resolvedExe = ResolveKnownFolderPrefix(rawExe);
                    string procName = Path.GetFileNameWithoutExtension(resolvedExe);
                    if (string.IsNullOrWhiteSpace(procName) ||
                        string.Equals(procName, "explorer", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    uint? uid = null;
                    object? uidObj = sub.GetValue("UID");
                    if (uidObj is int uidInt) uid = unchecked((uint)uidInt);
                    else if (uidObj is long uidLong) uid = unchecked((uint)uidLong);

                    bool isPromoted = (sub.GetValue("IsPromoted") as int? ?? 0) != 0;
                    string tooltip = (sub.GetValue("InitialTooltip") as string ?? "").Trim();

                    Guid iconGuid = Guid.Empty;
                    if (sub.GetValue("IconGuid") is string gs && Guid.TryParse(gs, out Guid parsed))
                    {
                        iconGuid = parsed;
                    }

                    list.Add(new RegistryTrayMeta(procName, resolvedExe, tooltip, uid, isPromoted, iconGuid));
                }
                catch
                {
                    // 跳过单个异常子键
                }
            }
        }
        catch
        {
            // ignore
        }
        return list;
    }

    private static string ResolveKnownFolderPrefix(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (path.Length >= 38 && path[0] == '{' && path[37] == '}' &&
            Guid.TryParse(path.AsSpan(0, 38), out Guid folderGuid))
        {
            if (s_knownFolderCache.TryGetValue(folderGuid, out string? cachedFolder))
            {
                return cachedFolder + path[38..];
            }

            IntPtr pPath = IntPtr.Zero;
            try
            {
                if (Win32.SHGetKnownFolderPath(ref folderGuid, 0, IntPtr.Zero, out pPath) == 0 && pPath != IntPtr.Zero)
                {
                    string? folder = Marshal.PtrToStringUni(pPath);
                    if (!string.IsNullOrEmpty(folder))
                    {
                        s_knownFolderCache[folderGuid] = folder;
                        return folder + path[38..];
                    }
                }
            }
            catch { }
            finally
            {
                if (pPath != IntPtr.Zero) Marshal.FreeCoTaskMem(pPath);
            }
        }
        return Environment.ExpandEnvironmentVariables(path);
    }

    internal static bool TryFindVisibleTrayIconPoint(string processName, string? displayHint, out NativeMethods.POINT clickPoint)
    {
        clickPoint = default;
        bool comInitializedHere = false;
        Guid clsidUia = new("ff48dba4-60ef-4201-aa87-54103eef594e");
        Guid iidUia = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
        IntPtr pUia = IntPtr.Zero;
        IntPtr pTrueCond = IntPtr.Zero;
        IntPtr pRootEl = IntPtr.Zero;
        IntPtr pArray = IntPtr.Zero;

        try
        {
            int hr = Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
            if (hr == CoENotInitialized)
            {
                int initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
                if (initHr == RpcEChangedMode)
                    initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitApartmentThreaded);
                if (initHr is 0 or 1) comInitializedHere = true;
                if (initHr != RpcEChangedMode)
                    hr = Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
            }
            if (hr != 0 || pUia == IntPtr.Zero) return false;

            IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
            pTrueCond = CreateButtonOrTrueCondition(pUia, uiaVtbl);
            if (pTrueCond == IntPtr.Zero) return false;

            var elementFromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size));
            IntPtr shellTray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (shellTray == IntPtr.Zero) return false;

            if (elementFromHandle(pUia, shellTray, out pRootEl) != 0 || pRootEl == IntPtr.Zero) return false;
            IntPtr elVtbl = Marshal.ReadIntPtr(pRootEl);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(elVtbl, 6 * IntPtr.Size));
            if (findAll(pRootEl, TreeScopeDescendants, pTrueCond, out pArray) != 0 || pArray == IntPtr.Zero) return false;

            IntPtr arrVtbl = Marshal.ReadIntPtr(pArray);
            var getLength = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size));
            var getElement = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size));
            if (getLength(pArray, out int len) != 0 || len <= 0) return false;

            int bestScore = 0;
            NativeMethods.POINT bestPt = default;
            int cap = Math.Min(len, 256);
            for (int i = 0; i < cap; i++)
            {
                IntPtr pItem = IntPtr.Zero;
                try
                {
                    if (getElement(pArray, i, out pItem) != 0 || pItem == IntPtr.Zero) continue;
                    IntPtr itemVtbl = Marshal.ReadIntPtr(pItem);
                    var getCtrlType = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(itemVtbl, 21 * IntPtr.Size));
                    if (getCtrlType(pItem, out int ctrlType) != 0 || ctrlType != UiaButtonControlTypeId) continue;

                    string autoId = ReadBstrProperty(pItem, itemVtbl, 29);
                    if (!autoId.StartsWith("NotifyItemIcon", StringComparison.OrdinalIgnoreCase)) continue;

                    string name = ReadBstrProperty(pItem, itemVtbl, 23).Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    int score = 0;
                    if (!string.IsNullOrWhiteSpace(displayHint))
                    {
                        if (string.Equals(name, displayHint, StringComparison.OrdinalIgnoreCase)) score = 10;
                        else if (name.Contains(displayHint, StringComparison.OrdinalIgnoreCase) ||
                                 displayHint.Contains(name, StringComparison.OrdinalIgnoreCase)) score = 7;
                    }
                    if (score == 0 && name.Contains(processName, StringComparison.OrdinalIgnoreCase))
                        score = 5;
                    if (score <= bestScore) continue;

                    var getRect = Marshal.GetDelegateForFunctionPointer<UiaGetRectDelegate>(
                        Marshal.ReadIntPtr(itemVtbl, 43 * IntPtr.Size));
                    if (getRect(pItem, out var rect) != 0 || rect.Width <= 0 || rect.Height <= 0) continue;

                    var pt = new NativeMethods.POINT
                    {
                        X = (rect.Left + rect.Right) / 2,
                        Y = (rect.Top + rect.Bottom) / 2
                    };
                    var getClickable = Marshal.GetDelegateForFunctionPointer<UiaGetClickablePointDelegate>(
                        Marshal.ReadIntPtr(itemVtbl, 84 * IntPtr.Size));
                    if (getClickable(pItem, out var cPt, out int got) == 0 && got != 0 &&
                        rect.Contains(cPt, inflate: 4))
                    {
                        pt = cPt;
                    }

                    bestScore = score;
                    bestPt = pt;
                }
                finally
                {
                    ReleaseCom(pItem);
                }
            }

            if (bestScore > 0)
            {
                clickPoint = bestPt;
                return true;
            }
        }
        catch { }
        finally
        {
            ReleaseCom(pArray);
            ReleaseCom(pRootEl);
            ReleaseCom(pTrueCond);
            ReleaseCom(pUia);
            if (comInitializedHere) Win32.CoUninitialize();
        }
        return false;
    }

    // ───────────────────────── 原生 VTable IUIAutomation 读取（零 RCW） ─────────────────────────

    private static List<UiaTrayButton> ReadUiaTrayButtons()
    {
        var buttons = new List<UiaTrayButton>();
        bool comInitializedHere = false;

        Guid clsidUia = new("ff48dba4-60ef-4201-aa87-54103eef594e"); // CLSID_CUIAutomation
        Guid iidUia = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");   // IID_IUIAutomation

        IntPtr pUia = IntPtr.Zero;
        IntPtr pTrueCond = IntPtr.Zero;

        try
        {
            int hr = Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
            if (hr == CoENotInitialized)
            {
                int initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
                if (initHr == RpcEChangedMode)
                    initHr = Win32.CoInitializeEx(IntPtr.Zero, CoInitApartmentThreaded);
                if (initHr == 0 || initHr == 1) // S_OK or S_FALSE
                {
                    comInitializedHere = true;
                }
                if (initHr != RpcEChangedMode)
                {
                    hr = Win32.CoCreateInstance(ref clsidUia, IntPtr.Zero, 1, ref iidUia, out pUia);
                }
            }
            if (hr != 0 || pUia == IntPtr.Zero) return buttons;

            IntPtr uiaVtbl = Marshal.ReadIntPtr(pUia);
            pTrueCond = CreateButtonOrTrueCondition(pUia, uiaVtbl);
            if (pTrueCond == IntPtr.Zero)
                return buttons;

            var elementFromHandle = Marshal.GetDelegateForFunctionPointer<UiaElementFromHandleDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 6 * IntPtr.Size)); // Slot 6: ElementFromHandle

            // 1) 主任务栏外显区：Shell_TrayWnd
            IntPtr shellTray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero)
            {
                CollectButtonsFromRoot(pUia, elementFromHandle, pTrueCond, shellTray, inOverflow: false, buttons);
            }

            // 2) Win11 折叠隐藏区：TopLevelWindowForOverflowXamlIsland（优先取其 XAML Island 桥接子窗口）
            IntPtr overflowTop = NativeMethods.FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
            if (overflowTop != IntPtr.Zero)
            {
                IntPtr bridge = NativeMethods.FindWindowExW(
                    overflowTop, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
                IntPtr target = bridge != IntPtr.Zero ? bridge : overflowTop;
                CollectButtonsFromRoot(pUia, elementFromHandle, pTrueCond, target, inOverflow: true, buttons);
            }
        }
        catch
        {
            // UIA 不可用或 Explorer 正在重启时安全返回已读结果
        }
        finally
        {
            ReleaseCom(pTrueCond);
            ReleaseCom(pUia);
            if (comInitializedHere)
            {
                Win32.CoUninitialize();
            }
        }

        return buttons;
    }

    private static void CollectButtonsFromRoot(
        IntPtr pUia,
        UiaElementFromHandleDelegate elementFromHandle,
        IntPtr pTrueCond,
        IntPtr hwndRoot,
        bool inOverflow,
        List<UiaTrayButton> output)
    {
        IntPtr pRootEl = IntPtr.Zero;
        IntPtr pArray = IntPtr.Zero;

        try
        {
            if (elementFromHandle(pUia, hwndRoot, out pRootEl) != 0 || pRootEl == IntPtr.Zero)
                return;

            IntPtr elVtbl = Marshal.ReadIntPtr(pRootEl);
            var findAll = Marshal.GetDelegateForFunctionPointer<UiaFindAllDelegate>(
                Marshal.ReadIntPtr(elVtbl, 6 * IntPtr.Size)); // Slot 6: FindAll

            if (findAll(pRootEl, TreeScopeDescendants, pTrueCond, out pArray) != 0 || pArray == IntPtr.Zero)
                return;

            IntPtr arrVtbl = Marshal.ReadIntPtr(pArray);
            var getLength = Marshal.GetDelegateForFunctionPointer<UiaArrayLengthDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 3 * IntPtr.Size)); // Slot 3: get_Length
            var getElement = Marshal.GetDelegateForFunctionPointer<UiaArrayGetElementDelegate>(
                Marshal.ReadIntPtr(arrVtbl, 4 * IntPtr.Size)); // Slot 4: GetElement

            if (getLength(pArray, out int len) != 0 || len <= 0)
                return;

            int cap = Math.Min(len, 512);
            for (int i = 0; i < cap; i++)
            {
                IntPtr pItem = IntPtr.Zero;
                try
                {
                    if (getElement(pArray, i, out pItem) != 0 || pItem == IntPtr.Zero)
                        continue;

                    IntPtr itemVtbl = Marshal.ReadIntPtr(pItem);
                    var getCtrlType = Marshal.GetDelegateForFunctionPointer<UiaGetIntDelegate>(
                        Marshal.ReadIntPtr(itemVtbl, 21 * IntPtr.Size)); // Slot 21: CurrentControlType
                    if (getCtrlType(pItem, out int ctrlType) != 0 || ctrlType != UiaButtonControlTypeId)
                        continue;

                    string autoId = ReadBstrProperty(pItem, itemVtbl, 29); // Slot 29: CurrentAutomationId
                    if (!inOverflow)
                    {
                        // 主任务栏只采集托盘应用按钮（NotifyItemIcon），跳过开始/搜索/时间/系统开关等
                        if (!autoId.StartsWith("NotifyItemIcon", StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(autoId) &&
                            !autoId.StartsWith("NotifyItemIcon", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    string name = ReadBstrProperty(pItem, itemVtbl, 23); // Slot 23: CurrentName
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    output.Add(new UiaTrayButton(name.Trim(), autoId, inOverflow));
                }
                finally
                {
                    ReleaseCom(pItem);
                }
            }
        }
        finally
        {
            ReleaseCom(pArray);
            ReleaseCom(pRootEl);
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

    private static IntPtr CreateButtonOrTrueCondition(IntPtr pUia, IntPtr uiaVtbl)
    {
        try
        {
            var createPropCond = Marshal.GetDelegateForFunctionPointer<UiaCreatePropertyConditionDelegate>(
                Marshal.ReadIntPtr(uiaVtbl, 23 * IntPtr.Size)); // Slot 23: CreatePropertyCondition
            var val = new VariantI4 { vt = 3 /* VT_I4 */, lVal = UiaButtonControlTypeId };
            if (createPropCond(pUia, UiaControlTypePropertyId, val, out IntPtr pBtnCond) == 0 && pBtnCond != IntPtr.Zero)
            {
                return pBtnCond;
            }
        }
        catch { }

        var createTrueCond = Marshal.GetDelegateForFunctionPointer<UiaCreateTrueConditionDelegate>(
            Marshal.ReadIntPtr(uiaVtbl, 21 * IntPtr.Size)); // Slot 21: CreateTrueCondition
        return createTrueCond(pUia, out IntPtr pTrue) == 0 ? pTrue : IntPtr.Zero;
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

    // ───────────────────────── COM VTable 委托与 Win32 ─────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComReleaseDelegate(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaElementFromHandleDelegate(IntPtr pThis, IntPtr hwnd, out IntPtr element);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct VariantI4
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public int lVal;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaCreateTrueConditionDelegate(IntPtr pThis, out IntPtr newCondition);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaCreatePropertyConditionDelegate(IntPtr pThis, int propertyId, VariantI4 value, out IntPtr newCondition);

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

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaGetRectDelegate(IntPtr pThis, out NativeMethods.RECT rect);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UiaGetClickablePointDelegate(IntPtr pThis, out NativeMethods.POINT pt, out int gotClickable);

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

        [DllImport("shell32.dll")]
        public static extern int SHGetKnownFolderPath(
            ref Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);
    }
}
