using System.Windows;
using System.Windows.Controls;
using JwSteel.Core;
using JwSteel.Core.Settings;
using JwSteel.Data;

namespace JwSteel.App.Pages;

public sealed class RuleRow
{
    public HoleOrigin Origin { get; init; }
    public string Name => Labels.Of(Origin);
    public bool NormalTop { get; set; }
    public bool NormalCenter { get; set; }
    public bool NormalBottom { get; set; }
    public bool MinimalTop { get; set; }
    public bool MinimalCenter { get; set; }
    public bool MinimalBottom { get; set; }
}

public partial class SettingsPage : UserControl
{
    private readonly TextBox _hCount = Box(), _hPitch = Box(), _vCount = Box(), _vPitch = Box(), _diameter = Box(), _yAdjust = Box();
    private readonly CheckBox _decimal = new() { Content = "座標に小数を出す" };
    private readonly TextBox _server = new(), _database = new(), _user = new(), _timeout = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly PasswordBox _password = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly CheckBox _trust = new() { Content = "サーバー証明書を信頼する" };
    private List<RuleRow> _rules = new();

    private static TextBox Box() => new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };

    public SettingsPage()
    {
        InitializeComponent();
        AddRow(CsvGrid, "長さ方向の穴数（1 列あたり）", _hCount, "通常は 1");
        AddRow(CsvGrid, "長さ方向のピッチ (mm)", _hPitch, "");
        AddRow(CsvGrid, "幅方向の穴数", _vCount, "通常は 1");
        AddRow(CsvGrid, "幅方向のピッチ (mm)", _vPitch, "");
        AddRow(CsvGrid, "穴径 (mm)", _diameter, "既定 17.5");
        AddRow(CsvGrid, "Y 座標の補正 (mm)", _yAdjust, "既定 0.5");
        AddRow(CsvGrid, "小数", _decimal, "");
        AddRow(RemoteGrid, "サーバー", _server, null);
        AddRow(RemoteGrid, "データベース名", _database, null);
        AddRow(RemoteGrid, "ユーザー名", _user, null);
        AddRow(RemoteGrid, "パスワード", _password, null);
        AddRow(RemoteGrid, "接続タイムアウト (秒)", _timeout, null);
        AddRow(RemoteGrid, "", _trust, null);
        ChannelBox.ItemsSource = new[]
        {
            new Choice<string>(UpdateConfig.ChannelStable, "安定版"),
            new Choice<string>(UpdateConfig.ChannelBeta, "先行版（新しい版を早く受け取る。不具合が残っていることがあります）"),
        };
        Show();
        Updater.Changed += ShowUpdate;
        Unloaded += (_, _) => Updater.Changed -= ShowUpdate;
    }

    private bool _showing;

    private void ShowUpdate()
    {
        VersionText.Text = "JwSteel バージョン " + AppInfo.Version;
        MachineCodeText.Text = AppInfo.MachineCode;
        _showing = true;
        ChannelBox.SelectedIndex = Services.Config.Update.Channel == UpdateConfig.ChannelBeta ? 1 : 0;
        _showing = false;
        bool busy = Updater.State is UpdateState.Checking or UpdateState.Downloading;
        ChannelBox.IsEnabled = CheckUpdateButton.IsEnabled = !busy;
        ApplyUpdateButton.Visibility = Updater.State == UpdateState.Ready ? Visibility.Visible : Visibility.Collapsed;
        UpdateStateText.Text = Updater.Message;
        UpdateNotesText.Text = Updater.State is UpdateState.Downloading or UpdateState.Ready && !string.IsNullOrWhiteSpace(Updater.Notes)
            ? "更新内容:\n" + Updater.Notes.Trim() : "";
    }

    private void CopyMachineCode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(AppInfo.MachineCode);
            Ui.Status("端末コードをコピーしました。");
        }
        catch (Exception ex) { Ui.Error("コピーできませんでした。", ex); }
    }

    /// <summary>受け取る更新の種類は、選んだ時点で保存する（下の「設定を保存」を待たない）。</summary>
    private void Channel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_showing || ChannelBox.SelectedItem is not Choice<string> choice || choice.Value == Services.Config.Update.Channel) return;
        Services.Config.Update.Channel = choice.Value;
        AppConfigStore.Save();
        Updater.Reset();
        Ui.Status($"受け取る更新を「{(choice.Value == UpdateConfig.ChannelBeta ? "先行版" : "安定版")}」にしました。");
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e) => _ = Updater.CheckAsync();

    private void ApplyUpdate_Click(object sender, RoutedEventArgs e) => MainWindow.AskRestartForUpdate();

    private static void AddRow(Grid grid, string label, FrameworkElement control, string? hint)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        var text = new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") };
        Grid.SetRow(text, row);
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        if (string.IsNullOrEmpty(hint)) return;
        var h = new TextBlock { Text = hint, Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetRow(h, row);
        Grid.SetColumn(h, 2);
        grid.Children.Add(h);
    }

    private void Show()
    {
        var c = Services.Config;
        ExportRoot.Text = c.Ui.ExportRoot ?? "";
        FloorHeight.Text = c.Ui.FloorHeight.ToString("0.#");
        _hCount.Text = c.Csv.HorizontalCount.ToString();
        _hPitch.Text = c.Csv.HorizontalPitch.ToString("0.###");
        _vCount.Text = c.Csv.VerticalCount.ToString();
        _vPitch.Text = c.Csv.VerticalPitch.ToString("0.###");
        _diameter.Text = c.Csv.HoleDiameter.ToString("0.###");
        _yAdjust.Text = c.Csv.YAdjust.ToString("0.###");
        _decimal.IsChecked = c.Csv.AllowDecimal;
        ExcludeDegenerate.IsChecked = c.Parse.ExcludeDegenerateRectangles;
        GExtraGap.Text = c.HoleRules.GExtraPillarMinGap.ToString("0.###");
        ShowRules(c.HoleRules.ToRules());

        var db = c.Database;
        (db.IsRemote ? ModeRemote : ModeLocal).IsChecked = true;
        LocalPath.Text = db.LocalPath;
        _server.Text = db.Server;
        _database.Text = db.Database;
        _user.Text = db.UserName;
        _password.Password = db.GetPassword();
        _timeout.Text = db.ConnectTimeout.ToString();
        _trust.IsChecked = db.TrustServerCertificate;
        UpdateMode();
        PathText.Text = "設定ファイル: " + AppPaths.ConfigFile;
        DbState.Text = Services.Database == null ? "未接続" : "接続中: " + Services.Database.Description;
        ShowUpdate();
    }

    private void ShowRules(HoleFaceRules rules)
    {
        _rules = HoleFaceRules.ConfigurableOrigins.Select(o =>
        {
            var n = rules.Get(false, o);
            var m = rules.Get(true, o);
            return new RuleRow
            {
                Origin = o, NormalTop = n.Top, NormalCenter = n.Center, NormalBottom = n.Bottom,
                MinimalTop = m.Top, MinimalCenter = m.Center, MinimalBottom = m.Bottom,
            };
        }).ToList();
        Rules.ItemsSource = _rules;
    }

    private void ResetRules_Click(object sender, RoutedEventArgs e) => ShowRules(new HoleFaceRules());

    private void Mode_Changed(object sender, RoutedEventArgs e) => UpdateMode();

    private void UpdateMode()
    {
        if (LocalPanel == null || RemotePanel == null) return;
        bool remote = ModeRemote.IsChecked == true;
        LocalPanel.Visibility = remote ? Visibility.Collapsed : Visibility.Visible;
        RemotePanel.Visibility = remote ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseExport_Click(object sender, RoutedEventArgs e)
    {
        var folder = Ui.PickFolder("出力フォルダを選択", ExportRoot.Text);
        if (folder != null) ExportRoot.Text = folder;
    }

    private DatabaseConfig ReadDatabase()
    {
        var db = Services.Config.Database.Clone();
        db.Mode = ModeRemote.IsChecked == true ? DatabaseConfig.ModeRemote : DatabaseConfig.ModeLocal;
        db.LocalPath = LocalPath.Text.Trim();
        db.Server = _server.Text.Trim();
        db.Database = _database.Text.Trim();
        db.UserName = _user.Text.Trim();
        db.SetPassword(_password.Password);
        db.TrustServerCertificate = _trust.IsChecked == true;
        if (int.TryParse(_timeout.Text.Trim(), out int t) && t > 0) db.ConnectTimeout = t;
        return db;
    }

    /// <summary>入力を設定に書き戻す。入力に誤りがあれば false。</summary>
    private bool Read(bool includeDatabase)
    {
        Rules.CommitEdit(DataGridEditingUnit.Row, true);
        var c = Services.Config;
        if (!int.TryParse(_hCount.Text.Trim(), out int hCount) || hCount < 1 || !int.TryParse(_vCount.Text.Trim(), out int vCount) || vCount < 1 ||
            !Ui.TryDouble(_hPitch.Text, out double hPitch) || !Ui.TryDouble(_vPitch.Text, out double vPitch) ||
            !Ui.TryDouble(_diameter.Text, out double diameter) || !Ui.TryDouble(_yAdjust.Text, out double yAdjust))
        {
            Ui.Warn("加工 CSV の設定に数値でない項目があります。");
            return false;
        }
        if (!Ui.TryDouble(FloorHeight.Text, out double floorHeight) || floorHeight <= 0 || !Ui.TryDouble(GExtraGap.Text, out double gap))
        {
            Ui.Warn("階の高さ・最小間隔は数値で入力してください。");
            return false;
        }
        c.Ui.ExportRoot = string.IsNullOrWhiteSpace(ExportRoot.Text) ? null : ExportRoot.Text.Trim();
        c.Ui.FloorHeight = floorHeight;
        c.Csv.HorizontalCount = hCount;
        c.Csv.HorizontalPitch = hPitch;
        c.Csv.VerticalCount = vCount;
        c.Csv.VerticalPitch = vPitch;
        c.Csv.HoleDiameter = diameter;
        c.Csv.YAdjust = yAdjust;
        c.Csv.AllowDecimal = _decimal.IsChecked == true;
        c.Parse.ExcludeDegenerateRectangles = ExcludeDegenerate.IsChecked == true;

        var rules = new HoleFaceRules();
        foreach (var r in _rules)
        {
            var n = new FaceFlags(r.NormalTop, r.NormalCenter, r.NormalBottom);
            var m = new FaceFlags(r.MinimalTop, r.MinimalCenter, r.MinimalBottom);
            if (n != HoleFaceRules.Default(false, r.Origin)) rules.Set(false, r.Origin, n);
            if (m != HoleFaceRules.Default(true, r.Origin)) rules.Set(true, r.Origin, m);
        }
        c.HoleRules.From(rules);
        c.HoleRules.GExtraPillarMinGap = gap;
        if (includeDatabase) c.Database = ReadDatabase();
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Read(false)) return;
        AppConfigStore.Save();
        Ui.Status("設定を保存しました。");
    }

    private void TestDb_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var config = ReadDatabase();
        DbState.Text = "接続を確認しています…";
        string? error = await Task.Run(() =>
        {
            try { return new Database(config).Test(); }
            catch (Exception ex) { return ex.GetBaseException().Message; }
        });
        DbState.Text = error == null ? "接続できました。" : "接続できません: " + error;
    });

    private void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        var previous = Services.Config.Database;
        if (!Read(true)) return;
        string? error = Services.Connect();
        if (error != null)
        {
            Services.Config.Database = previous;
            DbState.Text = "接続できません（設定は元のままです）: " + error;
            Ui.Warn("接続できませんでした。\n" + error);
            if (Services.Database == null) return;
            return;
        }
        AppConfigStore.Save();
        Services.Shell.RefreshDatabaseText();
        DbState.Text = "接続中: " + Services.Database.Description;
        Ui.Status("データベースに接続し直しました。");
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (Services.Database == null) { Ui.Warn("データベースに接続されていません。"); return; }
        try
        {
            var path = Services.Database.Backup();
            if (path == null) Ui.Warn("バックアップするデータベースファイルがありません（サーバー接続ではサーバー側でバックアップしてください）。");
            else { Ui.Status("バックアップしました: " + path); Ui.Reveal(path); }
        }
        catch (Exception ex) { Ui.Error("バックアップに失敗しました。", ex); }
    }

    private void ClearProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("自動解析で覚えた図面の特徴をすべて消します。よろしいですか？")) return;
        Services.Profiles.Profiles.Clear();
        Services.Profiles.Save();
        Ui.Status("覚えた図面の特徴を消しました。");
    }
}
