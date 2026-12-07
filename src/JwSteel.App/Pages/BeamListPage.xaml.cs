using System.Windows;
using System.Windows.Controls;
using JwSteel.Core.Output;
using JwSteel.Data;
using JwSteel.Data.Export;

namespace JwSteel.App.Pages;

public sealed record BeamListView(BeamListRow Row)
{
    public string Floors => string.Join("　", Row.FloorCounts.Select(kv => $"{kv.Key}:{kv.Value}"));
}

public partial class BeamListPage : UserControl
{
    private readonly Project _project;
    private List<BeamListRow> _rows = new();
    private List<string> _floors = new();

    public BeamListPage(Project project)
    {
        InitializeComponent();
        _project = project;
        Loaded += (_, _) => Ui.Run(LoadAsync);
    }

    private async Task LoadAsync()
    {
        var beams = await Services.Store.GetProjectBeamsAsync(_project.Id, true);
        _floors = (await Services.Store.GetFloorsAsync(_project.Id)).Select(f => f.FloorName).ToList();
        _rows = BeamListRow.Build(beams);
        Grid.ItemsSource = _rows.Select(r => new BeamListView(r)).ToList();
        Total.Text = $"{_rows.Count} 種類・{_rows.Sum(r => r.Count)} 本・合計 {_rows.Sum(r => r.TotalMeters):0.###} m";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Ui.Run(LoadAsync);

    private void Excel_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (_rows.Count == 0) { Ui.Warn("梁がありません。"); return; }
        var root = ExportService.ProjectFolder(_project);
        if (root == null) return;
        string path = Path.Combine(root, WorkFolder.SafeName(WorkFolder.BeamListExcelName(_project.ProjectName)));
        await Task.Run(() => ExcelExporter.SaveBeamList(_project.ProjectName, _rows, _floors, path));
        Ui.Status("出力しました: " + path);
        Ui.Reveal(path);
    });

    private void Zone_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var rows = Grid.SelectedItems.Cast<BeamListView>().ToList();
        if (rows.Count == 0) { Ui.Warn("行を選択してください（Ctrl / Shift で複数選択できます）。"); return; }
        var zone = Ui.Prompt("工区を設定", $"選択した {rows.Count} 種類（{rows.Sum(r => r.Row.Count)} 本）の梁の工区（空欄で解除）", rows[0].Row.Zone);
        if (zone == null) return;
        await Services.Store.SetBeamsZoneAsync(rows.SelectMany(r => r.Row.Beams).Select(b => b.Id), zone);
        await LoadAsync();
    });

    private void Unify_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!Ui.Confirm("工事全体で、同じ加工の梁が同じ番号になるように梁番号を付け直します。よろしいですか？")) return;
        int n = await Services.Store.UnifyBeamCodesAsync(_project.Id);
        await LoadAsync();
        Ui.Info(n == 0 ? "番号の変わった梁はありません。" : $"{n} 本の梁番号を付け直しました。");
    });
}
