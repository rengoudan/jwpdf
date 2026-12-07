using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using JwSteel.Core;
using JwSteel.Core.Output;
using JwSteel.Core.Storage;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public sealed class ProjectRow
{
    public ProjectSummary Summary { get; }
    public ProjectRow(ProjectSummary s) => Summary = s;
    public Project Project => Summary.Project;
    public string Name => Project.ProjectName;
    public string Status => Labels.Of(Project.Status) + (Summary.NeedCheckFloors > 0 ? $"（要確認 {Summary.NeedCheckFloors}）" : "");
    public string Customer => Summary.CustomerName;
    public int FloorQuantity => Project.FloorQuantity;
    public int Parsed => Summary.ParsedFloors;
    public int Beams => Summary.Beams;
    public int KPillars => Summary.KPillars;
    public int SinglePillars => Summary.SinglePillars;
    public int B => Summary.BCount;
    public int BG => Summary.BGCount;
    public string Address => Project.SiteAddress;
    public string Created => Project.CreatedAt.ToString("yyyy/MM/dd");
}

public sealed class FloorRow
{
    public FloorRecord Floor { get; }
    private readonly FloorCheck? _check;
    private readonly string? _folder;
    public FloorRow(FloorRecord f, FloorCheck? check, string? projectFolder) { Floor = f; _check = check; _folder = projectFolder; }
    public string Name => Floor.FloorName;
    public bool NeedsCheck => _check?.NeedsCheck == true;
    public string State => NeedsCheck ? "要確認：" + _check!.Reason : "解析済";
    public string Output
    {
        get
        {
            if (_folder == null) return "－";
            var kinds = new List<string>();
            if (WorkFolder.HasFiles(WorkFolder.FloorDir(_folder, Name, OutputKind.Jww))) kinds.Add("JWW");
            if (WorkFolder.HasFiles(WorkFolder.FloorDir(_folder, Name, OutputKind.Csv))) kinds.Add("CSV");
            if (WorkFolder.HasFiles(WorkFolder.FloorDir(_folder, Name, OutputKind.Excel))) kinds.Add("Excel");
            return kinds.Count == 0 ? "未出力" : string.Join("・", kinds);
        }
    }
    public string Scale => "1/" + Floor.Scale.ToString("0.#");
    public string Material => Floor.DefaultMaterialName ?? "";
    public string Brace => Floor.BraceKind.ToString();
    public string Strategy => Floor.MinimalStrategy ? "最小" : "標準";
    public int Beams => Floor.BeamCount;
    public int Horizontal => Floor.HorizontalBeamCount;
    public int Vertical => Floor.VerticalBeamCount;
    public int KPillars => Floor.KPillarCount;
    public int SinglePillars => Floor.SinglePillarCount;
    public int B => Floor.BCount;
    public int BG => Floor.BGCount;
    public int Exports => Floor.ExportCount;
}

public partial class ProjectsPage : UserControl, IRefreshable
{
    private List<ProjectRow> _all = new();
    private string? _selectedId;

