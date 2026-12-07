using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using JwSteel.Core.Model;
using JwSteel.Core.Settings;
using JwSteel.Jww;

namespace JwSteel.Core.Analysis;

/// <summary>図形の色と描き方の組（顧客設定・推定・試行の対象）</summary>
public sealed record ParseSetup(int Beam, int Pillar, DrawingMethod PillarMethod, int Cutting, DrawingMethod CuttingMethod,
                                int DownPillar, int Brace, BraceParsing BraceMethod = BraceParsing.OnBeam, int AddedHole = -1)
{
    public static ParseSetup From(AnalysisOptions o) => new(o.BeamColor, o.PillarColor, o.PillarDrawing, o.CuttingColor, o.CuttingDrawing,
        o.DownPillarColor, o.BraceColor, o.BraceParsing, o.AddedHoleColor);

    public void ApplyTo(AnalysisOptions o)
    {
        o.BeamColor = Beam;
        o.PillarColor = Pillar;
        o.PillarDrawing = PillarMethod;
        o.CuttingColor = Cutting;
        o.CuttingDrawing = CuttingMethod;
        o.DownPillarColor = DownPillar;
        o.BraceColor = Brace;
        o.BraceParsing = BraceMethod;
        o.AddedHoleColor = AddedHole;
    }

    public ParseSetup With(ColorRole role, int color, DrawingMethod? method) => role switch
    {
        ColorRole.Pillar => this with { Pillar = color, PillarMethod = method ?? PillarMethod },
        ColorRole.Cutting => this with { Cutting = color, CuttingMethod = method ?? CuttingMethod },
        ColorRole.DownPillar => this with { DownPillar = color },
        ColorRole.Brace => this with { Brace = color },
        ColorRole.Beam => this with { Beam = color },
        ColorRole.AddedHole => this with { AddedHole = color },
        _ => this,
    };

    public (int Color, DrawingMethod? Method) ValueOf(ColorRole role) => role switch
    {
        ColorRole.Pillar => (Pillar, PillarMethod),
        ColorRole.Cutting => (Cutting, CuttingMethod),
        ColorRole.DownPillar => (DownPillar, null),
        ColorRole.Brace => (Brace, null),
        ColorRole.AddedHole => (AddedHole, null),
        _ => (Beam, null),
    };

    public static string Label(int color, DrawingMethod? method) =>
        (color < 0 ? "未設定" : $"lc{color}") + (method is { } m ? "/" + (m == DrawingMethod.Line ? "線" : "ソリッド") : "");

    public static string BraceMethodName(BraceParsing m) => m == BraceParsing.CenterPoint ? "通り芯交点" : "梁端部";
}

public sealed record TrialMetrics(int Beams, int Pillars, int KPillars, int PillarsOnBeam, int Cuttings, int DownPillars, int Braces);

/// <summary>候補 1 つを実際に解析してみた結果</summary>
public sealed class TrialResult
{
    public ColorRole Role { get; init; }
    public int Color { get; init; }
    public DrawingMethod? Method { get; init; }
    public string Source { get; init; } = "";
    public string Evidence { get; init; } = "";
    public ParseSetup Setup { get; init; } = null!;
    public TrialMetrics? Metrics { get; init; }
    public string? Error { get; init; }
    public long ElapsedMs { get; init; }
    public FloorModel? Model { get; init; }
    public double Weight { get; set; } = 1;
    /// <summary>この試行の解析の手順（過程の表示用。失敗した試行は途中まで）</summary>
    public IReadOnlyList<StepRecord> Steps { get; init; } = Array.Empty<StepRecord>();
    /// <summary>この試行で識別できた図形（過程の表示を求められたときだけ）</summary>
    public RecognizedShapes? Shapes => Steps.LastOrDefault(s => s.Shapes != null)?.Shapes;

    public bool Valid => Error == null && Metrics is { Beams: > 0 };

    public (int Primary, int Secondary) Score => !Valid ? (-1, -1) : Role switch
    {
        ColorRole.Pillar => (Metrics!.PillarsOnBeam, Metrics.Pillars),
        ColorRole.Cutting => (Metrics!.Cuttings, 0),
        ColorRole.DownPillar => (Metrics!.DownPillars, 0),
        ColorRole.Brace => (Metrics!.Braces, 0),
        _ => (Metrics!.Beams, 0),
    };

