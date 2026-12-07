using JwSteel.Core;
using JwSteel.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace JwSteel.Data;

/// <summary>工事の一覧行（集計つき）</summary>
public sealed record ProjectSummary(Project Project, string CustomerName, int ParsedFloors, int Beams, int SinglePillars, int KPillars, int BCount, int BGCount, int NeedCheckFloors, int ExportedFloors);

/// <summary>階の点検結果（要確認の判定）</summary>
public sealed record FloorCheck(string FloorId, int Pillars, int Beams, int BeamsWithoutHoles, int BeamsDroppedGExtra)
{
    public bool NeedsCheck => Pillars == 0 || Beams == 0 || BeamsWithoutHoles > 0 || BeamsDroppedGExtra > 0;

    public string Reason
    {
        get
        {
            var parts = new List<string>();
            if (Beams == 0) parts.Add("梁なし");
            if (Pillars == 0) parts.Add("柱なし");
            if (BeamsWithoutHoles > 0) parts.Add($"穴なし梁 {BeamsWithoutHoles}本");
            if (BeamsDroppedGExtra > 0) parts.Add($"G端追加穴削除 {BeamsDroppedGExtra}本");
            return string.Join("・", parts);
        }
    }
}

public sealed class FloorLimitException : InvalidOperationException
{
    public FloorLimitException(string message) : base(message) { }
}

/// <summary>
/// データの読み書き。操作ごとに短命の DbContext を開く（画面側で追跡状態を持ち回らない）。
/// </summary>
public sealed class JwStore
{
    private readonly Database _database;
    public Database Database => _database;

    public JwStore(Database database) => _database = database;

    private AppDbContext Open() => _database.Open();

    // ------------------------------------------------------------------ 顧客

    public async Task<List<Customer>> GetCustomersAsync()
    {
        await using var db = Open();
        return await db.Customers.AsNoTracking().Include(c => c.Settings).Include(c => c.Projects).OrderBy(c => c.CompanyName).ToListAsync();
    }

