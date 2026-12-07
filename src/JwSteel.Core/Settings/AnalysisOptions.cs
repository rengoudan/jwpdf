namespace JwSteel.Core.Settings;

/// <summary>穴の由来ごとに、どの面（上フランジ・ウェブ・下フランジ）へ穴をあけるか。</summary>
public readonly record struct FaceFlags(bool Top, bool Center, bool Bottom);

/// <summary>穴の由来 × 最小穴あけ方針 → 面の既定と上書き。</summary>
public sealed class HoleFaceRules
{
    private static readonly Dictionary<HoleOrigin, FaceFlags> DefaultNormal = new()
    {
        [HoleOrigin.Pillar] = new(true, true, false),
        [HoleOrigin.DownPillar] = new(false, true, true),
        [HoleOrigin.Winner] = new(true, true, true),
        [HoleOrigin.LoserG] = new(false, true, false),
        [HoleOrigin.CutJ] = new(false, true, false),
        [HoleOrigin.AddedMark] = new(true, false, false),
    };

    private static readonly Dictionary<HoleOrigin, FaceFlags> DefaultMinimal = new()
    {
        [HoleOrigin.Pillar] = new(true, true, false),
        [HoleOrigin.DownPillar] = new(false, true, true),
        [HoleOrigin.Winner] = new(false, true, false),
        [HoleOrigin.LoserG] = new(false, true, false),
        [HoleOrigin.CutJ] = new(false, true, false),
        [HoleOrigin.AddedMark] = new(true, false, false),
    };

    private readonly Dictionary<(bool minimal, HoleOrigin origin), FaceFlags> _overrides = new();

    /// <summary>設定できる由来（画面の一覧順）</summary>
    public static IReadOnlyList<HoleOrigin> ConfigurableOrigins { get; } = new[]
    {
        HoleOrigin.Pillar, HoleOrigin.DownPillar, HoleOrigin.Winner, HoleOrigin.LoserG, HoleOrigin.CutJ, HoleOrigin.AddedMark
    };

    public static FaceFlags Default(bool minimal, HoleOrigin origin) =>
        (minimal ? DefaultMinimal : DefaultNormal).TryGetValue(origin, out var f) ? f : default;

    public FaceFlags Get(bool minimal, HoleOrigin origin) =>
        _overrides.TryGetValue((minimal, origin), out var f) ? f : Default(minimal, origin);

    public void Set(bool minimal, HoleOrigin origin, FaceFlags flags)
    {
        if (flags == Default(minimal, origin)) _overrides.Remove((minimal, origin));
        else _overrides[(minimal, origin)] = flags;
    }

    public void Reset() => _overrides.Clear();

    public IEnumerable<(bool Minimal, HoleOrigin Origin, FaceFlags Flags)> Overrides =>
        _overrides.Select(kv => (kv.Key.minimal, kv.Key.origin, kv.Value));

    public HoleFaceRules Clone()
    {
        var c = new HoleFaceRules();
        foreach (var kv in _overrides) c._overrides[kv.Key] = kv.Value;
        return c;
    }
}

/// <summary>加工 CSV の設定</summary>
public sealed class CsvOptions
{
    /// <summary>横方向の穴数</summary>
    public int HorizontalCount { get; set; } = 1;
    /// <summary>横方向のピッチ</summary>
    public double HorizontalPitch { get; set; } = 56;
    /// <summary>縦方向の穴数</summary>
    public int VerticalCount { get; set; } = 1;
    /// <summary>縦方向のピッチ</summary>
    public double VerticalPitch { get; set; }
    /// <summary>穴径（mm）</summary>
    public double HoleDiameter { get; set; } = 17.5;
    /// <summary>Y の調整量（mm）</summary>
    public double YAdjust { get; set; } = 0.5;
    /// <summary>穴位置に小数を許すか（false なら四捨五入して整数）</summary>
    public bool AllowDecimal { get; set; } = true;

    public CsvOptions Clone() => (CsvOptions)MemberwiseClone();
}

/// <summary>
/// 図面の解析と穴計算に使う設定一式。解析 1 回（＝1 つの階）につき 1 つ作り、モデルが参照する。
/// 長さの単位：図面単位（jww の座標）と実寸 mm があり、mm ÷ <see cref="Scale"/> = 図面単位。
/// </summary>
public sealed class AnalysisOptions
{
    /// <summary>図面の縮尺の分母（1/100 なら 100）</summary>
    public double Scale { get; set; } = 100;

    // ---- 色による図形の割り当て（線色番号） ----
    public int BeamColor { get; set; } = 3;
    public int CuttingColor { get; set; } = 2;
    public int PillarColor { get; set; } = 8;
    public int DownPillarColor { get; set; } = 4;
    public int BraceColor { get; set; } = 6;
    /// <summary>追加穴マークの色（-1 = 使わない）</summary>
    public int AddedHoleColor { get; set; } = -1;
    /// <summary>柱符号の文字色（内容で判別できないときだけ使う。-1 = なし）</summary>
    public int TextColor { get; set; } = -1;

