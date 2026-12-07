using System.Text;
using System.Text.RegularExpressions;
using JwSteel.Core.Geometry;
using JwSteel.Core.Model;
using JwSteel.Jww;

namespace JwSteel.Core.Analysis;

public sealed partial class FloorAnalyzer
{
    private const double NearCutStep = 5, NearCutLimit = 20;
    private const double DownPillarCenterTolerance = 0.02;
    private const double CenterDistanceWeight = 0.01;

    // ------------------------------------------------------------------ 切断（継手）

    private void DetectCuttings()
    {
        IEnumerable<CutMark> marks = _o.CuttingDrawing == DrawingMethod.Line ? TrianglesFromLines(_cuttingLines) : CutMarksFromSolids();
        var distinct = new List<CutMark>();
        var keys = new HashSet<string>();
        foreach (var m in marks)
            if (keys.Add(m.Key)) distinct.Add(m);
        _m.CutMarks = distinct;

        AssignCuttings(_o.NearCutMax);
        _m.NearCutMaxUsed = _o.NearCutMax;
        if (!_o.AutoParse || distinct.Count == 0 || Raw.Any(b => b.HasCut)) return;

        // 自動解析：継手があるのに切断梁が見つからないときは、近接距離を少しずつ広げて試す
        double near = _o.NearCutMax;
        while (near < NearCutLimit)
        {
            near = Math.Min(near + NearCutStep, NearCutLimit);
            AssignCuttings(near);
            int cut = Raw.Count(b => b.HasCut);
            if (cut == 0) continue;
            _m.NearCutMaxUsed = near;
            Say($"継手 {distinct.Count}個に対して切断梁が見つからないため、継手の近接距離を {_o.NearCutMax} → {near} に広げました（切断梁 {cut}本）");
            return;
        }
        Say($"継手 {distinct.Count}個が見つかりましたが、継手の近接距離を {NearCutLimit} まで広げても切断梁が見つかりません");
    }

    /// <summary>線の端点をつないだグラフから三角形を探す。</summary>
    private static List<CutMark> TrianglesFromLines(List<Seg> lines)
    {
        var index = new Dictionary<(double, double), int>();
        var nodes = new List<Pt>();
        var adj = new List<List<int>>();
        int Node(Pt p)
        {
            var key = (p.X + 0.0, p.Y + 0.0);
            if (!index.TryGetValue(key, out int id))
            {
                id = nodes.Count; index[key] = id; nodes.Add(p); adj.Add(new List<int>());
            }
            return id;
        }
        foreach (var s in lines)
        {
            int a = Node(s.A), b = Node(s.B);
            if (!adj[a].Contains(b)) adj[a].Add(b);
            if (!adj[b].Contains(a)) adj[b].Add(a);
        }
        var result = new List<CutMark>();
        var seen = new HashSet<(int, int, int)>();
        for (int a = 0; a < nodes.Count; a++)
            foreach (int b in adj[a])
            {
                if (b == a) continue;
                foreach (int c in adj[b])
                {
                    if (c == a || c == b || !adj[c].Contains(a)) continue;
                    var t = new[] { a, b, c };
                    Array.Sort(t);
                    if (!seen.Add((t[0], t[1], t[2]))) continue;
                    result.Add(new CutMark(new[] { nodes[a], nodes[b], nodes[c] }));
                }
            }
        return result;
    }

    private IEnumerable<CutMark> CutMarksFromSolids()
    {
        if (!_hasSolids && _blockRefs.Count == 0) return Array.Empty<CutMark>();
        if (_hasSolids && _pillarAndCuttingSameColor)
            return _leftoverTriangles.Select(b => new CutMark(b.Points)).Where(d => d.IsValid).ToList();
        if (_cuttingSolids.Count > 0)
            return _cuttingSolids.Select(s => CutMark.FromSolid(s)).Where(d => d.IsValid).ToList();

        var marks = new List<CutMark>();
        foreach (var placement in _blockRefs)
            if (_blockCuttingSolids.TryGetValue(placement.Number, out var solids))
            {
                var pts = solids.SelectMany(s => new[]
                {
                    PillarBlock.Transform(s.StartX, s.StartY, placement), PillarBlock.Transform(s.EndX, s.EndY, placement),
                    PillarBlock.Transform(s.P2X, s.P2Y, placement), PillarBlock.Transform(s.P3X, s.P3Y, placement)
                });
                marks.Add(new CutMark(pts, distinct: true));
            }
        foreach (var placement in _blockRefs)
            if (_blockCuttingLines.TryGetValue(placement.Number, out var lines))
            {
                var pts = lines.SelectMany(l => new[]
                {
                    PillarBlock.Transform(l.X1, l.Y1, placement), PillarBlock.Transform(l.X2, l.Y2, placement)
                });
                marks.Add(new CutMark(pts, distinct: true));
            }
        return marks;
    }

