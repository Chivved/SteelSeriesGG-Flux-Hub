namespace Prism;

/// <summary>
/// Puts the frame together from the layers, bottom to top:
///   Active    the effect the keyboard normally shows, with any keys that have their own effect (keyEffects)
///   Idle      replaces Active after idleMinutes without keyboard input (fades in slowly, out quickly), with any
///             keys that have their own idle effect
///   Reactive  key presses, on top (any key press also ends Idle at once); a key can have its own reactivity
///   Sleep     while Windows has the monitor off, everything is dimmed to sleepBrightness (0 = lights off), or
///             to a key's own sleep brightness
/// </summary>
public sealed class Layers
{
    private readonly KeyFrame _idle = new();
    private readonly KeyFrame _scratch = new(); // per-key effects other than the main one
    private double _idleMix, _sleepMix; // 0..1: how far the Idle / Sleep layer has faded in
    private long _lastT = -1;

    /// <summary>The layer on show, for status.json: the effect name, "idle" or "sleep".</summary>
    public string Showing { get; private set; } = "";

    /// <summary>True while the picture moves: an animated layer is visible or a fade is running.</summary>
    public bool Moving { get; private set; }

    public void Draw(Config cfg, Reactive reactive, KeyFrame f, long now, bool idle, bool displayOff)
    {
        double dt = _lastT < 0 ? 1 : (now - _lastT) / 1000.0;
        _lastT = now;
        bool idleOn = idle && cfg.IdleLayerOn;
        double idleTarget = idleOn ? 1 : 0, sleepTarget = displayOff ? 1 : 0;
        _idleMix = Approach(_idleMix, idleTarget, dt / (idleOn ? 2.0 : 0.3));
        _sleepMix = Approach(_sleepMix, sleepTarget, dt / 1.0);

        double bright = cfg.Brightness / 100.0, t = now / 1000.0;
        Effects.DrawActive(cfg, bright, f, t, _scratch);
        if (_idleMix > 0)
        {
            Effects.DrawIdle(cfg, bright, f, _idle, t, _scratch);
            double k = _idleMix * _idleMix * (3 - 2 * _idleMix);
            for (int i = 0; i < KeyFrame.Count; i++) f.Keys[i] = Rgb.Lerp(f.Keys[i], _idle.Keys[i], k);
        }

        bool activeMoves = cfg.ActiveAnimated;
        reactive.Draw(cfg, f, now, baseStatic: !activeMoves && _idleMix == 0);

        // Sleep: each key dims to its own brightness ("keyEffects" ... "sleep") or sleepBrightness.
        if (_sleepMix > 0)
            for (int i = 0; i < KeyFrame.Count; i++)
            {
                int b = cfg.SleepKeys[i] >= 0 ? cfg.SleepKeys[i] : cfg.SleepBrightness;
                f.Keys[i] = f.Keys[i].Scale(1 - _sleepMix * (1 - b / 100.0));
            }

        bool fading = _idleMix != idleTarget || _sleepMix != sleepTarget;
        bool visibleMotion = (_sleepMix < 1 || cfg.SleepAnyLit) &&
            ((activeMoves && _idleMix < 1) || (cfg.IdleAnimated && _idleMix > 0) || reactive.Active(cfg, now));
        Moving = fading || visibleMotion;
        Showing = displayOff ? "sleep" : idleOn ? "idle" : cfg.Effect;
    }

    private static double Approach(double v, double target, double step) =>
        v < target ? Math.Min(target, v + step) : Math.Max(target, v - step);
}
