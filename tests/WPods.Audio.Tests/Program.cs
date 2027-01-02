using WPods.Audio;

// Static in the mic signal: signals like the ones seen in the AirPods' stream, through the real guard and decoder.
const int Rate = 48_000;
const int Au = 360; // 7.5 ms, as the pipeline decodes them
int passed = 0;
int skipped = 0;

Check("Steady static like the AirPods' (-20.3 dBFS) is muted within 0.4 s and stays muted", () =>
{
    float[] x = White(5 * Rate, -20.3, 1);
    (float[] y, List<(int At, GuardEvent Event)> events) = Run(new NoiseGuard(), x);
    Assert(events is [(_, GuardEvent.NoiseStarted)], "one NoiseStarted");
    Assert(events[0].At <= 0.4 * Rate, $"muted at {events[0].At / (double)Rate:0.00} s");
    Assert(Peak(y.AsSpan(events[0].At + 2 * Au)) == 0, "silent after the fade");
});
Check("Static at other levels, and dull static (12 kHz cut-off), is muted", () =>
{
    foreach (double db in new[] { -28.0, -24, -16, -11 })
    {
        Assert(Run(new NoiseGuard(), White(Rate, db, 2)).Events is [(_, GuardEvent.NoiseStarted)], $"{db} dBFS");
    }
    Assert(Run(new NoiseGuard(), LowPass(White(Rate, -18, 3), 12_000)).Events is [(_, GuardEvent.NoiseStarted)], "12 kHz");
});
Check("Audio comes back by itself when the static ends", () =>
{
    float[] x = [.. White(2 * Rate, -20.3, 4), .. Speech(3 * Rate, -30, 5)];
    (float[] y, List<(int At, GuardEvent Event)> events) = Run(new NoiseGuard(), x);
    Assert(events.Count == 2 && events[1].Event == GuardEvent.NoiseEnded, "started, ended");
    Assert(events[1].At < 2.6 * Rate, $"back at {events[1].At / (double)Rate:0.00} s");
    int from = 3 * Rate;
    Assert(x.AsSpan(from).SequenceEqual(y.AsSpan(from)), "then unchanged");
});
Check("Speech, music, tones, hum, quiet rooms and silence pass bit for bit", () =>
{
    foreach ((string name, float[] x) in new (string, float[])[]
    {
        ("speech", Speech(10 * Rate, -30, 6)),
        ("loud speech", Speech(10 * Rate, -14, 7)),
        ("tone", Tone(3 * Rate, 1000, -12)),
        ("chord", Mix(Tone(3 * Rate, 440, -20), Tone(3 * Rate, 554.4, -20), Tone(3 * Rate, 659.3, -20), Tone(3 * Rate, 3520, -30))),
        ("hum", Mix(Tone(3 * Rate, 60, -15), Tone(3 * Rate, 120, -22), White(3 * Rate, -60, 8))),
        ("quiet room", White(3 * Rate, -60, 9)),
        ("fan", White(3 * Rate, -38, 10)),
        ("silence", new float[3 * Rate]),
    })
    {
        (float[] y, List<(int At, GuardEvent Event)> events) = Run(new NoiseGuard(), x);
        Assert(events.Count == 0, $"{name}: no event");
        Assert(x.AsSpan().SequenceEqual(y), $"{name}: unchanged");
    }
});
Check("Speech in a noisy place is not taken for static", () =>
{
    float[] x = Mix(Speech(10 * Rate, -22, 11), White(10 * Rate, -42, 12));
    Assert(Run(new NoiseGuard(), x).Events.Count == 0, "no event");
});
Check("A burst far above full scale, NaN and infinity never get through", () =>
{
    foreach (float bad in new[] { 20.4f /* +26.2 dBFS, as logged */, -1e7f, float.NaN, float.PositiveInfinity })
    {
        float[] x = Speech(2 * Rate, -30, 13);
        x[Rate + 7] = bad;
        (float[] y, List<(int At, GuardEvent Event)> events) = Run(new NoiseGuard(), x);
        Assert(events is [(_, GuardEvent.Corrupt)], "one Corrupt");
        Assert(y.All(v => MathF.Abs(v) <= 1f), "in range");
        int hit = (Rate + 7) / Au * Au;
        Assert(Peak(y.AsSpan(hit, Au + NoiseGuard.HoldSamples)) == 0, "burst and its neighbours silent");
        int back = hit + Au + NoiseGuard.HoldSamples + NoiseGuard.FadeSamples;
        Assert(x.AsSpan(back).SequenceEqual(y.AsSpan(back)), "then unchanged");
    }
});
Check("A stream of bursts counts as static", () =>
{
    var guard = new NoiseGuard();
    float[] x = White(Rate, 10, 14);
    Assert(Run(guard, x).Events.Count(e => e.Event == GuardEvent.NoiseStarted) == 1 && guard.Muted, "muted");
});
Check("Muting and unmuting never click", () =>
{
    // A loud low tone under the static would jump if it were cut.
    float[] x = [.. Mix(White(Rate, -20.3, 15), Tone(Rate, 100, -26)), .. Tone(2 * Rate, 100, -26)];
    (float[] y, List<(int At, GuardEvent Event)> events) = Run(new NoiseGuard(), x);
    Assert(events.Count == 2, "muted and back");
    float natural = MathF.Tau * 100 / Rate * Gain(-26);
    for (int i = (int)(1.05 * Rate); i < y.Length; i++)
    {
        Assert(MathF.Abs(y[i] - y[i - 1]) < natural * 1.5f, $"step at {i}");
    }
});
Check("Turned off (\"Let static through\"), static and bursts pass bit for bit, as in 0.4.7", () =>
{
    var guard = new NoiseGuard { Enabled = false };
    float[] x = [.. White(3 * Rate, -20.3, 20), .. White(Rate, 10, 21), .. Speech(Rate, -30, 22)];
    (float[] y, List<(int At, GuardEvent Event)> events) = Run(guard, x);
    Assert(events.Count == 0 && !guard.Muted, "nothing detected");
    Assert(x.AsSpan().SequenceEqual(y), "unchanged");
});
Check("Turned off while muted, static is heard again after a short fade; turned back on, it is muted again", () =>
{
    var guard = new NoiseGuard();
    float[] x = White(Rate, -20.3, 23);
    Run(guard, x);
    Assert(guard.Muted, "muted");
    guard.Enabled = false;
    float[] y = Run(guard, x).Output;
    Assert(!guard.Muted && MathF.Abs(y[0]) < 0.01f, "fades in");
    Assert(x.AsSpan(NoiseGuard.FadeSamples).SequenceEqual(y.AsSpan(NoiseGuard.FadeSamples)), "then unchanged");
    guard.Enabled = true;
    Assert(Run(guard, x).Events is [(_, GuardEvent.NoiseStarted)], "muted again");
});
Check("Reset starts clean", () =>
{
    var guard = new NoiseGuard();
    Run(guard, White(Rate, -20.3, 16));
    Assert(guard.Muted, "muted");
    guard.Reset();
    float[] x = Speech(Rate, -30, 17);
    Assert(!guard.Muted && x.AsSpan().SequenceEqual(Run(guard, x).Output), "unchanged");
});
Check("Recovery: new decoder at once, then restarts at growing intervals, none once it is clean", () =>
{
    var recovery = new NoiseRecovery();
    var steps = new List<(long At, RecoveryStep Step)>();
    for (long now = 0; now <= 200_000; now += 100)
    {
        if (recovery.Next(true, now) is var step and not RecoveryStep.None)
        {
            steps.Add((now, step));
        }
    }
    Assert(steps[0] == (0, RecoveryStep.ResetDecoder), "decoder first");
    Assert(steps.Skip(1).All(s => s.Step == RecoveryStep.RestartStream), "then restarts");
    Assert(steps.Select(s => s.At).SequenceEqual([0, 1500, 9500, 39_500, 99_500, 159_500]), string.Join(",", steps));
    Assert(recovery.Next(false, 200_100) == RecoveryStep.None, "clean");
    Assert(recovery.Next(true, 200_200) == RecoveryStep.ResetDecoder, "starts over");
});
Check("Damaged packets through the real AAC decoder never reach the output as a burst", () =>
{
    FfmpegDecoder decoder;
    try
    {
        decoder = FfmpegDecoder.StereoMic();
    }
    catch (DllNotFoundException)
    {
        throw new SkipException("FFmpeg not built");
    }
    using (decoder)
    {
        var guard = new NoiseGuard();
        var random = new Random(18);
        var pcm = new float[4096];
        var unit = new byte[120];
        float before = 0;
        float after = 0;
        int rejected = 0;
        for (int i = 0; i < 4000; i++)
        {
            random.NextBytes(unit);
            int count = decoder.Decode(unit, pcm);
            if (count <= 0)
            {
                if (++rejected % 8 == 0)
                {
                    decoder.Flush();
                }
                continue;
            }
            before = MathF.Max(before, Peak(pcm.AsSpan(0, count)));
            guard.Process(pcm.AsSpan(0, count));
            after = MathF.Max(after, Peak(pcm.AsSpan(0, count)));
        }
        Assert(before > 100, "the decoder does produce bursts (else this test proves nothing)");
        Assert(after <= NoiseGuard.CorruptPeak, $"after the guard: {after}");
    }
});
Check("Analyzer: a tone reads its level at its frequency, and a full-scale sine 0 dBFS", () =>
{
    foreach ((double hz, double db) in new[] { (1000.0, -20.0), (150.0, -6.0), (12_000.0, -40.0), (20_000.0, 0.0) })
    {
        SpectrumAnalyzer a = Analyze(Tone(SpectrumAnalyzer.FftSize, hz, db));
        Assert(Math.Abs(a.StrongestHz - hz) <= Rate / (double)SpectrumAnalyzer.FftSize, $"{hz} Hz read {a.StrongestHz}");
        Assert(Math.Abs(a.Levels.Max() - db) < 1.5, $"{db} dBFS read {a.Levels.Max()}");
        Assert(Math.Abs(a.RmsDb - (db - 3.01)) < 0.3, $"rms {a.RmsDb}");
        int band = Array.IndexOf(a.Levels, a.Levels.Max());
        Assert(SpectrumAnalyzer.Edge(band) <= hz + 24 && SpectrumAnalyzer.Edge(band + 1) >= hz - 24, "band");
    }
});
Check("Analyzer: silence, NaN and bursts give finite readings", () =>
{
    SpectrumAnalyzer silent = Analyze(new float[SpectrumAnalyzer.FftSize]);
    Assert(silent.StrongestHz == 0 && silent.Levels.All(v => v == SpectrumAnalyzer.FloorDb), "silence");
    float[] bad = White(SpectrumAnalyzer.FftSize, -20, 19);
    bad[5] = float.NaN;
    bad[6] = 1e20f;
    bad[7] = float.NegativeInfinity;
    SpectrumAnalyzer a = Analyze(bad);
    Assert(a.Levels.All(float.IsFinite) && float.IsFinite(a.RmsDb) && float.IsFinite(a.PeakDb), "finite");
});
Check("Analyzer: about 23 readings a second, whatever the block size", () =>
{
    foreach (int block in new[] { 1, 360, 480, 5000 })
    {
        var a = new SpectrumAnalyzer();
        int readings = 0;
        for (int sent = 0; sent < Rate; sent += block)
        {
            ReadOnlySpan<float> rest = new float[Math.Min(block, Rate - sent)];
            while (!rest.IsEmpty)
            {
                readings += a.Push(ref rest) ? 1 : 0;
            }
        }
        Assert(readings == Rate / SpectrumAnalyzer.FftSize, $"{readings} at {block}");
    }
});