    public DrawingMethod PillarDrawing { get; set; } = DrawingMethod.Shape;
    public DrawingMethod CuttingDrawing { get; set; } = DrawingMethod.Shape;
    public BraceParsing BraceParsing { get; set; } = BraceParsing.OnBeam;
    public BraceKind BraceKind { get; set; } = BraceKind.BR8;
    public KPillarSpan KSpan { get; set; } = KPillarSpan.A900;
    /// <summary>K 柱の間隔を図面から自動判定する</summary>
    public bool KSpanAuto { get; set; }
    /// <summary>最小穴あけ方針</summary>
    public bool MinimalStrategy { get; set; }
    /// <summary>面積 0 の候補矩形を梁から除外する</summary>
    public bool ExcludeDegenerateRectangles { get; set; }
    /// <summary>幅が 100 / 200 のどちらでもない矩形を梁から除外する</summary>
    public bool ExcludeUnknownWidthBeams { get; set; } = true;
    /// <summary>自動解析（図面に合わせて設定を調整してよい）</summary>
    public bool AutoParse { get; set; }

    // ---- 寸法（mm） ----
    /// <summary>梁どうしが接触しているとみなす隙間</summary>
    public double TouchGap { get; set; } = 120;
    /// <summary>切断記号と梁の近接距離</summary>
    public double NearCutMax { get; set; } = 1;
    /// <summary>勝方 100 のときの勝方と敗方の隙間</summary>
    public double GGap { get; set; } = 5;
    /// <summary>勝方 200 のときの勝方と敗方の隙間</summary>
    public double GGap200 { get; set; } = 5;
    /// <summary>G 端の穴の端面からの距離</summary>
    public double GEdgeDistance { get; set; } = 35;
    /// <summary>穴ピッチ（B 部材の穴間隔）</summary>
    public double HolePitch { get; set; } = 56;
    /// <summary>梁の幅の許容差</summary>
    public double BeamWidthTolerance { get; set; } = 15;
    /// <summary>G 端のフランジ追加穴と柱の穴の最小間隔（0 = 削除しない）</summary>
    public double GExtraPillarMinGap { get; set; } = 45;
    /// <summary>連結の追加穴のずらし量</summary>
    public double BraceOffset { get; set; } = 84;
    /// <summary>連結どうしの最小間隔（未換算）</summary>
    public double BraceSpacing { get; set; } = 43;
    /// <summary>連結の端のずれ判定</summary>
    public double BraceShiftThreshold { get; set; } = 22;
    /// <summary>VPL 部品の幅</summary>
    public double VplWidth { get; set; } = 96;
    /// <summary>K 柱の実幅</summary>
    public double KWidth { get; set; } = 1000;
    public double KErrorMargin { get; set; } = 60;
    public double PillarCenterMax { get; set; } = 8;
    /// <summary>ウェブ厚</summary>
    public double WebThickness { get; set; } = 5.5;
    /// <summary>一般的な許容誤差</summary>
    public double MaxError { get; set; } = 5;
    /// <summary>角度を整数に丸める許容差（度）</summary>
    public double AngleTolerance { get; set; } = 0.5;
    public double TextMaxDistance { get; set; } = 100;
    public double LinkPartWidth { get; set; } = 100;
    public double LinkPartHeight { get; set; } = 48;

    public CsvOptions Csv { get; set; } = new();
    public HoleFaceRules HoleRules { get; set; } = new();

    // ---- 派生値 ----
    /// <summary>mm → 図面単位</summary>
    public double U(double mm) => mm / Scale;
    /// <summary>縮尺の桁数（1/100 → 2）</summary>
    public int ScaleDigits => (int)Math.Log(Scale, 10);
    /// <summary>梁の幅・高さを丸める桁数</summary>
    public int SizeRoundDigits => Math.Clamp(ScaleDigits - 2, 0, 15);

    public static BeamWidthClass ClassifyWidth(double widthMm) => widthMm >= 150 ? BeamWidthClass.W200 : BeamWidthClass.W100;
    public bool IsKnownWidth(double widthMm) => Math.Abs(widthMm - (int)ClassifyWidth(widthMm)) <= BeamWidthTolerance;
    public double WinnerGap(BeamWidthClass winner) => winner == BeamWidthClass.W200 ? GGap200 : GGap;
    /// <summary>勝方の中心線から敗方の端面までの距離 = 勝方の公称幅/2 + 隙間</summary>
    public double WinnerGOffset(BeamWidthClass winner) => (int)winner / 2.0 + WinnerGap(winner);
    public static string GenericBeamName(BeamWidthClass w) => w == BeamWidthClass.W200 ? "H-200x200" : "H-200x100";

    public AnalysisOptions Clone()
    {
        var c = (AnalysisOptions)MemberwiseClone();
        c.Csv = Csv.Clone();
        c.HoleRules = HoleRules.Clone();
        return c;
    }
}
