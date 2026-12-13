using System.Diagnostics;

namespace Prism;

/// <summary>
/// Main loop: draw the chosen effect into a per-key colour frame and send it to GG only when it
/// changed (plus a keep-alive every 10 s). Static effects idle at 4 checks a second; animated ones,
/// and a reactive effect while a key is lit or fading, run at 30 fps. A key press wakes the loop at
/// once. Never touches the OLED, so it runs alongside a screen app.
///
/// Command line:
///   (none)    run (one instance only; extra launches exit with code 0)
///   --stop    ask the running instance to shut down cleanly; exit 0 = stopped,
///             1 = wasn't running, 2 = didn't stop within 5 s
///   --layout [OUT]                     the keyboard layout as JSON (for a key editor; see Editor.cs)
///   --preview OUT [--config PATH] [--layer active|idle|reactive|sleep] [--press i,j,k]
///                                      render a layer's frames to OUT (see Editor.cs)
/// </summary>
public static class Program
{
    private const string MutexName = "Prism-SingleInstance";
    private const string StopEventName = "Prism-Stop";
    private const int ConfigCheckMs = 1000;
    private const int KeepAliveMs = 10_000;
    private const int AnimatedFrameMs = 33, IdleFrameMs = 250;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--stop") return SignalStop();
        // Key editor helpers (see Editor.cs): no single-instance lock, no GG.
        if (args.Length >= 1 && args[0] == "--layout") return Editor.Layout(args.Length >= 2 ? args[1] : null);
        if (args.Length >= 2 && args[0] == "--preview")
        {
            string? Opt(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            return Editor.Preview(args[1], Opt("--config"), Opt("--layer") ?? "active", Opt("--press"));
        }

        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst) return 0;

        Config.EnsureExists();
        var cfg = Config.TryLoad() ?? new Config().Normalize();

        // Games come first: the scheduler serves us only when there's spare CPU.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

        using var stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, StopEventName);
        stopEvent.Reset();
        using var stop = new CancellationTokenSource();
        ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => stop.Cancel(), null, -1, executeOnlyOnce: true);

        var gs = new GameSense();
        var frame = new KeyFrame();
        var reactive = new Reactive();
        var layers = new Layers();
        using var wake = new SemaphoreSlim(0, 1);
        using var keys = new KeyInput(wake);
        keys.Enable(cfg.NeedsKeys);
        using var system = new SystemWatch(wake);
        bool stoppedCleanly = false;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (stoppedCleanly) return;
            try { gs.StopAsync().Wait(1000); } catch { }
        };
        Log.Write("Started");

        var clock = Stopwatch.StartNew();
        DateTime cfgStamp = Config.Stamp();
        long nextCfgCheck = 0, lastSentAt = 0, registeredAt = 0;
        bool registered = false;
        string? lastError = null;
        KeyFrame? lastFrame = null;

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
                    keys.Enable(cfg.NeedsKeys);
                    if (!cfg.ReactiveAny) reactive.Clear();
                    Log.Write("Reloaded config.json");
                }
            }

            while (keys.TryTake(out var key)) reactive.Press(key.Index, key.Down, t0);
            // Idle = no keyboard input for idleMinutes (the mouse doesn't count).
            bool idle = Environment.TickCount64 - keys.LastKeyAt >= cfg.IdleMinutes * 60_000L;
            layers.Draw(cfg, reactive, frame, t0, idle, system.DisplayOff);

            try
            {
                if (!registered)
                {
                    await gs.RegisterAsync();
                    registered = true;
                    registeredAt = t0;
                    lastFrame = null;
                    Log.Write($"Registered with GG at {gs.Address}");
                }

                // First 3 s after registering: resend every 250 ms even when unchanged (GG may drop the first).
                long resendMs = t0 - registeredAt < 3000 ? 250 : KeepAliveMs;
                if (!frame.SameAs(lastFrame) || t0 - lastSentAt > resendMs)
                {
                    await gs.SendAsync(frame);
                    lastFrame ??= new KeyFrame();
                    frame.Keys.CopyTo(lastFrame.Keys, 0); // reuse one buffer: no allocation per frame at 30 fps
                    lastSentAt = t0;
                }
            }
            catch (Exception ex)
            {
                // GG closed or restarted (possibly on a new port): re-read the address and re-register.
                lastError = Stamped("GG unreachable: " + ex.Message);
                Log.Write("GG unreachable: " + ex.Message);
                registered = false;
                gs.ResetAddress();
            }

            // The configured colour, not the frame: animated effects and key presses would rewrite status.json every frame.
            var shown = cfg.BaseColor.Scale(cfg.Brightness / 100.0);
            Status.Update(new AppStatus(true, Environment.ProcessId, registered, "running", layers.Showing,
                cfg.Effect == "solid" ? $"#{shown.R:X2}{shown.G:X2}{shown.B:X2}" : cfg.Effect, lastError));

            bool moving = layers.Moving || reactive.Active(cfg, clock.ElapsedMilliseconds);
            long period = !registered ? 5000 : moving ? AnimatedFrameMs : IdleFrameMs;
            long wait = period - (clock.ElapsedMilliseconds - t0);
            if (wait > 0)
            {
                // A key press releases `wake`, so the key lights up now rather than on the next tick.
                try
                {
                    if (registered) await wake.WaitAsync((int)wait, stop.Token);
                    else await Task.Delay((int)wait, stop.Token); // GG is away: key presses don't hurry the retry
                }
                catch (OperationCanceledException) { }
            }
        }

        // Clean shutdown (--stop): stop listening to keys, then status and mutex first so a hub carries on at once, then hand the
        // lighting back to GG (stop_game), which can take a moment to answer.
        keys.Dispose();
        system.Dispose();
        Status.Update(new AppStatus(false, Environment.ProcessId, false, "stopped", "none", "#000000", lastError));
        mutex.Dispose();
        try { await gs.StopAsync(); } catch { }
        stoppedCleanly = true;
        Log.Write("Stopped");
        return 0;
    }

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
