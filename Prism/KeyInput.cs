using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Prism;

/// <summary>
/// Key presses for the reactive effects, via Raw Input (RIDEV_INPUTSINK) on a message-only window.
/// Read-only: no keyboard hook, nothing is injected into other processes and keys aren't delayed or
/// swallowed, so games see exactly what they did before. The thread sleeps in GetMessage and runs
/// only when a key goes down or up. It exists only while a reactive effect is on.
///
/// Each event is the key's index in the 22 x 6 GameSense bitmap (see <see cref="KeyMap"/>), so it
/// is the physical key whatever the Windows layout (QWERTY, AZERTY...).
/// </summary>
public sealed class KeyInput : IDisposable
{
    private const int WmInput = 0x00FF, WmQuit = 0x0012;
    private const uint RidInput = 0x10000003, RideVInputSink = 0x00000100, RideVRemove = 0x00000001;
    private const ushort RiKeyBreak = 1, RiKeyE0 = 2;

    private readonly ConcurrentQueue<(int Index, bool Down)> _events = new();
    private readonly SemaphoreSlim _wake;
    private Thread? _thread;
    private uint _threadId;
    private readonly ManualResetEventSlim _ready = new();

    /// <param name="wake">Released on every key event, so the main loop draws at once instead of on its next tick.</param>
    public KeyInput(SemaphoreSlim wake) => _wake = wake;

    public bool Listening => _thread is not null;

    /// <summary>Environment.TickCount64 of the last key event (for the Idle layer: keyboard only, the mouse doesn't count).</summary>
    public long LastKeyAt { get; private set; } = Environment.TickCount64;

    /// <summary>Start or stop listening.</summary>
    public void Enable(bool on)
    {
        if (on && _thread is null)
        {
            LastKeyAt = Environment.TickCount64; // idle time counts from when we started listening
            _ready.Reset();
            _thread = new Thread(Run) { IsBackground = true, Name = "KeyInput" };
            _thread.Start();
            _ready.Wait(2000);
        }
        else if (!on) Stop();
    }

    public bool TryTake(out (int Index, bool Down) e) => _events.TryDequeue(out e);

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        // Message-only window (parent HWND_MESSAGE): invisible, never enumerated, gets only WM_INPUT.
        IntPtr hwnd = CreateWindowEx(0, "STATIC", "PrismKeys", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        var dev = new RawInputDevice { UsagePage = 0x01, Usage = 0x06, Flags = RideVInputSink, Target = hwnd }; // generic desktop / keyboard
        bool ok = hwnd != IntPtr.Zero && RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RawInputDevice>());
        if (!ok) Log.Write($"Reactive keys: couldn't listen for key presses (error {Marshal.GetLastWin32Error()})");
        _ready.Set();

        int headerSize = 8 + 2 * IntPtr.Size; // RAWINPUTHEADER: dwType, dwSize, hDevice, wParam
        var buf = new byte[headerSize + 16];
        while (ok && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WmInput)
            {
                uint size = (uint)buf.Length;
                if (GetRawInputData(msg.lParam, RidInput, buf, ref size, (uint)headerSize) != unchecked((uint)-1)
                    && BitConverter.ToUInt32(buf, 0) == 1) // RIM_TYPEKEYBOARD
                {
                    // RAWKEYBOARD: MakeCode, Flags, Reserved, VKey (ushort each), Message, ExtraInformation.
                    ushort make = BitConverter.ToUInt16(buf, headerSize);
                    ushort flags = BitConverter.ToUInt16(buf, headerSize + 2);
                    ushort vkey = BitConverter.ToUInt16(buf, headerSize + 6);
                    LastKeyAt = Environment.TickCount64;
                    int index = KeyMap.Index(make, (flags & RiKeyE0) != 0, vkey);
                    if (index >= 0)
                    {
                        _events.Enqueue((index, (flags & RiKeyBreak) == 0));
                        if (_wake.CurrentCount == 0) try { _wake.Release(); } catch (SemaphoreFullException) { } // SystemWatch may release too
                    }
                }
            }
            DispatchMessage(ref msg); // WM_INPUT must reach DefWindowProc so Windows frees the input
        }

        var remove = new RawInputDevice { UsagePage = 0x01, Usage = 0x06, Flags = RideVRemove, Target = IntPtr.Zero };
        RegisterRawInputDevices(new[] { remove }, 1, (uint)Marshal.SizeOf<RawInputDevice>());
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        // Only clear our own slot: Enable(true) right after Stop may already have started a new thread.
        Interlocked.CompareExchange(ref _thread, null, Thread.CurrentThread);
    }

    private void Stop()
    {
        var thread = _thread;
        if (thread is null) return;
        PostThreadMessage(_threadId, WmQuit, 0, 0);
        thread.Join(500);
        _thread = null;
        _events.Clear();
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, byte[] data, ref uint size, uint headerSize);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, int msg, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

