using JwSteel.Core.Model;

namespace JwSteel.Core.Output;

/// <summary>穴をあける面（加工 CSV の面名と対応）</summary>
public enum SolidFace
{
    /// <summary>右面穴 = 上フランジ</summary>
    TopFlange,
    /// <summary>上面穴 = ウェブ</summary>
    Web,
    /// <summary>左面穴 = 下フランジ</summary>
    BottomFlange,
}

/// <summary>
/// 3D 上の穴 1 個。X は先端からの距離、Y は加工 CSV と同じ面座標
/// （フランジ：面の中心が原点、ウェブ：上フランジ外面が原点で下向きに ＋）。
/// </summary>
public sealed class SolidHole
{
    public required HoleColumn Column { get; init; }
    public required SolidFace Face { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double Diameter { get; init; }
    /// <summary>手動で追加した穴</summary>
    public bool Manual { get; init; }
    /// <summary>対の 2 個目（CSV の 1 行を穴ピッチで 2 穴に展開した側）</summary>
    public bool IsPartner { get; init; }
    /// <summary>空なら問題なし（材料の外・ウェブと干渉など）</summary>
    public List<string> Problems { get; } = new();

    public string FaceName => Face switch
    {
        SolidFace.TopFlange => "右面穴（上フランジ）",
        SolidFace.Web => "上面穴（ウェブ）",
        _ => "左面穴（下フランジ）",
    };
}

/// <summary>
/// 梁 1 本の 3D 形状（H 形鋼の断面・長さ・穴）。穴の位置は加工 CSV と同じ式で求めるので、
/// 3D に見えている位置がそのまま加工機に渡る位置になる。
///
/// 座標系（mm）：X = 材軸（先端 0 → 尾端 Length）、Y = 横（加工機で上を向く側が ＋）、Z = 鉛直（梁下端 0 → 上端 H）。
/// </summary>
public sealed class BeamSolid
{
    public double H { get; private init; }
    public double B { get; private init; }
    public double Tw { get; private init; }
    public double Tf { get; private init; }
    public double Length { get; private init; }
    public double HolePitch { get; private init; }
    public List<SolidHole> Holes { get; } = new();

    public static BeamSolid Build(Beam beam)
    {
        var o = beam.Options;
        var (h, b, tw, tf) = beam.Section;
        var solid = new BeamSolid { H = h, B = b, Tw = tw, Tf = tf, Length = Math.Max(beam.Length, 0), HolePitch = o.HolePitch };
        foreach (var c in beam.Columns.OrderBy(t => t.FromStart))
        {
            double x = c.CsvX(o.Csv);
            if (c.Right) solid.AddPair(c, SolidFace.TopFlange, x, beam.CsvFlangeY, o.Csv.HoleDiameter, c.ManualRight);
            if (c.Top) solid.AddPair(c, SolidFace.Web, x, beam.CsvWebY, o.Csv.HoleDiameter, c.ManualTop);
            if (c.Left) solid.AddPair(c, SolidFace.BottomFlange, x, beam.CsvFlangeY, o.Csv.HoleDiameter, c.ManualLeft);
        }
        return solid;
    }

    /// <summary>加工 CSV の 1 行（Y 座 y の 1 穴）は、加工図と同じく y と y＋穴ピッチ の 2 穴になる。</summary>
    private void AddPair(HoleColumn column, SolidFace face, double x, double y, double diameter, bool manual)
    {
        Holes.Add(Check(new SolidHole { Column = column, Face = face, X = x, Y = y, Diameter = diameter, Manual = manual }));
        Holes.Add(Check(new SolidHole { Column = column, Face = face, X = x, Y = y + HolePitch, Diameter = diameter, Manual = manual, IsPartner = true }));
    }

    private SolidHole Check(SolidHole h)
    {
        double r = h.Diameter / 2;
        if (h.Face == SolidFace.Web)
        {
            if (h.Y - r < Tf || h.Y + r > H - Tf)
                h.Problems.Add($"ウェブの範囲外（フランジに掛かる）：有効範囲 {Tf + r:0.#}～{H - Tf - r:0.#}");
        }
        else if (Math.Abs(h.Y) + r > B / 2)
            h.Problems.Add($"フランジ幅の外：有効範囲 ±{B / 2 - r:0.#}");
        else if (Math.Abs(h.Y) - r < Tw / 2)
            h.Problems.Add($"ウェブと干渉（ウェブ厚 {Tw:0.#}）");
        if (h.X - r < 0 || h.X + r > Length)
            h.Problems.Add($"製品長の外：製品長 {Length:0.#}");
        return h;
    }

    /// <summary>穴の軸の両端（板を貫く向き。protrude だけ板からはみ出させる）</summary>
    public ((double X, double Y, double Z) A, (double X, double Y, double Z) B) Axis(SolidHole h, double protrude)
    {
        switch (h.Face)
        {
            case SolidFace.Web:
                double z = H - h.Y;
                return ((h.X, -Tw / 2 - protrude, z), (h.X, Tw / 2 + protrude, z));
            case SolidFace.TopFlange:
                return ((h.X, h.Y, H - Tf - protrude), (h.X, h.Y, H + protrude));
            default:
                return ((h.X, h.Y, -protrude), (h.X, h.Y, Tf + protrude));
        }
    }
}
