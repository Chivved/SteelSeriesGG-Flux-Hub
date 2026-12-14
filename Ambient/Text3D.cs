namespace Ambient;

/// <summary>
/// "text3d": the playing track's title as solid 3D letters that move with the music.
///
/// Letters. Each character of the title is drawn with the title font (any installed font, any script),
/// and every lit pixel of it becomes a column of the extruded letter: a block font with real depth.
/// Words are cleaned first: "(Official Video)", "[Lyrics]", "- Remastered 2011" and the like are dropped.
///
/// Drawing. Ray cast per screen pixel through each letter block's voxel grid, so the solid shapes hide
/// each other exactly. Letter faces are solid, the extruded sides dithered by how much light they
/// catch, with a dark seam between the two so the letter shapes stay crisp at 128x40. Back faces
/// (mirrored text) only show as a faint dither.
///
/// Motion modes (Text3DMode), all reacting the same way: a kick bounces and pumps the letters, mids
/// rock them, energy speeds things up, and the camera keeps finding new angles.
///   spin    one word (or a few short ones) at a time, facing you; every few seconds it flips over to
///           reveal the next word. As many letters as stay readable (about 9 at the smallest size).
///   wave    the whole title marches across in a 3D wave, letter by letter; kicks ripple through it.
///   orbit   the title on a turning carousel ring, the near side facing you.
///   fly     words fly in from far away, hold, then rush past the camera.
///   auto    takes turns, changing on a drop or every half-minute or so.
/// With nothing playing (as the idle screen) it shows the time. Or it spells your own text, all the time.
/// </summary>
public static class Text3D
{
    public static readonly string[] Modes = { "auto", "spin", "wave", "orbit", "fly" };

    /// <summary>Draws one character as a 1-bit strip (same height for every character). Set by the renderer.</summary>
    public static Func<string, Strip>? Glyph { get; private set; }

    /// <summary>Size of the title font the letters are built from (bold): one font pixel ≈ one screen pixel at the smallest size.</summary>
    public const int FontPx = 16;

    public static void SetFont(Func<string, Strip> glyph) { Glyph = glyph; _textKey = "\0"; }

    /// <summary>What's playing (set every frame); empty title = nothing playing.</summary>
    public static string Title = "", Artist = "";

    /// <summary>Text3DMode and Text3DText from the config.</summary>
    public static string Mode = "auto", Source = "title";

    /// <summary>Text3DCustomText: shown instead of the track (playing or not) when Source is "custom".</summary>
    public static string Custom = "";

    private const double Focal = 80, CX = Canvas.W / 2.0, CY = Canvas.H / 2.0;
    private const double Depth = 5;              // extrusion, in font pixels
    private const int LetterGap = 2, SpaceW = 6;
    private const double MinScale = 1.05;        // screen pixels per font pixel, smallest that stays readable
    private const double MaxW = 108, MaxH = 24;  // what a facing word may fill

    private static readonly Listener Ear = new();
    private static Random _rng = new(3);
    private static double _lastT = double.NaN, _time;
    private static bool _started;

    // ---------------------------------------------------------------- text

    /// <summary>A block of letters: a 1-bit bitmap extruded by Depth.</summary>
    private sealed class Block
    {
        public readonly int W, H;
        public readonly bool[] Px;
        public Block(int w, int h, bool[] px) { W = w; H = h; Px = px; }
    }

    private static string _textKey = "";
    private static List<string> _chars = new();          // text elements (surrogate pairs kept together)
    private static List<Block> _letters = new();         // one per char (spaces: empty)
    private static List<double> _letterX = new();        // left edge of each letter along the line
    private static double _lineW;
    private static int _rowTop, _rowH;                    // rows of the font band the text actually uses
    private static List<Block> _chunks = new();          // spin/fly: groups of words that fit across

    private static void SetText(string text)
    {
        if (text == _textKey) return;
        _textKey = text;
        _chars.Clear(); _letters.Clear(); _letterX.Clear(); _chunks.Clear();
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) _chars.Add((string)e.Current);
        var strips = _chars.Select(ch => ch == " " || Glyph is null ? Strip.Empty : Glyph(ch)).ToList();

