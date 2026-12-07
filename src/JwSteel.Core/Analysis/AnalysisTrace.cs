using System.Globalization;
using JwSteel.Core.Geometry;
using JwSteel.Core.Model;
using JwSteel.Core.Output;
using JwSteel.Jww;

namespace JwSteel.Core.Analysis;

// 解析の過程の表示（図面の縮図の上に、推定・試行・各ステップで識別した図形を重ねて見せる）のためのデータ。
// 解析のスレッドで作り、画面のスレッドへ渡すので、解析中のオブジェクトは持たず座標だけをコピーする。

/// <summary>
/// 矩形（図面座標）。X1～Y2 は外接する軸に平行な範囲。
/// 斜めの梁は Outline に実際の四隅（外形をたどる順）を持ち、表示と当たり判定はそちらを使う。
/// </summary>
public readonly record struct ShapeRect(double X1, double Y1, double X2, double Y2)
{
    /// <summary>斜めの矩形の四隅（軸に平行なら null）</summary>
    public ShapePoint[]? Outline { get; init; }

    /// <summary>外形の頂点（たどる順）</summary>
    public ShapePoint[] Corners => Outline ?? new[] { new ShapePoint(X1, Y1), new ShapePoint(X2, Y1), new ShapePoint(X2, Y2), new ShapePoint(X1, Y2) };

    public bool Contains(double x, double y, double tol)
    {
        if (!(x >= X1 - tol && x <= X2 + tol && y >= Y1 - tol && y <= Y2 + tol)) return false;
        if (Outline is not { Length: >= 3 } o) return true;
        // 凸多角形：どの辺から見ても同じ側（tol だけ外まで）
        double sign = 0;
        for (int i = 0; i < o.Length; i++)
        {
            ShapePoint a = o[i], b = o[(i + 1) % o.Length];
            double ex = b.X - a.X, ey = b.Y - a.Y, len = Math.Sqrt(ex * ex + ey * ey);
            if (len <= 0) continue;
            double d = (ex * (y - a.Y) - ey * (x - a.X)) / len;
            if (Math.Abs(d) <= tol) continue;
            if (sign == 0) sign = Math.Sign(d);
            else if (Math.Sign(d) != sign) return false;
        }
        return true;
    }

    public double Area
    {
        get
        {
            if (Outline is not { Length: >= 3 } o) return (X2 - X1) * (Y2 - Y1);
            double sum = 0;
            for (int i = 0; i < o.Length; i++)
            {
                ShapePoint a = o[i], b = o[(i + 1) % o.Length];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return Math.Abs(sum) / 2;
        }
    }
}

public readonly record struct ShapePoint(double X, double Y);

/// <summary>梁 1 本の情報（表示用）。長さ・幅は mm。</summary>
public sealed record BeamInfo(string Code, double LengthMm, int WidthMm, string Start, string End, bool IsChild, bool Horizontal,
                              bool MissingEndHole, bool DroppedGExtra, bool BraceBlocked, string DroppedAt)
{
    /// <summary>斜めの梁（穴は計算しない）</summary>
    public bool Inclined { get; init; }
    public bool NeedsCheck => DroppedGExtra || BraceBlocked || MissingEndHole || Inclined;
}

/// <summary>要確認・注意の 1 項目と対象の梁（<see cref="RecognizedShapes.Beams"/> の番号）</summary>
public sealed record ShapeWarning(string Kind, string Message, int[] Beams);

/// <summary>
/// 梁の芯々寸法 1 つ。Horizontal = 水平梁の寸法（A, B は X）、そうでなければ垂直梁の寸法（A, B は Y）。
/// High = 図の上側（水平）・右側（垂直）。Layer = 図から数えた段（0 が内側）。
/// </summary>
public sealed record DimensionSpan(bool Horizontal, bool High, int Layer, double A, double B, string Text);

/// <summary>1 回の解析（またはその途中）で識別できた図形。</summary>
public sealed class RecognizedShapes
{
    /// <summary>梁（切断後の子梁と、切断されていない梁）</summary>
    public List<ShapeRect> Beams { get; } = new();
    /// <summary>梁ごとの情報（Beams と同じ順・同じ数。推定の梁など情報が無いときは空）</summary>
    public List<BeamInfo> BeamInfos { get; } = new();
    /// <summary>梁の芯々（水平梁は X、垂直梁は Y）。BeamInfos と同じ順。</summary>
    public List<(double Start, double End)> BeamSpans { get; } = new();
    /// <summary>切断された元の梁</summary>
    public List<ShapeRect> ParentBeams { get; } = new();
    /// <summary>柱の箱（K 柱は 2 本と帯）</summary>
    public List<ShapeRect> Pillars { get; } = new();
    /// <summary>柱の本数（K 柱も 1 本）</summary>
    public int PillarCount { get; set; }
    /// <summary>切断の三角形</summary>
    public List<ShapePoint[]> Cuttings { get; } = new();
    /// <summary>下階柱の ×（2 本の線で 1 つ）</summary>
    public List<(ShapePoint A, ShapePoint B)> DownPillars { get; } = new();
    /// <summary>追加の穴の ×（2 本の線で 1 つ）</summary>
    public List<(ShapePoint A, ShapePoint B)> AddedHoles { get; } = new();
    /// <summary>連結（取付点から取付点まで）</summary>
    public List<(ShapePoint A, ShapePoint B)> Braces { get; } = new();
    public List<ShapeWarning> Warnings { get; } = new();
    /// <summary>梁の芯々寸法（最後のステップだけ）</summary>
    public List<DimensionSpan> Dimensions { get; } = new();

    public int CountOf(ColorRole role) => role switch
    {
        ColorRole.Beam => Beams.Count,
        ColorRole.Pillar => PillarCount,
        ColorRole.Cutting => Cuttings.Count,
        ColorRole.DownPillar => DownPillars.Count / 2,
        ColorRole.AddedHole => AddedHoles.Count / 2,
        ColorRole.Brace => Braces.Count,
        _ => 0,
    };

    private static ShapePoint P(Pt p) => new(p.X, p.Y);

    private static bool TryRect(RectShape s, out ShapeRect r)
    {
        r = default;
        var pts = new[] { s.TopLeft, s.TopRight, s.BottomLeft, s.BottomRight }.Where(p => p is not null).ToList();
        if (pts.Count < 2) return false;
        double x1 = pts.Min(p => p.X), x2 = pts.Max(p => p.X), y1 = pts.Min(p => p.Y), y2 = pts.Max(p => p.Y);
        if (!(x2 > x1 || y2 > y1) || double.IsNaN(x1 + x2 + y1 + y2) || double.IsInfinity(x1 + x2 + y1 + y2)) return false;
        r = new ShapeRect(x1, y1, x2, y2);
        if (s.Direction == BeamDirection.Inclined && pts.Count == 4)
            r = r with { Outline = new[] { P(s.TopLeft), P(s.TopRight), P(s.BottomRight), P(s.BottomLeft) } };
        return true;
    }

    /// <summary>推定で見つけた梁の矩形だけ。</summary>
    public static RecognizedShapes FromInference(ColorInference inference)
    {
        var s = new RecognizedShapes();
        foreach (var b in inference.Beams) s.Beams.Add(new ShapeRect(b.X1, b.Y1, b.X2, b.Y2));
        return s;
    }

    /// <summary>
    /// 解析中・解析後のモデルから取り出す。表示用なので、取り出せない分は飛ばす（解析の結果には影響しない）。
    /// final = 最後のステップ（寸法と要確認もまとめる）。
    /// </summary>
    public static RecognizedShapes? From(FloorModel m, bool final)
    {
        try
        {
            var s = new RecognizedShapes();
            double scale = m.Scale > 0 ? m.Scale : 1;
            var beams = (m.Beams.Count > 0 ? m.Beams.Where(b => !b.IsParent) : m.RawBeams).ToList();
            var blocked = new HashSet<Beam>(m.BraceShiftBlockedBeams, ReferenceEqualityComparer.Instance);
            List<int> gdrop = new(), missing = new(), braceBlocked = new(), inclined = new();
            var kept = new List<Beam>();
            foreach (var b in beams)
            {
                if (!TryRect(b, out var r)) continue;
                int i = s.Beams.Count;
                s.Beams.Add(r);
                kept.Add(b);
                bool g = final && b.HasDroppedGExtra, miss = final && b.IsAxisAligned && b.MissingEndHole, bb = blocked.Contains(b);
                double length = b.Length > 0 ? b.Length : Math.Max(r.X2 - r.X1, r.Y2 - r.Y1) * scale;
                s.BeamInfos.Add(new BeamInfo(b.Code ?? "", Math.Round(length), (int)Math.Round(b.SectionWidth),
                    b.StartKind.ToString(), b.EndKind.ToString(), b.IsCutChild, b.Direction != BeamDirection.Vertical, miss, g, bb,
                    g ? string.Join("/", b.DroppedGExtra.Select(x => Math.Round(x).ToString(CultureInfo.InvariantCulture))) : "")
                    { Inclined = !b.IsAxisAligned });
                s.BeamSpans.Add((Math.Min(b.StartCenter, b.EndCenter), Math.Max(b.StartCenter, b.EndCenter)));
                if (!b.IsAxisAligned) inclined.Add(i);
                if (g) gdrop.Add(i);
                if (miss) missing.Add(i);
                if (bb) braceBlocked.Add(i);
            }
            foreach (var b in m.ParentBeams)
                if (TryRect(b, out var r)) s.ParentBeams.Add(r);

            if (final && inclined.Count > 0)
                s.Warnings.Add(new ShapeWarning("要確認", $"斜めの梁 {inclined.Count} 本（外形と長さだけ識別。穴は計算していません）", inclined.ToArray()));
            if (gdrop.Count > 0)
                s.Warnings.Add(new ShapeWarning("要確認", $"G 端の追加穴を削除した梁 {gdrop.Count} 本（柱の穴と {m.Options.GExtraPillarMinGap}mm 未満）", gdrop.ToArray()));
            if (braceBlocked.Count > 0)
                s.Warnings.Add(new ShapeWarning("要確認", $"連結穴を柱の先へ移せなかった梁 {braceBlocked.Count} 本（移すと梁の範囲外）", braceBlocked.ToArray()));
            if (missing.Count > 0)
                s.Warnings.Add(new ShapeWarning("注意", $"終点の穴が見つからない梁 {missing.Count} 本（終点の加工は出力されません）", missing.ToArray()));

            double bw = s.Beams.Count == 0 ? 0 : s.Beams.Select(r => Math.Min(r.X2 - r.X1, r.Y2 - r.Y1)).OrderBy(x => x).ElementAt(s.Beams.Count / 2);
            s.PillarCount = m.Pillars.Count;
            foreach (var p in m.Pillars)
            {
                bool added = false;
                foreach (var block in p.Blocks)
                    if (TryRect(block, out var r)) { s.Pillars.Add(r); added = true; }
                if (added) continue;
                if (TryRect(p, out var pr)) { s.Pillars.Add(pr); continue; }
                // 箱が無い柱は、柱心に梁幅の正方形
                double half = Math.Max(bw, 1e-6) / 2;
                foreach (var c in new[] { p.PointA, p.PointB }.Where(c => c is not null).Distinct())
                    s.Pillars.Add(new ShapeRect(c.X - half, c.Y - half, c.X + half, c.Y + half));
            }

            foreach (var c in m.CutMarks)
                if (c.Points.Count >= 3) s.Cuttings.Add(c.Points.Select(P).ToArray());
            foreach (var d in m.DownPillars)
            {
                if (d.Line1 is null || d.Line2 is null) continue;
                s.DownPillars.Add((P(d.Line1.A), P(d.Line1.B)));
                s.DownPillars.Add((P(d.Line2.A), P(d.Line2.B)));
            }
            foreach (var a in m.AddedHoles)
            {
                if (a.Line1 is null || a.Line2 is null) continue;
                s.AddedHoles.Add((P(a.Line1.A), P(a.Line1.B)));
                s.AddedHoles.Add((P(a.Line2.A), P(a.Line2.B)));
            }
            foreach (var br in m.Braces)
                if (br.Start?.Point is not null && br.End?.Point is not null) s.Braces.Add((P(br.Start.Point), P(br.End.Point)));

            if (final && m.Beams.Count > 0)
            {
                string Text(double a, double b) => Math.Round(Math.Abs(b - a) * scale, 0).ToString("#,0", CultureInfo.InvariantCulture);
                foreach (var (dir, horizontal) in new[] { (BeamDirection.Horizontal, true), (BeamDirection.Vertical, false) })
                {
                    var (high, low) = FloorDrawing.SplitLayers(kept, dir, scale);
                    for (int i = 0; i < high.Count; i++)
                        foreach (var (a, b) in high[i].Spans) s.Dimensions.Add(new DimensionSpan(horizontal, true, i, a, b, Text(a, b)));
                    for (int i = 0; i < low.Count; i++)
                        foreach (var (a, b) in low[i].Spans) s.Dimensions.Add(new DimensionSpan(horizontal, false, i, a, b, Text(a, b)));
                }
            }
            return s;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>図面の縮図に使う図形（線・ソリッド・文字の位置と線色）。ブロック図形は展開する。</summary>
public sealed class PreviewGeometry
{
    public readonly record struct Line(double X1, double Y1, double X2, double Y2, int Color);
    public readonly record struct Solid(ShapePoint[] Points, int Color);
    public readonly record struct TextAt(double X, double Y, int Color);

    public List<Line> Lines { get; } = new();
    public List<Solid> Solids { get; } = new();
    public List<TextAt> Texts { get; } = new();

    public static PreviewGeometry From(JwwDocument doc)
    {
        var g = new PreviewGeometry();
        var defs = doc.BlockDefs.GroupBy(d => d.Number).ToDictionary(x => x.Key, x => x.First().Entities);
        foreach (var e in doc.Entities) g.Add(e, defs, (x, y) => new ShapePoint(x, y), 0);
        return g;
    }

    private static bool Ok(ShapePoint p) => !double.IsNaN(p.X + p.Y) && !double.IsInfinity(p.X + p.Y);

    private void Add(JwwEntity e, Dictionary<uint, List<JwwEntity>> defs, Func<double, double, ShapePoint> tf, int depth)
    {
        switch (e)
        {
            case JwwLine l:
            {
                var a = tf(l.X1, l.Y1);
                var b = tf(l.X2, l.Y2);
                if (Ok(a) && Ok(b)) Lines.Add(new Line(a.X, a.Y, b.X, b.Y, l.PenColor));
                break;
            }
            case JwwSolid s:
            {
                var pts = new List<ShapePoint> { tf(s.StartX, s.StartY), tf(s.EndX, s.EndY), tf(s.P2X, s.P2Y) };
                if (s.P2X != s.P3X || s.P2Y != s.P3Y) pts.Add(tf(s.P3X, s.P3Y));
                if (pts.All(Ok)) Solids.Add(new Solid(pts.ToArray(), s.PenColor));
                break;
            }
            case JwwText t:
            {
                var p = tf(t.X1, t.Y1);
                if (Ok(p)) Texts.Add(new TextAt(p.X, p.Y, t.PenColor));
                break;
            }
            case JwwBlockRef b:
            {
                if (depth > 8 || !defs.TryGetValue(b.Number, out var items)) break;
                double cos = Math.Cos(b.Rotation), sin = Math.Sin(b.Rotation);
                foreach (var it in items)
                    Add(it, defs, (x, y) => tf((x * cos - y * sin) * b.ScaleX + b.X, (x * sin + y * cos) * b.ScaleY + b.Y), depth + 1);
                break;
            }
        }
    }

    /// <summary>
    /// 図形の範囲（端の 0.5% ずつを外れ値として除く）。隅に離れた図形（基準点・凡例など）が 1 つあるだけで
    /// 縮図が片隅に小さく描かれないようにする。図形が無ければ null。
    /// </summary>
    public (double MinX, double MinY, double MaxX, double MaxY)? Bounds()
    {
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var l in Lines) { xs.Add(l.X1); xs.Add(l.X2); ys.Add(l.Y1); ys.Add(l.Y2); }
        foreach (var s in Solids) foreach (var p in s.Points) { xs.Add(p.X); ys.Add(p.Y); }
        if (xs.Count == 0) return null;
        xs.Sort();
        ys.Sort();
        int lo = xs.Count < 400 ? 0 : (int)(xs.Count * 0.005), hi = xs.Count - 1 - lo;
        if (xs[hi] - xs[lo] <= 0 && ys[hi] - ys[lo] <= 0) { lo = 0; hi = xs.Count - 1; }
        return (xs[lo], ys[lo], xs[hi], ys[hi]);
    }
}

public enum AnalysisPhase { Read, Infer, Trial, Parse }

public enum AnalysisEventKind
{
    /// <summary>説明だけ</summary>
    Info,
    /// <summary>この色を試している</summary>
    Trying,
    /// <summary>試した結果（Shapes にその設定で識別できた図形）</summary>
    Result,
    /// <summary>この役割にこの色を採用した（推定 / 試行）</summary>
    Adopted,
    /// <summary>この役割は見つからない・未設定のまま</summary>
    NotFound,
    /// <summary>決まった設定での解析の手順を始める（Steps に手順の名前）</summary>
    ParseBegin,
    /// <summary>この図面の解析が終わった（Success）</summary>
    Finished,
}

/// <summary>解析の過程の出来事 1 件。Message は記録に出す文（空なら出さない）。</summary>
public sealed record AnalysisEvent(AnalysisPhase Phase, AnalysisEventKind Kind, string Message)
{
    public ColorRole? Role { get; init; }
    /// <summary>線色番号（-1 = なし）</summary>
    public int Color { get; init; } = -1;
    /// <summary>色と描き方の表示（"lc3/線" など）</summary>
    public string Label { get; init; } = "";
    public PreviewGeometry? Drawing { get; init; }
    public RecognizedShapes? Shapes { get; init; }
    public IReadOnlyList<string>? Steps { get; init; }
    public bool Success { get; init; }

    public static AnalysisEvent Info(AnalysisPhase phase, string message) => new(phase, AnalysisEventKind.Info, message);

    public static AnalysisEvent DrawingRead(PreviewGeometry d) =>
        new(AnalysisPhase.Read, AnalysisEventKind.Info, $"図面を読み込みました（線 {d.Lines.Count}・ソリッド {d.Solids.Count}・文字 {d.Texts.Count}）") { Drawing = d };

    public static AnalysisEvent ParseBegin(IReadOnlyList<string> steps, string message = "") =>
        new(AnalysisPhase.Parse, AnalysisEventKind.ParseBegin, message) { Steps = steps };

    public static AnalysisEvent Finished(bool success, string message) =>
        new(AnalysisPhase.Parse, AnalysisEventKind.Finished, message) { Success = success };
}

/// <summary>解析の 1 ステップの記録（試行で採用した解析の手順を後から見せるため）</summary>
public sealed record StepRecord(string Name, long ElapsedMs, string? Summary, RecognizedShapes? Shapes);

/// <summary>ステップを記録するだけの報告先（試行の解析に使う）。</summary>
internal sealed class StepRecorder : IAnalysisReporter
{
    private RecognizedShapes? _pending;
    public List<StepRecord> Steps { get; } = new();
    public bool WantsShapes { get; init; }

    public void Message(string text) { }
    public void StepStarted(string name, int index, int total) => _pending = null;
    public void StepShapes(string name, RecognizedShapes shapes) => _pending = shapes;
    public void StepFinished(string name, int index, int total, long elapsedMs, string? summary)
    {
        Steps.Add(new StepRecord(name, elapsedMs, summary, _pending));
        _pending = null;
    }
}
