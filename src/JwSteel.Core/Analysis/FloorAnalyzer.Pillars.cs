using JwSteel.Core.Geometry;
using JwSteel.Core.Model;

namespace JwSteel.Core.Analysis;

public sealed partial class FloorAnalyzer
{
    private List<PillarBlock> _squareBlocks = new();
    private List<PillarBlock> _leftoverTriangles = new();

    // ------------------------------------------------------------------ ソリッドで描かれた柱

    private void BuildPillarBlocks()
    {
        var blocks = new List<PillarBlock>();
        foreach (var solid in _pillarSolids) blocks.Add(PillarBlock.FromSolid(solid));
        foreach (var placement in _blockRefs)
            if (_blockPillarSolids.TryGetValue(placement.Number, out var solids))
                foreach (var solid in solids) blocks.Add(PillarBlock.FromSolid(solid, placement));

        var triangles = blocks.Where(t => t.Shape == BlockShape.Triangle).ToList();
        _squareBlocks = blocks.Where(t => t.Shape == BlockShape.Square).ToList();

        // 2 点を共有し、合わせて 4 点になる三角形 2 個は四角形 1 個として扱う
        var paired = new HashSet<PillarBlock>();
        foreach (var a in triangles)
        {
            if (paired.Contains(a)) continue;
            foreach (var b in triangles)
            {
                if (ReferenceEquals(a, b)) continue;
                var shared = DistinctPoints(a.Points).Where(p => b.Points.Any(q => q.Same(p))).ToList();
                if (shared.Count != 2) continue;
                var union = DistinctPoints(a.Points.Concat(b.Points));
                if (union.Count != 4) continue;
                paired.Add(a);
                paired.Add(b);
                _squareBlocks.Add(PillarBlock.FromPoints(union));
            }
        }
        if (_pillarAndCuttingSameColor) _leftoverTriangles = triangles.Where(t => !paired.Contains(t)).ToList();
        _squareBlocks = _squareBlocks.Where(t => t.Shape == BlockShape.Square).ToList();
    }

    private static List<Pt> DistinctPoints(IEnumerable<Pt> points)
    {
        var result = new List<Pt>();
        foreach (var p in points)
            if (!result.Any(q => q.Same(p))) result.Add(p);
        return result;
    }

    private void ParsePillarsByBlocks()
    {
        var distinct = PillarBlock.Distinct(_squareBlocks);
        var grouped = new HashSet<PillarBlock>();
        var candidates = new List<Pillar>();

        void Collect(PillarBlock block, Pillar pillar)
        {
            foreach (var other in _squareBlocks)
            {
                if (grouped.Contains(other) || !block.IsAdjacentTo(other)) continue;
                grouped.Add(other);
                pillar.Blocks.Add(other);
                Collect(other, pillar);
            }
        }

        foreach (var block in distinct)
        {
            if (grouped.Contains(block)) continue;
            var pillar = new Pillar(_o);
            pillar.Blocks.Add(block);
            grouped.Add(block);
            candidates.Add(pillar);
            Collect(block, pillar);
        }
        foreach (var pillar in candidates) pillar.Resolve(_verticalBeamCenters, _horizontalBeamCenters);

        var kPillars = candidates.Where(t => t.Kind == PillarKind.K).ToList();
        _m.Pillars.AddRange(kPillars);
        foreach (var single in candidates.Where(t => t.Kind == PillarKind.Single))
            if (!kPillars.Any(k => k.Contains(single.CenterPoint)))
                _m.Pillars.Add(single);
    }

    // ------------------------------------------------------------------ 線で描かれた柱

    private void ParsePillarsByLines()
    {
        if (_pillarLines.Count == 0) return;

        // 交差する線（× 印など）は柱の輪郭ではないので外す
        var crossing = new bool[_pillarLines.Count];
        for (int i = 0; i < _pillarLines.Count; i++)
        {
            if (crossing[i]) continue;
            Cancellation.ThrowIfCancellationRequested();
            for (int j = i + 1; j < _pillarLines.Count; j++)
                if (ProperCrossing(_pillarLines[i], _pillarLines[j]) is not null)
                    crossing[i] = crossing[j] = true;
        }
        var lines = _pillarLines.Where((_, i) => !crossing[i]).ToList();
        _m.Pillars.AddRange(ExtractPillarsFromLines(lines));
    }

