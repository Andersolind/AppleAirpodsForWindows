# MediaTek 0489:E13A compatibility

Status: the WinUSB firmware path passed controller initialization and AirPods connection checks on 26 November 2026. The user also confirmed clear playback while the WPods microphone works. The tested local service build is installed. Sleep/wake and cold-boot behavior still require validation.

Follow-up: the user subsequently reported Spotify playback errors and a temporary right-earbud interruption at Discord call transitions. The installed stereo-recovery patch passed a listening retest: Spotify keeps playing and the several-second earbud dropout is reduced to a brief gap. See [microphone transition investigation](mic-transitions.md) for remaining limitations; the initial playback test did not cover these transitions.

## Hardware and firmware

- Bluetooth function: `USB\VID_0489&PID_E13A&MI_00`, MediaTek MT6639 / MT7927.
- Installed OEM driver: `1.1147.0.610`.
- Firmware: `BT_RAM_CODE_MT6639_2_1_hdr.bin`, build `20260611041233`, extracted in memory from the installed driver's `mtkbt_v2.dat`.
- Five Bluetooth sections (indices 0–4), totaling 486,336 bytes, were loaded in about 29 seconds. The remaining sections were excluded.

## Implementation

WPods reads the firmware beside the registered `MTKBTFilterX64` driver binary. It validates the container directory, exact Bluetooth image name, section table and payload bounds before switching the adapter to WinUSB. The firmware is neither bundled nor downloaded.

The physical device uses the existing WinUSB binding without retaining the MediaTek lower filter. WPods verifies chip ID `0x6639`, queries each Bluetooth firmware section, transfers missing sections using HCI `0xFC6F` / WMT control requests, then enables the Bluetooth function. Only sections whose download-mode low byte equals `1` are sent; other MT6639 firmware sections can hang the chip. See the [upstream MT6639 support patch](https://lists.openwall.net/linux-kernel/2026/03/31/1898) and [Linux MediaTek implementation](https://kernel.googlesource.com/pub/scm/linux/kernel/git/torvalds/linux/+/master/drivers/bluetooth/btmtk.c).

Every WMT response is checked for its event length, direction and matching operation. Firmware polling and total initialization time are bounded, service cancellation is observed, and failures retain the existing native-driver restoration and takeover guard. No additional USB driver is installed.

The virtual adapter uses Bluetooth class `E0/01/01` without an interface association descriptor, selecting standard Windows BTHUSB instead of rerunning the OEM firmware initializer. The actual VID/PID, three interfaces, endpoints and SCO alternate settings are preserved. A stable `M` serial suffix distinguishes this layout from the previous composite proxy. Other adapter models keep the original path.

## Hardware results

The isolated firmware probe received Bluetooth-enable acknowledgement `E4050206010000` and successful HCI Reset completion `0E0401030C00`. Its automatic cleanup restored native BTHUSB with device problem code 0.

The installed service then initialized the adapter successfully:

- Physical function: WinUSB, no lower filter, problem code 0.
- Virtual adapter: Generic Bluetooth Adapter, BTHUSB, no lower filter, problem code 0.
- Controller version: `0D04110D46000626`.
- ACL buffers: 8 × 1,021 bytes.
- AirPods Pro 2 connected with AVDTP media and the Apple accessory protocol channel open.
- WPods displayed both earbuds' battery and in-ear state.
- Windows exposed `Headphones (AirPods Pro - Find My)` and `Headset (A2DP, AirPods Pro)`, both with status OK.
- The user tested playback and the `Headset (A2DP, AirPods Pro)` microphone together and confirmed both work.

The previous experiment retained the OEM filter below WinUSB and exposed the same plain Bluetooth layout, but stalled at HCI Reset and produced virtual-device error 43. It was rolled back. That filter-retention code has been removed; the successful path performs firmware initialization directly.

The original composite proxy failed because the OEM driver uses endpoint-recipient register requests with register addresses in the endpoint index. WinUSB cannot forward those arbitrary endpoint indices. See [WinUsb_ControlTransfer](https://learn.microsoft.com/en-us/windows/win32/api/winusb/nf-winusb-winusb_controltransfer). The new path avoids that startup sequence rather than dropping the writes it needs.

## Validation and recovery

Using the SDK selected by `global.json`:

```powershell
dotnet build src/WPods.Service/WPods.Service.csproj -c Release
dotnet run --project tests/WPods.Service.Tests -c Release
dotnet publish src/WPods.Service/WPods.Service.csproj -c Release -p:Version=0.4.4 -o .build/publish-service
```

The 10 executable checks cover exact adapter matching, captured USB descriptors, the existing composite path, interface renumbering, malformed descriptors and firmware, exclusion of non-Bluetooth sections, and captured WMT packets. They do not access hardware or alter drivers. An optional firmware-container path supplied to the test executable also validates an installed file without accessing the adapter.

The local installer backed up the four installed service files and service registry state before deployment. It required controller-version and nonzero ACL-buffer responses followed by 15 seconds with the service running and no failure guard; otherwise it would automatically restore the previous service and native driver. The original files remain under `C:\ProgramData\WPods\backups\before-mediatek-firmware-20261126-173226`. The report is `.build/install-firmware-result.json`; runtime logs are in `C:\ProgramData\WPods\logs\service.log`.

Do not infer full compatibility from the service's `Running` state alone. Remaining checks include noise-control changes, other paired devices, sleep/wake and a cold boot. This local build has not been published as a release.