    public double Value => !Valid ? -1 : Role switch
    {
        ColorRole.Pillar => Metrics!.PillarsOnBeam * (Metrics.PillarsOnBeam / (double)Math.Max(1, Metrics.Pillars)) * Weight,
        _ => Score.Primary * Weight,
    };

    public string Label => ParseSetup.Label(Color, Method) + (Role == ColorRole.Brace ? "/" + ParseSetup.BraceMethodName(Setup.BraceMethod) : "");

    public string Summary => Error != null ? $"失敗：{Error}"
        : Metrics is not { } m ? "-"
        : m.Beams == 0 ? "梁なし"
        : Role switch
        {
            ColorRole.Pillar => $"柱 {m.Pillars}（K柱 {m.KPillars}・梁上 {m.PillarsOnBeam}）",
            ColorRole.Cutting => $"切断 {m.Cuttings}",
            ColorRole.DownPillar => $"下階柱 {m.DownPillars}",
            ColorRole.Brace => $"連結 {m.Braces}",
            _ => $"梁 {m.Beams}",
        } + (Valid && Weight < 0.99 && Score.Primary > 0 ? $"（純度の重み {Weight:0.00}）" : "");

    internal TrialResult For(ColorRole role, int color, DrawingMethod? method, string source, string evidence) => new()
    {
        Role = role, Color = color, Method = method, Source = source, Evidence = evidence, Setup = Setup,
        Metrics = Metrics, Error = Error, ElapsedMs = ElapsedMs, Model = Model, Weight = Weight, Steps = Steps,
    };
}

/// <summary>
/// 自動解析：推定した色と保存済みの設定を出発点に、役割ごとに候補を実際に解析して比べ、いちばん結果の良い設定を選ぶ。
/// 順番は 梁 → 柱 → 切断 → 下階柱 → 連結。前の役割で選んだ値は次の役割の試行に引き継ぐ。
/// </summary>
public sealed class AutoParser
{
    public static readonly ColorRole[] TrialRoles = { ColorRole.Beam, ColorRole.Pillar, ColorRole.Cutting, ColorRole.DownPillar, ColorRole.Brace };

    public const long MaxMsPerTrial = 8000;
    public static readonly TimeSpan TrialTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FirstTrialTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(90);
    private const double KeepStartRatio = 0.95;
    private const double MinSupportForUnset = 2;
    private const double MinPurityForUnset = 0.3;

    private static double MinSupport(ColorRole role) => role == ColorRole.Beam ? 2 : 1;

    public ParseSetup Start { get; private set; } = null!;
    public ParseSetup Chosen { get; private set; } = null!;
    public bool ChosenValid { get; private set; }
    /// <summary>選んだ設定での解析結果（試行で得たものをそのまま使う）</summary>
    public FloorModel? Model { get; private set; }
    /// <summary>選んだ設定の試行（<see cref="Model"/> の元。解析の手順を持つ）</summary>
    public TrialResult? Final { get; private set; }
    public List<TrialResult> Results { get; } = new();
    public List<string> Notes { get; } = new();
    public string? SkippedReason { get; private set; }
    public string? FallbackReason { get; private set; }
    public ColorInference? Inference { get; private set; }

    /// <summary>
    /// 出発点の設定を決める。保存済みの設定が無ければ推定をそのまま使い、
    /// あるときは「その色の図形がこの図面に無い」役割だけ推定で置き換える。
    /// </summary>
    public static ParseSetup StartFrom(ParseSetup? saved, ColorInference? inference, ParseSetup baseline, List<string>? notes = null, string savedLabel = "顧客設定")
    {
        if (inference == null) return saved ?? baseline;
        var s = saved ?? baseline;
        if (inference[ColorRole.AddedHole] is { Color: >= 0 } added) s = s with { AddedHole = added.Color };
        foreach (var role in TrialRoles)
        {
            var top = inference[role];
            bool hasTop = top is { Color: >= 0 };
            if (saved == null)
            {
                s = s.With(role, hasTop ? top!.Color : -1, hasTop ? top!.Method : null);
                continue;
            }
            if (!hasTop) continue;
            var (sc, _) = s.ValueOf(role);
            string inferred = ParseSetup.Label(top!.Color, top.Method);
            if (role == ColorRole.DownPillar && sc >= 0 && sc == s.AddedHole)
            {
                s = s.With(role, top.Color, top.Method);
                notes?.Add($"{role.Name()}：{savedLabel} lc{sc} はこの図面では追加の穴の色のため、推定 {inferred}（{top.Evidence}）を使用");
                continue;
            }
            if (sc >= 0)
            {
                if (inference.SupportOf(role, sc) >= MinSupport(role)) continue;
                s = s.With(role, top.Color, top.Method);
                notes?.Add($"{role.Name()}：{savedLabel} lc{sc} はこの図面に該当する図形が無いため、推定 {inferred}（{top.Evidence}）を使用");
            }
            else if (inference.SupportOf(role, top.Color) >= MinSupportForUnset && inference.PurityOf(role, top.Color) >= MinPurityForUnset)
            {
                s = s.With(role, top.Color, top.Method);
                notes?.Add($"{role.Name()}：{savedLabel}は未設定だが、この図面に図形があるため推定 {inferred}（{top.Evidence}）を使用");
            }
        }
        return s;
    }

