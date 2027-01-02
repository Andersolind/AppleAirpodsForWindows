using WPods.Audio.Dsp;

namespace WPods.Audio;

/// <summary>What <see cref="NoiseGuard.Process"/> found in a block.</summary>
internal enum GuardEvent
{
    None,

    /// <summary>The block was impossible for a microphone (not finite, or far above full scale) and is now silence.</summary>
    Corrupt,

    /// <summary>The stream turned into static: muted from here on.</summary>
    NoiseStarted,

    /// <summary>The static ended: audio fades back in.</summary>
    NoiseEnded,
}

/// <summary>
/// Keeps decoder static out of the mic signal. When an AirPod is taken out or the active bud changes, the AirPods' mic
/// stream sometimes decodes to bursts far above full scale, or to loud white noise (seen at -20.3 dBFS RMS, steady to
/// 0.1 dB) that lasts until they reconnect. Bursts are silenced with a short hold. Static is recognised by being loud,
/// spectrally flat and steady at once, for <see cref="WindowsToMute"/> windows in a row; speech, music, rooms and hum
/// miss at least one of the three. Gain changes are ramped, so muting never clicks. Mono 48 kHz, in place, no latency.
/// Loud real broadband noise right at the mic (a shower, a hair dryer) can look the same and is muted too.
/// One caller at a time.
/// </summary>
internal sealed class NoiseGuard
{
    internal const float CorruptPeak = 2f; // +6 dBFS; real AirPods audio stays near or below full scale
    internal const int HoldSamples = 1920; // 40 ms muted after a corrupt block: its neighbours are damaged too
    internal const int FadeSamples = 480; // 10 ms
    internal const int WindowSamples = 7680; // 160 ms
    internal const int WindowsToMute = 2;
    internal const int WindowsToUnmute = 2;
    private const int SliceSamples = 960; // 20 ms
    private const float NoiseFloorDb = -34f; // RMS of the measured band alone, so loud hum with faint hiss is no static
    private const float MaxSpreadDb = 3f;
    private const float MinFlatness = 0.5f;
    private const float LowHz = 500f;
    private const float HighHz = 10_000f;
    private const int FftSize = 1024;
    private const int Hop = FftSize / 2;
    // This many corrupt blocks close together are a broken stream, not one damaged packet.
    private const float CorruptRun = 10f;
    private const float CorruptForget = 0.05f;

    private readonly RealFft _fft = new(FftSize);
    private readonly float[] _hann = new float[FftSize];
    private readonly float[] _window = new float[WindowSamples];
    private readonly float[] _frame = new float[FftSize];
    private readonly float[] _spectrum = new float[FftSize + 2];
    private readonly double[] _power;
    private readonly int _firstBin = (int)MathF.Ceiling(LowHz * FftSize / 48_000f);
    private readonly int _lastBin = (int)(HighHz * FftSize / 48_000f);
    private int _filled;
    private int _noisy;
    private int _clean;
    private int _hold;
    private float _corrupt;
    private float _gain = 1f;
    private volatile bool _enabled = true;

    public NoiseGuard()
    {
        _power = new double[_lastBin + 1];
        for (int i = 0; i < FftSize; i++)
        {
            _hann[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / FftSize);
        }
    }

    /// <summary>The stream is static and muted.</summary>
    public bool Muted { get; private set; }

    /// <summary>
    /// Off: samples pass untouched, static and bursts included, and nothing is detected. Turned off while muted, the
    /// audio fades in. Any thread.
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>Forgets everything (a new stream).</summary>
    public void Reset()
    {
        _filled = _noisy = _clean = _hold = 0;
        _corrupt = 0f;
        _gain = 1f;
        Muted = false;
    }

    public GuardEvent Process(Span<float> samples)
    {
        if (!_enabled)
        {
            _filled = _noisy = _clean = _hold = 0;
            _corrupt = 0f;
            Muted = false;
            Fade(samples);
            return GuardEvent.None;
        }
        if (IsCorrupt(samples))
        {
            samples.Clear();
            _gain = 0f;
            _hold = HoldSamples;
            _filled = 0;
            _clean = 0;
            _corrupt = MathF.Min(_corrupt + 1f, 2 * CorruptRun);
            if (!Muted && _corrupt >= CorruptRun)
            {
                Muted = true;
                return GuardEvent.NoiseStarted;
            }
            return GuardEvent.Corrupt;
        }
        _corrupt = MathF.Max(_corrupt - CorruptForget, 0f);
        GuardEvent result = Watch(samples);
        Fade(samples);
        return result;
    }

