namespace Ambient;

/// <summary>
/// Looping full-screen "car stereo" screensavers, drawn fresh each frame from the time t (seconds).
/// 2026-12-11: livelier cube, calmer dots, smoother wave/tunnel ends, surging starfield.
/// "spectrum" and "hifi" (Visualizer.cs), "descent" (Descent.cs), "terrain" (Terrain.cs) and "text3d" (Text3D.cs) are audio visualizers; they react to
/// sound, so "cycle" skips them.
/// The v1 versions are in backup\2026-12-11 animations v1\.
/// </summary>
public static class Animations
{
    public static readonly string[] Names = { "cube", "starfield", "tunnel", "wave", "plasma", "dots", "spectrum", "hifi", "descent", "terrain", "text3d" };

    /// <summary>What "cycle" rotates through: the screensavers, not the visualizers.</summary>
    public static readonly string[] CycleNames = Names.Where(n => n is not ("spectrum" or "hifi" or "descent" or "terrain" or "text3d")).ToArray();

    private const int W = Canvas.W, H = Canvas.H, CX = W / 2, CY = H / 2;

    private static readonly int[,] Bayer = { { 0, 8, 2, 10 }, { 12, 4, 14, 6 }, { 3, 11, 1, 9 }, { 15, 7, 13, 5 } };
    private static readonly (double x, double y, double z)[] Stars = MakeStars(140);
    private static readonly (int a, int b)[] CubeEdges = MakeCubeEdges();

    /// <param name="name">Lower-case name, as Config.Normalize leaves it.</param>
    public static bool IsKnown(string name) => name == "cycle" || Names.Contains(name);

    public static bool Draw(string name, Canvas c, double t)
    {
        switch (name)
        {
            case "cube": Cube(c, t); return true;
            case "starfield": Starfield(c, t); return true;
            case "tunnel": Tunnel(c, t); return true;
            case "wave": Wave(c, t); return true;
            case "plasma": Plasma(c, t); return true;
            case "dots": Dots(c, t); return true;
            case "spectrum": Visualizer.DrawSpectrum(c, t); return true;
            case "hifi": Visualizer.DrawHifi(c, t); return true;
            case "descent": Descent.Draw(c, t); return true;
            case "terrain": Terrain.Draw(c, t); return true;
            case "text3d": Text3D.Draw(c, t); return true;
            default: return false;
        }
    }

    private static double Frac(double v) => v - Math.Floor(v);
    private static double Smooth(double e0, double e1, double v)
    {
        v = Math.Clamp((v - e0) / (e1 - e0), 0, 1);
        return v * v * (3 - 2 * v);
    }

    // ---- Cube: wireframe cube with a counter-rotating cube inside ----
    // Size comes from three unrelated rhythms, so it grows and shrinks unpredictably but never gets
    // tiny. The inner cube keeps roughly the same proportion to the outer one, so they read as one
    // object. Darts side to side with a little jitter; the spin surges and eases.
    private static void Cube(Canvas c, double t)
    {
        double size = 0.86 + 0.06 * Math.Sin(t * 1.3) + 0.045 * Math.Sin(t * 2.9 + 1.0) + 0.03 * Math.Sin(t * 4.7 + 2.0); // 0.73..0.99
        double big = (size - 0.73) / 0.26;                       // 0 small .. 1 big
        double cx = CX + 31 * Math.Sin(t * 0.55) + 6 * Math.Sin(t * 1.7 + 0.4);
        double cy = CY + 2.5 * Math.Sin(t * 1.1 + 0.6) * (1 - 0.7 * big); // less room to move when big
        double spin = t * 1.25 + 1.1 * Math.Sin(t * 0.47);       // surges and slows
        double tilt = 0.5 * Math.Sin(t * 0.33);                  // the spin axis wobbles
        DrawCube(c, spin * 0.8 + tilt, spin * 1.25, spin * 0.45 - tilt, size, cx, cy);

        double inner = size * (0.40 + 0.05 * Math.Sin(t * 2.3 + 1.2)); // linked to the outer cube
        DrawCube(c, -spin * 1.5, -spin * 0.8 + tilt, spin * 1.15, inner, cx, cy);
    }

