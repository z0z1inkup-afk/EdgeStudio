using System.Collections.Concurrent;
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

    private readonly object _gate = new();
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaTrackSnapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CachedCoverInfo?> _thumbnailCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _thumbnailOrder = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private bool _disposed;
    private int _initStarted;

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
        MediaStateChanged?.Invoke();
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

        var nextMap = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);
        var added = new List<(string Key, GlobalSystemMediaTransportControlsSession Session)>();
        var removed = new List<GlobalSystemMediaTransportControlsSession>();

        foreach (var s in currentList)
        {
            string key = BuildSessionKey(s);
            if (!string.IsNullOrEmpty(key) && !nextMap.ContainsKey(key))
            {
                nextMap[key] = s;
            }
        }

        lock (_gate)
        {
            foreach (var kv in _sessions)
            {
                if (!nextMap.ContainsKey(kv.Key))
                {
                    removed.Add(kv.Value);
                    _snapshots.Remove(kv.Key);
                }
            }

            foreach (var kv in nextMap)
            {
                if (!_sessions.ContainsKey(kv.Key))
                {
                    _sessions[kv.Key] = kv.Value;
                    added.Add((kv.Key, kv.Value));
                }
            }

            foreach (var kv in _sessions.ToList())
            {
                if (!nextMap.ContainsKey(kv.Key))
                {
                    _sessions.Remove(kv.Key);
                }
            }
        }

        foreach (var oldSession in removed)
        {
            UnhookSession(oldSession);
        }

        foreach (var (key, newSession) in added)
        {
            HookSession(newSession);
            await RefreshSessionSnapshotAsync(key, newSession, raiseChanged: false);
        }

        if (!_disposed)
        {
            MediaStateChanged?.Invoke();
        }
    }

    private void HookSession(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            session.MediaPropertiesChanged += OnSessionMediaPropertiesChanged;
            session.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
            session.TimelinePropertiesChanged += OnSessionTimelinePropertiesChanged;
        }
        catch { }
    }

    private void UnhookSession(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            session.MediaPropertiesChanged -= OnSessionMediaPropertiesChanged;
            session.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnSessionTimelinePropertiesChanged;
        }
        catch { }
    }

    private void OnSessionMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (_disposed) return;
        _ = RefreshSessionSnapshotAsync(BuildSessionKey(sender), sender, raiseChanged: true);
    }

    private void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed) return;
        _ = RefreshSessionSnapshotAsync(BuildSessionKey(sender), sender, raiseChanged: true);
    }

    private void OnSessionTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (_disposed) return;
        _ = RefreshSessionSnapshotAsync(BuildSessionKey(sender), sender, raiseChanged: true);
    }

    private async Task RefreshSessionSnapshotAsync(
        string sessionKey,
        GlobalSystemMediaTransportControlsSession session,
        bool raiseChanged)
    {
        if (_disposed || string.IsNullOrEmpty(sessionKey)) return;

        try
        {
            string appId = "";
            try { appId = session.SourceAppUserModelId ?? ""; } catch { }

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

            if (_disposed) return;

            string title = (props?.Title ?? "").Trim();
            string artist = (props?.Artist ?? "").Trim();
            string album = (props?.AlbumTitle ?? "").Trim();
            string trackKey = $"{appId}|{title}|{artist}|{album}";

            CachedCoverInfo? coverInfo = null;
            if (props?.Thumbnail != null)
            {
                if (_thumbnailCache.TryGetValue(trackKey, out var cachedCover))
                {
                    coverInfo = cachedCover;
                }
                else
                {
                    coverInfo = await DecodeThumbnailBgraAsync(props.Thumbnail);
                    CacheThumbnail(trackKey, coverInfo);
                }
            }

            if (_disposed) return;

            var snap = new MediaTrackSnapshot(
                sessionKey,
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

            lock (_gate)
            {
                if (_sessions.ContainsKey(sessionKey))
                {
                    _snapshots[sessionKey] = snap;
                }
            }

            if (raiseChanged && !_disposed)
            {
                MediaStateChanged?.Invoke();
            }
        }
        catch
        {
            // 会话在读取期间退出时忽略
        }
    }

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

    private void CacheThumbnail(string trackKey, CachedCoverInfo? coverInfo)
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
        var session = GetSessionByKey(sessionKey);
        if (session == null) return false;
        try
        {
            return await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TrySkipPreviousAsync(string? sessionKey)
    {
        var session = GetSessionByKey(sessionKey);
        if (session == null) return false;
        try
        {
            return await session.TrySkipPreviousAsync();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TrySkipNextAsync(string? sessionKey)
    {
        var session = GetSessionByKey(sessionKey);
        if (session == null) return false;
        try
        {
            return await session.TrySkipNextAsync();
        }
        catch
        {
            return false;
        }
    }

    private GlobalSystemMediaTransportControlsSession? GetSessionByKey(string? sessionKey)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(sessionKey) && _sessions.TryGetValue(sessionKey, out var exact))
                return exact;
            string currentKey = GetCurrentSessionKey();
            if (!string.IsNullOrWhiteSpace(currentKey) && _sessions.TryGetValue(currentKey, out var cur))
                return cur;
            return _sessions.Values.FirstOrDefault();
        }
    }

    private string GetCurrentSessionKey()
    {
        try
        {
            var cur = _manager?.GetCurrentSession();
            return cur != null ? BuildSessionKey(cur) : "";
        }
        catch
        {
            return "";
        }
    }

    private static string BuildSessionKey(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            string appId = (session.SourceAppUserModelId ?? "").Trim();
            int instHash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(session);
            return string.IsNullOrEmpty(appId) ? $"smtc#{instHash:X8}" : $"{appId}#{instHash:X8}";
        }
        catch
        {
            return "";
        }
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
            (sourceAppId.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
             sourceAppId.Contains("NetEase", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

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

        List<GlobalSystemMediaTransportControlsSession> sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToList();
            _sessions.Clear();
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
