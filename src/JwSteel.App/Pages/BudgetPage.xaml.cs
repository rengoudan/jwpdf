using System.Windows;
using System.Windows.Controls;
using JwSteel.Core;
using JwSteel.Core.Output;
using JwSteel.Data;
using JwSteel.Data.Export;

namespace JwSteel.App.Pages;

public partial class BudgetPage : UserControl
{
    public BudgetPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Ui.Run(() => LoadAsync(null));
    }

    private Budget? Current => Budgets.SelectedItem as Budget;

    private async Task LoadAsync(string? selectId)
    {
        selectId ??= Current?.Id;
        var budgets = await Services.Store.GetBudgetsAsync();
        var projects = await Services.Store.GetProjectsAsync();
        Budgets.ItemsSource = budgets;
        Budgets.SelectedItem = budgets.FirstOrDefault(b => b.Id == selectId) ?? budgets.FirstOrDefault();
        KpiCount.Text = budgets.Count.ToString();
        KpiTotal.Text = budgets.Sum(b => b.Amount).ToString("#,0") + " 円";
        var done = budgets.Select(b => b.ProjectId).ToHashSet();
        KpiPending.Text = projects.Count(p => p.ParsedFloors > 0 && !done.Contains(p.Project.Id)).ToString();
        ShowItems();
    }

    private void Budgets_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowItems();

    private void ShowItems()
    {
        var b = Current;
        Items.ItemsSource = b?.Items.OrderBy(i => i.SortOrder).ToList();
        DetailTitle.Text = b == null ? "明細" : $"{b.ProjectName} の明細（{b.Items.Count} 件・{b.Amount:#,0} 円）";
    }

    private void Create_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var store = Services.Store;
        var budgets = (await store.GetBudgetsAsync()).Select(b => b.ProjectId).ToHashSet();
        var projects = (await store.GetProjectsAsync()).Where(p => p.ParsedFloors > 0 && !budgets.Contains(p.Project.Id)).Select(p => p.Project).ToList();
        if (projects.Count == 0) { Ui.Warn("予算を作成できる工事がありません（解析済みで、まだ予算の無い工事が対象です）。"); return; }
        var materials = await store.GetMaterialsAsync();

        // 工事と、梁の幅ごとの型番を選ぶ小さな画面
        var projectBox = new ComboBox { ItemsSource = projects, DisplayMemberPath = "ProjectName", MinWidth = 320, Margin = new Thickness(0, 4, 0, 12) };
        var modelPanel = new StackPanel();
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Foreground = System.Windows.Media.Brushes.Firebrick, Margin = new Thickness(0, 0, 0, 8) };
        var ok = new Button { Content = "作成", IsDefault = true, MinWidth = 90, Style = (Style)FindResource("Primary") };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 90, Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "工事" });
        root.Children.Add(projectBox);
        root.Children.Add(new TextBlock { Text = "梁の型番（幅ごと）" });
        root.Children.Add(modelPanel);
        root.Children.Add(note);
        root.Children.Add(buttons);
        var w = new Window
        {
            Title = "予算を作成", Content = root, SizeToContent = SizeToContent.WidthAndHeight, Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        var boxes = new Dictionary<BeamWidthClass, ComboBox>();
        List<(Core.Storage.BeamRecord Beam, string FloorName)> beams = new();

        async Task SelectProjectAsync()
        {
            modelPanel.Children.Clear();
            boxes.Clear();
            note.Text = "";
            ok.IsEnabled = false;
            if (projectBox.SelectedItem is not Project p) return;
            beams = await store.GetProjectBeamsAsync(p.Id);
            var candidates = BudgetBuilder.BeamCandidates(beams.Select(b => b.Beam), materials, out var error);
            if (candidates == null) { note.Text = error; return; }
            foreach (var (width, list) in candidates)
            {
                var box = new ComboBox { ItemsSource = list, DisplayMemberPath = "Name", SelectedIndex = 0, MinWidth = 240 };
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
                line.Children.Add(new TextBlock { Text = $"幅 {(int)width} mm（{beams.Count(b => b.Beam.WidthClass == width)} 本）", Width = 140, VerticalAlignment = VerticalAlignment.Center });
                line.Children.Add(box);
                modelPanel.Children.Add(line);
                boxes[width] = box;
            }
            ok.IsEnabled = true;
        }

        projectBox.SelectionChanged += (_, _) => Ui.Run(SelectProjectAsync);
        ok.Click += (_, _) => w.DialogResult = true;
        projectBox.SelectedIndex = 0;
        if (w.ShowDialog() != true || projectBox.SelectedItem is not Project project) return;

        var models = boxes.ToDictionary(kv => kv.Key, kv => (Material)kv.Value.SelectedItem);
        var parts = await store.GetProjectPartsAsync(project.Id);
        var budget = BudgetBuilder.Build(project, beams.Select(b => b.Beam).ToList(), parts.Pillars, parts.LinkParts, materials, models, out var buildError);
        if (budget == null) { Ui.Warn(buildError ?? "予算を作成できませんでした。"); return; }
        await store.AddBudgetAsync(budget);
        await store.SetBeamMaterialsAsync(project.Id, models);
        await store.LogAsync("予算", $"作成: {project.ProjectName}（{budget.Items.Count} 件）", project.Id);
        if (buildError != null) Ui.Warn(buildError);
        await LoadAsync(budget.Id);
    });

    private void Excel_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current is not { } budget) { Ui.Warn("予算を選択してください。"); return; }
        var project = await Services.Store.GetProjectAsync(budget.ProjectId);
        string? folder = project == null ? null : ExportService.ProjectFolder(project);
        if (folder != null) Directory.CreateDirectory(folder);
        var path = Ui.SaveFile("見積書を保存", WorkFolder.SafeName(budget.ProjectName + "見積書.xlsx"), "Excel (*.xlsx)|*.xlsx", folder);
        if (path == null) return;
        await Task.Run(() => ExcelExporter.SaveBudget(budget, path));
        Ui.Status("出力しました: " + path);
        Ui.Reveal(path);
    });

    private void Delete_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current is not { } budget) { Ui.Warn("予算を選択してください。"); return; }
        if (!Ui.Confirm($"「{budget.ProjectName}」の予算を削除します。削除すると、この工事へ図面を取り込めるようになります。よろしいですか？")) return;
        await Services.Store.DeleteBudgetAsync(budget.Id);
        await LoadAsync(null);
    });

    private void AddItem_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current is not { } budget) { Ui.Warn("予算を選択してください。"); return; }
        if (string.IsNullOrWhiteSpace(ItemName.Text)) { Ui.Warn("名称を入力してください。"); return; }
        if (!decimal.TryParse(ItemNumber.Text.Trim(), out var number) || !decimal.TryParse(ItemPrice.Text.Trim(), out var price))
        {
            Ui.Warn("数量と単価は数値で入力してください。");
            return;
        }
        await Services.Store.AddBudgetItemAsync(budget.Id, new BudgetItem
        {
            Name = ItemName.Text.Trim(), ModelParameter = ItemModel.Text.Trim(), UnitName = ItemUnit.Text.Trim(),
            Number = number, UnitPrice = price, Amount = Math.Round(number * price, 0), Origin = BudgetOrigin.Custom,
            Kind = MaterialKind.Hardware, MaterialTypeName = "追加", SortOrder = budget.Items.Count,
        });
        ItemName.Text = ItemModel.Text = ItemNumber.Text = ItemUnit.Text = ItemPrice.Text = "";
        await LoadAsync(budget.Id);
    });

    private void DeleteItem_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current is not { } budget || Items.SelectedItem is not BudgetItem item) { Ui.Warn("明細を選択してください。"); return; }
        if (!Ui.Confirm($"明細「{item.Name}」を削除します。よろしいですか？")) return;
        await Services.Store.DeleteBudgetItemAsync(item.Id);
        await LoadAsync(budget.Id);
    });
}
