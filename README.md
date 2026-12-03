# PocketPC

Use your Windows PC and play PC games on your Android phone:

1. **Stream from your PC** (main mode), built on Sunshine + Moonlight.
2. **Run Windows programs locally on the phone**, built on Wine + Box64/FEX (Winlator-based). *(Coming in a later step.)*

## Status

| Step | State |
|---|---|
| 0. Research report | ✅ [docs/RESEARCH.md](docs/RESEARCH.md) (includes decisions for your phone and Roblox) |
| 1. PC companion + pairing | ✅ this version |
| 2. Streaming with auto quality | next |
| 3. Touch controls + editor | – |
| 4. Game launcher + profiles | – |
| 5. Wake-on-LAN + remote access | – |
| 6. Local mode (Mode 2) | – |
| 7. Extras | – |
| 8. Polish | – |

### What works now
- **PC tray app.** It shows a pairing QR code, lists paired phones with a **Revoke** button, can start with Windows, and sets up Sunshine's login for you.
- **Phone app.** Tap **+** → **Scan QR code**. The phone pairs with the PC, then sets up streaming with no PIN typing. After that you see the PC's apps (Desktop, Steam Big Picture…) and can stream them. Streaming itself is Moonlight's proven engine, so it already works with this version.
- **No-camera fallback.** Type the PC's address and the code instead of scanning.
- **Revoking** a phone on the PC blocks it right away and ends its stream.

## Remote tab (PCRemote): control your PC's settings from the phone

A **Remote** tab is being added to both PocketPC apps. It will control screen brightness and monitor power, sound
(including Sonar), keep-awake and power actions, presets and a status panel, at home and through Tailscale.
Its key feature is **privacy mode**: it darkens your screens through the monitors' own hardware controls (DDC/CI)
and lowers the sound. The PC keeps working and stays unlocked, and screen capture still sees the desktop.

| Step | State |
|---|---|
| 0. Research report + hardware check | ✅ [docs/REMOTE-RESEARCH.md](docs/REMOTE-RESEARCH.md), approved, with your results |
| 1. Remote API + Remote screen | ✅ ([protocol](docs/REMOTE-API.md)) |
| 2. Brightness, contrast, monitor on/off (DDC/CI) | ✅ this version |
| 3. Privacy mode | next |
| 4–9. Sound, power, presets, status, remote access, polish | – |

### What works now (Remote)
- **Phone:** a new **Remote** button (sliders icon) next to Settings and Help opens the Remote screen. It shows:
  - which PC it controls, with **Change** if you paired more than one
  - whether it's connected on your home network or through Tailscale
  - **Test connection**, which shows how fast the PC answers
  - **Screens:** brightness, contrast and an on/off switch for each monitor that supports hardware control
    (DDC/CI), plus an **All screens** brightness slider when there are two or more. A monitor without DDC/CI says so
    and tells you where to switch it on. **Find screens again** rescans after you plug in a monitor or change its menu.
  - the coming sections (privacy mode, sound, power, status)
- **Live connection:** while the screen is open, the PC pushes every change to the phone. Nothing is polled.
  Leaving the screen closes the connection, and the phone reconnects by itself if it drops.
- **PC:** the PocketPC window has a **Remote** column and an **Allow Remote control / Turn off Remote control** button
  for each phone. Turning it off blocks only the Remote screen: streaming keeps working. The phone's open Remote
  screen is disconnected right away.
- **Command log:** every command, and every refused attempt, is written to `%LOCALAPPDATA%\PocketPC\commands.log`.
  Open it from the tray menu or the window (**Command log…**).
- **Screens on the PC:** the companion finds your monitors when it starts and again whenever Windows reports a display
  change, so the phone's list stays current. Monitor "off" is the monitor's own standby (DDC/CI): Windows stays
  unlocked and awake, and your programs keep running.
- **Your MSI MAG 242F** gave no DDC/CI answer in the hardware check, so for now the phone shows it without sliders.
  If its on-screen menu has a **DDC/CI** option (often under *Settings*), switch it on and tap **Find screens again**.
  If it still doesn't answer, privacy mode (next step) will hide it with a black window that screen capture
  doesn't see. To see what the PC finds, run `PocketPC.exe --list-monitors` and open
  `%TEMP%\pocketpc-monitors.json`.

