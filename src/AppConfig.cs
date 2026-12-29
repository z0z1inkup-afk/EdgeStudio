using Microsoft.Win32;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamEdgeHide;

public static class PreferenceKeys
{
    public const string AutoStart = "auto_start";
    public const string Fullscreen = "fullscreen";
    public const string DesktopDbl = "desktop_dbl";
    public const string PinBorder = "pin_border";
    public const string TrayDeepHide = "tray_deep_hide";
    public const string EdgeBookmark = "edge_bookmark";
    public const string Personalization = "personalization";

    public static readonly string[] DefaultMainOrder =
    [
        AutoStart,
        Fullscreen,
        DesktopDbl,
        PinBorder,
        EdgeBookmark,
        Personalization,
        TrayDeepHide
    ];

    private static readonly HashSet<string> s_valid = new(DefaultMainOrder, StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string? key) =>
        !string.IsNullOrWhiteSpace(key) && s_valid.Contains(key.Trim());
}

public sealed class HotkeySettings
{
    public string ToggleTray { get; set; } = "";
    public string ToggleSlide { get; set; } = "Alt+S";
    public string TogglePause { get; set; } = "";
    public string ToggleBindWindow { get; set; } = "Ctrl+Alt+B";
    public string TogglePinWindow { get; set; } = "Ctrl+Alt+T";
    public string ToggleDeepHideTray { get; set; } = "Ctrl+Alt+H";
    public string ToggleMainWindow { get; set; } = "Ctrl+Alt+E";
    public string ToggleSecondaryTray { get; set; } = "";

    public HotkeySettings Clone() => new()
    {
        ToggleTray = ToggleTray ?? "",
        ToggleSlide = ToggleSlide ?? "",
        TogglePause = TogglePause ?? "",
        ToggleBindWindow = ToggleBindWindow ?? "",
        TogglePinWindow = TogglePinWindow ?? "",
        ToggleDeepHideTray = ToggleDeepHideTray ?? "",
        ToggleMainWindow = ToggleMainWindow ?? "",
        ToggleSecondaryTray = ToggleSecondaryTray ?? ""
    };
}

public sealed class UpdateSettings
{
    public bool AutoCheckOnStartup { get; set; } = true;
    public bool UseMirrorAccelerator { get; set; } = false;
    public string CustomMirrorPrefix { get; set; } = "";
    public string IgnoredVersion { get; set; } = "";
    public DateTimeOffset? LastCheckedUtc { get; set; }

    public void Normalize()
    {
        IgnoredVersion = (IgnoredVersion ?? "").Trim();
        string mirror = (CustomMirrorPrefix ?? "").Trim();
        if (!string.IsNullOrEmpty(mirror))
        {
            if (!mirror.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !mirror.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                mirror = "https://" + mirror;
            }
            if (!mirror.EndsWith('/'))
                mirror += "/";
        }
        CustomMirrorPrefix = mirror;
    }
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

[JsonConverter(typeof(TrayDeepHideSettingsJsonConverter))]
public sealed class TrayDeepHideSettings
{
    /// <summary>当前是否处于「深度隐藏」状态（默认开启，程序启动后会自动对名单内软件重新应用）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>被勾选接管的托盘软件进程名（不含 .exe）。当开启密码/手势保护时，落盘自动转为本机 DPAPI 密文。</summary>
    public List<string> ProcessNames { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayProtectMode ProtectMode { get; set; } = TrayProtectMode.None;

    /// <summary>仅保存加盐 PBKDF2-SHA256 哈希，绝不保存明文密码或手势。</summary>
    public string Salt { get; set; } = "";
    public string SecretHash { get; set; } = "";

    /// <summary>开启验证保护时，将隐藏软件列表与路径经本机用户级 DPAPI 加密后写入此字段，防止配置文件明文泄露名单。</summary>
    public string EncryptedProcessPayload { get; set; } = "";

    /// <summary>常驻后台就绪监控：在托盘图标叠加翠绿/琥珀状态灯，并在二级托盘区灰显未运行项支持一键补启。</summary>
    public bool EnableResidentMonitor { get; set; } = false;

    /// <summary>已记录进程名 -> 可执行文件完整路径映射（用于掉线补启与图标回退）。</summary>
    public Dictionary<string, string> KnownExePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool TrayListRedactedInExport { get; set; }

    [JsonIgnore]
    internal string? UnresolvedLegacyDpapiPayload { get; set; }

    [JsonIgnore]
    public bool IsProtected =>
        ProtectMode != TrayProtectMode.None && !string.IsNullOrEmpty(Salt) && !string.IsNullOrEmpty(SecretHash);

    public void ClearProtection()
    {
        ProtectMode = TrayProtectMode.None;
        Salt = "";
        SecretHash = "";
        EncryptedProcessPayload = "";
        UnresolvedLegacyDpapiPayload = null;
    }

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

        KnownExePaths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cleanPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in KnownExePaths)
        {
            string cleanKey = BindTargetRule.CleanProcessName(kv.Key);
            string val = (kv.Value ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(cleanKey) && !string.IsNullOrWhiteSpace(val))
            {
                cleanPaths[cleanKey] = val;
            }
        }
        KnownExePaths = cleanPaths;
    }
}

public sealed class TrayDeepHideSettingsJsonConverter : JsonConverter<TrayDeepHideSettings>
{
    private const string V2PayloadPrefix = "v2:";

    private sealed class ProtectedTrayPayload
    {
        public List<string> ProcessNames { get; set; } = [];
        public Dictionary<string, string> KnownExePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class DiskDto
    {
        public bool Enabled { get; set; } = true;
        public List<string>? ProcessNames { get; set; }
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public TrayProtectMode ProtectMode { get; set; } = TrayProtectMode.None;
        public string Salt { get; set; } = "";
        public string SecretHash { get; set; } = "";
        public string EncryptedProcessPayload { get; set; } = "";
        public bool EnableResidentMonitor { get; set; }
        public Dictionary<string, string>? KnownExePaths { get; set; }
        public bool TrayListRedacted { get; set; }
    }

    private static byte[] DerivePayloadKey(string saltBase64, string secretHash)
    {
        byte[] saltBytes;
        try
        {
            saltBytes = Convert.FromBase64String(saltBase64);
        }
        catch
        {
            saltBytes = System.Text.Encoding.UTF8.GetBytes(saltBase64 ?? "");
        }
        byte[] material = System.Text.Encoding.UTF8.GetBytes($"EdgeStudio.TrayPayload.v2|{secretHash}");
        return System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            material,
            saltBytes,
            20_000,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            32);
    }

