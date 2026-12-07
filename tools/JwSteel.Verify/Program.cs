using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JwSteel.Core;
using JwSteel.Core.Analysis;
using JwSteel.Core.Model;
using JwSteel.Core.Settings;
using JwSteel.Core.Storage;
using JwSteel.Jww;

// 旧実装との突き合わせ用ツール。
//   read <jww...>                          jww の読み書きを確認する
//   analyze <jww> <settings.json> <prefix> 解析して <prefix>.txt（内容の一覧）と <prefix>.csv（加工 CSV）を出す
//   diff <旧.txt> <新.txt>                 2 つの一覧を集合として比べる
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0) { Console.WriteLine("read | analyze | diff"); return 1; }
switch (args[0])
{
    case "read":
        foreach (var path in args.Skip(1))
        {
            var doc = JwwDocument.Load(path);
            var kinds = doc.Entities.GroupBy(e => e.GetType().Name).Select(g => $"{g.Key}={g.Count()}");
            Console.WriteLine($"{Path.GetFileName(path)}: v{doc.Header.Version} scale 1/{doc.Scale} {string.Join(" ", kinds)} blocks={doc.BlockDefs.Count} images={doc.Images.Count}");
            var bytes = doc.ToBytes();
            var again = JwwDocument.Load(bytes);
            Console.WriteLine($"  round-trip: entities {again.Entities.Count} blocks {again.BlockDefs.Count} size {new FileInfo(path).Length} -> {bytes.Length}");
        }
        return 0;
    case "analyze": return Analyze(args[1], args[2], args[3]);
    case "auto": return Auto(args[1]);
    case "store": return Store(args[1], args[2], args[3]);
    case "draw": return Draw(args[1], args[2], args[3]);
    case "diff": return Diff(args[1], args[2]);
    case "csvdiff": return CsvDiff(args[1], args[2]);
}
return 1;

static AnalysisOptions LoadOptions(string path)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    var s = doc.RootElement;
    int I(string n, int d) => s.TryGetProperty(n, out var v) ? v.GetInt32() : d;
    double D(string n, double d) => s.TryGetProperty(n, out var v) ? v.GetDouble() : d;
    bool B(string n, bool d) => s.TryGetProperty(n, out var v) ? v.GetBoolean() : d;
    var o = new AnalysisOptions
    {
        BeamColor = I("BeamColor", 3), TextColor = I("TextColor", -1), CuttingColor = I("SplitColor", 2), PillarColor = I("PillarColor", 8),
        DownPillarColor = I("DownPillarColor", 4), BraceColor = I("LianjieColor", 6), NearCutMax = D("NearSpliteMax", 5), GGap200 = D("Gap200", 5),
        BraceParsing = (BraceParsing)I("LianjieParsingMethod", 1), PillarDrawing = (DrawingMethod)I("PillarDrawingMethod", 0),
        CuttingDrawing = (DrawingMethod)I("SplitDrawingMethod", 0), BraceKind = (BraceKind)I("LianjieCompentType", 0),
        KSpan = (KPillarSpan)I("Ktype", 910), MinimalStrategy = B("MinimalStrategy", false), AddedHoleColor = I("AddedHoleColor", -1),
        ExcludeDegenerateRectangles = B("ExcludeDegenerateRectangles", true), GExtraPillarMinGap = D("GExtraPillarMinGap", 45),
        AutoParse = B("AutoParse", false), KSpanAuto = B("KtypeAuto", false),
    };
    o.Csv.HorizontalCount = I("Hxnum", 1); o.Csv.HorizontalPitch = D("Hxjianju", 56);
    o.Csv.VerticalCount = I("Zxnum", 1); o.Csv.VerticalPitch = D("Zxjianju", 0);
    o.Csv.HoleDiameter = D("Kongjing", 17.5); o.Csv.YAdjust = D("Ytiaozheng", 0.5); o.Csv.AllowDecimal = B("AllowDecimal", false);
    if (s.TryGetProperty("HoleRules", out var hr) && hr.ValueKind == JsonValueKind.Array)
        foreach (var e in hr.EnumerateArray())
        {
            var origin = e.GetProperty("CreateFrom").GetString() switch
            {
                "Pillar" => HoleOrigin.Pillar, "JieChuG" => HoleOrigin.LoserG, "FengeJ" => HoleOrigin.CutJ, "JieChu" => HoleOrigin.Winner,
                "AddedHole" => HoleOrigin.AddedMark, "DownPillar" => HoleOrigin.DownPillar, var x => throw new Exception("HoleRules: " + x)
            };
            o.HoleRules.Set(e.GetProperty("Minimal").GetBoolean(), origin,
                new FaceFlags(e.GetProperty("Top").GetBoolean(), e.GetProperty("Center").GetBoolean(), e.GetProperty("Bottom").GetBoolean()));
        }
    return o;
}

