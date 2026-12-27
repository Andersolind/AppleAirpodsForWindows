using System.Buffers.Binary;

namespace WPods.Service;

internal static class UsbFunctionDescriptors
{
    /// <summary>Rebuilds one USB function, updates the device class, and keeps every selected interface's alternates.</summary>
    public static byte[] Build(byte[] device, byte[] config, byte[] interfaces, bool composite)
    {
        if (device.Length != 18 || config.Length < 9 || config[0] != 9 || config[1] != 2
            || interfaces.Length == 0 || interfaces.Length > byte.MaxValue || interfaces.Distinct().Count() != interfaces.Length)
        {
            throw new InvalidDataException("Invalid USB function descriptors.");
        }
        var output = new List<byte>(config.AsSpan(0, 9).ToArray());
        if (composite)
        {
            output.AddRange([8, 0x0B, 0, (byte)interfaces.Length, 0xE0, 0x01, 0x01, 0]);
        }
        var found = new HashSet<byte>();
        int current = -1;
        for (int at = 9; at < config.Length; at += config[at])
        {
            if (at + 2 > config.Length || config[at] < 2 || at + config[at] > config.Length)
            {
                throw new InvalidDataException("Truncated USB configuration descriptor.");
            }
            byte type = config[at + 1];
            if (type == 0x0B)
            {
                // The association is rebuilt above, or omitted for the standard Bluetooth driver.
                current = -1;
                continue;
            }
            if (type == 0x04)
            {
                if (config[at] < 9)
                {
                    throw new InvalidDataException("Truncated USB interface descriptor.");
                }
                current = Array.IndexOf(interfaces, config[at + 2]);
                if (current >= 0 && config[at + 3] == 0)
                {
                    found.Add(config[at + 2]);
                }
            }
            if (current < 0)
            {
                continue;
            }
            byte[] descriptor = config.AsSpan(at, config[at]).ToArray();
            if (type == 0x04)
            {
                descriptor[2] = (byte)current;
            }
            output.AddRange(descriptor);
        }
        if (found.Count != interfaces.Length || output.Count > ushort.MaxValue)
        {
            throw new InvalidDataException("USB configuration does not contain all function interfaces.");
        }
        byte[] result = [.. output];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)result.Length);
        result[4] = (byte)interfaces.Length;
        result[7] &= unchecked((byte)~0x20); // no remote wakeup over USB/IP
        device[4] = composite ? (byte)0xEF : (byte)0xE0;
        device[5] = composite ? (byte)0x02 : (byte)0x01;
        device[6] = 0x01;
        device[17] = 1;
        return result;
    }
}
