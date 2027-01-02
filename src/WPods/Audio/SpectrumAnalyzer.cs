using WPods.Audio.Dsp;

namespace WPods.Audio;

/// <summary>
/// Live readings of a mono 48 kHz signal, about 23 a second: <see cref="Bands"/> logarithmic bands from
/// <see cref="LowHz"/> to <see cref="HighHz"/>, RMS, peak and the strongest frequency. A full-scale sine reads 0 dBFS
/// in its band. One caller at a time.
/// </summary>
internal sealed class SpectrumAnalyzer
{
    public const int Bands = 96;
    public const float LowHz = 50f;
    public const float HighHz = 24_000f;
    public const float FloorDb = -100f;
    internal const int FftSize = 2048;

    private const float SampleRate = 48_000f;

    private readonly RealFft _fft = new(FftSize);
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _input = new float[FftSize];
    private readonly float[] _frame = new float[FftSize];
    private readonly float[] _spectrum = new float[FftSize + 2];
    private readonly (int First, int Last)[] _bins = new (int, int)[Bands];
    private int _filled;

    public SpectrumAnalyzer()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / FftSize);
        }
        for (int b = 0; b < Bands; b++)
        {
            // Narrow low bands share their nearest bin.
            int first = Math.Max((int)MathF.Round(Edge(b) * FftSize / SampleRate), 1);
            int last = (int)MathF.Round(Edge(b + 1) * FftSize / SampleRate) - 1;
            _bins[b] = (first, Math.Clamp(last, first, FftSize / 2));
        }
    }

    /// <summary>dBFS per band, lowest first.</summary>
    public float[] Levels { get; } = new float[Bands];

    public float RmsDb { get; private set; } = FloorDb;

    public float PeakDb { get; private set; } = FloorDb;

    /// <summary>The strongest frequency, 0 when there is only silence.</summary>
    public float StrongestHz { get; private set; }

    /// <summary>Lower edge of band <paramref name="band"/> (<see cref="Bands"/>: the upper edge of the last).</summary>
    public static float Edge(int band) => LowHz * MathF.Pow(HighHz / LowHz, band / (float)Bands);

    public void Reset() => _filled = 0;

    /// <summary>Takes samples up to the next reading; true when there is one. Call again with the rest.</summary>
    public bool Push(ref ReadOnlySpan<float> samples)
    {
        int count = Math.Min(samples.Length, FftSize - _filled);
        samples[..count].CopyTo(_input.AsSpan(_filled));
        samples = samples[count..];
        _filled += count;
        if (_filled < FftSize)
        {
            return false;
        }
        _filled = 0;
        Analyze();
        return true;
    }

    private void Analyze()
    {
        double sum = 0;
        float peak = 0;
        for (int i = 0; i < FftSize; i++)
        {
            float sample = float.IsFinite(_input[i]) ? Math.Clamp(_input[i], -1000f, 1000f) : 0f;
            sum += sample * sample;
            peak = MathF.Max(peak, MathF.Abs(sample));
            _frame[i] = sample * _window[i];
        }
        RmsDb = Db(sum / FftSize);
        PeakDb = Db((double)peak * peak);
        _fft.Forward(_frame, _spectrum);
        // Hann halves the amplitude and a real sine splits it over two bins: 4 / N.
        const double scale = 16.0 / ((double)FftSize * FftSize);
        double strongest = 0;
        int strongestBin = 0;
        for (int b = 0; b < Bands; b++)
        {
            double power = 0;
            for (int k = _bins[b].First; k <= _bins[b].Last; k++)
            {
                double re = _spectrum[2 * k];
                double im = _spectrum[2 * k + 1];
                double bin = (re * re + im * im) * scale;
                power = Math.Max(power, bin);
                if (bin > strongest)
                {
                    strongest = bin;
                    strongestBin = k;
                }
            }
            Levels[b] = Db(power);
        }
        StrongestHz = Db(strongest) > FloorDb ? strongestBin * SampleRate / FftSize : 0f;
    }

    private static float Db(double power) => MathF.Max((float)(10 * Math.Log10(power + 1e-20)), FloorDb);
}
