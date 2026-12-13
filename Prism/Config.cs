using System.Globalization;
using System.Text.Json;

namespace Prism;

/// <summary>
/// Settings from config.json (next to the exe). Every property has a default, so the file can list
/// only what you change. See README.md for what each setting does.
/// </summary>
public record Config(
    string Effect = "spectrum",
    string Color = "blue",
    string CustomColor = "#00A0FF",
    int Brightness = 100,
    string Reactive = "off",
    string ReactiveStyle = "color",
    string ReactiveCycle = "from-key",
    string ReactiveColor = "#FFFFFF",
    int ReactiveFadeMs = 500,
    string IdleEffect = "active",
    string IdleColor = "#FF0078",
    int IdleMinutes = 5,
    int SleepBrightness = 0,
    string FusionTopColor = "#FF00E6",
    string FusionBottomColor = "#FFEA00",
    string FusionSweepColor = "#FF0000",
    string FusionMotion = "flow",
    string FusionLeadColor = "#C00000",
    int FusionSweepWidth = 2,
    int FusionLeadWidth = 1,
    int FusionSweepSlant = 1,
    string FlowMotion = "flow",
    string FlowColor1 = "#FF0000",
    string FlowColor2 = "#FF00E6",
    string FlowColor3 = "#FFEA00",
    string SpectrumColors = "custom",
    int SpectrumCount = 2,
    string SpectrumColor1 = "#FF0080",
    string SpectrumColor2 = "#00FF2B",
    string SpectrumColor3 = "#00A0FF",
    string SpectrumColor4 = "#FFC800",
    string SpectrumColor5 = "#8C00FF",
    string SpectrumColor6 = "#FF5000",
    string SpectrumBlend = "wheel",
    int SpectrumHold = 60,
    string SpectrumDirection = "right",
    int SpectrumSize = 100,
    int SpectrumSpeed = 70,
    int FusionSpeed = 70,
    string SplitColors = "rainbow",
    string SplitColor = "#FF0000",
    string SplitDirection = "out",
    int SplitWidth = 3,
    int SplitTrail = 0,
    string SplitBackground = "#000000",
    int SplitSpeed = 70,
    string SnowColor = "#FFFFFF",
    string SnowBackground = "#000A1E",
    int SnowDensity = 4,
    int SnowTrail = 1,
    int SnowSpeed = 70,
    string AudioStyle = "meter",
    string AudioSource = "all",
    string AudioLowColor = "#00FF00",
    string AudioMidColor = "#FF8000",
    string AudioHighColor = "#FF0000",
    string AudioIdleColor = "#FFFFFF",
    int AudioIdleBrightness = 100,
    int AudioScale = 5,
    int AudioDecay = 5,
    int AudioScrollScale = 5,
    string AudioPulseSource = "loudness",
    string AudioPulseShape = "whole",
    string AudioPulseColors = "levels",
    string AudioPulseColor = "#FF00E6",
    string AudioRippleOrigin = "center",
    string AudioRippleTrigger = "bass",
    int AudioRippleSpeed = 5,
    int AudioRippleWidth = 2,
    string AudioRippleColors = "levels",
    string AudioRippleColor = "#00A0FF",
    int AudioBeatSensitivity = 5,
    Dictionary<string, KeyEffect>? KeyEffects = null)
{
    /// <summary>Keys with their own Active effect ("keyEffects" ... "active"), validated: bitmap index, effect and (for solid) colour.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public KeyLook[] KeyList { get; init; } = Array.Empty<KeyLook>();

    /// <summary>Keys with their own Idle effect ("keyEffects" ... "idle").</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public KeyLook[] IdleKeyList { get; init; } = Array.Empty<KeyLook>();

    /// <summary>Per key (bitmap order): its own reactivity ("keyEffects" ... "reactive"), or null = the keyboard's.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public KeyReactive?[] ReactiveKeys { get; init; } = new KeyReactive?[KeyFrame.Count];

    /// <summary>Per key: its own brightness (0-100) while the monitor is off, or -1 = sleepBrightness.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int[] SleepKeys { get; init; } = Enumerable.Repeat(-1, KeyFrame.Count).ToArray();

    /// <summary>Effects a key can have in "keyEffects" (its Active and Idle parts).</summary>
    public static readonly string[] KeyEffectNames = { "solid", "spectrum", "color-fusion", "rainbow-split", "snowfall", "audio-visualizer", "off" };

    /// <summary>
    /// The speed (1-100) an effect runs at: each moving effect has its own (spectrumSpeed, fusionSpeed, splitSpeed,
    /// default 70), so presets keep them. (An old "effectSpeed" in config.json is ignored.)
    /// </summary>
    public int SpeedOf(string effect) => effect switch
    {
        "spectrum" => SpectrumSpeed,
        "color-fusion" => FusionSpeed,
        "rainbow-split" => SplitSpeed,
        "snowfall" => SnowSpeed,
        _ => 70,
    };

    /// <summary>True if the Active layer moves: the main effect, or an effect a key has.</summary>
    public bool ActiveAnimated => Effects.IsAnimated(Effect) || KeyList.Any(k => Effects.IsAnimated(k.Effect));

    /// <summary>True if there is an Idle layer: an idle effect, or keys with their own idle effect.</summary>
    public bool IdleLayerOn => IdleEffect != "active" || IdleKeyList.Length > 0;

    /// <summary>True if the Idle layer moves.</summary>
    public bool IdleAnimated => (IdleEffect == "active" ? ActiveAnimated : Effects.IsAnimated(IdleEffect)) || IdleKeyList.Any(k => Effects.IsAnimated(k.Effect));

    /// <summary>True if any key lights when pressed: the keyboard's reactive is on, or a key has its own "keypress".</summary>
    public bool ReactiveAny => Reactive != "off" || ReactiveKeys.Any(k => k?.Mode == "keypress");

    /// <summary>What key i does when pressed: its own setting, or the keyboard's.</summary>
    public KeyReactive ReactiveFor(int i) => ReactiveKeys[i] ?? KeyboardReactive;

    /// <summary>The keyboard's own reactivity (set by Normalize).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public KeyReactive KeyboardReactive { get; init; } = new("off", "color", new Rgb(255, 255, 255), 500);

    /// <summary>The longest fade any key can have (the keyboard's, or a key's own).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int MaxFadeMs { get; init; } = 500;

    /// <summary>True if anything can still be seen while the monitor is off.</summary>
    public bool SleepAnyLit => SleepBrightness > 0 || SleepKeys.Any(b => b > 0);

    /// <summary>Key input is needed for reactive keys or for the Idle timer.</summary>
    public bool NeedsKeys => ReactiveAny || IdleLayerOn;

    public static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "config.json");

    /// <summary>The named colours for "color" (plus "custom", which uses customColor).</summary>
    public static readonly Dictionary<string, Rgb> Presets = new()
    {
        ["red"] = new(255, 0, 0),
        ["orange"] = new(255, 80, 0),
        ["yellow"] = new(255, 200, 0),
        ["green"] = new(0, 255, 0),
        ["cyan"] = new(0, 255, 200),
        ["blue"] = new(0, 60, 255),
        ["purple"] = new(140, 0, 255),
        ["pink"] = new(255, 0, 120),
        ["white"] = new(255, 255, 255),
        ["off"] = new(0, 0, 0),
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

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
    public static Config? TryLoad(string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!File.Exists(path)) return new Config().Normalize();
            return (JsonSerializer.Deserialize<Config>(File.ReadAllText(path), JsonOptions) ?? new Config()).Normalize();
        }
        catch (Exception ex)
        {
            Log.Write("Could not read config.json (keeping previous settings): " + ex.Message);
            return null;
        }
    }

    public Config Normalize()
    {
        string effect = (Effect ?? "").Trim().ToLowerInvariant();
        bool fromFlow = effect is "fusion" or "fusion-flow"; // Fusion flow is now Color Fusion's Flow / Sweep motion
        if (fromFlow) effect = "color-fusion";
        // Rainbow and Pink-green are now Spectrum (rainbow colours, or custom colours that default to pink and green).
        string spectrumFrom = effect is "rainbow" or "pink-green" ? effect : "";
        if (spectrumFrom != "") effect = "spectrum";
        if (!Effects.IsKnown(effect))
        {
            Log.Write($"config.json: unknown effect \"{Effect}\", using \"spectrum\"");
            effect = "spectrum";
        }
        string color = (Color ?? "").Trim().ToLowerInvariant();
        if (color != "custom" && !Presets.ContainsKey(color))
        {
            Log.Write($"config.json: unknown color \"{Color}\", using \"blue\"");
            color = "blue";
        }
        string custom = (CustomColor ?? "").Trim();
        if (!Rgb.TryParse(custom, out _))
        {
            Log.Write($"config.json: customColor \"{CustomColor}\" isn't #RRGGBB, using #00A0FF");
            custom = "#00A0FF";
        }
        string reactive = (Reactive ?? "").Trim().ToLowerInvariant();
        if (!Prism.Reactive.IsKnown(reactive))
        {
            Log.Write($"config.json: unknown reactive \"{Reactive}\", using \"off\"");
            reactive = "off";
        }
        string style = (ReactiveStyle ?? "").Trim().ToLowerInvariant();
        style = Prism.Reactive.StyleAlias(style);
        if (Array.IndexOf(Prism.Reactive.Styles, style) < 0)
        {
            Log.Write($"config.json: unknown reactiveStyle \"{ReactiveStyle}\", using \"color\"");
            style = "color";
        }
        string cycle = (ReactiveCycle ?? "").Trim().ToLowerInvariant();
        if (Array.IndexOf(Prism.Reactive.Cycles, cycle) < 0)
        {
            Log.Write($"config.json: unknown reactiveCycle \"{ReactiveCycle}\", using \"from-key\"");
            cycle = "from-key";
        }
        string reactiveColor = (ReactiveColor ?? "").Trim();
        if (!Rgb.TryParse(reactiveColor, out _))
        {
            Log.Write($"config.json: reactiveColor \"{ReactiveColor}\" isn't #RRGGBB, using #FFFFFF");
            reactiveColor = "#FFFFFF";
        }
        string idle = (IdleEffect ?? "").Trim().ToLowerInvariant();
        if (idle is "rainbow" or "pink-green" && spectrumFrom == "") spectrumFrom = idle;
        idle = EffectAlias(idle);
        if (Array.IndexOf(IdleEffects, idle) < 0)
        {
            Log.Write($"config.json: unknown idleEffect \"{IdleEffect}\", using \"active\"");
            idle = "active";
        }
        string idleColor = (IdleColor ?? "").Trim();
        if (!Rgb.TryParse(idleColor, out _))
        {
            Log.Write($"config.json: idleColor \"{IdleColor}\" isn't #RRGGBB, using #FF0078");
            idleColor = "#FF0078";
        }
        string motion = (FusionMotion ?? "").Trim().ToLowerInvariant();
        if (fromFlow) motion = (FlowMotion ?? "").Trim().ToLowerInvariant() == "sweep" ? "sweep" : "flow";
        if (motion is not ("fade" or "flow" or "sweep"))
        {
            Log.Write($"config.json: unknown fusionMotion \"{FusionMotion}\", using \"flow\"");
            motion = "flow";
        }
        // An old Fusion flow config keeps its colours: colour 1 was the sweep, 2 the top rows, 3 the bottom rows.
        string top = fromFlow ? FlowColor2 : FusionTopColor, bottom = fromFlow ? FlowColor3 : FusionBottomColor;
        string sweepColor = fromFlow ? FlowColor1 : FusionSweepColor;
        string spectrumColors = spectrumFrom switch
        {
            "rainbow" => "rainbow",
            "pink-green" => "custom",
            _ => (SpectrumColors ?? "").Trim().ToLowerInvariant(),
        };
        if (spectrumColors is not ("rainbow" or "custom"))
        {
            Log.Write($"config.json: unknown spectrumColors \"{SpectrumColors}\", using \"custom\"");
            spectrumColors = "custom";
        }
        string blend = (SpectrumBlend ?? "").Trim().ToLowerInvariant();
        if (blend is not ("wheel" or "shortest" or "mix" or "solid"))
        {
            Log.Write($"config.json: unknown spectrumBlend \"{SpectrumBlend}\", using \"wheel\"");
            blend = "wheel";
        }
        string direction = (SpectrumDirection ?? "").Trim().ToLowerInvariant();
        if (Array.IndexOf(SpectrumDirections, direction) < 0)
        {
            Log.Write($"config.json: unknown spectrumDirection \"{SpectrumDirection}\", using \"right\"");
            direction = "right";
        }
        string audioStyle = (AudioStyle ?? "").Trim().ToLowerInvariant();
        if (Array.IndexOf(AudioVisualizer.Styles, audioStyle) < 0)
        {
            Log.Write($"config.json: unknown audioStyle \"{AudioStyle}\", using \"meter\"");
            audioStyle = "meter";
        }
        string audioSource = (AudioSource ?? "").Trim().ToLowerInvariant();
        if (Array.IndexOf(AudioVisualizer.Sources, audioSource) < 0)
        {
            Log.Write($"config.json: unknown audioSource \"{AudioSource}\", using \"all\"");
            audioSource = "all";
        }
        // Per-key settings: "index": {"active": {effect, color}, "reactive": {mode, style, color}, "idle": {effect, color},
        // "sleep": {brightness}}, each part optional (missing = the keyboard's). The old flat form {effect, color} is
        // the Active part. Bad parts are dropped (logged); the rest of the key is kept.
        var keyList = new List<KeyLook>();
        var idleKeyList = new List<KeyLook>();
        var reactiveKeys = new KeyReactive?[KeyFrame.Count];
        var sleepKeys = Enumerable.Repeat(-1, KeyFrame.Count).ToArray();
        var keyEffects = new Dictionary<string, KeyEffect>();
        Rgb reactiveRgb = Rgb.TryParse(reactiveColor, out var rr) ? rr : new Rgb(255, 255, 255);
        int fadeMs = Math.Clamp(ReactiveFadeMs, 50, 5000), maxFade = fadeMs;
        foreach (var (k, v) in KeyEffects ?? new())
        {
            if (!int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 0 || index >= KeyFrame.Count)
            { Log.Write($"config.json: keyEffects: \"{k}\" isn't a key index (0-131), ignored"); continue; }
            if (v is null) continue;
            string ks = index.ToString(CultureInfo.InvariantCulture);
            var activeIn = v.Active ?? (v.Effect != null ? new KeyPart(v.Effect, v.Color) : null); // old flat form
            var active = KeyPartOf(activeIn, ks, "active", keyList, index);
            var idlePart = KeyPartOf(v.Idle, ks, "idle", idleKeyList, index);

            KeyReactivePart? react = null;
            if (v.Reactive is { } r)
            {
                string mode = (r.Mode ?? "").Trim().ToLowerInvariant();
                string rs = Prism.Reactive.StyleAlias((r.Style ?? style).Trim().ToLowerInvariant());
                string? rc = r.Color?.Trim();
                if (mode is not ("off" or "keypress"))
                    Log.Write($"config.json: keyEffects \"{k}\": unknown reactive mode \"{r.Mode}\", ignored");
                else if (Array.IndexOf(Prism.Reactive.Styles, rs) < 0)
                    Log.Write($"config.json: keyEffects \"{k}\": unknown reactive style \"{r.Style}\", ignored");
                else if (rc != null && !Rgb.TryParse(rc, out _))
                    Log.Write($"config.json: keyEffects \"{k}\": reactive colour \"{r.Color}\" isn't #RRGGBB, ignored");
                else
                {
                    // fadeMs: the key's own fade time; missing = the keyboard's.
                    int? fade = r.FadeMs is int f ? Math.Clamp(f, 50, 5000) : null;
                    bool on = mode == "keypress";
                    react = new KeyReactivePart(mode, on ? rs : null, on ? rc : null, on ? fade : null);
                    reactiveKeys[index] = new KeyReactive(mode, rs, rc != null && Rgb.TryParse(rc, out var c) ? c : reactiveRgb, fade ?? fadeMs);
                    if (on && fade > maxFade) maxFade = fade.Value;
                }
            }

            KeySleep? sleep = null;
            if (v.Sleep is { } s)
            {
                if (s.Brightness is not int b || b < 0 || b > 100)
                    Log.Write($"config.json: keyEffects \"{k}\": sleep brightness \"{s.Brightness}\" isn't 0-100, ignored");
                else { sleep = new KeySleep(b); sleepKeys[index] = b; }
            }

            if (active != null || idlePart != null || react != null || sleep != null)
                keyEffects[ks] = new KeyEffect(null, null, active, react, idlePart, sleep);
        }
        var result = this with
        {
            KeyEffects = keyEffects, KeyList = keyList.ToArray(), IdleKeyList = idleKeyList.ToArray(),
            ReactiveKeys = reactiveKeys, SleepKeys = sleepKeys, MaxFadeMs = maxFade,
            KeyboardReactive = new KeyReactive(reactive, style, reactiveRgb, fadeMs),
            SpectrumColors = spectrumColors, SpectrumCount = Math.Clamp(SpectrumCount, 2, 6),
            SpectrumColor1 = HexOr(SpectrumColor1, "#FF0080"), SpectrumColor2 = HexOr(SpectrumColor2, "#00FF2B"),
            SpectrumColor3 = HexOr(SpectrumColor3, "#00A0FF"), SpectrumColor4 = HexOr(SpectrumColor4, "#FFC800"),
            SpectrumColor5 = HexOr(SpectrumColor5, "#8C00FF"), SpectrumColor6 = HexOr(SpectrumColor6, "#FF5000"),
            SpectrumBlend = blend, SpectrumHold = Math.Clamp(SpectrumHold, 0, 90),
            SpectrumDirection = direction, SpectrumSize = Math.Clamp(SpectrumSize, 25, 400),
            FusionMotion = motion,
            FusionTopColor = HexOr(top, "#FF00E6"), FusionBottomColor = HexOr(bottom, "#FFEA00"),
            FusionSweepColor = HexOr(sweepColor, "#FF0000"), FusionLeadColor = HexOr(FusionLeadColor, "#C00000"),
            FusionSweepWidth = Math.Clamp(FusionSweepWidth, 1, 6), FusionLeadWidth = Math.Clamp(FusionLeadWidth, 0, 4), FusionSweepSlant = Math.Clamp(FusionSweepSlant, 0, 3),
            FlowMotion = (FlowMotion ?? "").Trim().ToLowerInvariant() == "sweep" ? "sweep" : "flow",
            FlowColor1 = HexOr(FlowColor1, "#FF0000"), FlowColor2 = HexOr(FlowColor2, "#FF00E6"), FlowColor3 = HexOr(FlowColor3, "#FFEA00"),
            IdleEffect = idle, IdleColor = idleColor,
            IdleMinutes = Math.Clamp(IdleMinutes, 1, 120),
            SleepBrightness = Math.Clamp(SleepBrightness, 0, 100),
            Effect = effect, Color = color, CustomColor = custom,
            SpectrumSpeed = Math.Clamp(SpectrumSpeed, 1, 100), FusionSpeed = Math.Clamp(FusionSpeed, 1, 100),
            SplitSpeed = Math.Clamp(SplitSpeed, 1, 100),
            SplitColors = (SplitColors ?? "").Trim().ToLowerInvariant() == "custom" ? "custom" : "rainbow",
            SplitColor = HexOr(SplitColor, "#FF0000"), SplitBackground = HexOr(SplitBackground, "#000000"),
            SplitDirection = (SplitDirection ?? "").Trim().ToLowerInvariant() is "in" or "bounce" ? SplitDirection!.Trim().ToLowerInvariant() : "out",
            SplitWidth = Math.Clamp(SplitWidth, 1, 6), SplitTrail = Math.Clamp(SplitTrail, 0, 8),
            SnowColor = HexOr(SnowColor, "#FFFFFF"), SnowBackground = HexOr(SnowBackground, "#000A1E"),
            SnowDensity = Math.Clamp(SnowDensity, 1, 10), SnowTrail = Math.Clamp(SnowTrail, 0, 3), SnowSpeed = Math.Clamp(SnowSpeed, 1, 100),
            AudioStyle = audioStyle, AudioSource = audioSource,
            AudioLowColor = HexOr(AudioLowColor, "#00FF00"), AudioMidColor = HexOr(AudioMidColor, "#FF8000"),
            AudioHighColor = HexOr(AudioHighColor, "#FF0000"), AudioIdleColor = HexOr(AudioIdleColor, "#FFFFFF"),
            AudioIdleBrightness = Math.Clamp(AudioIdleBrightness, 0, 100),
            AudioScale = Math.Clamp(AudioScale, 1, 10), AudioDecay = Math.Clamp(AudioDecay, 1, 10),
            AudioScrollScale = Math.Clamp(AudioScrollScale, 1, 10),
            AudioPulseSource = OneOf(AudioPulseSource, "audioPulseSource", "loudness", "bass", "beat"),
            AudioPulseShape = OneOf(AudioPulseShape, "audioPulseShape", "whole", "center", "bottom"),
            AudioPulseColors = OneOf(AudioPulseColors, "audioPulseColors", "levels", "custom", "rainbow"),
            AudioPulseColor = HexOr(AudioPulseColor, "#FF00E6"),
            AudioRippleOrigin = OneOf(AudioRippleOrigin, "audioRippleOrigin", "center", "bottom", "sides", "random"),
            AudioRippleTrigger = OneOf(AudioRippleTrigger, "audioRippleTrigger", "bass", "any"),
            AudioRippleSpeed = Math.Clamp(AudioRippleSpeed, 1, 10), AudioRippleWidth = Math.Clamp(AudioRippleWidth, 1, 4),
            AudioRippleColors = OneOf(AudioRippleColors, "audioRippleColors", "levels", "custom", "rainbow"),
            AudioRippleColor = HexOr(AudioRippleColor, "#00A0FF"),
            AudioBeatSensitivity = Math.Clamp(AudioBeatSensitivity, 1, 10),
            Brightness = Math.Clamp(Brightness, 0, 100),
            Reactive = reactive, ReactiveStyle = style, ReactiveCycle = cycle, ReactiveColor = reactiveColor,
            ReactiveFadeMs = fadeMs,
        };
        // Keys with their own effect settings ("settings"): the keyboard's config with those settings on top,
        // one per distinct set of settings (keys that share them are drawn together).
        if (keyList.Any(k => k.Settings != null) || idleKeyList.Any(k => k.Settings != null))
        {
            var variants = new Dictionary<string, Config>();
            KeyLook[] WithOwn(List<KeyLook> list) => list.Select(k => k.Settings is { } js
                ? k with { Own = variants.TryGetValue(js, out var v) ? v : variants[js] = result.WithSettings(js) } : k).ToArray();
            result = result with { KeyList = WithOwn(keyList), IdleKeyList = WithOwn(idleKeyList) };
        }
        return result;
    }

    private static readonly JsonSerializerOptions VariantOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Settings a key can't change for itself: what it is, the per-key and preset data, and the audio source (Spectra
    /// listens to one source at a time).
    /// </summary>
    private static readonly HashSet<string> NotPerKey = new(StringComparer.OrdinalIgnoreCase) { "effect", "keyEffects", "brightness", "idleEffect", "profiles", "profile", "audioSource" };

    /// <summary>This config with a key's own settings (a JSON object of config.json settings) on top, normalized.</summary>
    private Config WithSettings(string json)
    {
        try
        {
            var node = JsonSerializer.SerializeToNode(this with { KeyEffects = null }, VariantOptions)!.AsObject();
            foreach (var (k, v) in (System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject)!)
            {
                if (NotPerKey.Contains(k)) continue;
                string? name = node.Select(p => p.Key).FirstOrDefault(n => string.Equals(n, k, StringComparison.OrdinalIgnoreCase));
                if (name != null) node[name] = v?.DeepClone();
            }
            return (node.Deserialize<Config>(JsonOptions) ?? this).Normalize();
        }
        catch (Exception ex)
        {
            Log.Write("config.json: a key's own settings couldn't be read (" + ex.Message + "), using the keyboard's");
            return this;
        }
    }

    /// <summary>A key's Active or Idle part, validated (null = none or dropped); good ones go into list.</summary>
    private static KeyPart? KeyPartOf(KeyPart? p, string key, string layer, List<KeyLook> list, int index)
    {
        if (p is null) return null;
        string e = EffectAlias((p.Effect ?? "").Trim().ToLowerInvariant());
        if (Array.IndexOf(KeyEffectNames, e) < 0)
        { Log.Write($"config.json: keyEffects \"{key}\" {layer}: unknown effect \"{p.Effect}\", ignored"); return null; }
        Rgb c = default;
        string? hex = null;
        if (e == "solid")
        {
            if (!Rgb.TryParse(p.Color ?? "", out c))
            { Log.Write($"config.json: keyEffects \"{key}\" {layer}: colour \"{p.Color}\" isn't #RRGGBB, ignored"); return null; }
            hex = p.Color!.Trim();
        }
        // "settings": the key's own effect settings (e.g. {"spectrumDirection": "out"}); only for moving effects.
        string? settings = Effects.IsAnimated(e) && p.Settings is { Count: > 0 } st ? JsonSerializer.Serialize(st) : null;
        list.Add(new KeyLook(index, e, c, settings));
        return new KeyPart(e, hex, settings != null ? p.Settings : null);
    }

    /// <summary>Old effect names: Rainbow and Pink-green are now Spectrum, Fusion flow is Color Fusion.</summary>
    public static string EffectAlias(string e) => e switch
    {
        "rainbow" or "pink-green" => "spectrum",
        "fusion" or "fusion-flow" => "color-fusion",
        _ => e,
    };

    /// <summary>The chosen colour, before brightness.</summary>
    public Rgb BaseColor => Color == "custom" && Rgb.TryParse(CustomColor, out var c) ? c : Presets[Color];

    /// <summary>A per-effect colour setting: the value if it's #RRGGBB, else the default (logged).</summary>
    private static string HexOr(string? value, string fallback)
    {
        string v = (value ?? "").Trim();
        if (Rgb.TryParse(v, out _)) return v;
        Log.Write($"config.json: colour \"{value}\" isn't #RRGGBB, using {fallback}");
        return fallback;
    }

    /// <summary>A choice setting: the value if it's one of <paramref name="allowed"/> (the first is the default), else the default (logged).</summary>
    private static string OneOf(string? value, string name, params string[] allowed)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        if (Array.IndexOf(allowed, v) >= 0) return v;
        Log.Write($"config.json: unknown {name} \"{value}\", using \"{allowed[0]}\"");
        return allowed[0];
    }

    /// <summary>A normalized #RRGGBB setting as a colour.</summary>
    public Rgb Hex(string value) => Rgb.TryParse(value, out var c) ? c : default;

    /// <summary>Idle layer choices: "active" = no idle layer (keep showing Active), "off" = lights off, or an effect.</summary>
    public static readonly string[] IdleEffects = { "active", "off", "solid", "spectrum", "color-fusion", "rainbow-split", "snowfall", "audio-visualizer" };

    /// <summary>Which way Spectrum's bands move.</summary>
    public static readonly string[] SpectrumDirections = { "right", "left", "down", "up", "out", "in", "whole" };

    /// <summary>Spectrum's custom colours: the first spectrumCount of spectrumColor1-6.</summary>
    public Rgb[] SpectrumPalette()
    {
        string[] all = { SpectrumColor1, SpectrumColor2, SpectrumColor3, SpectrumColor4, SpectrumColor5, SpectrumColor6 };
        int n = Math.Clamp(SpectrumCount, 2, 6);
        var c = new Rgb[n];
        for (int i = 0; i < n; i++) c[i] = Hex(all[i]);
        return c;
    }

    /// <summary>The idle colour (for idleEffect "solid"), before brightness.</summary>
    public Rgb IdleRgb => Rgb.TryParse(IdleColor, out var c) ? c : new Rgb(255, 0, 120);

    /// <summary>The reactive colour, before brightness.</summary>
    public Rgb ReactiveRgb => Rgb.TryParse(ReactiveColor, out var c) ? c : new Rgb(255, 255, 255);
}

