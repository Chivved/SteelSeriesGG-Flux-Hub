using System.Text.Json;

namespace Ambient;

/// <summary>
/// What a launcher/hub needs to show about the app. Written to status.json next to the exe
/// ONLY when a field changes (new track, play/pause, screen switch, GG connect/disconnect, error),
/// never on a timer, and without the playback position, so it's a few tiny writes per song.
/// </summary>
public sealed record AppStatus(
    bool Running,
    int Pid,
    bool GgConnected,
    string State,      // "playing" | "paused" | "idle" | "stopped"
    string Screen,     // "info" | "clock" | animation name | "cycle" | "none"
    string? Source,    // e.g. "Spotify.exe", "Chrome"
    string? Title,
    string? Artist,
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
            var json = JsonSerializer.Serialize(new { s.Running, s.Pid, s.GgConnected, s.State, s.Screen, s.Source,
                s.Title, s.Artist, s.LastError, UpdatedUtc = DateTime.UtcNow }, JsonOptions);
            // Write to a temp file and swap it in, so a reader never sees a half-written file.
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write("Could not write status.json: " + ex.Message); }
    }
}
