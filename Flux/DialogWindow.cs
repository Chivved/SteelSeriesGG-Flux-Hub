using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Flux;

/// <summary>
/// A small window that looks like the main one: Flux's own dark title bar (logo, title, close button) instead of
/// the white Windows one, a dark frame with rounded corners, and Esc to close. Subclasses set <see cref="Body"/>.
/// </summary>
class DialogWindow : Window
{
    readonly ContentControl _body = new() { Focusable = false };

    protected DialogWindow(string title, double width)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("Bg");
        Foreground = Brush("Text");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });

        var titleBar = new Grid { Height = 40 };
        var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        name.Children.Add(new Image { Source = (ImageSource)FindResource("LogoImage"), Width = 16, Height = 16 });
        name.Children.Add(new TextBlock { Text = "Flux", Margin = new Thickness(10, 0, 0, 0), FontSize = 12, Foreground = Brush("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
        titleBar.Children.Add(name);
        var close = new Button { Style = (Style)FindResource("CloseButton"), Content = "", ToolTip = "Close", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        AutomationPropertiesName(close, "Close");
        close.Click += (_, _) => Close();
        titleBar.Children.Add(close);

        var root = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);
        root.Children.Add(_body);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    /// <summary>What the window shows under its title bar.</summary>
    protected UIElement Body { set => _body.Content = value; }

    protected Brush Brush(string key) => (Brush)FindResource(key);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkFrame(this);
    }

    /// <summary>Dark Windows frame, rounded corners and a subtle border (Windows 11; ignored on Windows 10).</summary>
    internal static void DarkFrame(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        int dark = 1, round = 2, border = 0x00352A2A; // COLORREF 0x00BBGGRR = #2A2A35
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // DWMWA_WINDOW_CORNER_PREFERENCE = round
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
    }

    static void AutomationPropertiesName(DependencyObject o, string name) => System.Windows.Automation.AutomationProperties.SetName(o, name);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