    public ProjectsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Ui.Run(RefreshAsync);
    }

    private ProjectRow? Current => Projects.SelectedItem as ProjectRow;
    private FloorRow? CurrentFloor => Floors.SelectedItem as FloorRow;

    public async Task RefreshAsync()
    {
        _selectedId = Current?.Project.Id ?? _selectedId;
        _all = (await Services.Store.GetProjectsAsync()).Select(s => new ProjectRow(s)).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string key = Search.Text.Trim();
        var rows = key.Length == 0 ? _all : _all.Where(r => r.Name.Contains(key, StringComparison.OrdinalIgnoreCase) || r.Customer.Contains(key, StringComparison.OrdinalIgnoreCase)).ToList();
        Projects.ItemsSource = rows;
        Projects.SelectedItem = rows.FirstOrDefault(r => r.Project.Id == _selectedId) ?? rows.FirstOrDefault();
        if (Projects.SelectedItem == null) Ui.Run(LoadFloorsAsync);
    }

    private async Task LoadFloorsAsync()
    {
        var row = Current;
        if (row == null) { Floors.ItemsSource = null; FloorTitle.Text = "階"; return; }
        string? keep = CurrentFloor?.Floor.Id;
        var floors = await Services.Store.GetFloorsAsync(row.Project.Id);
        var checks = (await Services.Store.GetFloorChecksAsync()).ToDictionary(c => c.FloorId);
        string? folder = string.IsNullOrWhiteSpace(row.Project.WorkFolder)
            ? WorkFolder.DefaultFor(Services.Config.Ui.ExportRoot, row.Project.ProjectName) : row.Project.WorkFolder;
        var rows = floors.Select(f => new FloorRow(f, checks.GetValueOrDefault(f.Id), folder)).ToList();
        Floors.ItemsSource = rows;
        Floors.SelectedItem = rows.FirstOrDefault(r => r.Floor.Id == keep) ?? rows.FirstOrDefault();
        FloorTitle.Text = $"{row.Name} の階（{floors.Count}/{row.FloorQuantity}）";
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void Projects_SelectionChanged(object sender, SelectionChangedEventArgs e) => Ui.Run(LoadFloorsAsync);

    private bool NeedProject(out Project project)
    {
        project = Current?.Project!;
        if (project != null) return true;
        Ui.Warn("工事を選択してください。");
        return false;
    }

    private bool NeedFloor(out Project project, out FloorRecord floor)
    {
        floor = CurrentFloor?.Floor!;
        if (!NeedProject(out project)) return false;
        if (floor != null) return true;
        Ui.Warn("階を選択してください。");
        return false;
    }

    // ------------------------------------------------------------------ 工事

    private void AddProject_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var w = new ProjectEditWindow(null, await Services.Store.GetCustomersAsync()) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true) return;
        await Services.Store.SaveProjectAsync(w.Project);
        await Services.Store.LogAsync("工事", "追加: " + w.Project.ProjectName, w.Project.Id);
        _selectedId = w.Project.Id;
        Projects.SelectedItem = null;
        await RefreshAsync();
    });

    private void EditProject_Click(object sender, RoutedEventArgs e) => Ui.Run(EditAsync);
    private void Projects_DoubleClick(object sender, MouseButtonEventArgs e) { if (Current != null) Ui.Run(EditAsync); }

    private async Task EditAsync()
    {
        if (!NeedProject(out var project)) return;
        var w = new ProjectEditWindow(project, await Services.Store.GetCustomersAsync()) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true) return;
        await Services.Store.SaveProjectAsync(w.Project);
        await RefreshAsync();
    }

    private void DeleteProject_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        if (!Ui.Confirm($"工事「{project.ProjectName}」と、その階・梁・予算をすべて削除します。元に戻せません。よろしいですか？", "工事の削除")) return;
        await Services.Store.DeleteProjectAsync(project.Id);
        await Services.Store.LogAsync("工事", "削除: " + project.ProjectName);
        await RefreshAsync();
    });

    private void Import_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        var blocked = await Services.Store.CheckImportAsync(project.Id);
        if (blocked != null) { Ui.Warn(blocked); return; }
        var files = Ui.PickJww(true);
        if (files.Length == 0) return;
        var settings = await Services.Store.GetSettingsAsync(project.CustomerId);
        var w = new ImportWindow(project, files, settings) { Owner = Window.GetWindow(this) };
        w.ShowDialog();
        await RefreshAsync();
        await LoadFloorsAsync();
    });

    private void ExportAll_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        var root = await ExportService.AllAsync(project);
        if (root == null) return;
        await LoadFloorsAsync();
        if (Ui.Confirm("一括出力が終わりました。フォルダを開きますか？\n" + root, "一括出力")) Ui.Open(root);
    });

    private void BeamList_Click(object sender, RoutedEventArgs e)
    {
        if (NeedProject(out var project)) Services.Shell.Push(new BeamListPage(project), "梁統計 － " + project.ProjectName);
    }

    private void Unify_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        if (!Ui.Confirm("工事全体で、同じ加工の梁が同じ番号になるように梁番号を付け直します。よろしいですか？", "梁番号の一括付け直し")) return;
        int n = await Services.Store.UnifyBeamCodesAsync(project.Id);
        await Services.Store.LogAsync("工事", $"梁番号の付け直し: {project.ProjectName}（{n} 本）", project.Id);
        Ui.Info(n == 0 ? "番号の変わった梁はありません。" : $"{n} 本の梁番号を付け直しました。");
    });

    private void FloorQuantity_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        var text = Ui.Prompt("階数を変更", $"工事「{project.ProjectName}」の階数", project.FloorQuantity.ToString());
        if (text == null) return;
        if (!int.TryParse(text, out int n) || n < 1) { Ui.Warn("1 以上の整数を入力してください。"); return; }
        try { await Services.Store.ChangeFloorQuantityAsync(project.Id, n); }
        catch (InvalidOperationException ex) { Ui.Warn(ex.Message); return; }
        await RefreshAsync();
    });

    private void View3D_Click(object sender, RoutedEventArgs e)
    {
        if (NeedProject(out var project)) Services.Shell.Push(new View3DPage(project), "3D 表示 － " + project.ProjectName);
    }

    private void WorkFolder_Click(object sender, RoutedEventArgs e)
    {
        WorkFolderButton.ContextMenu.PlacementTarget = WorkFolderButton;
        WorkFolderButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        WorkFolderButton.ContextMenu.IsOpen = true;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!NeedProject(out var project)) return;
        var root = ExportService.ProjectFolder(project);
        if (root == null) return;
        Directory.CreateDirectory(root);
        Ui.Open(root);
    }

    private void SetFolder_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        var folder = Ui.PickFolder("工事の作業フォルダを選択", project.WorkFolder);
        if (folder == null) return;
        await Services.Store.SetWorkFolderAsync(project.Id, folder);
        await RefreshAsync();
    });

    private void ResetFolder_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedProject(out var project)) return;
        await Services.Store.SetWorkFolderAsync(project.Id, "");
        await RefreshAsync();
        Ui.Status("作業フォルダを既定（出力フォルダ\\工事名）に戻しました。");
    });

    // ------------------------------------------------------------------ 階

    private void OpenFloor_Click(object sender, RoutedEventArgs e) => OpenFloor(false);
    private void OpenCheck_Click(object sender, RoutedEventArgs e) => OpenFloor(true);
    private void Floors_DoubleClick(object sender, MouseButtonEventArgs e) { if (CurrentFloor != null) OpenFloor(false); }

    private void OpenFloor(bool onlyCheck)
    {
        if (!NeedFloor(out var project, out var floor)) return;
        Services.Shell.Push(new FloorPage(project, floor.Id, onlyCheck), $"{project.ProjectName} － {floor.FloorName}");
    }

    private void Export(Func<Project, FloorRecord, Core.Model.FloorModel, Task<string?>> action, bool reveal = true) => Ui.Run(async () =>
    {
        if (!NeedFloor(out var project, out var floor)) return;
        var model = await ExportService.LoadModelAsync(project, floor.Id);
        if (model == null) return;
        var path = await action(project, floor, model);
        if (path == null) return;
        await LoadFloorsAsync();
        if (reveal) { if (File.Exists(path)) Ui.Reveal(path); else Ui.Open(path); }
    });

    private void BeamJww_Click(object sender, RoutedEventArgs e) => Export((p, _, m) => ExportService.BeamSheetsAsync(p, m));
    private void TopJww_Click(object sender, RoutedEventArgs e) => Export((p, _, m) => ExportService.FloorSheetAsync(p, m, FloorSheet.TopHoles));
    private void BottomJww_Click(object sender, RoutedEventArgs e) => Export((p, _, m) => ExportService.FloorSheetAsync(p, m, FloorSheet.BottomHoles));
    private void Csv_Click(object sender, RoutedEventArgs e) => Export((p, f, m) => ExportService.CsvAsync(p, m, f.Id));

    private void BraceJww_Click(object sender, RoutedEventArgs e) => Export(async (p, _, m) =>
    {
        if (m.Braces.Count == 0) { Ui.Warn("この階には連結（ブレース）がありません。"); return null; }
        return await ExportService.FloorSheetAsync(p, m, FloorSheet.Braces);
    });

    private void BraceExcel_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedFloor(out var project, out var floor)) return;
        var path = await ExportService.BraceExcelAsync(project, floor.Id);
        if (path == null) return;
        await LoadFloorsAsync();
        Ui.Reveal(path);
    });

    private void OpenFloorFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!NeedFloor(out var project, out var floor)) return;
        var root = ExportService.ProjectFolder(project);
        if (root == null) return;
        string dir = Path.Combine(root, WorkFolder.SafeName(floor.FloorName));
        if (!Directory.Exists(dir)) { Ui.Warn("この階はまだ出力されていません。"); return; }
        Ui.Open(dir);
    }

    private void RenameFloor_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedFloor(out _, out var floor)) return;
        var name = Ui.Prompt("階の名前", "階の名前（出力フォルダ・CSV の名前に使います）", floor.FloorName);
        if (string.IsNullOrWhiteSpace(name) || name == floor.FloorName) return;
        await Services.Store.RenameFloorAsync(floor.Id, name);
        await LoadFloorsAsync();
    });

    private void DeleteFloor_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (!NeedFloor(out var project, out var floor)) return;
        if (!Ui.Confirm($"階「{floor.FloorName}」の解析結果（梁・穴・手動の調整を含む）を削除します。よろしいですか？", "階の削除")) return;
        await Services.Store.DeleteFloorAsync(floor.Id);
        await Services.Store.LogAsync("工事", $"階を削除: {project.ProjectName} / {floor.FloorName}");
        await RefreshAsync();
        await LoadFloorsAsync();
    });
}
