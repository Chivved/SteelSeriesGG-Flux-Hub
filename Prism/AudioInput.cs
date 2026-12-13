using System.Runtime.InteropServices;

namespace Prism;

/// <summary>
/// Hears audio for the Audio visualizer effect, on its own background thread, only while the effect is on show: it
/// starts on the first <see cref="Read"/> and stops itself 5 s after the last one. Sources:
///   "all"      every playback device at once (WASAPI loopback of each), so sound is heard whichever output it goes to
///              (e.g. SteelSeries Sonar's Game / Chat / Media devices)
///   "default"  the Windows default playback device only
///   "mic"      the Windows default recording device (microphone)
/// Follows device changes. A device that stops sending sound reads as silence, so the effect falls back to its idle colour.
/// </summary>
public static class AudioInput
{
    public const int Size = 4096;                 // samples kept per device (mono), ~85 ms at 48 kHz
    public const int MaxStreams = 8;
    private const int IdleStopMs = 5000, DeviceCheckMs = 2000, PollMs = 10, StaleMs = 150;
    private const int LoopbackFlag = 0x00020000, BufferSilent = 0x2;

    private sealed class Stream
    {
        public required string Id;
        public required IAudioClient Client;
        public required IAudioCaptureClient Capture;
        public int Channels, Rate;
        public bool IsFloat;
        public readonly float[] Ring = new float[Size];
        public int Write;
        public long LastData = Environment.TickCount64;
    }

    private static readonly object Lock = new();
    private static readonly List<Stream> Streams = new();
    private static string _source = "all";
    private static long _lastWanted;
    private static Thread? _thread;

    /// <summary>
    /// Copies the latest <see cref="Size"/> mono samples (oldest first) of each device that is sending sound into
    /// <paramref name="dst"/> (with its sample rate) and returns how many. 0 = silence (or still starting up).
    /// </summary>
    public static int Read(string source, float[][] dst, int[] rates)
    {
        lock (Lock)
        {
            _lastWanted = Environment.TickCount64;
            _source = source;
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "AudioInput", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
            int n = 0;
            foreach (var s in Streams)
            {
                if (n >= dst.Length) break;
                if (_lastWanted - s.LastData > StaleMs) continue; // nothing playing there: silence, not the last sound heard
                int k = Size - s.Write;
                Array.Copy(s.Ring, s.Write, dst[n], 0, k);
                Array.Copy(s.Ring, 0, dst[n], k, s.Write);
                rates[n++] = s.Rate;
            }
            return n;
        }
    }

