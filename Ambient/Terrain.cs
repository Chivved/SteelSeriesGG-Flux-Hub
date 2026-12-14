namespace Ambient;

/// <summary>
/// "terrain": a low flight up a winding valley between wireframe mountains, shaped by the music.
///
/// World. An endless heightfield: a valley floor of gentle swells along a winding path, with ridged
/// mountains rising on both sides; stretches of plains alternate with big ranges. It's a fixed function
/// of position (new random seed per run), so it's rigid: everything you see move is the camera.
///
/// Music shapes the land as it's born. Each new row of terrain appears at the far end with mountain
/// heights scaled by the music at that moment: bass raises the outer ranges, mids the foothills near
/// the valley. The skyline grows live on the horizon; then those mountains, a frozen record of the last
/// seconds of music, roll toward you. Quiet passages leave low hills, loud ones towering ranges.
///
/// Camera. Always flies forward with momentum, follows the valley with lag, wanders across it, looks
/// down it and banks into its turns, and every so often climbs to look over the ranges. With music it
/// flies faster and lower; a bass hit lunges it forward and dips its nose, a wave rolls in across the
/// land, and the sun pulses. Mids rock it. A drop can send it into a dive: fast and low along the floor.
///
/// Drawing. True perspective; rows drawn front to back with a "floating horizon", so nearer mountains
/// hide what's behind them (and the sun and stars behind the skyline). Far rows and columns thin out in
/// clean steps (solid, every 2nd pixel) and by level of detail, so the distance stays clean.
/// </summary>
public static class Terrain
{
    private const double Dz = 1, Dx = 1, Far = 36;                   // grid spacing, view distance
    private const double ZSolid = 8, ZFade = 30, ZNear = 0.15, ZMesh = 22;   // mountain mesh fades out by ~26; beyond ZMesh the skyline takes over
    private const double Focal = 56, CX = Canvas.W / 2.0 - 0.5, CY = Canvas.H / 2.0 - 0.5;
    private const int GainN = 256, MaxCols = 200, StarN = 28, MaxShocks = 3;

    private readonly record struct V(double X, double Y, double Z);

    private static readonly Listener Ear = new();
    private static readonly double[] GainB = new double[GainN], GainM = new double[GainN];   // per row: the music when it was born
    private static readonly double[] Hor = new double[Canvas.W];                             // floating horizon: top of nearer terrain
    private static readonly double[] HorZ = new double[Canvas.W];                            // ... and how far away that top is
    private static V[] _prev = new V[MaxCols], _cur = new V[MaxCols];
    private static double[] _prevH = new double[MaxCols], _curH = new double[MaxCols];   // heights, to tell floor from mountain
    private static readonly double[] StarAz = new double[StarN], StarEl = new double[StarN];
    private static readonly double[] Ph = new double[8];
    private static readonly double[] ShockD = new double[MaxShocks], ShockAmp = new double[MaxShocks];
    private static int _shockN;
    private static Random _rng = new(1);
    private static uint _seed;
    private static bool _started;
    private static double _lastT = double.NaN, _time;
    private static long _nextK;
    private static double _gB, _gM, _rowB, _rowM;

    private static double _camX, _camY = 1.4, _camZ, _yaw, _yawRate, _pitch, _pitchBase = 0.15, _roll;
    private static double _vel = 2, _kick, _speed, _f = Focal;
    private static double _climb, _climbHold, _climbTimer = 18, _dive, _diveHold, _diveCool = 15;
    private static double _sunAz, _sunPhase, _sinceShock = 9, _path1, _path2;
    private static double _cyw = 1, _syw, _cp = 1, _sp, _cr = 1, _sr;

    public static void Draw(Canvas c, double t)
    {
        double[] raw = Visualizer.Analyze(t);
        double dt = double.IsNaN(_lastT) ? 0.05 : Math.Clamp(t - _lastT, 0, 0.25);
        _lastT = t;
        if (!_started) Start();
        _time += dt;

        Ear.Update(raw, dt);
        Move(dt);
        Remember(dt);
        Render(c);
    }

