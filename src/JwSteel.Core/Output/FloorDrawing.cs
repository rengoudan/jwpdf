using System.Globalization;
using JwSteel.Core.Geometry;
using JwSteel.Core.Model;

namespace JwSteel.Core.Output;

/// <summary>フロア図面の種類</summary>
public enum FloorSheet
{
    /// <summary>画面表示（梁・柱・金物・穴・連結すべて）</summary>
    Overview,
    /// <summary>上フランジの孔伏図</summary>
    TopHoles,
    /// <summary>下フランジの孔伏図</summary>
    BottomHoles,
    /// <summary>ブレース施工図（梁と連結の長さ）</summary>
    Braces,
}

/// <summary>フロア 1 枚の図面（番付図・孔伏図・ブレース施工図・画面表示）を作る。</summary>
public static class FloorDrawing
{
    private const double DimLayerPitch = 6;
    private const double DimTextGap = 0.8;
    private const double DimTextW = 2;
    private const double DimTextH = 3;

    public static Drawing Build(FloorModel model, FloorSheet sheet)
    {
        var d = new Drawing { Title = model.FloorName };
        double s = model.Scale;
        var o = model.Options;
        double half = o.HolePitch / 2 / s;
        double radius = o.Csv.HoleDiameter / 2 / s;
        var centerLines = new HashSet<(bool Horizontal, double At)>();

        foreach (var b in model.Beams)
        {
            int color = (int)DrawLayer.Beam;
            d.Polygon(new[] { b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft }, color, 1, DrawLayer.Beam, b);
            AddBeamCode(d, b, s);
            if (b.IsAxisAligned) centerLines.Add((b.IsHorizontal, Math.Round(b.Center, 6)));

            if (sheet == FloorSheet.Braces || !b.IsAxisAligned) continue;
            foreach (var c in b.Columns)
            {
                bool on = sheet switch
                {
                    FloorSheet.TopHoles => c.Right,
                    FloorSheet.BottomHoles => c.Left,
                    _ => c.Left || c.Right || c.Top,
                };
                if (!on) continue;
                bool manual = c.ManualLeft || c.ManualRight || c.ManualTop;
                int hc = manual ? BeamDrawing.ColorManualHole : c.IsAdjusted ? BeamDrawing.ColorAdjustedHole : BeamDrawing.ColorHole;
                if (b.IsHorizontal)
                {
                    d.Circle(c.Location, b.Center + half, radius, hc, DrawLayer.Beam, b);
                    d.Circle(c.Location, b.Center - half, radius, hc, DrawLayer.Beam, b);
                }
                else
                {
                    d.Circle(b.Center + half, c.Location, radius, hc, DrawLayer.Beam, b);
                    d.Circle(b.Center - half, c.Location, radius, hc, DrawLayer.Beam, b);
                }
            }
        }

        // 梁の中心線（補助線）
        if (model.Beams.Count > 0)
        {
            var all = model.Beams.SelectMany(b => new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight }).ToList();
            double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
            double ext = 200 / s;
            foreach (var (horizontal, at) in centerLines.OrderBy(t => t.At))
            {
                if (horizontal) d.Line(minX - ext, at, maxX + ext, at, 1, 2, DrawLayer.Beam);
                else d.Line(at, minY - ext, at, maxY + ext, 1, 2, DrawLayer.Beam);
            }
        }

        if (sheet != FloorSheet.Braces)
        {
            foreach (var p in model.Pillars)
            {
                var blocks = p.Kind == PillarKind.K ? p.Blocks : p.Blocks.Take(1);
                foreach (var blk in blocks)
                    d.Add(new DrawSolid(blk.TopLeft, blk.TopRight, blk.BottomRight, blk.BottomLeft) { Color = (int)DrawLayer.Pillar, Layer = DrawLayer.Pillar, Tag = p });
                if (sheet == FloorSheet.Overview && !string.IsNullOrEmpty(p.TagName) && p.CenterPoint is not null)
                    d.Text(p.CenterPoint.X + 60 / s, p.CenterPoint.Y + 60 / s, p.TagName, 2, 2.5, (int)DrawLayer.Text, 0, DrawLayer.Text);
            }
            foreach (var dp in model.DownPillars)
            {
                d.Line(dp.Line1.A, dp.Line1.B, (int)DrawLayer.DownPillar, 1, DrawLayer.DownPillar);
                d.Line(dp.Line2.A, dp.Line2.B, (int)DrawLayer.DownPillar, 1, DrawLayer.DownPillar);
            }
            foreach (var cut in model.CutMarks.Where(c => c.Points.Count >= 3))
                d.Add(new DrawSolid(cut.Points[0], cut.Points[1], cut.Points[2], cut.Points[2]) { Color = (int)DrawLayer.Cutting, Layer = DrawLayer.Cutting });
        }

