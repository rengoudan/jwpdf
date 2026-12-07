namespace JwSteel.Core.Geometry;

/// <summary>
/// 図面座標の点。生成時に小数 6 桁へ丸める（jww の座標誤差を吸収するため）。
/// 梁端の延長などで座標を書き換えるので可変。
/// </summary>
public sealed class Pt
{
    public const int Precision = 6;

    public double X { get; set; }
    public double Y { get; set; }

    public Pt(double x, double y)
    {
        X = Math.Round(x, Precision);
        Y = Math.Round(y, Precision);
    }

    private Pt() { }

    /// <summary>丸めずにそのまま持つ点</summary>
    public static Pt Raw(double x, double y) => new() { X = x, Y = y };

    public Pt Clone() => Raw(X, Y);

    /// <summary>座標が完全に一致するか</summary>
    public bool Same(Pt? other) => other is not null && X == other.X && Y == other.Y;

    /// <summary>X・Y とも 10mm 未満の差か</summary>
    public bool Near(Pt? other, double scale) =>
        other is not null && Math.Abs(X - other.X) < 10 / scale && Math.Abs(Y - other.Y) < 10 / scale;

    public double DistanceTo(Pt o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));

    /// <summary>縮尺の桁数（log10）で丸めた点</summary>
    public Pt Coarse(int digits) => Raw(Math.Round(X, digits), Math.Round(Y, digits));

    public override string ToString() => FormattableString.Invariant($"({X}, {Y})");
}
