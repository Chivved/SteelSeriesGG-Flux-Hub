using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Flux;

/// <summary>Raw: an "x-hidden" object or array that no row edits (e.g. a key editor's per-key map), kept as JSON.</summary>
public enum SettingKind { Toggle, Choice, Slider, Number, Text, Font, List, Color, Reset, Raw, Buttons, Place }

/// <summary>One button of an "x-action": "buttons" row: sends its command to the app (command.txt).</summary>
public sealed record CommandButton(string Label, string Icon, string Command, ICommand Run)
{
    public bool HasIcon => Icon.Length > 0;
}

/// <summary>One setting from config.schema.json, with its value from config.json.</summary>
public sealed class SettingVM : ObservableObject
{
    public string Key { get; }
    public string Label { get; }
    public string Description { get; }
    public string Group { get; }
    public double Order { get; }
    public SettingKind Kind { get; }
    public IReadOnlyList<string> Options { get; }
    public double Min { get; }
    public double Max { get; }
    public bool IsInteger { get; }
    public double Step { get; }
    public ICommand IncrementCommand { get; }
    public ICommand DecrementCommand { get; }

    readonly JsonNode? _default;
    bool _bool;
    string _str = "";
    double _num;
    string _saved = "";

    public event Action<SettingVM>? Changed;

    static readonly Lazy<IReadOnlyList<string>> Fonts = new(() =>
    {
        // GDI families: what the apps render with (System.Drawing).
        try { return System.Drawing.FontFamily.Families.Select(f => f.Name).Distinct().OrderBy(n => n).ToList(); }
        catch { return Array.Empty<string>(); }
    });
    public static IReadOnlyList<string> FontNames => Fonts.Value;

    /// <summary>
    /// Fonts that stay crisp on a 128x40 screen drawn without smoothing: Windows' screen fonts (hinted for
    /// small sizes), a few chunky ones that read well as 3D letters, and pixel fonts if you've installed any.
    /// </summary>
    static readonly string[] Recommended =
    {
        "Tahoma", "Verdana", "Segoe UI", "Microsoft Sans Serif", "Arial", "Trebuchet MS", "Bahnschrift",
        "Lucida Console", "Consolas", "Arial Black", "Impact", "Segoe UI Black",
        "Press Start 2P", "Silkscreen", "Pixelify Sans", "VT323", "Tiny5", "Pixel Operator", "Monocraft", "Jersey 10",
    };

    public sealed record FontChoice(string Name, string Group)
    {
        public override string ToString() => Name;   // what the editable box shows
    }