static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
static string P(double x, double y) => R(x) + "," + R(y);
static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..10];
static string Origin(HoleOrigin o) => o switch
{
    HoleOrigin.LoserG => "JieChuG", HoleOrigin.CutJ => "FengeJ", HoleOrigin.Winner => "JieChu", HoleOrigin.AddedMark => "AddedHole", HoleOrigin.Brace => "Lianjie", _ => o.ToString()
};
static string Vpl(VplPosition v) => v switch
{
    VplPosition.UpLeft => "上左", VplPosition.UpRight => "上右", VplPosition.DownLeft => "下左", VplPosition.DownRight => "下右",
    VplPosition.LeftUp => "左上", VplPosition.RightUp => "右上", VplPosition.LeftDown => "左下", _ => "右下"
};

static int Analyze(string jww, string settings, string prefix)
{
    var options = LoadOptions(settings);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var model = FloorAnalyzer.Analyze(jww, options, new ConsoleReporter());
    var rec = FloorMapper.ToRecord(model, "F");
    Console.WriteLine($"beams {rec.Beams.Count} holes {rec.Beams.Sum(b => b.Holes.Count)} pillars {rec.Pillars.Count} parts {rec.LinkParts.Count} lianjie {rec.Braces.Count} down {rec.DownPillars.Count} cut {rec.Cuts.Count} added {rec.AddedHoles.Count}  ({sw.ElapsedMilliseconds}ms)");

    string B(bool b) => b ? "True" : "False";
    var beamKey = new Dictionary<string, string>();
    foreach (var b in rec.Beams)
        beamKey[b.Id] = $"JwBeamData|BaiFangGTBDistance={b.GFlange}|BeamCode={b.Code}|BeamSignature={b.Signature}|CenterPoint={P(b.CenterX, b.CenterY)}|DirectionType={(b.Direction == BeamDirection.Inclined ? "QingXie" : b.Direction.ToString())}"
            + $"|EndCenter={R(b.EndCenter)}|EndGOffset={R(b.EndGOffset)}|EndTelosType={b.EndKind}|FloorName=F|GongQu={b.Zone}|HasBFG={B(b.HasLoserG)}|HasCsv={B(b.ExportCsv)}"
            + $"|HasDroppedGExtraHole={B(b.HasDroppedGExtra)}|HasEndSide={B(b.HasEndSide)}|HasQieGe={B(b.HasCut)}|HasStartSide={B(b.HasStartSide)}|Height={R(b.Height)}"
            + $"|InitialBeamCode={b.InitialCode}|IsParentBeam={B(b.IsParent)}|IsQiegeBeam={B(b.IsCutChild)}|Jiaodu={R(b.Angle)}|Length={R(b.Length)}|Location={P(b.X, b.Y)}"
            + $"|QieGeCount={b.CutCount}|Scale={R(rec.Scale)}|SectionWidth={R(b.SectionWidth)}|StartCenter={R(b.StartCenter)}|StartGOffset={R(b.StartGOffset)}|StartTelosType={b.StartKind}"
            + $"|Width={R(b.Width)}|WidthType={b.WidthClass}|XXLength={R(b.CoreLength)}";
    string Ref(string? id) => id != null && beamKey.TryGetValue(id, out var k) ? "beam#" + Hash(k) : (string.IsNullOrEmpty(id) ? "" : "beam#?");

    var lines = new List<string>();
    void Add(string kind, IEnumerable<string> keys) { foreach (var k in keys.OrderBy(x => x, StringComparer.Ordinal)) lines.Add(kind + "\t" + k); }
    Add("beam", beamKey.Values);
    Add("hole", rec.Beams.SelectMany(b => b.Holes.Select(h =>
        $"JwHoleData|ChangeFrom={Origin(h.ChangedBy)}|DirectionType=Horizontal|FirstCreateFrom={Origin(h.Origin)}|HasBhLinkHole={B(h.HasNextBraceHole)}|HasBottom={B(h.Bottom)}|HasCenter={B(h.Center)}"
        + $"|HasPreLinkHole={B(h.HasPrevBraceHole)}|HasTop={B(h.Top)}|Height=0|HoleType={h.Kind}|IsEnd={B(h.IsEnd)}|IsMachining={B(h.IsMachining)}|IsStart={B(h.IsStart)}"
        + $"|JwBeamDataId={Ref(b.Id)}|KongNum={h.Count}|Location={P(h.X, h.Y)}|Scale=0|Width=0")));
    Add("vert", rec.Beams.SelectMany(b => b.Losers.Select(l =>
        $"JwBeamVerticalData|Center={R(l.Center)}|HasLast={B(l.HasNext)}|HasPre={B(l.HasPrevious)}|JwBeamDataId={Ref(b.Id)}|Position={l.Position}")));
    Add("pillar", rec.Pillars.Select(p =>
        $"JwPillarData|BaseType={(p.Kind == PillarKind.K ? "KPillar" : "SinglePillar")}|BlocksCount=0|CenterHeight=|CenterLocation={P(p.X, p.Y)}|CenterWidth={R(p.Span)}|DirectionType={p.Direction}"
        + $"|FirstHeight=|FirstLocation={P(p.FirstX, p.FirstY)}|FirstWidth=|Height={R(p.Height)}|LastHeight=|LastLocation={P(p.LastX, p.LastY)}|LastWidth=|Location={P(p.X, p.Y)}"
        + $"|PillarCode={p.Code}|Scale=0|TaggTitle={p.Tag}|Width={R(p.Width)}"));
    // 旧実装は部品の梁 Id を切断前の梁のまま持つので、出力梁にない Id は beam#? になる
    var rawIds = model.LinkParts.ToDictionary(l => l, l => l.ParentBeam);
    Add("part", model.LinkParts.Select(l =>
        $"JwLinkPartData|BeamId={(l.ParentBeam == null ? "" : "beam#?")}|BujianName={l.Name}|CreateFrom=OnlyG|Directed={l.Direction}|DirectionType=Horizontal"
        + $"|GouJianType={l.Kind}|Height=0|IsLianjie={B(l.IsJoint)}|IsNoBeam={B(l.IsNoBeam)}|Location={P(l.Center.X, l.Center.Y)}|Scale={R(rec.Scale)}|Width=0"));
    Add("lianjie", rec.Braces.Select(b =>
        $"JwLianjieData|CreateFrom=Analysis|End={P(b.EndX, b.EndY)}|EndOriginal={P(b.EndOriginalX, b.EndOriginalY)}|HasEndChange={B(b.HasEndChange)}|HasStartChange={B(b.HasStartChange)}"
        + $"|Length={R(b.Length)}|ProjectSubName=F|Start={P(b.StartX, b.StartY)}|StartOriginal={P(b.StartOriginalX, b.StartOriginalY)}|VPLEndPosition={Vpl(b.VplEnd)}|VPLStartPosition={Vpl(b.VplStart)}"));
    Add("down", rec.DownPillars.Select(d =>
        $"JwDownPillarData|DirectionType=Horizontal|HasBeam={B(d.HasBeam)}|HasPillar={B(d.HasPillar)}|Height=0|LineAE={P(d.AX2, d.AY2)}|LineAS={P(d.AX1, d.AY1)}|LineBE={P(d.BX2, d.BY2)}|LineBS={P(d.BX1, d.BY1)}"
        + $"|Location={P(d.X, d.Y)}|Scale=0|Width=0"));
    Add("cut", rec.Cuts.Select(c => $"JwCutting|FirstPoint={P(c.X1, c.Y1)}|SecondPoint={P(c.X2, c.Y2)}|ThirdPoint={P(c.X3, c.Y3)}"));
    Add("sub", new[]
    {
        $"JwProjectSubData|BCount={rec.BCount}|BGCount={rec.BGCount}|BeamCount={rec.BeamCount}|Biaochi={R(rec.Scale)}|DirectionType=Horizontal|Height={R(rec.Height)}|HorizontalBeamsCount={rec.HorizontalBeamCount}"
        + $"|KPillarCount={rec.KPillarCount}|KPillarType={rec.KSpan}|LianjieCompentType={rec.BraceKind}|Location={P(rec.X, rec.Y)}|MarkBeam={(int)rec.KSpan}|MinimalStrategy={B(rec.MinimalStrategy)}"
        + $"|PillarCount=0|Scale={R(rec.Scale)}|SinglePillarCount={rec.SinglePillarCount}|VerticalBeamsCount={rec.VerticalBeamCount}|Width={R(rec.Width)}"
    });
    File.WriteAllLines(prefix + ".txt", lines, new UTF8Encoding(false));

    var restored = FloorMapper.ToModel(rec, options);
    File.WriteAllText(prefix + ".csv", restored.ToProcessCsv(), new UTF8Encoding(false));
    // 解析直後のモデルと、保存形式から復元したモデルで CSV が同じになること
    foreach (var b in model.Beams) b.RebuildMachining();
    model.FloorName = "F";
    var direct = model.ToProcessCsv();
    Console.WriteLine(direct == restored.ToProcessCsv() ? "csv: 解析直後 = 復元後" : "csv: 解析直後 ≠ 復元後 !!");
    return 0;
}