        if (sheet == FloorSheet.Overview)
        {
            foreach (var lk in model.LinkParts) AddLinkPart(d, lk, o.LinkPartWidth, o.LinkPartHeight, s);
            foreach (var ah in model.AddedHoles)
            {
                d.Line(ah.Line1.A, ah.Line1.B, (int)DrawLayer.AddedHole, 1, DrawLayer.AddedHole);
                d.Line(ah.Line2.A, ah.Line2.B, (int)DrawLayer.AddedHole, 1, DrawLayer.AddedHole);
            }
        }

        foreach (var br in model.Braces)
        {
            AddBrace(d, br);
            if (sheet != FloorSheet.Braces && o.BraceKind == BraceKind.VPL)
            {
                AddVpl(d, br.Start.Point, br.VplStart, o.Csv.HoleDiameter / 2 / s, s, o.HolePitch);
                AddVpl(d, br.End.Point, br.VplEnd, o.Csv.HoleDiameter / 2 / s, s, o.HolePitch);
            }
        }

        AddGridDimensions(d, model);
        return d;
    }

    private static void AddBeamCode(Drawing d, Beam b, double s)
    {
        if (string.IsNullOrEmpty(b.Code)) return;
        double off = 70 / s;
        if (!b.IsAxisAligned)
        {
            // 斜めの梁：梁に沿って、梁の上側（Y の大きい側）に書く
            double angle = b.Angle > 90 ? b.Angle - 180 : b.Angle;
            double rad = angle * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
            double up = b.Height / 2 + off - 50 / s, back = b.Code.Length * 2 / 2.0;
            d.Text(b.CenterPoint.X - cos * back - sin * up, b.CenterPoint.Y - sin * back + cos * up, b.Code, 2, 3, 4, angle, DrawLayer.Text, b);
        }
        else if (b.Direction == BeamDirection.Vertical)
            d.Text(b.TopLeft.X - off, b.TopRight.Y - b.Height / 2, b.Code, 2, 3, 4, 90, DrawLayer.Text, b);
        else
            d.Text(b.TopLeft.X + b.Width / 2, b.TopLeft.Y + off, b.Code, 2, 3, 4, 0, DrawLayer.Text, b);
    }

    private const int LinkPartColor = 8;
    /// <summary>金物が梁のフランジ端から外へ出る量（mm）</summary>
    private const double LinkPartProtrusion = 8;
    private const double BgStemLength = 90, BgStemWidth = 20;

    /// <summary>
    /// 金物の記号。梁の芯を挟んで両側に 1 つずつ塗りつぶしの四角を置く（B）。
    /// BG は四角から敗方の梁へ向かう棒を付ける。
    /// </summary>
    private static void AddLinkPart(Drawing d, LinkPart lk, double width, double height, double s)
    {
        // n = 金物が付く側（勝方の芯から外向き）、t = 梁の軸方向。Y は上向き
        var (nx, ny) = lk.Direction switch
        {
            Side.Up => (0d, 1d),
            Side.Down => (0d, -1d),
            Side.Left => (-1d, 0d),
            _ => (1d, 0d),
        };
        double tx = -ny, ty = nx;
        double halfBeam = 0;
        if (lk.ParentBeam is { IsAxisAligned: true } pb)
            halfBeam = (nx != 0 ? Math.Abs(pb.TopRight.X - pb.TopLeft.X) : Math.Abs(pb.TopLeft.Y - pb.BottomLeft.Y)) / 2;
        if (halfBeam <= 1e-9) halfBeam = 50 / s;

        double outer = halfBeam + LinkPartProtrusion / s;
        double inner = Math.Max(outer - height / s, 5 / s);
        double halfLen = width / 2 / s;
        Pt P(double n, double t) => new(lk.Center.X + nx * n + tx * t, lk.Center.Y + ny * n + ty * t);
        void Fill(double n1, double n2, double halfT) =>
            d.Add(new DrawSolid(P(n1, -halfT), P(n2, -halfT), P(n2, halfT), P(n1, halfT)) { Color = LinkPartColor, Layer = DrawLayer.LinkPart, Tag = lk });

        Fill(inner, outer, halfLen);
        if (lk.Kind == LinkPartKind.BG) Fill(outer, outer + BgStemLength / s, BgStemWidth / 2 / s);
    }

    private static void AddBrace(Drawing d, Brace br)
    {
        Pt a = br.Start.Point, b = br.End.Point;
        double angle = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
        if (angle > 90) angle -= 180;
        if (angle <= -90) angle += 180;
        d.Add(new DrawDim(a.X, a.Y, b.X, b.Y, br.Length.ToString(CultureInfo.InvariantCulture), 2, 3)
        {
            Color = 2, Style = 2, Layer = DrawLayer.LinkPart, TextAt = new Pt((a.X + b.X) / 2, (a.Y + b.Y) / 2), TextAngle = angle, Tag = br,
        });
    }

    /// <summary>VPL 金物の外形と基準穴。</summary>
    public static void AddVpl(Drawing d, Pt at, VplPosition position, double holeRadius, double s, double holePitch)
    {
        const double bottom = 40, second = 68, side = 131, longest = 95, chamfer = 45, sweep = 2.4035303736600242;
        var (ux, uy, vx, vy) = position switch
        {
            VplPosition.UpRight => (-1d, 0d, 0d, 1d),
            VplPosition.UpLeft => (1d, 0d, 0d, 1d),
            VplPosition.DownRight => (-1d, 0d, 0d, -1d),
            VplPosition.DownLeft => (1d, 0d, 0d, -1d),
            VplPosition.LeftUp => (0d, -1d, -1d, 0d),
            VplPosition.LeftDown => (0d, 1d, -1d, 0d),
            VplPosition.RightUp => (0d, -1d, 1d, 0d),
            _ => (0d, 1d, 1d, 0d),
        };
        Pt P(double u, double v) => new(at.X + (u * ux + v * vx) / s, at.Y + (u * uy + v * vy) / s);
        int color = (int)DrawLayer.LinkPart;
        var corner = P(longest, -bottom);
        var foot = P(0, -bottom);
        var topSide = P(longest, side - bottom);
        var topOther = P(chamfer, side - bottom);
        d.Line(corner, foot, color, 1, DrawLayer.LinkPart);
        d.Line(corner, topSide, color, 1, DrawLayer.LinkPart);
        d.Line(topOther, topSide, color, 1, DrawLayer.LinkPart);
        double cross = ux * vy - uy * vx;
        double start = Math.Atan2(-vy, -vx);
        double sw = -cross * sweep;
        double r = bottom / s;
        d.Add(new DrawArc(at.X, at.Y, r, start, sw) { Color = color, Layer = DrawLayer.LinkPart });
        var arcEnd = new Pt(at.X + r * Math.Cos(start + sw), at.Y + r * Math.Sin(start + sw));
        d.Line(topOther, arcEnd, color, 1, DrawLayer.LinkPart);
        d.Circle(at.X, at.Y, holeRadius, 2, DrawLayer.LinkPart);
        var p2 = P(second, 0);
        var p3 = P(second, holePitch);
        d.Circle(p2.X, p2.Y, holeRadius, 2, DrawLayer.LinkPart);
        d.Circle(p3.X, p3.Y, holeRadius, 2, DrawLayer.LinkPart);
    }

    // ------------------------------------------------------------------ 通り芯の寸法

    public sealed record DimensionLayer(double CenterLine, List<(double Start, double End)> Spans);

    /// <summary>
    /// 同じ中心線に乗る梁の芯々（StartCenter～EndCenter）を 1 段にまとめ、図の上半分・下半分（右半分・左半分）に分ける。
    /// 起点・終点が同じ寸法は図に近い段の 1 つだけ残す。
    /// </summary>
    public static (List<DimensionLayer> High, List<DimensionLayer> Low) SplitLayers(IEnumerable<Beam> beams, BeamDirection dir, double scale)
    {
        double tol = 1.0 / (scale > 0 ? scale : 1);
        var layers = new List<DimensionLayer>();
        foreach (var b in beams.Where(b => b.Direction == dir).OrderBy(b => b.Center))
        {
            double s = Math.Min(b.StartCenter, b.EndCenter), e = Math.Max(b.StartCenter, b.EndCenter);
            if (e - s <= tol) continue;
            if (layers.Count == 0 || Math.Abs(layers[^1].CenterLine - b.Center) > tol)
                layers.Add(new DimensionLayer(b.Center, new()));
            var spans = layers[^1].Spans;
            if (!spans.Any(p => Math.Abs(p.Start - s) <= tol && Math.Abs(p.End - e) <= tol)) spans.Add((s, e));
        }
        foreach (var l in layers) l.Spans.Sort((x, y) => x.Start.CompareTo(y.Start));
        if (layers.Count == 0) return (layers, new());
        double mid = (layers[0].CenterLine + layers[^1].CenterLine) / 2;
        var high = layers.Where(l => l.CenterLine >= mid - tol).ToList();
        var low = layers.Where(l => l.CenterLine < mid - tol).OrderByDescending(l => l.CenterLine).ToList();
        var seen = new List<(double Start, double End)>();
        List<DimensionLayer> Dedup(List<DimensionLayer> sideLayers)
        {
            var result = new List<DimensionLayer>();
            foreach (var l in sideLayers)
            {
                var spans = new List<(double Start, double End)>();
                foreach (var p in l.Spans)
                {
                    if (seen.Any(q => Math.Abs(q.Start - p.Start) <= tol && Math.Abs(q.End - p.End) <= tol)) continue;
                    seen.Add(p);
                    spans.Add(p);
                }
                if (spans.Count > 0) result.Add(new DimensionLayer(l.CenterLine, spans));
            }
            return result;
        }
        high = Dedup(high);
        low = Dedup(low);
        return (high, low);
    }

    private static void AddGridDimensions(Drawing d, FloorModel model)
    {
        if (model.Beams.Count == 0) return;
        var pts = new List<Pt>();
        foreach (var b in model.Beams) pts.AddRange(new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight });
        foreach (var p in model.Pillars) pts.AddRange(new[] { p.TopLeft, p.TopRight, p.BottomLeft, p.BottomRight }.Where(t => t is not null));
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        double s = model.Scale;
        string Text(double a, double b) => Math.Round(Math.Abs(b - a) * s, 0).ToString("#,0", CultureInfo.InvariantCulture);

        void Dim(double a, double b, double at, bool horizontal, int outward)
        {
            string text = Text(a, b);
            double len = text.Length * DimTextW, mid = (a + b) / 2;
            if (horizontal)
                d.Add(new DrawDim(a, at, b, at, text, DimTextW, DimTextH)
                {
                    Color = 2, TextAt = new Pt(mid - len / 2, outward > 0 ? at + DimTextGap : at - DimTextGap - DimTextH),
                });
            else
                d.Add(new DrawDim(at, a, at, b, text, DimTextW, DimTextH)
                {
                    Color = 2, TextAngle = 90, TextAt = new Pt(outward > 0 ? at + DimTextGap + DimTextH : at - DimTextGap, mid - len / 2),
                });
        }

        var h = SplitLayers(model.Beams, BeamDirection.Horizontal, s);
        for (int i = 0; i < h.High.Count; i++)
            foreach (var (a, b) in h.High[i].Spans) Dim(a, b, maxY + DimLayerPitch * (i + 1), true, +1);
        for (int i = 0; i < h.Low.Count; i++)
            foreach (var (a, b) in h.Low[i].Spans) Dim(a, b, minY - DimLayerPitch * (i + 1), true, -1);
        var v = SplitLayers(model.Beams, BeamDirection.Vertical, s);
        for (int i = 0; i < v.High.Count; i++)
            foreach (var (a, b) in v.High[i].Spans) Dim(a, b, maxX + DimLayerPitch * (i + 1), false, +1);
        for (int i = 0; i < v.Low.Count; i++)
            foreach (var (a, b) in v.Low[i].Spans) Dim(a, b, minX - DimLayerPitch * (i + 1), false, -1);
    }
}