    /// <summary>Installed fonts for the font dropdowns: the recommended ones first, under their own heading.</summary>
    public static System.ComponentModel.ICollectionView FontChoices => FontView.Value;
    static readonly Lazy<System.ComponentModel.ICollectionView> FontView = new(() =>
    {
        var installed = new HashSet<string>(Fonts.Value, StringComparer.OrdinalIgnoreCase);
        var best = Recommended.Where(installed.Contains).Select(n => Fonts.Value.First(f => string.Equals(f, n, StringComparison.OrdinalIgnoreCase))).ToList();
        var items = best.OrderBy(n => n).Select(n => new FontChoice(n, "Best on the screen"))
            .Concat(Fonts.Value.Except(best).Select(n => new FontChoice(n, "Other installed fonts"))).ToList();
        var view = new System.Windows.Data.ListCollectionView(items);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(FontChoice.Group)));
        return view;
    });

    SettingVM(string key, JsonObject p, SettingKind kind, int index)
    {
        Key = key;
        Kind = kind;
        Label = Str(p["title"]) ?? Text.Label(key);
        Description = Str(p["description"]) ?? "";
        // "x-enum-descriptions": { "option": "text", ... }: a dropdown describes only the option that's selected.
        if (p["x-enum-descriptions"] is JsonObject descs)
        {
            _optionDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (opt, text) in descs) _optionDescriptions[opt] = Str(text) ?? "";
        }
        // "x-enum-aliases": { "oldValue": "option", ... }: values an older version saved, shown (and saved) as their new option.
        if (p["x-enum-aliases"] is JsonObject aliases)
        {
            _aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (old, now) in aliases) if (Str(now) is { } n) _aliases[old] = n;
        }
        Group = Str(p["x-group"]) ?? "General";
        Order = Num(p["x-order"]) ?? 1000 + index;
        _default = p["default"]?.DeepClone();
        IsInteger = Str(p["type"]) == "integer" || (p["type"] is JsonArray a && a.Any(t => Str(t) == "integer"));
        Min = Num(p["minimum"]) ?? double.MinValue;
        Max = Num(p["maximum"]) ?? double.MaxValue;
        Step = Num(p["multipleOf"]) ?? Num(p["x-step"]) ?? (key.EndsWith("Ms", StringComparison.Ordinal) ? 100 : 1);
        Options = p["enum"] is JsonArray e ? e.Select(n => Str(n) ?? n?.ToJsonString() ?? "").ToList() : Array.Empty<string>();
        IncrementCommand = new RelayCommand(_ => NumberValue = Snap(_num + Step));
        DecrementCommand = new RelayCommand(_ => NumberValue = Snap(_num - Step));
        if (kind == SettingKind.List && p["items"]?["properties"] is JsonObject itemProps)
        {
            foreach (var (k, f) in itemProps)
                if (f is JsonObject fo) Fields.Add(new ListFieldDef(k, fo));
            MaxItems = (int)(Num(p["maxItems"]) ?? 50);
        }
        AddCommand = new RelayCommand(_ => AddRow(), _ => CanAdd);
        AddLabel = Str(p["x-add-title"]) ?? "Add";
        // "x-categories": { "Kind": ["option", ...], ... }: a dropdown that first picks the kind, then an option of that kind.
        if (p["x-categories"] is JsonObject cats)
            foreach (var (name, list) in cats)
                if (list is JsonArray catList && catList.Count > 0) _categories.Add((name, catList.Select(n => Str(n) ?? "").Where(Options.Contains).ToList()));
        _categories.RemoveAll(c => c.Options.Count == 0);
        CategoryKey = Str(p["x-category-key"]);
        IsHidden = p["x-hidden"] is JsonValue hid && hid.TryGetValue(out bool isHidden) && isHidden;
        IsSub = p["x-sub"] is JsonValue sub && sub.TryGetValue(out bool isSub) && isSub;
        ResetKeys = p["x-keys"] is JsonArray keys ? keys.Select(n => Str(n) ?? "").ToList() : new List<string>();
        ResetCommand = new RelayCommand(_ => ResetRequested?.Invoke(this));
        // "x-action": "buttons" + "x-buttons": [{ "label", "icon", "command" }]: buttons that send a command to the app.
        if (p["x-buttons"] is JsonArray buttons)
            foreach (var b in buttons.OfType<JsonObject>())
            {
                string cmd = Str(b["command"]) ?? "";
                Buttons.Add(new CommandButton(Str(b["label"]) ?? cmd, Str(b["icon"]) ?? "", cmd, new RelayCommand(_ => CommandRequested?.Invoke(cmd))));
            }
        // "x-show-when": { "otherKey": ["value", ...] }: shown only while every listed setting has one of its values.
        // A list of such objects: shown while any one of them holds (e.g. playing OR idle screen is "cycle").
        var whens = p["x-show-when"] switch
        {
            JsonObject o => new[] { o },
            JsonArray list => list.OfType<JsonObject>().ToArray(),
            _ => Array.Empty<JsonObject>(),
        };
        foreach (var when in whens)
        {
            var cond = new Dictionary<string, string[]>();
            foreach (var (k, v) in when)
                cond[k] = v is JsonArray arr ? arr.Select(ValueText).ToArray() : new[] { ValueText(v) };
            ShowWhen.Add(cond);
        }
    }

    readonly Dictionary<string, string>? _optionDescriptions;
    readonly Dictionary<string, string>? _aliases;

    /// <summary>The text under the label: the selected option's "x-enum-descriptions" entry (none if it has no entry),
    /// or the plain "description" for settings without that hint.</summary>
    public string DescriptionText => _optionDescriptions is null ? Description
        : _optionDescriptions.TryGetValue(_str, out var d) ? d : "";

    /// <summary>"x-show-when" conditions: the row shows while any one of them fully holds (none = always).</summary>
    public List<Dictionary<string, string[]>> ShowWhen { get; } = new();

    // ---- categorized dropdown ("x-categories") ----

    readonly List<(string Name, List<string> Options)> _categories = new();
    public bool HasCategories => _categories.Count > 0;
    public IReadOnlyList<string> CategoryNames => _categories.Select(c => c.Name).ToList();

    /// <summary>"x-category-key": another (usually "x-hidden") setting that stores the chosen kind, so the app can use it too.</summary>
    public string? CategoryKey { get; }
    internal SettingVM? CategorySource { get; set; }

    /// <summary>"x-hidden": kept and saved, never shown as its own row.</summary>
    public bool IsHidden { get; }

    /// <summary>The kind shown in the first box: the stored kind (x-category-key) if the value is in it, else the first kind that has the value.
    /// Picking another kind stores it and selects its first option unless the current value is in it.</summary>
    public string Category
    {
        get
        {
            if (CategorySource != null)
            {
                var stored = _categories.FirstOrDefault(c => string.Equals(c.Name, CategorySource.StringValue, StringComparison.OrdinalIgnoreCase));
                if (stored.Options?.Contains(_str) == true) return stored.Name;
            }
            return _categories.FirstOrDefault(c => c.Options.Contains(_str)).Name ?? _categories.FirstOrDefault().Name ?? "";
        }
        set
        {
            if (value is null || value == Category) return;
            var cat = _categories.FirstOrDefault(c => c.Name == value);
            if (cat.Options is not { Count: > 0 }) return;
            if (CategorySource != null)
                CategorySource.StringValue = CategorySource.Options.FirstOrDefault(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase)) ?? CategorySource.StringValue;
            if (!cat.Options.Contains(_str)) StringValue = cat.Options[0];
            else RefreshCategory();
        }
    }

    internal void RefreshCategory() { Raise(nameof(Category)); Raise(nameof(CategoryOptions)); }

    /// <summary>The options of the current kind only.</summary>
    public IReadOnlyList<string> CategoryOptions =>
        _categories.FirstOrDefault(c => c.Name == Category).Options ?? (IReadOnlyList<string>)Options;

    /// <summary>"x-add-title": the label on a list's add button.</summary>
    public string AddLabel { get; }

    /// <summary>"x-sub": a setting that belongs to the one above it (e.g. an effect's colours): drawn indented.</summary>
    public bool IsSub { get; }

    /// <summary>"x-action": "buttons": the row's buttons, and the event that sends one's command.</summary>
    public List<CommandButton> Buttons { get; } = new();
    public event Action<string>? CommandRequested;

    /// <summary>"x-format": "place": the saved text without its "@lat,lon" tail, for showing.</summary>
    public string PlaceText => _str.Contains('@') ? _str[.._str.LastIndexOf('@')].Trim() : _str.Length > 0 ? _str : "None yet";
    public ICommand PickPlaceCommand => new RelayCommand(_ =>
    {
        var owner = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);
        var w = new PlaceWindow(_str) { Owner = owner };
        if (w.ShowDialog() == true && w.Picked is string picked) StringValue = picked;
    });

    /// <summary>"x-action": "reset": the settings this button puts back to their defaults ("x-keys").</summary>
    public IReadOnlyList<string> ResetKeys { get; }
    public ICommand ResetCommand { get; }
    public event Action<SettingVM>? ResetRequested;

    bool _visible = true;
    /// <summary>False while an "x-show-when" condition isn't met (the row is hidden, its value kept).</summary>
    public bool IsVisible { get => _visible; internal set => Set(ref _visible, value); }

    bool _divider;
    /// <summary>A divider above the row: only between visible rows.</summary>
    public bool ShowDivider { get => _divider; internal set => Set(ref _divider, value); }

    /// <summary>The current value as text, for "x-show-when" ("true"/"false" for switches).</summary>
    public string CurrentText => Canonical();

    static string ValueText(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) ? (b ? "true" : "false") : Str(n) ?? n?.ToJsonString() ?? "";

    // ---- lists (an array of objects whose fields are all dropdowns, e.g. keybinds) ----

    public bool IsList => Kind == SettingKind.List;
    public bool IsSingle => Kind != SettingKind.List;
    public List<ListFieldDef> Fields { get; } = new();
    public ObservableCollection<ListRowVM> Rows { get; } = new();
    public int MaxItems { get; }
    public bool CanAdd => Rows.Count < MaxItems;
    public bool HasRows => Rows.Count > 0;
    public bool NoRows => Rows.Count == 0;
    public ICommand AddCommand { get; }

    void AddRow()
    {
        var row = new ListRowVM(this, null);
        // A field marked x-unique (the key) starts at the first value no other row uses.
        foreach (var f in row.Cells.Where(c => c.Def.Unique))
            if (f.Options.FirstOrDefault(o => Rows.All(r => r.Get(f.Def.Key) != o)) is string free) f.SetQuietly(free);
        Rows.Add(row);
        RowsChanged();
    }

    internal void RemoveRow(ListRowVM row) { Rows.Remove(row); RowsChanged(); }

    internal void RowsChanged()
    {
        Raise(nameof(HasRows)); Raise(nameof(NoRows)); Raise(nameof(CanAdd));
        CommandManager.InvalidateRequerySuggested();
        Changed?.Invoke(this);
    }

    public static SettingVM? Create(string key, JsonObject p, int index)
    {
        string type = p["type"] switch
        {
            JsonValue v => Str(v) ?? "",
            JsonArray a => a.Select(Str).FirstOrDefault(t => t != null && t != "null") ?? "",
            _ => "",
        };
        bool hasEnum = p["enum"] is JsonArray;
        bool hasRange = p["minimum"] != null && p["maximum"] != null;
        SettingKind? kind = type switch
        {
            _ when Str(p["x-action"]) == "reset" => SettingKind.Reset, // a button, not a value: resets "x-keys"
            _ when Str(p["x-action"]) == "buttons" => SettingKind.Buttons, // buttons that send commands to the app
            "string" when Str(p["x-format"]) == "place" => SettingKind.Place,
            "boolean" => SettingKind.Toggle,
            "string" when hasEnum => SettingKind.Choice,
            "string" when Str(p["x-format"]) == "color" => SettingKind.Color,
            "string" when Str(p["x-format"]) == "font" || key.EndsWith("font", StringComparison.OrdinalIgnoreCase) => SettingKind.Font,
            "string" => SettingKind.Text,
            "integer" or "number" => hasRange ? SettingKind.Slider : SettingKind.Number,
            "array" when p["items"]?["properties"] is JsonObject ip && ip.Count > 0
                         && ip.All(f => f.Value?["enum"] is JsonArray || Str(f.Value?["type"]) == "string") => SettingKind.List,
            _ when hasEnum => SettingKind.Choice,
            // Hidden objects/arrays (e.g. "keyEffects", "profiles"): kept as JSON for code like the key editor.
            "object" or "array" when p["x-hidden"] is JsonValue h && h.TryGetValue(out bool hidden) && hidden => SettingKind.Raw,
            _ => null, // objects/arrays: edit config.json by hand
        };
        return kind is SettingKind k ? new SettingVM(key, p, k, index) : null;
    }

    // ---- values ----

    public bool BoolValue
    {
        get => _bool;
        set { if (Set(ref _bool, value)) Changed?.Invoke(this); }
    }

    public string StringValue
    {
        get => _str;
        set
        {
            // A dropdown sends null while its list is swapped or reloaded: never save that as a choice.
            if (value is null && (HasCategories || Kind == SettingKind.Choice)) return;
            if (!Set(ref _str, value ?? "")) return;
            if (Kind == SettingKind.Place) Raise(nameof(PlaceText));
            if (HasCategories) { Raise(nameof(Category)); Raise(nameof(CategoryOptions)); }
            if (_optionDescriptions != null) Raise(nameof(DescriptionText));
            Changed?.Invoke(this);
        }
    }

    public double NumberValue
    {
        get => _num;
        set
        {
            if (Set(ref _num, Clamp(value))) Changed?.Invoke(this);
            Raise(nameof(NumberText));
        }
    }

    /// <summary>The number as text for the text box; invalid input snaps back on focus loss.</summary>
    public string NumberText
    {
        get => IsInteger ? _num.ToString("0", CultureInfo.InvariantCulture) : _num.ToString("0.###", CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) ||
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                NumberValue = d;
            Raise();
        }
    }

    double Snap(double v) => Step > 0 && Math.Abs(Step - 1) > 1e-9 ? Math.Round(v / Step) * Step : v;

    double Clamp(double v)
    {
        if (double.IsNaN(v)) v = 0;
        if (IsInteger) v = Math.Round(v);
        return Math.Max(Min, Math.Min(Max, v));
    }

    void Assign(JsonNode? node)
    {
        _rawCanon = null;
        switch (Kind)
        {
            case SettingKind.Toggle:
                _bool = Bool(node) ?? Bool(_default) ?? false;
                break;
            case SettingKind.Choice:
                string want = (Str(node) ?? Str(_default) ?? "").Trim();
                if (_aliases != null && _aliases.TryGetValue(want, out var alias)) want = alias;
                _str = Options.FirstOrDefault(o => string.Equals(o, want, StringComparison.OrdinalIgnoreCase))
                    ?? Options.FirstOrDefault(o => o == Str(_default))
                    ?? Options.FirstOrDefault() ?? want;
                break;
            case SettingKind.Text:
            case SettingKind.Place:
            case SettingKind.Font:
            case SettingKind.Color:
                _str = Str(node) ?? Str(_default) ?? "";
                break;
            case SettingKind.List:
                Rows.Clear();
                foreach (var item in (node as JsonArray ?? _default as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                    if (Rows.Count < MaxItems) Rows.Add(new ListRowVM(this, item));
                Raise(nameof(HasRows)); Raise(nameof(NoRows)); Raise(nameof(CanAdd));
                break;
            case SettingKind.Reset:
            case SettingKind.Buttons:
                break;
            case SettingKind.Raw:
                _raw = (node ?? _default)?.DeepClone();
                break;
            default:
                _num = Clamp(Num(node) ?? Num(_default) ?? (Min > double.MinValue ? Min : 0));
                break;
        }
    }

    /// <summary>Value from config.json (null = not in the file: use the default).</summary>
    public void Load(JsonNode? fileValue)
    {
        Assign(fileValue);
        _saved = Canonical();
        Raise(string.Empty);
    }

    public void ResetToDefault()
    {
        Assign(_default);
        Raise(string.Empty);
        Changed?.Invoke(this);
    }

    public bool IsDirty => Canonical() != _saved;
    public void MarkSaved() => _saved = Canonical();

    string Canonical() => Kind switch
    {
        SettingKind.Toggle => _bool ? "true" : "false",
        SettingKind.Choice or SettingKind.Text or SettingKind.Font or SettingKind.Color or SettingKind.Place => _str,
        SettingKind.List => ToJson().ToJsonString(),
        SettingKind.Reset or SettingKind.Buttons => "",
        SettingKind.Raw => _rawCanon ??= _raw?.ToJsonString() ?? "null",   // big (key effects, presets): cached until it changes
        _ => _num.ToString("R", CultureInfo.InvariantCulture),
    };

    // ---- for code that edits settings directly (the key editor) ----

    JsonNode? _raw;
    string? _rawCanon;

    /// <summary>A Raw setting's JSON (an object or array). Setting it counts as an edit.</summary>
    public JsonNode? RawValue
    {
        get => _raw;
        set
        {
            _raw = value?.DeepClone();
            _rawCanon = null;
            Raise();
            Changed?.Invoke(this);
        }
    }

    /// <summary>Sets the value from JSON as an edit (null = the default), e.g. when a preset is loaded.</summary>
    public void SetJson(JsonNode? node)
    {
        Assign(node);
        Raise(string.Empty);
        Changed?.Invoke(this);
    }

    /// <summary>What <see cref="ToJson"/> would give for this JSON (null = the default), without changing the setting.</summary>
    internal string CanonicalOf(JsonNode? node)
    {
        if (Kind == SettingKind.List) return node?.ToJsonString() ?? "";
        var keep = (_bool, _str, _num, _raw, _rawCanon);
        Assign(node);
        string c = Canonical();
        (_bool, _str, _num, _raw, _rawCanon) = keep;
        return c;
    }

    internal string CurrentCanonical => Canonical();

    public JsonNode ToJson() => Kind switch
    {
        SettingKind.Raw => _raw?.DeepClone() ?? _default?.DeepClone() ?? new JsonObject(),
        SettingKind.Toggle => JsonValue.Create(_bool),
        SettingKind.Choice or SettingKind.Text or SettingKind.Font or SettingKind.Color or SettingKind.Place => JsonValue.Create(_str),
        SettingKind.List => new JsonArray(Rows.Select(r => (JsonNode)r.ToJson()).ToArray()),
        SettingKind.Reset => JsonValue.Create(""), // never saved: a button is never dirty
        _ when IsInteger => JsonValue.Create((long)Math.Round(_num)),
        _ => JsonValue.Create(_num),
    };

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    // Any JSON number: parsed ones and ones made in code (e.g. JsonValue<int> from ToJson, kept in a saved preset).
    internal static double? Num(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
    static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) ? b : null;
}

/// <summary>
/// One column of a list setting, from items.properties in the schema. <c>x-enum-when</c> narrows the
/// options by another column's value, e.g. { "target": { "playing": [...], "idle": [...] } };
/// <c>x-unique</c> makes new rows start at a value no other row uses.
/// </summary>
/// <summary>
/// "x-options-from": "name" on a string setting or a list column: a dropdown of what the app detected on this PC,
/// read from detected.json next to the app ({ "name": ["option", ...] }). The schema's own "enum" comes first
/// (e.g. "auto"), then what was detected, then whatever config.json holds now (so a device that's off right now
/// stays selectable). Nobody has to guess what to type.
/// </summary>
static class DetectedOptions
{
    public const string FileName = "detected.json";

    public static void Apply(JsonObject props, string dir, string configPath)
    {
        JsonObject? detected = null, config = null;
        try
        {
            string f = Path.Combine(dir, FileName);
            if (File.Exists(f)) detected = JsonNode.Parse(File.ReadAllText(f)) as JsonObject;
        }
        catch { }
        try { if (File.Exists(configPath)) config = ConfigFile.Read(configPath); } catch { }
        foreach (var (key, node) in props)
        {
            if (node is not JsonObject p) continue;
            if (SettingVM.Str(p["x-options-from"]) is string from)
                Merge(p, detected?[from], new[] { SettingVM.Str(config?[key]) });
            if (p["items"]?["properties"] is JsonObject cols)
                foreach (var (col, cn) in cols)
                    if (cn is JsonObject c && SettingVM.Str(c["x-options-from"]) is string cfrom)
                        Merge(c, detected?[cfrom], (config?[key] as JsonArray)?.Select(r => SettingVM.Str(r?[col])) ?? Enumerable.Empty<string?>());
        }
    }

    static void Merge(JsonObject p, JsonNode? found, IEnumerable<string?> saved)
    {
        var list = (p["enum"] as JsonArray)?.Select(SettingVM.Str).OfType<string>().ToList() ?? new List<string>();
        foreach (var s in (found as JsonArray ?? new JsonArray()).Select(SettingVM.Str).Concat(saved))
            if (!string.IsNullOrWhiteSpace(s) && !list.Contains(s, StringComparer.OrdinalIgnoreCase)) list.Add(s);
        p["enum"] = new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    }
}

public sealed class ListFieldDef
{
    public string Key { get; }
    public string Label { get; }
    public IReadOnlyList<string> Options { get; }
    public string? Default { get; }
    public bool Unique { get; }
    public string? WhenKey { get; }
    /// <summary>A column without "enum": typed text (e.g. an optional name), not a dropdown.</summary>
    public bool IsText { get; }
    public bool IsChoice => !IsText;
    public int MaxLength { get; }
    readonly Dictionary<string, List<string>> _when = new(StringComparer.OrdinalIgnoreCase);

    public ListFieldDef(string key, JsonObject p)
    {
        Key = key;
        Label = SettingVM.Str(p["title"]) ?? Text.Label(key);
        Options = (p["enum"] as JsonArray ?? new JsonArray()).Select(n => SettingVM.Str(n) ?? "").ToList();
        Default = SettingVM.Str(p["default"]);
        Unique = p["x-unique"] is JsonValue u && u.TryGetValue(out bool b) && b;
        IsText = p["enum"] is not JsonArray;
        MaxLength = (int)(SettingVM.Num(p["maxLength"]) ?? 0);
        if (p["x-enum-when"] is JsonObject w && w.FirstOrDefault() is var (whenKey, map) && map is JsonObject m)
        {
            WhenKey = whenKey;
            foreach (var (val, list) in m)
                if (list is JsonArray a) _when[val] = a.Select(n => SettingVM.Str(n) ?? "").ToList();
        }
    }

    public IReadOnlyList<string> OptionsFor(ListRowVM row) =>
        WhenKey != null && _when.TryGetValue(row.Get(WhenKey) ?? "", out var list) ? list : Options;
}

public sealed class ListRowVM
{
    public SettingVM Owner { get; }
    public List<ListCellVM> Cells { get; }
    public ICommand RemoveCommand { get; }

    public ListRowVM(SettingVM owner, JsonObject? item)
    {
        Owner = owner;
        Cells = owner.Fields.Select(f => new ListCellVM(this, f)).ToList();
        foreach (var c in Cells) c.SetQuietly(SettingVM.Str(item?[c.Def.Key]));  // in order, so dependent options resolve
        RemoveCommand = new RelayCommand(_ => owner.RemoveRow(this));
    }

    public string? Get(string key) => Cells.FirstOrDefault(c => c.Def.Key == key)?.Value;

    internal void CellChanged(ListCellVM cell)
    {
        foreach (var c in Cells.Where(c => c.Def.WhenKey == cell.Def.Key)) c.RefreshOptions();
        Owner.RowsChanged();
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        foreach (var c in Cells) o[c.Def.Key] = c.Value;
        return o;
    }
}

public sealed class ListCellVM : ObservableObject
{
    public ListFieldDef Def { get; }
    readonly ListRowVM _row;
    string _value = "";
    IReadOnlyList<string> _options;

    public ListCellVM(ListRowVM row, ListFieldDef def) { _row = row; Def = def; _options = def.Options; }

    public IReadOnlyList<string> Options => _options;

    public string Value
    {
        get => _value;
        set
        {
            if (value is null || value == _value) return;   // the ComboBox sends null while its list is swapped
            if (Def.IsText && Def.MaxLength > 0 && value.Length > Def.MaxLength) value = value[..Def.MaxLength];
            _value = value;
            Raise();
            _row.CellChanged(this);
        }
    }

    /// <summary>Sets the value without counting it as an edit; falls back to the default/first valid option.</summary>
    internal void SetQuietly(string? want)
    {
        _options = Def.OptionsFor(_row);
        _value = Pick(want);
        Raise(nameof(Options)); Raise(nameof(Value));
    }

    /// <summary>Another column changed: this column's choices may be different now.</summary>
    internal void RefreshOptions()
    {
        _options = Def.OptionsFor(_row);
        string keep = Pick(_value);
        Raise(nameof(Options));
        if (keep != _value) _value = keep;
        Raise(nameof(Value));
    }

    string Pick(string? want) => Def.IsText ? (want ?? Def.Default ?? "") :
        _options.FirstOrDefault(o => string.Equals(o, want, StringComparison.OrdinalIgnoreCase))
        ?? _options.FirstOrDefault(o => o == Def.Default) ?? _options.FirstOrDefault() ?? "";
}

/// <summary>A section of the settings page (schema "x-group"). With "x-layout": "tabs" each group is a tab; "x-groups" gives it an icon and a description.</summary>
public sealed class SettingGroup : ObservableObject
{
    public string Name { get; }
    public IReadOnlyList<SettingVM> Items { get; }
    public string Icon { get; }
    public string Description { get; }
    public bool HasIcon => Icon.Length > 0;
    public bool HasDescription => Description.Length > 0;
    readonly AppSettingsForm _form;

    public SettingGroup(AppSettingsForm form, string name, IReadOnlyList<SettingVM> items, string icon, string description)
    {
        _form = form; Name = name; Items = items; Icon = icon; Description = description;
    }

    bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set { if (value && !_selected) _form.Select(this); }
    }

    internal void SetSelected(bool v) { if (Set(ref _selected, v, nameof(IsSelected))) Raise(nameof(IsShown)); }

    public bool IsShown => !_form.UseTabs || _selected;
    public bool ShowHeader => !_form.UseTabs;

    internal void RefreshLayout() { Raise(nameof(IsShown)); Raise(nameof(ShowHeader)); }
}

