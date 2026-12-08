using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using JwSteel.Core;
using JwSteel.Core.Settings;

namespace JwSteel.Data;

public sealed class HoleRuleEntry
{
    public HoleOrigin Origin { get; set; }
    public bool Top { get; set; }
    public bool Center { get; set; }
    public bool Bottom { get; set; }
}

/// <summary>穴あけ規則の上書き（既定と違うものだけ保存する）</summary>
public sealed class HoleRuleConfig
{
    public List<HoleRuleEntry> Normal { get; set; } = new();
    public List<HoleRuleEntry> Minimal { get; set; } = new();
    public double GExtraPillarMinGap { get; set; } = 45;

    public HoleFaceRules ToRules()
    {
        var r = new HoleFaceRules();
        foreach (var e in Normal) r.Set(false, e.Origin, new FaceFlags(e.Top, e.Center, e.Bottom));
        foreach (var e in Minimal) r.Set(true, e.Origin, new FaceFlags(e.Top, e.Center, e.Bottom));
        return r;
    }

    public void From(HoleFaceRules rules)
    {
        Normal.Clear();
        Minimal.Clear();
        foreach (var (minimal, origin, f) in rules.Overrides)
            (minimal ? Minimal : Normal).Add(new HoleRuleEntry { Origin = origin, Top = f.Top, Center = f.Center, Bottom = f.Bottom });
    }
}

public sealed class ParseConfig
{
    /// <summary>面積 0 の候補矩形を梁から除外する</summary>
    public bool ExcludeDegenerateRectangles { get; set; } = true;
}

public sealed class UiConfig
{
    /// <summary>ソフトの出力フォルダ（工事ごとに「工事名」フォルダを作る）</summary>
    public string? ExportRoot { get; set; }
    /// <summary>3D 表示の階高（mm）</summary>
    public double FloorHeight { get; set; } = 2000;
    public double WindowWidth { get; set; } = 1500;
    public double WindowHeight { get; set; } = 900;
}

public sealed class DatabaseConfig
{
    public const string ModeLocal = "Local";
    public const string ModeRemote = "Remote";

    public string Mode { get; set; } = ModeLocal;
    /// <summary>SQLite ファイルの場所（空なら既定）</summary>
    public string LocalPath { get; set; } = "";
    public string Server { get; set; } = "";
    public string Database { get; set; } = "";
    public string UserName { get; set; } = "";
    public string PasswordProtected { get; set; } = "";
    public bool TrustServerCertificate { get; set; } = true;
    public int ConnectTimeout { get; set; } = 15;

    [JsonIgnore]
    public bool IsRemote => string.Equals(Mode, ModeRemote, StringComparison.OrdinalIgnoreCase);

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("JwSteel.Database.v1");

    /// <summary>パスワードは Windows のユーザーごとの保護（DPAPI）で暗号化して保存する。</summary>
    public string GetPassword()
    {
        if (string.IsNullOrEmpty(PasswordProtected)) return "";
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(PasswordProtected), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return "";
        }
    }

    public void SetPassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            PasswordProtected = "";
            return;
        }
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser);
        PasswordProtected = Convert.ToBase64String(data);
    }

    public DatabaseConfig Clone() => (DatabaseConfig)MemberwiseClone();
}

/// <summary>更新と端末の登録（配布の管理サーバーとのやりとり）</summary>
public sealed class UpdateConfig
{
    public const string ChannelStable = "stable";
    public const string ChannelBeta = "beta";

    /// <summary>受け取る更新の種類（stable = 安定版、beta = 先行版）</summary>
    public string Channel { get; set; } = ChannelStable;
    /// <summary>最後にサーバーへ確かめた時の結果。false ならこの端末は停止されている（つながらない時はこの値に従う）</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>停止されている時にサーバーから届いた案内</summary>
    public string DisabledMessage { get; set; } = "";
    /// <summary>最後に表示したお知らせ（同じものを何度も出さない）</summary>
    public string LastNotice { get; set; } = "";
    /// <summary>Windows の端末 ID を読めない時に使う、この設定ファイルだけの ID</summary>
    public string? FallbackMachineId { get; set; }
}

/// <summary>アプリ全体の設定（appconfig.json）</summary>
public sealed class AppConfig
{
    public CsvOptions Csv { get; set; } = new();
    public ParseConfig Parse { get; set; } = new();
    public HoleRuleConfig HoleRules { get; set; } = new();
    public UiConfig Ui { get; set; } = new();
    public DatabaseConfig Database { get; set; } = new();
    public UpdateConfig Update { get; set; } = new();

    /// <summary>解析の設定の土台（色は顧客設定または自動解析で上書きする）</summary>
    public AnalysisOptions BuildOptions()
    {
        return new AnalysisOptions
        {
            Csv = Csv.Clone(),
            HoleRules = HoleRules.ToRules(),
            GExtraPillarMinGap = HoleRules.GExtraPillarMinGap,
            ExcludeDegenerateRectangles = Parse.ExcludeDegenerateRectangles,
        };
    }
}

/// <summary>設定ファイルの読み書き。場所は %LocalAppData%\JwSteel。</summary>
public static class AppPaths
{
    public static string DataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JwSteel");

    public static string ConfigFile => Path.Combine(DataDirectory, "appconfig.json");
    public static string DefaultDatabase => Path.Combine(DataDirectory, "jwsteel.db");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
    public static string BackupDirectory => Path.Combine(DataDirectory, "backup");
    public static string StyleProfiles => Path.Combine(DataDirectory, "style-profiles.json");
}

public static class AppConfigStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private static AppConfig? _current;

    public static AppConfig Current => _current ??= Load();

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return _current = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile), Json) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            AppLog.Warn("設定ファイルを読み込めないため既定値を使います: " + ex.Message);
        }
        return _current = new AppConfig();
    }

    public static void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var tmp = AppPaths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
    }
}

/// <summary>ログ（日付ごとのテキストファイル）</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    public static event Action<string>? Written;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : message + Environment.NewLine + ex);

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                File.AppendAllText(Path.Combine(AppPaths.LogDirectory, $"{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // ログが書けなくても処理は続ける
        }
        Written?.Invoke(line);
    }

    public static IReadOnlyList<string> Files()
    {
        try
        {
            return Directory.Exists(AppPaths.LogDirectory)
                ? Directory.GetFiles(AppPaths.LogDirectory, "*.log").OrderByDescending(f => f).ToList()
                : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static string[] Read(string file, int maxLines = 5000)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var lines = sr.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            return lines.Length > maxLines ? lines[^maxLines..] : lines;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
