namespace JwSteel.Core;

/// <summary>梁・矩形の向き</summary>
public enum BeamDirection { Horizontal = 0, Vertical = 1, RightUp = 2, RightDown = 3, Inclined = 4 }

/// <summary>上下左右（相手に対する位置、切断記号の向き、部材の向き）</summary>
public enum Side { Up = -1, Down = 1, Left = -2, Right = 2 }

/// <summary>部材の種類</summary>
public enum LinkPartKind { None = 0, B = 1, BG = 2 }

/// <summary>部材ができた理由</summary>
public enum LinkPartOrigin { OnlyG = 0, UpPillar = 1, DownPillar = 2, BothPillar = 3 }

/// <summary>
/// 梁端・穴グループの種類。Center は端部以外。
/// BC は B 端の完全な 4 穴、BP は B 端の部分 2 穴（端から 150mm 未満に次の穴があるとき）。
/// </summary>
public enum EndKind { Center = 0, B = 1, J = 2, G = 3, BC = 4, BP = 5, AddedHole = 6 }

/// <summary>穴の由来</summary>
public enum HoleOrigin
{
    /// <summary>柱</summary>
    Pillar = 0,
    /// <summary>敗方の G 端</summary>
    LoserG = 1,
    /// <summary>切断（継手）の J 端</summary>
    CutJ = 2,
    /// <summary>勝方（敗方が当たる位置）</summary>
    Winner = 3,
    /// <summary>追加穴マーク</summary>
    AddedMark = 4,
    /// <summary>連結（ブレース）</summary>
    Brace = 5,
    /// <summary>下階柱</summary>
    DownPillar = 6,
    /// <summary>手動で追加</summary>
    Manual = 7,
}

public enum PillarKind { Single = 0, K = 1, None = 2 }

/// <summary>K 柱の間隔（mm）</summary>
public enum KPillarSpan { A900 = 900, A910 = 910 }

public enum PortKind { Start = 0, End = 1 }

/// <summary>連結部品の種類。BR8 は勝方に追加穴、VPL（関東）は敗方の穴を使う。</summary>
public enum BraceKind { BR8 = 0, VPL = 1 }

/// <summary>連結の解析方法</summary>
public enum BraceParsing { OnBeam = 0, CenterPoint = 1 }

/// <summary>柱・切断記号の描き方（線の輪郭 / ソリッド）</summary>
public enum DrawingMethod { Line = 0, Shape = 1 }

/// <summary>敗方 G 端のフランジ穴の端からの距離</summary>
public enum GFlangeDistance { A29 = 29, A35 = 35 }

/// <summary>梁の幅の区分（mm）</summary>
public enum BeamWidthClass { W100 = 100, W200 = 200 }

/// <summary>VPL の梁端に対する位置（上左・上右・下左・下右・左上・右上・左下・右下）</summary>
public enum VplPosition { UpLeft, UpRight, DownLeft, DownRight, LeftUp, RightUp, LeftDown, RightDown }

public enum CreateOrigin { Analysis = 0, Manual = 1 }

public enum MaterialKind { Beam = 0, Pillar = 1, Hardware = 2 }

public enum BudgetOrigin { Auto = 0, Unmatched = 1, Custom = 2 }

public enum ProjectStatus { Created = 0, Parsed = 1, Budgeted = 2 }

/// <summary>出力図面でのレイヤ・色の割り当て（番号は旧図面と同じ）</summary>
public enum DrawLayer
{
    None = 0, Beam = 1, Block = 2, Pillar = 3, Hole = 4, LinkPart = 5, DownPillar = 6,
    Text = 7, Cutting = 8, AddedHole = 9, Star = 10, ConnectingLine = 11
}
