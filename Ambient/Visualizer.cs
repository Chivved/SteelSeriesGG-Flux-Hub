namespace Ambient;

/// <summary>
/// Audio visualizers, fed by <see cref="AudioCapture"/> (whatever the PC is playing):
///   spectrum  classic analyzer: 32 bars with falling peak caps.
///   hifi      2000s mini hi-fi display: L/R level meters with peak hold on top, a 16-band
///             segmented LCD spectrum with floating peak blocks below.
/// Unlike the other animations these keep state (smoothing, peaks) between frames.
/// </summary>
public static class Visualizer
{
    /// <summary>Preview/dev: fake music instead of capturing.</summary>
    public static bool Simulate;

    /// <summary>Preview/dev, with <see cref="Simulate"/>: fake silence instead of fake music.</summary>
    public static bool Silence;

    private const int Bands = 32, N = AudioCapture.Size;
    private const double FMin = 45, FMax = 16000;
    private const double FloorDb = -60, CeilDb = -15, TiltDbPerOctave = 3.5;

    private static readonly float[] Samples = new float[N];
    private static readonly double[] Re = new double[N], Im = new double[N], Hann = MakeHann();
    private static readonly double[] Raw = new double[Bands], Level = new double[Bands];
    private static readonly double[] Peak = new double[Bands], PeakHold = new double[Bands];
    private static readonly double[] HiPeak = new double[16], HiHold = new double[16];
    private static readonly double[] Meter = new double[2], MeterPeak = new double[2], MeterHold = new double[2];
    private static double _lastT = double.NaN;

    // ---- analysis ----

    /// <summary>
    /// For other visualizers (Descent): runs this frame's analysis (once per t) and returns the 32 raw
    /// band levels, 0..1 (-60..-15 dB, 45 Hz..16 kHz, log-spaced). Read only; valid until the next frame.
    /// </summary>
    public static double[] Analyze(double t)
    {
        Update(t);
        return Raw;
    }

    private static void Update(double t)
    {
        if (t == _lastT) return;
        double dt = double.IsNaN(_lastT) ? 0.05 : Math.Clamp(t - _lastT, 0, 0.25);
        _lastT = t;

        float pl, pr;
        if (Simulate) Fake(t, out pl, out pr);
        else
        {
            AudioCapture.Read(Samples, out pl, out pr);
            Spectrum();
        }

        for (int i = 0; i < Bands; i++)
        {
            // Fast attack, steady fall: reads as "punchy" without flicker at 20 fps.
            Level[i] = Raw[i] > Level[i] ? Level[i] * 0.25 + Raw[i] * 0.75 : Math.Max(Raw[i], Level[i] - dt * 1.6);
            Fall(ref Peak[i], ref PeakHold[i], Level[i], dt, 0.45, 0.65);
        }
        for (int i = 0; i < 16; i++)
            Fall(ref HiPeak[i], ref HiHold[i], Math.Max(Level[2 * i], Level[2 * i + 1]), dt, 0.6, 0.9);

        Span<float> peaks = stackalloc float[] { pl, pr };
        for (int ch = 0; ch < 2; ch++)
        {
            double v = peaks[ch] <= 1e-5 ? 0 : Math.Clamp((20 * Math.Log10(peaks[ch]) + 36) / 36, 0, 1); // -36..0 dBFS
            Meter[ch] = v > Meter[ch] ? v : Math.Max(v, Meter[ch] - dt * 1.4);
            Fall(ref MeterPeak[ch], ref MeterHold[ch], Meter[ch], dt, 1.0, 0.6);
        }
    }

    /// <summary>Peak marker: jumps up with the level, holds, then falls at a steady speed.</summary>
    private static void Fall(ref double peak, ref double hold, double level, double dt, double holdSec, double speed)
    {
        if (level >= peak) { peak = level; hold = holdSec; }
        else if ((hold -= dt) <= 0) peak = Math.Max(level, peak - dt * speed);
    }

