using JwSteel.Core.Geometry;
using JwSteel.Core.Model;

namespace JwSteel.Core.Analysis;

public sealed partial class FloorAnalyzer
{
    private readonly Dictionary<Hole, (Brace Brace, bool IsStart)> _holeOwners = new();

    private double HalfPitch => _o.HolePitch / (2 * _o.Scale);

    // ------------------------------------------------------------------ 連結の識別

    private void ParseBraces()
    {
        _m.BraceMethodUsed = null;
        var pairs = FindCrossPairs(_braceLines, Cancellation);
        if (pairs.Count == 0) return;

        var configured = _o.BraceParsing;
        var other = configured == BraceParsing.CenterPoint ? BraceParsing.OnBeam : BraceParsing.CenterPoint;
        if (ParseBracesBy(configured, pairs) > 0) { _m.BraceMethodUsed = configured; return; }

        // 設定の方式で 1 件も取れないときは、もう一方の方式で試す
        ResetBraces();
        int n = ParseBracesBy(other, pairs);
        if (n > 0)
        {
            _m.BraceMethodUsed = other;
            Say($"連結の線 {pairs.Count}組を「{Label(configured)}」では識別できないため、「{Label(other)}」で識別しました（連結 {n}件）");
            return;
        }
        ResetBraces();
        Say($"連結の線 {pairs.Count}組が見つかりましたが、どちらの解析方式（梁端部・通り芯交点）でも連結を識別できません");
    }

    private static string Label(BraceParsing m) => m == BraceParsing.CenterPoint ? "通り芯交点" : "梁端部";

    private void ResetBraces()
    {
        _m.Braces.Clear();
        _holeOwners.Clear();
        _m.BraceShiftBlockedBeams.Clear();
        foreach (var beam in Raw.Concat(_m.Beams).Distinct())
            beam.Holes.RemoveAll(h => h.Origin == HoleOrigin.Brace);
    }

    private int ParseBracesBy(BraceParsing method, List<(Seg First, Seg Second, Pt Cross)> pairs)
    {
        bool br8 = _o.BraceKind == BraceKind.BR8;
        Func<Seg, Brace?> build = method == BraceParsing.CenterPoint
            ? (br8 ? BuildBr8Center : BuildVplCenter)
            : BuildOnBeam;
        bool useLonger = method == BraceParsing.CenterPoint && !br8;

        foreach (var pair in pairs)
        {
            string group = Guid.NewGuid().ToString();
            var first = build(pair.First);
            if (first != null) { first.GroupId = group; _m.Braces.Add(first); }
            var second = build(pair.Second);
            if (second != null) { second.GroupId = group; _m.Braces.Add(second); }

            // × の 2 本は同じ長さの部材にそろえる
            double l1 = first?.Length ?? 0, l2 = second?.Length ?? 0;
            if (useLonger)
            {
                double max = Math.Max(0, Math.Max(first != null ? l1 : 0, second != null ? l2 : 0));
                if (first != null) first.Length = max;
                if (second != null) second.Length = max;
            }
            else if (Math.Abs(l2 - l1) <= 30)
            {
                double min = Math.Min(l2, l1);
                if (first != null) first.Length = min;
                if (second != null) second.Length = min;
            }
        }
        return _m.Braces.Count;
    }

    private double BraceLength(Pt a, Pt b) => Math.Round(Math.Round(a.DistanceTo(b), 1) * _o.Scale - Brace.FittingLength, 0);

    private static (Pt First, Pt Last) ByX(Seg s) => s.A.X <= s.B.X ? (s.A, s.B) : (s.B, s.A);

    // ------------------------------------------------------------------ 通り芯交点方式（線の端点 = 梁の接触点）

