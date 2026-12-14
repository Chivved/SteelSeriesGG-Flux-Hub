using System.Globalization;

namespace Ambient;

/// <summary>
/// Draws the utility screens: system monitor, network monitor, focus timer, weather and world clock.
/// Their data comes from SystemStats, NetStats, FocusTimer and Weather; each screen asks for it only
/// while it is showing, so a screen you don't use costs nothing.
/// </summary>
public sealed class UtilityScreens : IDisposable
{
    public static readonly string[] Names = { "system", "network", "focus", "weather", "worldclock", "sonar", "battery" };

    public static bool IsKnown(string name) => Names.Contains(name);

    private const int H = Canvas.H;
    /// <summary>Width to draw in: the whole screen, or less while status icons take the right edge.</summary>
    private int W = Canvas.W;
    private readonly Canvas _c = new();
    private Config _cfg = new();
    private PixelFont _s = null!, _sb = null!, _p = null!, _m = null!, _big = null!;
    public FocusTimer Timer { get; } = new();

    /// <summary>Preview: fixed made-up readings instead of real ones.</summary>
    public static bool Fake;

    public UtilityScreens(Config cfg) => Configure(cfg);

    public void Configure(Config cfg)
    {
        // The new fonts first (PixelFont falls back if one can't be made), then swap: never left with disposed ones.
        var s = new PixelFont(cfg.Font, 9, false);
        var sb = new PixelFont(cfg.Font, 9, true);
        var p = new PixelFont(cfg.Font, 11, true);
        var m = new PixelFont(cfg.Font, 13, true);
        var big = new PixelFont(cfg.Font, 22, true);
        Dispose();
        _cfg = cfg;
        (_s, _sb, _p, _m, _big) = (s, sb, p, m, big);
        Timer.Configure(cfg);
    }

    public byte[] Render(string name, DateTimeOffset now, long nowMs, int width = Canvas.W)
    {
        _c.Clear();
        W = Math.Clamp(width, 64, Canvas.W);
        switch (name)
        {
            case "system": DrawSystem(nowMs); break;
            case "network": DrawNetwork(nowMs); break;
            case "focus": DrawFocus(now.UtcDateTime, nowMs); break;
            case "weather": DrawWeather(now, nowMs); break;
            case "worldclock": DrawWorldClock(now); break;
            case "sonar": DrawSonar(nowMs); break;
            case "battery": DrawBattery(nowMs); break;
        }
        return _c.Pack();
    }

    /// <summary>The timer's end-of-phase alert: big word, flashing inverted.</summary>
    public byte[] RenderAlert(long nowMs)
    {
        _c.Clear();
        W = Canvas.W;
        bool inverted = nowMs / 400 % 2 == 0;
        if (inverted) _c.Fill(0, 0, W, H);
        var s = _m.Fit(Timer.AlertText, W - 8);
        int x = (W - s.W) / 2, y = (H - s.H) / 2;
        if (inverted) Erase(s, x, y); else _c.Blit(s, x, y);
        return _c.Pack();
    }

    // ================= system monitor =================

    private void DrawSystem(long nowMs)
    {
        var r = Fake ? FakeSystem() : SystemStats.Get(nowMs);
        var slots = new[] { _cfg.SystemSlot1, _cfg.SystemSlot2, _cfg.SystemSlot3, _cfg.SystemSlot4 }.Where(s => s != "none").ToArray();
        if (slots.Length == 0) slots = new[] { "cpu" };
        if (r is null) { Centered(_s, "Reading sensors…"); return; }

        if (_cfg.SystemLayout == "graphs") SystemGraphs(r, slots);
        else SystemBars(r, slots);
    }

    private (string label, double frac, string value, string extra) Metric(SystemStats.Reading r, string slot)
    {
        bool temps = _cfg.SystemShowTemps;
        return slot switch
        {
            "cpu" => ("CPU", r.Cpu / 100, $"{r.Cpu:F0}%", temps && r.CpuTemp is double ct ? Deg(ct) : ""),
            "gpu" => ("GPU", r.Gpu / 100, $"{r.Gpu:F0}%", temps && r.GpuTemp is double gt ? Deg(gt) : ""),
            "ram" => ("RAM", r.RamTotalGb > 0 ? r.RamUsedGb / r.RamTotalGb : 0, Mem(r.RamUsedGb, r.RamTotalGb), ""),
            "vram" => ("VRAM", r.VramTotalGb > 0 ? r.VramUsedGb / r.VramTotalGb : 0, Mem(r.VramUsedGb, r.VramTotalGb), ""),
            "fps" => ("FPS", r.Fps is double f ? Math.Min(1, f / 165) : 0, r.Fps is double fps ? $"{fps:F0}" : "--", ""),
            _ => ("", 0, "", ""),
        };
    }

    private string Mem(double used, double total) =>
        _cfg.SystemMemoryUnit == "gb" ? $"{used:F1}G" : $"{(total > 0 ? used / total * 100 : 0):F0}%";

