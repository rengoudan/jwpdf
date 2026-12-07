using JwSteel.Core.Geometry;
using JwSteel.Jww;

namespace JwSteel.Core.Model;

/// <summary>切断（継手）位置を示す三角形の印。</summary>
public sealed class CutMark
{
    public List<Pt> Points { get; } = new();
    /// <summary>三角形の頂点（梁に接する点）</summary>
    public Pt? Tip { get; private set; }
    public bool IsValid { get; private set; }
    /// <summary>頂点が向いている方向</summary>
    public Side Facing { get; private set; }
    /// <summary>梁の軸方向の切断座標</summary>
    public double? CutAt { get; private set; }
    public double? TipLevel { get; private set; }

    public CutMark(IEnumerable<Pt> points, bool distinct = false)
    {
        foreach (var p in points)
        {
            if (distinct && Points.Any(q => q.Same(p))) continue;
            Points.Add(distinct ? p : new Pt(p.X, p.Y));
        }
        if (Points.Count == 3) { Parse(); IsValid = true; }
    }

    public static CutMark FromSolid(JwwSolid s, JwwBlockRef? placement = null)
    {
        Pt T(double x, double y) => placement is null ? new Pt(x, y) : PillarBlock.Transform(x, y, placement);
        return new CutMark(new[] { T(s.StartX, s.StartY), T(s.EndX, s.EndY), T(s.P2X, s.P2Y), T(s.P3X, s.P3Y) }, distinct: true);
    }

    private void Parse()
    {
        var byX = Points.GroupBy(t => t.X).ToList();
        var byY = Points.GroupBy(t => t.Y).ToList();
        if (byX.Count == 2)
        {
            var pair = byX.First(g => g.Count() == 2);
            var single = byX.First(g => g.Count() == 1);
            Facing = single.Key > pair.Key ? Side.Right : Side.Left;
            Tip = single.First();
            CutAt = Tip.Y;
            TipLevel = single.Key;
        }
        if (byY.Count == 2)
        {
            var pair = byY.First(g => g.Count() == 2);
            var single = byY.First(g => g.Count() == 1);
            Facing = single.Key > pair.Key ? Side.Up : Side.Down;
            Tip = single.First();
            CutAt = Tip.X;
            TipLevel = single.Key;
        }
    }

    public string Key => FormattableString.Invariant($"{Facing}-{TipLevel}-{CutAt}");

    /// <summary>印の頂点がこの矩形の辺に（near の範囲で）接しているか。</summary>
    public bool TouchesEdgeOf(RectShape r, double near)
    {
        if (!IsValid || Tip is null || CutAt is null) return false;
        double c = CutAt.Value;
        return Facing switch
        {
            Side.Left => r.TopLeft.Y > c && c > r.BottomLeft.Y && r.TopRight.X - near <= Tip.X && Tip.X <= r.TopRight.X + near,
            Side.Right => r.TopLeft.Y > c && c > r.BottomLeft.Y && r.TopLeft.X - near <= Tip.X && Tip.X <= r.TopLeft.X + near,
            Side.Up => r.TopLeft.X < c && c < r.TopRight.X && r.BottomLeft.Y - near <= Tip.Y && Tip.Y <= r.BottomLeft.Y + near,
            Side.Down => r.TopLeft.X < c && c < r.TopRight.X && r.TopLeft.Y - near <= Tip.Y && Tip.Y <= r.TopLeft.Y + near,
            _ => false
        };
    }
}

/// <summary>柱符号の文字。</summary>
public sealed class TextTag
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public BeamDirection Direction { get; set; }
    public Pt Origin { get; set; } = null!;
    public Pt Terminal { get; set; } = null!;
    public Pt Center { get; set; } = null!;
    public Pillar? Pillar { get; set; }
    public bool HasPillar => Pillar is not null;
    public double MinX, MinY, MaxX, MaxY;
}

/// <summary>下階柱を示す × 印。</summary>
public sealed class DownPillarMark
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public Pt Center { get; set; } = null!;
    public Seg Line1 { get; set; } = null!;
    public Seg Line2 { get; set; } = null!;
    public bool HasBeam { get; set; }
    public Beam? Beam { get; set; }
    public bool IsOnBeamCenter { get; set; }
    public bool HasPillar { get; set; }
}

/// <summary>追加穴を示す × 印。</summary>
public sealed class AddedHoleMark
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public Pt Center { get; set; } = null!;
    public Seg Line1 { get; set; } = null!;
    public Seg Line2 { get; set; } = null!;
    public Pt? HoleCenter { get; set; }
    public bool HasBeam { get; set; }
    public Beam? Beam { get; set; }
}

/// <summary>連結（ブレース）の片端。</summary>
public sealed class BraceEnd
{
    public Pt Point { get; set; } = null!;
    public Pt? OriginalPoint { get; set; }
    public Hole? Hole { get; set; }
    public Side Position { get; set; }
    public VplPosition Vpl { get; set; }
    public Touch? Touch { get; set; }

    /// <summary>穴が差し替えられたとき、穴位置から端点を求め直す。</summary>
    public void Recalculate(double halfPitch)
    {
        OriginalPoint = Point;
        if (Hole is null) return;
        double x = Hole.Location.X, y = Hole.Location.Y;
        switch (Position)
        {
            case Side.Up: y += halfPitch; break;
            case Side.Down: y -= halfPitch; break;
            case Side.Left: x -= halfPitch; break;
            case Side.Right: x += halfPitch; break;
        }
        Point = new Pt(x, y);
    }
}

/// <summary>連結（ブレース）1 本。</summary>
public sealed class Brace
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string GroupId { get; set; } = "";
    public bool Created { get; set; }
    public BraceEnd Start { get; set; } = null!;
    public BraceEnd End { get; set; } = null!;
    /// <summary>部材長さ（mm、金物 220mm を引いた値）</summary>
    public double Length { get; set; }
    public bool Rising { get; set; }
    public bool HasStartChange { get; set; }
    public bool HasEndChange { get; set; }
    public Side StartPosition { get; set; }
    public Side EndPosition { get; set; }
    public VplPosition VplStart { get; set; }
    public VplPosition VplEnd { get; set; }
    public Hole? StartHole { get; set; }
    public Hole? EndHole { get; set; }

    public const double FittingLength = 220;

    private void UpdateLength(double scale) =>
        Length = Math.Round(Math.Round(Start.Point.DistanceTo(End.Point), 1) * scale - FittingLength, 0);

    public void ReplaceStartHole(Hole hole, double halfPitch, double scale)
    {
        if (Start.Hole is not null) Start.Hole.IsMachining = false;
        Start.Hole = hole;
        HasStartChange = true;
        Start.Recalculate(halfPitch);
        UpdateLength(scale);
    }

    public void ReplaceEndHole(Hole hole, double halfPitch, double scale)
    {
        // 旧実装と同じく、終点の差し替えでも始点側の穴を加工対象から外す
        if (Start.Hole is not null) Start.Hole.IsMachining = false;
        End.Hole = hole;
        HasEndChange = true;
        End.Recalculate(halfPitch);
        UpdateLength(scale);
    }
}
