namespace Ambient;

/// <summary>
/// "descent": an endless fall through a 3D wireframe wormhole, driven by the music.
///
/// World. The tunnel is a chain of rings along a winding centre path. Each ring is a 24-point outline
/// that blends between a triangle, square, hexagon, octagon and circle, stretched sideways by a varying
/// aspect, slightly tilted, and joined to the next ring by struts (straight, diagonal "lattice", or
/// every other ring). A generator lays down new rings ahead of the camera from overlapping random
/// processes that each run on their own clock: shape morphs, ring spacing, chambers and throats,
/// spiral sections, tumbling rings, nested inner polygons, bends of the path. It never repeats.
/// Once built, the world is rigid: nothing in it spins, twists or wobbles over time, so it reads as solid 3D.
///
/// Camera. All the motion is the camera's, which is what makes 3D read (parallax). It always moves
/// forward with momentum: a slowly breathing drift speed, plus the music's energy, plus bass kicks
/// (fast attack, smooth recovery), plus hyperspace bursts. It wanders off-centre, looks around, banks
/// into bends, and every so often swings around the tunnel's axis. That keeps it alive in silence.
///
/// Audio (effects only when there's sound). Bass hits: forward lunge, a slight swell, a shockwave ring
/// rushing out of the dark. Mids: the camera rocks. Treble: sparks flying at you, twinkles at the
/// vanishing point. Overall energy: speed, and how often hyperspace happens (never in silence).
///
/// States (drifting, building, impact, hyperspace, recovery) aren't switched: they emerge from those
/// smoothed quantities, so every transition is continuous.
///
/// Drawing. True perspective, 1 px lines that fade with depth in clean steps (solid, then every 2nd,
/// 3rd, 4th pixel), so the centre stays a dark, deep hole instead of a knot of lines.
/// </summary>
public static class Descent
{
    private const int Seg = 24;                                   // points per ring (divides by 3, 4, 6, 8)
    private const double ZNear = 0.12, ZFull = 1.9, ZFar = 5.0, Horizon = 7.5;
    private const double Focal = 22, CX = Canvas.W / 2.0 - 0.5, CY = Canvas.H / 2.0 - 0.5;
    private const int MaxSparks = 90, MaxShocks = 3;
    private static readonly int[] Shapes = { 3, 4, 6, 8, Seg };   // Seg = circle
    private static readonly double[] ShapeOdds = { 0.06, 0.29, 0.26, 0.19, 0.20 };

    private readonly record struct V(double X, double Y, double Z);

    private sealed class Ring
    {
        public double S, X, Y, R, Aspect, Rot, TiltX, TiltY, Morph;
        public int ShapeA, ShapeB, Struts, StrutN;   // Struts: 0 none, 1 straight, 2 diagonal
        public int Inner; public double InnerScale, InnerRot, InnerSpin;
        public readonly V[] P = new V[Seg];
        public bool Visible;
    }

    private struct Spark { public double X, Y, S, Vs; }
    private struct Shock { public double D, Amp; }

    private static readonly List<Ring> Rings = new();
    private static readonly Spark[] Sparks = new Spark[MaxSparks];
    private static readonly Shock[] Shocks = new Shock[MaxShocks];
    private static readonly V[] Tmp = new V[Seg];
    private static readonly double[] Ph = new double[8];
    private static int _sparkN, _shockN;
    private static Random _rng = new(1);
    private static bool _started;
    private static double _lastT = double.NaN, _time;

    // listening
    private static double _bassPrev, _fluxAvg, _sinceHit = 9, _bassEnv, _midEnv, _treEnv, _energy, _energySlow;
    // camera
    private static double _sCam, _vel = 1.1, _kick, _speed, _camX, _camY, _aimX, _aimY, _roll;
    private static double _hyper, _hyperHold, _hyperCool = 20, _orbit, _orbitHold, _orbitTimer = 15, _orbitPhase, _orbitDir = 1;
    private static double _sparkAcc, _sinceShock = 9, _f = Focal, _cr = 1, _sr;
    // generator
    private static int _shapeA = 4, _shapeB = 4, _shapeHold = 6, _secLeft, _secStruts, _secNest, _ringIndex;
    private static int _chamberLeft, _chamberLen, _spiralLeft, _spiralLen;
    private static double _morph = 1, _morphStep, _rad = 1, _radTarget = 1, _aspect = 1.8, _aspectTarget = 1.8;
    private static double _twistBase, _twistBaseTarget, _rot, _chamberAmp, _spiralAmp, _secSpacing = 0.95, _secTilt = 0.07;
    private static double _pathX, _pathY, _pathTX, _pathTY, _headX, _headY, _tiltX, _tiltY, _tiltTX, _tiltTY;

