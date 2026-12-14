using System.Text.Json.Nodes;

namespace Ambient;

/// <summary>
/// detected.json next to the exe: what Ambient found on this PC (battery devices, network adapters, apps that sent
/// notifications), so Flux can offer them in dropdowns ("x-options-from" in config.schema.json) instead of asking
/// you to type names. Names found once are kept, so a device that's switched off stays pickable.
/// Written only when something new turns up.
/// </summary>
public static class Detected
{
    private const int MaxPerList = 40;
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "detected.json");
    private static readonly object Gate = new();
    private static Dictionary<string, List<string>>? _lists;

    /// <summary>Adds names to a list (e.g. "batteryDevices"), saving the file if any were new.</summary>
    public static void Add(string list, IEnumerable<string> names)
    {
        lock (Gate)
        {
            _lists ??= Load();
            if (!_lists.TryGetValue(list, out var known)) _lists[list] = known = new List<string>();
            bool changed = false;
            foreach (var n in names.Select(n => n.Trim()).Where(n => n.Length > 0))
                if (!known.Contains(n, StringComparer.OrdinalIgnoreCase)) { known.Add(n); changed = true; }
            if (!changed) return;
            if (known.Count > MaxPerList) known.RemoveRange(0, known.Count - MaxPerList);
            try
            {
                var root = new JsonObject();
                foreach (var (k, v) in _lists) root[k] = new JsonArray(v.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex) { Log.Write("Could not write detected.json: " + ex.Message); }
        }
    }

    private static Dictionary<string, List<string>> Load()
    {
        var d = new Dictionary<string, List<string>>();
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o)
                foreach (var (k, v) in o)
                    if (v is JsonArray a) d[k] = a.Select(n => n?.ToString() ?? "").Where(s => s != "").ToList();
        }
        catch { }
        return d;
    }
}
