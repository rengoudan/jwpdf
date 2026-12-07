using System.Diagnostics;
using JwSteel.Core.Geometry;
using JwSteel.Core.Model;
using JwSteel.Core.Settings;
using JwSteel.Jww;

namespace JwSteel.Core.Analysis;

/// <summary>
/// 伏図（jww）から梁・柱・金物・連結・穴を読み取る。
/// 手順は「梁線 → 矩形 → 梁 → 勝ち負け → 柱 → 切断 → 文字 → 印 → 連結 → 番号付け」。
/// 設定は <see cref="AnalysisOptions"/> のコピーを使い、解析中に自動判定した値（K 柱タイプなど）はそのコピーに書き込む。
/// </summary>
public sealed partial class FloorAnalyzer
{
    private readonly JwwDocument _doc;
    private readonly AnalysisOptions _o;
    private readonly IAnalysisReporter _log;
    private readonly FloorModel _m;

    public CancellationToken Cancellation { get; set; }

    // 色で仕分けた図形
    private List<Seg> _beamLines = new();
    private List<Seg> _downPillarLines = new();
    private List<Seg> _braceLines = new();
    private List<Seg> _addedHoleLines = new();
    private List<Seg> _pillarLines = new();
    private List<Seg> _cuttingLines = new();
    private List<JwwSolid> _pillarSolids = new();
    private List<JwwSolid> _cuttingSolids = new();
    private List<JwwText> _tagTexts = new();
    private readonly List<JwwBlockRef> _blockRefs = new();
    private bool _hasSolids;
    private bool _pillarAndCuttingSameColor;
    private readonly Dictionary<uint, List<JwwSolid>> _blockPillarSolids = new();
    private readonly Dictionary<uint, List<JwwSolid>> _blockCuttingSolids = new();
    private readonly Dictionary<uint, List<JwwLine>> _blockCuttingLines = new();

    private List<Beam> Raw => _m.RawBeams;

    public FloorAnalyzer(JwwDocument doc, AnalysisOptions options, IAnalysisReporter? reporter = null)
    {
        _doc = doc;
        _o = options.Clone();
        _o.Scale = doc.Scale;
        _log = reporter ?? NullReporter.Instance;
        _m = new FloorModel { Options = _o };
    }

    public static FloorModel Analyze(string path, AnalysisOptions options, IAnalysisReporter? reporter = null, CancellationToken ct = default)
    {
        var doc = JwwDocument.Load(path);
        var model = new FloorAnalyzer(doc, options, reporter) { Cancellation = ct }.Run();
        model.SourcePath = path;
        return model;
    }

    private void Say(string text)
    {
        _m.Messages.Add(text);
        _log.Message(text);
    }

    /// <summary>解析の手順（<see cref="Run"/> が実行する順）</summary>
    public static IReadOnlyList<string> StepNames { get; } = new[]
    {
        "梁線の変換", "梁の識別", "柱ソリッドの読み込み", "切断位置の識別", "柱の識別", "K柱タイプの判定", "柱と梁の関係判定", "ブロック帰属の判定",
        "文字の識別", "柱符号の対応付け", "切断梁の生成", "追加穴の処理", "下階柱の識別", "連結の識別", "連結間隔の判定", "最終補正",
    };

    /// <summary>終わった時点の図形を過程の表示へ渡すステップ（最後のステップは常に渡す）</summary>
    private static readonly HashSet<string> ShapeSteps = new()
    {
        "梁の識別", "切断位置の識別", "柱の識別", "切断梁の生成", "追加穴の処理", "下階柱の識別", "連結の識別",
    };

