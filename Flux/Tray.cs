using System;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

namespace Flux;

/// <summary>Tray icon: click to open, right-click for app toggles and Exit.</summary>
sealed class Tray : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu;
    readonly App _app;
    readonly Hub _hub;

    static readonly Color Fore = Color.FromArgb(240, 240, 246);

    public Tray(App app, Hub hub)
    {
        _app = app;
        _hub = hub;
        _menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ShowImageMargin = false, ShowCheckMargin = true };
        _menu.Opening += (_, e) => { Build(); e.Cancel = false; };
        Build();

        _icon = new NotifyIcon { Text = "Flux", Icon = LoadIcon(), ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _app.ShowMain(); };
    }

    static Icon LoadIcon()
    {
        var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Flux.ico"));
        using var s = res.Stream;
        return new Icon(s, SystemInformation.SmallIconSize);
    }

    Font? _bold;

    void Build()
    {
        // The menu is rebuilt on every right-click: dispose the old items rather than leave them for the finalizer.
        var old = _menu.Items.Cast<ToolStripItem>().ToList();
        _menu.Items.Clear();
        foreach (var item in old) item.Dispose();
        _bold ??= new Font(_menu.Font, FontStyle.Bold);
        var open = new ToolStripMenuItem("Open Flux", null, (_, _) => _app.ShowMain()) { Font = _bold, ForeColor = Fore };
        _menu.Items.Add(open);
        _menu.Items.Add(new ToolStripSeparator());

        if (_hub.Apps.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("No apps found") { Enabled = false });
        foreach (var app in _hub.Apps)
        {
            var a = app;
            _menu.Items.Add(new ToolStripMenuItem(a.DisplayName, null, (_, _) => _ = _hub.SetAppOnAsync(a, !a.IsOn))
            {
                Checked = a.IsOn, Enabled = !a.IsBusy, ForeColor = Fore,
            });
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Exit Flux", null, (_, _) => _app.ExitHub()) { ForeColor = Fore });
    }

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(32, 32, 40), Hover = Color.FromArgb(52, 52, 64),
            Line = Color.FromArgb(58, 58, 70), Accent = Color.FromArgb(123, 92, 250);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Accent;
        public override Color CheckSelectedBackground => Accent;
        public override Color CheckPressedBackground => Accent;
    }
}
