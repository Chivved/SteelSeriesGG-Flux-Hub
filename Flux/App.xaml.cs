using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;

namespace Flux;

/// <summary>
/// Flux.exe             open the hub (or bring the running one to the front)
/// Flux.exe --autostart  started by Windows: stays in the tray if "Start hidden" is on
/// Flux.exe --tray       start in the tray
/// Flux.exe --exit       close the running hub (apps keep running); a new Flux started within 3 minutes
///                       reopens the window and page that were showing (so a rebuild doesn't lose your place)
/// Flux.exe --after-update  started by Flux's own updater: waits for the old Flux to exit, then resumes like that
///
/// Lifetime: the process lives in the tray (ShutdownMode=OnExplicitShutdown). The MainWindow exists
/// only while visible: going to the tray closes it and frees its visual tree (~60 MB), ShowMain
/// builds a new one. Hub (state, timer, watchdog) and Tray live for the whole process.
/// </summary>
public partial class App : Application
{
    const string MutexName = "Flux-Hub-SingleInstance";
    const string ShowEventName = "Flux-Hub-Show";
    const string ExitEventName = "Flux-Hub-Exit";

    Mutex? _mutex;
    Hub? _hub;
    MainWindow? _window;
    Rect? _bounds;      // last window position/size, kept across close-to-tray
    Tray? _tray;

    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();

        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first && args.Contains("--after-update"))
        {
            // The old Flux is exiting: wait for it rather than handing over to it.
            try { first = _mutex.WaitOne(15_000); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            Signal(args.Contains("--exit") ? ExitEventName : ShowEventName);
            if (args.Contains("--exit")) WaitForExit();
            Shutdown(0);
            return;
        }
        if (args.Contains("--exit")) { Shutdown(1); return; } // nothing to exit

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        Listen(ShowEventName, ShowMain);
        Listen(ExitEventName, () => ExitHub(resume: true)); // --exit: a rebuild or script is replacing Flux
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("Unexpected error: " + ex.Exception);
            ex.Handled = true;
        };

        Log.Write("Started" + (args.Length > 0 ? " " + string.Join(' ', args) : ""));
        _ = System.Threading.Tasks.Task.Run(Updater.CleanUpOld);   // can wait for the old Flux to exit: not on the UI thread
        var resume = Resume.Take();
        _hub = new Hub(HubSettings.Load());
        _hub.Scan();
        _tray = new Tray(this, _hub);

        bool hidden = args.Contains("--tray") || (args.Contains("--autostart") && _hub.Settings.StartMinimized);
        if (resume is { WindowOpen: true }) hidden = false; // restarted under you (update or rebuild): come back as you were
        if (!hidden) ShowMain();
        if (resume is { WindowOpen: true } r && _window != null) _window.RestoreState(r);

        if (_hub.Settings.StartEnabledApps) _hub.StartEnabledApps();
        _hub.StartTimer();
    }

    static void Signal(string name)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var ev)) using (ev) ev.Set();
        }
        catch { }
    }

    static void WaitForExit()
    {
        try
        {
            using var m = new Mutex(false, MutexName);
            if (m.WaitOne(5000)) m.ReleaseMutex();
        }
        catch (AbandonedMutexException) { }
    }

    void Listen(string name, Action action)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        new Thread(() =>
        {
            while (true)
            {
                ev.WaitOne();
                Dispatcher.BeginInvoke(action);
            }
        }) { IsBackground = true, Name = name }.Start();
    }

    public void ShowMain()
    {
        if (IsExiting || _hub == null) return;
        if (_window == null)
        {
            _window = new MainWindow(_hub);
            if (_bounds is Rect b)   // reopen where the last window was
            {
                _window.WindowStartupLocation = WindowStartupLocation.Manual;
                (_window.Left, _window.Top, _window.Width, _window.Height) = (b.Left, b.Top, b.Width, b.Height);
            }
            _window.Closing += (s, _) => _bounds = ((Window)s!).RestoreBounds;
            _window.Closed += (_, _) =>
            {
                _window = null;
                if (!IsExiting) Dispatcher.BeginInvoke(ReleaseMemory, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // reliably come to the front
        _window.Topmost = _hub.Settings.AlwaysOnTop;
        _window.Focus();
    }

    /// <summary>After the window closes: compact the heap and hand unused pages back to Windows.</summary>
    static void ReleaseMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    public void ShowTrayHintOnce()
    {
        if (_hub == null || _hub.Settings.TrayHintShown) return;
        _hub.Settings.TrayHintShown = true;
        _hub.Settings.Save();
        _tray?.Balloon("Flux is still running", "It keeps your apps in check from the tray. Right-click the icon to exit.");
    }

    /// <summary>Closes the hub only. Apps are independent processes and keep running.</summary>
    /// <param name="resume">Flux is being replaced (update, rebuild): remember the window and page for the next start.</param>
    public void ExitHub(bool resume = false)
    {
        if (IsExiting) return;
        if (resume) Resume.Save(_window?.CaptureState());
        IsExiting = true;
        Log.Write("Exited");
        _tray?.Dispose();
        _window?.Close();
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown();
    }
}

/// <summary>What was on screen when Flux was replaced, so the new Flux opens the same way (resume.json, kept 3 minutes).</summary>
public sealed record ResumeState(bool WindowOpen, string? App, bool Maximized, string? Tab, DateTime SavedUtc);

static class Resume
{
    static string FilePath => System.IO.Path.Combine(AppContext.BaseDirectory, "resume.json");

    public static void Save(ResumeState? state)
    {
        try { System.IO.File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(state ?? new ResumeState(false, null, false, null, DateTime.UtcNow))); }
        catch (Exception ex) { Log.Write("Could not save resume.json: " + ex.Message); }
    }

    /// <summary>The saved state if it's recent, and deletes the file either way.</summary>
    public static ResumeState? Take()
    {
        try
        {
            if (!System.IO.File.Exists(FilePath)) return null;
            var s = System.Text.Json.JsonSerializer.Deserialize<ResumeState>(System.IO.File.ReadAllText(FilePath));
            System.IO.File.Delete(FilePath);
            return s != null && DateTime.UtcNow - s.SavedUtc < TimeSpan.FromMinutes(3) ? s : null;
        }
        catch { return null; }
    }
}