    public FloorModel Run()
    {
        Say("scale : 1/" + _o.Scale);
        Classify();

        var steps = new List<(string Name, Action Run, Func<string?>? Summary)>
        {
            ("梁線の変換", BuildBeamsFromLines, null),
            ("梁の識別", ResolveBeamTouches, () => Raw.Count == 0 ? $"⚠ {_o.BeamColor}番の色では梁を識別できません" : $"梁 {Raw.Count}本"),
            ("柱ソリッドの読み込み", BuildPillarBlocks, null),
            ("切断位置の識別", DetectCuttings, () => $"継手 {_m.CutMarks.Count}個"),
            ("柱の識別", _o.PillarDrawing == DrawingMethod.Line ? ParsePillarsByLines : ParsePillarsByBlocks,
                () => $"単柱 {_m.SinglePillarCount}本・K柱 {_m.KPillarCount}本"),
            ("K柱タイプの判定", InferKPillarType, () => $"Ktype {(int)_o.KSpan}"),
            ("柱と梁の関係判定", MarkPillarsOnBeams, null),
            ("ブロック帰属の判定", AttachPillarsToBeams, null),
            ("文字の識別", ParseTags, null),
            ("柱符号の対応付け", MatchTagsToPillars, () => $"文字 {_m.Tags.Count}件・柱に対応 {_m.Tags.Count(t => t.HasPillar)}件"),
            ("切断梁の生成", SplitCutBeams, () => $"梁 {_m.Beams.Count}本"),
            ("追加穴の処理", ParseAddedHoles, null),
            ("下階柱の識別", ParseDownPillars, () => $"下階柱 {_m.DownPillars.Count}個"),
            ("連結の識別", ParseBraces, () => $"連結 {_m.Braces.Count}件"),
            ("連結間隔の判定", PairCloseBraceHoles, null),
            ("最終補正", Revise, () => $"梁 {_m.Beams.Count}本"),
        };

        Debug.Assert(steps.Select(t => t.Name).SequenceEqual(StepNames));
        var total = Stopwatch.StartNew();
        bool shapes = _log.WantsShapes;
        for (int i = 0; i < steps.Count; i++)
        {
            Cancellation.ThrowIfCancellationRequested();
            var (name, run, summary) = steps[i];
            _log.StepStarted(name, i + 1, steps.Count);
            var sw = Stopwatch.StartNew();
            try { run(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new AnalysisStepException(name, ex); }
            long ms = sw.ElapsedMilliseconds;
            // 過程の表示用：図形が増えるステップの後だけ、識別できている図形を写しておく
            if (shapes && (i == steps.Count - 1 || ShapeSteps.Contains(name))
                && RecognizedShapes.From(_m, final: i == steps.Count - 1) is { } snapshot)
                _log.StepShapes(name, snapshot);
            _log.StepFinished(name, i + 1, steps.Count, ms, summary?.Invoke());
            if (i == 1 && Raw.Count == 0) Say($"{_o.BeamColor}番の色ではビームを識別できません");
        }
        if (_m.Pillars.Count == 0) Say($"色番号{_o.PillarColor}は柱を識別できません");
        if (_m.HasBeams) Say($"梁 {_m.Beams.Count}本・柱 {_m.Pillars.Count}本・連結 {_m.Braces.Count}件を識別しました（{total.ElapsedMilliseconds}ms）");
        return _m;
    }

    // ------------------------------------------------------------------ 仕分け

    private static Seg ToSeg(JwwLine l) => new(l.X1, l.Y1, l.X2, l.Y2);

    private void Classify()
    {
        foreach (var def in _doc.BlockDefs)
        {
            _blockPillarSolids[def.Number] = new List<JwwSolid>();
            foreach (var e in def.Entities)
            {
                switch (e)
                {
                    case JwwBlockRef nested:
                        // 入れ子のブロックは、参照先の柱ソリッドの一覧を共有する
                        if (_blockPillarSolids.TryGetValue(nested.Number, out var shared)) _blockPillarSolids[def.Number] = shared;
                        break;
                    case JwwSolid solid:
                        if (solid.PenColor == _o.PillarColor) GetOrAdd(_blockPillarSolids, def.Number).Add(solid);
                        if (solid.PenColor == _o.CuttingColor) GetOrAdd(_blockCuttingSolids, def.Number).Add(solid);
                        break;
                    case JwwLine line:
                        if (line.PenColor == _o.CuttingColor) GetOrAdd(_blockCuttingLines, def.Number).Add(line);
                        break;
                }
            }
        }

        var lines = new List<JwwLine>();
        var solids = new List<JwwSolid>();
        var texts = new List<JwwText>();
        foreach (var e in _doc.Entities)
        {
            switch (e)
            {
                case JwwLine l: lines.Add(l); break;
                case JwwSolid s: solids.Add(s); break;
                case JwwText t: texts.Add(t); break;
                case JwwBlockRef b: _blockRefs.Add(b); break;
            }
        }

        List<JwwLine> OfColor(int color) => lines.Where(t => t.PenColor == color).ToList();

        // 梁線は同じ座標の線を 1 本にまとめてから使う
        var seen = new HashSet<(double, double, double, double)>();
        _beamLines = OfColor(_o.BeamColor).Where(l => seen.Add((l.X1, l.Y1, l.X2, l.Y2))).Select(ToSeg).ToList();
        _downPillarLines = OfColor(_o.DownPillarColor).Select(ToSeg).ToList();
        _braceLines = OfColor(_o.BraceColor).Select(ToSeg).ToList();
        _addedHoleLines = OfColor(_o.AddedHoleColor).Select(ToSeg).ToList();
        _cuttingLines = OfColor(_o.CuttingColor).Select(ToSeg).ToList();
        if (_o.PillarDrawing == DrawingMethod.Line) _pillarLines = OfColor(_o.PillarColor).Select(ToSeg).ToList();

        _hasSolids = solids.Count > 0;
        if (_hasSolids)
        {
            _pillarAndCuttingSameColor = _o.PillarColor == _o.CuttingColor;
            _pillarSolids = solids.Where(t => t.PenColor == _o.PillarColor).ToList();
            _cuttingSolids = solids.Where(t => t.PenColor == _o.CuttingColor).ToList();
        }
        _tagTexts = SelectPillarLabels(texts);
    }

    private static List<T> GetOrAdd<T>(Dictionary<uint, List<T>> map, uint key)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<T>();
        return list;
    }

