using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// Records what the PC plays, through the loopback of Windows (WASAPI), because ffmpeg cannot.
///
/// It writes its own file beside the chunks, so whatever goes wrong here costs the sound and never
/// the take. It follows the default playback device: when headphones are plugged in or pulled out,
/// it goes on with the new one, and there is silence in between.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class SystemSoundRecorder : IDisposable
{
    private static readonly TimeSpan ReadInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan DeviceCheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>Sound arrives a few milliseconds after it was played; only what is older counts as silence.</summary>
    private static readonly TimeSpan ArrivalMargin = TimeSpan.FromMilliseconds(200);

    // One reading of both clocks at the start: later corrections of the system time must not move the sound.
    private readonly DateTimeOffset _clockZero = DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(0);

    private readonly string _path;
    private readonly Func<DateTimeOffset?> _pictureStart;
    private readonly ManualResetEventSlim _stop = new();
    private readonly TaskCompletionSource _ready = new();
    private readonly Thread _thread;
    private string? _warning;

    /// <param name="path">The raw sound file to write.</param>
    /// <param name="pictureStart">When the first frame of the video was captured; null while unknown.</param>
    public SystemSoundRecorder(string path, Func<DateTimeOffset?> pictureStart)
    {
        _path = path;
        _pictureStart = pictureStart;
        _thread = new Thread(Run) { IsBackground = true, Name = "Clapper system sound", Priority = ThreadPriority.AboveNormal };
    }

    private DateTimeOffset Now => _clockZero + Stopwatch.GetElapsedTime(0);

    /// <summary>Starts listening. Throws a readable message when this PC has nothing to listen to.</summary>
    public void Start()
    {
        _thread.Start();
        _ready.Task.GetAwaiter().GetResult();
    }

    /// <summary>Stops and closes the file. Returns what is missing from the sound, or null when all is well.</summary>
    public string? Stop()
    {
        _stop.Set();
        if (_thread.IsAlive)
        {
            _thread.Join();
        }

        return _warning;
    }

    /// <summary>Throws a readable message when there is no playback device to listen to.</summary>
    public static void Check() => Loopback.Open().Dispose();

    private void Run()
    {
        Loopback? device = null;
        try
        {
            using var file = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
            device = Loopback.Open();
            _ready.SetResult();
            Listen(new SoundTrackWriter(file), ref device);
        }
        catch (Exception ex)
        {
            // An exception that leaves a thread ends the program, and with it the recording.
            if (!_ready.TrySetException(ex))
            {
                _warning = $"The sound of this PC is incomplete: {ex.Message}";
            }
        }
        finally
        {
            device?.Dispose();
        }
    }

    private void Listen(SoundTrackWriter track, ref Loopback? device)
    {
        var nextCheck = Now + DeviceCheckInterval;
        DateTimeOffset? lostAt = null;
        bool isLast;
        do
        {
            isLast = _stop.Wait(ReadInterval);
            if (track.Start is null && _pictureStart() is { } start)
            {
                track.StartAt(start);
            }

            var isCheckDue = Now >= nextCheck;
            if (device is not null && (!device.TryRead(track, _clockZero) || (isCheckDue && device.IsReplaced())))
            {
                device.Dispose();
                device = null;
                lostAt = Now;
                isCheckDue = true; // the new device is usually there already
            }

            if (device is null && isCheckDue && !isLast)
            {
                device = Loopback.TryOpen();
            }

            if (isCheckDue)
            {
                nextCheck = Now + DeviceCheckInterval;
            }

            track.FillTo(Now - ArrivalMargin);
        }
        while (!isLast);

        if (device is null && lostAt is { } lost)
        {
            var at = TimeSpan.FromSeconds(Math.Max(0, (lost - (track.Start ?? lost)).TotalSeconds));
            _warning = $"The playback device went away, so the sound of this PC is missing from {at.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)} on.";
        }
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    /// <summary>An open loopback stream of the default playback device.</summary>
    private sealed class Loopback : IDisposable
    {
        private const int Render = 0;
        private const int Console = 0;
        private const int InProcessServer = 1;
        private const int Shared = 0;
        private const long BufferDuration = 10_000_000; // one second, in units of 100 ns: a busy PC may keep us waiting

        // Loopback, and let Windows convert whatever the device uses to the one format written here.
        private const uint StreamFlags = 0x0002_0000 | 0x8000_0000 | 0x0800_0000;
        private const uint PacketIsSilent = 0x2;
        private const uint PacketTimeIsWrong = 0x4;
        private const int NotFound = unchecked((int)0x80070490);

        private readonly IMMDeviceEnumerator _devices;
        private readonly string _id;
        private readonly IAudioClient _client;
        private readonly IAudioCaptureClient _capture;
        private byte[] _buffer = [];

        private Loopback(IMMDeviceEnumerator devices, string id, IAudioClient client, IAudioCaptureClient capture)
        {
            _devices = devices;
            _id = id;
            _client = client;
            _capture = capture;
        }

        public static Loopback? TryOpen()
        {
            try
            {
                return Open();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        public static Loopback Open()
        {
            try
            {
                var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                var found = devices.GetDefaultAudioEndpoint(Render, Console, out var device);
                if (found == NotFound)
                {
                    throw new InvalidOperationException(
                        "This PC has no playback device, so there is no sound to record. Connect speakers or headphones, or record without the sound of this PC.");
                }

                Marshal.ThrowExceptionForHR(found);
                Marshal.ThrowExceptionForHR(device.GetId(out var id));

                var clientId = typeof(IAudioClient).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref clientId, InProcessServer, 0, out var activated));
                var client = (IAudioClient)activated;
                var format = new WaveFormat
                {
                    Tag = 1, // PCM
                    Channels = SoundTrackWriter.Channels,
                    SampleRate = SoundTrackWriter.SampleRate,
                    BytesPerSecond = SoundTrackWriter.SampleRate * SoundTrackWriter.BytesPerFrame,
                    BytesPerFrame = SoundTrackWriter.BytesPerFrame,
                    BitsPerSample = 16,
                };
                Marshal.ThrowExceptionForHR(client.Initialize(Shared, StreamFlags, BufferDuration, 0, ref format, 0));

                var captureId = typeof(IAudioCaptureClient).GUID;
                Marshal.ThrowExceptionForHR(client.GetService(ref captureId, out var capture));
                Marshal.ThrowExceptionForHR(client.Start());
                return new Loopback(devices, id, client, (IAudioCaptureClient)capture);
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                // Anything Windows reports here means the same to the user; the code is for the bug report.
                throw new InvalidOperationException(
                    $"The sound of this PC cannot be recorded (0x{ex.HResult:X8}: {ex.Message.Trim()}). Another playback device may work, or record without it.", ex);
            }
        }

        /// <summary>Moves everything that was played since the last call to the track. False when the device is gone.</summary>
        public bool TryRead(SoundTrackWriter track, DateTimeOffset clockZero)
        {
            while (true)
            {
                if (_capture.GetNextPacketSize(out var waiting) < 0)
                {
                    return false;
                }

                if (waiting == 0)
                {
                    return true;
                }

                if (_capture.GetBuffer(out var data, out var frames, out var flags, out _, out var playedAt) < 0)
                {
                    return false;
                }

                var bytes = (int)frames * SoundTrackWriter.BytesPerFrame;
                if (_buffer.Length < bytes)
                {
                    _buffer = new byte[bytes];
                }

                if ((flags & PacketIsSilent) != 0)
                {
                    Array.Clear(_buffer, 0, bytes);
                }
                else
                {
                    Marshal.Copy(data, _buffer, 0, bytes);
                }

                if (_capture.ReleaseBuffer(frames) < 0)
                {
                    return false;
                }

                var sinceZero = (flags & PacketTimeIsWrong) != 0
                    ? Stopwatch.GetElapsedTime(0) - TimeSpan.FromSeconds((double)frames / SoundTrackWriter.SampleRate)
                    : TimeSpan.FromTicks((long)playedAt);
                track.Write(clockZero + sinceZero, _buffer.AsSpan(0, bytes));
            }
        }

        /// <summary>True when Windows now plays on another device.</summary>
        public bool IsReplaced() =>
            _devices.GetDefaultAudioEndpoint(Render, Console, out var device) >= 0
            && device.GetId(out var id) >= 0
            && id != _id;

        public void Dispose()
        {
            _client.Stop();
            Marshal.FinalReleaseComObject(_capture);
            Marshal.FinalReleaseComObject(_client);
            Marshal.FinalReleaseComObject(_devices);
        }
    }

    // Only the methods up to the last one needed are declared; COM finds methods by position.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints();

        [PreserveSig]
        int GetDefaultAudioEndpoint(int direction, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        void OpenPropertyStore();

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, uint flags, long bufferDuration, long period, ref WaveFormat format, nint session);

        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        void Reset();
        void SetEventHandle();

        [PreserveSig]
        int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out nint data, out uint frames, out uint flags, out ulong devicePosition, out ulong clockPosition);

        [PreserveSig]
        int ReleaseBuffer(uint frames);

        [PreserveSig]
        int GetNextPacketSize(out uint frames);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public int SampleRate;
        public int BytesPerSecond;
        public ushort BytesPerFrame;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }
}