// 並び順に左右される項目（梁番号の枝番・柱の通し番号・K 柱の 2 点の順・図面範囲）をそろえる
static List<string> Normalize(string[] lines)
{
    static string Drop(string line, params string[] names) =>
        string.Join("|", line.Split('|').Where(f => !names.Any(n => f.StartsWith(n + "="))));
    var map = new Dictionary<string, string>();
    foreach (var l in lines.Where(l => l.StartsWith("beam	")))
    {
        var key = l[5..];
        map["beam#" + Hash(key)] = "beam#" + Hash(Drop(key, "BeamCode"));
    }
    var result = new List<string>();
    foreach (var l in lines)
    {
        string s = l;
        if (s.StartsWith("beam	")) s = Drop(s, "BeamCode");
        else if (s.StartsWith("sub	")) s = Drop(s, "Location", "Width", "Height");
        else if (s.StartsWith("pillar	"))
        {
            var f = s.Split('|').ToList();
            int i1 = f.FindIndex(x => x.StartsWith("FirstLocation=")), i2 = f.FindIndex(x => x.StartsWith("LastLocation="));
            string v1 = f[i1][14..], v2 = f[i2][13..];
            if (string.CompareOrdinal(v1, v2) > 0) { f[i1] = "FirstLocation=" + v2; f[i2] = "LastLocation=" + v1; }
            s = Drop(string.Join("|", f), "PillarCode");
        }
        foreach (var kv in map) if (s.Contains(kv.Key)) s = s.Replace(kv.Key, kv.Value);
        result.Add(s);
    }
    return result;
}

