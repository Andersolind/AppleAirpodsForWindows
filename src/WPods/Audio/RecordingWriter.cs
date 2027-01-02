namespace WPods.Audio;

/// <summary>
/// Writes mono 48 kHz mic blocks as a WAV: an optional stage, a gain, then <see cref="SoftLimiter"/> as the mic pipeline
/// does (not for 32-bit float). Nothing is detected or muted. Audio lost in between becomes silence of the same length, so the file
/// keeps its time. The header is brought up to date every second, so a recording cut off by a crash still plays. Takes
/// over the stream and the stage. One caller at a time.
/// </summary>
internal sealed class RecordingWriter : IDisposable
{
    internal const int Rate = WavFormat.Rate;
    // Longer gaps are a new stream (reconnected mic) whose clock says nothing about the time in between.
    internal const int MaxGap = 10 * Rate;
    private const int Frame = 480;

    private readonly Stream _stream;
    private readonly IMicStage? _stage;
    private readonly float _gain;
    private readonly SampleFormat _format;
    private readonly int _size;
    private readonly long _maxSamples;
    private readonly float[] _frame = new float[Frame];
    private readonly byte[] _bytes = new byte[Frame * sizeof(float)];
    private int _filled;
    private long _next = -1;
    private long _headerAt;
    private bool _disposed;

    public RecordingWriter(Stream stream, IMicStage? stage, float gain, SampleFormat format = SampleFormat.Pcm16)
    {
        _format = format;
        _size = WavFormat.BytesPerSample(format);
        // WAV sizes are 32-bit.
        _maxSamples = (uint.MaxValue - WavFormat.HeaderBytes) / _size - MaxGap - Rate;
        _stream = stream;
        _stage = stage;
        _gain = gain;
        WriteHeader();
    }

    /// <summary>Lowest and highest value, and the sum of squares of each 10 ms as written.</summary>
    public Action<float, float, double>? Measured { get; set; }

    /// <summary>Samples in the file.</summary>
    public long Samples { get; private set; }

    /// <summary>The file cannot grow any more (6 to 12 hours).</summary>
    public bool Full => Samples >= _maxSamples;

    /// <param name="samples">A block as decoded.</param>
    /// <param name="position">Its place on the mic stream's clock, in samples.</param>
    public void Write(ReadOnlySpan<float> samples, long position)
    {
        long gap = _next < 0 ? 0 : position - _next;
        if (gap is > 0 and <= MaxGap)
        {
            for (; gap > 0; gap--)
            {
                Add(0f);
            }
        }
        _next = position + samples.Length;
        foreach (float sample in samples)
        {
            // One broken value would stay in the stage's filters for good.
            Add(float.IsFinite(sample) ? sample : 0f);
        }
        if (Samples - _headerAt >= Rate)
        {
            WriteHeader();
            _stream.Flush();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            if (_filled > 0)
            {
                int rest = _filled;
                Array.Clear(_frame, rest, Frame - rest);
                WriteFrame(rest);
            }
            WriteHeader();
        }
        finally
        {
            _stream.Dispose();
            _stage?.Dispose();
        }
    }

    private void Add(float sample)
    {
        _frame[_filled++] = sample;
        if (_filled == Frame)
        {
            WriteFrame(Frame);
        }
    }

    private void WriteFrame(int count)
    {
        _filled = 0;
        _stage?.Process(_frame);
        float low = float.MaxValue;
        float high = float.MinValue;
        double power = 0;
        for (int i = 0; i < count; i++)
        {
            float written = WavFormat.Write(_bytes.AsSpan(i * _size), _format, _frame[i] * _gain);
            low = MathF.Min(low, written);
            high = MathF.Max(high, written);
            power += (double)written * written;
        }
        _stream.Write(_bytes, 0, count * _size);
        Samples += count;
        Measured?.Invoke(low, high, power);
    }

    private void WriteHeader()
    {
        WavFormat.WriteHeader(_stream, _format, Samples);
        _headerAt = Samples;
    }
}
