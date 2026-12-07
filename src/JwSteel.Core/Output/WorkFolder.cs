using System.Text;
using JwSteel.Core.Model;

namespace JwSteel.Core.Output;

public enum OutputKind { Jww, Csv, Excel }

/// <summary>
/// 工事の作業フォルダの構成：出力フォルダ\工事名\階\jww|csv|excel（梁図は jww\梁図）。
/// </summary>
public static class WorkFolder
{
    public const string BeamFolderName = "梁図";

    /// <summary>ファイル名に使えない文字を全角に置き換える。</summary>
    public static string SafeName(string? name)
    {
        var s = (name ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            if (s.IndexOf(c) < 0) continue;
            s = s.Replace(c, c switch
            {
                '\\' => '＼', '/' => '／', ':' => '：', '*' => '＊', '?' => '？',
                '"' => '”', '<' => '＜', '>' => '＞', '|' => '｜', _ => '_',
            });
        }
        s = s.TrimEnd('.', ' ');
        return s.Length == 0 ? "_" : s;
    }

    public static string? DefaultFor(string? exportRoot, string? projectName) =>
        string.IsNullOrWhiteSpace(exportRoot) ? null : Path.Combine(exportRoot, SafeName(string.IsNullOrWhiteSpace(projectName) ? "工事" : projectName));

    public static string KindFolderName(OutputKind kind) => kind switch { OutputKind.Jww => "jww", OutputKind.Csv => "csv", _ => "excel" };

    public static string FloorDir(string projectFolder, string? floorName, OutputKind kind) =>
        Path.Combine(projectFolder, SafeName(floorName), KindFolderName(kind));

    public static string BeamDir(string projectFolder, string? floorName) =>
        Path.Combine(FloorDir(projectFolder, floorName, OutputKind.Jww), BeamFolderName);

    public static string TopFileName(string floorName) => floorName + " 上F孔伏図.jww";
    public static string BottomFileName(string floorName) => floorName + " 下F孔伏図.jww";
    public static string BraceFileName(string floorName) => floorName + "_ブレース施工図.jww";
    public static string CsvFileName(string floorName) => floorName + "-3015-2.csv";
    public static string BraceExcelName(string projectName, string floorName) => $"ブレース寸法{projectName}-{floorName}.xlsx";
    public static string BeamListExcelName(string projectName) => $"{projectName}_梁リスト.xlsx";

    public static bool HasFiles(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }

    /// <summary>フォルダ内で最後に書かれたファイル（無ければ null）</summary>
    public static string? LatestFile(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName;
        }
        catch { return null; }
    }
}

/// <summary>加工 CSV のファイル出力（Shift-JIS）。</summary>
public static class CsvExporter
{
    private static readonly Encoding ShiftJis = CreateShiftJis();

    private static Encoding CreateShiftJis()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }

    public static void Save(string csv, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, csv, ShiftJis);
    }

    public static void Save(FloorModel model, string path) => Save(model.ToProcessCsv(), path);

    /// <summary>CSV の概要（確認画面用）：製品数と面ごとの穴の行数。</summary>
    public static (int Products, int Right, int Top, int Left) Summarize(string csv)
    {
        int products = 0, right = 0, top = 0, left = 0;
        string face = "";
        foreach (var raw in csv.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == "START") { products++; face = ""; continue; }
            if (line is "右面穴" or "上面穴" or "左面穴") { face = line; continue; }
            if (line == "END" || line.Length == 0) { face = ""; continue; }
            switch (face)
            {
                case "右面穴": right++; break;
                case "上面穴": top++; break;
                case "左面穴": left++; break;
            }
        }
        return (products, right, top, left);
    }
}
