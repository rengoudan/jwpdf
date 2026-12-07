using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using JwSteel.Core;
using JwSteel.Data;

namespace JwSteel.App.Pages;

/// <summary>工事全体の簡易 3D 表示（階を高さ方向に積んで、梁は H 形鋼、柱・連結は箱で描く）。左ドラッグで回転、右ドラッグで移動、ホイールで拡大。</summary>
public partial class View3DPage : UserControl
{
    private readonly Project _project;
    private Point3D _target;
    private double _distance = 20000, _yaw = -35, _pitch = 30, _homeDistance = 20000;
    private Point3D _homeTarget;
    private Point _last;
    private List<Core.Storage.FloorRecord> _floors = new();
    private Dictionary<string, Core.Model.Beam> _beamModels = new();

    private static readonly Color[] FloorColors =
    {
        Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xF5, 0x9E, 0x0B),
        Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x14, 0xB8, 0xA6),
    };

    /// <summary>梁せい（H-200）。上の階の梁の下端 = 階の高さ − 梁せい</summary>
    private const double BeamDepth = 200;
    /// <summary>連結を表す棒の太さ（mm）</summary>
    private const double BraceSize = 30;

    public View3DPage(Project project)
    {
        InitializeComponent();
        _project = project;
        Loaded += (_, _) => { if (_floors.Count == 0) Ui.Run(LoadAsync); };
    }

    private async Task LoadAsync()
    {
        var list = await Services.Store.GetFloorsAsync(_project.Id);
        _floors = new();
        foreach (var f in list)
            if (await Services.Store.LoadFloorAsync(f.Id) is { } full) _floors.Add(full);
        // 穴は単一梁の 3D 表示と同じく、梁モデル（ドリル列＝加工 CSV と同じ計算）から求める
        var (options, _) = await ImportService.OptionsForAsync(_project.CustomerId);
        var floors = _floors;
        _beamModels = await Task.Run(() => floors
            .SelectMany(f => Core.Storage.FloorMapper.ToModel(f, options).Beams)
            .GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First()));
        Build(true);
    }

    private void Option_Click(object sender, RoutedEventArgs e) => Build(false);

    private void Build(bool resetCamera)
    {
        View.Children.Clear();
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x70, 0x70, 0x70)));
        lights.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-0.4, 0.5, -1)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x60, 0x60, 0x60), new Vector3D(0.6, -0.3, -0.4)));
        View.Children.Add(new ModelVisual3D { Content = lights });
        if (_floors.Count == 0) { InfoText.Text = "解析済みの階がありません。"; return; }

        double height = Services.Config.Ui.FloorHeight;
        var bounds = Rect3D.Empty;
        var pillarMesh = new MeshGeometry3D();
        var braceMesh = new MeshGeometry3D();
        var holeMeshes = new Dictionary<Color, MeshGeometry3D>();
        int beams = 0, holes = 0;
        for (int i = 0; i < _floors.Count; i++)
        {
            var f = _floors[i];
            double s = f.Scale, z = (i + 1) * height;
            var mesh = new MeshGeometry3D();
            foreach (var b in f.Beams)
            {
                double angle = b.Direction switch { BeamDirection.Horizontal => 0, BeamDirection.Vertical => 90, _ => b.Angle };
                double length = b.Length > 0 ? b.Length : Math.Max(b.Width, b.Height) * s;
                beams++;
                if (_beamModels.TryGetValue(b.Id, out var beam) && beam.IsAxisAligned && beam.Length > 0)
                {
                    // 起点の端面（水平は左端、垂直は下端）から製品長だけ描く。穴の X はこの端面からの距離
                    double rad = angle * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
                    double ox = (beam.IsHorizontal ? beam.StartFace : beam.Center) * s, oy = (beam.IsHorizontal ? beam.Center : beam.StartFace) * s;
                    AddHBeam(mesh, ox + cos * beam.Length / 2, oy + sin * beam.Length / 2, z, beam.Length, b.WidthClass, angle);
                    if (ShowHoles.IsChecked != true || beam.IsParent) continue;
                    var solid = Core.Output.BeamSolid.Build(beam);
                    foreach (var h in solid.Holes)
                    {
                        var (p, q) = solid.Axis(h, 1);
                        Point3D World((double X, double Y, double Z) v) => new(ox + v.X * cos - v.Y * sin, oy + v.X * sin + v.Y * cos, z - solid.H + v.Z);
                        var color = Controls.Beam3DView.HoleColorOf(h);
                        if (!holeMeshes.TryGetValue(color, out var hm)) holeMeshes[color] = hm = new MeshGeometry3D();
                        Controls.Beam3DView.AddCylinder(hm, World(p), World(q), h.Diameter / 2, 16);
                        holes++;
                    }
                    continue;
                }
                AddHBeam(mesh, b.CenterX * s, b.CenterY * s, z, length, b.WidthClass, angle);
            }
            bounds.Union(mesh.Bounds);
            View.Children.Add(new ModelVisual3D { Content = Model(mesh, FloorColors[i % FloorColors.Length]) });

            // 柱は梁（H 形鋼）の上フランジの上に立ち、上の階の梁の下端まで伸びる
            double pillarHeight = Math.Max(height - BeamDepth, 100), pillarZ = z + pillarHeight / 2;
            if (ShowPillars.IsChecked == true)
                foreach (var p in f.Pillars)
                {
                    if (p.Kind == PillarKind.K)
                    {
                        AddBox(pillarMesh, p.FirstX * s, p.FirstY * s, pillarZ, 100, 100, pillarHeight, 0);
                        AddBox(pillarMesh, p.LastX * s, p.LastY * s, pillarZ, 100, 100, pillarHeight, 0);
                    }
                    else AddBox(pillarMesh, p.X * s, p.Y * s, pillarZ, 100, 100, pillarHeight, 0);
                }
            if (ShowBraces.IsChecked == true)
                foreach (var br in f.Braces)
                {
                    double x1 = br.StartX * s, y1 = br.StartY * s, x2 = br.EndX * s, y2 = br.EndY * s;
                    double len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                    if (len < 1) continue;
                    // 連結の両端は梁の下フランジの下面（加工 CSV の左面）に付く
                    AddBox(braceMesh, (x1 + x2) / 2, (y1 + y2) / 2, z - BeamDepth - BraceSize / 2, len, BraceSize, BraceSize, Math.Atan2(y2 - y1, x2 - x1) * 180 / Math.PI);
                }
        }
        if (pillarMesh.Positions.Count > 0) bounds.Union(pillarMesh.Bounds);
        if (pillarMesh.Positions.Count > 0) View.Children.Add(new ModelVisual3D { Content = Model(pillarMesh, Color.FromRgb(0x6B, 0x72, 0x80)) });
        if (braceMesh.Positions.Count > 0) View.Children.Add(new ModelVisual3D { Content = Model(braceMesh, Color.FromRgb(0xDC, 0x26, 0x26)) });
        foreach (var (color, hm) in holeMeshes) View.Children.Add(new ModelVisual3D { Content = Model(hm, color) });
        InfoText.Text = $"{_floors.Count} 階・梁 {beams} 本・穴 {holes} 個（階の高さ {height:0} mm）　左ドラッグ：回転　右ドラッグ：移動　ホイール：拡大";

        if (!resetCamera || bounds.IsEmpty) { UpdateCamera(); return; }
        _homeTarget = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
        _homeDistance = Math.Max(Math.Max(bounds.SizeX, bounds.SizeY), bounds.SizeZ) * 1.6 + 2000;
        ResetCamera();
    }

    private static GeometryModel3D Model(MeshGeometry3D mesh, Color color)
    {
        mesh.Freeze();
        var material = new DiffuseMaterial(new SolidColorBrush(color));
        material.Freeze();
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }

    /// <summary>
    /// H 形鋼の梁。設計図（平面図）に見えている面が上フランジ（加工 CSV の右面）なので、
    /// フランジは水平（幅 B が平面図の梁幅）、ウェブは鉛直に立つ。上フランジの上面が zTop。
    /// </summary>
    private static void AddHBeam(MeshGeometry3D mesh, double cx, double cy, double zTop, double length, BeamWidthClass widthClass, double angleDeg)
    {
        var (h, b, tw, tf) = Core.Model.Beam.SectionOf(widthClass);
        AddBox(mesh, cx, cy, zTop - tf / 2, length, b, tf, angleDeg);          // 上フランジ（右面）
        AddBox(mesh, cx, cy, zTop - h / 2, length, tw, h - 2 * tf, angleDeg);  // ウェブ（上面）
        AddBox(mesh, cx, cy, zTop - h + tf / 2, length, b, tf, angleDeg);      // 下フランジ（左面）
    }

    // 箱の 6 面（外から見て反時計回り）。面ごとに頂点を分けて、面が平らに見えるようにする
    private static readonly int[][] BoxFaces =
    {
        new[] { 0, 3, 2, 1 }, new[] { 4, 5, 6, 7 }, new[] { 0, 1, 5, 4 },
        new[] { 3, 7, 6, 2 }, new[] { 0, 4, 7, 3 }, new[] { 1, 2, 6, 5 },
    };

    /// <summary>中心 (cx, cy, cz)、長さ（X 方向）・幅（Y 方向）・高さの箱を、Z 軸まわりに angle 度回して追加する。</summary>
    private static void AddBox(MeshGeometry3D mesh, double cx, double cy, double cz, double length, double width, double height, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        double hl = length / 2, hw = width / 2, hh = height / 2;
        var corners = new[]
        {
            (-hl, -hw, -hh), (hl, -hw, -hh), (hl, hw, -hh), (-hl, hw, -hh),
            (-hl, -hw, hh), (hl, -hw, hh), (hl, hw, hh), (-hl, hw, hh),
        }.Select(c => new Point3D(cx + c.Item1 * cos - c.Item2 * sin, cy + c.Item1 * sin + c.Item2 * cos, cz + c.Item3)).ToArray();
        foreach (var face in BoxFaces)
        {
            int i = mesh.Positions.Count;
            foreach (int c in face) mesh.Positions.Add(corners[c]);
            mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 1); mesh.TriangleIndices.Add(i + 2);
            mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 2); mesh.TriangleIndices.Add(i + 3);
        }
    }

    private void ResetCamera()
    {
        _target = _homeTarget;
        _distance = _homeDistance;
        _yaw = -35;
        _pitch = 30;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180;
        var offset = new Vector3D(Math.Cos(pitch) * Math.Sin(yaw), -Math.Cos(pitch) * Math.Cos(yaw), Math.Sin(pitch)) * _distance;
        Camera.Position = _target + offset;
        Camera.LookDirection = -offset;
        Camera.UpDirection = new Vector3D(0, 0, 1);
        Camera.NearPlaneDistance = Math.Max(_distance / 500, 10);
        Camera.FarPlaneDistance = _distance * 20 + 100000;
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => ResetCamera();

    private void Surface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _last = e.GetPosition(Surface);
        Surface.CaptureMouse();
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Surface.IsMouseCaptured) return;
        var p = e.GetPosition(Surface);
        double dx = p.X - _last.X, dy = p.Y - _last.Y;
        _last = p;
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _yaw -= dx * 0.4;
            _pitch = Math.Clamp(_pitch + dy * 0.4, -5, 89);
        }
        else if (e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
        {
            var look = Camera.LookDirection;
            look.Normalize();
            var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
            right.Normalize();
            var up = Vector3D.CrossProduct(right, look);
            double k = _distance / Math.Max(Surface.ActualHeight, 100) * 0.9;
            _target += -right * dx * k + up * dy * k;
        }
        UpdateCamera();
    }

    private void Surface_MouseUp(object sender, MouseButtonEventArgs e) => Surface.ReleaseMouseCapture();

    private void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _distance = Math.Clamp(_distance * (e.Delta > 0 ? 1 / 1.15 : 1.15), 500, 5_000_000);
        UpdateCamera();
    }
}