    public static void Draw(Canvas c, double t)
    {
        double[] raw = Visualizer.Analyze(t);
        double dt = double.IsNaN(_lastT) ? 0.05 : Math.Clamp(t - _lastT, 0, 0.25);
        _lastT = t;
        if (!_started) Start();
        _time += dt;

        Listen(raw, dt, out bool hit, out double strength);
        Move(dt, hit, strength);
        while (Rings[^1].S < _sCam + Horizon) AddRing();
        while (Rings.Count > 2 && Rings[1].S < _sCam - 0.5) Rings.RemoveAt(0);
        UpdateSparks(dt);
        Render(c);
    }

    private static void Start()
    {
        _started = true;
        _rng = new Random(Visualizer.Simulate ? 7 : Environment.TickCount);   // previews repeat, the real thing doesn't
        for (int i = 0; i < Ph.Length; i++) Ph[i] = _rng.NextDouble() * Math.PI * 2;
        _shapeA = _shapeB = PickShape(0);
        NewSection();
        while (Rings.Count == 0 || Rings[^1].S < _sCam + Horizon) AddRing();
        Near(_sCam, out _camX, out _camY);
    }

    // ---------------------------------------------------------------- listening

    private static void Listen(double[] raw, double dt, out bool hit, out double strength)
    {
        double bass = Avg(raw, 0, 9), mid = Avg(raw, 9, 24), tre = Avg(raw, 24, 32);   // <250 Hz, 250 Hz-4 kHz, >4 kHz

        // Kick = a sudden rise of the bass, well above its recent typical rise.
        double flux = Math.Max(0, bass - _bassPrev);
        _bassPrev = bass;
        _sinceHit += dt;
        hit = flux > Math.Max(0.045, _fluxAvg * 2.5) && _sinceHit > 0.18 && bass > 0.15;
        _fluxAvg += (flux - _fluxAvg) * Math.Min(1, dt * 2);
        strength = hit ? Math.Clamp(flux * 5, 0.3, 1) : 0;
        if (hit) _sinceHit = 0;

        _bassEnv = Math.Max(_bassEnv * Math.Exp(-dt / 0.22), strength);
        _midEnv += (Smooth(0.15, 0.65, mid) - _midEnv) * Math.Min(1, dt * 4);
        _treEnv += (Smooth(0.08, 0.5, tre) - _treEnv) * Math.Min(1, dt * 8);
        _energy += (Smooth(0.1, 0.6, 0.45 * bass + 0.4 * mid + 0.15 * tre) - _energy) * Math.Min(1, dt * 0.8);
        _energySlow += (_energy - _energySlow) * Math.Min(1, dt * 0.15);
    }

    // ---------------------------------------------------------------- camera

