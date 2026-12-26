# Headroom

A small, free Windows app for the **HyperX Cloud III S Wireless**. It covers most of what NGENUITY does for this headset in one file of about 140 KB.

**[Download Headroom.exe](https://github.com/calin-andrei-rotaru/headroom/releases/latest/download/Headroom.exe)** · [All releases](https://github.com/calin-andrei-rotaru/headroom/releases) · [Report a problem](https://github.com/calin-andrei-rotaru/headroom/issues)

![Home page in the dark theme](docs/home-dark.png)

## What it does

- **Headset:** battery level, mic mute, hearing your own voice, voice prompts and auto power-off.
- **Sound:** 10-band equaliser with presets, stored on the headset. Copy and paste sound codes to share them.
- **Surround:** switch between DTS Headphone:X, Dolby Atmos and Windows Sonic, or use Headroom's own surround with width and distance controls.
- **Microphone:** noise removal, rumble cut, loudness levelling, softer S sounds and extra clarity.
- **Apps and games:** app volumes, game and chat balance, and a different sound for each game.
- **Optional helper:** battery icon by the clock, keyboard shortcuts, and switching to the headset when it turns on.

| Sound | Surround |
|---|---|
| ![Equaliser](docs/sound.png) | ![Surround](docs/surround.png) |
| **Microphone** | **Light theme** |
| ![Microphone](docs/microphone.png) | ![Light theme](docs/home-light.png) |

## Get started

You need 64-bit Windows 11 and the headset's USB dongle. Bluetooth carries sound only. Windows 10 is untested.

1. Download `Headroom.exe` and put it where you want to keep it.
2. Close NGENUITY, then open Headroom. There is nothing to install.
3. For the battery icon, shortcuts, game sounds, voice clean-up or Headroom surround, turn on the helper in Settings.

The app isn't code-signed, so Windows may warn you the first time. If you'd rather not trust a download, build it yourself.

**Voice clean-up and Headroom surround** use the virtual audio device that comes with [NGENUITY](https://hyperx.com/pages/ngenuity) (tested with version 3, not Legacy). Keep NGENUITY installed but closed for those two. Everything else works without it. For voice clean-up, choose **NGENUITY - Microphone** as the input in Discord or your game.

**DTS and Dolby** need their own apps and may need a licence: [DTS Sound Unbound](https://apps.microsoft.com/detail/9pj0nkl8mcsj), [Dolby Access](https://apps.microsoft.com/detail/9n0866fs04w8).

## Good to know

- This is an early version, tested on one PC with one headset. Other HyperX models aren't supported.
- Choosing a sound replaces the equaliser curve on the headset, and the old one can't be read back.
- Noise removal isn't AI. It handles steady noise well, but key clicks while you talk mostly stay.
- Voice clean-up adds about 70 ms of delay and Headroom surround about 40 ms. For competitive shooters, use DTS.
- If sound stops after a crash, open Headroom. It hands sound back to the headset.
- To remove it, turn the helper off, then delete `Headroom.exe` and `%APPDATA%\Headroom`.

## Build it yourself

No SDK is needed, because Windows includes the compiler. Download or clone this repository, open PowerShell in its folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Add `-Test` to run the tests against a simulated headset, or `-Bench` to measure noise removal.

## Credits

Headset commands were worked out with help from [cloud3s-web-control](https://github.com/Tomlacko/cloud3s-web-control) and hardware reports from [HeadsetControl](https://github.com/Sapd/HeadsetControl), then checked against NGENUITY. Headroom contains no HyperX code or artwork, and was built with [Claude Code](https://claude.com/claude-code).

[MIT licence](LICENSE). Not affiliated with HyperX, HP, DTS or Dolby.
