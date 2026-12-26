using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

public sealed record LyricLine(TimeSpan Timestamp, string Text, string Translation = "");

/// <summary>
/// 异步双源（网易云双语接口 + LRCLIB 回退 + 本地 .lrc 优先）歌词服务：
/// 支持多维时长匹配打分、候选词源循环切换、磁盘持久化缓存、网络失败短期冷却不锁死、时间轴偏移与行内滚动进度推算。
/// </summary>
public sealed class LyricProviderService : IDisposable
{
    private static readonly HttpClient s_http = CreateHttpClient();
    private static readonly Regex s_lrcLineRegex = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _tickTimer;
    private readonly object _cacheGate = new();
    private static readonly object s_diskCacheGate = new();
    private readonly Dictionary<string, List<LyricLine>> _lruCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, long> _transientFailureCooldownUntil = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _candidateCursorMap = new(StringComparer.Ordinal);
    private Dictionary<string, string> _customLocalLrcPaths = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _fetchCts;
    private MediaTrackSnapshot? _currentSnapshot;
    private List<LyricLine> _currentLines = [];
    private string _activeQueryKey = "";
    private string _inFlightQueryKey = "";
    private int _fetchGeneration;
    private bool _miniPlayerVisible;
    private bool _desktopLyricsEnabled;
    private double _offsetSeconds;
    private bool _disposed;

    public string CurrentLyricText { get; private set; } = "";
    public string CurrentLyricTranslation { get; private set; } = "";
    public double CurrentLineProgress { get; private set; }
    public double CurrentProgressRatio { get; private set; }
    public string ActiveTrackQueryKey => _activeQueryKey;

    public event Action<string>? CurrentLyricChanged;
    public event Action? ProgressUpdated;

    private static string DiskCacheDir => Path.Combine(AppConfig.LocalAppDataConfigDir, "LyricsCache");

