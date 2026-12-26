using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SteamEdgeHide;

/// <summary>
/// 纯原生 WASAPI COM VTable 单应用独立音量控制服务（Win10 / Win11 通用）。
/// 严守 .NET 10 红线：零 [ComImport] / 零 RCW 强转，统一通过原生 VTable 函数指针调用。
/// </summary>
public static class PerAppVolumeService
{
    private const int CoInitApartmentThreaded = 2;
    private const int CoInitMultiThreaded = 0;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const uint ClsCtxAll = 0x17;
    private const int EDataFlowRender = 0;
    private const int ERoleMultimedia = 1;

    private static Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static Guid IidIMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static Guid IidIAudioSessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");
    private static Guid IidISimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr pThis, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDefaultAudioEndpointDelegate(IntPtr pThis, int dataFlow, int role, out IntPtr ppEndpoint);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ActivateDelegate(IntPtr pThis, ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, out IntPtr ppInterface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionEnumeratorDelegate(IntPtr pThis, out IntPtr ppSessionEnum);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionCountDelegate(IntPtr pThis, out int count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionDelegate(IntPtr pThis, int index, out IntPtr ppSession);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetStateDelegate(IntPtr pThis, out int state);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetProcessIdDelegate(IntPtr pThis, out uint pid);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMasterVolumeDelegate(IntPtr pThis, float level, ref Guid eventContext);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetMasterVolumeDelegate(IntPtr pThis, out float level);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMuteDelegate(IntPtr pThis, [MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetMuteDelegate(IntPtr pThis, [MarshalAs(UnmanagedType.Bool)] out bool mute);

    private static T GetVTableDelegate<T>(IntPtr comPtr, int slotIndex) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slotIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try
        {
            var rel = GetVTableDelegate<ReleaseDelegate>(ptr, 2);
            rel(ptr);
        }
        catch { }
        finally
        {
            ptr = IntPtr.Zero;
        }
    }

    public static bool TryAdjustProcessVolume(string? processName, float delta, out int newPercent, out bool isMuted)
    {
        newPercent = 0;
        isMuted = false;

        string cleanProc = BindTargetRule.CleanProcessName(processName);
        if (string.IsNullOrWhiteSpace(cleanProc))
            return false;

        var pids = new HashSet<uint>();
        try
        {
            var procs = Process.GetProcessesByName(cleanProc);
            foreach (var p in procs)
            {
                try { pids.Add((uint)p.Id); }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        if (pids.Count == 0)
            return false;

        bool comInitialized = false;
        int initHr = CoInitializeEx(IntPtr.Zero, CoInitApartmentThreaded);
        if (initHr == RpcEChangedMode)
        {
            initHr = CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
        }
        if (initHr == 0 || initHr == 1)
        {
            comInitialized = true;
        }

        IntPtr enumerator = IntPtr.Zero;
        IntPtr device = IntPtr.Zero;
        IntPtr sessionMgr2 = IntPtr.Zero;
        IntPtr sessionEnum = IntPtr.Zero;
        var matchedVolumes = new List<(IntPtr Ptr, bool IsActive)>();

        try
        {
            int hr = CoCreateInstance(ref ClsidMMDeviceEnumerator, IntPtr.Zero, ClsCtxAll, ref IidIMMDeviceEnumerator, out enumerator);
            if (hr != 0 || enumerator == IntPtr.Zero)
                return false;

            var getDefault = GetVTableDelegate<GetDefaultAudioEndpointDelegate>(enumerator, 4);
            if (getDefault(enumerator, EDataFlowRender, ERoleMultimedia, out device) != 0 || device == IntPtr.Zero)
                return false;

            var activate = GetVTableDelegate<ActivateDelegate>(device, 3);
            if (activate(device, ref IidIAudioSessionManager2, ClsCtxAll, IntPtr.Zero, out sessionMgr2) != 0 || sessionMgr2 == IntPtr.Zero)
                return false;

            var getEnum = GetVTableDelegate<GetSessionEnumeratorDelegate>(sessionMgr2, 5);
            if (getEnum(sessionMgr2, out sessionEnum) != 0 || sessionEnum == IntPtr.Zero)
                return false;

            var getCount = GetVTableDelegate<GetSessionCountDelegate>(sessionEnum, 3);
            if (getCount(sessionEnum, out int count) != 0 || count <= 0)
                return false;

            var getSession = GetVTableDelegate<GetSessionDelegate>(sessionEnum, 4);
            for (int i = 0; i < count; i++)
            {
                IntPtr ctrl = IntPtr.Zero;
                IntPtr ctrl2 = IntPtr.Zero;
                IntPtr simpleVol = IntPtr.Zero;
                try
                {
                    if (getSession(sessionEnum, i, out ctrl) != 0 || ctrl == IntPtr.Zero)
                        continue;

                    int sessionState = 0;
                    var getState = GetVTableDelegate<GetStateDelegate>(ctrl, 3);
                    _ = getState(ctrl, out sessionState);

                    var qi = GetVTableDelegate<QueryInterfaceDelegate>(ctrl, 0);
                    if (qi(ctrl, ref IidIAudioSessionControl2, out ctrl2) != 0 || ctrl2 == IntPtr.Zero)
                        continue;

                    var getPid = GetVTableDelegate<GetProcessIdDelegate>(ctrl2, 14);
                    if (getPid(ctrl2, out uint sessionPid) != 0 || !pids.Contains(sessionPid))
                        continue;

                    if (qi(ctrl, ref IidISimpleAudioVolume, out simpleVol) == 0 && simpleVol != IntPtr.Zero)
                    {
                        // AudioSessionStateActive == 1：优先以正在发声的活跃会话作为滚轮增减基准
                        matchedVolumes.Add((simpleVol, sessionState == 1));
                        simpleVol = IntPtr.Zero;
                    }
                }
                finally
                {
                    SafeRelease(ref simpleVol);
                    SafeRelease(ref ctrl2);
                    SafeRelease(ref ctrl);
                }
            }

            if (matchedVolumes.Count == 0)
                return false;

            IntPtr primaryVol = matchedVolumes.FirstOrDefault(v => v.IsActive).Ptr;
            if (primaryVol == IntPtr.Zero)
                primaryVol = matchedVolumes[0].Ptr;
            var getMaster = GetVTableDelegate<GetMasterVolumeDelegate>(primaryVol, 4);
            if (getMaster(primaryVol, out float currentLevel) != 0)
                return false;

            var getMute = GetVTableDelegate<GetMuteDelegate>(primaryVol, 6);
            bool muted = false;
            _ = getMute(primaryVol, out muted);

            float targetLevel = Math.Clamp(currentLevel + delta, 0f, 1f);
            bool targetMute = muted && delta <= 0f;
            if (delta > 0f && muted)
            {
                targetMute = false;
            }

            Guid emptyCtx = Guid.Empty;
            foreach (var (volPtr, _) in matchedVolumes)
            {
                try
                {
                    if (muted && !targetMute)
                    {
                        var setMute = GetVTableDelegate<SetMuteDelegate>(volPtr, 5);
                        _ = setMute(volPtr, false, ref emptyCtx);
                    }
                    var setMaster = GetVTableDelegate<SetMasterVolumeDelegate>(volPtr, 3);
                    _ = setMaster(volPtr, targetLevel, ref emptyCtx);
                }
                catch { }
            }

            newPercent = Math.Clamp((int)Math.Round(targetLevel * 100f), 0, 100);
            isMuted = targetMute || newPercent == 0;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            for (int i = 0; i < matchedVolumes.Count; i++)
            {
                IntPtr p = matchedVolumes[i].Ptr;
                SafeRelease(ref p);
            }
            matchedVolumes.Clear();
            SafeRelease(ref sessionEnum);
            SafeRelease(ref sessionMgr2);
            SafeRelease(ref device);
            SafeRelease(ref enumerator);

            if (comInitialized)
            {
                try { CoUninitialize(); } catch { }
            }
        }
    }
}
