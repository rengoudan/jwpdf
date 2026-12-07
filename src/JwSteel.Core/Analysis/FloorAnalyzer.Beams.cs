using JwSteel.Core.Geometry;
using JwSteel.Core.Model;

namespace JwSteel.Core.Analysis;

public sealed partial class FloorAnalyzer
{
    private const int MinRectangleCap = 2000, RectanglesPerLineCap = 10;

    private readonly List<double> _verticalBeamCenters = new();
    private readonly List<double> _horizontalBeamCenters = new();
    private List<Beam> _horizontal = new();
    private List<Beam> _vertical = new();

    // ------------------------------------------------------------------ 梁線 → 矩形 → 梁

    private void BuildBeamsFromLines()
    {
        if (_beamLines.Count == 0) return;
        var merged = DistinctSegs(MergeOverlapping(_beamLines));
        var rectangles = FindRectangles(merged);
        if (rectangles.Count == 0) return;

        var unknown = new List<Beam>();
        foreach (var r in rectangles)
        {
            var beam = Beam.FromRectangle(r, _o);
            if (_o.ExcludeUnknownWidthBeams && beam.SectionWidth > 0 && !_o.IsKnownWidth(beam.SectionWidth))
            {
                unknown.Add(beam);
                continue;
            }
            if (beam.Direction == BeamDirection.Horizontal) _horizontalBeamCenters.Add(beam.Center);
            else if (beam.Direction == BeamDirection.Vertical) _verticalBeamCenters.Add(beam.Center);
            Raw.Add(beam);
        }
        if (unknown.Count > 0)
        {
            string ws = string.Join(", ", unknown.Select(b => b.SectionWidth).Distinct().OrderBy(w => w).Select(w => w.ToString("0.#")));
            Say($"幅が 100mm / 200mm のどちらでもない矩形 {unknown.Count} 個は梁として扱いません（幅 {ws} mm）。");
        }
        if (Raw.Count > 0)
            Say("梁の幅: " + string.Join(" / ", Raw.GroupBy(b => b.WidthClass).OrderBy(g => g.Key).Select(g => $"{(int)g.Key}mm {g.Count()}本")));
    }

    /// <summary>同一直線上で重なる線を 1 本にまとめる。</summary>
    private static List<Seg> MergeOverlapping(List<Seg> lines)
    {
        if (lines.Count <= 2) return lines;
        var result = new List<Seg>();
        // 向きごとに分けておくと、平行でない線どうしの比較を省ける（結果は総当たりと同じ）
        for (int i = 0; i < lines.Count; i++)
        {
            bool merged = false;
            var a = lines[i];
            for (int j = i + 1; j < lines.Count; j++)
            {
                if (!a.Overlaps(lines[j])) continue;
                merged = true;
                result.Add(a.Merge(lines[j]));
            }
            if (!merged) result.Add(a);
        }
        return result;
    }

    private static List<Seg> DistinctSegs(List<Seg> lines)
    {
        // 端点の組が同じ線を 1 本にする（最初に現れたものを残す）
        var result = new List<Seg>();
        var seen = new HashSet<(double, double, double, double)>();
        foreach (var l in lines)
        {
            // SameAs は「両端点が相手の端点のどれかと一致」なので、長さ 0 の線だけは別扱いになる
            bool swap = l.A.X > l.B.X || (l.A.X == l.B.X && l.A.Y > l.B.Y);
            var key = swap ? (l.B.X + 0.0, l.B.Y + 0.0, l.A.X + 0.0, l.A.Y + 0.0) : (l.A.X + 0.0, l.A.Y + 0.0, l.B.X + 0.0, l.B.Y + 0.0);
            if (l.A.Same(l.B))
            {
                if (result.Any(r => l.SameAs(r) || r.SameAs(l))) continue;
                result.Add(l);
                continue;
            }
            if (!seen.Add(key)) continue;
            // 長さ 0 の線が先に入っていて、その点がこの線の端点と一致する場合も同一とみなされる
            if (result.Any(r => r.A.Same(r.B) && r.SameAs(l))) continue;
            result.Add(l);
        }
        return result;
    }

