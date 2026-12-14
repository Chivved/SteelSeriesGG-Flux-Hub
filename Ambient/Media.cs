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

    // A read that hangs is abandoned and a new one started (Program), so two can be running at once: the shared
    // bookkeeping below is locked, and a read that a newer one has overtaken doesn't write what it found.
    private readonly object _gate = new();
    private int _generation;

    public async Task<Snapshot?> GetSnapshotAsync()
    {
        int gen = Interlocked.Increment(ref _generation);
        var now = DateTime.UtcNow;
        var sessions = _mgr.GetSessions().ToList();
        var playing = new List<GlobalSystemMediaTransportControlsSession>();
        var seen = new HashSet<string>();
        var states = new List<(string id, bool playing)>();
        var ids = new Dictionary<GlobalSystemMediaTransportControlsSession, string>();

        // Asking the players can hang: done outside the lock.
        foreach (var s in sessions)
        {
            try
            {
                string id = s.SourceAppUserModelId;
                bool isPlaying = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                states.Add((id, isPlaying));
                ids[s] = id;
                seen.Add(id);
                if (isPlaying) playing.Add(s);
            }
            catch { } // session closed while we were reading it
        }

        GlobalSystemMediaTransportControlsSession? chosen;
        string chosenId;
        lock (_gate)
        {
            if (gen != Volatile.Read(ref _generation)) return null;   // overtaken: its answer is thrown away anyway
            foreach (var (id, isPlaying) in states)
            {
                if (isPlaying) _playingSince.TryAdd(id, now);
                else _playingSince.Remove(id);
            }
            // Forget players that closed, so a reopened one doesn't keep an old "started playing" time.
            foreach (var gone in _playingSince.Keys.Where(k => !seen.Contains(k)).ToList()) _playingSince.Remove(gone);

            string Id(GlobalSystemMediaTransportControlsSession x) => ids.GetValueOrDefault(x, "");
            if (playing.Count > 0)
            {
                chosen = (Config.PreferSpotify ? playing.FirstOrDefault(x => IsSpotify(Id(x))) : null)
                         // otherwise: whatever started playing most recently (ties keep the current one)
                         ?? playing.OrderByDescending(x => _playingSince.GetValueOrDefault(Id(x)))
                                   .ThenByDescending(x => Id(x) == _lastId)
                                   .First();
                _lastPlayingAt = now;
            }
            else
            {
                // Nothing playing: the last source stays current while it's open. It shows as paused for
                // IdleAfterPauseSeconds, then null = idle screen. Closed / nothing open = idle screen right away.
                chosen = _lastId is not null && seen.Contains(_lastId)
                    ? sessions.FirstOrDefault(x => Id(x) == _lastId)
                    : null;
                if (chosen is null || now - _lastPlayingAt > TimeSpan.FromSeconds(Config.IdleAfterPauseSeconds)) return null;
            }
            if (chosen is null) return null;
            _lastId = chosenId = Id(chosen);
        }

        var props = await chosen.TryGetMediaPropertiesAsync();
        string title = StripService(props?.Title?.Trim() ?? "");
        string artist = props?.Artist?.Trim() ?? "";
        if (IsService(artist)) artist = "";   // some players put their own name where the artist goes
        if (title.Length == 0) title = FriendlyName(chosenId);

        var tl = chosen.GetTimelineProperties();
        var length = tl.EndTime - tl.StartTime;
        var at = tl.LastUpdatedTime.Year > 2000 ? tl.LastUpdatedTime : DateTimeOffset.Now;

        return new Snapshot(chosenId, title, artist, playing.Contains(chosen),
            tl.Position - tl.StartTime, length > TimeSpan.Zero ? length : TimeSpan.Zero, at);
    }

    // Streaming services that put their own name in the title, mostly through the browser: "Prime Video: Elf",
    // "Elf - YouTube", "Netflix | Elf", "(3) Elf - YouTube". Longer names first, so "YouTube Music" wins over "YouTube".
    private const string Services =
        @"Amazon Prime Video|Prime Video|YouTube Music|YouTube|Netflix|Disney\+|Disney Plus|HBO Max|Hulu|Apple TV\+|Apple TV|Apple Music|" +
        @"Paramount\+|Crunchyroll|Funimation|Twitch|Vimeo|Plex|Tubi|Pluto TV|SoundCloud|Spotify|Deezer|Amazon Music";
    private static readonly System.Text.RegularExpressions.Regex ServicePrefix = new(
        @"^\s*(?:" + Services + @")\s*[:|\-–—]\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex ServiceSuffix = new(
        @"\s*[|\-–—]\s*(?:" + Services + @")\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex ServiceOnly = new(
        @"^\s*(?:" + Services + @")\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex TabCount = new(@"^\(\d+\)\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The title without a streaming service's name around it (left alone if nothing else would remain).</summary>
    public static string StripService(string title)
    {
        string t = TabCount.Replace(title, "");
        t = ServiceSuffix.Replace(ServicePrefix.Replace(t, ""), "").Trim();
        return t.Length > 0 ? t : title;
    }

    private static bool IsService(string s) => s.Length > 0 && ServiceOnly.IsMatch(s);

    private static string FriendlyName(string id)
    {
        if (IsSpotify(id)) return "Spotify";
        var name = id.Split('!').Last();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
