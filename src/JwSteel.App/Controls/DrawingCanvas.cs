using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using JwSteel.Core.Output;
using Drawing = JwSteel.Core.Output.Drawing;

namespace JwSteel.App.Controls;

public sealed class WorldMouseEventArgs : EventArgs
{
    public Point World { get; init; }
    public object? Tag { get; init; }
    public int ClickCount { get; init; }
    public MouseButton Button { get; init; }
    /// <summary>true にすると、左ドラッグでの画面移動をしない（呼び出し側がドラッグを扱う）。</summary>
    public bool Handled { get; set; }
}

/// <summary>
/// <see cref="Drawing"/> を表示するキャンバス。ホイールで拡大縮小、ドラッグで移動、ダブルクリック（中ボタン）で全体表示。
/// 座標は図面と同じ（Y は上向き）。
/// </summary>
public sealed class DrawingCanvas : FrameworkElement
{
    private Drawing? _drawing;
    private double _zoom = 1, _originX, _originY; // 画面 = ((x - originX) * zoom, (originY - y) * zoom)
    private bool _fitPending = true;
    private Point _dragStart;
    private bool _panning, _clientDrag;
    private readonly HashSet<object> _highlight = new(ReferenceEqualityComparer.Instance);
    private static readonly Typeface Face = new("Meiryo UI");
    private static readonly Brush HighlightBrush = Frozen(Color.FromRgb(0xFF, 0x7A, 0x00));
    private static readonly Brush Paper = Brushes.White;

    public event EventHandler<WorldMouseEventArgs>? WorldMouseDown;
    public event EventHandler<WorldMouseEventArgs>? WorldMouseMove;
    public event EventHandler<WorldMouseEventArgs>? WorldMouseUp;

    /// <summary>図形の上に重ねて描くもの（選択枠など）。引数は描画先と「図面→画面」の変換。</summary>
    public Action<DrawingContext, Func<double, double, Point>, double>? Overlay { get; set; }

    private Func<DrawItem, bool>? _filter;

    /// <summary>表示する図形を絞る（false の図形は描かず、クリックの対象にもしない）。null なら全部表示。</summary>
    public Func<DrawItem, bool>? Filter
    {
        get => _filter;
        set { _filter = value; InvalidateVisual(); }
    }

    public DrawingCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => { if (_fitPending) Fit(); };
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public Drawing? Source
    {
        get => _drawing;
        set { _drawing = value; _fitPending = true; Fit(); }
    }

    /// <summary>表示位置を保ったまま図形だけ差し替える。</summary>
    public void Replace(Drawing drawing)
    {
        bool first = _drawing == null;
        _drawing = drawing;
        if (first) { _fitPending = true; Fit(); } else InvalidateVisual();
    }

    public void SetHighlight(IEnumerable<object>? tags)
    {
        _highlight.Clear();
        if (tags != null) foreach (var t in tags) _highlight.Add(t);
        InvalidateVisual();
    }

    public double Zoom => _zoom;

    public Point ToScreen(double x, double y) => new((x - _originX) * _zoom, (_originY - y) * _zoom);
    public Point ToWorld(Point screen) => new(screen.X / _zoom + _originX, _originY - screen.Y / _zoom);

    public void Fit()
    {
        var b = _drawing?.Bounds();
        if (b == null || ActualWidth < 10 || ActualHeight < 10) { InvalidateVisual(); return; }
        var (minX, minY, maxX, maxY) = b.Value;
        double w = Math.Max(maxX - minX, 1e-6), h = Math.Max(maxY - minY, 1e-6);
        _zoom = Math.Min((ActualWidth - 40) / w, (ActualHeight - 40) / h);
        if (_zoom <= 0 || double.IsNaN(_zoom) || double.IsInfinity(_zoom)) _zoom = 1;
        _originX = minX - (ActualWidth / _zoom - w) / 2;
        _originY = maxY + (ActualHeight / _zoom - h) / 2;
        _fitPending = false;
        InvalidateVisual();
    }

