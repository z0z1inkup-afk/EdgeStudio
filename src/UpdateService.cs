using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamEdgeHide;

public sealed class UpdateReleaseInfo
{
    public string TagName { get; init; } = "";
    public Version Version { get; init; } = new(0, 0, 0);
    public string Title { get; init; } = "";
    public string ReleaseNotesRaw { get; init; } = "";
    public string ReleaseNotesFormatted { get; init; } = "";
    public string HtmlUrl { get; init; } = UpdateService.ReleasesPageUrl;
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public string AssetName { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public long AssetSizeBytes { get; init; }
    public string? ExpectedSha256 { get; init; }
}

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool HasUpdate { get; init; }
    public Version CurrentVersion { get; init; } = UpdateService.CurrentVersion;
    public UpdateReleaseInfo? LatestRelease { get; init; }
    public string? ErrorMessage { get; init; }
    public DateTimeOffset CheckedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool UsedFallbackChannel { get; init; }
}

public enum UpdateProgressStage
{
    Downloading,
    Verifying,
    Extracting,
    ReadyToApply
}

public sealed record UpdateDownloadProgress(
    UpdateProgressStage Stage,
    double Percent,
    long BytesReceived,
    long TotalBytes,
    double BytesPerSecond,
    string StatusText);

public sealed class StagedUpdatePackage
{
    public required UpdateReleaseInfo Release { get; init; }
    public required string ZipPath { get; init; }
    public required string StageRootDir { get; init; }
    public required string SourceRootDir { get; init; }
    public string? ExpectedSha256 { get; init; }
    public required string ActualSha256 { get; init; }
}

/// <summary>
/// EdgeStudio 在线版本检测、SHA-256 校验、镜像加速下载与原子自更新调度服务。
/// </summary>
public sealed class UpdateService
{
    public const string RepoOwner = "z0z1inkup-afk";
    public const string RepoName = "EdgeStudio";
    public const string RepoUrl = "https://github.com/z0z1inkup-afk/EdgeStudio";
    public const string ReleasesPageUrl = "https://github.com/z0z1inkup-afk/EdgeStudio/releases";
    public const string LatestApiUrl = "https://api.github.com/repos/z0z1inkup-afk/EdgeStudio/releases/latest";
    public const string LatestWebUrl = "https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest";

    private static readonly string[] MirrorPrefixes =
    [
        "https://gh-proxy.com/",
        "https://ghfast.top/"
    ];

    private static readonly Lazy<Version> s_currentVersion = new(ResolveCurrentVersion);

    private static readonly HttpClient s_apiClient = CreateHttpClient(TimeSpan.FromSeconds(18), allowAutoRedirect: true);
    private static readonly HttpClient s_downloadClient = CreateHttpClient(Timeout.InfiniteTimeSpan, allowAutoRedirect: true);

    private static readonly Regex s_sha256Regex = new(
        @"(?<![0-9a-fA-F])([0-9a-fA-F]{64})(?![0-9a-fA-F])",
        RegexOptions.Compiled);

    public static Version CurrentVersion => s_currentVersion.Value;

