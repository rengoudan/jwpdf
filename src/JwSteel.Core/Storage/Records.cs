namespace JwSteel.Core.Storage;

// 保存用のレコード。解析結果（FloorModel）はこの形に変換して保存し、画面表示や出力のときは
// レコードから FloorModel を復元する。解析直後もいったんこの形を経由するので、
// 「解析直後」と「保存後に開き直したとき」の結果は必ず同じになる。

public class FloorRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ProjectId { get; set; } = "";
    public string FloorName { get; set; } = "";
    public string SourceFile { get; set; } = "";
    public double Scale { get; set; } = 100;
    /// <summary>図面全体の左上</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int BCount { get; set; }
    public int BGCount { get; set; }
    public int BeamCount { get; set; }
    public int HorizontalBeamCount { get; set; }
    public int VerticalBeamCount { get; set; }
    public int SinglePillarCount { get; set; }
    public int KPillarCount { get; set; }
    public KPillarSpan KSpan { get; set; } = KPillarSpan.A910;
    public BraceKind BraceKind { get; set; }
    public bool MinimalStrategy { get; set; }
    /// <summary>このフロアの既定の梁材</summary>
    public string? DefaultMaterialId { get; set; }
    public string? DefaultMaterialName { get; set; }
    public int ExportCount { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public List<BeamRecord> Beams { get; set; } = new();
    public List<PillarRecord> Pillars { get; set; } = new();
    public List<LinkPartRecord> LinkParts { get; set; } = new();
    public List<BraceRecord> Braces { get; set; } = new();
    public List<DownPillarRecord> DownPillars { get; set; } = new();
    public List<CutRecord> Cuts { get; set; } = new();
    public List<AddedHoleRecord> AddedHoles { get; set; } = new();
}

public class BeamRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public int SortOrder { get; set; }
    /// <summary>左上の座標（図面単位）</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public BeamDirection Direction { get; set; }
    public double Angle { get; set; }
    public string Code { get; set; } = "";
    public string InitialCode { get; set; } = "";
    public string Signature { get; set; } = "";
    public string Zone { get; set; } = "";
    /// <summary>部材長さ（mm）</summary>
    public double Length { get; set; }
    /// <summary>芯々長さ（mm）</summary>
    public double CoreLength { get; set; }
    public EndKind StartKind { get; set; }
    public EndKind EndKind { get; set; }
    public bool HasStartSide { get; set; }
    public bool HasEndSide { get; set; }
    public double StartCenter { get; set; }
    public double EndCenter { get; set; }
    public bool HasCut { get; set; }
    public int CutCount { get; set; }
    public bool IsParent { get; set; }
    public bool IsCutChild { get; set; }
    public bool HasLoserG { get; set; }
    public GFlangeDistance GFlange { get; set; }
    public double SectionWidth { get; set; } = 100;
    public BeamWidthClass WidthClass { get; set; } = BeamWidthClass.W100;
    public double StartGOffset { get; set; } = 55;
    public double EndGOffset { get; set; } = 55;
    public bool HasDroppedGExtra { get; set; }
    public bool ExportCsv { get; set; } = true;
    public string? MaterialId { get; set; }
    public string? MaterialName { get; set; }

    public List<HoleRecord> Holes { get; set; } = new();
    public List<LoserRecord> Losers { get; set; } = new();
    public List<AdjustmentRecord> Adjustments { get; set; } = new();
}

public class HoleRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string BeamId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public HoleOrigin Origin { get; set; }
    public HoleOrigin ChangedBy { get; set; }
    public EndKind Kind { get; set; }
    public bool IsStart { get; set; }
    public bool IsEnd { get; set; }
    public bool Top { get; set; }
    public bool Center { get; set; }
    public bool Bottom { get; set; }
    public int Count { get; set; }
    public bool HasPrevBraceHole { get; set; }
    public bool HasNextBraceHole { get; set; }
    public bool IsMachining { get; set; } = true;
}

/// <summary>この梁に当たっている負けの梁</summary>
public class LoserRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string BeamId { get; set; } = "";
    public Side Position { get; set; }
    public double Center { get; set; }
    public bool HasPrevious { get; set; }
    public bool HasNext { get; set; }
}

/// <summary>解析で求めたドリル列に対する人の調整</summary>
public class AdjustmentRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string BeamId { get; set; } = "";
    public long Key { get; set; }
    public double? NewFromStart { get; set; }
    public bool? Left { get; set; }
    public bool? Right { get; set; }
    public bool? Top { get; set; }
    public bool Deleted { get; set; }
    public double OriginalFromStart { get; set; }
    public bool OriginalLeft { get; set; }
    public bool OriginalRight { get; set; }
    public bool OriginalTop { get; set; }
}

public class PillarRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public string Code { get; set; } = "";
    public PillarKind Kind { get; set; }
    public BeamDirection Direction { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double FirstX { get; set; }
    public double FirstY { get; set; }
    public double LastX { get; set; }
    public double LastY { get; set; }
    /// <summary>K 柱の芯々距離（図面単位）</summary>
    public double Span { get; set; }
    public string Tag { get; set; } = "";
}

public class LinkPartRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public string? BeamId { get; set; }
    public string Name { get; set; } = "";
    public LinkPartKind Kind { get; set; }
    public Side Direction { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public bool IsJoint { get; set; }
    public bool IsNoBeam { get; set; }
}

public class BraceRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public double StartOriginalX { get; set; }
    public double StartOriginalY { get; set; }
    public double EndOriginalX { get; set; }
    public double EndOriginalY { get; set; }
    public bool HasStartChange { get; set; }
    public bool HasEndChange { get; set; }
    public double Length { get; set; }
    public VplPosition VplStart { get; set; }
    public VplPosition VplEnd { get; set; }
    public CreateOrigin Origin { get; set; }
}

public class DownPillarRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double AX1 { get; set; }
    public double AY1 { get; set; }
    public double AX2 { get; set; }
    public double AY2 { get; set; }
    public double BX1 { get; set; }
    public double BY1 { get; set; }
    public double BX2 { get; set; }
    public double BY2 { get; set; }
    public bool HasBeam { get; set; }
    public bool HasPillar { get; set; }
}

public class AddedHoleRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double AX1 { get; set; }
    public double AY1 { get; set; }
    public double AX2 { get; set; }
    public double AY2 { get; set; }
    public double BX1 { get; set; }
    public double BY1 { get; set; }
    public double BX2 { get; set; }
    public double BY2 { get; set; }
    public bool HasBeam { get; set; }
    public double HoleX { get; set; }
    public double HoleY { get; set; }
    public string? BeamId { get; set; }
}

public class CutRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FloorId { get; set; } = "";
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double X3 { get; set; }
    public double Y3 { get; set; }
}