    /// <summary>
    /// 自動解析を実行する。options は色以外の設定（寸法・穴の規則など）の元。saved は顧客の保存済み設定（無ければ null）。
    /// </summary>
    public static AutoParser Run(JwwDocument doc, AnalysisOptions options, ParseSetup? saved, IAnalysisReporter? reporter = null,
                                 CancellationToken ct = default, string savedLabel = "顧客設定")
    {
        var log = reporter ?? NullReporter.Instance;
        var inference = ColorInference.Infer(doc);
        foreach (var r in inference.Roles)
        {
            string label = ParseSetup.Label(r.Color, r.Method);
            log.Event(new AnalysisEvent(AnalysisPhase.Infer, r.Color >= 0 ? AnalysisEventKind.Adopted : AnalysisEventKind.NotFound,
                r.Color >= 0
                    ? $"推定：{r.Role.Name()} = {label}（{r.Evidence}・確信度 {r.Confidence:0.00}）"
                    : $"推定：{r.Role.Name()} は見つかりません（{r.Evidence}）")
            {
                Role = r.Role, Color = r.Color, Label = r.Color >= 0 ? label : "",
                // 推定の梁：梁幅の矩形を見せる
                Shapes = r.Role == ColorRole.Beam && r.Color >= 0 && log.WantsShapes ? RecognizedShapes.FromInference(inference) : null,
            });
        }

        var baseline = ParseSetup.From(options);
        var notes = new List<string>();
        var start = StartFrom(saved, inference, baseline, notes, savedLabel);
        foreach (var n in notes) log.Message("開始設定：" + n);

        var t = RunFrom(doc, options, start, saved, inference, log, ct, savedLabel);
        t.Notes.InsertRange(0, notes);
        if (!t.ChosenValid && t.SkippedReason == null)
        {
            var inferred = StartFrom(null, inference, baseline);
            if (inferred != start && inferred.Beam >= 0)
            {
                log.Event(AnalysisEvent.Info(AnalysisPhase.Trial, "試行：開始設定では梁が見つからないため、図面の推定から試し直しています"));
                var retry = RunFrom(doc, options, inferred, null, inference, log, ct, savedLabel);
                if (retry.ChosenValid || retry.SkippedReason != null)
                {
                    retry.FallbackReason = $"{savedLabel}（梁 {ParseSetup.Label(start.Beam, null)}）ではこの図面の梁が見つからないため、図面の推定から解析しました";
                    retry.Start = start;
                    retry.Results.InsertRange(0, t.Results);
                    retry.Notes.InsertRange(0, notes);
                    t = retry;
                }
            }
        }
        t.Inference = inference;
        if (t.FallbackReason != null) log.Event(AnalysisEvent.Info(AnalysisPhase.Trial, t.FallbackReason));
        if (t.SkippedReason != null) log.Event(AnalysisEvent.Info(AnalysisPhase.Trial, t.SkippedReason));
        return t;
    }

    /// <summary>設定 s の線色を、全役割の採用値として伝える（自動解析を使わず設定どおりに解析するとき）。</summary>
    public static void ReportSetup(IAnalysisReporter log, ParseSetup s)
    {
        foreach (var role in TrialRoles) ReportRole(log, s, role, null);
    }

