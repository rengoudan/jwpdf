using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using JwSteel.Core.Analysis;

namespace JwSteel.App.Controls;

/// <summary>
/// 縮図に重ねる図形（解析で識別した梁の矩形・柱・切断の三角形など。図面座標）。
/// Closed なら閉じた多角形（Fill なら塗る）、そうでなければ折れ線（4 点なら 2 本の線＝×）。
/// </summary>
public sealed record OverlayItem(Point[] Points, Color Color, bool Closed, bool Fill, double Width)
{
    /// <summary>図形の中に書く文字（梁番号など）。画面上で収まる大きさのときだけ描く。</summary>
    public string? Label { get; init; }
    /// <summary>true なら、点を 2 つずつ別の線として描く（× 印）。</summary>
    public bool Pairs { get; init; }
}

/// <summary>
/// jww 図面の縮図。図面全体を灰色で描き、その上に線色ごとの強調（レイヤー）、今注目している色（Active）、
/// 解析で識別した図形（Overlay）、1 つずつ現れる図形（Reveal）、指している図形（Focus）、梁の芯々寸法を重ねる。
/// 操作：ホイールで拡大縮小（カーソル位置が中心）、ドラッグで移動、ダブルクリックで全体表示。
/// 図面（下の絵）は描いた結果を画像として持ち、再生や強調のたびには描き直さない。
/// </summary>
public sealed class PreviewCanvas : FrameworkElement
{
    private readonly DrawingVisual _base = new();
    private readonly DrawingVisual _top = new();
    private readonly VisualCollection _visuals;
    private readonly BitmapCache _cache = new() { SnapsToDevicePixels = true };
    private readonly TranslateTransform _dragShift = new();

    private PreviewGeometry? _geo;
    private (double MinX, double MinY, double MaxX, double MaxY)? _bounds;
    private readonly Dictionary<int, Geometry> _lineGeo = new(), _solidGeo = new();
    private readonly Dictionary<int, List<Point>> _texts = new();

    private readonly Dictionary<int, Color> _layers = new();
    private (int Color, Color Display)? _active;
    private List<(OverlayItem Style, Geometry Geometry)>? _overlay;
    private IReadOnlyList<OverlayItem>? _overlayItems;

    private IReadOnlyList<OverlayItem>? _reveal;
    private Geometry[]? _revealGeo;
    private int _revealCount, _revealBoldFrom;
    private IReadOnlyList<OverlayItem>? _focus;

    private IReadOnlyList<DimensionSpan>? _dims;
    private Rect _dimFigure;
    private (bool Horizontal, double A, double B)? _hotDim;
    private (double X, double Y) _extraMargin;
    private const double DimLayerPitch = 22;

    private double _zoom = 1;
    private Vector _pan;
    private Point? _dragFrom;
    private Vector _dragStartPan;
    private bool _userMoved;

    private static readonly Typeface Face = new("Yu Gothic UI");
    private static readonly Brush GrayFill = Frozen(Color.FromRgb(215, 215, 215));
    private static readonly Color GrayLine = Color.FromRgb(200, 200, 200);
    private static readonly Color DimColor = Color.FromRgb(150, 150, 150);
    private static readonly Color DimHotColor = Color.FromRgb(30, 140, 230);

    /// <summary>図形が無いときの表示</summary>
    public string EmptyText { get; set; } = "図面を読み込んでいます…";

    /// <summary>マウスの位置（図面座標。図面の外・データなしなら null）</summary>
    public event Action<Point?>? WorldMouseMove;

