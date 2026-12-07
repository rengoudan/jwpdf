using System.Text;
using JwSteel.Core.Model;
using JwSteel.Jww;

namespace JwSteel.Core.Output;

/// <summary>図形の並びを jww ファイルに書き出す。ヘッダー（縮尺・レイヤ設定）は縮尺ごとのテンプレートから引き継ぐ。</summary>
public static class JwwExporter
{
    /// <summary>テンプレートのあるフォルダ（既定は実行ファイルの Templates）</summary>
    public static string TemplateDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "Templates");

    /// <summary>縮尺に合うテンプレート。無ければ template100.jww。</summary>
    public static string TemplateFor(double scale)
    {
        string name = $"template{(int)Math.Round(scale)}.jww";
        string path = Path.Combine(TemplateDirectory, name);
        if (File.Exists(path)) return path;
        foreach (var fallback in new[] { "template.jww", "template100.jww", "template150.jww", "template200.jww" })
        {
            path = Path.Combine(TemplateDirectory, fallback);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("jww のテンプレートが見つかりません: " + TemplateDirectory);
    }

    public static void Save(Drawing drawing, double scale, string path)
    {
        var doc = JwwDocument.FromTemplate(TemplateFor(scale));
        foreach (var item in drawing.Items) doc.Entities.AddRange(ToEntities(item));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        doc.Save(path);
    }

    private static T Pen<T>(T e, DrawItem item) where T : JwwEntity
    {
        e.PenColor = (ushort)item.Color;
        e.PenStyle = (byte)item.Style;
        e.Layer = (ushort)(item.Layer == DrawLayer.None ? 0 : (int)item.Layer + 1);
        return e;
    }

    public static IEnumerable<JwwEntity> ToEntities(DrawItem item)
    {
        switch (item)
        {
            case DrawLine l:
                yield return Pen(new JwwLine(l.X1, l.Y1, l.X2, l.Y2), item);
                break;
            case DrawCircle c:
                yield return Pen(new JwwArc { CenterX = c.X, CenterY = c.Y, Radius = c.Radius, StartAngle = 0, SweepAngle = Math.PI * 2, IsFullCircle = true }, item);
                break;
            case DrawArc a:
            {
                // jww の円弧は反時計回りだけなので、時計回りは始点を入れ替える
                double start = a.Sweep >= 0 ? a.Start : a.Start + a.Sweep;
                yield return Pen(new JwwArc { CenterX = a.X, CenterY = a.Y, Radius = a.Radius, StartAngle = Normalize(start), SweepAngle = Math.Abs(a.Sweep), IsFullCircle = false }, item);
                break;
            }
            case DrawText t:
                yield return Pen(MakeText(t.X, t.Y, t.Text, t.SizeX, t.SizeY, t.Angle), item);
                break;
            case DrawDot p:
                yield return Pen(new JwwPoint { X = p.X, Y = p.Y }, item);
                break;
            case DrawSolid s:
                yield return Pen(new JwwSolid
                {
                    StartX = s.A.X, StartY = s.A.Y, EndX = s.B.X, EndY = s.B.Y,
                    P2X = s.C.X, P2Y = s.C.Y, P3X = s.D.X, P3Y = s.D.Y,
                }, item);
                break;
            case DrawDim d:
            {
                var dim = Pen(new JwwDimension(), item);
                dim.Line = Pen(new JwwLine(d.X1, d.Y1, d.X2, d.Y2), item);
                double tx, ty;
                if (d.TextAt is not null) { tx = d.TextAt.X; ty = d.TextAt.Y; }
                else
                {
                    bool longEnough = Math.Abs(d.X2 - d.X1) + Math.Abs(d.Y2 - d.Y1) >= 2;
                    tx = longEnough ? (d.X1 + d.X2) / 2 : d.X1;
                    ty = longEnough ? (d.Y1 + d.Y2) / 2 : d.Y1;
                }
                dim.Text = Pen(MakeText(tx, ty, d.Text, d.SizeX, d.SizeY, d.TextAngle), item);
                dim.Text.PenStyle = 1;
                yield return dim;
                yield return new JwwPoint { X = d.X1, Y = d.Y1, PenColor = (ushort)d.DotColor, PenStyle = 1, Layer = dim.Layer };
                yield return new JwwPoint { X = d.X2, Y = d.Y2, PenColor = (ushort)d.DotColor, PenStyle = 1, Layer = dim.Layer };
                break;
            }
        }
    }

    private static double Normalize(double rad)
    {
        double two = Math.PI * 2;
        rad %= two;
        return rad < 0 ? rad + two : rad;
    }

    private static JwwText MakeText(double x, double y, string text, double sizeX, double sizeY, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180;
        double length = TextWidth(text) * sizeX;
        return new JwwText
        {
            X1 = x, Y1 = y,
            X2 = x + length * Math.Cos(rad), Y2 = y + length * Math.Sin(rad),
            SizeX = sizeX, SizeY = sizeY, Spacing = 0, AngleDeg = angleDeg,
            FontName = "ＭＳ ゴシック", Text = text,
        };
    }

    /// <summary>半角 = 1、全角 = 2 として数えた文字幅</summary>
    private static double TextWidth(string text) => text.Sum(ch => ch < 0x80 ? 0.5 : 1.0) * 2;

    // ------------------------------------------------------------------ フロア単位の出力

    /// <summary>フロアの全梁の加工図を、梁番号ごとに 1 ファイルずつ出力する。戻り値は出力したファイル数。</summary>
    public static int SaveBeamSheets(FloorModel model, string folder)
    {
        Directory.CreateDirectory(folder);
        int n = 0;
        foreach (var g in model.Beams.Where(b => b.IsAxisAligned && b.Marks.Count > 0).GroupBy(b => b.Code))
        {
            var beam = g.First();
            int count = g.Count();
            string name = SafeFileName(count > 1 ? $"{g.Key}({count}).jww" : $"{g.Key}.jww");
            Save(BeamDrawing.Build(beam).Drawing, model.Scale, Path.Combine(folder, name));
            n++;
        }
        return n;
    }

    public static void SaveFloorSheet(FloorModel model, FloorSheet sheet, string path) =>
        Save(FloorDrawing.Build(model, sheet), model.Scale, path);

    public static string SafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        var bad = Path.GetInvalidFileNameChars();
        foreach (var ch in name) sb.Append(Array.IndexOf(bad, ch) >= 0 ? '_' : ch);
        return sb.ToString();
    }
}