/// <summary>An app's settings page: built from config.schema.json, saved into config.json on Apply.</summary>
public sealed class AppSettingsForm : ObservableObject
{
    public HubApp App { get; }
    public ObservableCollection<SettingGroup> Groups { get; } = new();
    readonly List<SettingVM> _all = new();
    DateTime _configStamp;

    readonly System.Windows.Threading.DispatcherTimer _autoTimer;

    public AppSettingsForm(HubApp app, bool autoApply)
    {
        App = app;
        AutoApply = autoApply;
        _autoTimer = new System.Windows.Threading.DispatcherTimer();
        _autoTimer.Tick += (_, _) =>
        {
            _autoTimer.Stop();
            // Still dragging a slider or holding a button: wait for the release, then save shortly after.
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
            {
                _autoTimer.Interval = TimeSpan.FromMilliseconds(300);
                _autoTimer.Start();
                return;
            }
            if (IsDirty) Apply();
        };
    }

    /// <summary>Flux setting "Apply changes automatically": no Apply button, saves after a short pause.</summary>
    public bool AutoApply { get; }
    public bool ManualApply => !AutoApply;

    /// <summary>Switches, dropdowns and colours save almost at once (a colour drag saves when you let go); steppers, sliders and text wait for a 1.2 s pause,
    /// so clicking + five times quickly is one save. Nothing saves while the mouse button is held.</summary>
    static TimeSpan DelayFor(SettingKind kind) =>
        kind is SettingKind.Toggle or SettingKind.Choice or SettingKind.List or SettingKind.Color or SettingKind.Raw ? TimeSpan.FromMilliseconds(120) : TimeSpan.FromMilliseconds(1200);

