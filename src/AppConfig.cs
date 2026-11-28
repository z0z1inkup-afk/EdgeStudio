using Microsoft.Win32;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamEdgeHide;

public static class PreferenceKeys
{
    public const string AutoStart = "auto_start";
    public const string Fullscreen = "fullscreen";
    public const string HideTray = "hide_tray";
    public const string DesktopDbl = "desktop_dbl";
    public const string PinBorder = "pin_border";
    public const string TrayDeepHide = "tray_deep_hide";
    public const string GlobalSpacing = "global_spacing";

    public static readonly string[] DefaultMainOrder =
    [
        AutoStart,
        Fullscreen,
        HideTray,
        DesktopDbl,
        PinBorder,
        TrayDeepHide,
        GlobalSpacing
    ];

    public static readonly string[] DefaultTrayOrder =
    [
        AutoStart,
        Fullscreen,
        DesktopDbl,
        PinBorder,
        GlobalSpacing,
        TrayDeepHide,
        HideTray
    ];

    private static readonly HashSet<string> s_valid = new(DefaultMainOrder, StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string? key) =>
        !string.IsNullOrWhiteSpace(key) && s_valid.Contains(key.Trim());

    public static IReadOnlyList<string> BuildSortedOrder(IReadOnlyList<string> favorites, string[] defaultOrder)
    {
        var favSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(defaultOrder.Length);

        foreach (string raw in favorites)
        {
            string? canonical = defaultOrder.FirstOrDefault(k => string.Equals(k, raw, StringComparison.OrdinalIgnoreCase));
            if (canonical != null && favSet.Add(canonical))
            {
                result.Add(canonical);
            }
        }

        foreach (string k in defaultOrder)
        {
            if (!favSet.Contains(k))
            {
                result.Add(k);
            }
        }

        return result;
    }
}

public sealed class HotkeySettings
{
    public string ToggleTray { get; set; } = "Ctrl+Alt+S";
    public string ToggleSlide { get; set; } = "Alt+S";
    public string TogglePause { get; set; } = "";
    public string ToggleBindWindow { get; set; } = "Ctrl+Alt+B";
    public string TogglePinWindow { get; set; } = "Ctrl+Alt+T";
    public string ToggleDeepHideTray { get; set; } = "Ctrl+Alt+H";

    public HotkeySettings Clone() => new()
    {
        ToggleTray = ToggleTray ?? "",
        ToggleSlide = ToggleSlide ?? "",
        TogglePause = TogglePause ?? "",
        ToggleBindWindow = ToggleBindWindow ?? "",
        TogglePinWindow = TogglePinWindow ?? "",
        ToggleDeepHideTray = ToggleDeepHideTray ?? ""
    };
}

public enum DesktopDoubleClickMode
{
    ToggleAllDocked,
    ToggleSelectedRules,
    DockLastActiveWindow
}

public sealed class DesktopDoubleClickSettings
{
    public bool Enabled { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DesktopDoubleClickMode Mode { get; set; } = DesktopDoubleClickMode.ToggleAllDocked;

    public List<string> SelectedRuleIds { get; set; } = [];

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(DesktopDoubleClickMode), Mode))
            Mode = DesktopDoubleClickMode.ToggleAllDocked;

        SelectedRuleIds ??= [];
        SelectedRuleIds = SelectedRuleIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

public sealed class PinBorderSettings
{
    public bool Enabled { get; set; } = true;
    public string ColorHex { get; set; } = "#F59E0B";
    public int Thickness { get; set; } = 3;
    public int CornerRadius { get; set; } = 4;
    public int OpacityPercent { get; set; } = 90;

    public void Normalize()
    {
        ColorHex = NormalizeHexColor(ColorHex, "#F59E0B");
        Thickness = Math.Clamp(Thickness, 1, 8);
        CornerRadius = Math.Clamp(CornerRadius, 0, 20);
        OpacityPercent = Math.Clamp(OpacityPercent, 20, 100);
    }

