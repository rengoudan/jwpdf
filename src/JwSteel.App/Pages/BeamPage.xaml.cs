using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JwSteel.App.Controls;
using JwSteel.Core;
using JwSteel.Core.Model;
using JwSteel.Core.Output;
using JwSteel.Core.Storage;
using JwSteel.Data;

namespace JwSteel.App.Pages;

/// <summary>穴の列 1 本（表の 1 行）。値を変えるとページ経由で梁に反映する。</summary>
public sealed class ColumnRow
{
    private readonly BeamPage _page;
    public HoleColumn Column { get; }
    public int No { get; }
    public string Gap { get; }

    public ColumnRow(BeamPage page, HoleColumn column, int no, double? previous)
    {
        _page = page;
        Column = column;
        No = no;
        Gap = previous == null ? "" : Math.Round(column.FromStart - previous.Value, 1).ToString("0.#", CultureInfo.InvariantCulture);
    }

    public double FromStart
    {
        get => Column.FromStart;
        set { if (Math.Abs(value - Column.FromStart) >= 0.05) _page.Defer(() => _page.Move(Column, value)); }
    }

    // 列の Right = 上フランジ、Top = ウェブ、Left = 下フランジ
    public bool TopFlange { get => Column.Right; set { if (value != Column.Right) _page.Defer(() => _page.SetFaces(Column, Column.Left, value, Column.Top)); } }
    public bool Web { get => Column.Top; set { if (value != Column.Top) _page.Defer(() => _page.SetFaces(Column, Column.Left, Column.Right, value)); } }
    public bool BottomFlange { get => Column.Left; set { if (value != Column.Left) _page.Defer(() => _page.SetFaces(Column, value, Column.Right, Column.Top)); } }

    public bool IsManual => Column.Origin == HoleOrigin.Manual;
    public string Origin => Labels.Of(Column.Origin);
    public string State => IsManual ? (Column.Source?.Count == 4 ? "手動（4 穴）" : "手動（2 穴）") : Column.IsAdjusted ? "調整済" : "";
}

public sealed record DeletedRow(ColumnAdjustment Adjustment, string Label);

public partial class BeamPage : UserControl, ICanLeave
{
    private readonly Project _project;
    private readonly FloorModel _model;
    private readonly List<Beam> _order;
    private Beam _beam;
    private BeamDrawing _drawing = null!;
    private bool _dirty, _refreshing;
    // 破棄用の控え
    private List<Hole> _savedHoles = new();
    private List<ColumnAdjustment> _savedAdjustments = new();
    // ドラッグ中
    private HoleColumn? _dragColumn;
    private double _dragX;
    private Point _dragOrigin;
    private bool _dragMoved;

    public static string TitleOf(Project p, FloorModel m, Beam b) => $"{p.ProjectName} － {m.FloorName} － 梁 {b.Code}";

    public BeamPage(Project project, FloorModel model, List<Beam> order, Beam beam)
    {
        InitializeComponent();
        _project = project;
        _model = model;
        _order = order;
        _beam = beam;
        KindBox.ItemsSource = new[] { new Choice<bool>(true, "4 穴（2 列）"), new Choice<bool>(false, "2 穴（1 列）") };
        KindBox.SelectedIndex = 0;
        Canvas.WorldMouseDown += Canvas_Down;
        Canvas.WorldMouseMove += Canvas_Move;
        Canvas.WorldMouseUp += Canvas_Up;
        Canvas.PreviewKeyDown += Canvas_KeyDown;
        Canvas.Overlay = DrawOverlay;
        Load(beam, true);
    }

    private double Scale => _beam.Options.Scale;
    private ColumnRow? Selected => Columns.SelectedItem as ColumnRow;