    public async Task<Customer?> GetCustomerAsync(string id)
    {
        await using var db = Open();
        return await db.Customers.AsNoTracking().Include(c => c.Settings).FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task SaveCustomerAsync(Customer customer)
    {
        await using var db = Open();
        var row = await db.Customers.FindAsync(customer.Id);
        if (row == null)
        {
            db.Customers.Add(new Customer
            {
                Id = customer.Id, CompanyName = customer.CompanyName, CompanyAddress = customer.CompanyAddress,
                Contact = customer.Contact, Telephone = customer.Telephone,
            });
        }
        else
        {
            row.CompanyName = customer.CompanyName;
            row.CompanyAddress = customer.CompanyAddress;
            row.Contact = customer.Contact;
            row.Telephone = customer.Telephone;
        }
        await db.SaveChangesAsync();
    }

    /// <summary>工事がある顧客は削除できない（false を返す）。</summary>
    public async Task<bool> DeleteCustomerAsync(string customerId)
    {
        await using var db = Open();
        if (await db.Projects.AnyAsync(p => p.CustomerId == customerId)) return false;
        var c = await db.Customers.Include(x => x.Settings).FirstOrDefaultAsync(x => x.Id == customerId);
        if (c == null) return false;
        db.Customers.Remove(c);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<CustomerSettings?> GetSettingsAsync(string? customerId)
    {
        if (string.IsNullOrEmpty(customerId)) return null;
        await using var db = Open();
        return await db.CustomerSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CustomerId == customerId);
    }

    public async Task SaveSettingsAsync(CustomerSettings settings)
    {
        await using var db = Open();
        var row = await db.CustomerSettings.FirstOrDefaultAsync(s => s.CustomerId == settings.CustomerId);
        settings.UpdatedAt = DateTime.Now;
        if (row == null) db.CustomerSettings.Add(settings);
        else
        {
            settings.Id = row.Id;
            db.Entry(row).CurrentValues.SetValues(settings);
        }
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ 工事

    public async Task<List<ProjectSummary>> GetProjectsAsync()
    {
        await using var db = Open();
        var projects = await db.Projects.AsNoTracking().Include(p => p.Customer).OrderByDescending(p => p.CreatedAt).ToListAsync();
        var floors = await db.Floors.AsNoTracking().ToListAsync();
        var checks = (await GetFloorChecksAsync(db)).ToDictionary(c => c.FloorId);
        var result = new List<ProjectSummary>();
        foreach (var p in projects)
        {
            var fs = floors.Where(f => f.ProjectId == p.Id).ToList();
            result.Add(new ProjectSummary(p, p.Customer?.CompanyName ?? "", fs.Count, fs.Sum(f => f.BeamCount),
                fs.Sum(f => f.SinglePillarCount), fs.Sum(f => f.KPillarCount), fs.Sum(f => f.BCount), fs.Sum(f => f.BGCount),
                fs.Count(f => checks.TryGetValue(f.Id, out var c) && c.NeedsCheck), fs.Count(f => f.ExportCount > 0)));
        }
        return result;
    }

    public async Task<Project?> GetProjectAsync(string id)
    {
        await using var db = Open();
        return await db.Projects.AsNoTracking().Include(p => p.Customer).FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task SaveProjectAsync(Project project)
    {
        await using var db = Open();
        var row = await db.Projects.FindAsync(project.Id);
        if (row == null)
        {
            db.Projects.Add(new Project
            {
                Id = project.Id, ProjectName = project.ProjectName, SiteAddress = project.SiteAddress, FloorQuantity = project.FloorQuantity,
                CustomerId = string.IsNullOrEmpty(project.CustomerId) ? null : project.CustomerId, WorkFolder = project.WorkFolder,
            });
        }
        else
        {
            row.ProjectName = project.ProjectName;
            row.SiteAddress = project.SiteAddress;
            row.CustomerId = string.IsNullOrEmpty(project.CustomerId) ? null : project.CustomerId;
            row.WorkFolder = project.WorkFolder;
        }
        await db.SaveChangesAsync();
    }

    public async Task SetWorkFolderAsync(string projectId, string folder)
    {
        await using var db = Open();
        var row = await db.Projects.FindAsync(projectId);
        if (row == null) return;
        row.WorkFolder = folder ?? "";
        await db.SaveChangesAsync();
    }

    public async Task DeleteProjectAsync(string projectId)
    {
        await using var db = Open();
        foreach (var id in await db.Floors.Where(f => f.ProjectId == projectId).Select(f => f.Id).ToListAsync())
            await DeleteFloorCoreAsync(db, id);
        var budgets = await db.Budgets.Include(b => b.Items).Where(b => b.ProjectId == projectId).ToListAsync();
        db.Budgets.RemoveRange(budgets);
        var p = await db.Projects.FindAsync(projectId);
        if (p != null) db.Projects.Remove(p);
        await db.SaveChangesAsync();
    }

    /// <summary>階数 + 1 枚まで取り込める（基礎伏図などの分）。</summary>
    public const int ExtraImportableDrawings = 1;

    public static string? ImportBlockedReason(int parsed, int planned)
    {
        if (planned <= 0)
            return "この工事の階数が 0 のため、図面を取り込めません。\n「階数を変更」で階数を設定してください。";
        int max = planned + ExtraImportableDrawings;
        if (parsed >= max)
            return $"この工事は取り込み上限（階数 {planned} 階 + {ExtraImportableDrawings} = {max} 枚）に達しています（取り込み済み {parsed} 枚）。\n" +
                   "取り込み直す場合は不要な階を削除してください。階数そのものが違う場合は「階数を変更」で修正できます。";
        return null;
    }

    public async Task<string?> CheckImportAsync(string projectId)
    {
        await using var db = Open();
        var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == projectId);
        if (p == null) return "工事が見つかりません。";
        if (p.Status == ProjectStatus.Budgeted) return $"{p.ProjectName} には予算が生成されているため取り込めません";
        int parsed = await db.Floors.CountAsync(f => f.ProjectId == projectId);
        return ImportBlockedReason(parsed, p.FloorQuantity);
    }

    public async Task ChangeFloorQuantityAsync(string projectId, int floorQuantity)
    {
        await using var db = Open();
        int parsed = await db.Floors.CountAsync(f => f.ProjectId == projectId);
        int min = Math.Max(1, parsed);
        if (floorQuantity < min) throw new FloorLimitException($"階数は {min} 以上にしてください（取り込み済み {parsed} 階）。");
        var p = await db.Projects.FindAsync(projectId) ?? throw new InvalidOperationException("工事が見つかりません。");
        p.FloorQuantity = floorQuantity;
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ 階

    public async Task<List<FloorRecord>> GetFloorsAsync(string projectId)
    {
        await using var db = Open();
        return await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId).OrderBy(f => f.SortOrder).ThenBy(f => f.CreatedAt).ToListAsync();
    }

    /// <summary>階のデータをすべて読み込む（梁・穴・柱・金物・連結など）。</summary>
    public async Task<FloorRecord?> LoadFloorAsync(string floorId)
    {
        await using var db = Open();
        var f = await db.Floors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == floorId);
        if (f == null) return null;
        f.Beams = await db.Beams.AsNoTracking().Where(b => b.FloorId == floorId).OrderBy(b => b.SortOrder).ToListAsync();
        var beamIds = f.Beams.Select(b => b.Id).ToList();
        var holes = await db.Holes.AsNoTracking().Where(h => beamIds.Contains(h.BeamId)).ToListAsync();
        var losers = await db.Losers.AsNoTracking().Where(h => beamIds.Contains(h.BeamId)).ToListAsync();
        var adjustments = await db.Adjustments.AsNoTracking().Where(h => beamIds.Contains(h.BeamId)).ToListAsync();
        var hl = holes.ToLookup(h => h.BeamId);
        var ll = losers.ToLookup(h => h.BeamId);
        var al = adjustments.ToLookup(h => h.BeamId);
        foreach (var b in f.Beams)
        {
            b.Holes = hl[b.Id].ToList();
            b.Losers = ll[b.Id].ToList();
            b.Adjustments = al[b.Id].ToList();
        }
        f.Pillars = await db.Pillars.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        f.LinkParts = await db.LinkParts.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        f.Braces = await db.Braces.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        f.DownPillars = await db.DownPillars.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        f.AddedHoles = await db.AddedHoles.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        f.Cuts = await db.Cuts.AsNoTracking().Where(x => x.FloorId == floorId).ToListAsync();
        return f;
    }

    /// <summary>解析結果を新しい階として保存する。</summary>
    public async Task AddFloorAsync(FloorRecord floor)
    {
        var blocked = await CheckImportAsync(floor.ProjectId);
        if (blocked != null) throw new FloorLimitException(blocked);
        await using var db = Open();
        floor.SortOrder = await db.Floors.CountAsync(f => f.ProjectId == floor.ProjectId);
        int i = 0;
        foreach (var b in floor.Beams)
        {
            b.FloorId = floor.Id;
            b.SortOrder = i++;
            if (string.IsNullOrEmpty(b.MaterialName)) b.MaterialName = Core.Settings.AnalysisOptions.GenericBeamName(b.WidthClass);
        }
        foreach (var x in floor.Pillars) x.FloorId = floor.Id;
        foreach (var x in floor.LinkParts) x.FloorId = floor.Id;
        foreach (var x in floor.Braces) x.FloorId = floor.Id;
        foreach (var x in floor.DownPillars) x.FloorId = floor.Id;
        foreach (var x in floor.AddedHoles) x.FloorId = floor.Id;
        foreach (var x in floor.Cuts) x.FloorId = floor.Id;
        var widths = floor.Beams.Select(b => b.WidthClass).Distinct().OrderBy(w => w).ToList();
        if (widths.Count == 0) widths.Add(BeamWidthClass.W100);
        floor.DefaultMaterialName = string.Join("/", widths.Select(Core.Settings.AnalysisOptions.GenericBeamName));
        db.Floors.Add(floor);
        var p = await db.Projects.FindAsync(floor.ProjectId);
        if (p != null && p.Status == ProjectStatus.Created) p.Status = ProjectStatus.Parsed;
        await db.SaveChangesAsync();
    }

    public async Task DeleteFloorAsync(string floorId)
    {
        await using var db = Open();
        await DeleteFloorCoreAsync(db, floorId);
        await db.SaveChangesAsync();
    }

    private static async Task DeleteFloorCoreAsync(AppDbContext db, string floorId)
    {
        var beamIds = await db.Beams.Where(b => b.FloorId == floorId).Select(b => b.Id).ToListAsync();
        await db.Holes.Where(h => beamIds.Contains(h.BeamId)).ExecuteDeleteAsync();
        await db.Losers.Where(h => beamIds.Contains(h.BeamId)).ExecuteDeleteAsync();
        await db.Adjustments.Where(h => beamIds.Contains(h.BeamId)).ExecuteDeleteAsync();
        await db.Beams.Where(b => b.FloorId == floorId).ExecuteDeleteAsync();
        await db.Pillars.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.LinkParts.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.Braces.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.DownPillars.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.AddedHoles.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.Cuts.Where(x => x.FloorId == floorId).ExecuteDeleteAsync();
        await db.Floors.Where(f => f.Id == floorId).ExecuteDeleteAsync();
    }

    public async Task RenameFloorAsync(string floorId, string name)
    {
        await using var db = Open();
        var f = await db.Floors.FindAsync(floorId);
        if (f == null) return;
        f.FloorName = name;
        f.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
    }

    public async Task<int> IncrementExportCountAsync(string floorId)
    {
        await using var db = Open();
        var f = await db.Floors.FindAsync(floorId);
        if (f == null) return -1;
        f.ExportCount += 1;
        await db.SaveChangesAsync();
        return f.ExportCount;
    }

    public async Task<List<FloorCheck>> GetFloorChecksAsync()
    {
        await using var db = Open();
        return await GetFloorChecksAsync(db);
    }

    private static async Task<List<FloorCheck>> GetFloorChecksAsync(AppDbContext db)
    {
        var rows = await db.Floors.AsNoTracking().Select(f => new
        {
            f.Id,
            Pillars = db.Pillars.Count(p => p.FloorId == f.Id),
            Beams = db.Beams.Count(b => b.FloorId == f.Id),
            NoHole = db.Beams.Count(b => b.FloorId == f.Id && !db.Holes.Any(h => h.BeamId == b.Id)),
            GDrop = db.Beams.Count(b => b.FloorId == f.Id && b.HasDroppedGExtra),
        }).ToListAsync();
        return rows.Select(r => new FloorCheck(r.Id, r.Pillars, r.Beams, r.NoHole, r.GDrop)).ToList();
    }

    // ------------------------------------------------------------------ 梁

    /// <summary>梁 1 本を保存し直す（穴・調整は入れ替え）。階・並び順は元のまま。</summary>
    public async Task SaveBeamAsync(BeamRecord beam)
    {
        await using var db = Open();
        var row = await db.Beams.FirstOrDefaultAsync(b => b.Id == beam.Id);
        if (row == null) return;
        beam.FloorId = row.FloorId;
        beam.SortOrder = row.SortOrder;
        await db.Holes.Where(h => h.BeamId == beam.Id).ExecuteDeleteAsync();
        await db.Losers.Where(h => h.BeamId == beam.Id).ExecuteDeleteAsync();
        await db.Adjustments.Where(h => h.BeamId == beam.Id).ExecuteDeleteAsync();
        db.Entry(row).CurrentValues.SetValues(beam);
        foreach (var h in beam.Holes) { h.BeamId = beam.Id; db.Holes.Add(h); }
        foreach (var h in beam.Losers) { h.BeamId = beam.Id; db.Losers.Add(h); }
        foreach (var h in beam.Adjustments) { h.BeamId = beam.Id; db.Adjustments.Add(h); }
        var floor = await db.Floors.FindAsync(row.FloorId);
        if (floor != null) floor.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
    }

    public async Task SetBeamsZoneAsync(IEnumerable<string> beamIds, string zone)
    {
        var ids = beamIds.Distinct().ToList();
        if (ids.Count == 0) return;
        await using var db = Open();
        foreach (var b in await db.Beams.Where(b => ids.Contains(b.Id)).ToListAsync()) b.Zone = zone ?? "";
        await db.SaveChangesAsync();
    }

    public async Task SetBeamCodeAsync(string beamId, string code)
    {
        await using var db = Open();
        var b = await db.Beams.FindAsync(beamId);
        if (b == null) return;
        b.Code = code;
        await db.SaveChangesAsync();
    }

    public async Task SetBeamExportCsvAsync(string beamId, bool export)
    {
        await using var db = Open();
        var b = await db.Beams.FindAsync(beamId);
        if (b == null) return;
        b.ExportCsv = export;
        await db.SaveChangesAsync();
    }

    public async Task DeleteBeamAsync(string beamId)
    {
        await using var db = Open();
        var b = await db.Beams.FindAsync(beamId);
        if (b == null) return;
        string floorId = b.FloorId;
        db.Beams.Remove(b);
        await db.SaveChangesAsync();
        var f = await db.Floors.FindAsync(floorId);
        if (f != null)
        {
            f.BeamCount = await db.Beams.CountAsync(x => x.FloorId == floorId);
            f.HorizontalBeamCount = await db.Beams.CountAsync(x => x.FloorId == floorId && x.Direction == BeamDirection.Horizontal);
            f.VerticalBeamCount = await db.Beams.CountAsync(x => x.FloorId == floorId && x.Direction == BeamDirection.Vertical);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>工事の全梁（階の名前つき）。梁統計・予算・番号付け直し用。</summary>
    public async Task<List<(BeamRecord Beam, string FloorName)>> GetProjectBeamsAsync(string projectId, bool withHoles = false)
    {
        await using var db = Open();
        var floors = await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId).OrderBy(f => f.SortOrder).ToListAsync();
        var floorIds = floors.Select(f => f.Id).ToList();
        var beams = await db.Beams.AsNoTracking().Where(b => floorIds.Contains(b.FloorId)).OrderBy(b => b.SortOrder).ToListAsync();
        if (withHoles)
        {
            var ids = beams.Select(b => b.Id).ToList();
            var holes = (await db.Holes.AsNoTracking().Where(h => ids.Contains(h.BeamId)).ToListAsync()).ToLookup(h => h.BeamId);
            var adj = (await db.Adjustments.AsNoTracking().Where(h => ids.Contains(h.BeamId)).ToListAsync()).ToLookup(h => h.BeamId);
            foreach (var b in beams)
            {
                b.Holes = holes[b.Id].ToList();
                b.Adjustments = adj[b.Id].ToList();
            }
        }
        var names = floors.ToDictionary(f => f.Id, f => f.FloorName);
        return beams.Select(b => (b, names.GetValueOrDefault(b.FloorId, ""))).ToList();
    }

    /// <summary>工事全体で梁番号を付け直す。戻り値は番号が変わった本数。</summary>
    public async Task<int> UnifyBeamCodesAsync(string projectId)
    {
        await using var db = Open();
        var floorIds = await db.Floors.Where(f => f.ProjectId == projectId).Select(f => f.Id).ToListAsync();
        var beams = await db.Beams.Where(b => floorIds.Contains(b.FloorId)).ToListAsync();
        int n = BeamCoding.Unify(beams).Count;
        await db.SaveChangesAsync();
        return n;
    }

    public async Task SetBeamMaterialsAsync(string projectId, IReadOnlyDictionary<BeamWidthClass, Material> models)
    {
        await using var db = Open();
        var floors = await db.Floors.Where(f => f.ProjectId == projectId).ToListAsync();
        var floorIds = floors.Select(f => f.Id).ToList();
        var beams = await db.Beams.Where(b => floorIds.Contains(b.FloorId)).ToListAsync();
        foreach (var b in beams)
        {
            if (!models.TryGetValue(b.WidthClass, out var m)) continue;
            b.MaterialId = m.Id;
            b.MaterialName = m.GeneralTitle;
        }
        foreach (var f in floors)
        {
            var used = beams.Where(b => b.FloorId == f.Id).Select(b => b.WidthClass).Distinct().OrderBy(w => w)
                .Where(models.ContainsKey).Select(w => models[w]).ToList();
            if (used.Count == 0) continue;
            f.DefaultMaterialId = used.Count == 1 ? used[0].Id : null;
            f.DefaultMaterialName = string.Join("/", used.Select(m => m.GeneralTitle));
        }
        await db.SaveChangesAsync();
    }

    /// <summary>工事の柱・金物・連結（予算と出力用）</summary>
    public async Task<(List<PillarRecord> Pillars, List<LinkPartRecord> LinkParts, List<BraceRecord> Braces)> GetProjectPartsAsync(string projectId)
    {
        await using var db = Open();
        var floorIds = await db.Floors.Where(f => f.ProjectId == projectId).Select(f => f.Id).ToListAsync();
        return (await db.Pillars.AsNoTracking().Where(x => floorIds.Contains(x.FloorId)).ToListAsync(),
                await db.LinkParts.AsNoTracking().Where(x => floorIds.Contains(x.FloorId)).ToListAsync(),
                await db.Braces.AsNoTracking().Where(x => floorIds.Contains(x.FloorId)).ToListAsync());
    }

    // ------------------------------------------------------------------ 材料

    public async Task<List<MaterialType>> GetMaterialTypesAsync()
    {
        await using var db = Open();
        return await db.MaterialTypes.AsNoTracking().Include(t => t.Materials).OrderBy(t => t.CreatedAt).ToListAsync();
    }

    public async Task<List<Material>> GetMaterialsAsync()
    {
        await using var db = Open();
        return await db.Materials.AsNoTracking().Include(m => m.Type).OrderBy(m => m.CreatedAt).ToListAsync();
    }

    public async Task SaveMaterialTypeAsync(MaterialType type)
    {
        await using var db = Open();
        var row = await db.MaterialTypes.FindAsync(type.Id);
        if (row == null) db.MaterialTypes.Add(new MaterialType { Id = type.Id, Name = type.Name, Kind = type.Kind });
        else
        {
            row.Name = type.Name;
            if (row.Kind != type.Kind)
            {
                row.Kind = type.Kind;
                foreach (var m in await db.Materials.Where(m => m.TypeId == type.Id).ToListAsync())
                {
                    m.Kind = type.Kind;
                    m.BeamWidth = type.Kind == MaterialKind.Beam ? m.BeamWidth ?? BeamWidthClass.W100 : null;
                }
            }
        }
        await db.SaveChangesAsync();
    }

    public async Task SaveMaterialAsync(Material material)
    {
        await using var db = Open();
        var row = await db.Materials.FindAsync(material.Id);
        material.Type = null;
        if (material.Kind != MaterialKind.Beam) material.BeamWidth = null;
        else material.BeamWidth ??= BeamWidthClass.W100;
        if (row == null) db.Materials.Add(material);
        else
        {
            material.CreatedAt = row.CreatedAt;
            db.Entry(row).CurrentValues.SetValues(material);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>予算で使われている材料は削除できない（false を返す）。</summary>
    public async Task<bool> DeleteMaterialAsync(string materialId)
    {
        await using var db = Open();
        if (await db.BudgetItems.AnyAsync(b => b.MaterialId == materialId)) return false;
        var m = await db.Materials.FindAsync(materialId);
        if (m == null) return false;
        db.Materials.Remove(m);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteMaterialTypeAsync(string typeId)
    {
        await using var db = Open();
        var ids = await db.Materials.Where(m => m.TypeId == typeId).Select(m => m.Id).ToListAsync();
        if (await db.BudgetItems.AnyAsync(b => b.MaterialId != null && ids.Contains(b.MaterialId))) return false;
        var t = await db.MaterialTypes.Include(x => x.Materials).FirstOrDefaultAsync(x => x.Id == typeId);
        if (t == null) return false;
        db.MaterialTypes.Remove(t);
        await db.SaveChangesAsync();
        return true;
    }

    // ------------------------------------------------------------------ 予算

    public async Task<List<Budget>> GetBudgetsAsync()
    {
        await using var db = Open();
        return await db.Budgets.AsNoTracking().Include(b => b.Items).OrderByDescending(b => b.CreatedAt).ToListAsync();
    }

    public async Task<bool> HasBudgetAsync(string projectId)
    {
        await using var db = Open();
        return await db.Budgets.AnyAsync(b => b.ProjectId == projectId);
    }

    public async Task AddBudgetAsync(Budget budget)
    {
        await using var db = Open();
        int i = 0;
        foreach (var it in budget.Items) { it.BudgetId = budget.Id; it.SortOrder = i++; }
        budget.Amount = budget.Items.Sum(x => x.Amount);
        db.Budgets.Add(budget);
        var p = await db.Projects.FindAsync(budget.ProjectId);
        if (p != null) p.Status = ProjectStatus.Budgeted;
        await db.SaveChangesAsync();
    }

    public async Task AddBudgetItemAsync(string budgetId, BudgetItem item)
    {
        await using var db = Open();
        var b = await db.Budgets.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == budgetId);
        if (b == null) return;
        item.BudgetId = budgetId;
        item.SortOrder = b.Items.Count;
        db.BudgetItems.Add(item);
        b.Amount = b.Items.Sum(x => x.Amount) + item.Amount;
        await db.SaveChangesAsync();
    }

    public async Task DeleteBudgetItemAsync(string itemId)
    {
        await using var db = Open();
        var it = await db.BudgetItems.FindAsync(itemId);
        if (it == null) return;
        var b = await db.Budgets.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == it.BudgetId);
        db.BudgetItems.Remove(it);
        if (b != null) b.Amount = b.Items.Where(x => x.Id != itemId).Sum(x => x.Amount);
        await db.SaveChangesAsync();
    }

    /// <summary>予算を削除する。工事の状態は「解析済み」に戻る。</summary>
    public async Task DeleteBudgetAsync(string budgetId)
    {
        await using var db = Open();
        var b = await db.Budgets.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == budgetId);
        if (b == null) return;
        db.Budgets.Remove(b);
        await db.SaveChangesAsync();
        if (!await db.Budgets.AnyAsync(x => x.ProjectId == b.ProjectId))
        {
            var p = await db.Projects.FindAsync(b.ProjectId);
            if (p != null)
            {
                p.Status = await db.Floors.AnyAsync(f => f.ProjectId == p.Id) ? ProjectStatus.Parsed : ProjectStatus.Created;
                await db.SaveChangesAsync();
            }
        }
    }

    // ------------------------------------------------------------------ 操作の記録

    public async Task LogAsync(string category, string message, string relatedId = "")
    {
        AppLog.Info($"[{category}] {message}");
        try
        {
            await using var db = Open();
            db.OperateLogs.Add(new OperateLog { Category = category, Message = message, RelatedId = relatedId });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("操作の記録を保存できませんでした: " + ex.Message);
        }
    }

    public async Task<List<OperateLog>> GetLogsAsync(int take = 500)
    {
        await using var db = Open();
        return await db.OperateLogs.AsNoTracking().OrderByDescending(l => l.Time).Take(take).ToListAsync();
    }
}