    // ------------------------------------------------------------------ 共通の小道具

    /// <summary>2 本の線分が端点以外で 1 点で交わるとき、その交点を返す（× 印の検出用）。</summary>
    internal static Pt? ProperCrossing(Seg s1, Seg s2)
    {
        Pt p1 = s1.A, p2 = s1.B, q1 = s2.A, q2 = s2.B;
        if (s1.MinX > s2.MaxX || s1.MaxX < s2.MinX || s1.MinY > s2.MaxY || s1.MaxY < s2.MinY) return null;
        int pq1 = Orient(p1, p2, q1), pq2 = Orient(p1, p2, q2);
        if ((pq1 > 0 && pq2 > 0) || (pq1 < 0 && pq2 < 0)) return null;
        int qp1 = Orient(q1, q2, p1), qp2 = Orient(q1, q2, p2);
        if ((qp1 > 0 && qp2 > 0) || (qp1 < 0 && qp2 < 0)) return null;
        if (pq1 == 0 || pq2 == 0 || qp1 == 0 || qp2 == 0) return null; // 端点で接するだけ・同一直線上

        // 交わる範囲の中央を原点にして誤差を抑える
        double midx = (Math.Max(s1.MinX, s2.MinX) + Math.Min(s1.MaxX, s2.MaxX)) / 2.0;
        double midy = (Math.Max(s1.MinY, s2.MinY) + Math.Min(s1.MaxY, s2.MaxY)) / 2.0;
        double p1x = p1.X - midx, p1y = p1.Y - midy, p2x = p2.X - midx, p2y = p2.Y - midy;
        double q1x = q1.X - midx, q1y = q1.Y - midy, q2x = q2.X - midx, q2y = q2.Y - midy;
        double px = p1y - p2y, py = p2x - p1x, pw = p1x * p2y - p2x * p1y;
        double qx = q1y - q2y, qy = q2x - q1x, qw = q1x * q2y - q2x * q1y;
        double x = py * qw - qy * pw, y = qx * pw - px * qw, w = px * qy - qx * py;
        double xi = x / w, yi = y / w;
        if (double.IsNaN(xi) || double.IsInfinity(xi) || double.IsNaN(yi) || double.IsInfinity(yi)) return null;
        return new Pt(xi + midx, yi + midy);
    }