    /// <summary>指定の範囲が画面に入るように移動・拡大する。</summary>
    public void ZoomTo(double minX, double minY, double maxX, double maxY, double margin = 0.35)
    {
        if (ActualWidth < 10 || ActualHeight < 10) return;
        double w = Math.Max(maxX - minX, 1e-6), h = Math.Max(maxY - minY, 1e-6);
        double mw = w * margin + 2, mh = h * margin + 2;
        _zoom = Math.Min(ActualWidth / (w + mw * 2), ActualHeight / (h + mh * 2));
        _originX = (minX + maxX) / 2 - ActualWidth / _zoom / 2;
        _originY = (minY + maxY) / 2 + ActualHeight / _zoom / 2;
        _fitPending = false;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ 描画

    private readonly Dictionary<(int, int, bool), Pen> _pens = new();

    private Pen PenFor(DrawItem item, bool highlight)
    {
        var key = (item.Color, item.Style, highlight);
        if (_pens.TryGetValue(key, out var pen)) return pen;
        pen = new Pen(highlight ? HighlightBrush : JwPalette.Brush(item.Color), highlight ? 2.6 : 1);
        switch (item.Style)
        {
            case 2: case 3: case 4: pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0); break;
            case 5: case 6: case 7: pen.DashStyle = new DashStyle(new double[] { 10, 3, 2, 3 }, 0); break;
            case 8: case 9: pen.DashStyle = new DashStyle(new double[] { 10, 3, 2, 3, 2, 3 }, 0); break;
        }
        pen.Freeze();
        _pens[key] = pen;
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Paper, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var d = _drawing;
        if (d == null) return;
        double minX = _originX, maxX = _originX + ActualWidth / _zoom;
        double maxY = _originY, minY = _originY - ActualHeight / _zoom;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var filter = _filter;
        foreach (var item in d.Items)
        {
            if (filter != null && !filter(item)) continue;
            bool hi = item.Tag != null && _highlight.Contains(item.Tag);
            switch (item)
            {
                case DrawLine l:
                    if (Math.Max(l.X1, l.X2) < minX || Math.Min(l.X1, l.X2) > maxX || Math.Max(l.Y1, l.Y2) < minY || Math.Min(l.Y1, l.Y2) > maxY) break;
                    dc.DrawLine(PenFor(item, hi), ToScreen(l.X1, l.Y1), ToScreen(l.X2, l.Y2));
                    break;
                case DrawCircle c:
                    if (c.X + c.Radius < minX || c.X - c.Radius > maxX || c.Y + c.Radius < minY || c.Y - c.Radius > maxY) break;
                    dc.DrawEllipse(null, PenFor(item, hi), ToScreen(c.X, c.Y), Math.Max(c.Radius * _zoom, 0.8), Math.Max(c.Radius * _zoom, 0.8));
                    break;
                case DrawArc a:
                    DrawArcItem(dc, a, PenFor(item, hi));
                    break;
                case DrawDot p:
                    dc.DrawEllipse(JwPalette.Brush(item.Color), null, ToScreen(p.X, p.Y), 1.5, 1.5);
                    break;
                case DrawSolid s:
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(ToScreen(s.A.X, s.A.Y), true, true);
                        ctx.LineTo(ToScreen(s.B.X, s.B.Y), false, false);
                        ctx.LineTo(ToScreen(s.C.X, s.C.Y), false, false);
                        ctx.LineTo(ToScreen(s.D.X, s.D.Y), false, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(hi ? HighlightBrush : JwPalette.Brush(item.Color), null, g);
                    break;
                }
                case DrawText t:
                    DrawTextItem(dc, t.X, t.Y, t.Text, t.SizeY, t.Angle, item.Color, dpi, hi);
                    break;
                case DrawDim m:
                {
                    var pen = PenFor(item, hi);
                    dc.DrawLine(pen, ToScreen(m.X1, m.Y1), ToScreen(m.X2, m.Y2));
                    var dot = JwPalette.Brush(m.DotColor);
                    dc.DrawEllipse(dot, null, ToScreen(m.X1, m.Y1), 1.6, 1.6);
                    dc.DrawEllipse(dot, null, ToScreen(m.X2, m.Y2), 1.6, 1.6);
                    double tx, ty;
                    if (m.TextAt is not null) { tx = m.TextAt.X; ty = m.TextAt.Y; }
                    else { tx = (m.X1 + m.X2) / 2; ty = (m.Y1 + m.Y2) / 2; }
                    DrawTextItem(dc, tx, ty, m.Text, m.SizeY, m.TextAngle, item.Color, dpi, hi);
                    break;
                }
            }
        }
        Overlay?.Invoke(dc, ToScreen, _zoom);
    }

