using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Flux;

/// <summary>
/// The keyboard in the key editor: keys drawn from the app's layout, each lit in its preview colour.
/// Click selects a key, Ctrl+click (or a click with Multi-select on) adds or removes one, and dragging a
/// box selects every key it touches. Selected keys get a white outline; keys with their own effect a
/// small dot.
/// </summary>
public sealed class KeyboardView : FrameworkElement
{
    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(nameof(Editor), typeof(KeyEditor), typeof(KeyboardView),
        new PropertyMetadata(null, (d, e) => ((KeyboardView)d).OnEditorChanged((KeyEditor?)e.OldValue, (KeyEditor?)e.NewValue)));

    public KeyEditor? Editor { get => (KeyEditor?)GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    static readonly Color KeyBase = Color.FromRgb(0x1D, 0x1D, 0x25), Unlit = Color.FromRgb(0x26, 0x26, 0x30);
    static readonly Brush DecorBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x1D)));
    static readonly Pen DecorPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x3A))), 1));
    static readonly Pen SelectPen = Freeze(new Pen(Brushes.White, 2.5));
    static readonly Pen SelectGlow = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(110, 0x8B, 0x70, 0xFF))), 7));
    static readonly Pen HoverPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255))), 1.5));
    static readonly Brush BoxFill = Freeze(new SolidColorBrush(Color.FromArgb(40, 0x8B, 0x70, 0xFF)));
    static readonly Pen BoxPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 0x8B, 0x70, 0xFF))), 1));
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public KeyboardView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    void OnEditorChanged(KeyEditor? old, KeyEditor? now)
    {
        if (old != null) { old.FrameChanged -= Redraw; old.SelectionChanged -= Redraw; old.LayoutChanged -= Redraw; }
        if (now != null) { now.FrameChanged += Redraw; now.SelectionChanged += Redraw; now.LayoutChanged += Redraw; }
        Redraw();
    }

    void Redraw() => InvalidateVisual();

    // ---- geometry: key units -> pixels, centred and scaled to fit ----

    double _unit, _ox, _oy;

    void Fit(KeyLayout l)
    {
        const double pad = 12;
        _unit = Math.Max(1, Math.Min((ActualWidth - 2 * pad) / l.Width, (ActualHeight - 2 * pad) / l.Height));
        _ox = (ActualWidth - l.Width * _unit) / 2;
        _oy = (ActualHeight - l.Height * _unit) / 2;
    }

    Rect KeyRectPx(KeyRect k)
    {
        double gap = _unit * 0.07;
        return new Rect(_ox + k.X * _unit + gap / 2, _oy + k.Y * _unit + gap / 2, Math.Max(1, k.W * _unit - gap), Math.Max(1, k.H * _unit - gap));
    }

    int HitKey(Point p)
    {
        var l = Editor?.Layout;
        if (l == null) return -1;
        Fit(l);
        foreach (var k in l.Keys) if (KeyRectPx(k).Contains(p)) return k.Index;
        return -1;
    }

    // ---- drawing ----

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hit-testable everywhere
        var ed = Editor;
        var l = ed?.Layout;
        if (ed == null || l == null) return;
        Fit(l);
        double radius = _unit * 0.12, dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var frame = ed.CurrentFrame;

        foreach (var d in l.Decor)
        {
            var r = KeyRectPx(d);
            dc.DrawRoundedRectangle(DecorBrush, DecorPen, r, radius, radius);
            DrawLabel(dc, d.Label, r, Color.FromRgb(0x55, 0x55, 0x66), dpi);
        }

        var selected = ed.Selected;
        foreach (var k in l.Keys)
        {
            var r = KeyRectPx(k);
            Color c = Unlit;
            bool lit = false;
            if (frame != null && k.Index * 3 + 2 < frame.Length)
            {
                c = Color.FromRgb(frame[k.Index * 3], frame[k.Index * 3 + 1], frame[k.Index * 3 + 2]);
                lit = c.R + c.G + c.B > 0;
            }
            // The keycap: dark, washed with the key's light; a brighter rim like the LED glowing around it.
            var fill = lit ? Mix(KeyBase, c, 0.78) : KeyBase;
            var rim = lit ? Color.FromArgb(230, c.R, c.G, c.B) : Unlit;
            var fb = new SolidColorBrush(fill); fb.Freeze();
            var rb = new SolidColorBrush(rim); rb.Freeze();
            var rp = new Pen(rb, Math.Max(1, _unit * 0.035)); rp.Freeze();
            dc.DrawRoundedRectangle(fb, rp, r, radius, radius);

            double lum = (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255;
            DrawLabel(dc, k.Label, r, lum > 0.62 ? Color.FromArgb(220, 20, 20, 26) : Color.FromArgb(230, 245, 245, 250), dpi);

            if (ed.HasOwnEffect(k.Index))
            {
                double dot = Math.Max(2.5, _unit * 0.055);
                dc.DrawEllipse(Brushes.White, DotPen,
                    new Point(r.Right - dot * 2.2, r.Top + dot * 2.2), dot, dot);
            }
            if (selected.Contains(k.Index))
            {
                var o = r; o.Inflate(2, 2);
                dc.DrawRoundedRectangle(null, SelectGlow, o, radius + 2, radius + 2);
                dc.DrawRoundedRectangle(null, SelectPen, o, radius + 2, radius + 2);
            }
            else if (k.Index == _hover && !_dragging) dc.DrawRoundedRectangle(null, HoverPen, r, radius, radius);
        }

        if (_dragging)
            dc.DrawRectangle(BoxFill, BoxPen, new Rect(_dragFrom, _dragTo));
    }

    // Labels only change with the size of the keyboard, so their text is laid out once, not 30 times a second.
    readonly Dictionary<(string, Color, int), FormattedText> _labels = new();
    double _labelsUnit, _labelsDpi;

    static readonly Pen DotPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 1));
    static Pen Frozen(Pen p) { p.Freeze(); return p; }

    void DrawLabel(DrawingContext dc, string label, Rect r, Color color, double dpi)
    {
        if (label.Length == 0) return;
        if (_labelsUnit != _unit || _labelsDpi != dpi || _labels.Count > 2000) { _labels.Clear(); _labelsUnit = _unit; _labelsDpi = dpi; }
        var key = (label, color, (int)Math.Round(r.Width));
        if (!_labels.TryGetValue(key, out var text))
        {
            double size = Math.Clamp(_unit * (label.Length > 3 ? 0.19 : 0.23), 7, 16);
            var brush = new SolidColorBrush(color); brush.Freeze();
            text = _labels[key] = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, dpi)
            {
                MaxTextWidth = Math.Max(1, r.Width - 4), MaxLineCount = 1, Trimming = TextTrimming.None,
            };
        }
        // Top-left like a keycap legend, centred on 1u keys.
        double x = r.Width <= _unit * 1.05 ? r.Left + (r.Width - text.Width) / 2 : r.Left + _unit * 0.16;
        dc.DrawText(text, new Point(x, r.Top + _unit * 0.12));
    }

    static Color Mix(Color a, Color b, double k) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    // ---- mouse ----

    Point _dragFrom, _dragTo;
    bool _pressed, _dragging;
    int _hover = -1;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        _pressed = true;
        _dragging = false;
        _dragFrom = _dragTo = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_pressed)
        {
            _dragTo = p;
            if (!_dragging && (Math.Abs(p.X - _dragFrom.X) > 5 || Math.Abs(p.Y - _dragFrom.Y) > 5)) _dragging = true;
            if (_dragging) InvalidateVisual();
            return;
        }
        int h = HitKey(p);
        if (h != _hover) { _hover = h; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover != -1) { _hover = -1; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        ReleaseMouseCapture();
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var ed = Editor;
        if (ed?.Layout is { } l)
        {
            if (_dragging)
            {
                Fit(l);
                var box = new Rect(_dragFrom, _dragTo);
                ed.SelectBox(l.Keys.Where(k => box.IntersectsWith(KeyRectPx(k))).Select(k => k.Index).ToList(), ctrl);
            }
            else ed.Click(HitKey(e.GetPosition(this)), ctrl);
        }
        _dragging = false;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_pressed) { _pressed = false; _dragging = false; InvalidateVisual(); }
    }
}
