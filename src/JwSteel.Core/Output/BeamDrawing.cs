using System.Globalization;
using JwSteel.Core.Model;

namespace JwSteel.Core.Output;

/// <summary>梁 1 本の加工図の中で、ドリル列 1 本が描かれている場所（画面での選択・ドラッグ用）</summary>
public sealed record ColumnSpot(HoleColumn Column, double X, double TopY, double WebY, double BottomY);

/// <summary>
/// 梁 1 本の加工図（上フランジ・ウェブ・下フランジの 3 面と寸法）。
/// 梁の起点の端面を x = 0 に置き、実寸 ÷ 縮尺 の図面単位で描く。
/// </summary>
public sealed class BeamDrawing
{
    public const int ColorOutline = 3;
    public const int ColorGuide = 4;
    public const int ColorHole = 2;
    public const int ColorManualHole = 5;
    public const int ColorAdjustedHole = 8;
    public const int ColorDim = 2;
    public const int ColorCoreDim = 5;
    public const int ColorLengthDim = 6;

    private readonly Beam _beam;
    private readonly double _s;
    private readonly double _k;

    public Drawing Drawing { get; } = new();
    public List<ColumnSpot> Spots { get; } = new();

    /// <summary>梁の長さ（図面単位）</summary>
    public double LengthU { get; private set; }
    public double TopCenterY { get; private set; }
    public double WebCenterY { get; private set; }
    public double BottomCenterY { get; private set; }
    public double FlangeHalf { get; private set; }
    public double WebHalf { get; private set; }

    private BeamDrawing(Beam beam)
    {
        _beam = beam;
        _s = beam.Options.Scale;
        _k = 100 / _s;
    }

    public static BeamDrawing Build(Beam beam)
    {
        var d = new BeamDrawing(beam);
        d.Drawing.Title = beam.Code;
        d.Create();
        return d;
    }

    private string Mm(double units) => Math.Round(Math.Abs(units) * _s, 0).ToString(CultureInfo.InvariantCulture);

    private void Dim(double x1, double x2, double y, int color)
    {
        if (Math.Abs(x2 - x1) < 1e-9) return;
        Drawing.Add(new DrawDim(x1, y, x2, y, Mm(x2 - x1), 0.5 * _k, 0.5 * _k) { Color = color, Style = 2 });
    }

    private void Guide(double x, double y1, double y2) => Drawing.Line(x, y1, x, y2, ColorGuide, 2);

