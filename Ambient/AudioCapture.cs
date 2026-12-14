using System.Runtime.InteropServices;

namespace Ambient;

/// <summary>
/// Hears what the PC is playing (WASAPI loopback of the default playback device), for the visualizers.
/// Runs on its own background thread only while a visualizer is on screen: it starts on the first
/// <see cref="Read"/> and stops itself 5 s after the last one. Follows default-device changes.
/// </summary>
public static class AudioCapture
{
    public const int Size = 4096;                // samples kept (mono), ~85 ms at 48 kHz
    private const int IdleStopMs = 5000, DeviceCheckMs = 2000, PollMs = 15;
    private const int LoopbackFlag = 0x00020000, BufferSilent = 0x2;

    private static readonly object Lock = new();
    private static readonly float[] Ring = new float[Size];
    private static int _write;
    private static float _peakL, _peakR;
    private static long _lastWanted;
    private static Thread? _thread;

    public static int SampleRate { get; private set; } = 48000;

    /// <summary>Copies the latest <see cref="Size"/> mono samples (oldest first) and the per-channel peaks since the last call.</summary>
    public static void Read(float[] dst, out float peakL, out float peakR)
    {
        lock (Lock)
        {
            _lastWanted = Environment.TickCount64;
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "AudioCapture", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
            int n = Size - _write;
            Array.Copy(Ring, _write, dst, 0, n);
            Array.Copy(Ring, 0, dst, n, _write);
            peakL = _peakL; peakR = _peakR;
            _peakL = _peakR = 0;
        }
    }

    private static void Run()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        string? deviceId = null;
        int channels = 2;
        bool isFloat = true;
        long nextDeviceCheck = 0;
        IMMDeviceEnumerator? en = null;
        try
        {
            while (true)
            {
                lock (Lock)
                {
                    if (Environment.TickCount64 - _lastWanted > IdleStopMs) { _thread = null; break; }
                }
                try
                {
                    long now = Environment.TickCount64;
                    if (now >= nextDeviceCheck)   // also while there is no device: not on every 15 ms pass
                    {
                        nextDeviceCheck = now + DeviceCheckMs;
                        en ??= CoreAudio.CreateEnumerator();
                        var dev = PickDevice(en, deviceId);
                        if (dev is null) { Stop(ref client, ref capture); deviceId = null; }
                        else if (dev.Value.id != deviceId || client is null)
                        {
                            Stop(ref client, ref capture);
                            (client, capture, channels, isFloat) = Open(dev.Value.device);
                            deviceId = dev.Value.id;
                        }
                    }
                    if (capture is not null) Drain(capture, channels, isFloat);
                }
                catch (Exception ex)
                {
                    Log.Write("Audio capture: " + ex.Message);
                    Stop(ref client, ref capture);
                    deviceId = null;
                    Thread.Sleep(1000);
                }
                Thread.Sleep(PollMs);
            }
        }
        finally
        {
            Stop(ref client, ref capture);
            lock (Lock) { Array.Clear(Ring); _peakL = _peakR = 0; }
        }
    }

    private static readonly Dictionary<string, IAudioMeterInformation> Meters = new();

    /// <summary>
    /// The playback device that is actually carrying sound. With SteelSeries Sonar (or other virtual
    /// devices) apps play to different endpoints, so the Windows default can be silent. Uses each
    /// device's level meter; sticks with the current device unless another is clearly louder, and
    /// falls back to the default device when everything is quiet.
    /// </summary>
    private static (IMMDevice device, string id)? PickDevice(IMMDeviceEnumerator en, string? currentId)
    {
        (IMMDevice device, string id)? best = null, current = null;
        float bestPeak = 0, currentPeak = 0;
        foreach (var d in CoreAudio.ActiveDevices(en))
        {
            float peak = 0;
            try
            {
                if (!Meters.TryGetValue(d.id, out var meter)) Meters[d.id] = meter = CoreAudio.Activate<IAudioMeterInformation>(d.device);
                meter.GetPeakValue(out peak);
            }
            catch { Meters.Remove(d.id); }
            if (d.id == currentId) { current = d; currentPeak = peak; }
            if (peak > bestPeak) { best = d; bestPeak = peak; }
        }
        if (bestPeak < 0.001f) return current ?? CoreAudio.DefaultDevice(en);   // silence: don't hop around
        if (current is not null && currentPeak >= bestPeak * 0.5f) return current;
        return best;
    }

    private static (IAudioClient, IAudioCaptureClient, int channels, bool isFloat) Open(IMMDevice device)
    {
        var client = CoreAudio.Activate<IAudioClient>(device);
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out IntPtr fmt));
        try
        {
            // WAVEFORMATEX: tag@0, channels@2, rate@4, bits@14; EXTENSIBLE (0xFFFE) keeps the real type in SubFormat@24.
            int tag = (ushort)Marshal.ReadInt16(fmt, 0);
            int channels = (ushort)Marshal.ReadInt16(fmt, 2);
            SampleRate = Marshal.ReadInt32(fmt, 4);
            int bits = (ushort)Marshal.ReadInt16(fmt, 14);
            bool isFloat = tag == 3 || (tag == 0xFFFE && Marshal.ReadInt32(fmt, 24) == 3);
            if (!(isFloat && bits == 32) && !(!isFloat && bits == 16))
                throw new NotSupportedException($"mix format {tag}/{bits}-bit");
            Marshal.ThrowExceptionForHR(client.Initialize(0, LoopbackFlag, 1_000_000 /* 100 ms */, 0, fmt, IntPtr.Zero));
            var iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object cap));
            Marshal.ThrowExceptionForHR(client.Start());
            return (client, (IAudioCaptureClient)cap, channels, isFloat);
        }
        finally { Marshal.FreeCoTaskMem(fmt); }
    }

    private static void Drain(IAudioCaptureClient capture, int channels, bool isFloat)
    {
        while (true)
        {
            Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out uint packet));
            if (packet == 0) return;
            Marshal.ThrowExceptionForHR(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
            lock (Lock)
            {
                bool silent = (flags & BufferSilent) != 0;
                for (int f = 0; f < frames; f++)
                {
                    float l = 0, r = 0;
                    if (!silent)
                    {
                        if (isFloat)
                        {
                            l = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, f * channels * 4));
                            r = channels > 1 ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, (f * channels + 1) * 4)) : l;
                        }
                        else
                        {
                            l = Marshal.ReadInt16(data, f * channels * 2) / 32768f;
                            r = channels > 1 ? Marshal.ReadInt16(data, (f * channels + 1) * 2) / 32768f : l;
                        }
                    }
                    Ring[_write] = (l + r) * 0.5f;
                    _write = (_write + 1) % Size;
                    _peakL = Math.Max(_peakL, Math.Abs(l));
                    _peakR = Math.Max(_peakR, Math.Abs(r));
                }
            }
            Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames));
        }
    }

    private static void Stop(ref IAudioClient? client, ref IAudioCaptureClient? capture)
    {
        try { client?.Stop(); } catch { }
        if (capture is not null) try { Marshal.ReleaseComObject(capture); } catch { }
        if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
        client = null;
        capture = null;
    }
}