    /// <summary>互いに交わる 4 本の線から矩形（4 交点）を探す。</summary>
    private List<FoundRectangle> FindRectangles(List<Seg> segs)
    {
        int n = segs.Count;
        var found = new List<FoundRectangle>();

        // 交わる線の一覧（自分自身を含む）。X 範囲で並べて総当たりを減らす。
        var order = Enumerable.Range(0, n).OrderBy(i => segs[i].MinX).ToArray();
        var adjSets = new List<int>[n];
        for (int i = 0; i < n; i++) adjSets[i] = new List<int> { i };
        for (int a = 0; a < n; a++)
        {
            int i = order[a];
            double maxX = segs[i].MaxX;
            for (int b = a + 1; b < n; b++)
            {
                int j = order[b];
                if (segs[j].MinX > maxX) break;
                if (segs[i].Intersects(segs[j])) { adjSets[i].Add(j); adjSets[j].Add(i); }
            }
        }
        foreach (var list in adjSets) list.Sort();

        bool Same(int a, int b) => a == b || segs[a].SameAs(segs[b]);

        var keys = new HashSet<string>(StringComparer.Ordinal);
        // 頂点ごとの、これまでに見つけた矩形（退化した矩形の重複判定に使う）
        var byVertex = new Dictionary<(double, double), List<Seg[]>>();
        void Register(List<Pt> pts, Seg[] edges)
        {
            foreach (var v in pts.Select(p => (p.X + 0.0, p.Y + 0.0)).Distinct())
            {
                if (!byVertex.TryGetValue(v, out var list)) byVertex[v] = list = new List<Seg[]>();
                list.Add(edges);
            }
        }
        int excluded = 0;
        int cap = Math.Max(MinRectangleCap, n * RectanglesPerLineCap);

        for (int i = 0; i < n; i++)
        {
            Cancellation.ThrowIfCancellationRequested();
            foreach (int j in adjSets[i])
            {
                if (Same(j, i)) continue;
                foreach (int k in adjSets[j])
                {
                    if (Same(k, i) || Same(k, j)) continue;
                    foreach (int l in adjSets[k])
                    {
                        if (Same(l, i) || Same(l, j) || Same(l, k)) continue;
                        if (!IsRectangle(segs[i], segs[j], segs[k], segs[l], out var pts)) continue;

                        bool degenerate = HasRepeatedVertex(pts);
                        var edges = new[] { new Seg(pts[0], pts[1]), new Seg(pts[1], pts[2]), new Seg(pts[2], pts[3]), new Seg(pts[3], pts[0]) };
                        if (degenerate)
                        {
                            // 既にある矩形の辺がすべてこの矩形に含まれていれば同じものとみなす
                            var seen = new HashSet<Seg[]>();
                            bool exists = false;
                            foreach (var v in pts.Select(p => (p.X + 0.0, p.Y + 0.0)).Distinct())
                            {
                                if (!byVertex.TryGetValue(v, out var list)) continue;
                                foreach (var r in list)
                                    if (seen.Add(r) && r.All(e => edges.Any(x => x.SameAs(e)))) { exists = true; break; }
                                if (exists) break;
                            }
                            if (exists) continue;
                            if (_o.ExcludeDegenerateRectangles) { excluded++; Register(pts, edges); continue; }
                        }
                        else if (!keys.Add(EdgeSetKey(pts))) continue;
                        Register(pts, edges);

                        found.Add(new FoundRectangle(pts, _o.AngleTolerance));
                        if (found.Count > cap)
                        {
                            Say($"{_o.BeamColor}番の色では梁の候補の矩形が {cap} 個を超えました（線 {n} 本）。梁の色ではない可能性が高いため、この色では梁を識別しません。");
                            _m.RectangleOverflow = true;
                            return new List<FoundRectangle>();
                        }
                    }
                }
            }
        }
        if (excluded > 0) Say($"面積0の候選矩形を {excluded} 件除外しました（設定：退化矩形を除外）");
        return found;
    }

