using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;

namespace JwSteel.UpdateServer;

public sealed class UpdateOptions
{
    /// <summary>Velopack 的包 ID。上传的包必须是这个 ID。</summary>
    public string PackageId { get; set; } = "JwSteelApp";
    /// <summary>数据库、更新包、登录密钥的存放目录（相对路径以程序目录为准）</summary>
    public string DataDirectory { get; set; } = "data";
    public string AdminUser { get; set; } = "admin";
    /// <summary>第一次启动时的管理员密码。留空则随机生成并写到启动日志。</summary>
    public string AdminPassword { get; set; } = "";
    public int MaxUploadMegabytes { get; set; } = 1024;
}

/// <summary>数据目录下的各个位置</summary>
public sealed class StoragePaths
{
    public string Root { get; }
    public string Database => Path.Combine(Root, "update.db");
    public string Packages => Path.Combine(Root, "packages");
    public string Temp => Path.Combine(Root, "tmp");
    public string Keys => Path.Combine(Root, "keys");

    public StoragePaths(string root)
    {
        Root = root;
        Directory.CreateDirectory(Packages);
        Directory.CreateDirectory(Temp);
        Directory.CreateDirectory(Keys);
    }

    public string ReleaseDirectory(string version) => Path.Combine(Packages, version);
    public string AssetFile(string version, string fileName) => Path.Combine(Packages, version, fileName);
}

public static class Channels
{
    public const string Stable = "stable";
    public const string Beta = "beta";
    public static readonly string[] All = { Stable, Beta };

    public static string? Normalize(string? channel) => channel?.Trim().ToLowerInvariant() switch
    {
        Stable => Stable,
        Beta => Beta,
        _ => null,
    };

    /// <summary>这个通道能看到的版本状态</summary>
    public static ReleaseStatus[] Visible(string channel) =>
        channel == Beta ? new[] { ReleaseStatus.Beta, ReleaseStatus.Stable } : new[] { ReleaseStatus.Stable };
}

