using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Teleprompt;

public sealed record MicDevice(int Index, string Name);

/// <summary>Microphone enumeration and capture (16 kHz mono PCM, converted by Windows).</summary>
public static class Microphones
{
    public static readonly WaveFormat SpeechFormat = new(16000, 16, 1);

    public static List<MicDevice> List()
    {
        // WaveIn names are cut to 31 characters; use the full Core Audio names where they match.
        var fullNames = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                fullNames.Add(d.FriendlyName);
        }
        catch { /* fall back to short names */ }

        var list = new List<MicDevice>();
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            string shortName = WaveInEvent.GetCapabilities(i).ProductName;
            string name = fullNames.FirstOrDefault(f => f.StartsWith(shortName, StringComparison.Ordinal)) ?? shortName;
            list.Add(new MicDevice(i, name));
        }
        return list;
    }

    /// <summary>Current device index for a saved mic name, or null if it's not plugged in.</summary>
    public static int? Find(string name) => List().FirstOrDefault(d => d.Name == name)?.Index;

    /// <summary>The Core Audio endpoint for a saved mic name (null = Windows default mic).</summary>
    public static MMDevice? Endpoint(string? name)
    {
        try
        {
            var enumerator = new MMDeviceEnumerator();
            return name is null
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.FriendlyName == name);
        }
        catch { return null; }
    }

    /// <summary>
    /// Current input level (0..1) as Windows measures it. Reads the device's own meter instead of opening
    /// another recording, so it never disturbs the speech engine. Reads 0 while nothing is recording.
    /// </summary>
    public static double Level(MMDevice? device)
    {
        try { return device?.AudioMeterInformation.MasterPeakValue ?? 0; }
        catch { return 0; }
    }

    /// <summary>Starts capturing. deviceIndex -1 = Windows default mic.</summary>
    public static WaveInEvent Capture(int deviceIndex, Action<byte[], int> onData)
    {
        var wave = new WaveInEvent { DeviceNumber = deviceIndex, WaveFormat = SpeechFormat, BufferMilliseconds = 50 };
        wave.DataAvailable += (_, e) => onData(e.Buffer, e.BytesRecorded);
        wave.StartRecording();
        return wave;
    }

    /// <summary>Peak level 0..1 of a 16-bit PCM buffer.</summary>
    public static double Peak(byte[] buffer, int count)
    {
        int max = 0;
        for (int i = 0; i + 1 < count; i += 2)
            max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(buffer, i)));
        return max / 32768.0;
    }
}

/// <summary>
/// Live audio handed to the offline speech engine. The engine reads on its own thread and treats a
/// 0-byte read as end of input, so Read blocks until audio arrives or the pipe is completed.
/// </summary>
public sealed class AudioPipeStream : Stream
{
    readonly Queue<byte> _buffer = new();
    readonly object _lock = new();
    bool _completed;

    public void Append(byte[] data, int count)
    {
        lock (_lock)
        {
            if (_completed) return;
            for (int i = 0; i < count; i++) _buffer.Enqueue(data[i]);
            // Never let more than ~5 s pile up if the engine stalls.
            while (_buffer.Count > 16000 * 2 * 5) _buffer.Dequeue();
            Monitor.PulseAll(_lock);
        }
    }

    public void Complete()
    {
        lock (_lock) { _completed = true; Monitor.PulseAll(_lock); }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            // The engine treats a short read as end-of-stream, so wait until the full request is available.
            while (_buffer.Count < count && !_completed) Monitor.Wait(_lock);
            int n = Math.Min(count, _buffer.Count);
            for (int i = 0; i < n; i++) buffer[offset + i] = _buffer.Dequeue();
            return n;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => -1;
    public override long Position { get => 0; set { } }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => 0;
    public override void SetLength(long value) { }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
