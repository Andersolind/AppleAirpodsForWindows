using System.Buffers.Binary;
using WPods.Core;
using WPods.Service;

int passed = 0;
Check("OEM adapter selection", () =>
{
    Assert(RadioCompatibility.UsesMediaTekFirmware(@"USB\VID_0489&PID_E13A&MI_00\example"));
    Assert(RadioCompatibility.UsesMediaTekFirmware(@"usb\vid_0489&pid_e13a&mi_00\example"));
    foreach (string id in new[]
    {
        @"USB\VID_0E8D&PID_0616&MI_00\example", // tested RZ616 keeps the existing path
        @"USB\VID_8087&PID_0033\example",       // Intel
        @"USB\VID_0489&PID_E13A&MI_01\example", // another function
        @"USB\VID_0489&PID_E13A\example",       // composite parent
        @"USB\VID_0489&PID_E13A&MI_000\example",
        @"OTHER\USB\VID_0489&PID_E13A&MI_00\example",
    })
    {
        Assert(!RadioCompatibility.UsesMediaTekFirmware(id));
    }
});

// Device/configuration captured from 0489:E13A with MediaTek driver 1.1147.0.610. No identifiers or pairing data.
byte[] originalDevice = Convert.FromHexString("12011002EF02014089043AE1000105040701");
byte[] originalConfig = Convert.FromHexString(
    "0902DF00030108E0320904000003E0010101070581031000010705820200020007050202000200" +
    "0904010002E00101020705830100000407050301000004" +
    "0904010102E00101020705830109000407050301090004" +
    "0904010202E00101020705830111000407050301110004" +
    "0904010302E00101020705830119000407050301190004" +
    "0904010402E00101020705830121000407050301210004" +
    "0904010502E00101020705830131000407050301310004" +
    "0904010602E0010102070583013F0004070503013F0004" +
    "0904020002E001010307058A0300020107050A03000201");

