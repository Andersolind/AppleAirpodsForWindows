namespace WPods.Service;

/// <summary>Adapter-specific setup that cannot be repeated through WinUSB's control pipe.</summary>
internal static class RadioCompatibility
{
    public const string MediaTekFilter = "MTKBTFilterX64";

    // This OEM MT6639 uses endpoint-recipient register writes during firmware setup. WinUSB cannot forward their
    // register addresses as endpoint numbers. Load its Bluetooth firmware using the WMT control protocol instead.
    // Do not apply this to other MediaTek adapters: the existing RZ616 path has been tested separately.
    public static bool UsesMediaTekFirmware(string instanceId) =>
        instanceId.StartsWith(@"USB\VID_0489&PID_E13A&MI_00\", StringComparison.OrdinalIgnoreCase);
}
