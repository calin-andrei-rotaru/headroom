# Headroom

A small, free Windows app for **HyperX headsets**. It covers most of what NGENUITY does in one file of about 1.6 MB, and its sound tools also work with headsets from other brands.

**[Download Headroom.exe](https://github.com/calin-andrei-rotaru/headroom/releases/latest/download/Headroom.exe)** · [All releases](https://github.com/calin-andrei-rotaru/headroom/releases) · [Report a problem](https://github.com/calin-andrei-rotaru/headroom/issues)

![Home page in the dark theme](docs/home-dark.png)

## What it does

- **Headset:** battery level, mic mute, hearing your own voice (and how loudly), voice prompts and auto power-off.
- **Sound:** 10-band equaliser with presets, three of them made for the Cloud III S, stored on the Cloud III S or applied by your PC. Copy and paste sound codes to share them.
- **Surround:** switch between DTS Headphone:X, Dolby Atmos and Windows Sonic, or use Headroom's own surround with width and distance controls.
- **Microphone:** AI noise removal (RNNoise), rumble cut, loudness levelling, softer S sounds and extra clarity.
- **Apps and games:** app volumes, game and chat balance, and a different sound for each game.
- **Minimise to the tray:** an optional icon by the clock that shows the battery, with mic mute in its menu.
- **Start with Windows:** Headroom can start quietly by the clock when you sign in.
- **Optional helper:** battery icon by the clock and switching sound and microphone to the headset when it turns on.
- **Shortcuts:** mute, hold to mute, next sound, equaliser, noise removal, surround and hearing yourself, all from inside a game.
- **Mute:** match the headset's mute button with Windows, press it twice to change microphone, and see a small light on screen while you're muted.

| Sound | Surround |
|---|---|
| ![Equaliser](docs/sound.png) | ![Surround](docs/surround.png) |
| **Microphone** | **Light theme** |
| ![Microphone](docs/microphone.png) | ![Light theme](docs/home-light.png) |

## Headsets

| Headset | What works | Tried on a real one |
|---|---|---|
| Cloud III S Wireless | Everything, with the equaliser stored on the headset | Yes |
| Cloud III Wireless, Cloud II Wireless, Cloud II Core Wireless, Cloud Stinger 2 Wireless, Cloud Flight S, Cloud Alpha Wireless | Battery, plus the settings each model offers | **Not yet** |
| Cloud III (wired, with its USB adapter) | Hearing your own voice, and how loudly | **Not yet** |
| Cloud Alpha 2 Wireless, Cloud Flight | Battery only | **Not yet** |
| Any other headset you pick in Settings | Volume, surround, PC equaliser, microphone tools and app volumes | Not yet |

Support for the untried models follows published notes and is tested against simulated headsets only. If you own one, please [say what works and what doesn't](https://github.com/calin-andrei-rotaru/headroom/issues). **Copy technical report** in Settings gathers what helps to fix it.

## Get started

You need Windows 11, or Windows 10 version 1803 or later. The app is developed on Windows 11. Each change is also built and tested on Windows Server 2022, which is close to Windows 10, but nobody has reported using it on Windows 10 yet. There is no Mac or Linux version.

1. Download `Headroom.exe` and put it where you want to keep it.
2. Close NGENUITY, then open Headroom. There is nothing to install.
3. For the battery icon, shortcuts, game sounds, voice clean-up, PC equaliser or Headroom surround, turn on the helper in Settings.

The app isn't code-signed, so Windows may warn you the first time. If you'd rather not trust a download, build it yourself.

Some features need a virtual audio device:

| Feature | Needs |
|---|---|
| Voice clean-up | [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio, which is included. On the Microphone page, choose **Set up clean microphone**, allow it in Windows and restart if asked. Then choose **CABLE Output** as the input in Discord or your game. |
| Headroom surround and the PC equaliser | [NGENUITY](https://hyperx.com/pages/ngenuity) version 3, installed but closed |

**DTS and Dolby** need their own apps and may need a licence: [DTS Sound Unbound](https://apps.microsoft.com/detail/9pj0nkl8mcsj), [Dolby Access](https://apps.microsoft.com/detail/9n0866fs04w8).

## Good to know

- **Coming from 0.9?** Voice clean-up used HyperX's virtual microphone, which adds a constant hiss unless NGENUITY is running. That's why it now uses VB-CABLE.
- Over Bluetooth, a headset only carries sound. Battery and headset settings need the USB dongle.
- Headroom asks before it first replaces the equaliser curve on a Cloud III S, because the old one can't be read back. It keeps a copy of the last sound you selected in NGENUITY, or your PC can shape the sound instead.
- With voice clean-up, others hear you about a tenth of a second later, mostly because of VB-CABLE. It doesn't delay your game sound. Headroom surround and the PC equaliser add about 35 ms. For competitive shooters, use DTS with the equaliser on the headset.
- The mute button and double press need a headset that reports its mute to the PC. The on-screen light can't show over games in exclusive full screen.
- Headroom only goes online if you ask it to look for updates, or switch that on in Settings. It then asks GitHub for the newest version number, and downloads nothing by itself.
- Home shows a photo of your headset if NGENUITY 2, the version from the Microsoft Store, is installed. Otherwise it shows a drawing. Click it to pick another colour or your own picture.
- If the helper crashes, your sound goes back to the headset by itself and the helper restarts.
- To remove Headroom, use **Remove from this PC** in Settings, then delete `Headroom.exe`. If Headroom installed VB-CABLE, it asks whether to remove that too.

## Build it yourself

No SDK is needed, because Windows includes the compiler. Download or clone this repository, open PowerShell in its folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Add `-Test` to run the tests against simulated headsets, or `-Bench` to measure noise removal.

## Credits

Headset commands were worked out with help from [cloud3s-web-control](https://github.com/Tomlacko/cloud3s-web-control) and hardware reports from [HeadsetControl](https://github.com/Sapd/HeadsetControl), then checked against NGENUITY. Other models follow [HyperHeadset](https://github.com/LennardKittner/HyperHeadset) and HeadsetControl. Photos of the headsets belong to HP. Mute matching, the double press and the on-screen light were inspired by [HeadsetBridge](https://github.com/DeivBoo/headset-bridge). The voice loudness, hold to mute, extra shortcuts, wired Cloud III and technical report follow ideas and protocol notes from [Ungenuity](https://github.com/omarafifi-1/Ungenuity), written afresh for Headroom. Noise removal is a port of [RNNoise](https://github.com/xiph/rnnoise) ([licence](THIRD-PARTY.txt)). `Headroom.exe` contains no HyperX code or artwork, and was built with [Claude Code](https://claude.com/claude-code).

VB-CABLE ([www.vb-cable.com](https://www.vb-cable.com)) is VB-Audio's work and isn't covered by Headroom's licence. It's donationware, and all participations are welcome. Companies need [their own licences](https://vb-audio.com/Services/licensing.htm) for it.

[MIT licence](LICENSE). Not affiliated with HyperX, HP, DTS or Dolby.
