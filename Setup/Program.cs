using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FluxSetup;

/// <summary>
/// Flux Setup: installs (or updates) Flux and its apps for the current user, from the latest GitHub release (or, for an
/// offline install, from updates.json and the zips placed next to FluxSetup.exe). Default folder C:\Tools\SteelseriesApps.
///
///   FluxSetup.exe               show the installer
///   FluxSetup.exe /uninstall    remove Flux, its apps and their settings (Windows' "Installed apps" runs this)
///
/// What it does, all visible in the window: installs Microsoft's .NET 9 Desktop Runtime if it's missing (Microsoft's
/// own signed installer, checked before it runs), downloads each app's zip from the release and checks it against
/// the SHA-256 in the release's updates.json, unpacks it, adds a Start menu shortcut and an "Installed apps" entry,
/// and opens Flux. No admin rights are needed except for the .NET runtime, whose installer asks for them itself.
/// </summary>
static class Program
{
    public const string Repo = "Chivved/SteelSeriesGG-Flux-Hub";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluxHub";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static int Main(string[] args)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase))) return Uninstaller.Run();
        Application.Run(new SetupForm());
        return 0;
    }

    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Flux.lnk");

    public static string DesktopShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Flux.lnk");

    /// <summary>Where Flux is installed, from the "Installed apps" entry (null = not installed by this setup).</summary>
    public static string? InstalledFolder()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") as string is { Length: > 0 } s && Directory.Exists(s) ? s : null;
    }

    /// <summary>The folders this setup installs (Flux's own; an app you added yourself is never touched).</summary>
    public static readonly string[] Apps = { "Flux", "Prism", "Ambient" };

    /// <summary>Stops Flux (it keeps apps running), then each of its apps with their own stop signal.</summary>
    public static void StopAll(string root)
    {
        RunQuiet(Path.Combine(root, "Flux", "hub", "Flux.exe"), "--exit");
        foreach (var name in Apps.Skip(1)) RunQuiet(Path.Combine(root, name, "app", name + ".exe"), "--stop");
        // Anything of ours still running (e.g. it ignored the signal) would keep its files locked.
        var ours = Apps.Select(a => Path.Combine(root, a).TrimEnd('\\') + "\\").ToArray();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                string? path = p.MainModule?.FileName;
                if (path != null && ours.Any(o => path.StartsWith(o, StringComparison.OrdinalIgnoreCase)))
                { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    static void RunQuiet(string exe, string args)
    {
        if (!File.Exists(exe)) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(12_000);
        }
        catch { }
    }

    /// <summary>A .lnk shortcut, made through Windows' own shell object.</summary>
    public static void MakeShortcut(string lnk, string target, string description)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is missing.");
        object shell = Activator.CreateInstance(shellType);
        try
        {
            object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            var t = sc.GetType();
            void SetProp(string name, object value) => t.InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, sc, new[] { value });
            SetProp("TargetPath", target);
            SetProp("WorkingDirectory", Path.GetDirectoryName(target)!);
            SetProp("Description", description);
            SetProp("IconLocation", target + ",0");
            t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc);
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}

/// <summary>The installer window, styled like Flux: what it installs, the folder, two options, Install and progress.</summary>
sealed class SetupForm : Form
{
    // Flux's colours (Flux\Theme.xaml).
    internal static readonly Color Bg = C("#141419"), Surface = C("#1E1E26"), Stroke = C("#2A2A35"), Field = C("#282832"),
        FieldBorder = C("#363642"), Accent = C("#7B5CFA"), AccentHover = C("#8B70FF"), AccentPressed = C("#6A4BE6"),
        Ink = C("#F1F1F6"), Muted = C("#9C9CAE"), Dim = C("#6B6B7D"), Good = C("#3DD68C"), Bad = C("#FF6170"),
        Secondary = C("#2A2A33"), SecondaryHover = C("#33333E"), SecondaryPressed = C("#3A3A46");
    static Color C(string hex) => ColorTranslator.FromHtml(hex);