/// <summary>版本号（1.2.3 或 1.2.3-beta.1）的检查和比较</summary>
public static partial class SemVer
{
    [GeneratedRegex(@"^\d{1,9}\.\d{1,9}\.\d{1,9}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? v) => v != null && Pattern().IsMatch(v);

    public static int Compare(string a, string b)
    {
        var (na, pa) = Split(a);
        var (nb, pb) = Split(b);
        for (int i = 0; i < 3; i++)
        {
            int c = na[i].CompareTo(nb[i]);
            if (c != 0) return c;
        }
        // 正式版比同号的预发布版新
        if (pa.Length == 0 || pb.Length == 0) return (pa.Length == 0 ? 1 : 0) - (pb.Length == 0 ? 1 : 0);
        var ia = pa.Split('.');
        var ib = pb.Split('.');
        for (int i = 0; i < Math.Min(ia.Length, ib.Length); i++)
        {
            bool da = long.TryParse(ia[i], out long x), db = long.TryParse(ib[i], out long y);
            int c = da && db ? x.CompareTo(y) : da ? -1 : db ? 1 : string.CompareOrdinal(ia[i], ib[i]);
            if (c != 0) return c;
        }
        return ia.Length.CompareTo(ib.Length);
    }

    private static (long[] Numbers, string Pre) Split(string v)
    {
        int plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        int dash = v.IndexOf('-');
        string core = dash >= 0 ? v[..dash] : v;
        string pre = dash >= 0 ? v[(dash + 1)..] : "";
        var numbers = new long[3];
        var parts = core.Split('.');
        for (int i = 0; i < 3 && i < parts.Length; i++) long.TryParse(parts[i], out numbers[i]);
        return (numbers, pre);
    }

    public static readonly IComparer<string> Comparer = Comparer<string>.Create(Compare);
}

public static class Fmt
{
    public static string Time(DateTime? utc) =>
        utc is null ? "—" : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public static string Size(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    public static string Status(ReleaseStatus s) => s switch
    {
        ReleaseStatus.Draft => "草稿",
        ReleaseStatus.Beta => "beta",
        ReleaseStatus.Stable => "stable",
        _ => "已下架",
    };

    public static string AssetType(AssetType t) => t switch
    {
        UpdateServer.AssetType.Full => "完整包",
        UpdateServer.AssetType.Delta => "增量包",
        _ => "安装包",
    };
}

public static class Audit
{
    public static void Add(Db db, string actor, string action, string detail = "") =>
        db.AuditLogs.Add(new AuditLog { Time = DateTime.UtcNow, Actor = actor, Action = action, Detail = detail.Length > 1000 ? detail[..1000] : detail });
}

/// <summary>策略（最低支持版本、公告、停用时的提示）。存在 Settings 表里。</summary>
public static class Policy
{
    public const string DisabledMessageKey = "disabledMessage";
    public static string MinKey(string channel) => "min:" + channel;
    public static string NoticeKey(string channel) => "notice:" + channel;

    public static async Task<Dictionary<string, string>> LoadAsync(Db db) =>
        await db.Settings.AsNoTracking().ToDictionaryAsync(x => x.Key, x => x.Value);

    public static async Task SetAsync(Db db, string key, string? value)
    {
        var row = await db.Settings.FindAsync(key);
        if (row == null) db.Settings.Add(new Setting { Key = key, Value = value ?? "" });
        else row.Value = value ?? "";
    }
}

public static class Tokens
{
    public static string Create() => "jwu_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    /// <summary>请求头 Authorization: Bearer ... 的令牌有效则返回它的名字</summary>
    public static async Task<string?> AuthenticateAsync(Db db, HttpRequest request)
    {
        string header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        string hash = Hash(header[7..].Trim());
        var token = await db.ApiTokens.FirstOrDefaultAsync(x => x.TokenHash == hash && !x.Revoked);
        if (token == null) return null;
        token.LastUsedAt = DateTime.UtcNow;
        return "令牌:" + token.Name;
    }
}

/// <summary>客户端看到的更新清单（Velopack 的 releases.{通道}.json）和最新版本</summary>
public static class Feed
{
    public static async Task<List<Release>> VisibleAsync(Db db, string channel)
    {
        var states = Channels.Visible(channel);
        var list = await db.Releases.AsNoTracking().Include(x => x.Assets).Where(x => states.Contains(x.Status)).ToListAsync();
        return list.OrderByDescending(x => x.Version, SemVer.Comparer).ToList();
    }

    public static object Build(IEnumerable<Release> releases, string packageId) => new
    {
        Assets = releases
            .SelectMany(r => r.Assets.Where(a => a.Type != AssetType.Setup).Select(a => new
            {
                PackageId = packageId,
                r.Version,
                Type = a.Type == AssetType.Delta ? "Delta" : "Full",
                a.FileName,
                SHA1 = a.Sha1,
                SHA256 = a.Sha256,
                a.Size,
                NotesMarkdown = r.Notes,
                NotesHtml = "",
            }))
            .ToList(),
    };
}

public sealed class ImportResult
{
    public string? Error { get; set; }
    public List<Release> Releases { get; } = new();
    public List<string> Notes { get; } = new();
}

/// <summary>上传的更新包的检查和保存</summary>
public sealed partial class PackageStore(Db db, StoragePaths paths, UpdateOptions options)
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,180}$")]
    private static partial Regex SafeName();

    private sealed record Incoming(string FileName, string TempPath, AssetType Type, long Size, string Sha1, string Sha256, string? Version);

    /// <summary>
    /// 一次上传的文件（完整包、增量包、Setup.exe）按版本号归到各自的版本。新版本以草稿状态建立。
    /// 版本号从 nupkg 里读；Setup.exe 归到这次上传里最高的版本（只传 Setup.exe 时用 versionHint）。
    /// </summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<IFormFile> files, string? versionHint, string actor, CancellationToken ct)
    {
        var result = new ImportResult();
        var incoming = new List<Incoming>();
        try
        {
            foreach (var file in files)
            {
                string name = Path.GetFileName(file.FileName ?? "");
                bool nupkg = name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);
                bool setup = name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase);
                if (!nupkg && !setup)
                {
                    result.Notes.Add($"已忽略 {name}（只接收 .nupkg 和 Setup.exe）");
                    continue;
                }
                if (!SafeName().IsMatch(name)) return Fail(result, $"文件名不合规: {name}");
                if (file.Length == 0) return Fail(result, $"文件是空的: {name}");
                if (incoming.Any(x => x.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))) return Fail(result, $"文件重复: {name}");

                string temp = Path.Combine(paths.Temp, Guid.NewGuid().ToString("N"));
                var (sha1, sha256) = await SaveAsync(file, temp, ct);
                string? version = null;
                var type = AssetType.Setup;
                if (nupkg)
                {
                    var (id, v, error) = ReadNuspec(temp);
                    incoming.Add(new Incoming(name, temp, type, file.Length, sha1, sha256, null));
                    if (error != null) return Fail(result, $"{name}: {error}");
                    if (!string.Equals(id, options.PackageId, StringComparison.OrdinalIgnoreCase))
                        return Fail(result, $"{name}: 包 ID 是 {id}，应为 {options.PackageId}");
                    if (!SemVer.IsValid(v)) return Fail(result, $"{name}: 版本号 {v} 不合规（应为 1.2.3 或 1.2.3-beta.1）");
                    version = v;
                    type = name.EndsWith("-delta.nupkg", StringComparison.OrdinalIgnoreCase) ? AssetType.Delta : AssetType.Full;
                    incoming[^1] = new Incoming(name, temp, type, file.Length, sha1, sha256, version);
                }
                else incoming.Add(new Incoming(name, temp, type, file.Length, sha1, sha256, null));
            }
            if (incoming.Count == 0) return Fail(result, "没有可用的文件。请上传 .nupkg 和 Setup.exe。");

