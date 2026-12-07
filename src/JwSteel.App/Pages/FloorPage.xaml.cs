using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JwSteel.App.Controls;
using JwSteel.Core;
using JwSteel.Core.Geometry;
using JwSteel.Core.Model;
using JwSteel.Core.Output;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public sealed class BeamRow : Observable
{
    public Beam Beam { get; }
    public BeamRow(Beam beam) => Beam = beam;

    public string Code
    {
        get => Beam.Code;
        set
        {
            value = (value ?? "").Trim();
            if (value.Length == 0 || value == Beam.Code) return;
            Beam.Code = value;
            Raise();
            Ui.Run(() => Services.Store.SetBeamCodeAsync(Beam.Id, value));
        }
    }

    public string Zone
    {
        get => Beam.Zone;
        set
        {
            value = (value ?? "").Trim();
            if (value == Beam.Zone) return;
            Beam.Zone = value;
            Raise();
            Ui.Run(() => Services.Store.SetBeamsZoneAsync(new[] { Beam.Id }, value));
        }
    }

    public bool ExportCsv
    {
        get => Beam.ExportCsv;
        set
        {
            if (value == Beam.ExportCsv) return;
            Beam.ExportCsv = value;
            Raise();
            Ui.Run(() => Services.Store.SetBeamExportCsvAsync(Beam.Id, value));
        }
    }

    public double Length => Math.Round(Beam.Length, 1);
    public string Direction => Labels.Of(Beam.Direction);
    public string Ends => $"{Beam.StartKind}-{Beam.EndKind}";
    public int Columns => Beam.Columns.Count;

    public bool NeedsCheck => !Beam.IsAxisAligned || Beam.Columns.Count == 0 || Beam.HasDroppedGExtra || Beam.MissingEndHole;

    public string State
    {
        get
        {
            var parts = new List<string>();
            if (!Beam.IsAxisAligned) parts.Add("斜めの梁");
            else if (Beam.Columns.Count == 0) parts.Add("穴なし");
            if (Beam.MissingEndHole) parts.Add("終点の穴なし");
            if (Beam.HasDroppedGExtra) parts.Add("G 端の追加列を削除");
            if (Beam.HasManualHole) parts.Add("手動の穴あり");
            if (Beam.HasAdjustment) parts.Add("調整あり");
            return string.Join("・", parts);
        }
    }

    public void RaiseAll() { Raise(nameof(Zone)); Raise(nameof(Code)); Raise(nameof(State)); Raise(nameof(Columns)); }
}

/// <summary>柱の一覧の 1 行（表示だけ）。</summary>
public sealed class PillarRow
{
    public Pillar Pillar { get; }
    public string Code => Pillar.Code;
    public string Tag => Pillar.TagName ?? "";
    public string Kind => Pillar.Kind == PillarKind.K ? "K 柱" : "単柱";
    /// <summary>K 柱の 2 本が並ぶ向き（単柱は空欄）</summary>
    public string Direction => Pillar.Kind == PillarKind.K ? Labels.Of(Pillar.Direction) : "";
    /// <summary>K 柱の芯々距離（mm。単柱は空欄）</summary>
    public string Span { get; }
    /// <summary>柱の芯が載っている梁の番号</summary>
    public string Beams { get; }
    /// <summary>番号順（単柱 → K 柱、それぞれ連番の順）</summary>
    public int Order { get; }

    public PillarRow(Pillar pillar, double scale, string beams)
    {
        Pillar = pillar;
        Beams = beams;
        Span = pillar.Kind == PillarKind.K ? Math.Round(pillar.Distance * scale).ToString("0") : "";
        int dash = pillar.Code.LastIndexOf('-');
        int.TryParse(dash >= 0 ? pillar.Code[(dash + 1)..] : "", out int n);
        Order = (pillar.Kind == PillarKind.K ? 1_000_000 : 0) + n;
    }
}

public partial class FloorPage : UserControl, IRefreshable
{
    private readonly Project _project;
    private readonly string _floorId;
    private FloorModel? _model;
    private List<BeamRow> _rows = new();
    private List<PillarRow> _pillarRows = new();
    private bool _syncing;

    public FloorPage(Project project, string floorId, bool onlyCheck)
    {
        InitializeComponent();
        _project = project;
        _floorId = floorId;
        OnlyCheck.IsChecked = onlyCheck;
        SheetBox.ItemsSource = new[]
        {
            new Choice<FloorSheet>(FloorSheet.Overview, "全体（画面表示）"), new Choice<FloorSheet>(FloorSheet.TopHoles, "上フランジ孔伏図"),
            new Choice<FloorSheet>(FloorSheet.BottomHoles, "下フランジ孔伏図"), new Choice<FloorSheet>(FloorSheet.Braces, "ブレース施工図"),
        };
        SheetBox.SelectedIndex = 0;
        Canvas.WorldMouseDown += Canvas_MouseDown;
        Canvas.WorldMouseMove += Canvas_MouseMove;
        Canvas.WorldMouseUp += Canvas_MouseUp;
        Canvas.KeyDown += Canvas_KeyDown;
        Canvas.Overlay = DrawOverlay;
        Canvas.Filter = IsShown;
        BuildLayerList();
        UpdateShowUi();
        Loaded += (_, _) => { if (_model == null) Ui.Run(RefreshAsync); };
    }

    private FloorSheet Sheet => (SheetBox.SelectedItem as Choice<FloorSheet>)?.Value ?? FloorSheet.Overview;

