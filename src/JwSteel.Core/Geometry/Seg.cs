namespace JwSteel.Core.Geometry;

/// <summary>線分。端点の順序は区別しない比較（<see cref="SameAs"/>）を持つ。</summary>
public sealed class Seg
{
    public Pt A { get; set; }
    public Pt B { get; set; }
    public BeamDirection Direction { get; }

    public Seg(Pt a, Pt b)
    {
        A = a;
        B = b;
        if (a.X == b.X) Direction = BeamDirection.Vertical;
        else if (a.Y == b.Y) Direction = BeamDirection.Horizontal;
        else
        {
            double deg = Math.Atan2(a.Y - b.Y, a.X - b.X) * 180 / Math.PI;
            Direction = deg > 90 ? BeamDirection.RightDown : BeamDirection.RightUp;
        }
    }

    public Seg(double x1, double y1, double x2, double y2) : this(new Pt(x1, y1), new Pt(x2, y2)) { }

    public double Length => A.DistanceTo(B);
    public double MinX => Math.Min(A.X, B.X);
    public double MaxX => Math.Max(A.X, B.X);
    public double MinY => Math.Min(A.Y, B.Y);
    public double MaxY => Math.Max(A.Y, B.Y);

    /// <summary>この線分の両端点が、相手の端点のどれかと一致する（向きは問わない）。</summary>
    public bool SameAs(Seg other) =>
        ReferenceEquals(this, other) ||
        ((A.Same(other.A) || A.Same(other.B)) && (B.Same(other.A) || B.Same(other.B)));

    /// <summary>
    /// X 軸との角度（0～180 度）。整数角度との差が tolerance 以内なら整数に丸め、snapped を true にする。
    /// </summary>
    public double Angle(double tolerance, out bool snapped)
    {
        double angle = Math.Atan2(A.Y - B.Y, A.X - B.X) * 180.0 / Math.PI;
        if (angle < 0) angle += 360;
        if (angle > 180) angle -= 180;
        double rounded = Math.Round(angle);
        snapped = Math.Abs(angle - rounded) <= tolerance;
        return snapped ? rounded : angle;
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    /// <summary>同一直線上にあり、範囲が重なる（端点で接するだけでも重なりとみなす）。</summary>
    public bool Overlaps(Seg o)
    {
        double cross = Cross(B.X - A.X, B.Y - A.Y, o.B.X - o.A.X, o.B.Y - o.A.Y);
        if (Math.Abs(cross) >= 1e-10) return false;
        // 注意：平行であることしか見ていない（同一直線かどうかは外接矩形の重なりで代用している）
        return MaxX >= o.MinX && o.MaxX >= MinX && MaxY >= o.MinY && o.MaxY >= MinY;
    }

    /// <summary>重なる 2 本を 1 本にまとめる（4 端点のうち最も離れた 2 点）。</summary>
    public Seg Merge(Seg o)
    {
        Pt[] pts = { A, B, o.A, o.B };
        double max = 0;
        Pt? p1 = null, p2 = null;
        for (int i = 0; i < 4; i++)
            for (int j = i + 1; j < 4; j++)
            {
                double d = pts[i].DistanceTo(pts[j]);
                if (d > max) { max = d; p1 = pts[i]; p2 = pts[j]; }
            }
        return new Seg(p1 ?? A, p2 ?? B);
    }

    /// <summary>線分どうしが交わる（端点で接する場合を含む）。</summary>
    public bool Intersects(Seg o)
    {
        if (MaxX < o.MinX || o.MaxX < MinX || MaxY < o.MinY || o.MaxY < MinY) return false;
        int d1 = Orient(o.A, o.B, A), d2 = Orient(o.A, o.B, B);
        int d3 = Orient(A, B, o.A), d4 = Orient(A, B, o.B);
        if (d1 * d2 < 0 && d3 * d4 < 0) return true;
        if (d1 == 0 && OnSegment(o.A, o.B, A)) return true;
        if (d2 == 0 && OnSegment(o.A, o.B, B)) return true;
        if (d3 == 0 && OnSegment(A, B, o.A)) return true;
        if (d4 == 0 && OnSegment(A, B, o.B)) return true;
        return false;
    }

    private static int Orient(Pt p, Pt q, Pt r)
    {
        // 誤差に強い向き判定：通常の倍精度で決まらないときだけ decimal で計算し直す
        double det = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        double bound = (Math.Abs((q.X - p.X) * (r.Y - p.Y)) + Math.Abs((q.Y - p.Y) * (r.X - p.X))) * 1e-13;
        if (det > bound) return 1;
        if (det < -bound) return -1;
        try
        {
            decimal m = ((decimal)q.X - (decimal)p.X) * ((decimal)r.Y - (decimal)p.Y)
                      - ((decimal)q.Y - (decimal)p.Y) * ((decimal)r.X - (decimal)p.X);
            return Math.Sign(m);
        }
        catch (OverflowException) { return Math.Sign(det); }
    }

    private static bool OnSegment(Pt p, Pt q, Pt r) =>
        r.X >= Math.Min(p.X, q.X) && r.X <= Math.Max(p.X, q.X) && r.Y >= Math.Min(p.Y, q.Y) && r.Y <= Math.Max(p.Y, q.Y);

    /// <summary>交点（座標を 10^6 倍して計算し、小数 6 桁に丸める）。平行・交わらないときは null。</summary>
    public Pt? IntersectionWith(Seg o)
    {
        const double k = 1000000;
        double x1 = A.X * k, y1 = A.Y * k, x2 = B.X * k, y2 = B.Y * k;
        double x3 = o.A.X * k, y3 = o.A.Y * k, x4 = o.B.X * k, y4 = o.B.Y * k;
        double denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(denom) < 1e-10) return null;
        double t = ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / denom;
        double u = -((x1 - x2) * (y1 - y3) - (y1 - y2) * (x1 - x3)) / denom;
        if (t < 0 || t > 1 || u < 0 || u > 1) return null;
        return new Pt(Math.Round((x1 + t * (x2 - x1)) / k, 6), Math.Round((y1 + t * (y2 - y1)) / k, 6));
    }

    public override string ToString() => $"{A}-{B}";
}