    private Brace? BuildBr8Center(Seg line)
    {
        var (p1, p2) = ByX(line);
        var startTouch = _m.Touches.FirstOrDefault(t => p1.Near(t.Point, _o.Scale));
        if (startTouch == null) return null;
        var endTouch = _m.Touches.FirstOrDefault(t => p2.Near(t.Point, _o.Scale));
        if (endTouch == null) return null;

        double half = HalfPitch, shift = _o.U(_o.BraceOffset), offset84 = 84 / _o.Scale;
        var result = new Brace();

        double startX, startY;
        Hole startHole;
        var startWinner = startTouch.Winner;
        if (startWinner.Direction == BeamDirection.Horizontal)
        {
            bool above = p2.Y > startWinner.Center;
            startX = startTouch.Point.X + shift;
            startY = above ? startWinner.Center + half : startWinner.Center - half;
            result.StartPosition = above ? Side.Up : Side.Down;
            startHole = AppendBraceHole(startTouch, false, true, out double moved);
            startX += moved;
        }
        else
        {
            startX = startTouch.Point.X + half;
            double moved;
            if (p2.Y > p1.Y)
            {
                startY = startTouch.Loser.Center + offset84;
                startTouch.WinnerHole!.HasNextBraceHole = true;
                startHole = AppendBraceHole(startTouch, false, true, out moved);
            }
            else
            {
                startY = startTouch.Loser.Center - shift;
                startTouch.WinnerHole!.HasPrevBraceHole = true;
                startHole = AppendBraceHole(startTouch, true, false, out moved);
            }
            startY += moved;
        }

        double endX, endY;
        Hole endHole;
        var endWinner = endTouch.Winner;
        if (endWinner.Direction == BeamDirection.Horizontal)
        {
            bool above = p1.Y > endWinner.Center;
            endY = above ? endWinner.Center + half : endWinner.Center - half;
            result.EndPosition = above ? Side.Up : Side.Down;
            endX = endTouch.Loser.Center - offset84;
            endTouch.WinnerHole!.HasPrevBraceHole = true;
            endHole = AppendBraceHole(endTouch, true, true, out double moved);
            endX += moved;
        }
        else
        {
            endX = endWinner.Center - half;
            result.EndPosition = Side.Left;
            double moved;
            if (p1.Y > p2.Y)
            {
                endY = endTouch.Loser.Center + shift;
                endHole = AppendBraceHole(endTouch, false, true, out moved);
            }
            else
            {
                endY = endTouch.Loser.Center - shift;
                endTouch.WinnerHole!.HasPrevBraceHole = true;
                endHole = AppendBraceHole(endTouch, true, true, out moved);
            }
            endY += moved;
        }

        result.Start = new BraceEnd { Point = new Pt(startX, startY), Hole = startHole, Position = result.StartPosition };
        _holeOwners[startHole] = (result, true);
        result.StartHole = startHole;
        result.End = new BraceEnd { Point = new Pt(endX, endY), Hole = endHole, Position = result.EndPosition };
        result.EndHole = endHole;
        _holeOwners[endHole] = (result, false);
        result.Created = true;
        result.Length = BraceLength(result.Start.Point, result.End.Point);
        result.Rising = p2.Y > p1.Y;
        return result;
    }

    private IEnumerable<Beam> ChildrenOf(Beam parent) => _m.Beams.Where(t => t.IsCutChild && ReferenceEquals(t.Parent, parent));

    /// <summary>接触点の穴から 84mm ずらした連結穴を勝ちの梁に追加する。</summary>
    private Hole AppendBraceHole(Touch touch, bool before, bool resetPaired, out double shift)
    {
        var winner = touch.Winner;
        var hole = touch.WinnerHole!.CreateShifted(before, winner, _o);
        shift = ShiftPastNearPillarHole(touch, hole, before);
        hole.Beam = winner;
        if (resetPaired) hole.IsPairedChanged = false;
        winner.Holes.Add(hole);
        if (winner.IsParent)
        {
            var child = ChildrenOf(winner).FirstOrDefault(t => t.Contains(hole.Location));
            if (child != null)
            {
                hole.Beam = child;
                child.Holes.Add(hole);
            }
        }
        return hole;
    }

