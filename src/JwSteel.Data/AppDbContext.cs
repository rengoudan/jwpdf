using JwSteel.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace JwSteel.Data;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerSettings> CustomerSettings => Set<CustomerSettings>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<FloorRecord> Floors => Set<FloorRecord>();
    public DbSet<BeamRecord> Beams => Set<BeamRecord>();
    public DbSet<HoleRecord> Holes => Set<HoleRecord>();
    public DbSet<LoserRecord> Losers => Set<LoserRecord>();
    public DbSet<AdjustmentRecord> Adjustments => Set<AdjustmentRecord>();
    public DbSet<PillarRecord> Pillars => Set<PillarRecord>();
    public DbSet<LinkPartRecord> LinkParts => Set<LinkPartRecord>();
    public DbSet<BraceRecord> Braces => Set<BraceRecord>();
    public DbSet<DownPillarRecord> DownPillars => Set<DownPillarRecord>();
    public DbSet<AddedHoleRecord> AddedHoles => Set<AddedHoleRecord>();
    public DbSet<CutRecord> Cuts => Set<CutRecord>();
    public DbSet<MaterialType> MaterialTypes => Set<MaterialType>();
    public DbSet<Material> Materials => Set<Material>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<BudgetItem> BudgetItems => Set<BudgetItem>();
    public DbSet<OperateLog> OperateLogs => Set<OperateLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Customer>(e =>
        {
            e.HasOne(c => c.Settings).WithOne().HasForeignKey<CustomerSettings>(s => s.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Projects).WithOne(p => p.Customer).HasForeignKey(p => p.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Project>().HasMany(p => p.Floors).WithOne().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<FloorRecord>(e =>
        {
            e.ToTable("Floors");
            e.HasMany(f => f.Beams).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.Pillars).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.LinkParts).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.Braces).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.DownPillars).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.AddedHoles).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(f => f.Cuts).WithOne().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<BeamRecord>(e =>
        {
            e.ToTable("Beams");
            e.HasIndex(x => x.Code);
            e.HasMany(x => x.Holes).WithOne().HasForeignKey(h => h.BeamId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Losers).WithOne().HasForeignKey(h => h.BeamId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Adjustments).WithOne().HasForeignKey(h => h.BeamId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<HoleRecord>().ToTable("Holes");
        b.Entity<LoserRecord>().ToTable("Losers");
        b.Entity<AdjustmentRecord>().ToTable("Adjustments");
        b.Entity<PillarRecord>().ToTable("Pillars");
        b.Entity<LinkPartRecord>().ToTable("LinkParts");
        b.Entity<BraceRecord>().ToTable("Braces");
        b.Entity<DownPillarRecord>().ToTable("DownPillars");
        b.Entity<AddedHoleRecord>().ToTable("AddedHoles");
        b.Entity<CutRecord>().ToTable("Cuts");
        b.Entity<MaterialType>().HasMany(t => t.Materials).WithOne(m => m.Type).HasForeignKey(m => m.TypeId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Material>().Property(m => m.UnitPrice).HasConversion<double>();
        b.Entity<Budget>(e =>
        {
            e.Property(x => x.Amount).HasConversion<double>();
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.BudgetId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<BudgetItem>(e =>
        {
            e.Property(x => x.Amount).HasConversion<double>();
            e.Property(x => x.Number).HasConversion<double>();
            e.Property(x => x.UnitPrice).HasConversion<double>();
        });
        b.Entity<OperateLog>().HasIndex(l => l.Time);
    }
}