    private static string EncryptPayloadV2(string plainJson, string saltBase64, string secretHash)
    {
        try
        {
            byte[] key = DerivePayloadKey(saltBase64, secretHash);
            byte[] nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
            byte[] plainBytes = System.Text.Encoding.UTF8.GetBytes(plainJson);
            byte[] cipherBytes = new byte[plainBytes.Length];
            byte[] tag = new byte[16];

            using var aes = new System.Security.Cryptography.AesGcm(key, 16);
            aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

            byte[] combined = new byte[12 + 16 + cipherBytes.Length];
            Buffer.BlockCopy(nonce, 0, combined, 0, 12);
            Buffer.BlockCopy(tag, 0, combined, 12, 16);
            Buffer.BlockCopy(cipherBytes, 0, combined, 28, cipherBytes.Length);
            return V2PayloadPrefix + Convert.ToBase64String(combined);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string? DecryptPayloadV2(string v2Payload, string saltBase64, string secretHash)
    {
        try
        {
            string b64 = v2Payload[V2PayloadPrefix.Length..].Trim();
            byte[] combined = Convert.FromBase64String(b64);
            if (combined.Length < 28)
                return null;

            byte[] key = DerivePayloadKey(saltBase64, secretHash);
            byte[] nonce = new byte[12];
            byte[] tag = new byte[16];
            byte[] cipherBytes = new byte[combined.Length - 28];
            Buffer.BlockCopy(combined, 0, nonce, 0, 12);
            Buffer.BlockCopy(combined, 12, tag, 0, 16);
            Buffer.BlockCopy(combined, 28, cipherBytes, 0, cipherBytes.Length);

            byte[] plainBytes = new byte[cipherBytes.Length];
            using var aes = new System.Security.Cryptography.AesGcm(key, 16);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return System.Text.Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return null;
        }
    }

    public override TrayDeepHideSettings Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var dto = JsonSerializer.Deserialize<DiskDto>(ref reader, options);
        if (dto == null)
            return new TrayDeepHideSettings();

        var res = new TrayDeepHideSettings
        {
            Enabled = dto.Enabled,
            ProtectMode = dto.ProtectMode,
            Salt = dto.Salt ?? "",
            SecretHash = dto.SecretHash ?? "",
            EncryptedProcessPayload = dto.EncryptedProcessPayload ?? "",
            EnableResidentMonitor = dto.EnableResidentMonitor,
            TrayListRedactedInExport = dto.TrayListRedacted,
            ProcessNames = dto.ProcessNames ?? [],
            KnownExePaths = dto.KnownExePaths != null
                ? new Dictionary<string, string>(dto.KnownExePaths, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };

        // 安全锁校验：仅当 ProtectMode/Salt/SecretHash 完整有效时才允许解密名单，杜绝外部篡改 ProtectMode="None" 绕过密码窥探
        if (res.IsProtected && !string.IsNullOrWhiteSpace(res.EncryptedProcessPayload))
        {
            string trimmedCipher = res.EncryptedProcessPayload.Trim();
            string? plainJson = trimmedCipher.StartsWith(V2PayloadPrefix, StringComparison.Ordinal)
                ? DecryptPayloadV2(trimmedCipher, res.Salt, res.SecretHash)
                : NativeMethods.DpapiUnprotectString(trimmedCipher);

            if (!string.IsNullOrWhiteSpace(plainJson))
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<ProtectedTrayPayload>(plainJson, options);
                    if (payload != null)
                    {
                        if (payload.ProcessNames is { Count: > 0 })
                        {
                            foreach (string p in payload.ProcessNames)
                                res.ProcessNames.Add(p);
                        }
                        if (payload.KnownExePaths != null)
                        {
                            foreach (var kv in payload.KnownExePaths)
                                res.KnownExePaths[kv.Key] = kv.Value;
                        }
                    }
                }
                catch { }
            }
            else if (!trimmedCipher.StartsWith(V2PayloadPrefix, StringComparison.Ordinal))
            {
                // 旧版主机级 DPAPI 密文在跨电脑首次加载无法解密时保留原密文，避免自动保存时拿空列表永久覆写销毁
                res.UnresolvedLegacyDpapiPayload = trimmedCipher;
            }
        }
        else if (!res.IsProtected && !string.IsNullOrWhiteSpace(res.EncryptedProcessPayload))
        {
            res.EncryptedProcessPayload = "";
        }

        res.Normalize();
        return res;
    }

    public override void Write(Utf8JsonWriter writer, TrayDeepHideSettings value, JsonSerializerOptions options)
    {
        value.Normalize();
        var dto = new DiskDto
        {
            Enabled = value.Enabled,
            ProtectMode = value.ProtectMode,
            Salt = value.Salt,
            SecretHash = value.SecretHash,
            EnableResidentMonitor = value.EnableResidentMonitor,
            TrayListRedacted = value.TrayListRedactedInExport
        };

        if (value.IsProtected)
        {
            if (value.ProcessNames.Count == 0 &&
                value.KnownExePaths.Count == 0 &&
                !string.IsNullOrWhiteSpace(value.UnresolvedLegacyDpapiPayload))
            {
                dto.EncryptedProcessPayload = value.UnresolvedLegacyDpapiPayload!;
                dto.ProcessNames = [];
                dto.KnownExePaths = new Dictionary<string, string>();
            }
            else
            {
                string payloadJson = JsonSerializer.Serialize(new ProtectedTrayPayload
                {
                    ProcessNames = value.ProcessNames,
                    KnownExePaths = value.KnownExePaths
                });
                string cipher = EncryptPayloadV2(payloadJson, value.Salt, value.SecretHash);
                if (string.IsNullOrEmpty(cipher))
                    cipher = NativeMethods.DpapiProtectString(payloadJson);

                if (!string.IsNullOrEmpty(cipher))
                {
                    dto.EncryptedProcessPayload = cipher;
                    dto.ProcessNames = [];
                    dto.KnownExePaths = new Dictionary<string, string>();
                }
                else
                {
                    dto.ProcessNames = value.ProcessNames;
                    dto.KnownExePaths = value.KnownExePaths;
                }
            }
        }
        else
        {
            dto.EncryptedProcessPayload = "";
            dto.ProcessNames = value.ProcessNames;
            dto.KnownExePaths = value.KnownExePaths;
        }

        JsonSerializer.Serialize(writer, dto, options);
    }
}

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public enum AppBackdropMode
{
    Acrylic,
    Mica,
    Solid
}

public sealed class PersonalizationSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppLanguage Language { get; set; } = AppLanguage.ZhCn;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    public bool UseSystemAccent { get; set; } = true;
    public string AccentColorHex { get; set; } = "#2563EB";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppBackdropMode BackdropMode { get; set; } = AppBackdropMode.Acrylic;

    public int PanelOpacityPercent { get; set; } = 88;

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(AppLanguage), Language))
            Language = AppLanguage.ZhCn;
        if (!Enum.IsDefined(typeof(AppThemeMode), ThemeMode))
            ThemeMode = AppThemeMode.System;
        if (!Enum.IsDefined(typeof(AppBackdropMode), BackdropMode))
            BackdropMode = AppBackdropMode.Acrylic;
        AccentColorHex = PinBorderSettings.NormalizeHexColor(AccentColorHex, "#2563EB");
        PanelOpacityPercent = Math.Clamp(PanelOpacityPercent, 60, 100);
    }

    public PersonalizationSettings Clone() => new()
    {
        Language = Language,
        ThemeMode = ThemeMode,
        UseSystemAccent = UseSystemAccent,
        AccentColorHex = AccentColorHex,
        BackdropMode = BackdropMode,
        PanelOpacityPercent = PanelOpacityPercent
    };
}

public enum BookmarkShapeStyle
{
    LiquidEar = 0,
    LuminousThread = 1,
    IndexTab = 2,
    MiniDock = 3,
    ClassicCapsule = 4
}

public enum LuminousDisplayMode
{
    ExpandedList = 0,
    EdgeSliver = 1
}

public enum BookmarkColorAccentMode
{
    FrostedAccent = 0,
    SolidFill = 1
}

[JsonConverter(typeof(BookmarkTriggerModeJsonConverter))]
public enum BookmarkTriggerMode
{
    ClickAutoHide = 0,
    HoverClassic = 2
}