    private void Load(Beam beam, bool fit)
    {
        _beam = beam;
        _savedHoles = beam.Holes.Select(h => h.Clone()).ToList();
        _savedAdjustments = beam.Adjustments.Select(a => a.Clone()).ToList();
        _dirty = false;
        Rebuild(null, fit);
        var (min, max) = beam.ManualRange();
        RangeText.Text = beam.IsAxisAligned
            ? $"置ける範囲: {min:0.#} ～ {max:0.#} mm（梁の芯の範囲）。4 穴は指定位置の前後 {beam.Options.HolePitch / 2:0.#} mm に 2 列あけます。"
            : "斜めの梁には穴を追加できません。";
        Services.Shell?.SetTitle(TitleOf(_project, _model, beam));
    }

    /// <summary>表のセル編集の途中で表を作り直さないよう、変更は編集が確定した後に実行する。</summary>
    public void Defer(Action action) => Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);

    private void Rebuild(double? select, bool fit = false)
    {
        _refreshing = true;
        _drawing = BeamDrawing.Build(_beam);
        if (fit) Canvas.Source = _drawing.Drawing; else Canvas.Replace(_drawing.Drawing);
        if (Is3D) _view3D!.Show(_beam, fit);
        var rows = new List<ColumnRow>();
        double? prev = null;
        int n = 1;
        foreach (var c in _beam.Columns.OrderBy(c => c.FromStart))
        {
            rows.Add(new ColumnRow(this, c, n++, prev));
            prev = c.FromStart;
        }
        Columns.ItemsSource = rows;
        if (select != null && rows.Count > 0)
        {
            var row = rows.OrderBy(r => Math.Abs(r.Column.FromStart - select.Value)).First();
            Columns.SelectedItem = row;
            Columns.ScrollIntoView(row);
        }
        var deleted = _beam.Adjustments.Where(a => a.Deleted || a.IsOrphan)
            .Select(a => new DeletedRow(a, a.IsOrphan && !a.Deleted
                ? $"対象の列が無くなった調整（元の位置 {a.OriginalFromStart:0.#} mm）"
                : $"削除した列：先端から {a.OriginalFromStart:0.#} mm")).ToList();
        Deleted.ItemsSource = deleted;
        NoDeleted.Visibility = deleted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Info.Text = $"長さ {_beam.Length:0.#}　芯々 {_beam.CoreLength:0.#}　端 {_beam.StartKind}-{_beam.EndKind}　幅 {(int)_beam.WidthClass}　列 {_beam.Columns.Count}" +
                    (_beam.HasManualHole ? "　手動の穴あり" : "") + (_beam.HasAdjustment ? "　調整あり" : "") + (_dirty ? "　● 未保存" : "");
        SaveButton.IsEnabled = _dirty;
        _refreshing = false;
        Canvas.InvalidateVisual();
        if (Is3D) _view3D!.Selected = Selected?.Column;
    }

    // ------------------------------------------------------------------ 3D 表示

    // 3D は初めて「3D 表示」を選んだときに作る。2D 図と同じ梁（未保存の調整を含む）をそのまま立体にする
    private Beam3DView? _view3D;
    private bool Is3D => _view3D != null && View3DToggle.IsChecked == true;

    private void View3D_Click(object sender, RoutedEventArgs e)
    {
        bool show = View3DToggle.IsChecked == true;
        if (show && _view3D == null)
        {
            _view3D = new Beam3DView();
            _view3D.ColumnPicked += column =>
            {
                var row = (Columns.ItemsSource as List<ColumnRow>)?.FirstOrDefault(r => ReferenceEquals(r.Column, column));
                if (row == null) return;
                Columns.SelectedItem = row;
                Columns.ScrollIntoView(row);
            };
            _view3D.PreviewKeyDown += Canvas_KeyDown; // ←→ で移動・Delete で削除は 2D 図と同じ
            ViewHost.Children.Insert(ViewHost.Children.IndexOf(Canvas) + 1, _view3D);
        }
        if (_view3D != null)
        {
            _view3D.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                _view3D.Show(_beam, false);
                _view3D.Selected = Selected?.Column;
                _view3D.Focus();
            }
        }
        Canvas.Visibility = Readout.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        // 図をクリックして穴を追加・列のドラッグは 2D 図の操作
        if (show) { PickToggle.IsChecked = false; _dragColumn = null; }
        PickToggle.IsEnabled = !show;
    }

    private void Changed(double? select)
    {
        _dirty = true;
        Rebuild(select);
    }

    // ------------------------------------------------------------------ 列の操作

    public void Move(HoleColumn column, double newFromStart)
    {
        if (!_beam.Columns.Contains(column)) return;
        newFromStart = Math.Round(newFromStart, 1);
        if (column.Origin == HoleOrigin.Manual && column.Source is { } hole)
        {
            var (min, max) = _beam.ManualRange();
            double center = Math.Clamp(_beam.FromStartOf(hole) + (newFromStart - column.FromStart), min, max);
            double shift = center - _beam.FromStartOf(hole);
            _beam.UpdateManualHole(hole, center, hole.Count == 4, hole.Top, hole.Center, hole.Bottom);
            Changed(column.FromStart + shift);
            return;
        }
        newFromStart = Math.Clamp(newFromStart, 0, Math.Round(_beam.Length, 1));
        _beam.MoveColumn(column, newFromStart);
        Changed(newFromStart);
    }

    public void SetFaces(HoleColumn column, bool bottomFlange, bool topFlange, bool web)
    {
        if (!_beam.Columns.Contains(column)) return;
        if (!bottomFlange && !topFlange && !web)
        {
            if (!Ui.Confirm("すべての面を外すと、この列は削除されます。よろしいですか？")) { Rebuild(column.FromStart); return; }
            Delete(column);
            return;
        }
        if (column.Origin == HoleOrigin.Manual && column.Source is { } hole)
            _beam.UpdateManualHole(hole, _beam.FromStartOf(hole), hole.Count == 4, topFlange, web, bottomFlange);
        else
            _beam.SetColumnFaces(column, bottomFlange, topFlange, web);
        Changed(column.FromStart);
    }

    private void Delete(HoleColumn column)
    {
        if (column.Origin == HoleOrigin.Manual && column.Source is { } hole) _beam.RemoveManualHole(hole);
        else _beam.DeleteColumn(column);
        Changed(column.FromStart);
    }

    private void Nudge(double delta)
    {
        if (Selected is { } row) Move(row.Column, row.Column.FromStart + delta);
        else Ui.Status("列を選択してください。");
    }

    private void Nudge_Click(object sender, RoutedEventArgs e) => Nudge(double.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture));

    private void DeleteColumn_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } row) Delete(row.Column);
        else Ui.Warn("列を選択してください。");
    }

    private void RestoreColumn_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) { Ui.Warn("列を選択してください。"); return; }
        if (row.IsManual) { Ui.Warn("手動で追加した穴には「元」がありません。不要なら削除してください。"); return; }
        if (!row.Column.IsAdjusted) { Ui.Status("この列は調整されていません。"); return; }
        double original = _beam.Adjustments.Find(a => a.Key == row.Column.AdjustmentKey)?.OriginalFromStart ?? row.Column.FromStart;
        _beam.RestoreColumn(row.Column.AdjustmentKey);
        Changed(original);
    }

    private void RestoreDeleted_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not DeletedRow row) return;
        _beam.RestoreColumn(row.Adjustment.Key);
        Changed(row.Adjustment.OriginalFromStart);
    }

    private void ClearAdjustments_Click(object sender, RoutedEventArgs e)
    {
        if (!_beam.HasAdjustment) { Ui.Status("調整はありません。"); return; }
        if (!Ui.Confirm("解析で求めた列への調整（移動・面の変更・削除）をすべて取り消します。手動で追加した穴はそのまま残ります。よろしいですか？")) return;
        _beam.ClearAdjustments();
        Changed(Selected?.Column.FromStart);
    }

    private void Columns_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        Canvas.InvalidateVisual();
        if (Is3D) _view3D!.Selected = Selected?.Column;
    }

    private void Columns_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Selected is not { } row) return;
        if (e.OriginalSource is TextBox) return;
        Delete(row.Column);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ 手動の穴

    private void AddHole_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.TryDouble(PosBox.Text, out double pos)) { Ui.Warn("先端からの距離（mm）を数値で入力してください。"); return; }
        AddHole(pos);
    }

    private void AddHole(double pos)
    {
        if (!_beam.IsAxisAligned) { Ui.Warn("斜めの梁には穴を追加できません。"); return; }
        bool top = AddTop.IsChecked == true, web = AddWeb.IsChecked == true, bottom = AddBottom.IsChecked == true;
        if (!top && !web && !bottom) { Ui.Warn("穴をあける面を 1 つ以上選んでください。"); return; }
        var (min, max) = _beam.ManualRange();
        pos = Math.Round(pos, 1);
        if (pos < min || pos > max) { Ui.Warn($"置ける範囲は {min:0.#} ～ {max:0.#} mm です。"); return; }
        bool four = (KindBox.SelectedItem as Choice<bool>)?.Value ?? true;
        double half = four ? _beam.Options.HolePitch / 2 : 0;
        var near = _beam.Columns.FirstOrDefault(c => Math.Abs(c.FromStart - (pos - half)) < 20 || Math.Abs(c.FromStart - (pos + half)) < 20);
        if (near != null && !Ui.Confirm($"先端から {near.FromStart:0.#} mm に既に列があります（間隔 20mm 未満）。それでも追加しますか？")) return;
        _beam.AddManualHole(pos, four, top, web, bottom);
        PosBox.Text = pos.ToString("0.#", CultureInfo.InvariantCulture);
        Changed(pos - half);
        Ui.Status($"先端から {pos:0.#} mm に手動の穴を追加しました。");
    }

    private void ToggleKind_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsManual: true } row || row.Column.Source is not { } hole) { Ui.Warn("手動で追加した穴の列を選択してください。"); return; }
        double center = _beam.FromStartOf(hole);
        _beam.UpdateManualHole(hole, center, hole.Count != 4, hole.Top, hole.Center, hole.Bottom);
        Changed(center);
    }

    // ------------------------------------------------------------------ 図の上での操作

    private ColumnSpot? SpotAt(Point world)
    {
        double tol = 7 / Canvas.Zoom;
        var (y1, y2) = BandY();
        if (world.Y < y1 - tol * 3 || world.Y > y2 + tol * 3) return null;
        return _drawing.Spots.Where(s => Math.Abs(s.X - world.X) <= tol).OrderBy(s => Math.Abs(s.X - world.X)).FirstOrDefault();
    }

    private (double Min, double Max) BandY()
    {
        double a = _drawing.TopCenterY, b = _drawing.BottomCenterY, f = _drawing.FlangeHalf;
        return (Math.Min(a, b) - f, Math.Max(a, b) + f);
    }

    private void Canvas_Down(object? sender, WorldMouseEventArgs e)
    {
        if (e.Button != MouseButton.Left || !_beam.IsAxisAligned) return;
        if (PickToggle.IsChecked == true)
        {
            PickToggle.IsChecked = false;
            e.Handled = true;
            _dragColumn = null;
            AddHole(Math.Round(e.World.X * Scale, 0));
            return;
        }
        var spot = SpotAt(e.World);
        if (spot == null) return;
        var row = (Columns.ItemsSource as List<ColumnRow>)?.FirstOrDefault(r => ReferenceEquals(r.Column, spot.Column));
        if (row != null) { Columns.SelectedItem = row; Columns.ScrollIntoView(row); }
        _dragColumn = spot.Column;
        _dragX = spot.X;
        _dragOrigin = Canvas.ToScreen(e.World.X, e.World.Y);
        _dragMoved = false;
        e.Handled = true;
    }

    private double Snap(double mm) => Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Math.Round(mm / 5) * 5 : Math.Round(mm, 0);

    private void Canvas_Move(object? sender, WorldMouseEventArgs e)
    {
        double mm = e.World.X * Scale;
        if (e.Handled && _dragColumn != null)
        {
            var p = Canvas.ToScreen(e.World.X, e.World.Y);
            if (Math.Abs(p.X - _dragOrigin.X) > 3) _dragMoved = true;
            if (_dragMoved)
            {
                _dragX = Snap(mm) / Scale;
                Readout.Text = $"移動先：先端から {Snap(mm):0.#} mm（元 {_dragColumn.FromStart:0.#}）";
                Canvas.InvalidateVisual();
            }
            return;
        }
        Readout.Text = mm >= -0.5 && mm <= _beam.Length + 0.5 ? $"先端から {mm:0} mm" : "";
    }

    private void Canvas_Up(object? sender, WorldMouseEventArgs e)
    {
        var column = _dragColumn;
        _dragColumn = null;
        if (column == null) return;
        if (_dragMoved) Move(column, Snap(e.World.X * Scale));
        else Canvas.InvalidateVisual();
    }

    private void Canvas_KeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: Nudge(-step); e.Handled = true; break;
            case Key.Right: Nudge(step); e.Handled = true; break;
            case Key.Delete: if (Selected is { } row) Delete(row.Column); e.Handled = true; break;
            case Key.Escape: PickToggle.IsChecked = false; _dragColumn = null; Canvas.InvalidateVisual(); break;
        }
        if (e.Handled) ((UIElement)sender).Focus();
    }

    private static readonly Pen SelectPen = Make(Color.FromRgb(0xFF, 0x7A, 0x00), 2.2, false);
    private static readonly Pen DragPen = Make(Color.FromRgb(0x1F, 0x6F, 0xEB), 1.6, true);
    private static Pen Make(Color c, double w, bool dash)
    {
        var p = new Pen(new SolidColorBrush(c), w);
        if (dash) p.DashStyle = DashStyles.Dash;
        p.Freeze();
        return p;
    }

    private void DrawOverlay(DrawingContext dc, Func<double, double, Point> toScreen, double zoom)
    {
        if (!_beam.IsAxisAligned || _drawing.Spots.Count == 0) return;
        var (y1, y2) = BandY();
        if (Selected is { } row && _drawing.Spots.FirstOrDefault(s => ReferenceEquals(s.Column, row.Column)) is { } spot)
        {
            var a = toScreen(spot.X, y1);
            var b = toScreen(spot.X, y2);
            dc.DrawLine(SelectPen, new Point(a.X, a.Y + 8), new Point(b.X, b.Y - 8));
            dc.DrawRectangle(null, SelectPen, new Rect(b.X - 9, b.Y - 8, 18, a.Y - b.Y + 16));
        }
        if (_dragColumn != null && _dragMoved)
            dc.DrawLine(DragPen, toScreen(_dragX, y1 - 2 / zoom), toScreen(_dragX, y2 + 2 / zoom));
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        if (Is3D) _view3D!.ResetView(); else Canvas.Fit();
    }

    // ------------------------------------------------------------------ 保存・移動

    private async Task<bool> SaveAsync()
    {
        var record = FloorMapper.ToRecord(_beam);
        await Services.Store.SaveBeamAsync(record);
        await Services.Store.LogAsync("梁", $"{_project.ProjectName} / {_model.FloorName} / {_beam.Code}: 穴を調整（調整 {_beam.Adjustments.Count} 件・手動 {_beam.Holes.Count(h => h.Origin == HoleOrigin.Manual)} 件）", _beam.Id);
        _savedHoles = _beam.Holes.Select(h => h.Clone()).ToList();
        _savedAdjustments = _beam.Adjustments.Select(a => a.Clone()).ToList();
        _dirty = false;
        Rebuild(Selected?.Column.FromStart);
        Ui.Status($"梁 {_beam.Code} を保存しました。加工が変わった場合は、工事の「梁番号の一括付け直し」で番号を整理できます。");
        return true;
    }


    private void Save_Click(object sender, RoutedEventArgs e) => Ui.Run(SaveAsync);

    private void RevertChanges()
    {
        _beam.Holes = _savedHoles.Select(h => { var c = h.Clone(); c.Beam = _beam; return c; }).ToList();
        _beam.Adjustments = _savedAdjustments.Select(a => a.Clone()).ToList();
        _beam.RebuildMachining();
        _dirty = false;
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (!_dirty) { Ui.Status("変更はありません。"); return; }
        if (!Ui.Confirm("保存していない変更を破棄します。よろしいですか？")) return;
        RevertChanges();
        Rebuild(null);
    }

    /// <summary>未保存の変更があれば、保存・破棄・中止を選ばせる。続けてよければ true。</summary>
    private bool ResolveDirty()
    {
        if (!_dirty) return true;
        var r = Dialogs.Ask(Window.GetWindow(this), $"梁 {_beam.Code} に保存していない変更があります。保存しますか？", "確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes)
        {
            try
            {
                Services.Store.SaveBeamAsync(FloorMapper.ToRecord(_beam)).GetAwaiter().GetResult();
                _dirty = false;
            }
            catch (Exception ex) { Ui.Error("保存に失敗しました。", ex); return false; }
        }
        else RevertChanges();
        return true;
    }

    public bool CanLeave() => ResolveDirty();

    private void Go(int step)
    {
        int i = _order.IndexOf(_beam);
        if (i < 0 || _order.Count < 2) return;
        if (!ResolveDirty()) return;
        Load(_order[(i + step + _order.Count) % _order.Count], true);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Go(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Go(1);

    // ------------------------------------------------------------------ 出力

    private void Jww_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var root = ExportService.ProjectFolder(_project);
        if (root == null) return;
        string path = Path.Combine(WorkFolder.BeamDir(root, _model.FloorName), JwwExporter.SafeFileName(_beam.Code + ".jww"));
        var drawing = _drawing.Drawing;
        double scale = _model.Scale;
        await Task.Run(() => JwwExporter.Save(drawing, scale, path));
        Ui.Status("出力しました: " + path);
        Ui.Reveal(path);
    });

    private string BeamCsv()
    {
        bool export = _beam.ExportCsv;
        _beam.ExportCsv = true;
        try { return "CBF V2.0\r\n" + _beam.ToProcessCsv(1, _model.FloorName); }
        finally { _beam.ExportCsv = export; }
    }

    private void CsvPreview_Click(object sender, RoutedEventArgs e)
    {
        var box = new TextBox
        {
            Text = BeamCsv(), IsReadOnly = true, FontFamily = new FontFamily("Consolas, MS Gothic"), FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0),
        };
        var w = Dialogs.Create($"加工 CSV － 梁 {_beam.Code}" + (_dirty ? "（未保存の変更を含む）" : ""), box, Window.GetWindow(this), resizable: true);
        w.Width = 520;
        w.Height = 620;
        w.Show();
    }

    private void Csv_Click(object sender, RoutedEventArgs e)
    {
        var root = ExportService.ProjectFolder(_project);
        string? dir = root == null ? null : WorkFolder.FloorDir(root, _model.FloorName, OutputKind.Csv);
        if (dir != null) Directory.CreateDirectory(dir);
        var path = Ui.SaveFile("梁の加工 CSV", WorkFolder.SafeName($"{_model.FloorName}-{_beam.Code}.csv"), "CSV (*.csv)|*.csv", dir);
        if (path == null) return;
        CsvExporter.Save(BeamCsv(), path);
        Ui.Status("出力しました: " + path);
    }
}
