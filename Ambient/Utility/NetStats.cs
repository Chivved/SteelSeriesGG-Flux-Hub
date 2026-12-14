using System.Net.NetworkInformation;

namespace Ambient;

/// <summary>
/// Network monitor readings: download/upload speed from the byte counters Windows keeps for each network
/// adapter (what Task Manager's graph uses), and optionally the round-trip time of an ordinary ping.
/// No packets are captured or inspected. Sampled once a second, only while the "network" screen shows.
/// </summary>
public static class NetStats
{
    public const int History = 128;

    public sealed record Reading(double DownBps, double UpBps, double? PingMs, string Adapter, double TotalDown, double TotalUp);

    private static readonly object Gate = new();
    private static Reading? _last;
    private static readonly double[] Down = new double[History], Up = new double[History];
    private static int _pos;
    private static long _nextSample;
    private static volatile bool _busy;
    private static string? _adapterId;
    private static NetworkInterface? _nic;
    private static string? _nicSetting;
    private static long _repickAt;
    private static long _lastRx = -1, _lastTx = -1, _firstRx, _firstTx, _lastTicks;
    private static double? _ping;
    private static long _nextPing;
    private static volatile bool _pinging;

    public static Reading? Get(long nowMs, Config cfg)
    {
        if (nowMs >= _nextSample && !_busy)
        {
            _busy = true;
            _nextSample = nowMs + 1000;
            Task.Run(() =>
            {
                try { Sample(cfg); }
                catch (Exception ex) { Log.Write("Network monitor: " + ex.Message); }
                finally { _busy = false; }
            });
        }
        lock (Gate) return _last;
    }

    /// <summary>Speeds in bytes/s for the last <see cref="History"/> seconds, oldest first.</summary>
    public static (double[] down, double[] up) HistoryOf()
    {
        lock (Gate)
        {
            var d = new double[History]; var u = new double[History];
            for (int i = 0; i < History; i++) { d[i] = Down[(_pos + i) % History]; u[i] = Up[(_pos + i) % History]; }
            return (d, u);
        }
    }

    private static void Sample(Config cfg)
    {
        // Listing every adapter is the slow part, so the pick is kept for 10 s (or until the setting changes).
        long nowTicks = Environment.TickCount64;
        if (_nic is null || nowTicks >= _repickAt || cfg.NetworkAdapter != _nicSetting)
        {
            _nic = Pick(cfg.NetworkAdapter);
            _nicSetting = cfg.NetworkAdapter;
            _repickAt = nowTicks + 10_000;
        }
        var nic = _nic;
        if (nic is null) { lock (Gate) _last = new Reading(0, 0, null, "", 0, 0); return; }
        if (nic.Id != _adapterId) { _adapterId = nic.Id; _lastRx = -1; _dlActive = false; _busyRun = 0; }

        var s = nic.GetIPStatistics();
        long rx = s.BytesReceived, tx = s.BytesSent, ticks = Environment.TickCount64;
        double down = 0, up = 0;
        if (_lastRx >= 0)
        {
            double secs = Math.Max(0.2, (ticks - _lastTicks) / 1000.0);
            down = Math.Max(0, rx - _lastRx) / secs;
            up = Math.Max(0, tx - _lastTx) / secs;
        }
        else { _firstRx = rx; _firstTx = tx; }
        _lastRx = rx; _lastTx = tx; _lastTicks = ticks;

        if (cfg.NetworkShowPing) PingSoon(cfg.NetworkPingHost.Equals("router", StringComparison.OrdinalIgnoreCase) ? Router(nic) : cfg.NetworkPingHost);
        else _ping = null;

        lock (Gate)
        {
            _last = new Reading(down, up, cfg.NetworkShowPing ? _ping : null, nic.Name, rx - _firstRx, tx - _firstTx);
            Down[_pos] = down; Up[_pos] = up;
            _pos = (_pos + 1) % History;
            TrackDownload(down, rx, ticks);
        }
    }

    // ---------------- download tracker ----------------

    /// <summary>
    /// A download: from when the download speed stays above <see cref="BusyBps"/> for a few seconds until it has
    /// been quiet for <see cref="QuietMs"/>. Bytes come from the adapter's counter, so nothing between samples is missed.
    /// </summary>
    public sealed record Download(bool Active, double Bytes, double Seconds, double AvgBps, double PeakBps, DateTime EndedAt);

