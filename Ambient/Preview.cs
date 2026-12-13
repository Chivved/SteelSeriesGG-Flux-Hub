using System.Drawing;
using System.Drawing.Imaging;

namespace Ambient;

/// <summary>
/// Dev tool: <c>Ambient.exe --preview &lt;folder&gt;</c> renders sample frames of every screen to PNGs
/// (4x scale, frames stacked top to bottom) so layout changes can be checked without the keyboard.
/// Uses the current config.json. Does not talk to GG.
/// </summary>
public static class Preview
{
    private const int Scale = 4, Pad = 6;

    public static void Run(string dir, Config cfg)
    {
        Directory.CreateDirectory(dir);
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        var playing = new Snapshot("Spotify.exe", "Bohemian Rhapsody - Remastered 2011", "Queen", true,
            TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(355), t0);
        var paused = new Snapshot("Chrome", "Short Title", "Some Extremely Long Channel Name Official", false,
            TimeSpan.FromSeconds(3725), TimeSpan.FromSeconds(5400), t0);

        Save(dir, "playing_long_title", cfg, t0, new[] { 100, 250, 700, 2400, 3500, 5000 }, (r, at) => r.Render(playing, at));
        Save(dir, "paused_long_artist", cfg, t0, new[] { 700, 1200 }, (r, at) => r.Render(paused, at));
        Save(dir, "idle_clock", cfg, t0, new[] { 100, 300, 900, 1600 }, (r, at) => r.RenderIdle(at));
        int[] levels = { 0, 7, 24, 58, 100, 40 };
        Save(dir, "volume", cfg, t0, new[] { 0, 1, 2, 3, 4, 5 }, (r, at) =>
        {
            int i = (int)(at - t0).TotalMilliseconds;
            return r.RenderVolume(levels[i], i == 5, 0);
        });
        // Category hotkey pop-up (shown alone).
        Save(dir, "category_label", cfg, t0, new[] { 0, 1, 2, 3 }, (r, at) =>
            r.OverlayLabel(Config.CategoryLabel(Config.Categories[(int)(at - t0).TotalMilliseconds])));
        foreach (var name in Animations.Names)
            Save(dir, "anim_" + name, cfg, t0, new[] { 0, 400, 800, 1200 }, (r, at) => r.RenderAnimation(name, at));
    }

    /// <summary>
    /// <c>--preview &lt;folder&gt; &lt;animation&gt; [frames=16] [stepMs=150] [startSec=100]</c>: a 4-column contact
    /// sheet of consecutive frames of one animation, for judging motion.
    /// </summary>
    public static void Sheet(string dir, string name, int frames, int stepMs, double startSec, bool live = false)
    {
        // live: real time and real audio (for tuning the visualizers against what's playing).
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (live) for (int i = 0; i < 40; i++) { Animations.Draw(name, new Canvas(), clock.Elapsed.TotalSeconds); Thread.Sleep(50); }
        Directory.CreateDirectory(dir);
        const int s = 3, cols = 4, gap = 4;
        var c = new Canvas();
        int rows = (frames + cols - 1) / cols;
        using var img = new Bitmap(cols * (Canvas.W * s + gap), rows * (Canvas.H * s + gap));
        using (var g = Graphics.FromImage(img))
        {
            g.Clear(Color.FromArgb(70, 70, 70));
            for (int f = 0; f < frames; f++)
            {
                c.Clear();
                if (live) Thread.Sleep(stepMs);
                Animations.Draw(name, c, live ? clock.Elapsed.TotalSeconds : startSec + f * stepMs / 1000.0);
                var frame = c.Pack();
                int ox = f % cols * (Canvas.W * s + gap), oy = f / cols * (Canvas.H * s + gap);
                g.FillRectangle(Brushes.Black, ox, oy, Canvas.W * s, Canvas.H * s);
                for (int i = 0; i < Canvas.W * Canvas.H; i++)
                    if ((frame[i >> 3] & (0x80 >> (i & 7))) != 0)
                        g.FillRectangle(Brushes.White, ox + i % Canvas.W * s, oy + i / Canvas.W * s, s, s);
            }
        }
        img.Save(Path.Combine(dir, $"sheet_{name}.png"), ImageFormat.Png);
    }

    private static void Save(string dir, string name, Config cfg, DateTimeOffset t0, int[] times,
        Func<Renderer, DateTimeOffset, byte[]> render)
    {
        using var r = new Renderer(cfg);
        int frameH = Canvas.H * Scale + Pad;
        using var img = new Bitmap(Canvas.W * Scale, times.Length * frameH);
        using (var g = Graphics.FromImage(img))
        {
            g.Clear(Color.FromArgb(60, 60, 60));
            for (int f = 0; f < times.Length; f++)
            {
                var frame = render(r, t0.AddMilliseconds(times[f]));
                for (int i = 0; i < Canvas.W * Canvas.H; i++)
                {
                    bool on = (frame[i >> 3] & (0x80 >> (i & 7))) != 0;
                    g.FillRectangle(on ? Brushes.White : Brushes.Black,
                        i % Canvas.W * Scale, f * frameH + i / Canvas.W * Scale, Scale, Scale);
                }
            }
        }
        img.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }
}
