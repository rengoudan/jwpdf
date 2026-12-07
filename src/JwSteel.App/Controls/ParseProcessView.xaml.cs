using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JwSteel.Core.Analysis;

namespace JwSteel.App.Controls;

/// <summary>「色の割当」の 1 行（役割ごとの線色と、推定 → 試行 → 採用の状態）</summary>
public sealed class RoleRow : Observable
{
    private string _colorText = "—", _state = "待機";
    private Brush _stateBrush = Brushes.Black;
    public ColorRole Role { get; init; }
    public string Name { get; init; } = "";
    public Brush Chip { get; init; } = Brushes.Gray;
    public string ColorText { get => _colorText; set => Set(ref _colorText, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    public Brush StateBrush { get => _stateBrush; set => Set(ref _stateBrush, value); }
}

/// <summary>「解析の手順」の 1 行</summary>
public sealed class StepRow : Observable
{
    private string _state = "・待機", _result = "";
    private Brush _brush = Brushes.Gray;
    public string Name { get; init; } = "";
    public string State { get => _state; set => Set(ref _state, value); }
    public string Result { get => _result; set => Set(ref _result, value); }
    public Brush Brush { get => _brush; set => Set(ref _brush, value); }
}

/// <summary>過程の記録の 1 行。色・図形・梁を持つ行は、指すと縮図で強調できる。</summary>
public sealed class LogRow
{
    public string Text { get; init; } = "";
    public Brush Fore { get; init; } = Brushes.Black;
    public Brush Bar { get; init; } = Brushes.Transparent;
    public Brush Back { get; init; } = Brushes.Transparent;
    public Thickness Indent { get; init; }
    public AnalysisEventKind Kind { get; init; }
    public ColorRole? Role { get; init; }
    public int Color { get; init; } = -1;
    public RecognizedShapes? Shapes { get; init; }
    /// <summary>この行が指す梁（Shapes.Beams の番号。要確認の梁など）</summary>
    public int[]? Beams { get; init; }
}

/// <summary>
/// 解析の過程の表示。図面 1 枚につき 1 つ作り、解析の報告先（<see cref="Reporter"/>）として渡す。
///   左　：図面の縮図。全体を灰色で描き、採用した役割の色をその役割の表示色で、今試している色を太く強調する。
///         識別した図形（梁の矩形・柱・切断の三角形・×・連結）を重ね、ステップごとに 1 つずつ現して見せる
///   右上：色の割当（推定 → 試行 → 採用）と、解析の手順（状態・処理・結果）。行を押すとその色・その時点の図形を表示
///   右下：過程の記録。行を指すとその行の色・図形を強調し、要確認の梁の行は押すとその梁へ移動する
///   下　：ファイル名・段階・経過時間
/// 解析が終わった後は、縮図の梁を指すと梁番号・長さ・幅・端部・要確認の内容を表示する。
/// </summary>
public partial class ParseProcessView : UserControl
{
    /// <summary>役割の表示色（縮図の強調と、表の色見本）</summary>
    public static readonly IReadOnlyDictionary<ColorRole, Color> RoleColors = new Dictionary<ColorRole, Color>
    {
        [ColorRole.Beam] = Color.FromRgb(30, 100, 220),
        [ColorRole.Pillar] = Color.FromRgb(20, 150, 60),
        [ColorRole.Cutting] = Color.FromRgb(235, 120, 0),
        [ColorRole.DownPillar] = Color.FromRgb(140, 60, 190),
        [ColorRole.AddedHole] = Color.FromRgb(150, 105, 30),
        [ColorRole.Brace] = Color.FromRgb(220, 30, 40),
        [ColorRole.PillarText] = Color.FromRgb(0, 150, 160),
    };

    private static readonly ColorRole[] RoleOrder =
    {
        ColorRole.Beam, ColorRole.Pillar, ColorRole.Cutting, ColorRole.DownPillar, ColorRole.AddedHole, ColorRole.Brace, ColorRole.PillarText,
    };

    /// <summary>識別した図形として重ねる役割（梁は別に描く）</summary>
    private static readonly ColorRole[] ShapeRoles = { ColorRole.Pillar, ColorRole.Cutting, ColorRole.DownPillar, ColorRole.AddedHole, ColorRole.Brace };

    /// <summary>要確認の梁の色</summary>
    private static readonly Color CheckColor = Color.FromRgb(214, 0, 120);

    private static Color ColorOf(ColorRole? role) => role is { } r && RoleColors.TryGetValue(r, out var c) ? c : Colors.Red;
    private static Color Alpha(byte a, Color c) => Color.FromArgb(a, c.R, c.G, c.B);
    private static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Point P(ShapePoint p) => new(p.X, p.Y);
    private static Point[] RectPts(ShapeRect r) => r.Corners.Select(P).ToArray();

    private readonly string _fileName;
    private readonly ObservableCollection<RoleRow> _roles = new();
    private readonly ObservableCollection<StepRow> _steps = new();
    private readonly ObservableCollection<LogRow> _rows = new();
    private readonly DispatcherTimer _statusTimer, _replayTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private string _phase = "待機中";
    private bool _started, _done, _sawRoles;
    private ScrollViewer? _logScroll;

    /// <summary>役割 → 今の色（-1 = なし）</summary>
    private readonly Dictionary<ColorRole, int> _roleColor = new();
    /// <summary>試行中の候補 / 表で選んだ色 / 記録で指した色（後ほど優先）</summary>
    private (int Color, Color Display)? _liveActive, _userActive, _hoverActive;
    private ColorRole? _liveRole, _userRole, _hoverRole;

    /// <summary>今表示している識別結果（推定の梁 → 試行の結果 → 採用した試行の結果 → 各ステップ）</summary>
    private RecognizedShapes? _shapes;
    /// <summary>試行の結果（役割・色と描き方ごと）</summary>
    private readonly Dictionary<(ColorRole Role, string Label), RecognizedShapes> _resultShapes = new();
    private RecognizedShapes? _hoverShapes;
    private (RecognizedShapes? Shapes, ColorRole? Role, bool Show) _overlayKey;
    private bool _fittedToBeams;

    // ---- 決まった設定での解析（手順の表・再生） ----
    private bool _parseMode, _parseDone;
    private string _finalMessage = "";
    private readonly Dictionary<string, RecognizedShapes> _stepShapes = new();
    private RecognizedShapes? _lastStepShapes, _userStepShapes;
    private LogRow? _hoverRow;
    private (RecognizedShapes? Shapes, bool Show) _parseOverlayKey;
    private int _hoverBeam = -1;

    /// <summary>解析の報告先。どのスレッドから呼んでもよい（画面のスレッドへ順に渡す）。</summary>
    public IAnalysisReporter Reporter { get; }

    public ParseProcessView(string fileName)
    {
        InitializeComponent();
        _fileName = fileName;
        Reporter = new UiReporter(this);
        foreach (var r in RoleOrder)
        {
            _roles.Add(new RoleRow { Role = r, Name = r.Name(), Chip = Solid(ColorOf(r)) });
            _roleColor[r] = -1;
        }
        Roles.ItemsSource = _roles;
        Steps.ItemsSource = _steps;
        Log.ItemsSource = _rows;
        Preview.WorldMouseMove += HoverPreview;

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _replayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _replayTimer.Tick += (_, _) => TickReplay();
        Bar.IsIndeterminate = false;
        UpdateStatus();
    }

    /// <summary>過程の記録の文（確認用）</summary>
    public IEnumerable<string> LogLines => _rows.Select(r => (r.Indent.Left > 0 ? "    " : "") + r.Text);

    /// <summary>画面を閉じるとき：タイマーを止める。</summary>
    public void Shutdown()
    {
        _statusTimer.Stop();
        _replayTimer.Stop();
    }

    // ------------------------------------------------------------------ 報告の受け口

    /// <summary>解析のスレッドからの報告を、画面のスレッドへ順に渡す。</summary>
    private sealed class UiReporter : IAnalysisReporter
    {
        private readonly ParseProcessView _v;
        private RecognizedShapes? _pending; // 解析のスレッドだけが触る
        public UiReporter(ParseProcessView v) => _v = v;
        public bool WantsShapes => true;
        private void Post(Action a) => _v.Dispatcher.BeginInvoke(a);
        public void Message(string text) => Post(() => _v.AddLog(text));
        public void Event(AnalysisEvent e) => Post(() => _v.Apply(e));
        public void StepStarted(string name, int index, int total)
        {
            _pending = null;
            Post(() => _v.StepRunning(index - 1, total, name));
        }
        public void StepShapes(string name, RecognizedShapes shapes) => _pending = shapes;
        public void StepFinished(string name, int index, int total, long elapsedMs, string? summary)
        {
            var shapes = _pending;
            _pending = null;
            Post(() => _v.StepDone(index - 1, name, elapsedMs, summary, shapes));
        }
    }

    private void Start()
    {
        if (_started) return;
        _started = true;
        _clock.Restart();
        _statusTimer.Start();
        Bar.IsIndeterminate = true;
        SetPhase("図面を読み込んでいます");
    }

    /// <summary>過程の記録に 1 行足す（役割に関係しない説明）。</summary>
    public void AddLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Start();
        AddRow(new AnalysisEvent(AnalysisPhase.Infer, AnalysisEventKind.Info, text));
    }

    /// <summary>出来事を 1 件反映する。</summary>
    public void Apply(AnalysisEvent e)
    {
        Start();
        if (e.Drawing != null)
        {
            Preview.SetGeometry(e.Drawing);
            SetPhase("図面から解析設定を推定しています");
        }
        switch (e.Kind)
        {
            case AnalysisEventKind.Trying when e.Role is { } role:
                _sawRoles = true;
                SetPhase("候補の設定で試しに解析しています");
                _liveActive = e.Color >= 0 ? (e.Color, ColorOf(role)) : null;
                _liveRole = role;
                SetRoleState(role, $"試行中 {e.Label}", ColorOf(role));
                ApplyActive();
                RefreshOverlay();
                break;

            case AnalysisEventKind.Result when e.Role is { } role && e.Shapes != null:
                // 試行の結果：その設定で識別できた図形に切り替える（試行中の役割を強調）
                _resultShapes[(role, e.Label)] = e.Shapes;
                _shapes = e.Shapes;
                SetRoleState(role, $"試行中 {e.Label} → {e.Shapes.CountOf(role)}", ColorOf(role));
                RefreshOverlay();
                break;

            case AnalysisEventKind.Adopted or AnalysisEventKind.NotFound when e.Role is { } role:
            {
                _sawRoles = true;
                bool found = e.Kind == AnalysisEventKind.Adopted;
                _roleColor[role] = found ? e.Color : -1;
                if (RowOf(role) is { } row) row.ColorText = found ? e.Label : "—";
                if (e.Phase == AnalysisPhase.Infer)
                {
                    SetRoleState(role, found ? "推定 ✔" : "推定：なし", found ? Colors.Black : Colors.Gray);
                    if (e.Shapes != null) _shapes = e.Shapes; // 推定の梁：梁幅の矩形
                }
                else
                {
                    _liveActive = null;
                    _liveRole = null;
                    // 採用した候補を試したときの図形にする（試していなければ今の図形のまま）
                    if (e.Shapes != null) _shapes = e.Shapes;
                    else if (_resultShapes.TryGetValue((role, e.Label), out var adopted)) _shapes = adopted;
                    SetRoleState(role, !found ? "採用：なし" : _shapes != null ? $"採用 ✔（{_shapes.CountOf(role)}）" : "採用 ✔",
                        found ? Colors.Black : Colors.Gray);
                }
                RebuildLayers();
                ApplyActive();
                RefreshOverlay();
                break;
            }

            case AnalysisEventKind.ParseBegin:
                BeginParse(e.Steps ?? FloorAnalyzer.StepNames);
                break;

            case AnalysisEventKind.Finished:
                AddRow(e);
                Finish(e.Success, e.Message);
                return;
        }
        AddRow(e);
    }

    // ------------------------------------------------------------------ 状態の表示

    private void SetPhase(string phase)
    {
        _phase = phase;
        UpdateStatus();
    }

    private void UpdateStatus() =>
        StatusText.Text = !_started ? $"{_fileName}　{_phase}"
            : $"{_fileName}　{_phase}{(_statusTimer.IsEnabled ? "…" : "")}　{_clock.Elapsed.TotalSeconds:0.0} 秒";

    private RoleRow? RowOf(ColorRole role) => _roles.FirstOrDefault(r => r.Role == role);

    private void SetRoleState(ColorRole role, string state, Color color)
    {
        if (RowOf(role) is not { } row) return;
        row.State = state;
        row.StateBrush = Solid(color);
    }

    /// <summary>採用済み（推定・試行）の役割の色をレイヤーにする。同じ色を複数の役割が使うときは後の役割の表示色。</summary>
    private void RebuildLayers()
    {
        if (_parseMode) return; // 手順の表示では識別した図形だけを見せる
        Preview.SetLayers(RoleOrder.Where(r => _roleColor[r] >= 0).Select(r => (_roleColor[r], ColorOf(r))));
    }

    private void ApplyActive() => Preview.SetActive(_hoverActive ?? _userActive ?? _liveActive);

    private void Finish(bool success, string message)
    {
        _done = true;
        _statusTimer.Stop();
        Bar.IsIndeterminate = false;
        Bar.Value = Bar.Maximum;
        _liveActive = null;
        _liveRole = null;
        ApplyActive();
        _phase = _finalMessage = message.Trim();
        UpdateStatus();
        if (_parseMode)
        {
            _parseDone = true;
            if (!success)
                foreach (var row in _steps.Where(r => r.State.StartsWith('▶')))
                {
                    row.State = "✗ 中断";
                    row.Brush = Solid(Color.FromRgb(0xC6, 0x28, 0x28));
                }
            if (success && _lastStepShapes != null) AddWarnings(_lastStepShapes);
        }
        RefreshOverlay();
    }

    // ------------------------------------------------------------------ 過程の記録

    private void AddRow(AnalysisEvent e, int[]? beams = null)
    {
        if (string.IsNullOrEmpty(e.Message)) return;
        bool linked = beams is { Length: > 0 };
        bool sub = e.Kind == AnalysisEventKind.Result;
        var bar = linked ? CheckColor
            : e.Role != null && e.Color >= 0 && !sub ? ColorOf(e.Role) : Colors.Transparent;
        var fore = linked ? Color.FromRgb(150, 0, 80) : e.Kind switch
        {
            AnalysisEventKind.Result => Color.FromRgb(90, 90, 90),
            AnalysisEventKind.NotFound => Colors.Gray,
            AnalysisEventKind.Adopted => Colors.Black,
            AnalysisEventKind.Trying => ColorOf(e.Role),
            AnalysisEventKind.Finished => e.Success ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0xC6, 0x28, 0x28),
            _ => Color.FromRgb(40, 40, 40),
        };
        var row = new LogRow
        {
            Text = e.Message.Trim(), Fore = Solid(fore), Bar = Solid(bar),
            Back = linked ? Solid(Color.FromRgb(255, 246, 250)) : Brushes.Transparent,
            Indent = new Thickness(sub ? 14 : 0, 0, 0, 0),
            Kind = e.Kind, Role = e.Role, Color = e.Color, Shapes = e.Shapes, Beams = beams,
        };
        // 末尾を見ているときだけ自動で送る（遡って読んでいる間は動かさない）
        _logScroll ??= FindScroll(Log);
        bool follow = _logScroll == null || _logScroll.VerticalOffset >= _logScroll.ScrollableHeight - 4;
        _rows.Add(row);
        if (follow) Log.ScrollIntoView(row);
    }