    private static void Move(double dt, bool hit, double strength)
    {
        // Hyperspace: only with music, every half-minute or so when loud; a big hit after a build can start it.
        _hyperCool -= dt;
        if (_hyperHold > 0) _hyperHold -= dt;
        else if (_hyperCool <= 0 && (_rng.NextDouble() < dt * 0.05 * Smooth(0.3, 0.8, _energy)
                                     || hit && _energy - _energySlow > 0.12 && _rng.NextDouble() < 0.6))   // a drop after a build
        {
            _hyperHold = 1.2 + 2 * _rng.NextDouble();
            _hyperCool = _hyperHold + 14 + 20 * _rng.NextDouble();
        }
        _hyper = _hyperHold > 0 ? Math.Min(1, _hyper + dt * 1.6) : Math.Max(0, _hyper - dt * 0.55);
        double hy = Smooth(0, 1, _hyper);

        // Speed has momentum: a breathing drift, energy, hyperspace; bass kicks on top (instant, then ease off).
        double drift = 1.1 + 0.33 * Math.Sin(_time * 0.09 + Ph[0]) + 0.21 * Math.Sin(_time * 0.23 + Ph[1]);
        _vel += (drift + 2.3 * _energy + 14 * hy - _vel) * Math.Min(1, dt * 1.3);
        if (hit) _kick = Math.Min(6, _kick + 4.2 * strength);
        _kick *= Math.Exp(-dt / 0.3);
        _speed = _vel + _kick;
        _sCam += _speed * dt;

        // The world is rigid: every turn you see is the camera's. Moving off-axis and looking around inside
        // a solid tunnel is what makes near and far geometry slide past each other (parallax), so that's
        // where the life comes from, music or not.

        // Orbit: every so often the camera swings around the tunnel's axis for a few seconds.
        if ((_orbitTimer -= dt) <= 0) { _orbitTimer = 10 + 18 * _rng.NextDouble(); _orbitHold = 4 + 5 * _rng.NextDouble(); _orbitDir = _rng.NextDouble() < 0.5 ? -1 : 1; }
        _orbitHold -= dt;
        _orbit += ((_orbitHold > 0 ? 1 : 0) - _orbit) * Math.Min(1, dt * 0.5);
        _orbitPhase += dt * 1.2 * _orbitDir * (0.3 + _orbit);

        // Position: follow the path with lag (momentum), wandering well off-centre (less in a narrow throat).
        var here = Near(_sCam, out double px, out double py);
        double room = Math.Min(1, here.R);
        double ox = (0.35 * Math.Sin(_time * 0.23 + Ph[4]) + 0.15 * Math.Sin(_time * 0.61 + Ph[5])) * room + 0.45 * _orbit * Math.Cos(_orbitPhase) * room;
        double oy = (0.14 * Math.Sin(_time * 0.29 + Ph[6]) + 0.06 * Math.Sin(_time * 0.83 + Ph[7])) * room + 0.22 * _orbit * Math.Sin(_orbitPhase) * room;
        double follow = 1 - Math.Exp(-dt * (1.5 + 0.9 * _speed));   // by distance travelled, so it keeps up at speed
        _camX += (px + ox - _camX) * follow;
        _camY += (py + oy - _camY) * follow;

        // Aim: ahead along the path, plus a slow look around (less in hyperspace, where you stare ahead).
        double look = 1 - 0.7 * hy;
        double lookX = (0.30 * Math.Sin(_time * 0.11 + Ph[3]) + 0.14 * Math.Sin(_time * 0.27 + Ph[5])) * look;
        double lookY = (0.10 * Math.Sin(_time * 0.15 + Ph[6]) + 0.05 * Math.Sin(_time * 0.41 + Ph[1])) * look;
        Near(_sCam + 4, out double ax, out double ay);
        double aim = 1 - Math.Exp(-dt * (1.2 + 0.7 * _speed));
        _aimX += ((ax - _camX) / 4 + lookX - _aimX) * aim;
        _aimY += ((ay - _camY) / 4 + lookY - _aimY) * aim;

        // Roll: banks into turns, sways, leans with the orbit; the mids rock it, hyperspace more.
        double bank = Math.Clamp(-_aimX * 1.2, -0.3, 0.3) + 0.08 * Math.Sin(_time * 0.19 + Ph[2])
                    + 0.22 * _midEnv * Math.Sin(_time * 0.6 + Ph[3]) + 0.12 * _orbit * Math.Sin(_orbitPhase) + 0.25 * hy * Math.Sin(_time * 1.3);
        _roll += (bank - _roll) * Math.Min(1, dt * 1.5);
        _cr = Math.Cos(_roll); _sr = Math.Sin(_roll);

        // Bass punches the lens a little; hyperspace widens it.
        _f = Focal * (1 + 0.07 * _bassEnv) * (1 - 0.3 * hy);

        // Shockwaves: born in the dark at the far end, rush at the camera, swelling the rings they pass.
        _sinceShock += dt;
        if (hit && strength > 0.45 && _sinceShock > 0.35 && _shockN < MaxShocks)
        {
            Shocks[_shockN++] = new Shock { D = ZFar + 0.3, Amp = 0.2 + 0.25 * strength };
            _sinceShock = 0;
        }
        for (int i = _shockN - 1; i >= 0; i--)
        {
            Shocks[i].D -= dt * (9 + _speed);
            if (Shocks[i].D < 0.3) Shocks[i] = Shocks[--_shockN];
        }
    }

