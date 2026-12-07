using JwSteel.Core.Geometry;
using JwSteel.Core.Settings;

namespace JwSteel.Core.Model;

/// <summary>
/// 梁の上の「穴グループ」1 か所（梁の長さ方向の 1 位置）。どの面にあけるかは Top / Center / Bottom で持つ。
/// 実際のドリル位置（列）は <see cref="Beam.RebuildMachining"/> がここから計算する。
/// </summary>
public sealed class Hole
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    /// <summary>梁の中心線上の位置（図面座標）</summary>
    public Pt Location { get; set; } = new(0, 0);
    public Pt? LocationCenter { get; set; }
    public HoleOrigin Origin { get; set; }
    /// <summary>最後にこの穴を変更した由来</summary>
    public HoleOrigin ChangedBy { get; set; }
    public EndKind Kind { get; set; }
    public bool IsStart { get; set; }
    public bool IsEnd { get; set; }
    /// <summary>上フランジ（CSV の右面）</summary>
    public bool Top { get; set; }
    /// <summary>ウェブ（CSV の上面）</summary>
    public bool Center { get; set; }
    /// <summary>下フランジ（CSV の左面）</summary>
    public bool Bottom { get; set; }
    public int Count { get; set; }
    public bool HasPrevBraceHole { get; set; }
    public bool HasNextBraceHole { get; set; }
    /// <summary>加工に出すか</summary>
    public bool IsMachining { get; set; }
    /// <summary>梁の長さ方向の座標（J 端では切断点）</summary>
    public double AxisCenter { get; set; }
    /// <summary>B 端で次の穴が近く、片側 2 穴だけにしたもの</summary>
    public bool IsBias { get; set; }
    /// <summary>解析後に人が位置・面を調整した</summary>
    public bool IsAdjusted { get; set; }

    // 連結の穴の組（解析中のみ）
    public Beam? Beam { get; set; }
    public Hole? Paired { get; set; }
    public bool IsPairedChanged { get; set; }
    public int BraceDirection { get; set; }

    public Hole() { }

    /// <summary>由来から既定の種類・穴数を決めて作る（面は呼び出し側で設定する）。</summary>
    public Hole(Pt location, HoleOrigin origin, Pt? locationCenter = null, bool isStart = false, bool isEnd = false)
    {
        Location = location;
        LocationCenter = locationCenter;
        Origin = ChangedBy = origin;
        IsStart = isStart;
        IsEnd = isEnd;
        IsMachining = true;
        Kind = EndKind.Center;
        switch (origin)
        {
            case HoleOrigin.Pillar: Top = Bottom = Center = true; Count = 4; break;
            case HoleOrigin.LoserG: Kind = EndKind.G; Top = Bottom = Center = true; Count = 2; break;
            case HoleOrigin.CutJ: Kind = EndKind.J; Top = Bottom = Center = true; Count = 2; break;
            case HoleOrigin.Winner: Top = Bottom = Center = true; Count = 4; break;
            case HoleOrigin.AddedMark: Top = true; Count = 2; Kind = EndKind.AddedHole; break;
        }
    }

    /// <summary>B 端の穴（BC = 4 穴、BP = 2 穴）</summary>
    public static Hole ForBEnd(Pt location, EndKind kind) => new()
    {
        Location = Pt.Raw(location.X, location.Y),
        Top = true, Center = true, Bottom = true,
        Kind = kind,
        Count = kind == EndKind.BC ? 4 : 2,
        IsBias = kind == EndKind.BP,
    };

    /// <summary>連結の穴（下フランジのみ）</summary>
    public static Hole ForBrace(double x, double y) => new()
    {
        IsMachining = true,
        Origin = HoleOrigin.Brace,
        ChangedBy = HoleOrigin.Brace,
        Bottom = true,
        Location = new Pt(x, y),
    };

    /// <summary>この連結穴から PianchaLianjie（84mm）だけ前後にずらした追加穴を作る。</summary>
    public Hole CreateShifted(bool before, Beam beam, AnalysisOptions o)
    {
        double d = o.U(o.BraceOffset) * (before ? -1 : 1);
        bool h = beam.Direction == BeamDirection.Horizontal;
        double x = h ? Location.X + d : Location.X;
        double y = h ? Location.Y : Location.Y + d;
        var p = new Pt(x, y);
        return new Hole
        {
            IsMachining = true,
            Origin = HoleOrigin.Brace,
            ChangedBy = HoleOrigin.Brace,
            AxisCenter = h ? x : y,
            Location = p,
            LocationCenter = p,
            Bottom = true,
        };
    }

    public double Axis(BeamDirection d) => d == BeamDirection.Horizontal ? Location.X : Location.Y;

    public Hole Clone()
    {
        var c = (Hole)MemberwiseClone();
        c.Location = Location.Clone();
        c.LocationCenter = LocationCenter?.Clone();
        return c;
    }
}

/// <summary>梁端の情報</summary>
public sealed class BeamEnd
{
    public EndKind Kind { get; set; }
    public Hole? Hole { get; set; }
}

/// <summary>
/// 実際のドリル位置 1 列（梁の長さ方向の 1 位置、56mm ピッチの 2 穴）。
/// Left / Right / Top は加工 CSV の面：Left = 左面（下フランジ）、Right = 右面（上フランジ）、Top = 上面（ウェブ）。
/// </summary>
public sealed class HoleColumn
{
    /// <summary>梁の先端からの距離（mm）</summary>
    public double FromStart { get; set; }
    /// <summary>図面座標での位置</summary>
    public double Location { get; set; }
    public bool Left { get; set; }
    public bool Right { get; set; }
    public bool Top { get; set; }
    public HoleOrigin Origin { get; set; }
    /// <summary>G 端のフランジに追加した列（柱の穴と近いと削除される）</summary>
    public bool IsGExtraFlange { get; set; }
    public bool ManualLeft { get; set; }
    public bool ManualRight { get; set; }
    public bool ManualTop { get; set; }
    /// <summary>調整の対象を特定するキー（調整前の位置、0.1mm 単位）</summary>
    public long AdjustmentKey { get; set; }
    /// <summary>人の調整が適用された列</summary>
    public bool IsAdjusted { get; set; }
    /// <summary>この列のもとになった穴グループ（画面での選択・調整用）</summary>
    public Hole? Source { get; set; }

    /// <summary>加工 CSV に出す X 座（先端からの距離。設定により整数に丸める）</summary>
    public double CsvX(CsvOptions csv) => csv.AllowDecimal ? FromStart : Math.Round(FromStart, 0, MidpointRounding.AwayFromZero);

    /// <summary>CSV の 1 行（y は面ごとの Y 座標）</summary>
    public string ToCsvLine(double y, CsvOptions csv)
    {
        double x = CsvX(csv);
        return $"{F(csv.HoleDiameter)},絶対,先端,{F(x)},{F(y)},1,{F(csv.HorizontalPitch)},1,{F(csv.VerticalPitch)},\r\n";
    }

    private static string F(double v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>梁の寸法表示用の基準点（梁端・芯・穴位置）</summary>
public sealed class BeamMark
{
    public bool IsBeamStart { get; set; }
    public bool IsBeamEnd { get; set; }
    public bool IsCenter { get; set; }
    public bool IsCenterStart { get; set; }
    public bool IsCenterEnd { get; set; }
    public double Coordinate { get; set; }
    public Pt? Point { get; set; }
    public double FromPrevious { get; set; }
    public double FromBeamStart { get; set; }
    public Hole? Hole { get; set; }
    public bool IsBias { get; set; }
}