    public async Task RefreshAsync()
    {
        var selected = Beams.SelectedItems.Cast<BeamRow>().Select(r => r.Beam.Id).ToHashSet();
        bool first = _model == null;
        _model = await ExportService.LoadModelAsync(_project, _floorId);
        if (_model == null) { Ui.Warn("階が見つかりません。"); Services.Shell.Pop(); return; }
        _rows = _model.Beams.Select(b => new BeamRow(b)).ToList();
        // 範囲選択で選んでいた梁は、読み直した梁に付け替える
        var ranged = _range.Select(b => b.Id).ToHashSet();
        _range.Clear();
        foreach (var b in _model.Beams.Where(b => ranged.Contains(b.Id))) _range.Add(b);
        ApplyFilter(selected);
        var selectedPillars = Pillars.SelectedItems.Cast<PillarRow>().Select(r => r.Pillar.Id).ToHashSet();
        _pillarRows = _model.Pillars.Where(p => p.TopLeft is not null)
            .Select(p => new PillarRow(p, _model.Scale, BeamCodesUnder(p))).OrderBy(r => r.Order).ToList();
        ApplyPillarFilter(selectedPillars);
        BeamTab.Header = $"梁（{_rows.Count}）";
        PillarTab.Header = $"柱（{_pillarRows.Count}）";
        _checkIndex = -1;
        UpdateCheckLabel();
        var d = FloorDrawing.Build(_model, Sheet);
        if (first) Canvas.Source = d; else Canvas.Replace(d);
        var m = _model;
        Summary.Text = $"縮尺 1/{m.Scale:0.#}　梁 {m.Beams.Count}　単柱 {m.SinglePillarCount}　K柱 {m.KPillarCount}　B {m.LinkParts.Count(p => p.Kind == LinkPartKind.B)}　BG {m.LinkParts.Count(p => p.Kind == LinkPartKind.BG)}" +
                       $"　連結 {m.Braces.Count}（{m.Options.BraceKind}）　穴あけ方式 {(m.Options.MinimalStrategy ? "最小" : "標準")}　要確認 {_rows.Count(r => r.NeedsCheck)}";
    }

    private void ApplyFilter(HashSet<string>? select = null)
    {
        select ??= Beams.SelectedItems.Cast<BeamRow>().Select(r => r.Beam.Id).ToHashSet();
        IEnumerable<BeamRow> rows = _rows;
        if (OnlyCheck.IsChecked == true) rows = rows.Where(r => r.NeedsCheck);
        if (OnlyEdited.IsChecked == true) rows = rows.Where(r => r.Beam.HasAdjustment || r.Beam.HasManualHole);
        var list = rows.ToList();
        _syncing = true;
        Beams.ItemsSource = list;
        Beams.SelectedItems.Clear();
        foreach (var r in list.Where(r => select.Contains(r.Beam.Id))) Beams.SelectedItems.Add(r);
        _syncing = false;
        Canvas.InvalidateVisual();
    }

    private void OnlyCheck_Click(object sender, RoutedEventArgs e) => ApplyFilter();