    public static string NormalizeHexColor(string? raw, string fallback = "#F59E0B")
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        string s = raw.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 6 && s.All(Uri.IsHexDigit))
            return "#" + s.ToUpperInvariant();
        if (s.Length == 8 && s.All(Uri.IsHexDigit))
            return "#" + s[2..].ToUpperInvariant();
        return fallback;
    }

    public static (byte R, byte G, byte B) ParseRgb(string? hex)
    {
        string norm = NormalizeHexColor(hex);
        byte r = Convert.ToByte(norm.Substring(1, 2), 16);
        byte g = Convert.ToByte(norm.Substring(3, 2), 16);
        byte b = Convert.ToByte(norm.Substring(5, 2), 16);
        return (r, g, b);
    }
}

public enum TrayProtectMode
{
    None,
    Password,
    Gesture
}

public sealed class TrayDeepHideSettings
{
    /// <summary>当前是否处于「深度隐藏」状态（程序启动后会自动对名单内软件重新应用）。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>被勾选接管的托盘软件进程名（不含 .exe）。</summary>
    public List<string> ProcessNames { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayProtectMode ProtectMode { get; set; } = TrayProtectMode.None;

    /// <summary>仅保存加盐 PBKDF2-SHA256 哈希，绝不保存明文密码或手势。</summary>
    public string Salt { get; set; } = "";
    public string SecretHash { get; set; } = "";

    [JsonIgnore]
    public bool IsProtected =>
        ProtectMode != TrayProtectMode.None && !string.IsNullOrEmpty(Salt) && !string.IsNullOrEmpty(SecretHash);

    public void SetSecret(string secret)
    {
        byte[] saltBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        Salt = Convert.ToBase64String(saltBytes);
        SecretHash = HashSecret(secret, Salt);
    }

    public bool VerifySecret(string secret)
    {
        if (!IsProtected) return true;
        try
        {
            byte[] expected = System.Text.Encoding.UTF8.GetBytes(SecretHash);
            byte[] actual = System.Text.Encoding.UTF8.GetBytes(HashSecret(secret ?? "", Salt));
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch
        {
            return false;
        }
    }

    private static string HashSecret(string secret, string saltBase64)
    {
        byte[] salt = Convert.FromBase64String(saltBase64);
        byte[] hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            System.Text.Encoding.UTF8.GetBytes(secret),
            salt,
            100_000,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            32);
        return Convert.ToHexString(hash);
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(TrayProtectMode), ProtectMode))
            ProtectMode = TrayProtectMode.None;

        ProcessNames ??= [];
        ProcessNames = ProcessNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(BindTargetRule.CleanProcessName)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Salt ??= "";
        SecretHash ??= "";
        if (ProtectMode != TrayProtectMode.None && (Salt.Length == 0 || SecretHash.Length == 0))
            ProtectMode = TrayProtectMode.None;
    }
}

public sealed class UiWindowSettings
{
    public int ManagerWidth { get; set; } = 1040;
    public int ManagerHeight { get; set; } = 720;
    public int SettingsWidth { get; set; } = 560;
    public int SettingsHeight { get; set; } = 500;

    public void Normalize()
    {
        ManagerWidth = Math.Clamp(ManagerWidth, 920, 3840);
        ManagerHeight = Math.Clamp(ManagerHeight, 640, 2160);
        SettingsWidth = Math.Clamp(SettingsWidth, 495, 2560);
        SettingsHeight = Math.Clamp(SettingsHeight, 425, 1800);
    }
}