    static readonly (string Name, string Text)[] Included =
    {
        ("Flux", "The hub: turn apps on or off and change their settings."),
        ("Spectra", "Per-key lighting for your keyboard."),
        ("Ambient", "Media and idle display for the OLED screen."),
    };

    readonly float _scale;
    int S(float v) => (int)Math.Round(v * _scale);

    readonly TextBox _folder = new() { BorderStyle = BorderStyle.None };
    readonly FlatButton _browse = new("Browse", accent: false);
    readonly FlatButton _install = new("Install", accent: true);
    readonly FlatButton _cancel = new("Cancel", accent: false);
    readonly Toggle _desktop = new("Add a desktop shortcut");
    readonly Toggle _open = new("Open Flux when done") { Checked = true };
    readonly Bar _bar = new();
    readonly Label _status = new() { AutoEllipsis = true };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Visible = false };
    bool _done;
    int _logRoom;

    /// <summary>Closes the window and ends setup (the borderless window has no system close of its own).</summary>
    void Quit()
    {
        Close();
        Application.Exit();
    }

    /// <summary>Makes room for the log under the status line the first time an install starts.</summary>
    void ShowLog()
    {
        if (_log.Visible) return;
        _log.Visible = true;
        _install.Top += _logRoom; _cancel.Top += _logRoom;
        Height += _logRoom;
        Invalidate();
    }

    public SetupForm()
    {
        _scale = DeviceDpi / 96f;
        Text = "Flux Setup";
        Font = new Font("Segoe UI", 9.75f);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Bg; ForeColor = Ink;
        DoubleBuffered = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        int w = S(500), pad = S(28), x = pad, inner = w - 2 * pad, y = S(26);
        ClientSize = new Size(w, S(560));

        // Header: logo, title, close.
        var logo = new PictureBox { Bounds = new Rectangle(x, y, S(44), S(44)), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Bg };
        try { if (Icon != null) logo.Image = new Icon(Icon, S(48), S(48)).ToBitmap(); } catch { }
        Controls.Add(logo);
        Controls.Add(Text_("Flux", 16f, FontStyle.Bold, Ink, x + S(58), y - S(3)));
        Controls.Add(Text_("Setup", 10f, FontStyle.Regular, Muted, x + S(60), y + S(26)));
        var close = new FlatButton("✕", accent: false, flat: true) { Bounds = new Rectangle(w - S(46), S(10), S(36), S(30)) };
        close.Click += (_, _) => Quit();
        Controls.Add(close);
        y += S(64);

        // What it installs.
        Controls.Add(Text_("This installs", 9f, FontStyle.Bold, Muted, x, y));
        y += S(24);
        var card = new Card { Bounds = new Rectangle(x, y, inner, S(16) + Included.Length * S(46)) };
        int cy = S(10);
        foreach (var (name, text) in Included)
        {
            card.Controls.Add(Text_(name, 10.5f, FontStyle.Bold, Ink, S(16), cy, Surface));
            card.Controls.Add(Text_(text, 9.25f, FontStyle.Regular, Muted, S(16), cy + S(20), Surface));
            cy += S(46);
        }
        Controls.Add(card);
        y += card.Height + S(20);

        // Folder.
        Controls.Add(Text_("Install location", 9f, FontStyle.Bold, Muted, x, y));
        y += S(24);
        int bw = S(92), fh = S(36);
        var field = new Card { Bounds = new Rectangle(x, y, inner - bw - S(10), fh), Fill = Field, Border = FieldBorder };
        _folder.BackColor = Field; _folder.ForeColor = Ink;
        _folder.Bounds = new Rectangle(S(10), (fh - _folder.PreferredHeight) / 2, field.Width - S(20), _folder.PreferredHeight);
        field.Controls.Add(_folder);
        Controls.Add(field);
        _browse.Bounds = new Rectangle(x + inner - bw, y, bw, fh);
        Controls.Add(_browse);
        y += fh + S(18);

        // Options.
        _desktop.Bounds = new Rectangle(x, y, inner, S(26)); Controls.Add(_desktop); y += S(32);
        _open.Bounds = new Rectangle(x, y, inner, S(26)); Controls.Add(_open); y += S(40);

        // Progress.
        _bar.Bounds = new Rectangle(x, y, inner, S(6)); Controls.Add(_bar); y += S(14);
        _status.Bounds = new Rectangle(x, y, inner, S(22)); _status.ForeColor = Muted; Controls.Add(_status); y += S(26);
        // The log takes no room until an install starts (Grow below).
        _log.Bounds = new Rectangle(x, y, inner, S(88)); _log.BackColor = Bg; _log.ForeColor = Dim; _log.Font = new Font("Segoe UI", 8.75f);
        Controls.Add(_log);
        _logRoom = S(96);
        y += S(6);

        // Footer.
        int btnW = S(112), btnH = S(38);
        _install.Bounds = new Rectangle(x + inner - btnW, y, btnW, btnH);
        _cancel.Bounds = new Rectangle(_install.Left - S(10) - S(96), y, S(96), btnH);
        Controls.Add(_install); Controls.Add(_cancel);
        ClientSize = new Size(w, y + btnH + S(26));

        string? existing = Program.InstalledFolder();
        _folder.Text = existing ?? Installer.DefaultFolder;
        if (existing != null) _install.Text = "Update";
        _desktop.Checked = File.Exists(Program.DesktopShortcut);
        // An update goes where it already is. (ReadOnly, not Enabled: a disabled TextBox ignores the dark colours.)
        _folder.ReadOnly = existing != null; _browse.Enabled = existing == null;
        if (existing != null) _folder.ForeColor = Muted;

        _browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Install Flux to", SelectedPath = _folder.Text };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            // An empty folder (or an apps folder already) is used as it is; anything else gets its own subfolder.
            string picked = dlg.SelectedPath;
            bool usable = !Directory.EnumerateFileSystemEntries(picked).Any() || File.Exists(Path.Combine(picked, "STEELSERIES_APP_SETUP.txt"));
            _folder.Text = usable ? picked : Path.Combine(picked, "SteelseriesApps");
        };
        _install.Click += async (_, _) => { if (_done) Quit(); else await InstallAsync(); };
        _cancel.Click += (_, _) => Quit();

        // Drag the window by any empty spot.
        MouseDown += Drag;
        foreach (Control c in Controls) if (c is Label || c is PictureBox) c.MouseDown += Drag;
    }

    Label Text_(string text, float size, FontStyle style, Color color, int x, int y, Color? back = null) =>
        new() { Text = text, AutoSize = true, Location = new Point(x, y), ForeColor = color, BackColor = back ?? Bg, Font = new Font("Segoe UI", size, style) };

    // ---- window chrome: rounded corners and shadow (Windows 11), a thin border, drag to move ----

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; /* CS_DROPSHADOW */ cp.Style |= 0x20000; /* WS_MINIMIZEBOX: taskbar minimize */ return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); } catch { } // DWMWA_WINDOW_CORNER_PREFERENCE
        try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Stroke);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    void Drag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    // ---- install ----

    void Say(string line)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => Say(line))); return; }
        _status.Text = line;
        _log.AppendText((_log.TextLength > 0 ? Environment.NewLine : "") + line);
    }

    void Progress(double fraction)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => Progress(fraction))); return; }
        _bar.Value = (float)Math.Max(0, Math.Min(1, fraction));
    }

    async Task InstallAsync()
    {
        string root;
        try { root = Path.GetFullPath(_folder.Text.Trim()); }
        catch { _status.ForeColor = Bad; _status.Text = "That folder name isn't valid."; return; }
        foreach (Control c in new Control[] { _install, _browse, _desktop, _open, _cancel }) c.Enabled = false;
        _folder.ReadOnly = true;
        _log.Clear(); ShowLog(); _status.ForeColor = Ink; _bar.Failed = false;
        bool desktop = _desktop.Checked, open = _open.Checked;
        try
        {
            string flux = await Task.Run(() => Installer.Run(root, desktop, Say, Progress));
            Progress(1);
            Say("Done. Flux and its apps are installed.");
            _status.ForeColor = Good;
            if (open)
            {
                Process.Start(new ProcessStartInfo(flux) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(flux) });
                await Task.Delay(800); // let Flux's window come up, then get out of its way
                Quit();
                return;
            }
            _done = true;
            _install.Text = "Close";
            _install.Enabled = true;
            _cancel.Visible = false;
        }
        catch (Exception ex)
        {
            Say("Stopped: " + (ex is AggregateException ae ? ae.InnerException?.Message : ex.Message));
            _status.ForeColor = Bad; _bar.Failed = true;
            _install.Text = "Try again";
            foreach (Control c in new Control[] { _install, _desktop, _open, _cancel }) c.Enabled = true;
        }
    }
}

