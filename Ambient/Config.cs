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
    string IdleCategory = "aio")
{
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
        "aio" => (target == "playing" ? new[] { "info", "clock" } : new[] { "clock" }).Concat(Animations.Names).ToArray(),
        "utility" => target == "playing" ? new[] { "info", "clock" } : new[] { "clock" },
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
            return (JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), JsonOptions) ?? new Config()).Normalize();
        }
        catch (Exception ex)
        {
            Log.Write("Could not read config.json (keeping previous settings): " + ex.Message);
            return null;
        }
    }

    /// <summary>Lower-cases the option strings and clamps numbers, so the rest of the app can trust the values.</summary>
    public Config Normalize()
    {
        string playing = Lower(PlayingScreen, "info"), idle = Lower(IdleScreen, "clock"), time = Lower(TimeDisplay, "elapsed/total");
        return this with
        {
            PlayingScreen = ValidScreen("playing", playing) ? playing : Warn("playingScreen", playing, "info"),
            IdleScreen = idle == "clock" || Animations.IsKnown(idle) ? idle : Warn("idleScreen", idle, "clock"),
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
        };
    }

    /// <summary>Lower-cases the binds, drops ones that can't work, and keeps the first bind of each key.</summary>
    private Keybind[] NormalizeKeybinds()
    {
        var list = new List<Keybind>();
        foreach (var b in Keybinds ?? (ScreenCycleKeys ? DefaultKeybinds : Array.Empty<Keybind>()))
        {
            if (b is null) continue;
            string key = (b.Key ?? "").Trim().ToUpperInvariant();
            var n = new Keybind(key, Lower(b.Screen, "playing"), Lower(b.Action, "next"));
            if (Hotkeys.KeyCode(key) == 0 || n.Screen is not ("playing" or "idle") || n.Step == 0 || n.Words.Length > 2 || (n.Words.Length == 2 && !n.IsCategory))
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
        Animations.IsKnown(screen) || screen == "clock" || (target == "playing" && screen == "info");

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
            File.Move(tmp, FilePath, overwrite: true);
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
}
