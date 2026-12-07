using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JwSteel.Core.Analysis;
using JwSteel.Core.Settings;
using JwSteel.Data;
using Microsoft.Win32;

namespace JwSteel.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>画面を戻ってきた時に再読み込みするページ</summary>
public interface IRefreshable
{
    Task RefreshAsync();
}

/// <summary>アプリ全体で共有するもの（設定・DB・画面の枠）。</summary>
public static class Services
{
    public static AppConfig Config => AppConfigStore.Current;
    public static Database Database { get; private set; } = null!;
    public static JwStore Store { get; private set; } = null!;
    public static MainWindow Shell { get; set; } = null!;

    private static StyleProfileStore? _profiles;
    public static StyleProfileStore Profiles => _profiles ??= StyleProfileStore.Load(AppPaths.StyleProfiles);

    /// <summary>設定どおりに DB へつなぐ。失敗したら理由を返す。</summary>
    public static string? Connect()
    {
        try
        {
            var db = new Database(Config.Database);
            db.Initialize();
            Database = db;
            Store = new JwStore(db);
            AppLog.Info("データベースに接続: " + db.Description);
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Error("データベースに接続できません", ex);
            return ex.GetBaseException().Message;
        }
    }

    public static AnalysisOptions Options() => Config.BuildOptions();
}

/// <summary>メッセージ・ファイル選択などの小さな UI 部品。</summary>
public static class Ui
{
    private static Window? Owner => Application.Current?.MainWindow;

    public static void Info(string text, string title = "JwSteel") =>
        MessageBox.Show(Owner!, text, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Warn(string text, string title = "確認") =>
        MessageBox.Show(Owner!, text, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Error(string text, Exception? ex = null)
    {
        AppLog.Error(text, ex);
        MessageBox.Show(Owner!, ex == null ? text : text + Environment.NewLine + ex.GetBaseException().Message, "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static bool Confirm(string text, string title = "確認") =>
        MessageBox.Show(Owner!, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public static void Status(string text) => Services.Shell?.SetStatus(text);

    /// <summary>1 行の入力を求める。キャンセルなら null。</summary>
    public static string? Prompt(string title, string label, string value = "")
    {
        var box = new TextBox { Text = value, MinWidth = 320, Margin = new Thickness(0, 6, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, Owner = Owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }

    /// <summary>一覧から 1 つ選ばせる。キャンセルなら null。</summary>
    public static string? Choose(string title, string label, IReadOnlyList<(string Text, string Value)> items, string current)
    {
        var box = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 6, 0, 12), ItemsSource = items.Select(i => new Choice<string>(i.Value, i.Text)).ToList() };
        box.SelectedIndex = Math.Max(0, items.ToList().FindIndex(i => i.Value == current));
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, Owner = Owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => box.Focus();
        return w.ShowDialog() == true ? (box.SelectedItem as Choice<string>)?.Value : null;
    }

    public static string? PickFolder(string title, string? initial = null)
    {
        var d = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }

    public static string[] PickJww(bool multi)
    {
        var d = new OpenFileDialog { Title = "JW_CAD の図面を選択", Filter = "JW_CAD 図面 (*.jww)|*.jww|すべてのファイル (*.*)|*.*", Multiselect = multi };
        return d.ShowDialog(Owner) == true ? d.FileNames : Array.Empty<string>();
    }

    public static string? SaveFile(string title, string fileName, string filter, string? folder = null)
    {
        var d = new SaveFileDialog { Title = title, FileName = fileName, Filter = filter };
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)) d.InitialDirectory = folder;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    /// <summary>フォルダ・ファイルをエクスプローラー／既定のアプリで開く。</summary>
    public static void Open(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Warn("見つかりません: " + path);
        }
        catch (Exception ex) { Error("開けませんでした: " + path, ex); }
    }

    /// <summary>ファイルを選択した状態でフォルダを開く。</summary>
    public static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else Open(Path.GetDirectoryName(path));
        }
        catch (Exception ex) { Error("開けませんでした: " + path, ex); }
    }

    /// <summary>例外を画面に出しながら非同期の処理を実行する（イベントハンドラー用）。</summary>
    public static async void Run(Func<Task> action, string? failure = null)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            await action();
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            Error(failure ?? "処理に失敗しました。", ex);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    public static bool TryDouble(string? text, out double value) =>
        double.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
}

/// <summary>JW_CAD の線色番号と画面の色。</summary>
public static class JwPalette
{
    private static readonly Color[] Colors =
    {
        Color.FromRgb(0x60, 0x60, 0x60), // 0
        Color.FromRgb(0x00, 0xA8, 0xD8), // 1 水色
        Color.FromRgb(0x20, 0x20, 0x20), // 2 黒（白）
        Color.FromRgb(0x00, 0x99, 0x33), // 3 緑
        Color.FromRgb(0xC8, 0x9A, 0x00), // 4 黄
        Color.FromRgb(0xD0, 0x20, 0xC0), // 5 紫
        Color.FromRgb(0x10, 0x40, 0xF0), // 6 青
        Color.FromRgb(0x00, 0x80, 0x80), // 7 深緑
        Color.FromRgb(0xE0, 0x20, 0x20), // 8 赤
        Color.FromRgb(0xF0, 0x80, 0xB0), // 9 補助線
    };

