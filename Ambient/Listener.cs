namespace Ambient;

/// <summary>
/// Turns this frame's 32 band levels (<see cref="Visualizer.Analyze"/>) into what a visualizer reacts to:
/// smoothed bass / mid / treble envelopes, overall energy, and kick hits. One instance per visualizer.
/// (Descent still has its own copy of this logic.)
/// </summary>
public sealed class Listener
{
    /// <summary>This frame's band averages, 0..1: bass &lt;250 Hz, mid 250 Hz-4 kHz, treble &gt;4 kHz.</summary>
    public double Bass, Mid, Treble;

    /// <summary>BassEnv jumps on a hit and decays in ~0.2 s; Mid/TreEnv follow the level, 0..1.</summary>
    public double BassEnv, MidEnv, TreEnv;

    /// <summary>Overall loudness, smoothed over ~1 s (Energy) and ~7 s (EnergySlow), 0..1.</summary>
    public double Energy, EnergySlow;

    /// <summary>A kick this frame, and how hard (0.3..1).</summary>
    public bool Hit;
    public double Strength;

    /// <summary>A hit right after a build-up: the moment a drop lands.</summary>
    public bool Drop => Hit && Energy - EnergySlow > 0.12;

    private double _bassPrev, _fluxAvg, _sinceHit = 9;

    public void Update(double[] raw, double dt)
    {
        Bass = Avg(raw, 0, 9); Mid = Avg(raw, 9, 24); Treble = Avg(raw, 24, 32);

        // Kick = a sudden rise of the bass, well above its recent typical rise.
        double flux = Math.Max(0, Bass - _bassPrev);
        _bassPrev = Bass;
        _sinceHit += dt;
        Hit = flux > Math.Max(0.045, _fluxAvg * 2.5) && _sinceHit > 0.18 && Bass > 0.15;
        _fluxAvg += (flux - _fluxAvg) * Math.Min(1, dt * 2);
        Strength = Hit ? Math.Clamp(flux * 5, 0.3, 1) : 0;
        if (Hit) _sinceHit = 0;

        BassEnv = Math.Max(BassEnv * Math.Exp(-dt / 0.22), Strength);
        MidEnv += (Smooth(0.15, 0.65, Mid) - MidEnv) * Math.Min(1, dt * 4);
        TreEnv += (Smooth(0.08, 0.5, Treble) - TreEnv) * Math.Min(1, dt * 8);
        Energy += (Smooth(0.1, 0.6, 0.45 * Bass + 0.4 * Mid + 0.15 * Treble) - Energy) * Math.Min(1, dt * 0.8);
        EnergySlow += (Energy - EnergySlow) * Math.Min(1, dt * 0.15);
    }

    private static double Avg(double[] v, int from, int to)
    {
        double s = 0;
        for (int i = from; i < to; i++) s += v[i];
        return s / (to - from);
    }

    public static double Smooth(double e0, double e1, double v)
    {
        v = Math.Clamp((v - e0) / (e1 - e0), 0, 1);
        return v * v * (3 - 2 * v);
    }
}
