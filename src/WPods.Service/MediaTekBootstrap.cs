using System.Buffers.Binary;
using System.ComponentModel;
using Microsoft.Win32;

namespace WPods.Service;

/// <summary>The chip did not take its firmware through WinUSB; its native driver has to start it first.</summary>
internal sealed class ChipNotReadyException(IOException cause) : IOException(cause.Message, cause);

/// <summary>Initializes the physical MT6639 before presenting it to Windows' standard Bluetooth driver.</summary>
internal static class MediaTekBootstrap
{
    public static MediaTekFirmware ReadInstalledFirmware()
    {
        using RegistryKey? service = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{RadioCompatibility.MediaTekFilter}");
        string path = service?.GetValue("ImagePath") as string
            ?? throw new IOException("Install the adapter's MediaTek Bluetooth driver before starting WPods.");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            path = Path.Combine(windows, path[12..]);
        }
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            path = path[4..];
        }
        path = Path.GetFullPath(path);
        if (!path.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(path).Equals("mtkbtfilterx.sys", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Cannot locate the installed MediaTek firmware directory.");
        }
        string firmwarePath = Path.Combine(Path.GetDirectoryName(path)!, "mtkbt_v2.dat");
        long length = new FileInfo(firmwarePath).Length;
        if (length is < 16 or > 32 * 1024 * 1024)
        {
            throw new InvalidDataException("Invalid MediaTek firmware file size.");
        }
        MediaTekFirmware firmware = MediaTekFirmware.ParseContainer(File.ReadAllBytes(firmwarePath));
        Log.Info("radio", $"MT6639 firmware {firmware.Build}: {firmware.Sections.Length} Bluetooth sections from {firmwarePath}");
        return firmware;
    }

    public static void Initialize(WinUsbDevice device, MediaTekFirmware firmware, CancellationToken stop)
    {
        try
        {
            Load(device, firmware, stop);
        }
        catch (IOException e)
        {
            throw new ChipNotReadyException(e);
        }
    }

    private static void Load(WinUsbDevice device, MediaTekFirmware firmware, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        CancellationToken token = deadline.Token;
        byte[] chip = new byte[4];
        if (Transfer(0x00040200700163c0, chip) != 4 || BinaryPrimitives.ReadUInt32LittleEndian(chip) != 0x6639)
        {
            throw new IOException("The adapter did not identify as MediaTek MT6639.");
        }
        foreach (MediaTekFirmware.Section section in firmware.Sections)
        {
            byte[] query = new byte[53]; // legacy download mode 0, followed by the section's 52-byte metadata
            section.Metadata.CopyTo(query, 1);
            byte status = 1;
            for (int attempt = 0; attempt < 20 && status == 1; attempt++)
            {
                status = Exchange(1, 0, query);
                if (status == 1)
                {
                    Delay(100);
                }
            }
            if (status == 2)
            {
                Log.Info("radio", $"MT6639 section {section.Index}: already loaded");
                continue;
            }
            if (status != 0)
            {
                throw new IOException($"MT6639 section {section.Index} is not ready for download (status {status}).");
            }
            Log.Info("radio", $"MT6639 section {section.Index}: loading {section.Data.Length} bytes");
            for (int offset = 0; offset < section.Data.Length;)
            {
                int length = Math.Min(250, section.Data.Length - offset);
                byte flag = offset == 0 ? (byte)1 : offset + length == section.Data.Length ? (byte)3 : (byte)2;
                status = Exchange(1, flag, section.Data.AsSpan(offset, length));
                if (status is not (0 or 2))
                {
                    throw new IOException($"MT6639 rejected firmware section {section.Index} (status {status}).");
                }
                offset += length;
            }
        }
        Delay(120);
        // The enable acknowledgement has only the WMT header; its flag is the result, not a trailing status word.
        byte enabled = Exchange(6, 0, [1]);
        if (enabled != 0)
        {
            throw new IOException($"MT6639 rejected Bluetooth enable (status {enabled}).");
        }
        Log.Info("radio", "MT6639 Bluetooth firmware initialized through WinUSB");

        uint Transfer(ulong setup, byte[] buffer)
        {
            token.ThrowIfCancellationRequested();
            int error = device.Control(setup, buffer, out uint got);
            if (error != 0)
            {
                throw new IOException($"MT6639 control transfer failed: {new Win32Exception(error).Message}");
            }
            if (got > buffer.Length || ((setup & 0x80) == 0 && got != buffer.Length))
            {
                throw new IOException("Incomplete MT6639 control transfer.");
            }
            return got;
        }

        byte Exchange(byte operation, byte flag, ReadOnlySpan<byte> data)
        {
            byte[] command = MediaTekWmt.Command(operation, flag, data);
            Transfer(0x20UL | ((ulong)command.Length << 48), command);
            long expires = Environment.TickCount64 + 4000;
            do
            {
                Delay(5);
                byte[] reply = new byte[64];
                uint got = Transfer(0x00400000003001c0, reply);
                if (got != 0)
                {
                    return MediaTekWmt.Reply(operation, reply.AsSpan(0, (int)got));
                }
            } while (Environment.TickCount64 < expires);
            throw new IOException($"MT6639 WMT operation 0x{operation:X2} timed out.");
        }

        void Delay(int milliseconds)
        {
            token.WaitHandle.WaitOne(milliseconds);
            token.ThrowIfCancellationRequested();
        }
    }
}