    private const double BusyBps = 250_000;  // 2 Mb/s
    private const int BusySamples = 3, QuietMs = 8000;
    private static int _busyRun;
    private static long _dlStartRx, _dlStartTicks, _dlLastBusyTicks, _dlLastBusyRx;
    private static double _dlPeak;
    private static bool _dlActive;
    private static Download? _lastDownload;

    private static void TrackDownload(double bps, long rx, long ticks)
    {
        if (bps >= BusyBps)
        {
            if (!_dlActive && ++_busyRun >= BusySamples)
            {
                _dlActive = true;
                // Count from where it started (the busy samples before this one).
                _dlStartRx = rx - (long)(bps * BusySamples);
                _dlStartTicks = ticks - BusySamples * 1000L;
                _dlPeak = 0;
            }
            if (_dlActive) { _dlLastBusyTicks = ticks; _dlLastBusyRx = rx; _dlPeak = Math.Max(_dlPeak, bps); }
        }
        else
        {
            _busyRun = 0;
            if (_dlActive && ticks - _dlLastBusyTicks > QuietMs)
            {
                _dlActive = false;
                _lastDownload = Summary(false, _dlLastBusyRx, _dlLastBusyTicks);
            }
        }
    }

    private static Download Summary(bool active, long rx, long ticks)
    {
        double secs = Math.Max(1, (ticks - _dlStartTicks) / 1000.0), bytes = Math.Max(0, rx - _dlStartRx);
        return new Download(active, bytes, secs, bytes / secs, _dlPeak, DateTime.Now);
    }

    /// <summary>The download in progress, else the last one (null before the first).</summary>
    public static Download? CurrentDownload()
    {
        lock (Gate) return _dlActive ? Summary(true, _lastRx, _lastTicks) : _lastDownload;
    }

    /// <summary>Bytes received since Ambient started watching the network.</summary>
    public static double TotalDown { get { lock (Gate) return _last?.TotalDown ?? 0; } }

    /// <summary>One ordinary ping (ICMP echo, like the ping command) every 2 seconds.</summary>
    private static void PingSoon(string host)
    {
        long now = Environment.TickCount64;
        if (_pinging || now < _nextPing || string.IsNullOrWhiteSpace(host)) return;
        _pinging = true;
        _nextPing = now + 2000;
        Task.Run(async () =>
        {
            try
            {
                using var p = new Ping();
                var reply = await p.SendPingAsync(host.Trim(), 1500);
                _ping = reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
            }
            catch { _ping = null; }
            finally { _pinging = false; }
        });
    }

    /// <summary>The router: the adapter's default gateway (IPv4 first).</summary>
    private static string Router(NetworkInterface nic)
    {
        try
        {
            var gws = nic.GetIPProperties().GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(System.Net.IPAddress.Any)).ToList();
            return (gws.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? gws.FirstOrDefault())?.ToString() ?? "";
        }
        catch { return ""; }
    }

    /// <summary>The connected adapters' names, for Flux's adapter dropdown (detected.json).</summary>
    public static void ListAdapters()
    {
        try
        {
            Detected.Add("networkAdapters", NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(n => n.Name));
        }
        catch { }
    }

    /// <summary>"auto": the connected adapter that has a default gateway (the one your internet goes through); else a name match.</summary>
    private static NetworkInterface? Pick(string wanted)
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();
        if (!string.IsNullOrWhiteSpace(wanted) && !wanted.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var named = all.FirstOrDefault(n => n.Name.Equals(wanted.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? all.FirstOrDefault(n => n.Name.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase)
                                                   || n.Description.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase));
            if (named is not null) return named;
        }
        bool HasGateway(NetworkInterface n)
        {
            try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)); }
            catch { return false; }
        }
        return all.FirstOrDefault(n => n.Id == _adapterId && HasGateway(n))
               ?? all.Where(HasGateway).OrderByDescending(n => n.GetIPStatistics().BytesReceived).FirstOrDefault()
               ?? all.FirstOrDefault();
    }

    public static string Probe(Config cfg)
    {
        Get(0, cfg); Thread.Sleep(1200); _nextSample = 0; Get(0, cfg); Thread.Sleep(2200); _nextSample = 0; Get(0, cfg); Thread.Sleep(600);
        var r = Get(0, cfg);
        return r is null ? "no reading" : $"Network {r.Adapter}: down {r.DownBps / 1e3:F1} KB/s up {r.UpBps / 1e3:F1} KB/s ping {(r.PingMs?.ToString("F0") ?? "n/a")} ms";
    }
}
