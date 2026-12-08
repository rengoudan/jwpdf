using Microsoft.EntityFrameworkCore;

namespace JwSteel.UpdateServer;

/// <summary>版本的状态。beta 通道能看到 Beta 和 Stable，stable 通道只看到 Stable。</summary>
public enum ReleaseStatus { Draft = 0, Beta = 1, Stable = 2, Withdrawn = 3 }

public enum AssetType { Full = 0, Delta = 1, Setup = 2 }

public class Release
{
    public int Id { get; set; }
    public string Version { get; set; } = "";
    public ReleaseStatus Status { get; set; }
    /// <summary>更新说明（客户端升级提示时显示）</summary>
    public string Notes { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public List<Asset> Assets { get; set; } = new();
}

public class Asset
{
    public int Id { get; set; }
    public int ReleaseId { get; set; }
    public Release Release { get; set; } = null!;
    public AssetType Type { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha1 { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Downloads { get; set; }
}

/// <summary>客户端回传的机器。第一次回传时登记，默认启用。</summary>
public class Machine
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>管理员写的备注（客户名等）</summary>
    public string Remark { get; set; } = "";
    public string HostName { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string Channel { get; set; } = "";
    public string LastIp { get; set; } = "";
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public long CheckIns { get; set; }
}

public class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public class Admin
{
    public int Id { get; set; }
    public string UserName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class ApiToken
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>令牌本身不保存，只保存 SHA-256</summary>
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public bool Revoked { get; set; }
}

public class AuditLog
{
    public int Id { get; set; }
    public DateTime Time { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
}

public class Db(DbContextOptions<Db> options) : DbContext(options)
{
    public DbSet<Release> Releases => Set<Release>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<Admin> Admins => Set<Admin>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Release>().HasIndex(x => x.Version).IsUnique();
        b.Entity<Asset>().HasIndex(x => new { x.ReleaseId, x.FileName }).IsUnique();
        b.Entity<Asset>().HasOne(x => x.Release).WithMany(x => x.Assets).HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Machine>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Machine>().HasIndex(x => x.LastSeen);
        b.Entity<Setting>().HasKey(x => x.Key);
        b.Entity<Admin>().HasIndex(x => x.UserName).IsUnique();
        b.Entity<ApiToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<AuditLog>().HasIndex(x => x.Time);
    }
}
