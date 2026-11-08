using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OmenControl.Hardware;

namespace OmenControl.Controls;

/// <summary>
/// Keyboard preview drawn from HP's layout, with the four light bar zones underneath. In paint mode, clicking or
/// dragging over keys raises <see cref="KeyPainted"/>; clicking a light bar zone raises <see cref="ZoneClicked"/>.
/// </summary>
public sealed class KeyboardPreview : FrameworkElement
{
    static readonly Brush ChassisBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)));
    static readonly Pen ChassisPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C)), 1.5));
    static readonly Pen KeyPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x50)), 1));
    static readonly Pen HoverPen = Freeze(new Pen(Brushes.White, 2));
    static readonly Pen ZoneSelectedPen = Freeze(new Pen(Brushes.White, 2.5));
    static readonly Typeface Font = new("Segoe UI Semibold");

    readonly Rect _layoutBounds;
    string? _hover;
    bool _painting;

    public KeyboardPreview()
    {
        var keys = KeyLayout.Keys;
        double l = keys.Min(k => k.Bounds.Left), t = keys.Min(k => k.Bounds.Top);
        double r = keys.Max(k => k.Bounds.Right), b = keys.Max(k => k.Bounds.Bottom);
        _layoutBounds = new Rect(l, t, r - l, b - t);
        Cursor = Cursors.Arrow;
    }

    /// <summary>Colour for a key name; null draws an unlit key.</summary>
    public Func<string, Color?>? KeyColor { get; set; }
    public Color[] ZoneColors { get; set; } = new Color[4];
    public bool ShowLightBar { get; set; } = true;
    public bool LightBarDimmed { get; set; }
    public int SelectedZone { get; set; } = -1;
    public bool PaintEnabled { get; set; }
    public bool ZonesClickable { get; set; }

    public event Action<string>? KeyPainted;
    public event Action<int>? ZoneClicked;

    public void Refresh() => InvalidateVisual();

    // Keyboard occupies the top ~80%, light bar the bottom strip.
    (double scale, Point origin, Rect board, Rect bar) Geometry()
    {
        double barH = ShowLightBar ? 26 : 0, gap = ShowLightBar ? 22 : 0, pad = 18;
        double availW = Math.Max(1, ActualWidth - 2 * pad), availH = Math.Max(1, ActualHeight - 2 * pad - barH - gap);
        double scale = Math.Min(availW / _layoutBounds.Width, availH / _layoutBounds.Height);
        double w = _layoutBounds.Width * scale, h = _layoutBounds.Height * scale;
        var origin = new Point((ActualWidth - w) / 2, pad);
        var board = new Rect(origin.X - 14, origin.Y - 14, w + 28, h + 28);
        var bar = new Rect(origin.X + w * 0.08, board.Bottom + gap, w * 0.84, barH);
        return (scale, origin, board, bar);
    }

    Rect KeyRect(KeyInfo k, double scale, Point o) => new(
        o.X + (k.Bounds.X - _layoutBounds.X) * scale + 1.5, o.Y + (k.Bounds.Y - _layoutBounds.Y) * scale + 1.5,
        Math.Max(1, k.Bounds.Width * scale - 3), Math.Max(1, k.Bounds.Height * scale - 3));

    Rect ZoneRect(Rect bar, int i) => new(bar.X + i * bar.Width / 4 + 2, bar.Y, bar.Width / 4 - 4, bar.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var (scale, o, board, bar) = Geometry();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        dc.DrawRoundedRectangle(ChassisBrush, ChassisPen, board, 10, 10);

        foreach (var k in KeyLayout.Keys)
        {
            var rect = KeyRect(k, scale, o);
            Color? c = KeyColor?.Invoke(k.Name);
            var fill = c is Color col
                ? new SolidColorBrush(Color.FromArgb(0xFF, (byte)(col.R * 0.85), (byte)(col.G * 0.85), (byte)(col.B * 0.85)))
                : new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
            dc.DrawRoundedRectangle(fill, k.Name == _hover && PaintEnabled ? HoverPen : KeyPen, rect, 3, 3);

            string label = KeyLayout.Label(k.Name);
            if (label.Length == 0 || rect.Height < 9) continue;
            double size = Math.Clamp(rect.Height * (label.Length > 2 ? 0.30 : 0.42), 6, 13);
            var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, size,
                Contrast(c), dpi);
            if (text.Width > rect.Width - 2) continue;
            dc.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));
        }

        if (!ShowLightBar) return;
        for (int i = 0; i < 4; i++)
        {
            var z = ZoneRect(bar, i);
            var col = ZoneColors.Length > i ? ZoneColors[i] : Colors.Black;
            byte a = (byte)(LightBarDimmed ? 0x50 : 0xFF);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(a, col.R, col.G, col.B)),
                i == SelectedZone && ZonesClickable ? ZoneSelectedPen : KeyPen, z, 4, 4);
        }
    }

    static Brush Contrast(Color? c)
    {
        if (c is not Color col) return new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
        double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
        return lum > 150 ? Brushes.Black : Brushes.White;
    }

    string? KeyAt(Point p)
    {
        var (scale, o, _, _) = Geometry();
        // Smallest matching rect wins (e.g. split arrow keys).
        return KeyLayout.Keys.Where(k => KeyRect(k, scale, o).Contains(p))
                             .OrderBy(k => k.Bounds.Width * k.Bounds.Height).FirstOrDefault()?.Name;
    }

    int ZoneAt(Point p)
    {
        if (!ShowLightBar) return -1;
        var (_, _, _, bar) = Geometry();
        for (int i = 0; i < 4; i++) if (ZoneRect(bar, i).Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (ZonesClickable && ZoneAt(p) is int z and >= 0) { ZoneClicked?.Invoke(z); return; }
        if (!PaintEnabled || KeyAt(p) is not string key) return;
        _painting = true;
        CaptureMouse();
        KeyPainted?.Invoke(key);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        string? key = KeyAt(p);
        bool overZone = ZonesClickable && ZoneAt(p) >= 0;
        Cursor = (PaintEnabled && key != null) || overZone ? Cursors.Hand : Cursors.Arrow;
        if (key != _hover) { _hover = key; InvalidateVisual(); }
        if (_painting && key != null) KeyPainted?.Invoke(key);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_painting) return;
        _painting = false;
        ReleaseMouseCapture();
        PaintFinished?.Invoke();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }

    /// <summary>Raised when a paint stroke ends (mouse released).</summary>
    public event Action? PaintFinished;

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
