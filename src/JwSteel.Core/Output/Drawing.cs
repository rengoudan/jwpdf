using JwSteel.Core.Geometry;

namespace JwSteel.Core.Output;

/// <summary>
/// 図形 1 つ。座標は図面単位（jww の座標 = 図寸 mm）。Color は jww の線色番号（1～9）、Style は線種（1 実線・2 点線）。
/// 画面表示と jww 出力は同じ図形の並びから作る。
/// </summary>
public abstract record DrawItem
{
    public int Color { get; init; } = 2;
    public int Style { get; init; } = 1;
    public DrawLayer Layer { get; init; } = DrawLayer.None;
    /// <summary>画面で選択できる対象（梁など）。出力では使わない。</summary>
    public object? Tag { get; init; }
}

public sealed record DrawLine(double X1, double Y1, double X2, double Y2) : DrawItem;

/// <summary>円（全円）</summary>
public sealed record DrawCircle(double X, double Y, double Radius) : DrawItem;

/// <summary>円弧。Start から Sweep（反時計回りが正、ラジアン）。</summary>
public sealed record DrawArc(double X, double Y, double Radius, double Start, double Sweep) : DrawItem;

/// <summary>文字。(X, Y) は文字列の左下、Angle は度。</summary>
public sealed record DrawText(double X, double Y, string Text, double SizeX, double SizeY, double Angle = 0) : DrawItem;

/// <summary>寸法線（両端の点つき）。文字は線の中央（短いときは始点）に置く。</summary>
public sealed record DrawDim(double X1, double Y1, double X2, double Y2, string Text, double SizeX, double SizeY) : DrawItem
{
    /// <summary>文字の位置を指定するとき（null なら自動）</summary>
    public Pt? TextAt { get; init; }
    public double TextAngle { get; init; }
    public int DotColor { get; init; } = 9;
}

/// <summary>点</summary>
public sealed record DrawDot(double X, double Y) : DrawItem;

/// <summary>塗りつぶしの四角形・三角形</summary>
public sealed record DrawSolid(Pt A, Pt B, Pt C, Pt D) : DrawItem;

/// <summary>図形の集まり（1 枚の図面）</summary>
public sealed class Drawing
{
    public List<DrawItem> Items { get; } = new();
    public string Title { get; set; } = "";

    public void Add(DrawItem item) => Items.Add(item);
    public void AddRange(IEnumerable<DrawItem> items) => Items.AddRange(items);

    public void Line(double x1, double y1, double x2, double y2, int color, int style = 1, DrawLayer layer = DrawLayer.None, object? tag = null) =>
        Items.Add(new DrawLine(x1, y1, x2, y2) { Color = color, Style = style, Layer = layer, Tag = tag });

    public void Line(Pt a, Pt b, int color, int style = 1, DrawLayer layer = DrawLayer.None, object? tag = null) =>
        Line(a.X, a.Y, b.X, b.Y, color, style, layer, tag);

    public void Rect(double x1, double y1, double x2, double y2, int color, int style = 1, DrawLayer layer = DrawLayer.None, object? tag = null)
    {
        Line(x1, y1, x2, y1, color, style, layer, tag);
        Line(x2, y1, x2, y2, color, style, layer, tag);
        Line(x2, y2, x1, y2, color, style, layer, tag);
        Line(x1, y2, x1, y1, color, style, layer, tag);
    }

    public void Polygon(IReadOnlyList<Pt> pts, int color, int style = 1, DrawLayer layer = DrawLayer.None, object? tag = null)
    {
        for (int i = 0; i < pts.Count; i++)
            Line(pts[i], pts[(i + 1) % pts.Count], color, style, layer, tag);
    }

    public void Circle(double x, double y, double radius, int color, DrawLayer layer = DrawLayer.None, object? tag = null) =>
        Items.Add(new DrawCircle(x, y, radius) { Color = color, Layer = layer, Tag = tag });

    public void Text(double x, double y, string text, double sizeX, double sizeY, int color, double angle = 0, DrawLayer layer = DrawLayer.None, object? tag = null) =>
        Items.Add(new DrawText(x, y, text, sizeX, sizeY, angle) { Color = color, Layer = layer, Tag = tag });

    /// <summary>範囲（minX, minY, maxX, maxY）。図形が無ければ null。</summary>
    public (double MinX, double MinY, double MaxX, double MaxY)? Bounds()
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void P(double x, double y)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        foreach (var it in Items)
        {
            switch (it)
            {
                case DrawLine l: P(l.X1, l.Y1); P(l.X2, l.Y2); break;
                case DrawCircle c: P(c.X - c.Radius, c.Y - c.Radius); P(c.X + c.Radius, c.Y + c.Radius); break;
                case DrawArc a: P(a.X - a.Radius, a.Y - a.Radius); P(a.X + a.Radius, a.Y + a.Radius); break;
                case DrawText t: P(t.X, t.Y); P(t.X + t.SizeX, t.Y + t.SizeY); break;
                case DrawDim d: P(d.X1, d.Y1); P(d.X2, d.Y2); break;
                case DrawDot d: P(d.X, d.Y); break;
                case DrawSolid s: P(s.A.X, s.A.Y); P(s.B.X, s.B.Y); P(s.C.X, s.C.Y); P(s.D.X, s.D.Y); break;
            }
        }
        return minX == double.MaxValue ? null : (minX, minY, maxX, maxY);
    }
}
