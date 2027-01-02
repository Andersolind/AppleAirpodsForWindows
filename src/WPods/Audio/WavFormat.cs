using System.Buffers.Binary;

namespace WPods.Audio;

public enum SampleFormat
{
    Pcm16,
    Pcm24,

    /// <summary>Not limited: levels above full scale are kept.</summary>
    Float32,
}

/// <summary>The mono 48 kHz WAV files WPods records: header and sample conversion.</summary>
internal static class WavFormat
{
    public const int Rate = 48_000;
    public const int HeaderBytes = 44;
    private const float Scale24 = 8_388_607f;

    public static int BytesPerSample(SampleFormat format) => format switch
    {
        SampleFormat.Pcm16 => 2,
        SampleFormat.Pcm24 => 3,
        _ => 4,
    };

    /// <summary>Writes the header at the start and leaves the stream behind the last sample.</summary>
    public static void WriteHeader(Stream stream, SampleFormat format, long samples)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        int size = BytesPerSample(format);
        uint data = (uint)(samples * size);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], HeaderBytes - 8 + data);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], (ushort)(format == SampleFormat.Float32 ? 3 : 1));
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], 1); // mono
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], Rate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)(Rate * size));
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)size);
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], (ushort)(size * 8));
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], data);
        stream.Position = 0;
        stream.Write(header);
        stream.Position = HeaderBytes + data;
    }

    /// <summary>The sample as it will read back from the file.</summary>
    public static float Write(Span<byte> target, SampleFormat format, float sample)
    {
        switch (format)
        {
            case SampleFormat.Pcm16:
                short pcm = SoftLimiter.ToPcm16(sample);
                BinaryPrimitives.WriteInt16LittleEndian(target, pcm);
                return pcm / 32768f;
            case SampleFormat.Pcm24:
                int wide = (int)MathF.Round(SoftLimiter.Limit(sample) * Scale24);
                target[0] = (byte)wide;
                target[1] = (byte)(wide >> 8);
                target[2] = (byte)(wide >> 16);
                return wide / 8_388_608f;
            default:
                BinaryPrimitives.WriteSingleLittleEndian(target, sample);
                return sample;
        }
    }

    public static float Read(ReadOnlySpan<byte> source, SampleFormat format) => format switch
    {
        SampleFormat.Pcm16 => BinaryPrimitives.ReadInt16LittleEndian(source) / 32768f,
        SampleFormat.Pcm24 => (source[0] | source[1] << 8 | (sbyte)source[2] << 16) / 8_388_608f,
        _ => BinaryPrimitives.ReadSingleLittleEndian(source),
    };
}

/// <summary>Reads a WAV file in one of <see cref="WavFormat"/>'s formats; any other file is refused. One caller at a time.</summary>
internal sealed class WavReader : IDisposable
{
    private readonly Stream _stream;
    private readonly int _size;
    private byte[] _bytes = [];

    private WavReader(Stream stream, SampleFormat format, long samples)
    {
        _stream = stream;
        Format = format;
        _size = WavFormat.BytesPerSample(format);
        Samples = samples;
    }

    public SampleFormat Format { get; }

    public long Samples { get; }

    /// <summary>Takes over the stream; null (and the stream closed) for a file WPods did not make.</summary>
    public static WavReader? Open(Stream stream)
    {
        Span<byte> h = stackalloc byte[WavFormat.HeaderBytes];
        SampleFormat? format = null;
        if (stream.ReadAtLeast(h, h.Length, throwOnEndOfStream: false) == h.Length
            && h[..4].SequenceEqual("RIFF"u8) && h[8..16].SequenceEqual("WAVEfmt "u8) && h[36..40].SequenceEqual("data"u8)
            && BinaryPrimitives.ReadUInt32LittleEndian(h[16..]) == 16
            && BinaryPrimitives.ReadUInt16LittleEndian(h[22..]) == 1
            && BinaryPrimitives.ReadUInt32LittleEndian(h[24..]) == WavFormat.Rate)
        {
            format = (BinaryPrimitives.ReadUInt16LittleEndian(h[20..]), BinaryPrimitives.ReadUInt16LittleEndian(h[34..])) switch
            {
                (1, 16) => SampleFormat.Pcm16,
                (1, 24) => SampleFormat.Pcm24,
                (3, 32) => SampleFormat.Float32,
                _ => null,
            };
        }
        if (format is not { } known)
        {
            stream.Dispose();
            return null;
        }
        // A file cut off by a crash: what is really there counts.
        long bytes = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(h[40..]), stream.Length - WavFormat.HeaderBytes);
        return new WavReader(stream, known, bytes / WavFormat.BytesPerSample(known));
    }

    /// <summary>Samples from <paramref name="from"/> on; returns how many there were.</summary>
    public int Read(long from, Span<float> target)
    {
        int count = (int)Math.Clamp(Samples - from, 0, target.Length);
        if (from < 0 || count == 0)
        {
            return 0;
        }
        if (_bytes.Length < count * _size)
        {
            _bytes = new byte[count * _size];
        }
        _stream.Position = WavFormat.HeaderBytes + from * _size;
        _stream.ReadExactly(_bytes, 0, count * _size);
        for (int i = 0; i < count; i++)
        {
            target[i] = WavFormat.Read(_bytes.AsSpan(i * _size), Format);
        }
        return count;
    }

    /// <summary>Writes samples <paramref name="from"/> to <paramref name="to"/> as a file of the same format, bit for bit.</summary>
    public void CopyRange(long from, long to, Stream target)
    {
        WavFormat.WriteHeader(target, Format, to - from);
        target.Position = WavFormat.HeaderBytes;
        _stream.Position = WavFormat.HeaderBytes + from * _size;
        byte[] buffer = new byte[1 << 16];
        for (long left = (to - from) * _size; left > 0;)
        {
            int read = _stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0)
            {
                throw new EndOfStreamException();
            }
            target.Write(buffer, 0, read);
            left -= read;
        }
    }

    public void Dispose() => _stream.Dispose();
}
