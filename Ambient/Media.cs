using Windows.Media.Control;

namespace Ambient;

public record Snapshot(
    string SourceId, string Title, string Artist, bool IsPlaying,
    TimeSpan Position, TimeSpan Length, DateTimeOffset PositionAt)
{
    public string TrackKey => $"{SourceId}\u0001{Title}\u0001{Artist}";

    /// <summary>Apps only report their position now and then, so extrapolate while playing.</summary>
    public TimeSpan PositionNow(DateTimeOffset now)
    {
        var p = Position + (IsPlaying ? now - PositionAt : TimeSpan.Zero);
        if (p < TimeSpan.Zero) p = TimeSpan.Zero;
        if (Length > TimeSpan.Zero && p > Length) p = Length;
        return p;
    }
}

/// <summary>
/// Watches ALL Windows media sessions (SMTC, the same list as the Windows volume flyout), not just the one
/// Windows calls "current", and picks one to show:
///   1. Something is playing: Spotify if PreferSpotify, else whichever started playing most recently.
///   2. Nothing playing: the last shown source, as paused, for IdleAfterPauseSeconds.
///   3. Otherwise (timed out, closed, nothing open): null, meaning the idle screen.
/// </summary>
public class MediaTracker
{
    private readonly GlobalSystemMediaTransportControlsSessionManager _mgr;
    private readonly Dictionary<string, DateTime> _playingSince = new();
    private string? _lastId;
    private DateTime _lastPlayingAt = DateTime.MinValue;

    public Config Config { get; set; }

    private MediaTracker(Config cfg, GlobalSystemMediaTransportControlsSessionManager mgr) { Config = cfg; _mgr = mgr; }

    public static async Task<MediaTracker> CreateAsync(Config cfg) =>
        new(cfg, await GlobalSystemMediaTransportControlsSessionManager.RequestAsync());

    public static bool IsSpotify(string id) => id.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    public async Task<Snapshot?> GetSnapshotAsync()
    {
        var now = DateTime.UtcNow;
        var sessions = _mgr.GetSessions().ToList();
        var playing = new List<GlobalSystemMediaTransportControlsSession>();
        var seen = new HashSet<string>();

        foreach (var s in sessions)
        {
            string id;
            bool isPlaying;
            try
            {
                id = s.SourceAppUserModelId;
                isPlaying = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch { continue; } // session closed while we were reading it
            seen.Add(id);
            if (isPlaying) { playing.Add(s); _playingSince.TryAdd(id, now); }
            else _playingSince.Remove(id);
        }
        // Forget players that closed, so a reopened one doesn't keep an old "started playing" time.
        foreach (var gone in _playingSince.Keys.Where(k => !seen.Contains(k)).ToList()) _playingSince.Remove(gone);

        GlobalSystemMediaTransportControlsSession? chosen;
        if (playing.Count > 0)
        {
            chosen = (Config.PreferSpotify ? playing.FirstOrDefault(s => IsSpotify(SafeId(s) ?? "")) : null)
                     // otherwise: whatever started playing most recently (ties keep the current one)
                     ?? playing.OrderByDescending(s => _playingSince.GetValueOrDefault(SafeId(s) ?? ""))
                               .ThenByDescending(s => SafeId(s) == _lastId)
                               .First();
            _lastPlayingAt = now;
        }
        else
        {
            // Nothing playing: the last source stays current while it's open. It shows as paused for
            // IdleAfterPauseSeconds, then null = idle screen. Closed / nothing open = idle screen right away.
            chosen = _lastId is not null && seen.Contains(_lastId)
                ? sessions.FirstOrDefault(s => SafeId(s) == _lastId)
                : null;
            if (chosen is null || now - _lastPlayingAt > TimeSpan.FromSeconds(Config.IdleAfterPauseSeconds)) return null;
        }
        if (chosen is null) return null;
        _lastId = chosen.SourceAppUserModelId;

        var props = await chosen.TryGetMediaPropertiesAsync();
        string title = props?.Title?.Trim() ?? "";
        string artist = props?.Artist?.Trim() ?? "";
        if (title.Length == 0) title = FriendlyName(_lastId);

        var tl = chosen.GetTimelineProperties();
        var length = tl.EndTime - tl.StartTime;
        var at = tl.LastUpdatedTime.Year > 2000 ? tl.LastUpdatedTime : DateTimeOffset.Now;

        return new Snapshot(_lastId, title, artist, playing.Contains(chosen),
            tl.Position - tl.StartTime, length > TimeSpan.Zero ? length : TimeSpan.Zero, at);
    }

    private static string? SafeId(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.SourceAppUserModelId; } catch { return null; }
    }

    private static string FriendlyName(string id)
    {
        if (IsSpotify(id)) return "Spotify";
        var name = id.Split('!').Last();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
