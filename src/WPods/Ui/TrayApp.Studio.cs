using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using WPods.Audio;
using WPods.Core;

namespace WPods.Ui;

// The studio page: recordings are read off the UI thread, and answered by name, so a late answer does no harm.
internal sealed partial class TrayApp
{
    private readonly RecordingLibrary _library = new();
    private volatile bool _studioOpen;

    private async void OnStudioMessage(PageMessage m)
    {
        string name = m.Name ?? "";
        long[] range = m.Value.ValueKind == JsonValueKind.Array && m.Value.EnumerateArray().All(v => v.TryGetInt64(out _))
            ? [.. m.Value.EnumerateArray().Select(v => v.GetInt64())] : [];
        try
        {
            switch (m.Type)
            {
                case "listRecordings":
                    await SendRecordingsAsync();
                    break;
                case "openRecording":
                    await SendRecordingInfoAsync(name);
                    break;
                case "readPeaks" when range.Length == 3:
                    if (await Task.Run(() => _library.Columns(name, range[0], range[1], (int)Math.Clamp(range[2], 0, int.MaxValue))) is { } columns)
                    {
                        Utf8JsonWriter w = _writer.Begin("peaks");
                        w.WriteString("file", name);
                        w.WriteNumber("from", range[0]);
                        w.WriteNumber("to", range[1]);
                        w.WriteBase64String("data", MemoryMarshal.AsBytes(columns.AsSpan()));
                        PostMain(_writer.End());
                    }
                    break;
                case "readAudio" when range.Length == 2 && m.Code is not null:
                    short[] audio = await Task.Run(() => RecordingLibrary.Audio(name, range[0], (int)Math.Clamp(range[1], 0, int.MaxValue))) ?? [];
                    Utf8JsonWriter a = _writer.Begin("audio");
                    a.WriteString("code", m.Code);
                    a.WriteBase64String("data", MemoryMarshal.AsBytes(audio.AsSpan()));
                    PostMain(_writer.End());
                    break;
                case "saveClip" when range.Length == 2:
                    if (await Task.Run(() => RecordingLibrary.SaveClip(name, range[0], range[1])) is { } clip)
                    {
                        Log.Info("record", "clip saved");
                        await SendRecordingsAsync();
                        await SendRecordingInfoAsync(clip);
                    }
                    break;
                case "showRecording" when RecordingLibrary.PathOf(name) is { } path:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
                    break;
                case "deleteRecording" when RecordingLibrary.PathOf(name) is { } path && path != Recorded():
                    FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    Log.Info("record", "recording moved to the Recycle Bin");
                    await SendRecordingsAsync();
                    await SendRecordingInfoAsync(name);
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Log.Warn("record", $"{m.Type} failed: {e.Message}");
            SendToast("recordingFailed", 0);
        }
    }

    // The file being written now.
    private string? Recorded() => _recorder.Status is { State: not RecordingState.Off } status ? status.File : null;

    private async Task SendRecordingsAsync()
    {
        string? skip = Recorded();
        List<RecordingFile> files = await Task.Run(() => RecordingLibrary.List(skip));
        Utf8JsonWriter w = _writer.Begin("recordings");
        w.WriteStartArray("recordings");
        foreach (RecordingFile file in files)
        {
            w.WriteStartObject();
            MessageWriter.WriteRecordingFile(w, file);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        PostMain(_writer.End());
    }

    private async Task SendRecordingInfoAsync(string name)
    {
        (RecordingFile File, RecordingAnalysis Analysis)? found = await Task.Run(() => _library.Inspect(name));
        Utf8JsonWriter w = _writer.Begin("recordingInfo");
        w.WriteString("file", name);
        if (found is { } f)
        {
            w.WriteStartObject("info");
            MessageWriter.WriteRecordingFile(w, f.File);
            w.WriteNumber("peak", MathF.Round(f.Analysis.PeakDb, 2));
            w.WriteNumber("rms", MathF.Round(f.Analysis.RmsDb, 2));
            if (f.Analysis.Lufs is { } lufs)
            {
                w.WriteNumber("lufs", MathF.Round(lufs, 2));
            }
            else
            {
                w.WriteNull("lufs");
            }
            w.WriteNumber("floor", MathF.Round(f.Analysis.NoiseFloorDb, 2));
            w.WriteNumber("clipped", f.Analysis.Clipped);
            w.WriteNumber("dc", MathF.Round(f.Analysis.DcPercent, 4));
            w.WriteEndObject();
        }
        else
        {
            w.WriteNull("info");
        }
        PostMain(_writer.End());
    }

    // Recorder's thread.
    private void OnRecordingLevels(RecordingLevels levels)
    {
        if (!_studioOpen || !_mainShown)
        {
            return;
        }
        _ui.Post(_ =>
        {
            Utf8JsonWriter w = _writer.Begin("levels");
            w.WriteBase64String("columns", MemoryMarshal.AsBytes(levels.Columns.AsSpan()));
            w.WriteNumber("rms", MathF.Round(levels.RmsDb, 1));
            w.WriteNumber("peak", MathF.Round(levels.PeakDb, 1));
            w.WriteNumber("clipped", levels.Clipped);
            PostMain(_writer.End());
        }, null);
    }
}
