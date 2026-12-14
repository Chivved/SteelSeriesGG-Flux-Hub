using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;

namespace Flux;

/// <summary>One key on the drawn keyboard (from the app's layout), in key units.</summary>
public sealed record KeyRect(int Index, string Label, double X, double Y, double W, double H);

/// <summary>The physical keyboard as the app describes it (its "layoutArgs" output).</summary>
public sealed class KeyLayout
{
    public string Board { get; init; } = "";
    public double Width { get; init; }
    public double Height { get; init; }
    public List<KeyRect> Keys { get; } = new();
    public List<KeyRect> Decor { get; } = new();

    public static KeyLayout Parse(string json)
    {
        var o = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("layout isn't a JSON object");
        static double D(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : 0;
        var l = new KeyLayout { Board = SettingVM.Str(o["board"]) ?? "", Width = D(o["width"]), Height = D(o["height"]) };
        foreach (var k in (o["keys"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            l.Keys.Add(new KeyRect((int)D(k["index"]), SettingVM.Str(k["label"]) ?? "", D(k["x"]), D(k["y"]), D(k["w"]), Math.Max(D(k["h"]), 1)));
        foreach (var k in (o["decor"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            l.Decor.Add(new KeyRect(-1, SettingVM.Str(k["label"]) ?? "", D(k["x"]), D(k["y"]), D(k["w"]), Math.Max(D(k["h"]), 1)));
        if (l.Keys.Count == 0) throw new InvalidDataException("layout has no keys");
        return l;
    }
}

/// <summary>
/// One layer of the per-key editor ("x-keyboard" "layers"): the settings tab it belongs to, the part of a key's
/// entry it writes ({"index": {"part": {field: value, ...}}}), and the choices for selected keys.
/// </summary>
public sealed class KeyLayer
{
    public string Group { get; init; } = "";
    public string Part { get; init; } = "";
    public string Field { get; init; } = "";
    public string PreviewArgs { get; init; } = "";
    /// <summary>The preview argument that takes keys to press (e.g. "--press"), or null.</summary>
    public string? PressArg { get; init; }
    public string Note { get; init; } = "";
    public List<KeyLayerOption> Options { get; } = new();
}

/// <summary>
/// A choice for the selected keys on one layer: "Same as keyboard" (no entry), a value of the layer's field
/// (with a colour if <see cref="HasColor"/>), a number (<see cref="IsNumber"/>), or a value with its own
/// second choice (<see cref="Sub"/>, e.g. what a pressed key shows).
/// </summary>
public sealed class KeyLayerOption : ObservableObject
{
    readonly KeyEditor _editor;
    /// <summary>What's written to the field ("" = Same as keyboard; unused for a number).</summary>
    public string Value { get; init; } = "";
    public string Label { get; init; } = "";
    public string Description { get; init; } = "";
    public bool HasDescription => Description.Length > 0;
    public bool HasColor { get; init; }
    public bool IsNumber { get; init; }
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public double Default { get; init; }
    public string Unit { get; init; } = "";
    public string SubField { get; init; } = "";
    public string SubLabel { get; init; } = "";
    public string SubDefault { get; init; } = "";
    public List<KeySubOption> Sub { get; } = new();
    /// <summary>Values an older version wrote for this option (e.g. "rainbow" for "spectrum").</summary>
    public List<string> Aliases { get; } = new();
    /// <summary>
    /// An optional number the option also sets per key ("extra", e.g. a pressed key's fade time). A key without
    /// it follows the whole-keyboard setting <see cref="ExtraFollows"/>.
    /// </summary>
    public string ExtraField { get; init; } = "";
    public string ExtraLabel { get; init; } = "";
    public double ExtraMin { get; init; }
    public double ExtraMax { get; init; } = 100;
    public double ExtraStep { get; init; } = 1;
    public string ExtraUnit { get; init; } = "";
    public string ExtraFollows { get; init; } = "";
    public bool HasExtra => ExtraField.Length > 0;
    /// <summary>
    /// Whole-keyboard settings a key with this option can have its own copy of ("settings": [keys], e.g. Spectrum's
    /// colours and speed). They're written into the key's part as "settings": {key: value}, only what was changed.
    /// </summary>
    public List<string> SettingKeys { get; } = new();
    public bool IsSame => Value.Length == 0 && !IsNumber;
    public bool Is(string? v) => !string.IsNullOrEmpty(v) && (Value == v || Aliases.Contains(v));
    /// <summary>How the option is recognised in a key's entry.</summary>
    public string Id => IsNumber ? "#number" : Value;

    public KeyLayerOption(KeyEditor editor) => _editor = editor;

    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set { if (value && !_checked) _editor.Choose(this); }
    }

    internal void SetChecked(bool v) => Set(ref _checked, v, nameof(IsChecked));
}

/// <summary>A second choice under a layer option (e.g. Keypress: a colour, rainbow or palette).</summary>
public sealed class KeySubOption : ObservableObject
{
    readonly KeyEditor _editor;
    public string Value { get; init; } = "";
    public string Label { get; init; } = "";
    public string Description { get; init; } = "";
    public bool HasColor { get; init; }
    /// <summary>Values an older version wrote for this choice.</summary>
    public List<string> Aliases { get; } = new();
    public bool Is(string? v) => !string.IsNullOrEmpty(v) && (Value == v || Aliases.Contains(v));

    public KeySubOption(KeyEditor editor) => _editor = editor;

    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set { if (value && !_checked) _editor.ChooseSub(this); }
    }

    internal void SetChecked(bool v) => Set(ref _checked, v, nameof(IsChecked));
}

/// <summary>An entry in the preset box: a saved preset, or the placeholder for a layout that isn't one ("Not saved" / "No presets yet").</summary>
public sealed class PresetItem
{
    public string Name { get; init; } = "";
    public JsonObject? Values { get; init; }
    public bool IsUnsaved { get; init; }
    public bool IsSelectable => !IsUnsaved;
    public string Display => Name;
    public override string ToString() => Display;
}

/// <summary>
/// The per-key editor for an app whose schema has "x-keyboard" (Spectra): which keys are selected, what they
/// do on each layer (the hidden "keyEffects" setting), presets ("x-profiles"), and the live preview (the app
/// renders frames with "previewArgs"; Flux plays them on the drawn keyboard). Flux knows nothing else about
/// the app: layers, choices, layout and pictures all come from its schema and exe.
///
/// The two views have separate jobs: the normal page sets the whole keyboard (and warns once before
/// changing an unsaved custom layout); the maximized window is this editor, for single keys only.
/// </summary>
public sealed class KeyEditor : ObservableObject, IDisposable
{
    readonly AppSettingsForm _form;

    public string KeyEffectsKey { get; }
    readonly string _layoutArgs, _previewArgs;
    public List<KeyLayer> Layers { get; } = new();

    public string? ProfilesKey { get; }
    readonly string? _profileKey;
    readonly List<string> _profileKeys = new();

    public ObservableCollection<PresetItem> Presets { get; } = new();

    readonly JsonObject _props;

    public KeyEditor(AppSettingsForm form, JsonObject kb, JsonObject? profiles, JsonObject? props = null)
    {
        _form = form;
        _props = props ?? new JsonObject();
        KeyEffectsKey = SettingVM.Str(kb["key"]) ?? "keyEffects";
        _layoutArgs = SettingVM.Str(kb["layoutArgs"]) ?? "--layout";
        _previewArgs = SettingVM.Str(kb["previewArgs"]) ?? "--preview";

        foreach (var l in (kb["layers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var layer = new KeyLayer
            {
                Group = SettingVM.Str(l["group"]) ?? "", Part = SettingVM.Str(l["part"]) ?? "", Field = SettingVM.Str(l["field"]) ?? "",
                PreviewArgs = SettingVM.Str(l["previewArgs"]) ?? "", PressArg = SettingVM.Str(l["press"]), Note = SettingVM.Str(l["note"]) ?? "",
            };
            if (layer.Group.Length == 0 || layer.Part.Length == 0 || layer.Field.Length == 0) continue;
            layer.Options.Add(new KeyLayerOption(this) { Label = "Same as keyboard", Description = "Back to what the whole keyboard does." });
            foreach (var o in (l["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var num = o["number"] as JsonObject;
                var sub = o["sub"] as JsonObject;
                var extra = o["extra"] as JsonObject;
                var opt = new KeyLayerOption(this)
                {
                    Value = SettingVM.Str(o["value"]) ?? "", Label = SettingVM.Str(o["label"]) ?? "", Description = SettingVM.Str(o["description"]) ?? "",
                    HasColor = o["color"] is JsonValue c && c.TryGetValue(out bool hc) && hc,
                    IsNumber = num != null,
                    Min = Num(num?["min"], 0), Max = Num(num?["max"], 100), Default = Num(num?["default"], 0), Unit = SettingVM.Str(num?["unit"]) ?? "",
                    SubField = SettingVM.Str(sub?["field"]) ?? "", SubLabel = SettingVM.Str(sub?["label"]) ?? "", SubDefault = SettingVM.Str(sub?["default"]) ?? "",
                    ExtraField = SettingVM.Str(extra?["field"]) ?? "", ExtraLabel = SettingVM.Str(extra?["label"]) ?? "",
                    ExtraMin = Num(extra?["min"], 0), ExtraMax = Num(extra?["max"], 100), ExtraStep = Math.Max(1, Num(extra?["step"], 1)),
                    ExtraUnit = SettingVM.Str(extra?["unit"]) ?? "", ExtraFollows = SettingVM.Str(extra?["follows"]) ?? "",
                };
                opt.Aliases.AddRange(Strings(o["aliases"]));
                opt.SettingKeys.AddRange(Strings(o["settings"]));
                foreach (var so in (sub?["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    var subOpt = new KeySubOption(this)
                    {
                        Value = SettingVM.Str(so["value"]) ?? "", Label = SettingVM.Str(so["label"]) ?? "", Description = SettingVM.Str(so["description"]) ?? "",
                        HasColor = so["color"] is JsonValue sc && sc.TryGetValue(out bool shc) && shc,
                    };
                    subOpt.Aliases.AddRange(Strings(so["aliases"]));
                    opt.Sub.Add(subOpt);
                }
                if (opt.IsNumber || opt.Value.Length > 0) layer.Options.Add(opt);
            }
            Layers.Add(layer);
        }

        if (profiles != null)
        {
            ProfilesKey = SettingVM.Str(profiles["key"]);
            _profileKey = SettingVM.Str(profiles["activeKey"]);
            _profileKeys.AddRange(Strings(profiles["keys"]));
            // Presets are your own only: an app's effects already are its starting points.
        }

        _presetRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _presetRefresh.Tick += (_, _) => { _presetRefresh.Stop(); RefreshPresets(); };
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RenderAsync(); };
        _player = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
        _player.Tick += (_, _) => NextFrame();

        SelectAllCommand = new RelayCommand(_ => SelectAll());
        CopyCommand = new RelayCommand(_ => Copy(), _ => HasSelection);
        PasteCommand = new RelayCommand(_ => Paste(allTabs: false), _ => HasSelection && _clipboard != null && HasLayer);
        PasteAllCommand = new RelayCommand(_ => Paste(allTabs: true), _ => HasSelection && _clipboard != null);
        ClearSelectionCommand = new RelayCommand(_ => ClearSelection(), _ => HasSelection);
        ReplayCommand = new RelayCommand(_ => Replay(), _ => _frames.Length > 1);
    }

    static double Num(JsonNode? n, double fallback) => NumOf(n) ?? fallback;
    static IEnumerable<string> Strings(JsonNode? n) => (n as JsonArray ?? new JsonArray()).Select(x => SettingVM.Str(x) ?? "").Where(x => x.Length > 0);

    /// <summary>A JSON number as a double (null if it isn't one), however the node was made.</summary>
    static double? NumOf(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;

    public bool HasProfiles => ProfilesKey != null && _profileKey != null;

    SettingVM? KeyEffectsSetting => _form.Find(KeyEffectsKey);
    SettingVM? ProfilesSetting => ProfilesKey is null ? null : _form.Find(ProfilesKey);
    SettingVM? ProfileSetting => _profileKey is null ? null : _form.Find(_profileKey);

    // ---------------------------------------------------------------- the layer being edited (the selected tab)

    /// <summary>The layer for the selected settings tab, or null if that tab has no per-key settings.</summary>
    public KeyLayer? CurrentLayer => Layers.FirstOrDefault(l => l.Group == _form.SelectedGroup?.Name);
    public bool HasLayer => CurrentLayer != null;
    public bool NoLayer => CurrentLayer == null;
    public IReadOnlyList<KeyLayerOption> LayerOptions => CurrentLayer?.Options ?? (IReadOnlyList<KeyLayerOption>)Array.Empty<KeyLayerOption>();
    public string LayerNote => CurrentLayer?.Note ?? "";
    public string NoLayerText => $"{_form.SelectedGroup?.Name ?? "This tab"} has no per-key settings. Restore the window to change it for the whole keyboard.";

    internal void OnTabChanged()
    {
        Raise(nameof(CurrentLayer)); Raise(nameof(HasLayer)); Raise(nameof(NoLayer)); Raise(nameof(LayerOptions));
        Raise(nameof(LayerNote)); Raise(nameof(NoLayerText)); Raise(nameof(EditingTitle)); Raise(nameof(PanelShown));
        RefreshSelectionState();
        RequestPreview(immediate: true);
    }

    /// <summary>The header over the right panel: what is being edited.</summary>
    public string EditingTitle => _selected.Count switch
    {
        0 => "No keys selected",
        1 => $"Editing 1 key · {CurrentLayer?.Group ?? _form.SelectedGroup?.Name}",
        int n => $"Editing {n} keys · {CurrentLayer?.Group ?? _form.SelectedGroup?.Name}",
    };

    /// <summary>The choices show only with keys selected on a tab that has per-key settings.</summary>
    public bool PanelShown => HasSelection && HasLayer;

    // ---------------------------------------------------------------- activity

    bool _active;

    /// <summary>The editor is on screen (window maximized): load the layout and keep the preview current.</summary>
    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (!active)
        {
            _debounce.Stop();
            _player.Stop();
            CancelRender();
            return;
        }
        if (Layout == null) _ = LoadLayoutAsync();
        MarkCheckpoint(); // Reset goes back to how the keyboard was when the editor opened
        RequestPreview(immediate: true);
    }

    public void Dispose()
    {
        _active = false;
        _debounce.Stop();
        _presetRefresh.Stop();
        _player.Stop();
        CancelRender();
    }

    internal void OnValuesLoaded()
    {
        RefreshSelectionState();
        if (_lastLoaded == null && ProfileSetting?.StringValue is { Length: > 0 } p) _lastLoaded = p;
        MarkCheckpoint();
        ClearWarning();
        RefreshPresets();
        RequestPreview();
    }

    bool _applyingPreset, _reverting;

    internal void OnSettingChanged(SettingVM s)
    {
        if (s.Key == KeyEffectsKey) RefreshSelectionState();
        // Normal page: a change to the whole keyboard's look while keys have their own look asks first. Nothing is
        // saved until it's answered (auto-save waits); going ahead replaces those keys' own look.
        if (!_active && !_applyingPreset && !_reverting && _warnSetting == null && OwnLookKeys() > 0
            && _profileKeys.Contains(s.Key) && s.Key != KeyEffectsKey && _snapshot.ContainsKey(s.Key))
        {
            _warnSetting = s;
            _warnValues = new JsonObject();
            foreach (var (k, v) in _snapshot) _warnValues[k] = v?.DeepClone();
            _warnProfile = _snapshotProfile;
            _warnUnsaved = _unsavedCustom;
            _warnKeys = OwnLookKeys();
            Raise(nameof(WarningOpen)); Raise(nameof(WarningText)); Raise(nameof(WarningCanSave));
        }
        // Any change to what a preset holds makes it a custom, unsaved layout.
        if (!_applyingPreset && _profileKeys.Contains(s.Key) && ProfileSetting is { } p && p.StringValue.Length > 0)
            p.StringValue = "";
        // Matching presets re-serialises every one of them: during a drag, once things settle is enough.
        if (!_applyingPreset) { _presetRefresh.Stop(); _presetRefresh.Start(); }
        if (_profileKeys.Contains(s.Key)) Raise(nameof(CanReset));
        if (s.Key != ProfilesKey && s.Key != _profileKey && !_applyingPreset) RequestPreview();
    }

    // ---------------------------------------------------------------- "keys have their own look" notice (normal page)

    bool _unsavedCustom, _warnUnsaved;
    readonly Dictionary<string, JsonNode?> _snapshot = new();
    string _snapshotProfile = "", _warnProfile = "";
    SettingVM? _warnSetting;
    JsonObject? _warnValues;
    int _warnKeys;

    /// <summary>The first layer (Active): its part is a key's own look, which a whole-keyboard look change replaces.</summary>
    KeyLayer? LookLayer => Layers.Count > 0 ? Layers[0] : null;

    /// <summary>How many keys have their own look (an Active part).</summary>
    int OwnLookKeys()
    {
        if (LookLayer is not { } look) return 0;
        var map = KeyMap;
        int n = 0;
        foreach (var (k, _) in map)
            if (int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && PartOf(map, i, look) != null) n++;
        return n;
    }

    /// <summary>The normal page's notice is showing; auto-save waits for an answer.</summary>
    public bool WarningOpen => _warnSetting != null;

    public string WarningText
    {
        get
        {
            string keys = _warnKeys == 1 ? "1 key has its own look" : $"{_warnKeys} keys have their own look";
            return _warnUnsaved
                ? $"{keys}, and this layout isn't saved as a preset. Changing the whole keyboard replaces those keys' look. Save the layout as a preset first?"
                : $"{keys}. Changing the whole keyboard replaces it. Your preset \"{_warnProfile}\" stays saved as it is.";
        }
    }

    /// <summary>Offer "Save as preset" only when the layout isn't one already.</summary>
    public bool WarningCanSave => _warnUnsaved;

    void ClearWarning()
    {
        if (_warnSetting == null) return;
        _warnSetting = null; _warnValues = null;
        Raise(nameof(WarningOpen));
    }

    /// <summary>Cancel: put back the whole keyboard as it was before the change (nothing was saved).</summary>
    public void WarnCancel()
    {
        if (_warnValues is { } values)
        {
            _reverting = true;
            try
            {
                foreach (var (k, v) in values) _form.Find(k)?.SetJson(v?.DeepClone());
                if (ProfileSetting is { } ps) ps.StringValue = _warnProfile;
            }
            finally { _reverting = false; }
        }
        ClearWarning();
        RefreshPresets();
    }

    /// <summary>Continue: the change stands and replaces the keys' own look (their reactive, idle and sleep settings stay).</summary>
    public void WarnContinue()
    {
        if (LookLayer is { } look && KeyEffectsSetting is { } setting)
        {
            var map = KeyMap;
            var result = new JsonObject();
            foreach (var (k, _) in map)
            {
                if (!int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int i) || EntryOf(map, i)?.DeepClone() is not JsonObject e) continue;
                e.Remove(look.Part);
                if (e.Count > 0) result[k] = e;
            }
            _reverting = true;
            try { setting.RawValue = result; }
            finally { _reverting = false; }
        }
        ClearWarning();
        RefreshSelectionState();
        RefreshPresets();
    }

    /// <summary>Save as preset: saves the layout as it was before the change, then continues.</summary>
    public void WarnSave(string name)
    {
        if (_warnValues is { } values) SaveValues(name.Trim(), values, makeCurrent: false);
        WarnContinue();
    }

    // ---------------------------------------------------------------- layout

    KeyLayout? _layout;
    public KeyLayout? Layout { get => _layout; private set { Set(ref _layout, value); LayoutChanged?.Invoke(); } }
    public event Action? LayoutChanged;

    string _note = "";
    /// <summary>A short line under the keyboard: preview state or what went wrong.</summary>
    public string Note { get => _note; private set => Set(ref _note, value); }

    async Task LoadLayoutAsync()
    {
        try
        {
            var (code, output) = await RunAppAsync(Args(_layoutArgs), CancellationToken.None, captureOutput: true);
            if (code != 0) throw new InvalidOperationException($"exit code {code}");
            Layout = KeyLayout.Parse(output);
            if (CurrentLayer?.PressArg != null) RequestPreview(immediate: true); // presses depend on the layout
        }
        catch (Exception ex)
        {
            Note = "Couldn't get the keyboard layout from the app (" + ex.Message + ").";
            Log.Write($"{_form.App.Name}: key editor layout failed: {ex.Message}");
        }
    }

    static List<string> Args(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    async Task<(int Code, string Output)> RunAppAsync(List<string> args, CancellationToken token, bool captureOutput = false)
    {
        var psi = new ProcessStartInfo(_form.App.ExePath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _form.App.Dir,
            RedirectStandardOutput = captureOutput, RedirectStandardError = true,
            StandardOutputEncoding = captureOutput ? Encoding.UTF8 : null,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("couldn't start the app");
        var output = captureOutput ? p.StandardOutput.ReadToEndAsync(token) : Task.FromResult("");
        var error = p.StandardError.ReadToEndAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(); } catch { }
            throw;
        }
        string err = (await error).Trim();
        if (p.ExitCode != 0 && err.Length > 0) throw new InvalidOperationException(err);
        return (p.ExitCode, await output);
    }

    // ---------------------------------------------------------------- preview

    readonly DispatcherTimer _debounce, _player, _presetRefresh;
    CancellationTokenSource? _render;
    byte[][] _frames = Array.Empty<byte[]>();
    int _frameIndex;

    /// <summary>The colours on show, bitmap order (R, G, B per key), or null = unlit.</summary>
    public byte[]? CurrentFrame => _frames.Length > 0 ? _frames[Math.Min(_frameIndex, _frames.Length - 1)] : null;
    public event Action? FrameChanged;

    public ICommand ReplayCommand { get; }

    bool _loop = true;
    /// <summary>Loop: the preview plays over and over; off, it plays (two loops) and holds the last frame.</summary>
    public bool Loop
    {
        get => _loop;
        set
        {
            if (!Set(ref _loop, value)) return;
            if (value && _frames.Length > 1 && !_player.IsEnabled) _player.Start();
        }
    }

    void RequestPreview(bool immediate = false)
    {
        if (!_active) return;
        _debounce.Stop();
        if (immediate) _ = RenderAsync();
        else _debounce.Start();
    }

    void CancelRender()
    {
        _render?.Cancel();
        _render = null;
    }

    /// <summary>Keys a reactive preview presses: the selected ones, else keys whose own setting lights them, else the app's pick.</summary>
    List<int> PressKeys(KeyLayer layer)
    {
        var order = Layout?.Keys.Select(k => k.Index).ToList() ?? new List<int>();
        int Rank(int i) { int r = order.IndexOf(i); return r < 0 ? int.MaxValue : r; }
        if (_selected.Count > 0) return _selected.OrderBy(Rank).Take(8).ToList();
        var map = KeyMap;
        return order.Where(i => PartOf(map, i, layer) is { } p && OptionOf(layer, p) is { Sub.Count: > 0 }).Take(8).ToList();
    }

    async Task RenderAsync()
    {
        if (!_active) return;
        CancelRender();
        var cts = new CancellationTokenSource();
        _render = cts;
        string dir = Path.Combine(Path.GetTempPath(), "Flux");
        string stem = Path.Combine(dir, "preview-" + _form.App.Name + "-" + Guid.NewGuid().ToString("N")[..8]);
        string configPath = stem + ".json", outPath = stem + ".bin";
        try
        {
            Directory.CreateDirectory(dir);
            // The page's current values, saved or not.
            var cfg = new JsonObject();
            foreach (var s in _form.AllSettings.Where(s => s.Kind != SettingKind.Reset)) cfg[s.Key] = s.ToJson();
            await File.WriteAllTextAsync(configPath, cfg.ToJsonString(), cts.Token);
            var args = Args(_previewArgs);
            args.Add(outPath); args.Add("--config"); args.Add(configPath);
            if (CurrentLayer is { } layer)
            {
                args.AddRange(Args(layer.PreviewArgs));
                if (layer.PressArg != null && PressKeys(layer) is { Count: > 0 } press)
                {
                    args.Add(layer.PressArg);
                    args.Add(string.Join(",", press.Select(i => i.ToString(CultureInfo.InvariantCulture))));
                }
            }
            var (code, _) = await RunAppAsync(args, cts.Token);
            if (code != 0) throw new InvalidOperationException($"exit code {code}");
            var frames = ReadFrames(await File.ReadAllBytesAsync(outPath, cts.Token));
            if (cts.IsCancellationRequested || _render != cts) return;
            _frames = frames;
            Note = "";
            Replay();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_render != cts) return;
            _frames = Array.Empty<byte[]>();
            _player.Stop();
            Note = "Preview unavailable (" + ex.Message + ").";
            FrameChanged?.Invoke();
        }
        finally
        {
            try { File.Delete(configPath); } catch { }
            try { File.Delete(outPath); } catch { }
            if (_render == cts) _render = null;
            cts.Dispose();
        }
    }

    /// <summary>The app's preview file: a JSON header line {fps, frames, keys}, then frames of keys x 3 bytes.</summary>
    static byte[][] ReadFrames(byte[] data)
    {
        int nl = Array.IndexOf(data, (byte)'\n');
        if (nl < 0) throw new InvalidDataException("no header");
        var head = JsonNode.Parse(Encoding.UTF8.GetString(data, 0, nl)) as JsonObject ?? throw new InvalidDataException("bad header");
        int frames = (int)(head["frames"]?.GetValue<double>() ?? 0), keys = (int)(head["keys"]?.GetValue<double>() ?? 0);
        int size = keys * 3;
        if (frames <= 0 || keys <= 0 || data.Length - nl - 1 < frames * size) throw new InvalidDataException("short file");
        var result = new byte[frames][];
        for (int i = 0; i < frames; i++) result[i] = data.AsSpan(nl + 1 + i * size, size).ToArray();
        return result;
    }

    /// <summary>Plays the frames from the start: over and over with Loop on, else once (two loops) and holds the last one.</summary>
    public void Replay()
    {
        _frameIndex = 0;
        FrameChanged?.Invoke();
        if (_frames.Length > 1) _player.Start(); else _player.Stop();
        CommandManager.InvalidateRequerySuggested();
    }

    bool _hidden;
    /// <summary>The window is minimized: the preview stops playing (nobody can see it) and picks up again after.</summary>
    public bool Hidden
    {
        get => _hidden;
        set
        {
            _hidden = value;
            if (value) _player.Stop();
            else if (_active && _frames.Length > 1) _player.Start();
        }
    }

    void NextFrame()
    {
        if (_hidden) { _player.Stop(); return; }
        if (_frameIndex >= _frames.Length - 1)
        {
            if (!_loop || _frames.Length <= 1) { _player.Stop(); return; }
            _frameIndex = 0;
        }
        else _frameIndex++;
        FrameChanged?.Invoke();
    }

    // ---------------------------------------------------------------- selection

    readonly HashSet<int> _selected = new();
    public IReadOnlyCollection<int> Selected => _selected;
    public event Action? SelectionChanged;

    public bool HasSelection => _selected.Count > 0;
    public bool NoSelection => _selected.Count == 0;

    bool _multi;
    /// <summary>Multi-select: a plain click adds or removes a key, as Ctrl+click does.</summary>
    public bool MultiSelect { get => _multi; set => Set(ref _multi, value); }

    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }

    /// <summary>A click on a key (index) or on empty space (-1).</summary>
    public void Click(int index, bool ctrl)
    {
        bool toggle = ctrl || _multi;
        if (index < 0) { if (!toggle) ClearSelection(); return; }
        if (toggle) { if (!_selected.Remove(index)) _selected.Add(index); }
        else { _selected.Clear(); _selected.Add(index); }
        SelectionUpdated();
    }

    /// <summary>A box dragged over the keyboard: those keys, added to the selection with Ctrl or Multi-select.</summary>
    public void SelectBox(IEnumerable<int> indices, bool ctrl)
    {
        if (!(ctrl || _multi)) _selected.Clear();
        foreach (int i in indices) _selected.Add(i);
        SelectionUpdated();
    }

    public void SelectAll()
    {
        if (Layout == null) return;
        foreach (var k in Layout.Keys) _selected.Add(k.Index);
        SelectionUpdated();
    }

    public bool ClearSelection()
    {
        if (_selected.Count == 0) return false;
        _selected.Clear();
        SelectionUpdated();
        return true;
    }

    void SelectionUpdated()
    {
        CommandManager.InvalidateRequerySuggested();
        Raise(nameof(HasSelection)); Raise(nameof(NoSelection)); Raise(nameof(EditingTitle)); Raise(nameof(PanelShown));
        RefreshSelectionState();
        SelectionChanged?.Invoke();
        CommandManager.InvalidateRequerySuggested();
        if (CurrentLayer?.PressArg != null) RequestPreview(); // a reactive preview presses the selected keys
    }

    // ---------------------------------------------------------------- per-key settings

    JsonObject KeyMap => KeyEffectsSetting?.RawValue as JsonObject ?? new JsonObject();

    static string Key(int i) => i.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A key's entry with every part as an object. The old flat form {"effect", "color"} (one layer only) is
    /// read as the first layer's part.
    /// </summary>
    JsonObject? EntryOf(JsonObject map, int index)
    {
        if (map[Key(index)] is not JsonObject e) return null;
        if (Layers.Count > 0 && !Layers.Any(l => e.ContainsKey(l.Part)) && e.ContainsKey(Layers[0].Field))
            return new JsonObject { [Layers[0].Part] = e.DeepClone() };
        return e;
    }

    JsonObject? PartOf(JsonObject map, int index, KeyLayer layer) => EntryOf(map, index)?[layer.Part] as JsonObject;

    /// <summary>The option a key's part matches (null part = Same as keyboard).</summary>
    static KeyLayerOption? OptionOf(KeyLayer layer, JsonObject? part)
    {
        if (part == null) return layer.Options[0];
        var v = part[layer.Field];
        if (NumOf(v) != null) return layer.Options.FirstOrDefault(o => o.IsNumber);
        string s = SettingVM.Str(v) ?? "";
        return layer.Options.FirstOrDefault(o => !o.IsNumber && o.Is(s));
    }

    /// <summary>The drawn keyboard's dot: the key has its own setting on the tab being edited (any tab, if it has none).</summary>
    public bool HasOwnEffect(int index)
    {
        var map = KeyMap;
        return CurrentLayer is { } l ? PartOf(map, index, l) != null : map.ContainsKey(Key(index));
    }

    bool _mixed, _subMixed;
    /// <summary>The selected keys differ on this tab: no choice is ticked, and picking one sets all of them.</summary>
    public bool IsMixed => _mixed;
    public string MixedText => $"Mixed: the {_selected.Count} keys differ. Pick an option to set them all.";
    public bool SubMixed => _subMixed;

    KeyLayerOption? Checked => LayerOptions.FirstOrDefault(o => o.IsChecked);
    KeySubOption? CheckedSub => Checked?.Sub.FirstOrDefault(s => s.IsChecked);

    public bool ShowSub => Checked is { Sub.Count: > 0 };
    public string SubLabel => Checked?.SubLabel ?? "";
    public IReadOnlyList<KeySubOption> SubOptions => Checked?.Sub ?? (IReadOnlyList<KeySubOption>)Array.Empty<KeySubOption>();
    public bool ShowColor => Checked is { HasColor: true } || CheckedSub is { HasColor: true };
    public bool ShowNumber => Checked is { IsNumber: true };
    public double NumberMin => Checked?.Min ?? 0;
    public double NumberMax => Checked?.Max ?? 100;
    public string NumberUnit => Checked?.Unit ?? "";
    public string CheckedDescription => CheckedSub is { Description.Length: > 0 } s ? s.Description : Checked?.Description ?? "";
    public bool HasCheckedDescription => CheckedDescription.Length > 0;

    string _selectionColor = "#FFFFFF";
    /// <summary>The colour for an option that takes one: picking one sets the selected keys to it.</summary>
    public string SelectionColor
    {
        get => _selectionColor;
        set
        {
            if (!Set(ref _selectionColor, value ?? "#FFFFFF")) return;
            if (HasSelection && CurrentLayer is { } layer && ShowColor)
                Edit(layer, (part, opt) =>
                {
                    if (opt is { HasColor: true } || opt?.Sub.FirstOrDefault(s => s.Is(SettingVM.Str(part[opt.SubField]))) is { HasColor: true })
                        part["color"] = _selectionColor;
                });
        }
    }

    double _number;
    /// <summary>The number for a number option (e.g. sleep brightness): moving it sets the selected keys.</summary>
    public double NumberValue
    {
        get => _number;
        set
        {
            double v = Math.Round(Math.Clamp(value, NumberMin, NumberMax));
            if (!Set(ref _number, v)) return;
            if (HasSelection && CurrentLayer is { } layer && ShowNumber)
                Edit(layer, (part, opt) => { if (opt is { IsNumber: true }) part[layer.Field] = (int)v; });
        }
    }

    /// <summary>Picks an option for every selected key on the tab being edited.</summary>
    internal void Choose(KeyLayerOption opt)
    {
        if (CurrentLayer is not { } layer || _selected.Count == 0) return;
        var map = KeyMap;
        string? subCommon = _subMixed ? null : CheckedSub?.Value;
        Write(layer, i =>
        {
            if (opt.IsSame) return null;
            var old = PartOf(map, i, layer);
            bool same = OptionOf(layer, old) == opt;
            var p = new JsonObject();
            if (opt.IsNumber)
                p[layer.Field] = same && NumOf(old![layer.Field]) is double d ? (int)d : (int)Math.Round(opt.Default);
            else p[layer.Field] = opt.Value;
            if (opt.Sub.Count > 0)
            {
                // A key that already had this option keeps its choice (an old name becomes the current one).
                string? had = same ? opt.Sub.FirstOrDefault(s => s.Is(SettingVM.Str(old![opt.SubField])))?.Value : null;
                string sv = had ?? subCommon ?? (opt.SubDefault.Length > 0 ? opt.SubDefault : opt.Sub[0].Value);
                p[opt.SubField] = sv;
                if (opt.Sub.FirstOrDefault(s => s.Value == sv) is { HasColor: true })
                    p["color"] = same && SettingVM.Str(old!["color"]) is { } oc ? oc : _selectionColor;
            }
            else if (opt.HasColor) p["color"] = _selectionColor;
            if (same && opt.HasExtra && NumOf(old![opt.ExtraField]) is double ex) p[opt.ExtraField] = (int)ex; // keeps its own fade time
            if (same && old!["settings"] is JsonObject own) p["settings"] = own.DeepClone();                      // and its own effect settings
            return p;
        });
    }

    /// <summary>Picks a second choice (e.g. what a pressed key shows) for every selected key.</summary>
    internal void ChooseSub(KeySubOption sub)
    {
        if (CurrentLayer is not { } layer || Checked is not { } opt) return;
        Edit(layer, (part, o) =>
        {
            if (o != opt) return;
            part[opt.SubField] = sub.Value;
            if (sub.HasColor) part["color"] = _selectionColor; else part.Remove("color");
        });
    }

    /// <summary>Changes each selected key's part on a layer in place (keys without one are left alone).</summary>
    void Edit(KeyLayer layer, Action<JsonObject, KeyLayerOption?> change)
    {
        var map = KeyMap;
        Write(layer, i =>
        {
            if (PartOf(map, i, layer)?.DeepClone() is not JsonObject p) return null;
            change(p, OptionOf(layer, p));
            return p;
        }, keepMissing: true);
    }

    /// <summary>
    /// Writes the selected keys' part on a layer (null = remove it), keeping their other parts. Keys left with
    /// no parts are removed; old flat entries are rewritten in the layered form; keys stay in index order.
    /// </summary>
    void Write(KeyLayer layer, Func<int, JsonObject?> partFor, bool keepMissing = false)
    {
        var setting = KeyEffectsSetting;
        if (setting == null) return;
        var map = KeyMap;
        var result = new SortedDictionary<int, JsonObject>();
        foreach (var (k, _) in map)
            if (int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && EntryOf(map, i)?.DeepClone() is JsonObject e)
                result[i] = e;
        foreach (int i in _selected)
        {
            if (keepMissing && !(result.TryGetValue(i, out var had) && had[layer.Part] is JsonObject)) continue;
            var part = partFor(i);
            if (!result.TryGetValue(i, out var entry)) entry = result[i] = new JsonObject();
            if (part == null) entry.Remove(layer.Part); else entry[layer.Part] = part;
            if (entry.Count == 0) result.Remove(i);
        }
        var sorted = new JsonObject();
        foreach (var (i, e) in result) sorted[Key(i)] = e;
        setting.RawValue = sorted;
    }

    /// <summary>Ticks the option the selected keys share on this tab ("Mixed" if they differ) and picks up their colour and number.</summary>
    void RefreshSelectionState()
    {
        var layer = CurrentLayer;
        foreach (var l in Layers) foreach (var o in l.Options) { o.SetChecked(false); foreach (var s in o.Sub) s.SetChecked(false); }
        _mixed = _subMixed = false;
        if (layer != null && _selected.Count > 0)
        {
            var map = KeyMap;
            var parts = _selected.Select(i => PartOf(map, i, layer)).ToList();
            var opts = parts.Select(p => OptionOf(layer, p)).ToList();
            var common = opts.All(o => o == opts[0]) ? opts[0] : null;
            _mixed = common == null;
            common?.SetChecked(true);
            if (common is { Sub.Count: > 0 })
            {
                var subs = parts.Select(p => SettingVM.Str(p?[common.SubField]) ?? "").ToList();
                var subOpts = subs.Select(v => common.Sub.FirstOrDefault(s => s.Is(v))).ToList();
                if (subOpts.All(s => s == subOpts[0])) subOpts[0]?.SetChecked(true);
                else _subMixed = true;
            }
            if (parts.Select(p => SettingVM.Str(p?["color"])).FirstOrDefault(c => c != null) is string c && c != _selectionColor)
            {
                _selectionColor = c;
                Raise(nameof(SelectionColor));
            }
            if (common is { IsNumber: true })
            {
                double n = NumOf(parts[0]?[layer.Field]) ?? common.Default;
                if (n != _number) { _number = n; Raise(nameof(NumberValue)); }
            }
        }
        Raise(nameof(IsMixed)); Raise(nameof(MixedText)); Raise(nameof(SubMixed));
        Raise(nameof(ShowSub)); Raise(nameof(SubLabel)); Raise(nameof(SubOptions)); Raise(nameof(ShowColor));
        Raise(nameof(ShowNumber)); Raise(nameof(NumberMin)); Raise(nameof(NumberMax)); Raise(nameof(NumberUnit));
        Raise(nameof(CheckedDescription)); Raise(nameof(HasCheckedDescription));
        RefreshExtra();
        if (!_writingKeySettings) RefreshKeySettings();
        SelectionChanged?.Invoke();
    }

    // ---------------------------------------------------------------- the option's extra number (e.g. a pressed key's fade time)

    double _extra;
    bool _extraOwn, _extraMixed;

    /// <summary>The ticked option has an extra number (e.g. Keypress: fade time).</summary>
    public bool ShowExtra => Checked is { HasExtra: true };
    public string ExtraLabel => Checked?.ExtraLabel ?? "";
    public double ExtraMin => Checked?.ExtraMin ?? 0;
    public double ExtraMax => Checked?.ExtraMax ?? 100;
    public double ExtraStep => Checked?.ExtraStep ?? 1;
    public string ExtraUnit => Checked?.ExtraUnit ?? "";
    /// <summary>The selected keys have their own value (else they follow the whole keyboard's).</summary>
    public bool ExtraOwn => _extraOwn;
    public string ExtraNote => _extraMixed ? "Mixed: move the slider to set them all."
        : _extraOwn ? "These keys have their own value."
        : $"Same as the whole keyboard ({KeyboardExtra:0} {ExtraUnit}). Move the slider to give these keys their own.";

    /// <summary>The whole-keyboard setting the extra number follows when a key has none.</summary>
    double KeyboardExtra => Checked is { ExtraFollows.Length: > 0 } o && _form.Find(o.ExtraFollows) is { } s && NumOf(s.ToJson()) is double d
        ? d : Checked?.ExtraMin ?? 0;

    public double ExtraValue
    {
        get => _extra;
        set
        {
            double step = ExtraStep;
            double v = Math.Clamp(Math.Round(value / step) * step, ExtraMin, ExtraMax);
            if (!Set(ref _extra, v)) return;
            if (_refreshingExtra || !HasSelection || CurrentLayer is not { } layer || Checked is not { HasExtra: true } opt) return;
            Edit(layer, (part, o) => { if (o == opt) part[opt.ExtraField] = (int)v; });
        }
    }

    bool _refreshingExtra;

    void RefreshExtra()
    {
        _extraOwn = _extraMixed = false;
        double v = KeyboardExtra;
        if (Checked is { HasExtra: true } opt && CurrentLayer is { } layer && _selected.Count > 0)
        {
            var map = KeyMap;
            var vals = _selected.Select(i => NumOf(PartOf(map, i, layer)?[opt.ExtraField])).ToList();
            _extraOwn = vals.Any(x => x != null);
            _extraMixed = vals.Distinct().Count() > 1;
            if (vals.FirstOrDefault(x => x != null) is double own) v = own;
        }
        // The range first, so the slider never clamps the new value to an old range.
        Raise(nameof(ShowExtra)); Raise(nameof(ExtraLabel)); Raise(nameof(ExtraMin)); Raise(nameof(ExtraMax)); Raise(nameof(ExtraStep));
        Raise(nameof(ExtraUnit)); Raise(nameof(ExtraOwn)); Raise(nameof(ExtraNote));
        _refreshingExtra = true;
        try { _extra = double.NaN; ExtraValue = v; } // NaN forces the change notice
        finally { _refreshingExtra = false; }
    }

    /// <summary>The selected keys go back to the whole keyboard's value.</summary>
    public void UseKeyboardExtra()
    {
        if (CurrentLayer is not { } layer || Checked is not { HasExtra: true } opt) return;
        Edit(layer, (part, o) => { if (o == opt) part.Remove(opt.ExtraField); });
    }

    // ---------------------------------------------------------------- the selected keys' own effect settings

    /// <summary>Rows for the ticked option's settings (e.g. Spectrum's), as the selected keys have them.</summary>
    public ObservableCollection<SettingVM> KeySettings { get; } = new();
    public bool ShowKeySettings => KeySettings.Count > 0;
    bool _keyOwnSettings, _writingKeySettings, _buildingKeySettings;
    /// <summary>The selected keys have settings of their own (else they show the whole keyboard's).</summary>
    public bool KeyOwnSettings => _keyOwnSettings;
    public string KeySettingsNote => _keyOwnSettings
        ? "These keys have their own settings for this effect. The whole keyboard's stay as they are."
        : "Starts from the whole keyboard's settings. Change any of them to give these keys their own; the whole keyboard is unaffected.";

    void RefreshKeySettings()
    {
        foreach (var vm in KeySettings) vm.Changed -= OnKeySettingChanged;
        KeySettings.Clear();
        _keyOwnSettings = false;
        if (Checked is { SettingKeys.Count: > 0 } opt && CurrentLayer is { } layer && _selected.Count > 0 && !_mixed)
        {
            var map = KeyMap;
            var own = _selected.Select(i => PartOf(map, i, layer)?["settings"] as JsonObject).FirstOrDefault(o => o != null);
            _keyOwnSettings = own != null;
            _buildingKeySettings = true;
            try
            {
                int n = 0;
                foreach (var key in opt.SettingKeys)
                {
                    if (_props[key] is not JsonObject p || SettingVM.Create(key, p, n++) is not { } vm || vm.Kind == SettingKind.Reset) continue;
                    // The key's own value, else the whole keyboard's current one (the template).
                    vm.Load(own?[key]?.DeepClone() ?? _form.Find(key)?.ToJson());
                    vm.Changed += OnKeySettingChanged;
                    KeySettings.Add(vm);
                }
                UpdateKeySettingsVisibility(opt);
            }
            finally { _buildingKeySettings = false; }
        }
        Raise(nameof(ShowKeySettings)); Raise(nameof(KeyOwnSettings)); Raise(nameof(KeySettingsNote));
    }

    /// <summary>"x-show-when" among the key's own rows: their own values, the key's effect, else the whole keyboard's.</summary>
    void UpdateKeySettingsVisibility(KeyLayerOption opt)
    {
        var local = KeySettings.ToDictionary(v => v.Key);
        string TextOf(string key) => key == "effect" || key == "idleEffect" ? opt.Value
            : local.TryGetValue(key, out var v) ? v.CurrentText : _form.Find(key)?.CurrentText ?? "";
        bool any = false;
        foreach (var vm in KeySettings)
        {
            vm.IsVisible = !vm.IsHidden && (vm.ShowWhen.Count == 0 || vm.ShowWhen.Any(cond => cond.All(c =>
                c.Value.Contains(TextOf(c.Key), StringComparer.OrdinalIgnoreCase) || (c.Key is "effect" or "idleEffect"))));
            vm.ShowDivider = any && vm.IsVisible;
            any |= vm.IsVisible;
        }
    }

    void OnKeySettingChanged(SettingVM vm)
    {
        if (_buildingKeySettings || CurrentLayer is not { } layer || Checked is not { SettingKeys.Count: > 0 } opt) return;
        UpdateKeySettingsVisibility(opt);
        // Every selected key with this option gets the change; their other own settings stay.
        _writingKeySettings = true;
        try
        {
            Edit(layer, (part, o) =>
            {
                if (o != opt) return;
                var st = part["settings"] as JsonObject ?? new JsonObject();
                st[vm.Key] = vm.ToJson();
                part["settings"] = st;
            });
        }
        finally { _writingKeySettings = false; }
        if (!_keyOwnSettings) { _keyOwnSettings = true; Raise(nameof(KeyOwnSettings)); Raise(nameof(KeySettingsNote)); }
    }

    /// <summary>The selected keys go back to the whole keyboard's settings for their effect.</summary>
    public void UseKeyboardSettings()
    {
        if (CurrentLayer is not { } layer) return;
        Edit(layer, (part, _) => part.Remove("settings"));
    }

    // ---------------------------------------------------------------- copy and paste

    JsonObject? _clipboard;
    string _copiedLabel = "";
    public ICommand CopyCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand PasteAllCommand { get; }
    public bool HasCopied => _clipboard != null;
    public string CopiedText => _clipboard == null ? "Nothing copied yet" : $"Copied: {_copiedLabel}";
    public string PasteTip => _clipboard == null ? "Copy a key first" : $"Paste {_copiedLabel}'s settings for this tab into the selected keys";
    public string PasteAllTip => _clipboard == null ? "Copy a key first (the copy button by the key name)" : $"Paste {_copiedLabel}'s settings for every tab into all selected keys";

    /// <summary>Copies the first selected key's settings on every tab (an empty copy = follows the keyboard).</summary>
    void Copy()
    {
        var order = Layout?.Keys.Select(k => k.Index).ToList() ?? new List<int>();
        int first = _selected.OrderBy(i => { int r = order.IndexOf(i); return r < 0 ? int.MaxValue : r; }).First();
        _clipboard = EntryOf(KeyMap, first)?.DeepClone() as JsonObject ?? new JsonObject();
        _copiedLabel = Layout?.Keys.FirstOrDefault(k => k.Index == first)?.Label ?? $"key {first}";
        Raise(nameof(HasCopied)); Raise(nameof(CopiedText)); Raise(nameof(PasteTip)); Raise(nameof(PasteAllTip));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Pastes the copied key into the selected keys: the tab being edited only, or every tab.</summary>
    void Paste(bool allTabs)
    {
        if (_clipboard == null || KeyEffectsSetting is not { } setting) return;
        var map = KeyMap;
        var result = new SortedDictionary<int, JsonObject>();
        foreach (var (k, _) in map)
            if (int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && EntryOf(map, i)?.DeepClone() is JsonObject e)
                result[i] = e;
        foreach (int i in _selected)
        {
            JsonObject entry;
            if (allTabs) entry = (JsonObject)_clipboard.DeepClone();
            else
            {
                if (CurrentLayer is not { } layer) return;
                entry = result.TryGetValue(i, out var had) ? had : new JsonObject();
                if (_clipboard[layer.Part] is JsonObject part) entry[layer.Part] = part.DeepClone(); else entry.Remove(layer.Part);
            }
            if (entry.Count == 0) result.Remove(i); else result[i] = entry;
        }
        var sorted = new JsonObject();
        foreach (var (i, e) in result) sorted[Key(i)] = e;
        setting.RawValue = sorted;
    }

    // ---------------------------------------------------------------- presets

    string? _lastLoaded;
    bool _refreshingPresets;

    PresetItem? _selectedPreset;
    /// <summary>The preset box. Picking a preset loads it into the live settings.</summary>
    public PresetItem? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (_refreshingPresets || value == null || value.IsUnsaved || value == _selectedPreset) return;
            LoadPreset(value);
        }
    }

    IEnumerable<PresetItem> CustomPresets =>
        (ProfilesSetting?.RawValue as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(p => SettingVM.Str(p["name"]) is { Length: > 0 })
            .Select(p => new PresetItem { Name = SettingVM.Str(p["name"])!, Values = p["values"] as JsonObject ?? new JsonObject() });

    public bool CurrentIsCustom => _selectedPreset is { IsUnsaved: false };

    /// <summary>There is at least one saved preset: the box can be opened.</summary>
    public bool HasPresets { get; private set; }
    public string PresetsTip => HasPresets ? "Load one of your presets" : "No presets yet. Set up the keyboard, then press Save (or ⋯ › Save as new) to make your first one.";
    public string CurrentCustomName => CurrentIsCustom ? _selectedPreset!.Name : "";

    PresetItem? FindPreset(string name) =>
        CustomPresets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    public bool IsCustomName(string name) => CustomPresets.Any(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    bool Matches(PresetItem p) => _profileKeys.All(k =>
        _form.Find(k) is not { } s || s.CanonicalOf(p.Values?[k]) == s.CurrentCanonical);

    /// <summary>Rebuilds the preset box and shows the loaded preset, a preset the values match, or "Custom (unsaved)".</summary>
    void RefreshPresets()
    {
        if (!HasProfiles) return;
        var customs = CustomPresets.ToList();
        string profile = ProfileSetting?.StringValue ?? "";
        var current = customs.FirstOrDefault(p => profile.Length > 0 && string.Equals(p.Name, profile, StringComparison.OrdinalIgnoreCase) && Matches(p))
                      ?? customs.FirstOrDefault(Matches);
        _refreshingPresets = true;
        try
        {
            Presets.Clear();
            PresetItem? unsaved = current == null
                ? new PresetItem { IsUnsaved = true, Name = customs.Count == 0 ? "No presets yet" : "Not saved as a preset" }
                : null;
            if (unsaved != null) Presets.Add(unsaved);
            foreach (var p in customs) Presets.Add(p);
            _selectedPreset = current == null ? unsaved : Presets.FirstOrDefault(p => !p.IsUnsaved && p.Name == current.Name);
            Raise(nameof(SelectedPreset));
        }
        finally { _refreshingPresets = false; }
        HasPresets = customs.Count > 0;
        Raise(nameof(HasPresets)); Raise(nameof(PresetsTip));
        Raise(nameof(CurrentIsCustom)); Raise(nameof(CurrentCustomName));

        // What the warning compares against: the layout before the next change, and whether it's an unsaved custom one
        // (no preset matches, and it isn't simply the defaults).
        if (_warnSetting == null)
        {
            _snapshot.Clear();
            foreach (var k in _profileKeys) if (_form.Find(k) is { } s) _snapshot[k] = s.ToJson();
            _snapshotProfile = current?.Name ?? "";
            _unsavedCustom = current == null && _profileKeys.Any(k => _form.Find(k) is { } s && s.CurrentCanonical != s.CanonicalOf(null));
        }
    }

    void LoadPreset(PresetItem p)
    {
        _applyingPreset = true;
        try
        {
            foreach (var k in _profileKeys) _form.Find(k)?.SetJson(p.Values?[k]?.DeepClone());
            if (ProfileSetting is { } ps) ps.StringValue = p.Name;
            _lastLoaded = p.Name;
        }
        finally { _applyingPreset = false; }
        MarkCheckpoint();
        ClearWarning();
        RefreshSelectionState();
        RefreshPresets();
        RequestPreview(immediate: true);
    }

    JsonObject Snapshot()
    {
        var o = new JsonObject();
        foreach (var k in _profileKeys) if (_form.Find(k) is { } s) o[k] = s.ToJson();
        return o;
    }

    /// <summary>Saves the live values as a custom preset (replacing one of the same name) and makes it the loaded one.</summary>
    public void SavePreset(string name)
    {
        SaveValues(name.Trim(), Snapshot(), makeCurrent: true);
        MarkCheckpoint();
        ClearWarning();
        RefreshPresets();
    }

    void SaveValues(string name, JsonObject values, bool makeCurrent)
    {
        if (name.Length == 0 || ProfilesSetting is not { } setting) return;
        var list = setting.RawValue as JsonArray is { } a ? (JsonArray)a.DeepClone() : new JsonArray();
        var entry = new JsonObject { ["name"] = name, ["values"] = values.DeepClone() };
        int at = list.Select((n, i) => (n, i)).FirstOrDefault(x => string.Equals(SettingVM.Str(x.n?["name"]), name, StringComparison.OrdinalIgnoreCase)).i;
        bool exists = list.Any(n => string.Equals(SettingVM.Str(n?["name"]), name, StringComparison.OrdinalIgnoreCase));
        if (exists) list[at] = entry; else list.Add(entry);
        _applyingPreset = true;
        try
        {
            setting.RawValue = list;
            if (makeCurrent)
            {
                if (ProfileSetting is { } ps) ps.StringValue = name;
                _lastLoaded = name;
            }
        }
        finally { _applyingPreset = false; }
    }

    public void RenamePreset(string oldName, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || ProfilesSetting is not { } setting) return;
        var list = setting.RawValue as JsonArray is { } a ? (JsonArray)a.DeepClone() : new JsonArray();
        foreach (var o in list.OfType<JsonObject>())
            if (string.Equals(SettingVM.Str(o["name"]), oldName, StringComparison.OrdinalIgnoreCase)) o["name"] = newName;
        _applyingPreset = true;
        try
        {
            setting.RawValue = list;
            if (ProfileSetting is { } ps && string.Equals(ps.StringValue, oldName, StringComparison.OrdinalIgnoreCase)) ps.StringValue = newName;
            if (string.Equals(_lastLoaded, oldName, StringComparison.OrdinalIgnoreCase)) _lastLoaded = newName;
        }
        finally { _applyingPreset = false; }
        RefreshPresets();
    }

    public void DeletePreset(string name)
    {
        if (ProfilesSetting is not { } setting) return;
        var list = new JsonArray((setting.RawValue as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(o => !string.Equals(SettingVM.Str(o["name"]), name, StringComparison.OrdinalIgnoreCase))
            .Select(o => (JsonNode)o.DeepClone()).ToArray());
        _applyingPreset = true;
        try
        {
            setting.RawValue = list;
            if (ProfileSetting is { } ps && string.Equals(ps.StringValue, name, StringComparison.OrdinalIgnoreCase)) ps.StringValue = "";
            if (string.Equals(_lastLoaded, name, StringComparison.OrdinalIgnoreCase)) _lastLoaded = null;
        }
        finally { _applyingPreset = false; }
        RefreshPresets();
    }

    // ---------------------------------------------------------------- share / import

    const string ShareFormat = "flux-preset";

    /// <summary>A saved preset as a file to share: {"format": "flux-preset", "version": 1, "app", "name", "values"}.</summary>
    public string? ExportPreset(string name)
    {
        if (FindPreset(name) is not { } p) return null;
        var o = new JsonObject
        {
            ["format"] = ShareFormat, ["version"] = 1, ["app"] = _form.App.Name, ["name"] = p.Name,
            ["values"] = p.Values?.DeepClone() ?? new JsonObject(),
        };
        return o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Adds a shared preset (see <see cref="ExportPreset"/>) and loads it. Only this app's preset settings are taken; a
    /// name already in use gets " (2)" etc. Returns the name it was saved under, or throws with a message fit to show.
    /// </summary>
    public string ImportPreset(string json)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(json, null, new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; }
        catch (System.Text.Json.JsonException) { o = null; }
        if (o is null || SettingVM.Str(o["format"]) != ShareFormat || o["values"] is not JsonObject values)
            throw new InvalidOperationException("That file isn't a shared preset.");
        string app = SettingVM.Str(o["app"]) ?? "";
        if (app.Length > 0 && !string.Equals(app, _form.App.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"That preset is for {app}, not {_form.App.DisplayName}.");
        var kept = new JsonObject();
        foreach (var k in _profileKeys) if (values[k] is { } v) kept[k] = v.DeepClone();
        if (kept.Count == 0) throw new InvalidOperationException("That preset has no settings this app knows.");
        string baseName = (SettingVM.Str(o["name"]) ?? "").Trim();
        if (baseName.Length == 0) baseName = "Imported preset";
        if (baseName.Length > 60) baseName = baseName[..60];
        string name = baseName;
        for (int n = 2; IsCustomName(name); n++) name = $"{baseName} ({n})";
        SaveValues(name, kept, makeCurrent: false);
        if (FindPreset(name) is { } p) LoadPreset(p);
        return name;
    }

    // ---------------------------------------------------------------- Reset (editor)

    JsonObject? _checkpoint;
    string _checkpointProfile = "", _checkpointWhy = "opened the editor";

    /// <summary>
    /// Remembers the keyboard as it is now (every preset setting, per-key looks included): what the editor's Reset puts
    /// back. Taken when the page loads, the editor opens, a preset is loaded and a preset is saved.
    /// </summary>
    void MarkCheckpoint([System.Runtime.CompilerServices.CallerMemberName] string from = "")
    {
        _checkpoint = Snapshot();
        _checkpointProfile = ProfileSetting?.StringValue ?? "";
        _checkpointWhy = from switch
        {
            nameof(LoadPreset) => $"loaded \"{_checkpointProfile}\"",
            nameof(SavePreset) => $"saved \"{_checkpointProfile}\"",
            _ => "opened the editor",
        };
        Raise(nameof(CanReset));
    }

    /// <summary>Something changed since the checkpoint: Reset has something to undo.</summary>
    public bool CanReset => _checkpoint is { } c && _profileKeys.Any(k => _form.Find(k) is { } s && s.CanonicalOf(c[k]) != s.CurrentCanonical);

    /// <summary>For the Reset prompt: when the keyboard was last as Reset will put it back.</summary>
    public string ResetDescription => $"Undoes your changes since you {_checkpointWhy}, keys' own looks included.";

    /// <summary>Puts the keyboard back as it was at the checkpoint (see <see cref="MarkCheckpoint"/>).</summary>
    public void Reset()
    {
        if (_checkpoint is not { } c) return;
        _applyingPreset = true;
        try
        {
            foreach (var k in _profileKeys) _form.Find(k)?.SetJson(c[k]?.DeepClone());
            if (ProfileSetting is { } ps) ps.StringValue = _checkpointProfile;
        }
        finally { _applyingPreset = false; }
        ClearWarning();
        RefreshSelectionState();
        RefreshPresets();
        Raise(nameof(CanReset));
        RequestPreview(immediate: true);
    }
}
