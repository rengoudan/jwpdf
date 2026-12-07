using JwSteel.Core.Geometry;
using JwSteel.Core.Settings;
using JwSteel.Jww;

namespace JwSteel.Core.Model;

public enum BlockShape { Triangle, Square, Rectangle, Polygon }

/// <summary>柱を構成するソリッド 1 個（三角形または四角形）。</summary>
public sealed class PillarBlock : RectShape
{
    public List<Pt> Points { get; set; } = new();
    public BlockShape Shape { get; set; }
    public bool IsSquare { get; set; }
    public bool HasCenter { get; set; }
    public int Color { get; set; }
    public List<Seg> Edges { get; private set; } = new();

    public PillarBlock() { }

    /// <summary>中心から 100mm 角の正方形を作る。</summary>
    public static PillarBlock SquareAt(Pt c, AnalysisOptions o)
    {
        double half = o.U(100) / 2;
        var b = new PillarBlock { IsSquare = true, Shape = BlockShape.Square };
        b.TopLeft = new Pt(c.X - half, c.Y + half);
        b.TopRight = new Pt(c.X + half, c.Y + half);
        b.BottomLeft = new Pt(c.X - half, c.Y - half);
        b.BottomRight = new Pt(c.X + half, c.Y - half);
        b.Points = new List<Pt> { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight };
        return b;
    }

    /// <summary>K 柱の 2 本をつなぐ帯（幅 50mm）。</summary>
    public static PillarBlock BandAt(Pt c, double distance, BeamDirection direction, AnalysisOptions o)
    {
        double half = o.U(100) / 4;
        double w = distance / 2;
        var b = new PillarBlock { IsSquare = true, Shape = BlockShape.Rectangle };
        if (direction == BeamDirection.Horizontal)
        {
            b.TopLeft = new Pt(c.X - w, c.Y + half); b.TopRight = new Pt(c.X + w, c.Y + half);
            b.BottomLeft = new Pt(c.X - w, c.Y - half); b.BottomRight = new Pt(c.X + w, c.Y - half);
        }
        else
        {
            b.TopLeft = new Pt(c.X - half, c.Y + w); b.TopRight = new Pt(c.X + half, c.Y + w);
            b.BottomLeft = new Pt(c.X - half, c.Y - w); b.BottomRight = new Pt(c.X + half, c.Y - w);
        }
        b.Points = new List<Pt> { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight };
        return b;
    }

    public static PillarBlock FromSolid(JwwSolid s, JwwBlockRef? placement = null)
    {
        Pt T(double x, double y) => placement is null ? new Pt(x, y) : Transform(x, y, placement);
        var b = new PillarBlock
        {
            Points = new List<Pt> { T(s.StartX, s.StartY), T(s.EndX, s.EndY), T(s.P2X, s.P2Y) },
            Shape = BlockShape.Triangle,
            Color = s.PenColor,
        };
        if (s.P2X != s.P3X || s.P2Y != s.P3Y)
        {
            b.Points.Add(T(s.P3X, s.P3Y));
            b.Shape = BlockShape.Square;
            b.ParseSquare();
        }
        return b;
    }

    public static PillarBlock FromPoints(List<Pt> points)
    {
        var b = new PillarBlock { Points = points };
        if (points.Count == 4) { b.Shape = BlockShape.Square; b.ParseSquare(); }
        return b;
    }

    /// <summary>ブロック図形の配置（回転 → 倍率 → 移動）を適用する。</summary>
    public static Pt Transform(double x, double y, JwwBlockRef r)
    {
        double cos = Math.Cos(r.Rotation), sin = Math.Sin(r.Rotation);
        double rx = x * cos - y * sin, ry = x * sin + y * cos;
        return new Pt(rx * r.ScaleX + r.X, ry * r.ScaleY + r.Y);
    }

    private void ParseSquare()
    {
        TopLeft = Points.OrderBy(p => p.X).ThenByDescending(p => p.Y).First();
        TopRight = Points.OrderByDescending(p => p.X).ThenByDescending(p => p.Y).First();
        BottomLeft = Points.OrderBy(p => p.X).ThenBy(p => p.Y).First();
        BottomRight = Points.OrderByDescending(p => p.X).ThenBy(p => p.Y).First();
        Edges = new List<Seg>
        {
            new(TopLeft, TopRight), new(BottomLeft, TopLeft), new(BottomLeft, BottomRight), new(BottomRight, TopRight)
        };
        Measure();
        if (Width == Height || Math.Round(Width, 2) == Math.Round(Height, 2)) IsSquare = true;
        HasCenter = true;
    }

    /// <summary>幅・高さ・向き・中心を角の座標から求める（中心は小数 4 桁）。</summary>
    public void Measure()
    {
        Width = TopRight.X - TopLeft.X;
        Height = TopLeft.Y - BottomLeft.Y;
        if (Width >= Height) { Direction = BeamDirection.Horizontal; Center = (TopLeft.Y + BottomLeft.Y) / 2; }
        else { Direction = BeamDirection.Vertical; Center = (TopLeft.X + TopRight.X) / 2; }
        CenterPoint = Pt.Raw(Math.Round((TopLeft.X + TopRight.X) / 2.0, 4), Math.Round((TopLeft.Y + BottomLeft.Y) / 2.0, 4));
    }