    public PreviewCanvas()
    {
        _visuals = new VisualCollection(this) { _base, _top };
        _base.CacheMode = _cache;
        _base.Transform = _dragShift;
        _top.Transform = _dragShift;
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => RedrawAll();
        Loaded += (_, _) => { _cache.RenderAtScale = VisualTreeHelper.GetDpi(this).DpiScaleX; RedrawAll(); };
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen FrozenPen(Color c, double width)
    {
        var p = new Pen(Frozen(c), width) { LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        _cache.RenderAtScale = newDpi.DpiScaleX;
        RedrawAll();
    }

    // ------------------------------------------------------------------ 図形

    public bool HasGeometry => _geo != null;

    public void SetGeometry(PreviewGeometry geo)
    {
        _geo = geo;
        _bounds = geo.Bounds();
        _lineGeo.Clear();
        _solidGeo.Clear();
        _texts.Clear();
        foreach (var g in geo.Lines.GroupBy(l => l.Color))
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
                foreach (var l in g)
                {
                    ctx.BeginFigure(new Point(l.X1, l.Y1), false, false);
                    ctx.LineTo(new Point(l.X2, l.Y2), true, false);
                }
            sg.Freeze();
            _lineGeo[g.Key] = sg;
        }
        foreach (var g in geo.Solids.GroupBy(s => s.Color))
        {
            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = sg.Open())
                foreach (var s in g)
                {
                    if (s.Points.Length < 3) continue;
                    ctx.BeginFigure(new Point(s.Points[0].X, s.Points[0].Y), true, true);
                    for (int i = 1; i < s.Points.Length; i++) ctx.LineTo(new Point(s.Points[i].X, s.Points[i].Y), false, false);
                }
            sg.Freeze();
            _solidGeo[g.Key] = sg;
        }
        foreach (var g in geo.Texts.GroupBy(t => t.Color))
            _texts[g.Key] = g.Select(t => new Point(t.X, t.Y)).ToList();
        _userMoved = false;
        ResetView();
    }

    /// <summary>色 color を display で強調し続ける（採用済みの役割の色）。</summary>
    public void SetLayers(IEnumerable<(int Color, Color Display)> layers)
    {
        _layers.Clear();
        foreach (var (c, d) in layers)
            if (c >= 0) _layers[c] = d;
        RedrawBase();
    }

    /// <summary>今注目している色（null で解除）。ある間、レイヤーは淡く描く。</summary>
    public void SetActive((int Color, Color Display)? active)
    {
        if (active is { Color: < 0 }) active = null;
        if (active == _active) return;
        _active = active;
        RedrawBase();
    }

    /// <summary>図形を重ねる（null で消す）。重ねている間、線色のレイヤーは淡く描く。</summary>
    public void SetOverlay(IReadOnlyList<OverlayItem>? items)
    {
        if (ReferenceEquals(items, _overlayItems)) return;
        _overlayItems = items;
        _overlay = items is { Count: > 0 } ? Group(items) : null;
        RedrawBase();
    }