// 加工 CSV の比較：製品ごとのブロックを、番号・工区・枝番を除いて集合として比べる
static int CsvDiff(string oldPath, string newPath)
{
    static List<string> Blocks(string path)
    {
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        var list = new List<string>();
        foreach (var part in text.Split("START\n").Skip(1))
        {
            var rows = part.Split('\n').ToList();
            var h = rows[0].Split(',');
            h[0] = ""; h[1] = "";
            h[2] = System.Text.RegularExpressions.Regex.Replace(h[2], @"(?<=\d)[A-Z]+$", "");
            rows[0] = string.Join(",", h);
            list.Add(string.Join("\n", rows).TrimEnd());
        }
        return list;
    }
    var a = Blocks(oldPath); var b = Blocks(newPath);
    var bag = b.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
    var onlyOld = new List<string>();
    foreach (var s in a) { if (bag.TryGetValue(s, out int n) && n > 0) bag[s] = n - 1; else onlyOld.Add(s); }
    var onlyNew = bag.Where(k => k.Value > 0).SelectMany(k => Enumerable.Repeat(k.Key, k.Value)).ToList();
    Console.WriteLine($"csv 製品 旧 {a.Count} 新 {b.Count} 旧のみ {onlyOld.Count} 新のみ {onlyNew.Count}");
    foreach (var s in onlyOld.Take(3)) Console.WriteLine("--- 旧のみ\n" + s);
    foreach (var s in onlyNew.Take(3)) Console.WriteLine("+++ 新のみ\n" + s);
    return onlyOld.Count + onlyNew.Count == 0 ? 0 : 2;
}