    /// <summary>One row per stat: name, a bar, the number and (CPU/GPU) the temperature.</summary>
    private void SystemBars(SystemStats.Reading r, string[] slots)
    {
        int rowH = H / slots.Length;
        // Column positions from the widest texts, so bars line up.
        int labelW = slots.Max(s => _sb.Get(Metric(r, s).label).W) + 4;
        int valueW = _s.Get("100%").W + 2;
        int extraW = slots.Any(s => Metric(r, s).extra != "") ? _s.Get("100°").W + 3 : 0;
        int barX = labelW, barW = W - labelW - valueW - extraW - 3;
        for (int i = 0; i < slots.Length; i++)
        {
            var (label, frac, value, extra) = Metric(r, slots[i]);
            int y = i * rowH, ty = y + (rowH - _s.Height) / 2;
            _c.Blit(_sb.Get(label), 0, ty);
            int bh = Math.Clamp(rowH - 4, 3, 7), by = y + (rowH - bh) / 2;
            Bar(barX, by, barW, bh, frac);
            var vs = _s.Get(value);
            _c.Blit(vs, barX + barW + 3 + valueW - vs.W, ty);
            if (extra != "") { var es = _s.Get(extra); _c.Blit(es, W - es.W, ty); }
        }
    }

    /// <summary>Tiles: name and number on top, the last minute as a graph below.</summary>
    private void SystemGraphs(SystemStats.Reading r, string[] slots)
    {
        int n = slots.Length, cols = n == 1 ? 1 : 2, rows = n <= 2 ? 1 : 2;
        int tw = W / cols, th = H / rows;
        for (int i = 0; i < n; i++)
        {
            int tx = i % cols * tw, ty = i / cols * th;
            var (label, _, value, extra) = Metric(r, slots[i]);
            _c.Blit(_sb.Get(label), tx + 1, ty);
            string right = extra != "" ? value + " " + extra : value;
            var rs = _s.Get(right);
            _c.Blit(rs, tx + tw - rs.W - 2, ty);
            int gy = ty + _s.Height + 1, gh = th - _s.Height - 2;
            var hist = SystemStats.HistoryOf(slots[i]);
            if (slots[i] == "fps") { double mx = Math.Max(30, hist.Max()); for (int k = 0; k < hist.Length; k++) hist[k] /= mx; }
            if (Fake) hist = FakeHistory(i, hist.Length);
            Graph(tx + 1, gy, tw - 3, gh, hist, 1, filled: true);
        }
        if (cols == 2) for (int y = 0; y < H; y += 2) _c.Set(tw - 1, y);
        if (rows == 2) for (int x = 0; x < W; x += 2) _c.Set(x, th - 1);
    }

    // ================= network monitor =================

    private void DrawNetwork(long nowMs)
    {
        var r = Fake ? new NetStats.Reading(5.2e6, 0.42e6, 23, "Ethernet", 0, 0) : NetStats.Get(nowMs, _cfg);
        if (r is null) { Centered(_s, "Reading network…"); return; }
        if (r.Adapter == "") { Centered(_s, "No network"); return; }
        var (down, up) = Fake ? (FakeHistory(0, NetStats.History).Select(v => v * 6e6).ToArray(), FakeHistory(3, NetStats.History).Select(v => v * 0.8e6).ToArray()) : NetStats.HistoryOf();

        if (_cfg.NetworkLayout == "downloads") { NetworkDownloads(r); return; }
        if (_cfg.NetworkLayout == "numbers")
        {
            // Two big lines (down, up) and a small one with the ping and the adapter.
            int lh = _m.Height + 3;
            for (int i = 0; i < 2; i++)
            {
                double v = i == 0 ? r.DownBps : r.UpBps;
                int y = 1 + i * lh;
                Arrow(0, y + (_m.Height - 7) / 2, down: i == 0);
                var num = _m.Get(SpeedNumber(v, v, v));
                _c.Blit(num, 10, y);
                _c.Blit(_s.Get(SpeedUnit(v)), 13 + num.W, y + _m.Height - _s.Height);
            }
            string info = (r.PingMs is double pm ? $"ping {pm:F0} ms" : _cfg.NetworkShowPing ? "ping --" : "");
            var adapterS = _s.Fit(r.Adapter, W - (info == "" ? 0 : _s.Get(info).W + 6));
            if (info != "") _c.Blit(_s.Get(info), 0, H - _s.Height);
            _c.Blit(adapterS, W - adapterS.W, H - _s.Height);
            return;
        }

        // Top line: down arrow + speed, up arrow + speed, the unit once, ping on the right.
        Arrow(0, 1, down: true);
        var ds = _sb.Get(SpeedNumber(r.DownBps, r.DownBps, r.UpBps));
        _c.Blit(ds, 8, 0);
        int x = 8 + ds.W + 6;
        Arrow(x, 1, down: false);
        var us = _s.Get(SpeedNumber(r.UpBps, r.DownBps, r.UpBps));
        _c.Blit(us, x + 8, 0);
        x += 8 + us.W + 4;
        var unitS = _s.Get(SpeedUnit(Math.Max(r.DownBps, r.UpBps)));
        _c.Blit(unitS, x, 0);
        x += unitS.W;
        string ping = r.PingMs is double p ? $"{p:F0}ms" : _cfg.NetworkShowPing ? "--ms" : "";
        var ps = _s.Get(ping);
        if (ping != "" && x + 4 + ps.W <= W) _c.Blit(ps, W - ps.W, 0);

        // Graph: download filled, upload as a line, both on one scale (the busiest second shown).
        int gy = _s.Height + 3, gh = H - gy;
        double max = Math.Max(Math.Max(down.Max(), up.Max()), _cfg.NetworkUnit == "bits" ? 1e6 / 8 : 1e6);
        Graph(0, gy, W, gh, down, max, filled: true);
        GraphLine(0, gy, W, gh, up, max);
    }

