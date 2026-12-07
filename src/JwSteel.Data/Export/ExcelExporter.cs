using System.Globalization;
using ClosedXML.Excel;
using JwSteel.Core.Storage;

namespace JwSteel.Data.Export;

/// <summary>Excel 出力（見積書・ブレース寸法表・梁リスト）。見積書とブレース寸法表はテンプレートに書き込む。</summary>
public static class ExcelExporter
{
    public static string TemplateDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "Templates");

    private static string Template(string name)
    {
        string path = Path.Combine(TemplateDirectory, name);
        if (!File.Exists(path)) throw new FileNotFoundException("Excel のテンプレートが見つかりません: " + path);
        return path;
    }

    /// <summary>テンプレートの行（template）を、行番号 target の位置に 1 行挿入して複製する。</summary>
    private static IXLRow CopyRow(IXLWorksheet ws, int template, int target, params string[] merges)
    {
        if (target <= (ws.LastRowUsed()?.RowNumber() ?? 0)) ws.Row(target).InsertRowsAbove(1);
        var src = ws.Row(template);
        var dst = ws.Row(target);
        dst.Height = src.Height;
        int last = src.LastCellUsed(XLCellsUsedOptions.All)?.Address.ColumnNumber ?? 20;
        for (int c = 1; c <= last; c++)
        {
            dst.Cell(c).Style = src.Cell(c).Style;
            dst.Cell(c).Value = src.Cell(c).Value;
        }
        foreach (var m in merges)
        {
            var parts = m.Split(':');
            ws.Range($"{parts[0]}{target}:{parts[1]}{target}").Merge();
        }
        return dst;
    }

    private static string N(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ 見積書

    public static void SaveBudget(Budget budget, string path)
    {
        using var wb = new XLWorkbook(Template("template.xlsx"));
        var ws = wb.Worksheet(1);
        const int templateRow = 11;
        string[] merges = { "E:F", "G:H", "K:M", "N:Q" };
        int i = 1;
        foreach (var z in budget.Items.OrderBy(t => t.Kind).ThenBy(t => t.SortOrder))
        {
            var row = CopyRow(ws, templateRow, templateRow + i, merges);
            if (z.Kind == Core.MaterialKind.Pillar)
            {
                row.Cell(1).Value = z.MaterialTypeName;
                row.Cell(2).Value = z.Name;
            }
            else if (!string.IsNullOrEmpty(z.Name))
            {
                row.Cell(1).Value = z.Name;
                ws.Range(templateRow + i, 1, templateRow + i, 4).Merge();
            }
            if (!string.IsNullOrEmpty(z.ModelParameter)) row.Cell(5).Value = z.ModelParameter;
            row.Cell(7).Value = N(z.Number);
            if (!string.IsNullOrEmpty(z.UnitName)) row.Cell(9).Value = z.UnitName;
            row.Cell(10).Value = N(z.UnitPrice);
            row.Cell(11).Value = (double)z.Amount;
            i++;
        }

        var title = ws.Cell(1, 1);
        title.Value = title.GetString() + budget.ProjectName;
        ws.Cell(2, 15).Value = budget.CreatedAt.ToString("yyyy/MM/dd");

        double total = (double)budget.Items.Sum(t => t.Amount);
        void Total(int offset, string label, double value, string? number = null, string? unit = null)
        {
            int r = templateRow + i + offset;
            var row = CopyRow(ws, templateRow, r, merges);
            row.Cell(1).Value = label;
            ws.Range(r, 1, r, 4).Merge();
            if (number != null) row.Cell(7).Value = number;
            if (unit != null) row.Cell(9).Value = unit;
            row.Cell(11).Value = value;
        }
        Total(0, "小  計", total);
        Total(1, "合  計", total);
        double tax = total * 0.1;
        Total(2, "消費税", tax, "10", "%");
        Total(3, "総  合  計", total + tax);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SaveSafely(wb, path);
    }

    // ------------------------------------------------------------------ ブレース寸法表

    /// <summary>保存する。テンプレートの条件付き書式が解釈できない式を持つ場合は、それを外して保存し直す。</summary>
    private static void SaveSafely(XLWorkbook wb, string path)
    {
        try { wb.SaveAs(path); }
        catch (Exception ex) when (ex.GetType().FullName?.StartsWith("ClosedXML.Parser") == true)
        {
            foreach (var ws in wb.Worksheets) ws.ConditionalFormats.RemoveAll();
            wb.SaveAs(path);
        }
    }

    public static void SaveBraces(IReadOnlyList<BraceRecord> braces, string floorName, string companyName, string siteAddress, string path)
    {
        using var wb = new XLWorkbook(Template("lianjietemplate.xlsx"));
        var ws = wb.Worksheet(1);
        const int templateRow = 9;
        int i = 1;
        double allLength = 0;
        int allCount = 0;
        foreach (var g in braces.GroupBy(t => t.Length).OrderBy(g => g.Key))
        {
            var row = CopyRow(ws, templateRow, templateRow + i);
            int n = g.Count();
            double sum = g.Key * n;
            row.Cell(4).Value = g.Key;
            row.Cell(6).Value = n;
            row.Cell(7).Value = n;
            row.Cell(10).Value = sum;
            allLength += sum;
            allCount += n;
            i++;
        }
        ws.Cell(templateRow, 12).Value = allCount;
        ws.Cell(templateRow, 13).Value = allLength;
        ws.Cell(templateRow + 1, 1).Value = floorName;
        string weight = $"{Math.Round(allLength / 1000 * 1.15, 0)}KG";
        int totalRow = templateRow + i + 1;
        ws.Cell(totalRow, 6).Value = allCount;
        ws.Cell(totalRow, 7).Value = allCount;
        ws.Cell(totalRow, 13).Value = weight;
        ws.Cell(totalRow + 1, 5).Value = allLength;
        ws.Cell(1, 1).Value = companyName;
        ws.Cell(1, 6).Value = DateTime.Now.ToString("yyyy/MM/dd");
        if (!string.IsNullOrEmpty(siteAddress)) ws.Cell(5, 1).Value = siteAddress;
        if (i > 2) ws.Range(templateRow + 1, 1, templateRow + i - 1, 1).Merge();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SaveSafely(wb, path);
    }

    // ------------------------------------------------------------------ 梁リスト

    public static void SaveBeamList(string projectName, IReadOnlyList<BeamListRow> rows, IReadOnlyList<string> floors, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("梁リスト");
        ws.Cell(1, 1).Value = $"梁リスト　{projectName}";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = $"出力日 {DateTime.Now:yyyy/MM/dd}　梁種類 {rows.Count}・総本数 {rows.Sum(r => r.Count)} 本・総長 {rows.Sum(r => r.TotalMeters):0.###} m";

        var headers = new List<string> { "梁番号", "初期梁番号", "本数" };
        headers.AddRange(floors);
        headers.AddRange(new[] { "長さ(mm)", "芯長(mm)", "総長(m)", "端部", "穴数", "工区", "型番", "状態" });
        for (int c = 0; c < headers.Count; c++)
        {
            var cell = ws.Cell(4, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
        }
        int r = 5;
        foreach (var row in rows)
        {
            int c = 1;
            ws.Cell(r, c++).Value = row.Code;
            ws.Cell(r, c++).Value = row.InitialCode;
            ws.Cell(r, c++).Value = row.Count;
            foreach (var f in floors)
            {
                int n = row.FloorCounts.GetValueOrDefault(f);
                if (n > 0) ws.Cell(r, c).Value = n;
                c++;
            }
            ws.Cell(r, c).Value = row.Length; ws.Cell(r, c++).Style.NumberFormat.Format = "0.#";
            ws.Cell(r, c).Value = row.CoreLength; ws.Cell(r, c++).Style.NumberFormat.Format = "0.#";
            ws.Cell(r, c).Value = row.TotalMeters; ws.Cell(r, c++).Style.NumberFormat.Format = "0.00";
            ws.Cell(r, c++).Value = row.Ends;
            ws.Cell(r, c++).Value = row.Holes;
            ws.Cell(r, c++).Value = row.Zone;
            ws.Cell(r, c++).Value = row.Material;
            ws.Cell(r, c++).Value = row.Status;
            r++;
        }
        int tc = 1;
        ws.Cell(r, tc++).Value = "合計";
        tc++;
        ws.Cell(r, tc++).Value = rows.Sum(x => x.Count);
        foreach (var f in floors) ws.Cell(r, tc++).Value = rows.Sum(x => x.FloorCounts.GetValueOrDefault(f));
        tc += 2;
        ws.Cell(r, tc).Value = Math.Round(rows.Sum(x => x.TotalMeters), 3);
        ws.Cell(r, tc).Style.NumberFormat.Format = "0.00";
        ws.Row(r).Style.Font.Bold = true;

        var table = ws.Range(4, 1, r, headers.Count);
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        ws.Columns(1, headers.Count).AdjustToContents();
        ws.SheetView.Freeze(4, 1);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SaveSafely(wb, path);
    }
}
