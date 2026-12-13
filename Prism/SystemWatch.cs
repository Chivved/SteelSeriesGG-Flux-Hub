using System.Runtime.InteropServices;

namespace Prism;

/// <summary>
/// Monitor on/off (for the Sleep layer) and time since the last keyboard or mouse input (for Idle).
/// Monitor state: a hidden window (never shown) registered for GUID_CONSOLE_DISPLAY_STATE. Windows sends it
/// the state once at registration and then on every change; the thread sleeps in GetMessage between.
/// Idle time: GetLastInputInfo, a cheap call the main loop makes once per frame.
/// </summary>
public sealed class SystemWatch : IDisposable
{
    private const int WmPowerBroadcast = 0x0218, PbtPowerSettingChange = 0x8013, WmQuit = 0x0012;
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private volatile bool _displayOff;
    private Thread? _thread;
    private uint _threadId;
    private readonly WndProc _proc; // kept alive: Windows calls it
    private readonly ManualResetEventSlim _ready = new();
    private readonly SemaphoreSlim _wake;

    public SystemWatch(SemaphoreSlim wake)
    {
        _wake = wake;
        _proc = Proc;
        _thread = new Thread(Run) { IsBackground = true, Name = "SystemWatch" };
        _thread.Start();
        _ready.Wait(2000);
    }

    /// <summary>True while Windows has the monitor off (display sleep). Dimmed counts as on.</summary>
    public bool DisplayOff => _displayOff;

    /// <summary>Milliseconds since the last keyboard or mouse input in this Windows session.</summary>
    public static long IdleMs()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return (uint)Environment.TickCount - info.Time; // both wrap at 2^32 ms; unsigned math handles it
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var cls = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            Instance = GetModuleHandle(null),
            ClassName = "PrismSystemWatch",
        };
        RegisterClassEx(ref cls);
        IntPtr hwnd = CreateWindowEx(0, "PrismSystemWatch", "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, cls.Instance, IntPtr.Zero);
        var guid = ConsoleDisplayState;
        IntPtr reg = hwnd == IntPtr.Zero ? IntPtr.Zero : RegisterPowerSettingNotification(hwnd, ref guid, 0);
        if (reg == IntPtr.Zero) Log.Write($"Sleep layer: couldn't watch the monitor state (error {Marshal.GetLastWin32Error()})");
        _ready.Set();

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref msg);

        if (reg != IntPtr.Zero) UnregisterPowerSettingNotification(reg);
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        _thread = null;
    }

    private IntPtr Proc(IntPtr hwnd, int msg, IntPtr w, IntPtr l)
    {
        if (msg == WmPowerBroadcast && (int)w == PbtPowerSettingChange && l != IntPtr.Zero)
        {
            // POWERBROADCAST_SETTING: GUID PowerSetting, DWORD DataLength, then the data (0 off, 1 on, 2 dimmed).
            var setting = Marshal.PtrToStructure<Guid>(l);
            if (setting == ConsoleDisplayState)
            {
                bool off = Marshal.ReadInt32(l, 20) == 0;
                if (off != _displayOff)
                {
                    _displayOff = off;
                    Log.Write(off ? "Monitor off: sleep layer on" : "Monitor on");
                    if (_wake.CurrentCount == 0) try { _wake.Release(); } catch (SemaphoreFullException) { }
                }
            }
            return new IntPtr(1);
        }
        return DefWindowProc(hwnd, msg, w, l);
    }

    public void Dispose()
    {
        var thread = _thread;
        if (thread is null) return;
        PostThreadMessage(_threadId, WmQuit, 0, 0);
        thread.Join(500);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClsExtra, WndExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr IconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx cls);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, uint flags);
    [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, int msg, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