public sealed class BindTargetRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string DisplayName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string TitleFilter { get; set; } = "";
    public bool ExactTitle { get; set; } = false;
    public int MaxWidth { get; set; } = 0;
    public int EdgeGap { get; set; } = 0;
    public int PeekPixels { get; set; } = 0;
    public bool RememberSize { get; set; } = true;
    public int SavedWidth { get; set; } = 0;
    public int SavedHeight { get; set; } = 0;
    public bool AutoRedock { get; set; } = true;
    public bool HideFromTaskbar { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DockEdge LastEdge { get; set; } = DockEdge.None;

    public int? LastOffset { get; set; } = null;
    public bool Enabled { get; set; } = true;

    public static BindTargetRule CreateDefaultSteamRule(int maxWidth = 900) => new()
    {
        Id = "steam-small",
        DisplayName = "Steam 小型模式列表",
        ProcessName = "steamwebhelper",
        ClassName = "SDL_app",
        TitleFilter = "Steam",
        ExactTitle = true,
        MaxWidth = Math.Clamp(maxWidth, 350, 1000),
        RememberSize = true,
        AutoRedock = true,
        Enabled = true
    };

    public static string CleanProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string name = Path.GetFileName(raw.Trim().Trim('"'));
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        return name.Trim();
    }

    public bool MatchesWindow(string procName, string className, string title, int width)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(ProcessName))
            return false;

        if (!string.Equals(procName, ProcessName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(ClassName) &&
            !string.Equals(className, ClassName, StringComparison.Ordinal))
        {
            return false;
        }
        else if (string.IsNullOrWhiteSpace(ClassName) &&
                 string.Equals(ProcessName, "explorer", StringComparison.OrdinalIgnoreCase) &&
                 className is not ("CabinetWClass" or "ExploreWClass"))
        {
            // Safeguard: when binding File Explorer, only manage actual folder windows, never shell dialogs
            return false;
        }

        if (!string.IsNullOrWhiteSpace(TitleFilter))
        {
            bool titleOk = ExactTitle
                ? string.Equals(title, TitleFilter, StringComparison.Ordinal)
                : title.Contains(TitleFilter, StringComparison.OrdinalIgnoreCase);
            if (!titleOk) return false;
        }

        if (MaxWidth > 0 && width > MaxWidth)
            return false;

        return true;
    }

    public string DescribeFilter(int globalPeek, int globalGap = 0)
    {
        var parts = new List<string>();

        if (LastEdge != DockEdge.None && AutoRedock)
        {
            string edgeLabel = LastEdge switch
            {
                DockEdge.Left => "左侧",
                DockEdge.Right => "右侧",
                DockEdge.Top => "顶部",
                _ => ""
            };
            parts.Add($"自动贴{edgeLabel}");
        }

        int effectiveGap = EdgeGap > 0 ? EdgeGap : globalGap;
        if (effectiveGap > 0)
            parts.Add(EdgeGap > 0 ? $"边距 {effectiveGap}px" : $"全局边距 {effectiveGap}px");

        parts.Add(PeekPixels >= 2 ? $"露边 {PeekPixels}px" : $"露边 {globalPeek}px");

        if (HideFromTaskbar)
            parts.Add("任务栏已隐");

        if (RememberSize && SavedWidth > 0 && SavedHeight > 0)
            parts.Add($"{SavedWidth}×{SavedHeight}");

        if (MaxWidth > 0)
            parts.Add($"≤{MaxWidth}px");

        return string.Join("  ·  ", parts);
    }
}

public sealed class AppConfig
{
    public string MachineId { get; set; } = "";
    public int GlobalEdgeGap { get; set; } = 0;
    public int PeekPixels { get; set; } = 4;
    public int SnapThreshold { get; set; } = 12;
    public int UnsnapThreshold { get; set; } = 24;
    public int MaxSmallModeWidth { get; set; } = 900;
    public int HideDelayMs { get; set; } = 280;
    public int AnimationDurationMs { get; set; } = 140;
    public bool BlockOnFullscreen { get; set; } = true;
    public bool HideTrayIcon { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;
    public bool TargetsInitialized { get; set; } = true;
    public bool SizeMemoryUpgraded { get; set; } = true;
    public bool WinUiLayoutUpgraded { get; set; } = true;
    public DesktopDoubleClickSettings DesktopDoubleClick { get; set; } = new();
    public PinBorderSettings PinBorder { get; set; } = new();
    public TrayDeepHideSettings TrayDeepHide { get; set; } = new();
    public UiWindowSettings Ui { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public List<string> FavoritePreferences { get; set; } = [];
    public List<BindTargetRule> Targets { get; set; } = [];

    public static string GetCurrentMachineId()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && !string.IsNullOrWhiteSpace(guid))
            {
                return guid.Trim();
            }
        }
        catch
        {
            // Fallback to machine name below
        }

