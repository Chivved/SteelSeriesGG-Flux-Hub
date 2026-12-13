using System.Runtime.CompilerServices;

namespace Prism;

/// <summary>
/// The Audio visualizer effect: the keyboard reacts to sound (see <see cref="AudioInput"/>). With no sound every key
/// shows the idle colour (audioIdleColor at audioIdleBrightness). Lit keys take the low / mid / high colour of the
/// level they show (green, orange, red by default). Styles (audioStyle):
///   meter   one level meter filling from the bottom-left corner in a slant: bottom row first, Esc last
///   bars    a spectrum analyzer: each column is a pitch (bass on the left), rising from the bottom row
///   center  the analyzer mirrored: bass in the middle, treble out at both edges
///   scroll  the loudness over the last moments, scrolling from right to left like a graph (own scale, audioScrollScale)
///   scroll-auto  the same graph against the music's own recent range, so loud music still uses every row
///   pulse   the keyboard together by loudness, bass or beats: the whole board, a blob from the middle, or rising
///           from the bottom; in the level colours, your own colour, or a new rainbow hue each beat
///   ripple  every beat (bass, or any jump in loudness) sends a ring out from the middle, the bottom, both sides or
///           a random spot, at its own speed and width, in the level colours, your own colour or rainbow hues
/// audioScale (1-10) is how sensitive it is; audioDecay (1-10) how fast lit keys fall back.
/// </summary>
public static class AudioVisualizer
{
    /// <summary>Previews: fake music instead of listening.</summary>
    public static bool Simulate;

    public static readonly string[] Styles = { "meter", "bars", "center", "scroll", "scroll-auto", "pulse", "ripple" };
    public static readonly string[] Sources = { "all", "default", "mic" };

    private const int Bands = 32, N = AudioInput.Size, W = 18; // a TKL board's columns are 0-17
    private const double FMin = 45, FMax = 16000, FloorDb = -60, CeilDb = -15, TiltDbPerOctave = 3.5;

    // ---- shared analysis: once per frame and source ----

    private static readonly float[][] Buffers = Enumerable.Range(0, AudioInput.MaxStreams).Select(_ => new float[N]).ToArray();
    private static readonly int[] Rates = new int[AudioInput.MaxStreams];
    private static readonly double[] Re = new double[N], Im = new double[N], Hann = MakeHann();
    private static readonly double[] RawBands = new double[Bands];
    private static double _rawLoudDb = -120, _lastT = double.NaN;
    private static string _lastSource = "";

    /// <summary>This frame's raw band levels (0..1 at scale 7) and loudness (dBFS) for a source.</summary>
    private static void Analyze(double t, string source)
    {
        if (t == _lastT && source == _lastSource) return;
        _lastT = t; _lastSource = source;
        if (Simulate) { Fake(t); return; }
        int n = AudioInput.Read(source, Buffers, Rates);
        Array.Fill(RawBands, -120.0);
        _rawLoudDb = -120;
        // Several devices: each is analysed on its own and the loudest wins, band by band.
        for (int s = 0; s < n; s++)
        {
            var x = Buffers[s];
            double sum = 0;
            for (int i = N / 2; i < N; i++) sum += x[i] * x[i];   // loudness over the newest ~40 ms
            double rms = Math.Sqrt(sum / (N / 2));
            _rawLoudDb = Math.Max(_rawLoudDb, 20 * Math.Log10(rms + 1e-9));
            if (rms < 1e-5) continue;
            for (int i = 0; i < N; i++) { Re[i] = x[i] * Hann[i]; Im[i] = 0; }
            Fft(Re, Im);
            double binHz = (double)Rates[s] / N, norm = 4.0 / N;
            for (int b = 0; b < Bands; b++)
            {
                double f0 = FMin * Math.Pow(FMax / FMin, (double)b / Bands), f1 = FMin * Math.Pow(FMax / FMin, (double)(b + 1) / Bands);
                double k0 = f0 / binHz, k1 = f1 / binHz, mag;
                if (k1 - k0 < 1.5)
                {
                    double k = (k0 + k1) / 2;
                    int i = (int)k;
                    double a = Mag(i), c = Mag(i + 1);
                    mag = a + (c - a) * (k - i);
                }
                else
                {
                    mag = 0;
                    for (int i = (int)Math.Ceiling(k0); i < k1 && i < N / 2; i++) mag = Math.Max(mag, Mag(i));
                }
                double db = 20 * Math.Log10(mag * norm + 1e-12) + TiltDbPerOctave * Math.Log2(Math.Sqrt(f0 * f1) / 1000);
                RawBands[b] = Math.Max(RawBands[b], db);
            }
        }
        // RawBands are in dB: the per-config gain is applied in Update.
    }

