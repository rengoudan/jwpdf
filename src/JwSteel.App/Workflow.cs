using System.Windows;
using JwSteel.Core;
using JwSteel.Core.Analysis;
using JwSteel.Core.Model;
using JwSteel.Core.Output;
using JwSteel.Core.Settings;
using JwSteel.Core.Storage;
using JwSteel.Data;
using JwSteel.Data.Export;
using JwSteel.Jww;

namespace JwSteel.App;

/// <summary>取り込む図面 1 枚</summary>
public sealed class ImportItem : Observable
{
    private string _floorName = "", _state = "待機";
    public string Path { get; init; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public string FloorName { get => _floorName; set => Set(ref _floorName, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    /// <summary>この図面の解析の報告先（解析の過程の表示）。無ければ文字のログへ流す。</summary>
    public IAnalysisReporter? Reporter { get; set; }
}

public sealed record ImportChoices(bool Minimal, BraceKind BraceKind, KPillarSpan? KSpan);

/// <summary>解析の進み具合を画面のログへ流す。</summary>
public sealed class ProgressReporter : IAnalysisReporter
{
    private readonly IProgress<string> _progress;
    public ProgressReporter(IProgress<string> progress) => _progress = progress;
    public void Message(string text) => _progress.Report("  " + text);
    public void StepStarted(string name, int index, int total) { }
    public void StepFinished(string name, int index, int total, long elapsedMs, string? summary) =>
        _progress.Report($"  [{index}/{total}] {name} {elapsedMs}ms" + (string.IsNullOrEmpty(summary) ? "" : " … " + summary));
}

/// <summary>図面の取り込み（解析 → 保存）。</summary>
public static class ImportService
{
    /// <summary>工事に合わせた解析の設定（アプリの設定 ＋ 顧客の設定）。</summary>
    public static async Task<(AnalysisOptions Options, CustomerSettings? Settings)> OptionsForAsync(string? customerId)
    {
        var options = Services.Options();
        var settings = await Services.Store.GetSettingsAsync(customerId);
        settings?.ApplyTo(options);
        return (options, settings);
    }

    public static async Task<int> RunAsync(Project project, IReadOnlyList<ImportItem> items, ImportChoices choices, IProgress<string> log, CancellationToken ct)
    {
        var store = Services.Store;
        var (baseOptions, settings) = await OptionsForAsync(project.CustomerId);
        bool auto = settings?.AutoParse ?? true;
        int done = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            // 図面ごとの報告先：過程の表示があればそこへ、無ければ文字のログへ
            var view = item.Reporter;
            void Say(string text) { if (view != null) view.Message(text); else log.Report(text); }
            void Finish(bool ok, string text) { if (view != null) view.Event(AnalysisEvent.Finished(ok, text)); else log.Report(text); }

            var blocked = await store.CheckImportAsync(project.Id);
            if (blocked != null)
            {
                item.State = "中止";
                log.Report("× " + blocked);
                view?.Event(AnalysisEvent.Finished(false, "× " + blocked));
                break;
            }
            item.State = "解析中…";
            Say($"■ {item.FileName} → 階「{item.FloorName}」");
            var options = baseOptions.Clone();
            options.MinimalStrategy = choices.Minimal;
            options.BraceKind = choices.BraceKind;
            if (choices.KSpan is { } span) { options.KSpan = span; options.KSpanAuto = false; }
            else options.KSpanAuto = true;
            options.AutoParse = auto;

            try
            {
                var reporter = view ?? new ProgressReporter(log);
                var (model, setup, fingerprint) = await Task.Run(() => Analyze(item.Path, options, settings, project.CustomerId, auto, reporter, ct), ct);
                if (model == null || !model.HasBeams)
                {
                    item.State = "梁なし";
                    Finish(false, "× 梁が見つかりませんでした。顧客の設計設定（線色）を確認してください。");
                    continue;
                }
                model.SourcePath = item.Path;
                model.FloorName = item.FloorName;
                var record = FloorMapper.ToRecord(model, item.FloorName, project.Id);
                await store.AddFloorAsync(record);
                if (auto && setup != null && fingerprint != null)
                {
                    Services.Profiles.Remember(fingerprint, project.CustomerId, setup, item.FileName);
                    Services.Profiles.Save();
                    if (settings == null && project.CustomerId != null)
                    {
                        // 顧客の設定がまだ無ければ、今回うまくいった色を初期値として覚えておく
                        var s = new CustomerSettings { CustomerId = project.CustomerId, AutoParse = true, BraceKind = choices.BraceKind };
                        s.Apply(setup);
                        await store.SaveSettingsAsync(s);
                        settings = s;
                    }
                }
                item.State = "完了";
                done++;
                Finish(true, $"○ 梁 {model.Beams.Count}（水平 {model.Beams.Count(b => b.Direction == BeamDirection.Horizontal)}・垂直 {model.Beams.Count(b => b.Direction == BeamDirection.Vertical)}）" +
                           $" 単柱 {model.SinglePillarCount} K柱 {model.KPillarCount} B {model.BCount} BG {model.BGCount} 連結 {model.Braces.Count}");
                await store.LogAsync("取り込み", $"{project.ProjectName} / {item.FloorName} ← {item.FileName}", record.Id);
            }
            catch (OperationCanceledException) { item.State = "中止"; view?.Event(AnalysisEvent.Finished(false, "中止しました")); throw; }
            catch (FloorLimitException ex)
            {
                item.State = "中止";
                log.Report("× " + ex.Message);
                view?.Event(AnalysisEvent.Finished(false, "× " + ex.Message));
                break;
            }
            catch (Exception ex)
            {
                item.State = "失敗";
                // どのステップで失敗したか（AnalysisStepException）が分かるよう、外側のメッセージも出す
                string reason = ex is AnalysisStepException ? ex.Message : ex.GetBaseException().Message;
                Finish(false, "× 失敗: " + reason);
                AppLog.Error("取り込みに失敗: " + item.Path, ex);
            }
        }
        return done;
    }

    private static (FloorModel? Model, ParseSetup? Setup, double[]? Fingerprint) Analyze(string path, AnalysisOptions options, CustomerSettings? settings,
        string? customerId, bool auto, IAnalysisReporter reporter, CancellationToken ct)
    {
        var doc = JwwDocument.Load(path);
        // 過程の表示：図面の縮図
        if (reporter.WantsShapes) reporter.Event(AnalysisEvent.DrawingRead(PreviewGeometry.From(doc)));
        if (!auto)
        {
            reporter.Message("設計設定の線色どおりに解析します（自動解析は使いません）");
            AutoParser.ReportSetup(reporter, ParseSetup.From(options));
            return (RunSteps(doc, options, reporter, ct), null, null);
        }

        // 自動解析：似た図面の記憶 → 顧客設定 → 図面からの推定、の順に出発点を決めて色を確かめる
        double[]? fingerprint = null;
        ParseSetup? saved = settings?.ToSetup();
        string label = "顧客設定";
        try
        {
            fingerprint = ColorInference.Infer(doc).Fingerprint();
            if (Services.Profiles.FindBest(fingerprint, customerId) is { } best)
            {
                saved = best.Profile.Setup;
                label = $"記憶した図面（類似度 {best.Similarity:0.000}）";
                reporter.Message($"描き方の記憶「{best.Profile.Source}」（類似度 {best.Similarity:0.000}）の設定から始めます");
            }
        }
        catch (Exception ex) { AppLog.Warn("図面の特徴の計算に失敗: " + ex.Message); }

        var parser = AutoParser.Run(doc, options, saved, reporter, ct, label);
        if (parser.Model != null && parser.ChosenValid)
        {
            AppLog.Info("採用した設定: " + parser.Chosen);   // 画面には役割ごとの「採用」で伝えてある
            ReportSteps(reporter, parser.Final);
            return (parser.Model, parser.Chosen, fingerprint);
        }
        // 自動解析で決まらなかった：設計設定の線色どおりに解析する（色の割当もその値に戻す）
        reporter.Message("自動解析では決まらなかったため、設計設定の線色どおりに解析します");
        AutoParser.ReportSetup(reporter, ParseSetup.From(options));
        return (RunSteps(doc, options, reporter, ct), null, null);
    }

    /// <summary>設定どおりに解析する（手順をそのまま報告する）。</summary>
    private static FloorModel RunSteps(JwwDocument doc, AnalysisOptions options, IAnalysisReporter reporter, CancellationToken ct)
    {
        reporter.Event(AnalysisEvent.ParseBegin(FloorAnalyzer.StepNames));
        return new FloorAnalyzer(doc, options, reporter) { Cancellation = ct }.Run();
    }

    /// <summary>
    /// 自動解析で採用した設定の解析の手順を報告する。採用した解析は試行の中で済んでいるので、
    /// そのときの記録（ステップごとの時間・結果・識別した図形）を順に流す。
    /// </summary>
    private static void ReportSteps(IAnalysisReporter reporter, TrialResult? final)
    {
        if (final == null || final.Steps.Count == 0) return;
        reporter.Event(AnalysisEvent.ParseBegin(FloorAnalyzer.StepNames));
        int total = FloorAnalyzer.StepNames.Count;
        for (int i = 0; i < final.Steps.Count; i++)
        {
            var step = final.Steps[i];
            reporter.StepStarted(step.Name, i + 1, total);
            if (step.Shapes != null) reporter.StepShapes(step.Name, step.Shapes);
            reporter.StepFinished(step.Name, i + 1, total, step.ElapsedMs, step.Summary);
        }
    }
}

/// <summary>作業フォルダへの出力（JWW・CSV・Excel）。</summary>
public static class ExportService
{
    /// <summary>工事の作業フォルダ。未設定なら出力フォルダを聞いて決める。キャンセルなら null。</summary>
    public static string? ProjectFolder(Project project)
    {
        if (!string.IsNullOrWhiteSpace(project.WorkFolder)) return project.WorkFolder;
        var ui = Services.Config.Ui;
        if (string.IsNullOrWhiteSpace(ui.ExportRoot))
        {
            var root = Ui.PickFolder("出力フォルダを選択（この下に 工事名\\階\\jww|csv|excel を作ります）");
            if (root == null) return null;
            ui.ExportRoot = root;
            AppConfigStore.Save();
        }
        return WorkFolder.DefaultFor(ui.ExportRoot, project.ProjectName);
    }

    public static async Task<FloorModel?> LoadModelAsync(Project project, string floorId)
    {
        var record = await Services.Store.LoadFloorAsync(floorId);
        if (record == null) return null;
        var (options, _) = await ImportService.OptionsForAsync(project.CustomerId);
        return await Task.Run(() => FloorMapper.ToModel(record, options));
    }

    public static async Task<string?> BeamSheetsAsync(Project project, FloorModel model)
    {
        var root = ProjectFolder(project);
        if (root == null) return null;
        string dir = WorkFolder.BeamDir(root, model.FloorName);
        int n = await Task.Run(() => JwwExporter.SaveBeamSheets(model, dir));
        Ui.Status($"梁の加工図 {n} 枚を出力しました: {dir}");
        await Services.Store.LogAsync("出力", $"{project.ProjectName} / {model.FloorName} 梁 JWW {n} 枚");
        return dir;
    }

    public static async Task<string?> FloorSheetAsync(Project project, FloorModel model, FloorSheet sheet)
    {
        var root = ProjectFolder(project);
        if (root == null) return null;
        string name = sheet switch
        {
            FloorSheet.TopHoles => WorkFolder.TopFileName(model.FloorName),
            FloorSheet.BottomHoles => WorkFolder.BottomFileName(model.FloorName),
            FloorSheet.Braces => WorkFolder.BraceFileName(model.FloorName),
            _ => model.FloorName + " 伏図.jww",
        };
        string path = Path.Combine(WorkFolder.FloorDir(root, model.FloorName, OutputKind.Jww), WorkFolder.SafeName(name));
        await Task.Run(() => JwwExporter.SaveFloorSheet(model, sheet, path));
        Ui.Status("出力しました: " + path);
        await Services.Store.LogAsync("出力", $"{project.ProjectName} / {model.FloorName} {Path.GetFileName(path)}");
        return path;
    }

    /// <summary>加工 CSV。内容の概要を確認してから書き出す。</summary>
    public static async Task<string?> CsvAsync(Project project, FloorModel model, string floorId, bool confirm = true)
    {
        var root = ProjectFolder(project);
        if (root == null) return null;
        string csv = model.ToProcessCsv();
        var (products, right, top, left) = CsvExporter.Summarize(csv);
        int skipped = model.Beams.Count(b => !b.ExportCsv);
        if (products == 0) { Ui.Warn("出力する梁がありません。"); return null; }
        string path = Path.Combine(WorkFolder.FloorDir(root, model.FloorName, OutputKind.Csv), WorkFolder.SafeName(WorkFolder.CsvFileName(model.FloorName)));
        if (confirm && !Ui.Confirm(
                $"加工 CSV を出力します。\n\n階: {model.FloorName}\n製品数: {products}" + (skipped > 0 ? $"（出力しない梁 {skipped} 本）" : "") +
                $"\n上フランジ（右面）: {right} 行\nウェブ（上面）: {top} 行\n下フランジ（左面）: {left} 行\n\n出力先: {path}", "梁製造 CSV"))
            return null;
        await Task.Run(() => CsvExporter.Save(csv, path));
        await Services.Store.IncrementExportCountAsync(floorId);
        await Services.Store.LogAsync("出力", $"{project.ProjectName} / {model.FloorName} CSV {products} 製品", floorId);
        Ui.Status("出力しました: " + path);
        return path;
    }

    public static async Task<string?> BraceExcelAsync(Project project, string floorId)
    {
        var root = ProjectFolder(project);
        if (root == null) return null;
        var floor = await Services.Store.LoadFloorAsync(floorId);
        if (floor == null) return null;
        if (floor.Braces.Count == 0) { Ui.Warn("この階には連結（ブレース）がありません。"); return null; }
        var customer = project.CustomerId == null ? null : await Services.Store.GetCustomerAsync(project.CustomerId);
        string path = Path.Combine(WorkFolder.FloorDir(root, floor.FloorName, OutputKind.Excel),
            WorkFolder.SafeName(WorkFolder.BraceExcelName(project.ProjectName, floor.FloorName)));
        await Task.Run(() => ExcelExporter.SaveBraces(floor.Braces, floor.FloorName, customer?.CompanyName ?? "", project.SiteAddress, path));
        Ui.Status("出力しました: " + path);
        return path;
    }

    /// <summary>工事の全階について、梁図・孔伏図・ブレース図・CSV をまとめて出力する。</summary>
    public static async Task<string?> AllAsync(Project project, IProgress<string>? progress = null)
    {
        var root = ProjectFolder(project);
        if (root == null) return null;
        var floors = await Services.Store.GetFloorsAsync(project.Id);
        if (floors.Count == 0) { Ui.Warn("解析済みの階がありません。"); return null; }
        foreach (var f in floors)
        {
            progress?.Report(f.FloorName);
            Ui.Status($"一括出力中… {f.FloorName}");
            var model = await LoadModelAsync(project, f.Id);
            if (model == null) continue;
            await Task.Run(() =>
            {
                JwwExporter.SaveBeamSheets(model, WorkFolder.BeamDir(root, model.FloorName));
                string jww = WorkFolder.FloorDir(root, model.FloorName, OutputKind.Jww);
                JwwExporter.SaveFloorSheet(model, FloorSheet.TopHoles, Path.Combine(jww, WorkFolder.SafeName(WorkFolder.TopFileName(model.FloorName))));
                JwwExporter.SaveFloorSheet(model, FloorSheet.BottomHoles, Path.Combine(jww, WorkFolder.SafeName(WorkFolder.BottomFileName(model.FloorName))));
                if (model.Braces.Count > 0)
                    JwwExporter.SaveFloorSheet(model, FloorSheet.Braces, Path.Combine(jww, WorkFolder.SafeName(WorkFolder.BraceFileName(model.FloorName))));
                CsvExporter.Save(model, Path.Combine(WorkFolder.FloorDir(root, model.FloorName, OutputKind.Csv), WorkFolder.SafeName(WorkFolder.CsvFileName(model.FloorName))));
            });
            await Services.Store.IncrementExportCountAsync(f.Id);
            if (f.Braces.Count == 0)
            {
                var full = await Services.Store.LoadFloorAsync(f.Id);
                if (full is { Braces.Count: > 0 })
                {
                    var customer = project.CustomerId == null ? null : await Services.Store.GetCustomerAsync(project.CustomerId);
                    string xlsx = Path.Combine(WorkFolder.FloorDir(root, f.FloorName, OutputKind.Excel), WorkFolder.SafeName(WorkFolder.BraceExcelName(project.ProjectName, f.FloorName)));
                    await Task.Run(() => ExcelExporter.SaveBraces(full.Braces, f.FloorName, customer?.CompanyName ?? "", project.SiteAddress, xlsx));
                }
            }
        }
        await Services.Store.LogAsync("出力", $"{project.ProjectName} 一括出力（{floors.Count} 階）", project.Id);
        Ui.Status("一括出力が終わりました: " + root);
        return root;
    }
}