/// <summary>
/// One key's entry in "keyEffects": what it does on each layer (a missing part = the keyboard's). Effect and
/// Color are the old flat form (read as the Active part).
/// </summary>
public sealed record KeyEffect(string? Effect = null, string? Color = null, KeyPart? Active = null,
    KeyReactivePart? Reactive = null, KeyPart? Idle = null, KeySleep? Sleep = null);

/// <summary>A key's Active or Idle part: an effect, its colour for "solid", and its own effect settings (null = the keyboard's).</summary>
public sealed record KeyPart(string? Effect = null, string? Color = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, JsonElement>? Settings = null);

/// <summary>
/// A key with its own look on a layer, resolved: effect, colour (solid), its settings as JSON (null = the keyboard's)
/// and the config they make (<see cref="Own"/>, null = the keyboard's).
/// </summary>
public readonly record struct KeyLook(int Index, string Effect, Rgb Color, string? Settings = null, Config? Own = null);

/// <summary>A key's Reactive part as written: "off" (never lights) or "keypress" with a style and colour.</summary>
public sealed record KeyReactivePart(string? Mode = null, string? Style = null, string? Color = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? FadeMs = null);

/// <summary>A key's Sleep part: its brightness (0-100) while the monitor is off.</summary>
public sealed record KeySleep(int? Brightness = null);