Check("MT6639 standard Bluetooth proxy preserves every endpoint and alternate", () =>
{
    byte[] device = (byte[])originalDevice.Clone();
    byte[] config = UsbFunctionDescriptors.Build(device, originalConfig, [0, 1, 2], composite: false);
    Assert(device.AsSpan(4, 3).SequenceEqual(new byte[] { 0xE0, 1, 1 }));
    Assert(device.AsSpan(8, 4).SequenceEqual(originalDevice.AsSpan(8, 4))); // actual VID/PID, no impersonation
    Assert(config.Length == originalConfig.Length);
    Assert(BinaryPrimitives.ReadUInt16LittleEndian(config.AsSpan(2)) == config.Length);
    Assert(config[4] == 3 && (config[7] & 0x20) == 0);
    Assert(config.AsSpan(9).SequenceEqual(originalConfig.AsSpan(9)));
    Assert(!Descriptors(config).Any(d => d[1] == 0x0B));
    Assert(Descriptors(config).Count(d => d[1] == 4 && d[2] == 1) == 7);
    Assert(originalDevice[4] == 0xEF && originalConfig[7] == 0xE0); // inputs apart from device are untouched
});
Check("Existing composite path retains the vendor function identity", () =>
{
    byte[] device = (byte[])originalDevice.Clone();
    byte[] config = UsbFunctionDescriptors.Build(device, originalConfig, [0, 1, 2], composite: true);
    Assert(device.AsSpan(4, 3).SequenceEqual(new byte[] { 0xEF, 2, 1 }));
    Assert(config.AsSpan(9, 8).SequenceEqual(new byte[] { 8, 0x0B, 0, 3, 0xE0, 1, 1, 0 }));
    Assert(config.Length == originalConfig.Length + 8);
    Assert(config.AsSpan(17).SequenceEqual(originalConfig.AsSpan(9)));
    // Existing IADs must not be duplicated, and must be removed in native-initialization mode.
    byte[] again = UsbFunctionDescriptors.Build(device, config, [0, 1, 2], composite: true);
    Assert(again.SequenceEqual(config));
    byte[] plain = UsbFunctionDescriptors.Build(device, config, [0, 1, 2], composite: false);
    Assert(plain.AsSpan(9).SequenceEqual(originalConfig.AsSpan(9)));
});
Check("Unrelated composite functions are excluded and Bluetooth is renumbered", () =>
{
    byte[] config = MakeConfig(
        [9, 4, 0, 0, 1, 3, 1, 1, 0], [7, 5, 0x84, 3, 8, 0, 1],
        [8, 0x0B, 2, 2, 0xE0, 1, 1, 0],
        [9, 4, 2, 0, 3, 0xE0, 1, 1, 0], [7, 5, 0x81, 3, 16, 0, 1],
        [7, 5, 0x82, 2, 64, 0, 0], [7, 5, 2, 2, 64, 0, 0],
        [9, 4, 3, 0, 0, 0xE0, 1, 1, 0], [9, 4, 3, 1, 1, 0xE0, 1, 1, 0],
        [7, 5, 0x83, 1, 9, 0, 1]);
    byte[] result = UsbFunctionDescriptors.Build((byte[])originalDevice.Clone(), config, [2, 3], composite: true);
    byte[][] descriptors = Descriptors(result).ToArray();
    Assert(!descriptors.Any(d => d[1] == 5 && d[2] == 0x84));
    Assert(descriptors.Where(d => d[1] == 4).Select(d => d[2]).SequenceEqual(new byte[] { 0, 1, 1 }));
    Assert(result[4] == 2);
});
Check("Single-interface functions stay plain Bluetooth", () =>
{
    byte[] device = (byte[])originalDevice.Clone();
    byte[] result = UsbFunctionDescriptors.Build(device, originalConfig, [2], composite: false);
    Assert(result[4] == 1 && device[4] == 0xE0);
    Assert(Descriptors(result).Count(d => d[1] == 4) == 1);
    Assert(Descriptors(result).Single(d => d[1] == 4)[2] == 0);
});
Check("Invalid configurations fail before changing device identity", () =>
{
    foreach (byte[] config in new[]
    {
        Array.Empty<byte>(), originalConfig[..^1],
        MakeConfig([0, 4]), MakeConfig([2, 4]), MakeConfig([255, 4]),
    })
    {
        byte[] device = (byte[])originalDevice.Clone();
        Throws(() => UsbFunctionDescriptors.Build(device, config, [0, 1, 2], composite: false));
        Assert(device.SequenceEqual(originalDevice));
    }
    Throws(() => UsbFunctionDescriptors.Build((byte[])originalDevice.Clone(), originalConfig, [], false));
    Throws(() => UsbFunctionDescriptors.Build((byte[])originalDevice.Clone(), originalConfig, [0, 0], false));
    Throws(() => UsbFunctionDescriptors.Build((byte[])originalDevice.Clone(), originalConfig, [4], false));
});
Check("Firmware parser selects only Bluetooth sections", () =>
{
    MediaTekFirmware fw = MediaTekFirmware.ParseContainer(MakeFirmware());
    Assert(fw.Build == "20260611041233");
    Assert(fw.Sections.Length == 2);
    Assert(fw.Sections.Select(s => s.Index).SequenceEqual(new[] { 0, 2 }));
    Assert(fw.Sections[0].Data.SequenceEqual(new byte[] { 0x11, 0x12, 0x13 }));
    Assert(fw.Sections[1].Data.SequenceEqual(new byte[] { 0x31, 0x32, 0x33 }));
    Assert(fw.Sections.All(s => s.Metadata.Length == 52));
});
Check("Truncated and mismatched firmware containers are rejected", () =>
{
    byte[] good = MakeFirmware();
    foreach (int length in new[] { 0, 4, 15, 16, 90, good.Length - 1 })
    {
        Throws(() => MediaTekFirmware.ParseContainer(good[..length]));
    }
    foreach (Action<byte[]> corrupt in new Action<byte[]>[]
    {
        b => b[0] = 0,
        b => b[6] = 2,
        b => b[4] = 65,
        b => b[16] = (byte)'X',
        b => Put32(b, 80, 16),
        b => Put32(b, 84, uint.MaxValue),
        b => Put32(b, 92 + 44, uint.MaxValue),
        b => Put32(b, 92 + 96 + 4, uint.MaxValue),
        b => Put32(b, 92 + 96 + 16, 4), // download exceeds 3-byte section
        b => Put32(b, 92 + 96 + 4, 100), // payload overlaps section directory
        b => { Put32(b, 92 + 96 + 32, 0); Put32(b, 92 + 96 + 128 + 32, 0); },
    })
    {
        byte[] bad = (byte[])good.Clone();
        corrupt(bad);
        Throws(() => MediaTekFirmware.ParseContainer(bad));
    }
});
Check("WMT command and short enable reply match captured hardware packets", () =>
{
    Assert(Convert.ToHexString(MediaTekWmt.Command(6, 0, [1])) == "6FFC06010602000001");
    Assert(MediaTekWmt.Reply(6, Convert.FromHexString("E4050206010000")) == 0);
    Assert(MediaTekWmt.Reply(1, Convert.FromHexString("E4050201010002")) == 2);
    byte[] full = MediaTekWmt.Command(1, 2, new byte[250]);
    Assert(full.Length == 258 && full[2] == 255 && full[5] == 251);
});
Check("Malformed or unrelated WMT replies cannot acknowledge firmware", () =>
{
    foreach (string packet in new[] { "", "E40502060100", "E405020601000000", "E4050201010000", "E4050106010000", "E4050206020000" })
    {
        Throws(() => MediaTekWmt.Reply(6, Convert.FromHexString(packet)));
    }
});
Check("Hearing Aid commands and reports on AirPods Pro 3", () =>
{
    Assert(Convert.ToHexString(Aap.HearingAid(true)) == "0400040009002C01010000");
    Assert(Convert.ToHexString(Aap.HearingAid(false)) == "0400040009002C01020000");
    Assert(Convert.ToHexString(Aap.Setting(Aap.HearingAssistId, Aap.Bool(true))) == "0400040009003301000000");
    Assert(Models.FromModelNumber("A3064") is { } pro3 && (pro3.Capabilities & DeviceCapabilities.HearingAid) != 0);
    var state = new DeviceState(DeviceCapabilities.None, DeviceCapabilities.None, PodSettings.None);
    Assert(state.HearingAidEnrolled is null && !state.HearingAidEnabled);
    Aap.Apply(Aap.HearingAid(true), state);
    Assert(state.HearingAidEnrolled == true && !state.HearingAidEnabled); // also needs Hearing Assist
    Aap.Apply(Aap.Setting(Aap.HearingAssistId, 1), state);
    Assert(state.HearingAidEnabled);
    Aap.Apply(Aap.HearingAid(false), state);
    Assert(state.HearingAidEnrolled == true && !state.HearingAidEnabled);
    Aap.Apply(Aap.Setting(Aap.HearingAidId, 2, 2), state); // hearing never set up on an iPhone or iPad
    Assert(state.HearingAidEnrolled == false);
    Aap.Apply(Aap.HearingAid(true), state); // tried anyway
    Assert(state.HearingAidEnrolled == true && state.HearingAidEnabled);
    Assert(Convert.ToHexString(Aap.HearingAidNotSetUp) == "0400040009002C02020000");
    Aap.Apply(Aap.HearingAidNotSetUp, state);
    Assert(state.HearingAidEnrolled == false && !state.HearingAidEnabled);
});
if (args.Length == 1)
{
    MediaTekFirmware installed = MediaTekFirmware.ParseContainer(File.ReadAllBytes(args[0]));
    Console.WriteLine($"Installed firmware {installed.Build}: sections {string.Join(",", installed.Sections.Select(s => s.Index))}, {installed.Sections.Sum(s => s.Data.Length)} bytes.");
}
Console.WriteLine($"Passed {passed} compatibility checks. No hardware was accessed.");