/// <summary>
/// Physical key (scan code set 1, plus the E0 prefix) -> index in GameSense's 22 x 6 per-key bitmap.
/// Grid columns follow a full-size board: 0 Esc/`/Tab/Caps/Shift/Ctrl, 2-13 F1-F12, 15-17 the
/// navigation and arrow cluster, 18-21 the numpad. Keys a TKL doesn't have are simply never pressed.
/// </summary>
public static class KeyMap
{
    private static readonly Dictionary<int, int> Map = Build();

    /// <summary>The bitmap index, or -1 for keys that aren't on the grid (and Windows' fake shift codes).</summary>
    public static int Index(ushort makeCode, bool e0, ushort vkey)
    {
        if (vkey == 0x13) return 17;          // Pause (sent as E1 1D 45)
        if (vkey == 0x90) return 1 * 22 + 18; // Num Lock
        if (vkey == 0xFF) return -1;          // fake keys (e.g. the shift Windows adds around nav keys)
        return Map.TryGetValue((e0 ? 0xE000 : 0) | makeCode, out int i) ? i : -1;
    }

    private static Dictionary<int, int> Build()
    {
        var m = new Dictionary<int, int>();
        void Row(int row, params (int Scan, int Col)[] keys) { foreach (var (s, c) in keys) m[s] = row * 22 + c; }

        Row(0, (0x01, 0),
            (0x3B, 2), (0x3C, 3), (0x3D, 4), (0x3E, 5), (0x3F, 6), (0x40, 7), (0x41, 8), (0x42, 9), (0x43, 10), (0x44, 11),
            (0x57, 12), (0x58, 13),
            (0xE037, 15), (0x46, 16));
        Row(1, (0x29, 0),
            (0x02, 1), (0x03, 2), (0x04, 3), (0x05, 4), (0x06, 5), (0x07, 6), (0x08, 7), (0x09, 8), (0x0A, 9), (0x0B, 10),
            (0x0C, 11), (0x0D, 12), (0x0E, 13),
            (0xE052, 15), (0xE047, 16), (0xE049, 17),
            (0xE035, 19), (0x37, 20), (0x4A, 21));
        Row(2, (0x0F, 0),
            (0x10, 1), (0x11, 2), (0x12, 3), (0x13, 4), (0x14, 5), (0x15, 6), (0x16, 7), (0x17, 8), (0x18, 9), (0x19, 10),
            (0x1A, 11), (0x1B, 12), (0x2B, 13),
            (0xE053, 15), (0xE04F, 16), (0xE051, 17),
            (0x47, 18), (0x48, 19), (0x49, 20), (0x4E, 21));
        Row(3, (0x3A, 0),
            (0x1E, 1), (0x1F, 2), (0x20, 3), (0x21, 4), (0x22, 5), (0x23, 6), (0x24, 7), (0x25, 8), (0x26, 9),
            (0x27, 10), (0x28, 11), (0x1C, 13),
            (0x4B, 18), (0x4C, 19), (0x4D, 20));
        Row(4, (0x2A, 0), (0x56, 1),
            (0x2C, 2), (0x2D, 3), (0x2E, 4), (0x2F, 5), (0x30, 6), (0x31, 7), (0x32, 8), (0x33, 9), (0x34, 10), (0x35, 11),
            (0x36, 12),
            (0xE048, 16),
            (0x4F, 18), (0x50, 19), (0x51, 20), (0xE01C, 21));
        Row(5, (0x1D, 0), (0xE05B, 1), (0x38, 2), (0x39, 6), (0xE038, 10), (0xE05C, 11), (0xE05D, 12), (0xE01D, 13),
            (0xE04B, 15), (0xE050, 16), (0xE04D, 17),
            (0x52, 19), (0x53, 20));
        return m;
    }
}
