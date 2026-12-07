using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JwSteel.Data;

/// <summary>データベースへの接続（ローカル = SQLite、リモート = SQL Server）と初期化。</summary>
public sealed class Database
{
    private readonly DbContextOptions<AppDbContext> _options;
    public DatabaseConfig Config { get; }
    public string Description { get; }

    public Database(DatabaseConfig config)
    {
        Config = config;
        var b = new DbContextOptionsBuilder<AppDbContext>();
        if (config.IsRemote)
        {
            var cs = new SqlConnectionStringBuilder
            {
                DataSource = config.Server,
                InitialCatalog = config.Database,
                TrustServerCertificate = config.TrustServerCertificate,
                ConnectTimeout = config.ConnectTimeout,
            };
            if (string.IsNullOrEmpty(config.UserName)) cs.IntegratedSecurity = true;
            else
            {
                cs.UserID = config.UserName;
                cs.Password = config.GetPassword();
            }
            b.UseSqlServer(cs.ConnectionString);
            Description = $"SQL Server {config.Server} / {config.Database}";
        }
        else
        {
            string path = LocalPath(config);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            b.UseSqlite($"Data Source={path}");
            Description = "ローカル " + path;
        }
        _options = b.Options;
    }

    public static string LocalPath(DatabaseConfig config) =>
        string.IsNullOrWhiteSpace(config.LocalPath) ? AppPaths.DefaultDatabase : config.LocalPath;

    public AppDbContext Open() => new(_options);

    /// <summary>直近の <see cref="Initialize"/> でデータベースの構造を直した内容（直していなければ空）</summary>
    public IReadOnlyList<string> SchemaChanges { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// テーブルが無ければ作り、基礎データが空なら初期値を入れる。
    /// ローカル（SQLite）は、構造が実体クラスと違っていれば合わせる（<see cref="SqliteSchemaSync"/>。直す前にバックアップを取る）。
    /// </summary>
    public void Initialize()
    {
        using (var db = Open()) db.Database.EnsureCreated();
        if (!Config.IsRemote) SchemaChanges = SqliteSchemaSync.Apply(Open, Backup);
        using (var db = Open()) Seed.Apply(db);
    }

    /// <summary>接続できるか試す（設定画面用）。失敗したら理由を返す。</summary>
    public string? Test()
    {
        try
        {
            using var db = Open();
            return db.Database.CanConnect() ? null : "接続できません";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>ローカルのデータベースファイルを backup フォルダへコピーする（直近 10 個を残す）。</summary>
    public string? Backup()
    {
        if (Config.IsRemote) return null;
        string path = LocalPath(Config);
        if (!File.Exists(path)) return null;
        SqliteConnection.ClearAllPools();
        Directory.CreateDirectory(AppPaths.BackupDirectory);
        string name = Path.GetFileNameWithoutExtension(path);
        string target = Path.Combine(AppPaths.BackupDirectory, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.db");
        File.Copy(path, target, overwrite: true);
        foreach (var old in new DirectoryInfo(AppPaths.BackupDirectory).GetFiles($"{name}_*.db").OrderByDescending(f => f.Name).Skip(10))
        {
            try { old.Delete(); } catch { /* 消せなくても続ける */ }
        }
        return target;
    }
}

/// <summary>基礎データの初期値</summary>
internal static class Seed
{
    public static void Apply(AppDbContext db)
    {
        if (db.MaterialTypes.Any()) return;
        var beam = new MaterialType { Name = "梁", Kind = Core.MaterialKind.Beam };
        beam.Materials.Add(new Material { Name = "H形鋼", GeneralTitle = "H-200x100", Parameter = "H-200x100x5.5x8", UnitName = "m", Kind = Core.MaterialKind.Beam, BeamWidth = Core.BeamWidthClass.W100 });
        beam.Materials.Add(new Material { Name = "H形鋼", GeneralTitle = "H-200x200", Parameter = "H-200x200x8x12", UnitName = "m", Kind = Core.MaterialKind.Beam, BeamWidth = Core.BeamWidthClass.W200 });
        var hardware = new MaterialType { Name = "金物", Kind = Core.MaterialKind.Hardware };
        hardware.Materials.Add(new Material { Name = "B金物", GeneralTitle = "B", UnitName = "個", Kind = Core.MaterialKind.Hardware });
        hardware.Materials.Add(new Material { Name = "BG金物", GeneralTitle = "BG", UnitName = "個", Kind = Core.MaterialKind.Hardware });
        var pillar = new MaterialType { Name = "柱", Kind = Core.MaterialKind.Pillar };
        db.MaterialTypes.AddRange(beam, hardware, pillar);
        db.SaveChanges();
    }
}