    internal static bool IsCorrupt(ReadOnlySpan<float> samples)
    {
        foreach (float sample in samples)
        {
            // False for NaN too.
            if (!(MathF.Abs(sample) <= CorruptPeak))
            {
                return true;
            }
        }
        return false;
    }

    private GuardEvent Watch(ReadOnlySpan<float> samples)
    {
        GuardEvent result = GuardEvent.None;
        while (!samples.IsEmpty)
        {
            int count = Math.Min(samples.Length, WindowSamples - _filled);
            samples[..count].CopyTo(_window.AsSpan(_filled));
            _filled += count;
            samples = samples[count..];
            if (_filled < WindowSamples)
            {
                break;
            }
            _filled = 0;
            bool noise = IsNoise(_window);
            _noisy = noise ? _noisy + 1 : 0;
            _clean = noise ? 0 : _clean + 1;
            if (!Muted && _noisy >= WindowsToMute)
            {
                Muted = true;
                result = GuardEvent.NoiseStarted;
            }
            else if (Muted && _clean >= WindowsToUnmute)
            {
                Muted = false;
                result = GuardEvent.NoiseEnded;
            }
        }
        return result;
    }

    // Loud, steady and flat.
    private bool IsNoise(ReadOnlySpan<float> window)
    {
        float quietest = float.MaxValue;
        float loudest = float.MinValue;
        for (int at = 0; at < WindowSamples; at += SliceSamples)
        {
            double sum = 0;
            foreach (float sample in window.Slice(at, SliceSamples))
            {
                sum += sample * sample;
            }
            float db = 10f * MathF.Log10((float)(sum / SliceSamples) + 1e-12f);
            quietest = MathF.Min(quietest, db);
            loudest = MathF.Max(loudest, db);
        }
        if (loudest - quietest > MaxSpreadDb)
        {
            return false;
        }
        (double flatness, double levelDb) = Band(window);
        return levelDb >= NoiseFloorDb && flatness >= MinFlatness;
    }

    // LowHz..HighHz: geometric over arithmetic mean of the averaged power spectrum (1 for white noise, near 0 for voices
    // and tones), and the band's RMS level.
    private (double Flatness, double LevelDb) Band(ReadOnlySpan<float> window)
    {
        Array.Clear(_power);
        int frames = 0;
        for (int at = 0; at + FftSize <= WindowSamples; at += Hop)
        {
            for (int i = 0; i < FftSize; i++)
            {
                _frame[i] = window[at + i] * _hann[i];
            }
            frames++;
            _fft.Forward(_frame, _spectrum);
            for (int k = _firstBin; k <= _lastBin; k++)
            {
                float re = _spectrum[2 * k];
                float im = _spectrum[2 * k + 1];
                _power[k] += re * re + im * im;
            }
        }
        double logs = 0;
        double sum = 0;
        int bins = _lastBin - _firstBin + 1;
        for (int k = _firstBin; k <= _lastBin; k++)
        {
            double power = _power[k] + 1e-20;
            logs += Math.Log(power);
            sum += power;
        }
        // One-sided; 3/8 is the mean square of the Hann window.
        double meanSquare = 2 * sum / (frames * (double)FftSize * FftSize * 0.375);
        return (Math.Exp(logs / bins) / (sum / bins), 10 * Math.Log10(meanSquare));
    }

    private void Fade(Span<float> samples)
    {
        if (!Muted && _hold == 0 && _gain == 1f)
        {
            return;
        }
        foreach (ref float sample in samples)
        {
            float target = Muted || _hold > 0 ? 0f : 1f;
            if (_hold > 0)
            {
                _hold--;
            }
            _gain = Math.Clamp(target, _gain - 1f / FadeSamples, _gain + 1f / FadeSamples);
            sample *= _gain;
        }
    }
}
