using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Enumeration.Pnp;

namespace Ambient;

/// <summary>
/// Battery levels of wireless devices, from two places:
///  - Windows: every Bluetooth device that reports its battery to Windows (what Settings › Bluetooth shows).
///  - Logitech wireless devices on a Lightspeed/Unifying receiver, asked with Logitech's HID++ messages.
///  - SteelSeries wireless headsets on their USB dongle or base station, which Windows doesn't see a battery for:
///    asked over the headset's own HID status message (the one GG uses). No driver; the HID interface is
///    opened for this one question and closed again.
/// Read every 30 seconds in the background, only while the battery screen shows.
/// </summary>
public static class Battery
{
    public sealed record Device(string Name, int? Percent, bool Charging, bool Connected);

    private static readonly object Gate = new();
    private static Device[]? _last;
    private static long _nextRead;
    private static volatile bool _busy;

    public static Device[]? Get(long nowMs)
    {
        if (nowMs >= _nextRead && !_busy)
        {
            _busy = true;
            _nextRead = nowMs + (_last is null ? 5000 : 30_000);
            Task.Run(() =>
            {
                try
                {
                    var list = new List<Device>();
                    try { list.AddRange(SteelSeriesHid.Read()); } catch (Exception ex) { Log.Write("Battery (headsets): " + ex.Message); }
                    try { list.AddRange(LogitechHidpp.Read()); } catch (Exception ex) { Log.Write("Battery (Logitech): " + ex.Message); }
                    try { list.AddRange(Bluetooth()); } catch (Exception ex) { Log.Write("Battery (Bluetooth): " + ex.Message); }
                    lock (Gate) _last = list.ToArray();
                    Detected.Add("batteryDevices", list.Select(d => d.Name));
                }
                catch (Exception ex) { Log.Write("Battery: " + ex.Message); }
                finally { _busy = false; }   // whatever happens, the next read can start
            });
        }
        lock (Gate) return _last;
    }

    /// <summary>Look now (at start and now and then), so Flux can list the devices before the battery screen is ever shown.</summary>
    public static void Refresh(long nowMs)
    {
        _nextRead = 0;
        Get(nowMs);
    }

    // ---------------- Bluetooth (Windows) ----------------

    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2"; // DEVPKEY_Bluetooth_Battery
    private const string ContainerKey = "System.Devices.ContainerId";

    private static List<Device> Bluetooth()
    {
        var found = new List<Device>();
        var nodes = PnpObject.FindAllAsync(PnpObjectType.Device, new[] { BatteryKey, ContainerKey }).AsTask().GetAwaiter().GetResult();
        var seen = new HashSet<Guid>();
        foreach (var n in nodes)
        {
            if (!n.Properties.TryGetValue(BatteryKey, out var b) || b is not byte level) continue;
            if (!n.Properties.TryGetValue(ContainerKey, out var c) || c is not Guid container || !seen.Add(container)) continue;
            string name = "Bluetooth device";
            bool connected = true;
            try
            {
                var box = PnpObject.CreateFromIdAsync(PnpObjectType.DeviceContainer, container.ToString("B"),
                    new[] { "System.ItemNameDisplay", "System.Devices.Connected" }).AsTask().GetAwaiter().GetResult();
                if (box.Properties.TryGetValue("System.ItemNameDisplay", out var nm) && nm is string s && s.Trim() != "") name = s.Trim();
                if (box.Properties.TryGetValue("System.Devices.Connected", out var con) && con is bool on) connected = on;
            }
            catch { }
            found.Add(new Device(name, Math.Clamp((int)level, 0, 100), false, connected));
        }
        return found;
    }

