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
        UtilityScreens.Fake = true;
        using (var u = new UtilityScreens(cfg))
        {
            foreach (var name in UtilityScreens.Names.Where(n => n != "focus"))
                SaveFrames(dir, "util_" + name, new[] { 0, 8000, 16000 }.Select(ms => u.Render(name, t0.AddMilliseconds(ms), ms)).ToArray());
            using (var g = new UtilityScreens(cfg with { SystemLayout = "graphs" })) SaveFrames(dir, "util_system_graphs", new[] { g.Render("system", t0, 0) });
            using (var nn = new UtilityScreens(cfg with { NetworkLayout = "numbers" })) SaveFrames(dir, "util_network_numbers", new[] { nn.Render("network", t0, 0) });
            using (var one = new UtilityScreens(cfg with { WorldClocks = new[] { new WorldClock("Asia/Tokyo") } })) SaveFrames(dir, "util_worldclock_one", new[] { one.Render("worldclock", t0, 0) });
            using (var big = new UtilityScreens(cfg with { WorldClockLayout = "big", WorldClocks = new[] { new WorldClock("America/New_York", "Mom"), new WorldClock("Asia/Tokyo") } }))
                SaveFrames(dir, "util_worldclock_big", new[] { big.Render("worldclock", t0, 0), big.Render("worldclock", t0.AddSeconds(5), 0) });
            using (var gb = new UtilityScreens(cfg with { SystemMemoryUnit = "gb" })) SaveFrames(dir, "util_system_gb", new[] { gb.Render("system", t0, 0) });
            using (var dl = new UtilityScreens(cfg with { NetworkLayout = "downloads" })) SaveFrames(dir, "util_network_downloads", new[] { dl.Render("network", t0, 0) });
            using (var mix = new UtilityScreens(cfg with { SonarShowChatMix = false })) SaveFrames(dir, "util_sonar_nomix", new[] { mix.Render("sonar", t0, 0) });
            using (var one = new UtilityScreens(cfg with { BatteryDevices = new[] { new BatteryPick("Arctis Nova 7") } })) SaveFrames(dir, "util_battery_one", new[] { one.Render("battery", t0, 0) });
            // Status icons: tagged screens draw narrower and the column goes on the right.
            var icons = new List<Indicators.Icon> { Indicators.Icon.Caps, Indicators.Icon.Num, Indicators.Icon.Mic, Indicators.Icon.Bell };
            var narrow = Canvas.W - Indicators.Column - 2;
            var withIcons = new[] { "system", "network", "sonar", "battery", "worldclock" }.Select(n =>
            {
                var f = u.Render(n, t0, 0, narrow);
                Indicators.Overlay(f, icons.Take(n == "sonar" ? 2 : 4).ToList());
                return f;
            }).ToList();
            using (var rr = new Renderer(cfg))
            {
                rr.Render(playing, t0, narrow); var f1 = rr.Render(playing, t0.AddSeconds(3), narrow); Indicators.Overlay(f1, icons.Take(1).ToList()); withIcons.Add(f1);
                rr.RenderIdle(t0, narrow); var f2 = rr.RenderIdle(t0.AddSeconds(3), narrow); Indicators.Overlay(f2, icons.Skip(2).ToList()); withIcons.Add(f2);
                withIcons.Add(rr.RenderNotification(new Notifications.Note(1, "Discord", "New message from a friend", "Are you on tonight? Starting at nine", 0), 0));
            }
            SaveFrames(dir, "status_icons", withIcons.ToArray());
            var frames = new List<byte[]>();
            var nowT = DateTimeOffset.Now;
            var day = nowT.UtcDateTime;
            frames.Add(u.Render("focus", nowT, 0));                        // not started
            u.Timer.StartPause(day.AddMinutes(-7.5));
            frames.Add(u.Render("focus", nowT, 0));                        // running
            u.Timer.StartPause(day);
            frames.Add(u.Render("focus", nowT, 100));                      // paused (blink on)
            u.Timer.Reset(); u.Timer.StartPause(day.AddSeconds(-754.3));
            frames.Add(u.Render("focus", nowT, 0));                        // stopwatch
            u.Timer.Alert("BREAK", 0);
            frames.Add(u.RenderAlert(0));
            frames.Add(u.RenderAlert(500));
            SaveFrames(dir, "util_focus", frames.ToArray());
        }
        UtilityScreens.Fake = false;
        Text3D.Title = playing.Title; Text3D.Artist = playing.Artist;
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
        if (live && !UtilityScreens.IsKnown(name)) for (int i = 0; i < 40; i++) { Animations.Draw(name, new Canvas(), clock.Elapsed.TotalSeconds); Thread.Sleep(50); }
        Directory.CreateDirectory(dir);
        const int s = 3, cols = 4, gap = 4;
        // A utility screen: real readings, one frame per step.
        using var util = UtilityScreens.IsKnown(name) ? new UtilityScreens(Config.TryLoad() ?? new Config().Normalize()) : null;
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
                byte[] frame;
                if (util is not null) { Thread.Sleep(stepMs); frame = util.Render(name, DateTimeOffset.Now, clock.ElapsedMilliseconds); }
                else
                {
                    Animations.Draw(name, c, live ? clock.Elapsed.TotalSeconds : startSec + f * stepMs / 1000.0);
                    frame = c.Pack();
                }
                int ox = f % cols * (Canvas.W * s + gap), oy = f / cols * (Canvas.H * s + gap);
                g.FillRectangle(Brushes.Black, ox, oy, Canvas.W * s, Canvas.H * s);
                for (int i = 0; i < Canvas.W * Canvas.H; i++)
                    if ((frame[i >> 3] & (0x80 >> (i & 7))) != 0)
                        g.FillRectangle(Brushes.White, ox + i % Canvas.W * s, oy + i / Canvas.W * s, s, s);
            }
        }
        img.Save(Path.Combine(dir, $"sheet_{name}.png"), ImageFormat.Png);
    }

    private static void SaveFrames(string dir, string name, byte[][] frames)
    {
        int frameH = Canvas.H * Scale + Pad;
        using var img = new Bitmap(Canvas.W * Scale, frames.Length * frameH);
        using (var g = Graphics.FromImage(img))
        {
            g.Clear(Color.FromArgb(60, 60, 60));
            for (int f = 0; f < frames.Length; f++)
                for (int i = 0; i < Canvas.W * Canvas.H; i++)
                {
                    bool on = (frames[f][i >> 3] & (0x80 >> (i & 7))) != 0;
                    g.FillRectangle(on ? Brushes.White : Brushes.Black, i % Canvas.W * Scale, f * frameH + i / Canvas.W * Scale, Scale, Scale);
                }
        }
        img.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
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
