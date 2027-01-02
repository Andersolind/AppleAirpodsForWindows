using WPods.Core;

namespace WPods.Audio;

/// <summary>What the spectrum page shows.</summary>
public enum SpectrumSource
{
    None,

    /// <summary>The AirPods' mic as decoded.</summary>
    Mic,

    /// <summary>The same after the mic mode and enhancement.</summary>
    Processed,

    /// <summary>What Windows plays in the attached pair.</summary>
    Playback,
}

/// <summary><paramref name="Bands"/>: one byte per band, 0 = -100 dBFS or less, 200 = 0 dBFS (half dB steps).</summary>
internal sealed record SpectrumReading(SpectrumSource Source, byte[] Bands, float RmsDb, float PeakDb, float StrongestHz, bool Static);

/// <summary>
/// Live readings for the spectrum page, only while it shows. A mic source makes the AirPods' mic stream meanwhile;
/// playback is read by loopback on an own thread. Readings are numbers only: no audio is kept.
/// </summary>
internal sealed class SpectrumMonitor : IDisposable
{
    private const uint ReadTimeoutMs = 100;
    private const int ReopenMs = 1000;

    private readonly MicPipeline _mic;
    private readonly ConnectionManager _connections;
    // Mic thread for the mic sources.
    private readonly SpectrumAnalyzer _analyzer = new();
    private readonly float[] _floats = new float[MicPipeline.PcmCapacity];
    // UI thread.
    private SpectrumSource _wanted;
    private bool _paused;
    private CancellationTokenSource? _playback;
    private volatile SpectrumSource _source;

    public SpectrumMonitor(MicPipeline mic, ConnectionManager connections)
    {
        _mic = mic;
        _connections = connections;
        mic.Decoded += OnDecoded;
        mic.Written += OnWritten;
    }

    /// <summary>About 23 a second; raised on the mic thread or the playback thread, must not block.</summary>
    public event Action<SpectrumReading>? Reading;

    /// <summary>What runs now: None while paused.</summary>
    public SpectrumSource Source => _source;

    /// <summary>UI thread.</summary>
    public void Show(SpectrumSource source)
    {
        _wanted = source;
        Apply();
    }

    /// <summary>The window is hidden or minimized (UI thread).</summary>
    public void Pause(bool paused)
    {
        _paused = paused;
        Apply();
    }

    public void Dispose()
    {
        Show(SpectrumSource.None);
        _mic.Decoded -= OnDecoded;
        _mic.Written -= OnWritten;
    }

    private void Apply()
    {
        SpectrumSource source = _paused ? SpectrumSource.None : _wanted;
        if (source == _source)
        {
            return;
        }
        Log.Info("spectrum", $"{_source} -> {source}");
        _source = source;
        _playback?.Cancel();
        _playback = null;
        _mic.SetMonitor(source is SpectrumSource.Mic or SpectrumSource.Processed);
        if (source == SpectrumSource.Playback)
        {
            var stop = new CancellationTokenSource();
            _playback = stop;
            new Thread(() => RunPlayback(stop.Token)) { IsBackground = true, Name = "spectrum" }.Start();
        }
    }

    private void OnDecoded(ReadOnlySpan<float> samples, long position)
    {
        if (_source == SpectrumSource.Mic)
        {
            Push(_analyzer, samples, SpectrumSource.Mic, _mic.StaticMuted);
        }
    }

    private void OnWritten(ReadOnlySpan<short> pcm, long position)
    {
        if (_source != SpectrumSource.Processed)
        {
            return;
        }
        for (int i = 0; i < pcm.Length; i++)
        {
            _floats[i] = pcm[i] / 32768f;
        }
        Push(_analyzer, _floats.AsSpan(0, pcm.Length), SpectrumSource.Processed, _mic.StaticMuted);
    }

    private void Push(SpectrumAnalyzer analyzer, ReadOnlySpan<float> samples, SpectrumSource source, bool isStatic)
    {
        while (!samples.IsEmpty)
        {
            if (!analyzer.Push(ref samples))
            {
                continue;
            }
            var bands = new byte[SpectrumAnalyzer.Bands];
            for (int b = 0; b < bands.Length; b++)
            {
                bands[b] = (byte)Math.Clamp((analyzer.Levels[b] - SpectrumAnalyzer.FloorDb) * 2f, 0f, 255f);
            }
            Reading?.Invoke(new SpectrumReading(source, bands, analyzer.RmsDb, analyzer.PeakDb, analyzer.StrongestHz, isStatic));
        }
    }

    // Opens the attached pair's loopback, and again when the pair or its output changes.
    private unsafe void RunPlayback(CancellationToken stop)
    {
        var analyzer = new SpectrumAnalyzer();
        float* pcm = stackalloc float[2048];
        while (!stop.IsCancellationRequested)
        {
            ulong address = _connections.Session?.Address ?? 0;
            if (address == 0 || Native.wpn_loopback_open(address, out nint capture, out _) < 0)
            {
                stop.WaitHandle.WaitOne(ReopenMs);
                continue;
            }
            analyzer.Reset();
            while (!stop.IsCancellationRequested && _connections.Session?.Address == address)
            {
                int read = Native.wpn_loopback_read(capture, pcm, 2048, ReadTimeoutMs);
                if (read < 0)
                {
                    stop.WaitHandle.WaitOne(ReopenMs);
                    break;
                }
                Push(analyzer, new ReadOnlySpan<float>(pcm, read), SpectrumSource.Playback, false);
            }
            Native.wpn_loopback_close(capture);
        }
    }
}
