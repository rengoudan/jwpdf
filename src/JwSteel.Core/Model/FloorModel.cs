using JwSteel.Core.Settings;

namespace JwSteel.Core.Model;

/// <summary>1 フロア（伏図 1 枚）の解析結果。</summary>
public sealed class FloorModel
{
    public AnalysisOptions Options { get; set; } = new();
    public string FloorName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public double Scale => Options.Scale;

    /// <summary>出力対象の梁（切断された梁は子梁に置き換わっている）</summary>
    public List<Beam> Beams { get; set; } = new();
    /// <summary>切断前の親梁（出力しない）</summary>
    public List<Beam> ParentBeams { get; set; } = new();
    /// <summary>矩形から作った梁すべて（切断前）</summary>
    public List<Beam> RawBeams { get; set; } = new();
    public List<Pillar> Pillars { get; set; } = new();
    public List<LinkPart> LinkParts { get; set; } = new();
    public List<Touch> Touches { get; set; } = new();
    public List<Brace> Braces { get; set; } = new();
    public List<DownPillarMark> DownPillars { get; set; } = new();
    public List<AddedHoleMark> AddedHoles { get; set; } = new();
    public List<CutMark> CutMarks { get; set; } = new();
    public List<TextTag> Tags { get; set; } = new();

    public BraceParsing? BraceMethodUsed { get; set; }
    public double NearCutMaxUsed { get; set; }
    public bool RectangleOverflow { get; set; }
    /// <summary>連結穴を柱穴の先へ移動できなかった梁</summary>
    public List<Beam> BraceShiftBlockedBeams { get; } = new();
    public List<string> Messages { get; } = new();

    /// <summary>B・BG 金物の数（切断梁を作った時点の集計。下階柱で追加される分は含めない）</summary>
    public int BCount { get; set; }
    public int BGCount { get; set; }
    public int SinglePillarCount => Pillars.Count(p => p.Kind == PillarKind.Single);
    public int KPillarCount => Pillars.Count(p => p.Kind == PillarKind.K);
    public bool HasBeams => Beams.Count > 0;

    /// <summary>加工 CSV（フロア全体）。梁の並びは現在の <see cref="Beams"/> の順。</summary>
    public string ToProcessCsv()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("CBF V2.0\r\n");
        int n = 1;
        foreach (var beam in Beams)
            sb.Append(beam.ToProcessCsv(n++, FloorName));
        return sb.ToString();
    }
}