**Hardware check (on the PC).** It's read-only, except for two short monitor tests that ask first and undo themselves.
You ran version 1; please run it once more (version 2 reports why your monitor doesn't answer DDC/CI):
```powershell
irm https://raw.githubusercontent.com/alt000007/PC-emulator/claude/pcremote-phone-control-wjuluo/scripts/check-remote-hardware.ps1 -OutFile check.ps1
powershell -ExecutionPolicy Bypass -File .\check.ps1
```
The result is saved to your Desktop as `PocketPC-hardware-check.txt` and copied to the clipboard.

## Quick start

### On the PC (once)
1. Open this repository's **Actions** tab, open the latest green run, and download **PocketPC-Windows** (or take it from **Releases**). Unzip it.
2. Right-click `install-pc.ps1` → **Run with PowerShell** and approve the admin prompt. It:
   - installs **Sunshine** (with `winget`)
   - installs PocketPC into your user folder and adds a Start-menu shortcut
   - allows PocketPC through the firewall on **private (home) networks only**
3. The PocketPC window opens:
   - At **Sunshine: first-time setup needed**, click **Set up automatically…** → **Create a login for me**.
   - If you already use Sunshine, enter its login instead.

### On the phone
1. Download **PocketPC-Android** from the same Actions run, then open `PocketPC.apk` on the phone to install it. Allow "install unknown apps" when asked.
2. On the PC, click **Pair new phone…**. On the phone, open **PocketPC**, tap **+** → **Scan QR code**.
3. Wait for "Paired with …". Then tap **Desktop** (or a game) to stream.

## Your phone (Redmi Note 14 4G) and Roblox
- **Streaming:** fully supported (hardware HEVC/H.264). Defaults will be 1080p, 60 fps, HEVC.
- **Roblox:** play it by **streaming**. It runs on your real PC, so its anti-cheat works and you get PC graphics. Running the Windows version of Roblox on the phone (Mode 2) isn't possible: Roblox blocks Wine, and we won't work around that. Without the PC, use the official Roblox Android app.
- **Mode 2 on this phone:** expect only light programs. Its Mali GPU can't use the fast Turnip driver. Details are in [docs/RESEARCH.md](docs/RESEARCH.md#6-decisions-after-your-answers).

## Security
- **Pairing is required for every phone.**
  - Pairing only works while the PC's pairing window is open.
  - The code is used once, expires after 5 minutes, and is locked after 5 wrong tries.
  - The QR code pins the PC's certificate.
- **All traffic is encrypted** (mutual TLS for the companion, Sunshine's encrypted stream for video, audio and input). The phone's private key stays in the Android Keystore.
- **Nothing is exposed to the internet.**
  - The companion drops connections from public IP addresses before TLS starts.
  - Its firewall rule only covers private networks.
  - There is no UPnP and no port forwarding.
- **No passwords are stored in plain text.** The Sunshine login and the PC's key are encrypted with Windows DPAPI for your user. You sign in to Steam and other game launchers yourself; PocketPC never sees those passwords.
- Protocol details: [docs/PAIRING.md](docs/PAIRING.md).

## Judgment calls (sensible defaults, change any time)
1. **Phone app = fork of Moonlight for Android v12.2 (GPL-3.0).** This reuses its proven streaming engine, which makes the phone app GPL-3.0 as well. New phone code is Java, to match Moonlight's code. See [android/UPSTREAM.md](android/UPSTREAM.md).
2. **Sunshine isn't forked; the companion controls it** through Sunshine's local admin API. On a fresh Sunshine install, the companion creates a strong random admin login and keeps it encrypted.
3. **Companion port: TCP 47880.** Home network and Tailscale addresses only.
4. **Pairing code:** 12 characters (60 bits), shown as `XXXX-XXXX-XXXX`. Valid for 5 minutes and up to 5 wrong attempts.
5. **One-tap streaming pairing** finds the phone's Sunshine request by the phone's IP address. If something fails halfway, pairing again replaces the old entry.
6. **Revoking on Sunshine versions older than 2026.9** can't end just one phone's stream. In that case it closes the running game for everyone.
7. **App id `com.pocketpc.app`, minimum Android 7.0** (the QR scanner needs it).
8. **CI APKs are signed with a committed, non-secret key** (`android/app/debug-shared.keystore`). That lets each new build install over the previous one. It must never be used for a store release.
9. **PC app:** .NET 10 (LTS) WinForms, published as a single self-contained `PocketPC.exe` (about 64 MB), so you don't need to install .NET. Settings and logs are in `%LOCALAPPDATA%\PocketPC`.
10. **Remote access will use Tailscale** (your answer: "do what you think is best").
11. **Remote's live connection uses Server-Sent Events**, not WebSockets. Updates only flow from the PC to the phone
    (commands are normal requests), so plain HTTPS is enough. It runs on the same mutual-TLS connection and needs no
    extra library on the phone.
12. **"Allow Remote control" starts on** for every paired phone, including phones paired before this version. You can
    turn it off per phone in the PocketPC window.
13. **Command limits per phone:** 40 at once, then 20 per second. Sliders send far fewer. If a phone floods the PC,
    the refusals are logged once per 10 seconds, so the log stays readable.
14. **Command log:** 1 MB per file, 5 files kept (about 10,000 commands). It also records the live connection
    opening and closing, and changes to "Allow Remote control".
15. **The Remote button sits in the phone app's top bar**, next to Settings and Help. That keeps Moonlight's own
    screens unchanged: no new tab bar, just one button.
16. **Monitor "off" uses DDC/CI standby (value 04) when the monitor lists it**, otherwise "off" (05). Standby wakes up
    more reliably when you turn the monitor back on from the phone. Some DisplayPort monitors disappear from
    Windows while in standby; the phone warns about this on DisplayPort screens, and moving the mouse brings them
    back.
17. **DDC/CI writes are queued per monitor with 50 ms between them**, and only the latest value of a slider is written
    next. The phone sends at most one slider value every 150 ms, plus the final one when you let go. Monitors
    are slow and some lock up when flooded.
18. **Monitor ids are a hash of Windows' device path** (`m` + 10 hex digits). The id stays the same across restarts
    as long as the monitor stays on the same port, so presets (step 6) can refer to "the left screen".
19. **Rescans:** 2 s after Windows reports a display change (it sends bursts), and 3 s after a monitor is turned back
    on (it may come back with new handles).
20. **`PocketPC.exe --list-monitors [file]`** writes what the companion sees (monitors, DDC/CI support and the reason
    when there is none) to a JSON file, for troubleshooting. CI runs it on Windows to check the Windows structure
    layouts.

## Tests

| Requirement | How it's checked |
|---|---|
| Pairing | Automated: C# tests (`pc/tests`, run on Windows in CI) plus Java tests. **Interop:** CI pairs the Java phone client with the real C# companion over mutual TLS (QR and typed code, wrong code, impostor PC, unknown phone). |
| Revoking blocks immediately | Automated: the very next request on the same connection gets `403`, and the Sunshine client is disabled and unpaired. |
| Launching a game and streaming at stable FPS on home Wi-Fi | **Manual**, needs your PC and phone: pair, tap Desktop, turn on Moonlight's performance overlay. Auto quality comes in step 2. |
| Remote: unpaired phones are refused | Automated (C# and Java ↔ C# interop): state, commands and the live connection all answer `403 not_paired`, and the attempt is logged. |
| Remote: revoked phones are blocked | Automated: the live connection gets `bye: revoked` and closes, and the next request gets `403`. "Allow Remote control" off does the same for the Remote screen only; streaming still works. |
| Remote: every command is logged | Automated: successful, unknown, invalid, failed and refused commands each produce one log line. Also tested: rotation (5 × 1 MB), the rate limit, and that lines can't be forged with newlines. |
| Remote screen on the phone | **Manual:** open Remote, check "Connected on your home network", tap **Test connection**, then look at **Command log…** on the PC. |
| Screens: brightness, contrast, on/off | Automated (C#, with a simulated monitor set): percent ↔ the monitor's own scale, "all" skipping monitors without DDC/CI, clear errors, a dragged slider writing only the latest value, standby/on values, a refused write reported and cleared, rescans. Capabilities-string parsing is tested on real-world formats. CI also runs the real Windows monitor scan. **Manual:** on your PC, move the sliders and turn a DDC/CI monitor off and on. |

## Development

```bash
# PC side (any OS; the tray app builds everywhere but only runs on Windows)
cd pc
dotnet test tests/PocketPC.Core.Tests
dotnet publish src/PocketPC.Companion -c Release -o out    # → out/PocketPC.exe

# Headless companion with a simulated Sunshine (prints a pairing link)
dotnet run --project tools/PocketPC.TestHost -- --port 47880

# Phone pairing protocol (no Android SDK needed); add the env var to run interop tests
cd android/pocketpc-core
POCKETPC_TESTHOST_URI_FILE=/path/to/uri.txt ../gradlew test   # TestHost --uri-file writes it

# Phone app (needs Android SDK 37 + NDK 29.0.14206865, or just open android/ in Android Studio)
cd android && ./gradlew assembleNonRootDebug
```

### Layout
```
pc/src/PocketPC.Core         pairing, phone API (Kestrel, mutual TLS), devices, Sunshine API client, Remote (commands, live state, command log)
pc/src/PocketPC.Companion    Windows tray app (WinForms)
pc/tools/PocketPC.TestHost   headless companion for CI/dev
pc/tests                     xUnit tests
android/                     phone app (Moonlight fork) + pocketpc-core (pairing protocol)
scripts/install-pc.ps1       PC installer
scripts/check-remote-hardware.ps1  hardware check for the Remote tab (monitors/DDC/CI, sound, Sonar, Tailscale, OBS)
docs/                        research reports (streaming, Remote tab), pairing and Remote protocols
```

## License and credits
GPL-3.0 (see [LICENSE](LICENSE)). Built on:
- [Moonlight for Android](https://github.com/moonlight-stream/moonlight-android) (GPL-3.0)
- [Sunshine](https://github.com/LizardByte/Sunshine) (GPL-3.0, installed separately, unmodified)
- [QRCoder](https://github.com/codebude/QRCoder) (MIT)
- [zxing-android-embedded](https://github.com/journeyapps/zxing-android-embedded) (Apache-2.0)
