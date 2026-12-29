using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace SteamEdgeHide;

public sealed record MediaTrackSnapshot(
    string SessionKey,
    string SourceAppUserModelId,
    string Title,
    string Artist,
    string AlbumTitle,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset LastUpdatedTimeUtc,
    byte[]? CoverBgra,
    int CoverWidth,
    int CoverHeight,
    bool HasDominantColor,
    byte DominantR,
    byte DominantG,
    byte DominantB,
    string TrackKey);

/// <summary>
/// Windows 原生 SMTC 媒体会话监听与控制服务（Win10 1809+ / Win11 通用，零 DLL 注入）。
/// - 稳定 TrackedSession 键（绝不使用 RuntimeHelpers.GetHashCode，避免 CsWinRT 包装实例变化导致新歌被丢弃）；
/// - 单调递增 RefreshSeq 防异步并发乱序反写；
/// - 禁止缓存 null 封面，防止切歌瞬间空流污染缓存；
/// - 切歌延迟补拉 + 播放态轻量保鲜 + 网易云 OrpheusBrowserHost 窗口标题交叉纠偏。
/// </summary>
public sealed class MediaControlService : IDisposable
{
    private sealed record CachedCoverInfo(
        byte[] Bgra,
        int Width,
        int Height,
        bool HasDom,
        byte R,
        byte G,
        byte B);

    private sealed class TrackedSession
    {
        public string Key { get; }
        public string AppId { get; }
        public GlobalSystemMediaTransportControlsSession Session { get; }
        public long RefreshSeq;
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs>? MediaPropsHandler;
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs>? PlaybackInfoHandler;
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs>? TimelineHandler;