    private void DrawArcItem(DrawingContext dc, DrawArc a, Pen pen)
    {
        double start = a.Sweep >= 0 ? a.Start : a.Start + a.Sweep, sweep = Math.Abs(a.Sweep);
        if (sweep >= Math.PI * 2 - 1e-9)
        {
            dc.DrawEllipse(null, pen, ToScreen(a.X, a.Y), a.Radius * _zoom, a.Radius * _zoom);
            return;
        }
        var p0 = ToScreen(a.X + a.Radius * Math.Cos(start), a.Y + a.Radius * Math.Sin(start));
        var p1 = ToScreen(a.X + a.Radius * Math.Cos(start + sweep), a.Y + a.Radius * Math.Sin(start + sweep));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            // 図面で反時計回り = 画面（Y 反転）では Counterclockwise のまま見えるよう、方向を指定する
            ctx.ArcTo(p1, new Size(a.Radius * _zoom, a.Radius * _zoom), 0, sweep > Math.PI, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    private void DrawTextItem(DrawingContext dc, double x, double y, string text, double sizeY, double angle, int color, double dpi, bool highlight)
    {
        if (string.IsNullOrEmpty(text)) return;
        double px = sizeY * _zoom;
        if (px < 3.2) return; // 読めない大きさは描かない
        var p = ToScreen(x, y);
        if (p.X < -600 || p.Y < -200 || p.X > ActualWidth + 200 || p.Y > ActualHeight + 600) return;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, px * 1.05,
            highlight ? HighlightBrush : JwPalette.Brush(color), dpi);
        bool rotated = Math.Abs(angle) > 1e-6;
        if (rotated) dc.PushTransform(new RotateTransform(-angle, p.X, p.Y));
        dc.DrawText(ft, new Point(p.X, p.Y - ft.Baseline));
        if (rotated) dc.Pop();
    }

    // ------------------------------------------------------------------ マウス

    /// <summary>位置に最も近い「タグ付き」の図形のタグ（許容は画面の px）。</summary>
    public object? HitTag(Point screen, double tolerance = 6)
    {
        var d = _drawing;
        if (d == null) return null;
        var w = ToWorld(screen);
        double tol = tolerance / _zoom, best = double.MaxValue;
        object? found = null;
        foreach (var item in d.Items)
        {
            if (item.Tag == null || (_filter != null && !_filter(item))) continue;
            double dist = item switch
            {
                DrawLine l => SegmentDistance(w.X, w.Y, l.X1, l.Y1, l.X2, l.Y2),
                DrawCircle c => Math.Max(0, Math.Sqrt(Sq(w.X - c.X) + Sq(w.Y - c.Y)) - c.Radius),
                DrawDim m => SegmentDistance(w.X, w.Y, m.X1, m.Y1, m.X2, m.Y2),
                DrawText t => Math.Sqrt(Sq(w.X - t.X) + Sq(w.Y - t.Y)),
                _ => double.MaxValue,
            };
            if (dist <= tol && dist < best) { best = dist; found = item.Tag; }
        }
        return found;
    }

    private static double Sq(double v) => v * v;

    private static double SegmentDistance(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1, len = dx * dx + dy * dy;
        double t = len < 1e-18 ? 0 : Math.Clamp(((px - x1) * dx + (py - y1) * dy) / len, 0, 1);
        return Math.Sqrt(Sq(px - (x1 + t * dx)) + Sq(py - (y1 + t * dy)));
    }

    private WorldMouseEventArgs Args(MouseEventArgs e, MouseButton button, int clicks, bool hit)
    {
        var p = e.GetPosition(this);
        return new WorldMouseEventArgs { World = ToWorld(p), Tag = hit ? HitTag(p) : null, ClickCount = clicks, Button = button };
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        var w = ToWorld(p);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2), 1e-4, 1e5);
        _originX = w.X - p.X / _zoom;
        _originY = w.Y + p.Y / _zoom;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ChangedButton == MouseButton.Middle && e.ClickCount == 2) { Fit(); return; }
        _dragStart = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Left)
        {
            var args = Args(e, MouseButton.Left, e.ClickCount, true);
            WorldMouseDown?.Invoke(this, args);
            _clientDrag = args.Handled;
            _panning = !args.Handled;
        }
        else if (e.ChangedButton is MouseButton.Middle)
        {
            _panning = true;
            _clientDrag = false;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            WorldMouseDown?.Invoke(this, Args(e, MouseButton.Right, e.ClickCount, true));
            return;
        }
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (IsMouseCaptured && _panning)
        {
            _originX -= (p.X - _dragStart.X) / _zoom;
            _originY += (p.Y - _dragStart.Y) / _zoom;
            _dragStart = p;
            InvalidateVisual();
            return;
        }
        WorldMouseMove?.Invoke(this, new WorldMouseEventArgs { World = ToWorld(p), Handled = IsMouseCaptured && _clientDrag });
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        bool client = _clientDrag;
        _panning = _clientDrag = false;
        if (client) WorldMouseUp?.Invoke(this, new WorldMouseEventArgs { World = ToWorld(e.GetPosition(this)), Button = e.ChangedButton });
    }
}