/// <summary>What a key does when pressed, resolved: mode "off" or "keypress", style, colour and fade time (ms).</summary>
public sealed record KeyReactive(string Mode, string Style, Rgb Color, int FadeMs);

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public Rgb(int r, int g, int b) : this((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255)) { }

    public Rgb Scale(double k) => new((int)Math.Round(R * k), (int)Math.Round(G * k), (int)Math.Round(B * k));

    /// <summary>a at k = 0, b at k = 1.</summary>
    public static Rgb Lerp(Rgb a, Rgb b, double k) =>
        new((int)Math.Round(a.R + (b.R - a.R) * k), (int)Math.Round(a.G + (b.G - a.G) * k), (int)Math.Round(a.B + (b.B - a.B) * k));

    /// <summary>Fully saturated, full value colour for a hue in degrees (any value; wraps).</summary>
    public static Rgb FromHue(double h)
    {
        h = (h % 360 + 360) % 360 / 60;
        double x = 1 - Math.Abs(h % 2 - 1);
        (double r, double g, double b) = (int)h switch
        {
            0 => (1.0, x, 0.0), 1 => (x, 1.0, 0.0), 2 => (0.0, 1.0, x), 3 => (0.0, x, 1.0), 4 => (x, 0.0, 1.0), _ => (1.0, 0.0, x),
        };
        return new Rgb((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
    }

    /// <summary>The hue in degrees; false for black, white and greys (no clear hue).</summary>
    public bool TryHue(out double hue)
    {
        hue = 0;
        int max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
        if (max == 0 || max - min < max * 0.15) return false;
        double d = max - min;
        double h = max == R ? (G - B) / d % 6 : max == G ? (B - R) / d + 2 : (R - G) / d + 4;
        hue = (h * 60 + 360) % 360;
        return true;
    }

    public static bool TryParse(string s, out Rgb c)
    {
        c = default;
        s = s.Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
        c = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}