    public static string CurrentVersionDisplay =>
        $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}";

    public static string UpdatesRootDir => Path.Combine(AppConfig.LocalAppDataConfigDir, "Updates");

    public static string LastUpdateErrorLogPath => Path.Combine(UpdatesRootDir, "last_update_error.txt");

    public static bool IsDevelopmentWorkspace =>
        Directory.Exists(Path.Combine(AppConfig.BaseDir, ".git")) &&
        File.Exists(Path.Combine(AppConfig.BaseDir, "src", "EdgeStudio.csproj"));

    private static HttpClient CreateHttpClient(TimeSpan timeout, bool allowAutoRedirect)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };
        var client = new HttpClient(handler)
        {
            Timeout = timeout
        };
        return client;
    }

    private static Version ResolveCurrentVersion()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                string clean = infoVer.Split('+', '-')[0].Trim();
                if (TryParseSemanticVersion(clean, out var parsedInfo))
                    return parsedInfo;
            }

            var asmVer = asm.GetName().Version;
            if (asmVer != null)
                return new Version(asmVer.Major, asmVer.Minor, Math.Max(0, asmVer.Build));
        }
        catch
        {
            // Fallback below
        }
        return new Version(3, 2, 0);
    }

    public static bool TryParseSemanticVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..];

        int cut = s.IndexOfAny(['-', '+']);
        if (cut >= 0)
            s = s[..cut];

        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 ||
            !int.TryParse(parts[0], out int major) ||
            !int.TryParse(parts[1], out int minor))
        {
            return false;
        }

        int build = 0;
        if (parts.Length >= 3 && !int.TryParse(parts[2], out build))
            return false;

        version = new Version(major, minor, Math.Max(0, build));
        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        Version current = CurrentVersion;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
            req.Headers.UserAgent.ParseAdd($"EdgeStudio/{current.Major}.{current.Minor}.{Math.Max(0, current.Build)}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await s_apiClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                var release = ParseReleaseFromApiJson(json);
                if (release != null)
                {
                    bool hasUpdate = release.Version > current;
                    return new UpdateCheckResult
                    {
                        Success = true,
                        HasUpdate = hasUpdate,
                        CurrentVersion = current,
                        LatestRelease = release,
                        CheckedAtUtc = DateTimeOffset.UtcNow
                    };
                }
            }
            else if ((int)resp.StatusCode is 403 or 429)
            {
                // API rate limit: fall back to web redirect probe
                var fallback = await TryFallbackLatestTagCheckAsync(current, ct);
                if (fallback != null)
                    return fallback;
            }
            else
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = current,
                    ErrorMessage = $"GitHub 返回状态码 {(int)resp.StatusCode}，请稍后重试或检查网络代理设置。",
                    CheckedAtUtc = DateTimeOffset.UtcNow
                };
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Try web redirect fallback once before surfacing network error
            try
            {
                var fallback = await TryFallbackLatestTagCheckAsync(current, ct);
                if (fallback != null)
                    return fallback;
            }
            catch
            {
                // Ignore fallback failure and report original readable error
            }

            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = current,
                ErrorMessage = BuildReadableNetworkError(ex),
                CheckedAtUtc = DateTimeOffset.UtcNow
            };
        }

        return new UpdateCheckResult
        {
            Success = false,
            CurrentVersion = current,
            ErrorMessage = "未能解析 GitHub Release 版本信息，请前往 Releases 页面手动查看。",
            CheckedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private async Task<UpdateCheckResult?> TryFallbackLatestTagCheckAsync(Version current, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestWebUrl);
        req.Headers.UserAgent.ParseAdd($"EdgeStudio/{current.Major}.{current.Minor}.{Math.Max(0, current.Build)}");

        using var resp = await s_apiClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        string? finalUrl = resp.RequestMessage?.RequestUri?.ToString();
        if (string.IsNullOrWhiteSpace(finalUrl))
            return null;

        const string marker = "/releases/tag/";
        int idx = finalUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;

        string tag = finalUrl[(idx + marker.Length)..].Trim().Split('?', '#')[0];
        if (!TryParseSemanticVersion(tag, out var remoteVer))
            return null;

        string normalizedTag = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag : "v" + tag;
        string assetName = $"EdgeStudio_{normalizedTag}_win-x64_portable.zip";
        string downloadUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{normalizedTag}/{assetName}";

        var release = new UpdateReleaseInfo
        {
            TagName = normalizedTag,
            Version = remoteVer,
            Title = $"EdgeStudio {normalizedTag}",
            ReleaseNotesRaw = "",
            ReleaseNotesFormatted = "当前通过 GitHub 备用通道获取到最新版本。点击「立即下载并更新」即可自动获取安装包，或前往 Releases 页面查看完整更新说明。",
            HtmlUrl = finalUrl,
            AssetName = assetName,
            DownloadUrl = downloadUrl,
            AssetSizeBytes = 0,
            ExpectedSha256 = null
        };

        return new UpdateCheckResult
        {
            Success = true,
            HasUpdate = remoteVer > current,
            CurrentVersion = current,
            LatestRelease = release,
            CheckedAtUtc = DateTimeOffset.UtcNow,
            UsedFallbackChannel = true
        };
    }

    private static UpdateReleaseInfo? ParseReleaseFromApiJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
            return null;
        if (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean())
            return null;

        string tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
        if (!TryParseSemanticVersion(tagName, out var remoteVer))
            return null;

        string title = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? tagName : tagName;
        string body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
        string htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubProp) &&
            DateTimeOffset.TryParse(pubProp.GetString(), out var parsedPub))
        {
            publishedAt = parsedPub;
        }

        string assetName = "";
        string downloadUrl = "";
        long assetSize = 0;
        string? digestSha256 = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            JsonElement? bestAsset = null;
            foreach (var item in assetsProp.EnumerateArray())
            {
                string? name = item.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("portable", StringComparison.OrdinalIgnoreCase))
                {
                    bestAsset = item;
                    break;
                }
                bestAsset ??= item;
            }

            if (bestAsset is JsonElement chosen)
            {
                assetName = chosen.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                downloadUrl = chosen.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() ?? "" : "";
                if (chosen.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long sz))
                    assetSize = sz;

                if (chosen.TryGetProperty("digest", out var digProp))
                {
                    string? dig = digProp.GetString();
                    if (!string.IsNullOrWhiteSpace(dig) &&
                        dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    {
                        string hex = dig["sha256:".Length..].Trim();
                        if (hex.Length == 64 && hex.All(Uri.IsHexDigit))
                            digestSha256 = hex.ToLowerInvariant();
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            string normalizedTag = tagName.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tagName : "v" + tagName;
            assetName = $"EdgeStudio_{normalizedTag}_win-x64_portable.zip";
            downloadUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{normalizedTag}/{assetName}";
        }

        digestSha256 ??= ExtractSha256FromReleaseBody(body);

        return new UpdateReleaseInfo
        {
            TagName = tagName,
            Version = remoteVer,
            Title = title,
            ReleaseNotesRaw = body,
            ReleaseNotesFormatted = FormatReleaseNotes(body),
            HtmlUrl = htmlUrl,
            PublishedAtUtc = publishedAt,
            AssetName = assetName,
            DownloadUrl = downloadUrl,
            AssetSizeBytes = assetSize,
            ExpectedSha256 = digestSha256
        };
    }

    private static string? ExtractSha256FromReleaseBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        // Prefer lines mentioning SHA-256 first
        string[] lines = body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("SHA-256", StringComparison.OrdinalIgnoreCase) ||
                lines[i].Contains("SHA256", StringComparison.OrdinalIgnoreCase))
            {
                var mSame = s_sha256Regex.Match(lines[i]);
                if (mSame.Success)
                    return mSame.Groups[1].Value.ToLowerInvariant();

                if (i + 1 < lines.Length)
                {
                    var mNext = s_sha256Regex.Match(lines[i + 1]);
                    if (mNext.Success)
                        return mNext.Groups[1].Value.ToLowerInvariant();
                }
            }
        }

        var mAny = s_sha256Regex.Match(body);
        return mAny.Success ? mAny.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static string FormatReleaseNotes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "暂无详细更新日志，可前往 GitHub Releases 页面查看详情。";

        var sb = new StringBuilder();
        foreach (string rawLine in raw.Split(['\r', '\n']))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line == "---")
                continue;

            // Skip anti-piracy boilerplate & SHA footer lines so update dialog highlights real features
            if (line.StartsWith("> [!WARNING]", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("永久完全免费", StringComparison.Ordinal) ||
                line.Contains("严禁盗卖", StringComparison.Ordinal) ||
                line.Contains("SHA-256", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith("> ", StringComparison.Ordinal))
                line = line[2..].Trim();

            while (line.StartsWith('#'))
                line = line[1..].TrimStart();

            line = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                line = "• " + line[2..].TrimStart();

            // Strip markdown links [text](url) -> text
            line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1");

            if (string.IsNullOrWhiteSpace(line))
                continue;

            sb.AppendLine(line);
        }

        string formatted = sb.ToString().Trim();
        if (formatted.Length > 2200)
            formatted = formatted[..2200].TrimEnd() + "\n…（更多详情请点击「前往 GitHub Releases」查看）";

        return string.IsNullOrWhiteSpace(formatted)
            ? "详见 GitHub Releases 发布页。"
            : formatted;
    }

    public async Task<StagedUpdatePackage> DownloadAndStageAsync(
        UpdateReleaseInfo release,
        bool useMirror,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default,
        string? customMirrorPrefix = null)
    {
        Directory.CreateDirectory(UpdatesRootDir);
        string safeTag = SanitizeFileToken(release.TagName);
        string partPath = Path.Combine(UpdatesRootDir, $"EdgeStudio_{safeTag}.zip.part");
        string zipPath = Path.Combine(UpdatesRootDir, $"EdgeStudio_{safeTag}.zip");
        string stageRoot = Path.Combine(UpdatesRootDir, $"stage_{safeTag}_{Guid.NewGuid():N}"[..Math.Min(36, 16 + safeTag.Length)]);

        TryDeleteFile(partPath);
        TryDeleteFile(zipPath);

        // Build candidate URLs: user custom mirror first (if set), built-in mirrors second, always falling back to official GitHub URL
        var urls = new List<string>();
        if (useMirror)
        {
            if (!string.IsNullOrWhiteSpace(customMirrorPrefix))
            {
                string normPrefix = customMirrorPrefix.Trim();
                if (!normPrefix.EndsWith('/')) normPrefix += "/";
                urls.Add(normPrefix + release.DownloadUrl);
            }
            foreach (string prefix in MirrorPrefixes)
            {
                string candidate = prefix + release.DownloadUrl;
                if (!urls.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    urls.Add(candidate);
            }
        }
        urls.Add(release.DownloadUrl);

        Exception? lastDownloadErr = null;
        bool downloaded = false;

        foreach (string url in urls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                TryDeleteFile(partPath);
                await DownloadFileAsync(url, partPath, release.AssetSizeBytes, progress, ct);
                downloaded = true;
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeleteFile(partPath);
                throw;
            }
            catch (Exception ex)
            {
                lastDownloadErr = ex;
                TryDeleteFile(partPath);
            }
        }

        if (!downloaded)
        {
            throw new InvalidOperationException(
                lastDownloadErr != null
                    ? BuildReadableNetworkError(lastDownloadErr)
                    : "更新包下载失败，请检查网络连接或尝试切换下载线路。");
        }

        if (File.Exists(zipPath))
            TryDeleteFile(zipPath);
        File.Move(partPath, zipPath);

        progress?.Report(new UpdateDownloadProgress(
            UpdateProgressStage.Verifying,
            92,
            0,
            0,
            0,
            "正在校验安装包 SHA-256 完整性..."));

        string actualSha256 = await ComputeFileSha256Async(zipPath, ct);
        if (!string.IsNullOrWhiteSpace(release.ExpectedSha256) &&
            !string.Equals(actualSha256, release.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(zipPath);
            throw new InvalidDataException("安装包 SHA-256 完整性校验未通过，已自动清理受损文件，请重试或切换为 GitHub 官方直连。");
        }

        progress?.Report(new UpdateDownloadProgress(
            UpdateProgressStage.Extracting,
            96,
            0,
            0,
            0,
            "正在解压并校验新版本文件..."));

        try
        {
            if (Directory.Exists(stageRoot))
                Directory.Delete(stageRoot, recursive: true);

            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, stageRoot, overwriteFiles: true), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteDirectory(stageRoot);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(stageRoot);
            throw new InvalidDataException($"更新包解压失败：{ex.Message}", ex);
        }

        string? sourceRoot = LocateExtractedPackageRoot(stageRoot);
        if (sourceRoot == null)
        {
            TryDeleteDirectory(stageRoot);
            throw new InvalidDataException("更新包结构校验失败：缺少 EdgeStudio.exe 或 app 核心文件。");
        }

        progress?.Report(new UpdateDownloadProgress(
            UpdateProgressStage.ReadyToApply,
            100,
            0,
            0,
            0,
            "校验通过，准备应用更新..."));

        return new StagedUpdatePackage
        {
            Release = release,
            ZipPath = zipPath,
            StageRootDir = stageRoot,
            SourceRootDir = sourceRoot,
            ExpectedSha256 = release.ExpectedSha256,
            ActualSha256 = actualSha256
        };
    }

    private static async Task DownloadFileAsync(
        string url,
        string destinationPartPath,
        long expectedSizeHint,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd($"EdgeStudio/{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}");

        using var resp = await s_downloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long totalBytes = resp.Content.Headers.ContentLength ?? expectedSizeHint;
        await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(
            destinationPartPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        var sw = Stopwatch.StartNew();
        long lastReportMs = 0;
        long lastBytes = 0;
        double speedBps = 0;

        progress?.Report(new UpdateDownloadProgress(
            UpdateProgressStage.Downloading,
            0,
            0,
            totalBytes,
            0,
            "正在连接下载节点..."));

        while (true)
        {
            using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            int read = await netStream.ReadAsync(buffer, readTimeoutCts.Token);
            if (read == 0)
                break;

            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;

            long elapsedMs = sw.ElapsedMilliseconds;
            if (elapsedMs - lastReportMs >= 160)
            {
                double dt = (elapsedMs - lastReportMs) / 1000.0;
                if (dt > 0)
                    speedBps = (totalRead - lastBytes) / dt;
                lastReportMs = elapsedMs;
                lastBytes = totalRead;

                double pct = totalBytes > 0 ? Math.Clamp(totalRead * 90.0 / totalBytes, 1, 90) : 0;
                progress?.Report(new UpdateDownloadProgress(
                    UpdateProgressStage.Downloading,
                    pct,
                    totalRead,
                    totalBytes,
                    speedBps,
                    "正在下载更新包..."));
            }
        }

        await fs.FlushAsync(ct);
        if (totalRead < 1024 * 1024)
            throw new InvalidDataException("下载的文件体积异常偏小，可能已被拦截或未完整传输。");
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string? LocateExtractedPackageRoot(string stageRoot)
    {
        if (!Directory.Exists(stageRoot))
            return null;

        if (HasRequiredPackageFiles(stageRoot))
            return stageRoot;

        foreach (string subDir in Directory.EnumerateDirectories(stageRoot))
        {
            if (HasRequiredPackageFiles(subDir))
                return subDir;
        }

        return null;
    }

    private static bool HasRequiredPackageFiles(string dir)
    {
        if (!File.Exists(Path.Combine(dir, "EdgeStudio.exe")) ||
            !File.Exists(Path.Combine(dir, "app", "EdgeStudio.exe")) ||
            !File.Exists(Path.Combine(dir, "app", "resources.pri")) ||
            !File.Exists(Path.Combine(dir, "app", "coreclr.dll")) ||
            !File.Exists(Path.Combine(dir, "app", "Assets", "brand_hero_3d.png")))
        {
            return false;
        }

        // 若更新包携带了内嵌字体目录，严格校验双静态 TTF 完整且非空（>1MB），防止损坏包覆盖线上版本
        string fontsDir = Path.Combine(dir, "app", "Assets", "Fonts");
        if (Directory.Exists(fontsDir))
        {
            string regFont = Path.Combine(fontsDir, "HarmonyOS_Sans_SC_Regular.ttf");
            string medFont = Path.Combine(fontsDir, "HarmonyOS_Sans_SC_Medium.ttf");
            if (!File.Exists(regFont) || !File.Exists(medFont))
                return false;

            try
            {
                if (new FileInfo(regFont).Length < 1024 * 1024 ||
                    new FileInfo(medFont).Length < 1024 * 1024)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 写入 PowerShell 5.1 兼容的原子替换与回滚脚本，并在独立进程中执行更新后自动重启。
    /// 返回 false 表示用户取消了 UAC 提权或启动脚本失败。
    /// </summary>
    public bool LaunchUpdaterAndExit(StagedUpdatePackage staged, bool relaunchSilent, out string? errorMessage)
    {
        errorMessage = null;
        if (IsDevelopmentWorkspace)
        {
            errorMessage = "当前运行在源码开发仓库目录，已禁止原地覆盖文件。";
            return false;
        }

        string installDir = AppConfig.BaseDir;
        bool requiresElevation = !CanWriteToDirectory(installDir);

        Directory.CreateDirectory(UpdatesRootDir);
        string scriptPath = Path.Combine(UpdatesRootDir, "apply_update.ps1");
        WriteUpdaterPowerShellScript(scriptPath);

        int currentPid = Environment.ProcessId;
        var args = new StringBuilder();
        args.Append("-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden ");
        args.Append($"-File {QuotePowerShellArg(scriptPath)} ");
        args.Append($"-AppPid {currentPid} ");
        args.Append($"-InstallDir {QuotePowerShellArg(installDir)} ");
        args.Append($"-SourceDir {QuotePowerShellArg(staged.SourceRootDir)} ");
        args.Append($"-ZipPath {QuotePowerShellArg(staged.ZipPath)} ");
        args.Append($"-StageRoot {QuotePowerShellArg(staged.StageRootDir)} ");
        args.Append($"-ErrorLogPath {QuotePowerShellArg(LastUpdateErrorLogPath)}");
        if (relaunchSilent)
            args.Append(" -Silent");
        if (App.IsRunningAsAdministrator)
            args.Append(" -WasAdmin");
        if (requiresElevation && !App.IsRunningAsAdministrator)
            args.Append(" -DeElevateRelaunch");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = args.ToString(),
                WorkingDirectory = UpdatesRootDir,
                UseShellExecute = requiresElevation,
                CreateNoWindow = !requiresElevation,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (requiresElevation)
                psi.Verb = "runas";

            Process.Start(psi);
            App.Current.ExitApplicationCleanly("SelfUpdate", terminateProcess: true);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = "已取消管理员权限授权，更新尚未应用。";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法启动更新安装程序：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Windows CRT / PowerShell 命令行参数安全双引号转义：防止磁盘根目录（如 E:\）尾随反斜杠将闭合双引号转义吞并。
    /// </summary>
    private static string QuotePowerShellArg(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        int backslashes = 0;
        foreach (char ch in value)
        {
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
        return sb.ToString();
    }

    public static void WriteUpdaterPowerShellScript(string scriptPath)
    {
        // Strictly PowerShell 5.1 compatible (no '&&'), saved as UTF-8 with BOM
        const string script = """
param(
    [int]$AppPid = 0,
    [string]$InstallDir = "",
    [string]$SourceDir = "",
    [string]$ZipPath = "",
    [string]$StageRoot = "",
    [string]$ErrorLogPath = "",
    [switch]$Silent,
    [switch]$WasAdmin,
    [switch]$DeElevateRelaunch
)

$ErrorActionPreference = "Stop"

function Invoke-RelaunchEdgeStudio([string]$ExePath, [string]$WorkDir, [bool]$RunSilent, [bool]$PreferDesktopUser) {
    if (-not (Test-Path -LiteralPath $ExePath)) { return }
    if ($PreferDesktopUser) {
        try {
            $shellApp = New-Object -ComObject Shell.Application
            $argStr = if ($RunSilent) { "--silent" } else { "" }
            $shellApp.ShellExecute($ExePath, $argStr, $WorkDir, "open", 1)
            return
        }
        catch {
            if (-not $RunSilent) {
                try {
                    Start-Process -FilePath "explorer.exe" -ArgumentList ('"' + $ExePath + '"')
                    return
                }
                catch {}
            }
        }
    }
    if ($RunSilent) {
        Start-Process -FilePath $ExePath -ArgumentList "--silent" -WorkingDirectory $WorkDir
    }
    else {
        Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir
    }
}

# 立刻切换工作目录离开安装目录，避免脚本进程自身占用 $InstallDir\app 句柄导致 Move-Item 失败
try { Set-Location -LiteralPath $env:TEMP } catch {}

# 1. 等待旧版本主进程完全退出（最长 20 秒）
for ($i = 0; $i -lt 80; $i++) {
    $p = Get-Process -Id $AppPid -ErrorAction SilentlyContinue
    if (-not $p) { break }
    Start-Sleep -Milliseconds 250
}

# 额外等待文件句柄完全释放
$oldAppExe = Join-Path (Join-Path $InstallDir "app") "EdgeStudio.exe"
for ($i = 0; $i -lt 20; $i++) {
    if (-not (Test-Path -LiteralPath $oldAppExe)) { break }
    try {
        $fs = [System.IO.File]::Open($oldAppExe, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        $fs.Close()
        break
    }
    catch {
        Start-Sleep -Milliseconds 200
    }
}

$appDir      = Join-Path $InstallDir "app"
$appBak      = Join-Path $InstallDir "app.bak_old"
$launcher    = Join-Path $InstallDir "EdgeStudio.exe"
$launcherBak = Join-Path $InstallDir "EdgeStudio.exe.bak"

# 等待外层 Launcher 看门狗释放根目录 EdgeStudio.exe 文件句柄（最长 10 秒）
for ($i = 0; $i -lt 50; $i++) {
    if (-not (Test-Path -LiteralPath $launcher)) { break }
    try {
        $lfs = [System.IO.File]::Open($launcher, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        $lfs.Close()
        break
    }
    catch {
        Start-Sleep -Milliseconds 200
    }
}
$srcApp      = Join-Path $SourceDir "app"
$srcLauncher = Join-Path $SourceDir "EdgeStudio.exe"
$srcReadme   = Join-Path $SourceDir "使用说明（必读）.txt"
$dstReadme   = Join-Path $InstallDir "使用说明（必读）.txt"

if (Test-Path -LiteralPath $appBak) { Remove-Item -LiteralPath $appBak -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path -LiteralPath $launcherBak) { Remove-Item -LiteralPath $launcherBak -Force -ErrorAction SilentlyContinue }

try {
    if (Test-Path -LiteralPath $appDir) {
        $moved = $false
        $lastMoveErr = $null
        for ($retry = 0; $retry -lt 15; $retry++) {
            try {
                Move-Item -LiteralPath $appDir -Destination $appBak -Force
                $moved = $true
                break
            }
            catch {
                $lastMoveErr = $_
                Start-Sleep -Milliseconds 300
            }
        }
        if (-not $moved) { throw $lastMoveErr }
    }
    if (Test-Path -LiteralPath $launcher) {
        Copy-Item -LiteralPath $launcher -Destination $launcherBak -Force
    }

    # 使用 Copy-Item 以 100% 兼容跨磁盘分区（例如 C:\ -> D:\）
    Copy-Item -LiteralPath $srcApp -Destination $appDir -Recurse -Force

    if (-not (Test-Path -LiteralPath (Join-Path $appDir "EdgeStudio.exe")) -or
        -not (Test-Path -LiteralPath (Join-Path $appDir "coreclr.dll"))) {
        throw "新版本核心文件复制不完整。"
    }
    $srcFontsDir = Join-Path $srcApp "Assets\Fonts"
    if (Test-Path -LiteralPath $srcFontsDir) {
        $dstFontsDir = Join-Path $appDir "Assets\Fonts"
        if (-not (Test-Path -LiteralPath (Join-Path $dstFontsDir "HarmonyOS_Sans_SC_Regular.ttf")) -or
            -not (Test-Path -LiteralPath (Join-Path $dstFontsDir "HarmonyOS_Sans_SC_Medium.ttf"))) {
            throw "新版本内置字体文件复制不完整。"
        }
    }

    Copy-Item -LiteralPath $srcLauncher -Destination $launcher -Force
    $srcManifest = Join-Path $SourceDir "EdgeStudio.VisualElementsManifest.xml"
    $dstManifest = Join-Path $InstallDir "EdgeStudio.VisualElementsManifest.xml"
    if (Test-Path -LiteralPath $srcManifest) {
        Copy-Item -LiteralPath $srcManifest -Destination $dstManifest -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $srcReadme) {
        Copy-Item -LiteralPath $srcReadme -Destination $dstReadme -Force -ErrorAction SilentlyContinue
    }

    # 轻触用户开始菜单中指向 EdgeStudio 的快捷方式时间戳，触发 Windows 刷新磁贴缓存
    try {
        $startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
        if (Test-Path -LiteralPath $startMenuDir) {
            Get-ChildItem -LiteralPath $startMenuDir -Filter "*EdgeStudio*.lnk" -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
                $_.LastWriteTime = Get-Date
            }
        }
    }
    catch {}

    # 清理备份与临时目录
    if (Test-Path -LiteralPath $appBak) { Remove-Item -LiteralPath $appBak -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $launcherBak) { Remove-Item -LiteralPath $launcherBak -Force -ErrorAction SilentlyContinue }
    if ($StageRoot -and (Test-Path -LiteralPath $StageRoot)) { Remove-Item -LiteralPath $StageRoot -Recurse -Force -ErrorAction SilentlyContinue }
    if ($ZipPath -and (Test-Path -LiteralPath $ZipPath)) { Remove-Item -LiteralPath $ZipPath -Force -ErrorAction SilentlyContinue }
    if ($ErrorLogPath -and (Test-Path -LiteralPath $ErrorLogPath)) { Remove-Item -LiteralPath $ErrorLogPath -Force -ErrorAction SilentlyContinue }

    Invoke-RelaunchEdgeStudio -ExePath $launcher -WorkDir $InstallDir -RunSilent ([bool]$Silent) -PreferDesktopUser ([bool]$DeElevateRelaunch -and -not [bool]$WasAdmin)
}
catch {
    $errMsg = $_.Exception.Message
    try {
        $errDir = Split-Path -Parent $ErrorLogPath
        if ($errDir -and -not (Test-Path -LiteralPath $errDir)) {
            New-Item -ItemType Directory -Path $errDir -Force | Out-Null
        }
        [System.IO.File]::WriteAllText($ErrorLogPath, $errMsg, (New-Object System.Text.UTF8Encoding($true)))
    }
    catch {}

    # 自动回滚旧版本
    try {
        if (Test-Path -LiteralPath $appBak) {
            if (Test-Path -LiteralPath $appDir) { Remove-Item -LiteralPath $appDir -Recurse -Force -ErrorAction SilentlyContinue }
            Move-Item -LiteralPath $appBak -Destination $appDir -Force
        }
        if (Test-Path -LiteralPath $launcherBak) {
            Copy-Item -LiteralPath $launcherBak -Destination $launcher -Force
            Remove-Item -LiteralPath $launcherBak -Force -ErrorAction SilentlyContinue
        }
    }
    catch {}

    if ($StageRoot -and (Test-Path -LiteralPath $StageRoot)) { Remove-Item -LiteralPath $StageRoot -Recurse -Force -ErrorAction SilentlyContinue }
    if ($ZipPath -and (Test-Path -LiteralPath $ZipPath)) { Remove-Item -LiteralPath $ZipPath -Force -ErrorAction SilentlyContinue }

    if (Test-Path -LiteralPath $launcher) {
        Invoke-RelaunchEdgeStudio -ExePath $launcher -WorkDir $InstallDir -RunSilent ([bool]$Silent) -PreferDesktopUser ([bool]$DeElevateRelaunch -and -not [bool]$WasAdmin)
    }
    exit 1
}
""";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void CleanupStaleUpdateFiles()
    {
        try
        {
            if (!Directory.Exists(UpdatesRootDir))
                return;

            DateTime cutoff = DateTime.UtcNow.AddHours(-1);

            foreach (string file in Directory.EnumerateFiles(UpdatesRootDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("last_update_error.txt", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("apply_update.ps1", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                        TryDeleteFile(file);
                }
            }

            foreach (string dir in Directory.EnumerateDirectories(UpdatesRootDir, "stage_*"))
            {
                if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                    TryDeleteDirectory(dir);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    public static string? ConsumeLastUpdateError()
    {
        try
        {
            if (!File.Exists(LastUpdateErrorLogPath))
                return null;
            string text = File.ReadAllText(LastUpdateErrorLogPath).Trim();
            TryDeleteFile(LastUpdateErrorLogPath);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".update_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeFileToken(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        }
        return sb.ToString();
    }

    private static string BuildReadableNetworkError(Exception ex)
    {
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode.HasValue)
                return $"服务器返回错误 ({(int)hre.StatusCode.Value})，请稍后重试或前往 Releases 页面下载。";
            return "无法连接到 GitHub（可能是网络波动或代理未就绪），可尝试切换「国内镜像加速」或检查网络设置。";
        }
        if (ex is TaskCanceledException)
            return "连接 GitHub 超时，请检查网络或开启「国内镜像加速」后重试。";
        return ex.Message;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