static class Draw
{
    public static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static float Dpi(Control c) => c.DeviceDpi / 96f;
}

/// <summary>A rounded panel (Flux's cards and fields).</summary>
sealed class Card : Panel
{
    public Color Fill { get; set; } = SetupForm.Surface;
    public Color Border { get; set; } = SetupForm.Stroke;
    public Card() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true); BackColor = SetupForm.Bg; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = Draw.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * Draw.Dpi(this));
        using var b = new SolidBrush(Fill); using var pen = new Pen(Border);
        e.Graphics.FillPath(b, path); e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Flux's buttons: accent (purple) or secondary (grey); flat for the close button.</summary>
sealed class FlatButton : Control
{
    readonly bool _accent, _flat;
    bool _hover, _down;
    public FlatButton(string text, bool accent, bool flat = false)
    {
        Text = text; _accent = accent; _flat = flat;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand; BackColor = SetupForm.Bg;
        Font = new Font("Segoe UI", 9.75f, accent ? FontStyle.Bold : FontStyle.Regular);
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        Color fill = _flat ? (_down ? SetupForm.Bad : _hover ? SetupForm.Secondary : BackColor)
                   : _accent ? (_down ? SetupForm.AccentPressed : _hover ? SetupForm.AccentHover : SetupForm.Accent)
                   : (_down ? SetupForm.SecondaryPressed : _hover ? SetupForm.SecondaryHover : SetupForm.Secondary);
        if (!Enabled && !_flat) fill = _accent ? Color.FromArgb(0x45, 0x3A, 0x7A) : Color.FromArgb(0x22, 0x22, 0x2A);
        using (var path = Draw.Round(new RectangleF(0, 0, Width - 1, Height - 1), 7 * Draw.Dpi(this)))
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        Color ink = Enabled ? (_accent ? Color.White : SetupForm.Ink) : SetupForm.Dim;
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Flux's on/off switch with its label.</summary>
sealed class Toggle : Control
{
    bool _checked, _hover;
    public bool Checked { get => _checked; set { _checked = value; Invalidate(); } }
    public Toggle(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand; BackColor = SetupForm.Bg; Font = new Font("Segoe UI", 9.75f);
    }
    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        float s = Draw.Dpi(this), w = 40 * s, h = 20 * s, top = (Height - h) / 2;
        var track = new RectangleF(1, top, w, h);
        Color fill = _checked ? (_hover ? SetupForm.AccentHover : SetupForm.Accent) : (_hover ? SetupForm.SecondaryHover : SetupForm.Field);
        if (!Enabled) fill = Color.FromArgb(0x33, 0x33, 0x3D);
        using (var path = Draw.Round(track, h / 2))
        {
            using var b = new SolidBrush(fill); g.FillPath(b, path);
            if (!_checked) { using var pen = new Pen(SetupForm.FieldBorder); g.DrawPath(pen, path); }
        }
        float knob = h - 8 * s, kx = _checked ? track.Right - 4 * s - knob : track.X + 4 * s;
        using (var b = new SolidBrush(_checked ? Color.White : SetupForm.Muted)) g.FillEllipse(b, kx, top + 4 * s, knob, knob);
        var textRect = new Rectangle((int)(w + 12 * s), 0, Width - (int)(w + 12 * s), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? SetupForm.Ink : SetupForm.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>A thin rounded progress bar in Flux's accent.</summary>
sealed class Bar : Control
{
    float _value; bool _failed;
    public float Value { get => _value; set { _value = value; Invalidate(); } }
    public bool Failed { get => _failed; set { _failed = value; Invalidate(); } }
    public Bar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = SetupForm.Bg; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Draw.Round(r, r.Height / 2)) using (var b = new SolidBrush(SetupForm.Field)) g.FillPath(b, path);
        if (_value <= 0) return;
        var f = new RectangleF(0, 0, Math.Max(r.Height, r.Width * _value), r.Height);
        using (var path = Draw.Round(f, r.Height / 2)) using (var b = new SolidBrush(_failed ? SetupForm.Bad : _value >= 1 ? SetupForm.Good : SetupForm.Accent)) g.FillPath(b, path);
    }
}

/// <summary>The install itself, off the UI thread.</summary>
static class Installer
{
    /// <summary>The apps a release contains, by folder: Flux goes to Flux\hub, the others to &lt;Name&gt;\app.</summary>
    static string[] Apps => Program.Apps;

    /// <summary>Never replaced by an update: settings, and what the apps write while running.</summary>
    static readonly string[] Keep = { "config.json", "settings.json", "status.json", "log.txt", "resume.json" };

    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("FluxSetup/1.0");
        return h;
    }

    /// <summary>Where it installs unless you pick another folder.</summary>
    public const string DefaultFolder = @"C:\Tools\SteelseriesApps";

    static string Latest(string file) => $"https://github.com/{Program.Repo}/releases/latest/download/{file}";

    /// <summary>
    /// Offline install: if updates.json and the zips sit next to FluxSetup.exe (e.g. copied from a release, or a test
    /// build), they're used instead of downloading.
    /// </summary>
    static readonly string? LocalDir = Path.GetDirectoryName(Application.ExecutablePath) is { } d
        && File.Exists(Path.Combine(d, "updates.json")) ? d : null;

    /// <summary>A release file: copied from <see cref="LocalDir"/> when there is one, else downloaded.</summary>
    static void Fetch(string file, string path)
    {
        if (LocalDir != null)
        {
            var src = Path.Combine(LocalDir, Path.GetFileName(file));
            if (!File.Exists(src)) throw new InvalidOperationException($"{Path.GetFileName(file)} isn't next to the setup.");
            File.Copy(src, path, overwrite: true);
        }
        else Download(Latest(file), path);
    }

    /// <summary>Installs everything into root and returns Flux.exe's path.</summary>
    public static string Run(string root, bool desktop, Action<string> say, Action<double> progress)
    {
        EnsureDotNet(say);
        progress(0.15);

        say(LocalDir != null ? "Installing from the files next to the setup…" : "Reading the latest release…");
        string json = LocalDir != null ? File.ReadAllText(Path.Combine(LocalDir, "updates.json")) : GetString(Latest("updates.json"));
        var manifest = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        var apps = (Dictionary<string, object>)manifest["apps"];

        Directory.CreateDirectory(root);
        say("Closing Flux and its apps if they're running…");
        Program.StopAll(root);

        var temp = Path.Combine(root, "setup-download");
        if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        Directory.CreateDirectory(temp);
        try
        {
            int done = 0;
            foreach (var name in Apps)
            {
                if (!apps.TryGetValue(name, out var o)) { say($"{name}: not in this release, skipped."); continue; }
                var entry = (Dictionary<string, object>)o;
                string file = (string)entry["file"], sha = ((string)entry["sha256"]).ToLowerInvariant(), version = (string)entry["version"];
                say($"{(LocalDir != null ? "Copying" : "Downloading")} {Display(name)} {version}…");
                var zip = Path.Combine(temp, Path.GetFileName(file));
                Fetch(file, zip);
                if (Sha256(zip) != sha) throw new InvalidOperationException($"{file} didn't match its checksum. Nothing was changed; try again.");
                string dest = name == "Flux" ? Path.Combine(root, "Flux", "hub") : Path.Combine(root, name, "app");
                Unpack(zip, dest);
                progress(0.15 + 0.75 * ++done / Apps.Length);
            }

            // Flux finds its apps folder by this file, and it describes how to make your own app for Flux.
            say("Adding the app guide…");
            try { Fetch("STEELSERIES_APP_SETUP.txt", Path.Combine(root, "STEELSERIES_APP_SETUP.txt")); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                if (!File.Exists(Path.Combine(root, "STEELSERIES_APP_SETUP.txt")))
                    File.WriteAllText(Path.Combine(root, "STEELSERIES_APP_SETUP.txt"), "Flux apps folder. See https://github.com/" + Program.Repo + "\r\n");
            }
        }
        finally { try { Directory.Delete(temp, recursive: true); } catch { } }

        string flux = Path.Combine(root, "Flux", "hub", "Flux.exe");
        if (!File.Exists(flux)) throw new InvalidOperationException("Flux.exe wasn't in the release.");

        say("Adding the Start menu shortcut…");
        Program.MakeShortcut(Program.StartMenuShortcut, flux, "Flux: the hub for your SteelSeries apps");
        if (desktop) Program.MakeShortcut(Program.DesktopShortcut, flux, "Flux: the hub for your SteelSeries apps");
        else if (File.Exists(Program.DesktopShortcut)) File.Delete(Program.DesktopShortcut);

        // A copy of this setup stays with Flux, so Windows' "Installed apps" can remove it.
        string self = Path.Combine(root, "FluxSetup.exe");
        if (!string.Equals(Path.GetFullPath(Application.ExecutablePath), self, StringComparison.OrdinalIgnoreCase))
            File.Copy(Application.ExecutablePath, self, overwrite: true);
        using (var key = Registry.CurrentUser.CreateSubKey(Program.UninstallKey))
        {
            key.SetValue("DisplayName", "Flux (SteelSeries apps)");
            key.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(flux).ProductVersion?.Split('+')[0] ?? "");
            key.SetValue("Publisher", "Chivved");
            key.SetValue("DisplayIcon", flux);
            key.SetValue("InstallLocation", root);
            key.SetValue("UninstallString", $"\"{self}\" /uninstall");
            key.SetValue("URLInfoAbout", "https://github.com/" + Program.Repo);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(FolderSize(root) / 1024), RegistryValueKind.DWord);
        }
        say("Installed to " + root);
        return flux;
    }

    static string Display(string name) => name == "Prism" ? "Spectra" : name;

    /// <summary>
    /// Flux and its apps need Microsoft's .NET 9 Desktop Runtime. If it's missing, Microsoft's installer is downloaded
    /// from Microsoft, checked to be signed by Microsoft, and run (it asks for permission itself).
    /// </summary>
    static void EnsureDotNet(Action<string> say)
    {
        if (HasDotNet9()) { say(".NET 9 Desktop Runtime: already installed."); return; }
        say("Downloading Microsoft's .NET 9 Desktop Runtime (needed once)…");
        string exe = Path.Combine(Path.GetTempPath(), "windowsdesktop-runtime-9-win-x64.exe");
        Download("https://aka.ms/dotnet/9.0/windowsdesktop-runtime-win-x64.exe", exe);
        try
        {
            string subject;
            try { subject = new X509Certificate2(X509Certificate.CreateFromSignedFile(exe)).GetNameInfo(X509NameType.SimpleName, false); }
            catch { subject = ""; }
            if (!subject.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The .NET installer wasn't signed by Microsoft, so it wasn't run.");
            say("Installing .NET 9 Desktop Runtime. Windows will ask for permission…");
            using var p = Process.Start(new ProcessStartInfo(exe, "/install /quiet /norestart") { UseShellExecute = true, Verb = "runas" });
            p!.WaitForExit();
            if (p.ExitCode is not (0 or 3010 or 1638)) throw new InvalidOperationException($".NET's installer stopped (code {p.ExitCode}).");
        }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("The .NET install needs permission. Press Try again and choose Yes."); }
        finally { try { File.Delete(exe); } catch { } }
        if (!HasDotNet9()) throw new InvalidOperationException(".NET 9 Desktop Runtime still isn't installed.");
        say(".NET 9 Desktop Runtime installed.");
    }

    static bool HasDotNet9()
    {
        string pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var dir = Path.Combine(pf, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        return Directory.Exists(dir) && Directory.GetDirectories(dir).Any(d => Path.GetFileName(d).StartsWith("9.", StringComparison.Ordinal));
    }

    static string GetString(string url)
    {
        using var res = Http.GetAsync(url).GetAwaiter().GetResult();
        if (res.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("No release found on GitHub yet.");
        res.EnsureSuccessStatusCode();
        return res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    static void Download(string url, string path)
    {
        using var res = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        if (res.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException($"{Path.GetFileName(path)} wasn't found in the release.");
        res.EnsureSuccessStatusCode();
        using var src = res.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        using var dst = File.Create(path);
        src.CopyTo(dst);
    }

    static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var f = File.OpenRead(path);
        return string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
    }

    /// <summary>Unpacks a zip over dest, keeping the user's own files (<see cref="Keep"/>) and refusing paths outside dest.</summary>
    static void Unpack(string zip, string dest)
    {
        Directory.CreateDirectory(dest);
        string full = Path.GetFullPath(dest).TrimEnd('\\') + "\\";
        using var archive = ZipFile.OpenRead(zip);
        foreach (var e in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(dest, e.FullName));
            if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("A download had an unsafe file path.");
            if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
            if (Keep.Contains(Path.GetFileName(target), StringComparer.OrdinalIgnoreCase) && File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
    }

    static long FolderSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch { return 0; }
    }
}

/// <summary>/uninstall: removes everything the setup added, after asking.</summary>
static class Uninstaller
{
    public static int Run()
    {
        string? root = Program.InstalledFolder();
        if (root == null)
        {
            MessageBox.Show("Flux isn't installed (or was moved).", "Uninstall Flux");
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
            k?.DeleteSubKeyTree("FluxHub", throwOnMissingSubKey: false);
            return 1;
        }
        if (MessageBox.Show($"Remove Flux and its apps (Spectra, Ambient) from\n{root}?\n\nTheir settings and saved presets are removed too. Apps you added yourself are left alone.",
                "Uninstall Flux", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;

        Program.StopAll(root);
        try { File.Delete(Program.StartMenuShortcut); } catch { }
        try { File.Delete(Program.DesktopShortcut); } catch { }
        using (var run = Registry.CurrentUser.OpenSubKey(Program.RunKey, writable: true)) run?.DeleteValue("Flux", throwOnMissingValue: false);
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall", writable: true))
            k?.DeleteSubKeyTree("FluxHub", throwOnMissingSubKey: false);

        // Only what the setup installed. This running exe goes last: Windows' command prompt deletes it once it has
        // exited, and removes the folder if nothing else is left in it.
        foreach (var name in Program.Apps) try { Directory.Delete(Path.Combine(root, name), recursive: true); } catch { }
        try { File.Delete(Path.Combine(root, "STEELSERIES_APP_SETUP.txt")); } catch { }
        string self = Path.GetFullPath(Application.ExecutablePath);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & del /f /q \"{self}\" & rd \"{root}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
        });
        MessageBox.Show("Flux has been removed.", "Uninstall Flux");
        return 0;
    }
}