    /// <summary>辺を共有して隣り合っているか（座標の完全一致で判定）。</summary>
    public bool IsAdjacentTo(PillarBlock o)
    {
        bool horizontal = (TopRight.X == o.TopLeft.X || TopLeft.X == o.TopRight.X)
            && Math.Max(BottomLeft.Y, o.BottomLeft.Y) < Math.Min(TopLeft.Y, o.TopLeft.Y);
        bool vertical = (BottomLeft.Y == o.TopLeft.Y || TopLeft.Y == o.BottomLeft.Y)
            && Math.Max(TopLeft.X, o.TopLeft.X) < Math.Min(TopRight.X, o.TopRight.X);
        return horizontal || vertical;
    }

    /// <summary>同じ図形とみなすか（頂点の和集合が 4 点、または中心が 0.05 以内）。</summary>
    public bool SameAs(PillarBlock other)
    {
        var union = new List<Pt>();
        foreach (var p in Points.Concat(other.Points))
            if (!union.Any(u => u.Same(p))) union.Add(p);
        if (union.Count == 4) return true;
        return HasCenter && other.HasCenter && CenterPoint.DistanceTo(other.CenterPoint) <= 0.05;
    }

    public static List<PillarBlock> Distinct(IEnumerable<PillarBlock> blocks)
    {
        var result = new List<PillarBlock>();
        foreach (var b in blocks)
            if (!result.Any(r => r.SameAs(b))) result.Add(b);
        return result;
    }
}

/// <summary>柱（単柱または K 柱）。</summary>
public sealed class Pillar : RectShape
{
    private readonly AnalysisOptions _o;

    public string Code { get; set; } = "";
    public List<PillarBlock> Blocks { get; set; } = new();
    public List<Pt> Points { get; set; } = new();
    public Pt PointA { get; set; } = null!;
    public Pt PointB { get; set; } = null!;
    /// <summary>K 柱の 2 本の芯々距離（図面単位）</summary>
    public double Distance { get; set; }
    public bool HasTag { get; set; }
    public string TagName { get; set; } = "";
    public PillarKind Kind { get; set; }
    public bool HasBeam { get; set; }
    public KPillarSpan KSpan { get; set; }
    public bool FromLines { get; set; }
    public List<Pt> CenterPoints { get; } = new();
    public List<Pt> CentersOnBeam { get; } = new();

    public Pillar(AnalysisOptions o) { _o = o; }