    private void AssignCuttings(double nearMm)
    {
        double near = _o.U(nearMm);
        foreach (var mark in _m.CutMarks)
        {
            if (!mark.IsValid || mark.Tip is null) continue;
            foreach (var beam in Raw)
            {
                if (mark.Points.All(beam.Contains) || !mark.TouchesEdgeOf(beam, near)) continue;
                bool across = beam.Direction == BeamDirection.Horizontal
                    ? mark.Facing is Side.Up or Side.Down
                    : mark.Facing is Side.Left or Side.Right;
                if (!across) continue;
                beam.HasCut = true;
                beam.CutPoints.Add(mark.Tip);
                break;
            }
        }
    }

    /// <summary>切断点のある梁を子梁に分ける。親梁は出力しない。</summary>
    private void SplitCutBeams()
    {
        var cutBeams = Raw.Where(t => t.HasCut).ToList();
        foreach (var beam in cutBeams) _m.Beams.AddRange(Split(beam));
        _m.Beams.AddRange(Raw.Where(t => !t.IsParent));
        _m.ParentBeams = cutBeams;
        _m.BCount = _m.LinkParts.Count(t => t.Kind == LinkPartKind.B);
        _m.BGCount = _m.LinkParts.Count(t => t.Kind == LinkPartKind.BG);
    }

    private List<Beam> Split(Beam beam)
    {
        var children = new List<Beam>();
        var touches = beam.Touches.ToList();
        double maxDiff = _o.U(_o.MaxError);
        beam.IsParent = true;
        bool h = beam.Direction == BeamDirection.Horizontal;
        if (!beam.IsAxisAligned) return children;

        beam.CutPoints = (h ? beam.CutPoints.OrderBy(t => t.X) : beam.CutPoints.OrderBy(t => t.Y)).ToList();
        double start = h ? beam.TopLeft.X : beam.BottomLeft.Y;
        var cuts = new List<double>();
        for (int i = 0; i < beam.CutPoints.Count; i++)
        {
            if (h)
            {
                // 切断位置が負けの梁の芯とわずかにずれているときは芯に合わせる
                double target = beam.CutPoints[i].X;
                var near = touches.Where(x => Math.Abs(x.LoserCenter - target) < maxDiff).OrderBy(x => Math.Abs(x.LoserCenter - target)).FirstOrDefault();
                if (near != null) beam.CutPoints[i].X = near.LoserCenter;
            }
            double end = h ? beam.CutPoints[i].X : beam.CutPoints[i].Y;
            cuts.Add(end);
            var child = Beam.FromCut(beam, start, end, cuts.Contains(start), cuts.Contains(end));
            var joint = new CutJoint { Coordinate = end, Before = child };
            if (beam.Joints.Count > 0) beam.Joints[^1].After = child;
            beam.Joints.Add(joint);
            child.Code = beam.Code + "-" + (i + 1);
            var own = h
                ? touches.Where(t => Math.Round(t.LoserCenter, 2) > Math.Round(child.StartCenter, 2) && Math.Round(t.LoserCenter, 2) < Math.Round(child.EndCenter, 2)).ToList()
                : touches.Where(t => t.LoserCenter > Math.Round(child.StartCenter, 2) && t.LoserCenter < Math.Round(child.EndCenter, 2)).ToList();
            child.Touches.AddRange(own);
            foreach (var t in own) t.Winner = child;
            children.Add(child);
            if (h)
            {
                var at = touches.Find(t => Math.Round(t.LoserCenter, 2) == Math.Round(end, 2));
                if (at != null) { at.Joint = joint; at.HasJoint = true; }
            }
            start = end;
        }
        double far = h ? beam.TopRight.X : beam.TopLeft.Y;
        var last = Beam.FromCut(beam, start, far, true, false);
        if (beam.Joints.Count > 0) beam.Joints[^1].After = last;
        last.Code = beam.Code + "-" + (beam.CutPoints.Count + 1);
        var rest = h
            ? touches.Where(t => t.LoserCenter > Math.Round(last.StartCenter, 2) && t.LoserCenter < far).ToList()
            : touches.Where(t => t.LoserCenter > Math.Round(last.StartCenter, 2) && t.LoserCenter < Math.Round(far, 2)).ToList();
        last.Touches.AddRange(rest);
        foreach (var t in rest) t.Winner = last;
        children.Add(last);

        // 切断位置の両側に継手の B 金物を置く
        foreach (var cp in beam.CutPoints)
        {
            var z = h ? new Pt(cp.X, beam.Center) : new Pt(beam.Center, cp.Y);
            foreach (var side in h ? new[] { Side.Up, Side.Down } : new[] { Side.Left, Side.Right })
            {
                var existing = beam.LinkParts.Where(t => t.Center.Near(z, _o.Scale) && t.Direction == side).ToList();
                if (existing.Count > 0)
                {
                    existing.ForEach(t => t.IsJoint = true);
                    continue;
                }
                var part = new LinkPart { Direction = side, Kind = LinkPartKind.B, Name = "B", Center = z, ParentBeam = beam, BeamId = beam.Id, IsJoint = true };
                beam.LinkParts.Add(part);
                if (!_m.LinkParts.Any(t => t.Center.Same(part.Center) && t.Direction == part.Direction)) _m.LinkParts.Add(part);
            }
        }
        return children;
    }