// 一覧の比較
static int Diff(string oldPath, string newPath)
{
    var a = Normalize(File.ReadAllLines(oldPath));
    var b = Normalize(File.ReadAllLines(newPath));
    int total = 0;
    foreach (var kind in a.Concat(b).Select(l => l.Split('\t')[0]).Distinct())
    {
        var x = a.Where(l => l.StartsWith(kind + "\t")).ToList();
        var y = b.Where(l => l.StartsWith(kind + "\t")).ToList();
        var onlyOld = Minus(x, y); var onlyNew = Minus(y, x);
        Console.WriteLine($"{kind,-8} 旧 {x.Count,4}  新 {y.Count,4}  旧のみ {onlyOld.Count,3}  新のみ {onlyNew.Count,3}");
        total += onlyOld.Count + onlyNew.Count;
        foreach (var l in onlyOld.Take(6)) Console.WriteLine("   - " + Short(l, onlyNew));
        foreach (var l in onlyNew.Take(6)) Console.WriteLine("   + " + Short(l, onlyOld));
    }
    Console.WriteLine(total == 0 ? "一致" : $"差分 {total} 行");
    return total == 0 ? 0 : 2;

    static List<string> Minus(List<string> p, List<string> q)
    {
        var bag = q.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        var r = new List<string>();
        foreach (var s in p)
        {
            if (bag.TryGetValue(s, out int n) && n > 0) bag[s] = n - 1; else r.Add(s);
        }
        return r;
    }
    // 相手側でいちばん似ている行との違いだけを表示する
    static string Short(string line, List<string> others)
    {
        var f = line.Split('|');
        string[]? best = null; int bestSame = -1;
        foreach (var o in others)
        {
            var g = o.Split('|');
            if (g.Length != f.Length) continue;
            int same = 0;
            for (int i = 0; i < f.Length; i++) if (f[i] == g[i]) same++;
            if (same > bestSame) { bestSame = same; best = g; }
        }
        if (best == null) return line.Length > 260 ? line[..260] : line;
        var diff = new List<string>();
        for (int i = 0; i < f.Length; i++) if (f[i] != best[i]) diff.Add(f[i] + " (相手 " + best[i].Split('=').Last() + ")");
        var id = f.FirstOrDefault(s => s.StartsWith("Location=")) ?? "";
        return id + " :: " + string.Join("; ", diff);
    }
}