    /// <summary>
    /// 連結穴のすぐ先（168mm 未満）に柱の穴があると干渉するので、柱の穴からさらに 84mm 先へ移す。
    /// 戻り値は移動量（移動先が梁の外になる場合は移動せず 0）。
    /// </summary>
    private double ShiftPastNearPillarHole(Touch touch, Hole hole, bool before)
    {
        var winner = touch.Winner;
        bool horizontal = winner.Direction == BeamDirection.Horizontal;
        double Along(Hole h) => horizontal ? h.Location.X : h.Location.Y;
        double offset = _o.U(_o.BraceOffset);
        double limit = 2 * offset;
        double dir = before ? -1 : 1;
        double gCenter = Along(touch.WinnerHole!);

        IEnumerable<Hole> candidates = winner.Holes;
        if (winner.IsParent) candidates = candidates.Concat(ChildrenOf(winner).SelectMany(t => t.Holes));
        var pillar = candidates
            .Where(h => h.IsMachining && (h.Origin == HoleOrigin.Pillar || h.Origin == HoleOrigin.DownPillar))
            .Select(h => (Hole: h, Dist: dir * (Along(h) - gCenter)))
            .Where(t => t.Dist > 0.001 && t.Dist < limit)
            .OrderBy(t => t.Dist)
            .Select(t => t.Hole)
            .FirstOrDefault();
        if (pillar == null) return 0;

        double newCenter = Along(pillar) + dir * offset;
        var newPoint = horizontal ? new Pt(newCenter, hole.Location.Y) : new Pt(hole.Location.X, newCenter);
        var segment = winner;
        if (winner.IsParent) segment = ChildrenOf(winner).FirstOrDefault(t => t.Contains(hole.Location)) ?? winner;
        if (!segment.Contains(newPoint))
        {
            _m.BraceShiftBlockedBeams.Add(segment);
            return 0;
        }
        double delta = newCenter - hole.AxisCenter;
        hole.AxisCenter = newCenter;
        hole.Location = newPoint;
        hole.LocationCenter = newPoint;
        return delta;
    }

    private double VplInset(Beam winner) => _o.U(_o.WinnerGOffset(winner.WidthClass) + _o.GEdgeDistance + _o.HolePitch);

    private Brace? BuildVplCenter(Seg line)
    {
        double vplWidth = _o.U(_o.VplWidth);
        var (p1, p2) = ByX(line);
        var startTouch = _m.Touches.FirstOrDefault(t => p1.Near(t.Point, _o.Scale));
        if (startTouch == null) return null;
        var endTouch = _m.Touches.FirstOrDefault(t => p2.Near(t.Point, _o.Scale));
        if (endTouch == null) return null;

        var result = new Brace();
        bool rising = p2.Y > p1.Y;
        double startX, startY;
        var startWinner = startTouch.Winner;
        double inset = VplInset(startWinner);
        if (startWinner.Direction == BeamDirection.Horizontal)
        {
            startX = startTouch.Point.X + vplWidth;
            startY = rising ? startWinner.Center + inset : startWinner.Center - inset;
            result.VplStart = rising ? VplPosition.DownRight : VplPosition.UpRight;
            result.StartPosition = Side.Right;
        }
        else
        {
            startX = startWinner.Center + inset;
            startY = rising ? startTouch.Loser.Center + vplWidth : startTouch.Loser.Center - vplWidth;
            result.StartPosition = rising ? Side.Up : Side.Down;
            result.VplStart = rising ? VplPosition.LeftUp : VplPosition.LeftDown;
        }

        double endX, endY;
        var endWinner = endTouch.Winner;
        inset = VplInset(endWinner);
        Side endPosition = default;
        if (endWinner.Direction == BeamDirection.Horizontal)
        {
            endX = endTouch.Loser.Center - vplWidth;
            endPosition = Side.Left;
            endY = rising ? endWinner.Center - inset : endWinner.Center + inset;
            result.VplEnd = rising ? VplPosition.UpLeft : VplPosition.DownLeft;
        }
        else
        {
            endX = endWinner.Center - inset;
            if (rising)
            {
                endY = endTouch.Point.Y - vplWidth;
                endPosition = Side.Down;
                result.VplEnd = VplPosition.RightDown;
            }
            else
            {
                endY = endTouch.Point.Y + vplWidth;
                // 従来の動作のまま：この場合は終点ではなく始点側の位置が「上」になる
                result.StartPosition = Side.Up;
                result.VplEnd = VplPosition.RightUp;
            }
        }
        result.EndPosition = endPosition;
        var sp = new Pt(startX, startY);
        var ep = new Pt(endX, endY);
        result.Start = new BraceEnd { Point = sp, OriginalPoint = sp, Position = result.StartPosition };
        result.End = new BraceEnd { Point = ep, OriginalPoint = ep, Position = result.EndPosition };
        result.Created = true;
        result.Length = BraceLength(sp, ep);
        result.Rising = rising;
        return result;
    }