    /// <summary>役割 role の採用値を伝える。shapes は採用した設定で識別できた図形（分かっていれば）。</summary>
    private static void ReportRole(IAnalysisReporter log, ParseSetup s, ColorRole role, TrialResult? adopted)
    {
        var (c, m) = s.ValueOf(role);
        string label = ParseSetup.Label(c, m) + (role == ColorRole.Brace && c >= 0 ? "/" + ParseSetup.BraceMethodName(s.BraceMethod) : "");
        log.Event(new AnalysisEvent(AnalysisPhase.Trial, c >= 0 ? AnalysisEventKind.Adopted : AnalysisEventKind.NotFound,
            c >= 0 ? $"採用：{role.Name()} = {label}" : $"採用：{role.Name()} は未設定のまま")
        {
            Role = role, Color = c, Label = c >= 0 ? label : "", Shapes = adopted?.Shapes,
        });
    }

    private static AutoParser RunFrom(JwwDocument doc, AnalysisOptions options, ParseSetup start, ParseSetup? saved, ColorInference inference,
                                      IAnalysisReporter log, CancellationToken ct, string savedLabel)
    {
        var t = new AutoParser { Start = start };
        var current = start;
        bool first = true;
        var cache = new Dictionary<ParseSetup, TrialResult>();
        var clock = Stopwatch.StartNew();
        bool outOfTime = false;
        var reported = new HashSet<ColorRole>();
        // 試さずに決まった役割（試行を省いた・候補が無い）も、採用値として伝える
        void ReportRest()
        {
            foreach (var role in TrialRoles)
                if (reported.Add(role)) ReportRole(log, t.Chosen, role, t.Final);
        }

        foreach (var role in TrialRoles)
        {
            if (outOfTime) break;
            ct.ThrowIfCancellationRequested();
            var cands = CandidatesOf(role, start, saved, inference, savedLabel);
            if (cands.Count == 0) continue;
            var tried = new List<TrialResult>();
            foreach (var (color, method, source, evidence) in cands)
            {
                var setup = current.With(role, color, method);
                if (!first && !cache.ContainsKey(setup) && clock.Elapsed > TotalBudget)
                {
                    t.SkippedReason = $"試行の合計時間が {TotalBudget.TotalSeconds:0} 秒を超えたため、残りの候補の試行を省きました";
                    outOfTime = true;
                    break;
                }
                log.Event(new AnalysisEvent(AnalysisPhase.Trial, AnalysisEventKind.Trying,
                    $"試行：{role.Name()} {ParseSetup.Label(color, method)} を試しています（{source}）")
                {
                    Role = role, Color = color, Label = ParseSetup.Label(color, method),
                });
                var r = cache.TryGetValue(setup, out var hit)
                    ? hit.For(role, color, method, source, evidence)
                    : Trial(doc, options, role, setup, color, method, source, evidence, first ? FirstTrialTimeout : TrialTimeout, ct, log.WantsShapes);
                cache[setup] = r;
                // 連結は解析の中で別の方式に切り替わることがある。実際に使った設定でも引けるようにする
                cache[r.Setup] = r;
                r.Weight = color < 0 ? 1 : 0.2 + 0.8 * inference.PurityOf(role, color);
                tried.Add(r);
                t.Results.Add(r);
                log.Event(new AnalysisEvent(AnalysisPhase.Trial, AnalysisEventKind.Result, $"　→ {r.Label}：{r.Summary}（{r.ElapsedMs / 1000.0:0.0} 秒）")
                {
                    Role = role, Color = color, Label = r.Label, Shapes = r.Shapes,
                });

                if (first)
                {
                    first = false;
                    if (r.ElapsedMs > MaxMsPerTrial)
                    {
                        t.SkippedReason = $"図面が大きい（1 回の解析 {r.ElapsedMs / 1000.0:0.#} 秒）ため、候補の試行を省きました";
                        t.Chosen = r.Valid ? r.Setup : start;
                        t.ChosenValid = r.Valid;
                        t.Model = r.Valid ? r.Model : null;
                        t.Final = r.Valid ? r : null;
                        if (r.Valid) ReportRest();   // 失敗なら呼び出し側が元の設定で解析する（採用値はそちらが伝える）
                        return t;
                    }
                }
                if (role == ColorRole.Beam && r.Valid) break;
            }
            if (role == ColorRole.Beam && tried.Count > 0 && !tried.Any(r => r.Valid))
            {
                t.SkippedReason ??= "どの候補でもこの図面の梁が見つからないため、他の項目の試行を省きました";
                break;
            }
            var best = role == ColorRole.Beam ? BestBeam(tried) : Best(tried);
            bool take = best != null && (current.ValueOf(role).Color >= 0 || best.Score.Primary > 0);
            if (take) current = best!.Setup;
            ReportRole(log, current, role, take ? best : null);
            reported.Add(role);
        }

        t.Chosen = current;
        if (cache.TryGetValue(current, out var fin))
        {
            t.ChosenValid = fin.Valid;
            t.Model = fin.Valid ? fin.Model : null;
            t.Final = fin.Valid ? fin : null;
        }
        else
        {
            t.ChosenValid = cache.Values.Any(r => r.Valid);
        }
        ReportRest();
        return t;
    }