    /// <summary>
    /// 線の集まりから柱を取り出す。4 本の線が作る正方形が柱 1 本で、
    /// 2 つの正方形が平行な 2 本の線でつながっていれば K 柱とする。
    /// </summary>
    private List<Pillar> ExtractPillarsFromLines(List<Seg> input)
    {
        // 前処理：重複を除き、同一直線上で重なる線をまとめる
        var segs = new List<Seg>();
        foreach (var s in input)
            if (!segs.Any(x => x.SameAs(s))) segs.Add(s);
        bool mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;
            for (int i = 0; i < segs.Count && !mergedAny; i++)
                for (int j = i + 1; j < segs.Count; j++)
                {
                    if (!segs[i].Overlaps(segs[j])) continue;
                    var merged = segs[i].Merge(segs[j]);
                    segs.RemoveAt(j);
                    segs.RemoveAt(i);
                    segs.Add(merged);
                    mergedAny = true;
                    break;
                }
        }
        segs = segs.Where(s => s.Length > 1e-6).ToList();
        if (segs.Count == 0) return new List<Pillar>();

        // 端点をつないだグラフから 4 辺の閉路を探す
        var index = new Dictionary<(double, double), int>();
        var nodes = new List<Pt>();
        var adj = new List<List<int>>();
        int Node(Pt p)
        {
            var key = (p.X + 0.0, p.Y + 0.0);
            if (!index.TryGetValue(key, out int id))
            {
                id = nodes.Count;
                index[key] = id;
                nodes.Add(p);
                adj.Add(new List<int>());
            }
            return id;
        }
        foreach (var s in segs)
        {
            int a = Node(s.A), b = Node(s.B);
            if (!adj[a].Contains(b)) adj[a].Add(b);
            if (!adj[b].Contains(a)) adj[b].Add(a);
        }

        var squares = new List<(Pt Center, Pt[] Corners)>();
        var seen = new HashSet<(int, int, int, int)>();
        for (int a = 0; a < nodes.Count; a++)
            foreach (int b in adj[a])
                foreach (int c in adj[b])
                {
                    if (c == a) continue;
                    foreach (int d in adj[c])
                    {
                        if (d == b || d == a || !adj[d].Contains(a)) continue;
                        var sorted = new[] { a, b, c, d };
                        Array.Sort(sorted);
                        if (!seen.Add((sorted[0], sorted[1], sorted[2], sorted[3]))) continue;
                        var corners = new[] { nodes[a], nodes[b], nodes[c], nodes[d] };
                        if (!IsSquare(corners)) continue;
                        var center = new Pt(corners.Average(p => p.X), corners.Average(p => p.Y));
                        if (squares.Any(s => s.Center.Same(center))) continue;
                        squares.Add((center, corners));
                    }
                }

        // 上から下、左から右の順に並べて、番号が毎回同じになるようにする
        squares = squares.OrderByDescending(s => Math.Round(s.Center.Y, 3)).ThenBy(s => s.Center.X).ToList();

        static double DistToEdge(Pt p, Pt a, Pt b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
            double t = len2 <= 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
            double x = a.X + t * dx, y = a.Y + t * dy;
            return Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
        }
        static bool OnSquare(Pt p, Pt[] c)
        {
            for (int i = 0; i < 4; i++)
                if (DistToEdge(p, c[i], c[(i + 1) % 4]) <= 1e-6) return true;
            return false;
        }
        static bool Parallel(Seg l1, Seg l2)
        {
            double a1 = Math.Atan2(l1.B.Y - l1.A.Y, l1.B.X - l1.A.X) * 180 / Math.PI;
            double a2 = Math.Atan2(l2.B.Y - l2.A.Y, l2.B.X - l2.A.X) * 180 / Math.PI;
            double diff = a1 - a2;
            while (diff <= -180) diff += 360;
            while (diff > 180) diff -= 360;
            diff = Math.Abs(diff);
            if (diff > 90) diff = 180 - diff;
            return diff <= 15.0;
        }

        // 正方形どうしをつなぐ線を先に集めておく（正方形の組ごとに全部の線を調べ直すと、大きな図面で終わらない）。
        // 線ごとに「両端がどの正方形の辺に乗るか」を調べ、組 (i < j) → その組をつなぐ線（segs の順）にする。
        var linksOf = new Dictionary<(int, int), List<Seg>>();
        {
            var onA = new List<int>();
            var onB = new List<int>();
            foreach (var l in segs)
            {
                Cancellation.ThrowIfCancellationRequested();
                onA.Clear();
                onB.Clear();
                for (int k = 0; k < squares.Count; k++)
                {
                    if (OnSquare(l.A, squares[k].Corners)) onA.Add(k);
                    if (OnSquare(l.B, squares[k].Corners)) onB.Add(k);
                }
                foreach (int x in onA)
                    foreach (int y in onB)
                    {
                        if (x == y) continue;
                        var key = x < y ? (x, y) : (y, x);
                        if (!linksOf.TryGetValue(key, out var list)) linksOf[key] = list = new List<Seg>();
                        if (list.Count == 0 || !ReferenceEquals(list[^1], l)) list.Add(l);
                    }
            }
        }