static int Draw(string jww, string settings, string outDir)
{
    var options = LoadOptions(settings);
    var model = FloorAnalyzer.Analyze(jww, options, null, default);
    model.FloorName = Path.GetFileNameWithoutExtension(jww);
    JwSteel.Core.Output.JwwExporter.TemplateDirectory = Path.Combine(AppContext.BaseDirectory, "Templates");
    Directory.CreateDirectory(outDir);
    int n = JwSteel.Core.Output.JwwExporter.SaveBeamSheets(model, Path.Combine(outDir, "梁図"));
    foreach (var (sheet, name) in new[] {
        (JwSteel.Core.Output.FloorSheet.TopHoles, "top.jww"), (JwSteel.Core.Output.FloorSheet.BottomHoles, "bottom.jww"),
        (JwSteel.Core.Output.FloorSheet.Braces, "brace.jww"), (JwSteel.Core.Output.FloorSheet.Overview, "overview.jww") })
        JwSteel.Core.Output.JwwExporter.SaveFloorSheet(model, sheet, Path.Combine(outDir, name));
    JwSteel.Core.Output.CsvExporter.Save(model, Path.Combine(outDir, "floor.csv"));
    int files = 0, entities = 0;
    foreach (var f in Directory.EnumerateFiles(outDir, "*.jww", SearchOption.AllDirectories))
    {
        var doc = JwwDocument.Load(f);
        files++; entities += doc.Entities.Count;
        var again = JwwDocument.Load(doc.ToBytes());
        if (again.Entities.Count != doc.Entities.Count) { Console.WriteLine("再読込で図形数が変わりました: " + f); return 1; }
    }
    Console.WriteLine($"梁図 {n} 枚、jww {files} ファイル（図形 {entities}）を出力し、再読込できました。");
    return 0;
}

static int Auto(string jww)
{
    var doc = JwwDocument.Load(jww);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var t = AutoParser.Run(doc, new AnalysisOptions(), null, new ConsoleReporter());
    Console.WriteLine($"chosen {t.Chosen} valid={t.ChosenValid} beams={t.Model?.Beams.Count} pillars={t.Model?.Pillars.Count} cuts={t.Model?.CutMarks.Count} braces={t.Model?.Braces.Count} down={t.Model?.DownPillars.Count} ({sw.ElapsedMilliseconds}ms)");
    return 0;
}