Check("Recording: static and speech are written as they came, in a valid WAV", () =>
{
    float[] x = [.. Speech(Rate, -30, 30), .. White(Rate, -20.3, 31)];
    (byte[] wav, short[] pcm) = Record(w => Feed(w, x, 1000), null, 1f);
    Assert(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) && wav.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8), "header");
    Assert(BitConverter.ToUInt32(wav, 4) == wav.Length - 8 && BitConverter.ToUInt32(wav, 40) == wav.Length - 44, "sizes");
    Assert(BitConverter.ToUInt16(wav, 22) == 1 && BitConverter.ToUInt32(wav, 24) == Rate && BitConverter.ToUInt16(wav, 34) == 16, "format");
    Assert(pcm.SequenceEqual(x.Select(SoftLimiter.ToPcm16)), "samples");
});
Check("Recording: lost audio becomes silence of the same length; a new stream simply continues", () =>
{
    float[] x = Tone(Au * 10, 1000, -12);
    short[] pcm = Record(w =>
    {
        w.Write(x, 0);
        w.Write(x, x.Length + 1440);
        w.Write(x, 1_000_000_000);
        w.Write(x, 5);
    }, null, 1f).Pcm;
    Assert(pcm.Length == 4 * x.Length + 1440, $"{pcm.Length} samples");
    Assert(pcm.AsSpan(x.Length, 1440).IndexOfAnyExcept((short)0) < 0, "silent gap");
    Assert(pcm[^1] == SoftLimiter.ToPcm16(x[^1]), "tail kept");
});
Check("Recording: gain and stage apply; bursts, NaN and infinity stay in range", () =>
{
    float[] x = [0.1f, float.NaN, float.PositiveInfinity, 20.4f, -1e7f, 0.1f];
    short[] pcm = Record(w => w.Write(x, 0), new Halve(), 4f).Pcm;
    Assert(pcm[0] == SoftLimiter.ToPcm16(0.2f) && pcm[1] == 0 && pcm[2] == 0 && pcm[5] == pcm[0], "values");
    Assert(pcm[3] > 32_000 && pcm[4] < -32_000, "limited");
});
Check("Recording: a file cut off by a crash still plays up to the last second", () =>
{
    var stream = new MemoryStream();
    var writer = new RecordingWriter(stream, null, 1f);
    Feed(writer, White(5 * Rate, -20.3, 32), 0);
    byte[] cut = stream.ToArray();
    uint data = BitConverter.ToUInt32(cut, 40);
    Assert(data >= 4 * Rate * 2 && data <= cut.Length - 44, $"{data} bytes");
});
Check("Studio: 16-bit, 24-bit and 32-bit float files read back with their own precision", () =>
{
    float[] x = [.. Speech(Rate, -30, 40), 0.5f, -0.5f];
    foreach ((SampleFormat format, double error) in new[] { (SampleFormat.Pcm16, 1 / 20_000.0), (SampleFormat.Pcm24, 1 / 4_000_000.0), (SampleFormat.Float32, 0) })
    {
        using WavReader wav = Wav(x, format);
        var y = new float[x.Length];
        Assert(wav.Format == format && wav.Samples == x.Length && wav.Read(0, y) == x.Length, $"{format} length");
        for (int i = 0; i < x.Length; i++)
        {
            Assert(Math.Abs(x[i] - y[i]) <= error, $"{format} at {i}");
        }
    }
    using WavReader loud = Wav([3f, -3f], SampleFormat.Float32);
    var z = new float[2];
    loud.Read(0, z);
    Assert(z[0] == 3f && z[1] == -3f, "float keeps levels above full scale");
});
Check("Studio: other files are refused, and a header promising too much is not believed", () =>
{
    Assert(WavReader.Open(new MemoryStream(new byte[500])) is null, "zeros");
    Assert(WavReader.Open(new MemoryStream([1, 2, 3])) is null, "short");
    byte[] cut = WavBytes(new float[1000], SampleFormat.Pcm16)[..^200];
    Assert(WavReader.Open(new MemoryStream(cut))!.Samples == 900, "cut file");
});
Check("Studio: peak, RMS, loudness, noise floor, clipping and DC of known signals", () =>
{
    // BS.1770: a 997 Hz sine at 0 dBFS in one channel is -3.01 LUFS.
    using WavReader tone = Wav(Tone(5 * Rate, 997, -20), SampleFormat.Float32);
    RecordingAnalysis a = RecordingAnalysis.Of(tone);
    Assert(Math.Abs(a.PeakDb + 20) < 0.01 && Math.Abs(a.RmsDb + 23.01) < 0.01, $"{a.PeakDb} {a.RmsDb}");
    Assert(a.Lufs is { } lufs && Math.Abs(lufs + 23.01) < 0.05, $"{a.Lufs} LUFS");
    Assert(a.Clipped == 0 && MathF.Abs(a.DcPercent) < 0.01f, "clean");
    using WavReader gated = Wav([.. Tone(5 * Rate, 997, -20), .. new float[20 * Rate]], SampleFormat.Float32);
    a = RecordingAnalysis.Of(gated);
    Assert(a.Lufs is { } g && Math.Abs(g + 23.01) < 0.2, $"silence is gated: {a.Lufs}");
    Assert(a.NoiseFloorDb == RecordingAnalysis.FloorDb, "floor");
    using WavReader noise = Wav(White(3 * Rate, -60, 41), SampleFormat.Float32);
    Assert(Math.Abs(RecordingAnalysis.Of(noise).NoiseFloorDb + 60) < 1, "noise floor");
    using WavReader bad = Wav([1f, -1f, 0.5f, 0.5f], SampleFormat.Float32);
    a = RecordingAnalysis.Of(bad);
    Assert(a.Clipped == 2 && Math.Abs(a.DcPercent - 25) < 0.01, $"clipped {a.Clipped}, dc {a.DcPercent}");
    using WavReader empty = Wav([], SampleFormat.Pcm16);
    a = RecordingAnalysis.Of(empty);
    Assert(a.Lufs is null && a.PeakDb == RecordingAnalysis.FloorDb, "empty");
});
Check("Studio: the waveform shows a single-sample click at every zoom, and exact samples up close", () =>
{
    var x = new float[30 * Rate + 77];
    x[1_000_003] = 0.75f;
    using WavReader wav = Wav(x, SampleFormat.Float32);
    RecordingAnalysis a = RecordingAnalysis.Of(wav);
    foreach ((long from, long to) in new[] { (0L, (long)x.Length), (900_000, 1_100_000), (1_000_000, 1_000_010), (1_000_003, 1_000_004) })
    {
        short[] c = a.Columns(wav, from, to, 300);
        Assert(c.Max() == RecordingAnalysis.ToShort(0.75f), $"{from}..{to}");
    }
    Assert(a.Columns(wav, x.Length - 5, x.Length, 300).All(v => v == 0), "end");
});
Check("Studio: a clip is the same samples, bit for bit, in the same format", () =>
{
    float[] x = White(Rate, -12, 42);
    foreach (SampleFormat format in Enum.GetValues<SampleFormat>())
    {
        using WavReader wav = Wav(x, format);
        var target = new MemoryStream();
        wav.CopyRange(1000, 31_000, target);
        using WavReader clip = WavReader.Open(new MemoryStream(target.ToArray()))!;
        var whole = new float[30_000];
        var part = new float[30_000];
        wav.Read(1000, whole);
        Assert(clip.Samples == 30_000 && clip.Format == format && clip.Read(0, part) == 30_000 && whole.AsSpan().SequenceEqual(part), $"{format}");
    }
});

