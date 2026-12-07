using JwSteel.Core.Geometry;
using JwSteel.Core.Model;
using JwSteel.Core.Settings;

namespace JwSteel.Core.Storage;

/// <summary>解析結果（FloorModel）と保存用レコード（FloorRecord）の相互変換。</summary>
public static class FloorMapper
{
    public static FloorRecord ToRecord(FloorModel m, string floorName, string projectId = "")
    {
        var o = m.Options;
        var all = AllPoints(m);
        double minX = -500, maxX = 500, minY = -500, maxY = 500;
        if (all.Count > 0)
        {
            minX = all.Min(p => p.X); maxX = all.Max(p => p.X);
            minY = all.Min(p => p.Y); maxY = all.Max(p => p.Y);
        }
        var floor = new FloorRecord
        {
            ProjectId = projectId,
            FloorName = floorName,
            SourceFile = m.SourcePath,
            Scale = o.Scale,
            X = minX, Y = maxY, Width = maxX - minX, Height = maxY - minY,
            BCount = m.BCount, BGCount = m.BGCount,
            BeamCount = m.Beams.Count,
            HorizontalBeamCount = m.Beams.Count(b => b.Direction == BeamDirection.Horizontal),
            VerticalBeamCount = m.Beams.Count(b => b.Direction == BeamDirection.Vertical),
            SinglePillarCount = m.SinglePillarCount,
            KPillarCount = m.KPillarCount,
            KSpan = o.KSpan,
            BraceKind = o.BraceKind,
            MinimalStrategy = o.MinimalStrategy,
        };

        var ids = new Dictionary<Beam, string>();
        int order = 0;
        foreach (var b in m.Beams.Where(b => !b.IsParent))
        {
            var r = ToRecord(b);
            r.FloorId = floor.Id;
            r.SortOrder = order++;
            ids[b] = r.Id;
            floor.Beams.Add(r);
        }
        foreach (var p in m.Pillars)
        {
            if (p.CenterPoint is null) continue;
            var a = p.PointA ?? p.CenterPoint;
            var last = p.Kind == PillarKind.K ? (p.PointB ?? a) : a;
            floor.Pillars.Add(new PillarRecord
            {
                FloorId = floor.Id, Code = p.Code, Kind = p.Kind, Direction = p.Direction,
                X = p.CenterPoint.X, Y = p.CenterPoint.Y, Width = p.Width, Height = p.Height,
                FirstX = a.X, FirstY = a.Y, LastX = last.X, LastY = last.Y, Span = p.Distance, Tag = p.TagName ?? "",
            });
        }
        foreach (var lp in m.LinkParts)
        {
            floor.LinkParts.Add(new LinkPartRecord
            {
                FloorId = floor.Id,
                BeamId = lp.ParentBeam != null && ids.TryGetValue(lp.ParentBeam, out var id) ? id : null,
                Name = lp.Name, Kind = lp.Kind, Direction = lp.Direction, X = lp.Center.X, Y = lp.Center.Y,
                IsJoint = lp.IsJoint, IsNoBeam = lp.IsNoBeam,
            });
        }
        foreach (var br in m.Braces)
        {
            var so = br.Start.OriginalPoint ?? br.Start.Point;
            var eo = br.End.OriginalPoint ?? br.End.Point;
            floor.Braces.Add(new BraceRecord
            {
                FloorId = floor.Id,
                StartX = br.Start.Point.X, StartY = br.Start.Point.Y, EndX = br.End.Point.X, EndY = br.End.Point.Y,
                StartOriginalX = so.X, StartOriginalY = so.Y, EndOriginalX = eo.X, EndOriginalY = eo.Y,
                HasStartChange = br.HasStartChange, HasEndChange = br.HasEndChange, Length = br.Length,
                VplStart = br.VplStart, VplEnd = br.VplEnd,
            });
        }
        foreach (var d in m.DownPillars)
            floor.DownPillars.Add(new DownPillarRecord
            {
                FloorId = floor.Id, X = d.Center.X, Y = d.Center.Y,
                AX1 = d.Line1.A.X, AY1 = d.Line1.A.Y, AX2 = d.Line1.B.X, AY2 = d.Line1.B.Y,
                BX1 = d.Line2.A.X, BY1 = d.Line2.A.Y, BX2 = d.Line2.B.X, BY2 = d.Line2.B.Y,
                HasBeam = d.HasBeam, HasPillar = d.HasPillar,
            });
        foreach (var c in m.CutMarks.Where(c => c.IsValid))
            floor.Cuts.Add(new CutRecord
            {
                FloorId = floor.Id,
                X1 = c.Points[0].X, Y1 = c.Points[0].Y, X2 = c.Points[1].X, Y2 = c.Points[1].Y, X3 = c.Points[2].X, Y3 = c.Points[2].Y,
            });
        foreach (var a in m.AddedHoles)
            floor.AddedHoles.Add(new AddedHoleRecord
            {
                FloorId = floor.Id, X = a.Center.X, Y = a.Center.Y,
                AX1 = a.Line1.A.X, AY1 = a.Line1.A.Y, AX2 = a.Line1.B.X, AY2 = a.Line1.B.Y,
                BX1 = a.Line2.A.X, BY1 = a.Line2.A.Y, BX2 = a.Line2.B.X, BY2 = a.Line2.B.Y,
                HasBeam = a.HasBeam, HoleX = a.HoleCenter?.X ?? a.Center.X, HoleY = a.HoleCenter?.Y ?? a.Center.Y,
                BeamId = a.Beam != null && ids.TryGetValue(a.Beam, out var bid) ? bid : null,
            });
        return floor;
    }