    // ------------------------------------------------------------------ 柱符号の文字

    private static readonly Regex PillarLabelPattern =
        new(@"^C\d+[A-Z]?(-\d+(\.\d+)?([X*]\d+(\.\d+)?)?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>柱符号（C1、C3-280 など）かどうか。全角・各種のハイフンは半角にそろえて判定する。</summary>
    public static bool IsPillarLabel(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text.Trim())
        {
            char c = ch;
            if (c >= '！' && c <= '～') c = (char)(c - 0xFEE0);
            else if ("－‐‑–—―ーｰ−".IndexOf(c) >= 0) c = '-';
            else if (c == '×') c = 'X';
            if (char.IsWhiteSpace(c)) continue;
            sb.Append(c);
        }
        return PillarLabelPattern.IsMatch(sb.ToString());
    }

    private List<JwwText> SelectPillarLabels(List<JwwText> texts)
    {
        var byText = texts.Where(m => IsPillarLabel(m.Text)).ToList();
        if (byText.Count > 0) return byText;
        return _o.TextColor >= 0 ? texts.Where(m => m.PenColor == _o.TextColor).ToList() : new List<JwwText>();
    }

    private void ParseTags()
    {
        _m.Tags.Clear();
        foreach (var t in _tagTexts)
        {
            var tag = new TextTag { Origin = new Pt(t.X1, t.Y1), Terminal = new Pt(t.X2, t.Y2), Title = t.Text };
            double cx = 0, cy = 0;
            if (tag.Origin.X == tag.Terminal.X)
            {
                cx = tag.Terminal.X; cy = tag.Terminal.Y - (tag.Terminal.Y - tag.Origin.Y) / 2;
                tag.Direction = BeamDirection.Vertical;
            }
            if (tag.Origin.Y == tag.Terminal.Y)
            {
                cy = tag.Terminal.Y; cx = tag.Terminal.X - (tag.Terminal.X - tag.Origin.X) / 2;
                tag.Direction = BeamDirection.Horizontal;
            }
            tag.Center = new Pt(cx, cy);
            SetTextBox(tag, t);
            _m.Tags.Add(tag);
        }
    }