    private static readonly Dictionary<int, SolidColorBrush> Brushes = new();

    public static Color Of(int index) => index >= 0 && index < Colors.Length ? Colors[index] : Color.FromRgb(0x80, 0x80, 0x80);

    public static SolidColorBrush Brush(int index)
    {
        if (Brushes.TryGetValue(index, out var b)) return b;
        b = new SolidColorBrush(Of(index));
        b.Freeze();
        Brushes[index] = b;
        return b;
    }

    public static string Name(int index) => index switch
    {
        -1 => "なし", 1 => "1 水色", 2 => "2 白/黒", 3 => "3 緑", 4 => "4 黄", 5 => "5 紫", 6 => "6 青", 7 => "7 深緑", 8 => "8 赤", 9 => "9 補助線",
        _ => index.ToString(),
    };
}

/// <summary>コンボボックス用の「値と表示名」。</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public static class Labels
{
    public static string Of(JwSteel.Core.EndKind k) => k.ToString();

    public static string Of(JwSteel.Core.HoleOrigin o) => o switch
    {
        JwSteel.Core.HoleOrigin.Pillar => "柱",
        JwSteel.Core.HoleOrigin.LoserG => "G 端",
        JwSteel.Core.HoleOrigin.CutJ => "継手 J",
        JwSteel.Core.HoleOrigin.Winner => "勝方",
        JwSteel.Core.HoleOrigin.AddedMark => "追加穴",
        JwSteel.Core.HoleOrigin.Brace => "ブレース",
        JwSteel.Core.HoleOrigin.DownPillar => "下階柱",
        JwSteel.Core.HoleOrigin.Manual => "手動",
        _ => o.ToString(),
    };

    public static string Of(JwSteel.Core.BeamDirection d) => d switch
    {
        JwSteel.Core.BeamDirection.Horizontal => "水平",
        JwSteel.Core.BeamDirection.Vertical => "垂直",
        _ => "斜め",
    };

    public static string Of(JwSteel.Core.ProjectStatus s) => s switch
    {
        JwSteel.Core.ProjectStatus.Created => "作成済",
        JwSteel.Core.ProjectStatus.Parsed => "解析済",
        _ => "予算済",
    };

    public static string Of(JwSteel.Core.MaterialKind k) => k switch
    {
        JwSteel.Core.MaterialKind.Beam => "梁",
        JwSteel.Core.MaterialKind.Pillar => "柱",
        _ => "金物",
    };
}
