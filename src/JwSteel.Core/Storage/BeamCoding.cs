using JwSteel.Core.Analysis;

namespace JwSteel.Core.Storage;

/// <summary>
/// 梁番号の付け直し。初期番号（長さと端の種類から決まる番号）が同じ梁を、穴の並び（シグネチャ）ごとに枝番 A・B・C… で区別する。
/// 工事全体（複数の階）をまとめて渡すと、階をまたいで同じ梁が同じ番号になる。
/// </summary>
public static class BeamCoding
{
    /// <summary>番号が変わった梁を返す。</summary>
    public static List<BeamRecord> Unify(IEnumerable<BeamRecord> beams)
    {
        var changed = new List<BeamRecord>();
        void Set(BeamRecord b, string code)
        {
            if (b.Code == code) return;
            b.Code = code;
            changed.Add(b);
        }
        foreach (var group in beams.Where(b => !string.IsNullOrEmpty(b.InitialCode)).GroupBy(b => b.InitialCode))
        {
            var list = group.ToList();
            if (list.Count == 1)
            {
                Set(list[0], group.Key);
                continue;
            }
            var bySignature = list.GroupBy(b => b.Signature).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            string baseCode = group.Key.EndsWith('A') ? group.Key[..^1] : group.Key;
            if (bySignature.Count == 1)
            {
                foreach (var b in list) Set(b, baseCode);
                continue;
            }
            bool hasRest = baseCode.Contains('+');
            for (int i = 0; i < bySignature.Count; i++)
            {
                string code = baseCode + FloorAnalyzer.Suffix(i, hasRest);
                foreach (var b in bySignature[i]) Set(b, code);
            }
        }
        return changed;
    }
}