    /// <summary>線から認識した柱（distance = 0 なら単柱）。</summary>
    public Pillar(Pt a, Pt b, double distance, AnalysisOptions o) : this(o)
    {
        FromLines = true;
        PointA = a; PointB = b; Distance = distance;
        var ba = PillarBlock.SquareAt(a, o);
        var bb = PillarBlock.SquareAt(b, o);
        Blocks.Add(ba); Blocks.Add(bb);
        if (distance == 0)
        {
            Kind = PillarKind.Single;
            CenterPoint = new Pt(a.X, a.Y);
            CenterPoints.Add(CenterPoint);
            Points.AddRange(ba.Points);
        }
        else
        {
            Kind = PillarKind.K;
            CenterPoint = new Pt((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            CenterPoints.Add(a); CenterPoints.Add(b);
            Points.AddRange(ba.Points); Points.AddRange(bb.Points);
            if (Math.Abs(a.X - b.X) < 1e-6) Direction = BeamDirection.Vertical;
            else if (Math.Abs(a.Y - b.Y) < 1e-6) Direction = BeamDirection.Horizontal;
            Blocks.Add(PillarBlock.BandAt(CenterPoint, distance, Direction, o));
        }
        Bound();
        Width = TopRight.X - TopLeft.X;
        Height = TopLeft.Y - BottomLeft.Y;
        KSpan = o.KSpan;
    }

    /// <summary>保存データから復元する。</summary>
    public static Pillar Restore(AnalysisOptions o, PillarKind kind, BeamDirection direction, Pt first, Pt last, Pt center, double centerWidth)
    {
        var p = new Pillar(o) { Kind = kind, Direction = direction, PointA = first, PointB = last, CenterPoint = center, Distance = centerWidth };
        if (kind == PillarKind.K)
        {
            p.AddSquare(first); p.AddSquare(last);
            p.Blocks.Add(PillarBlock.BandAt(center, centerWidth, direction, o));
            p.CenterPoints.Add(first); p.CenterPoints.Add(last);
        }
        else
        {
            p.AddSquare(first);
            p.CenterPoints.Add(first);
        }
        p.Bound();
        p.Width = p.TopRight.X - p.TopLeft.X;
        p.Height = p.TopLeft.Y - p.BottomLeft.Y;
        p.KSpan = o.KSpan;
        return p;
    }

    private void AddSquare(Pt c)
    {
        var b = PillarBlock.SquareAt(c, _o);
        Blocks.Add(b);
        Points.AddRange(b.Points);
    }

    private void Bound()
    {
        TopLeft = Points.OrderBy(t => t.X).ThenByDescending(t => t.Y).First();
        TopRight = Points.OrderByDescending(t => t.X).ThenByDescending(t => t.Y).First();
        BottomLeft = Points.OrderBy(t => t.X).ThenBy(t => t.Y).First();
        BottomRight = Points.OrderByDescending(t => t.X).ThenBy(t => t.Y).First();
    }

    private bool Closest(List<double>? values, double target, out double found)
    {
        found = 0;
        if (values is null || values.Count == 0) return false;
        double best = values[0], bestDiff = Math.Abs(best - target);
        foreach (var v in values)
        {
            double d = Math.Abs(v - target);
            if (d < bestDiff) { bestDiff = d; best = v; }
        }
        if (bestDiff > _o.U(_o.PillarCenterMax)) return false;
        found = best;
        return true;
    }

    /// <summary>
    /// ソリッドの集まりから柱の種類と位置を決める。K 柱の 2 本の芯がずれているときは、
    /// 近い梁の中心線（horizontalCenters / verticalCenters）に寄せる。
    /// </summary>
    public void Resolve(List<double>? verticalCenters, List<double>? horizontalCenters)
    {
        Blocks = PillarBlock.Distinct(Blocks);
        var squares = Blocks.Where(b => b.IsSquare).Select(b => b.CenterPoint).ToList();
        if (Blocks.Count == 1)
        {
            Kind = PillarKind.Single;
            PointA = Blocks[0].CenterPoint;
            PointB = Blocks[0].CenterPoint;
            Distance = 0;
            Blocks.Clear();
            AddSquare(PointA);
            Bound();
            Width = TopRight.X - TopLeft.X;
            Height = TopLeft.Y - BottomLeft.Y;
            CenterPoint = PointA;
        }
        else if (Blocks.Count == 3 && squares.Count > 0)
        {
            Kind = PillarKind.K;
            KSpan = _o.KSpan;
            PointA = squares.First();
            PointB = squares.Last();
            bool horizontal = Math.Abs(PointB.X - PointA.X) > Math.Abs(PointB.Y - PointA.Y);
            Direction = horizontal ? BeamDirection.Horizontal : BeamDirection.Vertical;
            if (horizontal)
            {
                if (PointB.Y != PointA.Y)
                {
                    double y;
                    if (horizontalCenters?.Count > 0)
                    {
                        bool okB = Closest(horizontalCenters, PointB.Y, out double bn);
                        bool okA = Closest(horizontalCenters, PointA.Y, out double an);
                        if (okA && okB) y = bn == an ? bn : (Math.Abs(bn - PointB.Y) < Math.Abs(an - PointA.Y) ? bn : an);
                        else y = PointA.Y;
                        PointA = new Pt(PointA.X, y);
                    }
                    else y = PointA.Y;
                    PointB = new Pt(PointB.X, y);
                }
                Blocks.Clear();
                AddSquare(PointA); AddSquare(PointB);
                CenterPoint = new Pt((PointA.X + PointB.X) / 2d, PointA.Y);
                Distance = Math.Abs(PointB.X - PointA.X);
            }
            else
            {
                if (PointA.X != PointB.X)
                {
                    double x;
                    if (verticalCenters?.Count > 0)
                    {
                        bool okB = Closest(verticalCenters, PointB.X, out double bn);
                        bool okA = Closest(verticalCenters, PointA.X, out double an);
                        if (okA && okB) x = bn == an ? bn : (Math.Abs(bn - PointB.X) < Math.Abs(an - PointA.X) ? bn : an);
                        else x = PointA.X;
                        PointA = new Pt(x, PointA.Y);
                    }
                    else x = PointA.X;
                    PointB = new Pt(x, PointB.Y);
                }
                Blocks.Clear();
                AddSquare(PointA); AddSquare(PointB);
                CenterPoint = new Pt(PointA.X, (PointA.Y + PointB.Y) / 2d);
                Distance = Math.Abs(PointB.Y - PointA.Y);
            }
            Blocks.Add(PillarBlock.BandAt(CenterPoint, Distance, Direction, _o));
            Bound();
        }
        else
        {
            Kind = PillarKind.None;
        }
    }

    /// <summary>文字との距離判定に使う点。</summary>
    public IEnumerable<Pt> OutlinePoints()
    {
        if (Points.Count > 0) return Points;
        var corners = new[] { TopLeft, TopRight, BottomLeft, BottomRight }.Where(p => p is not null).ToList();
        if (corners.Count > 0) return corners;
        if (CenterPoints.Count > 0) return CenterPoints;
        return CenterPoint is null ? Array.Empty<Pt>() : new[] { CenterPoint };
    }
}