    private static TrialResult? Best(List<TrialResult> tried)
    {
        var best = tried.Where(r => r.Valid).OrderByDescending(r => r.Value).ThenByDescending(r => r.Score.Primary)
            .ThenByDescending(r => r.Score.Secondary).ThenBy(r => tried.IndexOf(r)).FirstOrDefault();
        var first = tried.FirstOrDefault();
        // 出発点の値がほぼ同じ成績なら、設定を変えない
        if (best != null && first != null && !ReferenceEquals(best, first) && first.Valid
            && first.Value >= best.Value * KeepStartRatio && first.Score.Primary > 0)
            return first;
        return best;
    }

    private static TrialResult? BestBeam(List<TrialResult> tried)
    {
        var valid = tried.Where(r => r.Valid).ToList();
        if (valid.Count == 0) return null;
        int max = valid.Max(r => r.Metrics!.Beams);
        return valid.First(r => r.Metrics!.Beams * 2 >= max);
    }

    private static List<(int Color, DrawingMethod? Method, string Source, string Evidence)> CandidatesOf(
        ColorRole role, ParseSetup start, ParseSetup? saved, ColorInference inference, string savedLabel)
    {
        if (start.ValueOf(role).Color < 0) return new();
        bool hasMethod = role is ColorRole.Pillar or ColorRole.Cutting;
        var list = new List<(int Color, DrawingMethod? Method, List<string> Sources, string Evidence)>();
        void Add(int color, DrawingMethod? method, string source, string evidence = "")
        {
            if (color < 0) return;
            if (!hasMethod) method = null;
            int i = list.FindIndex(x => x.Color == color && x.Method == method);
            if (i >= 0)
            {
                if (!list[i].Sources.Contains(source)) list[i].Sources.Add(source);
                if (list[i].Evidence == "" && evidence != "") list[i] = list[i] with { Evidence = evidence };
            }
            else list.Add((color, method, new List<string> { source }, evidence));
        }

        var (sc, sm) = start.ValueOf(role);
        bool startIsSaved = saved != null && saved.ValueOf(role) == (sc, sm);
        Add(sc, sm, startIsSaved ? savedLabel : "推定");
        if (saved != null)
        {
            var (c, m) = saved.ValueOf(role);
            Add(c, m, savedLabel);
        }
        var top = inference[role];
        foreach (var c in inference.Candidates.GetValueOrDefault(role) ?? new())
        {
            bool isTop = top != null && top.Color == c.Color && top.Method == c.Method;
            Add(c.Color, c.Method, isTop ? "推定" : "推定の候補", c.Evidence);
        }
        if (hasMethod)
            foreach (var color in list.Select(x => x.Color).Distinct().ToList())
                foreach (var m in new[] { DrawingMethod.Line, DrawingMethod.Shape })
                    Add(color, m, "別の描き方");
        if (role == ColorRole.DownPillar && start.AddedHole >= 0) list.RemoveAll(x => x.Color == start.AddedHole);

        var result = list.Select(x => (x.Color, x.Method, string.Join("・", x.Sources), x.Evidence)).ToList();
        if (role == ColorRole.Beam)
            result = result.Where((c, i) => i == 0 || inference.SupportOf(role, c.Color) >= MinSupport(role)).ToList();
        return result;
    }