    // ---------------------------------------------------------------- sparks

    private static void UpdateSparks(double dt)
    {
        double hy = Smooth(0, 1, _hyper);
        _sparkAcc += dt * (30 * _treEnv * _treEnv + 70 * hy);   // treble and hyperspace only
        while (_sparkAcc >= 1)
        {
            _sparkAcc -= 1;
            if (_sparkN >= MaxSparks) continue;
            double s = _sCam + (hy > 0.3 ? 1.8 + 2.5 * _rng.NextDouble() : 3.6 + 3 * _rng.NextDouble());
            var ring = Near(s, out double px, out double py);
            double ang = _rng.NextDouble() * Math.PI * 2;
            double rr = ring.R * (hy > 0.3 ? 0.75 + 0.3 * _rng.NextDouble() : 0.15 + 0.7 * _rng.NextDouble());
            Sparks[_sparkN++] = new Spark { X = px + Math.Cos(ang) * rr * ring.Aspect, Y = py + Math.Sin(ang) * rr, S = s, Vs = -(0.8 + 4.5 * _rng.NextDouble()) };
        }
        for (int i = _sparkN - 1; i >= 0; i--)
        {
            Sparks[i].S += Sparks[i].Vs * dt;
            if (Sparks[i].S < _sCam + ZNear) Sparks[i] = Sparks[--_sparkN];
        }
    }

    // ---------------------------------------------------------------- tunnel generator

    private static void NewSection()
    {
        _secLeft = 6 + _rng.Next(18);
        double u = _rng.NextDouble();
        _secSpacing = u < 0.55 ? 0.95 : u < 0.8 ? 0.65 : 1.35;              // normal, ribbed, sparse
        u = _rng.NextDouble();
        _secStruts = u < 0.45 ? 1 : u < 0.75 ? 2 : 3;                       // straight, diagonal, every other ring
        _secNest = _rng.NextDouble() < 0.15 ? 2 + _rng.Next(2) : 0;         // inner polygon on every 2nd/3rd ring
        _secTilt = _rng.NextDouble() < 0.15 ? 0.3 : 0.07;                    // tumbling rings
        if (_chamberLeft <= 0 && _rng.NextDouble() < 0.28)
        {
            _chamberLen = _chamberLeft = 8 + _rng.Next(10);
            _chamberAmp = _rng.NextDouble() < 0.7 ? 0.45 + 0.45 * _rng.NextDouble() : -(0.25 + 0.12 * _rng.NextDouble());
        }
        if (_spiralLeft <= 0 && _rng.NextDouble() < 0.25)
        {
            _spiralLen = _spiralLeft = 10 + _rng.Next(14);
            _spiralAmp = (_rng.NextDouble() < 0.5 ? -1 : 1) * (0.16 + 0.16 * _rng.NextDouble());
        }
        if (_rng.NextDouble() < 0.35) { _pathTX = (_rng.NextDouble() * 2 - 1) * 1.8; _pathTY = (_rng.NextDouble() * 2 - 1) * 0.8; }
    }