        var result = new List<Pillar>();
        var connected = new HashSet<int>();
        for (int i = 0; i < squares.Count; i++)
            for (int j = i + 1; j < squares.Count; j++)
            {
                var s1 = squares[i]; var s2 = squares[j];
                if (!linksOf.TryGetValue((i, j), out var links) || links.Count < 2) continue;
                bool pair = false;
                for (int a = 0; a < links.Count && !pair; a++)
                    for (int b = a + 1; b < links.Count && !pair; b++)
                        if (Parallel(links[a], links[b])) pair = true;
                if (!pair) continue;
                connected.Add(i);
                connected.Add(j);
                result.Add(new Pillar(s1.Center, s2.Center, Math.Round(s1.Center.DistanceTo(s2.Center), 1), _o));
            }
        for (int i = 0; i < squares.Count; i++)
            if (!connected.Contains(i))
                result.Add(new Pillar(squares[i].Center, squares[i].Center, 0, _o));
        return result;
    }

    /// <summary>4 辺の長さがほぼ等しく（±15%）、角がほぼ直角（±20 度）。</summary>
    private static bool IsSquare(Pt[] v)
    {
        var lens = new double[4];
        for (int i = 0; i < 4; i++) lens[i] = v[i].DistanceTo(v[(i + 1) % 4]);
        double avg = lens.Average();
        if (avg <= 1e-12) return false;
        if (!lens.All(l => Math.Abs(l - avg) / avg <= 0.15)) return false;
        for (int i = 0; i < 4; i++)
        {
            Pt p = v[i], prev = v[(i + 3) % 4], next = v[(i + 1) % 4];
            double v1x = prev.X - p.X, v1y = prev.Y - p.Y, v2x = next.X - p.X, v2y = next.Y - p.Y;
            double m1 = Math.Sqrt(v1x * v1x + v1y * v1y), m2 = Math.Sqrt(v2x * v2x + v2y * v2y);
            if (m1 < 1e-12 || m2 < 1e-12) return false;
            double cos = Math.Clamp((v1x * v2x + v1y * v2y) / (m1 * m2), -1.0, 1.0);
            if (Math.Abs(Math.Acos(cos) * 180.0 / Math.PI - 90.0) > 20.0) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ K 柱タイプ・柱と梁

    private void InferKPillarType()
    {
        if (!_o.KSpanAuto) return;
        var spacings = _m.Pillars
            .Where(p => p.Kind == PillarKind.K && p.PointA != null && p.PointB != null)
            .Select(p => Math.Round(p.PointA.DistanceTo(p.PointB) * _o.Scale, 0))
            .Where(d => d > 0)
            .ToList();
        if (spacings.Count == 0) return;

        static (KPillarSpan Type, double Error) Nearest(double spacing) =>
            Enum.GetValues<KPillarSpan>().Select(t => (Type: t, Error: Math.Abs(spacing - (int)t))).OrderBy(t => t.Error).First();

        var groups = spacings.GroupBy(d => d).OrderByDescending(g => g.Count()).ThenBy(g => Nearest(g.Key).Error).ToList();
        var type = Nearest(groups[0].Key).Type;
        _o.KSpan = type;
        foreach (var k in _m.Pillars.Where(p => p.Kind == PillarKind.K)) k.KSpan = type;
        Say($"K柱タイプ：{(int)type}（K柱間隔 {groups[0].Key}mm が {groups[0].Count()}/{spacings.Count} 本）");
    }

    private void MarkPillarsOnBeams()
    {
        foreach (var pillar in _m.Pillars)
            if (Raw.Any(b => b.ContainsAny(pillar.CenterPoints)))
                pillar.HasBeam = true;
    }

    /// <summary>柱の芯が乗っている梁に、柱の穴と B 金物を追加する。</summary>
    private void AttachPillarsToBeams()
    {
        var centers = new List<Pt?>();
        int singleIndex = 0, kIndex = 0;
        foreach (var pillar in _m.Pillars)
        {
            if (pillar.Kind == PillarKind.Single)
            {
                centers.Add(pillar.PointA);
                pillar.Code = $"単柱-{++singleIndex}";
            }
            else if (pillar.Kind == PillarKind.K)
            {
                pillar.Code = $"K柱-{++kIndex}";
                centers.Add(pillar.PointA);
                centers.Add(pillar.PointB);
            }
        }
        var distinct = DistinctPoints(centers.Where(c => c is not null)!);

        foreach (var beam in Raw.Where(t => !t.IsParent).ToList())
        {
            foreach (var center in distinct)
            {
                if (!beam.Contains(center)) continue;
                beam.PillarBlocks.Add(PillarBlock.SquareAt(center, _o));
                var point = Pt.Raw(Math.Round(center.X, 6), Math.Round(center.Y, 6));
                beam.AddHole(point, HoleOrigin.Pillar);
                if (!HasLinkPartNear(point)) AddBLinkPair(beam, point);
            }
            beam.Pillars.AddRange(_m.Pillars.Where(p => beam.Contains(p.CenterPoint)));
        }
    }
}
