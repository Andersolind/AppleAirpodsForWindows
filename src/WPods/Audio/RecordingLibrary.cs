using WPods.Core;

namespace WPods.Audio;

internal sealed record RecordingFile(string Name, long Samples, SampleFormat Format, long Bytes, DateTime Saved);

/// <summary>
/// The recordings in <see cref="MicRecorder.Folder"/>, for the studio page. Files are named by bare name, so the page
/// reaches nothing outside that folder. Any thread; one file's measurements are kept.
/// </summary>
internal sealed class RecordingLibrary
{
    /// <summary>The most samples one <see cref="Audio"/> call returns: 2 s.</summary>
    public const int MaxAudio = 2 * WavFormat.Rate;
    private const int MaxColumns = 4096;

    private readonly Lock _lock = new();
    private (string Name, DateTime Written, RecordingAnalysis Analysis)? _last;

    /// <param name="skip">The path being recorded right now.</param>
    public static List<RecordingFile> List(string? skip)
    {
        var files = new List<RecordingFile>();
        var folder = new DirectoryInfo(MicRecorder.Folder);
        if (!folder.Exists)
        {
            return files;
        }
        foreach (FileInfo file in folder.EnumerateFiles("*.wav"))
        {
            if (file.FullName.Equals(skip, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                using WavReader? wav = Open(file.Name);
                if (wav is not null)
                {
                    files.Add(new RecordingFile(file.Name, wav.Samples, wav.Format, file.Length, file.LastWriteTime));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn("record", $"a recording could not be read: {e.Message}");
            }
        }
        files.Sort((a, b) => b.Saved.CompareTo(a.Saved));
        return files;
    }

    /// <summary>The full path, or null for anything but a plain .wav name of an existing recording.</summary>
    public static string? PathOf(string? name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string path = Path.Combine(MicRecorder.Folder, name);
        return File.Exists(path) ? path : null;
    }

    public (RecordingFile File, RecordingAnalysis Analysis)? Inspect(string name)
    {
        using WavReader? wav = Open(name);
        if (wav is null)
        {
            return null;
        }
        var file = new FileInfo(PathOf(name)!);
        return (new RecordingFile(name, wav.Samples, wav.Format, file.Length, file.LastWriteTime), Analyze(name, wav));
    }

    public short[]? Columns(string name, long from, long to, int columns)
    {
        using WavReader? wav = Open(name);
        if (wav is null || from < 0 || to > wav.Samples || to <= from || columns is < 1 or > MaxColumns)
        {
            return null;
        }
        return Analyze(name, wav).Columns(wav, from, to, columns);
    }

    /// <summary>16-bit samples for playback.</summary>
    public static short[]? Audio(string name, long from, int count)
    {
        using WavReader? wav = Open(name);
        if (wav is null || from < 0 || count is < 1 or > MaxAudio)
        {
            return null;
        }
        var samples = new float[count];
        int read = wav.Read(from, samples);
        var pcm = new short[read];
        for (int i = 0; i < read; i++)
        {
            pcm[i] = RecordingAnalysis.ToShort(samples[i]);
        }
        return pcm;
    }

    /// <summary>Saves a part as its own file next to the original; returns its name.</summary>
    public static string? SaveClip(string name, long from, long to)
    {
        using WavReader? wav = Open(name);
        if (wav is null || from < 0 || to > wav.Samples || to <= from)
        {
            return null;
        }
        string stem = Path.GetFileNameWithoutExtension(name) + " clip";
        for (int i = 1; ; i++)
        {
            string clip = $"{stem} {i}.wav";
            string path = Path.Combine(MicRecorder.Folder, clip);
            if (File.Exists(path))
            {
                continue;
            }
            using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            wav.CopyRange(from, to, target);
            return clip;
        }
    }

    private static WavReader? Open(string name) =>
        PathOf(name) is { } path ? WavReader.Open(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) : null;

    private RecordingAnalysis Analyze(string name, WavReader wav)
    {
        DateTime written = File.GetLastWriteTimeUtc(PathOf(name)!);
        lock (_lock)
        {
            if (_last is { } last && last.Name == name && last.Written == written)
            {
                return last.Analysis;
            }
            RecordingAnalysis analysis = RecordingAnalysis.Of(wav);
            _last = (name, written, analysis);
            return analysis;
        }
    }
}