Console.WriteLine($"{passed} audio tests passed, {skipped} skipped.");

void Check(string name, Action test)
{
    try
    {
        test();
    }
    catch (SkipException e)
    {
        skipped++;
        Console.WriteLine($"SKIP {name}: {e.Message}");
        return;
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"FAIL {name}: {e.Message}");
        Environment.Exit(1);
    }
    passed++;
    Console.WriteLine($"PASS {name}");
}

static void Assert(bool ok, string what)
{
    if (!ok)
    {
        throw new InvalidOperationException(what);
    }
}

// Through the guard in decoder-sized blocks; At = the samples seen when the event came.
static (float[] Output, List<(int At, GuardEvent Event)> Events) Run(NoiseGuard guard, float[] input)
{
    var output = (float[])input.Clone();
    var events = new List<(int, GuardEvent)>();
    for (int at = 0; at < output.Length; at += Au)
    {
        int count = Math.Min(Au, output.Length - at);
        GuardEvent e = guard.Process(output.AsSpan(at, count));
        if (e != GuardEvent.None)
        {
            events.Add((at + count, e));
        }
    }
    return (output, events);
}

static SpectrumAnalyzer Analyze(float[] x)
{
    var a = new SpectrumAnalyzer();
    ReadOnlySpan<float> rest = x;
    Assert(a.Push(ref rest), "a reading");
    return a;
}

