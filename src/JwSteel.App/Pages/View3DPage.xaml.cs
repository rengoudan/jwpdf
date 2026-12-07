using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using JwSteel.Core;
using JwSteel.Data;

namespace JwSteel.App.Pages;

/// <summary>工事全体の簡易 3D 表示（階を高さ方向に積んで、梁・柱・連結を箱で描く）。左ドラッグで回転、右ドラッグで移動、ホイールで拡大。</summary>
public partial class View3DPage : UserControl
{
    private readonly Project _project;
    private Point3D _target;
    private double _distance = 20000, _yaw = -35, _pitch = 30, _homeDistance = 20000;
    private Point3D _homeTarget;
    private Point _last;
    private List<Core.Storage.FloorRecord> _floors = new();

    private static readonly Color[] FloorColors =
    {
        Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xF5, 0x9E, 0x0B),
        Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x14, 0xB8, 0xA6),
    };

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
        int beams = 0;
        for (int i = 0; i < _floors.Count; i++)
        {
            var f = _floors[i];
            double s = f.Scale, z = (i + 1) * height;
            var mesh = new MeshGeometry3D();
            foreach (var b in f.Beams)
            {
                double angle = b.Direction switch { BeamDirection.Horizontal => 0, BeamDirection.Vertical => 90, _ => b.Angle };
                double length = b.Length > 0 ? b.Length : Math.Max(b.Width, b.Height) * s;
                AddBox(mesh, b.CenterX * s, b.CenterY * s, z - 100, length, Math.Max(b.SectionWidth, 60), 200, angle);
                beams++;
            }
            bounds.Union(mesh.Bounds);
            View.Children.Add(new ModelVisual3D { Content = Model(mesh, FloorColors[i % FloorColors.Length]) });

            if (ShowPillars.IsChecked == true)
                foreach (var p in f.Pillars)
                {
                    if (p.Kind == PillarKind.K)
                    {
                        AddBox(pillarMesh, p.FirstX * s, p.FirstY * s, z - height / 2 - 100, 100, 100, height - 200, 0);
                        AddBox(pillarMesh, p.LastX * s, p.LastY * s, z - height / 2 - 100, 100, 100, height - 200, 0);
                    }
                    else AddBox(pillarMesh, p.X * s, p.Y * s, z - height / 2 - 100, 100, 100, height - 200, 0);
                }
            if (ShowBraces.IsChecked == true)
                foreach (var br in f.Braces)
                {
                    double x1 = br.StartX * s, y1 = br.StartY * s, x2 = br.EndX * s, y2 = br.EndY * s;
                    double len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                    if (len < 1) continue;
                    AddBox(braceMesh, (x1 + x2) / 2, (y1 + y2) / 2, z - 30, len, 30, 30, Math.Atan2(y2 - y1, x2 - x1) * 180 / Math.PI);
                }
        }
        if (pillarMesh.Positions.Count > 0) View.Children.Add(new ModelVisual3D { Content = Model(pillarMesh, Color.FromRgb(0x6B, 0x72, 0x80)) });
        if (braceMesh.Positions.Count > 0) View.Children.Add(new ModelVisual3D { Content = Model(braceMesh, Color.FromRgb(0xDC, 0x26, 0x26)) });
        InfoText.Text = $"{_floors.Count} 階・梁 {beams} 本（階の高さ {height:0} mm）　左ドラッグ：回転　右ドラッグ：移動　ホイール：拡大";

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

    /// <summary>中心 (cx, cy, cz)、長さ（X 方向）・幅（Y 方向）・高さの箱を、Z 軸まわりに angle 度回して追加する。</summary>
    private static void AddBox(MeshGeometry3D mesh, double cx, double cy, double cz, double length, double width, double height, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        double hl = length / 2, hw = width / 2, hh = height / 2;
        int start = mesh.Positions.Count;
        foreach (var (x, y, z) in new[]
                 {
                     (-hl, -hw, -hh), (hl, -hw, -hh), (hl, hw, -hh), (-hl, hw, -hh),
                     (-hl, -hw, hh), (hl, -hw, hh), (hl, hw, hh), (-hl, hw, hh),
                 })
            mesh.Positions.Add(new Point3D(cx + x * cos - y * sin, cy + x * sin + y * cos, cz + z));
        int[] idx = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        foreach (int i in idx) mesh.TriangleIndices.Add(start + i);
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
