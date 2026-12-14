using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Ambient;

/// <summary>
/// Global keys (F13–F16) for the screen cycle keys, via RegisterHotKey. A thread sleeps in GetMessage and
/// Windows wakes it only when a bound key is pressed: no keyboard hook, no polling, no cost while
/// gaming. The thread exists only while the cycle keys are on. Registered keys are not passed on
/// to other apps, which is fine for F13–F24 (no game uses them).
/// </summary>
public sealed class Hotkeys : IDisposable
{
    private const int WmHotkey = 0x0312, WmApp = 0x8000, WmQuit = 0x0012, ModNoRepeat = 0x4000;
    private readonly ConcurrentQueue<int> _pressed = new();
    private readonly HashSet<int> _registered = new();
    private int[] _wanted = Array.Empty<int>();
    private Thread? _thread;
    private uint _threadId;
    private readonly ManualResetEventSlim _ready = new();
    private readonly object _gate = new();

    /// <summary>Virtual-key code of F13..F24, or 0.</summary>
    public static int KeyCode(string name) =>
        name.Length is 3 or 4 && name[0] == 'F' && int.TryParse(name.AsSpan(1), out int n) && n is >= 13 and <= 24 ? 0x7C + (n - 13) : 0;

    public static string KeyName(int vk) => "F" + (vk - 0x7C + 13);

    /// <summary>Sets which keys to listen for (empty = stop listening).</summary>
    public void Listen(IEnumerable<int> keys)
    {
        var wanted = keys.Distinct().OrderBy(k => k).ToArray();
        lock (_gate)
        {
            if (wanted.SequenceEqual(_wanted)) return;
            _wanted = wanted;
            if (wanted.Length > 0 && _thread is null)
            {
                _ready.Reset();
                _thread = new Thread(Run) { IsBackground = true, Name = "Hotkeys" };
                _thread.Start();
            }
            else if (_thread is not null) { PostThreadMessage(_threadId, WmApp, 0, 0); return; } // re-register (or quit if empty)
            else return;
        }
        _ready.Wait(2000);
    }

    public bool TryTake(out int vk) => _pressed.TryDequeue(out vk);

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue
        Register();
        _ready.Set();
        while (true)
        {
            while (_wanted.Length > 0 && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmHotkey) _pressed.Enqueue((int)msg.wParam);
                else if (msg.message == WmApp) Register();
            }
            lock (_gate)
            {
                // Keys may have come back while this thread was on its way out: keep going with them instead.
                if (_wanted.Length > 0) { Register(); continue; }
                foreach (int vk in _registered) UnregisterHotKey(IntPtr.Zero, vk);
                _registered.Clear();
                _thread = null;
                return;
            }
        }
    }

    private void Register()
    {
        foreach (int vk in _registered.Except(_wanted).ToList()) { UnregisterHotKey(IntPtr.Zero, vk); _registered.Remove(vk); }
        foreach (int vk in _wanted.Except(_registered).ToList())
        {
            if (RegisterHotKey(IntPtr.Zero, vk, ModNoRepeat, (uint)vk)) _registered.Add(vk);
            else Log.Write($"Cycle key {KeyName(vk)}: another program already uses this key");
        }
    }

    public void Dispose()
    {
        _wanted = Array.Empty<int>();
        var thread = _thread;
        if (thread is null) return;
        PostThreadMessage(_threadId, WmQuit, 0, 0);
        thread.Join(200); // keys are free when this returns, so the next app can take them
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, int msg, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
