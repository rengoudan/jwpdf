using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using JwSteel.Core;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public sealed record TypeRow(MaterialType Type)
{
    public string Name => Type.Name;
    public string KindName => Labels.Of(Type.Kind);
    public int Count => Type.Materials.Count;
}

public partial class MaterialsPage : UserControl
{
    private ObservableCollection<Material> _materials = new();
    private readonly HashSet<string> _existing = new();

    public MaterialsPage()
    {
        InitializeComponent();
        TypeKind.ItemsSource = new[]
        {
            new Choice<MaterialKind>(MaterialKind.Beam, "梁"), new Choice<MaterialKind>(MaterialKind.Pillar, "柱"), new Choice<MaterialKind>(MaterialKind.Hardware, "金物"),
        };
        TypeKind.SelectedIndex = 0;
        WidthColumn.ItemsSource = new[]
        {
            new Choice<BeamWidthClass?>(null, "－"), new Choice<BeamWidthClass?>(BeamWidthClass.W100, "100"), new Choice<BeamWidthClass?>(BeamWidthClass.W200, "200"),
        };
        Loaded += (_, _) => Ui.Run(() => LoadAsync(null));
    }

    private TypeRow? Current => Types.SelectedItem as TypeRow;

    private async Task LoadAsync(string? selectId)
    {
        selectId ??= Current?.Type.Id;
        var rows = (await Services.Store.GetMaterialTypesAsync()).Select(t => new TypeRow(t)).ToList();
        Types.ItemsSource = rows;
        Types.SelectedItem = rows.FirstOrDefault(r => r.Type.Id == selectId) ?? rows.FirstOrDefault();
        if (Types.SelectedItem == null) ShowMaterials();
    }

    private void Types_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowMaterials();

    private void ShowMaterials()
    {
        var type = Current?.Type;
        _materials = new ObservableCollection<Material>(type?.Materials.OrderBy(m => m.CreatedAt) ?? Enumerable.Empty<Material>());
        _existing.Clear();
        foreach (var m in _materials) _existing.Add(m.Id);
        Materials.ItemsSource = _materials;
        MaterialTitle.Text = type == null ? "材料" : $"{type.Name} の材料";
        if (type == null) return;
        TypeName.Text = type.Name;
        TypeKind.SelectedItem = ((IEnumerable<Choice<MaterialKind>>)TypeKind.ItemsSource).First(c => c.Value == type.Kind);
    }

    private MaterialKind Kind => ((Choice<MaterialKind>)TypeKind.SelectedItem).Value;

    private void AddType_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (string.IsNullOrWhiteSpace(TypeName.Text)) { Ui.Warn("種類の名前を入力してください。"); return; }
        var type = new MaterialType { Name = TypeName.Text.Trim(), Kind = Kind };
        await Services.Store.SaveMaterialTypeAsync(type);
        await LoadAsync(type.Id);
    });

    private void UpdateType_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current == null) { Ui.Warn("種類を選択してください。"); return; }
        if (string.IsNullOrWhiteSpace(TypeName.Text)) { Ui.Warn("種類の名前を入力してください。"); return; }
        await Services.Store.SaveMaterialTypeAsync(new MaterialType { Id = Current.Type.Id, Name = TypeName.Text.Trim(), Kind = Kind });
        await LoadAsync(Current.Type.Id);
    });

    private void DeleteType_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current == null) { Ui.Warn("種類を選択してください。"); return; }
        if (!Ui.Confirm($"種類「{Current.Name}」と、その材料 {Current.Count} 件を削除します。よろしいですか？")) return;
        if (!await Services.Store.DeleteMaterialTypeAsync(Current.Type.Id)) { Ui.Warn("予算で使われている材料があるため削除できません。"); return; }
        await LoadAsync(null);
    });

    private void AddMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (Current == null) { Ui.Warn("先に種類を選択（または追加）してください。"); return; }
        var m = new Material
        {
            TypeId = Current.Type.Id, Kind = Current.Type.Kind, UnitName = Current.Type.Kind == MaterialKind.Beam ? "m" : "個",
            BeamWidth = Current.Type.Kind == MaterialKind.Beam ? BeamWidthClass.W100 : null,
        };
        _materials.Add(m);
        Materials.SelectedItem = m;
        Materials.ScrollIntoView(m);
    }

    private void SaveMaterials_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Current == null) return;
        Materials.CommitEdit(DataGridEditingUnit.Row, true);
        if (_materials.Any(m => string.IsNullOrWhiteSpace(m.Name))) { Ui.Warn("名前の無い行があります。"); return; }
        foreach (var m in _materials)
        {
            m.TypeId = Current.Type.Id;
            m.Kind = Current.Type.Kind;
            m.Name = m.Name.Trim();
            m.GeneralTitle = (m.GeneralTitle ?? "").Trim();
            await Services.Store.SaveMaterialAsync(m);
        }
        Ui.Status($"{Current.Name}: 材料 {_materials.Count} 件を保存しました。");
        await LoadAsync(Current.Type.Id);
    });

    private void DeleteMaterial_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (Materials.SelectedItem is not Material m) { Ui.Warn("行を選択してください。"); return; }
        if (_existing.Contains(m.Id))
        {
            if (!Ui.Confirm($"材料「{m.Name}」を削除します。よろしいですか？")) return;
            if (!await Services.Store.DeleteMaterialAsync(m.Id)) { Ui.Warn("予算で使われているため削除できません。"); return; }
        }
        _materials.Remove(m);
    });
}
