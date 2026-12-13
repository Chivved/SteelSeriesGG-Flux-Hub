namespace Prism;

/// <summary>
/// The keyboard as GameSense's per-key bitmap: 22 columns x 6 rows = 132 keys, row-major from the
/// top-left (Esc). Keys a board doesn't have are ignored by GG. Effects paint into this every frame.
/// </summary>
public sealed class KeyFrame
{
    public const int Cols = 22, Rows = 6, Count = Cols * Rows;
    public readonly Rgb[] Keys = new Rgb[Count];

    public void Fill(Rgb c) => Array.Fill(Keys, c);
    public void Set(int col, int row, Rgb c) { if ((uint)col < Cols && (uint)row < Rows) Keys[row * Cols + col] = c; }

    public bool SameAs(KeyFrame? other) => other is not null && Keys.AsSpan().SequenceEqual(other.Keys);
    public KeyFrame Copy() { var f = new KeyFrame(); Keys.CopyTo(f.Keys, 0); return f; }
}

/// <summary>
/// The colour effects (the base layer): each draws the whole keyboard for time t (seconds), and the
/// main loop sends a frame only when it differs from the last one. Reactive effects are drawn on top
/// (see <see cref="Reactive"/>).
///
/// To add one: add its name to <see cref="Names"/> (and the schema's "effect" enum), draw it in
/// <see cref="Draw"/>, and list it in <see cref="IsAnimated"/> if it moves.
/// </summary>
public static class Effects
{
    public static readonly string[] Names = { "solid", "spectrum", "color-fusion", "rainbow-split", "snowfall", "audio-visualizer" };

    public static bool IsKnown(string name) => Array.IndexOf(Names, name) >= 0;

    /// <summary>True if the effect changes over time (the loop then runs at full rate).</summary>
    public static bool IsAnimated(string name) => name is "spectrum" or "color-fusion" or "rainbow-split" or "snowfall" or "audio-visualizer";

    /// <param name="cfg">Per-effect settings (Spectrum, Color Fusion). Null = their defaults.</param>
    public static void Draw(string effect, Rgb solid, int speed, double bright, KeyFrame f, double t, Config? cfg = null)
    {
        switch (effect)
        {
            case "spectrum": Spectrum(f, t, speed, bright, cfg ?? new Config()); break;
            case "color-fusion": ColorFusion(f, t, speed, bright, cfg ?? new Config()); break;
            case "rainbow-split": RainbowSplit(f, t, speed, bright, cfg ?? new Config()); break;
            case "snowfall": Snowfall(f, t, speed, bright, cfg ?? new Config()); break;
            case "audio-visualizer": AudioVisualizer.Draw(f, t, bright, cfg ?? new Config().Normalize()); break;
            case "off": f.Fill(default); break;
            default: f.Fill(solid.Scale(bright)); break; // "solid"
        }
    }

    /// <summary>
    /// The Active layer: the main effect, then keys with their own effect ("keyEffects"). Each other effect in
    /// use is drawn once into <paramref name="scratch"/> and its keys copied from there; solid keys get their
    /// colour, off keys go dark.
    /// </summary>
    public static void DrawActive(Config cfg, double bright, KeyFrame f, double t, KeyFrame scratch)
    {
        Draw(cfg.Effect, cfg.BaseColor, cfg.SpeedOf(cfg.Effect), bright, f, t, cfg);
        DrawKeys(cfg.KeyList, cfg.Effect, cfg, bright, f, t, scratch);
    }

    /// <summary>
    /// The Idle layer into <paramref name="idle"/>: the idle effect ("active" = what Active shows, taken from
    /// <paramref name="active"/>), then keys with their own idle effect.
    /// </summary>
    public static void DrawIdle(Config cfg, double bright, KeyFrame active, KeyFrame idle, double t, KeyFrame scratch)
    {
        if (cfg.IdleEffect == "active") active.Keys.CopyTo(idle.Keys, 0);
        else Draw(cfg.IdleEffect, cfg.IdleRgb, cfg.SpeedOf(cfg.IdleEffect), bright, idle, t, cfg);
        DrawKeys(cfg.IdleKeyList, cfg.IdleEffect, cfg, bright, idle, t, scratch);
    }

