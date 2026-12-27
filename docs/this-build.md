# What differs from WPods 0.4.5

Based on [WPods](https://github.com/FPNDev/wpods) 0.4.5 plus one later upstream change (`30dc36d`), GPL-3.0.

- **MediaTek MT6639 / MT7927 Bluetooth (`0489:E13A`)**: firmware loader by Steph Ritchie
  ([stef1949/wpods](https://github.com/stef1949/wpods), commit `ef4abed`). Only the adapter support was taken; its
  microphone and stereo changes were left out because WPods 0.4.5 restarts the stream itself.
  [mediatek-e13a.md](mediatek-e13a.md) is that author's own report, on AirPods Pro 2, and describes their build.
- **Hearing Aid switch** on the home page and in the tray menu.
- **Hearing Aid can be tried when the AirPods report it as not set up** (0.4.6). WPods keeps it locked then. Turning it
  off in the same connection restores the "not set up" report. Without a hearing profile it made no audible difference.
- **Live Listen** (0.4.7): plays a microphone of this PC in the AirPods, on top of the Mixer. It uses the mic ticked on the
  Mixer page, else the first one, is never saved, and stops when the AirPods or the mic go away.
- **Start-up recovery** (0.4.7): when the MT6639 does not answer through WinUSB, its native driver starts it once before
  the next try.
- **No self-update**: official releases lack the adapter support above, so installing one could leave Bluetooth
  without a working adapter. See `Updater.Supported`.

## Tested

On one PC with `0489:E13A` and AirPods Pro 3:

- Connecting and changing noise control (0.4.5).
- Hearing Aid, set up on an iPhone or iPad first: sounds the same from the PC, by ear (0.4.6).
- Live Listen with a USB microphone, by ear (0.4.7).
- Start-up recovery: the adapter did not answer after an update and came back by itself in about 21 seconds (0.4.7).

Not tested: a full PC restart with 0.4.7, sleep and wake, and the Hearing Aid item in the tray menu. The installer is
unsigned.

## Building

Run `build.ps1` from a short path. It was built here with the .NET SDK 11.0.101 in place of the pinned 10.0.402, which
needed two local changes that are not in this repository: that version in `global.json`, and `AnalysisLevel` `10.0` in
`Directory.Build.props`.