    private static void Run()
    {
        IMMDeviceEnumerator? en = null;
        string openFor = "";
        long nextCheck = 0;
        try
        {
            while (true)
            {
                string source;
                lock (Lock)
                {
                    if (Environment.TickCount64 - _lastWanted > IdleStopMs) { _thread = null; break; }
                    source = _source;
                }
                try
                {
                    long now = Environment.TickCount64;
                    if (source != openFor || now >= nextCheck)
                    {
                        nextCheck = now + DeviceCheckMs;
                        en ??= CoreAudio.CreateEnumerator();
                        if (source != openFor) CloseAll();
                        openFor = source;
                        Sync(en, source);
                    }
                    List<Stream> list;
                    lock (Lock) list = new List<Stream>(Streams);
                    foreach (var s in list)
                    {
                        try { Drain(s); }
                        catch (Exception ex)
                        {
                            Log.Write("Audio: " + ex.Message);
                            lock (Lock) Streams.Remove(s);
                            Close(s);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Audio: " + ex.Message);
                    CloseAll();
                    openFor = "";
                    Thread.Sleep(1000);
                }
                Thread.Sleep(PollMs);
            }
        }
        finally { CloseAll(); }
    }

    /// <summary>Opens the devices the source wants that aren't open yet, and closes the ones that are gone.</summary>
    private static void Sync(IMMDeviceEnumerator en, string source)
    {
        var want = new List<(IMMDevice device, string id)>();
        if (source == "all") want.AddRange(CoreAudio.ActiveDevices(en).Take(MaxStreams));
        else if (CoreAudio.DefaultDevice(en, source == "mic" ? CoreAudio.ECapture : CoreAudio.ERender) is { } d) want.Add(d);

        List<Stream> gone;
        lock (Lock)
        {
            gone = Streams.Where(s => !want.Any(w => w.id == s.Id)).ToList();
            foreach (var s in gone) Streams.Remove(s);
        }
        foreach (var s in gone) Close(s);
        foreach (var (device, id) in want)
        {
            bool open;
            lock (Lock) open = Streams.Any(s => s.Id == id);
            if (open) continue;
            try
            {
                var s = Open(device, id, loopback: source != "mic");
                lock (Lock) Streams.Add(s);
            }
            catch (Exception ex) { Log.Write($"Audio: couldn't listen to a device ({ex.Message})"); }
        }
    }

    private static Stream Open(IMMDevice device, string id, bool loopback)
    {
        var client = CoreAudio.Activate<IAudioClient>(device);
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out IntPtr fmt));
        try
        {
            // WAVEFORMATEX: tag@0, channels@2, rate@4, bits@14; EXTENSIBLE (0xFFFE) keeps the real type in SubFormat@24.
            int tag = (ushort)Marshal.ReadInt16(fmt, 0);
            int channels = (ushort)Marshal.ReadInt16(fmt, 2);
            int rate = Marshal.ReadInt32(fmt, 4);
            int bits = (ushort)Marshal.ReadInt16(fmt, 14);
            bool isFloat = tag == 3 || (tag == 0xFFFE && Marshal.ReadInt32(fmt, 24) == 3);
            if (!(isFloat && bits == 32) && !(!isFloat && bits == 16))
                throw new NotSupportedException($"mix format {tag}/{bits}-bit");
            Marshal.ThrowExceptionForHR(client.Initialize(0, loopback ? LoopbackFlag : 0, 1_000_000 /* 100 ms */, 0, fmt, IntPtr.Zero));
            var iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object cap));
            Marshal.ThrowExceptionForHR(client.Start());
            return new Stream { Id = id, Client = client, Capture = (IAudioCaptureClient)cap, Channels = Math.Max(1, channels), Rate = rate, IsFloat = isFloat };
        }
        catch
        {
            try { Marshal.ReleaseComObject(client); } catch { }
            throw;
        }
        finally { Marshal.FreeCoTaskMem(fmt); }
    }

    private static void Drain(Stream s)
    {
        while (true)
        {
            Marshal.ThrowExceptionForHR(s.Capture.GetNextPacketSize(out uint packet));
            if (packet == 0) return;
            Marshal.ThrowExceptionForHR(s.Capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
            lock (Lock)
            {
                bool silent = (flags & BufferSilent) != 0;
                int ch = s.Channels;
                for (int f = 0; f < frames; f++)
                {
                    float l = 0, r = 0;
                    if (!silent)
                    {
                        if (s.IsFloat)
                        {
                            l = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, f * ch * 4));
                            r = ch > 1 ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, (f * ch + 1) * 4)) : l;
                        }
                        else
                        {
                            l = Marshal.ReadInt16(data, f * ch * 2) / 32768f;
                            r = ch > 1 ? Marshal.ReadInt16(data, (f * ch + 1) * 2) / 32768f : l;
                        }
                    }
                    s.Ring[s.Write] = (l + r) * 0.5f;
                    s.Write = (s.Write + 1) % Size;
                }
                if (!silent && frames > 0) s.LastData = Environment.TickCount64;
            }
            Marshal.ThrowExceptionForHR(s.Capture.ReleaseBuffer(frames));
        }
    }

    private static void CloseAll()
    {
        List<Stream> all;
        lock (Lock) { all = new List<Stream>(Streams); Streams.Clear(); }
        foreach (var s in all) Close(s);
    }

    private static void Close(Stream s)
    {
        try { s.Client.Stop(); } catch { }
        try { Marshal.ReleaseComObject(s.Capture); } catch { }
        try { Marshal.ReleaseComObject(s.Client); } catch { }
    }
}