    /// <summary>--probe: every battery found.</summary>
    public static string Probe()
    {
        var lines = new List<string>();
        try { foreach (var d in SteelSeriesHid.Read(probe: lines)) lines.Add($"Battery: {d.Name} {(d.Connected ? d.Percent + "%" + (d.Charging ? " charging" : "") : "off")}"); }
        catch (Exception ex) { lines.Add("Battery (headsets): " + ex.Message); }
        try { foreach (var d in LogitechHidpp.Read(probe: lines)) lines.Add($"Battery: {d.Name} {d.Percent}%{(d.Charging ? " charging" : "")} (Logitech)"); }
        catch (Exception ex) { lines.Add("Battery (Logitech): " + ex.Message); }
        try { foreach (var d in Bluetooth()) lines.Add($"Battery: {d.Name} {d.Percent}% (Bluetooth{(d.Connected ? "" : ", not connected")})"); }
        catch (Exception ex) { lines.Add("Battery (Bluetooth): " + ex.Message); }
        return lines.Count == 0 ? "Battery: no devices report a battery" : string.Join("\n", lines);
    }

    // ---------------- SteelSeries headsets (HID) ----------------

    /// <summary>
    /// SteelSeries wireless headsets and how each answers the status question. Product ids and byte positions
    /// follow the open-source HeadsetControl project's device notes.
    /// </summary>
    private static class SteelSeriesHid
    {
        private const ushort Vendor = 0x1038;

        private enum Kind { Nova7Steps, Nova7Percent, Arctis7Plus, Nova5, NovaPro }

        private static readonly Dictionary<ushort, (string name, Kind kind)> Models = new()
        {
            [0x2202] = ("Arctis Nova 7", Kind.Nova7Steps), [0x2206] = ("Arctis Nova 7X", Kind.Nova7Steps),
            [0x220a] = ("Arctis Nova 7P", Kind.Nova7Steps), [0x223a] = ("Arctis Nova 7", Kind.Nova7Steps),
            [0x227a] = ("Arctis Nova 7", Kind.Nova7Steps), [0x22a4] = ("Arctis Nova 7X", Kind.Nova7Steps),
            [0x22a1] = ("Arctis Nova 7", Kind.Nova7Percent), [0x227e] = ("Arctis Nova 7 Gen 2", Kind.Nova7Percent),
            [0x2258] = ("Arctis Nova 7X", Kind.Nova7Percent), [0x229e] = ("Arctis Nova 7X", Kind.Nova7Percent),
            [0x22ad] = ("Arctis Nova 7X", Kind.Nova7Percent), [0x22a9] = ("Arctis Nova 7", Kind.Nova7Percent),
            [0x22a5] = ("Arctis Nova 7X", Kind.Nova7Percent), [0x22a7] = ("Arctis Nova 7P", Kind.Nova7Percent),
            [0x220e] = ("Arctis 7+", Kind.Arctis7Plus), [0x2212] = ("Arctis 7P+", Kind.Arctis7Plus),
            [0x2216] = ("Arctis 7X+", Kind.Arctis7Plus), [0x2236] = ("Arctis 7+", Kind.Arctis7Plus),
            [0x2232] = ("Arctis Nova 5", Kind.Nova5), [0x2253] = ("Arctis Nova 5X", Kind.Nova5),
            [0x12e0] = ("Arctis Nova Pro", Kind.NovaPro), [0x12e5] = ("Arctis Nova Pro X", Kind.NovaPro),
        };

        public static List<Device> Read(List<string>? probe = null)
        {
            var result = new List<Device>();
            var done = new HashSet<ushort>();
            foreach (var path in Hid.HidPaths())
            {
                string p = path.ToLowerInvariant();
                if (!p.Contains("vid_1038")) continue;
                ushort pid = ParseHex(p, "pid_");
                if (!Models.TryGetValue(pid, out var model) || done.Contains(pid)) continue;
                string iface = model.kind == Kind.NovaPro ? "mi_04" : "mi_03";
                if (!p.Contains(iface)) continue;
                try
                {
                    var dev = Ask(path, model.name, model.kind, probe);
                    if (dev is not null) { result.Add(dev); done.Add(pid); }
                }
                catch (Exception ex) { probe?.Add($"Battery: {model.name}: {ex.Message}"); }
            }
            return result;
        }

