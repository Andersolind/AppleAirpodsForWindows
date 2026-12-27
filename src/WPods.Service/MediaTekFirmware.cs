using System.Buffers.Binary;
using System.Text;

namespace WPods.Service;

/// <summary>The MT6639 Bluetooth image from the installed OEM firmware container; never includes Wi-Fi sections.</summary>
internal sealed record MediaTekFirmware(string Build, MediaTekFirmware.Section[] Sections)
{
    private const string FileName = "BT_RAM_CODE_MT6639_2_1_hdr.bin";

    internal sealed record Section(int Index, byte[] Metadata, byte[] Data);

    public static MediaTekFirmware ParseContainer(ReadOnlySpan<byte> container)
    {
        if (container.Length < 16 || !container[..4].SequenceEqual("MTK-"u8)
            || BinaryPrimitives.ReadUInt16LittleEndian(container[6..]) != 1
            || U32(container, 8) != container.Length)
        {
            throw new InvalidDataException("Unrecognized MediaTek firmware container.");
        }
        int files = BinaryPrimitives.ReadUInt16LittleEndian(container[4..]);
        int tableEnd = 16 + files * 76;
        if (files is < 1 or > 64 || tableEnd > container.Length)
        {
            throw new InvalidDataException("Invalid MediaTek firmware directory.");
        }
        byte[]? image = null;
        for (int i = 0; i < files; i++)
        {
            int entry = 16 + i * 76;
            ReadOnlySpan<byte> name = container.Slice(entry, 48);
            int end = name.IndexOf((byte)0);
            if (end < 0 || Encoding.ASCII.GetString(name[..end]) != FileName)
            {
                continue;
            }
            if (image is not null)
            {
                throw new InvalidDataException("Duplicate MT6639 Bluetooth firmware entry.");
            }
            uint offset = U32(container, entry + 64);
            uint length = U32(container, entry + 68);
            ValidateRange(container.Length, tableEnd, offset, length);
            image = container.Slice((int)offset, (int)length).ToArray();
        }
        return image is null
            ? throw new InvalidDataException($"Installed MediaTek firmware does not contain {FileName}.")
            : ParseImage(image);
    }

    private static MediaTekFirmware ParseImage(ReadOnlySpan<byte> image)
    {
        if (image.Length < 96 || !image.Slice(16, 4).SequenceEqual("ALPS"u8))
        {
            throw new InvalidDataException("Invalid MT6639 firmware header.");
        }
        uint count = U32(image, 44);
        if (count is < 1 or > 64 || 96 + count * 64 > image.Length)
        {
            throw new InvalidDataException("Invalid MT6639 firmware section table.");
        }
        int tableEnd = 96 + (int)count * 64;
        List<Section> sections = [];
        for (int i = 0; i < count; i++)
        {
            int entry = 96 + i * 64;
            uint length = U32(image, entry + 16);
            // Only dlmode byte 0 == 1 belongs to Bluetooth on MT6639. Sending the other sections can hang the chip.
            // Protocol reference: Linux btmtk_setup_firmware_79xx and the MT6639 support patch linked in the docs.
            if (length == 0 || (U32(image, entry + 32) & 0xff) != 1)
            {
                continue;
            }
            uint offset = U32(image, entry + 4);
            uint storedLength = U32(image, entry + 8);
            ValidateRange(image.Length, tableEnd, offset, storedLength);
            if (length > storedLength)
            {
                throw new InvalidDataException("MT6639 download length exceeds its section.");
            }
            sections.Add(new Section(i, image.Slice(entry + 12, 52).ToArray(), image.Slice((int)offset, (int)length).ToArray()));
        }
        if (sections.Count == 0)
        {
            throw new InvalidDataException("MT6639 firmware contains no Bluetooth sections.");
        }
        return new MediaTekFirmware(Encoding.ASCII.GetString(image[..16]).TrimEnd('\0'), [.. sections]);
    }

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static void ValidateRange(int size, int minimumOffset, uint offset, uint length)
    {
        if (offset < minimumOffset || offset > size || length == 0 || length > size - offset)
        {
            throw new InvalidDataException("MediaTek firmware data is outside its declared file.");
        }
    }
}

/// <summary>WMT packets travel over standard device-recipient control transfers supported by WinUSB.</summary>
internal static class MediaTekWmt
{
    public static byte[] Command(byte operation, byte flag, ReadOnlySpan<byte> data)
    {
        if (data.Length > 250)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }
        byte[] command = new byte[8 + data.Length];
        command[0] = 0x6f;
        command[1] = 0xfc;
        command[2] = (byte)(5 + data.Length);
        command[3] = 1;
        command[4] = operation;
        BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(5), (ushort)(1 + data.Length));
        command[7] = flag;
        data.CopyTo(command.AsSpan(8));
        return command;
    }

    public static byte Reply(byte operation, ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 7 || reply[0] != 0xe4 || reply[1] + 2 != reply.Length
            || reply[2] != 2 || reply[3] != operation
            || BinaryPrimitives.ReadUInt16LittleEndian(reply[4..]) + 6 != reply.Length)
        {
            throw new InvalidDataException("Invalid MediaTek WMT reply.");
        }
        return reply[6];
    }
}