    private static void AddRing()
    {
        if (--_secLeft <= 0) NewSection();
        double spacing = _secSpacing * (0.75 + 0.5 * _rng.NextDouble());
        double s = Rings.Count == 0 ? _sCam - 1 : Rings[^1].S + spacing;
        _ringIndex++;

        // Shape: hold for a while, then morph to another over a few rings.
        if (_morph < 1) _morph = Math.Min(1, _morph + _morphStep);
        else if (--_shapeHold <= 0)
        {
            _shapeA = _shapeB;
            _shapeB = PickShape(_shapeA);
            _morph = 0;
            _morphStep = 1.0 / (3 + _rng.Next(7));
            _shapeHold = 5 + _rng.Next(16);
        }

        // Size: a gentle walk, swollen in chambers or pinched in throats.
        if (_rng.NextDouble() < 0.12) _radTarget = 0.85 + 0.3 * _rng.NextDouble();
        _rad += (_radTarget - _rad) * 0.25;
        double r = _rad;
        if (_chamberLeft > 0)
        {
            double e = Math.Sin(Math.PI * (1 - (double)--_chamberLeft / _chamberLen));
            r *= 1 + _chamberAmp * e * e;
        }
        if (_rng.NextDouble() < 0.07) _aspectTarget = 1.35 + 0.95 * _rng.NextDouble();
        _aspect += (_aspectTarget - _aspect) * 0.15;

        // Rotation: each ring turns a little from the last; spiral sections turn a lot, so struts become helices.
        if (_rng.NextDouble() < 0.1) _twistBaseTarget = (_rng.NextDouble() * 2 - 1) * 0.07;
        _twistBase += (_twistBaseTarget - _twistBase) * 0.2;
        double twist = _twistBase;
        if (_spiralLeft > 0) twist += _spiralAmp * Math.Sin(Math.PI * (1 - (double)--_spiralLeft / _spiralLen));
        _rot += twist;

        // Path: steer smoothly toward a target offset that jumps now and then (bends).
        _headX += (Math.Clamp((_pathTX - _pathX) * 0.25, -0.35, 0.35) - _headX) * 0.25;
        _headY += (Math.Clamp((_pathTY - _pathY) * 0.25, -0.2, 0.2) - _headY) * 0.25;
        _pathX += _headX * spacing;
        _pathY += _headY * spacing;

        if (_rng.NextDouble() < 0.3) { _tiltTX = (_rng.NextDouble() * 2 - 1) * _secTilt; _tiltTY = (_rng.NextDouble() * 2 - 1) * _secTilt; }
        _tiltX += (_tiltTX - _tiltX) * 0.4;
        _tiltY += (_tiltTY - _tiltY) * 0.4;

        int dom = _morph < 0.5 ? _shapeA : _shapeB;
        var ring = new Ring
        {
            S = s, X = _pathX, Y = _pathY, R = r, Aspect = _aspect, Rot = _rot, TiltX = _tiltX, TiltY = _tiltY,
            ShapeA = _shapeA, ShapeB = _shapeB, Morph = _morph,
            Struts = _secStruts == 3 ? (_ringIndex % 2 == 0 ? 1 : 0) : _secStruts,
            StrutN = dom >= Seg ? (_secStruts == 2 ? 8 : 6) : dom,
        };
        if (_secNest > 0 && _ringIndex % _secNest == 0)
        {
            ring.Inner = PickShape(dom);
            ring.InnerScale = 0.4 + 0.2 * _rng.NextDouble();
            ring.InnerRot = _rng.NextDouble() * Math.PI * 2;
            ring.InnerSpin = (_rng.NextDouble() < 0.5 ? -1 : 1) * (0.2 + 0.4 * _rng.NextDouble());
        }
        Rings.Add(ring);
    }

    private static int PickShape(int not)
    {
        while (true)
        {
            double u = _rng.NextDouble();
            int i = 0;
            while (i < Shapes.Length - 1 && (u -= ShapeOdds[i]) > 0) i++;
            if (Shapes[i] != not) return Shapes[i];
        }
    }

    /// <summary>The tunnel's centre at distance s (between the two rings around it), and the ring nearest to s.</summary>
    private static Ring Near(double s, out double x, out double y)
    {
        for (int i = 0; i < Rings.Count - 1; i++)
        {
            if (Rings[i + 1].S <= s) continue;
            Ring a = Rings[i], b = Rings[i + 1];
            double u = Math.Clamp((s - a.S) / (b.S - a.S), 0, 1);
            x = a.X + (b.X - a.X) * u;
            y = a.Y + (b.Y - a.Y) * u;
            return u < 0.5 ? a : b;
        }
        var last = Rings[^1];
        x = last.X; y = last.Y;
        return last;
    }

    // ---------------------------------------------------------------- drawing