        private static Device? Ask(string path, string name, Kind kind, List<string>? probe)
        {
            if (Hid.Open(path) is not var (h, caps)) return null;
            using var _ = h;
            if (kind != Kind.NovaPro && (caps.UsagePage != 0xffc0 || caps.Usage != 0x1)) return null;
            if (caps.OutputReportByteLength < 2 || caps.InputReportByteLength < 8) return null;

            var request = new byte[caps.OutputReportByteLength];
            if (kind == Kind.NovaPro) { request[0] = 0x06; request[1] = 0xb0; }
            else { request[0] = 0x00; request[1] = 0xb0; }

            using var ev = new ManualResetEvent(false);
            if (!Hid.Transfer(h, request, write: true, ev, 500)) return null;
            // Other messages from the headset can arrive first: read a few and take the answer to ours.
            var buf = new byte[caps.InputReportByteLength];
            for (int i = 0; i < 6; i++)
            {
                Array.Clear(buf);
                if (!Hid.Transfer(h, buf, write: false, ev, 400)) return null;
                // Without report ids Windows puts a 0 first; drop it so positions match the device's own.
                var d = buf[0] == 0 ? buf[1..] : buf;
                probe?.Add($"Battery: {name} raw {Convert.ToHexString(d[..Math.Min(16, d.Length)])}");
                var dev = Parse(name, kind, d);
                if (dev is not null) return dev;
            }
            return null;
        }

        private static Device? Parse(string name, Kind kind, byte[] d)
        {
            if (d.Length < 16) return null;
            switch (kind)
            {
                case Kind.NovaPro:
                    if (d[0] != 0x06 || d[1] != 0xb0) return null;
                    if (d[15] == 0x01) return new Device(name, null, false, false);
                    return new Device(name, Math.Clamp(d[6] * 100 / 8, 0, 100), d[15] == 0x02, true);
                case Kind.Nova7Steps or Kind.Nova7Percent:
                    if (d[0] != 0xb0) return null;
                    if (d[3] == 0x00) return new Device(name, null, false, false);
                    return new Device(name, Math.Clamp(kind == Kind.Nova7Steps ? d[2] * 25 : d[2], 0, 100), d[3] is 0x01 or 0x02, true);
                case Kind.Arctis7Plus:
                    if (d[0] != 0xb0) return null;
                    if (d[1] == 0x01) return new Device(name, null, false, false);
                    return new Device(name, Math.Clamp(d[2] * 25, 0, 100), d[3] == 0x01, true);
                case Kind.Nova5:
                    if (d[0] != 0xb0) return null;
                    if (d[1] == 0x02) return new Device(name, null, false, false);
                    return new Device(name, Math.Clamp((int)d[3], 0, 100), d[4] == 0x01, true);
            }
            return null;
        }

        private static ushort ParseHex(string s, string tag)
        {
            int i = s.IndexOf(tag, StringComparison.Ordinal);
            return i >= 0 && i + tag.Length + 4 <= s.Length && ushort.TryParse(s.AsSpan(i + tag.Length, 4), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : (ushort)0;
        }
    }

    // ---------------- Logitech (HID++ 2.0) ----------------

    /// <summary>
    /// Logitech wireless mice, keyboards and headsets on a Lightspeed or Unifying receiver (or on their cable), which
    /// don't report a battery to Windows: asked with Logitech's own HID++ 2.0 messages (what G HUB and Solaar use).
    /// Read-only questions: which feature number a function has, the device's name, and its battery.
    /// </summary>
    private static class LogitechHidpp
    {
        private const byte Long = 0x11, SwId = 0x0B;
        private const ushort UnifiedBattery = 0x1004, BatteryStatus = 0x1000, DeviceName = 0x0005;