    /// <summary>The speed in the unit picked in the settings: always Mb/s or MB/s, so the unit never changes under you.</summary>
    private string SpeedNumber(double bps, double a, double b)
    {
        double m = (_cfg.NetworkUnit == "bits" ? bps * 8 : bps) / 1e6;
        return m >= 100 ? m.ToString("F0") : m >= 10 ? m.ToString("F1") : m.ToString("F2");
    }

    private string SpeedUnit(double bps) => _cfg.NetworkUnit == "bits" ? "Mb/s" : "MB/s";

    private void Arrow(int x, int y, bool down)
    {
        // A 7-wide arrow: shaft 3 px, head 7 px.
        for (int i = 0; i < 4; i++)
        {
            int yy = down ? y + 3 + i : y + 3 - i;
            _c.Fill(x + i, yy, 7 - 2 * i, 1);
        }
        int sy = down ? y : y + 4;
        _c.Fill(x + 2, sy, 3, 3);
    }

    // ================= download tracker (network screen layout) =================

    private void NetworkDownloads(NetStats.Reading r)
    {
        var d = Fake ? new NetStats.Download(true, 2.84e9, 61, 46.5e6, 58.2e6, DateTime.Now) : NetStats.CurrentDownload();
        int lh = _s.Height + 1;
        if (d is null)
        {
            // Nothing yet: say so, with the live speed and what came in so far.
            var t = _sb.Fit("No downloads yet", W);
            _c.Blit(t, (W - t.W) / 2, 2);
            var live = _s.Get($"{SpeedNumber(r.DownBps, 0, 0)} {SpeedUnit(0)}");
            Arrow((W - live.W - 9) / 2, 2 + lh + 4, down: true);
            _c.Blit(live, (W - live.W - 9) / 2 + 9, 2 + lh + 3);
            var tot = _s.Fit("Total " + Bytes(r.TotalDown), W);
            _c.Blit(tot, (W - tot.W) / 2, H - tot.H);
            return;
        }

        // Top: what this is, and how long it has run (or when it ended).
        string head = d.Active ? "Downloading" : "Last download";
        string when = d.Active ? Duration(d.Seconds) : d.EndedAt.ToString(Use24h ? "H:mm" : "h:mm tt", CultureInfo.CurrentCulture);
        var ws = _s.Get(when);
        _c.Blit(_sb.Fit(head, W - ws.W - 4), 0, 0);
        _c.Blit(ws, W - ws.W, 0);

        // Middle: how much, big; the speed now (active) or how long it took (finished) beside it.
        var big = _m.Get(Bytes(d.Bytes));
        int y = lh + 1;
        _c.Blit(big, 0, y);
        string side = d.Active ? $"{SpeedNumber(r.DownBps, 0, 0)} {SpeedUnit(0)}" : "in " + Duration(d.Seconds);
        var ss = _s.Fit(side, W - big.W - 4);
        _c.Blit(ss, W - ss.W, y + big.H - ss.H);
        if (d.Active) Arrow(W - ss.W - 9, y + big.H - ss.H + 1, down: true);

        // Bottom: average and peak speed.
        string avg = $"avg {SpeedNumber(d.AvgBps, 0, 0)}", peak = $"peak {SpeedNumber(d.PeakBps, 0, 0)} {SpeedUnit(0)}";
        var ps = _s.Get(peak);
        _c.Blit(_s.Fit(avg, W - ps.W - 4), 0, H - _s.Height);
        if (ps.W <= W) _c.Blit(ps, W - ps.W, H - _s.Height);

        // Active: a moving dotted line under the top row so it reads as "in progress".
        if (d.Active)
        {
            int off = (int)(Environment.TickCount64 / 120 % 4);
            for (int x = off; x < W; x += 4) _c.Set(x, lh);
        }
    }