    private static void DrawCube(Canvas c, double ax, double ay, double az, double size, double cx, double cy)
    {
        var p = new (int x, int y)[8];
        double cxs = Math.Cos(ax), sxs = Math.Sin(ax), cys = Math.Cos(ay), sys = Math.Sin(ay), czs = Math.Cos(az), szs = Math.Sin(az);
        for (int i = 0; i < 8; i++)
        {
            double x = ((i & 1) != 0 ? 1 : -1) * size, y = ((i & 2) != 0 ? 1 : -1) * size, z = ((i & 4) != 0 ? 1 : -1) * size;
            (y, z) = (y * cxs - z * sxs, y * sxs + z * cxs);
            (x, z) = (x * cys + z * sys, -x * sys + z * cys);
            (x, y) = (x * czs - y * szs, x * szs + y * czs);
            z += 5;
            p[i] = ((int)Math.Round(cx + x * 56 / z), (int)Math.Round(cy + y * 56 / z));
        }
        foreach (var (a, b) in CubeEdges) c.Line(p[a].x, p[a].y, p[b].x, p[b].y);
    }

    private static (int, int)[] MakeCubeEdges()
    {
        var edges = new List<(int, int)>();
        for (int i = 0; i < 8; i++)
            for (int j = i + 1; j < 8; j++)
                if (System.Numerics.BitOperations.PopCount((uint)(i ^ j)) == 1) edges.Add((i, j));
        return edges.ToArray();
    }

    // ---- Starfield: stars rush toward you; the speed surges now and then and the view slowly rolls ----
    private static void Starfield(Canvas c, double t)
    {
        // Distance travelled (its derivative is the speed: 0.17..0.45, peaking every ~25 s).
        double travel = 0.30 * t + 0.55 * Math.Sin(t * 0.25);
        double speed = 0.30 + 0.1375 * Math.Cos(t * 0.25);
        double roll = 0.22 * Math.Sin(t * 0.11), cr = Math.Cos(roll), sr = Math.Sin(roll);
        double trail = 0.035 + speed * 0.16;                      // faster = longer streaks

        foreach (var (sx0, sy0, z0) in Stars)
        {
            double z = Frac(z0 - travel);
            if (z < 0.025) continue;
            double sx = sx0 * cr - sy0 * sr, sy = sx0 * sr + sy0 * cr;
            int x1 = (int)Math.Round(CX + sx / z * 22), y1 = (int)Math.Round(CY + sy / z * 22);
            if (z < 0.35)
            {
                double zp = Math.Min(z + trail, 1);
                c.Line((int)Math.Round(CX + sx / zp * 22), (int)Math.Round(CY + sy / zp * 22), x1, y1);
                if (z < 0.09) c.Set(x1 + 1, y1); // the closest stars get a fatter head
            }
            else if (z < 0.8 || ((int)(z0 * 997) + (int)(t * 6)) % 3 != 0) c.Set(x1, y1); // distant ones twinkle
        }
    }

    private static (double, double, double)[] MakeStars(int n)
    {
        var r = new Random(3);
        var s = new (double, double, double)[n];
        for (int i = 0; i < n; i++) s[i] = (r.NextDouble() * 2 - 1, (r.NextDouble() * 2 - 1) * 0.6, r.NextDouble());
        return s;
    }

    // ---- Tunnel: twisting square tunnel flying toward you ----
    // v1 exactly (ring spacing, speed, twist, wobble), plus one more ring further out at the same
    // spacing; the small far rings are dotted so the end fades away instead of forming a knot.
    private static void Tunnel(Canvas c, double t)
    {
        const int rings = 10;
        const double spacing = 3.2 / 9;                          // v1: 9 rings over a depth of 3.2
        double depth = spacing * rings;
        double speed = 0.3 * 3.2 / depth;                        // keeps v1's ring speed
        var pts = new (int x, int y)[4];
        for (int i = 0; i < rings; i++)
        {
            double f = Frac((double)i / rings - t * speed);
            double z = 0.2 + depth * f;
            double cx = CX + 18 * Math.Sin(t * 0.8 + z * 0.9), cy = CY + 5 * Math.Cos(t * 1.1 + z * 0.9);
            double r = Math.Min(300, 22 / z), a = t * 0.7 + z * 0.6;
            for (int k = 0; k < 4; k++)
            {
                double ang = a + k * Math.PI / 2;
                pts[k] = ((int)(cx + Math.Cos(ang) * r), (int)(cy + Math.Sin(ang) * r));
            }
            int dots = f > 0.85 ? 3 : f > 0.62 ? 2 : 1;          // the small far rings fade, so the end isn't a knot
            for (int k = 0; k < 4; k++)
            {
                var (p, q) = (pts[k], pts[(k + 1) % 4]);
                if (dots == 1) c.Line(p.x, p.y, q.x, q.y); else c.LineDotted(p.x, p.y, q.x, q.y, dots);
            }
        }
    }

