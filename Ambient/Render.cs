using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Ambient;

/// <summary>A pre-rendered 1-bit image of a piece of text.</summary>
public sealed class Strip
{
    public static readonly Strip Empty = new(0, 0, Array.Empty<bool>());
    private readonly bool[] _px;
    public int W { get; }
    public int H { get; }
    public Strip(int w, int h, bool[] px) { W = w; H = h; _px = px; }
    public bool this[int x, int y] => _px[y * W + x];
}

/// <summary>Renders text into crisp 1-bit strips (no anti-aliasing), cropped to a consistent baseline band.</summary>
public sealed class PixelFont : IDisposable
{
    private const int CacheLimit = 400;
    private readonly Font _font;
    private readonly int _rawH;
    private readonly Bitmap _probe = new(1, 1);
    private readonly Graphics _measure;
    private readonly Dictionary<string, Strip> _cache = new();
    private readonly Dictionary<(string, int), Strip> _fitCache = new();
    public int Top { get; }
    public int Height { get; }

    public PixelFont(string family, int sizePx, bool bold)
    {
        _font = MakeFont(family, sizePx, bold);
        _measure = Graphics.FromImage(_probe);
        _rawH = (int)Math.Ceiling(_font.GetHeight()) + 4;

        // Measure the ascender-to-descender band once so every string shares the same baseline.
        var (w, px) = RenderRaw("Hbdfghjklpqty|");
        int top = int.MaxValue, bottom = -1;
        for (int y = 0; y < _rawH; y++)
            for (int x = 0; x < w; x++)
                if (px[y * w + x]) { top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        if (bottom < 0) { top = 0; bottom = _rawH - 1; }
        Top = top;
        Height = bottom - top + 1;
    }

    /// <summary>
    /// The font in the wanted style, or the nearest one it has: some fonts have no bold, or no regular (an
    /// italic-only script font), and asking for a missing style throws. Unknown or broken fonts fall back to Tahoma.
    /// </summary>
    private static Font MakeFont(string family, int sizePx, bool bold)
    {
        var want = bold ? FontStyle.Bold : FontStyle.Regular;
        foreach (var name in new[] { family, "Tahoma", "Microsoft Sans Serif" })
        {
            try
            {
                using var ff = new FontFamily(name);
                foreach (var style in new[] { want, FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic })
                    if (ff.IsStyleAvailable(style)) return new Font(ff, sizePx, style, GraphicsUnit.Pixel);
            }
            catch (ArgumentException) { }
        }
        return new Font(FontFamily.GenericSansSerif, sizePx, want, GraphicsUnit.Pixel);
    }

    private (int w, bool[] px) RenderRaw(string text)
    {
        int w = (int)Math.Ceiling(_measure.MeasureString(text, _font, PointF.Empty, StringFormat.GenericTypographic).Width) + 8;

        using var bmp = new Bitmap(w, _rawH, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
            g.DrawString(text, _font, Brushes.White, 2, 1, StringFormat.GenericTypographic);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, _rawH), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var buf = new int[w * _rawH]; // 32bpp => stride is exactly w*4
        Marshal.Copy(data.Scan0, buf, 0, buf.Length);
        bmp.UnlockBits(data);

        var px = new bool[buf.Length];
        for (int i = 0; i < buf.Length; i++) px[i] = (buf[i] & 0xFF) > 127;
        return (w, px);
    }

    public Strip Get(string text)
    {
        if (string.IsNullOrEmpty(text)) return Strip.Empty;
        if (_cache.TryGetValue(text, out var s)) return s;
        if (_cache.Count > CacheLimit) _cache.Clear();

        var (w, px) = RenderRaw(text);
        int minX = w, maxX = -1;
        for (int y = 0; y < _rawH; y++)
            for (int x = 0; x < w; x++)
                if (px[y * w + x]) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); }