public sealed class BookmarkTriggerModeJsonConverter : JsonConverter<BookmarkTriggerMode>
{
    public override BookmarkTriggerMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return num == 2
                ? BookmarkTriggerMode.HoverClassic
                : BookmarkTriggerMode.ClickAutoHide;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            string raw = (reader.GetString() ?? "").Trim();
            if (raw.Equals("HoverClassic", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("Hover", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("HoverOrClick", StringComparison.OrdinalIgnoreCase))
                return BookmarkTriggerMode.HoverClassic;
            if (raw.Equals("ClickAutoHide", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("Click", StringComparison.OrdinalIgnoreCase))
                return BookmarkTriggerMode.ClickAutoHide;
        }

        return BookmarkTriggerMode.ClickAutoHide;
    }

    public override void Write(Utf8JsonWriter writer, BookmarkTriggerMode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}

public enum BookmarkColorMode
{
    AutoAppColor,
    FollowTheme,
    CustomColor
}

public enum BookmarkColorScope
{
    SoftFill,
    AccentBarOnly
}

public enum BookmarkSizePreset
{
    Compact,
    Standard,
    Relaxed,
    Custom
}

public enum BookmarkSideOrientation
{
    Horizontal,
    Vertical
}

public enum BookmarkAlignment
{
    Start,
    Center,
    End
}

public enum BookmarkAnchorMode
{
    FreeFollow = 0, // 自由定位：默认跟随窗口贴边位置，且支持 Ctrl+左键拖至边缘任意点持久化
    Start = 1,      // 快捷固定：左 / 顶端区域
    Center = 2,     // 快捷固定：居中区域
    End = 3         // 快捷固定：右 / 底端区域
}

public enum BookmarkRuleEnabledMode
{
    FollowGlobal,
    Enabled,
    Disabled
}

public sealed class BookmarkStyleSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkShapeStyle ShapeStyle { get; set; } = BookmarkShapeStyle.MiniDock;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkColorAccentMode ColorAccentMode { get; set; } = BookmarkColorAccentMode.FrostedAccent;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkColorMode ColorMode { get; set; } = BookmarkColorMode.AutoAppColor;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkColorScope ColorScope { get; set; } = BookmarkColorScope.SoftFill;

    public string CustomColorHex { get; set; } = "#3B82F6";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkSizePreset SizePreset { get; set; } = BookmarkSizePreset.Standard;

    public int CustomWidth { get; set; } = 128;
    public int CustomHeight { get; set; } = 32;
    public int CornerRadius { get; set; } = 10;
    public int IdleOpacityPercent { get; set; } = 75;
    public int HoverOpacityPercent { get; set; } = 98;
    public int FontSize { get; set; } = 12;
    public bool ShowIcon { get; set; } = true;
    public bool ShowName { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkSideOrientation SideOrientation { get; set; } = BookmarkSideOrientation.Horizontal;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkAlignment Alignment { get; set; } = BookmarkAlignment.Center;

    public void Normalize()
    {
        if (ShapeStyle is not (BookmarkShapeStyle.MiniDock or BookmarkShapeStyle.LuminousThread))
            ShapeStyle = BookmarkShapeStyle.MiniDock;
        if (!Enum.IsDefined(typeof(BookmarkColorAccentMode), ColorAccentMode))
            ColorAccentMode = BookmarkColorAccentMode.FrostedAccent;
        if (!Enum.IsDefined(typeof(BookmarkColorMode), ColorMode))
            ColorMode = BookmarkColorMode.AutoAppColor;
        if (!Enum.IsDefined(typeof(BookmarkColorScope), ColorScope))
            ColorScope = BookmarkColorScope.SoftFill;
        if (!Enum.IsDefined(typeof(BookmarkSizePreset), SizePreset))
            SizePreset = BookmarkSizePreset.Standard;
        if (!Enum.IsDefined(typeof(BookmarkSideOrientation), SideOrientation))
            SideOrientation = BookmarkSideOrientation.Horizontal;
        if (!Enum.IsDefined(typeof(BookmarkAlignment), Alignment))
            Alignment = BookmarkAlignment.Center;

        CustomColorHex = PinBorderSettings.NormalizeHexColor(CustomColorHex, "#3B82F6");
        CustomWidth = Math.Clamp(CustomWidth, 36, 320);
        CustomHeight = Math.Clamp(CustomHeight, 24, 240);
        CornerRadius = Math.Clamp(CornerRadius, 0, 20);
        IdleOpacityPercent = Math.Clamp(IdleOpacityPercent, 25, 100);
        HoverOpacityPercent = Math.Clamp(HoverOpacityPercent, Math.Max(45, IdleOpacityPercent), 100);
        FontSize = Math.Clamp(FontSize, 10, 18);

        if (!ShowIcon && !ShowName)
            ShowName = true;
    }

    public BookmarkStyleSettings Clone() => new()
    {
        ShapeStyle = ShapeStyle,
        ColorAccentMode = ColorAccentMode,
        ColorMode = ColorMode,
        ColorScope = ColorScope,
        CustomColorHex = CustomColorHex,
        SizePreset = SizePreset,
        CustomWidth = CustomWidth,
        CustomHeight = CustomHeight,
        CornerRadius = CornerRadius,
        IdleOpacityPercent = IdleOpacityPercent,
        HoverOpacityPercent = HoverOpacityPercent,
        FontSize = FontSize,
        ShowIcon = ShowIcon,
        ShowName = ShowName,
        SideOrientation = SideOrientation,
        Alignment = Alignment
    };

    /// <summary>
    /// 根据贴边方向、尺寸预设与显示内容解析书签逻辑宽高 (DIP)。
    /// </summary>
    public (int Width, int Height) ResolveDimensions(DockEdge edge)
    {
        bool isSide = edge is DockEdge.Left or DockEdge.Right;
        bool isVerticalSide = isSide && SideOrientation == BookmarkSideOrientation.Vertical && ShowName;

        if (!ShowName)
        {
            int sq = SizePreset switch
            {
                BookmarkSizePreset.Compact => 30,
                BookmarkSizePreset.Relaxed => 40,
                BookmarkSizePreset.Custom => Math.Clamp(Math.Min(CustomWidth, CustomHeight), 26, 64),
                _ => 34
            };
            return (sq, sq);
        }

        if (isVerticalSide)
        {
            return SizePreset switch
            {
                BookmarkSizePreset.Compact => (28, 92),
                BookmarkSizePreset.Relaxed => (38, 136),
                BookmarkSizePreset.Custom => (Math.Clamp(CustomWidth, 26, 68), Math.Clamp(CustomHeight, 64, 240)),
                _ => (32, 112)
            };
        }

        return SizePreset switch
        {
            BookmarkSizePreset.Compact => (104, 28),
            BookmarkSizePreset.Relaxed => (152, 38),
            BookmarkSizePreset.Custom => (Math.Clamp(CustomWidth, 60, 320), Math.Clamp(CustomHeight, 24, 68)),
            _ => (126, 32)
        };
    }
}

/// <summary>
/// 书签组顶部快调按钮与快捷调节面板的可见模块配置。
/// </summary>
public sealed class BookmarkQuickPanelSettings
{
    public bool ShowDockQuickButton { get; set; } = true;
    public bool ShowTriggerMode { get; set; } = true;
    public bool ShowOpacitySlider { get; set; } = true;
    public bool ShowShapeStyle { get; set; } = true;
    public bool ShowBookmarkTopmost { get; set; } = false;
    public bool ShowPauseToggle { get; set; } = false;

    public void Normalize() { }

    public BookmarkQuickPanelSettings Clone() => new()
    {
        ShowDockQuickButton = ShowDockQuickButton,
        ShowTriggerMode = ShowTriggerMode,
        ShowOpacitySlider = ShowOpacitySlider,
        ShowShapeStyle = ShowShapeStyle,
        ShowBookmarkTopmost = ShowBookmarkTopmost,
        ShowPauseToggle = ShowPauseToggle
    };
}

public sealed class BookmarkGlobalSettings
{
    public bool Enabled { get; set; } = true;

    [JsonConverter(typeof(BookmarkTriggerModeJsonConverter))]
    public BookmarkTriggerMode TriggerMode { get; set; } = BookmarkTriggerMode.ClickAutoHide;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LuminousDisplayMode LuminousDisplayMode { get; set; } = LuminousDisplayMode.ExpandedList;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkAnchorMode BookmarkAnchorMode { get; set; } = BookmarkAnchorMode.FreeFollow;

    public int HoverDelayMs { get; set; } = 140;
    public bool HideWindowPeekWhenActive { get; set; } = true;
    public bool IsBookmarkTopmost { get; set; } = true;
    public bool EnableAutoMiniDock { get; set; } = false;
    public bool EnableIdleShrink { get; set; } = false;
    public bool EnableEdgeWheelSwitch { get; set; } = true;
    public bool EnableSlotHotkeys { get; set; } = false;
    public string SlotHotkeyModifiers { get; set; } = "Alt";
    public bool EnableFullscreenSlotHotkeys { get; set; } = false;
    public string FullscreenSlotHotkeyModifiers { get; set; } = "Ctrl+Alt";
    public bool EnableHoverMediaWidget { get; set; } = true;
    public bool EnableDesktopLyrics { get; set; } = false;
    public bool DesktopLyricsLocked { get; set; } = true;
    public int? DesktopLyricsX { get; set; }
    public int? DesktopLyricsY { get; set; }
    public int LyricFontSizeDip { get; set; } = 23;
    public int LyricMaxWidthDip { get; set; } = 760;
    public string LyricTextColorHex { get; set; } = "#FCFDFF";
    public string LyricStrokeColorHex { get; set; } = "#0C1014";
    public int LyricStrokeWidthPercent { get; set; } = 100;
    public bool LyricShowTranslation { get; set; } = true;
    public double LyricOffsetSeconds { get; set; } = 0.0;
    public Dictionary<string, string> CustomLocalLrcPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> MiniDockEdgeOffsets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public BookmarkStyleSettings DefaultStyle { get; set; } = new();
    public BookmarkQuickPanelSettings QuickPanel { get; set; } = new();

    public void Normalize()
    {
        Enabled = true;
        HideWindowPeekWhenActive = true;
        if (!Enum.IsDefined(typeof(BookmarkTriggerMode), TriggerMode))
            TriggerMode = BookmarkTriggerMode.ClickAutoHide;
        if (!Enum.IsDefined(typeof(LuminousDisplayMode), LuminousDisplayMode))
            LuminousDisplayMode = LuminousDisplayMode.ExpandedList;
        if (!Enum.IsDefined(typeof(BookmarkAnchorMode), BookmarkAnchorMode))
            BookmarkAnchorMode = BookmarkAnchorMode.FreeFollow;
        HoverDelayMs = Math.Clamp(HoverDelayMs, 0, 800);
        SlotHotkeyModifiers = HotkeyManager.NormalizeModifiersString(SlotHotkeyModifiers);
        FullscreenSlotHotkeyModifiers = HotkeyManager.NormalizeTwoModifiersString(FullscreenSlotHotkeyModifiers);
        if (EnableSlotHotkeys && EnableFullscreenSlotHotkeys &&
            string.Equals(SlotHotkeyModifiers, FullscreenSlotHotkeyModifiers, StringComparison.OrdinalIgnoreCase))
        {
            EnableFullscreenSlotHotkeys = false;
        }

        LyricFontSizeDip = Math.Clamp(LyricFontSizeDip, 14, 42);
        LyricMaxWidthDip = Math.Clamp(LyricMaxWidthDip, 360, 1600);
        LyricTextColorHex = PinBorderSettings.NormalizeHexColor(LyricTextColorHex, "#FCFDFF");
        LyricStrokeColorHex = PinBorderSettings.NormalizeHexColor(LyricStrokeColorHex, "#0C1014");
        LyricStrokeWidthPercent = Math.Clamp(LyricStrokeWidthPercent, 50, 180);
        if (double.IsNaN(LyricOffsetSeconds) || double.IsInfinity(LyricOffsetSeconds))
            LyricOffsetSeconds = 0.0;
        LyricOffsetSeconds = Math.Round(Math.Clamp(LyricOffsetSeconds, -10.0, 10.0), 2);

        CustomLocalLrcPaths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cleanLrc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in CustomLocalLrcPaths)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                cleanLrc[kv.Key.Trim()] = kv.Value.Trim();
        }
        CustomLocalLrcPaths = cleanLrc;

        MiniDockEdgeOffsets ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var cleanOffsets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in MiniDockEdgeOffsets)
        {
            string keyTrimmed = (kv.Key ?? "").Trim();
            if (IsValidMiniDockOffsetKey(keyTrimmed) && !double.IsNaN(kv.Value) && !double.IsInfinity(kv.Value))
            {
                cleanOffsets[keyTrimmed] = Math.Clamp(kv.Value, 0.0, 1.0);
            }
        }
        MiniDockEdgeOffsets = cleanOffsets;

