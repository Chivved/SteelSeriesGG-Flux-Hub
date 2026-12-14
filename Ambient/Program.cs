using System.Diagnostics;

namespace Ambient;

/// <summary>
/// Main loop: poll Windows media (4x/sec), pick a screen, render a 128x40 frame (up to fps/sec),
/// and send it to GG only when it changed (plus a keep-alive every 10 s).
///
/// Command line:
///   (none)              run (one instance only; extra launches exit with code 0)
///   --stop              ask the running instance to shut down cleanly; exit 0 = stopped,
///                       1 = wasn't running, 2 = didn't stop within 5 s
///   --preview &lt;folder&gt;  render sample PNGs of every screen and exit
///   --probe &lt;file&gt;      write what the system/network monitors can read on this PC
/// </summary>
public static class Program
{
    private const string MutexName = "Ambient-SingleInstance";
    private const string StopEventName = "Ambient-Stop";
    private const int MediaPollMs = 250;
    private const int ConfigCheckMs = 1000;
    private const int KeepAliveMs = 10_000;
    private const int StatsEveryMs = 300_000;
    private const int LabelMs = 900;
    private const int MediaHangMs = 4000;
    private const int MaxAbandonedReads = 3;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--stop") return SignalStop();
        // Whatever ends the process unexpectedly gets written down first.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Crashed: " + e.ExceptionObject);
        if (args.Length >= 2 && args[0] == "--probe")
        {
            // Writes what the system and network monitors can read on this PC (for troubleshooting).
            var pc = Config.TryLoad() ?? new Config().Normalize();
            File.WriteAllText(args[1], SystemStats.Probe() + "\n" + NetStats.Probe(pc) + "\n" + Weather.Probe(pc) + "\n" + Sonar.Probe() + "\n" + Battery.Probe() + "\n");
            return 0;
        }

        Config.EnsureExists();
        var cfg = Config.TryLoad() ?? new Config().Normalize();
        if (args.Length >= 3 && args[0] == "--preview")
        {
            bool live = args.Length > 6 && args[6] == "live";
            Visualizer.Simulate = !live;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Preview.Sheet(args[1], args[2],
                args.Length > 3 ? int.Parse(args[3], inv) : 16,
                args.Length > 4 ? int.Parse(args[4], inv) : 150,
                args.Length > 5 ? double.Parse(args[5], inv) : 100, live);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--preview") { Visualizer.Simulate = true; Preview.Run(args[1], cfg); return 0; }

        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst) return 0;

        // Games come first: the scheduler serves us only when there's spare CPU.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