        if (maxX < 0) s = new Strip(4, Height, new bool[4 * Height]); // whitespace only
        else
        {
            int sw = maxX - minX + 1;
            var outPx = new bool[sw * Height];
            for (int y = 0; y < Height; y++)
            {
                int sy = Top + y;
                if (sy >= _rawH) break;
                for (int x = 0; x < sw; x++) outPx[y * sw + x] = px[sy * w + minX + x];
            }
            s = new Strip(sw, Height, outPx);
        }
        _cache[text] = s;
        return s;
    }

    /// <summary>The text cut down with "…" so it fits in maxW pixels (binary search, result cached).</summary>
    public Strip Fit(string text, int maxW)
    {
        var full = Get(text);
        if (full.W <= maxW) return full;
        if (_fitCache.TryGetValue((text, maxW), out var hit)) return hit;
        if (_fitCache.Count > CacheLimit) _fitCache.Clear();

        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Get(Ellipsize(text, mid)).W <= maxW) lo = mid; else hi = mid - 1;
        }
        var cut = Get(Ellipsize(text, lo));
        return _fitCache[(text, maxW)] = cut.W <= maxW ? cut : Strip.Empty;
    }

    public static string Ellipsize(string t, int n)
    {
        if (n >= t.Length) return t;
        if (n > 0 && char.IsHighSurrogate(t[n - 1])) n--;
        return t[..n].TrimEnd() + "…";
    }

    public void Dispose()
    {
        _measure.Dispose();
        _probe.Dispose();
        _font.Dispose();
    }
}

public sealed class Canvas
{
    public const int W = 128, H = 40;
    private readonly bool[] _px = new bool[W * H];

    public void Clear() => Array.Clear(_px);
    public void Set(int x, int y) { if ((uint)x < W && (uint)y < H) _px[y * W + x] = true; }
    public void Unset(int x, int y) { if ((uint)x < W && (uint)y < H) _px[y * W + x] = false; }

