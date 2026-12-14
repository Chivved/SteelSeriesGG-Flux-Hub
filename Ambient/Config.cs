using System.Text.Json;

namespace Ambient;

/// <summary>
/// Settings from config.json (next to the exe). Every property has a default, so the file can list
/// only what you change. See README.md for what each setting does.
/// </summary>
public record Config(
    // Source selection
    bool PreferSpotify = true,
    int IdleAfterPauseSeconds = 15,
    // Screen modes
    string PlayingScreen = "info",
    int InfoOnTrackChangeSeconds = 0,
    string IdleScreen = "clock",
    int AnimationCycleSeconds = 15,
    bool ShowAmPm = true,
    // Track info layout
    bool ScrollTitle = true,
    int TitleSize = 11,
    bool TitleBold = true,
    bool ShowArtist = true,
    int ArtistMaxChars = 0,
    bool ScrollArtist = false,
    int DetailSize = 9,
    string TimeDisplay = "elapsed/total",
    bool BlinkWhenPaused = true,
    bool ShowProgressBar = true,
    // Motion
    string Transition = "slide",
    int ScrollSpeed = 30,
    int ScrollHoldMs = 2000,
    int Fps = 20,
    string Font = "Tahoma",
    // Volume
    bool ShowVolume = true,
    int VolumeDisplayMs = 1500,
    // Old switch for the fixed F13-F16 keys: only used when "keybinds" isn't in the file (false = no keys).
    bool ScreenCycleKeys = true,
    // F13-F24 hotkeys: each one steps the playing or idle screen, or its category (see Keybind).
    Keybind[]? Keybinds = null,
    // Category filter that next/previous step within ("aio" = every screen). Set by the category hotkeys and Flux.
    string PlayingCategory = "aio",
    string IdleCategory = "aio",
    // ---- Utility screens ----
    // Temperatures (system monitor and weather): "auto" (from Windows' region), "celsius" or "fahrenheit".
    string TemperatureUnit = "auto",
    // System monitor: "bars" or "graphs", and what goes in each of the (up to) four places.
    string SystemLayout = "bars",
    string SystemSlot1 = "cpu",
    string SystemSlot2 = "gpu",
    string SystemSlot3 = "ram",
    string SystemSlot4 = "vram",
    bool SystemShowTemps = true,
    // RAM and VRAM as "percent" (like the other stats) or "gb" (used gigabytes).
    string SystemMemoryUnit = "percent",
    // Network monitor.
    string NetworkLayout = "graph",
    string NetworkUnit = "bytes",
    bool NetworkShowPing = true,
    string NetworkPingHost = "1.1.1.1",
    string NetworkAdapter = "auto",
    // 3D title (text3d): how it moves, and what it says.
    string Text3DMode = "auto",
    string Text3DText = "title",
    string Text3DFont = "Tahoma",
    string Text3DCustomText = "",
    // Focus timer.
    string FocusMode = "pomodoro",
    int PomodoroWorkMinutes = 25,
    int PomodoroShortBreakMinutes = 5,
    int PomodoroLongBreakMinutes = 15,
    int PomodoroSessions = 4,
    bool PomodoroAutoStart = true,
    int CountdownMinutes = 10,
    int FocusAlertSeconds = 5,
    // Weather.
    string WeatherLocation = "",
    string WeatherView = "cycle",
    int WeatherCycleSeconds = 8,
    int WeatherRefreshMinutes = 15,
    string WeatherWindUnit = "auto",
    // World clock.
    WorldClock[]? WorldClocks = null,
    // "list" (every place on its own line) or "big" (one place at a time, large, taking turns).
    string WorldClockLayout = "list",
    int WorldClockCycleSeconds = 5,
    // Sonar mixer: which channels show (in Sonar's order), ChatMix, and which mix in streamer mode.
    bool SonarShowMaster = false,
    bool SonarShowGame = true,
    bool SonarShowChat = true,
    bool SonarShowMedia = true,
    bool SonarShowAux = false,
    bool SonarShowMic = true,
    bool SonarShowChatMix = true,
    string SonarStreamerMix = "streaming",
    // Battery: the devices to show, in order, picked in Flux from what Ambient found (none = every device).
    BatteryPick[]? BatteryDevices = null,
    bool BatteryShowOff = true,
    // ---- Status icons (right edge of track info, the clock and the utility screens) ----
    bool StatusCapsLock = true,
    bool StatusNumLock = false,
    bool StatusMic = true,
    bool StatusMicSonar = true,
    // Also over animations and visualizers (off: they stay clean).
    bool StatusOverAllScreens = false,
    // New Windows notifications: a bell icon, and a pop-up with the app and title.
    bool Notifications = false,
    NotificationPick[]? NotificationApps = null,
    bool NotificationPopup = true,
    int NotificationPopupSeconds = 5)
{
    public bool UseFahrenheit => TemperatureUnit == "fahrenheit";
    public int CountdownSeconds => CountdownMinutes * 60;

    /// <summary>The screens of the utility category, after track info (playing) and the clock.</summary>
    public static readonly string[] UtilityNames = UtilityScreens.Names;

    /// <summary>The binds you get when config.json has none: F13/F14 step the playing screen, F15/F16 its category.</summary>
    public static readonly Keybind[] DefaultKeybinds =
    {
        new("F13", "playing", "next"), new("F14", "playing", "previous"),
        new("F15", "playing", "next category"), new("F16", "playing", "previous category"),
    };

    /// <summary>Category order for the next/previous category keys. AIO = all in one: every screen.</summary>
    public static readonly string[] Categories = { "aio", "utility", "animated", "visualizer" };

    public static string CategoryLabel(string category) => category == "aio" ? "AIO" : category.ToUpperInvariant();

    /// <summary>The screens in a category, in key-cycling order. Utility = track info (playing only) and the clock.</summary>
    public static string[] ScreensIn(string target, string category) => category switch
    {
        "aio" => ScreensIn(target, "utility").Concat(Animations.Names).ToArray(),
        "utility" => (target == "playing" ? new[] { "info", "clock" } : new[] { "clock" }).Concat(UtilityNames).ToArray(),
        "animated" => Animations.CycleNames,
        "visualizer" => Animations.Names.Except(Animations.CycleNames).ToArray(),
        _ => Array.Empty<string>(),
    };

    public static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly string[] TimeModes = { "elapsed", "remaining", "elapsed/total", "clock", "none" };

    /// <summary>First run: write the commented default config.json (embedded in the exe) next to the exe.</summary>
    public static void EnsureExists()
    {
        if (File.Exists(FilePath)) return;
        try
        {
            using var src = typeof(Config).Assembly.GetManifestResourceStream("config.default.json");
            if (src is null) return;
            using var dst = File.Create(FilePath);
            src.CopyTo(dst);
            Log.Write("Wrote default config.json");
        }
        catch (Exception ex) { Log.Write("Could not write default config.json: " + ex.Message); }
    }

    public static DateTime Stamp() => File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;

    /// <summary>Reads config.json. Returns null if it can't be parsed (e.g. mid-save), so the caller keeps the old settings.</summary>
    public static Config? TryLoad()
    {
        try
        {
            if (!File.Exists(FilePath)) return new Config();
            string text = File.ReadAllText(FilePath);
            try { return (JsonSerializer.Deserialize<Config>(text, JsonOptions) ?? new Config()).Normalize(); }
            catch (JsonException first) when (TopKey(first.Path) is not null)
            {
                // One value of the wrong kind (e.g. a number where text belongs) must not lock every other
                // setting out: leave that one at its default and read the rest.
                var root = System.Text.Json.Nodes.JsonNode.Parse(text, null,
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as System.Text.Json.Nodes.JsonObject;
                string? bad = TopKey(first.Path);
                for (int i = 0; root is not null && bad is not null && root.Remove(bad) && i < 20; i++)
                {
                    if (SkippedKeys.Add(bad)) Log.Write($"config.json: {bad} has a value that can't be used; using its default");
                    try { return (root.Deserialize<Config>(JsonOptions) ?? new Config()).Normalize(); }
                    catch (JsonException next) { bad = TopKey(next.Path); }
                }
                throw;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Could not read config.json (keeping previous settings): " + ex.Message);
            return null;
        }
    }

    private static readonly HashSet<string> SkippedKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"weatherLocation" from a JSON error path like "$.weatherLocation" or "$.worldClocks[0].zone".</summary>
    private static string? TopKey(string? path)
    {
        if (path is null || !path.StartsWith("$.")) return null;
        string k = path[2..];
        int end = k.IndexOfAny(['.', '[']);
        return end > 0 ? k[..end] : k.Length > 0 ? k : null;
    }

    /// <summary>Lower-cases the option strings and clamps numbers, so the rest of the app can trust the values.</summary>
    public Config Normalize()
    {
        string playing = Lower(PlayingScreen, "info"), idle = Lower(IdleScreen, "clock"), time = Lower(TimeDisplay, "elapsed/total");
        return this with
        {
            PlayingScreen = ValidScreen("playing", playing) ? playing : Warn("playingScreen", playing, "info"),
            IdleScreen = ValidScreen("idle", idle) ? idle : Warn("idleScreen", idle, "clock"),
            TimeDisplay = TimeModes.Contains(time) ? time : Warn("timeDisplay", time, "elapsed/total"),
            Transition = Lower(Transition, "slide") == "none" ? "none" : "slide",
            Font = string.IsNullOrWhiteSpace(Font) ? "Tahoma" : Font.Trim(),
            IdleAfterPauseSeconds = Math.Max(0, IdleAfterPauseSeconds),
            InfoOnTrackChangeSeconds = Math.Max(0, InfoOnTrackChangeSeconds),
            AnimationCycleSeconds = Math.Max(1, AnimationCycleSeconds),
            ArtistMaxChars = Math.Max(0, ArtistMaxChars),
            TitleSize = Math.Clamp(TitleSize, 6, 40),
            DetailSize = Math.Clamp(DetailSize, 6, 40),
            ScrollSpeed = Math.Clamp(ScrollSpeed, 1, 500),
            ScrollHoldMs = Math.Max(0, ScrollHoldMs),
            Fps = Math.Clamp(Fps, 1, 60),
            VolumeDisplayMs = Math.Clamp(VolumeDisplayMs, 300, 10_000),
            Keybinds = NormalizeKeybinds(),
            PlayingCategory = Categories.Contains(Lower(PlayingCategory, "aio")) ? Lower(PlayingCategory, "aio") : "aio",
            IdleCategory = Categories.Contains(Lower(IdleCategory, "aio")) ? Lower(IdleCategory, "aio") : "aio",
            TemperatureUnit = Lower(TemperatureUnit, "auto") switch
            {
                "fahrenheit" or "f" => "fahrenheit",
                "celsius" or "c" => "celsius",
                _ => System.Globalization.RegionInfo.CurrentRegion.IsMetric ? "celsius" : "fahrenheit",
            },
            SystemLayout = Lower(SystemLayout, "bars") == "graphs" ? "graphs" : "bars",
            SystemSlot1 = Slot(SystemSlot1, "cpu"), SystemSlot2 = Slot(SystemSlot2, "gpu"),
            SystemSlot3 = Slot(SystemSlot3, "ram"), SystemSlot4 = Slot(SystemSlot4, "vram"),
            NetworkLayout = Lower(NetworkLayout, "graph") is "numbers" or "downloads" ? Lower(NetworkLayout, "graph") : "graph",
            NetworkUnit = Lower(NetworkUnit, "bytes") == "bits" ? "bits" : "bytes",
            NetworkPingHost = (NetworkPingHost ?? "").Trim(),
            NetworkAdapter = string.IsNullOrWhiteSpace(NetworkAdapter) ? "auto" : NetworkAdapter.Trim(),
            Text3DMode = Text3D.Modes.Contains(Lower(Text3DMode, "auto")) ? Lower(Text3DMode, "auto") : "auto",
            Text3DFont = string.IsNullOrWhiteSpace(Text3DFont) ? "Tahoma" : Text3DFont.Trim(),
            Text3DText = Lower(Text3DText, "title") is "artist" or "title + artist" or "custom" ? Lower(Text3DText, "title") : "title",
            Text3DCustomText = (Text3DCustomText ?? "").Trim(),
            FocusMode = Lower(FocusMode, "pomodoro") is "stopwatch" or "countdown" ? Lower(FocusMode, "pomodoro") : "pomodoro",
            PomodoroWorkMinutes = Math.Clamp(PomodoroWorkMinutes, 1, 240),
            PomodoroShortBreakMinutes = Math.Clamp(PomodoroShortBreakMinutes, 1, 120),
            PomodoroLongBreakMinutes = Math.Clamp(PomodoroLongBreakMinutes, 1, 240),
            PomodoroSessions = Math.Clamp(PomodoroSessions, 1, 8),
            CountdownMinutes = Math.Clamp(CountdownMinutes, 1, 1440),
            FocusAlertSeconds = Math.Clamp(FocusAlertSeconds, 0, 60),
            WeatherLocation = (WeatherLocation ?? "").Trim(),
            WeatherView = Lower(WeatherView, "cycle") is "now" or "hours" or "days" ? Lower(WeatherView, "cycle") : "cycle",
            WeatherCycleSeconds = Math.Clamp(WeatherCycleSeconds, 2, 120),
            WeatherRefreshMinutes = Math.Clamp(WeatherRefreshMinutes, 5, 180),
            WeatherWindUnit = Lower(WeatherWindUnit, "auto") switch
            {
                "mph" => "mph", "m/s" => "m/s", "km/h" => "km/h",
                _ => System.Globalization.RegionInfo.CurrentRegion.IsMetric ? "km/h" : "mph",
            },
            WorldClocks = (WorldClocks ?? DefaultWorldClocks).Where(w => !string.IsNullOrWhiteSpace(w?.Zone)).Take(3).ToArray(),
            WorldClockLayout = Lower(WorldClockLayout, "list") == "big" ? "big" : "list",
            WorldClockCycleSeconds = Math.Clamp(WorldClockCycleSeconds, 2, 120),
            SystemMemoryUnit = Lower(SystemMemoryUnit, "percent") == "gb" ? "gb" : "percent",
            SonarStreamerMix = Lower(SonarStreamerMix, "streaming") == "monitoring" ? "monitoring" : "streaming",
            BatteryDevices = (BatteryDevices ?? Array.Empty<BatteryPick>()).Where(b => !string.IsNullOrWhiteSpace(b?.Device)).ToArray(),
            NotificationApps = (NotificationApps ?? Array.Empty<NotificationPick>()).Where(a => !string.IsNullOrWhiteSpace(a?.App)).ToArray(),
            NotificationPopupSeconds = Math.Clamp(NotificationPopupSeconds, 1, 30),
        };
    }

    public static readonly string[] SystemSlots = { "cpu", "gpu", "ram", "vram", "fps", "none" };

    public static readonly WorldClock[] DefaultWorldClocks = { new("America/New_York"), new("Europe/London"), new("Asia/Tokyo") };

    private static string Slot(string? v, string fallback) => SystemSlots.Contains(Lower(v, fallback)) ? Lower(v, fallback) : fallback;

    /// <summary>Lower-cases the binds, drops ones that can't work, and keeps the first bind of each key.</summary>
    private Keybind[] NormalizeKeybinds()
    {
        var list = new List<Keybind>();
        foreach (var b in Keybinds ?? (ScreenCycleKeys ? DefaultKeybinds : Array.Empty<Keybind>()))
        {
            if (b is null) continue;
            string key = (b.Key ?? "").Trim().ToUpperInvariant();
            var n = new Keybind(key, Lower(b.Screen, "playing"), Lower(b.Action, "next"));
            if (Hotkeys.KeyCode(key) == 0 || n.Screen is not ("playing" or "idle") || (!n.IsTimer && (n.Step == 0 || n.Words.Length > 2 || (n.Words.Length == 2 && !n.IsCategory))))
            {
                Log.Write($"config.json: ignoring keybind {b.Key} -> {b.Screen} {b.Action}");
                continue;
            }
            if (list.All(o => o.Key != key)) list.Add(n);
        }
        return list.ToArray();
    }

    /// <summary>Screens the setting may pick for "playing" or "idle".</summary>
    public static bool ValidScreen(string target, string screen) =>
        Animations.IsKnown(screen) || screen == "clock" || UtilityScreens.IsKnown(screen) || (target == "playing" && screen == "info");

    /// <summary>
    /// The next (step +1) or previous (-1) screen for the cycle keys, wrapping around. "cycle" itself
    /// isn't a stop: from it, forward goes to the first screen and back to the last.
    /// </summary>
    public static string NextScreen(string target, string current, int step, string? category = null)
    {
        // Only the category's screens; from a screen outside it, forward = its first, back = its last.
        var order = ScreensIn(target, category ?? "aio");
        if (order.Length == 0) return current;
        int i = Array.IndexOf(order, current);
        if (i < 0) return step > 0 ? order[0] : order[^1];
        return order[((i + step) % order.Length + order.Length) % order.Length];
    }

    /// <summary>
    /// A cycle key changed the playing/idle screen: write just that value into config.json, keeping
    /// everything else (comments included) as it is. Atomic, so the hub never reads half a file.
    /// </summary>
    public static void SaveScreen(string key, string value)
    {
        try
        {
            string text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "{\n}\n";
            var re = new System.Text.RegularExpressions.Regex("^(\\s*\"" + key + "\"\\s*:\\s*)\"[^\"]*\"", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (re.IsMatch(text)) text = re.Replace(text, m => m.Groups[1].Value + "\"" + value + "\"", 1);
            else
            {
                int open = text.IndexOf('{');
                text = text.Insert(open + 1, $"\n  \"{key}\": \"{value}\",");
            }
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            // Flux may be reading the file this very moment, which blocks replacing it: try again shortly.
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(tmp, FilePath, overwrite: true); break; }
                catch (IOException) when (attempt < 5) { Thread.Sleep(40); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(40); }
            }
        }
        catch (Exception ex) { Log.Write($"Could not save {key} to config.json: " + ex.Message); }
    }

    internal static string Lower(string? v, string fallback) =>
        string.IsNullOrWhiteSpace(v) ? fallback : v.Trim().ToLowerInvariant();

    private static string Warn(string key, string value, string fallback)
    {
        Log.Write($"config.json: unknown {key} \"{value}\", using \"{fallback}\"");
        return fallback;
    }
}

/// <summary>
/// One hotkey from "keybinds": Key = F13..F24, Screen = "playing" or "idle", Action = "next" / "previous"
/// (the next screen in that screen's category filter) or "next category" / "previous category" (changes
/// the filter: AIO, utility, animated, visualizer).
/// </summary>
public record Keybind(string Key = "", string Screen = "playing", string Action = "next")
{
    internal string[] Words => (Action ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    public int Step => Words.FirstOrDefault() switch { "next" => 1, "previous" => -1, _ => 0 };
    public bool IsCategory => Words.Length == 2 && Words[1] == "category";
    /// <summary>"timer start/pause", "timer reset", "timer skip" or "timer mode": works whatever the screen shows.</summary>
    public bool IsTimer => Action is "timer start/pause" or "timer reset" or "timer skip" or "timer mode";
}

/// <summary>A device for the battery screen, by the name Ambient found it under (see detected.json).</summary>
public record BatteryPick(string Device = "");

/// <summary>An app whose notifications count, by the name Windows shows for it.</summary>
public record NotificationPick(string App = "");

/// <summary>One place on the world clock: an IANA time zone such as "Asia/Tokyo".</summary>
public record WorldClock(string Zone = "", string Name = "");
