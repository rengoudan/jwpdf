using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using JwSteel.Core.Model;
using JwSteel.Core.Output;

namespace JwSteel.App.Controls;

/// <summary>
/// 梁 1 本の 3D 表示（H 形鋼と穴）。形状は <see cref="BeamSolid"/>（加工 CSV と同じ式）から作るので、
/// 見えている穴の位置がそのまま加工機に渡る位置になる。
///
/// 立体（鋼材・穴）は Viewport3D で描き、線と文字（断面の輪郭・面の名前・穴間隔の寸法・選択中の列）は
/// カメラと同じ投影を自前で計算して、上に重ねた 2D の層に描く（文字が常に正面を向き、拡大しても太さが変わらない）。
///
/// 操作：左ドラッグ＝回転、右（中）ドラッグ＝移動、ホイール＝拡大縮小、ダブルクリック＝全体表示、穴をクリック＝列を選択。
/// </summary>
public sealed class Beam3DView : Grid
{
    private static readonly Color SteelColor = Color.FromRgb(0x2F, 0x55, 0x97);
    private static readonly Color HoleColor = Color.FromRgb(0xFF, 0xD6, 0x00);
    private static readonly Color ManualColor = Color.FromRgb(0x00, 0xE5, 0xFF);
    private static readonly Color AdjustedColor = Color.FromRgb(0x9C, 0xFF, 0x57);
    private static readonly Color SelectedColor = Color.FromRgb(0xFF, 0x7A, 0x00);
    private static readonly Color ProblemColor = Color.FromRgb(0xFF, 0x2D, 0x2D);
    private static readonly Color HeadColor = Color.FromRgb(0x2E, 0x7D, 0x32);
    private static readonly Color DimColor = Color.FromRgb(0xE6, 0x51, 0x00);

    private static readonly Material SteelMaterial = Solid(SteelColor);
    private static readonly Material HoleMaterial = Solid(HoleColor);
    private static readonly Material ManualMaterial = Solid(ManualColor);
    private static readonly Material AdjustedMaterial = Solid(AdjustedColor);
    private static readonly Material SelectedMaterial = Solid(SelectedColor);
    private static readonly Material ProblemMaterial = Solid(ProblemColor);

