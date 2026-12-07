using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using JwSteel.Core;
using JwSteel.Core.Analysis;
using JwSteel.Core.Geometry;
using JwSteel.Core.Output;
using Drawing = JwSteel.Core.Output.Drawing;
using JwSteel.Data;
using JwSteel.Jww;

namespace JwSteel.App.Pages;

public partial class CustomersPage : UserControl
{
    private Customer? _customer;
    private bool _isNew;
    private readonly TextBox _name = new(), _address = new(), _contact = new(), _phone = new();
    private readonly Dictionary<ColorRole, ComboBox> _colors = new();
    private readonly ComboBox _pillarMethod = new(), _cuttingMethod = new(), _braceMethod = new(), _braceKind = new();
    private readonly TextBox _nearCut = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _gGap = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _gGap200 = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };

    public CustomersPage()
    {
        InitializeComponent();
        BuildForm();
        Loaded += (_, _) => Ui.Run(() => LoadAsync(null));
    }

    private static void AddRow(Grid grid, string label, params UIElement[] cells)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        var text = new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") };
        Grid.SetRow(text, row);
        grid.Children.Add(text);
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(cells[i], row);
            Grid.SetColumn(cells[i], i + 1);
            if (i == cells.Length - 1 && grid.ColumnDefinitions.Count > cells.Length + 1) Grid.SetColumnSpan(cells[i], grid.ColumnDefinitions.Count - cells.Length);
            grid.Children.Add(cells[i]);
        }
    }

    private static ComboBox ColorBox(bool optional)
    {
        var box = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
        var items = new List<Choice<int>>();
        if (optional) items.Add(new Choice<int>(-1, "使わない"));
        for (int i = 1; i <= 9; i++) items.Add(new Choice<int>(i, JwPalette.Name(i)));
        box.ItemsSource = items;
        var factory = new FrameworkElementFactory(typeof(StackPanel));
        factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var swatch = new FrameworkElementFactory(typeof(Rectangle));
        swatch.SetValue(FrameworkElement.WidthProperty, 14.0);
        swatch.SetValue(FrameworkElement.HeightProperty, 14.0);
        swatch.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        swatch.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Value") { Converter = new ColorIndexConverter() });
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Label"));
        factory.AppendChild(swatch);
        factory.AppendChild(label);
        box.ItemTemplate = new DataTemplate { VisualTree = factory };
        return box;
    }

    private static void Fill<T>(ComboBox box, params (T Value, string Label)[] items) =>
        box.ItemsSource = items.Select(i => new Choice<T>(i.Value, i.Label)).ToList();

    private static void Select<T>(ComboBox box, T value) =>
        box.SelectedItem = ((IEnumerable<Choice<T>>)box.ItemsSource).FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value))
                           ?? ((IEnumerable<Choice<T>>)box.ItemsSource).First();

    private static T Value<T>(ComboBox box) => ((Choice<T>)box.SelectedItem).Value;

    private void BuildForm()
    {
        AddRow(CustomerGrid, "会社名", _name);
        AddRow(CustomerGrid, "住所", _address);
        AddRow(CustomerGrid, "担当者", _contact);
        AddRow(CustomerGrid, "電話番号", _phone);

        Fill(_pillarMethod, (DrawingMethod.Shape, "ソリッド（塗り）"), (DrawingMethod.Line, "線の輪郭"));
        Fill(_cuttingMethod, (DrawingMethod.Shape, "ソリッド（塗り）"), (DrawingMethod.Line, "線の三角"));
        Fill(_braceMethod, (BraceParsing.OnBeam, "梁端部"), (BraceParsing.CenterPoint, "通り芯交点"));
        Fill(_braceKind, (BraceKind.BR8, "BR8（関西）"), (BraceKind.VPL, "VPL（関東）"));

        foreach (var role in new[] { ColorRole.Beam, ColorRole.Pillar, ColorRole.Cutting, ColorRole.DownPillar, ColorRole.Brace, ColorRole.PillarText, ColorRole.AddedHole })
            _colors[role] = ColorBox(role is ColorRole.PillarText or ColorRole.AddedHole);
        AddRow(SettingsGrid, "梁の線色", _colors[ColorRole.Beam], new TextBlock());
        AddRow(SettingsGrid, "柱の線色", _colors[ColorRole.Pillar], _pillarMethod);
        AddRow(SettingsGrid, "切断記号の線色", _colors[ColorRole.Cutting], _cuttingMethod);
        AddRow(SettingsGrid, "下階柱（×）の線色", _colors[ColorRole.DownPillar], new TextBlock());
        AddRow(SettingsGrid, "連結（ブレース）の線色", _colors[ColorRole.Brace], _braceMethod);
        AddRow(SettingsGrid, "柱の符号（文字）の色", _colors[ColorRole.PillarText], new TextBlock());
        AddRow(SettingsGrid, "追加穴マークの線色", _colors[ColorRole.AddedHole], new TextBlock());
        AddRow(SettingsGrid, "連結の種類", _braceKind, new TextBlock());
        AddRow(SettingsGrid, "切断記号と梁の許容 (mm)", _nearCut, new TextBlock());
        AddRow(SettingsGrid, "G 端のすき間 幅100 (mm)", _gGap, new TextBlock());
        AddRow(SettingsGrid, "G 端のすき間 幅200 (mm)", _gGap200, new TextBlock());
    }

    private async Task LoadAsync(string? selectId)
    {
        var customers = await Services.Store.GetCustomersAsync();
        List.ItemsSource = customers;
        List.SelectedItem = customers.FirstOrDefault(c => c.Id == selectId) ?? customers.FirstOrDefault();
        if (List.SelectedItem == null) await ShowAsync(null);
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is Customer c) Ui.Run(() => ShowAsync(c));
    }

    private async Task ShowAsync(Customer? customer)
    {
        _isNew = customer == null;
        _customer = customer ?? new Customer();
        _name.Text = _customer.CompanyName;
        _address.Text = _customer.CompanyAddress;
        _contact.Text = _customer.Contact;
        _phone.Text = _customer.Telephone;
        var settings = customer == null ? null : await Services.Store.GetSettingsAsync(customer.Id);
        ShowSettings(settings ?? new CustomerSettings());
    }

    private void ShowSettings(CustomerSettings s)
    {
        AutoParse.IsChecked = s.AutoParse;
        Select(_colors[ColorRole.Beam], s.BeamColor);
        Select(_colors[ColorRole.Pillar], s.PillarColor);
        Select(_colors[ColorRole.Cutting], s.CuttingColor);
        Select(_colors[ColorRole.DownPillar], s.DownPillarColor);
        Select(_colors[ColorRole.Brace], s.BraceColor);
        Select(_colors[ColorRole.PillarText], s.TextColor);
        Select(_colors[ColorRole.AddedHole], s.AddedHoleColor);
        Select(_pillarMethod, s.PillarDrawing);
        Select(_cuttingMethod, s.CuttingDrawing);
        Select(_braceMethod, s.BraceParsing);
        Select(_braceKind, s.BraceKind);
        _nearCut.Text = s.NearCutMax.ToString("0.###");
        _gGap.Text = s.GGap.ToString("0.###");
        _gGap200.Text = s.GGap200.ToString("0.###");
    }

    private CustomerSettings? ReadSettings()
    {
        if (!Ui.TryDouble(_nearCut.Text, out double near) || !Ui.TryDouble(_gGap.Text, out double gap) || !Ui.TryDouble(_gGap200.Text, out double gap200))
        {
            Ui.Warn("許容・すき間は数値で入力してください。");
            return null;
        }
        return new CustomerSettings
        {
            AutoParse = AutoParse.IsChecked == true,
            BeamColor = Value<int>(_colors[ColorRole.Beam]), PillarColor = Value<int>(_colors[ColorRole.Pillar]),
            CuttingColor = Value<int>(_colors[ColorRole.Cutting]), DownPillarColor = Value<int>(_colors[ColorRole.DownPillar]),
            BraceColor = Value<int>(_colors[ColorRole.Brace]), TextColor = Value<int>(_colors[ColorRole.PillarText]),
            AddedHoleColor = Value<int>(_colors[ColorRole.AddedHole]),
            PillarDrawing = Value<DrawingMethod>(_pillarMethod), CuttingDrawing = Value<DrawingMethod>(_cuttingMethod),
            BraceParsing = Value<BraceParsing>(_braceMethod), BraceKind = Value<BraceKind>(_braceKind),
            NearCutMax = near, GGap = gap, GGap200 = gap200,
        };
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        List.SelectedItem = null;
        Ui.Run(async () => { await ShowAsync(null); _name.Focus(); });
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (_customer == null) return;
        if (string.IsNullOrWhiteSpace(_name.Text)) { Ui.Warn("会社名を入力してください。"); return; }
        var settings = ReadSettings();
        if (settings == null) return;
        _customer.CompanyName = _name.Text.Trim();
        _customer.CompanyAddress = _address.Text.Trim();
        _customer.Contact = _contact.Text.Trim();
        _customer.Telephone = _phone.Text.Trim();
        _customer.Settings = null;
        _customer.Projects = new();
        await Services.Store.SaveCustomerAsync(_customer);
        settings.CustomerId = _customer.Id;
        await Services.Store.SaveSettingsAsync(settings);
        if (_isNew) await Services.Store.LogAsync("顧客", "追加: " + _customer.CompanyName, _customer.Id);
        Ui.Status($"顧客「{_customer.CompanyName}」を保存しました。");
        await LoadAsync(_customer.Id);
    });

    private void Delete_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        if (List.SelectedItem is not Customer c) { Ui.Warn("顧客を選択してください。"); return; }
        if (!Ui.Confirm($"顧客「{c.CompanyName}」を削除します。よろしいですか？")) return;
        if (!await Services.Store.DeleteCustomerAsync(c.Id)) { Ui.Warn("この顧客には工事があるため削除できません。"); return; }
        await LoadAsync(null);
    });

    private void Defaults_Click(object sender, RoutedEventArgs e) => ShowSettings(new CustomerSettings());

    // ------------------------------------------------------------------ 図面からの推定

    private void Infer_Click(object sender, RoutedEventArgs e) => Ui.Run(async () =>
    {
        var files = Ui.PickJww(false);
        if (files.Length == 0) return;
        string path = files[0];
        var (doc, inference) = await Task.Run(() =>
        {
            var d = JwwDocument.Load(path);
            return (d, ColorInference.Infer(d));
        });
        Preview.Source = ToDrawing(doc);
        var lines = new List<string> { $"{System.IO.Path.GetFileName(path)}（縮尺 1/{doc.Scale:0.#}）から推定：" };
        foreach (var r in inference.Roles)
        {
            lines.Add($"・{r.Role.Name()}: {(r.Color < 0 ? "見つからず" : JwPalette.Name(r.Color))}" +
                      (r.Method is { } m ? $"（{(m == DrawingMethod.Shape ? "ソリッド" : "線")}）" : "") +
                      $"　確からしさ {r.Confidence:P0}　{r.Evidence}");
            if (r.Color < 0 || !_colors.TryGetValue(r.Role, out var box)) continue;
            Select(box, r.Color);
            if (r.Method is { } method)
            {
                if (r.Role == ColorRole.Pillar) Select(_pillarMethod, method);
                if (r.Role == ColorRole.Cutting) Select(_cuttingMethod, method);
            }
        }
        lines.Add("推定した色を入力欄に反映しました。確認して「保存」を押してください。");
        Evidence.Text = string.Join(Environment.NewLine, lines);
    }, "図面を読めませんでした。");

    /// <summary>図面をそのまま（線色どおりに）表示するための図形に変換する。</summary>
    private static Drawing ToDrawing(JwwDocument doc)
    {
        var d = new Drawing();
        foreach (var e in doc.Entities)
        {
            int color = e.PenColor;
            switch (e)
            {
                case JwwLine l: d.Add(new DrawLine(l.X1, l.Y1, l.X2, l.Y2) { Color = color, Style = e.PenStyle }); break;
                case JwwArc a:
                    if (a.IsFullCircle) d.Add(new DrawCircle(a.CenterX, a.CenterY, a.Radius) { Color = color });
                    else d.Add(new DrawArc(a.CenterX, a.CenterY, a.Radius, a.StartAngle, a.SweepAngle) { Color = color });
                    break;
                case JwwSolid s:
                    d.Add(new DrawSolid(new Pt(s.StartX, s.StartY), new Pt(s.EndX, s.EndY), new Pt(s.P2X, s.P2Y), new Pt(s.P3X, s.P3Y)) { Color = color });
                    break;
                case JwwText t: d.Add(new DrawText(t.X1, t.Y1, t.Text, t.SizeX, t.SizeY, t.AngleDeg) { Color = color }); break;
                case JwwDimension m:
                    d.Add(new DrawLine(m.Line.X1, m.Line.Y1, m.Line.X2, m.Line.Y2) { Color = m.Line.PenColor });
                    d.Add(new DrawText(m.Text.X1, m.Text.Y1, m.Text.Text, m.Text.SizeX, m.Text.SizeY, m.Text.AngleDeg) { Color = m.Text.PenColor });
                    break;
            }
        }
        return d;
    }
}

public sealed class ColorIndexConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is int i && i >= 0 ? JwPalette.Brush(i) : Brushes.Transparent;
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