    /// <summary>
    /// Keys with their own effect, over a layer whose main effect is <paramref name="main"/>. Each other effect
    /// in use is drawn once into <paramref name="scratch"/> and its keys copied from there; solid keys get their
    /// colour, off keys go dark.
    /// </summary>
    static void DrawKeys(KeyLook[] keys, string main, Config cfg, double bright, KeyFrame f, double t, KeyFrame scratch)
    {
        if (keys.Length == 0) return;
        foreach (var name in Names)
        {
            // Solid keys are done below; keys set to the main effect (with the keyboard's settings) already show it.
            if (name == "solid" || name == main) continue;
            bool any = false;
            foreach (var k in keys) if (k.Effect == name && k.Own is null) { any = true; break; }
            if (!any) continue;
            Draw(name, default, cfg.SpeedOf(name), bright, scratch, t, cfg);
            foreach (var k in keys) if (k.Effect == name && k.Own is null) f.Keys[k.Index] = scratch.Keys[k.Index];
        }
        // Keys with their own settings: each distinct set once (keys that share settings share the config object).
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i].Own is not { } own) continue;
            bool done = false;
            for (int j = 0; j < i; j++) if (ReferenceEquals(keys[j].Own, own) && keys[j].Effect == keys[i].Effect) { done = true; break; }
            if (done) continue;
            Draw(keys[i].Effect, default, own.SpeedOf(keys[i].Effect), bright, scratch, t, own);
            for (int j = i; j < keys.Length; j++)
                if (ReferenceEquals(keys[j].Own, own) && keys[j].Effect == keys[i].Effect) f.Keys[keys[j].Index] = scratch.Keys[keys[j].Index];
        }
        foreach (var k in keys)
            if (k.Effect == "solid") f.Keys[k.Index] = k.Color.Scale(bright);
            else if (k.Effect == "off") f.Keys[k.Index] = default;
    }

    /// <summary>
    /// Seconds for one full loop of an effect with these settings (0 = it doesn't move): what a preview plays.
    /// </summary>
    public static double LoopSeconds(string effect, Config cfg) => effect switch
    {
        "spectrum" => SpectrumSetup.For(cfg, cfg.SpectrumColors == "custom").CycleSeconds,
        "color-fusion" => cfg.FusionMotion switch
        {
            "flow" => Period(cfg.SpeedOf(effect)) * 0.5,
            "sweep" => Period(cfg.SpeedOf(effect)) * 0.48 * 4, // top pass + bottom pass, twice (the halves swap back)
            _ => Period(cfg.SpeedOf(effect)) * 0.96,
        },
        "rainbow-split" => SplitPass(cfg.SpeedOf(effect)) * (cfg.SplitDirection == "bounce" ? 2 : 1),
        "snowfall" => SnowFall(cfg.SpeedOf(effect)) * 2, // never repeats: a preview shows a few seconds of it
        "audio-visualizer" => 8,                         // a preview plays 8 s of made-up music
        _ => 0,
    };

    /// <summary>Seconds for one full cycle: speed 1 = 12 s, 50 = about 3.5 s, 100 = 1 s.</summary>
    public static double Period(int speed) => 12.0 * Math.Pow(1 / 12.0, (Math.Clamp(speed, 1, 100) - 1) / 99.0);

    /// <summary>
    /// Spectrum: colour bands rolling across the keyboard. spectrumColors "rainbow" runs the whole colour
    /// wheel (the classic rainbow wave); "custom" cycles through your own 2-6 colours (default hot pink and
    /// green, the old Pink-green effect), resting on each for spectrumHold percent of its time and blending
    /// to the next by spectrumBlend. spectrumDirection and spectrumSize set how the bands move and how big
    /// they are; the Speed slider sets how fast.
    /// </summary>
    private static void Spectrum(KeyFrame f, double t, int speed, double bright, Config cfg, bool? customOverride = null)
    {
        var sp = SpectrumSetup.For(cfg, customOverride ?? cfg.SpectrumColors == "custom");
        double shift = t / sp.CycleSeconds;
        for (int row = 0; row < KeyFrame.Rows; row++)
            for (int col = 0; col < KeyFrame.Cols; col++)
            {
                double p = sp.Place(col, row) / sp.KeysPerCycle - shift;
                f.Set(col, row, sp.At(p).Scale(bright));
            }
    }

    /// <summary>Seconds for one Rainbow split pass (middle to edges): about 1.6 s at speed 70.</summary>
    public static double SplitPass(int speed) => Period(speed) * 0.75;

    /// <summary>
    /// Rainbow split: a band (splitWidth keys wide) leaves the middle of the keyboard and sweeps out to both edges at
    /// once, then starts again from the middle. Keys the band isn't on show splitBackground (black = off), except
    /// for an optional fading trail (splitTrail keys) behind it. splitColors "rainbow" colours each key by how far it
    /// is from the middle (red there, through the rainbow to violet at the edges), "custom" uses splitColor.
    /// splitDirection: "out" (from the middle), "in" (from the edges to the middle) or "bounce" (out, then back in).
    /// </summary>
    private static void RainbowSplit(KeyFrame f, double t, int speed, double bright, Config cfg)
    {
        const double Center = 8.5, Reach = 9; // a TKL's columns are 0-17: the middle sits between 8 and 9
        double w = cfg.SplitWidth, half = w / 2, trail = cfg.SplitTrail;
        double p = t / SplitPass(speed);
        long loop = (long)Math.Floor(p);
        double u = p - loop;
        bool outward = cfg.SplitDirection switch { "in" => false, "bounce" => loop % 2 == 0, _ => true };
        if (!outward) u = 1 - u;
        // The head starts just before the middle (the band slides in) and ends past the edge plus the trail (it slides out).
        double head = -half + u * (Reach + w + trail);
        bool rainbow = cfg.SplitColors != "custom";
        Rgb solid = cfg.Hex(cfg.SplitColor), bg = cfg.Hex(cfg.SplitBackground);
        for (int col = 0; col < KeyFrame.Cols; col++)
        {
            double d = Math.Abs(col - Center);
            double x = d - head;                  // + = further out than the head
            double ahead = outward ? x : -x;      // + = where the band is going
            double lit = 1 - SmoothStep(half - 0.5, half + 0.5, Math.Abs(x));
            if (trail > 0 && ahead < -half) lit = Math.Max(lit, Math.Clamp(1 - (-ahead - half) / trail, 0, 1) * 0.85);
            var c = Rgb.Lerp(bg, rainbow ? Rgb.FromHue(Math.Min(d / Reach, 1) * 290) : solid, lit).Scale(bright);
            for (int row = 0; row < KeyFrame.Rows; row++) f.Set(col, row, c);
        }
    }

    /// <summary>Seconds a flake takes from above the top row to below the bottom row: about 2.5 s at speed 70.</summary>
    public static double SnowFall(int speed) => Period(speed) * 1.2;

    /// <summary>
    /// Snowfall: flakes (snowColor) drift down the keyboard over snowBackground, each column on its own random
    /// timing, at slightly different speeds. snowDensity (1-10) sets how many; snowTrail (0-3 keys) leaves a faint
    /// streak above each flake. Random but repeatable: the same time always draws the same picture.
    /// </summary>
    private static void Snowfall(KeyFrame f, double t, int speed, double bright, Config cfg)
    {
        double fall = SnowFall(speed), gap = fall * 3.0 / cfg.SnowDensity, trail = cfg.SnowTrail;
        Rgb flake = cfg.Hex(cfg.SnowColor), bg = cfg.Hex(cfg.SnowBackground);
        Span<double> lit = stackalloc double[KeyFrame.Rows];
        for (int col = 0; col < KeyFrame.Cols; col++)
        {
            lit.Clear();
            long first = (long)Math.Floor((t - fall * 1.3) / gap) - 1, last = (long)Math.Floor(t / gap) + 1;
            for (long k = first; k <= last; k++)
            {
                double h1 = Hash(col, k, 1), h2 = Hash(col, k, 2), h3 = Hash(col, k, 3);
                if (h3 > 0.55 + cfg.SnowDensity * 0.045) continue;      // some slots stay empty: gaps look natural
                double start = (k + h1 * 0.9) * gap, dur = fall * (0.8 + 0.5 * h2);
                double y = (t - start) / dur * (KeyFrame.Rows + 1 + trail) - 1; // row of the flake's centre
                for (int row = 0; row < KeyFrame.Rows; row++)
                {
                    double d = row - y;
                    double v = 1 - Math.Clamp(Math.Abs(d), 0, 1);                   // the flake
                    if (trail > 0 && d < 0) v = Math.Max(v, Math.Clamp(1 + d / (trail + 1), 0, 1) * 0.45); // its streak
                    if (v > lit[row]) lit[row] = v;
                }
            }
            for (int row = 0; row < KeyFrame.Rows; row++) f.Set(col, row, Rgb.Lerp(bg, flake, lit[row]).Scale(bright));
        }
    }

    /// <summary>A repeatable pseudo-random number in [0, 1) for (a, b, salt).</summary>
    private static double Hash(int a, long b, int salt)
    {
        ulong x = (ulong)a * 0x9E3779B97F4A7C15UL ^ (ulong)b * 0xC2B2AE3D27D4EB4FUL ^ (ulong)salt * 0x165667B19E3779F9UL;
        x ^= x >> 33; x *= 0xFF51AFD7ED558CCDUL; x ^= x >> 33; x *= 0xC4CEB93FE66AA9C5UL; x ^= x >> 33;
        return (x >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>The Spectrum settings worked out once per frame.</summary>
    private sealed class SpectrumSetup
    {
        public bool Custom;
        public Rgb[] Colors = Array.Empty<Rgb>();
        public (double H, double S, double V)[] Hsv = Array.Empty<(double, double, double)>();
        public string Blend = "wheel", Direction = "right";
        public double Hold, CycleSeconds, KeysPerCycle, RowSkew;

        // The last setup for each kind, reused while the config is the same object (it's replaced on every reload).
        static Config? _rainbowCfg, _customCfg;
        static SpectrumSetup? _rainbow, _custom;

        public static SpectrumSetup For(Config cfg, bool custom)
        {
            if (custom ? ReferenceEquals(cfg, _customCfg) : ReferenceEquals(cfg, _rainbowCfg)) return (custom ? _custom : _rainbow)!;
            var s = Build(cfg, custom);
            if (custom) { _custom = s; _customCfg = cfg; } else { _rainbow = s; _rainbowCfg = cfg; }
            return s;
        }

        static SpectrumSetup Build(Config cfg, bool custom)
        {
            var s = new SpectrumSetup
            {
                Custom = custom,
                Blend = cfg.SpectrumBlend, Direction = cfg.SpectrumDirection, Hold = cfg.SpectrumHold / 100.0,
            };
            double size = cfg.SpectrumSize / 100.0;
            if (s.Custom)
            {
                s.Colors = cfg.SpectrumPalette();
                s.Hsv = Array.ConvertAll(s.Colors, ToHsv);
                int n = s.Colors.Length;
                // Two colours match the old Pink-green exactly; more colours keep the same time and width per colour.
                s.CycleSeconds = Period(cfg.SpeedOf("spectrum")) * 1.5 * n / 2;
                s.KeysPerCycle = KeyFrame.Cols / 0.75 * n / 2 * size;
                s.RowSkew = 0.02;
            }
            else
            {
                s.CycleSeconds = Period(cfg.SpeedOf("spectrum"));
                s.KeysPerCycle = KeyFrame.Cols * size;
                s.RowSkew = 0.025;
            }
            return s;
        }

        /// <summary>How far along the bands' path a key is, in keys (bands move towards higher values).</summary>
        public double Place(int col, int row)
        {
            double skew = row * RowSkew * KeysPerCycle; // a slight slant, as the original effects had
            switch (Direction)
            {
                case "left": return -col + skew;
                case "down": return row * KeyFrame.Cols / (double)KeyFrame.Rows;   // one keyboard height = one keyboard width
                case "up": return -row * KeyFrame.Cols / (double)KeyFrame.Rows;
                case "out": case "in":
                    double dx = col - 8.5, dy = (row - 2.5) * 2;                   // from the middle of a TKL board
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    return Direction == "out" ? d : -d;
                case "whole": return 0;
                default: return col + skew;                                        // "right"
            }
        }

        /// <summary>The colour at a phase (1 = one full cycle; any value).</summary>
        public Rgb At(double p)
        {
            p -= Math.Floor(p);
            if (!Custom) return Rgb.FromHue(p * 360);
            int n = Colors.Length;
            double x = p * n;
            int i = Math.Min((int)x, n - 1), j = (i + 1) % n;
            double u = x - i;
            if (Hold > 0) u = SmoothStep(Hold / 2, 1 - Hold / 2, u); // rest on each colour, then move on
            switch (Blend)
            {
                case "mix": return Rgb.Lerp(Colors[i], Colors[j], u);
                case "solid": return u < 0.5 ? Colors[i] : Colors[j]; // hard edges: no colours in between
                case "shortest":
                {
                    double dh = Hsv[j].H - Hsv[i].H;
                    if (dh > 180) dh -= 360; else if (dh < -180) dh += 360;
                    return FromHsv(Hsv[i].H + dh * u, Lerp(Hsv[i].S, Hsv[j].S, u), Lerp(Hsv[i].V, Hsv[j].V, u));
                }
                default: // "wheel": straight along the hue numbers, e.g. pink (330) to green (130) through blue and cyan
                    return FromHsv(Lerp(Hsv[i].H, Hsv[j].H, u), Lerp(Hsv[i].S, Hsv[j].S, u), Lerp(Hsv[i].V, Hsv[j].V, u));
            }
        }

        static double Lerp(double a, double b, double k) => a + (b - a) * k;
    }

    private static (double H, double S, double V) ToHsv(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0;
        if (d > 0) h = ((max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4) * 60 + 360) % 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static Rgb FromHsv(double h, double s, double v)
    {
        var pure = Rgb.FromHue(h);
        double m = v * (1 - s), k = v * s;
        return new Rgb((int)Math.Round(pure.R * k + m * 255), (int)Math.Round(pure.G * k + m * 255), (int)Math.Round(pure.B * k + m * 255));
    }

    // Sweep geometry shared by Color Fusion's motions. A TKL board uses cols 0-17.
    private const double BoardLastCol = 17;

    /// <summary>
    /// Where the sweep is: a pass takes about 1.7 s at speed 50 (GG's is 1.68 s). Even passes run left to
    /// right over the top rows, odd passes right to left over the bottom rows. The band centre starts and ends
    /// reach keys off the board so the band and its lead fully enter and leave. Loop counts whole
    /// loops (top pass + bottom pass), U is 0..1 through the current pass, LoopPos is loops as a fraction.
    /// </summary>
    private static (bool BottomPass, double Band, long Loop, double U, double LoopPos) SweepAt(double t, int speed, double reach)
    {
        double p = t / (Period(speed) * 0.48);
        long n = (long)Math.Floor(p);
        double u = p - n;
        bool bottomPass = (n & 1) == 1;
        double left = -reach, right = BoardLastCol + reach;
        double band = bottomPass ? right - u * (right - left) : left + u * (right - left);
        return (bottomPass, band, n >> 1, u, p / 2);
    }

    /// <summary>
    /// Paints the band (width keys wide) over c for a key in the swept half, and a lead (leadWidth keys,
    /// 0 = none) just in front of it.
    /// </summary>
    private static Rgb SweepOver(Rgb c, int col, double band, bool movingRight, Rgb sweep, double width, Rgb lead, double leadWidth)
    {
        double half = width / 2;
        double s = 1 - SmoothStep(half - 0.3, half + 0.3, Math.Abs(col - band));
        c = Rgb.Lerp(c, sweep, s);
        if (leadWidth > 0)
        {
            double lh = leadWidth / 2;
            double leadPos = band + (movingRight ? 1 : -1) * (half + lh); // right in front of the band
            double w = 1 - SmoothStep(lh - 0.3, lh + 0.3, Math.Abs(col - leadPos));
            c = Rgb.Lerp(c, lead, w);
        }
        return c;
    }

    /// <summary>
    /// Color Fusion, "fade" motion (after GG's preset): Esc to Tab rows share one colour, Caps to Ctrl rows share another,
    /// and each half slowly cross-fades into the other's colour and back. The bottom half runs a quarter
    /// cycle behind the top, so the halves never pass the halfway point together, and the in-between colours
    /// are kept vivid (magenta to yellow goes through red, not a washed-out pink). On top, a band of the
    /// sweep colour (fusionSweepWidth keys) with a lead (fusionLeadWidth keys) runs round the keyboard in one
    /// continuous loop (see FadeTrack): right along the top rows, down the arrow keys, left along the bottom
    /// rows and up the left edge. Along the rows it slants for depth: each row's band is fusionSweepSlant keys
    /// ahead of the row below it. The band only passes over; it doesn't change the colours.
    /// </summary>
    private static void ColorFusion(KeyFrame f, double t, int speed, double bright, Config cfg)
    {
        Rgb a = cfg.Hex(cfg.FusionTopColor), b = cfg.Hex(cfg.FusionBottomColor);
        Rgb sweep = cfg.Hex(cfg.FusionSweepColor), lead = cfg.Hex(cfg.FusionLeadColor);
        // Other motions (what used to be the separate Fusion flow effect), with the same three colours.
        if (cfg.FusionMotion == "flow") { FlowWaves(f, t, speed, bright, sweep, a, b); return; }
        if (cfg.FusionMotion == "sweep") { FlowSweep(f, t, speed, bright, sweep, a, b); return; }
        double width = cfg.FusionSweepWidth, leadWidth = cfg.FusionLeadWidth, slant = cfg.FusionSweepSlant;
        double loops = t / (Period(speed) * 0.96);                           // one loop, about 3.4 s at speed 50
        double kTop = 0.5 - 0.5 * Math.Cos(Math.PI * loops);                 // 0 to 1 over one loop, back over the next
        double kBottom = 0.5 - 0.5 * Math.Cos(Math.PI * (loops - 0.5));      // same, a quarter cycle later
        Rgb top = Vivid(Rgb.Lerp(a, b, kTop)), bottom = Vivid(Rgb.Lerp(b, a, kBottom));
        // The band runs round one continuous track: right along the top half, down the nav / arrow-key
        // columns, left along the bottom half, and up the left edge back to the start.
        double head = (loops - Math.Floor(loops)) * FadeTrack.Length;        // where the band's centre is
        for (int row = 0; row < KeyFrame.Rows; row++)
        {
            for (int col = 0; col < KeyFrame.Cols; col++)
            {
                Rgb c = row < 3 ? top : bottom;
                if (col <= FadeTrack.LastCol)
                {
                    // Every side of the track near this key can light it (keys by a corner belong to two sides,
                    // so the band turns the corner instead of skipping it); the strongest wins.
                    double s = 0, w = 0, half = width / 2, lh = leadWidth / 2;
                    foreach (var (pos, off, horizontal) in FadeTrack.Sides(col, row))
                    {
                        double cross = 1 - SmoothStep(1.2, 1.8, off);                 // the band is 3 keys thick
                        if (cross <= 0) continue;
                        double q = horizontal ? pos + slant * (FadeTrack.RowCentre(row) - row) : pos; // higher rows run ahead, for depth
                        double along = FadeTrack.Wrap(q - head);
                        s = Math.Max(s, (1 - SmoothStep(half - 0.3, half + 0.3, Math.Abs(along))) * cross);
                        if (leadWidth > 0)
                            w = Math.Max(w, (1 - SmoothStep(lh - 0.3, lh + 0.3, Math.Abs(along - (half + lh)))) * cross);
                    }
                    c = Rgb.Lerp(c, sweep, s);
                    if (w > 0) c = Rgb.Lerp(c, lead, w);
                }
                f.Set(col, row, c.Scale(bright));
            }
        }
    }

    /// <summary>
    /// The loop Color Fusion's fade sweep follows, as a rectangle through key centres on a TKL board:
    /// top half along row 1 from col 1 to col 16, down cols 15-17 (nav cluster and arrows) to row 4,
    /// back along row 4, and up cols 0-2 to row 1. Positions along it are in keys. Keys within a key of
    /// a side (so 3 rows or columns) are on it.
    /// </summary>
    private static class FadeTrack
    {
        public const int LastCol = 17;
        const double L = 1, R = 16, T = 1, B = 4;
        public const double Length = 2 * (R - L) + 2 * (B - T);

        public static double RowCentre(int row) => row < 3 ? T : B;

        public static double Wrap(double d)
        {
            d %= Length;
            if (d > Length / 2) d -= Length; else if (d < -Length / 2) d += Length;
            return d;
        }

        /// <summary>
        /// For each side of the track (top, right, bottom, left): the position on it nearest a key, how far the
        /// key is from it (in whole keys, either way), and whether that side runs left-right.
        /// </summary>
        public static (double Pos, double Off, bool Horizontal)[] Sides(int col, int row) => SidesTable[row * KeyFrame.Cols + col];

        // Worked out once: the track never changes, and this runs for every key on every frame.
        static readonly (double, double, bool)[][] SidesTable =
            Enumerable.Range(0, KeyFrame.Count).Select(i => MakeSides(i % KeyFrame.Cols, i / KeyFrame.Cols)).ToArray();

        static (double Pos, double Off, bool Horizontal)[] MakeSides(int col, int row)
        {
            double x = Math.Clamp(col, L, R), y = Math.Clamp(row, T, B);
            // Candidates on each side: top, right, bottom, left.
            return new (double, double, bool)[]
            {
                (x - L, Math.Max(Math.Abs(col - x), Math.Abs(row - T)), true),
                ((R - L) + (y - T), Math.Max(Math.Abs(col - R), Math.Abs(row - y)), false),
                ((R - L) + (B - T) + (R - x), Math.Max(Math.Abs(col - x), Math.Abs(row - B)), true),
                (2 * (R - L) + (B - T) + (B - y), Math.Max(Math.Abs(col - L), Math.Abs(row - y)), false),
            };
        }
    }

    /// <summary>
    /// Color Fusion, "flow" motion: the top half flows right and the bottom half flows left through the three colours. The halves
    /// blend over the middle rows, the in-between colours are kept vivid.
    /// </summary>
    private static void FlowWaves(KeyFrame f, double t, int speed, double bright, Rgb c1, Rgb c2, Rgb c3)
    {
        (double Pos, Rgb Color)[] stops = { (0.00, c1), (0.41, c2), (0.85, c3) };
        double cycle = t / (Period(speed) * 0.5);
        const double keysPerCycle = 16;
        for (int row = 0; row < KeyFrame.Rows; row++)
        {
            double w = row switch { 0 or 1 => 0, 2 => 0.25, 3 => 0.75, _ => 1 }; // 0 = top wave, 1 = bottom wave
            for (int col = 0; col < KeyFrame.Cols; col++)
            {
                var top = Gradient(stops, col / keysPerCycle - cycle);          // moves right
                var bottom = Gradient(stops, -col / keysPerCycle - cycle + 0.5); // moves left
                f.Set(col, row, Vivid(Rgb.Lerp(top, bottom, w)).Scale(bright));
            }
        }
    }

    /// <summary>
    /// Color Fusion, "sweep" motion: the top rows start in the top colour and the bottom rows in the bottom colour. A band of the sweep colour
    /// runs left to right across the top rows and leaves the bottom colour behind it, while the bottom rows
    /// take the top colour, spreading out from the spacebar. Then the band runs back across the bottom rows.
    /// Each loop swaps the halves.
    /// </summary>
    private static void FlowSweep(KeyFrame f, double t, int speed, double bright, Rgb sweep, Rgb a, Rgb b)
    {
        const double SpaceCol = 6, SpaceRow = 5, SpreadMax = 8.5; // spread centre (spacebar) and the radius that covers the bottom rows
        var s = SweepAt(t, speed, 2.5);
        bool swapped = (s.Loop & 1) == 1;
        Rgb topStart = swapped ? b : a, bottomStart = swapped ? a : b;
        double radius = s.BottomPass ? 99 : s.U * SpreadMax;
        for (int row = 0; row < KeyFrame.Rows; row++)
        {
            bool topHalf = row < 3;
            for (int col = 0; col < KeyFrame.Cols; col++)
            {
                Rgb c;
                if (topHalf)
                {
                    double passed = s.BottomPass ? 1 : SmoothStep(-0.5, 0.5, s.Band - col); // 1 once the band has gone by
                    c = Rgb.Lerp(topStart, bottomStart, passed);
                }
                else
                {
                    double dx = (col - SpaceCol) * 0.6, dy = SpaceRow - row; // keys are wider apart than rows
                    double reached = s.BottomPass ? 1 : SmoothStep(-0.7, 0.7, radius - Math.Sqrt(dx * dx + dy * dy));
                    c = Rgb.Lerp(bottomStart, topStart, reached);
                }
                if (topHalf != s.BottomPass) c = SweepOver(c, col, s.Band, !s.BottomPass, sweep, 3, default, 0);
                f.Set(col, row, c.Scale(bright));
            }
        }
    }

    /// <summary>A looping gradient at p (any value; 1 = one full cycle, the last stop blends back into the first).</summary>
    private static Rgb Gradient((double Pos, Rgb Color)[] stops, double p)
    {
        p -= Math.Floor(p);
        for (int i = 0; i < stops.Length; i++)
        {
            var a = stops[i];
            (double Pos, Rgb Color) b = i + 1 < stops.Length ? stops[i + 1] : (stops[0].Pos + 1, stops[0].Color);
            if (p < a.Pos && i == 0) { a = (stops[^1].Pos - 1, stops[^1].Color); b = stops[0]; }
            else if (p < a.Pos || p >= b.Pos) continue;
            return Rgb.Lerp(a.Color, b.Color, (p - a.Pos) / (b.Pos - a.Pos));
        }
        return stops[0].Color;
    }

    /// <summary>Pulls a blended colour back towards full saturation and brightness, so gradients stay vivid.</summary>
    private static Rgb Vivid(Rgb c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        if (max == 0) return c;
        double cut = min * 0.6, k = 255.0 / (max - cut);
        return new Rgb((int)((c.R - cut) * k), (int)((c.G - cut) * k), (int)((c.B - cut) * k));
    }

    // Reactive style "spectrum": pressed keys cycle through Spectrum's colours (spectrumColors: the rainbow or your own).
    private static bool SpectrumCustom(Config cfg) => cfg.SpectrumColors == "custom";

    /// <summary>Seconds per cycle for the reactive "spectrum" style.</summary>
    public static double CyclePeriod(Config cfg) => SpectrumSetup.For(cfg, SpectrumCustom(cfg)).CycleSeconds;

    /// <summary>One key's colour for the reactive "spectrum" style at a phase (1 = one full cycle).</summary>
    public static Rgb StyleAt(double phase, Config cfg) => SpectrumSetup.For(cfg, SpectrumCustom(cfg)).At(phase);

    /// <summary>Draws the keyboard-wide wave the "spectrum" style shows (reactiveCycle "wave").</summary>
    public static void DrawStyleWave(double bright, KeyFrame f, double t, Config cfg) =>
        Spectrum(f, t, cfg.SpeedOf("spectrum"), bright, cfg, SpectrumCustom(cfg));

    /// <summary>
    /// Where a pressed key's RGB cycle starts so that it begins at the key's own colour: the phase whose
    /// hue is closest to it. Grey, white or unlit keys start at the beginning.
    /// </summary>
    public static double StartPhase(Rgb c, Config cfg)
    {
        if (!c.TryHue(out double hue)) return 0;
        if (!SpectrumCustom(cfg)) return hue / 360;
        var sp = SpectrumSetup.For(cfg, true);
        double best = 0, bestD = double.MaxValue;
        for (int s = 0; s < 200; s++)
        {
            double p = s / 200.0;
            if (!sp.At(p).TryHue(out double h)) continue;
            double d = Math.Abs(h - hue) % 360;
            d = Math.Min(d, 360 - d);
            if (d < bestD) { bestD = d; best = p; }
        }
        return best;
    }

    public static double SmoothStep(double a, double b, double x)
    {
        x = Math.Clamp((x - a) / (b - a), 0, 1);
        return x * x * (3 - 2 * x);
    }
}

/// <summary>
/// Reactive effects: drawn on top of the colour effect, driven by key presses (<see cref="KeyInput"/>).
///
/// To add one (ripple, explode, row flash...): add its name to <see cref="Names"/> and the schema's
/// "reactive" enum, and paint it in <see cref="Draw"/> from the per-key press and release times.
/// </summary>
public sealed class Reactive
{
    public static readonly string[] Names = { "off", "keypress" };

    /// <summary>What a lit key shows: one colour (reactiveColor), or a colour effect seen through the key.</summary>
    public static readonly string[] Styles = { "color", "spectrum" };

    /// <summary>Old style names: Rainbow and Palette (and the older Pink-green) are now Spectrum, which follows spectrumColors.</summary>
    public static string StyleAlias(string s) => s is "rainbow" or "palette" or "pink-green" ? "spectrum" : s;

    /// <summary>How an RGB key's cycle starts: at the key's own colour, or by joining a keyboard-wide wave.</summary>
    public static readonly string[] Cycles = { "from-key", "wave" };

    public static bool IsKnown(string name) => Array.IndexOf(Names, name) >= 0;

    // Per key: is it held, and when (ms on the loop's clock) was it last released.
    private readonly bool[] _down = new bool[KeyFrame.Count];
    private readonly long[] _releasedAt = new long[KeyFrame.Count];
    // RGB styles: each key runs its own cycle from the moment it's pressed, starting at the key's own colour.
    private readonly long[] _pressedAt = new long[KeyFrame.Count];
    private readonly double[] _startPhase = new double[KeyFrame.Count];
    private readonly bool[] _needStart = new bool[KeyFrame.Count];
    private int _held;
    // reactiveCycle "wave": the keyboard-wide effect that lit keys show, one per RGB style (drawn only when used).
    private readonly KeyFrame _wave = new();

    public Reactive() => Array.Fill(_releasedAt, long.MinValue / 2);

    public void Press(int index, bool down, long now)
    {
        if ((uint)index >= KeyFrame.Count) return;
        if (down && !_down[index]) { _held++; _pressedAt[index] = now; _needStart[index] = true; }
        if (!down && _down[index]) { _held--; _releasedAt[index] = now; }
        _down[index] = down;
    }

    public void Clear()
    {
        Array.Clear(_down);
        Array.Fill(_releasedAt, long.MinValue / 2);
        _held = 0;
    }

    /// <summary>True while something is lit or fading (the loop then runs at full rate).</summary>
    public bool Active(Config cfg, long now)
    {
        if (!cfg.ReactiveAny) return false;
        if (_held > 0) return true;
        foreach (long r in _releasedAt) if (now - r < cfg.MaxFadeMs) return true;
        return false;
    }

    /// <param name="baseStatic">The layer underneath doesn't move (e.g. solid red).</param>
    public void Draw(Config cfg, KeyFrame f, long now, bool baseStatic)
    {
        if (!cfg.ReactiveAny) return;
        double bright = cfg.Brightness / 100.0;
        bool waveDrawn = false;
        for (int i = 0; i < KeyFrame.Count; i++)
        {
            // Each key: its own reactivity ("keyEffects"), or the keyboard's.
            var r = cfg.ReactiveFor(i);
            if (r.Mode != "keypress") continue;
            double k = _down[i] ? 1 : 1 - (now - _releasedAt[i]) / (double)r.FadeMs; // 1 until release, then falling to 0
            if (k <= 0) continue;
            bool rgb = r.Style != "color";
            Rgb lit;
            if (!rgb) lit = r.Color.Scale(bright);
            else if (cfg.ReactiveCycle == "wave")
            {
                // The key shows the wave where it is: varied when typing fast.
                if (!waveDrawn) { Effects.DrawStyleWave(bright, _wave, now / 1000.0, cfg); waveDrawn = true; }
                lit = _wave.Keys[i];
            }
            else
            {
                // f still holds the layer underneath here: the cycle starts at that colour.
                if (_needStart[i]) { _startPhase[i] = Effects.StartPhase(f.Keys[i], cfg); _needStart[i] = false; }
                lit = Effects.StyleAt(_startPhase[i] + (now - _pressedAt[i]) / 1000.0 / Effects.CyclePeriod(cfg), cfg).Scale(bright);
            }
            // Held: the key shows the reactive colour (an RGB style keeps cycling while held).
            if (_down[i]) { f.Keys[i] = lit; continue; }
            if (rgb)
            {
                // RGB keys keep cycling at full strength after release. Only in the last quarter of the
                // fade time do they dim out and hand back to the layer underneath, so the cycle never
                // blends with the base colour.
                double u = 1 - k;
                double litK = 1 - Effects.SmoothStep(0.75, 0.95, u);
                double baseK = Effects.SmoothStep(0.85, 1, u);
                var a = lit.Scale(litK);
                var b = f.Keys[i].Scale(baseK);
                f.Keys[i] = new Rgb(a.R + b.R, a.G + b.G, a.B + b.B);
            }
            else f.Keys[i] = Rgb.Lerp(f.Keys[i], lit, k * k * (3 - 2 * k)); // eased blend back
        }
    }
}