    /// <summary>同じ色・太さ・種類の図形を 1 つのジオメトリにまとめる（図形は数千個になる）。</summary>
    private static List<(OverlayItem, Geometry)> Group(IReadOnlyList<OverlayItem> items)
    {
        var result = new List<(OverlayItem, Geometry)>();
        foreach (var g in items.Where(i => i.Points.Length >= 2).GroupBy(i => (i.Color, i.Width, i.Closed, i.Fill)))
        {
            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = sg.Open())
                foreach (var it in g) AddFigures(ctx, it);
            sg.Freeze();
            result.Add((g.First(), sg));
        }
        return result;
    }

    private static void AddFigures(StreamGeometryContext ctx, OverlayItem it)
    {
        var p = it.Points;
        if (it.Pairs)
        {
            for (int i = 0; i + 1 < p.Length; i += 2)
            {
                ctx.BeginFigure(p[i], false, false);
                ctx.LineTo(p[i + 1], true, false);
            }
            return;
        }
        bool closed = it.Closed && p.Length >= 3;
        ctx.BeginFigure(p[0], closed && it.Fill, closed);
        for (int i = 1; i < p.Length; i++) ctx.LineTo(p[i], true, false);
    }

    private static Geometry One(OverlayItem it)
    {
        var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = sg.Open()) AddFigures(ctx, it);
        sg.Freeze();
        return sg;
    }

    /// <summary>順に現す図形を設定する（まだ 1 つも現れていない状態）。null で消す。</summary>
    public void SetReveal(IReadOnlyList<OverlayItem>? items)
    {
        _reveal = items;
        _revealGeo = items?.Select(One).ToArray();
        _revealCount = _revealBoldFrom = 0;
        RedrawTop();
    }

    /// <summary>先頭から count 個を現す。boldFrom 以降（今回現れた分）は太く描く。</summary>
    public void RevealTo(int count, int boldFrom)
    {
        if (_reveal == null) return;
        _revealCount = Math.Clamp(count, 0, _reveal.Count);
        _revealBoldFrom = Math.Clamp(boldFrom, 0, _revealCount);
        RedrawTop();
    }

    /// <summary>指している図形（マウスで指した梁・記録で指した要確認の梁など）。</summary>
    public void SetFocus(IReadOnlyList<OverlayItem>? items)
    {
        if (ReferenceEquals(items, _focus)) return;
        _focus = items;
        RedrawTop();
    }

    /// <summary>寸法を設定する（null で消す）。figure = 梁と柱の範囲（図面座標）。段数に合わせて周りの余白を取る。</summary>
    public void SetDimensions(IReadOnlyList<DimensionSpan>? dims, Rect figure)
    {
        dims = dims is { Count: > 0 } ? dims : null;
        if (ReferenceEquals(dims, _dims) && figure == _dimFigure) return;
        _dims = dims;
        _dimFigure = figure;
        // 水平梁の寸法は上下、垂直梁の寸法は左右に並ぶので、余白は向きごとに段数で決める
        double Margin(bool horizontal)
        {
            int n = _dims?.Where(d => d.Horizontal == horizontal).Select(d => d.Layer + 1).DefaultIfEmpty(0).Max() ?? 0;
            return n > 0 ? n * DimLayerPitch + 26 : 0;
        }
        var margin = (Margin(false), Margin(true));
        if (margin != _extraMargin)
        {
            _extraMargin = margin;
            RedrawAll();
        }
        else RedrawTop();
    }

    /// <summary>強調する寸法（指している梁の芯々）。</summary>
    public void SetHotDimension((bool Horizontal, double A, double B)? hot)
    {
        if (hot == _hotDim) return;
        _hotDim = hot;
        RedrawTop();
    }

    // ------------------------------------------------------------------ 表示の範囲

    public void ResetView()
    {
        _zoom = 1;
        _pan = default;
        RedrawAll();
    }

    /// <summary>
    /// 表示範囲を r（図面座標）に合わせる。onlyIfUntouched なら、利用者が拡大縮小・移動した後は何もしない。
    /// </summary>
    public void FitTo(Rect r, bool onlyIfUntouched = true)
    {
        if (_geo == null || (r.Width <= 0 && r.Height <= 0)) return;
        if (onlyIfUntouched && _userMoved) return;
        double m = Math.Max(r.Width, r.Height) * 0.06;
        _bounds = (r.Left - m, r.Top - m, r.Right + m, r.Bottom + m);
        ResetView();
    }

    /// <summary>図面 → 画面。図形が無い・小さすぎるときは null。</summary>
    private Matrix? MakeMatrix()
    {
        if (_geo == null || _bounds is not { } b || ActualWidth < 20 || ActualHeight < 20) return null;
        double mx = Math.Min(12 + _extraMargin.X, ActualWidth / 4), my = Math.Min(12 + _extraMargin.Y, ActualHeight / 4);
        double w = Math.Max(b.MaxX - b.MinX, 1e-3), h = Math.Max(b.MaxY - b.MinY, 1e-3);
        double s = Math.Min((ActualWidth - 2 * mx) / w, (ActualHeight - 2 * my) / h);
        double ox = (ActualWidth - w * s) / 2, oy = (ActualHeight - h * s) / 2;
        // jww は Y 上向き → 画面は Y 下向き
        var m = new Matrix(s, 0, 0, -s, ox - b.MinX * s, oy + b.MaxY * s);
        m.Scale(_zoom, _zoom);
        m.Translate(_pan.X, _pan.Y);
        return m;
    }

    /// <summary>画面の 1 ピクセルが図面座標でいくつか（指す許容範囲に使う）</summary>
    public double WorldPerPixel => MakeMatrix() is { } m ? 1 / Math.Max(1e-12, Math.Abs(m.M11)) : 0;

    private Point? ToWorld(Point p)
    {
        if (MakeMatrix() is not { HasInverse: true } m) return null;
        m.Invert();
        return m.Transform(p);
    }

    // ------------------------------------------------------------------ 操作

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_geo == null) return;
        double f = e.Delta > 0 ? 1.25 : 0.8;
        double next = Math.Clamp(_zoom * f, 0.5, 400);
        f = next / _zoom;
        if (Math.Abs(f - 1) < 1e-4) return;
        _zoom = next;
        _userMoved = true;
        // カーソル位置の図形が動かないように：T' = m − f (m − T)
        var p = e.GetPosition(this);
        _pan = new Vector(p.X - f * (p.X - _pan.X), p.Y - f * (p.Y - _pan.Y));
        RedrawAll();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ResetView(); return; }
        _dragFrom = e.GetPosition(this);
        _dragStartPan = _pan;
        CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragFrom is not { } from)
        {
            WorldMouseMove?.Invoke(_geo == null ? null : ToWorld(p));
            return;
        }
        // ドラッグ中は描いてある絵をずらすだけ（離したら描き直す）
        _pan = _dragStartPan + (p - from);
        _dragShift.X = _pan.X - _dragStartPan.X;
        _dragShift.Y = _pan.Y - _dragStartPan.Y;
        if (_pan != _dragStartPan) _userMoved = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragFrom == null) return;
        _dragFrom = null;
        ReleaseMouseCapture();
        Cursor = null;
        _dragShift.X = _dragShift.Y = 0;
        RedrawAll();
    }

    protected override void OnMouseLeave(MouseEventArgs e) => WorldMouseMove?.Invoke(null);

    // ------------------------------------------------------------------ 描画

    private void RedrawAll()
    {
        RedrawBase();
        RedrawTop();
    }

    /// <summary>下の絵：図面（灰色）・採用済みの色・注目している色・識別した図形。</summary>
    private void RedrawBase()
    {
        using (var dc = _base.RenderOpen())
        {
            var area = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.DrawRectangle(Brushes.White, null, area);
            if (MakeMatrix() is not { } m)
            {
                if (ActualWidth >= 20 && ActualHeight >= 20)
                {
                    var ft = Text(_geo == null ? EmptyText : "表示できる図形がありません", 13, Brushes.Gray);
                    dc.DrawText(ft, new Point((ActualWidth - ft.Width) / 2, (ActualHeight - ft.Height) / 2));
                }
            }
            else
            {
                double px = 1 / Math.Abs(m.M11); // 画面の 1px（図面座標）
                dc.PushClip(new RectangleGeometry(area));
                dc.PushTransform(new MatrixTransform(m));
                var gray = FrozenPen(GrayLine, px);
                foreach (var g in _lineGeo.Values) dc.DrawGeometry(null, gray, g);
                foreach (var g in _solidGeo.Values) dc.DrawGeometry(GrayFill, null, g);

                // Active がある間は採用済みの色を淡く（今の候補を目立たせる）。識別した図形を重ねるときはさらに淡く
                bool overlay = _overlay != null;
                byte alpha = (byte)(overlay ? 55 : _active == null ? 230 : 110);
                foreach (var (color, display) in _layers)
                {
                    if (_active?.Color == color) continue;
                    DrawColor(dc, m, color, Color.FromArgb(alpha, display.R, display.G, display.B), (overlay ? 1 : 1.4) * px, 3 * px);
                }
                if (_active is { } a)
                    DrawColor(dc, m, a.Color, Color.FromArgb((byte)(overlay ? 150 : 255), a.Display.R, a.Display.G, a.Display.B), (overlay ? 1.4 : 2.2) * px, 5 * px);

                if (_overlay != null)
                    foreach (var (style, geometry) in _overlay)
                    {
                        Brush? fill = style.Closed && style.Fill
                            ? Frozen(Color.FromArgb(Math.Min(style.Color.A, (byte)90), style.Color.R, style.Color.G, style.Color.B)) : null;
                        dc.DrawGeometry(fill, FrozenPen(style.Color, style.Width * px), geometry);
                    }
                dc.Pop();
                if (_overlayItems != null)
                    foreach (var it in _overlayItems)
                        if (it.Label != null) DrawLabel(dc, m, it, false);
                dc.Pop();
            }
        }
    }

    private void DrawColor(DrawingContext dc, Matrix m, int color, Color display, double width, double dot)
    {
        var brush = Frozen(display);
        if (_lineGeo.TryGetValue(color, out var lines)) dc.DrawGeometry(null, FrozenPen(display, width), lines);
        if (_solidGeo.TryGetValue(color, out var solids)) dc.DrawGeometry(brush, null, solids);
        if (_texts.TryGetValue(color, out var texts))
            foreach (var p in texts) dc.DrawRectangle(brush, null, new Rect(p.X - dot / 2, p.Y - dot / 2, dot, dot));
    }

    /// <summary>上の絵：現れた図形・指している図形・寸法（再生や強調のたびに描き直す）。</summary>
    private void RedrawTop()
    {
        using var dc = _top.RenderOpen();
        if (MakeMatrix() is not { } m) return;
        double px = 1 / Math.Abs(m.M11);
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.PushClip(new RectangleGeometry(area));
        if (_reveal != null && _revealGeo != null && _revealCount > 0)
        {
            dc.PushTransform(new MatrixTransform(m));
            for (int i = 0; i < _revealCount; i++) DrawItem(dc, _reveal[i], _revealGeo[i], px, i >= _revealBoldFrom, 1.6);
            dc.Pop();
            for (int i = 0; i < _revealCount; i++)
                if (_reveal[i].Label != null) DrawLabel(dc, m, _reveal[i], i >= _revealBoldFrom);
        }
        if (_focus is { Count: > 0 })
        {
            dc.PushTransform(new MatrixTransform(m));
            foreach (var it in _focus)
                if (it.Points.Length >= 2) DrawItem(dc, it, One(it), px, true, 0);
            dc.Pop();
            foreach (var it in _focus)
                if (it.Label != null) DrawLabel(dc, m, it, true);
        }
        if (_dims != null) DrawDimensions(dc, m);
        dc.Pop();
    }

    /// <summary>図形 1 つ。bold なら太く濃く（今現れた・指している図形）。</summary>
    private static void DrawItem(DrawingContext dc, OverlayItem it, Geometry geometry, double px, bool bold, double extraWidth)
    {
        var c = it.Color;
        var line = bold ? Color.FromRgb(c.R, c.G, c.B) : c;
        Brush? fill = it.Closed && it.Fill ? Frozen(Color.FromArgb(bold ? (byte)120 : Math.Min(c.A, (byte)90), c.R, c.G, c.B)) : null;
        dc.DrawGeometry(fill, FrozenPen(line, (it.Width + (bold ? extraWidth : 0)) * px), geometry);
    }

    private readonly Dictionary<(string, bool), FormattedText> _labels = new();

    private FormattedText Text(string text, double size, Brush brush, bool bold = false) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? new Typeface(Face.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal) : Face,
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static readonly Brush LabelFore = Frozen(Color.FromRgb(60, 60, 60));
    private static readonly Brush LabelBack = Frozen(Color.FromArgb(190, 255, 255, 255));
    private static readonly Brush LabelBackBold = Frozen(Color.FromArgb(235, 255, 255, 255));

    /// <summary>図形の中に文字を書く（収まらなければ書かない。縦長なら縦書き）。</summary>
    private void DrawLabel(DrawingContext dc, Matrix m, OverlayItem it, bool bold)
    {
        double x1 = double.MaxValue, x2 = double.MinValue, y1 = double.MaxValue, y2 = double.MinValue;
        foreach (var q in it.Points)
        {
            var p = m.Transform(q);
            x1 = Math.Min(x1, p.X); x2 = Math.Max(x2, p.X); y1 = Math.Min(y1, p.Y); y2 = Math.Max(y2, p.Y);
        }
        if (x2 < 0 || y2 < 0 || x1 > ActualWidth || y1 > ActualHeight) return;
        double w = x2 - x1, h = y2 - y1;
        bool horizontal = w >= h;
        double along = horizontal ? w : h, across = horizontal ? h : w;
        if (along < 24 && !bold) return;
        if (!_labels.TryGetValue((it.Label!, bold), out var ft))
            _labels[(it.Label!, bold)] = ft = Text(it.Label!, 10.5, bold ? Brushes.Black : LabelFore);
        // 長さが足りなければ書かない。梁の幅が細いときは梁の横に書く（重なっても読めるよう白抜き）
        if (along < ft.Width + 4 && !bold) return;
        dc.PushTransform(new TranslateTransform((x1 + x2) / 2, (y1 + y2) / 2));
        if (!horizontal) dc.PushTransform(new RotateTransform(-90));
        double ty = across >= ft.Height ? -ft.Height / 2 : -across / 2 - ft.Height;
        var rect = new Rect(-ft.Width / 2, ty, ft.Width, ft.Height);
        dc.DrawRectangle(bold ? LabelBackBold : LabelBack, null, rect);
        dc.DrawText(ft, rect.TopLeft);
        if (!horizontal) dc.Pop();
        dc.Pop();
    }

    private void DrawDimensions(DrawingContext dc, Matrix m)
    {
        var c1 = m.Transform(_dimFigure.TopLeft);
        var c2 = m.Transform(_dimFigure.BottomRight);
        double left = Math.Min(c1.X, c2.X), right = Math.Max(c1.X, c2.X), top = Math.Min(c1.Y, c2.Y), bottom = Math.Max(c1.Y, c2.Y);
        var pen = FrozenPen(DimColor, 1);
        var hotPen = FrozenPen(DimHotColor, 2);
        Brush brush = pen.Brush, hotBrush = hotPen.Brush;
        var b = _bounds!.Value;
        double tol = Math.Max(1e-6, (b.MaxX - b.MinX + b.MaxY - b.MinY) * 1e-6);
        bool Hot(DimensionSpan d) =>
            _hotDim is { } h && h.Horizontal == d.Horizontal && Math.Abs(h.A - d.A) <= tol && Math.Abs(h.B - d.B) <= tol;

        void One(DimensionSpan d, bool hot)
        {
            double off = DimLayerPitch * (d.Layer + 1);
            var p = hot ? hotPen : pen;
            var br = hot ? hotBrush : brush;
            var ft = Text(d.Text, hot ? 13 : 12, br, hot);
            const double gap = 3, dot = 2.5;
            if (d.Horizontal)
            {
                double a = m.Transform(new Point(d.A, 0)).X, e = m.Transform(new Point(d.B, 0)).X;
                // 図面の上（Y 大）＝画面の上
                double at = d.High ? top - off : bottom + off;
                dc.DrawLine(p, new Point(a, at), new Point(e, at));
                dc.DrawEllipse(br, null, new Point(a, at), dot, dot);
                dc.DrawEllipse(br, null, new Point(e, at), dot, dot);
                if (Math.Abs(e - a) < ft.Width * 0.6) return; // 狭すぎて読めない数字は書かない
                dc.DrawText(ft, new Point((a + e) / 2 - ft.Width / 2, d.High ? at - gap - ft.Height : at + gap));
            }
            else
            {
                double a = m.Transform(new Point(0, d.A)).Y, e = m.Transform(new Point(0, d.B)).Y;
                double at = d.High ? right + off : left - off;
                dc.DrawLine(p, new Point(at, a), new Point(at, e));
                dc.DrawEllipse(br, null, new Point(at, a), dot, dot);
                dc.DrawEllipse(br, null, new Point(at, e), dot, dot);
                if (Math.Abs(e - a) < ft.Width * 0.6) return;
                double cx = d.High ? at + gap + ft.Height / 2 : at - gap - ft.Height / 2;
                dc.PushTransform(new TranslateTransform(cx, (a + e) / 2));
                dc.PushTransform(new RotateTransform(-90));
                dc.DrawText(ft, new Point(-ft.Width / 2, -ft.Height / 2));
                dc.Pop();
                dc.Pop();
            }
        }
        foreach (var d in _dims!) if (!Hot(d)) One(d, false);
        foreach (var d in _dims!) if (Hot(d)) One(d, true); // 強調する寸法は最後に（隠れない）
    }
}