        // Crop to the rows this text uses (capitals leave the descender rows empty, for example).
        int top = int.MaxValue, bottom = -1;
        foreach (var s in strips)
            for (int y = 0; y < s.H; y++)
                for (int x = 0; x < s.W; x++)
                    if (s[x, y]) { top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        if (bottom < 0) { top = 0; bottom = 0; }
        _rowTop = top; _rowH = bottom - top + 1;

        double x0 = 0;
        for (int i = 0; i < strips.Count; i++)
        {
            var s = strips[i];
            bool space = _chars[i] == " " || s.W == 0;
            _letters.Add(space ? new Block(0, _rowH, Array.Empty<bool>()) : Crop(s));
            _letterX.Add(x0);
            x0 += (space ? SpaceW : s.W) + LetterGap;
        }
        _lineW = Math.Max(1, x0 - LetterGap);

        // Chunks: whole words while they fit at a readable size; longer words are split.
        int maxVox = (int)(MaxW / MinScale);
        int start = 0;
        while (start < _chars.Count)
        {
            while (start < _chars.Count && _chars[start] == " ") start++;
            if (start >= _chars.Count) break;
            int end = start, lastFit = -1;   // [start, end) fits; lastFit = best word break
            for (int i = start; i <= _chars.Count; i++)
            {
                bool brk = i == _chars.Count || _chars[i] == " ";
                if (!brk) continue;
                if (Width(start, i) <= maxVox) lastFit = i; else break;
            }
            if (lastFit > 0) end = lastFit;
            else
            {
                end = start + 1;   // one long word: as many letters as fit
                while (end < _chars.Count && _chars[end] != " " && Width(start, end + 1) <= maxVox) end++;
            }
            _chunks.Add(Compose(start, end));
            start = end;
        }
        if (_chunks.Count == 0) _chunks.Add(new Block(1, 1, new bool[1]));
    }

    private static Block Crop(Strip s)
    {
        var px = new bool[s.W * _rowH];
        for (int y = 0; y < _rowH; y++)
            for (int x = 0; x < s.W; x++)
                px[y * s.W + x] = _rowTop + y < s.H && s[x, _rowTop + y];
        return new Block(s.W, _rowH, px);
    }

    private static double Width(int from, int to) => _letterX[to - 1] - _letterX[from] + Math.Max(_letters[to - 1].W, SpaceW);

    private static Block Compose(int from, int to)
    {
        while (to > from && _chars[to - 1] == " ") to--;
        int w = Math.Max(1, (int)Width(from, to));
        var px = new bool[w * _rowH];
        for (int i = from; i < to; i++)
        {
            var b = _letters[i];
            int ox = (int)(_letterX[i] - _letterX[from]);
            for (int y = 0; y < b.H; y++)
                for (int x = 0; x < b.W; x++)
                    if (b.Px[y * b.W + x] && ox + x < w) px[y * w + ox + x] = true;
        }
        return new Block(w, _rowH, px);
    }

    /// <summary>Drops "(Official Video)", "[Lyrics]", "- Remastered 2011", "feat. X" and the like.</summary>
    public static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s,
            @"\s*[\(\[][^\)\]]*\b(official|video|audio|lyrics?|visuali[sz]er|remaster\w*|hd|4k|hq|mv|feat\.?|ft\.?|explicit|clean|version|live|mono|stereo)\b[^\)\]]*[\)\]]",
            "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+-\s+[^-]*\b(remaster\w*|version|edit|mono|stereo|live)\b.*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+(feat\.?|ft\.)\s.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    // What CurrentText last worked out, and from what: the cleaning (regexes) runs only when the track changes.
    private static (string, string, string, string) _textFrom;
    private static string _textNow = "";
    private static long _clockSecond = -1;

    private static string CurrentText()
    {
        if (Title.Length == 0 && !(Source == "custom" && Custom.Length > 0))
        {
            long sec = Environment.TickCount64 / 1000;   // the time, looked at once a second
            if (sec != _clockSecond || _textFrom != ("", "", Source, Custom)) { _clockSecond = sec; _textFrom = ("", "", Source, Custom); _textNow = Compute(); }
            return _textNow;
        }
        var from = (Title, Artist, Source, Custom);
        if (from != _textFrom) { _textFrom = from; _textNow = Compute(); }
        return _textNow;
    }