static void Feed(RecordingWriter writer, float[] x, long position)
{
    for (int at = 0; at < x.Length; at += Au)
    {
        writer.Write(x.AsSpan(at, Math.Min(Au, x.Length - at)), position + at);
    }
}

static (byte[] Wav, short[] Pcm) Record(Action<RecordingWriter> feed, IMicStage? stage, float gain)
{
    var stream = new MemoryStream();
    using (var writer = new RecordingWriter(stream, stage, gain))
    {
        feed(writer);
    }
    byte[] wav = stream.ToArray();
    return (wav, System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(44)).ToArray());
}

static byte[] WavBytes(float[] x, SampleFormat format)
{
    var stream = new MemoryStream();
    using (var writer = new RecordingWriter(stream, null, 1f, format))
    {
        writer.Write(x, 0);
    }
    return stream.ToArray();
}

static WavReader Wav(float[] x, SampleFormat format) => WavReader.Open(new MemoryStream(WavBytes(x, format)))!;

static float Gain(double db) => (float)Math.Pow(10, db / 20);

static float Peak(ReadOnlySpan<float> x)
{
    float peak = 0;
    foreach (float v in x)
    {
        peak = MathF.Max(peak, MathF.Abs(v));
    }
    return peak;
}

// Gaussian, like the AirPods' static (peaks ~15 dB above its RMS over a minute).
static float[] White(int count, double rmsDb, int seed)
{
    var random = new Random(seed);
    float gain = Gain(rmsDb);
    var x = new float[count];
    for (int i = 0; i < count; i++)
    {
        x[i] = gain * (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));
    }
    return x;
}