    // ------------------------------------------------------------------ 梁端部方式（線の端点 = 負けの梁の端）

    private Brace? BuildOnBeam(Seg line)
    {
        var (first, last) = ByX(line);
        var startTouch = FindTouchForPoint(first);
        var endTouch = FindTouchForPoint(last);
        if (startTouch == null || endTouch == null) return null;
        bool br8 = _o.BraceKind == BraceKind.BR8;
        var start = br8 ? Br8End(first, startTouch, true) : VplEnd(first, startTouch, true);
        var end = br8 ? Br8End(last, endTouch, false) : VplEnd(last, endTouch, false);
        if (start is null || end is null || start.Hole is null || end.Hole is null) return null;

        var brace = new Brace
        {
            Start = start, End = end,
            StartPosition = start.Position, EndPosition = end.Position,
            StartHole = start.Hole, EndHole = end.Hole,
            Created = true,
        };
        start.OriginalPoint = start.Point;
        end.OriginalPoint = end.Point;
        if (br8)
        {
            _holeOwners.TryAdd(start.Hole, (brace, true));
            _holeOwners.TryAdd(end.Hole, (brace, false));
        }
        else
        {
            // VPL は穴を使わない（仮の穴は端点の計算にだけ使う）
            start.Hole = null;
            end.Hole = null;
            brace.VplStart = start.Vpl;
            brace.VplEnd = end.Vpl;
        }
        double dist = start.Point.DistanceTo(end.Point);
        if (double.IsNaN(dist) || double.IsInfinity(dist)) dist = 0;
        double dl = Math.Round(dist, 1) * _o.Scale - Brace.FittingLength;
        brace.Length = Math.Round(dl / 10.0) * 10; // 梁端部方式は 10mm 単位
        return brace;
    }

    private Touch? FindTouchForPoint(Pt pt)
    {
        foreach (var touch in _m.Touches)
        {
            if (!touch.Loser.ContainsLoose(pt)) continue;
            var c = touch.Contact;
            if (double.IsNaN(c.InitialLoserEnd)) continue;
            double along = Math.Round(c.IsLoserHorizontal ? pt.X : pt.Y, 2);
            if (Math.Abs(c.InitialLoserEnd - along) <= 0.05) return touch;
        }
        return null;
    }

    private BraceEnd? Br8End(Pt pt, Touch touch, bool isStart)
    {
        double half = HalfPitch, shift = _o.U(_o.BraceOffset);
        var end = new BraceEnd { Touch = touch };
        var winner = touch.Winner;
        bool NearLoser(Hole h) => Math.Abs(h.AxisCenter - touch.LoserCenter) * _o.Scale <= 168;

        if (winner.Direction == BeamDirection.Horizontal)
        {
            double center = winner.Center;
            end.Position = pt.Y > center ? Side.Up : Side.Down;
            double y = center + (end.Position == Side.Up ? half : -half);
            var nearest = winner.Holes
                .Where(h => h.Origin != HoleOrigin.Brace)
                .Where(h => isStart ? h.AxisCenter > pt.X : h.AxisCenter < pt.X)
                .OrderBy(h => h.AxisCenter * (isStart ? 1 : -1))
                .FirstOrDefault();
            double offset = isStart ? shift : -shift;
            double x = (nearest != null && NearLoser(nearest) ? nearest.Location.X : touch.Point.X) + offset;
            end.Hole = CreateBraceHole(touch, x, center, isStart);
            end.Point = new Pt(x, y);
            return end;
        }
        if (winner.Direction == BeamDirection.Vertical)
        {
            double center = winner.Center;
            end.Position = isStart ? Side.Right : Side.Left;
            double x = center + (isStart ? half : -half);
            double loserCenter = touch.Loser.Center;
            bool upward = pt.Y > loserCenter;
            var nearest = winner.Holes
                .Where(h => h.Origin != HoleOrigin.Brace)
                .Where(h => upward ? h.AxisCenter > pt.Y : h.AxisCenter < pt.Y)
                .OrderBy(h => h.AxisCenter * (upward ? 1 : -1))
                .FirstOrDefault();
            double offset = upward ? shift : -shift;
            double y = (nearest != null && NearLoser(nearest) ? nearest.Location.Y : touch.Point.Y) + offset;
            end.Hole = CreateBraceHole(touch, center, y, isStart);
            end.Point = new Pt(x, y);
            return end;
        }
        return null;
    }

