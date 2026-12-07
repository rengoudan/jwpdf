using JwSteel.Jww;

namespace JwSteel.Core.Analysis;

/// <summary>色を割り当てる役割</summary>
public enum ColorRole { Beam, Pillar, Cutting, DownPillar, Brace, PillarText, AddedHole }

public static class ColorRoleNames
{
    public static string Name(this ColorRole r) => r switch
    {
        ColorRole.Beam => "梁",
        ColorRole.Pillar => "柱",
        ColorRole.Cutting => "切断",
        ColorRole.DownPillar => "下階柱",
        ColorRole.Brace => "連結",
        ColorRole.PillarText => "柱符号",
        _ => "追加の穴",
    };
}

/// <summary>推定結果 1 件。Color = -1 は「見つからない」。</summary>
public sealed record InferredRole(ColorRole Role, int Color, double Score, double Runner, string Evidence, DrawingMethod? Method = null, double Purity = 1)
{
    /// <summary>確信度（0～1）：次点との差 × 純度</summary>
    public double Confidence => Color < 0 || Score <= 0 ? 0 : (1 - Runner / Score) * Math.Min(1, Purity * 2);
}

public sealed record InferenceCandidate(int Color, DrawingMethod? Method, double Score, string Evidence);

/// <summary>
/// 図面の図形の形から、梁・柱・切断・下階柱・連結・柱符号・追加の穴に使われている線色を推定する。
/// 梁 = 細長い矩形がいちばん多い色、柱 = 梁の上の小さな正方形、切断 = 梁の上の三角形、
/// 下階柱 = 梁の上の ×、連結 = 両端が梁の上にある長い斜線。
/// </summary>
public sealed class ColorInference
{
    public const int MinColor = 0, MaxColor = 14, MaxCandidates = 3;

    private readonly record struct P(double X, double Y)
    {
        public static P operator -(P a, P b) => new(a.X - b.X, a.Y - b.Y);
        public double Len => Math.Sqrt(X * X + Y * Y);
    }

    private sealed record Segment(P A, P B, int Color)
    {
        public double Len => (B - A).Len;
        public bool IsH => Math.Abs(A.Y - B.Y) < 1e-6 * Math.Max(1, Len) + 1e-6;
        public bool IsV => Math.Abs(A.X - B.X) < 1e-6 * Math.Max(1, Len) + 1e-6;
        public P Mid => new((A.X + B.X) / 2, (A.Y + B.Y) / 2);
    }