    private static bool IsRectangle(Seg s1, Seg s2, Seg s3, Seg s4, out List<Pt> points)
    {
        var list = new List<Pt>(6);
        void Add(Pt? p) { if (p is not null) list.Add(p); }
        Add(s1.IntersectionWith(s2)); Add(s1.IntersectionWith(s3)); Add(s1.IntersectionWith(s4));
        Add(s2.IntersectionWith(s3)); Add(s2.IntersectionWith(s4)); Add(s3.IntersectionWith(s4));
        points = list;
        if (list.Count != 4) return false;
        double cx = list.Average(p => p.X), cy = list.Average(p => p.Y);
        points = list.OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx)).ToList();
        return true;
    }

    private static bool HasRepeatedVertex(List<Pt> pts)
    {
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
                if (pts[i].Same(pts[j])) return true;
        return false;
    }

    private static string EdgeSetKey(List<Pt> pts)
    {
        static string P(Pt p) => BitConverter.DoubleToInt64Bits(p.X + 0.0).ToString("X16") + BitConverter.DoubleToInt64Bits(p.Y + 0.0).ToString("X16");
        var edges = new string[4];
        for (int i = 0; i < 4; i++)
        {
            string a = P(pts[i]), b = P(pts[(i + 1) % 4]);
            edges[i] = string.CompareOrdinal(a, b) <= 0 ? a + b : b + a;
        }
        Array.Sort(edges, StringComparer.Ordinal);
        return string.Concat(edges);
    }

    // ------------------------------------------------------------------ 勝ち負け（梁どうしの接触）

    private void ResolveBeamTouches()
    {
        if (Raw.Count == 0) return;
        _horizontal = Raw.Where(t => t.Direction == BeamDirection.Horizontal).ToList();
        _vertical = Raw.Where(t => t.Direction == BeamDirection.Vertical).ToList();
        double gap = _o.U(_o.TouchGap);

        // 水平の梁（勝ち）に、上下から垂直の梁（負け）が当たる
        foreach (var row in _horizontal.GroupBy(t => t.Center).OrderByDescending(t => t.Key))
        {
            double rowBottom = row.Max(t => t.BottomLeft.Y);
            double rowTop = row.Max(t => t.TopLeft.Y);
            var above = _vertical.Where(t => t.BottomLeft.Y > row.Key && t.BottomLeft.Y < rowTop + gap).ToList();
            if (above.Count > 0)
            {
                double minX = above.Min(t => t.BottomLeft.X);
                foreach (var winner in row.Where(t => t.TopRight.X > minX).ToList())
                    foreach (var loser in above)
                        if (loser.Center > winner.TopLeft.X && loser.Center < winner.TopRight.X)
                            Connect(winner, loser, row.Key, Side.Up);
            }
            var below = _vertical.Where(t => t.TopLeft.Y < row.Key && t.TopLeft.Y > rowBottom - gap).ToList();
            if (below.Count > 0)
            {
                double minX = below.Min(t => t.TopLeft.X);
                foreach (var winner in row.Where(t => t.TopRight.X > minX).ToList())
                    foreach (var loser in below)
                        if (loser.Center > winner.TopLeft.X && loser.Center < winner.TopRight.X)
                            Connect(winner, loser, row.Key, Side.Down);
            }
        }

        // 垂直の梁（勝ち）に、左右から水平の梁（負け）が当たる
        foreach (var column in _vertical.GroupBy(t => t.Center).OrderBy(t => t.Key))
        {
            double columnLeft = column.Min(t => t.BottomLeft.X);
            double columnRight = column.Max(t => t.BottomRight.X);
            var left = _horizontal.Where(t => t.TopRight.X < columnLeft && t.TopRight.X > columnLeft - gap).ToList();
            if (left.Count > 0)
            {
                double maxY = left.Max(t => t.TopLeft.Y);
                foreach (var winner in column.Where(t => t.BottomLeft.Y < maxY).ToList())
                    foreach (var loser in left)
                        if (loser.Center > winner.BottomLeft.Y && loser.Center < winner.TopLeft.Y)
                            Connect(winner, loser, column.Key, Side.Left);
            }
            var right = _horizontal.Where(t => t.TopLeft.X > columnRight && t.TopLeft.X < columnRight + gap).ToList();
            if (right.Count > 0)
            {
                double maxY = right.Max(t => t.TopLeft.Y);
                foreach (var winner in column.Where(t => t.BottomLeft.Y < maxY).ToList())
                    foreach (var loser in right)
                        if (loser.Center > winner.BottomLeft.Y && loser.Center < winner.TopLeft.Y)
                            Connect(winner, loser, column.Key, Side.Right);
            }
        }
    }

    /// <summary>
    /// 負けの梁の端を勝ちの梁に取り付ける。position は「勝ちの梁から見て負けの梁がどちら側にあるか」。
    /// </summary>
    private void Connect(Beam winner, Beam loser, double groupKey, Side position)
    {
        Cancellation.ThrowIfCancellationRequested();
        bool loserHorizontal = position is Side.Left or Side.Right;
        bool loserIsStart = position is Side.Up or Side.Right;
        double winnerOffset = _o.WinnerGOffset(winner.WidthClass);
        double initialEnd;
        if (loserIsStart)
        {
            loser.StartCenter = winner.Center;
            initialEnd = loserHorizontal ? loser.TopLeft.X : loser.BottomLeft.Y;
            loser.MoveStartToG(winnerOffset);
        }
        else
        {
            loser.EndCenter = winner.Center;
            initialEnd = loserHorizontal ? loser.TopRight.X : loser.TopLeft.Y;
            loser.MoveEndToG(winnerOffset);
        }

        Pt OnLoserAxis(double along) => loserHorizontal ? new Pt(along, loser.Center) : new Pt(loser.Center, along);

        var contact = new LoserContact
        {
            Position = position,
            PositionPoint = OnLoserAxis(groupKey),
            Loser = loser,
            Center = loser.Center,
            WinnerBeamId = winner.Id,
            LoserPort = loserIsStart ? PortKind.Start : PortKind.End,
            IsLoserHorizontal = loserHorizontal,
            InitialLoserEnd = initialEnd,
        };
        winner.Losers.Add(contact);

        double gOffset = _o.U(_o.GEdgeDistance + winnerOffset);
        var loserHole = OnLoserAxis(loserIsStart ? loser.StartCenter + gOffset : loser.EndCenter - gOffset);
        var touchPoint = OnLoserAxis(winner.Center);
        var partCenter = Pt.Raw(
            Math.Round(loserHorizontal ? winner.Center : loser.Center, 6),
            Math.Round(loserHorizontal ? loser.Center : winner.Center, 6));

        var touch = new Touch { Winner = winner, Loser = loser, Contact = contact, LoserCenter = loser.Center, Point = touchPoint, LoserIsStart = loserIsStart };
        _m.Touches.Add(touch);
        winner.Touches.Add(touch);
        touch.WinnerHole = winner.AddHole(OnLoserAxis(winner.Center), HoleOrigin.Winner);
        touch.LoserHole = loser.AddHole(loserHole, HoleOrigin.LoserG, null, loserIsStart, !loserIsStart);

        var end = new BeamEnd { Hole = loser.Holes[^1], Kind = EndKind.G };
        if (loserIsStart) { loser.HasStartSide = true; loser.StartKind = EndKind.G; loser.StartSide = end; }
        else { loser.HasEndSide = true; loser.EndKind = EndKind.G; loser.EndSide = end; }
        loser.HasLoserG = true;
        loser.GFlange = GFlangeDistance.A35;

        EnsureTouchLinkParts(winner, loser, position, partCenter);
    }

    /// <summary>接触点に、負け側を向いた BG 金物と反対側の B 金物を用意する。</summary>
    private void EnsureTouchLinkParts(Beam winner, Beam loser, Side side, Pt center)
    {
        var existing = _m.LinkParts.FirstOrDefault(t => t.Center.Same(center) && t.Direction == side);
        if (existing != null)
        {
            existing.Kind = LinkPartKind.BG;
            existing.Name = "BG";
            existing.ParentBeam = winner;
            existing.BeamId = winner.Id;
            existing.LoserBeam = loser;
        }
        else
        {
            var bg = new LinkPart { Direction = side, Kind = LinkPartKind.BG, Name = "BG", Center = center, ParentBeam = winner, BeamId = winner.Id, LoserBeam = loser };
            winner.LinkParts.Add(bg);
            _m.LinkParts.Add(bg);
        }
        var opposite = (Side)(-(int)side);
        if (!_m.LinkParts.Any(t => t.Center.Same(center) && t.Direction == opposite))
        {
            var b = new LinkPart { Direction = opposite, Kind = LinkPartKind.B, Name = "B", Center = center, ParentBeam = winner, BeamId = winner.Id };
            winner.LinkParts.Add(b);
            _m.LinkParts.Add(b);
        }
    }
}
