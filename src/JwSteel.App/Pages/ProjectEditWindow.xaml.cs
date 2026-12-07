using System.Windows;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public partial class ProjectEditWindow : Wpf.Ui.Controls.FluentWindow
{
    public Project Project { get; }

    public ProjectEditWindow(Project? project, List<Customer> customers)
    {
        InitializeComponent();
        Project = project ?? new Project();
        Title = project == null ? "工事を追加" : "工事を編集";
        NameBox.Text = Project.ProjectName;
        AddressBox.Text = Project.SiteAddress;
        FloorsBox.Text = Project.FloorQuantity.ToString();
        FolderBox.Text = Project.WorkFolder;
        CustomerBox.ItemsSource = customers;
        CustomerBox.SelectedItem = customers.FirstOrDefault(c => c.Id == Project.CustomerId);
        Loaded += (_, _) => NameBox.Focus();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = Ui.PickFolder("工事の作業フォルダを選択", FolderBox.Text);
        if (folder != null) FolderBox.Text = folder;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { Ui.Warn("工事名を入力してください。"); return; }
        if (!int.TryParse(FloorsBox.Text.Trim(), out int floors) || floors < 1) { Ui.Warn("階数は 1 以上の整数で入力してください。"); return; }
        if (CustomerBox.SelectedItem is not Customer customer) { Ui.Warn("顧客を選択してください（顧客の画面で先に登録します）。"); return; }
        Project.ProjectName = NameBox.Text.Trim();
        Project.SiteAddress = AddressBox.Text.Trim();
        Project.FloorQuantity = floors;
        Project.CustomerId = customer.Id;
        Project.WorkFolder = FolderBox.Text.Trim();
        Project.Customer = null;
        DialogResult = true;
    }
}