    private static TrialResult Trial(JwwDocument doc, AnalysisOptions options, ColorRole role, ParseSetup setup, int color, DrawingMethod? method,
                                     string source, string evidence, TimeSpan timeout, CancellationToken ct, bool wantShapes = false)
    {
        var sw = Stopwatch.StartNew();
        var steps = new StepRecorder { WantsShapes = wantShapes };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var o = options.Clone();
            setup.ApplyTo(o);
            o.AutoParse = true;
            var model = new FloorAnalyzer(doc, o, steps) { Cancellation = cts.Token }.Run();
            if (model.BraceMethodUsed is { } used && used != setup.BraceMethod) setup = setup with { BraceMethod = used };
            return new TrialResult
            {
                Role = role, Color = color, Method = method, Source = source, Evidence = evidence, Setup = setup,
                Metrics = Measure(model), ElapsedMs = sw.ElapsedMilliseconds, Model = model, Steps = steps.Steps,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TrialResult
            {
                Role = role, Color = color, Method = method, Source = source, Evidence = evidence, Setup = setup,
                Error = $"解析が {timeout.TotalSeconds:0} 秒で終わらないため中止", ElapsedMs = sw.ElapsedMilliseconds, Steps = steps.Steps,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var inner = ex is AnalysisStepException && ex.InnerException is OperationCanceledException;
            if (inner && ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            return new TrialResult
            {
                Role = role, Color = color, Method = method, Source = source, Evidence = evidence, Setup = setup,
                Error = inner ? $"解析が {timeout.TotalSeconds:0} 秒で終わらないため中止" : ex.Message, ElapsedMs = sw.ElapsedMilliseconds,
                Steps = steps.Steps,
            };
        }
    }

    public static TrialMetrics Measure(FloorModel m)
    {
        int onBeam = m.Pillars.Count(p =>
        {
            var centers = p.Kind == PillarKind.K ? new[] { p.PointA, p.PointB } : new[] { p.PointA };
            return centers.All(c => c is not null && m.RawBeams.Any(b => b.Contains(c)));
        });
        return new TrialMetrics(m.Beams.Count(b => !b.IsParent), m.Pillars.Count, m.KPillarCount, onBeam,
            m.CutMarks.Count, m.DownPillars.Count, m.Braces.Count);
    }
}

/// <summary>以前うまく解析できた図面の「描き方」（指紋と設定）</summary>
public sealed class StyleProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? CustomerId { get; set; }
    public string Source { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime LastUsed { get; set; } = DateTime.Now;
    public int Uses { get; set; } = 1;
    public double[] Fingerprint { get; set; } = Array.Empty<double>();
    public ParseSetup Setup { get; set; } = null!;
}

/// <summary>描き方の記憶（JSON ファイル）。似た図面が来たら以前の設定を出発点にする。</summary>
public sealed class StyleProfileStore
{
    public const double MatchThreshold = 0.94;
    public const double SameStyleThreshold = 0.985;
    public const double SameCustomerBonus = 0.01;
    public const int MaxProfiles = 300;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    public List<StyleProfile> Profiles { get; private set; } = new();

    public StyleProfileStore(string path) => _path = path;

    public static StyleProfileStore Load(string path)
    {
        var s = new StyleProfileStore(path);
        try
        {
            if (File.Exists(path))
                s.Profiles = JsonSerializer.Deserialize<List<StyleProfile>>(File.ReadAllText(path), Json) ?? new();
            s.Profiles.RemoveAll(p => p.Setup == null || p.Fingerprint.Length != ColorInference.FingerprintLength);
        }
        catch
        {
            s.Profiles = new();
        }
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Profiles, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    public (StyleProfile Profile, double Similarity)? FindBest(double[] fingerprint, string? customerId)
    {
        var best = Profiles
            .Select(p => (p, sim: ColorInference.Similarity(p.Fingerprint, fingerprint)))
            .Select(x => (x.p, x.sim, rank: x.sim + (customerId != null && x.p.CustomerId == customerId ? SameCustomerBonus : 0)))
            .OrderByDescending(x => x.rank).ThenByDescending(x => x.p.LastUsed).FirstOrDefault();
        if (best.p == null || best.sim < MatchThreshold) return null;
        return (best.p, best.sim);
    }

    public StyleProfile Remember(double[] fingerprint, string? customerId, ParseSetup setup, string source)
    {
        var same = Profiles.Where(p => p.CustomerId == customerId)
            .Select(p => (p, sim: ColorInference.Similarity(p.Fingerprint, fingerprint)))
            .Where(x => x.sim >= SameStyleThreshold)
            .OrderByDescending(x => x.sim).Select(x => x.p).FirstOrDefault();
        if (same != null)
        {
            same.Setup = setup;
            same.Fingerprint = fingerprint;
            same.Source = source;
            same.LastUsed = DateTime.Now;
            same.Uses++;
            return same;
        }
        var p = new StyleProfile { CustomerId = customerId, Source = source, Fingerprint = fingerprint, Setup = setup };
        Profiles.Add(p);
        if (Profiles.Count > MaxProfiles)
            Profiles = Profiles.OrderByDescending(x => x.LastUsed).Take(MaxProfiles).ToList();
        return p;
    }
}
