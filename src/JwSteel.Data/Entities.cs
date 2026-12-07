using JwSteel.Core;
using JwSteel.Core.Analysis;
using JwSteel.Core.Settings;
using JwSteel.Core.Storage;

namespace JwSteel.Data;

/// <summary>顧客</summary>
public class Customer
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string CompanyName { get; set; } = "";
    public string CompanyAddress { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Telephone { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public CustomerSettings? Settings { get; set; }
    public List<Project> Projects { get; set; } = new();
}

/// <summary>顧客ごとの図面の描き方（色・描き方・金物）</summary>
public class CustomerSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string CustomerId { get; set; } = "";

    /// <summary>取り込みのたびに図面から色を推定して試行する（保存値は出発点として使う）</summary>
    public bool AutoParse { get; set; } = true;

    public int BeamColor { get; set; } = 3;
    public int PillarColor { get; set; } = 8;
    public DrawingMethod PillarDrawing { get; set; } = DrawingMethod.Shape;
    public int CuttingColor { get; set; } = 2;
    public DrawingMethod CuttingDrawing { get; set; } = DrawingMethod.Shape;
    public int DownPillarColor { get; set; } = 4;
    public int BraceColor { get; set; } = 6;
    public BraceParsing BraceParsing { get; set; } = BraceParsing.OnBeam;
    public BraceKind BraceKind { get; set; } = BraceKind.BR8;
    public int TextColor { get; set; } = -1;
    public int AddedHoleColor { get; set; } = -1;

    /// <summary>切断記号と梁の近接距離（mm）</summary>
    public double NearCutMax { get; set; } = 1;
    /// <summary>勝方 100 のときの隙間（mm）</summary>
    public double GGap { get; set; } = 5;
    /// <summary>勝方 200 のときの隙間（mm）</summary>
    public double GGap200 { get; set; } = 5;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public ParseSetup ToSetup() => new(BeamColor, PillarColor, PillarDrawing, CuttingColor, CuttingDrawing, DownPillarColor, BraceColor, BraceParsing, AddedHoleColor);

    public void Apply(ParseSetup s)
    {
        BeamColor = s.Beam;
        PillarColor = s.Pillar;
        PillarDrawing = s.PillarMethod;
        CuttingColor = s.Cutting;
        CuttingDrawing = s.CuttingMethod;
        DownPillarColor = s.DownPillar;
        BraceColor = s.Brace;
        BraceParsing = s.BraceMethod;
        AddedHoleColor = s.AddedHole;
    }

    /// <summary>解析の設定に反映する。</summary>
    public void ApplyTo(AnalysisOptions o)
    {
        ToSetup().ApplyTo(o);
        o.BraceKind = BraceKind;
        o.TextColor = TextColor;
        o.NearCutMax = NearCutMax;
        o.GGap = GGap;
        o.GGap200 = GGap200;
    }

    public CustomerSettings Clone() => (CustomerSettings)MemberwiseClone();
}

/// <summary>工事</summary>
public class Project
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ProjectName { get; set; } = "";
    public string SiteAddress { get; set; } = "";
    /// <summary>階数（取り込める図面の枚数の上限 = 階数 + 1）</summary>
    public int FloorQuantity { get; set; } = 1;
    public ProjectStatus Status { get; set; }
    /// <summary>作業フォルダ（空なら 出力フォルダ\工事名）</summary>
    public string WorkFolder { get; set; } = "";
    public string? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<FloorRecord> Floors { get; set; } = new();
}

/// <summary>材料の分類</summary>
public class MaterialType
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public MaterialKind Kind { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<Material> Materials { get; set; } = new();
}

/// <summary>材料（梁の型番・柱・金物）</summary>
public class Material
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string TypeId { get; set; } = "";
    public MaterialType? Type { get; set; }
    public string Name { get; set; } = "";
    /// <summary>図面上の呼び名（柱符号・B・BG・H-200x100 など）。予算の自動集計はこの名前で引く。</summary>
    public string GeneralTitle { get; set; } = "";
    public string Parameter { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public string UnitName { get; set; } = "";
    public double NumParameter { get; set; }
    public MaterialKind Kind { get; set; }
    /// <summary>梁の幅（梁の材料だけ）</summary>
    public BeamWidthClass? BeamWidth { get; set; }
    public string Remark { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>予算（見積）</summary>
public class Budget
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<BudgetItem> Items { get; set; } = new();
}

public class BudgetItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string BudgetId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ModelParameter { get; set; } = "";
    public string UnitName { get; set; } = "";
    public decimal Number { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    public BudgetOrigin Origin { get; set; }
    public MaterialKind Kind { get; set; }
    public string? MaterialId { get; set; }
    /// <summary>材料の分類名（見積書の柱の行に出す）</summary>
    public string MaterialTypeName { get; set; } = "";
    public int SortOrder { get; set; }
}

/// <summary>操作の記録</summary>
public class OperateLog
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public DateTime Time { get; set; } = DateTime.Now;
    public string Category { get; set; } = "";
    public string Message { get; set; } = "";
    public string RelatedId { get; set; } = "";
}
