using System.Windows;
using System.Windows.Controls;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public partial class LogPage : UserControl
{
    public LogPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Ui.Run(LoadAsync);
    }

    private async Task LoadAsync()
    {
        if (Services.Database != null) Operations.ItemsSource = await Services.Store.GetLogsAsync(1000);
        var files = AppLog.Files().Select(f => new Choice<string>(f, Path.GetFileName(f))).ToList();
        FileBox.ItemsSource = files;
        if (files.Count > 0) FileBox.SelectedIndex = 0;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Ui.Run(LoadAsync);

    private void File_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FileBox.SelectedItem is not Choice<string> file) { FileText.Text = ""; return; }
        FileText.Text = string.Join(Environment.NewLine, AppLog.Read(file.Value));
        FileText.ScrollToEnd();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.Open(AppPaths.LogDirectory);
    }
}