static int Store(string jww, string settings, string outDir)
{
    Directory.CreateDirectory(outDir);
    string dbPath = Path.Combine(outDir, "test.db");
    if (File.Exists(dbPath)) File.Delete(dbPath);
    var database = new JwSteel.Data.Database(new JwSteel.Data.DatabaseConfig { LocalPath = dbPath });
    database.Initialize();
    var store = new JwSteel.Data.JwStore(database);
    var options = LoadOptions(settings);

    var customer = new JwSteel.Data.Customer { CompanyName = "テスト工務店" };
    store.SaveCustomerAsync(customer).Wait();
    var project = new JwSteel.Data.Project { ProjectName = "テスト邸", FloorQuantity = 2, CustomerId = customer.Id, SiteAddress = "東京都" };
    store.SaveProjectAsync(project).Wait();

    var model = FloorAnalyzer.Analyze(jww, options, null, default);
    model.FloorName = "2F";
    string csvFresh = model.ToProcessCsv();
    var rec = FloorMapper.ToRecord(model, "2F", project.Id);
    store.AddFloorAsync(rec).Wait();

    var loaded = store.LoadFloorAsync(rec.Id).Result!;
    var restored = FloorMapper.ToModel(loaded, options);
    string csvRestored = restored.ToProcessCsv();
    Console.WriteLine(csvFresh == csvRestored ? "DB 保存→復元の CSV は一致" : "DB 保存→復元の CSV が不一致！");
    if (csvFresh != csvRestored) return 1;

    // 手動の穴・列の調整 → 保存 → 復元
    var beam = restored.Beams.First(b => b.IsAxisAligned && b.Columns.Count >= 3);
    int before = beam.Columns.Count;
    var (min, max) = beam.ManualRange();
    beam.AddManualHole(Math.Round((min + max) / 2 + 13, 0), true, true, false, true);
    var col = beam.Columns.OrderBy(c => c.FromStart).First(c => c.Origin != HoleOrigin.Manual);
    double moved = col.FromStart + 7;
    beam.MoveColumn(col, moved);
    var col2 = beam.Columns.OrderBy(c => c.FromStart).Last(c => c.Origin != HoleOrigin.Manual && !c.IsAdjusted);
    beam.DeleteColumn(col2);
    string beamCsv = beam.ToProcessCsv(1, "2F");
    Console.WriteLine($"梁 {beam.Code}: 列 {before} → {beam.Columns.Count}（手動 +2、移動 1、削除 1）");
    store.SaveBeamAsync(FloorMapper.ToRecord(beam)).Wait();
    var again = FloorMapper.ToModel(store.LoadFloorAsync(rec.Id).Result!, options);
    var beam2 = again.Beams.First(b => b.Id == beam.Id);
    bool same = beam2.ToProcessCsv(1, "2F") == beamCsv;
    Console.WriteLine(same ? "手動調整の保存→復元は一致" : "手動調整の保存→復元が不一致！");
    if (!same) { Console.WriteLine(beamCsv); Console.WriteLine(beam2.ToProcessCsv(1, "2F")); return 1; }
    beam2.RestoreColumn(beam2.Adjustments[0].Key);
    beam2.ClearAdjustments();
    foreach (var h in beam2.Holes.Where(h => h.Origin == HoleOrigin.Manual).ToList()) beam2.RemoveManualHole(h);
    var original = restored.Beams.Count; 
    bool back = beam2.Columns.Count == before;
    Console.WriteLine(back ? "調整の取り消しで元の列数に戻りました" : $"取り消し後の列数が違います {beam2.Columns.Count} != {before}");

    // 一覧・点検・番号付け直し・Excel
    var summary = store.GetProjectsAsync().Result.Single();
    Console.WriteLine($"工事 {summary.Project.ProjectName}: 階 {summary.ParsedFloors} 梁 {summary.Beams} 単柱 {summary.SinglePillars} K柱 {summary.KPillars} B {summary.BCount} BG {summary.BGCount} 要確認 {summary.NeedCheckFloors}");
    Console.WriteLine("番号付け直しで変わった梁: " + store.UnifyBeamCodesAsync(project.Id).Result);
    var beams = store.GetProjectBeamsAsync(project.Id, true).Result;
    var rows = JwSteel.Data.Export.BeamListRow.Build(beams);
    JwSteel.Data.Export.ExcelExporter.SaveBeamList(project.ProjectName, rows, new[] { "2F" }, Path.Combine(outDir, "梁リスト.xlsx"));
    var parts = store.GetProjectPartsAsync(project.Id).Result;
    if (parts.Braces.Count > 0)
        JwSteel.Data.Export.ExcelExporter.SaveBraces(parts.Braces, "2F", customer.CompanyName, project.SiteAddress, Path.Combine(outDir, "ブレース.xlsx"));
    var materials = store.GetMaterialsAsync().Result;
    var cands = JwSteel.Data.Export.BudgetBuilder.BeamCandidates(beams.Select(b => b.Beam), materials, out var err);
    if (cands == null) { Console.WriteLine(err); return 1; }
    var budget = JwSteel.Data.Export.BudgetBuilder.Build(project, beams.Select(b => b.Beam).ToList(), parts.Pillars.Select(p => { p.Tag = ""; return p; }).ToList(), parts.LinkParts,
        materials, cands.ToDictionary(kv => kv.Key, kv => kv.Value[0]), out err);
    if (budget == null) { Console.WriteLine(err); return 1; }
    store.AddBudgetAsync(budget).Wait();
    JwSteel.Data.Export.ExcelExporter.SaveBudget(store.GetBudgetsAsync().Result.Single(), Path.Combine(outDir, "見積書.xlsx"));
    Console.WriteLine($"予算 明細 {budget.Items.Count} 件、Excel 3 種を出力: {string.Join(", ", Directory.GetFiles(outDir, "*.xlsx").Select(Path.GetFileName))}");
    Console.WriteLine("取り込み制限: " + (store.CheckImportAsync(project.Id).Result ?? "(可)"));
    store.DeleteProjectAsync(project.Id).Wait();
    Console.WriteLine("削除後の工事数: " + store.GetProjectsAsync().Result.Count);
    return 0;
}

sealed class ConsoleReporter : IAnalysisReporter
{
    public void Message(string text) => Console.WriteLine("  " + text);
    public void StepStarted(string name, int index, int total) { }
    public void StepFinished(string name, int index, int total, long elapsedMs, string? summary) =>
        Console.WriteLine($"  [{index}/{total}] {name} {elapsedMs}ms {summary}");
}