        using var stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, StopEventName);
        stopEvent.Reset();
        using var stop = new CancellationTokenSource();
        ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => stop.Cancel(), null, -1, executeOnlyOnce: true);

        var gs = new GameSense();
        var tracker = await MediaTracker.CreateAsync(cfg);
        using var renderer = new Renderer(cfg);
        using var utils = new UtilityScreens(cfg);
        var volume = new VolumeWatcher();
        var indicators = new Indicators();
        long nextDetect = 5000; // what Flux's dropdowns list: batteries and adapters, soon after start and every 10 minutes
        Notifications.Note? popup = null;
        long popupAt = 0;
        using var hotkeys = new Hotkeys();
        hotkeys.Listen(CycleKeys(cfg));
        bool stoppedCleanly = false;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (stoppedCleanly) return;
            try { gs.StopAsync().Wait(1000); } catch { }
        };
        Log.Write("Started");

        var clock = Stopwatch.StartNew();
        DateTime cfgStamp = Config.Stamp();
        long nextPoll = 0, nextCfgCheck = 0, nextStats = StatsEveryMs, nextCommandCheck = 0;
        long lastSentAt = 0, trackChangedAt = 0, sends = 0, sendMs = 0;
        bool registered = false;
        long registeredAt = 0;
        Snapshot? snap = null;
        string? lastTrackKey = null, lastError = null, lastDrawError = null;
        byte[]? lastFrame = null;
        string? lastMediaError = null;
        Task<Snapshot?>? mediaRead = null;
        long mediaReadAt = 0;
        bool mediaStuckLogged = false;
        long lastMediaOk = 0;
        var abandoned = new List<Task<Snapshot?>>();
        string labelText = "";
        long labelUntil = 0;

        while (!stop.IsCancellationRequested)
        {
            long t0 = clock.ElapsedMilliseconds;

            // config.json edited: apply live. A failed read (e.g. mid-save) keeps the old settings and retries.
            if (t0 >= nextCfgCheck)
            {
                nextCfgCheck = t0 + ConfigCheckMs;
                var stamp = Config.Stamp();
                if (stamp != cfgStamp && Config.TryLoad() is { } fresh)
                {
                    cfgStamp = stamp;
                    cfg = fresh;
                    tracker.Config = cfg;
                    try
                    {
                        renderer.Configure(cfg);
                        utils.Configure(cfg);
                        hotkeys.Listen(CycleKeys(cfg));
                        Log.Write("Reloaded config.json");
                    }
                    catch (Exception ex) { Log.Write("Applying config.json failed: " + ex.Message); }
                    lastFrame = null;
                    lastDrawError = null;
                }
            }

            // Media errors (a player closing mid-read) just keep the last snapshot; they don't touch GG.
            // The read runs on its own and is never awaited here: a player can leave Windows' media call
            // hanging (seen with a browser), and that must not freeze the screen, the hotkeys or --stop.
            if (mediaRead is { IsCompleted: true })
            {
                try { snap = mediaRead.Result; lastMediaOk = t0; lastMediaError = null; }
                catch (Exception ex)
                {
                    // Logged once per distinct message (a player that keeps failing would otherwise flood the log),
                    // and the status keeps the time it first happened.
                    string msg = "Media read failed: " + (ex.InnerException ?? ex).Message;
                    if (msg != lastMediaError) { lastMediaError = msg; lastError = Stamped(msg); Log.Write(msg); }
                }
                mediaRead = null;
                if (mediaStuckLogged) { Log.Write("Media read recovered"); mediaStuckLogged = false; }
            }
            else if (mediaRead is not null && t0 - mediaReadAt > MediaHangMs)
            {
                // Stuck: leave that read to finish (or not) on its own and start a fresh one, so one player that
                // stopped answering can't freeze the screen on its last track. A few stuck reads at most.
                if (!mediaStuckLogged) { mediaStuckLogged = true; Log.Write("Media read is hanging (a player isn't answering Windows); trying again"); }
                abandoned.RemoveAll(r => r.IsCompleted);
                if (abandoned.Count < MaxAbandonedReads) { abandoned.Add(mediaRead); mediaRead = null; }
            }
            // No answer for a while: whatever the last read said is out of date, so show the idle screen
            // rather than a track that may have stopped or changed long ago.
            if (snap is not null && t0 - lastMediaOk > Math.Max(MediaHangMs * 2, cfg.IdleAfterPauseSeconds * 1000L)) snap = null;
            if (mediaRead is null && t0 >= nextPoll)
            {
                nextPoll = t0 + MediaPollMs;
                mediaReadAt = t0;
                mediaRead = Task.Run(tracker.GetSnapshotAsync);
            }

            // Hotkeys ("keybinds"): next/previous step the playing or idle screen within its category filter;
            // next/previous category change the filter. Switches at once and saves it.
            // Buttons in Flux (e.g. the focus timer's Start / Pause) arrive as commands in command.txt.
            var pending = new List<Keybind>();
            if (t0 >= nextCommandCheck)
            {
                nextCommandCheck = t0 + 200;
                foreach (var c in Commands.Take()) pending.Add(new Keybind("", "playing", c));
            }
            while (hotkeys.TryTake(out int vk))
            {
                var hit = cfg.Keybinds?.FirstOrDefault(b => Hotkeys.KeyCode(b.Key) == vk);
                if (hit is not null) pending.Add(hit);
            }
            foreach (var bind in pending)
            {
                if (bind.IsTimer)
                {
                    // Focus timer keys work on any screen; off the timer screen they say what they did.
                    var timer = utils.Timer;
                    switch (bind.Action)
                    {
                        case "timer start/pause": timer.StartPause(DateTime.UtcNow); labelText = timer.Running ? "TIMER ON" : "TIMER PAUSED"; break;
                        case "timer reset": timer.Reset(); labelText = "TIMER RESET"; break;
                        case "timer skip": timer.Skip(DateTime.UtcNow, t0); labelText = timer.PhaseLabel; break;
                        case "timer mode":
                            timer.NextMode();
                            cfg = cfg with { FocusMode = timer.Mode };
                            cfgStamp = Config.Stamp();
                            labelText = timer.PhaseLabel;
                            break;
                    }
                    bool onTimer = (snap is null ? cfg.IdleScreen : cfg.PlayingScreen) == "focus";
                    if ((!onTimer && bind.Key != "") || bind.Action == "timer mode") labelUntil = t0 + LabelMs;
                    continue;
                }
                bool playing = bind.Screen == "playing";
                string current = playing ? cfg.PlayingScreen : cfg.IdleScreen;
                string category = playing ? cfg.PlayingCategory : cfg.IdleCategory;
                if (bind.IsCategory)
                {
                    // Step the filter, say which one it is now, and keep the screen if it belongs to it.
                    var cats = Config.Categories;
                    category = cats[((Array.IndexOf(cats, category) + bind.Step) % cats.Length + cats.Length) % cats.Length];
                    cfg = playing ? cfg with { PlayingCategory = category } : cfg with { IdleCategory = category };
                    Config.SaveScreen(playing ? "playingCategory" : "idleCategory", category);
                    labelText = Config.CategoryLabel(category);
                    labelUntil = t0 + LabelMs;
                    if (Config.ScreensIn(bind.Screen, category).Contains(current))
                    {
                        tracker.Config = cfg;
                        cfgStamp = Config.Stamp();
                        continue;
                    }
                }
                string next = Config.NextScreen(bind.Screen, current, bind.IsCategory ? 1 : bind.Step, category);
                if (next == current) { cfgStamp = Config.Stamp(); continue; }
                cfg = playing ? cfg with { PlayingScreen = next } : cfg with { IdleScreen = next };
                tracker.Config = cfg;
                Config.SaveScreen(playing ? "playingScreen" : "idleScreen", next);
                cfgStamp = Config.Stamp(); // our own write: no reload needed
                if (playing) trackChangedAt = long.MinValue / 2; // show the chosen screen now, not track info first
            }

            // Pick what to show. The screen is never handed back to GG.
            var now = DateTimeOffset.Now;
            utils.Timer.Tick(now.UtcDateTime, t0);   // UTC: a daylight-saving change or clock sync must not shift a running timer
            if (t0 >= nextDetect)
            {
                nextDetect = t0 + 600_000;
                Battery.Refresh(t0);
                NetStats.ListAdapters();
            }

            // Status icons: tagged screens make room for them on the right; others only show them when told to.
            var icons = indicators.Active(cfg, t0);
            bool IconsOn(string name) => icons.Count > 0 && (Indicators.Tagged(name) || cfg.StatusOverAllScreens);
            int Width(string name) => icons.Count > 0 && Indicators.Tagged(name) ? Canvas.W - Indicators.Column - 2 : Canvas.W;
            // The download tracker needs the speed every second, even while another screen shows.
            if (cfg.NetworkLayout == "downloads") NetStats.Get(t0, cfg);
            // The 3D title spells whatever is playing (the time when nothing is).
            Text3D.Title = snap?.Title ?? ""; Text3D.Artist = snap?.Artist ?? "";
            Text3D.Mode = cfg.Text3DMode; Text3D.Source = cfg.Text3DText; Text3D.Custom = cfg.Text3DCustomText;
            byte[] Draw(string name)
            {
                if (name == "clock") return renderer.RenderIdle(now, Width(name));
                if (!UtilityScreens.IsKnown(name)) return renderer.RenderAnimation(name, now);
                renderer.Interrupted();
                return utils.Render(name, now, t0, Width(name));
            }
            string screen = "none";
            byte[] frame;
            try
            {
                if (cfg.ShowVolume) volume.Poll(t0);
                if (t0 < labelUntil)
                {
                    // A category hotkey was pressed: only its name shows, briefly; the chosen screen follows.
                    screen = "category";
                    frame = renderer.OverlayLabel(labelText);
                }
                else if (cfg.ShowVolume && t0 - volume.ChangedAt < cfg.VolumeDisplayMs)
                {
                    // Volume wheel turned: the radio-style readout covers whatever was showing, briefly.
                    if (snap is not null && snap.TrackKey != lastTrackKey) { lastTrackKey = snap.TrackKey; trackChangedAt = t0; }
                    screen = "volume";
                    frame = renderer.RenderVolume(volume.Level, volume.Muted, t0);
                }
                else if (t0 < utils.Timer.AlertUntil)
                {
                    // The focus timer finished a phase or countdown: it takes the screen for a few seconds.
                    screen = "focus";
                    frame = utils.RenderAlert(t0);
                }
                else
                {
                    string base_;
                    if (snap is null)
                    {
                        lastTrackKey = null; // coming back from idle counts as a new track, so info shows again
                        base_ = cfg.IdleScreen;
                    }
                    else
                    {
                        if (snap.TrackKey != lastTrackKey) { lastTrackKey = snap.TrackKey; trackChangedAt = t0; }
                        // Animation while playing, after showing the info for a few seconds on each new track.
                        bool animate = snap.IsPlaying && cfg.PlayingScreen != "info"
                                       && t0 - trackChangedAt >= cfg.InfoOnTrackChangeSeconds * 1000L;
                        base_ = animate ? cfg.PlayingScreen : "info";
                    }

                    // A new notification pops up for a few seconds, where status shows.
                    if (cfg.Notifications && cfg.NotificationPopup && (popup is null || t0 - popupAt >= cfg.NotificationPopupSeconds * 1000L)
                        && indicators.Notes.TakePopup() is { } next)
                    {
                        bool allowed = Indicators.Tagged(base_) || cfg.StatusOverAllScreens;
                        popup = allowed ? next : null;
                        popupAt = t0;
                    }
                    if (popup is not null && t0 - popupAt >= cfg.NotificationPopupSeconds * 1000L) popup = null;

                    if (popup is not null)
                    {
                        screen = "notification";
                        frame = renderer.RenderNotification(popup, t0 - popupAt);
                    }
                    else
                    {
                        screen = base_;
                        frame = screen == "info" ? renderer.Render(snap!, now, Width("info")) : Draw(screen);
                        if (IconsOn(screen)) Indicators.Overlay(frame, icons);
                    }
                }
            }
            catch (Exception ex)
            {
                // A screen failed to draw (e.g. odd data from a sensor or the weather service): say so on the
                // screen and in the log, and keep running so the next frame (or another screen) can work.
                if (ex.Message != lastDrawError) { lastDrawError = ex.Message; Log.Write($"Drawing {screen} failed: {ex}"); }
                try { frame = renderer.OverlayLabel("SCREEN ERROR"); }
                catch { frame = new byte[Canvas.W * Canvas.H / 8]; }   // even the error label failed: a blank frame, never a crash
            }

            try
            {
                if (!registered)
                {
                    await gs.RegisterAsync();
                    registered = true;
                    registeredAt = t0;
                    Log.Write($"Registered with GG at {gs.Address}");
                }

                bool changed = lastFrame is null || !frame.AsSpan().SequenceEqual(lastFrame);
                // First 3 s after registering: resend every 250 ms even when unchanged. GG may still be
                // finishing the previous app's stop_game (switching or restarting) and drop our first frame.
                long resendMs = t0 - registeredAt < 3000 ? 250 : KeepAliveMs;
                if (changed || t0 - lastSentAt > resendMs)
                {
                    long s0 = clock.ElapsedMilliseconds;
                    await gs.SendImageAsync(frame);
                    sendMs += clock.ElapsedMilliseconds - s0;
                    sends++;
                    lastFrame = frame;
                    lastSentAt = t0;
                }
            }
            catch (Exception ex)
            {
                // GG closed or restarted (possibly on a new port): re-read the address and re-register.
                lastError = Stamped("GG unreachable: " + ex.Message);
                Log.Write("GG unreachable: " + ex.Message);
                registered = false;
                lastFrame = null;
                gs.ResetAddress();
            }

            Status.Update(new AppStatus(true, Environment.ProcessId, registered,
                snap is null ? "idle" : snap.IsPlaying ? "playing" : "paused", screen,
                snap?.SourceId, snap?.Title, snap?.Artist, lastError));

            if (t0 >= nextStats)
            {
                nextStats = t0 + StatsEveryMs;
                if (sends > 0) Log.Write($"Stats: {sends} frames sent in last 5 min, avg {sendMs / (double)sends:F1} ms per send");
                sends = sendMs = 0;
            }

            long wait = registered ? 1000 / cfg.Fps - (clock.ElapsedMilliseconds - t0) : 5000;
            if (wait > 0)
            {
                try { await Task.Delay((int)wait, stop.Token); }
                catch (OperationCanceledException) { }
            }
        }

        // Clean shutdown (--stop). Drawing has already stopped. Release what Flux and the next app wait
        // on (F-keys, status, the single-instance mutex) BEFORE stop_game: GG takes ~600 ms to answer
        // stop_game while we are on screen, and nobody needs to wait for that.
        hotkeys.Dispose();
        Status.Update(new AppStatus(false, Environment.ProcessId, false, "stopped", "none", null, null, null, lastError));
        mutex.Dispose();
        try { await gs.StopAsync(); } catch { }
        stoppedCleanly = true;
        Log.Write("Stopped");
        return 0;
    }

    /// <summary>
    /// Commands from a hub, one per line in command.txt next to the exe (e.g. "timer start/pause"). The file is taken
    /// by renaming it first, so a line the hub appends meanwhile lands in a new file and isn't lost.
    /// </summary>
    private static class Commands
    {
        private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "command.txt");

        public static string[] Take()
        {
            if (!File.Exists(FilePath)) return Array.Empty<string>();
            string taken = FilePath + ".taken";
            try
            {
                File.Move(FilePath, taken, overwrite: true);
                var lines = File.ReadAllLines(taken).Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length > 0).ToArray();
                File.Delete(taken);
                return lines.Where(l => new Keybind("", "playing", l).IsTimer).ToArray();
            }
            catch { return Array.Empty<string>(); }
        }
    }

    private static int[] CycleKeys(Config cfg) => (cfg.Keybinds ?? Array.Empty<Keybind>()).Select(b => Hotkeys.KeyCode(b.Key)).Where(k => k != 0).ToArray();

    private static string Stamped(string msg) => $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}";

    /// <summary>--stop: signal the running instance, then wait until it has exited.</summary>
    private static int SignalStop()
    {
        if (!EventWaitHandle.TryOpenExisting(StopEventName, out var ev)) return 1;
        using (ev) ev.Set();
        using var m = new Mutex(false, MutexName);
        try
        {
            if (!m.WaitOne(5000)) return 2;
            m.ReleaseMutex();
        }
        catch (AbandonedMutexException) { } // the instance exited while holding it: that's success
        return 0;
    }
}
