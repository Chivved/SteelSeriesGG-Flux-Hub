using System.Text;
using System.Text.Json;

namespace Prism;

/// <summary>
/// What a hub's key editor needs (Flux reads these through config.schema.json's "x-keyboard"):
///
///   Prism.exe --layout [OUT]
///       The physical keyboard (Apex Pro TKL, ANSI) as JSON, to OUT or stdout:
///       { "board": "...", "width": W, "height": H,
///         "keys":  [ { "index": bitmap index, "label": "ESC", "x": ..., "y": ..., "w": ..., "h": ... }, ... ],
///         "decor": [ { "label": "OLED", "x": ..., "y": ..., "w": ..., "h": ... } ] }
///       Positions and sizes are in key units (1 = a normal key). Indices come from KeyMap, so what the
///       editor draws and what lights up always agree.
///
///   Prism.exe --preview OUT [--config PATH] [--layer active|idle|reactive|sleep] [--press i,j,k]
///       Renders a layer for the config at PATH (default: config.json next to the exe) at 30 fps:
///         active    the Active layer (the effect plus keys' own effects), 2 loops of the slowest moving
///                   effect in use (1 frame if nothing moves)
///         idle      the Idle layer at full strength, keys' own idle effects included, 2 loops
///         sleep     one frame of Active dimmed as while the monitor is off (keys' own sleep brightness included)
///         reactive  Active with the --press keys (default: a few spread-out keys) pressed one after another,
///                   until the last one has faded: one loop
///       and writes OUT:
///         line 1: a JSON header, then "\n":  {"fps":30,"frames":N,"keys":132,"loopSeconds":S,"layer":"..."}
///         then N frames of 132 x 3 bytes (R, G, B per key in bitmap order, brightness applied).
///       Exit 0 = written, 1 = failed. Never takes the single-instance lock or talks to GG, so it works
///       whether the normal instance is running or not.
/// </summary>
public static class Editor
{
    public const int PreviewFps = 30;
    const int MaxPreviewFrames = PreviewFps * 120; // never more than 2 minutes

    public static int Layout(string? outPath)
    {
        try
        {
            var keys = new List<object>();
            void Key(string label, double x, double y, double w, int scan, bool e0 = false)
            {
                int index = KeyMap.Index((ushort)scan, e0, 0);
                if (index >= 0) keys.Add(new { index, label, x, y, w, h = 1.0 });
            }
            void Row(double y, double x, string labels, int firstScan)
            {
                // A run of 1u keys whose scan codes follow on (e.g. 1-0, Q-P).
                foreach (var l in labels.Split(' ')) { Key(l, x, y, 1, firstScan++); x += 1; }
            }

            // Function row (y 0): Esc, F1-F4, F5-F8, F9-F12 in groups; the OLED and dial sit over the nav cluster.
            Key("ESC", 0, 0, 1, 0x01);
            for (int i = 0; i < 4; i++) Key($"F{i + 1}", 2 + i, 0, 1, 0x3B + i);
            for (int i = 0; i < 4; i++) Key($"F{i + 5}", 6.5 + i, 0, 1, 0x3F + i);
            Key("F9", 11, 0, 1, 0x43); Key("F10", 12, 0, 1, 0x44); Key("F11", 13, 0, 1, 0x57); Key("F12", 14, 0, 1, 0x58);

            // Number row (y 1.25).
            const double r1 = 1.25, r2 = 2.25, r3 = 3.25, r4 = 4.25, r5 = 5.25, nav = 15.25;
            Key("~", 0, r1, 1, 0x29);
            Row(r1, 1, "1 2 3 4 5 6 7 8 9 0 - =", 0x02);
            Key("BKSP", 13, r1, 2, 0x0E);
            Key("INS", nav, r1, 1, 0x52, true); Key("HM", nav + 1, r1, 1, 0x47, true); Key("PU", nav + 2, r1, 1, 0x49, true);

            Key("TAB", 0, r2, 1.5, 0x0F);
            Row(r2, 1.5, "Q W E R T Y U I O P [ ]", 0x10);
            Key("\\", 13.5, r2, 1.5, 0x2B);
            Key("DEL", nav, r2, 1, 0x53, true); Key("END", nav + 1, r2, 1, 0x4F, true); Key("PD", nav + 2, r2, 1, 0x51, true);

            Key("CAPS", 0, r3, 1.75, 0x3A);
            Row(r3, 1.75, "A S D F G H J K L ; '", 0x1E);
            Key("ENTER", 12.75, r3, 2.25, 0x1C);

            Key("SHIFT", 0, r4, 2.25, 0x2A);
            Row(r4, 2.25, "Z X C V B N M , . /", 0x2C);
            Key("SHIFT", 12.25, r4, 2.75, 0x36);
            Key("↑", nav + 1, r4, 1, 0x48, true);

            Key("CTRL", 0, r5, 1.25, 0x1D);
            Key("WIN", 1.25, r5, 1.25, 0x5B, true);
            Key("ALT", 2.5, r5, 1.25, 0x38);
            Key("SPACE", 3.75, r5, 6.25, 0x39);
            Key("ALT", 10, r5, 1.25, 0x38, true);
            Key("FN", 11.25, r5, 1.25, 0x5C, true);   // the SteelSeries key sits where a right Win key would be
            Key("MENU", 12.5, r5, 1.25, 0x5D, true);
            Key("CTRL", 13.75, r5, 1.25, 0x1D, true);
            Key("←", nav, r5, 1, 0x4B, true); Key("↓", nav + 1, r5, 1, 0x50, true); Key("→", nav + 2, r5, 1, 0x4D, true);

            var layout = new
            {
                board = "Apex Pro TKL",
                width = nav + 3,
                height = r5 + 1,
                keys,
                decor = new[] { new { label = "OLED", x = nav, y = 0.0, w = 3.0, h = 1.0 } },
            };
            string json = JsonSerializer.Serialize(layout, new JsonSerializerOptions { WriteIndented = true });
            if (outPath is null) { Console.Out.Write(json); Console.Out.Flush(); }
            else File.WriteAllText(outPath, json);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("layout failed: " + ex.Message);
            return 1;
        }
    }

