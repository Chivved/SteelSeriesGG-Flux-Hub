namespace Ambient;

/// <summary>
/// The focus timer: Pomodoro (work / short break / long break), stopwatch, or countdown. It keeps running
/// whatever the screen shows, and when a phase or countdown ends it can briefly take over the screen.
/// Controlled with hotkeys ("timer start/pause", "timer reset", "timer skip", "timer mode").
/// Time comes from the clock (not from counting frames), so it stays exact. All times are UTC.
/// </summary>
public sealed class FocusTimer
{
    public enum Phase { Work, ShortBreak, LongBreak }

    public string Mode { get; private set; } = "pomodoro"; // pomodoro | stopwatch | countdown
    public Phase Current { get; private set; } = Phase.Work;
    public int WorkDone { get; private set; }               // finished work sessions in this set
    public bool Running { get; private set; }
    public bool Started => Running || _elapsedBefore > TimeSpan.Zero;
    /// <summary>Set when a phase/countdown ends: what to say, until when (clock ms).</summary>
    public string AlertText { get; private set; } = "";
    public long AlertUntil { get; private set; } = long.MinValue / 2;

    private TimeSpan _elapsedBefore;  // time run before the current start
    private DateTime _startedAt;
    private Config _cfg = new();

    public void Configure(Config cfg)
    {
        _cfg = cfg;
        if (cfg.FocusMode != Mode) { Mode = cfg.FocusMode; Reset(); }
    }

    public TimeSpan Elapsed(DateTime now) => _elapsedBefore + (Running ? now - _startedAt : TimeSpan.Zero);

    /// <summary>Length of the current phase (zero for the stopwatch).</summary>
    public TimeSpan Length => Mode switch
    {
        "stopwatch" => TimeSpan.Zero,
        "countdown" => TimeSpan.FromSeconds(_cfg.CountdownSeconds),
        _ => TimeSpan.FromMinutes(Current switch { Phase.Work => _cfg.PomodoroWorkMinutes, Phase.ShortBreak => _cfg.PomodoroShortBreakMinutes, _ => _cfg.PomodoroLongBreakMinutes }),
    };

    public TimeSpan Remaining(DateTime now) => Length - Elapsed(now) is var r && r > TimeSpan.Zero ? r : TimeSpan.Zero;

    public void StartPause(DateTime now)
    {
        if (Running) { _elapsedBefore += now - _startedAt; Running = false; }
        else
        {
            if (Mode == "countdown" && Remaining(now) <= TimeSpan.Zero) _elapsedBefore = TimeSpan.Zero; // finished: start over
            _startedAt = now; Running = true;
        }
    }

    public void Reset()
    {
        Running = false;
        _elapsedBefore = TimeSpan.Zero;
        Current = Phase.Work;
        WorkDone = 0;
        AlertUntil = long.MinValue / 2;
    }

    /// <summary>Pomodoro: end this phase now and go to the next. Countdown/stopwatch: same as reset.</summary>
    public void Skip(DateTime now, long nowMs)
    {
        if (Mode != "pomodoro") { Reset(); return; }
        NextPhase(now, nowMs, alert: false);
    }

    public void NextMode()
    {
        string[] modes = { "pomodoro", "stopwatch", "countdown" };
        Mode = modes[(Array.IndexOf(modes, Mode) + 1) % modes.Length];
        Reset();
        Config.SaveScreen("focusMode", Mode);
    }

    /// <summary>Call every frame: ends phases and countdowns on time.</summary>
    public void Tick(DateTime now, long nowMs)
    {
        if (!Running || Mode == "stopwatch" || Elapsed(now) < Length) return;
        if (Mode == "countdown")
        {
            _elapsedBefore = Length;
            Running = false;
            Alert("TIME'S UP", nowMs);
            return;
        }
        // Pomodoro: the phase ended at exactly startedAt + remaining, so the next one starts from there.
        var endedAt = _startedAt + (Length - _elapsedBefore);
        NextPhase(endedAt, nowMs, alert: true);
    }

    private void NextPhase(DateTime from, long nowMs, bool alert)
    {
        bool wasRunning = Running;
        if (Current == Phase.Work)
        {
            WorkDone++;
            Current = WorkDone >= _cfg.PomodoroSessions ? Phase.LongBreak : Phase.ShortBreak;
        }
        else
        {
            if (Current == Phase.LongBreak) WorkDone = 0;
            Current = Phase.Work;
        }
        _elapsedBefore = TimeSpan.Zero;
        bool keepGoing = alert ? _cfg.PomodoroAutoStart : wasRunning;
        Running = keepGoing;
        _startedAt = from;
        if (alert) Alert(Current == Phase.Work ? "FOCUS" : Current == Phase.LongBreak ? "LONG BREAK" : "BREAK", nowMs);
    }

    internal void Alert(string text, long nowMs)
    {
        AlertText = text;
        if (_cfg.FocusAlertSeconds > 0) AlertUntil = nowMs + _cfg.FocusAlertSeconds * 1000L;
    }

    public string PhaseLabel => Mode switch
    {
        "stopwatch" => "STOPWATCH",
        "countdown" => "TIMER",
        _ => Current switch { Phase.Work => "FOCUS", Phase.ShortBreak => "BREAK", _ => "LONG BREAK" },
    };
}