    private void Create()
    {
        var b = _beam;
        var o = b.Options;
        double k = _k;
        if (!b.IsAxisAligned || b.Marks.Count == 0)
        {
            // 斜めの梁は外形だけ
            Drawing.Polygon(new[] { b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft }, ColorOutline);
            return;
        }

        double sb = b.StartFace;
        double lg = b.EndFace - sb;
        LengthU = lg;
        double fw = (int)b.WidthClass / 100d * k;      // フランジ面の幅
        double web = 2 * k;                            // ウェブ面の高さ（梁せい 200）
        double gap = 4 * k;
        double thick = o.WebThickness / _s;

        double topTop = gap + k + fw;
        double topBottom = topTop - fw;
        double webTop = 0, webBottom = -web;
        double botTop = -gap - web;
        double botBottom = botTop - fw;
        TopCenterY = (topTop + topBottom) / 2;
        WebCenterY = (webTop + webBottom) / 2;
        BottomCenterY = (botTop + botBottom) / 2;
        FlangeHalf = fw / 2;
        WebHalf = web / 2;

        // 3 面の外形とウェブ・フランジ厚の点線
        Drawing.Rect(0, topTop, lg, topBottom, ColorOutline);
        Drawing.Line(0, TopCenterY - thick / 2, lg, TopCenterY - thick / 2, ColorOutline, 2);
        Drawing.Line(0, TopCenterY + thick / 2, lg, TopCenterY + thick / 2, ColorOutline, 2);
        Drawing.Rect(0, webTop, lg, webBottom, ColorOutline);
        Drawing.Line(0, webTop - thick, lg, webTop - thick, ColorOutline, 2);
        Drawing.Line(0, webBottom + thick, lg, webBottom + thick, ColorOutline, 2);
        Drawing.Rect(0, botTop, lg, botBottom, ColorOutline);
        Drawing.Line(0, BottomCenterY - thick / 2, lg, BottomCenterY - thick / 2, ColorOutline, 2);
        Drawing.Line(0, BottomCenterY + thick / 2, lg, BottomCenterY + thick / 2, ColorOutline, 2);

        // 面の名前と端の種類
        double label = 2 * k;
        Drawing.Text(-label * 3.2, WebCenterY - label / 2, EndLabel(b.HasStartSide, b.StartKind), label, label, ColorOutline);
        Drawing.Text(lg + label * 1.2, WebCenterY - label / 2, EndLabel(b.HasEndSide, b.EndKind), label, label, ColorOutline);
        double small = 1.2 * k;
        Drawing.Text(-label * 3.2, TopCenterY - small / 2, "上F", small, small, ColorGuide);
        Drawing.Text(-label * 3.2, BottomCenterY - small / 2, "下F", small, small, ColorGuide);
        Drawing.Text(0, topTop + 3.6 * k, $"{b.Code}   {b.ModelNameOrDefault()}   L={b.Length.ToString(CultureInfo.InvariantCulture)}", small * 1.2, small * 1.2, ColorOutline);

        // 穴
        double half = o.HolePitch / 2 / _s;
        double radius = o.Csv.HoleDiameter / 2 / _s;
        foreach (var c in b.Columns.OrderBy(t => t.FromStart))
        {
            double x = c.FromStart / _s;
            Spots.Add(new ColumnSpot(c, x, TopCenterY, WebCenterY, BottomCenterY));
            void Pair(double cy, bool manual)
            {
                int color = manual ? ColorManualHole : c.IsAdjusted ? ColorAdjustedHole : ColorHole;
                Drawing.Circle(x, cy + half, radius, color, DrawLayer.Hole, c);
                Drawing.Circle(x, cy - half, radius, color, DrawLayer.Hole, c);
            }
            if (c.Right) Pair(TopCenterY, c.ManualRight);
            if (c.Top) Pair(WebCenterY, c.ManualTop);
            if (c.Left) Pair(BottomCenterY, c.ManualLeft);
        }

        // 寸法：列の並び（起点の端面から）
        double chainY = topTop + 1.2 * k;
        var xs = new List<double> { 0 };
        foreach (var c in b.Columns.OrderBy(t => t.FromStart))
        {
            double x = Math.Round(c.FromStart / _s, 6);
            if (Math.Abs(xs[^1] - x) > 1e-6) xs.Add(x);
        }
        if (Math.Abs(xs[^1] - lg) > 1e-6) xs.Add(lg);
        for (int i = 0; i < xs.Count; i++)
        {
            Guide(xs[i], botBottom, chainY);
            if (i > 0) Dim(xs[i - 1], xs[i], chainY, ColorDim);
        }

        // 寸法：穴グループの芯（芯の起点～各グループ～芯の終点）
        double groupY = topTop + 2.4 * k;
        double? prev = null;
        foreach (var m in b.Marks.Where(t => t.IsCenter).OrderBy(t => t.Coordinate))
        {
            double x = m.Coordinate - sb;
            Guide(x, chainY, groupY);
            if (prev is double p) Dim(p, x, groupY, ColorDim);
            prev = x;
        }

        // 寸法：芯々、端面～芯、全長
        double sc = b.Marks.Find(t => t.IsCenterStart)?.Coordinate - sb ?? b.StartCenter - sb;
        double ec = (b.Marks.Find(t => t.IsCenterEnd)?.Coordinate ?? b.EndCenter) - sb;
        double edgeY = botBottom - 1.2 * k;
        double coreY = botBottom - 2.4 * k;
        double lengthY = botBottom - 3.6 * k;
        Guide(sc, botBottom, coreY);
        Guide(ec, botBottom, coreY);
        Guide(0, botBottom, lengthY);
        Guide(lg, botBottom, lengthY);
        Dim(0, sc, edgeY, ColorGuide);
        Dim(ec, lg, edgeY, ColorGuide);
        Dim(sc, ec, coreY, ColorCoreDim);
        Dim(0, lg, lengthY, ColorLengthDim);
    }

    private static string EndLabel(bool hasSide, EndKind kind) => hasSide ? kind.ToString() : "B";
}

internal static class BeamDrawingExtensions
{
    public static string ModelNameOrDefault(this Beam b) =>
        string.IsNullOrEmpty(b.ModelName) ? Settings.AnalysisOptions.GenericBeamName(b.WidthClass) : b.ModelName;
}