    private static string Bytes(double b)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int u = 0;
        while (b >= 1000 && u < units.Length - 1) { b /= 1000; u++; }
        return (u == 0 ? b.ToString("F0") : b >= 100 ? b.ToString("F0") : b >= 10 ? b.ToString("F1") : b.ToString("F2")) + " " + units[u];
    }

    private static string Duration(double secs)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, secs));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ================= Sonar mixer =================

    private void DrawSonar(long nowMs)
    {
        var (r, error) = Fake ? (FakeSonar(), null) : Sonar.Get(nowMs, _cfg.SonarStreamerMix);
        if (r is null) { Centered(_s, error ?? "Looking for Sonar…"); return; }
        var wanted = new Dictionary<string, bool>
        {
            ["master"] = _cfg.SonarShowMaster, ["game"] = _cfg.SonarShowGame, ["chatRender"] = _cfg.SonarShowChat,
            ["media"] = _cfg.SonarShowMedia, ["aux"] = _cfg.SonarShowAux, ["chatCapture"] = _cfg.SonarShowMic,
        };
        var chans = r.Channels.Where(c => wanted.TryGetValue(c.Key, out bool on) && on).ToArray();
        bool mix = _cfg.SonarShowChatMix && r.ChatMix is not null;
        if (chans.Length == 0 && !mix) { Centered(_s, "Pick channels in Flux"); return; }

        int mixH = mix ? 7 : 0;
        int area = H - mixH;
        if (chans.Length > 0)
        {
            int n = chans.Length, cw = W / n;
            int hb = _sb.Height + 2;                               // name, in a box when muted
            // The volume, as large as fits: a number is never cut short.
            var pf = hb + _p.Height + 7 <= area && _p.Get("100%").W <= cw - 2 ? _p : _sb.Get("100%").W <= cw - 2 ? _sb : _s;
            int barH = Math.Clamp(area - hb - pf.Height - 4, 3, 6);
            int py = hb + Math.Max(0, (area - hb - pf.Height - barH - 2) / 2);
            int by = Math.Min(area - barH - (mix ? 1 : 0), py + pf.Height + 2);
            for (int i = 0; i < n; i++)
            {
                var ch = chans[i];
                int x = i * cw;
                var name = ChannelName(ch.Label, cw - 3);
                int nx = x + (cw - name.W) / 2;
                if (ch.Muted)
                {
                    // Muted: the name turns into a lit tag, and the bar into a crossed-out outline.
                    _c.Fill(x + 1, 0, cw - 2, hb);
                    Erase(name, nx, 1);
                }
                else _c.Blit(name, nx, 1);

                var pct = pf.Fit($"{ch.Volume}%", cw - 2);
                _c.Blit(pct, x + (cw - pct.W) / 2, py);

                int bx = x + 2, bw = cw - 4;
                if (ch.Muted)
                {
                    _c.Fill(bx, by, bw, 1); _c.Fill(bx, by + barH - 1, bw, 1); _c.Fill(bx, by, 1, barH); _c.Fill(bx + bw - 1, by, 1, barH);
                    for (int k = 0; k < bw; k += 3) _c.Line(bx + k, by + barH - 1, Math.Min(bx + bw - 1, bx + k + barH - 1), by);
                }
                else
                {
                    int fill = (int)Math.Round(bw * ch.Volume / 100.0);
                    _c.Fill(bx, by, fill, barH);
                    for (int k = bx + fill; k < bx + bw; k += 2) _c.Set(k, by + barH - 1); // dotted rest of the track
                }
                if (i > 0) for (int y = 0; y < area - 1; y += 2) _c.Set(x, y);   // column divider
            }
        }

        if (mix)
        {
            // ChatMix: game on the left, chat on the right, like Sonar's own slider.
            int y = H - 5;
            Mini(GameGlyph, 0, y);
            Mini(ChatGlyph, W - 5, y);
            int tx0 = 8, tx1 = W - 9, mid = (tx0 + tx1) / 2;
            for (int x = tx0; x <= tx1; x += 2) _c.Set(x, y + 2);
            _c.Set(mid, y + 1); _c.Set(mid, y + 3);
            double bal = Math.Clamp(r.ChatMix ?? 0, -1, 1);
            int kx = (int)Math.Round(mid + bal * (tx1 - tx0) / 2.0);
            if (r.ChatMixOn) _c.Fill(kx - 1, y, 3, 5);
            else { _c.Fill(kx - 1, y, 3, 1); _c.Fill(kx - 1, y + 4, 3, 1); _c.Set(kx - 1, y + 2); _c.Set(kx + 1, y + 2); }
        }
    }

    /// <summary>The channel's name in the boldest form that fits: GAME, then thinner, then "Game", then cut short.</summary>
    private Strip ChannelName(string label, int maxW)
    {
        if (_sb.Get(label).W <= maxW) return _sb.Get(label);
        if (_s.Get(label).W <= maxW) return _s.Get(label);
        string title = label[..1] + label[1..].ToLowerInvariant();
        return _s.Get(title).W <= maxW ? _s.Get(title) : _s.Fit(title, maxW);
    }

    private static readonly string[] GameGlyph = { ".###.", "#....", "#.###", "#...#", ".###." };
    private static readonly string[] ChatGlyph = { ".###.", "#....", "#....", "#....", ".###." };

    private void Mini(string[] rows, int x, int y)
    {
        for (int yy = 0; yy < rows.Length; yy++)
            for (int xx = 0; xx < rows[yy].Length; xx++)
                if (rows[yy][xx] == '#') _c.Set(x + xx, y + yy);
    }

    private static Sonar.Reading FakeSonar() => new(false, new[]
    {
        new Sonar.Channel("game", "GAME", 58, false), new Sonar.Channel("chatRender", "CHAT", 100, false),
        new Sonar.Channel("media", "MEDIA", 24, true), new Sonar.Channel("chatCapture", "MIC", 100, false),
    }, -0.2, true);

    // ================= battery =================

    private void DrawBattery(long nowMs)
    {
        var all = Fake
            ? new[] { new Battery.Device("Arctis Nova 7", 75, false, true), new Battery.Device("Aerox 3 Wireless", 32, true, true), new Battery.Device("Xbox Controller", null, false, false) }
            : Battery.Get(nowMs);
        if (all is null) { Centered(_s, "Reading batteries…"); return; }
        var picks = (_cfg.BatteryDevices ?? Array.Empty<BatteryPick>()).Select(b => b.Device).ToArray();
        var list = all.Where(d => (picks.Length == 0 || picks.Contains(d.Name, StringComparer.OrdinalIgnoreCase))
                                 && (_cfg.BatteryShowOff || d.Connected))
                      // In the order they were picked; otherwise as found.
                      .OrderBy(d => picks.Length == 0 ? 0 : Array.FindIndex(picks, p => p.Equals(d.Name, StringComparison.OrdinalIgnoreCase)))
                      .ToArray();
        if (list.Length == 0) { Centered(_s, picks.Length == 0 ? "No batteries found" : "Picked devices not found"); return; }

        if (list.Length == 1)
        {
            // One device: name on top, a large battery and number.
            var d = list[0];
            _c.Blit(_sb.Fit(d.Name, W), 0, 0);
            int by = _s.Height + 4;
            BatteryIcon(0, by + 2, 34, 18, d);
            string text = !d.Connected ? "Off" : d.Percent is int p ? $"{p}%" : "--";
            var big = _m.Fit(text, W - 42);
            _c.Blit(big, 42, by + (H - by - big.H) / 2);
            return;
        }

        // Several: one row each, three at a time (taking turns when there are more).
        const int perPage = 3;
        int pages = (list.Length + perPage - 1) / perPage;
        int page = (int)(nowMs / 5000 % pages);
        var rows = list.Skip(page * perPage).Take(perPage).ToArray();
        int rowH = H / perPage;
        var pctW = _s.Get("100%").W;
        for (int i = 0; i < rows.Length; i++)
        {
            var d = rows[i];
            int y = i * rowH, ty = y + (rowH - _s.Height) / 2;
            string text = !d.Connected ? "off" : d.Percent is int p ? $"{p}%" : "--";
            var ts = _s.Get(text);
            _c.Blit(ts, W - ts.W, ty);
            int ix = W - pctW - 22;
            BatteryIcon(ix, y + (rowH - 9) / 2, 18, 9, d);
            _c.Blit(_sb.Fit(d.Name, ix - 3), 0, ty);
        }
    }

    /// <summary>A battery outline with a nub, filled to the level; a lightning bolt while charging; empty and dotted when off.</summary>
    private void BatteryIcon(int x, int y, int w, int h, Battery.Device d)
    {
        int bw = w - 2;
        int nubH = Math.Max(3, h / 3);
        if (!d.Connected)
        {
            for (int k = 0; k < bw; k += 2) { _c.Set(x + k, y); _c.Set(x + k, y + h - 1); }
            for (int k = 0; k < h; k += 2) { _c.Set(x, y + k); _c.Set(x + bw - 1, y + k); }
            return;
        }
        _c.Fill(x, y, bw, 1); _c.Fill(x, y + h - 1, bw, 1); _c.Fill(x, y, 1, h); _c.Fill(x + bw - 1, y, 1, h);
        _c.Fill(x + bw, y + (h - nubH) / 2, 2, nubH);
        int inner = bw - 4;
        int fill = d.Percent is int p ? (int)Math.Round(inner * Math.Clamp(p, 0, 100) / 100.0) : 0;
        _c.Fill(x + 2, y + 2, fill, h - 4);
        if (d.Charging)
        {
            // A lightning bolt in the middle, cut out of the fill (or drawn on the empty part) so it shows either way.
            string[] bolt = { "..##", ".##.", "####", ".##.", "##.." };
            int k = h >= 14 ? 2 : 1;
            int ox = x + (bw - 4 * k) / 2, oy = y + (h - 5 * k) / 2;
            for (int by = 0; by < 5 * k; by++)
                for (int bx = 0; bx < 4 * k; bx++)
                    if (bolt[by / k][bx / k] == '#')
                    {
                        int px = ox + bx, py = oy + by;
                        if (px - x - 2 < fill) _c.Unset(px, py); else _c.Set(px, py);
                    }
        }
    }

    // ================= focus timer =================

    private void DrawFocus(DateTime now, long nowMs)
    {
        var t = Timer;
        bool running = t.Running;
        TimeSpan shown = t.Mode == "stopwatch" ? t.Elapsed(now) : t.Remaining(now);

        // Top line: phase on the left; Pomodoro session dots or a hint on the right.
        var phase = _sb.Get(t.PhaseLabel);
        _c.Blit(phase, 0, 0);
        if (!running && t.Started && t.Mode != "stopwatch") _c.Blit(_s.Get("Paused"), phase.W + 6, 0);
        if (t.Mode == "pomodoro")
        {
            int n = _cfg.PomodoroSessions;
            for (int i = 0; i < n; i++)
            {
                int dx = W - (n - i) * 7, dy = 2;
                bool done = i < t.WorkDone;
                if (done) _c.Fill(dx, dy, 5, 5);
                else { _c.Fill(dx, dy, 5, 1); _c.Fill(dx, dy + 4, 5, 1); _c.Fill(dx, dy, 1, 5); _c.Fill(dx + 4, dy, 1, 5); }
            }
        }

        // The time, big. While paused it blinks (like the track time does).
        string text = Fmt(shown, t.Mode == "stopwatch");
        var big = _big.Get(text);
        int y = _s.Height + 2;
        bool blinkOff = !running && t.Started && nowMs / 500 % 2 == 1;
        if (!blinkOff) _c.Blit(big, (W - big.W) / 2, y);
        if (t.Mode == "stopwatch" && shown.TotalHours < 1)
        {
            var tenth = _s.Get("." + (int)(shown.TotalMilliseconds / 100 % 10));
            _c.Blit(tenth, (W + big.W) / 2 + 1, y + big.H - tenth.H);
        }

        // Not started yet.
        if (!t.Started)
        {
            var hint = _s.Get("Ready");
            _c.Blit(hint, (W - hint.W) / 2, H - hint.H);
            return;
        }

        // Progress of this phase along the bottom.
        if (t.Mode != "stopwatch" && t.Length > TimeSpan.Zero)
        {
            double frac = Math.Clamp(t.Elapsed(now) / t.Length, 0, 1);
            int fill = (int)Math.Round(W * frac);
            for (int x = fill; x < W; x += 2) _c.Set(x, H - 1);
            _c.Fill(0, H - 2, fill, 2);
        }
        else if (!running)
        {
            var ps = _s.Get("Paused");
            _c.Blit(ps, (W - ps.W) / 2, H - ps.H);
        }
    }

    private static string Fmt(TimeSpan t, bool stopwatch)
    {
        // Countdowns round up (shows 0:01 until it really ends); the stopwatch counts whole seconds.
        long secs = stopwatch ? (long)t.TotalSeconds : (long)Math.Ceiling(t.TotalSeconds - 0.0005);
        long h = secs / 3600, m = secs / 60 % 60, s = secs % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    // ================= weather =================

    private void DrawWeather(DateTimeOffset now, long nowMs)
    {
        var (r, error) = Fake ? (Weather.Sample(_cfg.UseFahrenheit), null) : Weather.Get(_cfg);
        if (r is null) { Centered(_s, error ?? "Loading…"); return; }

        string view = _cfg.WeatherView;
        if (view == "cycle")
        {
            string[] views = { "now", "hours", "days" };
            view = views[(int)(now.ToUnixTimeMilliseconds() / 1000 / _cfg.WeatherCycleSeconds % views.Length)];
        }
        switch (view)
        {
            case "hours": WeatherHours(r, now.LocalDateTime); break;
            case "days": WeatherDays(r); break;
            default: WeatherNow(r, now); break;
        }
    }

    private void WeatherNow(Weather.Report r, DateTimeOffset now)
    {
        WeatherIcon(Weather.Kind(r.Code), r.IsDay, 0, 4, 32);
        var temp = _big.Get($"{Math.Round(r.Temp):F0}°");
        _c.Blit(temp, 35, (H - temp.H) / 2);
        int x = 37 + temp.W + 3, w = W - x;
        var today = r.Days.FirstOrDefault();
        // The last line takes turns: high/low, feels like, wind, humidity.
        string[] extra =
        {
            today is null ? "" : $"{Math.Round(today.Max):F0}° / {Math.Round(today.Min):F0}°",
            $"Feels {Math.Round(r.Feels):F0}°",
            $"Wind {Math.Round(r.Wind):F0} {r.WindUnit}",
            $"Humidity {r.Humidity}%",
        };
        string[] lines =
        {
            r.Place != "" ? r.Place : Weather.Words(r.Code),
            r.Place != "" ? Weather.Words(r.Code) : extra[1],
            extra[(int)(now.ToUnixTimeMilliseconds() / 3000 % extra.Length)],
        };
        int lh = _s.Height + 2, y = (H - lh * 3 + 2) / 2;
        for (int i = 0; i < 3; i++, y += lh) _c.Blit((i == 0 ? _sb : _s).Fit(lines[i], w), x, y);
    }

    private void WeatherHours(Weather.Report r, DateTime now)
    {
        // Next hours, every 3 hours from now: time, icon, temperature.
        var hours = r.Hours.Where((h, i) => i % 3 == 0).Take(5).ToArray(); // the forecast starts at this hour, in the place's own time
        Columns(hours.Length, i =>
        {
            var h = hours[i];
            string label = i == 0 ? "Now" : h.Time.ToString(Use24h ? "HH" : "htt", CultureInfo.InvariantCulture).ToLowerInvariant();
            return (label, Weather.Kind(h.Code), h.Day, $"{Math.Round(h.Temp):F0}°");
        });
    }

    private void WeatherDays(Weather.Report r)
    {
        var days = r.Days.Take(5).ToArray();
        Columns(days.Length, i =>
        {
            var d = days[i];
            string label = i == 0 ? "Today" : d.Date.ToString("ddd", CultureInfo.CurrentCulture);
            return (label, Weather.Kind(d.Code), true, $"{Math.Round(d.Max):F0}/{Math.Round(d.Min):F0}");
        });
    }

    private void Columns(int n, Func<int, (string label, Weather.Sky sky, bool day, string value)> item)
    {
        if (n == 0) return;
        int cw = W / n;
        for (int i = 0; i < n; i++)
        {
            var (label, sky, day, value) = item(i);
            int cx = i * cw + cw / 2;
            var ls = _s.Fit(label, cw - 1);
            _c.Blit(ls, cx - ls.W / 2, 0);
            WeatherIcon(sky, day, cx - 8, _s.Height + 1, 16);
            var vs = _s.Fit(value, cw - 1);
            _c.Blit(vs, cx - vs.W / 2, H - vs.H);
        }
    }

    /// <summary>A weather picture in a size x size box: sun/moon, cloud, rain, snow, lightning, fog.</summary>
    private void WeatherIcon(Weather.Sky sky, bool day, int x, int y, int size)
    {
        double k = size / 32.0;
        int P(double v) => (int)Math.Round(v * k);
        bool cloud = sky is not Weather.Sky.Clear;
        bool small = sky is Weather.Sky.Partly;

        // Sun (or moon) behind/without the cloud.
        if (sky is Weather.Sky.Clear or Weather.Sky.Partly)
        {
            double cx = x + P(small ? 11 : 16), cy = y + P(small ? 10 : 16), rr = P(small ? 6 : 8);
            if (day)
            {
                Disc(cx, cy, rr, true);
                for (int a = 0; a < 8; a++)
                {
                    double ang = a * Math.PI / 4;
                    double r0 = rr + P(3), r1 = rr + P(6);
                    _c.Line((int)(cx + Math.Cos(ang) * r0), (int)(cy + Math.Sin(ang) * r0), (int)(cx + Math.Cos(ang) * r1), (int)(cy + Math.Sin(ang) * r1));
                }
            }
            else
            {
                Disc(cx, cy, rr + P(2), true);
                DiscErase(cx + P(5), cy - P(3), rr + P(1));
            }
        }
        if (!cloud) return;

        // Cloud: three bumps on a flat base; outlined (filled black inside) so it sits in front of the sun.
        double by = y + P(sky is Weather.Sky.Partly or Weather.Sky.Cloudy or Weather.Sky.Fog ? 22 : 17);
        double left = x + P(small ? 9 : 4), right = x + P(small ? 30 : 28);
        var bumps = new[] { (left + P(5), by - P(4), P(5.0)), ((left + right) / 2, by - P(8), P(7.5)), (right - P(5), by - P(4), P(5.0)) };
        double baseTop = by - P(4);
        bool In(double px, double py, double g)
        {
            foreach (var (bx, bcy, br) in bumps)
                if ((px - bx) * (px - bx) + (py - bcy) * (py - bcy) <= (br + g) * (br + g)) return true;
            return px >= left - g && px <= right + g && py >= baseTop - g && py <= by + g;
        }
        // 1 px outline; the inside is cleared, so the cloud sits in front of the sun.
        for (int yy = y - 2; yy <= y + size; yy++)
            for (int xx = x - 2; xx <= x + size + 2; xx++)
                if (In(xx, yy, 0)) _c.Unset(xx, yy);
                else if (In(xx, yy, 1.2)) _c.Set(xx, yy);
        if (sky is Weather.Sky.Cloudy)  // overcast: a second cloud peeking out behind
            for (int xx = (int)right - P(2); xx <= right + P(3); xx++) _c.Set(xx, (int)(by - P(9)));

        // What falls from it.
        int fy = (int)by + 3;
        switch (sky)
        {
            case Weather.Sky.Drizzle:
                for (int i = 0; i < 3; i++) _c.Set(x + P(9 + i * 7), fy + P(i % 2 * 3) + 1);
                break;
            case Weather.Sky.Rain:
                for (int i = 0; i < 4; i++) { int rx = x + P(7 + i * 6); _c.Line(rx, fy + P(i % 2 * 3), rx - P(2), fy + P(i % 2 * 3) + P(5)); }
                break;
            case Weather.Sky.Snow:
                for (int i = 0; i < 3; i++) { int sx = x + P(9 + i * 7), sy = fy + P(i % 2 * 4) + 1; _c.Set(sx, sy); _c.Set(sx - 1, sy); _c.Set(sx + 1, sy); _c.Set(sx, sy - 1); _c.Set(sx, sy + 1); }
                break;
            case Weather.Sky.Storm:
                int lx = x + P(17);
                _c.Line(lx, fy - 1, lx - P(4), fy + P(5)); _c.Line(lx - P(4), fy + P(5), lx + P(1), fy + P(5)); _c.Line(lx + P(1), fy + P(5), lx - P(3), fy + P(11));
                break;
            case Weather.Sky.Fog:
                for (int i = 0; i < 2; i++) for (int xx = x + P(4) + i * 2; xx < x + P(28); xx += 1) if ((xx / 3 + i) % 3 != 0) _c.Set(xx, (int)by + 3 + i * 3);
                break;
        }
    }

    private void Disc(double cx, double cy, double r, bool on)
    {
        for (int yy = (int)(cy - r - 1); yy <= cy + r + 1; yy++)
            for (int xx = (int)(cx - r - 1); xx <= cx + r + 1; xx++)
                if ((xx - cx) * (xx - cx) + (yy - cy) * (yy - cy) <= r * r) { if (on) _c.Set(xx, yy); else _c.Unset(xx, yy); }
    }

    private void DiscErase(double cx, double cy, double r) => Disc(cx, cy, r, false);

    // ================= world clock =================

    private void DrawWorldClock(DateTimeOffset now)
    {
        var zones = (_cfg.WorldClocks ?? Array.Empty<WorldClock>()).Take(3).ToArray();
        if (zones.Length == 0) { Centered(_s, "Add places in Flux"); return; }
        var localDate = now.LocalDateTime.Date;

        if (zones.Length == 1 || _cfg.WorldClockLayout == "big")
        {
            // One place, large; with several they take turns.
            var zone = zones[(int)(now.ToUnixTimeMilliseconds() / 1000 / _cfg.WorldClockCycleSeconds % zones.Length)];
            var (name, t) = ZoneTime(zone, now);
            var big = _big.Get(t.ToString(Use24h ? "H:mm" : "h:mm"));
            string sub = t.ToString("ddd", CultureInfo.CurrentCulture) + DayShift(t.Date, localDate);
            var ss = _s.Get(sub);
            _c.Blit(_sb.Fit(name, W - ss.W - 4), 0, 0);
            _c.Blit(ss, W - ss.W, 0);
            _c.Blit(big, (W - big.W) / 2, _s.Height + 3);
            return;
        }

        int rowH = H / zones.Length;
        for (int i = 0; i < zones.Length; i++)
        {
            var (name, t) = ZoneTime(zones[i], now);
            var time = _m.Get(t.ToString(Use24h ? "H:mm" : "h:mm"));
            int y = i * rowH;
            string day = t.ToString("ddd", CultureInfo.CurrentCulture) + DayShift(t.Date, localDate);
            var ds = _s.Get(day);
            int timeX = W - time.W;
            _c.Blit(time, timeX, y + (rowH - time.H) / 2);
            _c.Blit(_sb.Fit(name, timeX - ds.W - 6), 0, y + (rowH - _s.Height) / 2);
            _c.Blit(ds, timeX - ds.W - 4, y + (rowH - _s.Height) / 2);
        }
    }

    private static (string name, DateTime time) ZoneTime(WorldClock wc, DateTimeOffset now)
    {
        string name = !string.IsNullOrWhiteSpace(wc.Name) ? wc.Name.Trim()
            : wc.Zone.Contains('/') ? wc.Zone[(wc.Zone.LastIndexOf('/') + 1)..].Replace('_', ' ') : wc.Zone;
        var tz = Zone(wc.Zone);
        return tz is null ? (name + "?", now.UtcDateTime) : (name, TimeZoneInfo.ConvertTime(now, tz).DateTime);
    }

    // Looked up once per zone name, failures too: a mistyped zone would otherwise throw on every frame.
    private static readonly Dictionary<string, TimeZoneInfo?> Zones = new();

    private static TimeZoneInfo? Zone(string id)
    {
        if (Zones.TryGetValue(id, out var tz)) return tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(id); } catch { tz = null; }
        if (Zones.Count > 64) Zones.Clear();
        return Zones[id] = tz;
    }

    private static string DayShift(DateTime d, DateTime local) => (d - local).Days switch { > 0 => " +1", < 0 => " -1", _ => "" };

    // ================= helpers =================

    private static bool Use24h => CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');

    private string Deg(double celsius) => $"{Math.Round(_cfg.UseFahrenheit ? celsius * 9 / 5 + 32 : celsius):F0}°";

    private void Centered(PixelFont f, string text)
    {
        var s = f.Fit(text, W);
        _c.Blit(s, (W - s.W) / 2, (H - s.H) / 2);
    }

    private void Erase(Strip s, int x, int y)
    {
        for (int sy = 0; sy < s.H; sy++)
            for (int sx = 0; sx < s.W; sx++)
                if (s[sx, sy]) _c.Unset(x + sx, y + sy);
    }

    /// <summary>Outlined bar filled to frac.</summary>
    private void Bar(int x, int y, int w, int h, double frac)
    {
        _c.Fill(x, y, w, 1); _c.Fill(x, y + h - 1, w, 1); _c.Fill(x, y, 1, h); _c.Fill(x + w - 1, y, 1, h);
        int fill = (int)Math.Round((w - 4) * Math.Clamp(frac, 0, 1));
        _c.Fill(x + 2, y + 2, fill, h - 4);
    }

    /// <summary>History graph, right-aligned (newest on the right), one column per value.</summary>
    private void Graph(int x, int y, int w, int h, double[] values, double max, bool filled)
    {
        int n = Math.Min(w, values.Length);
        for (int i = 0; i < n; i++)
        {
            double v = values[values.Length - n + i] / max;
            int bh = (int)Math.Round(Math.Clamp(v, 0, 1) * (h - 1));
            int gx = x + w - n + i;
            _c.Set(gx, y + h - 1); // baseline
            if (filled) _c.Fill(gx, y + h - 1 - bh, 1, bh + 1);
            else _c.Set(gx, y + h - 1 - bh);
        }
    }

    /// <summary>A second series over a filled graph: drawn as a line, cut out of the fill so it stays visible.</summary>
    private void GraphLine(int x, int y, int w, int h, double[] values, double max)
    {
        int n = Math.Min(w, values.Length);
        int py = -1;
        for (int i = 0; i < n; i++)
        {
            double v = values[values.Length - n + i] / max;
            int gy = y + h - 1 - (int)Math.Round(Math.Clamp(v, 0, 1) * (h - 1));
            int gx = x + w - n + i;
            int a = py < 0 ? gy : Math.Min(py, gy), b = py < 0 ? gy : Math.Max(py, gy);
            for (int yy = a; yy <= b; yy++) { _c.Set(gx, yy); _c.Unset(gx, yy - 1); }
            _c.Unset(gx, a - 1);
            py = gy;
        }
    }

    private static SystemStats.Reading FakeSystem() => new(37, 4.42, 58, 71, 63, 5.3, 8.6, 9.8, 16.0, 144, "GPU");

    private static double[] FakeHistory(int seed, int n) =>
        Enumerable.Range(0, n).Select(i => Math.Clamp(0.45 + 0.3 * Math.Sin(i * 0.21 + seed * 1.7) + 0.18 * Math.Sin(i * 0.67 + seed), 0.02, 1)).ToArray();

    public void Dispose()
    {
        _s?.Dispose(); _sb?.Dispose(); _p?.Dispose(); _m?.Dispose(); _big?.Dispose();
    }
}
