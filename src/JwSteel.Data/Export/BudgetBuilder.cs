using JwSteel.Core;
using JwSteel.Core.Storage;

namespace JwSteel.Data.Export;

/// <summary>工事の解析結果から予算（見積）の明細を作る。</summary>
public static class BudgetBuilder
{
    /// <summary>
    /// 梁の幅ごとに選べる型番の候補。候補が無い幅があれば error に理由を返す。
    /// </summary>
    public static Dictionary<BeamWidthClass, List<Material>>? BeamCandidates(IEnumerable<BeamRecord> beams, IEnumerable<Material> materials, out string? error)
    {
        error = null;
        var widths = beams.Select(b => b.WidthClass).Distinct().OrderBy(w => w).ToList();
        var beamMaterials = materials.Where(m => m.Kind == MaterialKind.Beam).ToList();
        var result = widths.ToDictionary(w => w, w => beamMaterials.Where(m => (m.BeamWidth ?? BeamWidthClass.W100) == w).ToList());
        var missing = result.Where(kv => kv.Value.Count == 0).Select(kv => $"{(int)kv.Key}mm").ToList();
        if (missing.Count > 0)
        {
            error = $"幅 {string.Join("・", missing)} の梁の型番が基礎データに登録されていません。\n" +
                    "基礎データで梁の材料を追加し、「梁の幅」を選んでから予算を作成してください。";
            return null;
        }
        return result;
    }

    /// <summary>
    /// 金物（B・BG の個数）、梁（幅ごとの総延長 m）、柱（符号ごとの本数）を明細にする。
    /// 材料は GeneralTitle（図面上の呼び名）で引く。見つからない材料があれば error に返す。
    /// </summary>
    public static Budget? Build(Project project, IReadOnlyList<BeamRecord> beams, IReadOnlyList<PillarRecord> pillars, IReadOnlyList<LinkPartRecord> linkParts,
                                IReadOnlyList<Material> materials, IReadOnlyDictionary<BeamWidthClass, Material> beamModels, out string? error)
    {
        error = null;
        var budget = new Budget { ProjectId = project.Id, ProjectName = project.ProjectName };

        BudgetItem Item(Material m, decimal number) => new()
        {
            Name = m.Name,
            Number = number,
            UnitPrice = m.UnitPrice,
            UnitName = m.UnitName,
            Amount = number * m.UnitPrice,
            Origin = BudgetOrigin.Auto,
            MaterialId = m.Id,
            ModelParameter = m.Parameter,
            Kind = m.Kind,
            MaterialTypeName = m.Type?.Name ?? "",
        };

        foreach (var g in linkParts.Where(l => l.Kind != LinkPartKind.None).GroupBy(l => l.Kind).OrderBy(g => g.Key))
        {
            string title = g.Key.ToString();
            var m = materials.FirstOrDefault(t => t.GeneralTitle == title);
            if (m == null) { error = title + " の材料が基礎データにありません"; return null; }
            budget.Items.Add(Item(m, g.Count()));
        }

        foreach (var g in beams.GroupBy(b => b.WidthClass).OrderBy(g => g.Key))
        {
            if (!beamModels.TryGetValue(g.Key, out var m)) { error = $"幅 {(int)g.Key}mm の梁の型番が選ばれていません"; return null; }
            budget.Items.Add(Item(m, Convert.ToDecimal(g.Sum(b => b.Length) / 1000)));
        }

        foreach (var g in pillars.Where(p => !string.IsNullOrEmpty(p.Tag)).GroupBy(p => p.Tag).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var m = materials.FirstOrDefault(t => t.GeneralTitle == g.Key);
            if (m == null) { error = g.Key + " の材料が基礎データにありません"; return null; }
            budget.Items.Add(Item(m, g.Count()));
        }

        budget.Amount = budget.Items.Sum(i => i.Amount);
        return budget;
    }
}

/// <summary>梁統計（梁リスト）の 1 行：同じ梁番号をまとめたもの。</summary>
public sealed class BeamListRow
{
    public string Code { get; set; } = "";
    public string InitialCode { get; set; } = "";
    public int Count { get; set; }
    public Dictionary<string, int> FloorCounts { get; } = new();
    public double Length { get; set; }
    public double CoreLength { get; set; }
    public double TotalMeters => Math.Round(Length * Count / 1000, 3);
    public string Ends { get; set; } = "";
    public string Holes { get; set; } = "";
    public string Zone { get; set; } = "";
    public string Material { get; set; } = "";
    public string Status { get; set; } = "";
    public List<BeamRecord> Beams { get; } = new();

    public static List<BeamListRow> Build(IEnumerable<(BeamRecord Beam, string FloorName)> beams)
    {
        var rows = new List<BeamListRow>();
        foreach (var g in beams.GroupBy(x => x.Beam.Code).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = g.First().Beam;
            var row = new BeamListRow
            {
                Code = g.Key,
                InitialCode = first.InitialCode,
                Count = g.Count(),
                Length = first.Length,
                CoreLength = first.CoreLength,
                Ends = $"{first.StartKind}-{first.EndKind}",
                Zone = string.Join("/", g.Select(x => x.Beam.Zone).Where(z => !string.IsNullOrEmpty(z)).Distinct()),
                Material = first.MaterialName ?? "",
            };
            foreach (var (beam, floor) in g)
            {
                row.FloorCounts[floor] = row.FloorCounts.GetValueOrDefault(floor) + 1;
                row.Beams.Add(beam);
            }
            int holes = first.Holes.Count;
            row.Holes = holes > 0 ? holes.ToString() : "";
            var status = new List<string>();
            if (g.Any(x => !x.Beam.ExportCsv)) status.Add("CSV対象外あり");
            if (g.Any(x => x.Beam.HasDroppedGExtra)) status.Add("G端追加穴削除");
            if (g.Any(x => x.Beam.Holes.Any(h => h.Origin == HoleOrigin.Manual))) status.Add("手動穴あり");
            if (g.Any(x => x.Beam.Adjustments.Count > 0)) status.Add("穴調整あり");
            if (g.Select(x => x.Beam.Signature).Distinct().Count() > 1) status.Add("穴の並びが不一致");
            row.Status = string.Join("・", status);
            rows.Add(row);
        }
        return rows;
    }
}
