using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Flux;

/// <summary>
/// A colour setting ("x-format": "color"): a swatch button that opens a picker with a hue bar, a shade
/// bar (black, through the pure colour, to white), a hex box and a preview. Matching a colour and making it
/// a little darker or lighter is one drag on the shade bar. <see cref="Hex"/> is "#RRGGBB" and binds
/// two-way to the setting's string value.
/// </summary>
public sealed class ColorPicker : UserControl
{
    public static readonly DependencyProperty HexProperty = DependencyProperty.Register(nameof(Hex), typeof(string), typeof(ColorPicker),
        new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorPicker)d).OnHexChanged()));

    public string Hex { get => (string)GetValue(HexProperty); set => SetValue(HexProperty, value); }

    const double BarW = 232, BarH = 12, Thumb = 18, Pad = 14;

    double _h;                   // hue, 0-360
    double _shade = 0.5;         // 0 = black, 0.5 = the pure hue, 1 = white
    bool _self;                  // Hex is being set by the picker itself
    DateTime _closedAt;

    readonly Button _button;
    readonly Border _swatch, _preview;
    readonly TextBlock _label;
    readonly Popup _popup;
    readonly Rectangle _shadeBar;
    readonly Grid _hue, _shadeArea;
    readonly Ellipse _hueThumb, _shadeThumb;
    readonly TextBox _hexBox;

    public ColorPicker()
    {
        Focusable = false;

        // ---- the button in the settings row ----
        _swatch = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                               BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), Margin = new Thickness(0, 0, 10, 0) };
        _label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas, Segoe UI") };
        var chevron = new TextBlock { Text = "", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 1, 0, 0),
                                      FontFamily = (FontFamily)(TryFindResource("IconFont") ?? new FontFamily("Segoe MDL2 Assets")) };
        var content = new DockPanel();
        DockPanel.SetDock(_swatch, Dock.Left);
        DockPanel.SetDock(chevron, Dock.Right);
        content.Children.Add(_swatch);
        content.Children.Add(chevron);
        content.Children.Add(_label);
        _button = new Button
        {
            Width = 170, Height = 34, Padding = new Thickness(8, 0, 10, 0), Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = "Pick a colour",
        };
        if (TryFindResource("SecondaryButton") is Style bs) _button.Style = bs;
        _button.Click += (_, _) =>
        {
            // Clicking the button while the picker is open closes it (StaysOpen=false) and must not reopen it.
            if (DateTime.UtcNow - _closedAt > TimeSpan.FromMilliseconds(250)) _popup!.IsOpen = true;
        };

        // ---- hue bar ----
        var stops = new GradientStopCollection();
        for (int i = 0; i <= 6; i++) stops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
        var hueBar = new Rectangle { RadiusX = BarH / 2, RadiusY = BarH / 2, Height = BarH, Fill = new LinearGradientBrush(stops, 0) };
        _hueThumb = NewThumb();
        _hue = NewBarArea(hueBar, _hueThumb, new Thickness(0));
        Drag(_hue, p => { _h = Math.Clamp(p.X / BarW, 0, 1) * 360; Commit(); });

        // ---- shade bar: black, the pure hue, white ----
        _shadeBar = new Rectangle { RadiusX = BarH / 2, RadiusY = BarH / 2, Height = BarH };
        _shadeThumb = NewThumb();
        _shadeArea = NewBarArea(_shadeBar, _shadeThumb, new Thickness(0, 14, 0, 0));
        Drag(_shadeArea, p => { _shade = Math.Clamp(p.X / BarW, 0, 1); Commit(); });

        // ---- hex box + preview (for an exact value) ----
        _hexBox = new TextBox { Width = 92, Height = 34, FontFamily = new FontFamily("Consolas, Segoe UI"), MaxLength = 7,
                                VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Hex colour, e.g. 59FF00" };
        _hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ApplyHexBox(); e.Handled = true; }
        };
        _hexBox.LostKeyboardFocus += (_, _) => ApplyHexBox();
        _preview = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), Margin = new Thickness(14, 0, 0, 0) };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        bottom.Children.Add(_hexBox);
        bottom.Children.Add(_preview);

        var panel = new StackPanel();
        panel.Children.Add(_hue);
        panel.Children.Add(_shadeArea);
        panel.Children.Add(bottom);

        var card = new Border
        {
            Child = panel, Padding = new Thickness(Pad), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Background = TryFindResource("Surface") as Brush ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x26)),
            BorderBrush = TryFindResource("FieldBorder") as Brush ?? Brushes.Gray,
            Margin = new Thickness(8, 6, 8, 8),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.5 },
        };
        _popup = new Popup
        {
            Child = card, PlacementTarget = _button, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
        };
        _popup.Opened += (_, _) =>
        {
            // Right-align the picker under the button (settings controls sit at the right edge of the window).
            _popup.HorizontalOffset = _button.ActualWidth - (BarW + 2 * Pad + 2 + 16) + 8;
            Refresh();
        };
        _popup.Closed += (_, _) => { ApplyHexBox(); _closedAt = DateTime.UtcNow; };
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _popup.IsOpen = false; e.Handled = true; } };

        var root = new Grid();
        root.Children.Add(_button);
        root.Children.Add(_popup);
        Content = root;

        OnHexChanged();
    }

    /// <summary>A round thumb: a white ring filled with the colour under it.</summary>
    static Ellipse NewThumb() => new Ellipse
    {
        Width = Thumb, Height = Thumb, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.7 },
    };

    /// <summary>A bar with its thumb, in an area tall enough to grab the thumb.</summary>
    static Grid NewBarArea(Rectangle bar, Ellipse thumb, Thickness margin)
    {
        var g = new Grid { Width = BarW, Height = Thumb + 2, Margin = margin, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        g.Children.Add(bar);
        g.Children.Add(thumb);
        return g;
    }

    /// <summary>Press, drag and release on an area, with the mouse captured so dragging past the edge keeps working.</summary>
    static void Drag(FrameworkElement area, Action<Point> at)
    {
        area.MouseLeftButtonDown += (_, e) => { area.CaptureMouse(); at(e.GetPosition(area)); e.Handled = true; };
        area.MouseMove += (_, e) => { if (area.IsMouseCaptured) at(e.GetPosition(area)); };
        area.MouseLeftButtonUp += (_, e) => { area.ReleaseMouseCapture(); e.Handled = true; };
    }

    void ApplyHexBox()
    {
        if (!TryParse(_hexBox.Text, out var c)) { _hexBox.Text = (Hex ?? "").TrimStart('#'); return; }
        SetFromColor(c);
        _self = true; // keep the exact typed colour, even one between the shades the bars can make
        try { Hex = ToHex(c); }
        finally { _self = false; }
        Refresh();
    }

    /// <summary>The picker changed the colour: write it to Hex (and so to the setting).</summary>
    void Commit()
    {
        _self = true;
        try { Hex = ToHex(Current()); }
        finally { _self = false; }
        Refresh();
    }

    void OnHexChanged()
    {
        if (_self) return;
        if (TryParse(Hex, out var c)) SetFromColor(c);
        Refresh();
    }

    /// <summary>The colour at the current hue and shade.</summary>
    Color Current()
    {
        var pure = FromHsv(_h, 1, 1);
        return _shade <= 0.5 ? Mix(Colors.Black, pure, _shade * 2) : Mix(pure, Colors.White, (_shade - 0.5) * 2);
    }

    /// <summary>
    /// Places the hue and shade thumbs for a colour. Exact for pure colours, their darker shades and lighter
    /// tints; other colours (greyish ones) land on the nearest shade, and Hex keeps the exact value until
    /// the bars are dragged.
    /// </summary>
    void SetFromColor(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        if (d > 0) // grey keeps the current hue
        {
            double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            _h = (h * 60 + 360) % 360;
        }
        if (d == 0) _shade = max * 0.5 + (max >= 1 ? 0.5 : 0);   // black 0, greys towards the middle, white 1
        else if (max >= 0.999) _shade = 0.5 + min * 0.5;          // a tint: pure colour mixed with white
        else _shade = max * 0.5;                                  // a shade: pure colour mixed with black
    }

    void Refresh()
    {
        var c = TryParse(Hex, out var parsed) ? parsed : Current();
        var brush = new SolidColorBrush(c);
        _swatch.Background = brush;
        _preview.Background = brush;
        _label.Text = ToHex(c);
        if (!_hexBox.IsKeyboardFocused) _hexBox.Text = ToHex(c).TrimStart('#');
        var pure = FromHsv(_h, 1, 1);
        _shadeBar.Fill = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Colors.Black, 0), new GradientStop(pure, 0.5), new GradientStop(Colors.White, 1),
        }, 0);
        _hueThumb.Fill = new SolidColorBrush(pure);
        _shadeThumb.Fill = brush;
        _hueThumb.Margin = new Thickness(_h / 360 * BarW - Thumb / 2, 0, 0, 0);
        _shadeThumb.Margin = new Thickness(_shade * BarW - Thumb / 2, 0, 0, 0);
    }

    static Color Mix(Color a, Color b, double k) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * k), (byte)Math.Round(a.G + (b.G - a.G) * k), (byte)Math.Round(a.B + (b.B - a.B) * k));

    static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360 / 60;
        double c = v * s, x = c * (1 - Math.Abs(h % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)h switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    static bool TryParse(string? s, out Color c)
    {
        c = default;
        s = (s ?? "").Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
        c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}