    private static readonly Pen OutlinePen = MakePen(Colors.Black, 1.4);
    private static readonly Pen OutlineBackPen = MakePen(Color.FromArgb(0x50, 0, 0, 0), 1);
    private static readonly Pen HeadPen = MakePen(HeadColor, 2.2);
    private static readonly Pen HeadBackPen = MakePen(Color.FromArgb(0x70, HeadColor.R, HeadColor.G, HeadColor.B), 1.4);
    private static readonly Pen DimPen = MakePen(DimColor, 1.1);
    private static readonly Pen SelectPen = MakePen(SelectedColor, 2.2);
    private static readonly Brush HeadBrush = Frozen(HeadColor);
    private static readonly Brush DimBrush = Frozen(DimColor);
    private static readonly Brush SelectBrush = Frozen(SelectedColor);
    private static readonly Brush FaceBrush = Frozen(Color.FromRgb(0x21, 0x21, 0x21));
    private static readonly Brush TextBack = Frozen(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF));
    private static readonly Typeface Face = new("Yu Gothic UI");
    private static readonly Typeface FaceBold = new(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private const double FieldOfView = 35;
    private const double DimGap = 30;   // 鋼材から寸法線までの距離（mm）
    private const double DimTick = 8;   // 引出線が寸法線を越える長さ（mm）
    private const double Protrude = 1;  // 穴の円柱を板から少しはみ出させて見やすくする（mm）

    private readonly Viewport3D _viewport = new() { ClipToBounds = true };
    private readonly PerspectiveCamera _camera = new() { FieldOfView = FieldOfView };
    private readonly ModelVisual3D _scene = new();
    private readonly OverlayLayer _overlay = new();
    private readonly TextBlock _info, _hover;
    private readonly CheckBox _machineView, _showDims;
    private readonly Dictionary<GeometryModel3D, SolidHole> _holeModels = new();
    private readonly List<Rect> _usedText = new();

    private BeamSolid? _solid;
    private HoleColumn? _selected;
    private Matrix3D _model = Matrix3D.Identity;

    // カメラ：注視点のまわりを回る
    private Point3D _target, _eye;
    private Vector3D _look, _right, _up;
    private double _distance = 3000, _yaw, _pitch;
    private bool _userMoved, _fitPending = true;
    private Point _last, _down;
    private bool _dragged;

    /// <summary>穴をクリックして列を選んだ。</summary>
    public event Action<HoleColumn>? ColumnPicked;

    public Beam3DView()
    {
        Background = Brushes.White;
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;

        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x78, 0x78, 0x78)));
        lights.Children.Add(new DirectionalLight(Colors.White, new Vector3D(0.35, 0.6, -1)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x58, 0x58, 0x58), new Vector3D(-0.6, -0.3, 0.5)));
        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = lights });
        _viewport.Children.Add(_scene);
        Children.Add(_viewport);

        _overlay.Draw = DrawOverlay;
        Children.Add(_overlay);

        _info = new TextBlock
        {
            Margin = new Thickness(8), Padding = new Thickness(6, 4, 6, 4), FontSize = 12.5, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Background = TextBack,
        };
        Children.Add(_info);

        _hover = new TextBlock
        {
            Margin = new Thickness(8), Padding = new Thickness(6, 4, 6, 4), FontSize = 12.5, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            Background = Frozen(Color.FromArgb(0xEC, 0xFF, 0xFF, 0xE0)), Visibility = Visibility.Collapsed,
        };
        Children.Add(_hover);

        _machineView = new CheckBox { Content = "加工機の向き（ウェブ水平）", Margin = new Thickness(0) };
        _machineView.Click += (_, _) => ApplyOrientation();
        _showDims = new CheckBox { Content = "穴間隔の寸法", IsChecked = true, Margin = new Thickness(0) };
        _showDims.Click += (_, _) => _overlay.InvalidateVisual();
        var options = new StackPanel { Margin = new Thickness(6, 2, 6, 2) };
        options.Children.Add(_machineView);
        options.Children.Add(_showDims);
        Children.Add(new Border
        {
            Child = options, Background = TextBack, Margin = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
        });

        SizeChanged += (_, _) => { if (_fitPending || !_userMoved) FitView(); else UpdateCamera(); };
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen MakePen(Color c, double width)
    {
        var p = new Pen(Frozen(c), width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }
    private static Material Solid(Color c) { var m = new DiffuseMaterial(Frozen(c)); m.Freeze(); return m; }

    // ------------------------------------------------------------------ 表示する梁

    /// <summary>加工機の向き（ウェブ水平・上面が上）で表示するか。</summary>
    public bool MachineOrientation
    {
        get => _machineView.IsChecked == true;
        set { if (value != MachineOrientation) { _machineView.IsChecked = value; ApplyOrientation(); } }
    }

    /// <summary>選択中の列（穴を橙色で示す）。</summary>
    public HoleColumn? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            ApplyMaterials();
            _overlay.InvalidateVisual();
        }
    }

    /// <summary>梁を表示する。resetView なら全体が見える視点に戻す（そうでなければ今の視点を保つ）。</summary>
    public void Show(Beam beam, bool resetView)
    {
        _hover.Visibility = Visibility.Collapsed;
        _holeModels.Clear();
        if (beam.Length <= 0)
        {
            _solid = null;
            _scene.Content = null;
            _info.Text = "梁の長さが求まっていないため、3D 表示できません。";
            _overlay.InvalidateVisual();
            return;
        }
        bool first = _solid == null;
        var s = _solid = BeamSolid.Build(beam);

        var group = new Model3DGroup();
        // 鋼材：下フランジ・上フランジ・ウェブの 3 つの直方体
        var steel = new MeshGeometry3D();
        AddBox(steel, 0, s.Length, -s.B / 2, s.B / 2, 0, s.Tf);
        AddBox(steel, 0, s.Length, -s.B / 2, s.B / 2, s.H - s.Tf, s.H);
        AddBox(steel, 0, s.Length, -s.Tw / 2, s.Tw / 2, s.Tf, s.H - s.Tf);
        steel.Freeze();
        group.Children.Add(new GeometryModel3D(steel, SteelMaterial) { BackMaterial = SteelMaterial });

        // 穴：1 穴ずつ別のモデル（指した穴の情報を出す・選択で色を変えるため）
        foreach (var h in s.Holes)
        {
            var (a, b) = s.Axis(h, Protrude);
            var mesh = new MeshGeometry3D();
            AddCylinder(mesh, new Point3D(a.X, a.Y, a.Z), new Point3D(b.X, b.Y, b.Z), h.Diameter / 2, 28);
            mesh.Freeze();
            var model = new GeometryModel3D(mesh, HoleMaterial);
            group.Children.Add(model);
            _holeModels[model] = h;
        }
        _scene.Content = group;
        ApplyMaterials();

        var sb = new StringBuilder();
        sb.AppendLine(FormattableString.Invariant($"{beam.Code}　H-{s.H}x{s.B}x{s.Tw}x{s.Tf}　製品長 {s.Length:0.#} mm"));
        int Count(SolidFace f) => s.Holes.Count(h => h.Face == f);
        sb.AppendLine($"右面（上フランジ） {Count(SolidFace.TopFlange)}　上面（ウェブ） {Count(SolidFace.Web)}　左面（下フランジ） {Count(SolidFace.BottomFlange)}　計 {s.Holes.Count} 穴");
        int bad = s.Holes.Count(h => h.Problems.Count > 0);
        if (bad > 0) sb.AppendLine($"⚠ 位置に問題のある穴 {bad} 個（赤）");
        if (!beam.IsAxisAligned) sb.AppendLine("斜めの梁：穴は計算していません。");
        sb.AppendLine("穴の色：黄＝解析　緑＝調整済　水色＝手動　橙＝選択中");
        sb.Append("左ドラッグ＝回転　右ドラッグ＝移動　ホイール＝拡大縮小　穴をクリック＝列を選択");
        _info.Text = sb.ToString();

        if (resetView || first) ResetView(); else UpdateCamera();
    }

    /// <summary>穴の色（選択中を除く）：赤＝位置に問題　水色＝手動　緑＝調整済　黄＝解析。工事全体の 3D 表示と共通。</summary>
    internal static Color HoleColorOf(SolidHole h) =>
        h.Problems.Count > 0 ? ProblemColor : h.Manual ? ManualColor : h.Column.IsAdjusted ? AdjustedColor : HoleColor;

    private void ApplyMaterials()
    {
        foreach (var (model, h) in _holeModels)
            model.Material = model.BackMaterial =
                ReferenceEquals(h.Column, _selected) ? SelectedMaterial
                : h.Problems.Count > 0 ? ProblemMaterial
                : h.Manual ? ManualMaterial
                : h.Column.IsAdjusted ? AdjustedMaterial
                : HoleMaterial;
    }

    /// <summary>
    /// 取付けの姿勢（ウェブ鉛直）と加工機の向き（ウェブ水平、上面が上）を切り替える。
    /// 加工機の向き = X 軸まわりに +90°（+Y ＝上面側が上になる）。
    /// </summary>
    private void ApplyOrientation()
    {
        var t = MachineOrientation
            ? new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0, 0), 90))
            : Transform3D.Identity;
        _model = t.Value;
        _scene.Transform = new MatrixTransform3D(_model);
        ResetView();
    }

    // ------------------------------------------------------------------ 形状

    /// <summary>直方体。面ごとに頂点を分けて、面が平らに見えるようにする。</summary>
    private static void AddBox(MeshGeometry3D m, double x0, double x1, double y0, double y1, double z0, double z1)
    {
        Quad(m, new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0)); // −Z
        Quad(m, new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1)); // ＋Z
        Quad(m, new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1)); // −Y
        Quad(m, new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0)); // ＋Y
        Quad(m, new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0)); // −X
        Quad(m, new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1)); // ＋X
    }

    /// <summary>外から見て反時計回りの 4 点。</summary>
    private static void Quad(MeshGeometry3D m, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        int i = m.Positions.Count;
        m.Positions.Add(a); m.Positions.Add(b); m.Positions.Add(c); m.Positions.Add(d);
        m.TriangleIndices.Add(i); m.TriangleIndices.Add(i + 1); m.TriangleIndices.Add(i + 2);
        m.TriangleIndices.Add(i); m.TriangleIndices.Add(i + 2); m.TriangleIndices.Add(i + 3);
    }

    /// <summary>a → b を軸とする円柱（両端にフタ付き。板の面では塗った円に見える）。</summary>
    internal static void AddCylinder(MeshGeometry3D m, Point3D a, Point3D b, double radius, int segments)
    {
        var u = b - a;
        u.Normalize();
        var v = Vector3D.CrossProduct(u, Math.Abs(u.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0));
        v.Normalize();
        var w = Vector3D.CrossProduct(u, v); // v × w = u：＋u 側から見て角度の増える向きが反時計回り

        Vector3D Radial(int i)
        {
            double t = 2 * Math.PI * i / segments;
            return (v * Math.Cos(t) + w * Math.Sin(t)) * radius;
        }

        // 側面（隣と頂点を共有して滑らかに）
        int side = m.Positions.Count;
        for (int i = 0; i < segments; i++)
        {
            var r = Radial(i);
            m.Positions.Add(a + r);
            m.Positions.Add(b + r);
        }
        for (int i = 0; i < segments; i++)
        {
            int a0 = side + 2 * i, b0 = a0 + 1, a1 = side + 2 * ((i + 1) % segments), b1 = a1 + 1;
            m.TriangleIndices.Add(a0); m.TriangleIndices.Add(a1); m.TriangleIndices.Add(b1);
            m.TriangleIndices.Add(a0); m.TriangleIndices.Add(b1); m.TriangleIndices.Add(b0);
        }
        // フタ（側面とは別の頂点）
        foreach (bool top in new[] { false, true })
        {
            int c = m.Positions.Count;
            var center = top ? b : a;
            m.Positions.Add(center);
            for (int i = 0; i < segments; i++) m.Positions.Add(center + Radial(i));
            for (int i = 0; i < segments; i++)
            {
                int p = c + 1 + i, q = c + 1 + (i + 1) % segments;
                m.TriangleIndices.Add(c);
                m.TriangleIndices.Add(top ? p : q);
                m.TriangleIndices.Add(top ? q : p);
            }
        }
    }

    // ------------------------------------------------------------------ カメラと投影

    private double Focal => ActualWidth / 2 / Math.Tan(FieldOfView * Math.PI / 360); // WPF の視野角は水平方向

    private void SetBasis(double distance)
    {
        double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180;
        var offset = new Vector3D(Math.Cos(pitch) * Math.Sin(yaw), -Math.Cos(pitch) * Math.Cos(yaw), Math.Sin(pitch));
        _eye = _target + offset * distance;
        _look = -offset;
        _right = Vector3D.CrossProduct(_look, new Vector3D(0, 0, 1));
        _right.Normalize();
        _up = Vector3D.CrossProduct(_right, _look);
    }

    private void UpdateCamera()
    {
        SetBasis(_distance);
        _camera.Position = _eye;
        _camera.LookDirection = _look;
        _camera.UpDirection = new Vector3D(0, 0, 1);
        _camera.NearPlaneDistance = Math.Max(_distance / 300, 1);
        _camera.FarPlaneDistance = _distance * 10 + (_solid?.Length ?? 0) * 4 + 10000;
        _overlay.InvalidateVisual();
    }

    /// <summary>梁の座標 → カメラから見た座標（X 右・Y 上・Z 奥行き）。</summary>
    private Vector3D ToView(Point3D p)
    {
        var d = _model.Transform(p) - _eye;
        return new Vector3D(Vector3D.DotProduct(d, _right), Vector3D.DotProduct(d, _up), Vector3D.DotProduct(d, _look));
    }

    private Point ToScreen(Vector3D v)
    {
        double f = Focal;
        return new Point(ActualWidth / 2 + f * v.X / v.Z, ActualHeight / 2 - f * v.Y / v.Z);
    }

    private double Near => Math.Max(_distance / 300, 1);

    private Point? Project(Point3D p)
    {
        var v = ToView(p);
        return v.Z < Near ? null : ToScreen(v);
    }

    /// <summary>梁と、そのまわりの寸法・文字が入る範囲の 8 隅。</summary>
    private IEnumerable<Point3D> Corners()
    {
        if (_solid is not { } s) yield break;
        double x0 = -70, x1 = s.Length + 70, y = s.B / 2 + 45, z0 = -55, z1 = s.H + 55;
        foreach (double x in new[] { x0, x1 })
            foreach (double yy in new[] { -y, y })
                foreach (double z in new[] { z0, z1 })
                    yield return new Point3D(x, yy, z);
    }

    /// <summary>全体が見える視点に戻す。</summary>
    public void ResetView()
    {
        _userMoved = false;
        _yaw = -20;
        _pitch = MachineOrientation ? 34 : 26;
        FitView();
    }

    /// <summary>今の向きのまま、梁全体が画面に収まる距離と注視点を求める。</summary>
    private void FitView()
    {
        if (_solid is not { } s || ActualWidth < 60 || ActualHeight < 60) { _fitPending = true; return; }
        _fitPending = false;
        var corners = Corners().ToList();
        _target = _model.Transform(new Point3D(s.Length / 2, 0, s.H / 2));
        const double margin = 24;

        (Rect Box, bool Ok) Extent(double distance)
        {
            SetBasis(distance);
            double near = Math.Max(distance / 300, 1);
            double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
            foreach (var c in corners)
            {
                var v = ToView(c);
                if (v.Z < near) return (Rect.Empty, false);
                var p = ToScreen(v);
                x1 = Math.Min(x1, p.X); x2 = Math.Max(x2, p.X); y1 = Math.Min(y1, p.Y); y2 = Math.Max(y2, p.Y);
            }
            bool ok = x1 >= margin && y1 >= margin && x2 <= ActualWidth - margin && y2 <= ActualHeight - margin;
            return (new Rect(x1, y1, x2 - x1, y2 - y1), ok);
        }

        // 斜めから見ると手前の端が大きく写って片寄るので、「収まる最小の距離」と「中央に寄せる」を数回くり返す
        for (int pass = 0; pass < 4; pass++)
        {
            double lo = 20, hi = 5e7;
            for (int i = 0; i < 48; i++)
            {
                double mid = Math.Sqrt(lo * hi);
                if (Extent(mid).Ok) hi = mid; else lo = mid;
            }
            _distance = hi;
            var box = Extent(_distance).Box;
            if (box.IsEmpty) break;
            double dx = box.X + box.Width / 2 - ActualWidth / 2, dy = box.Y + box.Height / 2 - ActualHeight / 2;
            if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1) break;
            double k = _distance / Focal;
            _target += _right * (dx * k) - _up * (dy * k);
        }
        UpdateCamera();
    }

    // ------------------------------------------------------------------ 操作

    private SolidHole? HoleAt(Point p) =>
        VisualTreeHelper.HitTest(_viewport, p) is RayMeshGeometry3DHitTestResult { ModelHit: GeometryModel3D g }
        && _holeModels.TryGetValue(g, out var hole) ? hole : null;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
        _last = _down = e.GetPosition(this);
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!IsMouseCaptured) { ShowHover(HoleAt(p)); return; }
        if (!_dragged && Math.Abs(p.X - _down.X) < 3 && Math.Abs(p.Y - _down.Y) < 3) return;
        _dragged = true;
        double dx = p.X - _last.X, dy = p.Y - _last.Y;
        _last = p;
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _yaw -= dx * 0.4;
            _pitch = Math.Clamp(_pitch + dy * 0.4, -88, 88);
        }
        else if (e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
        {
            double k = _distance / Focal;
            _target += -_right * (dx * k) + _up * (dy * k);
        }
        else return;
        _userMoved = true;
        _hover.Visibility = Visibility.Collapsed;
        UpdateCamera();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (e.ChangedButton == MouseButton.Left && !_dragged && HoleAt(e.GetPosition(this)) is { } hole)
            ColumnPicked?.Invoke(hole.Column);
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _hover.Visibility = Visibility.Collapsed;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_solid == null) return;
        _distance = Math.Clamp(_distance * (e.Delta > 0 ? 1 / 1.15 : 1.15), 30, 5e7);
        _userMoved = true;
        UpdateCamera();
        e.Handled = true;
    }

    private void ShowHover(SolidHole? h)
    {
        if (h == null) { _hover.Visibility = Visibility.Collapsed; return; }
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{h.FaceName}　φ{h.Diameter:0.#}");
        if (h.Manual) sb.Append("　手動"); else if (h.Column.IsAdjusted) sb.Append("　調整済");
        sb.Append(CultureInfo.InvariantCulture, $"\nX={h.X:0.#}（先端から）　Y座={h.Y:0.#}");
        if (h.IsPartner) sb.Append(CultureInfo.InvariantCulture, $"（対の穴：CSV の Y座 {h.Y - _solid!.HolePitch:0.#} ＋ピッチ {_solid.HolePitch:0.#}）");
        foreach (var p in h.Problems) sb.Append("\n⚠ ").Append(p);
        _hover.Text = sb.ToString();
        _hover.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ 線と文字（2D の層）

    private sealed class OverlayLayer : FrameworkElement
    {
        public Action<DrawingContext>? Draw;
        public OverlayLayer() { IsHitTestVisible = false; ClipToBounds = true; }
        protected override void OnRender(DrawingContext dc) => Draw?.Invoke(dc);
    }

    private void DrawOverlay(DrawingContext dc)
    {
        if (_solid is not { } s || ActualWidth < 60 || ActualHeight < 60) return;
        _usedText.Clear();
        double H = s.H, B = s.B, L = s.Length;

        // カメラの位置（梁の座標）：端面が手前を向いているか・ウェブのどちら側を見ているか
        var inverse = _model;
        inverse.Invert();
        var eye = inverse.Transform(_eye);
        double side = eye.Y >= 0 ? 1 : -1;

        // 両端の I 形断面の輪郭。先端は緑。向こうを向いている端は薄く
        DrawSection(dc, 0, eye.X < 0 ? HeadPen : HeadBackPen);
        DrawSection(dc, L, eye.X > L ? OutlinePen : OutlineBackPen);

        // 選択中の列：手前側のフランジの縁に沿った線と、先端からの距離
        if (_selected is { } sel && s.Holes.FirstOrDefault(h => ReferenceEquals(h.Column, sel)) is { } first)
        {
            double y = side * (B / 2 + 2);
            Line(dc, SelectPen, new Point3D(first.X, y, -14), new Point3D(first.X, y, H + 14));
            Text(dc, $"先端から {first.X:0.#}", new Point3D(first.X, y, -30), SelectBrush, 12, true, true);
        }

        Text(dc, "先端", new Point3D(-55, 0, H / 2), HeadBrush, 14, true, false);
        Text(dc, "尾端", new Point3D(L + 55, 0, H / 2), Brushes.DimGray, 14, true, false);

        if (_showDims.IsChecked == true)
        {
            // 右面（上フランジ）：梁の上側　左面（下フランジ）：梁の下側　上面（ウェブ）：見ている側のフランジの縁の外
            Chain(dc, SolidFace.TopFlange, x => new Point3D(x, 0, H + DimGap), x => new Point3D(x, 0, H), new Vector3D(0, 0, 1));
            Chain(dc, SolidFace.BottomFlange, x => new Point3D(x, 0, -DimGap), x => new Point3D(x, 0, 0), new Vector3D(0, 0, -1));
            Chain(dc, SolidFace.Web, x => new Point3D(x, side * (B / 2 + DimGap), H / 2), x => new Point3D(x, side * B / 2, H / 2), new Vector3D(0, side, 0));
        }

        // 面の名前（加工 CSV の面名）。先端の外側に置く。寸法の数字と重なるときは出さない
        Text(dc, "右面（上フランジ）", new Point3D(-55, 0, H + 40), FaceBrush, 12, false, false);
        Text(dc, "左面（下フランジ）", new Point3D(-55, 0, -40), FaceBrush, 12, false, false);
        Text(dc, "上面（ウェブ）", new Point3D(-55, B / 2 + 45, H / 2), FaceBrush, 12, false, false);
    }

    /// <summary>X 位置での I 形断面の外形（12 点。フィレットは省略）。</summary>
    private void DrawSection(DrawingContext dc, double x, Pen pen)
    {
        var s = _solid!;
        double b = s.B / 2, w = s.Tw / 2, h = s.H, tf = s.Tf;
        (double Y, double Z)[] yz =
        {
            (-b, 0), (b, 0), (b, tf), (w, tf), (w, h - tf), (b, h - tf),
            (b, h), (-b, h), (-b, h - tf), (-w, h - tf), (-w, tf), (-b, tf),
        };
        for (int i = 0; i < yz.Length; i++)
        {
            var (y1, z1) = yz[i];
            var (y2, z2) = yz[(i + 1) % yz.Length];
            Line(dc, pen, new Point3D(x, y1, z1), new Point3D(x, y2, z2));
        }
    }

    /// <summary>
    /// 穴間隔の寸法（面ごとに「先端 → 穴の X 位置 → 尾端」の連続寸法）。
    /// 値は加工 CSV に出る X の差。同じ X の穴（対の穴）は 1 か所として数える。
    /// </summary>
    private void Chain(DrawingContext dc, SolidFace face, Func<double, Point3D> onLine, Func<double, Point3D> onSteel, Vector3D outward)
    {
        var s = _solid!;
        var xs = s.Holes.Where(h => h.Face == face).Select(h => Math.Round(h.X, 1)).Distinct().OrderBy(x => x).ToList();
        if (xs.Count == 0) return;
        var stations = new List<double> { 0 };
        stations.AddRange(xs.Where(x => x > 0 && x < s.Length));
        stations.Add(s.Length);

        Line(dc, DimPen, onLine(0), onLine(s.Length));
        foreach (double x in stations) Line(dc, DimPen, onSteel(x), onLine(x) + outward * DimTick);
        for (int i = 0; i + 1 < stations.Count; i++)
        {
            double d = stations[i + 1] - stations[i];
            if (d < 0.05) continue;
            double mid = (stations[i] + stations[i + 1]) / 2;
            string text = d.ToString("0.#", CultureInfo.InvariantCulture);
            // 短い区間が続いて数字が重なるときは、外側へずらす。それでも重なるなら出さない（拡大すれば出る）
            if (!Text(dc, text, onLine(mid) + outward * 14, DimBrush, 11, true, true))
                Text(dc, text, onLine(mid) + outward * 36, DimBrush, 11, true, true);
        }
    }

    /// <summary>カメラの手前（近接面より奥）の部分だけ線を引く。</summary>
    private void Line(DrawingContext dc, Pen pen, Point3D a, Point3D b)
    {
        Vector3D va = ToView(a), vb = ToView(b);
        double near = Near;
        if (va.Z < near && vb.Z < near) return;
        if (va.Z < near) va = vb + (va - vb) * ((vb.Z - near) / (vb.Z - va.Z));
        else if (vb.Z < near) vb = va + (vb - va) * ((va.Z - near) / (va.Z - vb.Z));
        dc.DrawLine(pen, ToScreen(va), ToScreen(vb));
    }

    /// <summary>at を中心に文字を書く。既に書いた文字と重なる・画面の外なら書かずに false。</summary>
    private bool Text(DrawingContext dc, string text, Point3D at, Brush brush, double size, bool bold, bool backing)
    {
        if (Project(at) is not { } p) return false;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var rect = new Rect(p.X - ft.Width / 2 - 2, p.Y - ft.Height / 2, ft.Width + 4, ft.Height);
        if (rect.Right < 0 || rect.Bottom < 0 || rect.Left > ActualWidth || rect.Top > ActualHeight) return false;
        foreach (var used in _usedText)
            if (used.IntersectsWith(rect)) return false;
        _usedText.Add(rect);
        if (backing) dc.DrawRectangle(TextBack, null, rect);
        dc.DrawText(ft, new Point(rect.X + 2, rect.Y));
        return true;
    }
}