    private static int Orient(Pt p, Pt q, Pt r)
    {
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

    /// <summary>
    /// 交差する 2 本の線の組（× 印）を探す。1 本の線は 1 組にしか使わない。
    /// 線 i の相手は、まだ使っていない線のうち i より後ろで最初に交わる線（総当たりと同じ結果）。
    /// 線が数万本ある図面でも終わるように、外接矩形が重なりうる線だけを格子で絞り込んでから調べる。
    /// </summary>
    internal static List<(Seg First, Seg Second, Pt Cross)> FindCrossPairs(List<Seg> lines, CancellationToken ct = default)
    {
        var pairs = new List<(Seg, Seg, Pt)>();
        int n = lines.Count;
        if (n < 2) return pairs;
        var used = new bool[n];

        // 格子：1 辺あたり √n 個ほど。広い範囲にまたがる線は格子に入れず、常に候補にする
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var l in lines)
        {
            minX = Math.Min(minX, l.MinX); maxX = Math.Max(maxX, l.MaxX);
            minY = Math.Min(minY, l.MinY); maxY = Math.Max(maxY, l.MaxY);
        }
        int side = Math.Clamp((int)Math.Sqrt(n), 1, 512);
        double cw = (maxX - minX) / side, ch = (maxY - minY) / side;
        bool grid = n > 64 && cw > 0 && ch > 0 && !double.IsNaN(cw) && !double.IsNaN(ch) && !double.IsInfinity(cw) && !double.IsInfinity(ch);
        if (!grid)
        {
            for (int i = 0; i < n; i++)
            {
                if (used[i]) continue;
                ct.ThrowIfCancellationRequested();
                for (int j = i + 1; j < n; j++)
                {
                    if (used[j]) continue;
                    var c = ProperCrossing(lines[i], lines[j]);
                    if (c is null) continue;
                    used[i] = used[j] = true;
                    pairs.Add((lines[i], lines[j], c));
                    break;
                }
                used[i] = true;
            }
            return pairs;
        }

        int CellX(double x) => Math.Clamp((int)((x - minX) / cw), 0, side - 1);
        int CellY(double y) => Math.Clamp((int)((y - minY) / ch), 0, side - 1);
        const int MaxCells = 64;
        var cells = new List<int>?[side * side];
        var wide = new List<int>();
        var isWide = new bool[n];
        for (int i = 0; i < n; i++)
        {
            var l = lines[i];
            int x0 = CellX(l.MinX), x1 = CellX(l.MaxX), y0 = CellY(l.MinY), y1 = CellY(l.MaxY);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MaxCells) { wide.Add(i); isWide[i] = true; continue; }
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    (cells[y * side + x] ??= new List<int>()).Add(i);
        }

        var cand = new List<int>();
        var stamp = new int[n];
        for (int i = 0; i < n; i++)
        {
            if (used[i]) continue;
            if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
            var li = lines[i];
            cand.Clear();
            if (isWide[i])
            {
                // 広い線は全部の線が相手になりうる
                for (int j = i + 1; j < n; j++) if (!used[j]) cand.Add(j);
            }
            else
            {
                int x0 = CellX(li.MinX), x1 = CellX(li.MaxX), y0 = CellY(li.MinY), y1 = CellY(li.MaxY);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        var cell = cells[y * side + x];
                        if (cell == null) continue;
                        foreach (int j in cell)
                            if (j > i && !used[j] && stamp[j] != i + 1) { stamp[j] = i + 1; cand.Add(j); }
                    }
                foreach (int j in wide)
                    if (j > i && !used[j]) cand.Add(j);
                cand.Sort();
            }
            foreach (int j in cand)
            {
                var c = ProperCrossing(li, lines[j]);
                if (c is null) continue;
                used[i] = used[j] = true;
                pairs.Add((li, lines[j], c));
                break;
            }
            used[i] = true;
        }
        return pairs;
    }

    private bool HasLinkPartNear(Pt point) => _m.LinkParts.Any(t => t.Center.Near(point, _o.Scale));

    /// <summary>梁の両側（水平なら上下、垂直なら左右）に B 金物を 1 組追加する。</summary>
    private void AddBLinkPair(Beam beam, Pt center, bool isDownPillar = false)
    {
        bool h = beam.Direction == BeamDirection.Horizontal;
        foreach (var side in new[] { h ? Side.Up : Side.Left, h ? Side.Down : Side.Right })
        {
            var part = new LinkPart
            {
                Direction = side, Name = "B", Kind = LinkPartKind.B, Center = center,
                ParentBeam = beam, BeamId = beam.Id, IsDownPillar = isDownPillar
            };
            beam.LinkParts.Add(part);
            _m.LinkParts.Add(part);
        }
    }
}