    /// <summary>Plausible music for previews: a kick twice a second, a wandering mid, hi-hats.</summary>
    private static void Fake(double t)
    {
        double beat = Math.Exp(-(t * 2 % 1) * 7), hat = Math.Exp(-((t * 4 + 0.5) % 1) * 12);
        double swell = 0.75 + 0.25 * Math.Sin(t * 0.9);
        for (int b = 0; b < Bands; b++)
        {
            double x = (double)b / Bands;
            double v = (0.55 - 0.25 * x + 0.12 * Math.Sin(t * 2.3 + b * 0.7) + 0.08 * Math.Sin(t * 5.1 - b * 1.3)) * swell;
            v += beat * Math.Max(0, 0.45 - x * 1.6) + hat * Math.Max(0, x - 0.6) * 0.8;
            RawBands[b] = FloorDb + Math.Clamp(v, 0, 1) * (CeilDb - FloorDb); // as dB, so the gain applies as for real sound
        }
        _rawLoudDb = -34 + 14 * beat + 6 * Math.Sin(t * 1.7) + 20 * Math.Log10(swell);
    }

    // ---- per-config state: smoothing, history, beats, ripples ----

    private sealed class State
    {
        public readonly double[] Level = new double[Bands];
        public readonly double[] History = new double[W];
        public double Loud, AutoDb = -120, AutoFloor = -40, AutoCeil = -20, AutoLevel;
        public double PulseLo = 1, PulseHi, PulseShown, BassAvg, LoudAvg, LastT = double.NaN, HistoryClock, LastBeat = -100, Flash, Hue, ShownHue = double.NaN;
        public long Beats;
        public readonly List<Ring> Rings = new();
    }

    private readonly record struct Ring(double Start, double Strength, double X, double Y, bool Both, double Hue);

    private static readonly ConditionalWeakTable<Config, State> States = new();

    /// <summary>The amplitude scale in use: Scroll has its own (default 5), the other styles share audioScale.</summary>
    private static int ScaleOf(Config cfg) => cfg.AudioStyle == "scroll" ? cfg.AudioScrollScale : cfg.AudioScale;

    private static double Bass(State st) => (st.Level[0] + st.Level[1] + st.Level[2] + st.Level[3]) / 4;