        public static List<Device> Read(List<string>? probe = null)
        {
            var result = new List<Device>();
            foreach (var path in Hid.HidPaths())
            {
                if (!path.Contains("vid_046d", StringComparison.OrdinalIgnoreCase)) continue;
                if (Hid.Open(path) is not var (h, caps)) continue;
                using var _ = h;
                // The HID++ "long report" collection (vendor page 0xFF00, usage 2), 20-byte messages.
                if (caps.UsagePage != 0xff00 || caps.Usage != 0x0002 || caps.OutputReportByteLength < 20) continue;
                using var ev = new ManualResetEvent(false);
                // 0xFF = a device on its own cable or a receiver itself; 1-6 = devices paired to a receiver.
                foreach (byte idx in new byte[] { 0xff, 1, 2, 3, 4, 5, 6 })
                {
                    try
                    {
                        var d = Ask(h, caps, ev, idx, probe);
                        if (d is not null && result.All(o => o.Name != d.Name)) result.Add(d);
                    }
                    catch (Exception ex) { probe?.Add($"Battery: Logitech #{idx}: {ex.Message}"); }
                }
            }
            return result;
        }

        private static Device? Ask(SafeFileHandle h, Hid.HidCaps caps, ManualResetEvent ev, byte idx, List<string>? probe)
        {
            byte unified = Feature(h, caps, ev, idx, UnifiedBattery);
            byte older = unified == 0 ? Feature(h, caps, ev, idx, BatteryStatus) : (byte)0;
            if (unified == 0 && older == 0) return null; // nothing there, switched off, or no battery
            string name = Name(h, caps, ev, idx) ?? "Logitech device";
            if (unified != 0)
            {
                var r = Call(h, caps, ev, idx, unified, 1, Array.Empty<byte>());
                if (r is null) return null;
                probe?.Add($"Battery: {name} (Logitech unified) {Convert.ToHexString(r[..4])}");
                int pct = r[0];
                // Devices without a percentage only give a level: full, good, low, critical.
                if (pct == 0) pct = (r[1] & 8) != 0 ? 100 : (r[1] & 4) != 0 ? 60 : (r[1] & 2) != 0 ? 20 : (r[1] & 1) != 0 ? 5 : 0;
                return new Device(name, Math.Clamp(pct, 0, 100), r[2] is 1 or 2, true);
            }
            var o = Call(h, caps, ev, idx, older, 0, Array.Empty<byte>());
            if (o is null) return null;
            probe?.Add($"Battery: {name} (Logitech) {Convert.ToHexString(o[..4])}");
            return new Device(name, Math.Clamp((int)o[0], 0, 100), o[2] is 1 or 2 or 4, true);
        }

        /// <summary>The device's number for a feature (IRoot.GetFeature); 0 = not supported or no answer.</summary>
        private static byte Feature(SafeFileHandle h, Hid.HidCaps caps, ManualResetEvent ev, byte idx, ushort feature)
        {
            var r = Call(h, caps, ev, idx, 0x00, 0, new[] { (byte)(feature >> 8), (byte)feature });
            return r?[0] ?? 0;
        }

        private static string? Name(SafeFileHandle h, Hid.HidCaps caps, ManualResetEvent ev, byte idx)
        {
            byte f = Feature(h, caps, ev, idx, DeviceName);
            if (f == 0) return null;
            var len = Call(h, caps, ev, idx, f, 0, Array.Empty<byte>());
            if (len is null || len[0] == 0) return null;
            var sb = new System.Text.StringBuilder();
            while (sb.Length < len[0] && sb.Length < 64)
            {
                var part = Call(h, caps, ev, idx, f, 1, new[] { (byte)sb.Length });
                if (part is null) break;
                int before = sb.Length;
                foreach (byte b in part) { if (b == 0 || sb.Length >= len[0]) break; sb.Append((char)b); }
                if (sb.Length == before) break;
            }
            string name = sb.ToString().Trim();
            return name.Length > 0 ? name : null;
        }

