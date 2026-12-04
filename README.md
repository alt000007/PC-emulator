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

Both PocketPC apps have a **Remote** tab. It controls screen brightness and monitor power, sound (including Sonar),
keep-awake and power actions, presets and a status panel, at home and through Tailscale.
Its key feature is **privacy mode**: it darkens your screens through the monitors' own hardware controls (DDC/CI),
or a black window that screen capture doesn't see, and mutes the room (and, if you like, switches the RGB lighting
off). The PC keeps working and stays unlocked, and screen capture still sees the desktop.

| Step | State |
|---|---|
| 0. Research report + hardware check | ✅ [docs/REMOTE-RESEARCH.md](docs/REMOTE-RESEARCH.md), approved, with your results |
| 1. Remote API + Remote screen | ✅ ([protocol](docs/REMOTE-API.md)) |
| 2. Brightness, contrast, monitor on/off (DDC/CI) | ✅ |
| 3. Privacy mode | ✅ |
| 4. Sound (volume, cap, apps, outputs, Sonar, media) + muting the room in privacy mode | ✅ |
| 5. Power and system (keep awake, lock/sleep/restart/shutdown, night light, Do Not Disturb) | ✅ |
| 6. Presets (Away, Night, Normal), schedules, auto-Away | ✅ |
| 7. Status (CPU, RAM, GPU, temperatures, OBS live, StreamPilot, Peek) | ✅ |
| 8. Remote access away from home (Tailscale) | ✅ |
| 9. Polish (measured idle CPU/RAM, RGB off, a checklist for your PC) | ✅ this version |