    private static string Compute()
    {
        if (Source == "custom" && Custom.Length > 0) return Custom.Length > 200 ? Custom[..200] : Custom;
        if (Title.Length == 0) return DateTime.Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture).Replace(" ", "");
        string title = Clean(Title), artist = Artist.Trim();
        if (title.Length == 0) title = Title.Trim();
        return Source switch
        {
            "artist" when artist.Length > 0 => artist,
            "title + artist" when artist.Length > 0 => title + "  ·  " + artist,
            _ => title,
        };
    }

    // ---------------------------------------------------------------- frame

    /// <summary>A block placed in the world: where, which way it faces, how big.</summary>
    private struct Obj
    {
        public Block B;
        public double X, Y, Z, Yaw, Pitch, Roll, Scale;
    }

    private static readonly List<Obj> Objs = new();
    private static double _camYaw, _camPitch, _camRoll;      // camera orbit around the subject, smoothed
    private static double _viewTimer, _orbitPh, _orbitDir = 1, _shotSign = 1, _viewClose = 1, _camDist = 1;  // the shot
    private static double[] _cam = Rot(0, 0, 0);
    private static (double x, double y, double z) _cp = (0, 0, -Dist);
    private static double _hop, _hopV;                       // bounce, in font pixels
    private static double _pump;                             // scale kick
    private static readonly double[] BassHist = new double[64];
    private static int _histI;

    private static string _mode = "", _prevMode = "";
    private static double _modeTimer = 30, _fade = 1;

    private static readonly Canvas FadeCanvas = new();

    public static void Draw(Canvas c, double t)
    {
        double[] raw = Visualizer.Analyze(t);
        double dt = double.IsNaN(_lastT) ? 0.05 : Math.Clamp(t - _lastT, 0, 0.25);
        _lastT = t;
        if (!_started) { _started = true; _rng = new Random(Visualizer.Simulate ? 5 : Environment.TickCount); }
        _time += dt;
        Ear.Update(raw, dt);
        SetText(CurrentText());
        Common(dt);
        PickMode(dt);

        if (_fade < 1 && _prevMode.Length > 0)
        {
            // Changing mode: the new one dissolves in over the old (ordered dither, no flicker).
            var old = FadeCanvas;
            old.Clear();
            Build(_prevMode, 0); Render(old);
            Build(_mode, dt); Render(c);
            _fade = Math.Min(1, _fade + dt / 0.6);
            c.MixFrom(old, 1 - _fade);
        }
        else { Build(_mode, dt); Render(c); }
    }

    private static void PickMode(double dt)
    {
        string want = Modes.Contains(Mode) ? Mode : "auto";
        if (want != "auto")
        {
            if (want != _mode) Switch(want);
            return;
        }
        if (_mode.Length == 0) Switch("spin");
        _modeTimer -= dt;
        bool drop = Ear.Drop && _modeTimer < 18;
        if (_modeTimer <= 0 || drop)
        {
            var others = Modes.Skip(1).Where(m => m != _mode).ToArray();
            Switch(others[_rng.Next(others.Length)]);
            _modeTimer = 28 + 20 * _rng.NextDouble();
        }
    }

    private static void Switch(string m)
    {
        _prevMode = _mode;
        _mode = m;
        _fade = _prevMode.Length == 0 ? 1 : 0;   // the first mode just starts
        _fly = 0; _flyIdx = 0;
    }

    /// <summary>Shared motion: bounce, pump, and the camera wandering between viewpoints.</summary>
    private static void Common(double dt)
    {
        // Bounce: a kick knocks the letters up, a springy pull brings them back (so beats can't stack up).
        if (Ear.Hit) { _hopV = Math.Max(_hopV, 22 + 30 * Ear.Strength); _pump = Math.Max(_pump, 0.06 + 0.08 * Ear.Strength); }
        const double w = 11, zeta = 0.42;
        _hopV += (-w * w * _hop - 2 * zeta * w * _hopV) * dt;
        _hop = Math.Clamp(_hop + _hopV * dt, -2.5, 5);
        _pump *= Math.Exp(-dt / 0.18);

        BassHist[_histI = (_histI + 1) & 63] = _hop;

        // The camera never looks straight at the letters (that would show only their faces and look flat):
        // it circles them on a slow ellipse, from above or below, so their sides always show. When the yaw
        // swings through the middle the pitch is at its steepest. Every so often it cuts to a new shot:
        // the other side (above/below), the other way round, closer in or further out. Music speeds it up.
        if ((_viewTimer -= dt * (1 + Ear.Energy)) <= 0 || Ear.Drop && _viewTimer < 4)
        {
            _viewTimer = 7 + 6 * _rng.NextDouble();
            _shotSign = _rng.NextDouble() < 0.65 ? -_shotSign : _shotSign;
            if (_rng.NextDouble() < 0.4) _orbitDir = -_orbitDir;
            _viewClose = _rng.NextDouble() < 0.4 ? 0.9 : 1;
        }
        _orbitPh += dt * (0.22 + 0.3 * Ear.Energy) * _orbitDir;
        bool line = _mode is "wave" or "orbit";   // a line of letters seen from far to the side would hide itself
        double yawAmp = line ? 0.22 : 0.5, sn = Math.Sin(_orbitPh), cs = Math.Cos(_orbitPh);
        double yawT = yawAmp * sn, pitchT = _shotSign * (0.13 + 0.15 * cs * cs);
        double k = Math.Min(1, dt * 1.2);
        _camYaw += (yawT - _camYaw) * k;
        _camPitch += (pitchT - _camPitch) * k;
        _camDist += (_viewClose * (1 - 0.04 * Ear.BassEnv) - _camDist) * Math.Min(1, dt * 0.8);
        _camRoll = 0.05 * Math.Sin(_time * 0.41) + 0.06 * Ear.MidEnv * Math.Sin(_time * 2.1);
        _cam = Rot(_camYaw, _camPitch, _camRoll);   // camera → world; it orbits the origin at distance Dist
        _cp = Mul(_cam, 0, 0, -Dist * _camDist);
    }

    /// <summary>The hop as it was a moment ago: a bounce travelling along a line of letters.</summary>
    private static double HopAgo(double sec) => BassHist[(_histI - (int)Math.Clamp(sec * 20, 0, 63) + 64) & 63];

    private static void Build(string mode, double dt)
    {
        Objs.Clear();
        switch (mode)
        {
            case "wave": Wave(dt); break;
            case "orbit": Orbit(dt); break;
            case "fly": Fly(dt); break;
            default: Spin(dt); break;
        }
    }

    // ---------------------------------------------------------------- spin

    private static int _spinIdx;
    private static double _spinHold = 3, _flip = -1, _flipDir = 1;
    private static bool _flipX;
    private static string _spinKey = "";

    private static void Spin(double dt)
    {
        if (_spinKey != _textKey) { _spinKey = _textKey; _spinIdx = 0; _flip = 0.5; _spinHold = 3.5; }
        int n = _chunks.Count;

        // Hold a word long enough to read (longer words longer), then flip to the next. A kick can start the flip.
        if (_flip < 0)
        {
            _spinHold -= dt * (0.8 + 0.6 * Ear.Energy);
            bool kick = Ear.Hit && Ear.Strength > 0.5 && _spinHold < 1.2;
            if (_spinHold <= 0 || kick)
            {
                _flip = 0;
                _flipX = _rng.NextDouble() < 0.3;
                _flipDir = _rng.NextDouble() < 0.5 ? 1 : -1;
            }
        }
        double turn = 0;
        if (_flip >= 0)
        {
            double was = _flip;
            _flip += dt / (0.75 - 0.25 * Ear.Energy);
            if (was < 0.5 && _flip >= 0.5 && n > 0) _spinIdx = (_spinIdx + 1) % n;   // edge on: swap words
            if (_flip >= 1)
            {
                _flip = -1;
                var b = _chunks[_spinIdx % n];
                _spinHold = 1.6 + 0.06 * b.W + (n == 1 ? 3 : 0);
            }
            else
            {
                double e = Ease(_flip);
                turn = (e < 0.5 ? e : e - 1) * Math.PI * _flipDir;   // 0 → ±90°, then ∓90° → 0 with the new word
            }
        }

        var blk = _chunks[_spinIdx % n];
        double s = Math.Clamp(Math.Min(MaxW / blk.W, MaxH / blk.H), MinScale, 2.6);
        double sway = 0.08 * Math.Sin(_time * 0.7), nod = 0.05 * Math.Sin(_time * 0.53 + 2);
        s = Math.Max(MinScale * 0.85, s * Fit(new Obj { B = blk, Scale = s * 1.15, Yaw = sway, Pitch = nod }));   // perspective makes the near end bigger; room for the pump
        var o = new Obj
        {
            B = blk, Scale = s * (1 + _pump),
            X = 0, Y = _hop * 0.5, Z = 0,
            Yaw = sway + (_flipX ? 0 : turn),
            Pitch = nod + (_flipX ? turn : 0),
            Roll = 0.04 * Math.Sin(_time * 0.9) + 0.08 * Ear.MidEnv * Math.Sin(_time * 3.1),
        };
        Objs.Add(o);
    }

    // ---------------------------------------------------------------- wave

    private static double _scroll;

    private static void Wave(double dt)
    {
        const double s = 1.25, gap = 40;
        double speed = 22 + 14 * Ear.Energy;   // font pixels per second
        _scroll += speed * dt;
        double loop = _lineW + gap;
        double half = (CX + 30) / s;              // visible half-width, in font pixels, with margin for the camera turning
        double u = _scroll % loop;
        for (int rep = -1; rep <= 2; rep++)
            for (int i = 0; i < _letters.Count; i++)
            {
                var b = _letters[i];
                if (b.W == 0) continue;
                double x = _letterX[i] + b.W / 2.0 + rep * loop - u - half + 10;   // enters from the right
                if (x < -half - 20 || x > half + 20) continue;
                double ph = x * 0.07 - _time * 2.2;
                double screenFrac = (x + half) / (2 * half);
                double hop = HopAgo(screenFrac * 0.6);
                Objs.Add(new Obj
                {
                    B = b, Scale = s * (1 + 0.5 * _pump),
                    X = x * s,
                    Y = (3 + 4 * Ear.Energy) * Math.Sin(ph) + 0.7 * hop,
                    Z = 8 * Math.Cos(ph * 0.7),
                    Yaw = 0.35 * Math.Sin(ph + 1) * (0.4 + Ear.Energy),
                    Pitch = 0.15 * Math.Cos(ph),
                    Roll = -0.12 * Math.Cos(ph) + 0.15 * Ear.TreEnv * Math.Sin(_time * 9 + i),
                });
            }
    }

    // ---------------------------------------------------------------- orbit

    private static double _ring;

    private static void Orbit(double dt)
    {
        const double s = 1.3;
        double gap = 30, len = _lineW + gap;
        double r = Math.Max(len / (2 * Math.PI), 48);
        double per = 2 * Math.PI * r;                           // ring length; short titles get extra space
        _ring += (20 + 14 * Ear.Energy) * dt;
        double pulse = 1 + 0.06 * _pump / 0.18;
        for (int i = 0; i < _letters.Count; i++)
        {
            var b = _letters[i];
            if (b.W == 0) continue;
            double along = _letterX[i] + b.W / 2.0 - (_ring % per);
            double phi = along / r;                               // 0 = nearest the camera, + = to the right
            phi = Math.IEEERemainder(phi + 0.9, 2 * Math.PI);    // the text starts a little left of centre
            if (Math.Cos(phi) < -0.05) continue;                 // the far side would only be mirrored clutter
            double rr = r * pulse;
            double hop = HopAgo(Math.Abs(phi) * 0.15);
            Objs.Add(new Obj
            {
                B = b, Scale = s * pulse,
                X = rr * Math.Sin(phi) * s,
                Y = 0.7 * hop * s,
                Z = (rr - rr * Math.Cos(phi)) * s,               // the ring's front edge at Z = 0
                Yaw = -phi,
                Pitch = 0, Roll = 0,
            });
        }
    }

    // ---------------------------------------------------------------- fly

    private static double _fly;    // 0..1 through the current word's flight
    private static int _flyIdx;
    private static string _flyKey = "";

    private static void Fly(double dt)
    {
        if (_flyKey != _textKey) { _flyKey = _textKey; _flyIdx = 0; _fly = 0; }
        int n = _chunks.Count;
        _fly += dt / (3.4 - 1.0 * Ear.Energy);
        if (_fly >= 1) { _fly -= 1; _flyIdx = (_flyIdx + 1) % n; }
        // Two words in flight: this one, and the next arriving behind it once this one leaves.
        AddFlyer(_chunks[_flyIdx % n], _fly, _flyIdx);
        if (_fly > 0.72) AddFlyer(_chunks[(_flyIdx + 1) % n], _fly - 1, _flyIdx + 1);
    }

    private static void AddFlyer(Block b, double p, int seed)
    {
        // p: -0.28..0 arriving from afar, 0..0.72 easing in and holding, 0.72..1 rushing past.
        double s = Math.Clamp(Math.Min(MaxW / b.W, MaxH / b.H), MinScale, 2.4);
        s = Math.Max(MinScale * 0.85, s * Fit(new Obj { B = b, Scale = s * 1.15 }));
        double side = (seed & 1) == 0 ? 1 : -1;
        double z, spin;
        if (p < 0.3)
        {
            double a = 1 - Ease(Math.Clamp((p + 0.28) / 0.58, 0, 1));    // 1 far .. 0 in place
            z = a * a * 900;
            spin = a * 1.6 * side;
        }
        else if (p < 0.72) { z = 0; spin = 0; }
        else
        {
            double a = (p - 0.72) / 0.28;
            z = -a * a * Focal * 1.1;    // towards (and past) the camera
            spin = -a * 0.5 * side;
        }
        Objs.Add(new Obj
        {
            B = b, Scale = s * (1 + _pump),
            X = spin * 20, Y = _hop * 0.5, Z = z,
            Yaw = spin, Pitch = 0.08 * Math.Sin(_time * 0.6), Roll = spin * 0.3 + 0.06 * Ear.MidEnv * Math.Sin(_time * 3),
        });
    }

    private static double Ease(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    // ---------------------------------------------------------------- drawing

    private static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    // Per pixel: what was hit. 0 nothing, 1 letter face, 2 side, 3 back face.
    private static readonly byte[] Kind = new byte[Canvas.W * Canvas.H];
    private static readonly byte[] Shade = new byte[Canvas.W * Canvas.H];
    private static readonly double[] ZBuf = new double[Canvas.W * Canvas.H];
    private static readonly short[] Who = new short[Canvas.W * Canvas.H];

    /// <summary>Everything is rendered from a camera that sits Dist in front of the subject (at Z = 0), orbiting it.</summary>
    private const double Dist = Focal;

    private static void Render(Canvas c)
    {
        Array.Fill(Kind, (byte)0);
        Array.Fill(ZBuf, double.MaxValue);
        var cam = _cam;
        var cp = _cp;

        for (int oi = 0; oi < Objs.Count; oi++)
        {
            var o = Objs[oi];
            if (o.B.W == 0) continue;
            var r = Rot(o.Yaw, o.Pitch, o.Roll);
            // Ray in camera space: origin 0, direction d. In the object's grid: origin og, direction A·d.
            // local = R^T (cam·p + cp - T) / s
            var a = MulTT(r, cam);   // R^T · cam
            double ox = cp.x - o.X, oy = cp.y - o.Y, oz = cp.z - o.Z;
            var ol = MulT(r, ox, oy, oz);
            double inv = 1 / o.Scale;
            double hw = o.B.W / 2.0, hh = o.B.H / 2.0, hd = Depth / 2;
            // Grid coordinates: gx = X + hw, gy = hh - Y, gz = Z + hd.
            double gox = ol.x * inv + hw, goy = hh - ol.y * inv, goz = ol.z * inv + hd;

            if (!ScreenBox(o, cam, cp, out int bx0, out int by0, out int bx1, out int by1)) continue;
            for (int py = by0; py <= by1; py++)
                for (int px = bx0; px <= bx1; px++)
                {
                    double dx = (px + 0.5 - CX) / Focal, dy = -(py + 0.5 - CY) / Focal, dz = 1;
                    double lx = (a[0] * dx + a[1] * dy + a[2] * dz) * inv;
                    double ly = (a[3] * dx + a[4] * dy + a[5] * dz) * inv;
                    double lz = (a[6] * dx + a[7] * dy + a[8] * dz) * inv;
                    if (!Cast(o.B, gox, goy, goz, lx, -ly, lz, out double th, out int axis, out int sgn)) continue;
                    int i = py * Canvas.W + px;
                    if (th >= ZBuf[i]) continue;
                    ZBuf[i] = th;
                    Who[i] = (short)oi;
                    // Normal in grid space → local → camera, to light it.
                    double nx = axis == 0 ? sgn : 0, ny = axis == 1 ? -sgn : 0, nz = axis == 2 ? sgn : 0;
                    // camera-space normal = cam^T · R · n = A^T · n
                    double cx = a[0] * nx + a[3] * ny + a[6] * nz, cy = a[1] * nx + a[4] * ny + a[7] * nz, cz = a[2] * nx + a[5] * ny + a[8] * nz;
                    bool face = axis == 2;
                    bool front = face && sgn < 0;
                    if (front) { Kind[i] = 1; continue; }
                    if (face) { Kind[i] = 3; Shade[i] = 4; continue; }   // the back of the letters: mirrored, so only faint
                    double light = Math.Max(0, -0.45 * cx + 0.6 * cy - 0.65 * cz) / 1.0;
                    Kind[i] = 2;
                    Shade[i] = (byte)Math.Clamp(3 + light * 9, 3, 12);
                }
        }

        for (int y = 0; y < Canvas.H; y++)
            for (int x = 0; x < Canvas.W; x++)
            {
                int i = y * Canvas.W + x;
                switch (Kind[i])
                {
                    case 1: c.Set(x, y); break;
                    case 2:
                        // Seam: a side pixel next to its own letter's face stays dark, so the face reads as a shape.
                        if (NextToFace(x, y, Who[i])) break;
                        if (Bayer[(y & 3) * 4 + (x & 3)] < Shade[i]) c.Set(x, y);
                        break;
                    case 3:
                        if (Bayer[(y & 3) * 4 + (x & 3)] < Shade[i]) c.Set(x, y);
                        break;
                }
            }
    }

    private static bool NextToFace(int x, int y, short who)
    {
        for (int k = 0; k < 4; k++)
        {
            int xx = x + (k == 0 ? -1 : k == 1 ? 1 : 0), yy = y + (k == 2 ? -1 : k == 3 ? 1 : 0);
            if ((uint)xx >= Canvas.W || (uint)yy >= Canvas.H) continue;
            int j = yy * Canvas.W + xx;
            if (Kind[j] == 1 && Who[j] == who) return true;
        }
        return false;
    }

    /// <summary>
    /// Ray through a block's voxel grid ([0,W]×[0,H]×[0,Depth], each lit pixel a full-depth column).
    /// Returns the ray parameter of the first solid surface, which axis its face is on, and the face's side.
    /// </summary>
    private static bool Cast(Block b, double ox, double oy, double oz, double dx, double dy, double dz,
        out double tHit, out int axis, out int sgn)
    {
        tHit = 0; axis = 0; sgn = 0;
        double t0 = 1e-6, t1 = 1e9;
        int enterAxis = -1;
        if (!Slab(ox, dx, 0, b.W, ref t0, ref t1, 0, ref enterAxis)) return false;
        if (!Slab(oy, dy, 0, b.H, ref t0, ref t1, 1, ref enterAxis)) return false;
        if (!Slab(oz, dz, 0, Depth, ref t0, ref t1, 2, ref enterAxis)) return false;
        if (enterAxis < 0) return false;   // camera inside the block

        double t = t0;
        double px = ox + dx * t, py = oy + dy * t;
        int ix = Math.Clamp((int)Math.Floor(px), 0, b.W - 1), iy = Math.Clamp((int)Math.Floor(py), 0, b.H - 1);
        int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1;
        double tdx = dx != 0 ? Math.Abs(1 / dx) : double.MaxValue, tdy = dy != 0 ? Math.Abs(1 / dy) : double.MaxValue;
        double tmx = dx != 0 ? (ix + (dx > 0 ? 1 : 0) - ox) / dx : double.MaxValue;
        double tmy = dy != 0 ? (iy + (dy > 0 ? 1 : 0) - oy) / dy : double.MaxValue;
        axis = enterAxis;
        for (int guard = 0; guard < 600; guard++)
        {
            if (b.Px[iy * b.W + ix])
            {
                tHit = t;
                sgn = axis == 0 ? -sx : axis == 1 ? -sy : (dz > 0 ? -1 : 1);
                return true;
            }
            if (tmx < tmy)
            {
                t = tmx; if (t > t1) return false;
                ix += sx; tmx += tdx; axis = 0;
                if ((uint)ix >= b.W) return false;
            }
            else
            {
                t = tmy; if (t > t1) return false;
                iy += sy; tmy += tdy; axis = 1;
                if ((uint)iy >= b.H) return false;
            }
        }
        return false;
    }

    private static bool Slab(double o, double d, double lo, double hi, ref double t0, ref double t1, int ax, ref int enter)
    {
        if (Math.Abs(d) < 1e-12) return o >= lo && o <= hi;
        double a = (lo - o) / d, b = (hi - o) / d;
        if (a > b) (a, b) = (b, a);
        if (a > t0) { t0 = a; enter = ax; }
        if (b < t1) t1 = b;
        return t0 <= t1;
    }

    /// <summary>Screen rectangle the block can cover (its 8 corners projected); false if off screen or behind.</summary>
    private static bool ScreenBox(Obj o, double[] cam, (double x, double y, double z) cp, out int x0, out int y0, out int x1, out int y1)
    {
        bool any = Project(o, cam, cp, out bool behind, out double fx0, out double fy0, out double fx1, out double fy1);
        x0 = (int)Math.Floor(fx0); y0 = (int)Math.Floor(fy0); x1 = (int)Math.Ceiling(fx1); y1 = (int)Math.Ceiling(fy1);
        if (!any) return false;
        if (behind) { x0 = 0; y0 = 0; x1 = Canvas.W - 1; y1 = Canvas.H - 1; }
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(Canvas.W - 1, x1); y1 = Math.Min(Canvas.H - 1, y1);
        return x0 <= x1 && y0 <= y1;
    }

    /// <summary>
    /// How much smaller a facing block must be drawn so that, seen from the current camera with perspective,
    /// it stays inside the screen with a small margin (1 = fits already).
    /// </summary>
    private static double Fit(Obj o)
    {
        if (!Project(o, _cam, _cp, out bool behind, out double x0, out double y0, out double x1, out double y1) || behind) return 1;
        double cx = CX, cy = CY, k = 1;
        // Distances from the screen centre to each edge of the box, against the room there is.
        if (x0 < 3) k = Math.Min(k, (cx - 3) / (cx - x0));
        if (x1 > Canvas.W - 4) k = Math.Min(k, (Canvas.W - 4 - cx) / (x1 - cx));
        if (y0 < 2) k = Math.Min(k, (cy - 2) / (cy - y0));
        if (y1 > Canvas.H - 3) k = Math.Min(k, (Canvas.H - 3 - cy) / (y1 - cy));
        return Math.Max(0.3, k);
    }

    private static bool Project(Obj o, double[] cam, (double x, double y, double z) cp, out bool behind, out double x0, out double y0, out double x1, out double y1)
    {
        x0 = double.MaxValue; y0 = double.MaxValue; x1 = double.MinValue; y1 = double.MinValue;
        var r = Rot(o.Yaw, o.Pitch, o.Roll);
        double hw = o.B.W / 2.0 * o.Scale, hh = o.B.H / 2.0 * o.Scale, hd = Depth / 2 * o.Scale;
        behind = false;
        int front = 0;
        for (int k = 0; k < 8; k++)
        {
            double lx = (k & 1) == 0 ? -hw : hw, ly = (k & 2) == 0 ? -hh : hh, lz = (k & 4) == 0 ? -hd : hd;
            double wx = r[0] * lx + r[1] * ly + r[2] * lz + o.X - cp.x;
            double wy = r[3] * lx + r[4] * ly + r[5] * lz + o.Y - cp.y;
            double wz = r[6] * lx + r[7] * ly + r[8] * lz + o.Z - cp.z;
            // camera space = cam^T · (w - cp)
            double cx = cam[0] * wx + cam[3] * wy + cam[6] * wz;
            double cy = cam[1] * wx + cam[4] * wy + cam[7] * wz;
            double cz = cam[2] * wx + cam[5] * wy + cam[8] * wz;
            if (cz < 1) { behind = true; continue; }
            front++;
            double sx = CX + Focal * cx / cz, sy = CY - Focal * cy / cz;
            x0 = Math.Min(x0, sx); x1 = Math.Max(x1, sx);
            y0 = Math.Min(y0, sy); y1 = Math.Max(y1, sy);
        }
        return front > 0;
    }

    // ---------------------------------------------------------------- 3x3 rotations (row-major)

    /// <summary>Yaw about Y, then pitch about X, then roll about Z (applied to the object in that order: R = Ry·Rx·Rz).</summary>
    private static double[] Rot(double yaw, double pitch, double roll)
    {
        double cy = Math.Cos(yaw), sy = Math.Sin(yaw), cp = Math.Cos(pitch), sp = Math.Sin(pitch), cr = Math.Cos(roll), sr = Math.Sin(roll);
        // Ry · Rx · Rz
        return new[]
        {
            cy * cr + sy * sp * sr, -cy * sr + sy * sp * cr, sy * cp,
            cp * sr,                cp * cr,                 -sp,
            -sy * cr + cy * sp * sr, sy * sr + cy * sp * cr, cy * cp,
        };
    }

    private static (double x, double y, double z) Mul(double[] m, double x, double y, double z) =>
        (m[0] * x + m[1] * y + m[2] * z, m[3] * x + m[4] * y + m[5] * z, m[6] * x + m[7] * y + m[8] * z);

    private static (double x, double y, double z) MulT(double[] m, double x, double y, double z) =>
        (m[0] * x + m[3] * y + m[6] * z, m[1] * x + m[4] * y + m[7] * z, m[2] * x + m[5] * y + m[8] * z);

    /// <summary>Aᵀ·B.</summary>
    private static double[] MulTT(double[] a, double[] b)
    {
        var m = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                m[i * 3 + j] = a[0 * 3 + i] * b[0 * 3 + j] + a[1 * 3 + i] * b[1 * 3 + j] + a[2 * 3 + i] * b[2 * 3 + j];
        return m;
    }
}