    /// <summary>Saves a change still waiting out its delay (e.g. when leaving the page).</summary>
    public void Flush()
    {
        // Leaving with the key editor's notice unanswered: nothing was saved, so put the change back.
        if (Editor?.WarningOpen == true) Editor.WarnCancel();
        if (!_autoTimer.IsEnabled) return;
        _autoTimer.Stop();
        if (IsDirty) Apply();
    }

    bool _useTabs;
    /// <summary>Schema "x-layout": "tabs": one tab per group instead of one long list.</summary>
    public bool UseTabs { get => _useTabs; private set => Set(ref _useTabs, value); }

    /// <summary>The tab last open per app, so coming back to an app's page reopens it.</summary>
    static readonly Dictionary<string, string> LastTab = new();

    internal void Select(SettingGroup? group)
    {
        foreach (var g in Groups) g.SetSelected(g == group);
        foreach (var g in Groups) g.RefreshLayout();
        if (group != null) LastTab[App.Name] = group.Name;
        Raise(nameof(ShowKeyboardHint));
        Editor?.OnTabChanged();
    }

    // ---- key editor (schema "x-keyboard"): shown instead of the normal page while the window is maximized ----

    /// <summary>The per-key editor, if the schema has "x-keyboard".</summary>
    public KeyEditor? Editor { get; private set; }
    public bool HasKeyboard => Editor != null;