    /// <summary>文字の外接矩形（基線＋文字高さ）を求める。</summary>
    private static void SetTextBox(TextTag tag, JwwText t)
    {
        double sx = t.X1, sy = t.Y1, ex = t.X2, ey = t.Y2;
        double len = Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy));
        if (len <= 0) { tag.MinX = tag.MaxX = sx; tag.MinY = tag.MaxY = sy; return; }
        string s = t.Text ?? "";
        double h = 0;
        if (s.Length > 0)
        {
            double widthUnits = s.Sum(c => c < 0x80 || (c >= 0xFF61 && c <= 0xFF9F) ? 0.5 : 1.0);
            double designLen = widthUnits * t.SizeX + (s.Length - 1) * t.Spacing;
            h = t.SizeX > 0 && t.SizeY > 0 && designLen > 0 ? t.SizeY * len / designLen : 2 * len / s.Length;
        }
        double ux = -(ey - sy) / len * h, uy = (ex - sx) / len * h;
        var xs = new[] { new Pt(sx, sy).X, new Pt(ex, ey).X, new Pt(sx + ux, sy + uy).X, new Pt(ex + ux, ey + uy).X };
        var ys = new[] { new Pt(sx, sy).Y, new Pt(ex, ey).Y, new Pt(sx + ux, sy + uy).Y, new Pt(ex + ux, ey + uy).Y };
        tag.MinX = xs.Min(); tag.MaxX = xs.Max(); tag.MinY = ys.Min(); tag.MaxY = ys.Max();
    }

    /// <summary>文字を最も近い柱に 1 対 1 で対応付ける（近い組から順に確定）。</summary>
    private void MatchTagsToPillars()
    {
        if (_m.Pillars.Count == 0 || _m.Tags.Count == 0) return;
        double configured = 2 * _o.U(_o.TextMaxDistance);
        var boxes = new Dictionary<Pillar, (double MinX, double MinY, double MaxX, double MaxY)>();
        foreach (var p in _m.Pillars.Where(p => !p.HasTag))
        {
            var pts = p.OutlinePoints().ToList();
            if (pts.Count == 0) continue;
            boxes[p] = (pts.Min(q => q.X), pts.Min(q => q.Y), pts.Max(q => q.X), pts.Max(q => q.Y));
        }

        var candidates = new List<(TextTag Tag, Pillar Pillar, double Cost)>();
        foreach (var tag in _m.Tags.Where(t => !t.HasPillar))
        {
            double tagHeight = tag.Direction == BeamDirection.Vertical ? tag.MaxX - tag.MinX : tag.MaxY - tag.MinY;
            double maxGap = Math.Max(configured, 2 * tagHeight);
            foreach (var (pillar, b) in boxes)
            {
                if (pillar.Kind == PillarKind.K && pillar.Direction != tag.Direction) continue;
                double dx = Math.Max(0, Math.Max(b.MinX - tag.MaxX, tag.MinX - b.MaxX));
                double dy = Math.Max(0, Math.Max(b.MinY - tag.MaxY, tag.MinY - b.MaxY));
                double gap = Math.Sqrt(dx * dx + dy * dy);
                if (gap > maxGap) continue;
                double cx = (tag.MinX + tag.MaxX) / 2 - (b.MinX + b.MaxX) / 2, cy = (tag.MinY + tag.MaxY) / 2 - (b.MinY + b.MaxY) / 2;
                candidates.Add((tag, pillar, gap + CenterDistanceWeight * Math.Sqrt(cx * cx + cy * cy)));
            }
        }
        foreach (var c in candidates.OrderBy(c => c.Cost))
        {
            if (c.Tag.HasPillar || c.Pillar.HasTag) continue;
            c.Tag.Pillar = c.Pillar;
            c.Pillar.TagName = c.Tag.Title;
            c.Pillar.HasTag = true;
        }
    }

    // ------------------------------------------------------------------ × 印（追加穴・下階柱）

    private void ParseAddedHoles()
    {
        var marks = FindCrossPairs(_addedHoleLines, Cancellation)
            .Select(p => new AddedHoleMark { Center = p.Cross, Line1 = p.First, Line2 = p.Second }).ToList();
        foreach (var beam in _m.Beams)
            foreach (var mark in marks.Where(m => !m.HasBeam && beam.Contains(m.Center)))
            {
                mark.HasBeam = true;
                mark.Beam = beam;
                mark.HoleCenter = beam.Direction == BeamDirection.Horizontal
                    ? new Pt(mark.Center.X, beam.Center)
                    : new Pt(beam.Center, mark.Center.Y);
                beam.AddHole(mark.HoleCenter, HoleOrigin.AddedMark, mark.Center);
                _m.AddedHoles.Add(mark);
            }
    }

    private void ParseDownPillars()
    {
        var marks = FindCrossPairs(_downPillarLines, Cancellation)
            .Select(p => new DownPillarMark { Center = p.Cross, Line1 = p.First, Line2 = p.Second }).ToList();
        _m.DownPillars = marks;

        foreach (var beam in _m.Beams)
            foreach (var mark in marks.Where(m => !m.HasBeam && beam.Contains(m.Center)))
            {
                mark.HasBeam = true;
                mark.Beam = beam;
                beam.AddHole(mark.Center, HoleOrigin.DownPillar);
            }

        foreach (var mark in marks.Where(m => m.HasBeam))
        {
            double offset = mark.Beam!.Direction == BeamDirection.Horizontal ? mark.Center.Y - mark.Beam.Center : mark.Center.X - mark.Beam.Center;
            if (Math.Abs(offset) <= DownPillarCenterTolerance) mark.IsOnBeamCenter = true;
        }

        // 梁芯上の下階柱で、この階に柱がない位置には柱と同じ穴・金物を置く
        var centerMarks = marks.Where(t => t.IsOnBeamCenter).ToList();
        var pillarCenters = _m.Pillars.SelectMany(p => p.CenterPoints).ToList();
        foreach (var mark in centerMarks)
            if (pillarCenters.Any(c => c.Near(mark.Center, _o.Scale)))
                mark.HasPillar = true;
        foreach (var mark in centerMarks.Where(t => !t.HasPillar).ToList())
        {
            if (HasLinkPartNear(mark.Center)) continue;
            mark.Beam!.AddHole(mark.Center, HoleOrigin.Pillar, null, false, false);
            AddBLinkPair(mark.Beam, mark.Center, isDownPillar: true);
        }
    }
}