void Check(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine($"PASS {name}");
}

static void Assert(bool value)
{
    if (!value)
    {
        throw new InvalidOperationException("Assertion failed.");
    }
}

static void Throws(Action action)
{
    try
    {
        action();
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new InvalidOperationException("Expected invalid input to be rejected.");
}

static IEnumerable<byte[]> Descriptors(byte[] config)
{
    for (int at = 9; at < config.Length; at += config[at])
    {
        yield return config.AsSpan(at, config[at]).ToArray();
    }
}

static byte[] MakeConfig(params byte[][] descriptors)
{
    var config = new List<byte> { 9, 2, 0, 0, 4, 1, 0, 0xE0, 50 };
    foreach (byte[] descriptor in descriptors)
    {
        config.AddRange(descriptor);
    }
    byte[] result = [.. config];
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)result.Length);
    return result;
}

static void Put32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

static byte[] MakeFirmware()
{
    const int imageOffset = 92, dataOffset = 96 + 3 * 64;
    byte[] result = new byte[imageOffset + dataOffset + 9];
    "MTK-"u8.CopyTo(result);
    result[4] = 1; result[6] = 1;
    Put32(result, 8, (uint)result.Length);
    System.Text.Encoding.ASCII.GetBytes("BT_RAM_CODE_MT6639_2_1_hdr.bin").CopyTo(result, 16);
    Put32(result, 80, imageOffset);
    Put32(result, 84, (uint)(result.Length - imageOffset));
    "20260611041233"u8.CopyTo(result.AsSpan(imageOffset));
    "ALPS"u8.CopyTo(result.AsSpan(imageOffset + 16));
    Put32(result, imageOffset + 44, 3);
    for (int i = 0; i < 3; i++)
    {
        int map = imageOffset + 96 + i * 64;
        Put32(result, map + 4, (uint)(dataOffset + 3 * i));
        Put32(result, map + 8, 3);
        Put32(result, map + 16, 3);
        Put32(result, map + 32, i == 1 ? 0x20100u : i == 2 ? 0x10101u : 0x101u);
        for (int j = 0; j < 3; j++) result[imageOffset + dataOffset + i * 3 + j] = (byte)((i + 1) * 0x10 + j + 1);
    }
    return result;
}