    private static List<Pt> AllPoints(FloorModel m)
    {
        var pts = new List<Pt>();
        foreach (var b in m.RawBeams.Count > 0 ? m.RawBeams : m.Beams)
            pts.AddRange(new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight }.Where(p => p is not null));
        foreach (var p in m.Pillars) pts.AddRange(p.Points);
        return pts;
    }

    public static BeamRecord ToRecord(Beam b)
    {
        var r = new BeamRecord
        {
            Id = b.Id,
            X = b.TopLeft.X, Y = b.TopLeft.Y, Width = b.Width, Height = b.Height,
            CenterX = b.CenterPoint.X, CenterY = b.CenterPoint.Y,
            Direction = b.Direction, Angle = b.Angle,
            Code = b.Code, InitialCode = b.InitialCode, Signature = b.ComputeSignature(), Zone = b.Zone,
            Length = b.Length, CoreLength = b.CoreLength,
            StartKind = b.StartKind, EndKind = b.EndKind, HasStartSide = b.HasStartSide, HasEndSide = b.HasEndSide,
            StartCenter = b.StartCenter, EndCenter = b.EndCenter,
            HasCut = b.HasCut, CutCount = b.CutCount, IsParent = b.IsParent, IsCutChild = b.IsCutChild,
            HasLoserG = b.HasLoserG, GFlange = b.GFlange,
            SectionWidth = b.SectionWidth, WidthClass = b.WidthClass, StartGOffset = b.StartGOffset, EndGOffset = b.EndGOffset,
            HasDroppedGExtra = b.HasDroppedGExtra, ExportCsv = b.ExportCsv,
            MaterialId = string.IsNullOrEmpty(b.ModelId) ? null : b.ModelId,
            MaterialName = string.IsNullOrEmpty(b.ModelName) ? null : b.ModelName,
        };
        foreach (var h in b.Holes)
            r.Holes.Add(new HoleRecord
            {
                Id = h.Id, BeamId = r.Id, X = h.Location.X, Y = h.Location.Y,
                Origin = h.Origin, ChangedBy = h.ChangedBy, Kind = h.Kind, IsStart = h.IsStart, IsEnd = h.IsEnd,
                Top = h.Top, Center = h.Center, Bottom = h.Bottom, Count = h.Count,
                HasPrevBraceHole = h.HasPrevBraceHole, HasNextBraceHole = h.HasNextBraceHole, IsMachining = h.IsMachining,
            });
        foreach (var l in b.Losers)
            r.Losers.Add(new LoserRecord { BeamId = r.Id, Position = l.Position, Center = l.Center, HasPrevious = l.HasPrevious, HasNext = l.HasNext });
        foreach (var a in b.Adjustments)
            r.Adjustments.Add(new AdjustmentRecord
            {
                Id = a.Id, BeamId = r.Id, Key = a.Key, NewFromStart = a.NewFromStart, Left = a.Left, Right = a.Right, Top = a.Top, Deleted = a.Deleted,
                OriginalFromStart = a.OriginalFromStart, OriginalLeft = a.OriginalLeft, OriginalRight = a.OriginalRight, OriginalTop = a.OriginalTop,
            });
        return r;
    }

    /// <summary>レコードから梁を復元し、ドリル列を計算する。</summary>
    public static Beam ToBeam(BeamRecord r, AnalysisOptions o)
    {
        var b = Beam.Restore(o, r.X, r.Y, r.Width, r.Height, r.Direction);
        b.Id = r.Id;
        b.Code = r.Code; b.InitialCode = r.InitialCode; b.Zone = r.Zone ?? "";
        b.HasCut = r.HasCut; b.CutCount = r.CutCount; b.IsParent = r.IsParent; b.IsCutChild = r.IsCutChild;
        b.CoreLength = r.CoreLength; b.Length = r.Length;
        b.HasStartSide = r.HasStartSide; b.HasEndSide = r.HasEndSide;
        b.StartKind = r.StartKind; b.EndKind = r.EndKind;
        b.StartCenter = r.StartCenter; b.EndCenter = r.EndCenter;
        b.HasLoserG = r.HasLoserG; b.GFlange = r.GFlange;
        b.SectionWidth = r.SectionWidth; b.WidthClass = r.WidthClass; b.StartGOffset = r.StartGOffset; b.EndGOffset = r.EndGOffset;
        b.ExportCsv = r.ExportCsv; b.Angle = r.Angle;
        b.CenterPoint = new Pt(r.CenterX, r.CenterY);
        // 斜めの梁は左上と幅・高さでは表せないので、中心・長辺・短辺・角度から四隅を作り直す
        if (r.Direction == BeamDirection.Inclined) b.SetRotated(b.CenterPoint, r.Width, r.Height, r.Angle);
        b.ModelId = r.MaterialId ?? ""; b.ModelName = r.MaterialName ?? "";
        b.SetSavedDroppedGExtra(r.HasDroppedGExtra);
        foreach (var h in r.Holes)
            b.Holes.Add(new Hole
            {
                Id = h.Id, Location = new Pt(h.X, h.Y), Origin = h.Origin, ChangedBy = h.ChangedBy, Kind = h.Kind,
                IsStart = h.IsStart, IsEnd = h.IsEnd, Top = h.Top, Center = h.Center, Bottom = h.Bottom, Count = h.Count,
                HasPrevBraceHole = h.HasPrevBraceHole, HasNextBraceHole = h.HasNextBraceHole, IsMachining = h.IsMachining, Beam = b,
            });
        foreach (var l in r.Losers)
            b.Losers.Add(new LoserContact { Id = l.Id, WinnerBeamId = r.Id, Position = l.Position, Center = l.Center, HasPrevious = l.HasPrevious, HasNext = l.HasNext });
        foreach (var a in r.Adjustments)
            b.Adjustments.Add(new ColumnAdjustment
            {
                Id = a.Id, Key = a.Key, NewFromStart = a.NewFromStart, Left = a.Left, Right = a.Right, Top = a.Top, Deleted = a.Deleted,
                OriginalFromStart = a.OriginalFromStart, OriginalLeft = a.OriginalLeft, OriginalRight = a.OriginalRight, OriginalTop = a.OriginalTop,
            });
        b.RebuildMachining();
        b.Signature = r.Signature;
        return b;
    }

    /// <summary>レコードからフロア全体を復元する。options は客先の設定（縮尺などはレコードの値で上書きする）。</summary>
    public static FloorModel ToModel(FloorRecord f, AnalysisOptions options)
    {
        var o = options.Clone();
        o.Scale = f.Scale;
        o.KSpan = f.KSpan;
        o.BraceKind = f.BraceKind;
        o.MinimalStrategy = f.MinimalStrategy;
        var m = new FloorModel { Options = o, FloorName = f.FloorName, SourcePath = f.SourceFile };
        var byId = new Dictionary<string, Beam>();
        foreach (var r in f.Beams.OrderBy(b => b.SortOrder))
        {
            var b = ToBeam(r, o);
            byId[r.Id] = b;
            m.Beams.Add(b);
        }
        foreach (var p in f.Pillars)
        {
            var pillar = Pillar.Restore(o, p.Kind, p.Direction, new Pt(p.FirstX, p.FirstY), new Pt(p.LastX, p.LastY), new Pt(p.X, p.Y), p.Span);
            pillar.Id = p.Id; pillar.Code = p.Code; pillar.TagName = p.Tag; pillar.HasTag = !string.IsNullOrEmpty(p.Tag);
            m.Pillars.Add(pillar);
        }
        foreach (var lp in f.LinkParts)
        {
            var part = new LinkPart
            {
                Id = lp.Id, Name = lp.Name, Kind = lp.Kind, Direction = lp.Direction, Center = new Pt(lp.X, lp.Y),
                IsJoint = lp.IsJoint, IsNoBeam = lp.IsNoBeam, BeamId = lp.BeamId ?? "",
            };
            if (lp.BeamId != null && byId.TryGetValue(lp.BeamId, out var beam)) { part.ParentBeam = beam; beam.LinkParts.Add(part); }
            m.LinkParts.Add(part);
        }
        foreach (var br in f.Braces)
        {
            var s = new Pt(br.StartX, br.StartY); var e = new Pt(br.EndX, br.EndY);
            m.Braces.Add(new Brace
            {
                Id = br.Id, Created = true, Length = br.Length, HasStartChange = br.HasStartChange, HasEndChange = br.HasEndChange,
                VplStart = br.VplStart, VplEnd = br.VplEnd,
                Start = new BraceEnd { Point = s, OriginalPoint = new Pt(br.StartOriginalX, br.StartOriginalY), Vpl = br.VplStart },
                End = new BraceEnd { Point = e, OriginalPoint = new Pt(br.EndOriginalX, br.EndOriginalY), Vpl = br.VplEnd },
            });
        }
        foreach (var d in f.DownPillars)
            m.DownPillars.Add(new DownPillarMark
            {
                Id = d.Id, Center = new Pt(d.X, d.Y), Line1 = new Seg(d.AX1, d.AY1, d.AX2, d.AY2), Line2 = new Seg(d.BX1, d.BY1, d.BX2, d.BY2),
                HasBeam = d.HasBeam, HasPillar = d.HasPillar, IsOnBeamCenter = true,
            });
        foreach (var c in f.Cuts)
            m.CutMarks.Add(new CutMark(new[] { new Pt(c.X1, c.Y1), new Pt(c.X2, c.Y2), new Pt(c.X3, c.Y3) }));
        foreach (var a in f.AddedHoles)
            m.AddedHoles.Add(new AddedHoleMark
            {
                Id = a.Id, Center = new Pt(a.X, a.Y), Line1 = new Seg(a.AX1, a.AY1, a.AX2, a.AY2), Line2 = new Seg(a.BX1, a.BY1, a.BX2, a.BY2),
                HoleCenter = new Pt(a.HoleX, a.HoleY), HasBeam = a.HasBeam, Beam = a.BeamId != null && byId.TryGetValue(a.BeamId, out var ab) ? ab : null,
            });
        return m;
    }
}