    private static State Update(Config cfg, double t)
    {
        Analyze(t, cfg.AudioSource);
        var st = States.GetValue(cfg, _ => new State());
        if (t == st.LastT) return st;
        double dt = double.IsNaN(st.LastT) ? 0.033 : Math.Clamp(t - st.LastT, 0, 0.25);
        st.LastT = t;
        double gain = (ScaleOf(cfg) - 7) * 4;                 // dB: scale 7 = as tuned, each step 4 dB more or less
        double fall = 0.5 + cfg.AudioDecay * 0.25;            // levels per second
        for (int b = 0; b < Bands; b++)
        {
            double v = Math.Clamp((RawBands[b] + gain - FloorDb) / (CeilDb - FloorDb), 0, 1);
            st.Level[b] = v > st.Level[b] ? st.Level[b] * 0.3 + v * 0.7 : Math.Max(v, st.Level[b] - dt * fall);
        }
        double loud = Math.Clamp((_rawLoudDb + gain + 50) / 44, 0, 1);
        st.Loud = loud > st.Loud ? st.Loud * 0.3 + loud * 0.7 : Math.Max(loud, st.Loud - dt * fall);

        // Auto level (Scroll, auto level): loudness against its own recent range, so loud music still swings over every row.
        double db = _rawLoudDb;
        st.AutoDb = db > st.AutoDb ? db : st.AutoDb - dt * (10 + cfg.AudioDecay * 6);
        if (st.AutoDb > -70)
        {
            st.AutoCeil = Math.Max(st.AutoDb, st.AutoCeil - dt * 4);     // the recent peak, sinking slowly
            st.AutoFloor = Math.Min(st.AutoDb, st.AutoFloor + dt * 4);   // the recent low, rising slowly
            if (st.AutoCeil - st.AutoFloor < 9) st.AutoFloor = st.AutoCeil - 9; // never stretch a tiny wobble over the board
            st.AutoLevel = Math.Clamp((st.AutoDb - st.AutoFloor) / (st.AutoCeil - st.AutoFloor), 0, 1);
            st.AutoLevel = 0.08 + 0.92 * st.AutoLevel;                    // sound playing always shows at least a little
        }
        else st.AutoLevel = Math.Max(0, st.AutoLevel - dt * fall);       // silence: falls to nothing

        // Scroll: one new column about every 70 ms (faster with a higher decay).
        st.HistoryClock += dt;
        double step = 0.11 - cfg.AudioDecay * 0.007;
        while (st.HistoryClock >= step)
        {
            st.HistoryClock -= step;
            Array.Copy(st.History, 1, st.History, 0, W - 1);
            st.History[W - 1] = cfg.AudioStyle == "scroll-auto" ? st.AutoLevel : st.Loud;
        }

        // Beats: the bass (or, for Ripple's "any", the overall loudness) jumping above its recent average.
        double sens = cfg.AudioBeatSensitivity;
        double bass = Bass(st);
        bool useLoud = cfg.AudioStyle == "ripple" && cfg.AudioRippleTrigger == "any";
        double signal = useLoud ? st.Loud : bass, avg = useLoud ? st.LoudAvg : st.BassAvg;
        double jump = 0.2 - sens * 0.016, least = 0.4 - sens * 0.03, gap = 0.3 - sens * 0.02;
        if (signal > avg + jump && signal > least && t - st.LastBeat > gap)
        {
            st.LastBeat = t;
            st.Beats++;
            st.Hue = (st.Hue + 67) % 360;
            st.Flash = Math.Max(st.Flash, Math.Clamp(0.4 + signal, 0, 1));
            AddRing(cfg, st, t, Math.Clamp(signal, 0, 1));
        }
        st.BassAvg += (bass - st.BassAvg) * Math.Min(1, dt * 4);
        st.LoudAvg += (st.Loud - st.LoudAvg) * Math.Min(1, dt * 4);
        st.Flash = Math.Max(0, st.Flash - dt * fall * 1.5);
        double life = RingSeconds(cfg);
        for (int i = st.Rings.Count - 1; i >= 0; i--)
            if (t - st.Rings[i].Start > life || t < st.Rings[i].Start) st.Rings.RemoveAt(i);
        // Pulse: how far it reaches, against the level's own recent range (like Scroll's auto level), so loud music
        // still pulses instead of sitting at full; silence goes back to the idle colour. Beats flash on their own.
        double pv = cfg.AudioPulseSource switch { "bass" => bass, "beat" => st.Flash, _ => st.Loud };
        if (cfg.AudioPulseSource == "beat") st.PulseShown = pv;
        else
        {
            st.PulseHi = Math.Max(pv, st.PulseHi - dt * 0.12);
            st.PulseLo = Math.Min(pv, st.PulseLo + dt * 0.12);
            if (st.PulseHi - st.PulseLo < 0.2) st.PulseLo = Math.Max(0, st.PulseHi - 0.2);
            double k = Math.Clamp((pv - st.PulseLo) / Math.Max(0.2, st.PulseHi - st.PulseLo), 0, 1);
            st.PulseShown = SmoothStep(0.005, 0.04, pv) * (0.1 + 0.9 * k);
        }
        // Rainbow pulse: the colour glides to each beat's new hue.
        if (double.IsNaN(st.ShownHue)) st.ShownHue = st.Hue;
        double dh = (st.Hue - st.ShownHue + 540) % 360 - 180;
        st.ShownHue = (st.ShownHue + dh * Math.Min(1, dt * 6) + 360) % 360;
        return st;
    }

