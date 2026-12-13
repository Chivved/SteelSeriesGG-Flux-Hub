using System.Text.Json;

namespace Prism;

/// <summary>
/// What a launcher/hub needs to show about the app. Written to status.json next to the exe ONLY when
/// a field changes (effect/colour switch, GG connect/disconnect, error), never on a timer.
/// </summary>
public sealed record AppStatus(
    bool Running,
    int Pid,
    bool GgConnected,
    string State,      // "running" | "stopped"
    string Effect,     // the effect showing, or "none"
    string Color,      // the colour as #RRGGBB (after brightness)
    string? LastError);

public static class Status
{
    public static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "status.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static AppStatus? _last;

    public static void Update(AppStatus s)
    {
        if (s == _last) return; // records compare by value: unchanged = no write
        _last = s;
        try
        {
            var json = JsonSerializer.Serialize(new { s.Running, s.Pid, s.GgConnected, s.State, s.Effect, s.Color, s.LastError,
                UpdatedUtc = DateTime.UtcNow }, JsonOptions);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write("Could not write status.json: " + ex.Message); }
    }
}
