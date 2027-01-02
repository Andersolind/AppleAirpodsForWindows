namespace WPods.Audio;

/// <summary>
/// Measurements of a whole recording, and its outline for drawing. Levels are dBFS (-120 for silence); loudness is
/// integrated LUFS after ITU-R BS.1770 (K-weighting, gates at -70 LUFS and 10 LU below the average), null when nothing
/// passes the gate.
/// </summary>
internal sealed class RecordingAnalysis
{
    public const float FloorDb = -120f;
    /// <summary>Samples per entry of the outline.</summary>
    internal const int Step = 480;
    // -0.1 dBFS.
    private const float ClipLevel = 0.98855f;
    private const int StepsPerHop = 10; // 100 ms
    private const int HopsPerBlock = 4; // 400 ms
    private const double AbsoluteGate = -70;

    private readonly float[] _min;
    private readonly float[] _max;

    private RecordingAnalysis(float[] min, float[] max)
    {
        _min = min;
        _max = max;
    }

    public float PeakDb { get; private init; }

    public float RmsDb { get; private init; }

    public float? Lufs { get; private init; }

    /// <summary>The level the quietest tenth of the recording stays below (10 ms RMS).</summary>
    public float NoiseFloorDb { get; private init; }

    /// <summary>Samples at or above -0.1 dBFS.</summary>
    public long Clipped { get; private init; }

    /// <summary>Mean value, in percent of full scale.</summary>
    public float DcPercent { get; private init; }

    public static RecordingAnalysis Of(WavReader wav)
    {
        int steps = (int)((wav.Samples + Step - 1) / Step);
        var min = new float[steps];
        var max = new float[steps];
        var powers = new float[steps];
        var hops = new List<double>();
        var buffer = new float[Step * 100];
        double sum = 0;
        double dc = 0;
        float peak = 0;
        long clipped = 0;
        double hop = 0;
        int inHop = 0;
        var shelf = new Biquad(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585);
        var highPass = new Biquad(1, -2, 1, -1.99004745483398, 0.99007225036621);
        int step = 0;
        for (long at = 0; at < wav.Samples;)
        {
            int count = wav.Read(at, buffer);
            at += count;
            for (int start = 0; start < count; start += Step, step++)
            {
                ReadOnlySpan<float> part = buffer.AsSpan(start, Math.Min(Step, count - start));
                float low = float.MaxValue;
                float high = float.MinValue;
                double power = 0;
                foreach (float sample in part)
                {
                    low = MathF.Min(low, sample);
                    high = MathF.Max(high, sample);
                    power += (double)sample * sample;
                    dc += sample;
                    if (MathF.Abs(sample) >= ClipLevel)
                    {
                        clipped++;
                    }
                    double weighted = highPass.Next(shelf.Next(sample));
                    hop += weighted * weighted;
                }
                min[step] = low;
                max[step] = high;
                powers[step] = (float)(power / part.Length);
                sum += power;
                peak = MathF.Max(peak, MathF.Max(-low, high));
                if (++inHop == StepsPerHop)
                {
                    hops.Add(hop / (StepsPerHop * Step));
                    hop = 0;
                    inHop = 0;
                }
            }
        }
        Array.Sort(powers);
        long samples = Math.Max(wav.Samples, 1);
        return new RecordingAnalysis(min, max)
        {
            PeakDb = Db((double)peak * peak),
            RmsDb = Db(sum / samples),
            Lufs = Loudness(hops),
            NoiseFloorDb = steps == 0 ? FloorDb : Db(powers[steps / 10]),
            Clipped = clipped,
            DcPercent = (float)(100 * dc / samples),
        };
    }

    /// <summary>
    /// Lowest and highest value per column over samples <paramref name="from"/> to <paramref name="to"/>, as pairs of
    /// 16-bit values (+-32767 = full scale). Exact when zoomed in, from the outline when zoomed out.
    /// </summary>
    public short[] Columns(WavReader wav, long from, long to, int columns)
    {
        var result = new short[columns * 2];
        double width = (to - from) / (double)columns;
        bool exact = width < 2 * Step;
        float[] samples = [];
        if (exact)
        {
            samples = new float[to - from];
            wav.Read(from, samples);
        }
        for (int c = 0; c < columns; c++)
        {
            long first = from + (long)(c * width);
            // At least one sample; neighbours share their edge, so the line never breaks.
            long last = Math.Min(Math.Max(from + (long)((c + 1) * width), first), to - 1);
            float low = float.MaxValue;
            float high = float.MinValue;
            if (exact)
            {
                foreach (float sample in samples.AsSpan((int)(first - from), (int)(last - first) + 1))
                {
                    low = MathF.Min(low, sample);
                    high = MathF.Max(high, sample);
                }
            }
            else
            {
                for (long s = first / Step; s <= last / Step; s++)
                {
                    low = MathF.Min(low, _min[s]);
                    high = MathF.Max(high, _max[s]);
                }
            }
            result[2 * c] = ToShort(low);
            result[2 * c + 1] = ToShort(high);
        }
        return result;
    }

    internal static short ToShort(float sample) => (short)(Math.Clamp(sample, -1f, 1f) * 32767f);

    internal static float Db(double power) => MathF.Max((float)(10 * Math.Log10(power + 1e-30)), FloorDb);

    private static float? Loudness(List<double> hops)
    {
        var blocks = new List<double>();
        for (int i = 0; i + HopsPerBlock <= hops.Count; i++)
        {
            double mean = 0;
            for (int h = 0; h < HopsPerBlock; h++)
            {
                mean += hops[i + h] / HopsPerBlock;
            }
            if (Lkfs(mean) >= AbsoluteGate)
            {
                blocks.Add(mean);
            }
        }
        if (blocks.Count == 0)
        {
            return null;
        }
        double gate = Lkfs(blocks.Average()) - 10;
        return (float)Lkfs(blocks.Where(b => Lkfs(b) >= gate).Average());
    }

    private static double Lkfs(double meanSquare) => -0.691 + 10 * Math.Log10(meanSquare + 1e-30);

    private struct Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _z1;
        private double _z2;

        public double Next(double x)
        {
            double y = b0 * x + _z1;
            _z1 = b1 * x - a1 * y + _z2;
            _z2 = b2 * x - a2 * y;
            return y;
        }
    }
}