    private static void AddRing(Config cfg, State st, double t, double strength)
    {
        (double x, double y, bool both) = cfg.AudioRippleOrigin switch
        {
            "bottom" => (8.5, 6.0, false),                       // from under the spacebar
            "sides" => (-1.0, 2.5, true),                        // from both edges at once
            "random" => (Hash01(st.Beats, 1) * 17, Hash01(st.Beats, 2) * 5, false),
            _ => (8.5, 2.5, false),
        };
        st.Rings.Add(new Ring(t, strength, x, y, both, st.Hue));
        if (st.Rings.Count > 10) st.Rings.RemoveAt(0);
    }

    /// <summary>Keys a ring travels per second: speed 1 = 6, 5 = 12, 10 = 21.</summary>
    private static double RingSpeed(Config cfg) => 4.5 + cfg.AudioRippleSpeed * 1.65;

    /// <summary>How long a ring lives: long enough to cross the keyboard from its origin, shortened by a high fall speed.</summary>
    private static double RingSeconds(Config cfg)
    {
        double reach = cfg.AudioRippleOrigin switch { "center" => 11, "sides" => 11, _ => 18 };
        return reach / RingSpeed(cfg) * (1.3 - cfg.AudioDecay * 0.06);
    }

    private static double Hash01(long a, int salt)
    {
        ulong x = (ulong)a * 0x9E3779B97F4A7C15UL ^ (ulong)salt * 0xC2B2AE3D27D4EB4FUL;
        x ^= x >> 33; x *= 0xFF51AFD7ED558CCDUL; x ^= x >> 33;
        return (x >> 11) * (1.0 / (1UL << 53));
    }

    // ---- drawing ----