    bool _maximized;
    /// <summary>Set by the window: the editor needs the room of a maximized window.</summary>
    public bool IsMaximized
    {
        get => _maximized;
        set
        {
            if (!Set(ref _maximized, value)) return;
            Raise(nameof(ShowEditor)); Raise(nameof(ShowNormal)); Raise(nameof(ShowKeyboardHint));
            Editor?.SetActive(ShowEditor);
        }
    }

    public bool ShowEditor => HasKeyboard && _maximized;
    public bool ShowNormal => !ShowEditor;
    /// <summary>The normal page's note that it sets the whole keyboard, and that maximizing opens the per-key editor.</summary>
    public bool ShowKeyboardHint => HasKeyboard && !_maximized;

    public SettingGroup? SelectedGroup => Groups.FirstOrDefault(g => g.IsSelected);

    internal IReadOnlyList<SettingVM> AllSettings => _all;
    internal SettingVM? Find(string key) => _all.FirstOrDefault(s => s.Key == key);

    /// <summary>Applies "x-show-when" (a few passes, so a row that depends on a hidden row hides too) and dividers.</summary>
    void UpdateVisibility()
    {
        var byKey = _all.ToDictionary(s => s.Key);
        for (int pass = 0; pass < 3; pass++)
            foreach (var s in _all)
                s.IsVisible = !s.IsHidden && (s.ShowWhen.Count == 0 || s.ShowWhen.Any(cond => cond.All(c => byKey.TryGetValue(c.Key, out var o)
                    && (o.IsVisible || o.IsHidden) && c.Value.Contains(o.CurrentText, StringComparer.OrdinalIgnoreCase))));
        foreach (var g in Groups)
        {
            bool any = false;
            foreach (var s in g.Items) { s.ShowDivider = any && s.IsVisible; any |= s.IsVisible; }
        }
    }

