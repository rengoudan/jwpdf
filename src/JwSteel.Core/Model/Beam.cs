using System.Globalization;
using System.Text;
using JwSteel.Core.Geometry;
using JwSteel.Core.Settings;

namespace JwSteel.Core.Model;

/// <summary>解析で見つけた矩形（4 交点）。長辺が梁の長さ、短辺が梁の幅になる。</summary>
public sealed class FoundRectangle
{
    public IReadOnlyList<Pt> Points { get; }
    public Pt CenterPoint { get; }
    /// <summary>長辺</summary>
    public double Long { get; }
    /// <summary>短辺</summary>
    public double Short { get; }
    /// <summary>長辺と X 軸の角度（0～180）</summary>
    public double Angle { get; }

    public FoundRectangle(IReadOnlyList<Pt> points, double angleTolerance)
    {
        Points = points;
        CenterPoint = new Pt(points.Average(p => p.X), points.Average(p => p.Y));
        var edges = new[]
        {
            new Seg(points[0], points[1]), new Seg(points[1], points[2]),
            new Seg(points[2], points[3]), new Seg(points[3], points[0])
        };
        var byLength = edges.OrderByDescending(e => e.Length).ToList();
        Long = byLength[0].Length;
        Short = byLength[^1].Length;
        Angle = byLength[0].Angle(angleTolerance, out _);
    }
}

/// <summary>
/// 梁。水平の梁は左が起点・右が終点、垂直の梁は下が起点・上が終点。
/// 穴グループ（<see cref="Holes"/>）から実際のドリル列（<see cref="Columns"/>）を計算して加工 CSV を出す。
/// </summary>
public sealed class Beam : RectShape
{
    private readonly AnalysisOptions _o;

    public AnalysisOptions Options => _o;

    public string Code { get; set; } = "";
    /// <summary>端の種類と K 柱間隔から決まる基本の梁符号（同形状グループの英字を付ける前）</summary>
    public string InitialCode { get; set; } = "";
    /// <summary>工区</summary>
    public string Zone { get; set; } = "";
    /// <summary>実長（mm）</summary>
    public double Length { get; set; }
    /// <summary>幅・高さの mm 換算（矩形から作った時点の値。最終補正で長さ方向だけ更新する）</summary>
    public double ScaledWidth { get; set; }
    public double ScaledHeight { get; set; }
    /// <summary>芯々の長さ（mm）</summary>
    public double CoreLength { get; set; }

    public EndKind StartKind { get; set; }
    public EndKind EndKind { get; set; }
    public bool HasStartSide { get; set; }
    public bool HasEndSide { get; set; }
    public BeamEnd? StartSide { get; set; }
    public BeamEnd? EndSide { get; set; }
    /// <summary>芯の起点（水平は X、垂直は Y）</summary>
    public double StartCenter { get; set; }
    /// <summary>芯の終点</summary>
    public double EndCenter { get; set; }
    public Pt? StartCorePoint { get; set; }
    public Pt? EndCorePoint { get; set; }

    public bool HasCut { get; set; }
    public int CutCount { get; set; }
    public List<Pt> CutPoints { get; set; } = new();
    /// <summary>切断された元の梁（出力しない）</summary>
    public bool IsParent { get; set; }
    /// <summary>切断でできた子梁</summary>
    public bool IsCutChild { get; set; }
    public bool HasCutStart { get; set; }
    public bool HasCutEnd { get; set; }
    public Beam? Parent { get; set; }
    public List<CutJoint> Joints { get; } = new();

    /// <summary>敗方として G 端を持つ</summary>
    public bool HasLoserG { get; set; }
    public GFlangeDistance GFlange { get; set; } = GFlangeDistance.A35;
    /// <summary>加工 CSV に出すか</summary>
    public bool ExportCsv { get; set; } = true;

    /// <summary>図面から測った梁の幅（mm）</summary>
    public double SectionWidth { get; set; } = 100;
    public BeamWidthClass WidthClass { get; set; } = BeamWidthClass.W100;
    /// <summary>起点が G 端のとき、勝方の中心線からこの梁の端面までの距離（mm）</summary>
    public double StartGOffset { get; set; } = 55;
    public double EndGOffset { get; set; } = 55;