    private sealed record Solid(P[] Pts, int Color)
    {
        public P[] Distinct()
        {
            var r = new List<P>();
            foreach (var p in Pts) if (!r.Any(q => (q - p).Len < 1e-6)) r.Add(p);
            return r.ToArray();
        }
        public bool IsTriangle => Distinct().Length == 3;
        public double MinX => Pts.Min(p => p.X);
        public double MaxX => Pts.Max(p => p.X);
        public double MinY => Pts.Min(p => p.Y);
        public double MaxY => Pts.Max(p => p.Y);
        public double Size => Math.Max(MaxX - MinX, MaxY - MinY);
        public P Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);
    }

    private sealed record Label(P At, string Text, int Color);

    /// <summary>推定した梁の矩形（画面のプレビュー用）</summary>
    public readonly record struct BeamRect(double X1, double Y1, double X2, double Y2, bool Horizontal)
    {
        public double W => Horizontal ? Y2 - Y1 : X2 - X1;
        public double L => Horizontal ? X2 - X1 : Y2 - Y1;
        internal bool Contains(double x, double y, double tol) => x >= X1 - tol && x <= X2 + tol && y >= Y1 - tol && y <= Y2 + tol;
    }

    private readonly List<Segment> _lines = new();
    private readonly List<Solid> _solids = new();
    private readonly List<Label> _texts = new();
    private readonly double _s;

    public double Scale { get; }
    public List<BeamRect> Beams { get; private set; } = new();
    public List<(double X, double Y)> PillarCenters { get; private set; } = new();
    public List<InferredRole> Roles { get; } = new();
    public Dictionary<ColorRole, List<InferenceCandidate>> Candidates { get; } = new();
    private readonly Dictionary<ColorRole, Dictionary<int, double>> _support = new();
    private readonly Dictionary<ColorRole, Dictionary<int, double>> _purity = new();

    public InferredRole? this[ColorRole role] => Roles.FirstOrDefault(r => r.Role == role);

    /// <summary>その色に、役割の形をした図形がどれだけあるか</summary>
    public double SupportOf(ColorRole role, int color) =>
        _support.TryGetValue(role, out var d) && d.TryGetValue(color, out var v) ? v : 0;

    /// <summary>その色の図形のうち、役割の条件（梁の上にある等）を満たす割合</summary>
    public double PurityOf(ColorRole role, int color) =>
        role == ColorRole.Beam ? 1 : _purity.TryGetValue(role, out var d) && d.TryGetValue(color, out var v) ? v : 0;

    /// <summary>色ごとの図形数（線 + ソリッド、または文字）</summary>
    public int CountOf(int color, bool texts = false) =>
        texts ? _texts.Count(m => m.Color == color) : _lines.Count(s => s.Color == color) + _solids.Count(s => s.Color == color);

    public IEnumerable<int> UsedColors => _lines.Select(s => s.Color).Concat(_solids.Select(s => s.Color)).Distinct().OrderBy(c => c);

    private ColorInference(JwwDocument doc)
    {
        Scale = doc.Scale <= 0 ? 100 : doc.Scale;
        _s = 1.0 / Scale;
        var defs = doc.BlockDefs.GroupBy(d => d.Number).ToDictionary(g => g.Key, g => g.First().Entities);
        foreach (var e in doc.Entities) Add(e, defs, p => p, 0);
    }

    public static ColorInference Infer(string path) => Infer(JwwDocument.Load(path));

    public static ColorInference Infer(JwwDocument doc)
    {
        var inf = new ColorInference(doc);
        inf.Run();
        return inf;
    }

    private void Add(JwwEntity x, Dictionary<uint, List<JwwEntity>> defs, Func<P, P> tf, int depth)
    {
        switch (x)
        {
            case JwwLine s:
                _lines.Add(new Segment(tf(new P(s.X1, s.Y1)), tf(new P(s.X2, s.Y2)), s.PenColor));
                break;
            case JwwSolid s:
                _solids.Add(new Solid(new[] { new P(s.StartX, s.StartY), new P(s.EndX, s.EndY), new P(s.P2X, s.P2Y), new P(s.P3X, s.P3Y) }.Select(tf).ToArray(), s.PenColor));
                break;
            case JwwText m:
                _texts.Add(new Label(tf(new P(m.X1, m.Y1)), m.Text ?? "", m.PenColor));
                break;
            case JwwBlockRef b:
                if (depth > 8 || !defs.TryGetValue(b.Number, out var items)) break;
                double cos = Math.Cos(b.Rotation), sin = Math.Sin(b.Rotation);
                double sx = b.ScaleX, sy = b.ScaleY, ox = b.X, oy = b.Y;
                Func<P, P> local = p => tf(new P((p.X * cos - p.Y * sin) * sx + ox, (p.X * sin + p.Y * cos) * sy + oy));
                foreach (var it in items) Add(it, defs, local, depth + 1);
                break;
        }
    }

    private double Real(double mm) => mm * _s;

    private void AddSupport(ColorRole role, int color, double v)
    {
        if (!_support.TryGetValue(role, out var d)) _support[role] = d = new();
        d[color] = d.GetValueOrDefault(color) + v;
    }

    private void SetPurity(ColorRole role, int color, double v)
    {
        if (!_purity.TryGetValue(role, out var d)) _purity[role] = d = new();
        d[color] = v;
    }

    private static double Purity(int on, int total) => total <= 0 ? 0 : Math.Min(1, on / (double)total);

    private void AddCandidates(ColorRole role, IEnumerable<InferenceCandidate> cands) =>
        Candidates[role] = cands.Where(c => c.Score > 0).OrderByDescending(c => c.Score)
            .DistinctBy(c => (c.Color, c.Method)).Take(MaxCandidates).ToList();

    private static double Pct(IEnumerable<double> xs, double p)
    {
        var a = xs.OrderBy(x => x).ToArray();
        return a.Length == 0 ? 0 : a[(int)Math.Min(a.Length - 1, Math.Floor(p * a.Length))];
    }

    private static double Median(IEnumerable<double> xs) => Pct(xs, 0.5);

    // ------------------------------------------------------------------ 形の検出

    private static List<(double c, double a, double b)> Merge(IEnumerable<(double c, double a, double b)> segs, double eps)
    {
        var res = new List<(double c, double a, double b)>();
        foreach (var g in segs.GroupBy(s => Math.Round(s.c / eps)))
        {
            var list = g.OrderBy(s => s.a).ToList();
            var cur = list[0];
            foreach (var s in list.Skip(1))
            {
                if (s.a <= cur.b + eps) cur.b = Math.Max(cur.b, s.b);
                else { res.Add(cur); cur = s; }
            }
            res.Add(cur);
        }
        return res;
    }

    /// <summary>平行な 2 本の長い線の組（幅 50～400mm）を細長い矩形として拾う。</summary>
    private List<BeamRect> FindThinRects(IEnumerable<Segment> lines)
    {
        const double eps = 1e-3;
        double wMin = Real(50), wMax = Real(400);
        var res = new List<BeamRect>();
        var all = lines.ToList();
        foreach (bool horizontal in new[] { true, false })
        {
            var merged = Merge(all.Where(s => horizontal ? s.IsH && !s.IsV : s.IsV && !s.IsH)
                    .Select(s => horizontal
                        ? (s.A.Y, Math.Min(s.A.X, s.B.X), Math.Max(s.A.X, s.B.X))
                        : (s.A.X, Math.Min(s.A.Y, s.B.Y), Math.Max(s.A.Y, s.B.Y))), eps)
                .Where(l => l.b - l.a > wMin * 3).OrderBy(l => l.c).ToList();
            for (int i = 0; i < merged.Count; i++)
            {
                var a = merged[i];
                (double c, double a, double b)? best = null;
                double bestGap = double.MaxValue;
                for (int j = i + 1; j < merged.Count && merged[j].c - a.c <= wMax; j++)
                {
                    var b = merged[j];
                    double gap = b.c - a.c;
                    if (gap < wMin) continue;
                    double lo = Math.Max(a.a, b.a), hi = Math.Min(a.b, b.b);
                    if (hi - lo < gap * 4) continue;
                    if (gap < bestGap) { bestGap = gap; best = b; }
                }
                if (best is { } m)
                {
                    double lo = Math.Max(a.a, m.a), hi = Math.Min(a.b, m.b);
                    res.Add(horizontal ? new BeamRect(lo, a.c, hi, m.c, true) : new BeamRect(a.c, lo, m.c, hi, false));
                }
            }
        }
        return res;
    }

    private static (long, long) Cell(P p, double size) => ((long)Math.Floor(p.X / size), (long)Math.Floor(p.Y / size));

    private static Dictionary<(long, long), List<int>> Grid(IReadOnlyList<P> pts, double size)
    {
        var g = new Dictionary<(long, long), List<int>>();
        for (int i = 0; i < pts.Count; i++)
        {
            var k = Cell(pts[i], size);
            if (!g.TryGetValue(k, out var l)) g[k] = l = new List<int>();
            l.Add(i);
        }
        return g;
    }

    private static IEnumerable<int> Near(Dictionary<(long, long), List<int>> g, P p, double size)
    {
        var (cx, cy) = Cell(p, size);
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                if (g.TryGetValue((cx + dx, cy + dy), out var l))
                    foreach (var i in l) yield return i;
    }

    private static bool ProperlyCross(Segment a, Segment b)
    {
        static double Cr(P o, P p, P q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
        double tol = 1e-9 * Math.Max(1, a.Len * b.Len);
        double d1 = Cr(a.A, a.B, b.A), d2 = Cr(a.A, a.B, b.B), d3 = Cr(b.A, b.B, a.A), d4 = Cr(b.A, b.B, a.B);
        return ((d1 > tol && d2 < -tol) || (d1 < -tol && d2 > tol)) && ((d3 > tol && d4 < -tol) || (d3 < -tol && d4 > tol));
    }

    private static bool IsSquareish(double w, double h) => w > 0 && h > 0 && Math.Max(w, h) / Math.Min(w, h) <= 1.6;

    /// <summary>正方形のソリッド（四角 1 枚、または三角 2 枚の組）の中心。組にならなかった三角形は leftover。</summary>
    private List<P> SquaresFromSolids(List<Solid> sols, out List<Solid> leftover)
    {
        var centers = new List<P>();
        var tris = new List<Solid>();
        foreach (var s in sols)
        {
            if (s.IsTriangle) tris.Add(s);
            else if (IsSquareish(s.MaxX - s.MinX, s.MaxY - s.MinY)) centers.Add(s.Center);
        }
        var used = new bool[tris.Count];
        double eps = Real(5), cell = Real(100);
        var grid = Grid(tris.Select(t => t.Center).ToList(), cell);
        for (int i = 0; i < tris.Count; i++)
        {
            if (used[i]) continue;
            foreach (var j in Near(grid, tris[i].Center, cell))
            {
                if (j <= i || used[j]) continue;
                var a = tris[i];
                var b = tris[j];
                double x1 = Math.Min(a.MinX, b.MinX), x2 = Math.Max(a.MaxX, b.MaxX), y1 = Math.Min(a.MinY, b.MinY), y2 = Math.Max(a.MaxY, b.MaxY);
                if (Math.Abs((x2 - x1) - (a.MaxX - a.MinX)) > eps || Math.Abs((y2 - y1) - (a.MaxY - a.MinY)) > eps) continue;
                if (Math.Abs((x2 - x1) - (b.MaxX - b.MinX)) > eps || Math.Abs((y2 - y1) - (b.MaxY - b.MinY)) > eps) continue;
                var bd = b.Distinct();
                int shared = a.Distinct().Count(p => bd.Any(q => (p - q).Len < eps));
                if (shared != 2 || !IsSquareish(x2 - x1, y2 - y1)) continue;
                used[i] = used[j] = true;
                centers.Add(new P((x1 + x2) / 2, (y1 + y2) / 2));
                break;
            }
        }
        leftover = tris.Where((t, i) => !used[i]).ToList();
        return centers;
    }

    /// <summary>4 本の線で囲まれた正方形の中心。dropCrossed = 他の線と交差している線（× など）を除く。</summary>
    private List<P> SquaresFromLines(List<Segment> lines, bool dropCrossed = false)
    {
        double eps = Real(5), cell = Real(1200);
        if (dropCrossed)
        {
            var grid = Grid(lines.Select(s => s.Mid).ToList(), cell);
            var crossed = new bool[lines.Count];
            for (int i = 0; i < lines.Count; i++)
                foreach (var j in Near(grid, lines[i].Mid, cell))
                    if (j > i && ProperlyCross(lines[i], lines[j])) crossed[i] = crossed[j] = true;
            lines = lines.Where((s, i) => !crossed[i]).ToList();
        }
        var hs = lines.Where(s => s.IsH && !s.IsV).Select(s => (y: s.A.Y, x1: Math.Min(s.A.X, s.B.X), x2: Math.Max(s.A.X, s.B.X))).ToList();
        var vs = lines.Where(s => s.IsV && !s.IsH).Select(s => (x: s.A.X, y1: Math.Min(s.A.Y, s.B.Y), y2: Math.Max(s.A.Y, s.B.Y))).ToList();
        var vGrid = Grid(vs.Select(v => new P(v.x, v.y1)).ToList(), cell);
        var res = new HashSet<P>();
        foreach (var g in hs.GroupBy(h => (Math.Round(h.x1 / eps), Math.Round(h.x2 / eps))))
        {
            var list = g.OrderBy(h => h.y).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    var a = list[i];
                    var b = list[j];
                    double w = a.x2 - a.x1, h = b.y - a.y;
                    if (h > w * 1.6) break;
                    if (h < eps || !IsSquareish(w, h)) continue;
                    bool Side(double x) => Near(vGrid, new P(x, a.y), cell)
                        .Any(k => Math.Abs(vs[k].x - x) < eps && vs[k].y1 <= a.y + eps && vs[k].y2 >= b.y - eps);
                    if (Side(a.x1) && Side(a.x2)) res.Add(new P(Math.Round((a.x1 + a.x2) / 2, 4), Math.Round((a.y + b.y) / 2, 4)));
                }
            }
        }
        return res.ToList();
    }

    /// <summary>3 本の線でできた三角形（重心と大きさ）。</summary>
    private List<(P c, double size)> TrianglesFromLines(List<Segment> lines)
    {
        double eps = Real(5);
        bool Same(P a, P b) => (a - b).Len < eps;
        var ends = new List<P>();
        var owner = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            ends.Add(lines[i].A); owner.Add(i);
            ends.Add(lines[i].B); owner.Add(i);
        }
        var grid = Grid(ends, eps * 2);
        IEnumerable<int> Touching(P p) => Near(grid, p, eps * 2).Where(e => Same(ends[e], p)).Select(e => owner[e]).Distinct();
        var res = new Dictionary<P, double>();
        for (int i = 0; i < lines.Count; i++)
        {
            var a = lines[i];
            if (a.Len < eps) continue;
            foreach (var sp in new[] { a.A, a.B })
            {
                P ea = Same(a.A, sp) ? a.B : a.A;
                foreach (var j in Touching(sp))
                {
                    if (j <= i) continue;
                    var b = lines[j];
                    P eb = Same(b.A, sp) ? b.B : b.A;
                    if (Same(ea, eb)) continue;
                    if (!Touching(ea).Any(k => k != i && k != j && (Same(lines[k].A, eb) || Same(lines[k].B, eb)))) continue;
                    var c = new P(Math.Round((sp.X + ea.X + eb.X) / 3, 3), Math.Round((sp.Y + ea.Y + eb.Y) / 3, 3));
                    double size = Math.Max(Math.Max(sp.X, Math.Max(ea.X, eb.X)) - Math.Min(sp.X, Math.Min(ea.X, eb.X)),
                                           Math.Max(sp.Y, Math.Max(ea.Y, eb.Y)) - Math.Min(sp.Y, Math.Min(ea.Y, eb.Y)));
                    res[c] = size;
                }
            }
        }
        return res.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>ほぼ直交して中点が重なる 2 本の斜線（×）の中心。</summary>
    private List<P> Crosses(List<Segment> diag)
    {
        var res = new List<P>();
        var used = new bool[diag.Count];
        double cell = Real(150);
        var grid = Grid(diag.Select(d => d.Mid).ToList(), cell);
        for (int i = 0; i < diag.Count; i++)
        {
            if (used[i]) continue;
            foreach (var j in Near(grid, diag[i].Mid, cell))
            {
                if (j <= i || used[j]) continue;
                var a = diag[i];
                var b = diag[j];
                if ((a.Mid - b.Mid).Len > a.Len * 0.15) continue;
                if (Math.Abs(a.Len - b.Len) > Math.Max(a.Len, b.Len) * 0.2) continue;
                var da = a.B - a.A;
                var db = b.B - b.A;
                double cos = Math.Abs((da.X * db.X + da.Y * db.Y) / (a.Len * b.Len));
                if (cos > 0.5) continue;
                used[i] = used[j] = true;
                res.Add(a.Mid);
                break;
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ 推定

    private void Run()
    {
        var colors = _lines.Select(s => s.Color).Concat(_solids.Select(s => s.Color)).Distinct()
            .Where(c => c >= MinColor && c <= MaxColor).OrderBy(c => c).ToList();

        // 梁
        var beamCand = colors.Select(c =>
        {
            var rects = FindThinRects(_lines.Where(s => s.Color == c));
            double total = rects.Sum(r => r.L);
            var groups = rects.GroupBy(r => Math.Round(r.W / Real(25))).OrderByDescending(g => g.Count()).ToList();
            double modeShare = rects.Count == 0 ? 0 : groups[0].Count() / (double)rects.Count;
            double modeW = rects.Count == 0 ? 0 : groups[0].Average(r => r.W) / _s;
            double widthPrior = modeW is >= 75 and <= 200 ? 1 : 0.2;
            return (c, rects, score: total * modeShare * widthPrior, prior: widthPrior);
        }).OrderByDescending(x => x.score).ToList();
        foreach (var b in beamCand) AddSupport(ColorRole.Beam, b.c, b.prior >= 1 ? b.rects.Count : 0);
        AddCandidates(ColorRole.Beam, beamCand.Where(b => b.prior >= 1 && b.rects.Count >= 2)
            .Select(b => new InferenceCandidate(b.c, null, b.score, $"矩形 {b.rects.Count} 個")));
        if (beamCand.Count == 0 || beamCand[0].score <= 0)
        {
            Roles.Add(new InferredRole(ColorRole.Beam, -1, 0, 0, "細長い矩形なし"));
            return;
        }
        var beam = beamCand[0];
        Beams = beam.rects;
        Roles.Add(new InferredRole(ColorRole.Beam, beam.c, beam.score, beamCand.Skip(1).Select(x => x.score).FirstOrDefault(),
            $"矩形 {Beams.Count} 個、幅 ≈ {Median(Beams.Select(r => r.W)) / _s:0}mm"));

        double bw = Median(Beams.Select(r => r.W));
        double tol = bw * 0.6;
        bool OnBeam(P p) => Beams.Any(r => r.Contains(p.X, p.Y, tol));
        bool TouchesBeam(P p, double size) => Beams.Any(r => r.Contains(p.X, p.Y, tol + size));

        // 柱
        var pillarCand = new List<(int c, double score, int raw, string ev, DrawingMethod method, List<P> centers)>();
        var pillarTrials = new List<InferenceCandidate>();
        foreach (var c in colors.Where(c => c != beam.c))
        {
            var sol = _solids.Where(s => s.Color == c && s.Size <= Real(1200) && s.Size >= Real(30)).ToList();
            var solidAll = SquaresFromSolids(sol, out _);
            var lineAll = SquaresFromLines(_lines.Where(s => s.Color == c && s.Len <= Real(1200)).ToList(), dropCrossed: true);
            var solidSq = solidAll.Where(OnBeam).ToList();
            var lineSq = lineAll.Where(OnBeam).ToList();
            int rawP = lineSq.Count + solidSq.Count;
            double purP = Purity(rawP, lineAll.Count + solidAll.Count);
            SetPurity(ColorRole.Pillar, c, purP);
            double wP = rawP * purP;
            string purEv = purP < 1 ? $"（梁上 {rawP}/{lineAll.Count + solidAll.Count}）" : "";
            var unfilled = lineSq.Where(p => !solidSq.Any(q => (q - p).Len < Real(30))).ToList();
            AddSupport(ColorRole.Pillar, c, rawP);
            int xBoxes = Crosses(_lines.Where(s => s.Color == c && !s.IsH && !s.IsV && s.Len <= Real(1700)).ToList())
                .Count(x => solidSq.Concat(lineSq).Any(q => (q - x).Len < Real(30)));
            if (unfilled.Count >= 2)
                pillarCand.Add((c, wP, rawP, $"梁上の線の正方形 {lineSq.Count}（塗りなし {unfilled.Count}）・ソリッドの正方形 {solidSq.Count}{purEv}", DrawingMethod.Line, lineSq));
            else if (xBoxes > 0 && lineSq.Count >= 2)
                pillarCand.Add((c, wP, rawP, $"梁上の正方形 {solidSq.Count}、× と重なる位置 {xBoxes}、対角線なしの線の正方形 {lineSq.Count}{purEv}", DrawingMethod.Line, lineSq));
            else if (solidSq.Count > 0)
                pillarCand.Add((c, wP, rawP, $"梁上のソリッドの正方形 {solidSq.Count}{purEv}", DrawingMethod.Shape, solidSq));
            if (lineSq.Count > 0) pillarTrials.Add(new InferenceCandidate(c, DrawingMethod.Line, wP, $"梁上の線の正方形 {lineSq.Count}・ソリッドの正方形 {solidSq.Count}・× {xBoxes}{purEv}"));
            if (solidSq.Count > 0) pillarTrials.Add(new InferenceCandidate(c, DrawingMethod.Shape, wP, $"梁上のソリッドの正方形 {solidSq.Count}・線の正方形 {lineSq.Count}・× {xBoxes}{purEv}"));
        }
        AddCandidates(ColorRole.Pillar, pillarTrials);
        pillarCand = pillarCand.OrderByDescending(p => p.score).ToList();
        int pillarColor = -1;
        var pillarPts = new List<P>();
        if (pillarCand.Count > 0 && pillarCand[0].raw >= 2)
        {
            var p = pillarCand[0];
            pillarColor = p.c;
            pillarPts = p.centers;
            PillarCenters = p.centers.Select(q => (q.X, q.Y)).ToList();
            Roles.Add(new InferredRole(ColorRole.Pillar, p.c, p.score, pillarCand.Skip(1).Select(x => x.score).DefaultIfEmpty(0).Max(), p.ev, p.method, PurityOf(ColorRole.Pillar, p.c)));
        }
        else Roles.Add(new InferredRole(ColorRole.Pillar, -1, 0, 0, "梁上の小さな正方形なし"));

        // 切断
        var cutCand = new List<(int c, double score, string ev, DrawingMethod method)>();
        foreach (var c in colors)
        {
            var all = _solids.Where(s => s.Color == c).ToList();
            var sol = all.Where(s => s.Size >= Real(150) && s.Size <= Real(800)).ToList();
            SquaresFromSolids(sol, out var tris);
            var isolated = tris.Where(t => !all.Any(o => !ReferenceEquals(o, t) && o.Pts.Any(p => t.Pts.Any(q => (p - q).Len < Real(5))))).ToList();
            int n = isolated.Count(t => TouchesBeam(t.Center, t.Size));
            AddSupport(ColorRole.Cutting, c, n);
            double purS = Purity(n, isolated.Count);
            if (n > 0) cutCand.Add((c, n * purS, $"梁上の単独三角形ソリッド {n}（単独 {isolated.Count}・候補 {tris.Count}）", DrawingMethod.Shape));
            var lineTris = TrianglesFromLines(_lines.Where(s => s.Color == c && s.Len <= Real(1100)).ToList())
                .Where(t => t.size >= Real(150) && t.size <= Real(800)).ToList();
            int nl = lineTris.Count(t => TouchesBeam(t.c, t.size));
            double purL = Purity(nl, lineTris.Count);
            if (c != beam.c) AddSupport(ColorRole.Cutting, c, nl);
            if (nl > 0 && c != beam.c) cutCand.Add((c, nl * purL, $"梁上の 3 本線の三角形 {nl}/{lineTris.Count}", DrawingMethod.Line));
            SetPurity(ColorRole.Cutting, c, Math.Max(n > 0 ? purS : 0, nl > 0 && c != beam.c ? purL : 0));
        }
        cutCand = cutCand.OrderByDescending(x => x.score).ToList();
        AddCandidates(ColorRole.Cutting, cutCand.Select(x => new InferenceCandidate(x.c, x.method, x.score, x.ev)));
        if (cutCand.Count > 0)
        {
            var x = cutCand[0];
            Roles.Add(new InferredRole(ColorRole.Cutting, x.c, x.score, cutCand.Where(y => y.c != x.c).Select(y => y.score).DefaultIfEmpty(0).Max(), x.ev, x.method, PurityOf(ColorRole.Cutting, x.c)));
        }
        else Roles.Add(new InferredRole(ColorRole.Cutting, -1, 0, 0, "梁上の三角形なし"));

        // 下階柱・追加の穴（×）
        double ctol = Math.Max(bw * 0.03, Real(2));
        bool OnCenter(P p) => Beams.Any(r => r.Contains(p.X, p.Y, tol) &&
            Math.Abs(r.Horizontal ? p.Y - (r.Y1 + r.Y2) / 2 : p.X - (r.X1 + r.X2) / 2) <= ctol);
        var crossInfo = colors.Where(c => c != beam.c && c != pillarColor).Select(c =>
        {
            var crosses = Crosses(_lines.Where(s => s.Color == c && !s.IsH && !s.IsV && s.Len <= Real(800)).ToList());
            int on = crosses.Count(OnBeam);
            AddSupport(ColorRole.DownPillar, c, on);
            double pur = Purity(on, crosses.Count);
            SetPurity(ColorRole.DownPillar, c, pur);
            return (c, score: on * pur, on, total: crosses.Count, center: crosses.Count(OnCenter));
        }).ToList();
        var crossCand = crossInfo.Where(x => x.on > 0).OrderByDescending(x => x.score).ToList();
        AddCandidates(ColorRole.DownPillar, crossCand.Select(x => new InferenceCandidate(x.c, null, x.score, $"梁上の × {x.on}（全 × {x.total}）")));
        var centerGroups = crossInfo.Where(x => x.center > 0).OrderByDescending(x => x.center).ToList();
        if (centerGroups.Count == 2 && centerGroups[0].center != centerGroups[1].center)
        {
            var big = centerGroups[0];
            var small = centerGroups[1];
            Roles.Add(new InferredRole(ColorRole.DownPillar, big.c, big.center, small.center,
                $"梁中心線上の × の色 2 組の多い方（{big.center} 個。少ない方は追加の穴 lc{small.c}）", null, PurityOf(ColorRole.DownPillar, big.c)));
            Roles.Add(new InferredRole(ColorRole.AddedHole, small.c, small.center, 0,
                $"梁中心線上の × の色 2 組の少ない方（{small.center} 個。多い方は下階柱 lc{big.c}）"));
        }
        else
        {
            if (crossCand.Count > 0 && crossCand[0].on >= 2)
            {
                var x = crossCand[0];
                Roles.Add(new InferredRole(ColorRole.DownPillar, x.c, x.score, crossCand.Skip(1).Select(y => y.score).FirstOrDefault(),
                    $"梁上の × {x.on}（全 × {x.total}）", null, PurityOf(ColorRole.DownPillar, x.c)));
            }
            else Roles.Add(new InferredRole(ColorRole.DownPillar, -1, 0, 0, "梁上の × なし"));
            Roles.Add(new InferredRole(ColorRole.AddedHole, -1, 0, 0,
                centerGroups.Count == 0 ? "梁中心線上の × なし" : $"梁中心線上の × の色が {centerGroups.Count} 組（2 組のときだけ判定）"));
        }

        // 連結
        var braceCand = colors.Where(c => c != beam.c).Select(c =>
        {
            var diag = _lines.Where(s => s.Color == c && !s.IsH && !s.IsV && s.Len >= Real(1000)).ToList();
            int both = diag.Count(s => OnBeam(s.A) && OnBeam(s.B));
            AddSupport(ColorRole.Brace, c, both);
            double share = Purity(both, diag.Count);
            SetPurity(ColorRole.Brace, c, share);
            return (c, score: both * share, both, total: diag.Count);
        }).Where(x => x.both >= 2).OrderByDescending(x => x.score).ToList();
        AddCandidates(ColorRole.Brace, braceCand.Select(x => new InferenceCandidate(x.c, null, x.score, $"両端が梁上の斜線 {x.both}/{x.total}")));
        if (braceCand.Count > 0)
        {
            var x = braceCand[0];
            Roles.Add(new InferredRole(ColorRole.Brace, x.c, x.score, braceCand.Skip(1).Select(y => y.score).FirstOrDefault(),
                $"両端が梁上の斜線 {x.both}/{x.total}", null, PurityOf(ColorRole.Brace, x.c)));
        }
        else Roles.Add(new InferredRole(ColorRole.Brace, -1, 0, 0, "両端が梁上の長い斜線なし"));

        // 柱符号
        if (pillarPts.Count > 0)
        {
            double near = Real(1500);
            var texts = _texts.Where(m => m.Text.Length is > 0 and <= 12 && m.Color >= MinColor && m.Color <= MaxColor).ToList();
            var labels = texts.Where(m => FloorAnalyzer.IsPillarLabel(m.Text)).ToList();
            if (labels.Count > 0) texts = labels;
            var txtCand = texts.GroupBy(m => m.Color).Select(g =>
            {
                var nearOnes = g.Where(m => pillarPts.Any(p => (p - m.At).Len <= near)).ToList();
                int n = nearOnes.Count;
                return (c: g.Key, score: n * (n / (double)g.Count()), n, total: g.Count(), sample: string.Join(" ", nearOnes.Select(m => m.Text).Distinct().Take(5)));
            }).Where(x => x.n >= 2).OrderByDescending(x => x.score).ToList();
            if (txtCand.Count > 0)
            {
                var x = txtCand[0];
                Roles.Add(new InferredRole(ColorRole.PillarText, x.c, x.score, txtCand.Skip(1).Select(y => y.score).FirstOrDefault(), $"柱付近の文字 {x.n}/{x.total} 例: {x.sample}"));
            }
            else Roles.Add(new InferredRole(ColorRole.PillarText, -1, 0, 0, "柱付近の文字なし"));
        }
        else Roles.Add(new InferredRole(ColorRole.PillarText, -1, 0, 0, "柱なし"));
    }

    // ------------------------------------------------------------------ 図面の指紋（描き方の記憶用）

    private static readonly ColorRole[] FingerprintRoles = { ColorRole.Beam, ColorRole.Pillar, ColorRole.Cutting, ColorRole.DownPillar, ColorRole.Brace };
    private const int Kinds = 4;
    public static int FingerprintLength => (MaxColor - MinColor + 1) * (Kinds + FingerprintRoles.Length);

    /// <summary>色ごとの図形の数と役割の支持度をならべたベクトル（対数）。似た描き方の図面は似たベクトルになる。</summary>
    public double[] Fingerprint()
    {
        int per = Kinds + FingerprintRoles.Length;
        var v = new double[FingerprintLength];
        int Index(int color, int k) => (color - MinColor) * per + k;
        bool InRange(int c) => c >= MinColor && c <= MaxColor;
        foreach (var s in _lines) if (InRange(s.Color)) v[Index(s.Color, s.IsH || s.IsV ? 0 : 1)]++;
        foreach (var s in _solids) if (InRange(s.Color)) v[Index(s.Color, 2)]++;
        foreach (var m in _texts) if (InRange(m.Color)) v[Index(m.Color, 3)]++;
        for (int c = MinColor; c <= MaxColor; c++)
            for (int r = 0; r < FingerprintRoles.Length; r++)
                v[Index(c, Kinds + r)] = SupportOf(FingerprintRoles[r], c);
        for (int i = 0; i < v.Length; i++) v[i] = Math.Log(1 + v[i]);
        return v;
    }

    public static double Similarity(double[] a, double[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na <= 0 || nb <= 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}