    /// <summary>A line with only every <paramref name="every"/>-th pixel lit (a dimmer, "far away" line).</summary>
    public void LineDotted(int x0, int y0, int x1, int y1, int every)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        for (int i = 0; i < 4000; i++)
        {
            if (((x0 + y0) % every + every) % every == 0) Set(x0, y0); // anchored to the screen so dots don't crawl
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>Takes <paramref name="amount"/> (0..1) of the pixels from another canvas, in an ordered dither: a dissolve.</summary>
    public void MixFrom(Canvas other, double amount)
    {
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (Bayer4[(y & 3) * 4 + (x & 3)] < amount * 16) _px[y * W + x] = other._px[y * W + x];
    }

    private static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    public void Fill(int x, int y, int w, int h)
    {
        for (int yy = y; yy < y + h; yy++)
            for (int xx = x; xx < x + w; xx++) Set(xx, yy);
    }

    /// <summary>Draws a strip at (x, y), only inside columns [clipX0, clipX1).</summary>
    public void Blit(Strip s, int x, int y, int clipX0 = 0, int clipX1 = W)
    {
        int from = Math.Max(0, clipX0 - x), to = Math.Min(s.W, clipX1 - x);
        for (int sy = 0; sy < s.H; sy++)
            for (int sx = from; sx < to; sx++)
                if (s[sx, sy]) Set(x + sx, y + sy);
    }

    public void Line(int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        for (int guard = 0; guard < 4000; guard++)
        {
            Set(x0, y0);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>GameSense format: row-major, 8 pixels per byte, most significant bit = leftmost pixel.</summary>
    public byte[] Pack()
    {
        var b = new byte[W * H / 8];
        for (int i = 0; i < _px.Length; i++)
            if (_px[i]) b[i >> 3] |= (byte)(0x80 >> (i & 7));
        return b;
    }
}

/// <summary>
/// Draws the three screen types into a 128x40 canvas and returns the packed frame:
/// track info (Render), idle clock (RenderIdle) and animations (RenderAnimation).
/// Expects a normalized Config (lower-case option strings, clamped numbers).
/// </summary>
public sealed class Renderer : IDisposable
{
    private const int SlideMs = 450;   // how long the slide-in takes
    private const int StaggerMs = 120; // second line follows the first a bit later
    private const int Gap = 36;        // pixels between the end of scrolling text and its repeat
    private const int ClockSizePx = 22;

    private readonly Canvas _c = new();
    private Config _cfg = new();
    private PixelFont _title = null!, _detail = null!, _clock = null!, _volLabel = null!, _text3d = null!;
    private string? _trackKey;
    private DateTimeOffset _changedAt;
    private int _w = Canvas.W; // narrower while status icons take the right edge

    public Renderer(Config cfg) => Configure(cfg);

    public void Configure(Config cfg)
    {
        // The new fonts first: if one can't be made, the old ones are still whole and in use.
        var fonts = new[] { (cfg.Font, cfg.TitleSize, cfg.TitleBold), (cfg.Font, cfg.DetailSize, false), (cfg.Font, ClockSizePx, true),
                            (cfg.Font, 11, true), (cfg.Text3DFont, Text3D.FontPx, true) };
        var made = new List<PixelFont>();
        try { foreach (var (f, size, bold) in fonts) made.Add(new PixelFont(f, size, bold)); }
        catch { foreach (var m in made) m.Dispose(); throw; }
        _title?.Dispose();
        _detail?.Dispose();
        _clock?.Dispose();
        _volLabel?.Dispose();
        _text3d?.Dispose();
        _cfg = cfg;
        (_title, _detail, _clock, _volLabel, _text3d) = (made[0], made[1], made[2], made[3], made[4]);
        var font3d = _text3d;
        Text3D.SetFont(ch => font3d.Get(ch));
        _trackKey = null; // re-slide with the new look
    }

    /// <summary>Another screen (a utility screen) showed: track info slides back in afterwards.</summary>
    public void Interrupted() => _trackKey = "\0anim";

    /// <summary>Full-screen screensaver. "cycle" rotates through all of them.</summary>
    public byte[] RenderAnimation(string name, DateTimeOffset now)
    {
        _trackKey = "\0anim"; // so track info slides back in afterwards
        _c.Clear();
        // Seconds since 2026: never wraps (a daily wrap made every animation jump at midnight UTC), and small
        // enough that sin(t) etc. keep full precision for decades.
        double t = (now.ToUnixTimeMilliseconds() - 1_767_225_600_000L) / 1000.0;
        if (name == "cycle")
            name = Animations.CycleNames[(int)(t / _cfg.AnimationCycleSeconds) % Animations.CycleNames.Length];
        Animations.Draw(name, _c, t);
        return _c.Pack();
    }

    /// <summary>
    /// 2000s car-stereo volume readout: "VOL" and a 7-segment number on top, a rising wedge of 20 bars
    /// below (one per 5%). Muted: "MUTE" blinks and the bars turn hollow. Shown briefly over any screen.
    /// </summary>
    public byte[] RenderVolume(int level, bool muted, long nowMs)
    {
        _c.Clear();
        level = Math.Clamp(level, 0, 100);

        var label = _volLabel.Get(muted ? "MUTE" : "VOL");
        if (!muted || nowMs % 1000 < 600) _c.Blit(label, 4, 2 + (17 - label.H) / 2);

        // Number, right-aligned, no leading zeros (like the radio).
        string digits = level.ToString();
        int x = 124 - 10;
        for (int i = digits.Length - 1; i >= 0; i--, x -= 13) SevenSeg(digits[i] - '0', x, 2);

        // Wedge: bars get taller to the right; unlit ones keep a floor tick so the shape stays readable.
        int lit = (level + 4) / 5;
        for (int i = 0; i < 20; i++)
        {
            int bx = 5 + i * 6, h = 3 + (int)Math.Round(i * 13 / 19.0), top = 39 - h;
            if (i >= lit) _c.Fill(bx, 38, 4, 1);
            else if (!muted) _c.Fill(bx, top, 4, h);
            else
            {
                _c.Fill(bx, top, 4, 1); _c.Fill(bx, 38, 4, 1);
                _c.Fill(bx, top, 1, h); _c.Fill(bx + 3, top, 1, h);
            }
        }
        return _c.Pack();
    }

    /// <summary>
    /// A small boxed label on an otherwise empty screen (e.g. the screen category after a hotkey).
    /// Nothing else is drawn while it shows.
    /// </summary>
    public byte[] OverlayLabel(string text)
    {
        _c.Clear();
        var s = _volLabel.Fit(text, Canvas.W - 12);
        int bw = s.W + 10, bh = s.H + 6, bx = (Canvas.W - bw) / 2, by = (Canvas.H - bh) / 2;
        _c.Fill(bx, by, bw, 1); _c.Fill(bx, by + bh - 1, bw, 1);
        _c.Fill(bx, by, 1, bh); _c.Fill(bx + bw - 1, by, 1, bh);
        _c.Blit(s, bx + 5, by + 3);
        return _c.Pack();
    }

    /// <summary>
    /// A new Windows notification: a bell and the app's name on top, the title (scrolling when long) and the
    /// start of the text below. Shown for a few seconds over the screen.
    /// </summary>
    public byte[] RenderNotification(Notifications.Note n, double sinceMs)
    {
        _trackKey = "\0anim"; // whatever was on screen slides back in afterwards
        _c.Clear();
        int y = 0;
        // Bell, 7x8.
        string[] bell = { "...#...", "..###..", ".#####.", ".#####.", ".#####.", "#######", ".......", "...#..." };
        for (int by = 0; by < bell.Length; by++)
            for (int bx = 0; bx < 7; bx++)
                if (bell[by][bx] == '#') _c.Set(bx, y + by + Math.Max(0, (_detail.Height - 8) / 2));
        string app = n.App != "" ? n.App : "Notification";
        _c.Blit(_detail.Fit(app, Canvas.W - 11), 11, y);
        y += _detail.Height + 2;
        for (int x = 0; x < Canvas.W; x += 2) _c.Set(x, y - 1);
        y += 1;
        string title = n.Title != "" ? n.Title : n.Body;
        string body = n.Title != "" ? n.Body : "";
        DrawText(_title, title, 0, Canvas.W, y, 0, true, sinceMs + SlideMs);
        y += _title.Height + 2;
        if (body != "" && y + _detail.Height <= Canvas.H)
            DrawText(_detail, body, 0, Canvas.W, y, 0, false, 0);
        return _c.Pack();
    }

    // Segments a..g as bits 0..6, for digits 0-9.
    private static readonly int[] SegMap = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F };

    /// <summary>A 10x17 seven-segment digit, segments 2 px thick with gaps at the joints.</summary>
    private void SevenSeg(int d, int x, int y)
    {
        const int w = 10, h = 17, mid = 8;
        int m = SegMap[d];
        if ((m & 0x01) != 0) _c.Fill(x + 2, y, w - 4, 2);                     // a top
        if ((m & 0x02) != 0) _c.Fill(x + w - 2, y + 2, 2, mid - 3);           // b upper right
        if ((m & 0x04) != 0) _c.Fill(x + w - 2, y + mid + 1, 2, h - mid - 3); // c lower right
        if ((m & 0x08) != 0) _c.Fill(x + 2, y + h - 2, w - 4, 2);             // d bottom
        if ((m & 0x10) != 0) _c.Fill(x, y + mid + 1, 2, h - mid - 3);         // e lower left
        if ((m & 0x20) != 0) _c.Fill(x, y + 2, 2, mid - 3);                   // f upper left
        if ((m & 0x40) != 0) _c.Fill(x + 2, y + mid - 1, w - 4, 2);           // g middle
    }

    /// <summary>Standby screen when no player is open: big clock (colon blinks) with the date under it.</summary>
    public byte[] RenderIdle(DateTimeOffset now, int width = Canvas.W)
    {
        _w = width;
        const string key = "\0idle";
        if (_trackKey != key) { _trackKey = key; _changedAt = now; }
        double since = (now - _changedAt).TotalMilliseconds;
        bool slide = _cfg.Transition == "slide";
        _c.Clear();

        var local = now.ToLocalTime();
        bool colon = local.Millisecond < 500;
        // Draw both halves around a fixed-width colon slot so the digits don't jump when it blinks.
        var hours = _clock.Get(local.ToString(Use24h ? "%H" : "%h"));
        var mins = _clock.Get(local.ToString("mm"));
        var colonStrip = _clock.Get(":");
        int slot = colonStrip.W + 6;
        string ampm = !Use24h && _cfg.ShowAmPm ? local.ToString("tt", System.Globalization.CultureInfo.InvariantCulture) : "";
        var ampmStrip = _detail.Get(ampm);
        int clockW = hours.W + slot + mins.W + (ampm.Length > 0 ? ampmStrip.W + 3 : 0);
        var date = _detail.Get(local.ToString("ddd d MMM"));

        int used = _clock.Height + 3 + _detail.Height;
        int y = Math.Max(0, (Canvas.H - used) / 2);
        int dx = slide ? SlideOffset(since) : 0;
        int x = (_w - clockW) / 2 + dx;
        _c.Blit(hours, x, y);
        if (colon) _c.Blit(colonStrip, x + hours.W + 3, y);
        _c.Blit(mins, x + hours.W + slot, y);
        if (ampm.Length > 0) _c.Blit(ampmStrip, x + hours.W + slot + mins.W + 3, y); // small, top-aligned

        y += _clock.Height + 3;
        _c.Blit(date, (_w - date.W) / 2 + (slide ? SlideOffset(since - StaggerMs) : 0), y);
        return _c.Pack();
    }

    public byte[] Render(Snapshot s, DateTimeOffset now, int width = Canvas.W)
    {
        _w = width;
        if (s.TrackKey != _trackKey) { _trackKey = s.TrackKey; _changedAt = now; }
        double since = (now - _changedAt).TotalMilliseconds;
        bool slide = _cfg.Transition == "slide";
        _c.Clear();

        var pos = s.PositionNow(now);
        string timeText = FormatTime(s, pos);
        bool hasDetail = _cfg.ShowArtist || timeText.Length > 0 || !s.IsPlaying;
        bool bar = _cfg.ShowProgressBar && s.Length > TimeSpan.Zero;

        // Stack the lines and center the block vertically.
        int used = _title.Height + (hasDetail ? 2 + _detail.Height : 0) + (bar ? 6 : 0);
        int y = Math.Max(0, (Canvas.H - used) / 2);

        DrawText(_title, s.Title, 0, _w, y, slide ? SlideOffset(since) : 0, _cfg.ScrollTitle, since);
        y += _title.Height + 2;

        if (hasDetail)
        {
            int dx = slide ? SlideOffset(since - StaggerMs) : 0;
            int right = _w;

            if (timeText.Length > 0)
            {
                var ts = _detail.Get(timeText);
                bool blinkOff = !s.IsPlaying && _cfg.BlinkWhenPaused && _cfg.TimeDisplay != "clock"
                                && now.ToUnixTimeMilliseconds() / 500 % 2 == 1;
                if (!blinkOff) _c.Blit(ts, right - ts.W + dx, y);
                right -= ts.W + 5;
            }
            if (!s.IsPlaying)
            {
                int ih = Math.Max(5, _detail.Height * 2 / 3), iy = y + (_detail.Height - ih) / 2;
                _c.Fill(right - 5 + dx, iy, 2, ih);
                _c.Fill(right - 2 + dx, iy, 2, ih);
                right -= 10;
            }
            if (_cfg.ShowArtist)
            {
                string artist = s.Artist;
                if (_cfg.ArtistMaxChars > 0 && artist.Length > _cfg.ArtistMaxChars)
                    artist = PixelFont.Ellipsize(artist, _cfg.ArtistMaxChars);
                DrawText(_detail, artist, 0, right, y, dx, _cfg.ScrollArtist, since - StaggerMs);
            }
            y += _detail.Height;
        }

        if (bar)
        {
            y += 3;
            double frac = Math.Clamp(pos / s.Length, 0, 1);
            int fill = (int)Math.Round(_w * frac);
            for (int x = fill; x < _w; x += 2) _c.Set(x, y + 1); // dotted track
            _c.Fill(0, y, fill, 3);
        }
        return _c.Pack();
    }

    private void DrawText(PixelFont font, string text, int x0, int x1, int y, int dx, bool scroll, double sinceMs)
    {
        int areaW = x1 - x0;
        if (areaW <= 0 || text.Length == 0) return;
        var full = font.Get(text);

        if (full.W <= areaW) { _c.Blit(full, x0 + dx, y, x0, x1); return; }
        if (!scroll) { _c.Blit(font.Fit(text, areaW), x0 + dx, y, x0, x1); return; }

        // Smooth marquee: hold at the start, scroll one full loop, hold again.
        int off = 0;
        double t = sinceMs - SlideMs;
        if (t > 0)
        {
            int loop = full.W + Gap;
            double hold = _cfg.ScrollHoldMs;
            double cycle = hold + loop * 1000.0 / _cfg.ScrollSpeed;
            double phase = t % cycle;
            if (phase > hold) off = Math.Min(loop, (int)((phase - hold) * _cfg.ScrollSpeed / 1000));
        }
        _c.Blit(full, x0 + dx - off, y, x0, x1);
        _c.Blit(full, x0 + dx - off + full.W + Gap, y, x0, x1);
    }

    /// <summary>Follow the Windows clock setting (12h vs 24h).</summary>
    private static bool Use24h =>
        System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');

    private static int SlideOffset(double ms)
    {
        if (ms <= 0) return Canvas.W;
        if (ms >= SlideMs) return 0;
        double eased = 1 - Math.Pow(1 - ms / SlideMs, 3); // ease-out: fast in, settles gently
        return (int)Math.Round((1 - eased) * Canvas.W);
    }

    private string FormatTime(Snapshot s, TimeSpan pos)
    {
        switch (_cfg.TimeDisplay)
        {
            case "none": return "";
            case "clock": return DateTime.Now.ToString(Use24h ? "H:mm" : "h:mm");
        }
        if (s.Length <= TimeSpan.Zero) return ""; // live streams etc.
        return _cfg.TimeDisplay switch
        {
            "remaining" => "-" + Fmt(s.Length - pos),
            "elapsed/total" => Fmt(pos) + "/" + Fmt(s.Length),
            _ => Fmt(pos),
        };
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public void Dispose() { _title.Dispose(); _detail.Dispose(); _clock.Dispose(); _volLabel.Dispose(); _text3d.Dispose(); }
}
