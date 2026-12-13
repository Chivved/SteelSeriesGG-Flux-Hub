using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Flux;

/// <summary>Starting, stopping and detecting apps per the app contract (STEELSERIES_APP_SETUP.txt, sections 2 and 3).</summary>
static class AppProcess
{
    /// <summary>The app holds the named mutex "&lt;Name&gt;-SingleInstance" for as long as it runs.</summary>
    public static bool IsRunning(string name)
    {
        try
        {
            if (Mutex.TryOpenExisting(name + "-SingleInstance", out var m)) { m.Dispose(); return true; }
            return false;
        }
        catch (UnauthorizedAccessException) { return true; } // exists, owned by an elevated copy
        catch { return false; }
    }

    /// <summary>
    /// Starts the app as an independent process (no redirected pipes, not tied to the hub).
    /// If the hub itself runs inside a job object, the app breaks away from it so it survives the hub.
    /// </summary>
    public static void Launch(string exe, string dir)
    {
        if (IsInJob())
        {
            if (TryCreateBreakaway(exe, dir)) return;
            // Job forbids breakaway: let Explorer start it, which is outside our job.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false })?.Dispose();
            return;
        }
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir })?.Dispose();
    }

    /// <summary>
    /// Stops the app. Returns 0 stopped, 1 wasn't running, 2 didn't stop in time (then killed).
    /// Fast path: set the contract's "&lt;Name&gt;-Stop" event ourselves and poll the mutex every 15 ms.
    /// This is what "&lt;exe&gt; --stop" does, minus launching a second process (~0.5 s of .NET startup).
    /// Fallback when the event can't be opened (e.g. app is elevated): run "&lt;exe&gt; --stop".
    /// </summary>
    public static async Task<int> StopAsync(string name, string exe, string dir, int? pid)
    {
        int code;
        EventWaitHandle? ev = null;
        try { EventWaitHandle.TryOpenExisting(name + "-Stop", out ev); } catch { ev = null; }
        if (ev != null)
        {
            using (ev) ev.Set();
            var sw = Stopwatch.StartNew();
            while (IsRunning(name) && sw.ElapsedMilliseconds < 12_000) await Task.Delay(15);
            code = IsRunning(name) ? 2 : 0;
        }
        else if (!IsRunning(name)) code = 1;
        else
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, "--stop")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
                })!;
                bool exited = await Task.Run(() => p.WaitForExit(12_000));
                code = exited ? p.ExitCode : 2;
                if (!exited) try { p.Kill(); } catch { }
            }
            catch (Exception ex)
            {
                Log.Write($"{Path.GetFileName(exe)} --stop failed: {ex.Message}");
                code = 2;
            }
        }

        if (code == 2)
        {
            Log.Write($"{Path.GetFileName(exe)} didn't stop in time; killing it.");
            await Task.Run(() => Kill(exe, pid));
        }
        return code;
    }

    static void Kill(string exe, int? pid)
    {
        var name = Path.GetFileNameWithoutExtension(exe);
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try
                {
                    // Only the copy running from this app folder (normally the pid in status.json).
                    if (!SamePath(p, exe)) continue;
                    if (pid is int id && p.Id != id) Log.Write($"{name}: killing pid {p.Id} (status.json said {id})");
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (Exception ex) { Log.Write($"Could not kill {name} ({p.Id}): {ex.Message}"); }
            }
        }
    }

    static bool SamePath(Process p, string exe)
    {
        try { return string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
        catch (Win32Exception) { return false; }
    }

    // ---- job-object breakaway ----

    static bool IsInJob()
    {
        try { return IsProcessInJob(Process.GetCurrentProcess().Handle, IntPtr.Zero, out bool inJob) && inJob; }
        catch { return false; }
    }

    static bool TryCreateBreakaway(string exe, string dir)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmd = new StringBuilder($"\"{exe}\"");
        const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NEW_PROCESS_GROUP = 0x00000200;
        if (!CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, false,
                CREATE_BREAKAWAY_FROM_JOB | CREATE_NEW_PROCESS_GROUP, IntPtr.Zero, dir, ref si, out var pi))
            return false;
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return true;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }
}
