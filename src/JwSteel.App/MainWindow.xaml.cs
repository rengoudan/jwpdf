using System.Windows;
using System.Windows.Controls;
using JwSteel.App.Pages;
using JwSteel.Data;

namespace JwSteel.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private sealed record NavItem(string Title, Wpf.Ui.Controls.SymbolRegular Icon, Func<UserControl> Create)
    {
        public override string ToString() => Title;
    }

    private readonly Stack<(UserControl Page, string Title)> _stack = new();
    private bool _ready;

    public MainWindow()
    {
        InitializeComponent();
        var ui = Services.Config.Ui;
        if (ui.WindowWidth >= MinWidth && ui.WindowHeight >= MinHeight) { Width = ui.WindowWidth; Height = ui.WindowHeight; }
        Nav.ItemsSource = new[]
        {
            new NavItem("工事", Wpf.Ui.Controls.SymbolRegular.Building24, () => new ProjectsPage()),
            new NavItem("顧客", Wpf.Ui.Controls.SymbolRegular.People24, () => new CustomersPage()),
            new NavItem("基礎データ", Wpf.Ui.Controls.SymbolRegular.Database24, () => new MaterialsPage()),
            new NavItem("予算", Wpf.Ui.Controls.SymbolRegular.Calculator24, () => new BudgetPage()),
            new NavItem("設定", Wpf.Ui.Controls.SymbolRegular.Settings24, () => new SettingsPage()),
            new NavItem("ログ", Wpf.Ui.Controls.SymbolRegular.DocumentText24, () => new LogPage()),
        };
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal) { ui.WindowWidth = Width; ui.WindowHeight = Height; }
        };
        Updater.Changed += ShowUpdateButton;
        Closed += (_, _) => Updater.Changed -= ShowUpdateButton;
    }

    private void ShowUpdateButton()
    {
        bool ready = Updater.State == UpdateState.Ready;
        UpdateButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (ready) UpdateButton.Content = $"バージョン {Updater.NewVersion} に更新して再起動";
    }

    private void Update_Click(object sender, RoutedEventArgs e) => AskRestartForUpdate();

    /// <summary>ダウンロード済みの版に入れ替えて起動し直す（確認してから）。</summary>
    public static void AskRestartForUpdate()
    {
        if (Updater.State != UpdateState.Ready) return;
        string notes = string.IsNullOrWhiteSpace(Updater.Notes) ? "" : "\n\n更新内容:\n" + Updater.Notes.Trim();
        if (Ui.Confirm($"バージョン {Updater.NewVersion} に更新して、JwSteel を起動し直します。よろしいですか？{notes}", "更新")) Updater.RestartNow();
    }

    /// <summary>起動時：DB につながっていれば工事一覧、だめなら設定画面を出す。</summary>
    public void Start(string? connectError)
    {
        _ready = true;
        RefreshDatabaseText();
        if (connectError == null) { Nav.SelectedIndex = 0; return; }
        Nav.SelectedIndex = 4;
        Ui.Warn("データベースに接続できませんでした。設定を確認してください。\n\n" + connectError);
    }

    public void RefreshDatabaseText() => DbText.Text = Services.Database == null ? "DB 未接続" : Services.Database.Description;

    public void SetStatus(string text) => StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {text}";

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || Nav.SelectedItem is not NavItem item) return;
        if (Services.Database == null && item.Title is not ("設定" or "ログ"))
        {
            Ui.Warn("データベースに接続されていません。設定画面で接続してください。");
            Nav.SelectedIndex = 4;
            return;
        }
        _stack.Clear();
        Show(item.Create(), item.Title);
    }

    private void Show(UserControl page, string title)
    {
        Host.Content = page;
        TitleText.Text = title;
        BackButton.Visibility = _stack.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>今の画面の上に次の画面を重ねる（「戻る」で元に戻る）。</summary>
    public void Push(UserControl page, string title)
    {
        if (Host.Content is UserControl current) _stack.Push((current, TitleText.Text));
        Show(page, title);
    }

    public void Pop()
    {
        if (_stack.Count == 0) return;
        var (page, title) = _stack.Pop();
        Show(page, title);
        if (page is IRefreshable r) Ui.Run(r.RefreshAsync);
    }

    public void SetTitle(string title) => TitleText.Text = title;

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Host.Content is ICanLeave leave && !leave.CanLeave()) return;
        Pop();
    }
}

/// <summary>未保存の変更があるページ：戻る前に確認する。</summary>
public interface ICanLeave
{
    bool CanLeave();
}
