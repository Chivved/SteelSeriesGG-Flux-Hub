using System.Runtime.InteropServices;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Ambient;

/// <summary>
/// Small status icons in a column on the right of the screen: Caps Lock, Num Lock, microphone muted, and a bell
/// for new Windows notifications. They show on screens tagged for them (track info, the clock and the utility
/// screens), which make room for the column only while an icon is lit; with "statusOverAllScreens" they also
/// cover animations and visualizers.
///
/// Caps/Num Lock: GetKeyState, the lock lights Windows keeps (polled; no keyboard hook, no key logging).
/// Mic: the mute of Windows' default recording device, or of Sonar's Mic channel when Sonar runs.
/// </summary>
public sealed class Indicators
{
    /// <summary>Width the icon column takes; screens that make room leave a small gap before it.</summary>
    public const int Column = 10;

    /// <summary>Screens that make room for the icons. Animations and visualizers only show them when told to.</summary>
    public static bool Tagged(string screen) => screen is "info" or "clock" || UtilityScreens.IsKnown(screen);

    public enum Icon { Caps, Num, Mic, Bell }

    private readonly MicWatcher _mic = new();
    public Notifications Notes { get; } = new();
    private long _nextMic;
    private bool _micMuted;

    /// <summary>The icons lit right now, top to bottom.</summary>
    public List<Icon> Active(Config cfg, long nowMs)
    {
        var list = new List<Icon>();
        if (cfg.StatusCapsLock && (GetKeyState(0x14) & 1) != 0) list.Add(Icon.Caps);
        if (cfg.StatusNumLock && (GetKeyState(0x90) & 1) != 0) list.Add(Icon.Num);
        if (cfg.StatusMic)
        {
            if (nowMs >= _nextMic)
            {
                _nextMic = nowMs + 250;
                bool sonarMuted = false;
                if (cfg.StatusMicSonar)
                {
                    var (r, _) = Sonar.Get(nowMs, cfg.SonarStreamerMix);
                    sonarMuted = r?.Channels.FirstOrDefault(c => c.Key == "chatCapture")?.Muted == true;
                }
                _micMuted = sonarMuted || _mic.Muted();
            }
            if (_micMuted) list.Add(Icon.Mic);
        }
        if (cfg.Notifications && Notes.Unseen(cfg, nowMs) > 0) list.Add(Icon.Bell);
        return list;
    }

    /// <summary>Draws the icons in the column at the right edge of a packed frame, clearing the column first so it can sit over anything.</summary>
    public static void Overlay(byte[] frame, List<Icon> icons)
    {
        void Px(int x, int y, bool on)
        {
            if ((uint)x >= Canvas.W || (uint)y >= Canvas.H) return;
            int i = y * Canvas.W + x;
            if (on) frame[i >> 3] |= (byte)(0x80 >> (i & 7)); else frame[i >> 3] &= (byte)~(0x80 >> (i & 7));
        }
        int x0 = Canvas.W - Column;
        for (int y = 0; y < Canvas.H; y++) for (int x = x0; x < Canvas.W; x++) Px(x, y, false);
        int n = Math.Min(icons.Count, 4);
        int step = 10, top = (Canvas.H - n * step + 2) / 2;
        for (int i = 0; i < n; i++)
        {
            var rows = Shapes[icons[i]];
            int ix = x0 + 2, iy = top + i * step;
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] == '#') Px(ix + x, iy + y, true);
        }
    }

    // 7x8 pictures.
    private static readonly Dictionary<Icon, string[]> Shapes = new()
    {
        [Icon.Caps] = new[]
        {
            "...#...",
            "..#.#..",
            ".#...#.",
            "##...##",
            ".#...#.",
            ".#####.",
            ".......",
            ".#####.",
        },
        [Icon.Num] = new[]
        {
            "#######",
            "#..#..#",
            "#.##..#",
            "#..#..#",
            "#..#..#",
            "#..#..#",
            "#.###.#",
            "#######",
        },
        [Icon.Mic] = new[]
        {
            "#.###..",
            ".#.##..",
            "#.#.#.#",
            "#.##..#",
            ".#.#.#.",
            "..###..",
            "...#.#.",
            ".######",
        },
        [Icon.Bell] = new[]
        {
            "...#...",
            "..###..",
            ".#####.",
            ".#####.",
            ".#####.",
            "#######",
            ".......",
            "...#...",
        },
    };

    [DllImport("user32.dll")] private static extern short GetKeyState(int vk);

    /// <summary>Mute of the default recording device; the device is looked up again every 2 seconds.</summary>
    private sealed class MicWatcher
    {
        private IMMDeviceEnumerator? _en;
        private IAudioEndpointVolume? _ep;
        private long _nextLookup;

        public bool Muted()
        {
            try
            {
                long now = Environment.TickCount64;
                if (now >= _nextLookup)   // also while there is no mic: every 2 s, not every frame
                {
                    _nextLookup = now + 2000;
                    _en ??= CoreAudio.CreateEnumerator();
                    _ep = _en.GetDefaultAudioEndpoint(1 /* capture */, CoreAudio.EConsole, out var d) == 0 && d is not null
                        ? CoreAudio.Activate<IAudioEndpointVolume>(d) : null;
                }
                return _ep is not null && _ep.GetMute(out bool m) == 0 && m;
            }
            catch { _ep = null; return false; }
        }
    }
}