    // ---- Wave: rolling wireframe sea, rows flowing toward you ----
    // v1's sea (same wave shapes, speeds and row spacing; rows overlap and cross as before).
    // Changed: as a row comes close it flattens out and slides off the bottom as a solid line,
    // instead of swinging from the bottom edge up across the screen; it sits 4 px lower to use
    // the screen; the farthest row fades in instead of popping in.
    private static void Wave(Canvas c, double t)
    {
        const double spacing = 0.5, vScale = 28, hScale = 46, top0 = 6;
        double scroll = Frac(t * 0.6);                           // v1's speed
        for (int j = 0; j < 8; j++)
        {
            double z = 0.5 + (j - scroll) * spacing;             // 0.0 .. 3.5
            if (z < 0.5) continue;                               // by now it's flat and below the screen
            double calm = Smooth(0.5, 1.25, z);                  // near rows flatten as they leave
            int every = z > 3.25 ? 3 : z > 3.0 ? 2 : 1;          // far row fades in
            int px = 0, py = 0;
            for (int i = -18; i <= 18; i++)
            {
                double x = i * 0.35 * Math.Max(1, 1.2 / z);         // near rows stretch a little wider as they leave
                double y = calm * (0.32 * Math.Sin(x * 1.4 + t * 1.8) + 0.22 * Math.Cos(z * 1.7 - t * 1.2));
                int sx = (int)(CX + x / z * hScale), sy = (int)(top0 + (0.9 - y) / z * vScale);
                if (i > -18) { if (every == 1) c.Line(px, py, sx, sy); else c.LineDotted(px, py, sx, sy, every); }
                (px, py) = (sx, sy);
            }
        }
    }

    // ---- Dithered plasma: flowing light and dark blobs, dot-matrix shading ----
    private static void Plasma(Canvas c, double t)
    {
        double bx = CX + 30 * Math.Sin(t * 0.4);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double v = Math.Sin(x * 0.07 + t * 1.1)
                         + Math.Sin(y * 0.19 - t * 1.4)
                         + Math.Sin(x * 0.05 + y * 0.11 + t * 0.8)
                         + Math.Sin(Math.Sqrt((x - bx) * (x - bx) + (y - CY) * (y - CY) * 4) * 0.09 - t * 1.7);
                v = (v + 4) / 8;
                v = v * v * (3 - 2 * v); // more contrast
                if (v * 16 > Bayer[y & 3, x & 3] + 0.5) c.Set(x, y);
            }
    }

    // ---- Dots: LED dot-matrix with one slow ripple spreading from a drifting centre ----
    // Brightness is shown by dot size (2x2 bright, single pixel dim, off), so the rings read as
    // smooth gradients instead of noise. A gentle swell across the panel keeps it from looking static.
    private static void Dots(Canvas c, double t)
    {
        const int pitch = 4, cols = W / pitch, rows = H / pitch;      // 32 x 10 LEDs
        double ox = (cols - 1) / 2.0 + 9 * Math.Sin(t * 0.21), oy = (rows - 1) / 2.0 + 2.2 * Math.Sin(t * 0.33);
        for (int gy = 0; gy < rows; gy++)
            for (int gx = 0; gx < cols; gx++)
            {
                double dx = gx - ox, dy = (gy - oy) * 1.15;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double ring = 0.5 + 0.5 * Math.Cos(d * 1.05 - t * 2.6);              // rings moving outward, ~6 LEDs apart
                double swell = 0.5 + 0.5 * Math.Sin(gx * 0.19 - t * 0.7);           // slow broad wave
                double v = ring * (0.6 + 0.4 * swell) * (1 - Smooth(10, 20, d) * 0.55);
                int px = gx * pitch + 1, py = gy * pitch + 1;
                if (v > 0.62) c.Fill(px, py, 2, 2);
                else if (v > 0.36) c.Set(px + (gx + gy & 1), py + 1);            // dim: one pixel of the four
            }
    }
}
