using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using WPods.Core;

namespace WPods.Audio;

public enum RecordingState
{
    Off,

    /// <summary>Waiting for the first sound from the AirPods.</summary>
    Starting,
    On,
}

/// <param name="Columns">Lowest and highest value of each 10 ms since the last one, +-32767 = full scale.</param>
/// <param name="Clipped">10 ms parts that reached -0.1 dBFS, since the start.</param>
internal sealed record RecordingLevels(short[] Columns, float RmsDb, float PeakDb, int Clipped);

/// <param name="File">The file being written, or the last one saved; null before the first.</param>
/// <param name="Failed">The last recording ended with an error, or without any sound.</param>
internal sealed record RecordingStatus(RecordingState State, int Seconds, string? File, bool Failed);

/// <summary>
/// Records the AirPods' mic into a WAV file in Music\WPods, as decoded: before the static guard, whatever mic mode is
/// set. "0.4.7 sound" adds what Wide Spectrum did there by default (strongest noise suppression), raw leaves it out;
/// both get the pipeline's gain. What apps and the Mixer get does not change. The mic streams meanwhile, and the stream
/// is not restarted because of static. Start and Stop are for the UI thread.
/// </summary>
internal sealed class MicRecorder : IDisposable
{
    // About 30 s of blocks: a disk that stalls longer loses audio, which the file shows as silence.
    private const int QueueBlocks = 4000;
    private const int ExitWaitMs = 3000;

    private readonly record struct Block(float[] Samples, int Count, long Position);

    private readonly MicPipeline _mic;
    private volatile BlockingCollection<Block>? _queue;
    private Thread? _thread;
    private volatile RecordingStatus _status = new(RecordingState.Off, 0, null, false);

    public MicRecorder(MicPipeline mic)
    {
        _mic = mic;
        mic.Decoded += OnDecoded;
    }

    /// <summary>State changes and once a second while recording; raised on the UI or the recorder's thread.</summary>
    public event Action? Changed;

    /// <summary>20 a second while recording, on the recorder's thread.</summary>
    public event Action<RecordingLevels>? Levels;

    public RecordingStatus Status => _status;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "WPods");

    public void Start(bool raw, SampleFormat format)
    {
        if (_queue is not null)
        {
            return;
        }
        // The one before may still be closing its file.
        _thread?.Join(ExitWaitMs);
        RecordingWriter writer;
        string path;
        try
        {
            Directory.CreateDirectory(Folder);
            path = NewPath();
            var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
            try
            {
                writer = new RecordingWriter(file, raw ? null : WebRtcApm.NoiseSuppressor(3), MicPipeline.MakeUpGain, format);
                Measure(writer);
            }
            catch
            {
                file.Dispose();
                File.Delete(path);
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or InvalidOperationException)
        {
            Log.Error("record", "recording not started", e);
            Set(_status with { State = RecordingState.Off, Seconds = 0, Failed = true });
            return;
        }
        Log.Info("record", $"start, {(raw ? "raw" : "0.4.7 sound")}, {format}");
        string? last = _status.File;
        var queue = new BlockingCollection<Block>(QueueBlocks);
        Set(new RecordingStatus(RecordingState.Starting, 0, path, false));
        _thread = new Thread(() => Run(queue, writer, path, last)) { IsBackground = true, Name = "recorder" };
        _thread.Start();
        _queue = queue;
        _mic.SetRecording(true);
    }

    /// <summary>Saves the file in the background; <see cref="Changed"/> follows.</summary>
    public void Stop()
    {
        if (_queue is not { } queue)
        {
            return;
        }
        _queue = null;
        _mic.SetRecording(false);
        queue.CompleteAdding();
    }

    public void Dispose()
    {
        Stop();
        _thread?.Join(ExitWaitMs);
        _mic.Decoded -= OnDecoded;
    }

    private static string NewPath()
    {
        string name = "AirPods " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        string path = Path.Combine(Folder, name + ".wav");
        for (int i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(Folder, $"{name} ({i}).wav");
        }
        return path;
    }

    // Mic thread: never waits for the disk.
    private void OnDecoded(ReadOnlySpan<float> samples, long position)
    {
        if (_queue is not { } queue)
        {
            return;
        }
        float[] copy = ArrayPool<float>.Shared.Rent(samples.Length);
        samples.CopyTo(copy);
        try
        {
            if (queue.TryAdd(new Block(copy, samples.Length, position)))
            {
                return;
            }
        }
        catch (InvalidOperationException)
        {
            // Stopped just now.
        }
        ArrayPool<float>.Shared.Return(copy);
    }

    private void Measure(RecordingWriter writer)
    {
        const int Group = 5;
        const float Clip = 0.98855f;
        var columns = new short[2 * Group];
        int filled = 0;
        int clipped = 0;
        float peak = 0;
        double power = 0;
        writer.Measured = (low, high, sum) =>
        {
            columns[2 * filled] = RecordingAnalysis.ToShort(low);
            columns[2 * filled + 1] = RecordingAnalysis.ToShort(high);
            float top = MathF.Max(-low, high);
            clipped += top >= Clip ? 1 : 0;
            peak = MathF.Max(peak, top);
            power += sum;
            if (++filled < Group)
            {
                return;
            }
            Levels?.Invoke(new RecordingLevels((short[])columns.Clone(), RecordingAnalysis.Db(power / (Group * 480)),
                RecordingAnalysis.Db((double)peak * peak), clipped));
            filled = 0;
            peak = 0;
            power = 0;
        };
    }

    private void Run(BlockingCollection<Block> queue, RecordingWriter writer, string path, string? last)
    {
        bool failed = false;
        int shown = -1;
        try
        {
            using (writer)
            {
                foreach (Block block in queue.GetConsumingEnumerable())
                {
                    if (!failed && !writer.Full)
                    {
                        try
                        {
                            writer.Write(block.Samples.AsSpan(0, block.Count), block.Position);
                        }
                        catch (IOException e)
                        {
                            // Disk full: keep what is there. The queue is emptied until Stop.
                            Log.Error("record", "write failed", e);
                            failed = true;
                        }
                    }
                    ArrayPool<float>.Shared.Return(block.Samples);
                    int seconds = (int)(writer.Samples / RecordingWriter.Rate);
                    if (seconds != shown)
                    {
                        shown = seconds;
                        Set(new RecordingStatus(RecordingState.On, seconds, path, failed));
                    }
                    if ((failed || writer.Full) && _queue == queue)
                    {
                        _queue = null;
                        _mic.SetRecording(false);
                        queue.CompleteAdding();
                    }
                }
            }
        }
        catch (IOException e)
        {
            Log.Error("record", "file not closed properly", e);
            failed = true;
        }
        long samples = writer.Samples;
        if (samples == 0)
        {
            // The AirPods sent nothing: no empty file is left behind.
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn("record", $"empty file not deleted: {e.Message}");
            }
            path = last!;
            failed = true;
        }
        Log.Info("record", $"stopped, {samples / (double)RecordingWriter.Rate:0.0} s{(failed ? ", failed" : "")}");
        Set(new RecordingStatus(RecordingState.Off, (int)(samples / RecordingWriter.Rate), path, failed));
    }

    private void Set(RecordingStatus status)
    {
        _status = status;
        Changed?.Invoke();
    }
}