        return Environment.MachineName ?? "LOCAL-PC";
    }

    [JsonIgnore]
    public static string BaseDir
    {
        get
        {
            string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            string dirTrimmed = exeDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // When running inside the 'app' deployment subfolder, keep launcher rooted at parent workspace dir
            if (string.Equals(Path.GetFileName(dirTrimmed), "app", StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(dirTrimmed);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                {
                    return parent;
                }
            }
            return dirTrimmed;
        }
    }

    [JsonIgnore]
    public static string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EdgeStudio");

    [JsonIgnore]
    public static string ConfigFilePath => Path.Combine(ConfigDir, "config.json");

    [JsonIgnore]
    public static string LegacyConfigFilePath => Path.Combine(BaseDir, "config.json");

    [JsonIgnore]
    public static string AutoStartExecutablePath
    {
        get
        {
            string rootLauncher = Path.Combine(BaseDir, "SteamEdgeHide.exe");
            if (File.Exists(rootLauncher))
                return rootLauncher;
            return Environment.ProcessPath ?? rootLauncher;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public void Normalize()
    {
        GlobalEdgeGap = Math.Clamp(GlobalEdgeGap, 0, 300);
        PeekPixels = Math.Clamp(PeekPixels, 2, 60);
        SnapThreshold = Math.Clamp(SnapThreshold, 4, 50);
        UnsnapThreshold = Math.Clamp(UnsnapThreshold, Math.Max(12, SnapThreshold + 6), 120);
        MaxSmallModeWidth = Math.Clamp(MaxSmallModeWidth, 350, 1200);
        HideDelayMs = Math.Clamp(HideDelayMs, 50, 3000);
        AnimationDurationMs = Math.Clamp(AnimationDurationMs, 0, 600);

        DesktopDoubleClick ??= new DesktopDoubleClickSettings();
        DesktopDoubleClick.Normalize();

        PinBorder ??= new PinBorderSettings();
        PinBorder.Normalize();

        TrayDeepHide ??= new TrayDeepHideSettings();
        TrayDeepHide.Normalize();

        Ui ??= new UiWindowSettings();
        if (!WinUiLayoutUpgraded)
        {
            if (Ui.ManagerWidth < 1000) Ui.ManagerWidth = 1040;
            if (Ui.ManagerHeight < 680) Ui.ManagerHeight = 720;
            WinUiLayoutUpgraded = true;
        }
        Ui.Normalize();

        Hotkeys ??= new HotkeySettings();
        Hotkeys.ToggleTray = HotkeyManager.NormalizeString(Hotkeys.ToggleTray);
        Hotkeys.ToggleSlide = HotkeyManager.NormalizeString(Hotkeys.ToggleSlide);
        Hotkeys.TogglePause = HotkeyManager.NormalizeString(Hotkeys.TogglePause);
        Hotkeys.ToggleBindWindow = HotkeyManager.NormalizeString(Hotkeys.ToggleBindWindow);
        Hotkeys.TogglePinWindow = HotkeyManager.NormalizeString(Hotkeys.TogglePinWindow);
        Hotkeys.ToggleDeepHideTray = HotkeyManager.NormalizeString(Hotkeys.ToggleDeepHideTray);

        FavoritePreferences ??= [];
        FavoritePreferences = FavoritePreferences
            .Where(PreferenceKeys.IsValid)
            .Select(k => PreferenceKeys.DefaultMainOrder.First(d => string.Equals(d, k.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Targets ??= [];
        TargetsInitialized = true;

        if (!SizeMemoryUpgraded)
        {
            if (MaxSmallModeWidth == 650) MaxSmallModeWidth = 900;
            foreach (var r in Targets)
            {
                if (r.Id == "steam-small" && r.MaxWidth == 650)
                {
                    r.MaxWidth = 900;
                }
            }
            SizeMemoryUpgraded = true;
        }

        foreach (var rule in Targets)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
                rule.Id = Guid.NewGuid().ToString("N")[..8];
            rule.ProcessName = BindTargetRule.CleanProcessName(rule.ProcessName);
            rule.ClassName = (rule.ClassName ?? "").Trim();
            rule.TitleFilter = (rule.TitleFilter ?? "").Trim();
            if (string.IsNullOrWhiteSpace(rule.DisplayName))
                rule.DisplayName = rule.ProcessName;
            if (rule.MaxWidth < 0) rule.MaxWidth = 0;
            rule.EdgeGap = Math.Clamp(rule.EdgeGap, 0, 300);
            rule.PeekPixels = rule.PeekPixels <= 0 ? 0 : Math.Clamp(rule.PeekPixels, 2, 60);
            if (rule.SavedWidth < 0) rule.SavedWidth = 0;
            if (rule.SavedHeight < 0) rule.SavedHeight = 0;
            if (!Enum.IsDefined(typeof(DockEdge), rule.LastEdge))
                rule.LastEdge = DockEdge.None;
        }

        Targets.RemoveAll(r => string.IsNullOrWhiteSpace(r.ProcessName));
    }

    private static void CleanupPortableLegacyConfig(string currentMachineId)
    {
        try
        {
            if (!File.Exists(LegacyConfigFilePath))
                return;

            // Only migrate a portable config.json if it explicitly carries this exact machine's ID
            if (!File.Exists(ConfigFilePath))
            {
                var legacy = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(LegacyConfigFilePath), JsonOptions);
                if (legacy != null &&
                    !string.IsNullOrWhiteSpace(legacy.MachineId) &&
                    string.Equals(legacy.MachineId, currentMachineId, StringComparison.OrdinalIgnoreCase))
                {
                    legacy.Normalize();
                    legacy.Save();
                }
            }

            // Always remove stray config.json from the app folder so shared copies stay clean
            File.Delete(LegacyConfigFilePath);
        }
        catch
        {
            // Ignore cleanup errors on read-only media
        }
    }

    public static AppConfig Load()
    {
        string currentMachineId = GetCurrentMachineId();
        CleanupPortableLegacyConfig(currentMachineId);

        try
        {
            if (File.Exists(ConfigFilePath))
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        using var fs = new FileStream(
                            ConfigFilePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite);
                        var loaded = JsonSerializer.Deserialize<AppConfig>(fs, JsonOptions);
                        if (loaded != null)
                        {
                            bool sameMachine = !string.IsNullOrWhiteSpace(loaded.MachineId) &&
                                               string.Equals(loaded.MachineId, currentMachineId, StringComparison.OrdinalIgnoreCase);
                            bool needSave = !sameMachine || !loaded.TargetsInitialized || !loaded.SizeMemoryUpgraded || !loaded.WinUiLayoutUpgraded;

                            if (!sameMachine)
                            {
                                // Foreign or unverified machine config: never leak bound apps from another PC
                                loaded.Targets.Clear();
                                loaded.TrayDeepHide = new TrayDeepHideSettings();
                                loaded.FavoritePreferences = [];
                                loaded.OnboardingCompleted = false;
                                loaded.MachineId = currentMachineId;
                            }

                            loaded.Normalize();
                            if (needSave) loaded.Save();
                            return loaded;
                        }
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        Thread.Sleep(60);
                    }
                }
            }
        }
        catch
        {
            // Fall back to clean per-device config
        }

        var cfg = new AppConfig { MachineId = currentMachineId };
        cfg.Normalize();
        cfg.Save();
        return cfg;
    }

    public string Save()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(MachineId))
            {
                MachineId = GetCurrentMachineId();
            }
            TargetsInitialized = true;
            SizeMemoryUpgraded = true;
            WinUiLayoutUpgraded = true;
            Normalize();
            Directory.CreateDirectory(ConfigDir);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(ConfigFilePath, json);
            return json;
        }
        catch
        {
            return string.Empty;
        }
    }
}