    /// <summary>具体的な型番（予算作成時に決まる）</summary>
    public string ModelId { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string Signature { get; set; } = "";

    public List<LinkPart> LinkParts { get; set; } = new();
    public List<Pillar> Pillars { get; set; } = new();
    public List<PillarBlock> PillarBlocks { get; set; } = new();
    public List<LoserContact> Losers { get; } = new();
    public List<Touch> Touches { get; } = new();
    public List<Hole> Holes { get; set; } = new();
    public int BraceHoleCount { get; set; }

    /// <summary>計算済みのドリル列</summary>
    public List<HoleColumn> Columns { get; private set; } = new();
    public List<BeamMark> Marks { get; private set; } = new();
    /// <summary>人が調整したドリル列（解析結果への上書き）</summary>
    public List<ColumnAdjustment> Adjustments { get; set; } = new();

    /// <summary>直近の計算で終点の穴が見つからなかった（終点の加工が抜けている。要確認）</summary>
    public bool MissingEndHole { get; private set; }
    /// <summary>直近の計算で削除した G 端追加列の位置（先端からの mm）</summary>
    public List<double> DroppedGExtra { get; private set; } = new();
    public bool HasDroppedGExtra => DroppedGExtra.Count > 0 || _savedDroppedGExtra;
    private bool _savedDroppedGExtra;
    public void SetSavedDroppedGExtra(bool value) => _savedDroppedGExtra = value;

    public bool IsAxisAligned => Direction is BeamDirection.Horizontal or BeamDirection.Vertical;
    public bool IsHorizontal => Direction == BeamDirection.Horizontal;

    public Beam(AnalysisOptions options) => _o = options;

    // ------------------------------------------------------------------ 生成

    /// <summary>矩形から梁を作る。</summary>
    public static Beam FromRectangle(FoundRectangle r, AnalysisOptions o)
    {
        var b = new Beam(o) { StartKind = EndKind.B, EndKind = EndKind.B };
        double w2 = r.Long / 2, h2 = r.Short / 2;
        double cx = r.CenterPoint.X, cy = r.CenterPoint.Y;
        var pts = new[] { new Pt(cx - w2, cy - h2), new Pt(cx + w2, cy - h2), new Pt(cx + w2, cy + h2), new Pt(cx - w2, cy + h2) };
        double rad = r.Angle * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        for (int i = 0; i < 4; i++)
        {
            double dx = pts[i].X - cx, dy = pts[i].Y - cy;
            pts[i] = new Pt(cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
        }
        var sorted = pts.OrderByDescending(p => p.Y).ToList();
        var top = sorted.Take(2).OrderBy(p => p.X).ToList();
        var bottom = sorted.Skip(2).OrderBy(p => p.X).ToList();
        int digits = o.ScaleDigits;
        b.TopLeft = top[0].Coarse(digits);
        b.TopRight = top[1].Coarse(digits);
        b.BottomLeft = bottom[0].Coarse(digits);
        b.BottomRight = bottom[1].Coarse(digits);
        b.CenterPoint = r.CenterPoint.Coarse(digits);
        b.Angle = r.Angle;
        b.SectionWidth = Math.Round(r.Short * o.Scale, 1);
        b.WidthClass = AnalysisOptions.ClassifyWidth(b.SectionWidth);

        double s = o.Scale;
        int rd = o.SizeRoundDigits;
        double R(double v) => Math.Round(v * s, rd) / s;
        if (r.Angle == 0 || r.Angle == 180)
        {
            b.Width = R(r.Long);
            b.Height = R(r.Short);
            b.Direction = BeamDirection.Horizontal;
            b.StartCenter = R(b.TopLeft.X + 50 / s);
            b.EndCenter = R(b.TopRight.X - 50 / s);
            b.Center = b.CenterPoint.Y;
        }
        else if (r.Angle == 90)
        {
            b.Height = R(r.Long);
            b.Width = R(r.Short);
            b.Direction = BeamDirection.Vertical;
            b.StartCenter = R(b.BottomLeft.Y + 50 / s);
            b.EndCenter = R(b.TopLeft.Y - 50 / s);
            b.Center = b.CenterPoint.X;
        }
        else
        {
            b.Width = r.Long;
            b.Height = r.Short;
            b.Direction = BeamDirection.Inclined;
            b.Length = r.Long;
        }
        b.ScaledWidth = Math.Round(b.Width, 2) * s;
        b.ScaledHeight = Math.Round(b.Height, 2) * s;
        return b;
    }

    /// <summary>
    /// 切断された梁の、start～end（梁の長さ方向の座標）の部分を子梁として作る。
    /// cutStart / cutEnd はその端が切断点（J 端）かどうか。J 端は切断点から 3mm 引いた位置が端面になる。
    /// </summary>
    public static Beam FromCut(Beam parent, double start, double end, bool cutStart, bool cutEnd)
    {
        var o = parent._o;
        var b = new Beam(o);
        parent.IsParent = true;
        b.CopyWidthFrom(parent);
        double margin = o.U(30), back = 3d / o.Scale, half = o.HolePitch / (2 * o.Scale);
        bool h = parent.Direction == BeamDirection.Horizontal;

        b.Holes.AddRange(parent.Holes.Where(t => t.Axis(parent.Direction) > start + margin && t.Axis(parent.Direction) < end - margin && !t.IsStart && !t.IsEnd));

        Pt OnAxis(double along, double across) => h ? new Pt(along, across) : new Pt(across, along);
        // 梁の幅方向の両側の座標
        double sideA = h ? parent.TopLeft.Y : parent.TopLeft.X;
        double sideB = h ? parent.BottomLeft.Y : parent.TopRight.X;

        void SetStartCorners(double along)
        {
            if (h) { b.TopLeft = new Pt(along, sideA); b.BottomLeft = new Pt(along, sideB); }
            else { b.BottomLeft = new Pt(sideA, along); b.BottomRight = new Pt(sideB, along); }
        }
        void SetEndCorners(double along)
        {
            if (h) { b.TopRight = new Pt(along, sideA); b.BottomRight = new Pt(along, sideB); }
            else { b.TopLeft = new Pt(sideA, along); b.TopRight = new Pt(sideB, along); }
        }
        void AddJHole(Pt location, double cut, bool isStart)
        {
            b.Holes.Add(new Hole(location, HoleOrigin.CutJ, location, isStart, !isStart) { AxisCenter = cut });
        }

        if (cutStart)
        {
            SetStartCorners(start + back);
            b.StartKind = EndKind.J;
            b.HasStartSide = true;
            b.StartCorePoint = h ? new Pt(start, parent.Center) : new Pt(parent.CenterPoint.X, start);
            AddJHole(OnAxis(start + half, h ? parent.CenterPoint.Y : parent.CenterPoint.X), start, true);
            if (h) b.HasCutStart = true;
            b.StartSide = new BeamEnd { Hole = b.Holes[^1], Kind = EndKind.J };
            b.StartCenter = start;
        }
        else
        {
            SetStartCorners(start);
            // 注意：垂直の梁ではここで終点側のフラグが立つ（従来の動作のまま）
            if (h) b.HasStartSide = true; else b.HasEndSide = true;
            b.StartKind = parent.StartKind;
            if (parent.StartKind == EndKind.G) b.HasLoserG = true;
            b.StartCenter = parent.StartCenter;
            var ps = parent.Holes.Find(t => t.IsStart);
            if (ps != null && !b.Holes.Any(t => t.IsStart)) b.Holes.Add(ps);
        }

        if (cutEnd)
        {
            SetEndCorners(end - back);
            b.EndKind = EndKind.J;
            b.HasEndSide = true;
            b.EndCorePoint = h ? new Pt(end, parent.CenterPoint.Y) : new Pt(parent.Center, end);
            AddJHole(OnAxis(end - half, parent.Center), end, false);
            if (h) b.HasCutEnd = true;
            b.EndSide = new BeamEnd { Hole = b.Holes[^1], Kind = EndKind.J };
            b.EndCenter = end;
        }
        else
        {
            SetEndCorners(end);
            b.HasEndSide = true;
            b.EndKind = parent.EndKind;
            if (parent.EndKind == EndKind.G) b.HasLoserG = true;
            b.EndCenter = parent.EndCenter;
            var pe = parent.Holes.Find(t => t.IsEnd);
            if (pe != null && !b.Holes.Any(t => t.IsEnd)) b.Holes.Add(pe);
        }

        b.IsCutChild = true;
        b.RecalcFromCorners();
        b.LinkParts.AddRange(parent.LinkParts.Where(lk => b.Contains(lk.Center)));
        double lo = Math.Round(start, 2), hi = Math.Round(end, 2);
        b.Losers.AddRange(parent.Losers.Where(t => t.Center >= lo && t.Center <= hi));
        b.Parent = parent;
        return b;
    }

    /// <summary>保存データから復元するときの空の梁</summary>
    public static Beam Restore(AnalysisOptions o, double x, double y, double width, double height, BeamDirection direction)
    {
        var b = new Beam(o);
        b.SetFromTopLeft(x, y, width, height, direction);
        return b;
    }

    public void CopyWidthFrom(Beam other)
    {
        SectionWidth = other.SectionWidth;
        WidthClass = other.WidthClass;
        StartGOffset = other.StartGOffset;
        EndGOffset = other.EndGOffset;
    }

    // ------------------------------------------------------------------ G 端

    /// <summary>起点を G 端にする：端面を勝方の中心線（StartCenter）から gOffsetMm の位置に置く。</summary>
    public void MoveStartToG(double gOffsetMm)
    {
        StartGOffset = gOffsetMm;
        double v = StartCenter + gOffsetMm / _o.Scale;
        if (Direction == BeamDirection.Horizontal) { TopLeft.X = v; BottomLeft.X = v; }
        if (Direction == BeamDirection.Vertical) { BottomLeft.Y = v; BottomRight.Y = v; }
        Width = TopRight.X - TopLeft.X;
        Height = TopLeft.Y - BottomLeft.Y;
    }

    /// <summary>終点を G 端にする。</summary>
    public void MoveEndToG(double gOffsetMm)
    {
        EndGOffset = gOffsetMm;
        double v = EndCenter - gOffsetMm / _o.Scale;
        if (Direction == BeamDirection.Horizontal) { TopRight.X = v; BottomRight.X = v; }
        if (Direction == BeamDirection.Vertical) { TopLeft.Y = v; TopRight.Y = v; }
        Width = TopRight.X - TopLeft.X;
        Height = TopLeft.Y - BottomLeft.Y;
    }

    // ------------------------------------------------------------------ 穴の追加

    /// <summary>
    /// 由来に応じた面で穴を追加する。同じ位置（10mm 未満）に穴があれば面を足し合わせる。
    /// </summary>
    public Hole AddHole(Pt location, HoleOrigin origin, Pt? locationCenter = null, bool isStart = false, bool isEnd = false)
    {
        var flags = _o.HoleRules.Get(_o.MinimalStrategy, origin);
        var existing = Holes.FirstOrDefault(t => t.Location.Near(location, _o.Scale));
        if (existing != null)
        {
            existing.Top |= flags.Top;
            existing.Center |= flags.Center;
            existing.Bottom |= flags.Bottom;
            existing.ChangedBy = origin;
            if (origin == HoleOrigin.Winner)
            {
                existing.Top = existing.Center = existing.Bottom = true;
                existing.Count = 2;
            }
            return existing;
        }
        var hole = new Hole(location, origin, locationCenter, isStart, isEnd)
        {
            Beam = this,
            AxisCenter = Direction == BeamDirection.Horizontal ? location.X : location.Y,
            Top = flags.Top,
            Center = flags.Center,
            Bottom = flags.Bottom,
        };
        if (origin == HoleOrigin.Winner) hole.Count = 4;
        Holes.Add(hole);
        return hole;
    }

    // ------------------------------------------------------------------ ドリル列の計算

    /// <summary>梁の起点の端面の座標（水平は左端 X、垂直は下端 Y）</summary>
    public double StartFace => Math.Round(IsHorizontal ? TopLeft.X : BottomLeft.Y, 6);
    /// <summary>梁の終点の端面の座標</summary>
    public double EndFace => Math.Round(IsHorizontal ? TopRight.X : TopLeft.Y, 6);

    private Pt AxisPoint(double along) => IsHorizontal ? new Pt(along, Center) : new Pt(Center, along);

    /// <summary>
    /// 穴グループからドリル列と寸法の基準点を計算し直す。
    /// B 端は端面から 50mm の位置に穴を置く（次の穴まで 150mm 以上なら 4 穴 BC、未満なら 2 穴 BP）。
    /// </summary>
    public void RebuildMachining()
    {
        Marks = new List<BeamMark>();
        Columns = new List<HoleColumn>();
        if (!IsAxisAligned) return;
        var dir = Direction;
        double s = _o.Scale;
        Holes = Holes.OrderBy(h => h.Axis(dir)).ToList();

        var startHole = Holes.Find(h => h.IsStart);
        var endHole = Holes.Find(h => h.IsEnd);
        var centerHoles = Holes.Where(h => !h.IsStart && !h.IsEnd).ToList();

        var endFaceMark = new BeamMark { IsBeamEnd = true, Coordinate = EndFace, Point = AxisPoint(EndFace) };
        endFaceMark.FromBeamStart = Math.Round(endFaceMark.Coordinate, 2);
        Marks.Add(endFaceMark);

        var endMark = new BeamMark { IsCenter = true, IsCenterEnd = true };
        if (endHole == null && EndKind == EndKind.B)
        {
            endMark.Coordinate = endFaceMark.Coordinate - 50 / s;
            endMark.Point = AxisPoint(endMark.Coordinate);
            // 従来の動作：端面の座標そのもの（原点からの距離）で 4 穴 / 2 穴を決めている
            double ce = endFaceMark.Coordinate * s;
            endHole = Holes.Find(h => h.Location.Near(endMark.Point, s))
                      ?? Hole.ForBEnd(endMark.Point, ce >= 150 ? EndKind.BC : EndKind.BP);
            endMark.Hole = endHole;
        }
        else if (endHole != null)
        {
            endMark.Hole = endHole;
        }

        double sb = StartFace;
        Marks.Add(new BeamMark { IsBeamStart = true, Coordinate = sb, Point = AxisPoint(sb) });

        var startMark = new BeamMark { IsCenter = true, IsCenterStart = true };
        if (StartKind == EndKind.B)
        {
            startMark.Coordinate = sb + 50 / s;
            startMark.Point = AxisPoint(startMark.Coordinate);
            if (centerHoles.Count > 0)
            {
                double ce = (centerHoles[0].Axis(dir) - sb) * s;
                startMark.IsBias = true;
                startHole = Hole.ForBEnd(startMark.Point, ce >= 150 ? EndKind.BC : EndKind.BP);
                startHole.IsStart = true;
                if (!Holes.Any(h => h.IsStart)) Holes.Add(startHole);
            }
        }
        else
        {
            startMark.Coordinate = StartCenter;
            startMark.Point = AxisPoint(startMark.Coordinate);
        }
        startMark.FromBeamStart = Math.Round(startMark.Coordinate - sb, 2);
        Marks.Add(startMark);
        double previous = startMark.Coordinate;

        if (startHole != null)
        {
            startMark.Hole = startHole;
            AddColumns(sb, startHole.Axis(dir), startHole, true, false);
        }

        foreach (var h in centerHoles)
        {
            if (!h.IsMachining) continue;
            double loc = h.Axis(dir);
            Marks.Add(new BeamMark
            {
                IsCenter = true,
                Coordinate = loc,
                FromPrevious = Math.Round(loc - previous, 1),
                FromBeamStart = Math.Round(loc - sb, 1),
                Hole = h,
            });
            previous = loc;
            if (h.Origin == HoleOrigin.Brace) AddBraceColumn(sb, loc, h);
            else AddColumns(sb, loc, h, false, false);
        }

        if (EndKind != EndKind.B)
        {
            endMark.Coordinate = EndCenter;
            endMark.Point = AxisPoint(endMark.Coordinate);
            if (endHole != null) endMark.Hole = endHole;
        }
        MissingEndHole = endMark.Hole == null;
        if (endMark.Hole != null) AddColumns(sb, endMark.Hole.Axis(dir), endMark.Hole, false, true);
        endMark.FromBeamStart = Math.Round(endMark.Coordinate - sb, 2);
        endMark.FromPrevious = Math.Round(endMark.Coordinate - previous, 2);

        var (minb, maxb) = CoreRange();
        bool added = false;
        if (endMark.Coordinate <= maxb && endMark.Coordinate >= minb
            && Marks.Find(t => Math.Round(t.Coordinate, 2) == Math.Round(endMark.Coordinate, 2)) == null)
        {
            Marks.Add(endMark);
            added = true;
        }
        if (!added)
        {
            var same = Marks.Find(t => t.IsCenter && !t.IsCenterStart && Math.Round(t.Coordinate, 2) == Math.Round(endMark.Coordinate, 2));
            if (same != null) same.IsCenterEnd = true;
        }

        DropGExtraNearPillar();
        ApplyAdjustments();
    }

    /// <summary>穴を置ける範囲（芯～芯、B 端は 50mm 外側まで）</summary>
    private (double min, double max) CoreRange()
    {
        double min = StartCenter, max = EndCenter;
        if (StartKind == EndKind.B) min -= 50 / _o.Scale;
        if (EndKind == EndKind.B) max += 50 / _o.Scale;
        return (min, max);
    }

    private HoleColumn NewColumn(double sb, double location, Hole hole) => new()
    {
        FromStart = Math.Round(location - sb, 2) * _o.Scale,
        Location = location,
        Left = hole.Bottom,
        Right = hole.Top,
        Top = hole.Center,
        Origin = hole.Origin,
        Source = hole,
    };

    private void AddColumns(double sb, double location, Hole hole, bool isStart, bool isEnd)
    {
        double s = _o.Scale;
        double half = Math.Round(_o.HolePitch / s / 2, 2);
        var before = NewColumn(sb, location - half, hole);
        var after = NewColumn(sb, location + half, hole);
        var single = NewColumn(sb, location, hole);

        switch (hole.Kind)
        {
            case EndKind.BP:
                if (isStart) PutColumn(before);
                if (isEnd) PutColumn(after);
                break;
            case EndKind.J:
            case EndKind.AddedHole:
                PutColumn(single);
                break;
            case EndKind.G:
                single.Left = false;
                single.Right = false;
                PutColumn(single);
                if (isStart || isEnd)
                {
                    // フランジ（上下）の列：G の中心と、梁の内側へ 56mm の追加列
                    double shift = GFlange == GFlangeDistance.A29 ? (isStart ? -6 : 6) : 0;
                    var flange = new HoleColumn
                    {
                        FromStart = single.FromStart + shift,
                        Location = single.Location + shift / s,
                        Left = true, Right = true, Top = false,
                        Origin = hole.Origin, Source = hole,
                    };
                    double pitch = _o.HolePitch / s * (isStart ? 1 : -1);
                    var extra = new HoleColumn
                    {
                        FromStart = flange.FromStart + pitch * s,
                        Location = flange.Location + pitch,
                        Left = true, Right = true, Top = false,
                        Origin = hole.Origin, Source = hole,
                        IsGExtraFlange = true,
                    };
                    PutColumn(flange);
                    PutColumn(extra);
                }
                break;
            default: // BC・中間の穴
                PutColumn(before);
                PutColumn(after);
                break;
        }
    }

    /// <summary>連結の穴（下フランジのみ 1 列）</summary>
    private void AddBraceColumn(double sb, double location, Hole hole)
    {
        double at = Math.Round(location, 2);
        PutColumn(new HoleColumn
        {
            FromStart = (at - sb) * _o.Scale,
            Location = at,
            Left = true,
            Origin = hole.Origin,
            Source = hole,
        });
    }

    /// <summary>範囲内の列だけ登録する。同じ位置の列があれば面を足し合わせる。</summary>
    private void PutColumn(HoleColumn c)
    {
        var (minb, maxb) = CoreRange();
        if (c.Origin == HoleOrigin.Manual)
        {
            c.ManualLeft = c.Left;
            c.ManualRight = c.Right;
            c.ManualTop = c.Top;
        }
        if (!(c.Location < maxb && c.Location > minb)) return;
        var z = Columns.Find(t => Math.Round(t.Location, 2) == Math.Round(c.Location, 2));
        if (z == null)
        {
            Columns.Add(c);
            return;
        }
        z.ManualLeft = z.ManualLeft || (c.ManualLeft && !z.Left);
        z.ManualRight = z.ManualRight || (c.ManualRight && !z.Right);
        z.ManualTop = z.ManualTop || (c.ManualTop && !z.Top);
        if (!c.ManualLeft && c.Left) z.ManualLeft = false;
        if (!c.ManualRight && c.Right) z.ManualRight = false;
        if (!c.ManualTop && c.Top) z.ManualTop = false;
        z.Left |= c.Left;
        z.Right |= c.Right;
        z.Top |= c.Top;
        if (z.IsGExtraFlange && !c.IsGExtraFlange)
        {
            z.IsGExtraFlange = false;
            z.Origin = c.Origin;
        }
    }

    /// <summary>
    /// G 端のフランジ追加列が、K 柱・下階柱のフランジ列と近すぎる（GExtraPillarMinGap 未満）ときは追加列を削除する。
    /// </summary>
    private void DropGExtraNearPillar()
    {
        DroppedGExtra = new List<double>();
        double min = _o.GExtraPillarMinGap / _o.Scale;
        var pillarCols = Columns.Where(m => !m.IsGExtraFlange && (m.Left || m.Right)
                                            && m.Origin is HoleOrigin.Pillar or HoleOrigin.DownPillar).ToList();
        if (pillarCols.Count == 0) return;
        foreach (var g in Columns.Where(m => m.IsGExtraFlange).ToList())
        {
            bool near = pillarCols.Any(p => Math.Abs(p.Location - g.Location) < min
                                            && ((g.Left && p.Left) || (g.Right && p.Right)));
            if (!near) continue;
            Columns.Remove(g);
            DroppedGExtra.Add(Math.Round(g.FromStart, 1));
        }
    }

    // ------------------------------------------------------------------ 手動調整

    /// <summary>人が調整した内容を、計算済みの列に適用する。</summary>
    private void ApplyAdjustments()
    {
        foreach (var c in Columns) c.AdjustmentKey = ColumnAdjustment.KeyOf(c.FromStart);
        if (Adjustments.Count == 0) return;
        foreach (var a in Adjustments)
        {
            var c = Columns.Find(t => t.AdjustmentKey == a.Key && !t.IsAdjusted);
            if (c == null) { a.IsOrphan = true; continue; }
            a.IsOrphan = false;
            a.OriginalLeft = c.Left; a.OriginalRight = c.Right; a.OriginalTop = c.Top;
            a.OriginalFromStart = c.FromStart;
            c.IsAdjusted = true;
            if (a.Deleted) { Columns.Remove(c); continue; }
            if (a.NewFromStart is double moved)
            {
                c.Location += (moved - c.FromStart) / _o.Scale;
                c.FromStart = moved;
            }
            c.Left = a.Left ?? c.Left;
            c.Right = a.Right ?? c.Right;
            c.Top = a.Top ?? c.Top;
        }
    }

    // ---- 手動で追加する穴 ----

    /// <summary>穴グループを置ける範囲（先端からの距離 mm）</summary>
    public (double Min, double Max) ManualRange()
    {
        var (min, max) = CoreRange();
        return (Math.Round((min - StartFace) * _o.Scale, 1), Math.Round((max - StartFace) * _o.Scale, 1));
    }

    /// <summary>
    /// 梁の中心線上に手動の穴グループを追加する。fromStartMm は起点の端面からの距離。
    /// fourHoles = true なら長さ方向に 2 列（±ピッチ/2）、false なら 1 列。面は top（上フランジ）・center（ウェブ）・bottom（下フランジ）。
    /// </summary>
    public Hole AddManualHole(double fromStartMm, bool fourHoles, bool top, bool center, bool bottom)
    {
        double along = StartFace + fromStartMm / _o.Scale;
        var p = AxisPoint(along);
        var hole = new Hole
        {
            Location = p,
            LocationCenter = p.Clone(),
            Origin = HoleOrigin.Manual,
            ChangedBy = HoleOrigin.Manual,
            Kind = fourHoles ? EndKind.Center : EndKind.AddedHole,
            Count = fourHoles ? 4 : 2,
            Top = top, Center = center, Bottom = bottom,
            IsMachining = true,
            Beam = this,
            AxisCenter = along,
        };
        Holes.Add(hole);
        RebuildMachining();
        return hole;
    }

    /// <summary>手動の穴グループの位置・種類・面を変える。</summary>
    public void UpdateManualHole(Hole hole, double fromStartMm, bool fourHoles, bool top, bool center, bool bottom)
    {
        if (hole.Origin != HoleOrigin.Manual || !Holes.Contains(hole)) return;
        double along = StartFace + fromStartMm / _o.Scale;
        hole.Location = AxisPoint(along);
        hole.LocationCenter = hole.Location.Clone();
        hole.AxisCenter = along;
        hole.Kind = fourHoles ? EndKind.Center : EndKind.AddedHole;
        hole.Count = fourHoles ? 4 : 2;
        hole.Top = top; hole.Center = center; hole.Bottom = bottom;
        RebuildMachining();
    }

    public bool RemoveManualHole(Hole hole)
    {
        if (hole.Origin != HoleOrigin.Manual || !Holes.Remove(hole)) return false;
        RebuildMachining();
        return true;
    }

    /// <summary>穴グループの先端からの距離（mm）</summary>
    public double FromStartOf(Hole hole) => Math.Round((hole.Axis(Direction) - StartFace) * _o.Scale, 1);

    // ---- 解析で求めた列の調整 ----

    private ColumnAdjustment AdjustmentFor(HoleColumn column)
    {
        var a = Adjustments.Find(t => t.Key == column.AdjustmentKey);
        if (a == null)
        {
            a = new ColumnAdjustment { Key = column.AdjustmentKey };
            Adjustments.Add(a);
        }
        return a;
    }

    /// <summary>列を移動する（newFromStartMm = 先端からの距離）。</summary>
    public void MoveColumn(HoleColumn column, double newFromStartMm)
    {
        AdjustmentFor(column).NewFromStart = Math.Round(newFromStartMm, 1);
        RebuildMachining();
    }

    /// <summary>列の面（左 = 下フランジ・右 = 上フランジ・上 = ウェブ）を変える。すべて外すと列の削除になる。</summary>
    public void SetColumnFaces(HoleColumn column, bool left, bool right, bool top)
    {
        var a = AdjustmentFor(column);
        a.Left = left; a.Right = right; a.Top = top;
        a.Deleted = !left && !right && !top;
        RebuildMachining();
    }

    public void DeleteColumn(HoleColumn column)
    {
        AdjustmentFor(column).Deleted = true;
        RebuildMachining();
    }

    /// <summary>調整を取り消して、解析どおりの列に戻す。</summary>
    public void RestoreColumn(long key)
    {
        if (Adjustments.RemoveAll(t => t.Key == key) > 0) RebuildMachining();
    }

    public void ClearAdjustments()
    {
        if (Adjustments.Count == 0) return;
        Adjustments.Clear();
        RebuildMachining();
    }

    public bool HasAdjustment => Adjustments.Count > 0;
    public bool HasManualHole => Holes.Any(h => h.Origin == HoleOrigin.Manual);

    // ------------------------------------------------------------------ 出力

    /// <summary>H 形鋼の断面（mm）：せい H × 幅 B × ウェブ厚 Tw × フランジ厚 Tf。加工 CSV と 3D 表示で共通。</summary>
    public (double H, double B, double Tw, double Tf) Section => SectionOf(WidthClass);

    public static (double H, double B, double Tw, double Tf) SectionOf(BeamWidthClass widthClass) =>
        widthClass == BeamWidthClass.W200 ? (200, 200, 8, 12) : (200, 100, 5.5, 8);

    private string CsvSteelName
    {
        get
        {
            var (h, b, tw, tf) = Section;
            return FormattableString.Invariant($"H-{h}x{b}x{tw}x{tf}");
        }
    }

    /// <summary>加工 CSV の Y 座（フランジ面）：面の中心が原点。対の 2 穴のうち小さい側。</summary>
    public double CsvFlangeY => -(_o.HolePitch / 2 + _o.Csv.YAdjust);
    /// <summary>加工 CSV の Y 座（ウェブ面）：上フランジ外面が原点。対の 2 穴のうち小さい側。</summary>
    public double CsvWebY => Section.H / 2 - _o.HolePitch / 2 + _o.Csv.YAdjust;

    /// <summary>加工 CSV（1 製品分）。number は製品番号。</summary>
    public string ToProcessCsv(int number, string section = "")
    {
        if (!ExportCsv) return "";
        var csv = _o.Csv;
        var sb = new StringBuilder();
        sb.Append("START\r\n");
        sb.Append($"{number:D4},{Zone},{Code},{section},,, {CsvSteelName}, 0.0, {Length.ToString(CultureInfo.InvariantCulture)}, 1, 0, 0.0, 0.0\r\n");
        sb.Append("0, 0, 0, , 0, 0\r\n");
        // フランジ面は面の中心が原点、ウェブ面は面の端が原点
        double flangeY = CsvFlangeY;
        double webY = CsvWebY;
        void Face(string title, Func<HoleColumn, bool> on, double y)
        {
            sb.Append(title).Append("\r\n");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in Columns.Where(on).OrderBy(t => t.FromStart))
            {
                var line = c.ToCsvLine(y, csv);
                if (seen.Add(line)) sb.Append(line);
            }
        }
        Face("右面穴", c => c.Right, flangeY);
        Face("上面穴", c => c.Top, webY);
        Face("左面穴", c => c.Left, flangeY);
        sb.Append("END\r\n\r\n");
        return sb.ToString();
    }

    /// <summary>形状の指紋：端の種類と列の並び。前後を逆にしても同じ梁は同じ指紋になる。</summary>
    public string ComputeSignature()
    {
        static string N(double v) => v.ToString(CultureInfo.InvariantCulture);
        static string Flags(HoleColumn h) => $"{(h.Left ? 1 : 0)}{(h.Right ? 1 : 0)}{(h.Top ? 1 : 0)}";
        string forward = $"{StartKind}-{EndKind}|" + string.Join(",",
            Columns.OrderBy(h => h.FromStart).Select(h => $"{N(Math.Round(h.FromStart, 3))}|{Flags(h)}"));
        double len = Math.Round(Length, 3);
        string reverse = $"{EndKind}-{StartKind}|" + string.Join(",",
            Columns.Select(h => (Pos: Math.Round(len - h.FromStart, 3), F: Flags(h))).OrderBy(h => h.Pos).Select(h => $"{N(h.Pos)}|{h.F}"));
        return string.Compare(forward, reverse, StringComparison.Ordinal) < 0 ? forward : reverse;
    }

    public override string ToString() => $"{Code} L={Length}";
}

/// <summary>
/// 解析で求めたドリル列 1 本に対する人の調整（移動・面の変更・削除）。
/// 対象は「調整前の先端からの距離（0.1mm 単位）」で特定するので、再計算しても同じ列に適用される。
/// </summary>
public sealed class ColumnAdjustment
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    /// <summary>対象の列（調整前の位置、0.1mm 単位の整数）</summary>
    public long Key { get; set; }
    /// <summary>移動後の先端からの距離（mm）。null = 移動しない</summary>
    public double? NewFromStart { get; set; }
    /// <summary>左面（下フランジ）。null = 変更しない</summary>
    public bool? Left { get; set; }
    /// <summary>右面（上フランジ）</summary>
    public bool? Right { get; set; }
    /// <summary>上面（ウェブ）</summary>
    public bool? Top { get; set; }
    public bool Deleted { get; set; }

    // 表示用（保存しない）
    public bool IsOrphan { get; set; }
    public double OriginalFromStart { get; set; }
    public bool OriginalLeft { get; set; }
    public bool OriginalRight { get; set; }
    public bool OriginalTop { get; set; }

    public static long KeyOf(double fromStartMm) => (long)Math.Round(fromStartMm * 10, MidpointRounding.AwayFromZero);

    public ColumnAdjustment Clone() => (ColumnAdjustment)MemberwiseClone();
}