    private static void Start()
    {
        _started = true;
        _rng = new Random(Visualizer.Simulate ? 11 : Environment.TickCount);   // previews repeat, the real thing doesn't
        _seed = (uint)_rng.Next();
        for (int i = 0; i < Ph.Length; i++) Ph[i] = _rng.NextDouble() * Math.PI * 2;
        _path1 = _rng.NextDouble() * 100; _path2 = _rng.NextDouble() * 100;
        for (int i = 0; i < StarN; i++) { StarAz[i] = (_rng.NextDouble() * 2 - 1) * 1.3; StarEl[i] = 0.06 + 0.4 * _rng.NextDouble() * _rng.NextDouble(); }
        _sunAz = (_rng.NextDouble() * 2 - 1) * 0.15;
        _camX = PathX(0);
        _nextK = (long)Math.Floor(_camZ / Dz) - 2;
    }

    // ---------------------------------------------------------------- the land

    /// <summary>Centre line of the valley.</summary>
    private static double PathX(double z) => 5 * Math.Sin(z * 0.045 + _path1) + 1.5 * Math.Sin(z * 0.11 + _path2);

    /// <summary>Ground height at (x, z) for a row born with bass/mid gains gb/gm.</summary>
    private static double Height(double x, double z, double gb, double gm)
    {
        double d = Math.Abs(x - PathX(z));
        double floor = 0.18 * Noise(x * 0.35 + 17.3, z * 0.35);
        double valley = Smooth(1.5, 6, d);
        if (valley <= 0) return floor;
        double region = 0.45 + 0.8 * Smooth(0.25, 0.75, Noise(z * 0.025 + 3.1, 7.7));     // lower and higher stretches
        double m = Ridged(x * 0.07, z * 0.07);
        double peaks = m * m * m / 2.5;                                                     // sharp, distinct peaks
        double rise = 2 + 9 * Smooth(4, 18, d);                                         // foothills by the valley, big ranges further out
        double gain = 0.7 + 0.25 * gm * (1 - Smooth(3, 9, d)) + 0.6 * gb * Smooth(3, 9, d); // mids lift the foothills, bass the ranges
        double h = valley * region * peaks * rise * gain;
        return floor + h / (1 + h / 12);   // soft cap, so the skyline stays on a 40 px screen
    }

    // A row's heights never change once it exists (its music is stored with it; the ripple is added on top),
    // so each is worked out once and kept while the row is in view, instead of ~4000 noise lookups every frame.
    private const int CacheRows = 64, CacheW = 512;
    private static readonly long[] CacheK = Enumerable.Repeat(long.MinValue, CacheRows).ToArray();
    private static readonly int[] CacheBase = new int[CacheRows];
    private static readonly double[] CacheH = new double[CacheRows * CacheW];
    private static readonly bool[] CacheHas = new bool[CacheRows * CacheW];

    private static double CachedHeight(long k, int ix, double x, double zw, int gi)
    {
        int slot = (int)(k & (CacheRows - 1));
        if (CacheK[slot] != k)
        {
            CacheK[slot] = k;
            CacheBase[slot] = ix - CacheW / 2;
            Array.Clear(CacheHas, slot * CacheW, CacheW);
        }
        int j = ix - CacheBase[slot];
        if ((uint)j >= CacheW) return Height(x, zw, GainB[gi], GainM[gi]);
        int at = slot * CacheW + j;
        if (!CacheHas[at]) { CacheH[at] = Height(x, zw, GainB[gi], GainM[gi]); CacheHas[at] = true; }
        return CacheH[at];
    }

    /// <summary>Ridged value noise, 3 octaves: sharp crests, ~0..1.7.</summary>
    private static double Ridged(double x, double z)
    {
        double s = 0, amp = 1;
        for (int o = 0; o < 3; o++)
        {
            double r = 1 - Math.Abs(2 * Noise(x, z) - 1);
            s += r * r * amp;
            x = x * 2.03 + 5.2; z = z * 2.03 - 1.7; amp *= 0.5;
        }
        return s;
    }

    private static double Noise(double x, double z)
    {
        double fx = Math.Floor(x), fz = Math.Floor(z);
        int xi = (int)fx, zi = (int)fz;
        double u = x - fx, v = z - fz;
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        double a = Hash(xi, zi), b = Hash(xi + 1, zi), c = Hash(xi, zi + 1), d = Hash(xi + 1, zi + 1);
        return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
    }