    // Reactive preview: a press every PressGap s after Lead s, each held for PressHold s.
    const double PressLead = 0.4, PressGap = 0.55, PressHold = 0.2;
    const int MaxPresses = 12;

    /// <summary>Keys pressed in a reactive preview when none are given: 1, T, G, L and the spacebar.</summary>
    static readonly int[] DefaultPresses = { 23, 49, 71, 75, 116 };

    /// <param name="layer">
    /// active: the Active layer. idle: the Idle layer at full strength (keys with their own idle effect
    /// included). sleep: one frame of Active dimmed as while the monitor is off. reactive: Active with
    /// <paramref name="press"/> keys (comma-separated bitmap indices) pressed one after another.
    /// </param>
    public static int Preview(string outPath, string? configPath, string layer = "active", string? press = null)
    {
        try
        {
            Log.Enabled = false; // a hub runs this on every edit: keep log.txt for the real app
            AudioVisualizer.Simulate = true; // the Audio visualizer plays made-up music instead of listening
            var cfg = Config.TryLoad(configPath ?? Config.FilePath);
            if (cfg is null) { Console.Error.WriteLine("preview: couldn't read the config"); return 1; }
            layer = layer.Trim().ToLowerInvariant();
            if (layer is not ("active" or "idle" or "reactive" or "sleep")) { Console.Error.WriteLine($"preview: unknown layer \"{layer}\""); return 1; }

            double ActiveLoop()
            {
                double l = Effects.LoopSeconds(cfg.Effect, cfg);
                foreach (var k in cfg.KeyList) l = Math.Max(l, Effects.LoopSeconds(k.Effect, k.Own ?? cfg));
                return l;
            }

            int[] presses = Array.Empty<int>();
            double loop;
            int frames;
            switch (layer)
            {
                case "idle":
                    loop = cfg.IdleEffect == "active" ? ActiveLoop() : Effects.LoopSeconds(cfg.IdleEffect, cfg);
                    foreach (var k in cfg.IdleKeyList) loop = Math.Max(loop, Effects.LoopSeconds(k.Effect, k.Own ?? cfg));
                    frames = loop > 0 ? (int)Math.Round(2 * loop * PreviewFps) : 1;
                    break;
                case "sleep":
                    loop = 0;
                    frames = 1;
                    break;
                case "reactive":
                    presses = (press ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => int.TryParse(s, out int i) ? i : -1).Where(i => i >= 0 && i < KeyFrame.Count).Distinct().Take(MaxPresses).ToArray();
                    if (presses.Length == 0) presses = DefaultPresses;
                    // The presses, then time for the last one to fade, plus a moment of rest before it repeats.
                    loop = PressLead + (presses.Length - 1) * PressGap + PressHold + cfg.MaxFadeMs / 1000.0 + 0.5;
                    frames = (int)Math.Round(loop * PreviewFps);
                    break;
                default:
                    loop = ActiveLoop();
                    frames = loop > 0 ? (int)Math.Round(2 * loop * PreviewFps) : 1;
                    break;
            }
            frames = Math.Clamp(frames, 1, MaxPreviewFrames);

            var f = new KeyFrame();
            var idle = new KeyFrame();
            var scratch = new KeyFrame();
            var reactive = new Reactive();
            double bright = cfg.Brightness / 100.0;
            int nextPress = 0;
            var releases = new List<(long At, int Index)>();
            string tmp = outPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                string header = JsonSerializer.Serialize(new { fps = PreviewFps, frames, keys = KeyFrame.Count, loopSeconds = loop, layer }) + "\n";
                fs.Write(Encoding.UTF8.GetBytes(header));
                var buf = new byte[KeyFrame.Count * 3];
                for (int n = 0; n < frames; n++)
                {
                    double t = n / (double)PreviewFps;
                    long ms = (long)Math.Round(t * 1000);
                    Effects.DrawActive(cfg, bright, f, t, scratch);
                    var shown = f;
                    switch (layer)
                    {
                        case "idle":
                            Effects.DrawIdle(cfg, bright, f, idle, t, scratch);
                            shown = idle;
                            break;
                        case "sleep":
                            for (int i = 0; i < KeyFrame.Count; i++)
                                f.Keys[i] = f.Keys[i].Scale((cfg.SleepKeys[i] >= 0 ? cfg.SleepKeys[i] : cfg.SleepBrightness) / 100.0);
                            break;
                        case "reactive":
                            while (nextPress < presses.Length && t >= PressLead + nextPress * PressGap)
                            {
                                reactive.Press(presses[nextPress], true, ms);
                                releases.Add((ms + (long)(PressHold * 1000), presses[nextPress]));
                                nextPress++;
                            }
                            foreach (var r in releases.Where(r => r.At <= ms).ToList()) { reactive.Press(r.Index, false, ms); releases.Remove(r); }
                            reactive.Draw(cfg, f, ms, baseStatic: false);
                            break;
                    }
                    for (int i = 0; i < KeyFrame.Count; i++)
                    {
                        buf[i * 3] = shown.Keys[i].R; buf[i * 3 + 1] = shown.Keys[i].G; buf[i * 3 + 2] = shown.Keys[i].B;
                    }
                    fs.Write(buf);
                }
            }
            File.Move(tmp, outPath, overwrite: true);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("preview failed: " + ex.Message);
            return 1;
        }
    }
}