    public bool HasSettings => _all.Count > 0;
    public bool NoSettings => _all.Count == 0;
    public bool IsDirty => _all.Any(s => s.IsDirty);

    string? _message;
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(_message);
    bool _messageIsError;
    public bool MessageIsError { get => _messageIsError; private set => Set(ref _messageIsError, value); }

    internal void Say(string? text, bool error = false) { MessageIsError = error; Message = text; }

    public void Load()
    {
        _appStamp = AppStamp();
        _all.Clear();
        Groups.Clear();
        UseTabs = false;
        if (File.Exists(App.SchemaPath))
        {
            try
            {
                var schema = JsonNode.Parse(File.ReadAllText(App.SchemaPath), null,
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (schema?["properties"] is JsonObject props)
                {
                    DetectedOptions.Apply(props, App.Dir, App.ConfigPath);
                    int i = 0;
                    foreach (var (key, node) in props)
                        if (node is JsonObject p && SettingVM.Create(key, p, i++) is SettingVM s)
                        {
                            s.Changed += OnSettingChanged;
                            s.CommandRequested += SendCommand;
                            s.ResetRequested += r =>
                            {
                                foreach (var k in r.ResetKeys)
                                    _all.FirstOrDefault(o => o.Key == k)?.ResetToDefault();
                            };
                            _all.Add(s);
                        }
                }
                foreach (var s in _all.Where(s => s.CategoryKey != null))
                    s.CategorySource = _all.FirstOrDefault(o => o.Key == s.CategoryKey && o.Kind == SettingKind.Choice);
                UseTabs = SettingVM.Str(schema?["x-layout"]) == "tabs";
                var info = schema?["x-groups"] as JsonObject;
                // Hidden settings ("x-hidden") never show, so they don't make a group (or a tab) of their own.
                foreach (var g in _all.Where(s => !s.IsHidden).GroupBy(s => s.Group).OrderBy(g => g.Min(s => s.Order)))
                    Groups.Add(new SettingGroup(this, g.Key, g.OrderBy(s => s.Order).ToList(),
                        SettingVM.Str(info?[g.Key]?["icon"]) ?? "", SettingVM.Str(info?[g.Key]?["description"]) ?? ""));
                Editor?.Dispose();
                Editor = schema?["x-keyboard"] is JsonObject kb ? new KeyEditor(this, kb, schema?["x-profiles"] as JsonObject, schema?["properties"] as JsonObject) : null;
                if (Editor != null) Editor.PropertyChanged += OnEditorChanged;
                LastTab.TryGetValue(App.Name, out string? last);
                Select(Groups.FirstOrDefault(g => g.Name == last) ?? Groups.FirstOrDefault());
            }
            catch (Exception ex) { Say("Couldn't read config.schema.json: " + ex.Message, true); }
        }
        LoadValues();
        Raise(nameof(HasSettings)); Raise(nameof(NoSettings));
        Raise(nameof(Editor)); Raise(nameof(HasKeyboard)); Raise(nameof(ShowEditor)); Raise(nameof(ShowNormal)); Raise(nameof(ShowKeyboardHint));
        Editor?.SetActive(ShowEditor);
    }

    /// <summary>The page is closing: stop the key editor's preview.</summary>
    public void Close() => Editor?.Dispose();

    void LoadValues()
    {
        JsonObject? config = null;
        _configStamp = Stamp(App.ConfigPath);
        if (File.Exists(App.ConfigPath))
        {
            try { config = ConfigFile.Read(App.ConfigPath); }
            catch (Exception ex)
            {
                Say("config.json can't be read right now (" + ex.Message + "). Showing defaults.", true);
                _configStamp = DateTime.MinValue;   // try again next second, not only once the file changes again
            }
        }
        foreach (var s in _all) s.Load(config?[s.Key]);
        foreach (var s in _all.Where(s => s.CategorySource != null)) s.RefreshCategory(); // its kind may have loaded after it
        UpdateVisibility();
        Raise(nameof(IsDirty));
        Editor?.OnValuesLoaded();
    }

    /// <summary>
    /// Picks up changes made outside the hub, unless the user has unsaved changes here: config.json edited, or the
    /// app updated or rebuilt (a new config.schema.json or exe), which rebuilds the page in place on the same tab.
    /// Returns true if the page was rebuilt.
    /// </summary>
    public bool ReloadIfChanged()
    {
        if (IsDirty || Editor?.WarningOpen == true) return false;
        if (AppStamp() != _appStamp)
        {
            Log.Write($"{App.Name}: its files changed; reloading its settings page");
            Load();
            return true;
        }
        if (Stamp(App.ConfigPath) != _configStamp) LoadValues();
        return false;
    }

    DateTime _appStamp;
    // detected.json too: what the app found on this PC (devices, adapters...) fills dropdowns ("x-options-from").
    DateTime AppStamp() => new(new[] { Stamp(App.SchemaPath).Ticks, Stamp(App.ExePath).Ticks, Stamp(Path.Combine(App.Dir, DetectedOptions.FileName)).Ticks }.Max(), DateTimeKind.Utc);

    /// <summary>Selects a tab by name (e.g. after Flux restarted on this page).</summary>
    public void SelectGroupNamed(string name)
    {
        if (Groups.FirstOrDefault(g => g.Name == name) is { } g) Select(g);
    }

    public void ResetToDefaults()
    {
        // Saved presets aren't settings: Reset to Default never deletes them.
        foreach (var s in _all.Where(s => s.Key != Editor?.ProfilesKey)) s.ResetToDefault();
        if (!AutoApply) Say(IsDirty ? "Defaults filled in. Apply to save them." : "Everything is already at its default.");
        else if (!IsDirty) Say("Everything is already at its default.");
    }

    public void Discard() => LoadValues();

    public bool Apply()
    {
        if (Editor?.WarningOpen == true) { Say("Answer the notice about keys with their own look first.", true); return false; }
        var changes = _all.Where(s => s.IsDirty).Select(s => new KeyValuePair<string, JsonNode>(s.Key, s.ToJson())).ToList();
        if (changes.Count == 0) return true;
        try
        {
            ConfigFile.SetValues(App.ConfigPath, changes);
            foreach (var s in _all) s.MarkSaved();
            _configStamp = Stamp(App.ConfigPath);
            Raise(nameof(IsDirty));
            Log.Write($"{App.Name}: saved {changes.Count} setting(s): {string.Join(", ", changes.Select(c => c.Key))}");
            Say(App.IsRunning ? "Saved. The app picks it up within a second." : "Saved. Takes effect when the app starts.");
            _savedAt = DateTime.UtcNow;
            return true;
        }
        catch (Exception ex)
        {
            Say("Couldn't save: " + ex.Message, true);
            return false;
        }
    }

    DateTime _savedAt;

    void OnSettingChanged(SettingVM s)
    {
        foreach (var d in _all.Where(d => d.CategorySource == s)) d.RefreshCategory();
        UpdateVisibility();
        Raise(nameof(IsDirty));
        Editor?.OnSettingChanged(s);
        if (!AutoApply) { Say(null); return; }
        // The key editor's notice is asking first: nothing is saved until it's answered.
        if (Editor?.WarningOpen == true) { _autoTimer.Stop(); return; }
        // Keep "Saved" visible between quick auto-saves instead of flashing it.
        if (DateTime.UtcNow - _savedAt > TimeSpan.FromSeconds(4)) Say(null);
        var delay = DelayFor(s.Kind);
        if (_autoTimer.IsEnabled && _autoTimer.Interval > delay) delay = _autoTimer.Interval; // a slow change is still pending
        _autoTimer.Stop();
        _autoTimer.Interval = delay;
        _autoTimer.Start();
    }

    /// <summary>The notice was answered: auto-save what it held back.</summary>
    void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(KeyEditor.WarningOpen) || Editor?.WarningOpen != false || !AutoApply || !IsDirty) return;
        _autoTimer.Stop();
        _autoTimer.Interval = TimeSpan.FromMilliseconds(120);
        _autoTimer.Start();
    }

    static DateTime Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    /// <summary>"x-action": "buttons": hands the command to the app as a line in command.txt next to its exe.</summary>
    void SendCommand(string command)
    {
        if (!App.IsRunning) { Say($"{App.DisplayName} isn't running. Turn it on to use this.", true); return; }
        try
        {
            File.AppendAllText(Path.Combine(App.Dir, "command.txt"), command + Environment.NewLine);
            Say(null);
        }
        catch (Exception ex) { Say("Couldn't send that: " + ex.Message, true); }
    }
}

