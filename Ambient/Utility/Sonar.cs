using System.Net.Http;
using System.Text.Json.Nodes;

namespace Ambient;

/// <summary>
/// Reads SteelSeries GG Sonar's mixer from Sonar's own local web server (the one GG's Sonar page uses):
/// each channel's volume and mute, and ChatMix. Read-only: nothing is ever changed in Sonar.
///
/// Finding it: GG's coreProps.json names GG's local address; its /subApps answer names Sonar's web server,
/// whose port changes every time GG starts, so it's looked up again whenever a read fails.
/// Polled twice a second, only while something shows Sonar (the Sonar screen, or the mic status icon).
/// </summary>
public static class Sonar
{
    /// <summary>Channel keys as Sonar names them, and the label each gets on the screen.</summary>
    public static readonly (string key, string label)[] Channels =
    {
        ("master", "MASTER"), ("game", "GAME"), ("chatRender", "CHAT"), ("media", "MEDIA"), ("aux", "AUX"), ("chatCapture", "MIC"),
    };

    public sealed record Channel(string Key, string Label, int Volume, bool Muted);

    /// <summary>One read of the mixer. ChatMix is -1 (all game) to 1 (all chat), or null when Sonar doesn't report it.</summary>
    public sealed record Reading(bool Streamer, Channel[] Channels, double? ChatMix, bool ChatMixOn);

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        // GG's local address uses a certificate it makes itself. Only that address (this PC) is accepted unchecked.
        ServerCertificateCustomValidationCallback = (req, _, _, _) => req.RequestUri is { IsLoopback: true },
    }) { Timeout = TimeSpan.FromSeconds(2) };

    private static readonly object Gate = new();
    private static Reading? _last;
    private static string? _error;
    private static string? _server;
    private static long _nextRead, _nextFind;
    private static volatile bool _busy;
    private static string _mix = "streaming";

    /// <summary>The latest reading (null until the first one, or while Sonar isn't reachable) and why not.</summary>
    public static (Reading? reading, string? error) Get(long nowMs, string streamerMix)
    {
        _mix = streamerMix;
        if (nowMs >= _nextRead && !_busy)
        {
            _busy = true;
            _nextRead = nowMs + 500;
            Task.Run(async () =>
            {
                try
                {
                    var r = await ReadAsync();
                    lock (Gate) { _last = r; _error = null; }
                }
                catch (Exception ex)
                {
                    _server = null; // GG restarted (new port) or Sonar turned off: look it up again
                    lock (Gate) { _last = null; _error = ex is SonarMissing ? ex.Message : "Sonar not running"; }
                }
                finally { _busy = false; }
            });
        }
        lock (Gate) return (_last, _error);
    }

    /// <summary>The newest reading if it's recent, without starting a read (for the mic icon).</summary>
    public static Reading? Latest { get { lock (Gate) return _last; } }

    private sealed class SonarMissing(string message) : Exception(message);

    private static async Task<Reading> ReadAsync()
    {
        string server = _server ?? await FindAsync();
        _server = server;
        bool streamer = (await GetAsync(server + "/mode/"))?.GetValue<string>() == "stream";
        var vol = await GetAsync(server + (streamer ? "/volumeSettings/streamer" : "/volumeSettings/classic"));
        var list = new List<Channel>();
        foreach (var (key, label) in Channels)
        {
            JsonNode? node = key == "master" ? vol?["masters"] : vol?["devices"]?[key];
            if (node is null) continue;
            // classic: { classic: { volume, muted } }; streamer: { stream: { streaming: {...}, monitoring: {...} } }
            JsonNode? v = streamer ? node["stream"]?[_mix] ?? node[_mix] : node["classic"] ?? node;
            if (v?["volume"] is null) v = FindVolume(node);
            if (v is null) continue;
            double level = Num(v["volume"]) ?? 0;
            bool muted = Bool(v["muted"]) ?? Bool(v["isMuted"]) ?? false;
            list.Add(new Channel(key, label, (int)Math.Round(Math.Clamp(level, 0, 1) * 100), muted));
        }
        double? mix = null;
        bool mixOn = false;
        try
        {
            var cm = await GetAsync(server + "/chatMix");
            mix = Num(cm?["balance"]);
            mixOn = (cm?["state"]?.ToString() ?? "enabled") == "enabled";
        }
        catch { }
        return new Reading(streamer, list.ToArray(), mix, mixOn);
    }

    /// <summary>The first object under node that has a "volume" (tolerates small changes in Sonar's answer).</summary>
    private static JsonNode? FindVolume(JsonNode node)
    {
        if (node is not JsonObject o) return null;
        if (o.ContainsKey("volume")) return o;
        foreach (var kv in o) if (kv.Value is not null && FindVolume(kv.Value) is { } hit) return hit;
        return null;
    }

    private static async Task<string> FindAsync()
    {
        long now = Environment.TickCount64;
        if (now < _nextFind) throw new SonarMissing("Sonar not running");
        _nextFind = now + 3000;
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SteelSeries", "SteelSeries Engine 3", "coreProps.json");
        if (!File.Exists(path)) throw new SonarMissing("GG not found");
        string? gg = JsonNode.Parse(File.ReadAllText(path))?["ggEncryptedAddress"]?.GetValue<string>();
        if (string.IsNullOrEmpty(gg)) throw new SonarMissing("GG not found");
        var apps = await GetAsync("https://" + gg + "/subApps");
        var sonar = apps?["subApps"]?["sonar"];
        if (sonar is null || Bool(sonar["isEnabled"]) == false) throw new SonarMissing("Sonar is off in GG");
        if (Bool(sonar["isRunning"]) == false || Bool(sonar["isReady"]) == false) throw new SonarMissing("Sonar starting…");
        string? addr = sonar["metadata"]?["webServerAddress"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(addr) || addr == "null") throw new SonarMissing("Sonar not running");
        // Only ever this PC: never send requests anywhere else, whatever the file says.
        if (!Uri.TryCreate(addr.TrimEnd('/'), UriKind.Absolute, out var uri) || !uri.IsLoopback) throw new SonarMissing("Sonar not running");
        return uri.ToString().TrimEnd('/');
    }

    private static async Task<JsonNode?> GetAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsLoopback) throw new InvalidOperationException("not local");
        using var res = await Http.GetAsync(uri);
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync());
    }

    private static double? Num(JsonNode? n)
    {
        try { return n is JsonValue v ? v.TryGetValue(out double d) ? d : double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : null : null; }
        catch { return null; }
    }

    private static bool? Bool(JsonNode? n)
    {
        try { return n is JsonValue v ? v.TryGetValue(out bool b) ? b : bool.TryParse(v.ToString(), out b) ? b : null : null; }
        catch { return null; }
    }

    /// <summary>--probe: what Sonar answers on this PC.</summary>
    public static string Probe()
    {
        try
        {
            var r = ReadAsync().GetAwaiter().GetResult();
            return $"Sonar: {(r.Streamer ? "streamer" : "classic")} mode, " +
                   string.Join(", ", r.Channels.Select(c => $"{c.Label} {c.Volume}%{(c.Muted ? " muted" : "")}")) +
                   (r.ChatMix is double m ? $", ChatMix {m:F2}{(r.ChatMixOn ? "" : " (off)")}" : "");
        }
        catch (Exception ex) { return "Sonar: " + ex.Message; }
    }
}