    private static void Render(Canvas c)
    {
        double hy = Smooth(0, 1, _hyper);
        double pulse = 1 + 0.06 * _bassEnv;

        foreach (var ring in Rings)
        {
            double dz = ring.S - _sCam;
            ring.Visible = dz > -0.8 && dz < Horizon + 0.5;
            if (!ring.Visible) continue;
            double bulge = 1;
            for (int k = 0; k < _shockN; k++)
            {
                double d = (dz - Shocks[k].D) / 0.8;
                bulge += Shocks[k].Amp * Math.Exp(-d * d);
            }
            Outline(ring.P, ring, ring.R * bulge * pulse, ring.Rot, ring.ShapeA, ring.ShapeB, ring.Morph);
        }

        double ringDens = 1 - 0.75 * hy;
        double zf = ZFar * (1 - 0.4 * hy);  // in hyperspace the rings blur away and the far end goes dark: clean streaks
        for (int i = 0; i < Rings.Count; i++)
        {
            var a = Rings[i];
            if (!a.Visible) continue;
            for (int j = 0; j < Seg; j++) Line3D(c, a.P[j], a.P[(j + 1) % Seg], ringDens, zf);

            if (a.Inner > 0)
            {
                Outline(Tmp, a, a.R * a.InnerScale * pulse, a.InnerRot + _time * a.InnerSpin, a.Inner, a.Inner, 1);
                for (int j = 0; j < Seg; j++) Line3D(c, Tmp[j], Tmp[(j + 1) % Seg], ringDens * 0.85, zf);
            }

            if (a.Struts > 0 && i + 1 < Rings.Count && Rings[i + 1].Visible)
            {
                var b = Rings[i + 1];
                int step = Seg / a.StrutN, off = a.Struts == 2 ? step / 2 : 0;
                for (int j = 0; j < Seg; j += step) Line3D(c, a.P[j], b.P[(j + off) % Seg], 1, zf);
            }
        }

        // Shock rings: solid, slightly outside the tunnel, rushing from the dark at the camera.
        for (int k = 0; k < _shockN; k++)
        {
            double s = _sCam + Shocks[k].D;
            var near = Near(s, out _, out _);
            Outline(Tmp, near, near.R * (1.15 + 0.15 * Smooth(ZFar, 0, Shocks[k].D)), near.Rot, near.ShapeA, near.ShapeB, near.Morph, s);
            double dens = Smooth(ZFar + 0.3, ZFar - 1.2, Shocks[k].D);
            for (int j = 0; j < Seg; j++) Line3D(c, Tmp[j], Tmp[(j + 1) % Seg], dens, Horizon + 3);
        }

        // Sparks: streaks as long as one frame of their motion toward the camera (longer in hyperspace).
        for (int i = 0; i < _sparkN; i++)
        {
            ref var p = ref Sparks[i];
            double trail = (_speed - p.Vs) * 0.05 * (1 + 1.5 * hy);
            Line3D(c, ToCam(p.X, p.Y, p.S), ToCam(p.X, p.Y, p.S + trail), 1, zf + 1.5);
        }

        // Treble twinkles deep down at the vanishing point.
        Near(_sCam + 10, out double vx, out double vy);
        var vp = ToCam(vx, vy, _sCam + 10);
        double sx = CX + _f * vp.X / vp.Z, sy = CY + _f * vp.Y / vp.Z;
        for (int i = 0; i < 3; i++)
            if (_rng.NextDouble() < 0.45 * _treEnv)
                c.Set((int)Math.Round(sx + (_rng.NextDouble() * 2 - 1) * 6), (int)Math.Round(sy + (_rng.NextDouble() * 2 - 1) * 2));
    }

    /// <summary>A ring's 24 points in camera space: blended shape, aspect, tilt.</summary>
    private static void Outline(V[] dst, Ring ring, double r, double rot, int shapeA, int shapeB, double morph, double s = double.NaN)
    {
        if (double.IsNaN(s)) s = ring.S;
        double cx = ring.X, cy = ring.Y;
        if (s != ring.S) Near(s, out cx, out cy);
        double m = Smooth(0, 1, morph);
        double tri = (shapeA == 3 ? 1 - m : 0) + (shapeB == 3 ? m : 0);
        double aspect = 1 + (ring.Aspect - 1) * (1 - 0.6 * tri);   // a stretched triangle is just a wedge
        for (int j = 0; j < Seg; j++)
        {
            double a = 2 * Math.PI * j / Seg;
            double rr = r * (ShapeR(shapeA, a) * (1 - m) + ShapeR(shapeB, a) * m);
            double lx = Math.Cos(a + rot) * rr * aspect, ly = Math.Sin(a + rot) * rr;
            dst[j] = ToCam(cx + lx, cy + ly, s + lx * ring.TiltY + ly * ring.TiltX);
        }
    }

