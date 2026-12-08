using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Fluent = Wpf.Ui.Controls;

namespace JwSteel.App;

/// <summary>コードで作る小さな画面と、確認メッセージ。どれもメイン画面と同じ見た目の窓にする。</summary>
public static class Dialogs
{
    /// <summary>中身をタイトルバー付きの窓に入れる。</summary>
    public static Fluent.FluentWindow Create(string title, UIElement content, Window? owner, bool resizable = false)
    {
        var bar = new Fluent.TitleBar { Title = title, ShowMinimize = false, ShowMaximize = resizable, CanMaximize = resizable };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(bar);
        if (content is FrameworkElement fe) Grid.SetRow(fe, 1);
        grid.Children.Add(content);
        var w = new Fluent.FluentWindow
        {
            Title = title, Content = grid, ExtendsContentIntoTitleBar = true, WindowBackdropType = Fluent.WindowBackdropType.Mica,
            WindowCornerPreference = Fluent.WindowCornerPreference.Round, ShowInTaskbar = owner is not { IsLoaded: true }, MinWidth = 0, MinHeight = 0,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (owner is { IsLoaded: true }) w.Owner = owner;
        if (!resizable) w.SizeToContent = SizeToContent.WidthAndHeight;
        return w;
    }

    /// <summary>メッセージを出して、押されたボタンを返す（MessageBox の代わり）。</summary>
    public static MessageBoxResult Ask(Window? owner, string text, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        var (symbol, color) = image switch
        {
            MessageBoxImage.Error => (Fluent.SymbolRegular.ErrorCircle24, Color.FromRgb(0xC4, 0x2B, 0x1C)),
            MessageBoxImage.Warning => (Fluent.SymbolRegular.Warning24, Color.FromRgb(0xB3, 0x6B, 0x00)),
            MessageBoxImage.Question => (Fluent.SymbolRegular.QuestionCircle24, Color.FromRgb(0x1F, 0x6F, 0xEB)),
            _ => (Fluent.SymbolRegular.Info24, Color.FromRgb(0x1F, 0x6F, 0xEB)),
        };
        var icon = new Fluent.SymbolIcon { Symbol = symbol, FontSize = 30, Foreground = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0) };
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, MinWidth = 220, VerticalAlignment = VerticalAlignment.Center };
        var body = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        DockPanel.SetDock(icon, Dock.Left);
        body.Children.Add(icon);
        body.Children.Add(message);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(20, 8, 20, 18) };
        panel.Children.Add(body);
        panel.Children.Add(row);
        var w = Create(title, panel, owner);
        var result = buttons is MessageBoxButton.OK ? MessageBoxResult.OK : buttons is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;

        void Add(string label, MessageBoxResult value, bool primary, bool cancel)
        {
            Button b = primary
                ? new Fluent.Button { Appearance = Fluent.ControlAppearance.Primary }
                : new Button();
            b.Content = label;
            b.MinWidth = 88;
            b.IsDefault = primary;
            b.IsCancel = cancel;
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Click += (_, _) => { result = value; w.Close(); };
            row.Children.Add(b);
        }

        switch (buttons)
        {
            case MessageBoxButton.OKCancel:
                Add("OK", MessageBoxResult.OK, true, false);
                Add("キャンセル", MessageBoxResult.Cancel, false, true);
                break;
            case MessageBoxButton.YesNo:
                Add("はい", MessageBoxResult.Yes, true, false);
                Add("いいえ", MessageBoxResult.No, false, true);
                break;
            case MessageBoxButton.YesNoCancel:
                Add("はい", MessageBoxResult.Yes, true, false);
                Add("いいえ", MessageBoxResult.No, false, false);
                Add("キャンセル", MessageBoxResult.Cancel, false, true);
                break;
            default:
                Add("OK", MessageBoxResult.OK, true, true);
                break;
        }
        w.ShowDialog();
        return result;
    }
}