    private BraceEnd? VplEnd(Pt pt, Touch touch, bool isStart)
    {
        double vplWidth = _o.U(_o.VplWidth);
        var end = new BraceEnd { Touch = touch, Hole = new Hole() };
        var winner = touch.Winner;
        var loser = touch.Loser;
        double inset = VplInset(winner);
        bool loserIsStart = touch.LoserIsStart;
        if (winner.Direction == BeamDirection.Horizontal)
        {
            end.Position = isStart ? Side.Right : Side.Left;
            end.Vpl = (isStart, loserIsStart) switch
            {
                (true, true) => VplPosition.DownRight,
                (true, false) => VplPosition.UpRight,
                (false, true) => VplPosition.DownLeft,
                (false, false) => VplPosition.UpLeft,
            };
            double y = loserIsStart ? winner.Center + inset : winner.Center - inset;
            double x = isStart ? loser.Center + vplWidth : loser.Center - vplWidth;
            end.Point = new Pt(x, y);
            return end;
        }
        if (winner.Direction == BeamDirection.Vertical)
        {
            bool upward = pt.Y > loser.Center;
            end.Position = upward ? Side.Up : Side.Down;
            end.Vpl = (loserIsStart, upward) switch
            {
                (true, true) => VplPosition.LeftUp,
                (true, false) => VplPosition.LeftDown,
                (false, true) => VplPosition.RightUp,
                (false, false) => VplPosition.RightDown,
            };
            double y = upward ? loser.Center + vplWidth : loser.Center - vplWidth;
            double x = loserIsStart ? winner.Center + inset : winner.Center - inset;
            end.Point = new Pt(x, y);
            return end;
        }
        return null;
    }

    private Hole CreateBraceHole(Touch touch, double x, double y, bool isStart)
    {
        var hole = Hole.ForBrace(x, y);
        hole.AxisCenter = touch.Winner.Direction == BeamDirection.Horizontal ? x : y;
        var beam = touch.HasJoint ? (isStart ? touch.Joint?.After : touch.Joint?.Before) : touch.Winner;
        if (beam == null) return hole;
        hole.Beam = beam;
        if (!beam.Holes.Contains(hole)) beam.Holes.Add(hole);
        return hole;
    }

    // ------------------------------------------------------------------ 近すぎる連結穴の統合

    /// <summary>同じ梁の連結穴が 43mm 未満で並ぶときは、片方の穴を共用する。</summary>
    private void PairCloseBraceHoles()
    {
        foreach (var beam in _m.Beams) beam.BraceHoleCount = beam.Holes.Count(h => h.Origin == HoleOrigin.Brace);
        double threshold = Math.Round(_o.BraceSpacing / _o.Scale, 2);
        foreach (var beam in _m.Beams.Where(t => t.BraceHoleCount > 1).ToList())
        {
            var ordered = beam.Holes.Where(h => h.Origin == HoleOrigin.Brace).OrderBy(h => h.AxisCenter).ToList();
            var pairs = new List<(Hole Replaced, Hole Partner)>();
            for (int i = 0; i < ordered.Count - 1; i++)
            {
                var h1 = ordered[i]; var h2 = ordered[i + 1];
                double diff = Math.Abs(h2.AxisCenter - h1.AxisCenter);
                if (diff != 0 && diff < threshold)
                {
                    h1.Paired = h2;
                    h2.Paired = h1;
                    pairs.Add((h1, h2));
                }
            }
            foreach (var (replaced, partner) in pairs)
            {
                if (!_holeOwners.TryGetValue(replaced, out var owner)) continue;
                replaced.IsPairedChanged = true;
                if (owner.IsStart) owner.Brace.ReplaceStartHole(partner, HalfPitch, _o.Scale);
                else owner.Brace.ReplaceEndHole(partner, HalfPitch, _o.Scale);
            }
        }
    }

