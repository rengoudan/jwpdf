using JwSteel.Core.Geometry;

namespace JwSteel.Core.Model;

/// <summary>矩形（梁・柱ブロック・図面範囲の共通部分）。Y は上が大きい。斜めの梁だけは軸に平行でない（<see cref="SetRotated"/>）。</summary>
public abstract class RectShape
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public Pt TopLeft { get; set; } = null!;
    public Pt TopRight { get; set; } = null!;
    public Pt BottomLeft { get; set; } = null!;
    public Pt BottomRight { get; set; } = null!;
    public double Width { get; set; }
    public double Height { get; set; }
    /// <summary>中心線の座標（水平なら Y、垂直なら X）</summary>
    public double Center { get; set; }
    public Pt CenterPoint { get; set; } = null!;
    public BeamDirection Direction { get; set; }
    /// <summary>長辺と X 軸の角度（度）</summary>
    public double Angle { get; set; }

    /// <summary>四隅から幅・高さ・向き・中心を計算し直す。</summary>
    public void RecalcFromCorners()
    {
        Width = TopRight.X - TopLeft.X;
        Height = TopLeft.Y - BottomLeft.Y;
        if (Width >= Height)
        {
            Direction = BeamDirection.Horizontal;
            Center = (TopLeft.Y + BottomLeft.Y) / 2;
        }
        else
        {
            Direction = BeamDirection.Vertical;
            Center = (TopLeft.X + TopRight.X) / 2;
        }
        CenterPoint = Pt.Raw(Math.Round((TopLeft.X + TopRight.X) / 2.0, 4), Math.Round((TopLeft.Y + BottomLeft.Y) / 2.0, 4));
    }

    /// <summary>左上と幅・高さから四隅を作る（保存データからの復元）。</summary>
    public void SetFromTopLeft(double x, double y, double width, double height, BeamDirection direction)
    {
        TopLeft = new Pt(x, y);
        TopRight = new Pt(x + width, y);
        BottomLeft = new Pt(x, y - height);
        BottomRight = new Pt(TopRight.X, BottomLeft.Y);
        Direction = direction;
        CenterPoint = new Pt(x + width / 2, y - height / 2);
        Width = width;
        Height = height;
        Center = direction == BeamDirection.Horizontal ? CenterPoint.Y : CenterPoint.X;
    }

    /// <summary>
    /// 斜めの矩形にする：中心・長辺・短辺・長辺の角度（度）から四隅を決める。
    /// 四隅は Y の大きい 2 点が Top、小さい 2 点が Bottom（それぞれ X の小さい方が Left）で、
    /// TopLeft → TopRight → BottomRight → BottomLeft の順にたどると外形になる。
    /// Width は長辺、Height は短辺。角度が 0・90・180 なら軸に平行な四隅になる（向きは呼び出し側で決める）。
    /// </summary>
    public void SetRotated(Pt center, double longSide, double shortSide, double angle, int? digits = null)
    {
        double w2 = longSide / 2, h2 = shortSide / 2, cx = center.X, cy = center.Y;
        var pts = new[] { new Pt(cx - w2, cy - h2), new Pt(cx + w2, cy - h2), new Pt(cx + w2, cy + h2), new Pt(cx - w2, cy + h2) };
        double rad = angle * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        for (int i = 0; i < 4; i++)
        {
            double dx = pts[i].X - cx, dy = pts[i].Y - cy;
            pts[i] = new Pt(cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
        }
        var sorted = pts.OrderByDescending(p => p.Y).ToList();
        var top = sorted.Take(2).OrderBy(p => p.X).ToList();
        var bottom = sorted.Skip(2).OrderBy(p => p.X).ToList();
        Pt C(Pt p) => digits is int d ? p.Coarse(d) : p;
        TopLeft = C(top[0]); TopRight = C(top[1]); BottomLeft = C(bottom[0]); BottomRight = C(bottom[1]);
        CenterPoint = C(center);
        Angle = angle;
    }

    /// <summary>斜めの矩形の包含判定（長辺・短辺の方向へ margin の余裕）</summary>
    private bool InclinedContains(double x, double y, double margin)
    {
        double rad = Angle * Math.PI / 180, dx = x - CenterPoint.X, dy = y - CenterPoint.Y;
        double along = dx * Math.Cos(rad) + dy * Math.Sin(rad), across = -dx * Math.Sin(rad) + dy * Math.Cos(rad);
        return Math.Abs(along) <= Width / 2 + margin && Math.Abs(across) <= Height / 2 + margin;
    }

    private bool IsInclined => Direction == BeamDirection.Inclined && CenterPoint is not null;

    public bool Contains(double x, double y) => IsInclined
        ? InclinedContains(x, y, 0)
        : TopLeft.X <= x && x <= TopLeft.X + Width && TopLeft.Y >= y && y >= TopLeft.Y - Height;

    public bool Contains(Pt? p) => p is not null && Contains(p.X, p.Y);

    /// <summary>小数 2 桁に丸め、0.05 の余裕を持たせた包含判定</summary>
    public bool ContainsLoose(Pt p)
    {
        double x = Math.Round(p.X, 2), y = Math.Round(p.Y, 2);
        const double m = 0.05;
        if (IsInclined) return InclinedContains(x, y, m);
        return TopLeft.X - m <= x && x <= TopLeft.X + Width + m && TopLeft.Y + m >= y && y >= TopLeft.Y - Height - m;
    }

    /// <summary>margin（図面単位）の余裕を持たせた包含判定（四隅基準）</summary>
    public bool NearContains(double x, double y, double margin) => IsInclined ? InclinedContains(x, y, margin) :
        TopLeft.X - margin <= x && x <= TopRight.X + margin && TopLeft.Y + margin >= y && y >= BottomLeft.Y - margin;

    public bool NearContains(Pt p, double margin) => NearContains(p.X, p.Y, margin);

    /// <summary>margin の余裕を持たせた包含判定（左上と幅・高さ基準）</summary>
    public bool MarginContains(Pt p, double margin) => IsInclined ? InclinedContains(p.X, p.Y, margin) :
        TopLeft.X - margin <= p.X && p.X <= TopLeft.X + Width + margin && TopLeft.Y + margin >= p.Y && p.Y >= TopLeft.Y - Height - margin;

    public bool ContainsAny(IEnumerable<Pt> points) => points.Any(Contains);
}
