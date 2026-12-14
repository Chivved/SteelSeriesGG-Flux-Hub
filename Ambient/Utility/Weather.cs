using System.Globalization;
using System.Text.Json.Nodes;

namespace Ambient;

/// <summary>
/// Weather from Open-Meteo (open-meteo.com): free, no account or key. The place in "weatherLocation" is
/// looked up once with Open-Meteo's geocoding (or given as "lat, lon"), then the forecast is fetched every
/// "weatherRefreshMinutes", and only while the weather screen has been shown recently. Nothing else is sent.
/// </summary>
public static class Weather
{
    public sealed record Hour(DateTime Time, double Temp, int Code, bool Day, int Rain);
    public sealed record DayF(DateTime Date, double Max, double Min, int Code, int Rain);
    public sealed record Report(string Place, double Temp, double Feels, int Humidity, double Wind, int Code, bool IsDay,
        Hour[] Hours, DayF[] Days, DateTime FetchedAt, string TempUnit, string WindUnit);

    private static readonly HttpClient Http = MakeClient();
    private static Report? _report;
    private static string? _error;
    private static string _key = "";
    private static (double lat, double lon, string name)? _place;
    private static long _nextFetch;
    private static volatile bool _busy;
    private static int _generation; // bumped when the place or units change, so an older fetch still running is ignored

    /// <summary>The latest report (or null) and, if the last attempt failed, why. Starts a fetch when one is due.</summary>
    public static (Report? report, string? error) Get(Config cfg)
    {
        long nowMs = Environment.TickCount64;
        string key = $"{cfg.WeatherLocation}|{cfg.UseFahrenheit}|{cfg.WeatherWindUnit}";
        if (key != _key)
        {
            if (_key.Split('|')[0] != cfg.WeatherLocation) _place = null; // new place: look it up again
            _key = key; _nextFetch = 0; _report = null; _error = null; _generation++;
        }
        if (string.IsNullOrWhiteSpace(cfg.WeatherLocation)) return (null, "Set a place in Flux");
        if (nowMs >= _nextFetch && !_busy)
        {
            _busy = true;
            _nextFetch = nowMs + cfg.WeatherRefreshMinutes * 60_000L;
            int gen = _generation;
            Task.Run(async () =>
            {
                try { await Fetch(cfg, gen); if (gen == _generation) _error = null; }
                catch (Exception ex)
                {
                    _error = ex is HttpRequestException or TaskCanceledException ? "No connection" : ex.Message;
                    Log.Write("Weather: " + ex.Message);
                    _nextFetch = Math.Min(_nextFetch, Environment.TickCount64 + 60_000); // retry in a minute
                }
                finally { _busy = false; }
            });
        }
        return (_report, _report is null ? _error ?? "Loading…" : null);
    }

    private static async Task Fetch(Config cfg, int gen)
    {
        var place = _place ?? await Locate(cfg.WeatherLocation.Trim());
        if (gen != _generation) return; // the place changed while looking it up
        _place = place;
        var (lat, lon, name) = place;
        var inv = CultureInfo.InvariantCulture;
        string url = "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString(inv) + "&longitude=" + lon.ToString(inv) +
            "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
            "&hourly=temperature_2m,weather_code,is_day,precipitation_probability" +
            "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
            "&timezone=auto&forecast_days=6&forecast_hours=24" +
            (cfg.UseFahrenheit ? "&temperature_unit=fahrenheit" : "") +
            "&wind_speed_unit=" + (cfg.WeatherWindUnit == "mph" ? "mph" : cfg.WeatherWindUnit == "m/s" ? "ms" : "kmh");
        var j = JsonNode.Parse(await Http.GetStringAsync(url))!;
        var cur = j["current"]!;
        var h = j["hourly"]!;
        var hours = new List<Hour>();
        var ht = h["time"]!.AsArray();
        for (int i = 0; i < ht.Count; i++)
            hours.Add(new Hour(DateTime.Parse(ht[i]!.GetValue<string>(), inv), D(h["temperature_2m"]![i]), I(h["weather_code"]![i]),
                I(h["is_day"]![i]) == 1, I(h["precipitation_probability"]![i])));
        var d = j["daily"]!;
        var days = new List<DayF>();
        var dt = d["time"]!.AsArray();
        for (int i = 0; i < dt.Count; i++)
            days.Add(new DayF(DateTime.Parse(dt[i]!.GetValue<string>(), inv), D(d["temperature_2m_max"]![i]), D(d["temperature_2m_min"]![i]),
                I(d["weather_code"]![i]), I(d["precipitation_probability_max"]![i])));
        if (gen != _generation) return;
        _report = new Report(name, D(cur["temperature_2m"]), D(cur["apparent_temperature"]), I(cur["relative_humidity_2m"]),
            D(cur["wind_speed_10m"]), I(cur["weather_code"]), I(cur["is_day"]) == 1, hours.ToArray(), days.ToArray(),
            DateTime.Now, cfg.UseFahrenheit ? "F" : "C", cfg.WeatherWindUnit);
    }