static float[] Tone(int count, double hz, double peakDb)
{
    var x = new float[count];
    for (int i = 0; i < count; i++)
    {
        x[i] = Gain(peakDb) * (float)Math.Sin(2 * Math.PI * hz * i / Rate);
    }
    return x;
}

static float[] Mix(params float[][] parts) => [.. Enumerable.Range(0, parts[0].Length).Select(i => parts.Sum(p => p[i]))];

static float[] LowPass(float[] x, double hz)
{
    // Two one-pole stages.
    float a = (float)(1 - Math.Exp(-2 * Math.PI * hz / Rate));
    float s = 0;
    float t = 0;
    return [.. x.Select(v => t += a * ((s += a * (v - s)) - t))];
}

// Speech-like: voiced syllables with moving pitch and formant-shaped harmonics, hissing consonants, pauses.
static float[] Speech(int count, double rmsDb, int seed)
{
    var random = new Random(seed);
    var x = new float[count];
    int at = 0;
    while (at < count)
    {
        int length = Rate * random.Next(60, 260) / 1000;
        int kind = random.Next(10);
        double pitch = 90 + random.NextDouble() * 140;
        double f1 = 300 + random.NextDouble() * 500;
        double f2 = 900 + random.NextDouble() * 1400;
        double phase = 0;
        float last = 0;
        for (int i = 0; i < length && at + i < count; i++)
        {
            double envelope = Math.Sin(Math.PI * i / length);
            if (kind < 6)
            {
                phase += 2 * Math.PI * pitch * (1 + 0.1 * i / length) / Rate;
                double v = 0;
                for (int h = 1; h <= 30; h++)
                {
                    double f = h * pitch;
                    v += Math.Sin(h * phase) * (1 / (1 + Math.Pow((f - f1) / 120, 2)) + 0.5 / (1 + Math.Pow((f - f2) / 200, 2)) + 0.01);
                }
                x[at + i] = (float)(v * envelope);
            }
            else if (kind < 8)
            {
                float n = (float)(random.NextDouble() * 2 - 1);
                x[at + i] = (float)((n - last) * 0.3 * envelope);
                last = n;
            }
        }
        at += length;
    }
    double rms = Math.Sqrt(x.Sum(v => (double)v * v) / count);
    float gain = (float)(Gain(rmsDb) / rms);
    return [.. x.Select(v => Math.Clamp(v * gain, -1f, 1f))];
}

internal sealed class Halve : IMicStage
{
    public void Process(Span<float> frame)
    {
        foreach (ref float sample in frame)
        {
            sample /= 2;
        }
    }
}

internal sealed class SkipException(string message) : Exception(message);