        /// <summary>One HID++ 2.0 request; the answer's parameters, or null for an error or no answer in time.</summary>
        private static byte[]? Call(SafeFileHandle h, Hid.HidCaps caps, ManualResetEvent ev, byte idx, byte feature, int function, byte[] args)
        {
            var req = new byte[caps.OutputReportByteLength];
            req[0] = Long; req[1] = idx; req[2] = feature; req[3] = (byte)((function << 4) | SwId);
            Array.Copy(args, 0, req, 4, Math.Min(args.Length, req.Length - 4));
            if (!Hid.Transfer(h, req, write: true, ev, 300)) return null;
            var buf = new byte[Math.Max((int)caps.InputReportByteLength, 20)];
            long deadline = Environment.TickCount64 + 400;
            while (Environment.TickCount64 < deadline)
            {
                Array.Clear(buf);
                if (!Hid.Transfer(h, buf, write: false, ev, (int)Math.Max(1, deadline - Environment.TickCount64))) return null;
                if (buf[0] != Long || buf[1] != idx) continue;               // another device's or app's message
                if (buf[2] == 0xff && buf[3] == feature) return null;        // HID++ 2.0 error for our request
                if (buf[2] == 0x8f) return null;                             // receiver: no such device (HID++ 1.0 error)
                if (buf[2] == feature && buf[3] == req[3]) return buf[4..];
            }
            return null;
        }
    }

    /// <summary>Plain Windows HID access: list interfaces, open one, one write or read with a timeout.</summary>
    private static class Hid
    {
        /// <summary>One overlapped write or read, given up after timeoutMs.</summary>
        internal static unsafe bool Transfer(SafeFileHandle h, byte[] buf, bool write, ManualResetEvent ev, int timeoutMs)
        {
            ev.Reset();
            var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
            fixed (byte* p = buf)
            {
                bool ok = write ? WriteFile(h, p, buf.Length, out _, &ov) : ReadFile(h, p, buf.Length, out _, &ov);
                if (!ok && Marshal.GetLastWin32Error() != ErrorIoPending) return false;
                if (!ev.WaitOne(timeoutMs)) { CancelIoEx(h, &ov); GetOverlappedResult(h, &ov, out _, true); return false; }
                return GetOverlappedResult(h, &ov, out _, false);
            }
        }

        internal static IEnumerable<string> HidPaths()
        {
            HidD_GetHidGuid(out var guid);
            var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) yield break;
            try
            {
                var data = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
                {
                    SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                    if (size <= 0) continue;
                    var mem = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref data, mem, size, out _, IntPtr.Zero)) continue;
                        string? path = Marshal.PtrToStringUni(mem + 4);
                        if (path is not null) yield return path;
                    }
                    finally { Marshal.FreeHGlobal(mem); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
        private const int DigcfPresent = 0x2, DigcfDeviceInterface = 0x10, ErrorIoPending = 997, HidpStatusSuccess = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HidCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool WriteFile(SafeFileHandle h, byte* buf, int len, out int done, NativeOverlapped* ov);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool ReadFile(SafeFileHandle h, byte* buf, int len, out int done, NativeOverlapped* ov);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool GetOverlappedResult(SafeFileHandle h, NativeOverlapped* ov, out int done, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool CancelIoEx(SafeFileHandle h, NativeOverlapped* ov);

        /// <summary>Opens a HID interface for reading and writing (shared with other apps) and reads its report sizes.</summary>
        internal static (SafeFileHandle handle, HidCaps caps)? Open(string path)
        {
            var h = CreateFile(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            if (!HidD_GetPreparsedData(h, out var pre)) { h.Dispose(); return null; }
            try { if (HidP_GetCaps(pre, out var caps) == HidpStatusSuccess) return (h, caps); }
            finally { HidD_FreePreparsedData(pre); }
            h.Dispose();
            return null;
        }
    }
}