/// <summary>Picks the control for a setting row.</summary>
public sealed class SettingControlSelector : DataTemplateSelector
{
    public DataTemplate? Toggle { get; set; }
    public DataTemplate? Choice { get; set; }
    public DataTemplate? CategoryChoice { get; set; }
    public DataTemplate? Slider { get; set; }
    public DataTemplate? Number { get; set; }
    public DataTemplate? Text { get; set; }
    public DataTemplate? Font { get; set; }
    public DataTemplate? Color { get; set; }
    public DataTemplate? Reset { get; set; }
    public DataTemplate? Buttons { get; set; }
    public DataTemplate? Place { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => (item as SettingVM)?.Kind switch
    {
        SettingKind.Toggle => Toggle,
        SettingKind.Choice => (item as SettingVM)!.HasCategories && CategoryChoice != null ? CategoryChoice : Choice,
        SettingKind.Slider => Slider,
        SettingKind.Number => Number,
        SettingKind.Text => Text,
        SettingKind.Font => Font,
        SettingKind.Color => Color,
        SettingKind.Reset => Reset,
        SettingKind.Buttons => Buttons,
        SettingKind.Place => Place,
        _ => null,
    };
}

/// <summary>
/// A tab's content: an icon and a name side by side. In a crowded strip (TabStrip.Compact) only the selected tab
/// keeps its name; the others show just their icon (the name is the tooltip).
/// </summary>
public sealed class IconOrLabel : Panel
{
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(bool), typeof(IconOrLabel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => TabStrip.Remeasure(d)));
    public bool Selected { get => (bool)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    bool _iconOnly;

    /// <summary>Icon + gap + name, unclipped.</summary>
    public double NaturalWidth { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        var icon = InternalChildren.Count > 0 ? InternalChildren[0] : null;
        var label = InternalChildren.Count > 1 ? InternalChildren[1] : null;
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        icon?.Measure(inf);
        label?.Measure(inf);
        double iw = icon?.Visibility == Visibility.Visible ? icon.DesiredSize.Width : 0, lw = label?.DesiredSize.Width ?? 0;
        double h = Math.Max(icon?.DesiredSize.Height ?? 0, label?.DesiredSize.Height ?? 0);
        NaturalWidth = iw + lw;
        _iconOnly = iw > 0 && TabStrip.GetCompact(this) && !Selected;
        if (_iconOnly) return new Size(Math.Max(0, iw - 8), h); // the icon's right margin isn't needed alone
        return new Size(Math.Min(NaturalWidth, available.Width), h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var icon = InternalChildren.Count > 0 ? InternalChildren[0] : null;
        var label = InternalChildren.Count > 1 ? InternalChildren[1] : null;
        double iw = icon?.Visibility == Visibility.Visible ? icon.DesiredSize.Width : 0;
        if (_iconOnly)
        {
            icon?.Arrange(new Rect(0, 0, iw, final.Height));
            label?.Arrange(new Rect(0, 0, 0, 0));
        }
        else
        {
            icon?.Arrange(new Rect(0, 0, iw, final.Height));
            label?.Arrange(new Rect(iw, 0, Math.Max(0, final.Width - iw), final.Height));
        }
        return final;
    }
}

/// <summary>
/// A row of tabs. When every name fits, the tabs share the width evenly. When they don't, the strip goes compact:
/// the selected tab gets room for its icon and name, and the rest share what's left, icon only. Nothing spills over.
/// </summary>
public sealed class TabStrip : Panel
{
    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached("Compact", typeof(bool), typeof(TabStrip),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static bool GetCompact(DependencyObject d) => (bool)d.GetValue(CompactProperty);
    public static void SetCompact(DependencyObject d, bool v) => d.SetValue(CompactProperty, v);

    const double Chrome = 20; // a tab's own margins around its content

    internal static void Remeasure(DependencyObject d)
    {
        for (var p = d; p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            if (p is TabStrip t) { t.InvalidateMeasure(); return; }
    }

    static IconOrLabel? Content(DependencyObject d)
    {
        if (d is IconOrLabel i) return i;
        for (int k = 0; k < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); k++)
            if (Content(System.Windows.Media.VisualTreeHelper.GetChild(d, k)) is { } f) return f;
        return null;
    }

    double[] _widths = Array.Empty<double>();

    protected override Size MeasureOverride(Size available)
    {
        int n = InternalChildren.Count;
        if (n == 0) return new Size(0, 0);
        double w = double.IsInfinity(available.Width) ? 10000 : available.Width;
        // Natural widths, measured wide open.
        foreach (UIElement c in InternalChildren) c.Measure(new Size(double.PositiveInfinity, available.Height));
        var parts = InternalChildren.Cast<UIElement>().Select(c => Content(c)).ToArray();
        double widest = parts.Max(p => p?.NaturalWidth ?? 0) + Chrome;
        bool compact = widest * n > w;
        SetCompact(this, compact);
        _widths = new double[n];
        if (!compact) for (int i = 0; i < n; i++) _widths[i] = w / n;
        else
        {
            int sel = Array.FindIndex(parts, p => p?.Selected == true);
            double selW = sel >= 0 ? Math.Min(parts[sel]!.NaturalWidth + Chrome, w * 0.5) : 0;
            double rest = n - (sel >= 0 ? 1 : 0) > 0 ? (w - selW) / (n - (sel >= 0 ? 1 : 0)) : 0;
            for (int i = 0; i < n; i++) _widths[i] = i == sel ? selW : rest;
        }
        double h = 0;
        for (int i = 0; i < n; i++)
        {
            InternalChildren[i].Measure(new Size(_widths[i], available.Height));
            h = Math.Max(h, InternalChildren[i].DesiredSize.Height);
        }
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0, scale = _widths.Sum() is double sum && sum > 0 ? final.Width / sum : 1;
        for (int i = 0; i < InternalChildren.Count && i < _widths.Length; i++)
        {
            double cw = _widths[i] * scale;
            InternalChildren[i].Arrange(new Rect(x, 0, cw, final.Height));
            x += cw;
        }
        return final;
    }
}

/// <summary>Indents sub-settings ("x-sub") under the setting they belong to.</summary>
public sealed class SubIndent : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? new Thickness(24, 0, 0, 0) : new Thickness(0);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolToVisibility : System.Windows.Data.IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Shows option values like "elapsed/total" as "Elapsed/total" without changing what's saved.</summary>
public sealed class CapitalizeConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) => Text.Capitalize(value?.ToString() ?? "");
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NotNullToVisibility : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) => value != null ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