/// <summary>
/// New Windows notifications, through Windows' notification listener (the same permission as
/// Settings › Privacy › Notifications). Read every 2 seconds while turned on; nothing is stored or sent anywhere.
/// Only notifications that arrive after Ambient starts count. One that's dismissed in Windows stops counting.
/// </summary>
public sealed class Notifications
{
    public sealed record Note(uint Id, string App, string Title, string Body, long ArrivedMs);

    private readonly object _gate = new();
    private readonly HashSet<uint> _known = new();
    private readonly List<Note> _current = new();
    private readonly Queue<Note> _popups = new();
    private long _nextRead;
    private volatile bool _busy;
    private bool _primed;
    private UserNotificationListener? _listener;
    private string[] _apps = Array.Empty<string>();

    public string? Problem { get; private set; }

    /// <summary>How many new notifications from the chosen apps are still in Windows' notification center.</summary>
    public int Unseen(Config cfg, long nowMs)
    {
        Poll(cfg, nowMs);
        lock (_gate) return _current.Count;
    }

    /// <summary>The next notification to pop up, if one arrived.</summary>
    public Note? TakePopup()
    {
        lock (_gate) return _popups.Count > 0 ? _popups.Dequeue() : null;
    }

    private void Poll(Config cfg, long nowMs)
    {
        if (_busy || nowMs < _nextRead) return;
        _busy = true;
        _nextRead = nowMs + 2000;
        _apps = (cfg.NotificationApps ?? Array.Empty<NotificationPick>()).Select(a => a.App).ToArray();
        Task.Run(async () =>
        {
            try
            {
                if (_listener is null)
                {
                    var l = UserNotificationListener.Current;
                    var access = l.GetAccessStatus();
                    if (access == UserNotificationListenerAccessStatus.Unspecified) access = AskOnce(l);
                    if (access != UserNotificationListenerAccessStatus.Allowed)
                    {
                        // Try again in a minute, in case it gets allowed in Settings meanwhile.
                        _nextRead = nowMs + 60_000;
                        if (Problem is null) Log.Write("Notifications: Windows didn't allow reading notifications (Settings › Privacy & security › Notifications)");
                        Problem = "Not allowed in Windows' settings";
                        return;
                    }
                    _listener = l;
                }
                var all = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
                long now = Environment.TickCount64;
                var ids = new HashSet<uint>();
                var fresh = new List<Note>();
                var names = new List<string>();
                foreach (var n in all)
                {
                    ids.Add(n.Id);
                    try { if (n.AppInfo?.DisplayInfo?.DisplayName is { Length: > 0 } nm) names.Add(nm); } catch { }
                    if (_known.Contains(n.Id)) continue;
                    _known.Add(n.Id);
                    if (!_primed) continue; // already there when Ambient started: not new
                    var note = Read(n, now);
                    if (note is not null && Wanted(note.App)) fresh.Add(note);
                }
                _primed = true;
                Detected.Add("notificationApps", names); // so Flux can offer them in a dropdown
                _known.IntersectWith(ids);
                lock (_gate)
                {
                    _current.RemoveAll(c => !ids.Contains(c.Id) || !Wanted(c.App));
                    foreach (var f in fresh) { _current.Add(f); _popups.Enqueue(f); }
                    while (_popups.Count > 5) _popups.Dequeue();
                }
                Problem = null;
            }
            catch (Exception ex)
            {
                // Typically: this Windows doesn't let an app without a Store package listen. Try again much later.
                _listener = null;
                _nextRead = nowMs + 300_000;
                if (Problem is null) Log.Write("Notifications: Windows didn't let Ambient read notifications: " + ex.Message);
                Problem = "Windows didn't allow reading notifications";
            }
            finally { _busy = false; }
        });
    }

    /// <summary>Windows asks for this permission from a UI (STA) thread, so the one question gets a thread of its own.</summary>
    private static UserNotificationListenerAccessStatus AskOnce(UserNotificationListener l)
    {
        var result = UserNotificationListenerAccessStatus.Denied;
        var t = new Thread(() =>
        {
            try { result = l.RequestAccessAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) { Log.Write("Notifications: asking for access failed: " + ex.Message); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join(TimeSpan.FromMinutes(2));
        return result;
    }

    private static Note? Read(UserNotification n, long now)
    {
        try
        {
            string app = "";
            try { app = n.AppInfo?.DisplayInfo?.DisplayName ?? ""; } catch { }
            var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements().Select(t => t.Text?.Trim() ?? "").Where(t => t != "").ToArray() ?? Array.Empty<string>();
            return new Note(n.Id, app, texts.ElementAtOrDefault(0) ?? "", string.Join("  ", texts.Skip(1)), now);
        }
        catch { return null; }
    }

    /// <summary>None picked = every app; else only the picked ones.</summary>
    private bool Wanted(string app) => _apps.Length == 0 || _apps.Contains(app, StringComparer.OrdinalIgnoreCase);
}