    // ------------------------------------------------------------------ 最終補正・梁番号

    private static readonly char[] Letters =
    {
        'A','B','C','D','E','F','G','H','J','K','L','M','N','P','Q','R','S','T','U','V','W','X','Y','Z'
    };

    /// <summary>0 → A、1 → B … 23 → Z、24 → AA（I と O は使わない）。zeroIsEmpty なら 0 → 空、1 → A。</summary>
    internal static string Suffix(int index, bool zeroIsEmpty)
    {
        if (!zeroIsEmpty) index++;
        var chars = new List<char>();
        while (index > 0)
        {
            index--;
            chars.Add(Letters[index % Letters.Length]);
            index /= Letters.Length;
        }
        chars.Reverse();
        return new string(chars.ToArray());
    }

    private void Revise()
    {
        int module = (int)_o.KSpan / 2;
        foreach (var beam in _m.Beams)
        {
            beam.RebuildMachining();
            if (beam.Direction == BeamDirection.Horizontal)
            {
                double span = beam.TopRight.X - beam.TopLeft.X;
                beam.ScaledWidth = Math.Round(span * _o.Scale, 0);
                beam.Width = Math.Round(span, 2);
            }
            else if (beam.Direction == BeamDirection.Vertical)
            {
                double span = beam.TopLeft.Y - beam.BottomLeft.Y;
                beam.ScaledHeight = Math.Round(span * _o.Scale, 0);
                beam.Height = Math.Round(span, 2);
            }
            beam.Length = Math.Max(beam.ScaledHeight, beam.ScaledWidth);
            beam.CoreLength = Math.Round(Math.Round(beam.EndCenter - beam.StartCenter, 2) * _o.Scale, 0);
            beam.InitialCode = InitialCode(beam, module);
        }
        AssignCodes(_m.Beams);
    }

    /// <summary>端部の種類＋芯々長さ（モジュール数＋端数）から仮の梁番号を作る。例：BG4A、B3+455</summary>
    public static string InitialCode(Beam beam, int module)
    {
        static string Mark(EndKind k) => k == EndKind.Center ? "B" : k.ToString();
        string s = Mark(beam.StartKind), e = Mark(beam.EndKind);
        string prefix = s == e ? (s == "J" ? "JJ" : s) : (s + e) switch { "GB" => "BG", "JB" => "BJ", "JG" => "GJ", var p => p };
        double rest = beam.CoreLength % module;
        int units = (int)beam.CoreLength / module;
        return rest == 0 ? $"{prefix}{units}A" : $"{prefix}{units}+{Math.Round(rest, 0)}";
    }

    /// <summary>仮番号が同じ梁を、穴の構成（シグネチャ）ごとに A・B・C… で区別する。</summary>
    public static void AssignCodes(List<Beam> beams)
    {
        foreach (var group in beams.GroupBy(t => t.InitialCode).ToList())
        {
            if (group.Count() == 1)
            {
                var only = group.First();
                only.Signature = only.ComputeSignature();
                only.Code = group.Key;
                continue;
            }
            foreach (var b in group) b.Signature = b.ComputeSignature();
            // 並び順に左右されないよう、シグネチャの文字列順で枝番を振る
            var bySignature = group.GroupBy(b => b.Signature).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            string baseCode = group.Key.EndsWith('A') ? group.Key[..^1] : group.Key;
            if (bySignature.Count == 1)
            {
                foreach (var b in bySignature[0]) b.Code = baseCode;
                continue;
            }
            bool hasRest = baseCode.Contains('+');
            for (int i = 0; i < bySignature.Count; i++)
            {
                string code = baseCode + Suffix(i, hasRest);
                foreach (var b in bySignature[i]) b.Code = code;
            }
        }
    }
}