### What works now (Remote)
- **Phone:** a new **Remote** button (sliders icon) next to Settings and Help opens the Remote screen. It shows:
  - which PC it controls, with **Change** if you paired more than one
  - whether it's connected on your home network or through Tailscale
  - **Test connection**, which shows how fast the PC answers
  - **Privacy mode:** **Hide the screens** hides every monitor from the room and mutes the room; **tap to restore**
    puts back brightness, contrast, power and sound exactly as they were. Each monitor shows how it's hidden, with
    **Change** to pick another way. **Mute the room sound too** can be switched off, and **Switch the RGB lighting off
    too** switched on (SteelSeries GG and Logitech G HUB).
  - **Presets:** see [Presets and schedules](#presets-and-schedules) below
  - **Screens:** brightness, contrast and an on/off switch for each monitor that supports hardware control
    (DDC/CI), plus an **All screens** brightness slider when there are two or more. A monitor without DDC/CI says so
    and tells you where to switch it on. **Find screens again** rescans after you plug in a monitor or change its menu.
  - **Sound:** see [Sound](#sound) below
  - **Power:** see [Power](#power) below
  - **Status:** see [Status](#status) below
  - **Away from home:** see [Away from home (Tailscale)](#away-from-home-tailscale) below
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
  If it still doesn't answer, privacy mode hides it with a black window that screen capture doesn't see.
  To see what the PC finds, run `PocketPC.exe --list-monitors` and open `%TEMP%\pocketpc-monitors.json`.

### Privacy mode
Hides the screens from the room while the PC keeps working. Windows stays unlocked and awake, and screen capture
(Claude computer use, OBS, screenshots) still sees the real desktop. Each monitor gets the best method it supports:

| Monitor | Method | What the room sees |
|---|---|---|
| DDC/CI with "off", on HDMI/DVI/VGA | **Screen off**: the monitor's own standby | Black, backlight off |
| DDC/CI on DisplayPort (or one that disconnected in standby before) | **Dimmed + black cover**: brightness and contrast 0, plus the cover window | Black, very faint glow |
| No DDC/CI (**your MSI MAG 242F** for now) | **Black cover**: a black window on top that screen capture doesn't see | Black, backlight still on (faint glow) |

- **Exact restore:** before changing anything, the values are saved to `%LOCALAPPDATA%\PocketPC\privacy.json` in each
  monitor's own scale. Turning privacy mode off puts them back exactly. A monitor that was already off stays off.
- **Survives restarts:** if the PC or PocketPC restarts while it's on, it stays on (you're probably away), and turning
  it off later still restores the values from before.
- **Stays hidden:** Windows is asked to keep the signal on (no blanking, screensaver, lock screen or sleep). Every 30 s
  the companion checks the DDC/CI monitors and hides any that woke up or brightened by themselves. Plugging in or
  rearranging monitors re-applies it, new monitors included.
- **Simulated input doesn't bring the screens back:** standby and dimming happen inside the monitor, so Windows has
  nothing to wake. The cover lets every click through to the apps underneath and never takes focus.
- **At the PC:** press **Ctrl+Alt+Shift+P** to end privacy mode. The tray menu has **Privacy mode** and **Test privacy
  mode (15 s)**, which hides the screens for 15 seconds and then restores them. **Quit PocketPC** turns it off first.
- **Command log:** turning it on or off from the phone, the tray, the hotkey or the test is logged.
- **What the cover can't hide:** the Start menu, notifications, admin (UAC) prompts and full-screen games can appear on
  top of it. It goes back on top whenever another window comes to the front.
- **Sound:** the outputs the room hears are muted and kept muted (one unmuted at the PC is muted again at once, and
  headphones plugged in meanwhile are muted too). Streams, OBS and recordings still get the sound. Turning privacy
  mode off unmutes only what wasn't muted before. Switch **Mute the room sound too** off to leave the sound alone.
- **RGB lighting (optional, off by default):** switch on **Switch the RGB lighting off too** and privacy mode also
  turns your SteelSeries and Logitech lighting black. PocketPC asks SteelSeries GG and Logitech G HUB to show black, the
  way a game asks them to light up, and lets go when privacy mode ends: each app then shows your own lighting again
  (SteelSeries within 15 seconds). Nothing in GG or G HUB is changed. The phone says if one of them didn't switch off:
  GG must be running, and in G HUB **Settings → Allow games & applications to control illumination** must be on. To
  try it at the PC, close PocketPC and run `PocketPC.exe --test-lights` (the lights go dark for 10 seconds; the result
  is in `%TEMP%\pocketpc-lights.json`).

### Sound
- **Volume:** the main slider is the output you actually hear. With Sonar running, that's the real device Sonar plays
  on (your MAG 242F or headphones), not "Sonar - Gaming", whose Windows volume only scales the game channel.
- **Plays on:** pick the output. With Sonar running, Sonar's output moves (Sonar's mixes and your stream keep
  working); **Change Windows' default output instead…** is there too. Without Sonar, Windows' default changes.
- **Volume cap:** **Cap the room's volume** + **Never louder than X %** (default 40 %). It applies to the outputs the
  room hears, after every mixer, so the volume keys, an app, a game or Sonar can't get past it. Off until you turn it on.
- **Sonar:** every channel (Master, Game, Chat, Media, Aux, Microphone) with **you hear** volume and mute and, in
  Streamer mode, the **stream** volume. Read every 2 s, only while the Remote screen is open.
- **Apps:** each app's volume and mute (all its outputs at once), playing apps first.
- **Outputs:** every output with volume, mute and **The room hears this**. PocketPC guesses it from the driver: real
  devices (HD Audio, HDMI, S/PDIF, USB, Bluetooth) yes, virtual ones (Sonar, Voicemeeter, VB-Cable) no.
- **Media:** what's playing (app, title, artist) with previous, play/pause and next, through Windows' media sessions.
- To see what the PC finds, run `PocketPC.exe --test-sound` and open `%TEMP%\pocketpc-sound.json`. It changes nothing.

### Power
- **Keep the PC awake:** for 30 minutes, 1, 2 or 4 hours, or until you switch it off. The PC won't sleep; the screens
  can still turn off (or stay hidden by privacy mode). It carries on after PocketPC or Windows restarts, unless its
  time ran out meanwhile.
- **Lock, Sleep, Restart, Shut down:** the phone asks first ("Shut down the PC?", with what it means), then the PC shows
  **Shutting down in 10 s (asked by your phone) – Cancel** on top of everything. **Cancel** works on the phone and at the
  PC (closing the notice or pressing Esc cancels too). One action at a time. If Windows refuses, the phone says so.
- **Night light** and **Do Not Disturb** (Windows' notifications off: no banners, no notification sounds). A switch is
  hidden when this Windows doesn't offer it.
- Everything is in the command log, including the countdown's end: `PC (countdown) | - | power.shutdown | done (asked by Pixel)`.
- To see what the PC finds, run `PocketPC.exe --test-power` and open `%TEMP%\pocketpc-power.json`. It changes nothing.

### Presets and schedules
- **Away, Night, Normal:** one tap each on the phone, or from the tray menu (**Presets**). Out of the box:
  - **Away:** privacy mode on, volume cap 20 %, keep the PC awake.
  - **Night:** brightness 30 % (screens with hardware control), volume cap 30 %, night light on.
  - **Normal:** privacy mode off, no cap, keep awake off, night light off. **Save current as Normal** makes it your
    usual values instead: each screen's brightness, the volume, the cap, keep awake, night light and Do Not Disturb.
- **Edit** shows what a preset changes; each setting can be **Leave as it is**. **Reset to default** brings back the
  values above. Presets are kept on the PC, so they're the same on every paired phone.
- If something can't be applied, the rest still is, and the phone says what was skipped and why (for example
  "brightness (privacy mode is on)" or "brightness (no hardware control)" for your MAG 242F for now).
- **Schedules** run on the PC, so they work with the phone off. Two come switched off: **Night at 23:00** and **Normal at
  08:00**, every day. Switch them on, change the preset, time or days, or add your own (up to 20). If the PC is asleep
  when one is due, that run is skipped rather than done when it wakes.
- **Auto-Away** (off by default, a setting of this phone): when the phone can no longer reach the PC on your home
  network but still can through Tailscale, it applies **Away** 5 minutes later. It's checked only when Android reports
  a network change: no location, no polling. Coming home doesn't turn privacy mode off; one tap does. On Xiaomi/HyperOS,
  set PocketPC's battery saver to **No restrictions** and allow **Autostart**, or Android may not run the check.
- Everything is in the command log: `Pixel | … | presets.apply {"preset":"away"} | ok`, and for schedules
  `PC (schedule) | - | presets.apply night | ok: skipped brightness: no_ddc`.

### Status
- **CPU, memory and GPU:** load in percent (GPU like Task Manager: its busiest engine), memory used of total, video
  memory used, and temperatures. Updated every 2 seconds while the Remote screen is open. When no phone has it open,
  the PC measures nothing at all.
- **Temperatures:** the GPU's comes from its driver through Windows (when the driver reports it, like Task Manager).
  Windows doesn't report the CPU's, so it shows when **LibreHardwareMonitor** or **HWiNFO** (with *Shared Memory
  Support* on) is running on the PC; the phone says which one it came from, or how to get it.
- **OBS:** **Live**, **Recording**, or why PocketPC can't tell (OBS not running, its WebSocket server off, password
  refused). PocketPC uses OBS's built-in WebSocket server (Tools › WebSocket Server Settings in OBS 28 or later) and
  reads the password from OBS's own settings each time it connects; it never stores it or sends it to the phone. OBS
  only tells PocketPC when streaming or recording starts or stops: nothing is polled.
- **While OBS is live or recording, the privacy mode panel warns** that the stream still shows the desktop: privacy
  mode hides the screens from the room only.
- **StreamPilot:** running or not.
- **Peek** (off by default): one small screenshot of all the screens per tap, to check on a download or a render.
  Only the PC can allow it: tray icon › **Allow Peek (phone sees a screenshot)**. It shows the real desktop also in
  privacy mode, the phone keeps it only on screen (gone when you leave the Remote screen), and every Peek is logged:
  `Pixel [0123abcd] | … | status.peek {"maxWidth":960} | ok: screenshot sent (960×270) | 85 ms`.
- To see what the PC finds, run `PocketPC.exe --test-status` and open `%TEMP%\pocketpc-status.json`: two readings,
  which CPU temperature tool it found, whether OBS's WebSocket settings were found (never the password) and the size
  of a test Peek. It changes nothing.

### Away from home (Tailscale)
Away from home, the phone reaches the PC through **Tailscale**: a private network between your own devices. Nothing is
opened on your router, and the free Personal plan is enough. Setup, once:
1. **Install Tailscale on the PC** ([tailscale.com/download](https://tailscale.com/download)) and sign in. It starts
   with Windows.
2. **Install Tailscale on the phone** (Play Store) and sign in to the **same account**. Leave it connected (on
   HyperOS, also allow it **Autostart** and set its battery saver to **No restrictions**).
3. In the **Tailscale admin console** (login.tailscale.com → Machines), open the PC → **⋯** → **Disable key expiry**.
   Otherwise the PC drops off every few months until you sign in again at it.
4. **Open the Remote screen once at home.** The phone learns the PC's Tailscale address from the PC (no need to pair
   again), and the **Away from home** section shows **Ready** after you tap **Test through Tailscale**.

What the phone shows:
- **Away from home** section: whether Tailscale on the PC is connected (or why not: switched off, signed out, not
  installed…), the PC's Tailscale name and address, a warning when its key is about to expire, and when this phone last
  got through. **Test through Tailscale** connects through the Tailscale address only (it works from home too, with
  Tailscale on), and the ping shows in the command log with the 100.x address it came from.
- The top line says **Connected on your home network** or **Connected through Tailscale**. At home the phone always
  tries the home address first; on mobile data it tries Tailscale first, so connecting away doesn't wait for the home
  address to time out.
- If the test fails while Tailscale is connected on both: on the PC, open Settings → Network & internet → Tailscale and
  make sure it's a **Private** network (PocketPC's firewall rule only opens on private networks; Tailscale normally sets
  this itself).
- To see what the PC finds, run `PocketPC.exe --test-access` and open `%TEMP%\pocketpc-access.json`.

### How much CPU and memory PocketPC uses
Measured by CI on GitHub's 4-core Windows machine (Windows Server 2025, the same core as Windows 11 24H2), with
`PocketPC.exe --measure 45`: the whole companion (tray icon, server and every Remote feature), 45 s per phase.

| Phase | CPU (one core = 100 %) | CPU (Task Manager, whole PC) | Private memory |
|---|---|---|---|
| Idle, just after start-up | 0.24 % | 0.06 % | 81 MB |
| A phone has the Remote screen open (status every 2 s) | 1.1 % | 0.28 % | 89 MB |
| Phone gone, OBS grace period (30 s) | 0.10 % | 0.03 % | 88 MB |
| Idle again | **0.07 %** | **0.02 %** | **87 MB** |

- **Idle means nothing polls.** Monitors, sound, network and display changes come as Windows events, and a schedule
  just waits for its time. Status, Sonar and OBS are only read while a phone watches. Privacy mode's 30 s monitor
  check and RGB off's 5 s reminder only run while privacy mode is on. The main window refreshes Sunshine's state only
  while it's open.
- **Memory:** private memory is what PocketPC itself holds (the .NET runtime, WinForms and the encrypted web server).
  Task Manager's **Memory** column shows about that much or less (only what's in RAM right now). The working set,
  which also counts shared system libraries, was 110–220 MB, and Windows trims it while PocketPC is idle.
- Run `PocketPC.exe --measure` on your own PC to compare (about 5 minutes; close PocketPC first).

### Try it on your PC
Everything below has been checked automatically, but only your PC has your monitor, Sonar, OBS, lighting and
Tailscale. Quit PocketPC from the tray first, then open a terminal in PocketPC's folder. Each check writes its result to
`%TEMP%` (paste it to me if something looks wrong). None of them changes anything for good.

| Run | What it checks | Result file |
|---|---|---|
| The hardware check (below), then look in the monitor's own menu for **DDC/CI** | why the MAG 242F doesn't answer DDC/CI | Desktop: `PocketPC-hardware-check.txt` |
| `PocketPC.exe --list-monitors` | what PocketPC sees of the monitors | `pocketpc-monitors.json` |
| `PocketPC.exe --test-sound` | outputs, apps, media and Sonar | `pocketpc-sound.json` |
| `PocketPC.exe --test-power` | night light, Do Not Disturb, keep awake | `pocketpc-power.json` |
| `PocketPC.exe --test-status` (start OBS, and LibreHardwareMonitor or HWiNFO, first) | CPU/GPU load and temperatures, OBS | `pocketpc-status.json` |
| `PocketPC.exe --test-access` (after installing Tailscale) | Tailscale on the PC | `pocketpc-access.json` |
| `PocketPC.exe --test-lights` | SteelSeries and Logitech lighting go dark for 10 s, then come back | `pocketpc-lights.json` |
| `PocketPC.exe --measure` (about 5 minutes) | PocketPC's CPU and memory on your PC | `pocketpc-measure.json` |

Then start PocketPC again and, on the phone:
1. Tray → **Test privacy mode (15 s)** first, then **Hide the screens** on the phone. While hidden, take a screenshot
   or look at OBS's preview: it should show the desktop. **Tap to restore**.
2. Set a volume cap and press the volume keys on the PC; move the app and Sonar sliders; switch outputs.
3. **Lock** with a countdown and cancel it on the phone, then at the PC; switch night light and Do Not Disturb.
4. Tap each preset and check the command log (tray → **Command log…**).
5. Start streaming or recording in OBS: the status panel says **Live** and privacy mode warns.
6. Tray → **Allow Peek (phone sees a screenshot)**, then **Peek at the screens** on the phone.
7. After the Tailscale setup above: **Test through Tailscale**, then switch the phone's Wi-Fi off and use the Remote
   screen on mobile data. With auto-Away on, the PC should go to Away about 5 minutes after you leave.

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
  - There is no UPnP and no port forwarding. Away from home it works only through Tailscale.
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
21. **Privacy mode never puts DisplayPort monitors in standby by default.** Many disconnect from Windows in standby,
    and Windows then moves your windows, which breaks automation that clicks by position. They get **dimmed + black
    cover** instead. Any other monitor that disconnects within 90 s of standby is remembered and treated the same way.
    You can still choose **screen off** per monitor.
22. **The cover window is 99.6 % opaque (alpha 254), not 100 %.** It looks black, but Chrome, Edge and other
    Chromium-based apps stop drawing windows they think are fully covered by an opaque window, which would freeze
    what screen capture sees of them.
23. **Ctrl+Alt+Shift+P ends privacy mode at the PC.** It's registered only while privacy mode is on, so it doesn't take
    the combination away from other programs the rest of the time.
24. **Phone screen controls are paused while privacy mode is on** (`privacy_on`). Otherwise a change made meanwhile
    would be overwritten by the restore, or the restore would be wrong.
25. **Quitting PocketPC from the tray turns privacy mode off**: you're at the PC. A Windows restart or a crash keeps it
    on.
26. **Privacy mode on the phone is one tap, both ways**, with no confirmation: it's harmless and fully undoable.
27. **"The room" is the real outputs**: anything with hardware behind it (HD Audio, including the monitor's HDMI audio,
    S/PDIF, USB, Bluetooth). Virtual outputs (Sonar, Voicemeeter, VB-Cable) only pass sound on. The companion asks
    Windows which driver each output ends in (software drivers are "root" devices), with known virtual names as a
    fallback. Each output's guess can be changed on the phone.
28. **The cap and privacy mode's mute act on the room outputs**, after every mixer. With Sonar, games and apps play
    into Sonar's devices and Sonar plays into your real device, so muting or capping that one covers everything you'd
    hear, while Sonar's stream mix, OBS and recordings keep the sound. Exception: a program that uses a device in
    exclusive mode, or Voicemeeter using its "KS" driver path, bypasses Windows' volume. You don't use Voicemeeter,
    so PocketPC has no Voicemeeter support: its devices are listed as virtual outputs and never treated as the room.
29. **The cap is off until you turn it on; 40 % when you do**, minimum 5 %. It's enforced on Windows' own change
    notifications (no polling): the volume is put back at once when anything turns a room output up past the cap.
30. **Privacy mode mutes the room by default** (your Step 0 choice). The mute states are saved to
    `%LOCALAPPDATA%\PocketPC\sound.json` before anything is muted, and survive restarts. From the phone, unmuting a
    room output is refused while it's on (`privacy_on`); at the PC, press Ctrl+Alt+Shift+P.
31. **The output switch moves Sonar's output when Sonar runs**, not Windows' default: switching Windows away from
    Sonar would bypass Sonar's mixes and your stream audio. Windows' default output is changed for all three roles
    (console, multimedia, communications), like the Windows sound settings do.
32. **Sonar's API is unofficial** (community-documented). All its routes are in one file
    (`pc/src/PocketPC.Core/Remote/Sound/SonarClient.cs`). The companion finds Sonar through SteelSeries GG's
    `coreProps.json`, talks to it only on this PC (loopback addresses), accepts GG's self-signed certificate only
    there, and opens a new connection per request (Sonar's server hangs on reused ones). If a GG update changes a route,
    the phone says Sonar needs a PocketPC update and everything else keeps working. If Sonar's device ids turn out to
    differ from Windows' ones, the output is matched by name.
33. **Per-app volume groups an app's sessions** (Chrome may play on Sonar's Media and Gaming devices at once). The
    slider shows the loudest and sets them all. App names come from the app's own session name, else its file
    description, else its file name.
34. **Media keys use Windows' media sessions** (what the volume flyout shows): Spotify, browsers, Media Player and other
    apps that register. A game's own music isn't one.
35. **`PocketPC.exe --test-sound [file]`** writes what the companion sees (outputs and the driver each ends in, apps,
    media, Sonar) to `%TEMP%\pocketpc-sound.json`. It only writes each volume back with the value it just read.
36. **Every power action asks on the phone, then counts down 10 s on the PC**, lock included, so whoever is at the PC
    can stop it. Only one can count down at a time. The API accepts 5–120 s; the phone uses 10. Closing the PC's
    notice (Cancel, X or Esc) cancels, and quitting PocketPC during a countdown cancels it too.
37. **Restart and shut down are graceful:** apps are asked to close and can save; only apps that don't answer are
    closed. An app that refuses (unsaved work) can still hold it up on Windows' "apps are preventing shutdown" screen,
    which the phone can't see. That's safer than forcing it.
38. **Sleep is plain sleep, never hibernate,** with wake events left on (so Wake-on-LAN and scheduled wake-ups still
    work). Windows' own settings decide if it hibernates later.
39. **Keep awake is a Windows power request** (it shows in `powercfg /requests` as PocketPC), the same mechanism video
    players use. It's dropped when PocketPC quits and taken up again when it starts; it doesn't keep the screens on.
40. **Night light has no Windows API.** PocketPC changes the registry value Settings itself uses, only when it has the
    layout PocketPC knows (checked first), and reads it back afterwards. If a Windows update changes the layout, the
    switch disappears instead of writing something wrong. Needs checking on your PC (see Tests).
41. **Do Not Disturb = Windows' notifications switch** (Settings → System → Notifications), not Windows 11's own
    "Do not disturb" button: that one is undocumented and can't be checked from here, so the step 0 fallback is used.
    It applies to notifications that arrive afterwards. The notification center's button may not show it, but
    notifications stay silent either way.
42. **`PocketPC.exe --test-power [file]`** writes night light, Do Not Disturb and whether keep awake shows up in
    Windows' power requests (switched on for a moment, then off) to `%TEMP%\pocketpc-power.json`.
43. **Presets run the same commands the phone sends**, so every rule still holds (brightness waits while privacy mode
    is on, the cap limits the volume…). Privacy mode is turned off first and on last, so it saves and later restores
    the values the preset just set. Presets never lock, sleep, restart or shut down.
44. **Three fixed presets** (Away, Night, Normal), editable, rather than custom ones: that's what you asked for, and it
    keeps the phone screen short. Away keeps the PC awake until you switch it off (Normal does).
45. **Normal starts as "everything back to normal"** (privacy, cap, keep awake and night light off) and doesn't touch
    brightness or volume until you use **Save current as Normal**, since PocketPC can't know your usual values.
    Saving is refused while privacy mode is on: the screens and sound show hidden values then.
46. **Schedules ship switched off** (Night 23:00, Normal 08:00). They use the PC's time zone. A schedule more than 2
    minutes late (the PC was asleep) is skipped and logged instead of running late. On the night the clocks go
    forward, a time that doesn't exist runs an hour later; when they go back, a repeated time runs once.
47. **Auto-Away is set on the phone, for one PC.** It sends Away once per departure, only after the phone has been home
    (reached the PC's home address) since the last one. It needs the PC's Tailscale address, which the phone learns at
    pairing or from the PC while the Remote screen is open. Turning Wi-Fi off at home for over 5 minutes while the PC is reachable through Tailscale looks like
    leaving; it only turns privacy mode on, which one tap undoes.
48. **The Remote screen now starts with privacy mode and presets**, then screens, sound, power and status, as planned
    in the research report.
49. **CPU temperature only from LibreHardwareMonitor or HWiNFO.** Windows has no dependable CPU temperature (its ACPI
    "thermal zone" is the motherboard's guess, often fixed or missing), and reading the sensors directly needs a kernel
    driver, which PocketPC won't install. PocketPC looks for either tool every 30 s while a phone watches.
50. **GPU numbers come from Windows**: load and video memory from the same counters as Task Manager, temperature from
    the graphics driver through Windows. No vendor tools are needed; a value the driver doesn't report shows as n/a.
51. **OBS's password is read from OBS's own settings each time PocketPC connects** (`%APPDATA%\obs-studio\user.ini`
    on OBS 31 and later, like your OBS 33; `global.ini` or obs-websocket's older `config.json` before), used for the
    handshake and dropped. PocketPC never saves it or sends it to the phone. If you change it in OBS, nothing needs
    changing here.
52. **Status runs only while a phone watches**, every 2 seconds. OBS stays connected for 30 s after the last phone
    leaves, so a quick look again doesn't reconnect.
53. **Peek is off by default and only the PC can switch it on**, so a lost or stolen phone can't look at your screen.
    One per second at most, 640 pixels wide by default (the phone asks for its own width, at most 960), JPEG. Every
    Peek is logged with its size; the picture isn't stored on the PC or the phone. Switching Peek off at the PC also
    hides a picture the phone still shows.
54. **StreamPilot is "running" when its process (`StreamPilot.exe`) runs.** It has no interface PocketPC knows of, so
    that's all it can tell.
55. **Privacy mode warns while OBS is live or recording** instead of hiding the desktop from capture: keeping capture
    working is the point of privacy mode, so the warning only makes sure you know.
56. **`PocketPC.exe --test-status [file]`** writes two readings, the GPU counters' and sensors' problems, OBS's
    WebSocket settings (which file, port, on/off, whether there's a password, never the password) and a test Peek's size to
    `%TEMP%\pocketpc-status.json`.
57. **Away from home is Tailscale only:** no port forwarding, no UPnP, no tunnel services with public links. The
    companion still refuses every public address, so the internet can't even start a connection to it.
58. **Tailscale is asked through its own command-line tool** (`tailscale status --json`, installed with Tailscale),
    only when PocketPC starts, when a phone opens the Remote screen, on **Check again**, and after the PC's network
    changes while a phone watches. Only the PC's own state, Tailscale address, name and key expiry are taken from the
    answer; your account name and your other devices are never read into PocketPC's messages.
59. **The phone learns the PC's addresses from the PC** over the paired, encrypted connection: only home-network and
    Tailscale IPv4 addresses, at most 8. Installing Tailscale after pairing, or the PC getting a new home address, no
    longer needs pairing again.
60. **Home addresses are always tried first on Wi-Fi or Ethernet, Tailscale first on mobile data.** Before, an address
    that worked once moved to the front, so after one connection from away the phone kept using Tailscale at home too,
    showed "Connected through Tailscale" and auto-Away never saw it come home.
61. **"Ready" means:** Tailscale runs on the PC, the phone knows its Tailscale address, and the phone has got through
    it at least once (the test, or a real connection away from home). PocketPC can't switch key expiry off for you:
    that's in the Tailscale admin console, so it warns instead (in bold from 14 days before).
62. **`PocketPC.exe --test-access [file]`** writes what Tailscale reports (state, address, name, key expiry), how long
    asking took and the addresses phones can use to `%TEMP%\pocketpc-access.json`. It changes nothing.
63. **RGB off is off by default.** It's optional in your spec and hasn't been tried on your SteelSeries and Logitech
    gear yet. Run `PocketPC.exe --test-lights` once, then switch it on in privacy mode on the phone.
64. **RGB off hands the lighting back instead of saving colours.** PocketPC never touches your GG or G HUB profiles;
    letting go makes each app show your own lighting again, which is the exact restore for lighting. If PocketPC
    crashes, both apps take the lighting back by themselves (Logitech at once, SteelSeries within 15 s), and PocketPC
    switches it off again when it restarts with privacy mode still on.
65. **While the lighting is held off, PocketPC tells the apps again every 5 s.** SteelSeries gives the lighting back
    after 15 s without hearing from a program, so this is the one timer RGB off adds, and it only exists while privacy
    mode keeps the lighting off. It also picks up GG if it starts after privacy mode did.
66. **Logitech goes through G HUB's own LED SDK**, found through the registry entry G HUB creates for games, so nothing
    of Logitech's is shipped with PocketPC. It's only loaded when the lighting is switched off. Other brands (Corsair
    iCUE, Razer, ASUS Aura, OpenRGB) aren't supported: the hardware check found only SteelSeries GG and G HUB on your PC.
67. **The main window no longer polls while closed.** It refreshed Sunshine's state every 10 s even while closed to
    the tray; now it does only while it's on screen, and once right away when you open it.
68. **`PocketPC.exe --measure [seconds] [file]`** runs the whole companion (tray icon, server and every Remote feature)
    with a throw-away data folder and a free port, and measures its CPU and memory idle, while a simulated phone watches,
    during OBS's 30 s grace period, and idle again (default 60 s each; close PocketPC first). CI runs it on Windows for
    every change. The result is in `%TEMP%\pocketpc-measure.json`.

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
| Privacy mode | Automated (C#, simulated monitors and Windows parts): each monitor gets the right method; values are saved to disk before anything changes and restored exactly (raw values, not percent); a screen already off stays off; phone screen controls wait; it survives a restart; the watchdog re-hides a monitor that woke up and leaves a silent one alone; a monitor that disconnects in standby is remembered and dimmed + covered; new and unplugged monitors; the exit hotkey, tray test, phone command and log lines. **CI on Windows:** the real cover window is checked to be invisible to screen capture (a magenta window underneath must still be captured), click-through, never focused and on top, and the "keep the display on" request shows in `powercfg /requests`. **Manual:** on your PC, use **Test privacy mode (15 s)**, and check that a screenshot or OBS still shows the desktop while the screens are hidden. |
| Sound: volume cap | Automated (C#, simulated Windows sound): enabling the cap lowers only the room outputs; turning one up "at the PC" is undone at once; phone changes are clamped and say so; it survives a restart; changing what counts as the room. **Manual:** set a cap, then press the volume keys on the PC. |
| Sound: privacy mode mutes the room | Automated: room outputs muted, virtual ones and Sonar's untouched; unmuting at the PC is undone; the phone can't unmute; new headphones are muted too; turning off unmutes only what wasn't muted; survives a restart; an unplugged output is reported; a leftover mute is undone at start; the "Mute the room sound too" switch, also while on. **Manual:** turn privacy mode on while music plays; the room goes silent while OBS still records the sound. |
| Sound: per-app volume, output switching with Sonar | Automated: an app's sessions on every output change together; output switch through Sonar (Windows' default stays on Sonar) and through Windows; the main volume follows Sonar's output; Sonar is only read while a phone watches; Sonar channels for you and the stream; Sonar's routes against a fake Sonar server (Streamer and Classic, device matching, a route gone after an update, Sonar moving to a new port, nothing sent to non-local addresses); media keys. **CI on Windows:** the real Core Audio, media sessions and Sonar lookup run on a machine without sound devices and write their report. **Manual (with Sonar):** move the app and Sonar sliders and switch outputs from the phone, and run `PocketPC.exe --test-sound`. |
| Presets and schedules | Automated (C#, the real command router with recorded handlers): Away, Night and Normal run the right commands in the right order (privacy off first, on last) as "Pixel, Away preset"; what's refused is reported and the rest applied; editing, reset, bad values, a broken presets.json; Save current as Normal reads the PC's state and is refused while privacy mode is on; schedules run on time on their days, are skipped (and logged) when the PC slept through them, survive a restart, follow time zone changes and both daylight saving changes; presets drive the real keep awake and never a power action; the tray. **Manual:** tap each preset on the phone and check the screens, sound and the command log; switch on the Night schedule and wait for it. **Auto-Away (manual, needs Tailscale):** switch it on at home, then switch the phone's Wi-Fi off; about 5 minutes later the PC should go to Away (command log: `presets.apply {"preset":"away","auto":true}`). |
| Power: confirm, countdown, cancel | Automated (C#, simulated Windows power): an action without confirmation is refused; it runs only when the countdown ends; cancel from the phone and from the PC; one at a time; the countdown range; Windows refusing is reported; keep awake with a timer, after a restart, and a timer that ran out while PocketPC was closed; night light and Do Not Disturb read back after changing, "not applied" and "not supported". **CI on Windows:** keep awake appears in `powercfg /requests` and goes away when switched off. **Manual:** tap **Lock** and cancel on the phone, tap it again and cancel at the PC, then let one run; switch night light and Do Not Disturb and check Windows' Settings. |
| Away from home (Tailscale) | Automated (C#): reading Tailscale's answer (state, address, name, key expiry; account names and other devices never published), every Tailscale state, odd output; Tailscale is asked when a phone opens the Remote screen, once after a burst of network changes while one watches and never while none does; **Check again** is logged; a failure reads "unknown". **Java:** home addresses stay ahead of Tailscale (also fixing lists saved by older versions), mobile data tries Tailscale first, learning addresses from the PC (home-network and Tailscale IPv4 only, at most 8). **CI on Windows:** `--test-access` must report a Tailscale state (`not_installed` on GitHub's machines). **Manual:** set up Tailscale on both, open Remote at home and tap **Test through Tailscale**; then switch the phone's Wi-Fi off: the top line should say **Connected through Tailscale** and every control should work; the command log shows the 100.x address. Back on Wi-Fi at home it should say **Connected on your home network** again. |
| Status | Automated (C#, simulated readings): nothing is measured while no phone watches; every 2 s while one does (one sampler for two phones); no stale numbers after; a failing reading; OBS connected while watching and let go 30 s after the last phone leaves; Peek off by default with no phone command to switch it on; switched at the PC, logged and remembered; the picture's size, the one-per-second limit, a failed capture, and that the picture never reaches the log. **OBS (C#, a fake obs-websocket 5 server):** the password handshake, OBS without a password, a wrong password (`auth_failed`), the WebSocket server off, OBS not running or quitting, live and recording events, reading OBS's settings file. **CI on Windows:** `--test-status` must read CPU load and memory; GPU and Peek are reported. **Manual:** open Remote while a game runs and compare with Task Manager; start LibreHardwareMonitor or HWiNFO for the CPU temperature; start streaming or recording in OBS and check **Live** and the warning in privacy mode; allow Peek in the tray and tap **Peek at the screens** (then check the command log). |
| Idle CPU and memory | **CI on Windows, every change:** `--measure 45` runs the whole companion and must finish without errors; a warning is shown if idle CPU goes above 1 % of one core. Latest numbers in [How much CPU and memory PocketPC uses](#how-much-cpu-and-memory-pocketpc-uses). **Manual:** `PocketPC.exe --measure` on your PC. |
| Privacy mode: RGB off | Automated (C#): every installed lighting app is switched off and kept off (again every 5 s, nothing after letting go); one app failing never stops the others; GG starting later is picked up and the phone told; both handed back, even one that failed halfway; off by default, on with privacy mode, survives a restart, the option applies at once while on and is refused on a PC without lighting support. **SteelSeries (C#, a fake GameSense server):** registration with solid black handlers for keyboards, mice, headsets and zoned devices; the keep-alive only sends events; letting go stops and removes PocketPC from GG; GG not running, on an old port, restarted, or refusing one kind of device; only loopback addresses. **CI on Windows:** `--test-lights` runs (no lighting apps there). **Manual:** close PocketPC, run `PocketPC.exe --test-lights` and watch the keyboard, mouse and headset go dark for 10 s and come back; then switch **Switch the RGB lighting off too** on and use privacy mode. |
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