    public static void Draw(KeyFrame f, double t, double bright, Config cfg)
    {
        var st = Update(cfg, t);
        Rgb idle = cfg.Hex(cfg.AudioIdleColor).Scale(cfg.AudioIdleBrightness / 100.0);
        Rgb low = cfg.Hex(cfg.AudioLowColor), mid = cfg.Hex(cfg.AudioMidColor), high = cfg.Hex(cfg.AudioHighColor);
        Rgb ByRow(int row) => row >= 4 ? low : row >= 2 ? mid : high;   // bottom two rows low, top two high
        Rgb ByLevel(double v) => v < 1 / 3.0 ? low : v < 2 / 3.0 ? mid : high;

        // Pulse: the level it follows, and its colour when it isn't by level.
        double pulse = st.PulseShown;
        // Whole board in the level colours: as it always was, by the absolute level (the colour itself shows the change).
        double pulseLevel = cfg.AudioPulseSource switch { "bass" => Bass(st), "beat" => st.Flash, _ => st.Loud };
        Rgb pulseColor = cfg.AudioPulseColors switch
        {
            "custom" => cfg.Hex(cfg.AudioPulseColor),
            "rainbow" => Rgb.FromHue(st.ShownHue),
            _ => Gradient(low, mid, high, pulseLevel),
        };

        for (int row = 0; row < KeyFrame.Rows; row++)
            for (int col = 0; col < KeyFrame.Cols; col++)
            {
                Rgb c = idle;
                switch (cfg.AudioStyle)
                {
                    case "bars":
                    case "center":
                    {
                        int x = Math.Min(col, W - 1);
                        double pos = cfg.AudioStyle == "bars" ? x / (W - 1.0) : Math.Abs(x - 8.5) / 8.5; // 0 = bass
                        double v = BandAt(st, pos);
                        c = Rgb.Lerp(idle, ByRow(row), Fill(v * KeyFrame.Rows, KeyFrame.Rows - 1 - row));
                        break;
                    }
                    case "scroll":
                    case "scroll-auto":
                    {
                        double v = st.History[Math.Min(col, W - 1)];
                        c = Rgb.Lerp(idle, ByRow(row), Fill(v * KeyFrame.Rows, KeyFrame.Rows - 1 - row));
                        break;
                    }
                    case "pulse":
                    {
                        bool levels = cfg.AudioPulseColors == "levels";
                        switch (cfg.AudioPulseShape)
                        {
                            case "center": // a blob growing from the middle with the level
                            {
                                double dx = col - 8.5, dy = (row - 2.5) * 1.6, d = Math.Sqrt(dx * dx + dy * dy);
                                double k = Math.Clamp(pulse * 11.5 - d + 0.5, 0, 1);
                                c = Rgb.Lerp(idle, levels ? Gradient(low, mid, high, d / 11) : pulseColor, k);
                                break;
                            }
                            case "bottom": // every column rises together from the bottom row
                                c = Rgb.Lerp(idle, levels ? ByRow(row) : pulseColor, Fill(pulse * KeyFrame.Rows, KeyFrame.Rows - 1 - row));
                                break;
                            default: // "whole"
                                c = Rgb.Lerp(idle, pulseColor, levels ? SmoothStep(0.02, 0.35, pulseLevel) : pulse);
                                break;
                        }
                        break;
                    }
                    case "ripple":
                    {
                        double half = cfg.AudioRippleWidth * 0.5, speed = RingSpeed(cfg), life = RingSeconds(cfg);
                        double lit = 0;
                        Rgb ringColor = idle;
                        foreach (var ring in st.Rings)
                        {
                            double age = t - ring.Start, r = age * speed;
                            double d = Dist(col, row, ring.X, ring.Y);
                            if (ring.Both) d = Math.Min(d, Dist(col, row, 17 - ring.X, ring.Y));
                            double k = (1 - SmoothStep(half - 0.4, half + 0.6, Math.Abs(d - r))) * (1 - age / life);
                            if (k > lit)
                            {
                                lit = k;
                                ringColor = cfg.AudioRippleColors switch
                                {
                                    "custom" => cfg.Hex(cfg.AudioRippleColor),
                                    "rainbow" => Rgb.FromHue(ring.Hue),
                                    _ => ByLevel(ring.Strength),
                                };
                            }
                        }
                        c = Rgb.Lerp(idle, ringColor, lit);
                        break;
                    }
                    default: // "meter": a slanted front from the bottom-left; 2 keys further per row down
                    {
                        const double Slant = 2;
                        double reach = W - 1 + Slant * (KeyFrame.Rows - 1) + 1;
                        double pos = Math.Min(col, W - 1) + Slant * (KeyFrame.Rows - 1 - row); // the Esc row lights last
                        c = Rgb.Lerp(idle, ByRow(row), Fill(st.Loud * reach, pos));
                        break;
                    }
                }
                f.Set(col, row, c.Scale(bright));
            }
    }

    /// <summary>Distance in keys, rows counted a little further apart (keys are taller than the column step).</summary>
    private static double Dist(int col, int row, double x, double y)
    {
        double dx = col - x, dy = (row - y) * 1.6;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>How lit a cell is when a level of <paramref name="level"/> cells is shown and the cell starts at <paramref name="at"/>.</summary>
    private static double Fill(double level, double at) => Math.Clamp(level - at, 0, 1);

    /// <summary>The band level at a place along the pitch range (0 = bass, 1 = treble), the louder of the nearby bands.</summary>
    private static double BandAt(State st, double pos)
    {
        double x = Math.Clamp(pos, 0, 1) * (Bands - 1);
        int i = (int)x;
        return Math.Max(st.Level[i], st.Level[Math.Min(i + 1, Bands - 1)]);
    }

    private static Rgb Gradient(Rgb low, Rgb mid, Rgb high, double v) =>
        v < 0.5 ? Rgb.Lerp(low, mid, v * 2) : Rgb.Lerp(mid, high, Math.Min(1, (v - 0.5) * 2));

    private static double SmoothStep(double a, double b, double x)
    {
        double u = Math.Clamp((x - a) / (b - a), 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static double Mag(int i) => Math.Sqrt(Re[i] * Re[i] + Im[i] * Im[i]);

    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
    }

    private static double[] MakeHann()
    {
        var w = new double[N];
        for (int i = 0; i < N; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1));
        return w;
    }
}
