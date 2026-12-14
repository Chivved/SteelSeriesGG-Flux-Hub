using System.Runtime.InteropServices;

namespace Ambient;

/// <summary>
/// Watches the Windows master volume and mute of the default playback device (what the keyboard's
/// volume wheel changes). Polled once per frame: a read is a few microseconds. The device is
/// re-checked every 2 s, so switching speakers/headphones is picked up without counting as a change.
/// </summary>
public sealed class VolumeWatcher
{
    private const int DeviceCheckMs = 2000;
    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _endpoint;
    private string? _deviceId;
    private long _nextDeviceCheck;
    private bool _primed;

    public int Level { get; private set; }       // 0..100, as Windows shows it
    public bool Muted { get; private set; }
    public long ChangedAt { get; private set; } = long.MinValue / 2; // clock ms of the last change

    public void Poll(long nowMs)
    {
        try
        {
            if (nowMs >= _nextDeviceCheck)   // also while there is no device: not 20 lookups a second
            {
                _nextDeviceCheck = nowMs + DeviceCheckMs;
                Acquire();
            }
            if (_endpoint is null) return;

            Marshal.ThrowExceptionForHR(_endpoint.GetMasterVolumeLevelScalar(out float v));
            Marshal.ThrowExceptionForHR(_endpoint.GetMute(out bool muted));
            int level = (int)Math.Round(v * 100);
            if (_primed && (level != Level || muted != Muted)) ChangedAt = nowMs;
            Level = level;
            Muted = muted;
            _primed = true;
        }
        catch
        {
            // Device unplugged or audio service restarting: try again at the next device check.
            _endpoint = null;
            _deviceId = null;
        }
    }

    private void Acquire()
    {
        _enumerator ??= CoreAudio.CreateEnumerator();
        if (CoreAudio.DefaultDevice(_enumerator) is not var (device, id))
        {
            _endpoint = null;
            _deviceId = null;
            return;
        }
        if (id == _deviceId && _endpoint is not null) return;
        _endpoint = CoreAudio.Activate<IAudioEndpointVolume>(device);
        _deviceId = id;
        _primed = false; // a new device's volume isn't a change the user made
    }
}