        DefaultStyle ??= new BookmarkStyleSettings();
        DefaultStyle.Normalize();

        QuickPanel ??= new BookmarkQuickPanelSettings();
        QuickPanel.Normalize();
    }

    private static bool IsValidMiniDockOffsetKey(string key)
    {
        if (key is "Left" or "Right" or "Top" or "Bottom")
            return true;
        int colon = key.LastIndexOf(':');
        if (colon <= 0 || colon >= key.Length - 1)
            return false;
        string suffix = key[(colon + 1)..];
        return suffix.Equals("Left", StringComparison.OrdinalIgnoreCase) ||
               suffix.Equals("Right", StringComparison.OrdinalIgnoreCase) ||
               suffix.Equals("Top", StringComparison.OrdinalIgnoreCase) ||
               suffix.Equals("Bottom", StringComparison.OrdinalIgnoreCase);
    }

    internal static string BuildMonitorOffsetScopeKey(NativeMethods.RECT workArea) =>
        $"M_{workArea.Left}_{workArea.Top}_{workArea.Width}_{workArea.Height}";

    internal double? TryGetMiniDockOffset(NativeMethods.RECT workArea, DockEdge edge)
    {
        if (edge == DockEdge.None || MiniDockEdgeOffsets == null)
            return null;
        string edgeKey = edge.ToString();
        string scopedKey = $"{BuildMonitorOffsetScopeKey(workArea)}:{edgeKey}";
        if (MiniDockEdgeOffsets.TryGetValue(scopedKey, out double scopedVal))
            return Math.Clamp(scopedVal, 0.0, 1.0);
        if (MiniDockEdgeOffsets.TryGetValue(edgeKey, out double legacyVal))
            return Math.Clamp(legacyVal, 0.0, 1.0);
        return null;
    }

    internal void SetMiniDockOffset(NativeMethods.RECT workArea, DockEdge edge, double offsetPercent, bool isPrimaryMonitor = false)
    {
        if (edge == DockEdge.None)
            return;
        MiniDockEdgeOffsets ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        double clamped = Math.Clamp(offsetPercent, 0.0, 1.0);
        string edgeKey = edge.ToString();
        string scopedKey = $"{BuildMonitorOffsetScopeKey(workArea)}:{edgeKey}";
        MiniDockEdgeOffsets[scopedKey] = clamped;
        if (isPrimaryMonitor || !MiniDockEdgeOffsets.ContainsKey(edgeKey))
            MiniDockEdgeOffsets[edgeKey] = clamped;
    }

    public BookmarkGlobalSettings Clone() => new()
    {
        Enabled = true,
        TriggerMode = TriggerMode,
        LuminousDisplayMode = LuminousDisplayMode,
        BookmarkAnchorMode = BookmarkAnchorMode,
        HoverDelayMs = HoverDelayMs,
        HideWindowPeekWhenActive = true,
        IsBookmarkTopmost = IsBookmarkTopmost,
        EnableAutoMiniDock = EnableAutoMiniDock,
        EnableIdleShrink = EnableIdleShrink,
        EnableEdgeWheelSwitch = EnableEdgeWheelSwitch,
        EnableSlotHotkeys = EnableSlotHotkeys,
        SlotHotkeyModifiers = SlotHotkeyModifiers,
        EnableFullscreenSlotHotkeys = EnableFullscreenSlotHotkeys,
        FullscreenSlotHotkeyModifiers = FullscreenSlotHotkeyModifiers,
        EnableHoverMediaWidget = EnableHoverMediaWidget,
        EnableDesktopLyrics = EnableDesktopLyrics,
        DesktopLyricsLocked = DesktopLyricsLocked,
        DesktopLyricsX = DesktopLyricsX,
        DesktopLyricsY = DesktopLyricsY,
        LyricFontSizeDip = LyricFontSizeDip,
        LyricMaxWidthDip = LyricMaxWidthDip,
        LyricTextColorHex = LyricTextColorHex,
        LyricStrokeColorHex = LyricStrokeColorHex,
        LyricStrokeWidthPercent = LyricStrokeWidthPercent,
        LyricShowTranslation = LyricShowTranslation,
        LyricOffsetSeconds = LyricOffsetSeconds,
        CustomLocalLrcPaths = new Dictionary<string, string>(CustomLocalLrcPaths, StringComparer.OrdinalIgnoreCase),
        MiniDockEdgeOffsets = new Dictionary<string, double>(MiniDockEdgeOffsets, StringComparer.OrdinalIgnoreCase),
        DefaultStyle = DefaultStyle.Clone(),
        QuickPanel = QuickPanel?.Clone() ?? new BookmarkQuickPanelSettings()
    };
}

public sealed class BookmarkRuleOverride
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BookmarkRuleEnabledMode EnabledMode { get; set; } = BookmarkRuleEnabledMode.FollowGlobal;

    public bool UseCustomStyle { get; set; } = false;
    public BookmarkStyleSettings Style { get; set; } = new();

    public void Normalize()
    {
        EnabledMode = BookmarkRuleEnabledMode.FollowGlobal;
        Style ??= new BookmarkStyleSettings();
        Style.Normalize();
    }

    public BookmarkRuleOverride Clone() => new()
    {
        EnabledMode = EnabledMode,
        UseCustomStyle = UseCustomStyle,
        Style = Style.Clone()
    };
}

public sealed class UiWindowSettings
{
    public int ManagerWidth { get; set; } = 1256;
    public int ManagerHeight { get; set; } = 760;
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

public sealed class WindowFormProfile
{
    public const int MinValidWidth = 120;
    public const int MinValidHeight = 100;
    public const int MaxValidWidth = 7680;
    public const int MaxValidHeight = 4320;