    /// <summary>Radius of a regular n-gon (corner at angle 0) at angle a, scaled so all shapes look about the same size.</summary>
    private static double ShapeR(int n, double a)
    {
        if (n >= Seg) return 1;
        double sector = 2 * Math.PI / n, half = Math.PI / n;
        double u = a - sector * Math.Floor(a / sector) - half;
        return Math.Cos(half) / Math.Cos(u) * 2 / (1 + Math.Cos(half));
    }

    private static V ToCam(double x, double y, double s)
    {
        double dz = s - _sCam;
        double X = x - _camX - _aimX * dz, Y = y - _camY - _aimY * dz;
        return new V(X * _cr + Y * _sr, -X * _sr + Y * _cr, dz);
    }

    /// <summary>
    /// A 3D line: clipped at the near plane, projected, clipped to the screen, then drawn with a
    /// perspective-correct depth fade that reaches nothing at <paramref name="zFar"/>.
    /// </summary>
    private static void Line3D(Canvas c, V a, V b, double dens, double zFar)
    {
        if (dens < 0.02 || a.Z < ZNear && b.Z < ZNear) return;
        if (a.Z < ZNear) a = Lerp(a, b, (ZNear - a.Z) / (b.Z - a.Z));
        else if (b.Z < ZNear) b = Lerp(a, b, (ZNear - a.Z) / (b.Z - a.Z));
        if (a.Z > zFar && b.Z > zFar) return;

        double ax = CX + _f * a.X / a.Z, ay = CY + _f * a.Y / a.Z, bx = CX + _f * b.X / b.Z, by = CY + _f * b.Y / b.Z;
        double dx = bx - ax, dy = by - ay, u0 = 0, u1 = 1;
        if (!ClipT(-dx, ax + 0.5, ref u0, ref u1) || !ClipT(dx, Canvas.W - 0.5 - ax, ref u0, ref u1)
            || !ClipT(-dy, ay + 0.5, ref u0, ref u1) || !ClipT(dy, Canvas.H - 0.5 - ay, ref u0, ref u1)) return;
        double iza = 1 / a.Z, izb = 1 / b.Z;
        double iz0 = iza + (izb - iza) * u0, iz1 = iza + (izb - iza) * u1;
        int x0 = (int)Math.Round(ax + dx * u0), y0 = (int)Math.Round(ay + dy * u0);
        int x1 = (int)Math.Round(ax + dx * u1), y1 = (int)Math.Round(ay + dy * u1);

        int ddx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1, ddy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = ddx + ddy, steps = Math.Max(ddx, -ddy);
        bool flat = 1 / Math.Min(iz0, iz1) < ZFull && dens >= 1;   // even the far end is near: solid all the way
        bool xMajor = ddx >= -ddy;
        for (int i = 0; ; i++)
        {
            bool on = flat;
            if (!on)
            {
                double z = 1 / (iz0 + (iz1 - iz0) * (steps == 0 ? 0 : (double)i / steps));
                double d = dens * (1 - Smooth(ZFull, zFar, z));
                // Fade in clean steps: solid, then every 2nd, 3rd, 4th pixel (anchored to the screen so dots don't crawl).
                int n = d > 0.7 ? 1 : d > 0.45 ? 2 : d > 0.25 ? 3 : d > 0.08 ? 4 : 0;
                on = n == 1 || n > 0 && ((xMajor ? x0 : y0) % n + n) % n == 0;
            }
            if (on) c.Set(x0, y0);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= ddy) { err += ddy; x0 += sx; }
            if (e2 <= ddx) { err += ddx; y0 += sy; }
        }
    }

    private static bool ClipT(double p, double q, ref double u0, ref double u1)
    {
        if (p == 0) return q >= 0;
        double r = q / p;
        if (p < 0) { if (r > u1) return false; if (r > u0) u0 = r; }
        else { if (r < u0) return false; if (r < u1) u1 = r; }
        return true;
    }

    private static V Lerp(V a, V b, double u) => new(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u, a.Z + (b.Z - a.Z) * u);

    private static double Avg(double[] v, int from, int to)
    {
        double s = 0;
        for (int i = from; i < to; i++) s += v[i];
        return s / (to - from);
    }

    private static double Smooth(double e0, double e1, double v)
    {
        v = Math.Clamp((v - e0) / (e1 - e0), 0, 1);
        return v * v * (3 - 2 * v);
    }
}