    private static void Spectrum()
    {
        for (int i = 0; i < N; i++) { Re[i] = Samples[i] * Hann[i]; Im[i] = 0; }
        Fft(Re, Im);
        double binHz = (double)AudioCapture.SampleRate / N, norm = 4.0 / N; // full-scale sine -> 1.0
        for (int b = 0; b < Bands; b++)
        {
            double f0 = FMin * Math.Pow(FMax / FMin, (double)b / Bands);
            double f1 = FMin * Math.Pow(FMax / FMin, (double)(b + 1) / Bands);
            double k0 = f0 / binHz, k1 = f1 / binHz, mag;
            if (k1 - k0 < 1.5)
            {
                // Narrow low band: read the spectrum at its centre between two bins, so neighbours differ.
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
            double fc = Math.Sqrt(f0 * f1);
            double db = 20 * Math.Log10(mag * norm + 1e-12) + TiltDbPerOctave * Math.Log2(fc / 1000);
            Raw[b] = Math.Clamp((db - FloorDb) / (CeilDb - FloorDb), 0, 1);
        }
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

    /// <summary>
    /// Plausible music for previews: a kick on the beat, a wandering mid, hi-hats. It's a 64 s "song":
    /// full from 0-40 s, fades to a quiet breakdown (44-54 s) without drums, then builds back.
    /// </summary>
    private static void Fake(double t, out float pl, out float pr)
    {
        double song = t % 64;
        double gain = Silence ? 0 : song < 40 ? 1 : song < 44 ? 1 - 0.85 * (song - 40) / 4 : song < 54 ? 0.15 : 0.15 + 0.85 * (song - 54) / 10;
        double drums = gain * gain;
        double beat = Math.Exp(-(t * 2 % 1) * 7) * drums, hat = Math.Exp(-((t * 4 + 0.5) % 1) * 12) * drums;
        for (int b = 0; b < Bands; b++)
        {
            double x = (double)b / Bands;
            double v = (0.55 - 0.25 * x + 0.12 * Math.Sin(t * 2.3 + b * 0.7) + 0.08 * Math.Sin(t * 5.1 - b * 1.3)) * gain;
            v += beat * Math.Max(0, 0.45 - x * 1.6) + hat * Math.Max(0, x - 0.6) * 0.8;
            Raw[b] = Math.Clamp(v, 0, 1);
        }
        double quiet = 20 * Math.Log10(Math.Max(gain, 0.01));
        pl = (float)Math.Pow(10, (-14 + quiet + 10 * beat + 3 * Math.Sin(t * 1.7)) / 20);
        pr = (float)Math.Pow(10, (-15 + quiet + 10 * beat + 3 * Math.Sin(t * 1.3 + 1)) / 20);
    }

    // ---- drawing ----

    /// <summary>Classic analyzer: 32 bars (3 px + 1 px gap) with peak caps that hang, then fall.</summary>
    public static void DrawSpectrum(Canvas c, double t)
    {
        Update(t);
        for (int i = 0; i < Bands; i++)
        {
            int x = i * 4, h = (int)Math.Round(Level[i] * 36);
            if (h > 0) c.Fill(x, Canvas.H - h, 3, h);
            int p = (int)Math.Round(Peak[i] * 36);
            if (p > 0) c.Fill(x, Canvas.H - p - 2, 3, 1);
            else c.Fill(x, Canvas.H - 1, 3, 1);            // resting floor
        }
    }

    private static readonly string[] GlyphL = { "#..", "#..", "#..", "#..", "###" };
    private static readonly string[] GlyphR = { "##.", "#.#", "##.", "#.#", "#.#" };

    /// <summary>
    /// 2000s mini hi-fi: L and R level meters (segments, the top 20% taller, peak-hold segment), and a
    /// 16-band segmented spectrum whose peak blocks float above the stacks. Unlit segments show as faint
    /// dots, like the unlit cells of an LCD.
    /// </summary>
    public static void DrawHifi(Canvas c, double t)
    {
        Update(t);

        // Level meters: 30 segments from x=6, rows at y=0 and y=6.
        for (int ch = 0; ch < 2; ch++)
        {
            int y = ch * 6;
            Glyph(c, ch == 0 ? GlyphL : GlyphR, 0, y);
            int lit = (int)Math.Round(Meter[ch] * 30), peak = (int)Math.Ceiling(MeterPeak[ch] * 30) - 1;
            for (int s = 0; s < 30; s++)
            {
                int x = 6 + s * 4;
                bool hot = s >= 24;
                if (s < lit || s == peak) { if (hot) c.Fill(x, y, 3, 5); else c.Fill(x, y + 1, 3, 3); }
                else c.Set(x + 1, y + 2);
            }
        }

        // Spectrum: 16 bands x 9 segments (2 px + 1 px gap), bottom at y=39.
        for (int b = 0; b < 16; b++)
        {
            int x = 1 + b * 8;
            double level = Math.Max(Level[2 * b], Level[2 * b + 1]);
            int lit = (int)Math.Round(level * 9), peak = (int)Math.Ceiling(HiPeak[b] * 9) - 1;
            for (int s = 0; s < 9; s++)
            {
                int y = 38 - s * 3;
                if (s < lit) c.Fill(x, y, 6, 2);
                else if (s == peak) c.Fill(x, y, 6, 2);
                else if (s % 2 == 1) c.Set(x + 2, y + 1);     // faint unlit LCD cells
            }
        }
    }

    private static void Glyph(Canvas c, string[] g, int x, int y)
    {
        for (int r = 0; r < g.Length; r++)
            for (int k = 0; k < g[r].Length; k++)
                if (g[r][k] == '#') c.Set(x + k, y + r);
    }
}