    static LyricProviderService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public LyricProviderService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _tickTimer = _dispatcher.CreateTimer();
        _tickTimer.Interval = TimeSpan.FromMilliseconds(85);
        _tickTimer.Tick += (_, _) => EvaluateCurrentLyric();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) EdgeStudio/3.7");
        return client;
    }

    public void ApplyBookmarkSettings(BookmarkGlobalSettings bookmark)
    {
        if (_disposed || bookmark == null) return;
        _offsetSeconds = bookmark.LyricOffsetSeconds;
        lock (_cacheGate)
        {
            _customLocalLrcPaths = new Dictionary<string, string>(bookmark.CustomLocalLrcPaths, StringComparer.OrdinalIgnoreCase);
        }
        EvaluateCurrentLyric();
    }

    public void BindLocalLrcForCurrentTrack(string lrcFilePath, BookmarkGlobalSettings bookmark)
    {
        if (_disposed || string.IsNullOrWhiteSpace(lrcFilePath) || !File.Exists(lrcFilePath))
            return;

        var snap = _currentSnapshot;
        string key = snap != null && !string.IsNullOrWhiteSpace(snap.Title)
            ? BuildQueryKey(snap.Title, snap.Artist)
            : _activeQueryKey;
        if (string.IsNullOrWhiteSpace(key))
            return;

        bookmark.CustomLocalLrcPaths[key] = lrcFilePath;
        lock (_cacheGate)
        {
            _customLocalLrcPaths[key] = lrcFilePath;
            _lruCache.Remove(key);
            _lruOrder.Remove(key);
            _transientFailureCooldownUntil.Remove(key);
        }

        if (TryLoadLocalLrcFile(lrcFilePath, out var localLines) && localLines.Count > 0)
        {
            PutMemoryCache(key, localLines);
            _currentLines = localLines;
            EvaluateCurrentLyric();
        }
    }

    public void CycleCandidateAndRefetch()
    {
        if (_disposed || _currentSnapshot == null || string.IsNullOrWhiteSpace(_currentSnapshot.Title))
            return;

        string key = BuildQueryKey(_currentSnapshot.Title, _currentSnapshot.Artist);
        int nextIdx;
        lock (_cacheGate)
        {
            _candidateCursorMap.TryGetValue(key, out int cur);
            nextIdx = cur + 1;
            _candidateCursorMap[key] = nextIdx;
            _lruCache.Remove(key);
            _lruOrder.Remove(key);
            _transientFailureCooldownUntil.Remove(key);
        }
        TryDeleteDiskCache(key);
        CancelPendingFetch();
        EnsureFetchForSnapshot(_currentSnapshot, candidateOffset: nextIdx, bypassCooldown: true);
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
            SetCurrentLyric("", "", 0.0);
            return;
        }

        string queryKey = BuildQueryKey(snapshot.Title, snapshot.Artist);
        if (!string.Equals(queryKey, _activeQueryKey, StringComparison.Ordinal))
        {
            _activeQueryKey = queryKey;
            _currentLines = [];
            SetCurrentLyric("", "", 0.0);

            if (TryResolveLocalOrCachedLines(queryKey, snapshot.Title, out var cached))
            {
                _currentLines = cached;
            }
            else if (_miniPlayerVisible || _desktopLyricsEnabled)
            {
                EnsureFetchForSnapshot(snapshot);
            }
        }
        else if (_currentLines.Count == 0 && (_miniPlayerVisible || _desktopLyricsEnabled))
        {
            // 若此前因网络瞬断未拉到歌词，冷却期过后自动重试而非永久空白
            EnsureFetchForSnapshot(snapshot);
        }

        UpdateTimerState();
        EvaluateCurrentLyric();
    }

    private bool TryResolveLocalOrCachedLines(string queryKey, string titleOnly, out List<LyricLine> lines)
    {
        string? localPath = null;
        lock (_cacheGate)
        {
            if (!_customLocalLrcPaths.TryGetValue(queryKey, out localPath))
            {
                _customLocalLrcPaths.TryGetValue(titleOnly.Trim().ToLowerInvariant(), out localPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(localPath) && TryLoadLocalLrcFile(localPath, out var localLines) && localLines.Count > 0)
        {
            PutMemoryCache(queryKey, localLines);
            lines = localLines;
            return true;
        }

        if (TryGetMemoryCache(queryKey, out var memHit) && memHit.Count > 0)
        {
            lines = memHit;
            return true;
        }

        if (TryLoadDiskCache(queryKey, out var diskHit) && diskHit.Count > 0)
        {
            PutMemoryCache(queryKey, diskHit);
            lines = diskHit;
            return true;
        }

        lines = [];
        return false;
    }

    private void EnsureFetchForSnapshot(MediaTrackSnapshot snapshot, int candidateOffset = -1, bool bypassCooldown = false)
    {
        string queryKey = BuildQueryKey(snapshot.Title, snapshot.Artist);
        if (string.IsNullOrWhiteSpace(snapshot.Title)) return;

        if (!bypassCooldown && TryResolveLocalOrCachedLines(queryKey, snapshot.Title, out var cached))
        {
            _currentLines = cached;
            EvaluateCurrentLyric();
            return;
        }

        if (!bypassCooldown && candidateOffset < 0 && string.Equals(_inFlightQueryKey, queryKey, StringComparison.Ordinal))
            return;

        int effectiveCandidateOffset = candidateOffset;
        lock (_cacheGate)
        {
            if (!bypassCooldown &&
                _transientFailureCooldownUntil.TryGetValue(queryKey, out long until) &&
                Environment.TickCount64 < until)
            {
                return;
            }
            if (effectiveCandidateOffset < 0)
            {
                _candidateCursorMap.TryGetValue(queryKey, out effectiveCandidateOffset);
            }
        }

        CancelPendingFetch();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        _inFlightQueryKey = queryKey;
        int generation = Interlocked.Increment(ref _fetchGeneration);
        _ = FetchAndApplyAsync(queryKey, snapshot.Title, snapshot.Artist, snapshot.Duration, Math.Max(0, effectiveCandidateOffset), generation, cts.Token);
    }

    private async Task FetchAndApplyAsync(
        string queryKey,
        string title,
        string artist,
        TimeSpan duration,
        int candidateIndex,
        int generation,
        CancellationToken ct)
    {
        try
        {
            var lines = await FetchLyricsDualSourceAsync(title, artist, duration, candidateIndex, ct);
            if (ct.IsCancellationRequested || _disposed) return;

            if (lines.Count > 0)
            {
                // 仅当真正拉取到有效歌词时才写入内存 LRU 与磁盘缓存，杜绝网络瞬断后把空结果永久缓存锁死
                lock (_cacheGate)
                {
                    _transientFailureCooldownUntil.Remove(queryKey);
                }
                PutMemoryCache(queryKey, lines);
                SaveDiskCacheSafe(queryKey, lines);
            }
            else
            {
                // 未搜到或网络抖动：仅设置 20 秒短期防刷冷却，允许稍后自动或手动重试
                lock (_cacheGate)
                {
                    _transientFailureCooldownUntil[queryKey] = Environment.TickCount64 + 20_000;
                }
            }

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
            lock (_cacheGate)
            {
                _transientFailureCooldownUntil[queryKey] = Environment.TickCount64 + 15_000;
            }
        }
        finally
        {
            if (Volatile.Read(ref _fetchGeneration) == generation &&
                string.Equals(_inFlightQueryKey, queryKey, StringComparison.Ordinal))
            {
                _inFlightQueryKey = "";
            }
        }
    }

    private static async Task<List<LyricLine>> FetchLyricsDualSourceAsync(
        string title,
        string artist,
        TimeSpan duration,
        int candidateIndex,
        CancellationToken ct)
    {
        var neteaseLines = await TryFetchFromNeteaseAsync(title, artist, duration, candidateIndex, ct);
        if (neteaseLines.Count > 0)
            return neteaseLines;

        if (!ct.IsCancellationRequested)
        {
            string rawLrc = await TryFetchFromLrcLibAsync(title, artist, duration, candidateIndex, ct);
            if (!string.IsNullOrWhiteSpace(rawLrc))
                return ParseBilingualLrc(rawLrc, null);
        }

        return [];
    }

    private static double ScoreCandidate(string candTitle, string candArtist, double candDurationSec, string targetTitle, string targetArtist, double targetDurationSec)
    {
        double score = 0;
        string ct = candTitle.Trim();
        string tt = targetTitle.Trim();

        if (ct.Equals(tt, StringComparison.OrdinalIgnoreCase))
            score += 60;
        else if (ct.StartsWith(tt, StringComparison.OrdinalIgnoreCase) || tt.StartsWith(ct, StringComparison.OrdinalIgnoreCase))
            score += 38;
        else if (ct.Contains(tt, StringComparison.OrdinalIgnoreCase) || tt.Contains(ct, StringComparison.OrdinalIgnoreCase))
            score += 22;

        // 避免原版歌曲误配 Live / 伴奏 / DJ 版（除非原歌名本身含对应标签）
        string[] noisyTags = ["live", "伴奏", "inst", "instrumental", "remix", "dj", "cover", "翻唱"];
        foreach (string tag in noisyTags)
        {
            bool targetHas = tt.Contains(tag, StringComparison.OrdinalIgnoreCase);
            bool candHas = ct.Contains(tag, StringComparison.OrdinalIgnoreCase);
            if (candHas && !targetHas) score -= 24;
            else if (candHas && targetHas) score += 16;
        }

        if (!string.IsNullOrWhiteSpace(targetArtist) && !string.IsNullOrWhiteSpace(candArtist))
        {
            if (candArtist.Equals(targetArtist, StringComparison.OrdinalIgnoreCase))
                score += 45;
            else if (candArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) ||
                     targetArtist.Contains(candArtist, StringComparison.OrdinalIgnoreCase))
                score += 30;
            else
                score -= 12;
        }

        if (targetDurationSec > 5 && candDurationSec > 5)
        {
            double diff = Math.Abs(targetDurationSec - candDurationSec);
            if (diff <= 2.5) score += 45;
            else if (diff <= 6.0) score += 25;
            else if (diff > 18.0) score -= 35;
        }

        return score;
    }

    private static async Task<List<LyricLine>> TryFetchFromNeteaseAsync(
        string title,
        string artist,
        TimeSpan duration,
        int candidateIndex,
        CancellationToken ct)
    {
        try
        {
            string query = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
            string searchUrl = $"https://music.163.com/api/search/get/web?s={Uri.EscapeDataString(query)}&type=1&limit=8";

            using var req = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            using var resp = await s_http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return [];

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            double targetSec = duration.TotalSeconds;
            var candidates = new List<(long Id, double Score)>();
            foreach (var song in songs.EnumerateArray())
            {
                if (!song.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long id) || id <= 0)
                    continue;

                string sName = song.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                double sDurSec = song.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out double dMs) ? dMs / 1000.0 : 0;
                var artistBuilder = new StringBuilder();
                if (song.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in arts.EnumerateArray())
                    {
                        string an = a.TryGetProperty("name", out var anEl) ? (anEl.GetString() ?? "") : "";
                        if (!string.IsNullOrWhiteSpace(an))
                        {
                            if (artistBuilder.Length > 0) artistBuilder.Append('/');
                            artistBuilder.Append(an);
                        }
                    }
                }

                double score = ScoreCandidate(sName, artistBuilder.ToString(), sDurSec, title, artist, targetSec);
                candidates.Add((id, score));
            }

            if (candidates.Count == 0) return [];
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            long chosenId = candidates[candidateIndex % candidates.Count].Id;

            // tv=1 同时拉取官方双语翻译歌词 tlyric
            string lyricUrl = $"https://music.163.com/api/song/lyric?id={chosenId}&lv=1&tv=1";
            using var lReq = new HttpRequestMessage(HttpMethod.Get, lyricUrl);
            lReq.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            using var lResp = await s_http.SendAsync(lReq, ct);
            if (!lResp.IsSuccessStatusCode) return [];

            string lJson = await lResp.Content.ReadAsStringAsync(ct);
            using var lDoc = JsonDocument.Parse(lJson);
            string mainLrc = lDoc.RootElement.TryGetProperty("lrc", out var lrcObj) &&
                             lrcObj.TryGetProperty("lyric", out var lyricEl)
                ? (lyricEl.GetString() ?? "")
                : "";
            string transLrc = lDoc.RootElement.TryGetProperty("tlyric", out var tlrcObj) &&
                              tlrcObj.TryGetProperty("lyric", out var tlyricEl)
                ? (tlyricEl.GetString() ?? "")
                : "";

            return string.IsNullOrWhiteSpace(mainLrc) ? [] : ParseBilingualLrc(mainLrc, transLrc);
        }
        catch { }

        return [];
    }

    private static async Task<string> TryFetchFromLrcLibAsync(
        string title,
        string artist,
        TimeSpan duration,
        int candidateIndex,
        CancellationToken ct)
    {
        try
        {
            if (candidateIndex == 0)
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
            }

            string query = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
            string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";
            using var sResp = await s_http.GetAsync(searchUrl, ct);
            if (!sResp.IsSuccessStatusCode) return "";

            string sJson = await sResp.Content.ReadAsStringAsync(ct);
            using var sDoc = JsonDocument.Parse(sJson);
            if (sDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                double targetSec = duration.TotalSeconds;
                var ranked = new List<(string Lrc, double Score)>();
                foreach (var item in sDoc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("syncedLyrics", out var synced) ||
                        synced.ValueKind != JsonValueKind.String)
                        continue;

                    string? text = synced.GetString();
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    string tName = item.TryGetProperty("trackName", out var tn) ? (tn.GetString() ?? "") : "";
                    string aName = item.TryGetProperty("artistName", out var an) ? (an.GetString() ?? "") : "";
                    double dur = item.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out double dv) ? dv : 0;
                    ranked.Add((text, ScoreCandidate(tName, aName, dur, title, artist, targetSec)));
                }

                if (ranked.Count > 0)
                {
                    ranked.Sort((a, b) => b.Score.CompareTo(a.Score));
                    return ranked[candidateIndex % ranked.Count].Lrc;
                }
            }
        }
        catch { }

        return "";
    }

    private static bool TryLoadLocalLrcFile(string path, out List<LyricLine> lines)
    {
        lines = [];
        try
        {
            if (!File.Exists(path)) return false;
            byte[] rawBytes = File.ReadAllBytes(path);
            string text = DecodeSmartText(rawBytes);
            lines = ParseBilingualLrc(text, null);
            return lines.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string DecodeSmartText(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return utf8Strict.GetString(bytes);
        }
        catch
        {
            try
            {
                return Encoding.GetEncoding(936).GetString(bytes);
            }
            catch
            {
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }

    public static List<LyricLine> ParseBilingualLrc(string mainLrc, string? transLrc)
    {
        var rawPrimary = ParseRawTimestampLines(mainLrc);
        if (rawPrimary.Count == 0) return [];

        var transList = !string.IsNullOrWhiteSpace(transLrc) ? ParseRawTimestampLines(transLrc!) : [];
        var usedTransIndices = transList.Count > 0 ? new HashSet<int>() : null;

        // 若没有独立 transLrc，自动识别同一本地 .lrc 中相同或微偏移（<=90ms）时间戳紧邻的第二行作为双语翻译
        var merged = new List<LyricLine>(rawPrimary.Count);
        for (int i = 0; i < rawPrimary.Count; i++)
        {
            var cur = rawPrimary[i];
            string trans = "";
            if (transList.Count == 0 && i + 1 < rawPrimary.Count &&
                Math.Abs((rawPrimary[i + 1].Timestamp - cur.Timestamp).TotalMilliseconds) <= 90 &&
                !string.Equals(rawPrimary[i + 1].Text, cur.Text, StringComparison.OrdinalIgnoreCase))
            {
                trans = rawPrimary[i + 1].Text;
                i++; // 合并紧邻同轴译文行
            }
            else if (transList.Count > 0)
            {
                trans = FindClosestTranslation(transList, cur.Timestamp, usedTransIndices!);
            }

            if (string.Equals(trans, cur.Text, StringComparison.OrdinalIgnoreCase) || trans == "//")
                trans = "";

            merged.Add(new LyricLine(cur.Timestamp, cur.Text, trans));
        }

        return merged;
    }

    private static string FindClosestTranslation(
        List<(TimeSpan Timestamp, string Text)> transList,
        TimeSpan ts,
        HashSet<int> usedIndices)
    {
        int bestIdx = -1;
        double bestDiffMs = 240.0;
        for (int i = 0; i < transList.Count; i++)
        {
            if (usedIndices.Contains(i))
                continue;
            double diff = Math.Abs((transList[i].Timestamp - ts).TotalMilliseconds);
            if (diff <= bestDiffMs)
            {
                bestDiffMs = diff;
                bestIdx = i;
            }
        }
        if (bestIdx >= 0)
        {
            usedIndices.Add(bestIdx);
            return transList[bestIdx].Text;
        }
        return "";
    }

    private static List<(TimeSpan Timestamp, string Text)> ParseRawTimestampLines(string rawLrc)
    {
        var rawItems = new List<(TimeSpan Timestamp, int Order, string Text)>();
        string[] rawLines = rawLrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int orderSeq = 0;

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
                rawItems.Add((ts, orderSeq++, lyricText));
            }
        }

        // 严格保持相同时间戳下的原始行先后顺序（原文在前、译文在后），防止非稳定排序打乱双语行
        rawItems.Sort((a, b) =>
        {
            int cmp = a.Timestamp.CompareTo(b.Timestamp);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var result = new List<(TimeSpan Timestamp, string Text)>(rawItems.Count);
        for (int i = 0; i < rawItems.Count; i++)
            result.Add((rawItems[i].Timestamp, rawItems[i].Text));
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
            SetCurrentLyric("", "", 0.0);
            return;
        }

        TimeSpan rawPos = snap.IsPlaying
            ? snap.Position + (DateTimeOffset.UtcNow - snap.LastUpdatedTimeUtc)
            : snap.Position;

        if (rawPos < TimeSpan.Zero)
            rawPos = TimeSpan.Zero;
        if (snap.Duration > TimeSpan.Zero && rawPos > snap.Duration)
            rawPos = snap.Duration;

        double ratio = snap.Duration > TimeSpan.Zero
            ? Math.Clamp(rawPos.TotalSeconds / snap.Duration.TotalSeconds, 0.0, 1.0)
            : 0.0;
        UpdateProgressRatio(ratio);

        if (_currentLines.Count == 0)
        {
            SetCurrentLyric("", "", 0.0);
            return;
        }

        // 叠加用户调节的歌词时间轴微调偏移（正值 = 歌词提前显示，负值 = 歌词延后显示）
        TimeSpan effectivePos = rawPos + TimeSpan.FromSeconds(_offsetSeconds);
        if (effectivePos < TimeSpan.Zero)
            effectivePos = TimeSpan.Zero;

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

        if (found < 0)
        {
            SetCurrentLyric("", "", 0.0);
            return;
        }

        var line = _currentLines[found];
        TimeSpan nextTs = found + 1 < _currentLines.Count
            ? _currentLines[found + 1].Timestamp
            : (snap.Duration > line.Timestamp ? snap.Duration : line.Timestamp + TimeSpan.FromSeconds(5));
        double spanSec = Math.Max(0.8, (nextTs - line.Timestamp).TotalSeconds);
        double lineProg = Math.Clamp((effectivePos - line.Timestamp).TotalSeconds / spanSec, 0.0, 1.0);
        SetCurrentLyric(line.Text, line.Translation, lineProg);
    }

    private void UpdateProgressRatio(double ratio)
    {
        if (Math.Abs(CurrentProgressRatio - ratio) < 0.004)
            return;
        CurrentProgressRatio = ratio;
        ProgressUpdated?.Invoke();
    }

    private void SetCurrentLyric(string text, string translation, double lineProgress)
    {
        bool textChanged = !string.Equals(CurrentLyricText, text, StringComparison.Ordinal) ||
                           !string.Equals(CurrentLyricTranslation, translation, StringComparison.Ordinal);
        bool progChanged = Math.Abs(CurrentLineProgress - lineProgress) >= 0.015;
        CurrentLyricText = text;
        CurrentLyricTranslation = translation;
        CurrentLineProgress = lineProgress;

        if (textChanged)
            CurrentLyricChanged?.Invoke(text);
        else if (progChanged)
            ProgressUpdated?.Invoke();
    }

    public static string BuildQueryKey(string title, string artist) =>
        $"{title.Trim().ToLowerInvariant()}|{artist.Trim().ToLowerInvariant()}";

    private bool TryGetMemoryCache(string key, out List<LyricLine> lines)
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

    private void PutMemoryCache(string key, List<LyricLine> lines)
    {
        if (lines.Count == 0) return;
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

    private static string GetDiskCacheFilePath(string queryKey)
    {
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(queryKey));
        return Path.Combine(DiskCacheDir, Convert.ToHexString(hash).ToLowerInvariant() + ".json");
    }

    private sealed class DiskLyricItemDto
    {
        public long Ms { get; set; }
        public string T { get; set; } = "";
        public string Tr { get; set; } = "";
    }

    private static bool TryLoadDiskCache(string queryKey, out List<LyricLine> lines)
    {
        lines = [];
        try
        {
            string path = GetDiskCacheFilePath(queryKey);
            string json;
            lock (s_diskCacheGate)
            {
                if (!File.Exists(path)) return false;
                json = File.ReadAllText(path);
            }
            var dtos = JsonSerializer.Deserialize<List<DiskLyricItemDto>>(json);
            if (dtos == null || dtos.Count == 0) return false;
            lines = dtos.Select(d => new LyricLine(TimeSpan.FromMilliseconds(d.Ms), d.T ?? "", d.Tr ?? "")).ToList();
            return lines.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SaveDiskCacheSafe(string queryKey, List<LyricLine> lines)
    {
        if (lines.Count == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                var dtos = lines.Select(l => new DiskLyricItemDto
                {
                    Ms = (long)Math.Round(l.Timestamp.TotalMilliseconds),
                    T = l.Text,
                    Tr = l.Translation
                }).ToList();
                string payload = JsonSerializer.Serialize(dtos);

                lock (s_diskCacheGate)
                {
                    Directory.CreateDirectory(DiskCacheDir);
                    string path = GetDiskCacheFilePath(queryKey);
                    string tmpPath = path + ".tmp";
                    File.WriteAllText(tmpPath, payload);
                    File.Move(tmpPath, path, overwrite: true);

                    // LRU 控制磁盘歌词缓存不超过 200 首
                    var files = new DirectoryInfo(DiskCacheDir).GetFiles("*.json");
                    if (files.Length > 210)
                    {
                        foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - 200))
                        {
                            try { old.Delete(); } catch { }
                        }
                    }
                }
            }
            catch { }
        });
    }

    private static void TryDeleteDiskCache(string queryKey)
    {
        try
        {
            lock (s_diskCacheGate)
            {
                string path = GetDiskCacheFilePath(queryKey);
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch { }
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