            string? top = incoming.Where(x => x.Version != null).Select(x => x.Version!).OrderByDescending(x => x, SemVer.Comparer).FirstOrDefault();
            string? setupVersion = top ?? (SemVer.IsValid(versionHint?.Trim()) ? versionHint!.Trim() : null);
            if (setupVersion == null && incoming.Any(x => x.Type == AssetType.Setup))
                return Fail(result, "只上传 Setup.exe 时，需要填写它所属的版本号。");

            // 先全部检查，通过后再动文件和数据库
            var groups = incoming.GroupBy(x => x.Version ?? setupVersion!).ToList();
            var plan = new List<(Release Release, Incoming File, Asset? Existing)>();
            foreach (var group in groups)
            {
                var release = await db.Releases.Include(x => x.Assets).FirstOrDefaultAsync(x => x.Version == group.Key, ct);
                if (release == null)
                {
                    release = new Release { Version = group.Key, Status = ReleaseStatus.Draft, CreatedAt = DateTime.UtcNow };
                    db.Releases.Add(release);
                }
                result.Releases.Add(release);
                foreach (var item in group)
                {
                    var existing = release.Assets.FirstOrDefault(a => a.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase));
                    if (existing != null && existing.Sha256 == item.Sha256)
                    {
                        result.Notes.Add($"{item.FileName} 与已有的文件相同，已跳过");
                        continue;
                    }
                    if (existing != null && release.Status != ReleaseStatus.Draft)
                        return Fail(result, $"{item.FileName}: 版本 {release.Version} 已发布，不能替换文件。请用新的版本号。");
                    plan.Add((release, item, existing));
                }
            }

            foreach (var (release, item, existing) in plan)
            {
                Directory.CreateDirectory(paths.ReleaseDirectory(release.Version));
                File.Move(item.TempPath, paths.AssetFile(release.Version, item.FileName), overwrite: true);
                var asset = existing ?? new Asset { FileName = item.FileName };
                asset.Type = item.Type;
                asset.Size = item.Size;
                asset.Sha1 = item.Sha1;
                asset.Sha256 = item.Sha256;
                if (existing == null) release.Assets.Add(asset);
                result.Notes.Add($"已保存 {item.FileName}（{release.Version}，{Fmt.AssetType(item.Type)}，{Fmt.Size(item.Size)}）");
            }
            if (plan.Count > 0)
                Audit.Add(db, actor, "上传", string.Join("、", plan.Select(p => p.File.FileName)));
            await db.SaveChangesAsync(ct);
            return result;
        }
        finally
        {
            foreach (var item in incoming)
            {
                try { File.Delete(item.TempPath); } catch { /* 临时文件，删不掉也不影响 */ }
            }
        }
    }

    public async Task DeleteAsync(Release release)
    {
        db.Releases.Remove(release);
        await db.SaveChangesAsync();
        try { Directory.Delete(paths.ReleaseDirectory(release.Version), recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static ImportResult Fail(ImportResult result, string error)
    {
        result.Error = error;
        result.Releases.Clear();
        return result;
    }

    private static async Task<(string Sha1, string Sha256)> SaveAsync(IFormFile file, string target, CancellationToken ct)
    {
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = file.OpenReadStream();
        await using var output = File.Create(target);
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            sha1.AppendData(buffer, 0, read);
            sha256.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return (Convert.ToHexString(sha1.GetHashAndReset()), Convert.ToHexString(sha256.GetHashAndReset()));
    }

    /// <summary>从 nupkg（zip）里的 .nuspec 读出包 ID 和版本号</summary>
    private static (string? Id, string? Version, string? Error) ReadNuspec(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return (null, null, "包里没有 .nuspec，不是 Velopack 的更新包");
            using var stream = entry.Open();
            var metadata = XDocument.Load(stream).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            string? Value(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            return (Value("id"), Value("version"), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
        {
            return (null, null, "文件损坏，无法读取");
        }
    }
}