    private static double Hash(int x, int z)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + z * 668265263) ^ _seed;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return h / 4294967296.0;
        }
    }

    /// <summary>New rows appearing at the far end remember the music of this moment.</summary>
    private static void Remember(double dt)
    {
        double bassNow = Math.Min(1.3, Smooth(0.15, 0.75, Ear.Bass) + 0.5 * Ear.BassEnv);
        _gB = Math.Max(bassNow, _gB - dt * 0.8);
        _gM += (Smooth(0.12, 0.6, Ear.Mid) - _gM) * Math.Min(1, dt * 3);
        long kLast = (long)Math.Floor((_camZ + Far) / Dz);
        while (_nextK <= kLast)
        {
            _rowB = 0.5 * _rowB + 0.5 * _gB;   // a little smoothing across rows: ridges, not spikes
            _rowM = 0.5 * _rowM + 0.5 * _gM;
            int i = (int)(_nextK & (GainN - 1));
            GainB[i] = _rowB; GainM[i] = _rowM;
            _nextK++;
        }
    }

    private static double Ripple(double zr)
    {
        double h = 0;
        for (int i = 0; i < _shockN; i++)
        {
            double u = (zr - ShockD[i]) / 1.1;
            h += ShockAmp[i] * Math.Exp(-u * u);
        }
        return h;
    }

    // ---------------------------------------------------------------- camera

    private static void Move(double dt)
    {
        double e = Ear.Energy;

        // Dive: with music, now and then, and likely on a drop: fast and low along the valley floor.
        _diveCool -= dt;
        if (_diveHold > 0) _diveHold -= dt;
        else if (_diveCool <= 0 && (_rng.NextDouble() < dt * 0.04 * Smooth(0.35, 0.8, e) || Ear.Drop && _rng.NextDouble() < 0.6))
        {
            _diveHold = 2.5 + 2 * _rng.NextDouble();
            _diveCool = _diveHold + 15 + 20 * _rng.NextDouble();
        }
        _dive = _diveHold > 0 ? Math.Min(1, _dive + dt * 0.8) : Math.Max(0, _dive - dt * 0.4);
        double dv = Smooth(0, 1, _dive);

        // Climb: music or not, every half-minute or so, rise to look out over the ranges for a while.
        if ((_climbTimer -= dt) <= 0) { _climbTimer = 22 + 25 * _rng.NextDouble(); _climbHold = 5 + 4 * _rng.NextDouble(); }
        _climbHold -= dt;
        _climb += ((_climbHold > 0 ? 1 : 0) - _climb) * Math.Min(1, dt * 0.35);
        double cl = Smooth(0, 1, _climb) * (1 - dv);

        // Speed with momentum; bass kicks on top (instant, then ease off).
        double drift = 2.0 + 0.5 * Math.Sin(_time * 0.07 + Ph[0]) + 0.3 * Math.Sin(_time * 0.19 + Ph[1]);
        _vel += (drift + 2.5 * e + 7 * dv - _vel) * Math.Min(1, dt);
        if (Ear.Hit) _kick = Math.Min(6, _kick + 4 * Ear.Strength);
        _kick *= Math.Exp(-dt / 0.35);
        _speed = _vel + _kick;
        _camZ += _speed * dt;

        // Across the valley: follow its centre with lag, wandering from side to side.
        double wander = (0.6 * Math.Sin(_time * 0.13 + Ph[2]) + 0.25 * Math.Sin(_time * 0.37 + Ph[3])) * (1 - 0.7 * dv);
        _camX += (PathX(_camZ) + wander - _camX) * (1 - Math.Exp(-dt * (0.8 + 0.25 * _speed)));

        // Height: above the ground just ahead; high on a climb, skimming on a dive.
        int gi = (int)((long)Math.Floor(_camZ / Dz) & (GainN - 1));
        double ground = 0;
        for (double o = 0; o <= 3; o += 1.5) ground = Math.Max(ground, Height(_camX, _camZ + o, GainB[gi], GainM[gi]));
        double alt = Math.Max(0.5, 1.5 + 2.4 * cl - 0.9 * dv);
        _camY += (ground + alt - _camY) * Math.Min(1, dt * 1.5);
        _camY = Math.Max(_camY, ground + 0.35);

        // Look down the valley (it bends, so this turns the view), plus a slow look around.
        const double ahead = 7;
        double yawT = Math.Atan2(PathX(_camZ + ahead) - _camX, ahead) + 0.12 * Math.Sin(_time * 0.09 + Ph[4]) * (1 - dv);
        double yaw0 = _yaw;
        _yaw += (yawT - _yaw) * Math.Min(1, dt * 1.5);
        if (dt > 0) _yawRate += ((_yaw - yaw0) / dt - _yawRate) * Math.Min(1, dt * 3);

        // Pitch: look down more when high; the nose dips on a kick. Roll: bank into turns, mids rock it.
        _pitchBase += (0.15 + 0.08 * cl - 0.03 * dv - _pitchBase) * Math.Min(1, dt * 1.5);
        _pitch = _pitchBase + 0.035 * Ear.BassEnv;
        double bank = Math.Clamp(-_yawRate * 0.8, -0.2, 0.2) + 0.08 * Ear.MidEnv * Math.Sin(_time * 0.7 + Ph[5]);
        _roll += (bank - _roll) * Math.Min(1, dt * 2);
        _f = Focal * (1 - 0.12 * dv);
        _cyw = Math.Cos(_yaw); _syw = Math.Sin(_yaw);
        _cp = Math.Cos(_pitch); _sp = Math.Sin(_pitch);
        _cr = Math.Cos(_roll); _sr = Math.Sin(_roll);

        // A strong kick sends a wave rolling in across the land from the far end.
        _sinceShock += dt;
        if (Ear.Hit && Ear.Strength > 0.45 && _sinceShock > 0.35 && _shockN < MaxShocks)
        {
            ShockD[_shockN] = Far - 4; ShockAmp[_shockN++] = 0.25 + 0.3 * Ear.Strength;
            _sinceShock = 0;
        }
        for (int i = _shockN - 1; i >= 0; i--)
        {
            ShockD[i] -= dt * (14 + _speed);
            if (ShockD[i] < 0.5) { _shockN--; ShockD[i] = ShockD[_shockN]; ShockAmp[i] = ShockAmp[_shockN]; }
        }
        _sunPhase += dt * (0.8 + 4 * Ear.BassEnv);
    }

    // ---------------------------------------------------------------- drawing

    private static void Render(Canvas c)
    {
        Array.Fill(Hor, Canvas.H + 1.0);
        Array.Fill(HorZ, 0.0);
        long k0 = (long)Math.Ceiling((_camZ + 0.3) / Dz), k1 = (long)Math.Floor((_camZ + Far) / Dz);
        double tanYaw = Math.Tan(_yaw), cosYaw = Math.Cos(_yaw);
        int pIx0 = 0, pN = 0;

        // Front to back: each row is drawn only where it rises above everything nearer (Hor).
        for (long k = k0; k <= k1; k++)
        {
            double zw = k * Dz, zr = zw - _camZ;
            double center = _camX + tanYaw * zr, half = (1.25 * zr + 3) / cosYaw;
            int ix0 = (int)Math.Floor((center - half) / Dx);
            int n = Math.Min(MaxCols, (int)Math.Ceiling(2 * half / Dx) + 2);
            int gi = (int)(k & (GainN - 1));
            double rip = Ripple(zr);
            for (int i = 0; i < n; i++)
            {
                double x = (ix0 + i) * Dx;
                _curH[i] = CachedHeight(k, ix0 + i, x, zw, gi);
                _cur[i] = ToCam(x, _curH[i] + rip, zw);
            }

            if (pN > 0 && zr < 24)
            {
                // Columns: the slopes between the nearer row and this one.
                int a = Math.Max(ix0, pIx0), b = Math.Min(ix0 + n, pIx0 + pN);
                for (int ix = a; ix < b; ix++)
                {
                    double d = Lod(ix, zr, 24, 13, 6.5) * Ground(zr, _prevH[ix - pIx0], _curH[ix - ix0]);
                    if (d > 0) Seg(c, _prev[ix - pIx0], _cur[ix - ix0], d);
                }
            }
            double rowD = Lod(k, zr, 26, 14, 7);
            if (rowD > 0)
                for (int i = 0; i + 1 < n; i++)
                {
                    double d = rowD * Ground(zr, _curH[i], _curH[i + 1]);
                    if (d > 0) Seg(c, _cur[i], _cur[i + 1], d);
                }
            for (int i = 0; i + 1 < n; i++) Occlude(_cur[i], _cur[i + 1], zr);   // even undrawn rows hide what's behind

            (_prev, _cur) = (_cur, _prev);
            (_prevH, _curH) = (_curH, _prevH);
            pIx0 = ix0; pN = n;
        }
        Skyline(c);
        Sky(c);
    }

    /// <summary>
    /// The flat floor's grid ends sooner than the mountains' (far off it would only be a smear of lines);
    /// mountain faces rise, so their lines stay apart. From higher up the floor's lines spread, so it goes further.
    /// </summary>
    private static double Ground(double zr, double h0, double h1)
    {
        double reach = 8 * Math.Sqrt(Math.Max(1, _camY - Math.Min(h0, h1)) / 1.5);
        return Math.Max(Smooth(reach, reach * 0.75, zr), Smooth(0.3, 0.9, Math.Max(h0, h1)));
    }

    /// <summary>Level of detail: every 4th row/column reaches z4, every 2nd z2, the rest z1 (each fading over its last quarter).</summary>
    private static double Lod(long index, double zr, double z4, double z2, double z1)
    {
        double reach = (index & 3) == 0 ? z4 : (index & 1) == 0 ? z2 : z1;
        return Smooth(reach, reach * 0.75, zr);
    }

    /// <summary>
    /// Distant terrain is drawn only as its silhouette against the sky: the top edge of the floating
    /// horizon wherever that edge is further away than the mesh. Joined up so it reads as one ridge line.
    /// </summary>
    private static void Skyline(Canvas c)
    {
        int prevY = int.MinValue;
        for (int x = 0; x < Canvas.W; x++)
        {
            if (HorZ[x] < ZMesh || Hor[x] >= Canvas.H) { prevY = int.MinValue; continue; }
            int y = (int)Math.Round(Hor[x]);
            int y0 = y, y1 = y;
            if (prevY != int.MinValue) { y0 = Math.Min(y, prevY + 1); y1 = Math.Max(y, prevY - 1); }
            for (int yy = Math.Max(0, y0); yy <= Math.Min(Canvas.H - 1, y1); yy++) c.Set(x, yy);
            prevY = y;
        }
    }

    /// <summary>The sun and stars, at infinity, only where the sky shows above the terrain.</summary>
    private static void Sky(Canvas c)
    {
        double sunR = 8 + 1.5 * Ear.BassEnv;
        var sd = ToCam(_camX + Math.Sin(_sunAz), _camY + 0.03, _camZ + Math.Cos(_sunAz));
        double sx = 0, sy = 0;
        bool sun = sd.Z > 0.1;
        if (sun)
        {
            sx = CX + _f * sd.X / sd.Z; sy = CY - _f * sd.Y / sd.Z;
            for (int i = 0; i < 90; i++)
            {
                double a = i * Math.PI * 2 / 90;
                Vis(c, sx + sunR * Math.Cos(a), sy + sunR * Math.Sin(a));
            }
            // Lower half: horizontal bands drifting down, quicker on a kick.
            for (int y = (int)Math.Ceiling(sy); y <= sy + sunR; y++)
            {
                double dy = y - sy;
                if (((int)Math.Floor(dy - _sunPhase) % 3 + 3) % 3 != 0 || dy < 1.5) continue;
                double w = Math.Sqrt(Math.Max(0, sunR * sunR - dy * dy));
                for (int x = (int)Math.Ceiling(sx - w); x <= sx + w; x++) Vis(c, x, y);
            }
        }
        for (int i = 0; i < StarN; i++)
        {
            double ce = Math.Cos(StarEl[i]);
            var d = ToCam(_camX + Math.Sin(StarAz[i]) * ce, _camY + Math.Sin(StarEl[i]), _camZ + Math.Cos(StarAz[i]) * ce);
            if (d.Z < 0.2) continue;
            double x = CX + _f * d.X / d.Z, y = CY - _f * d.Y / d.Z;
            if (sun && (x - sx) * (x - sx) + (y - sy) * (y - sy) < (sunR + 2) * (sunR + 2)) continue;
            if (_rng.NextDouble() < 0.01 + 0.5 * Ear.TreEnv) continue;   // twinkle: barely in silence, lively with treble
            Vis(c, x, y);
        }
    }

    private static void Vis(Canvas c, double x, double y)
    {
        int xi = (int)Math.Round(x), yi = (int)Math.Round(y);
        if ((uint)xi < Canvas.W && yi >= 0 && yi < Hor[xi] - 0.5) c.Set(xi, yi);
    }

    /// <summary>World point to camera space (x right, y up, z ahead). Sky objects: pass camera position + direction.</summary>
    private static V ToCam(double x, double y, double z)
    {
        double dx = x - _camX, dy = y - _camY, dz = z - _camZ;
        double x1 = dx * _cyw - dz * _syw, z1 = dx * _syw + dz * _cyw;    // yaw
        double y2 = dy * _cp + z1 * _sp, z2 = -dy * _sp + z1 * _cp;        // pitch (looking down)
        return new V(x1 * _cr + y2 * _sr, -x1 * _sr + y2 * _cr, z2);       // roll
    }

    private static bool Project(ref V a, ref V b, out double ax, out double ay, out double bx, out double by)
    {
        ax = ay = bx = by = 0;
        if (a.Z < ZNear && b.Z < ZNear) return false;
        if (a.Z < ZNear) a = Lerp(a, b, (ZNear - a.Z) / (b.Z - a.Z));
        else if (b.Z < ZNear) b = Lerp(a, b, (ZNear - a.Z) / (b.Z - a.Z));
        ax = CX + _f * a.X / a.Z; ay = CY - _f * a.Y / a.Z;
        bx = CX + _f * b.X / b.Z; by = CY - _f * b.Y / b.Z;
        return true;
    }

    /// <summary>Adds a row segment to the floating horizon (the top edge of everything drawn so far).</summary>
    private static void Occlude(V a, V b, double zr)
    {
        if (!Project(ref a, ref b, out double ax, out double ay, out double bx, out double by)) return;
        if (ax > bx) { (ax, bx) = (bx, ax); (ay, by) = (by, ay); }
        if (bx < 0 || ax > Canvas.W - 1) return;
        int x0 = Math.Max(0, (int)Math.Ceiling(ax)), x1 = Math.Min(Canvas.W - 1, (int)Math.Floor(bx));
        double slope = bx - ax > 1e-9 ? (by - ay) / (bx - ax) : 0;
        for (int x = x0; x <= x1; x++)
        {
            double y = ay + (x - ax) * slope;
            if (y < Hor[x]) { Hor[x] = y; HorZ[x] = zr; }
        }
        if (x1 < x0)   // narrower than a pixel
        {
            int x = (int)Math.Round(ax);
            double y = Math.Min(ay, by);
            if ((uint)x < Canvas.W && y < Hor[x]) { Hor[x] = y; HorZ[x] = zr; }
        }
    }

    /// <summary>
    /// A 3D segment, drawn only where it's above the floating horizon, fading with depth in clean steps
    /// (solid, every 2nd pixel, anchored to the screen so dots don't crawl, then gone).
    /// </summary>
    private static void Seg(Canvas c, V a, V b, double dens)
    {
        if (!Project(ref a, ref b, out double ax, out double ay, out double bx, out double by)) return;
        double dx = bx - ax, dy = by - ay, u0 = 0, u1 = 1;
        if (!ClipT(-dx, ax + 0.5, ref u0, ref u1) || !ClipT(dx, Canvas.W - 0.5 - ax, ref u0, ref u1)
            || !ClipT(-dy, ay + 0.5, ref u0, ref u1) || !ClipT(dy, Canvas.H - 0.5 - ay, ref u0, ref u1)) return;
        double iza = 1 / a.Z, izb = 1 / b.Z;
        double iz0 = iza + (izb - iza) * u0, iz1 = iza + (izb - iza) * u1;
        int x0 = (int)Math.Round(ax + dx * u0), y0 = (int)Math.Round(ay + dy * u0);
        int x1 = (int)Math.Round(ax + dx * u1), y1 = (int)Math.Round(ay + dy * u1);

        int ddx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1, ddy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = ddx + ddy, steps = Math.Max(ddx, -ddy);
        bool solid = 1 / Math.Min(iz0, iz1) < ZSolid && dens >= 1;
        bool xMajor = ddx >= -ddy;
        for (int i = 0; ; i++)
        {
            if ((uint)x0 < Canvas.W && y0 < Hor[x0] - 0.5)
            {
                bool on = solid;
                if (!on)
                {
                    double z = 1 / (iz0 + (iz1 - iz0) * (steps == 0 ? 0 : (double)i / steps));
                    double d = dens * (1 - Smooth(ZSolid, ZFade, z));
                    // Two steps only (solid, every 2nd pixel): sparser dots read as noise, not lines.
                    on = d > 0.55 || d > 0.2 && ((xMajor ? x0 : y0) & 1) == 0;
                }
                if (on) c.Set(x0, y0);
            }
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

    private static double Smooth(double e0, double e1, double v) => Listener.Smooth(e0, e1, v);
}