    private static ScrollViewer? FindScroll(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is ScrollViewer s) return s;
            if (FindScroll(c) is { } found) return found;
        }
        return null;
    }

    private void LogItem_MouseEnter(object sender, MouseEventArgs e) => HoverLog((sender as FrameworkElement)?.DataContext as LogRow);

    private void Log_MouseLeave(object sender, MouseEventArgs e) => HoverLog(null);

    private void LogItem_Click(object sender, MouseButtonEventArgs e)
    {
        // 要確認の梁の行：その梁へ移動する
        if ((sender as FrameworkElement)?.DataContext is not LogRow { Beams: { Length: > 0 } beams, Shapes: { } shapes }) return;
        var rects = beams.Where(i => i < shapes.Beams.Count).Select(i => shapes.Beams[i]).ToList();
        if (rects.Count == 0) return;
        var r = new Rect(new Point(rects.Min(b => b.X1), rects.Min(b => b.Y1)), new Point(rects.Max(b => b.X2), rects.Max(b => b.Y2)));
        // 1 本だけなら周りも見えるように広げる
        double pad = Math.Max(r.Width, r.Height) * (rects.Count == 1 ? 1.5 : 0.15);
        r.Inflate(pad, pad);
        Preview.FitTo(r, onlyIfUntouched: false);
    }

    private void HoverLog(LogRow? row)
    {
        if (ReferenceEquals(row, _hoverRow)) return;
        _hoverRow = row;
        _hoverActive = row is { Color: >= 0 } ? (row.Color, ColorOf(row.Role)) : null;
        _hoverShapes = row?.Shapes;
        _hoverRole = row?.Role;
        ApplyActive();
        if (_parseMode)
        {
            if (row is { Beams: { } beams, Shapes: { } shapes })
                Preview.SetFocus(beams.Where(i => i < shapes.Beams.Count).Select(i => FocusItem(shapes, i)).ToList());
            else if (_hoverBeam < 0)
                Preview.SetFocus(null);
        }
        RefreshOverlay();
    }

    // ------------------------------------------------------------------ 色の割当の表

    private static T? RowAt<T>(MouseButtonEventArgs e) where T : class
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListViewItem item) return item.DataContext as T;
        return null;
    }

    /// <summary>行を押すとその役割の色だけを強調する（もう一度押すと解除）。</summary>
    private void Roles_Click(object sender, MouseButtonEventArgs e)
    {
        if (RowAt<RoleRow>(e) is not { } row) return;
        if (_userRole == row.Role)
        {
            _userActive = null;
            _userRole = null;
            Roles.SelectedItem = null;
        }
        else
        {
            int c = _roleColor[row.Role];
            _userActive = c >= 0 ? (c, ColorOf(row.Role)) : null;
            _userRole = row.Role;
        }
        ApplyActive();
        RefreshOverlay();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        bool steps = StepsTab.IsChecked == true;
        Roles.Visibility = steps ? Visibility.Collapsed : Visibility.Visible;
        Steps.Visibility = steps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowShapes_Click(object sender, RoutedEventArgs e) => RefreshOverlay(force: true);

    private void ShowDims_Click(object sender, RoutedEventArgs e) => UpdateDimensions(_parseMode ? _userStepShapes ?? _shapes : null);

    // ------------------------------------------------------------------ 識別した図形の重ね図

    private void RefreshOverlay(bool force = false)
    {
        // 梁が分かったら、表示範囲を梁の範囲に寄せる（1 回だけ。利用者が動かした後は動かさない）
        if (!_fittedToBeams && _shapes is { Beams.Count: > 0 } bs)
        {
            _fittedToBeams = true;
            Preview.FitTo(new Rect(new Point(bs.Beams.Min(b => b.X1), bs.Beams.Min(b => b.Y1)), new Point(bs.Beams.Max(b => b.X2), bs.Beams.Max(b => b.Y2))));
        }
        if (_parseMode) { RefreshParseOverlay(force); return; }
        var shapes = _hoverShapes ?? _shapes;
        var role = _hoverRole ?? _userRole ?? _liveRole;
        bool show = ShowShapes.IsChecked == true && shapes != null;
        if (!force && _overlayKey == (shapes, role, show)) return;
        _overlayKey = (shapes, role, show);
        Preview.SetOverlay(show ? BuildOverlay(shapes!, role) : null);
    }

    /// <summary>識別した図形を、役割の表示色で重ねる。強調する役割があればそれ以外は淡く。</summary>
    private static List<OverlayItem> BuildOverlay(RecognizedShapes s, ColorRole? emphasis)
    {
        var items = new List<OverlayItem>();
        // 強調する役割は太く濃く、それ以外は細く淡く。強調が無ければ全部ふつうに
        (Color Color, double Width) Style(ColorRole role)
        {
            var c = ColorOf(role);
            if (emphasis == null || !RoleColors.ContainsKey(emphasis.Value) || emphasis == ColorRole.PillarText) return (Alpha(220, c), 1.5);
            return role == emphasis ? (c, 2.4) : (Alpha(70, c), 1);
        }
        // 強調する役割を最後に描く（上に重なる）
        foreach (var role in new[] { ColorRole.Beam }.Concat(ShapeRoles).OrderBy(r => r == emphasis ? 1 : 0))
        {
            var (c, w) = Style(role);
            if (role == ColorRole.Beam)
                foreach (var r in s.Beams) items.Add(new OverlayItem(RectPts(r), c, true, true, w));
            else
                items.AddRange(RoleItems(s, role, c, w));
        }
        return items;
    }

    /// <summary>役割 role の図形（梁以外）。</summary>
    private static IEnumerable<OverlayItem> RoleItems(RecognizedShapes s, ColorRole role, Color c, double w)
    {
        switch (role)
        {
            case ColorRole.Pillar:
                foreach (var r in s.Pillars) yield return new OverlayItem(RectPts(r), c, true, true, w);
                break;
            case ColorRole.Cutting:
                foreach (var t in s.Cuttings) yield return new OverlayItem(t.Select(P).ToArray(), c, true, true, w);
                break;
            case ColorRole.DownPillar:
            case ColorRole.AddedHole:
            {
                // × は 2 本の線で 1 つ
                var lines = role == ColorRole.DownPillar ? s.DownPillars : s.AddedHoles;
                for (int i = 0; i + 1 < lines.Count; i += 2)
                    yield return new OverlayItem(new[] { P(lines[i].A), P(lines[i].B), P(lines[i + 1].A), P(lines[i + 1].B) }, c, false, false, w + 0.4) { Pairs = true };
                break;
            }
            case ColorRole.Brace:
                foreach (var (a, b) in s.Braces) yield return new OverlayItem(new[] { P(a), P(b) }, c, false, false, w);
                break;
        }
    }

    /// <summary>梁 i の図形（要確認の梁は要確認の色。label なら梁番号を書く）。</summary>
    private static OverlayItem BeamItem(RecognizedShapes s, int i, bool label, double width)
    {
        var info = i < s.BeamInfos.Count ? s.BeamInfos[i] : null;
        bool check = info is { NeedsCheck: true };
        return new OverlayItem(RectPts(s.Beams[i]), Alpha(220, check ? CheckColor : ColorOf(ColorRole.Beam)), true, true, check ? width + 0.8 : width)
        {
            Label = label && info != null && info.Code != "" ? info.Code : null,
        };
    }

    private static OverlayItem FocusItem(RecognizedShapes s, int i)
    {
        var info = i < s.BeamInfos.Count ? s.BeamInfos[i] : null;
        var c = info is { NeedsCheck: true } ? CheckColor : Color.FromRgb(20, 20, 20);
        return new OverlayItem(RectPts(s.Beams[i]), c, true, true, 3) { Label = info?.Code is { Length: > 0 } code ? code : null };
    }

    // ------------------------------------------------------------------ 決まった設定での解析（手順）

    /// <summary>試行の表示から、解析の手順の表示に切り替える。</summary>
    private void BeginParse(IReadOnlyList<string> stepNames)
    {
        _parseMode = true;
        _parseDone = false;
        _replayQueue.Clear();
        StopReplay();
        _stepShapes.Clear();
        _lastStepShapes = _userStepShapes = null;
        _steps.Clear();
        foreach (var name in stepNames) _steps.Add(new StepRow { Name = name });

        // 色の割当があれば（自動解析）、表を切り替えられるようにする
        TableSwitch.Visibility = _sawRoles ? Visibility.Visible : Visibility.Collapsed;
        StepsTab.IsChecked = true;
        Roles.Visibility = Visibility.Collapsed;
        Steps.Visibility = Visibility.Visible;

        _liveActive = _userActive = _hoverActive = null;
        _liveRole = _userRole = null;
        Roles.SelectedItem = null;
        ApplyActive();
        Preview.SetLayers(Array.Empty<(int, Color)>()); // 識別した図形だけを見せる（色の強調はしない）
        Bar.IsIndeterminate = false;
        Bar.Maximum = Math.Max(1, stepNames.Count);
        Bar.Value = 0;
        SetPhase("図面を解析しています");
        AddRow(AnalysisEvent.Info(AnalysisPhase.Parse, _sawRoles ? "──── 決まった設定での解析の手順 ────" : "──── 顧客の設計設定（線色）で解析します ────"));
        RefreshOverlay(force: true);
    }

    private static string FormatMs(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} s";

    private void StepRunning(int index, int total, string name)
    {
        Start();
        if (!_parseMode) BeginParse(FloorAnalyzer.StepNames);
        if (index < 0 || index >= _steps.Count) return;
        var row = _steps[index];
        row.State = "▶ 実行中";
        row.Brush = Solid(Color.FromRgb(0x15, 0x65, 0xC0));
        Steps.ScrollIntoView(row);
        if (_replay == null) SetPhase($"{index + 1}/{total} {name}");
    }

    private void StepDone(int index, string name, long elapsedMs, string? summary, RecognizedShapes? shapes)
    {
        if (!_parseMode) BeginParse(FloorAnalyzer.StepNames);
        if (index < 0 || index >= _steps.Count) return;
        bool warn = summary?.StartsWith('⚠') == true;
        string mark = warn ? "⚠" : "✓";
        var row = _steps[index];
        row.State = $"{mark} {FormatMs(elapsedMs)}";
        row.Result = summary ?? "";
        row.Brush = Solid(warn ? Color.FromRgb(0xE6, 0x7E, 0x00) : Color.FromRgb(0x2E, 0x7D, 0x32));
        Steps.ScrollIntoView(row);
        Bar.Value = Math.Min(Bar.Maximum, index + 1);
        AddRow(new AnalysisEvent(AnalysisPhase.Parse, AnalysisEventKind.Result,
            $"{mark} {name}" + (string.IsNullOrEmpty(summary) ? "" : "：" + summary.TrimStart('⚠', ' ')) + $"（{FormatMs(elapsedMs)}）") { Shapes = shapes });
        if (shapes == null) return;
        _stepShapes[name] = shapes;
        _lastStepShapes = shapes;
        _replayQueue.Enqueue((name, shapes));
        if (_replay == null) StartNextReplay();
    }

    /// <summary>手順の行を押すと、そのステップが終わった時点の図形を表示する（もう一度押すと最新に戻る）。</summary>
    private void Steps_Click(object sender, MouseButtonEventArgs e)
    {
        if (RowAt<StepRow>(e) is not { } row || _replay != null) return;
        var shapes = _stepShapes.GetValueOrDefault(row.Name);
        if (shapes == null || ReferenceEquals(shapes, _userStepShapes))
        {
            _userStepShapes = null;
            Steps.SelectedItem = null;
        }
        else _userStepShapes = shapes;
        RefreshParseOverlay();
    }

    // ---- 再生（ステップで識別した図形を 1 つずつ現す。件数によらず 0.5～1.4 秒） ----

    private sealed class Replay
    {
        public string Step = "";
        public List<OverlayItem> Items = new();
        public int Shown;
        public Stopwatch Clock = Stopwatch.StartNew();
        public double DurationMs;
    }

    private readonly Queue<(string Step, RecognizedShapes Shapes)> _replayQueue = new();
    private Replay? _replay;
    private const string SplitCategory = "切断梁", FinalCategory = "梁番号";

    /// <summary>ステップ → 1 つずつ見せる図形の種類（null = 再生しない。図形を更新するだけ）</summary>
    private static object? ReplayCategory(string step) => step switch
    {
        "梁の識別" => ColorRole.Beam,
        "柱の識別" => ColorRole.Pillar,
        "切断位置の識別" => ColorRole.Cutting,
        "切断梁の生成" => SplitCategory,
        "追加穴の処理" => ColorRole.AddedHole,
        "下階柱の識別" => ColorRole.DownPillar,
        "連結の識別" => ColorRole.Brace,
        "最終補正" => FinalCategory,
        _ => null,
    };

    private void StartNextReplay()
    {
        while (_replayQueue.Count > 0)
        {
            var (step, shapes) = _replayQueue.Dequeue();
            _shapes = shapes;
            var cat = ReplayCategory(step);
            var items = cat == null ? new List<OverlayItem>() : ReplayItems(shapes, cat);
            if (items.Count == 0)
            {
                // 再生するものが無いステップ：図形だけ最新にする
                Preview.SetReveal(null);
                RefreshOverlay(force: true);
                continue;
            }
            // 解析が終わった後の残りは早送り
            double dur = Math.Clamp(items.Count * 45.0, 500, _parseDone ? 700 : 1400);
            _replay = new Replay { Step = step, Items = items, DurationMs = dur };
            SetPhase(_parseDone ? $"{_finalMessage}　（再生中：{step} {items.Count} 件）" : $"{step}：{items.Count} 件");
            // 再生中の種類は下の重ね図から外し、現れた分だけ見せる
            if (!_fittedToBeams) RefreshOverlay();
            Preview.SetOverlay(ShowShapes.IsChecked == true ? BuildParseOverlay(shapes, cat) : null);
            _parseOverlayKey = default;
            UpdateDimensions(shapes);
            Preview.SetReveal(items);
            _replayTimer.Start();
            return;
        }
        // すべて再生した
        _replay = null;
        _replayTimer.Stop();
        Preview.SetReveal(null);
        RefreshOverlay(force: true);
        if (_parseDone) SetPhase(_finalMessage);
    }

    private void TickReplay()
    {
        var r = _replay;
        if (r == null) { _replayTimer.Stop(); return; }
        // 次のステップが待っていれば少し早める（遅れをためない）
        double dur = r.DurationMs / (1 + _replayQueue.Count * 0.3);
        int target = (int)Math.Ceiling(r.Items.Count * Math.Min(1, r.Clock.Elapsed.TotalMilliseconds / dur));
        target = Math.Max(target, Math.Min(r.Items.Count, r.Shown + 1));
        if (target != r.Shown) Preview.RevealTo(target, r.Shown);
        r.Shown = target;
        if (target < r.Items.Count) return;
        // 最後の分を少し見せてから次へ
        if (r.Clock.Elapsed.TotalMilliseconds < dur + 150) return;
        StopReplay();
        StartNextReplay();
    }

    private void StopReplay()
    {
        _replay = null;
        _replayTimer.Stop();
    }

    /// <summary>再生する図形（左上から右下へ順に）。</summary>
    private static List<OverlayItem> ReplayItems(RecognizedShapes s, object category)
    {
        var items = new List<(double Key1, double Key2, OverlayItem Item)>();
        void Add(double x, double y, OverlayItem it) => items.Add((-Math.Round(y, 3), x, it));
        switch (category)
        {
            case ColorRole.Beam:
                for (int i = 0; i < s.Beams.Count; i++) Add(s.Beams[i].X1, s.Beams[i].Y2, BeamItem(s, i, false, 1.5));
                break;
            case SplitCategory:
                for (int i = 0; i < s.Beams.Count; i++)
                    if (i < s.BeamInfos.Count && s.BeamInfos[i].IsChild) Add(s.Beams[i].X1, s.Beams[i].Y2, BeamItem(s, i, false, 1.8));
                break;
            case FinalCategory:
                for (int i = 0; i < s.Beams.Count; i++) Add(s.Beams[i].X1, s.Beams[i].Y2, BeamItem(s, i, true, 1.5));
                break;
            case ColorRole role:
                foreach (var it in RoleItems(s, role, ColorOf(role), 1.5)) Add(it.Points.Min(p => p.X), it.Points.Max(p => p.Y), it);
                break;
        }
        return items.OrderBy(x => x.Key1).ThenBy(x => x.Key2).Select(x => x.Item).ToList();
    }

    /// <summary>
    /// 手順の重ね図：梁（梁番号つき・要確認の梁は要確認の色）・柱・切断・×・連結。
    /// exclude の種類は外す（再生中）。切断梁の生成の再生中は、切断された元の梁を淡く示す。
    /// </summary>
    private static List<OverlayItem> BuildParseOverlay(RecognizedShapes s, object? exclude)
    {
        var items = new List<OverlayItem>();
        if (exclude is SplitCategory)
        {
            foreach (var r in s.ParentBeams) items.Add(new OverlayItem(RectPts(r), Alpha(170, ColorOf(ColorRole.Cutting)), true, true, 1.2));
            for (int i = 0; i < s.Beams.Count; i++)
                if (!(i < s.BeamInfos.Count && s.BeamInfos[i].IsChild)) items.Add(BeamItem(s, i, false, 1.3));
        }
        else if (exclude is not ColorRole.Beam)
        {
            // 最終補正の再生中は、梁を淡く下に残す（梁番号つきで 1 本ずつ濃くなる）
            bool faint = exclude is FinalCategory;
            for (int i = 0; i < s.Beams.Count; i++)
            {
                var it = BeamItem(s, i, !faint, 1.3);
                items.Add(faint ? it with { Color = Alpha(70, it.Color), Width = 1 } : it);
            }
        }
        foreach (var role in ShapeRoles)
            if (exclude is not ColorRole ex || ex != role) items.AddRange(RoleItems(s, role, Alpha(210, ColorOf(role)), 1.3));
        return items;
    }

    /// <summary>再生していないときの重ね図（最新、または手順の表・記録で選んだステップの図形）。</summary>
    private void RefreshParseOverlay(bool force = false)
    {
        if (_replay != null) return;
        var shapes = _hoverRow?.Beams == null ? _hoverShapes ?? _userStepShapes ?? _shapes : _userStepShapes ?? _shapes;
        bool show = ShowShapes.IsChecked == true && shapes != null;
        if (!force && _parseOverlayKey == (shapes, show)) return;
        _parseOverlayKey = (shapes, show);
        Preview.SetOverlay(show ? BuildParseOverlay(shapes!, null) : null);
        UpdateDimensions(shapes);
    }

    /// <summary>寸法（「寸法」がオンで、表示している図形に寸法があるとき）。図の範囲は梁と柱の外形。</summary>
    private void UpdateDimensions(RecognizedShapes? s)
    {
        if (ShowDims.IsChecked != true || s is not { Dimensions.Count: > 0, Beams.Count: > 0 })
        {
            Preview.SetDimensions(null, Rect.Empty);
            return;
        }
        var rects = s.Beams.Concat(s.Pillars).ToList();
        Preview.SetDimensions(s.Dimensions, new Rect(new Point(rects.Min(r => r.X1), rects.Min(r => r.Y1)), new Point(rects.Max(r => r.X2), rects.Max(r => r.Y2))));
    }

    // ------------------------------------------------------------------ 要確認の梁

    private void AddWarnings(RecognizedShapes s)
    {
        if (s.Warnings.Count == 0)
        {
            AddRow(AnalysisEvent.Info(AnalysisPhase.Parse, $"要確認の梁はありません（梁 {s.Beams.Count} 本）"));
            return;
        }
        foreach (var w in s.Warnings)
        {
            AddRow(new AnalysisEvent(AnalysisPhase.Parse, AnalysisEventKind.Info,
                $"【{w.Kind}】{w.Message}　※行を指すと縮図に表示、押すとその梁へ移動") { Shapes = s }, w.Beams);
            // 梁ごとの行（多すぎる場合は先頭だけ）
            foreach (var i in w.Beams.Take(30))
            {
                var info = i < s.BeamInfos.Count ? s.BeamInfos[i] : null;
                string code = info == null || info.Code == "" ? "（梁番号なし）" : info.Code;
                string detail = info is { DroppedGExtra: true } && w.Message.StartsWith('G') ? $"　削除した位置 {info.DroppedAt}mm" : "";
                AddRow(new AnalysisEvent(AnalysisPhase.Parse, AnalysisEventKind.Result, $"{code}　長さ {info?.LengthMm:0}mm{detail}") { Shapes = s }, new[] { i });
            }
            if (w.Beams.Length > 30)
                AddRow(new AnalysisEvent(AnalysisPhase.Parse, AnalysisEventKind.Result, $"ほか {w.Beams.Length - 30} 本"));
        }
    }

    // ------------------------------------------------------------------ 縮図の梁を指す

    private void HoverPreview(Point? world)
    {
        var s = _userStepShapes ?? _shapes;
        int hit = -1;
        if (world is { } w && s is { BeamInfos.Count: > 0 } && s.BeamInfos.Count == s.Beams.Count && _replay == null && (_parseMode || _done))
        {
            double tol = Preview.WorldPerPixel * 3, best = double.MaxValue;
            for (int i = 0; i < s.Beams.Count; i++)
            {
                var r = s.Beams[i];
                if (!r.Contains(w.X, w.Y, tol)) continue;
                if (r.Area < best) { best = r.Area; hit = i; }
            }
        }
        if (hit >= 0) PlaceTip();
        if (hit == _hoverBeam) return;
        _hoverBeam = hit;
        if (hit < 0)
        {
            Tip.Visibility = Visibility.Collapsed;
            Preview.SetHotDimension(null);
            if (_hoverRow?.Beams == null) Preview.SetFocus(null);
            return;
        }
        Preview.SetFocus(new[] { FocusItem(s!, hit) });
        var info = s!.BeamInfos[hit];
        if (info.Inclined) Preview.SetHotDimension(null);
        else if (hit < s.BeamSpans.Count) Preview.SetHotDimension((info.Horizontal, s.BeamSpans[hit].Start, s.BeamSpans[hit].End));
        var lines = new List<string>
        {
            $"梁 {(info.Code == "" ? "（梁番号なし）" : info.Code)}{(info.IsChild ? "（切断梁）" : "")}",
            $"長さ {info.LengthMm:0}mm・幅 {info.WidthMm}mm・{(info.Inclined ? "斜め" : info.Horizontal ? "横" : "縦")}",
            $"端部 {info.Start} → {info.End}",
        };
        if (info.Inclined) lines.Add("【要確認】斜めの梁（穴は計算していません）");
        if (info.DroppedGExtra) lines.Add($"【要確認】G 端の追加穴を削除（{info.DroppedAt}mm）");
        if (info.BraceBlocked) lines.Add("【要確認】連結穴を柱の先へ移せない（梁の範囲外）");
        if (info.MissingEndHole) lines.Add("【注意】終点の穴が見つからない");
        TipText.Text = string.Join("\n", lines);
        Tip.Visibility = Visibility.Visible;
        PlaceTip();
    }

    private void PlaceTip()
    {
        if (Tip.Visibility != Visibility.Visible) return;
        var p = Mouse.GetPosition(Preview);
        Tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double x = p.X + 16, y = p.Y + 16;
        if (x + Tip.DesiredSize.Width > Preview.ActualWidth) x = Math.Max(0, p.X - 8 - Tip.DesiredSize.Width);
        if (y + Tip.DesiredSize.Height > Preview.ActualHeight) y = Math.Max(0, p.Y - 8 - Tip.DesiredSize.Height);
        Canvas.SetLeft(Tip, x);
        Canvas.SetTop(Tip, y);
    }
}