        public TrackedSession(string key, string appId, GlobalSystemMediaTransportControlsSession session)
        {
            Key = key;
            AppId = appId;
            Session = session;
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, TrackedSession> _trackedSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaTrackSnapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CachedCoverInfo> _thumbnailCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _thumbnailOrder = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private System.Threading.Timer? _keepFreshTimer;
    private bool _disposed;
    private int _initStarted;
    private long _nextSessionId;
    private int _keepFreshBusy;

    public event Action? MediaStateChanged;

    public void Start()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _initStarted, 1) != 0) return;
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed) return;

            _manager = mgr;
            mgr.SessionsChanged += OnSessionsChanged;
            mgr.CurrentSessionChanged += OnCurrentSessionChanged;
            await SyncAllSessionsAsync();

            if (!_disposed)
            {
                _keepFreshTimer = new System.Threading.Timer(OnKeepFreshTick, null, 3000, 3000);
            }
        }
        catch
        {
            // 部分精简系统或 SMTC 服务未就绪时静默降级
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (_disposed) return;
        _ = SyncAllSessionsAsync();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed) return;
        _ = SyncAllSessionsAsync();
    }

    private void OnKeepFreshTick(object? state)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _keepFreshBusy, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                List<TrackedSession> activeList;
                lock (_gate)
                {
                    if (_trackedSessions.Count == 0) return;
                    activeList = _trackedSessions.Values
                        .Where(t => _snapshots.TryGetValue(t.Key, out var s) && s.IsPlaying)
                        .ToList();
                }

                // 仅当存在处于播放状态的会话时才轻量保鲜检查；无播放会话时完全休眠 0 开销
                foreach (var tracked in activeList)
                {
                    if (_disposed) break;
                    await RefreshSessionSnapshotAsync(tracked, raiseChanged: true, onlyRaiseIfChanged: true);
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _keepFreshBusy, 0);
            }
        });
    }

    private async Task SyncAllSessionsAsync()
    {
        var mgr = _manager;
        if (mgr == null || _disposed) return;

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> currentList;
        try
        {
            currentList = mgr.GetSessions();
        }
        catch
        {
            return;
        }

        var existingSnapshot = new List<TrackedSession>();
        lock (_gate)
        {
            existingSnapshot.AddRange(_trackedSessions.Values);
        }

        var matchedOld = new HashSet<TrackedSession>();
        var currentEntries = new List<(GlobalSystemMediaTransportControlsSession Session, string AppId)>(currentList.Count);
        foreach (var s in currentList)
        {
            string appId = SafeGetAppId(s);
            currentEntries.Add((s, appId));
        }

        var appCountsNew = currentEntries
            .GroupBy(e => e.AppId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var appCountsOld = existingSnapshot
            .GroupBy(t => t.AppId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var nextTracked = new List<TrackedSession>(currentEntries.Count);
        var added = new List<TrackedSession>();
        var toRefresh = new List<TrackedSession>();

        foreach (var (s, appId) in currentEntries)
        {
            // 优先通过 WinRT COM 身份等价匹配既有会话
            TrackedSession? match = existingSnapshot.FirstOrDefault(t => !matchedOld.Contains(t) && SafeSessionsEqual(t.Session, s));

            // 单会话应用兜底：避免 CsWinRT 投影包装重建导致误卸载与身份漂移
            if (match == null &&
                appCountsNew.TryGetValue(appId, out int nc) && nc == 1 &&
                appCountsOld.TryGetValue(appId, out int oc) && oc == 1)
            {
                match = existingSnapshot.FirstOrDefault(t =>
                    !matchedOld.Contains(t) &&
                    string.Equals(t.AppId, appId, StringComparison.OrdinalIgnoreCase));
            }

            if (match != null)
            {
                matchedOld.Add(match);
                nextTracked.Add(match);
                toRefresh.Add(match);
            }
            else
            {
                long id = Interlocked.Increment(ref _nextSessionId);
                string key = string.IsNullOrEmpty(appId) ? $"smtc#{id}" : $"{appId}#{id}";
                var tracked = new TrackedSession(key, appId, s);
                nextTracked.Add(tracked);
                added.Add(tracked);
                toRefresh.Add(tracked);
            }
        }

        var removed = existingSnapshot.Where(t => !matchedOld.Contains(t)).ToList();

        lock (_gate)
        {
            _trackedSessions.Clear();
            foreach (var t in nextTracked)
            {
                _trackedSessions[t.Key] = t;
            }
            foreach (var old in removed)
            {
                _snapshots.Remove(old.Key);
            }
        }

        foreach (var old in removed)
        {
            UnhookSession(old);
        }

        foreach (var newTracked in added)
        {
            HookSession(newTracked);
        }

        foreach (var t in toRefresh)
        {
            await RefreshSessionSnapshotAsync(t, raiseChanged: false);
        }

        if (!_disposed)
        {
            MediaStateChanged?.Invoke();
        }
    }

    private void HookSession(TrackedSession tracked)
    {
        try
        {
            // 直接闭包绑定稳定 tracked 对象，不再对 callback 的 sender 重新算 GetHashCode
            tracked.MediaPropsHandler = (_, _) =>
            {
                if (_disposed) return;
                _ = RefreshSessionSnapshotAsync(tracked, raiseChanged: true);
            };
            tracked.PlaybackInfoHandler = (_, _) =>
            {
                if (_disposed) return;
                _ = RefreshSessionSnapshotAsync(tracked, raiseChanged: true);
            };
            tracked.TimelineHandler = (_, _) =>
            {
                if (_disposed) return;
                _ = RefreshSessionSnapshotAsync(tracked, raiseChanged: true);
            };

            tracked.Session.MediaPropertiesChanged += tracked.MediaPropsHandler;
            tracked.Session.PlaybackInfoChanged += tracked.PlaybackInfoHandler;
            tracked.Session.TimelinePropertiesChanged += tracked.TimelineHandler;
        }
        catch { }
    }

    private static void UnhookSession(TrackedSession tracked)
    {
        try
        {
            if (tracked.MediaPropsHandler != null)
                tracked.Session.MediaPropertiesChanged -= tracked.MediaPropsHandler;
            if (tracked.PlaybackInfoHandler != null)
                tracked.Session.PlaybackInfoChanged -= tracked.PlaybackInfoHandler;
            if (tracked.TimelineHandler != null)
                tracked.Session.TimelinePropertiesChanged -= tracked.TimelineHandler;
        }
        catch { }
        finally
        {
            tracked.MediaPropsHandler = null;
            tracked.PlaybackInfoHandler = null;
            tracked.TimelineHandler = null;
        }
    }

    private async Task RefreshSessionSnapshotAsync(
        TrackedSession tracked,
        bool raiseChanged,
        bool onlyRaiseIfChanged = false)
    {
        if (_disposed) return;

        long seq = Interlocked.Increment(ref tracked.RefreshSeq);

        try
        {
            var session = tracked.Session;
            string appId = tracked.AppId;
            if (string.IsNullOrEmpty(appId))
                appId = SafeGetAppId(session);

            var playback = session.GetPlaybackInfo();
            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var timeline = session.GetTimelineProperties();
            TimeSpan position = timeline?.Position ?? TimeSpan.Zero;
            TimeSpan duration = timeline != null && timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            DateTimeOffset updatedUtc = timeline?.LastUpdatedTime.ToUniversalTime() ?? DateTimeOffset.UtcNow;

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch { }

            if (_disposed || Volatile.Read(ref tracked.RefreshSeq) != seq)
                return;

            string title = (props?.Title ?? "").Trim();
            string artist = (props?.Artist ?? "").Trim();
            string album = (props?.AlbumTitle ?? "").Trim();

            // 网易云音乐窗口标题交叉校验兜底：若 SMTC 滞后返回旧歌名，自动以实时 OrpheusBrowserHost 标题纠偏
            bool overriddenByWindowTitle = false;
            if (IsCloudMusicAppId(appId))
            {
                if (TryReadCloudMusicWindowTrack(out string winTitle, out string winArtist))
                {
                    if (string.IsNullOrWhiteSpace(title) ||
                        !string.Equals(NormalizeForMatch(title), NormalizeForMatch(winTitle), StringComparison.OrdinalIgnoreCase))
                    {
                        title = winTitle;
                        if (!string.IsNullOrWhiteSpace(winArtist))
                            artist = winArtist;
                        album = "";
                        overriddenByWindowTitle = true;
                    }
                }
            }

            string trackKey = $"{appId}|{title}|{artist}|{album}";

            CachedCoverInfo? coverInfo = null;
            if (!overriddenByWindowTitle && props?.Thumbnail != null)
            {
                if (_thumbnailCache.TryGetValue(trackKey, out var cachedCover))
                {
                    coverInfo = cachedCover;
                }
                else
                {
                    coverInfo = await DecodeThumbnailBgraAsync(props.Thumbnail);
                    if (_disposed || Volatile.Read(ref tracked.RefreshSeq) != seq)
                        return;

                    // 严禁缓存 null，避免切歌瞬间封面流未就绪导致后续永久无封面
                    if (coverInfo != null)
                    {
                        CacheThumbnail(trackKey, coverInfo);
                    }
                }
            }
            else if (_thumbnailCache.TryGetValue(trackKey, out var existingCover))
            {
                coverInfo = existingCover;
            }

            if (_disposed || Volatile.Read(ref tracked.RefreshSeq) != seq)
                return;

            var snap = new MediaTrackSnapshot(
                tracked.Key,
                appId,
                title,
                artist,
                album,
                isPlaying,
                position,
                duration,
                updatedUtc,
                coverInfo?.Bgra,
                coverInfo?.Width ?? 0,
                coverInfo?.Height ?? 0,
                coverInfo?.HasDom ?? false,
                coverInfo?.R ?? 0,
                coverInfo?.G ?? 0,
                coverInfo?.B ?? 0,
                trackKey);

            bool meaningfulChange = true;
            lock (_gate)
            {
                if (Volatile.Read(ref tracked.RefreshSeq) != seq)
                    return;
                if (!_trackedSessions.ContainsKey(tracked.Key))
                    return;

                if (onlyRaiseIfChanged && _snapshots.TryGetValue(tracked.Key, out var prev))
                {
                    meaningfulChange =
                        !string.Equals(prev.TrackKey, snap.TrackKey, StringComparison.Ordinal) ||
                        prev.IsPlaying != snap.IsPlaying ||
                        (prev.CoverBgra == null && snap.CoverBgra != null);
                }

                _snapshots[tracked.Key] = snap;
            }

            if (raiseChanged && meaningfulChange && !_disposed)
            {
                MediaStateChanged?.Invoke();
            }
        }
        catch
        {
            // 会话在读取期间退出时忽略
        }
    }

    public void RequestRefreshForProcess(string? processName)
    {
        if (_disposed) return;
        string cleanProc = BindTargetRule.CleanProcessName(processName);
        if (string.IsNullOrWhiteSpace(cleanProc)) return;

        List<TrackedSession> targets;
        lock (_gate)
        {
            targets = _trackedSessions.Values
                .Where(t => IsAppMatchProcess(t.AppId, cleanProc))
                .ToList();
        }

        foreach (var t in targets)
        {
            _ = RefreshSessionSnapshotAsync(t, raiseChanged: true, onlyRaiseIfChanged: true);
        }
    }

    private void ScheduleDelayedRefresh(TrackedSession tracked)
    {
        _ = Task.Run(async () =>
        {
            foreach (int delayMs in new[] { 220, 650 })
            {
                try
                {
                    await Task.Delay(delayMs);
                    if (_disposed) return;
                    await RefreshSessionSnapshotAsync(tracked, raiseChanged: true, onlyRaiseIfChanged: true);
                }
                catch { }
            }
        });
    }

    private static bool TryReadCloudMusicWindowTrack(out string title, out string artist)
    {
        title = "";
        artist = "";
        try
        {
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("cloudmusic"))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }
            if (pids.Count == 0) return false;

            string rawTitle = "";
            var clsSb = new StringBuilder(64);
            var ttlSb = new StringBuilder(256);

            NativeMethods.EnumWindows((h, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains(pid)) return true;

                clsSb.Clear();
                int cl = NativeMethods.GetClassName(h, clsSb, clsSb.Capacity);
                if (cl <= 0) return true;
                string cls = clsSb.ToString();
                if (!cls.Equals("OrpheusBrowserHost", StringComparison.Ordinal))
                    return true;

                ttlSb.Clear();
                int tl = NativeMethods.GetWindowText(h, ttlSb, ttlSb.Capacity);
                if (tl > 0)
                {
                    rawTitle = ttlSb.ToString().Trim();
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (string.IsNullOrWhiteSpace(rawTitle) ||
                rawTitle.Equals("网易云音乐", StringComparison.OrdinalIgnoreCase) ||
                rawTitle.Equals("NetEase Cloud Music", StringComparison.OrdinalIgnoreCase) ||
                rawTitle.Equals("DesktopLyrics", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int sep = rawTitle.LastIndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0)
            {
                title = rawTitle[..sep].Trim();
                artist = rawTitle[(sep + 3)..].Trim();
            }
            else
            {
                title = rawTitle;
            }
            return !string.IsNullOrWhiteSpace(title);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeForMatch(string s) =>
        s.Replace(" ", "").Replace("\t", "").Trim();

    private static bool IsCloudMusicAppId(string appId) =>
        !string.IsNullOrWhiteSpace(appId) &&
        (appId.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
         appId.Contains("NetEase", StringComparison.OrdinalIgnoreCase));

    private static async Task<CachedCoverInfo?> DecodeThumbnailBgraAsync(IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbRef.OpenReadAsync();
            if (stream == null || stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
                return null;

            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            uint srcW = decoder.PixelWidth;
            uint srcH = decoder.PixelHeight;
            if (srcW == 0 || srcH == 0)
                return null;

            const double maxDim = 104.0;
            uint dstW = srcW;
            uint dstH = srcH;
            if (srcW > maxDim || srcH > maxDim)
            {
                double ratio = Math.Min(maxDim / srcW, maxDim / srcH);
                dstW = Math.Max(1u, (uint)Math.Round(srcW * ratio));
                dstH = Math.Max(1u, (uint)Math.Round(srcH * ratio));
            }

            var transform = new BitmapTransform
            {
                ScaledWidth = dstW,
                ScaledHeight = dstH,
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            PixelDataProvider provider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);

            byte[] bgra = provider.DetachPixelData();
            if (bgra == null || bgra.Length < dstW * dstH * 4)
                return null;

            bool hasDom = AppIconColorExtractor.TryExtractDominantColor((int)dstW, (int)dstH, bgra, out byte dr, out byte dg, out byte db);
            if (hasDom)
            {
                (dr, dg, db) = AppIconColorExtractor.BuildAccentBarColor(dr, dg, db);
            }

            return new CachedCoverInfo(bgra, (int)dstW, (int)dstH, hasDom, dr, dg, db);
        }
        catch
        {
            return null;
        }
    }

    private void CacheThumbnail(string trackKey, CachedCoverInfo coverInfo)
    {
        lock (_gate)
        {
            if (!_thumbnailCache.ContainsKey(trackKey))
            {
                _thumbnailOrder.Enqueue(trackKey);
                while (_thumbnailOrder.Count > 32)
                {
                    string oldest = _thumbnailOrder.Dequeue();
                    _thumbnailCache.TryRemove(oldest, out _);
                }
            }
            _thumbnailCache[trackKey] = coverInfo;
        }
    }

    public bool TryMatchSessionForProcess(string? processName, out MediaTrackSnapshot? snapshot)
    {
        snapshot = null;
        string cleanProc = BindTargetRule.CleanProcessName(processName);
        if (string.IsNullOrWhiteSpace(cleanProc))
            return false;

        List<MediaTrackSnapshot> candidates;
        string currentKey = GetCurrentSessionKey();

        lock (_gate)
        {
            candidates = _snapshots.Values
                .Where(s => IsAppMatchProcess(s.SourceAppUserModelId, cleanProc))
                .ToList();
        }

        if (candidates.Count == 0)
            return false;

        snapshot = candidates
            .OrderByDescending(s => IsExactAppMatch(s.SourceAppUserModelId, cleanProc))
            .ThenByDescending(s => s.IsPlaying)
            .ThenByDescending(s => string.Equals(s.SessionKey, currentKey, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => !string.IsNullOrWhiteSpace(s.Title))
            .FirstOrDefault();

        return snapshot != null;
    }

    public MediaTrackSnapshot? GetBestActiveSnapshot(string? preferredProcessName = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredProcessName) &&
            TryMatchSessionForProcess(preferredProcessName, out var matched) &&
            matched != null)
        {
            return matched;
        }

        string currentKey = GetCurrentSessionKey();
        lock (_gate)
        {
            return _snapshots.Values
                .OrderByDescending(s => s.IsPlaying)
                .ThenByDescending(s => string.Equals(s.SessionKey, currentKey, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(s => !string.IsNullOrWhiteSpace(s.Title))
                .FirstOrDefault();
        }
    }

    public HashSet<string> GetCurrentlyPlayingProcessHints()
    {
        var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var snap in _snapshots.Values)
            {
                if (!snap.IsPlaying || string.IsNullOrWhiteSpace(snap.SourceAppUserModelId))
                    continue;

                string raw = snap.SourceAppUserModelId.Trim();
                string baseName = BindTargetRule.CleanProcessName(Path.GetFileNameWithoutExtension(raw));
                if (!string.IsNullOrWhiteSpace(baseName))
                    hints.Add(baseName);

                if (raw.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
                    raw.Contains("NetEase", StringComparison.OrdinalIgnoreCase))
                    hints.Add("cloudmusic");
                else if (raw.Contains("QQMusic", StringComparison.OrdinalIgnoreCase))
                    hints.Add("QQMusic");
                else if (raw.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                    hints.Add("Spotify");
                else if (raw.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase))
                    hints.Add("AppleMusic");
                else if (raw.Contains("kugou", StringComparison.OrdinalIgnoreCase))
                    hints.Add("KuGou");
                else if (raw.Contains("kuwo", StringComparison.OrdinalIgnoreCase))
                    hints.Add("kwmusic");
                else if (raw.Contains("msedge", StringComparison.OrdinalIgnoreCase))
                    hints.Add("msedge");
                else if (raw.Contains("chrome", StringComparison.OrdinalIgnoreCase))
                    hints.Add("chrome");
                else if (raw.Contains("firefox", StringComparison.OrdinalIgnoreCase))
                    hints.Add("firefox");
            }
        }
        return hints;
    }

    public async Task<bool> TryTogglePlayPauseAsync(string? sessionKey)
    {
        var tracked = GetTrackedSessionByKey(sessionKey);
        if (tracked == null) return false;
        try
        {
            bool ok = await tracked.Session.TryTogglePlayPauseAsync();
            if (ok) ScheduleDelayedRefresh(tracked);
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TrySkipPreviousAsync(string? sessionKey)
    {
        var tracked = GetTrackedSessionByKey(sessionKey);
        if (tracked == null) return false;
        try
        {
            bool ok = await tracked.Session.TrySkipPreviousAsync();
            if (ok) ScheduleDelayedRefresh(tracked);
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TrySkipNextAsync(string? sessionKey)
    {
        var tracked = GetTrackedSessionByKey(sessionKey);
        if (tracked == null) return false;
        try
        {
            bool ok = await tracked.Session.TrySkipNextAsync();
            if (ok) ScheduleDelayedRefresh(tracked);
            return ok;
        }
        catch
        {
            return false;
        }
    }

    private TrackedSession? GetTrackedSessionByKey(string? sessionKey)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(sessionKey) && _trackedSessions.TryGetValue(sessionKey, out var exact))
                return exact;
            string currentKey = GetCurrentSessionKey();
            if (!string.IsNullOrWhiteSpace(currentKey) && _trackedSessions.TryGetValue(currentKey, out var cur))
                return cur;
            return _trackedSessions.Values.FirstOrDefault();
        }
    }

    private string GetCurrentSessionKey()
    {
        try
        {
            var cur = _manager?.GetCurrentSession();
            if (cur == null) return "";
            string curAppId = SafeGetAppId(cur);

            lock (_gate)
            {
                var exact = _trackedSessions.Values.FirstOrDefault(t => SafeSessionsEqual(t.Session, cur));
                if (exact != null) return exact.Key;

                var byApp = _trackedSessions.Values
                    .Where(t => string.Equals(t.AppId, curAppId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return byApp.Count == 1 ? byApp[0].Key : "";
            }
        }
        catch
        {
            return "";
        }
    }

    private static string SafeGetAppId(GlobalSystemMediaTransportControlsSession session)
    {
        try { return (session.SourceAppUserModelId ?? "").Trim(); }
        catch { return ""; }
    }

    private static bool SafeSessionsEqual(
        GlobalSystemMediaTransportControlsSession a,
        GlobalSystemMediaTransportControlsSession b)
    {
        try { return ReferenceEquals(a, b) || a.Equals(b); }
        catch { return false; }
    }

    private static bool IsExactAppMatch(string sourceAppId, string cleanProc)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
        string file = Path.GetFileNameWithoutExtension(sourceAppId.Trim());
        return string.Equals(file, cleanProc, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(sourceAppId.Trim(), cleanProc, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAppMatchProcess(string sourceAppId, string cleanProc)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
        if (IsExactAppMatch(sourceAppId, cleanProc)) return true;

        if (sourceAppId.Contains(cleanProc, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(cleanProc, "cloudmusic", StringComparison.OrdinalIgnoreCase) &&
            IsCloudMusicAppId(sourceAppId))
        {
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _keepFreshTimer?.Dispose(); } catch { }
        _keepFreshTimer = null;

        if (_manager != null)
        {
            try
            {
                _manager.SessionsChanged -= OnSessionsChanged;
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            }
            catch { }
            _manager = null;
        }

        List<TrackedSession> sessions;
        lock (_gate)
        {
            sessions = _trackedSessions.Values.ToList();
            _trackedSessions.Clear();
            _snapshots.Clear();
            _thumbnailCache.Clear();
            _thumbnailOrder.Clear();
        }

        foreach (var s in sessions)
        {
            UnhookSession(s);
        }
    }
}
