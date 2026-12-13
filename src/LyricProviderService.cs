using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

public sealed record LyricLine(TimeSpan Timestamp, string Text);

/// <summary>
/// 异步双源（网易云公开接口 + LRCLIB 回退）LRC 歌词拉取、LRU 缓存与 100ms 进度推算服务。
/// </summary>
public sealed class LyricProviderService : IDisposable
{
    private static readonly HttpClient s_http = CreateHttpClient();
    private static readonly Regex s_lrcLineRegex = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _tickTimer;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, List<LyricLine>> _lruCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lruOrder = new();

    private CancellationTokenSource? _fetchCts;
    private MediaTrackSnapshot? _currentSnapshot;
    private List<LyricLine> _currentLines = [];
    private string _activeQueryKey = "";
    private string _inFlightQueryKey = "";
    private bool _miniPlayerVisible;
    private bool _desktopLyricsEnabled;
    private bool _disposed;

    public string CurrentLyricText { get; private set; } = "";
    public double CurrentProgressRatio { get; private set; }
    public event Action<string>? CurrentLyricChanged;
    public event Action? ProgressUpdated;

    public LyricProviderService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _tickTimer = _dispatcher.CreateTimer();
        _tickTimer.Interval = TimeSpan.FromMilliseconds(100);
        _tickTimer.Tick += (_, _) => EvaluateCurrentLyric();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) EdgeStudio/3.4");
        return client;
    }

    public void SetConsumerState(bool miniPlayerVisible, bool desktopLyricsEnabled)
    {
        if (_disposed) return;
        if (_miniPlayerVisible == miniPlayerVisible && _desktopLyricsEnabled == desktopLyricsEnabled)
            return;

        _miniPlayerVisible = miniPlayerVisible;
        _desktopLyricsEnabled = desktopLyricsEnabled;

        if ((_miniPlayerVisible || _desktopLyricsEnabled) && _currentSnapshot != null)
        {
            EnsureFetchForSnapshot(_currentSnapshot);
        }

        UpdateTimerState();
        EvaluateCurrentLyric();
    }

    public void UpdatePlaybackSnapshot(MediaTrackSnapshot? snapshot)
    {
        if (_disposed) return;
        _currentSnapshot = snapshot;

        if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.Title))
        {
            _activeQueryKey = "";
            _currentLines = [];
            CancelPendingFetch();
            UpdateTimerState();
            SetCurrentLyric("");
            return;
        }

        string queryKey = BuildQueryKey(snapshot.Title, snapshot.Artist);
        if (!string.Equals(queryKey, _activeQueryKey, StringComparison.Ordinal))
        {
            _activeQueryKey = queryKey;
            _currentLines = [];
            SetCurrentLyric("");

            if (TryGetCachedLines(queryKey, out var cached))
            {
                _currentLines = cached;
            }
            else if (_miniPlayerVisible || _desktopLyricsEnabled)
            {
                EnsureFetchForSnapshot(snapshot);
            }
        }

        UpdateTimerState();
        EvaluateCurrentLyric();
    }

    private void EnsureFetchForSnapshot(MediaTrackSnapshot snapshot)
    {
        string queryKey = BuildQueryKey(snapshot.Title, snapshot.Artist);
        if (string.IsNullOrWhiteSpace(snapshot.Title)) return;

        if (TryGetCachedLines(queryKey, out var cached))
        {
            _currentLines = cached;
            EvaluateCurrentLyric();
            return;
        }

        if (string.Equals(_inFlightQueryKey, queryKey, StringComparison.Ordinal))
        {
            return;
        }

        CancelPendingFetch();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        _inFlightQueryKey = queryKey;
        _ = FetchAndApplyAsync(queryKey, snapshot.Title, snapshot.Artist, cts.Token);
    }

    private async Task FetchAndApplyAsync(string queryKey, string title, string artist, CancellationToken ct)
    {
        try
        {
            var lines = await FetchLyricsDualSourceAsync(title, artist, ct);
            if (ct.IsCancellationRequested || _disposed) return;

            PutCache(queryKey, lines);

            _dispatcher.TryEnqueue(() =>
            {
                if (ct.IsCancellationRequested || _disposed) return;
                if (string.Equals(_activeQueryKey, queryKey, StringComparison.Ordinal))
                {
                    _currentLines = lines;
                    EvaluateCurrentLyric();
                }
            });
        }
        catch
        {
            // 静默降级
        }
        finally
        {
            if (string.Equals(_inFlightQueryKey, queryKey, StringComparison.Ordinal))
            {
                _inFlightQueryKey = "";
            }
        }
    }

    private static async Task<List<LyricLine>> FetchLyricsDualSourceAsync(string title, string artist, CancellationToken ct)
    {
        string rawLrc = await TryFetchFromNeteaseAsync(title, artist, ct);
        if (string.IsNullOrWhiteSpace(rawLrc) && !ct.IsCancellationRequested)
        {
            rawLrc = await TryFetchFromLrcLibAsync(title, artist, ct);
        }

        return string.IsNullOrWhiteSpace(rawLrc) ? [] : ParseLrc(rawLrc);
    }

    private static async Task<string> TryFetchFromNeteaseAsync(string title, string artist, CancellationToken ct)
    {
        try
        {
            string query = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
            string searchUrl = $"https://music.163.com/api/search/get/web?s={Uri.EscapeDataString(query)}&type=1&limit=3";

            using var req = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            using var resp = await s_http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return "";

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array)
            {
                return "";
            }

            long bestId = 0;
            foreach (var song in songs.EnumerateArray())
            {
                if (!song.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long id))
                    continue;
                if (bestId == 0) bestId = id;

                string sName = song.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                if (sName.Equals(title, StringComparison.OrdinalIgnoreCase))
                {
                    bestId = id;
                    break;
                }
            }

            if (bestId == 0) return "";

            string lyricUrl = $"https://music.163.com/api/song/lyric?id={bestId}&lv=1&tv=-1";
            using var lReq = new HttpRequestMessage(HttpMethod.Get, lyricUrl);
            lReq.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            using var lResp = await s_http.SendAsync(lReq, ct);
            if (!lResp.IsSuccessStatusCode) return "";

            string lJson = await lResp.Content.ReadAsStringAsync(ct);
            using var lDoc = JsonDocument.Parse(lJson);
            if (lDoc.RootElement.TryGetProperty("lrc", out var lrcObj) &&
                lrcObj.TryGetProperty("lyric", out var lyricEl))
            {
                return lyricEl.GetString() ?? "";
            }
        }
        catch { }

        return "";
    }

    private static async Task<string> TryFetchFromLrcLibAsync(string title, string artist, CancellationToken ct)
    {
        try
        {
            string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var resp = await s_http.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("syncedLyrics", out var synced) &&
                    synced.ValueKind == JsonValueKind.String)
                {
                    string? text = synced.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }

            string query = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
            string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";
            using var sResp = await s_http.GetAsync(searchUrl, ct);
            if (!sResp.IsSuccessStatusCode) return "";

            string sJson = await sResp.Content.ReadAsStringAsync(ct);
            using var sDoc = JsonDocument.Parse(sJson);
            if (sDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in sDoc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("syncedLyrics", out var synced) &&
                        synced.ValueKind == JsonValueKind.String)
                    {
                        string? text = synced.GetString();
                        if (!string.IsNullOrWhiteSpace(text)) return text;
                    }
                }
            }
        }
        catch { }

        return "";
    }

    private static List<LyricLine> ParseLrc(string rawLrc)
    {
        var result = new List<LyricLine>();
        string[] rawLines = rawLrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (string raw in rawLines)
        {
            var matches = s_lrcLineRegex.Matches(raw);
            if (matches.Count == 0) continue;

            int lastEnd = matches[^1].Index + matches[^1].Length;
            string lyricText = lastEnd < raw.Length ? raw[lastEnd..].Trim() : "";
            if (string.IsNullOrWhiteSpace(lyricText)) continue;

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, out int min)) continue;
                if (!int.TryParse(m.Groups[2].Value, out int sec)) continue;

                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value;
                    if (int.TryParse(frac, out int rawFrac))
                    {
                        ms = frac.Length switch
                        {
                            1 => rawFrac * 100,
                            2 => rawFrac * 10,
                            _ => Math.Min(999, rawFrac)
                        };
                    }
                }

                var ts = TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec) + TimeSpan.FromMilliseconds(ms);
                result.Add(new LyricLine(ts, lyricText));
            }
        }

        result.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
        return result;
    }

    private void UpdateTimerState()
    {
        bool needTimer = (_miniPlayerVisible || _desktopLyricsEnabled) &&
                         _currentSnapshot is { IsPlaying: true } &&
                         !string.IsNullOrWhiteSpace(_currentSnapshot.Title);

        if (needTimer)
        {
            if (!_tickTimer.IsRunning) _tickTimer.Start();
        }
        else
        {
            if (_tickTimer.IsRunning) _tickTimer.Stop();
        }
    }

    private void EvaluateCurrentLyric()
    {
        if (_disposed) return;

        var snap = _currentSnapshot;
        if (snap == null)
        {
            UpdateProgressRatio(0.0);
            SetCurrentLyric("");
            return;
        }

        TimeSpan effectivePos = snap.IsPlaying
            ? snap.Position + (DateTimeOffset.UtcNow - snap.LastUpdatedTimeUtc)
            : snap.Position;

        if (effectivePos < TimeSpan.Zero)
            effectivePos = TimeSpan.Zero;
        if (snap.Duration > TimeSpan.Zero && effectivePos > snap.Duration)
            effectivePos = snap.Duration;

        double ratio = snap.Duration > TimeSpan.Zero
            ? Math.Clamp(effectivePos.TotalSeconds / snap.Duration.TotalSeconds, 0.0, 1.0)
            : 0.0;
        UpdateProgressRatio(ratio);

        if (_currentLines.Count == 0)
        {
            SetCurrentLyric("");
            return;
        }

        // 二分查找最后一个 Timestamp <= effectivePos 的歌词行
        int lo = 0, hi = _currentLines.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_currentLines[mid].Timestamp <= effectivePos)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        SetCurrentLyric(found >= 0 ? _currentLines[found].Text : "");
    }

    private void UpdateProgressRatio(double ratio)
    {
        if (Math.Abs(CurrentProgressRatio - ratio) < 0.004)
            return;
        CurrentProgressRatio = ratio;
        ProgressUpdated?.Invoke();
    }

    private void SetCurrentLyric(string text)
    {
        if (string.Equals(CurrentLyricText, text, StringComparison.Ordinal))
            return;
        CurrentLyricText = text;
        CurrentLyricChanged?.Invoke(text);
    }

    private static string BuildQueryKey(string title, string artist) =>
        $"{title.Trim().ToLowerInvariant()}|{artist.Trim().ToLowerInvariant()}";

    private bool TryGetCachedLines(string key, out List<LyricLine> lines)
    {
        lock (_cacheGate)
        {
            if (_lruCache.TryGetValue(key, out var hit))
            {
                _lruOrder.Remove(key);
                _lruOrder.AddFirst(key);
                lines = hit;
                return true;
            }
        }
        lines = [];
        return false;
    }

    private void PutCache(string key, List<LyricLine> lines)
    {
        lock (_cacheGate)
        {
            if (_lruCache.ContainsKey(key))
            {
                _lruOrder.Remove(key);
            }
            else if (_lruOrder.Count >= 64 && _lruOrder.Last is { } last)
            {
                _lruCache.Remove(last.Value);
                _lruOrder.RemoveLast();
            }

            _lruCache[key] = lines;
            _lruOrder.AddFirst(key);
        }
    }

    private void CancelPendingFetch()
    {
        _inFlightQueryKey = "";
        try { _fetchCts?.Cancel(); } catch { }
        try { _fetchCts?.Dispose(); } catch { }
        _fetchCts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tickTimer.Stop();
        CancelPendingFetch();
    }
}