    private void Sheet_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_model != null) Canvas.Replace(FloorDrawing.Build(_model, Sheet));
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Canvas.Fit();

    // ------------------------------------------------------------------ 図と表の選択

    private static bool Contains(Beam b, Point p)
    {
        var pts = new[] { b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft };
        bool inside = false;
        for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
        {
            if ((pts[i].Y > p.Y) != (pts[j].Y > p.Y) &&
                p.X < (pts[j].X - pts[i].X) * (p.Y - pts[i].Y) / (pts[j].Y - pts[i].Y) + pts[i].X)
                inside = !inside;
        }
        return inside;
    }

    private void Canvas_MouseDown(object? sender, WorldMouseEventArgs e)
    {
        if (_model == null || e.Button != MouseButton.Left) return;
        if (_rangeMode)
        {
            // 範囲選択：左ドラッグは矩形（図は動かさない）。クリックで梁の画面は開かない
            e.Handled = true;
            _rangeDragging = true;
            _rangeStart = _rangeEnd = e.World;
            return;
        }
        if (PillarTab.IsSelected) { SelectPillarAt(e.World); return; }
        var hit = _rows.Where(r => Contains(r.Beam, e.World)).OrderBy(r => r.Beam.Width * r.Beam.Height).FirstOrDefault();
        if (hit == null) return;
        if (Beams.ItemsSource is List<BeamRow> shown && !shown.Contains(hit))
        {
            OnlyCheck.IsChecked = false;
            OnlyEdited.IsChecked = false;
            ApplyFilter();
        }
        bool add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!add) Beams.SelectedItems.Clear();
        if (add && Beams.SelectedItems.Contains(hit)) Beams.SelectedItems.Remove(hit); else Beams.SelectedItems.Add(hit);
        Beams.ScrollIntoView(hit);
        if (e.ClickCount == 2) OpenBeam(hit);
    }

    private static readonly Pen SelectionPen = MakePen();
    private static Pen MakePen() { var p = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x00)), 2.5); p.Freeze(); return p; }
    private static readonly Brush SelectionFill = MakeFill();
    private static Brush MakeFill() { var b = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0x7A, 0x00)); b.Freeze(); return b; }

    private void DrawOverlay(DrawingContext dc, Func<double, double, Point> toScreen, double zoom)
    {
        if (ZoneOn) DrawZoneColors(dc, toScreen);
        // 選択の枠は、開いているタブの分だけ描く
        if (PillarTab.IsSelected) DrawPillarSelection(dc, toScreen);
        else DrawSelection(dc, toScreen, zoom);
        DrawRange(dc, toScreen);
        if (ZoneOn) DrawZoneLegend(dc);
    }

    private void DrawSelection(DrawingContext dc, Func<double, double, Point> toScreen, double zoom)
    {
        foreach (var row in Beams.SelectedItems.Cast<BeamRow>())
        {
            var b = row.Beam;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(toScreen(b.TopLeft.X, b.TopLeft.Y), true, true);
                ctx.LineTo(toScreen(b.TopRight.X, b.TopRight.Y), true, false);
                ctx.LineTo(toScreen(b.BottomRight.X, b.BottomRight.Y), true, false);
                ctx.LineTo(toScreen(b.BottomLeft.X, b.BottomLeft.Y), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(SelectionFill, SelectionPen, g);
        }
    }

    private void Beams_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) Canvas.InvalidateVisual();
    }

    private void Beams_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(() => Canvas.Replace(FloorDrawing.Build(_model!, Sheet))), System.Windows.Threading.DispatcherPriority.Background);

    // ------------------------------------------------------------------ 柱の一覧（「柱」タブ）
    //
    // 梁の一覧と同じ場所にタブで並べる。「柱」タブを開いている間は、図のクリックで柱を選ぶ（梁は選ばない）。

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 中の表・コンボボックスの SelectionChanged もここへ届くので、タブの切り替えだけを見る
        if (ReferenceEquals(e.OriginalSource, Tabs)) Canvas.InvalidateVisual();
    }

    /// <summary>柱の芯が載っている梁の番号（K 柱は 2 本とも見る）。</summary>
    private string BeamCodesUnder(Pillar p)
    {
        var centers = p.CenterPoints.Count > 0 ? p.CenterPoints : new List<Pt> { p.CenterPoint };
        return string.Join(", ", _rows.Where(r => centers.Any(c => Contains(r.Beam, new Point(c.X, c.Y))))
            .Select(r => r.Beam.Code).Where(c => c.Length > 0).Distinct().OrderBy(c => c, StringComparer.Ordinal));
    }

    private void ApplyPillarFilter(HashSet<string>? select = null)
    {
        select ??= Pillars.SelectedItems.Cast<PillarRow>().Select(r => r.Pillar.Id).ToHashSet();
        IEnumerable<PillarRow> rows = _pillarRows;
        if (OnlyK.IsChecked == true) rows = rows.Where(r => r.Pillar.Kind == PillarKind.K);
        if (OnlyNoTag.IsChecked == true) rows = rows.Where(r => r.Tag.Length == 0);
        var list = rows.ToList();
        _syncing = true;
        Pillars.ItemsSource = list;
        Pillars.SelectedItems.Clear();
        foreach (var r in list.Where(r => select.Contains(r.Pillar.Id))) Pillars.SelectedItems.Add(r);
        _syncing = false;
        Canvas.InvalidateVisual();
    }

    private void PillarFilter_Click(object sender, RoutedEventArgs e) => ApplyPillarFilter();

    private void Pillars_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) Canvas.InvalidateVisual();
    }

    /// <summary>図でクリックした位置の柱を表で選ぶ（Ctrl で追加／解除）。</summary>
    private void SelectPillarAt(Point world)
    {
        double tol = 4 / Canvas.Zoom; // 柱は小さいので、少し外れていても拾う
        var hit = _pillarRows.Where(r => PillarBounds(r.Pillar, tol).Contains(world))
            .OrderBy(r => Math.Abs(r.Pillar.CenterPoint.X - world.X) + Math.Abs(r.Pillar.CenterPoint.Y - world.Y)).FirstOrDefault();
        if (hit == null) return;
        if (Pillars.ItemsSource is List<PillarRow> shown && !shown.Contains(hit))
        {
            OnlyK.IsChecked = false;
            OnlyNoTag.IsChecked = false;
            ApplyPillarFilter();
        }
        bool add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!add) Pillars.SelectedItems.Clear();
        if (add && Pillars.SelectedItems.Contains(hit)) Pillars.SelectedItems.Remove(hit); else Pillars.SelectedItems.Add(hit);
        Pillars.ScrollIntoView(hit);
    }

    private static Rect PillarBounds(Pillar p, double grow = 0)
    {
        var r = new Rect(new Point(p.TopLeft.X, p.TopLeft.Y), new Point(p.BottomRight.X, p.BottomRight.Y));
        r.Inflate(grow, grow);
        return r;
    }

    private void DrawPillarSelection(DrawingContext dc, Func<double, double, Point> toScreen)
    {
        foreach (var row in Pillars.SelectedItems.Cast<PillarRow>())
        {
            var p = row.Pillar;
            var r = new Rect(toScreen(p.TopLeft.X, p.TopLeft.Y), toScreen(p.BottomRight.X, p.BottomRight.Y));
            r.Inflate(4, 4); // 小さく表示されていても見失わないように、外側に枠を取る
            dc.DrawRectangle(SelectionFill, SelectionPen, r);
        }
    }

    private void ShowPillar_Click(object sender, RoutedEventArgs e)
    {
        var rows = Pillars.SelectedItems.Cast<PillarRow>().ToList();
        if (rows.Count == 0) { Ui.Warn("柱を選択してください。"); return; }
        GoToPillars(rows);
    }

    private void Pillars_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null) return;
        if (Pillars.SelectedItem is PillarRow row) GoToPillars(new[] { row });
    }

    /// <summary>図を柱の位置へ移動する。</summary>
    private void GoToPillars(IReadOnlyList<PillarRow> rows)
    {
        var b = rows.Select(r => PillarBounds(r.Pillar)).Aggregate(Rect.Union);
        // 1 本だけなら、周りの梁が見えるように広く取る（柱そのものは小さい）
        Canvas.ZoomTo(b.Left, b.Top, b.Right, b.Bottom, rows.Count == 1 ? 12.0 : 0.15);
    }

    /// <summary>「柱」タブを開いて柱を選ぶ（動作確認用）。</summary>
    internal int SelectPillars(int count)
    {
        Tabs.SelectedItem = PillarTab;
        var rows = (Pillars.ItemsSource as List<PillarRow> ?? _pillarRows).Take(count).ToList();
        Pillars.SelectedItems.Clear();
        foreach (var r in rows) Pillars.SelectedItems.Add(r);
        if (rows.Count > 0) GoToPillars(rows);
        return _pillarRows.Count;
    }

    // ------------------------------------------------------------------ 表示の切替（プリセット・レイヤー）
    //
    // 図の上のツールバーで、表示する図形を切り替える。
    // ・プリセット（標準／工区／金物／寸法）＝よく使う組み合わせ。レイヤーを個別に変えて、どれとも違えば「カスタム」
    // ・切り替えは画面の表示だけ（JW 出力には影響しない）。画面を開き直しても、アプリを閉じるまでは同じ表示

    [Flags]
    private enum Show
    {
        None = 0, Beam = 1, Code = 2, Hole = 4, CenterLine = 8, Pillar = 16, PillarName = 32, DownPillar = 64, Cutting = 128,
        LinkPart = 256, AddedHole = 512, Brace = 1024, Dimension = 2048, Zone = 4096,

        Standard = Beam | Code | Hole | CenterLine | Pillar | PillarName | DownPillar | Cutting | LinkPart | AddedHole | Brace | Dimension,
        ZoneView = Beam | Code | Pillar | Cutting | Zone,
        HardwareView = Beam | Code | Hole | Pillar | DownPillar | Cutting | LinkPart | AddedHole | Brace,
        DimensionView = Beam | Code | CenterLine | Pillar | PillarName | Dimension,
    }

    private static readonly (Show Flag, string Name)[] LayerNames =
    {
        (Show.Beam, "梁"), (Show.Code, "梁番号"), (Show.Hole, "穴"), (Show.CenterLine, "中心線"),
        (Show.Pillar, "柱"), (Show.PillarName, "柱の符号"), (Show.DownPillar, "下階柱"), (Show.Cutting, "切断位置"),
        (Show.LinkPart, "金物（B / BG・VPL）"), (Show.AddedHole, "追加穴"), (Show.Brace, "連結（ブレース）"),
        (Show.Dimension, "寸法"), (Show.Zone, "工区の色"),
    };

    private static Show _lastShow = Show.Standard;
    private Show _show = _lastShow;
    private readonly List<(Show Flag, CheckBox Box)> _layerBoxes = new();

    private bool ZoneOn => (_show & Show.Zone) != 0;

    /// <summary>図形がどのレイヤーのものか（None = 常に表示）。</summary>
    private static Show KindOf(DrawItem it) => it switch
    {
        DrawDim { Tag: Brace } => Show.Brace,
        DrawDim { Layer: DrawLayer.None } => Show.Dimension,
        _ => it.Layer switch
        {
            DrawLayer.Beam => it is DrawCircle ? Show.Hole : it.Tag == null ? Show.CenterLine : Show.Beam,
            DrawLayer.Text => it.Tag is Beam ? Show.Code : Show.PillarName,
            DrawLayer.Pillar => Show.Pillar,
            DrawLayer.DownPillar => Show.DownPillar,
            DrawLayer.Cutting => Show.Cutting,
            DrawLayer.LinkPart => Show.LinkPart,
            DrawLayer.AddedHole => Show.AddedHole,
            _ => Show.None,
        },
    };

    private bool IsShown(DrawItem it)
    {
        var kind = KindOf(it);
        return kind == Show.None || (_show & kind) != 0;
    }

    private void BuildLayerList()
    {
        foreach (var (flag, name) in LayerNames)
        {
            var box = new CheckBox { Content = name, Tag = flag, Margin = new Thickness(0, 1, 0, 1) };
            box.Click += (_, _) => SetShow(box.IsChecked == true ? _show | flag : _show & ~flag);
            if (flag == Show.Zone) LayerList.Children.Add(new Separator { Margin = new Thickness(0, 4, 8, 4) });
            LayerList.Children.Add(box);
            _layerBoxes.Add((flag, box));
        }
    }

    private void SetShow(Show show)
    {
        _show = _lastShow = show;
        UpdateShowUi();
        Canvas.InvalidateVisual();
    }

    private void UpdateShowUi()
    {
        PresetStandard.IsChecked = _show == Show.Standard;
        PresetZone.IsChecked = _show == Show.ZoneView;
        PresetHardware.IsChecked = _show == Show.HardwareView;
        PresetDimension.IsChecked = _show == Show.DimensionView;
        bool custom = _show is not (Show.Standard or Show.ZoneView or Show.HardwareView or Show.DimensionView);
        CustomMark.FontWeight = custom ? FontWeights.SemiBold : FontWeights.Normal;
        CustomMark.Opacity = custom ? 1 : 0.5;
        foreach (var (flag, box) in _layerBoxes) box.IsChecked = (_show & flag) != 0;
    }

    private void Preset_Click(object sender, RoutedEventArgs e) => SetShow(
        ReferenceEquals(sender, PresetZone) ? Show.ZoneView
        : ReferenceEquals(sender, PresetHardware) ? Show.HardwareView
        : ReferenceEquals(sender, PresetDimension) ? Show.DimensionView : Show.Standard);

    /// <summary>プリセットを選ぶ（動作確認用。0 標準・1 工区・2 金物・3 寸法）。</summary>
    internal void SelectPreset(int index) =>
        Preset_Click(new[] { PresetStandard, PresetZone, PresetHardware, PresetDimension }[index], new RoutedEventArgs());

    // 開いている間はボタンを押せなくする（外を押すと閉じるので、ボタンを押すと閉じてすぐ開き直してしまう）
    private void LayerPopup_Opened(object? sender, EventArgs e) => LayerButton.IsHitTestVisible = false;
    private void LayerPopup_Closed(object? sender, EventArgs e) => LayerButton.IsHitTestVisible = true;

    // ------------------------------------------------------------------ 梁へ移動（梁番号の検索・要確認の梁）

    /// <summary>梁を表で選び、図をその梁の位置へ移動する。</summary>
    private void GoTo(IReadOnlyList<BeamRow> rows)
    {
        if (rows.Count == 0) return;
        if (Beams.ItemsSource is List<BeamRow> shown && rows.Any(r => !shown.Contains(r)))
        {
            OnlyCheck.IsChecked = false;
            OnlyEdited.IsChecked = false;
            ApplyFilter(new HashSet<string>());
        }
        _syncing = true;
        Beams.SelectedItems.Clear();
        foreach (var r in rows) Beams.SelectedItems.Add(r);
        _syncing = false;
        Beams.ScrollIntoView(rows[0]);
        var pts = rows.SelectMany(r => new[] { r.Beam.TopLeft, r.Beam.TopRight, r.Beam.BottomRight, r.Beam.BottomLeft }).ToList();
        // 1 本だけなら周りも見えるように広く取る
        Canvas.ZoomTo(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y), rows.Count == 1 ? 1.0 : 0.15);
    }

    private int _foundIndex = -1;

    private List<BeamRow> FindBeams()
    {
        string q = SearchBox.Text.Trim();
        return q.Length == 0 ? new() : _rows.Where(r => r.Code.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.Code, StringComparer.Ordinal).ToList();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_model == null) return;
        _foundIndex = -1;
        string q = SearchBox.Text.Trim();
        if (q.Length == 0) { Ui.Status(""); return; }
        var found = FindBeams();
        if (found.Count == 0) { Ui.Status($"「{q}」を含む梁番号はありません。"); return; }
        GoTo(found);
        Ui.Status(found.Count == 1 ? $"梁 {found[0].Code}" : $"「{q}」：{found.Count} 本　Enter で 1 本ずつ表示（Shift＋Enter で前へ）");
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SearchBox.Text = "";
        }
        else if (e.Key is Key.Enter or Key.Return)
        {
            e.Handled = true;
            var found = FindBeams();
            if (found.Count == 0) return;
            bool back = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            _foundIndex = _foundIndex < 0 ? (back ? found.Count - 1 : 0) : (_foundIndex + (back ? -1 : 1) + found.Count) % found.Count;
            GoTo(new[] { found[_foundIndex] });
            Ui.Status($"梁 {found[_foundIndex].Code}（{_foundIndex + 1}/{found.Count}）");
        }
    }

    /// <summary>梁番号で検索する（動作確認用。入力と同じ処理）。</summary>
    internal void Search(string text) => SearchBox.Text = text;

    private int _checkIndex = -1;
    private static readonly Brush CheckNone = MakeBrush(0x2E, 0x7D, 0x32);
    private static readonly Brush CheckSome = MakeBrush(0xC6, 0x28, 0x28);
    private static Brush MakeBrush(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }

    private void UpdateCheckLabel()
    {
        int n = _rows.Count(r => r.NeedsCheck);
        CheckLabel.Text = n == 0 ? "要確認 なし" : _checkIndex >= 0 ? $"要確認 {_checkIndex + 1}/{n}" : $"要確認 {n} 本";
        CheckLabel.Foreground = n == 0 ? CheckNone : CheckSome;
        CheckPrev.IsEnabled = CheckNext.IsEnabled = n > 0;
    }

    private void CheckPrev_Click(object sender, RoutedEventArgs e) => StepCheck(-1);
    private void CheckNext_Click(object sender, RoutedEventArgs e) => StepCheck(+1);

    /// <summary>次（前）の要確認の梁へ移動する（図の左上から右下への順）。</summary>
    internal void StepCheck(int step)
    {
        var list = _rows.Where(r => r.NeedsCheck).OrderByDescending(r => Math.Round(CenterOf(r.Beam).Y, 3)).ThenBy(r => CenterOf(r.Beam).X).ToList();
        if (list.Count == 0) return;
        _checkIndex = _checkIndex < 0 || _checkIndex >= list.Count ? (step < 0 ? list.Count - 1 : 0) : (_checkIndex + step + list.Count) % list.Count;
        var row = list[_checkIndex];
        GoTo(new[] { row });
        UpdateCheckLabel();
        Ui.Status($"要確認 {_checkIndex + 1}/{list.Count}：梁 {row.Code}　{row.State}");
    }

    // ------------------------------------------------------------------ 範囲選択（工区をまとめて設定）
    //
    // 工区は図面の一定の範囲ごとに決まるので、範囲で梁をまとめて選ぶ。
    // ・範囲選択のとき、左ドラッグ＝矩形で選択（図は動かさない。ホイールの拡大縮小・中ボタンの移動は使える）
    // ・梁の中心点が矩形の中にあれば選択。Shift＝追加、Ctrl＝選択から外す、修飾キーなし＝置き換え
    // ・Shift＋クリック＝その梁 1 本を選択に追加／選択から外す
    // ・Enter＝工区の設定、Esc＝選択解除（選択が無ければ範囲選択を終える）

    private bool _rangeMode, _rangeDragging;
    private Point _rangeStart, _rangeEnd;   // 図面の座標
    private readonly HashSet<Beam> _range = new(ReferenceEqualityComparer.Instance);
    private const double DragThreshold = 4; // px。これより小さい矩形はクリック扱い

    private void Range_Click(object sender, RoutedEventArgs e) => SetRangeMode(RangeButton.IsChecked == true);

    private void SetRangeMode(bool on)
    {
        _rangeMode = on;
        _rangeDragging = false;
        if (!on) _range.Clear();
        if (RangeButton.IsChecked != on) RangeButton.IsChecked = on;
        Canvas.Cursor = on ? Cursors.Cross : null;
        if (on) Canvas.Focus(); // Enter / Esc を受けるため
        else Beams.Focus();
        Canvas.InvalidateVisual();
        Ui.Status(on ? "範囲選択：ドラッグで範囲を囲んで梁を選び、Enter で工区を設定します。" : "");
    }

    private void Canvas_MouseMove(object? sender, WorldMouseEventArgs e)
    {
        if (!_rangeDragging || !e.Handled) return;
        _rangeEnd = e.World;
        Canvas.InvalidateVisual();
    }

    private void Canvas_MouseUp(object? sender, WorldMouseEventArgs e)
    {
        if (!_rangeDragging) return;
        _rangeDragging = false;
        _rangeEnd = e.World;
        Point a = Canvas.ToScreen(_rangeStart.X, _rangeStart.Y), b = Canvas.ToScreen(_rangeEnd.X, _rangeEnd.Y);
        var mods = Keyboard.Modifiers;
        if (Math.Abs(a.X - b.X) > DragThreshold || Math.Abs(a.Y - b.Y) > DragThreshold) ApplyRange(new Rect(_rangeStart, _rangeEnd), mods);
        else if (mods.HasFlag(ModifierKeys.Shift)) ToggleBeamAt(_rangeEnd);
        RangeChanged();
    }

    private static Point CenterOf(Beam b) => new(
        (b.TopLeft.X + b.TopRight.X + b.BottomRight.X + b.BottomLeft.X) / 4, (b.TopLeft.Y + b.TopRight.Y + b.BottomRight.Y + b.BottomLeft.Y) / 4);

    /// <summary>矩形（図面の座標）の中に中心点が入る梁を選ぶ。</summary>
    private void ApplyRange(Rect world, ModifierKeys mods)
    {
        var hits = _rows.Select(r => r.Beam).Where(b => world.Contains(CenterOf(b))).ToList();
        if (mods.HasFlag(ModifierKeys.Control))
        {
            foreach (var b in hits) _range.Remove(b);
        }
        else
        {
            if (!mods.HasFlag(ModifierKeys.Shift)) _range.Clear();
            foreach (var b in hits) _range.Add(b);
        }
    }

    /// <summary>クリックした位置の梁を、選択に入っていれば外し、入っていなければ追加する。</summary>
    private void ToggleBeamAt(Point world)
    {
        var hit = _rows.Where(r => Contains(r.Beam, world)).OrderBy(r => r.Beam.Width * r.Beam.Height).FirstOrDefault()?.Beam;
        if (hit == null) return;
        if (!_range.Remove(hit)) _range.Add(hit);
    }

    /// <summary>範囲選択にして、矩形（図面の座標）で梁を選ぶ（動作確認用。画面のドラッグと同じ処理）。</summary>
    internal int SelectRange(Rect world, ModifierKeys mods = ModifierKeys.None)
    {
        if (!_rangeMode) SetRangeMode(true);
        ApplyRange(world, mods);
        RangeChanged();
        return _range.Count;
    }

    private void RangeChanged()
    {
        Canvas.InvalidateVisual();
        Ui.Status(_range.Count > 0 ? $"範囲選択：{_range.Count} 本　Enter で工区設定" : "範囲選択：なし");
    }

    private void Canvas_KeyDown(object sender, KeyEventArgs e)
    {
        if (!_rangeMode) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            e.Handled = true;
            if (_range.Count > 0) Ui.Run(SetRangeZoneAsync);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_rangeDragging) { _rangeDragging = false; Canvas.InvalidateVisual(); }
            else if (_range.Count > 0) { _range.Clear(); RangeChanged(); }
            else SetRangeMode(false);
        }
    }

    /// <summary>「未設定に戻す」を選んだときの値</summary>
    private const string ZoneUnset = "";

    /// <summary>範囲選択で選んだ梁の工区をまとめて設定する（1 回で保存する）。</summary>
    private async Task SetRangeZoneAsync()
    {
        var beams = _range.OrderBy(b => b.Code, StringComparer.Ordinal).ToList();
        if (beams.Count == 0) return;
        var items = Enumerable.Range('A', 26).Select(c => (((char)c).ToString(), ((char)c).ToString())).ToList();
        items.Add(("（未設定に戻す）", ZoneUnset));
        // 初期値：選んだ梁で一番多い工区（無ければ A）
        string current = beams.Where(b => !string.IsNullOrEmpty(b.Zone)).GroupBy(b => b.Zone).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "A";
        if (items.All(i => i.Item2 != current)) items.Insert(0, (current, current)); // A～Z 以外が入っている図面
        var zone = Ui.Choose("工区を設定", $"選択した梁 {beams.Count} 本の工区を設定", items, current);
        Canvas.Focus();
        if (zone == null) return; // キャンセル

        int overwritten = beams.Count(b => !string.IsNullOrEmpty(b.Zone) && b.Zone != zone);
        await Services.Store.SetBeamsZoneAsync(beams.Select(b => b.Id), zone);
        foreach (var b in beams) b.Zone = zone;
        foreach (var r in _rows.Where(r => _range.Contains(r.Beam))) r.RaiseAll();
        string name = zone == ZoneUnset ? "未設定" : $"「{zone}」";
        await Services.Store.LogAsync("梁", $"{_project.ProjectName} / {_model?.FloorName}: 梁 {beams.Count} 本の工区を{name}に設定", _floorId);

        _range.Clear();
        SetShow(_show | Show.Zone); // 設定した結果が図で見えるように
        Ui.Status($"梁 {beams.Count} 本の工区を{name}に設定しました。" + (overwritten > 0 ? $"（うち {overwritten} 本は別の工区から変更）" : ""));
    }

    // ---- 描画

    private static readonly Color RangeColor = Color.FromRgb(0, 170, 120);
    private static readonly Brush RangeFill = Fill(Color.FromArgb(110, 0, 230, 160));
    private static readonly Pen RangePen = Stroke(RangeColor, 2.5);
    private static readonly Brush RangeBoxFill = Fill(Color.FromArgb(40, 0, 230, 160));
    private static readonly Pen RangeBoxPen = Stroke(RangeColor, 1.5, dash: true);
    private static readonly Brush CardBack = Fill(Color.FromArgb(225, 30, 30, 30));
    private static readonly Brush RangeText = Fill(Color.FromRgb(0, 230, 160));
    private static readonly Typeface UiFace = new("Meiryo UI");
    private static readonly Typeface UiBold = new(new FontFamily("Meiryo UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static Brush Fill(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen Stroke(Color c, double width, bool dash = false)
    {
        var p = new Pen(Fill(c), width);
        if (dash) p.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        p.Freeze();
        return p;
    }

    private static StreamGeometry Outline(Beam b, Func<double, double, Point> toScreen)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(toScreen(b.TopLeft.X, b.TopLeft.Y), true, true);
            ctx.LineTo(toScreen(b.TopRight.X, b.TopRight.Y), true, false);
            ctx.LineTo(toScreen(b.BottomRight.X, b.BottomRight.Y), true, false);
            ctx.LineTo(toScreen(b.BottomLeft.X, b.BottomLeft.Y), true, false);
        }
        g.Freeze();
        return g;
    }

    private FormattedText Text(string text, Brush brush, bool bold = false) =>
        new(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? UiBold : UiFace, 13, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>選択中の梁の強調、ドラッグ中の矩形、操作の案内。</summary>
    private void DrawRange(DrawingContext dc, Func<double, double, Point> toScreen)
    {
        if (!_rangeMode) return;
        foreach (var b in _range) dc.DrawGeometry(RangeFill, RangePen, Outline(b, toScreen));
        if (_rangeDragging)
            dc.DrawRectangle(RangeBoxFill, RangeBoxPen, new Rect(toScreen(_rangeStart.X, _rangeStart.Y), toScreen(_rangeEnd.X, _rangeEnd.Y)));
        int n = _range.Count;
        var ft = Text(n > 0
            ? $"範囲選択　選択中 {n} 本　Enter：工区設定　Esc：解除　ドラッグ＋Shift：追加／Ctrl：除外　Shift＋クリック：1 本切替"
            : "範囲選択　ドラッグで範囲を囲む（梁の中心が入れば選択）　Shift＋クリック：1 本追加　Esc：終了", RangeText, bold: true);
        ft.MaxTextWidth = Math.Max(120, Canvas.ActualWidth - 40);
        dc.DrawRectangle(CardBack, RangePen, new Rect(10, 10, ft.Width + 16, ft.Height + 8));
        dc.DrawText(ft, new Point(18, 14));
    }

    // ------------------------------------------------------------------ 工区の色

    /// <summary>工区の色。隣り合う文字は色相が大きく離れるように並べてある（A～Z）。</summary>
    private static readonly Color[] ZonePalette =
    {
        Color.FromRgb(230, 25, 75), Color.FromRgb(0, 130, 255), Color.FromRgb(255, 225, 25), Color.FromRgb(60, 180, 75), Color.FromRgb(245, 130, 48),
        Color.FromRgb(170, 90, 255), Color.FromRgb(70, 240, 240), Color.FromRgb(240, 50, 230), Color.FromRgb(190, 240, 60), Color.FromRgb(250, 160, 190),
        Color.FromRgb(0, 160, 140), Color.FromRgb(200, 170, 255), Color.FromRgb(170, 110, 40), Color.FromRgb(255, 235, 160), Color.FromRgb(170, 30, 60),
        Color.FromRgb(130, 255, 190), Color.FromRgb(150, 150, 0), Color.FromRgb(255, 200, 150), Color.FromRgb(90, 120, 255), Color.FromRgb(255, 110, 0),
        Color.FromRgb(0, 255, 120), Color.FromRgb(200, 0, 120), Color.FromRgb(140, 200, 255), Color.FromRgb(210, 180, 60), Color.FromRgb(255, 140, 220),
        Color.FromRgb(100, 200, 100),
    };
    private static readonly Dictionary<string, (Brush Fill, Pen Pen, Brush Chip)> ZoneBrushes = new();

    private static (Brush Fill, Pen Pen, Brush Chip) ZoneBrush(string zone)
    {
        if (ZoneBrushes.TryGetValue(zone, out var hit)) return hit;
        int i = char.ToUpperInvariant(zone[0]) - 'A';
        var c = i >= 0 && i < ZonePalette.Length ? ZonePalette[i] : ZonePalette[Math.Abs(zone.GetHashCode() % ZonePalette.Length)];
        return ZoneBrushes[zone] = (Fill(Color.FromArgb(150, c.R, c.G, c.B)), Stroke(c, 1.5), Fill(c));
    }

    private void DrawZoneColors(DrawingContext dc, Func<double, double, Point> toScreen)
    {
        foreach (var b in _rows.Select(r => r.Beam))
        {
            if (string.IsNullOrEmpty(b.Zone)) continue;
            var (fill, pen, _) = ZoneBrush(b.Zone);
            dc.DrawGeometry(fill, pen, Outline(b, toScreen));
        }
    }

    /// <summary>使っている工区だけ、色と本数を右上に表示する。</summary>
    private void DrawZoneLegend(DrawingContext dc)
    {
        var used = _rows.GroupBy(r => r.Beam.Zone ?? "").OrderBy(g => g.Key == "" ? "~" : g.Key, StringComparer.Ordinal).ToList();
        if (used.Count == 0) return;
        var title = Text("工区", Brushes.White, bold: true);
        var lines = used.Select(g => (g.Key, Label: Text($"{(g.Key == "" ? "未設定" : g.Key)}　{g.Count()}本", Brushes.White))).ToList();
        double rowH = title.Height + 3, box = rowH - 7;
        double w = lines.Max(l => l.Label.Width) + box + 28, h = 10 + rowH * (lines.Count + 1);
        double x = Math.Max(4, Canvas.ActualWidth - w - 12), y = _rangeMode ? 52 : 12;
        dc.DrawRectangle(CardBack, null, new Rect(x, y, w, h));
        dc.DrawText(title, new Point(x + 8, y + 5));
        double ty = y + 5 + rowH;
        foreach (var (key, label) in lines)
        {
            dc.DrawRectangle(key == "" ? Brushes.White : ZoneBrush(key).Chip, null, new Rect(x + 8, ty + 3, box, box));
            dc.DrawText(label, new Point(x + 8 + box + 8, ty));
            ty += rowH;
        }
    }

    // ------------------------------------------------------------------ 梁

    private void Beams_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridCell>(d) is { IsEditing: true }) return;
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null) return;
        if (Beams.SelectedItem is BeamRow row && Beams.CurrentColumn?.DisplayIndex is not (0 or 5 or 6)) OpenBeam(row);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void OpenBeam_Click(object sender, RoutedEventArgs e)
    {
        if (Beams.SelectedItem is BeamRow row) OpenBeam(row);
        else Ui.Warn("梁を選択してください。");
    }

    private void OpenBeam(BeamRow row)
    {
        if (_model == null) return;
        var order = (Beams.ItemsSource as List<BeamRow> ?? _rows).Select(r => r.Beam).ToList();
        Services.Shell.Push(new BeamPage(_project, _model, order, row.Beam), BeamPage.TitleOf(_project, _model, row.Beam));
    }

    private void Zone_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var rows = Beams.SelectedItems.Cast<BeamRow>().ToList();
        if (rows.Count == 0) { Ui.Warn("梁を選択してください（Ctrl / Shift で複数選択できます）。"); return; }
        var zone = Ui.Prompt("工区を設定", $"選択した {rows.Count} 本の梁の工区（空欄で解除）", rows[0].Beam.Zone);
        if (zone == null) return;
        await Services.Store.SetBeamsZoneAsync(rows.Select(r => r.Beam.Id), zone);
        foreach (var r in rows) { r.Beam.Zone = zone; r.RaiseAll(); }
        Canvas.InvalidateVisual();
        Ui.Status($"{rows.Count} 本の梁の工区を「{zone}」にしました。");
    });

    private void DeleteBeam_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var rows = Beams.SelectedItems.Cast<BeamRow>().ToList();
        if (rows.Count == 0) { Ui.Warn("梁を選択してください。"); return; }
        if (!Ui.Confirm($"選択した {rows.Count} 本の梁（{string.Join(", ", rows.Take(5).Select(r => r.Code))}{(rows.Count > 5 ? " …" : "")}）を削除します。よろしいですか？", "梁の削除")) return;
        foreach (var r in rows) await Services.Store.DeleteBeamAsync(r.Beam.Id);
        await Services.Store.LogAsync("梁", $"{_project.ProjectName} / {_model?.FloorName}: 梁を {rows.Count} 本削除", _floorId);
        await RefreshAsync();
    });

    // ------------------------------------------------------------------ 出力

    private void BeamJww_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (_model == null) return;
        var dir = await ExportService.BeamSheetsAsync(_project, _model);
        if (dir != null) Ui.Open(dir);
    });

    private void SheetJww_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (_model == null) return;
        if (Sheet == FloorSheet.Braces && _model.Braces.Count == 0) { Ui.Warn("この階には連結（ブレース）がありません。"); return; }
        var path = await ExportService.FloorSheetAsync(_project, _model, Sheet);
        if (path != null) Ui.Reveal(path);
    });

    private void Csv_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (_model == null) return;
        var path = await ExportService.CsvAsync(_project, _model, _floorId);
        if (path != null) Ui.Reveal(path);
    });

    private void BraceExcel_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var path = await ExportService.BraceExcelAsync(_project, _floorId);
        if (path != null) Ui.Reveal(path);
    });
}
