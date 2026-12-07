using JwSteel.Core.Geometry;

namespace JwSteel.Core.Model;

/// <summary>梁に付く部材（B / BG）。</summary>
public sealed class LinkPart
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public Pt Center { get; set; } = new(0, 0);
    public string BeamId { get; set; } = "";
    public Beam? ParentBeam { get; set; }
    /// <summary>BG のときの敗方の梁</summary>
    public Beam? LoserBeam { get; set; }
    public Side Direction { get; set; }
    public LinkPartKind Kind { get; set; }
    public LinkPartOrigin Origin { get; set; }
    /// <summary>継手（切断）位置の部材</summary>
    public bool IsJoint { get; set; }
    public bool IsNoBeam { get; set; }
    public bool IsDownPillar { get; set; }
}

/// <summary>勝方から見た、当たっている敗方の情報。</summary>
public sealed class LoserContact
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string WinnerBeamId { get; set; } = "";
    /// <summary>敗方の勝方に対する位置</summary>
    public Side Position { get; set; }
    public Beam? Loser { get; set; }
    public Pt? PositionPoint { get; set; }
    /// <summary>敗方の中心線の座標（並べ替え用）</summary>
    public double Center { get; set; }
    public bool HasPrevious { get; set; }
    public bool HasNext { get; set; }
    /// <summary>延長する前の敗方の端の座標（水平は X、垂直は Y）</summary>
    public double InitialLoserEnd { get; set; }
    public bool IsLoserHorizontal { get; set; }
    public PortKind LoserPort { get; set; }
}

/// <summary>梁と梁の接触 1 か所</summary>
public sealed class Touch
{
    public Beam Winner { get; set; } = null!;
    public Beam Loser { get; set; } = null!;
    public LoserContact Contact { get; set; } = null!;
    /// <summary>勝方と敗方の中心線の交点</summary>
    public Pt Point { get; set; } = null!;
    public Hole? WinnerHole { get; set; }
    public Hole? LoserHole { get; set; }
    public double LoserCenter { get; set; }
    public bool LoserIsStart { get; set; }
    public CutJoint? Joint { get; set; }
    public bool HasJoint { get; set; }
}

/// <summary>切断位置と、その前後の子梁</summary>
public sealed class CutJoint
{
    public double Coordinate { get; set; }
    /// <summary>座標が小さい側の子梁</summary>
    public Beam? Before { get; set; }
    /// <summary>座標が大きい側の子梁</summary>
    public Beam? After { get; set; }
}