    public string ProfileId { get; set; } = "";
    public int Width { get; set; } = 0;
    public int Height { get; set; } = 0;
    public bool IsResizable { get; set; } = true;
    public string ClassName { get; set; } = "";

    public static bool IsValidSize(int width, int height) =>
        width >= MinValidWidth && width <= MaxValidWidth &&
        height >= MinValidHeight && height <= MaxValidHeight;

    public bool HasValidSize() => IsValidSize(Width, Height);

    public static string BuildDefaultProfileId(bool isResizable, string? className)
    {
        string prefix = isResizable ? "resizable" : "fixed";
        string cls = (className ?? "").Trim();
        return string.IsNullOrEmpty(cls) ? prefix : $"{prefix}:{cls}";
    }

    public void Normalize()
    {
        ClassName = (ClassName ?? "").Trim();
        ProfileId = (ProfileId ?? "").Trim();
        if (string.IsNullOrEmpty(ProfileId))
        {
            ProfileId = BuildDefaultProfileId(IsResizable, ClassName);
        }
        if (!IsValidSize(Width, Height))
        {
            Width = 0;
            Height = 0;
        }
    }
}

public sealed class BindTargetRule
{
    public const int MaxFormProfilesPerRule = 8;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string DisplayName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string TitleFilter { get; set; } = "";
    public bool ExactTitle { get; set; } = false;
    public int MaxWidth { get; set; } = 0;
    public int EdgeGap { get; set; } = 0;
    public int PeekPixels { get; set; } = 0;
    public bool RememberSize { get; set; } = true;
    public int SavedWidth { get; set; } = 0;
    public int SavedHeight { get; set; } = 0;
    public bool EnableMultiFormMemory { get; set; } = true;
    public List<WindowFormProfile> FormProfiles { get; set; } = [];
    public bool AutoRedock { get; set; } = true;
    public bool HideFromTaskbar { get; set; } = false;
    public bool KeepAliveHideForHotkeys { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DockEdge LastEdge { get; set; } = DockEdge.None;

    public int? LastOffset { get; set; } = null;
    public double? EdgeOffsetPercent { get; set; } = null;
    public int? MiniDockSlotOrder { get; set; } = null;
    public bool Enabled { get; set; } = true;
    public BookmarkRuleOverride Bookmark { get; set; } = new();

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

    public bool MatchesWindow(string procName, string className, string title, int width, bool requireEnabled = true)
    {
        if ((requireEnabled && !Enabled) || string.IsNullOrWhiteSpace(ProcessName))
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

    public WindowFormProfile? GetPrimaryResizableProfile()
    {
        if (FormProfiles == null) return null;
        return FormProfiles.FirstOrDefault(p => p != null && p.IsResizable && p.HasValidSize());
    }

    public void SyncLegacySavedSizeFromProfile(WindowFormProfile? profile)
    {
        if (profile != null && profile.IsResizable && profile.HasValidSize())
        {
            SavedWidth = profile.Width;
            SavedHeight = profile.Height;
        }
    }

    public void NormalizeFormProfiles()
    {
        FormProfiles ??= [];
        var dedup = new List<WindowFormProfile>();
        var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in FormProfiles)
        {
            if (raw == null) continue;
            raw.Normalize();
            if (!raw.HasValidSize()) continue;

            string key = $"{(raw.IsResizable ? "1" : "0")}:{raw.ClassName}";
            if (indexByKey.TryGetValue(key, out int existingIdx))
            {
                dedup[existingIdx] = raw;
            }
            else
            {
                indexByKey[key] = dedup.Count;
                dedup.Add(raw);
            }
        }

        if (dedup.Count > MaxFormProfilesPerRule)
        {
            dedup = dedup.Skip(dedup.Count - MaxFormProfilesPerRule).ToList();
        }

        FormProfiles = dedup;

        // 兼容旧版 config.json：首次升级时自动将旧单一尺寸迁入首个可拉伸 Profile
        if (FormProfiles.Count == 0 && WindowFormProfile.IsValidSize(SavedWidth, SavedHeight))
        {
            FormProfiles.Add(new WindowFormProfile
            {
                ProfileId = WindowFormProfile.BuildDefaultProfileId(true, ClassName),
                Width = SavedWidth,
                Height = SavedHeight,
                IsResizable = true,
                ClassName = ClassName
            });
        }

        if (SavedWidth <= 0 || SavedHeight <= 0)
        {
            var primary = GetPrimaryResizableProfile();
            if (primary != null)
            {
                SavedWidth = primary.Width;
                SavedHeight = primary.Height;
            }
        }
    }

    public void SeedInitialWindowForm(IntPtr hwnd, int width, int height)
    {
        if (!WindowFormProfile.IsValidSize(width, height))
            return;

        bool isResizable = true;
        string cls = ClassName ?? "";
        if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
        {
            isResizable = NativeMethods.ProbeWindowResizability(hwnd).IsResizable;
            cls = NativeMethods.GetWindowClass(hwnd).Trim();
        }

        FormProfiles ??= [];
        if (EnableMultiFormMemory)
        {
            var existing = FormProfiles.FirstOrDefault(p =>
                p != null &&
                p.IsResizable == isResizable &&
                string.Equals(p.ClassName, cls, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Width = width;
                existing.Height = height;
                existing.Normalize();
            }
            else
            {
                if (FormProfiles.Count >= MaxFormProfilesPerRule)
                {
                    FormProfiles.RemoveAt(0);
                }
                FormProfiles.Add(new WindowFormProfile
                {
                    ProfileId = WindowFormProfile.BuildDefaultProfileId(isResizable, cls),
                    Width = width,
                    Height = height,
                    IsResizable = isResizable,
                    ClassName = cls
                });
            }

            if (isResizable)
            {
                SavedWidth = width;
                SavedHeight = height;
            }
        }
        else
        {
            SavedWidth = width;
            SavedHeight = height;
        }
    }

    public string DescribeFilter(int globalPeek, int globalGap = 0)
    {
        _ = globalPeek;
        _ = globalGap;
        var parts = new List<string>();

        if (LastEdge != DockEdge.None && AutoRedock)
        {
            string edgeText = LastEdge switch
            {
                DockEdge.Left => LocalizationService.Tr("自动贴左侧", "Auto-dock Left"),
                DockEdge.Right => LocalizationService.Tr("自动贴右侧", "Auto-dock Right"),
                DockEdge.Top => LocalizationService.Tr("自动贴顶部", "Auto-dock Top"),
                DockEdge.Bottom => LocalizationService.Tr("自动贴底部", "Auto-dock Bottom"),
                _ => ""
            };
            if (edgeText.Length > 0)
                parts.Add(edgeText);
        }

        if (HideFromTaskbar)
            parts.Add(LocalizationService.Tr("任务栏已隐", "Taskbar hidden"));

        if (RememberSize)
        {
            var primary = EnableMultiFormMemory ? GetPrimaryResizableProfile() : null;
            int dispW = primary?.Width ?? SavedWidth;
            int dispH = primary?.Height ?? SavedHeight;
            if ((dispW <= 0 || dispH <= 0) && EnableMultiFormMemory && FormProfiles != null)
            {
                var firstValid = FormProfiles.FirstOrDefault(p => p != null && p.HasValidSize());
                if (firstValid != null)
                {
                    dispW = firstValid.Width;
                    dispH = firstValid.Height;
                }
            }

            if (dispW > 0 && dispH > 0)
            {
                string sizeText = (EnableMultiFormMemory && FormProfiles != null && FormProfiles.Count > 1)
                    ? LocalizationService.Tr($"{dispW}×{dispH} ({FormProfiles.Count}形态)", $"{dispW}×{dispH} ({FormProfiles.Count} forms)")
                    : $"{dispW}×{dispH}";
                parts.Add(sizeText);
            }
        }

        if (MaxWidth > 0)
            parts.Add($"≤{MaxWidth}px");

        return string.Join("  ·  ", parts);
    }
}

public enum NotificationAnchorCorner
{
    TopRight,
    TopLeft,
    BottomRight,
    BottomLeft
}

/// <summary>
/// 桌面消息通知卡片尺寸预设。
/// </summary>
public enum NotificationCardSizePreset
{
    Compact,
    Standard,
    Large
}

/// <summary>
/// 桌面消息通知卡片视觉材质样式。
/// </summary>
public enum NotificationCardStyle
{
    Acrylic,
    Frosted,
    Solid
}

public enum NotificationMonitorMode
{
    Primary,
    CursorMonitor,
    SpecificIndex
}

public sealed class NotificationHubSettings
{
    public bool Enabled { get; set; } = false;
    public bool EnableWeChat { get; set; } = true;
    public bool UseTransparentUiaHideForWeChat { get; set; } = true;
    public bool EnableQQ { get; set; } = true;
    public bool EnableWeCom { get; set; } = false;
    public bool EnableDingTalk { get; set; } = false;
    public bool EnableFeishu { get; set; } = false;
    public bool EnableTIM { get; set; } = false;
    public bool EnableTelegram { get; set; } = false;
    public bool EnableDiscord { get; set; } = false;
    public bool PrivacyMode { get; set; } = false;
    public bool PauseInFullscreen { get; set; } = true;
    public bool SyncBookmarkUnreadBadge { get; set; } = true;
    public bool ShowFullscreenSummaryOnExit { get; set; } = true;
    public bool AllowAtMentionInMutedGroup { get; set; } = true;
    public List<string> MutedSenders { get; set; } = [];
    public int DisplayDurationSeconds { get; set; } = 5;
    public int MaxVisibleCards { get; set; } = 3;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotificationMonitorMode MonitorMode { get; set; } = NotificationMonitorMode.Primary;

    public int MonitorIndex { get; set; } = 0;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotificationAnchorCorner AnchorCorner { get; set; } = NotificationAnchorCorner.TopRight;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotificationCardSizePreset CardSize { get; set; } = NotificationCardSizePreset.Standard;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotificationCardStyle CardStyle { get; set; } = NotificationCardStyle.Acrylic;

    public int OpacityPercent { get; set; } = 90;

    public int MarginRight { get; set; } = 24;
    public int MarginTop { get; set; } = 140;

    public void Normalize()
    {
        DisplayDurationSeconds = Math.Clamp(DisplayDurationSeconds, 3, 15);
        MaxVisibleCards = Math.Clamp(MaxVisibleCards, 1, 5);
        OpacityPercent = Math.Clamp(OpacityPercent, 55, 100);
        MarginRight = Math.Clamp(MarginRight, 0, 400);
        MarginTop = Math.Clamp(MarginTop, 0, 600);
        MonitorIndex = Math.Clamp(MonitorIndex, 0, 15);
        if (!Enum.IsDefined(typeof(NotificationMonitorMode), MonitorMode))
            MonitorMode = NotificationMonitorMode.Primary;
        if (!Enum.IsDefined(typeof(NotificationAnchorCorner), AnchorCorner))
            AnchorCorner = NotificationAnchorCorner.TopRight;
        if (!Enum.IsDefined(typeof(NotificationCardSizePreset), CardSize))
            CardSize = NotificationCardSizePreset.Standard;
        if (!Enum.IsDefined(typeof(NotificationCardStyle), CardStyle))
            CardStyle = NotificationCardStyle.Acrylic;

        MutedSenders ??= [];
        var dedup = new List<string>(MutedSenders.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in MutedSenders)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string trimmed = raw.Trim();
            if (seen.Add(trimmed))
                dedup.Add(trimmed);
        }
        MutedSenders = dedup;
    }

    public static string BuildMutedSenderKey(string appKey, string senderName)
    {
        string app = string.IsNullOrWhiteSpace(appKey) ? "" : appKey.Trim().ToLowerInvariant();
        string sender = string.IsNullOrWhiteSpace(senderName) ? "" : senderName.Trim();
        return app.Length == 0 || sender.Length == 0 ? "" : $"{app}::{sender}";
    }

    public static string GetAppDisplayName(string? appKey)
    {
        string norm = (appKey ?? "").Trim().ToLowerInvariant();
        return norm switch
        {
            "wechat" => LocalizationService.Tr("微信", "WeChat"),
            "qq" => "QQ",
            "wecom" => LocalizationService.Tr("企业微信", "WeCom"),
            "dingtalk" => LocalizationService.Tr("钉钉", "DingTalk"),
            "feishu" => LocalizationService.Tr("飞书", "Feishu / Lark"),
            "tim" => "TIM",
            "telegram" => "Telegram",
            "discord" => "Discord",
            "summary" => LocalizationService.Tr("全屏消息汇总", "Fullscreen Summary"),
            _ => string.IsNullOrWhiteSpace(appKey)
                ? LocalizationService.Tr("消息通知", "Notification")
                : appKey.Trim()
        };
    }

    public static (string AppLabel, string SenderName) FormatMutedKeyForDisplay(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
            return (LocalizationService.Tr("未知", "Unknown"), "");
        int idx = rawKey.IndexOf("::", StringComparison.Ordinal);
        if (idx <= 0)
            return (LocalizationService.Tr("会话", "Chat"), rawKey.Trim());
        string app = GetAppDisplayName(rawKey[..idx]);
        return (app, rawKey[(idx + 2)..]);
    }

    public bool IsSenderMuted(string appKey, string senderName)
    {
        if (MutedSenders == null || MutedSenders.Count == 0)
            return false;
        string key = BuildMutedSenderKey(appKey, senderName);
        if (key.Length == 0)
            return false;
        for (int i = 0; i < MutedSenders.Count; i++)
        {
            if (string.Equals(MutedSenders[i], key, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public bool AddMutedSender(string appKey, string senderName)
    {
        string key = BuildMutedSenderKey(appKey, senderName);
        if (key.Length == 0)
            return false;
        MutedSenders ??= [];
        for (int i = 0; i < MutedSenders.Count; i++)
        {
            if (string.Equals(MutedSenders[i], key, StringComparison.Ordinal))
                return false;
        }
        MutedSenders.Add(key);
        return true;
    }

    public bool RemoveMutedSender(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey) || MutedSenders == null)
            return false;
        return MutedSenders.RemoveAll(k => string.Equals(k, rawKey.Trim(), StringComparison.Ordinal)) > 0;
    }

    public NotificationHubSettings Clone() => new()
    {
        Enabled = Enabled,
        EnableWeChat = EnableWeChat,
        UseTransparentUiaHideForWeChat = UseTransparentUiaHideForWeChat,
        EnableQQ = EnableQQ,
        EnableWeCom = EnableWeCom,
        EnableDingTalk = EnableDingTalk,
        EnableFeishu = EnableFeishu,
        EnableTIM = EnableTIM,
        EnableTelegram = EnableTelegram,
        EnableDiscord = EnableDiscord,
        PrivacyMode = PrivacyMode,
        PauseInFullscreen = PauseInFullscreen,
        SyncBookmarkUnreadBadge = SyncBookmarkUnreadBadge,
        ShowFullscreenSummaryOnExit = ShowFullscreenSummaryOnExit,
        AllowAtMentionInMutedGroup = AllowAtMentionInMutedGroup,
        MutedSenders = MutedSenders?.ToList() ?? [],
        DisplayDurationSeconds = DisplayDurationSeconds,
        MaxVisibleCards = MaxVisibleCards,
        MonitorMode = MonitorMode,
        MonitorIndex = MonitorIndex,
        AnchorCorner = AnchorCorner,
        CardSize = CardSize,
        CardStyle = CardStyle,
        OpacityPercent = OpacityPercent,
        MarginRight = MarginRight,
        MarginTop = MarginTop
    };
}

public sealed class WorkspacePreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> EnabledProcessNames { get; set; } = [];
    public List<string> EnabledRuleIds { get; set; } = [];

    // 跨模块全栈环境联动（可选随场景一键切换通知、隐私脱敏、桌面歌词、托盘隐藏与全屏免打扰）
    public bool SyncEnvironment { get; set; } = false;
    public bool EnvEnginePaused { get; set; } = false;
    public bool EnvNotificationEnabled { get; set; } = false;
    public bool EnvNotificationPrivacyMode { get; set; } = false;
    public bool EnvDesktopLyricsEnabled { get; set; } = false;
    public bool EnvTrayDeepHideEnabled { get; set; } = true;
    public bool EnvBlockOnFullscreen { get; set; } = true;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
            Id = Guid.NewGuid().ToString("N")[..8];
        Name = (Name ?? "").Trim();
        if (Name.Length == 0)
            Name = LocalizationService.Tr("未命名场景", "Unnamed Preset");
        EnabledProcessNames = (EnabledProcessNames ?? [])
            .Select(BindTargetRule.CleanProcessName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        EnabledRuleIds = (EnabledRuleIds ?? [])
            .Select(id => (id ?? "").Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public void CaptureFrom(AppConfig cfg, bool enginePaused, bool syncEnvironment)
    {
        EnabledRuleIds = cfg.Targets
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Id))
            .Select(r => r.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        EnabledProcessNames = cfg.Targets
            .Where(r => r.Enabled)
            .Select(r => r.ProcessName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        SyncEnvironment = syncEnvironment;
        if (syncEnvironment)
        {
            EnvEnginePaused = enginePaused;
            EnvNotificationEnabled = cfg.NotificationHub.Enabled;
            EnvNotificationPrivacyMode = cfg.NotificationHub.PrivacyMode;
            EnvDesktopLyricsEnabled = cfg.Bookmark.EnableDesktopLyrics;
            EnvTrayDeepHideEnabled = cfg.TrayDeepHide.Enabled;
            EnvBlockOnFullscreen = cfg.BlockOnFullscreen;
        }
        Normalize();
    }

    public bool IsRuleEnabledInPreset(BindTargetRule rule, HashSet<string> knownConfigRuleIds)
    {
        if (EnabledRuleIds is { Count: > 0 })
        {
            if (EnabledRuleIds.Contains(rule.Id, StringComparer.Ordinal))
                return true;
            // 若该预设已记录精确 RuleId（且至少命中当前库中 1 条规则），则严格按 RuleId 匹配，避免误伤同进程多窗口规则
            if (EnabledRuleIds.Any(knownConfigRuleIds.Contains))
                return false;
        }
        return EnabledProcessNames.Contains(rule.ProcessName, StringComparer.OrdinalIgnoreCase);
    }

    public bool MatchesCurrentState(AppConfig cfg, bool enginePaused)
    {
        var knownIds = cfg.Targets.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var r in cfg.Targets)
        {
            if (r.Enabled != IsRuleEnabledInPreset(r, knownIds))
                return false;
        }
        if (SyncEnvironment)
        {
            if (enginePaused != EnvEnginePaused ||
                cfg.NotificationHub.Enabled != EnvNotificationEnabled ||
                (EnvNotificationEnabled && cfg.NotificationHub.PrivacyMode != EnvNotificationPrivacyMode) ||
                cfg.Bookmark.EnableDesktopLyrics != EnvDesktopLyricsEnabled ||
                cfg.TrayDeepHide.Enabled != EnvTrayDeepHideEnabled ||
                cfg.BlockOnFullscreen != EnvBlockOnFullscreen)
            {
                return false;
            }
        }
        return true;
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
    public bool UseElevatedAutoStart { get; set; } = false;
    public bool FirstBookmarkTipShown { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;
    public bool TargetsInitialized { get; set; } = true;
    public bool SizeMemoryUpgraded { get; set; } = true;
    public bool WinUiLayoutUpgraded { get; set; } = true;
    public bool TrayDeepHideDefaultUpgraded { get; set; } = false;
    public DesktopDoubleClickSettings DesktopDoubleClick { get; set; } = new();
    public PinBorderSettings PinBorder { get; set; } = new();
    public TrayDeepHideSettings TrayDeepHide { get; set; } = new();
    public PersonalizationSettings Personalization { get; set; } = new();
    public BookmarkGlobalSettings Bookmark { get; set; } = new();
    public UiWindowSettings Ui { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();
    public NotificationHubSettings NotificationHub { get; set; } = new();
    public List<string> FavoritePreferences { get; set; } = [];
    public List<WorkspacePreset> Presets { get; set; } = [];
    public string ActivePresetId { get; set; } = "";
    public List<BindTargetRule> Targets { get; set; } = [];

    public BookmarkStyleSettings ResolveBookmarkStyle(BindTargetRule? rule) =>
        rule is { Bookmark.UseCustomStyle: true } ? rule.Bookmark.Style : Bookmark.DefaultStyle;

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
            if (dirTrimmed.Length == 2 && dirTrimmed[1] == ':')
            {
                return dirTrimmed + Path.DirectorySeparatorChar;
            }

            // 仅当自身位于真实的 app 部署子目录且父目录存在外层启动器 EdgeStudio.exe 时才回退父目录，防止单层名为 app 的自定义文件夹越界污染父级
            if (string.Equals(Path.GetFileName(dirTrimmed), "app", StringComparison.OrdinalIgnoreCase) &&
                !Directory.Exists(Path.Combine(dirTrimmed, "app")))
            {
                string? parent = Path.GetDirectoryName(dirTrimmed);
                if (!string.IsNullOrEmpty(parent) &&
                    Directory.Exists(parent) &&
                    File.Exists(Path.Combine(parent, "EdgeStudio.exe")))
                {
                    return parent;
                }
            }
            return dirTrimmed;
        }
    }

    private static string? s_customConfigFilePath;

    public static void SetCustomConfigFilePath(string? path)
    {
        s_customConfigFilePath = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    [JsonIgnore]
    public static string PortableFlagFilePath => Path.Combine(BaseDir, "portable.flag");

    [JsonIgnore]
    public static bool IsPortableModeEnabled =>
        string.IsNullOrWhiteSpace(s_customConfigFilePath) && File.Exists(PortableFlagFilePath);

    [JsonIgnore]
    public static string LocalAppDataConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EdgeStudio");

    [JsonIgnore]
    public static string ConfigDir => IsPortableModeEnabled ? BaseDir : LocalAppDataConfigDir;

    [JsonIgnore]
    public static string ConfigFilePath =>
        s_customConfigFilePath ?? Path.Combine(ConfigDir, "config.json");

    [JsonIgnore]
    public static string LegacyConfigFilePath => Path.Combine(BaseDir, "config.json");

    public static bool SetPortableMode(bool enable, AppConfig currentConfig, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (enable)
            {
                File.WriteAllText(
                    PortableFlagFilePath,
                    "EdgeStudio Portable Mode Flag\r\nDeleting this file switches configuration back to %LocalAppData%\\EdgeStudio\\config.json\r\n");
                currentConfig.Save();
            }
            else
            {
                if (File.Exists(PortableFlagFilePath))
                    File.Delete(PortableFlagFilePath);
                // 切回本机模式后立即把当前配置写入 %LocalAppData%\EdgeStudio\config.json，并清理根目录残留
                currentConfig.Save();
                try
                {
                    if (File.Exists(LegacyConfigFilePath))
                        File.Delete(LegacyConfigFilePath);
                }
                catch { }
            }
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    [JsonIgnore]
    public static string AutoStartExecutablePath
    {
        get
        {
            string rootLauncher = Path.Combine(BaseDir, "EdgeStudio.exe");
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
        GlobalEdgeGap = 0;
        PeekPixels = 0;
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
        if (!TrayDeepHideDefaultUpgraded)
        {
            if (TrayDeepHide.ProcessNames.Count == 0)
            {
                TrayDeepHide.Enabled = true;
            }
            TrayDeepHideDefaultUpgraded = true;
        }

        Personalization ??= new PersonalizationSettings();
        Personalization.Normalize();

        Bookmark ??= new BookmarkGlobalSettings();
        Bookmark.Normalize();

        Ui ??= new UiWindowSettings();
        if (!WinUiLayoutUpgraded)
        {
            if (Ui.ManagerWidth < 1000) Ui.ManagerWidth = 1256;
            if (Ui.ManagerHeight < 680) Ui.ManagerHeight = 760;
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
        Hotkeys.ToggleMainWindow = HotkeyManager.NormalizeString(Hotkeys.ToggleMainWindow);
        Hotkeys.ToggleSecondaryTray = HotkeyManager.NormalizeString(Hotkeys.ToggleSecondaryTray);

        Update ??= new UpdateSettings();
        Update.Normalize();

        NotificationHub ??= new NotificationHubSettings();
        NotificationHub.Normalize();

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
            rule.ExePath = (rule.ExePath ?? "").Trim();
            rule.ClassName = (rule.ClassName ?? "").Trim();
            rule.TitleFilter = (rule.TitleFilter ?? "").Trim();
            if (string.IsNullOrWhiteSpace(rule.DisplayName))
                rule.DisplayName = rule.ProcessName;
            if (rule.MaxWidth < 0) rule.MaxWidth = 0;
            rule.EdgeGap = 0;
            rule.PeekPixels = 0;
            if (rule.EdgeOffsetPercent.HasValue)
                rule.EdgeOffsetPercent = Math.Clamp(rule.EdgeOffsetPercent.Value, 0.0, 1.0);
            if (rule.SavedWidth < 0 || rule.SavedWidth > WindowFormProfile.MaxValidWidth) rule.SavedWidth = 0;
            if (rule.SavedHeight < 0 || rule.SavedHeight > WindowFormProfile.MaxValidHeight) rule.SavedHeight = 0;
            rule.NormalizeFormProfiles();
            if (!Enum.IsDefined(typeof(DockEdge), rule.LastEdge))
                rule.LastEdge = DockEdge.None;
            rule.Bookmark ??= new BookmarkRuleOverride();
            rule.Bookmark.Normalize();
        }

        Targets.RemoveAll(r => string.IsNullOrWhiteSpace(r.ProcessName));

        Presets ??= [];
        foreach (var preset in Presets)
            preset.Normalize();
        ActivePresetId = (ActivePresetId ?? "").Trim();
        if (ActivePresetId.Length > 0 && !Presets.Any(p => string.Equals(p.Id, ActivePresetId, StringComparison.Ordinal)))
            ActivePresetId = "";
    }

    private static void CleanupPortableLegacyConfig(string currentMachineId)
    {
        // 指定 --config 隔离路径或已显式开启真便携模式时，严禁清理根目录 config.json
        if (!string.IsNullOrWhiteSpace(s_customConfigFilePath) || IsPortableModeEnabled)
            return;

        try
        {
            if (!File.Exists(LegacyConfigFilePath))
                return;

            // 若本机 %LocalAppData% 尚无配置，或根目录便携配置文件比本机旧残留文件更新（如用户手动删除 portable.flag 切回本机模式），无损迁移最新配置防回档
            bool shouldMigrate = !File.Exists(ConfigFilePath) ||
                                 File.GetLastWriteTimeUtc(LegacyConfigFilePath) > File.GetLastWriteTimeUtc(ConfigFilePath);
            if (shouldMigrate)
            {
                var legacy = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(LegacyConfigFilePath), JsonOptions);
                if (legacy != null)
                {
                    legacy.MachineId = currentMachineId;
                    SanitizeCrossMachinePaths(legacy);
                    legacy.Normalize();
                    legacy.Save();
                }
            }

            File.Delete(LegacyConfigFilePath);
        }
        catch
        {
            // Ignore cleanup errors on read-only media
        }
    }

    private static void SanitizeCrossMachinePaths(AppConfig cfg)
    {
        if (cfg.Targets != null)
        {
            foreach (var r in cfg.Targets)
            {
                if (!string.IsNullOrWhiteSpace(r.ExePath) && !File.Exists(r.ExePath))
                    r.ExePath = "";
            }
        }

        if (cfg.TrayDeepHide?.KnownExePaths != null)
        {
            var invalidKeys = cfg.TrayDeepHide.KnownExePaths
                .Where(kv => string.IsNullOrWhiteSpace(kv.Value) || !File.Exists(kv.Value))
                .Select(kv => kv.Key)
                .ToList();
            foreach (string k in invalidKeys)
                cfg.TrayDeepHide.KnownExePaths.Remove(k);
        }

        if (cfg.Bookmark?.CustomLocalLrcPaths != null)
        {
            var deadLrc = cfg.Bookmark.CustomLocalLrcPaths
                .Where(kv => string.IsNullOrWhiteSpace(kv.Value) || !File.Exists(kv.Value))
                .Select(kv => kv.Key)
                .ToList();
            foreach (string k in deadLrc)
                cfg.Bookmark.CustomLocalLrcPaths.Remove(k);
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
                            bool needSave = !sameMachine || !loaded.TargetsInitialized || !loaded.SizeMemoryUpgraded || !loaded.WinUiLayoutUpgraded || !loaded.TrayDeepHideDefaultUpgraded;

                            if (!sameMachine)
                            {
                                // 跨电脑迁移/便携 U 盘漫游：完整保留用户的贴边规则、书签样式、快捷键与偏好，仅温和剔除本机不存在的硬编码路径
                                SanitizeCrossMachinePaths(loaded);
                                loaded.MachineId = currentMachineId;
                            }

                            loaded.Normalize();
                            LocalizationService.SetLanguage(loaded.Personalization.Language, raiseEvent: false);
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
        LocalizationService.SetLanguage(cfg.Personalization.Language, raiseEvent: false);
        cfg.Save();
        return cfg;
    }

    public bool ExportToFile(string filePath, bool includeLocalPaths, bool includeTrayList, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            string rawJson = JsonSerializer.Serialize(this, JsonOptions);
            var clone = JsonSerializer.Deserialize<AppConfig>(rawJson, JsonOptions) ?? new AppConfig();
            clone.MachineId = "";

            // 导出备份始终脱敏密码/手势哈希，杜绝泄漏与跨机锁死
            clone.TrayDeepHide.ClearProtection();
            if (!includeTrayList)
            {
                clone.TrayDeepHide.ProcessNames.Clear();
                clone.TrayDeepHide.KnownExePaths.Clear();
                clone.TrayDeepHide.Enabled = false;
                clone.TrayDeepHide.TrayListRedactedInExport = true;
            }
            else
            {
                clone.TrayDeepHide.TrayListRedactedInExport = false;
            }

            if (!includeLocalPaths)
            {
                foreach (var r in clone.Targets)
                    r.ExePath = "";
                clone.TrayDeepHide.KnownExePaths.Clear();
                clone.Bookmark.CustomLocalLrcPaths.Clear();
            }

            clone.Normalize();
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, JsonSerializer.Serialize(clone, JsonOptions));
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool ImportFromFile(string filePath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (!File.Exists(filePath))
            {
                errorMessage = "找不到指定的配置文件。";
                return false;
            }

            string raw = File.ReadAllText(filePath);
            var imported = JsonSerializer.Deserialize<AppConfig>(raw, JsonOptions);
            if (imported == null)
            {
                errorMessage = "配置文件格式无效。";
                return false;
            }

            SanitizeCrossMachinePaths(imported);
            imported.Normalize();

            // 将导入的数据应用到当前实例（保留当前机器码，若当前已开启隐私锁且导入包无保护，保留或覆盖非敏感项）
            SnapThreshold = imported.SnapThreshold;
            UnsnapThreshold = imported.UnsnapThreshold;
            MaxSmallModeWidth = imported.MaxSmallModeWidth;
            HideDelayMs = imported.HideDelayMs;
            AnimationDurationMs = imported.AnimationDurationMs;
            BlockOnFullscreen = imported.BlockOnFullscreen;
            UseElevatedAutoStart = imported.UseElevatedAutoStart;
            DesktopDoubleClick = imported.DesktopDoubleClick;
            PinBorder = imported.PinBorder;
            Personalization = imported.Personalization;
            Bookmark = imported.Bookmark;
            Ui = imported.Ui;
            Hotkeys = imported.Hotkeys;
            Update = imported.Update;
            NotificationHub = imported.NotificationHub;
            FavoritePreferences = imported.FavoritePreferences;
            Presets = imported.Presets;
            ActivePresetId = imported.ActivePresetId;
            Targets = imported.Targets;

            if (!TrayDeepHide.IsProtected && !imported.TrayDeepHide.TrayListRedactedInExport)
            {
                TrayDeepHide.Enabled = imported.TrayDeepHide.Enabled;
                TrayDeepHide.EnableResidentMonitor = imported.TrayDeepHide.EnableResidentMonitor;
                TrayDeepHide.ProcessNames = new List<string>(imported.TrayDeepHide.ProcessNames);
                TrayDeepHide.KnownExePaths = new Dictionary<string, string>(
                    imported.TrayDeepHide.KnownExePaths,
                    StringComparer.OrdinalIgnoreCase);
            }

            MachineId = GetCurrentMachineId();
            Normalize();
            LocalizationService.SetLanguage(Personalization.Language, raiseEvent: true);
            Save();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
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
            TrayDeepHideDefaultUpgraded = true;
            Normalize();
            string targetPath = ConfigFilePath;
            string? targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }
            string json = JsonSerializer.Serialize(this, JsonOptions);
            string tmpPath = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, targetPath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch { }
            }
            return json;
        }
        catch
        {
            return string.Empty;
        }
    }
}