    private static double D(JsonNode? n) => n is null ? 0 : n.GetValue<double>();
    private static int I(JsonNode? n) => n is null ? 0 : (int)Math.Round(n.GetValue<double>());

    /// <summary>
    /// The place to show: "Name, Region, CC @lat,lon" as Flux's place picker saves it; "lat, lon"; or a name to look up
    /// ("Berea", "Berea, Ohio", "Paris, FR"). Returns its position and a short label ("Berea, OH", "Paris, FR").
    /// </summary>
    private static async Task<(double, double, string)> Locate(string text)
    {
        var inv = CultureInfo.InvariantCulture;
        int at = text.LastIndexOf('@');
        if (at >= 0)
        {
            var ll = text[(at + 1)..].Split(',', StringSplitOptions.TrimEntries);
            if (ll.Length == 2 && double.TryParse(ll[0], NumberStyles.Float, inv, out double pla) && double.TryParse(ll[1], NumberStyles.Float, inv, out double plo))
            {
                var p = text[..at].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                return (pla, plo, Short(p.ElementAtOrDefault(0) ?? "", p.ElementAtOrDefault(1) ?? "", p.Length > 2 ? p[^1] : ""));
            }
        }
        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, inv, out double la) && double.TryParse(parts[1], NumberStyles.Float, inv, out double lo))
            return (la, lo, "");
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=10&language=en&format=json&name=" + Uri.EscapeDataString(parts[0]);
        var res = JsonNode.Parse(await Http.GetStringAsync(url))?["results"] as JsonArray;
        if (res is null || res.Count == 0) throw new Exception("Place not found");
        JsonNode best = res[0]!;
        if (parts.Length > 1)
        {
            string hint = parts[1];
            best = res.FirstOrDefault(r => new[] { "admin1", "country", "country_code" }.Any(k =>
                       (r?[k]?.GetValue<string>() ?? "").StartsWith(hint, StringComparison.OrdinalIgnoreCase))
                       || (r?["country_code"]?.GetValue<string>() == "US" && StateCode(r?["admin1"]?.GetValue<string>() ?? "").Equals(hint, StringComparison.OrdinalIgnoreCase))) ?? best;
        }
        return (best["latitude"]!.GetValue<double>(), best["longitude"]!.GetValue<double>(),
            Short(best["name"]?.GetValue<string>() ?? parts[0], best["admin1"]?.GetValue<string>() ?? "", best["country_code"]?.GetValue<string>() ?? ""));
    }

    /// <summary>"Berea, OH" in the US (state code), otherwise "Paris, FR".</summary>
    public static string Short(string name, string region, string country)
    {
        if (country == "US" && StateCode(region) is { Length: 2 } st) return $"{name}, {st}";
        return country.Length == 2 ? $"{name}, {country}" : name;
    }

    private static string StateCode(string state) => state switch
    {
        "Alabama" => "AL", "Alaska" => "AK", "Arizona" => "AZ", "Arkansas" => "AR", "California" => "CA", "Colorado" => "CO",
        "Connecticut" => "CT", "Delaware" => "DE", "Florida" => "FL", "Georgia" => "GA", "Hawaii" => "HI", "Idaho" => "ID",
        "Illinois" => "IL", "Indiana" => "IN", "Iowa" => "IA", "Kansas" => "KS", "Kentucky" => "KY", "Louisiana" => "LA",
        "Maine" => "ME", "Maryland" => "MD", "Massachusetts" => "MA", "Michigan" => "MI", "Minnesota" => "MN", "Mississippi" => "MS",
        "Missouri" => "MO", "Montana" => "MT", "Nebraska" => "NE", "Nevada" => "NV", "New Hampshire" => "NH", "New Jersey" => "NJ",
        "New Mexico" => "NM", "New York" => "NY", "North Carolina" => "NC", "North Dakota" => "ND", "Ohio" => "OH", "Oklahoma" => "OK",
        "Oregon" => "OR", "Pennsylvania" => "PA", "Rhode Island" => "RI", "South Carolina" => "SC", "South Dakota" => "SD",
        "Tennessee" => "TN", "Texas" => "TX", "Utah" => "UT", "Vermont" => "VT", "Virginia" => "VA", "Washington" => "WA",
        "West Virginia" => "WV", "Wisconsin" => "WI", "Wyoming" => "WY", "District of Columbia" => "DC", "Puerto Rico" => "PR",
        _ => "",
    };

    public static string Probe(Config cfg)
    {
        if (cfg.WeatherLocation == "") cfg = cfg with { WeatherLocation = "London" };
        Get(cfg);
        for (int i = 0; i < 50 && (_busy || _report is null) && _error is null; i++) Thread.Sleep(200);
        var r = _report;
        return r is null ? "Weather: " + (_error ?? "no answer") :
            $"Weather {cfg.WeatherLocation} -> {r.Place}: {r.Temp:F0}°{r.TempUnit} {Words(r.Code)}, {r.Hours.Length} hours, {r.Days.Length} days";
    }

    private static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Ambient-OLED/1.1");
        return c;
    }

    /// <summary>Icon kind for a WMO weather code.</summary>
    public enum Sky { Clear, Partly, Cloudy, Fog, Drizzle, Rain, Snow, Storm }

    public static Sky Kind(int code) => code switch
    {
        0 => Sky.Clear,
        1 or 2 => Sky.Partly,
        3 => Sky.Cloudy,
        45 or 48 => Sky.Fog,
        >= 51 and <= 57 => Sky.Drizzle,
        (>= 61 and <= 67) or (>= 80 and <= 82) => Sky.Rain,
        (>= 71 and <= 77) or 85 or 86 => Sky.Snow,
        >= 95 => Sky.Storm,
        _ => Sky.Cloudy,
    };

    public static string Words(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 or 81 => "Showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Storm, hail",
        _ => "",
    };

    /// <summary>Preview: a made-up report.</summary>
    public static Report Sample(bool fahrenheit)
    {
        var now = new DateTime(2026, 1, 1, 14, 0, 0);
        int[] codes = { 2, 3, 61, 63, 3, 2, 0, 0, 1, 2, 3, 71 };
        var hours = Enumerable.Range(0, 24).Select(i => new Hour(now.AddHours(i), (fahrenheit ? 48 : 9) - i % 7, codes[i % codes.Length], i < 4 || i > 18, i * 7 % 60)).ToArray();
        var days = Enumerable.Range(0, 6).Select(i => new DayF(now.Date.AddDays(i), (fahrenheit ? 51 : 11) - i, (fahrenheit ? 38 : 3) - i, new[] { 2, 61, 0, 71, 95, 3 }[i], i * 15)).ToArray();
        return new Report("Lyon", fahrenheit ? 47 : 8, fahrenheit ? 43 : 6, 62, 9, 2, true, hours, days, now, fahrenheit ? "F" : "C", "km/h");
    }
}
