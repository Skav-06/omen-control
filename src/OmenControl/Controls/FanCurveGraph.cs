using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OmenControl.Controls;

/// <summary>
/// HP-style fan curve: a 10x10 grid with 9 draggable points, 5 C apart from <see cref="StartTemp"/>; Y is fan
/// speed Min..Max. Every point is labelled with its temperature, and the hovered or dragged point shows its value.
/// </summary>
public sealed class FanCurveGraph : FrameworkElement
{
    const double Pad = 2, LabelHeight = 24;
    static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), 1));
    static readonly Pen FramePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0)), 1.5));
    static readonly Pen LinePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4A, 0x6F, 0xF0)), 2.5));
    static readonly Brush PointFill = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0x6F, 0xF0)));
    static readonly Brush PointActive = Freeze(new SolidColorBrush(Color.FromRgb(0x8F, 0xB0, 0xFF)));
    static readonly Pen PointRing = Freeze(new Pen(Brushes.White, 2));
    static readonly Brush MarkerBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)));
    static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)));
    static readonly Brush BubbleBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x26, 0x26, 0x26)));
    static readonly Typeface Font = new("Segoe UI");

    int[] _points = new int[9];
    int _drag = -1, _hover = -1;
    double _markerTemp = -1;

    public event Action<int[]>? CurveChanged;

    public int[] Points
    {
        get => (int[])_points.Clone();
        set { _points = (int[])value.Clone(); InvalidateVisual(); }
    }

    /// <summary>Temperature of the first point; points are 5 C apart.</summary>
    public int StartTemp { get; set; } = 50;

    /// <summary>Formats a point's value for the hover bubble, e.g. "40% · 2900 RPM".</summary>
    public Func<int, string>? ValueFormatter { get; set; }

    /// <summary>Current reference temperature, drawn as a vertical marker.</summary>
    public double MarkerTemp
    {
        get => _markerTemp;
        set { _markerTemp = value; InvalidateVisual(); }
    }

    Rect Plot => new(Pad, Pad, Math.Max(0, ActualWidth - 2 * Pad), Math.Max(0, ActualHeight - 2 * Pad - LabelHeight));

    int TempAt(int i) => StartTemp + 5 * i;

    // Points sit on grid columns 1..n of n+1, one cell in from each edge (HP's layout).
    int Columns => _points.Length + 1;

    Point PointAt(int i)
    {
        var r = Plot;
        double x = r.Left + r.Width * (i + 1) / Columns;
        double y = r.Bottom - r.Height * _points[i] / 100.0;
        return new Point(x, y);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Plot;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        for (int i = 1; i < Columns; i++)
            dc.DrawLine(GridPen, new Point(r.Left + r.Width * i / Columns, r.Top), new Point(r.Left + r.Width * i / Columns, r.Bottom));
        for (int i = 1; i < 10; i++)
            dc.DrawLine(GridPen, new Point(r.Left, r.Top + r.Height * i / 10), new Point(r.Right, r.Top + r.Height * i / 10));
        dc.DrawRectangle(null, FramePen, r);

        // Temperature label under every point.
        for (int i = 0; i < _points.Length; i++)
        {
            var text = Text($"{TempAt(i)}°", _points.Length > 10 ? 11 : 12, i == _drag || i == _hover ? Brushes.White : LabelBrush, dpi);
            double x = PointAt(i).X - text.Width / 2;
            dc.DrawText(text, new Point(x, r.Bottom + 5));
        }

        // The plot spans one cell either side of the points: StartTemp - 5 .. last point + 5.
        double left = StartTemp - 5;
        if (_markerTemp >= left)
        {
            double t = Math.Clamp((_markerTemp - left) / (Columns * 5.0), 0, 1);
            double x = r.Left + r.Width * t;
            dc.DrawRectangle(MarkerBrush, null, new Rect(x - 1, r.Top, 2, r.Height));
        }

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(PointAt(0), false, false);
            for (int i = 1; i < _points.Length; i++) g.LineTo(PointAt(i), true, false);
        }
        dc.DrawGeometry(null, LinePen, geo);
        for (int i = 0; i < _points.Length; i++)
            dc.DrawEllipse(i == _drag || i == _hover ? PointActive : PointFill, PointRing, PointAt(i), 6, 6);

        int active = _drag >= 0 ? _drag : _hover;
        if (active >= 0) DrawBubble(dc, active, r, dpi);
    }

    void DrawBubble(DrawingContext dc, int i, Rect r, double dpi)
    {
        string value = ValueFormatter?.Invoke(_points[i]) ?? $"{_points[i]}%";
        var text = Text($"{TempAt(i)}°C  ·  {value}", 12.5, Brushes.White, dpi);
        var p = PointAt(i);
        double w = text.Width + 16, h = text.Height + 8;
        double x = Math.Clamp(p.X - w / 2, r.Left, r.Right - w);
        double y = p.Y - h - 12 < r.Top ? p.Y + 12 : p.Y - h - 12;
        dc.DrawRoundedRectangle(BubbleBg, null, new Rect(x, y, w, h), 4, 4);
        dc.DrawText(text, new Point(x + 8, y + 4));
    }

    static FormattedText Text(string s, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, size, brush, dpi);

    int Nearest(Point p) => Enumerable.Range(0, _points.Length).OrderBy(i => Math.Abs(PointAt(i).X - p.X)).First();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _drag = Nearest(p);
        CaptureMouse();
        Move(p);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag >= 0) Move(p);
        else
        {
            int h = Nearest(p);
            if (h != _hover) { _hover = h; InvalidateVisual(); }
        }
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag < 0) return;
        _hover = _drag;
        _drag = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
        CurveChanged?.Invoke(Points);
    }

    void Move(Point p)
    {
        var r = Plot;
        int v = (int)Math.Round(Math.Clamp((r.Bottom - p.Y) / r.Height, 0, 1) * 100);
        // A fan curve must never fall as temperature rises.
        _points[_drag] = v;
        for (int i = _drag + 1; i < _points.Length; i++) _points[i] = Math.Max(_points[i], v);
        for (int i = _drag - 1; i >= 0; i--) _points[i] = Math.Min(_points[i], v);
        InvalidateVisual();
    }

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
