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
- **Static guard** (0.4.8): after an AirPod is taken out or the active one changes, the AirPods' mic stream can decode to
  bursts far above full scale, or to loud steady white noise until they reconnect. The Mixer then plays it back into the
  AirPods. WPods now silences the bursts, mutes the noise within about 0.4 seconds, and tries a new decoder and stream
  restarts. Loud steady broadband noise right at the mic (a hair dryer) can be muted too. What causes the noise is not
  known. `tests/WPods.Audio.Tests` covers the detection.
- **Record your AirPods** (0.5.0): from the home page, the tray menu or a hotkey (none set by default), to a WAV file in
  `Music\WPods`. Takes the mic before the static guard, either with the noise reduction Wide Spectrum had by default in
  0.4.7 or raw, as 16-bit, 24-bit or 32-bit float. The Recording studio page has meters, a live waveform, playback, a
  waveform that zooms to single samples, measurements (peak, RMS, LUFS, noise floor, clipping, DC) and saves selections
  as clips. Recording does not change what apps and the Mixer get. Not available with HD voice.
- **Let static through** (0.4.9): a checkbox on the Live spectrum page turns that guard off while Wide Spectrum runs, so
  the mic sounds as in 0.4.7. Off by default.
- **Live spectrum** (0.4.8): level, spectrum and spectrogram of the AirPods' mic before and after processing, and of what
  the PC plays in them. Also picks how strongly Wide Spectrum reduces noise. Nothing is recorded.
- **No self-update**: official releases lack the adapter support above, so installing one could leave Bluetooth
  without a working adapter. See `Updater.Supported`.

## Tested

On one PC with `0489:E13A` and AirPods Pro 3:

- Connecting and changing noise control (0.4.5).
- Hearing Aid, set up on an iPhone or iPad first: sounds the same from the PC, by ear (0.4.6).
- Live Listen with a USB microphone, by ear (0.4.7).
- Recording and playback in the studio, 16-bit and 32-bit float: complete files without gaps (0.5.0).
- The static guard silenced one real burst at +15.8 dBFS (0.5.0).
- Start-up recovery: the adapter did not answer after an update and came back by itself in about 21 seconds (0.4.7).

Not tested on the AirPods: whether a stream restart ends the static (0.4.8; only signals made for the tests were used).
Also not tested: a full PC restart with 0.4.7, sleep and wake, and the Hearing Aid item in the tray menu. The installer is
unsigned.

## Building

Run `build.ps1` from a short path. It was built here with the .NET SDK 11.0.101 in place of the pinned 10.0.402, which
needed two local changes that are not in this repository: that version in `global.json`, and `AnalysisLevel` `10.0` in
`Directory.Build.props`.
