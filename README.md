# PocketPC

[![CI](https://github.com/alt000007/PocketPC/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/alt000007/PocketPC/actions/workflows/ci.yml)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)

**Stream your Windows PC to your Android phone, and control it from anywhere.**

PocketPC is an Android app and a small Windows program that work together. Play your PC games on your phone, use the
phone as a touchpad and keyboard, or change the PC's brightness, sound and power from another room. It's free, open
source, and built on [Sunshine](https://github.com/LizardByte/Sunshine) and
[Moonlight](https://github.com/moonlight-stream/moonlight-android).

**[Set it up](docs/SETUP.md)** · [Download](https://github.com/alt000007/PocketPC/releases) ·
[Documentation](#documentation) · [Report a problem](https://github.com/alt000007/PocketPC/issues)

> **Project status:** early. It works, but expect rough edges.

## Features

- **Stream games and the desktop** with Moonlight's streaming engine. Pair by scanning a QR code, with no PIN to type.
- **[On-screen game controls](docs/CONTROLS.md):** a joystick, a mouse-look area and buttons that press real keys. Ready-made
  layouts, an editor, and a layout remembered for each game.
- **[Touchpad and keyboard](docs/CONTROLS.md#touchpad-the-phone-as-the-pcs-mouse-and-keyboard):** use the phone as the PC's
  mouse and keyboard, with or without a stream.
- **[Easy scrolling](docs/CONTROLS.md#scrolling):** slide one finger along the edge of the pad, or switch on Scroll mode.
- **[Shortcuts](docs/CONTROLS.md#shortcuts):** big buttons for copy, paste, undo and more, your own shortcuts, and sets that
  switch with the program in front (browser, OBS, DaVinci Resolve, Discord).
- **[Text, clipboard, windows and launcher](docs/CONTROLS.md#text-clipboard-windows-and-launcher):** dictate a sentence to the
  PC, copy between phone and PC, bring a window to the front, open a pinned app.
- **[Remote control](docs/REMOTE.md):** screen brightness, volume for each app, media keys, lock, sleep and shut down, presets
  and schedules, and a live view of the PC's load and temperatures.
- **[Privacy mode](docs/REMOTE.md#privacy-mode):** darkens the PC's screens and mutes the room while your programs keep
  running.
- **[Works away from home](docs/AWAY-FROM-HOME.md)** through Tailscale, without opening any port on your router.
- **[You stay in control](docs/SAFETY.md):** the PC's own mouse and keyboard always win, and **Ctrl+Alt+Shift+P** on the PC
  stops everything the phone is doing.

## Requirements

| | You need |
|---|---|
| **PC** | Windows 11 and a graphics card that can encode video (NVIDIA GTX 10 series or newer, AMD Radeon, or Intel 6th generation or newer) |
| **Phone** | Android 7 or newer, with a screen lock |
| **Network** | Both on the same home network. Away from home: [Tailscale](https://tailscale.com), free for personal use |

## Quick start

The [setup guide](docs/SETUP.md) explains every step and what to do when something goes wrong. In short:

1. **On the PC**, download `PocketPC.exe`, `install-pc.ps1` and `SHA256SUMS.txt` from
   [Releases](https://github.com/alt000007/PocketPC/releases) into your Downloads folder. Then run this in Windows
   PowerShell:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\install-pc.ps1"
   ```

   It installs Sunshine (with `winget`) and PocketPC, and lets PocketPC through the firewall on private networks only.
2. **In the PocketPC window**, let it set up Sunshine, then click **Pair new phone…**.
3. **On the phone**, install `PocketPC.apk` from the same release, tap **+** and scan the QR code.
4. Tap **Desktop** or a game to start streaming.

## Scrolling, shortcuts and modifiers

On the touchpad, everything is under the pad. During a stream, tap **Ctrl** at the top for the shortcuts and **⇅** for
Scroll mode. The [Controls guide](docs/CONTROLS.md#scrolling) has the details.

| To do this | Do this |
|---|---|
| Scroll | Slide along the right edge of the touchpad (sideways: the bottom edge), or tap **Scroll** and use one finger anywhere |
| Send a shortcut | **Shortcuts** → tap it. Hold a button to pin it to the toolbar |
| Use Ctrl, Shift, Alt or Win once | Tap it (blue), then a key, a shortcut or a click |
| Keep it on | Tap it twice (amber, 🔒). Tap again to switch it off |
| Zoom the stream | Spread two fingers. Taps still land where you touch |
| Be exact | **Precise** slows the pointer down, **Nudge** moves it one pixel at a time |

Some choices were made for you. Most can be changed in ⚙ Settings:

- **Scroll strips** are on for the touchpad and off over the stream, where they would cover the picture.
- **Ctrl, Shift, Alt and Win aren't held down on the PC while nothing happens.** They go down around each key, click, drag or
  scroll. A locked one stays down about a second longer, so Alt + Tab, Tab, Tab works.
- **Scrolling doesn't use up a one-time modifier**, because one scroll is many small steps. The next key or click does.
- **Left-handed** mirrors the layout, but the Left, Middle and Right buttons keep their order.
- **Transparency** is for the stream only. On the touchpad there's nothing behind the buttons.
- **Text a password manager marked as private** never leaves the PC's clipboard.
- **Files are pinned to the launcher at the PC** (tray menu). The phone can pin apps and websites.
- **OBS has no standard keys for recording and streaming.** Give them F13 to F24 in OBS, then make your own shortcuts for them.
- **During a stream, one Nudge can be more than one pixel**, depending on the pointer speed in Windows. On the touchpad it's
  exact.

## Security

PocketPC lets a phone control a PC, so it's built to be careful:

- **Only paired phones get in.** A pairing code works once and expires after 5 minutes. You can revoke a phone at any time.
- **Every command needs your passkey:** the phone's fingerprint, face or screen lock.
- **Everything is encrypted**, and the phone only accepts the certificate of the PC it was paired with.
- **Nothing is open to the internet.** PocketPC refuses public addresses and never changes your router.
- **No passwords in plain text**, and every command is written to a log on the PC.

Read the [security design](docs/SECURITY-DESIGN.md) for the details. To report a vulnerability privately, see
[SECURITY.md](SECURITY.md).

### Verifying a download

The installer checks `PocketPC.exe` against `SHA256SUMS.txt` by itself. To also prove that a file was built from this
repository's source code, use the [GitHub CLI](https://cli.github.com):

```
gh attestation verify PocketPC.apk --repo alt000007/PocketPC
```

The test build v0.2.0-rc1 was made under the repository's earlier name, so use `--repo alt000007/PC-emulator` for it.

## Known limits

- **The PC must be on and awake.** PocketPC can't wake it from outside your home yet
  ([why](docs/AWAY-FROM-HOME.md#waking-the-pc-from-outside)).
- **Windows' security screens can't be controlled from the phone.** Administrator prompts, the lock screen and
  Ctrl+Alt+Del need someone at the PC.
- **HDR** needs a phone with an HDR10 screen and a graphics card with a 10-bit encoder. Otherwise the stream is SDR with
  correct colours ([details](docs/HDR.md)).
- **There's no iPhone app.**

## Documentation

| Guide | What's in it |
|---|---|
| [Setup guide](docs/SETUP.md) | Installing, pairing, the first stream, common problems, updating and removing |
| [Controls](docs/CONTROLS.md) | Touchpad, scrolling, shortcuts, game controls, keyboard, orientation and right-click |
| [Remote tab](docs/REMOTE.md) | Brightness, privacy mode, sound, power, presets, status and the self-check |
| [Away from home](docs/AWAY-FROM-HOME.md) | Tailscale, mobile data, and checking that nothing is open to the internet |
| [HDR streaming](docs/HDR.md) | What HDR needs, and fixing washed-out colours |
| [Safety and ways out](docs/SAFETY.md) | The emergency hotkey, safe mode, resetting and restoring settings |

| For developers | What's in it |
|---|---|
| [Security design](docs/SECURITY-DESIGN.md) | Pairing, passkeys, sessions, encryption and administrator mode |
| [Pairing protocol](docs/PAIRING.md) and [Remote API](docs/REMOTE-API.md) | How the phone and the PC talk to each other |
| [Design decisions](docs/DECISIONS.md) | Why things work the way they do |
| [Testing](docs/TESTING.md) | What the tests cover, and how to check PocketPC on your own PC |
| [Releasing](docs/RELEASING.md) | The release signing key and how to publish a version |
| Research: [streaming](docs/RESEARCH.md), [remote control](docs/REMOTE-RESEARCH.md) | The options compared before building |

## Development

```bash
# PC program: builds on any system, runs on Windows only (.NET 10)
cd pc
dotnet test tests/PocketPC.Core.Tests
dotnet publish src/PocketPC.Companion -c Release -o out    # creates out/PocketPC.exe

# PC program without a window, with a simulated Sunshine (prints a pairing link)
dotnet run --project tools/PocketPC.TestHost -- --port 47880

# Phone app: needs Android SDK 37 and NDK 29.0.14206865, or open android/ in Android Studio
cd android
./gradlew assembleNonRootDebug

# Pairing protocol tests: no Android SDK needed
cd android/pocketpc-core
../gradlew test
```

To run the phone and PC interoperability tests too, start the test host with `--uri-file /path/to/uri.txt` and set
`POCKETPC_TESTHOST_URI_FILE` to the same path.

| Folder | What's in it |
|---|---|
| `pc/src/PocketPC.Core` | Pairing, the phone API, devices, the Sunshine client and the Remote features |
| `pc/src/PocketPC.Companion` | The Windows tray program |
| `pc/tools/PocketPC.TestHost` | The windowless test version |
| `pc/tests` | The PC tests |
| `android/` | The phone app (a Moonlight fork) and `pocketpc-core`, the pairing protocol |
| `scripts/` | The PC installer, the hardware check and release checks |

## Planned

- Stream quality that adapts to the connection by itself
- A game launcher with a profile for each game
- Waking the PC from outside the home
- Running light Windows programs on the phone itself, without a PC (Wine with Box64 or FEX)

## License and credits

PocketPC is licensed under the [GPL-3.0](LICENSE). It's built on:

- [Moonlight for Android](https://github.com/moonlight-stream/moonlight-android) (GPL-3.0)
- [Sunshine](https://github.com/LizardByte/Sunshine) (GPL-3.0, installed separately and unmodified)
- [QRCoder](https://github.com/codebude/QRCoder) (MIT)
- [zxing-android-embedded](https://github.com/journeyapps/zxing-android-embedded) (Apache-2.0)

PocketPC is an independent project, not affiliated with Microsoft, Sunshine or Moonlight.
