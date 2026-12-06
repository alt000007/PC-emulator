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
- **If the camera can't scan:** **Read QR from a photo or screenshot** finds the code in a picture (take a photo of
  the PC screen with the camera app, or a screenshot sent to the phone), or the phone's own camera app can open the
  pairing link. Typing the PC's address and code still works too.
- **Revoking** a phone on the PC blocks it right away and ends its stream.

## Remote tab (PCRemote): control your PC's settings from the phone

Both PocketPC apps have a **Remote** tab. It controls screen brightness and monitor power, sound (including Sonar),
keep-awake and power actions, presets and a status panel, at home and through Tailscale.
Its key feature is **privacy mode**: it darkens your screens through the monitors' own hardware controls (DDC/CI)
or the graphics card's gamma table (a black window only if you pick it as a fallback), and mutes the room (and, if you like, switches the RGB lighting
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
| 9. Polish (measured idle CPU/RAM, RGB off, a checklist for your PC) | ✅ |
| 10. Fixes from your hardware test (verify, never assume; self-check) | ✅ live tests on your PC pending |
| 11. Controller lockout fix: your own input always wins, emergency hotkey, safe mode, reset and backups ([ways out](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out)) | ✅ this version |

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
  - **Phone control & safety:** whether the phone may use the PC's mouse and keyboard, the on-screen controller,
    the emergency hotkey, **Reset settings…** and **Restore a backup…**: see [ways out](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out) below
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
- **Your MSI MAG 242F** does answer DDC/CI on HDMI: the hardware check's first scan just caught it not answering. A
  monitor that doesn't answer is now asked again after 5 s, 15 s, 1 min and 5 min (the phone shows "asking it
  again…"), and every change is read back from the monitor: if it doesn't report the new value, the phone says
  "didn't confirm" and shows what the monitor really reports. To see what the PC finds, run
  `PocketPC.exe --list-monitors` and open `%TEMP%\pocketpc-monitors.json`.

### Privacy mode
Hides the screens from the room while the PC keeps working. Windows stays unlocked and awake, and screen capture
(Claude computer use, OBS, screenshots) still sees the real desktop. Each monitor gets the best method it supports,
and the phone shows the method in use for each monitor and whether the PC could check it worked:

| Monitor | Method ("Automatic") | What the room sees |
|---|---|---|
| DDC/CI with "off", on HDMI/DVI/VGA (**your MSI MAG 242F** on HDMI) | **Screen off**: the monitor's own standby | Black, backlight off |
| DDC/CI on DisplayPort, or one that disconnected in standby before | **Dimmed + darkened by Windows**: brightness and contrast 0 over DDC/CI, plus the graphics card's gamma table | Very dark |
| No DDC/CI | **Darkened by Windows** (gamma) | Dark, as dark as Windows allows (see below) |
| Nothing of the above works | **Nothing automatic.** The phone says so and why; you can pick the black window yourself | Unchanged |

**The black window is never picked automatically.** It's offered under **Change** as a labelled fallback: it blocks
the view in the room, but Windows hides it from software capture (OBS, Sunshine, screenshots keep seeing the
desktop), while a **hardware capture card or a mirrored output would see black**. Use it only when nothing else
works for a monitor.

#### How each method was chosen (monitor research)
- **HDMI vs DisplayPort:** a DisplayPort monitor in standby usually drops its "hot plug" signal, so Windows thinks it
  was unplugged: it moves your windows to another screen, and capture loses that screen. HDMI monitors usually stay
  connected in standby. So "Automatic" uses standby only on HDMI/DVI/VGA, and if a monitor still disconnects within
  90 s of standby, PocketPC remembers it and dims it instead from then on (the phone says so). Your MAG 242F is on
  HDMI; if you move it to DisplayPort, it'll be dimmed instead.
- **Gamma ("darkened by Windows")** changes the graphics card's colour table after Windows has drawn the desktop, so
  OBS, Sunshine and screenshots still see the normal picture, automation keeps working, and no window is on top.
  Windows refuses tables that are too dark (often around half brightness; it depends on the driver), so PocketPC tries
  the darkest level first, keeps the darkest one Windows actually applies (read back from the driver), and the phone
  shows the level reached. Something else resetting it (a game, HDR switching, a colour tool) is undone within 5 s.
  Turning privacy mode off writes back the exact original table, also after a PocketPC or Windows restart.
  An administrator can lift Windows' limit with the registry value `GdiIcmGammaRange` = 256 (DWORD) under
  `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM`; PocketPC never changes it. **Self-check → Test dimming**
  measures how dark each of your monitors can go. Measured on the MAG 242F with the RX 580 (2026-12-05): Windows
  accepted 50 % and refused anything darker. Capture still showed the normal picture, a simulated mouse move left
  the dimming in place, and the original table read back unchanged. So gamma alone only halves the brightness here:
  it's the last resort, not the main method.
- **Windows' own "turn off the display" message (`SC_MONITORPOWER`) isn't used:** Windows turns the screens back on
  at the next input, and simulated input (automation, remote mouse) counts as input, so the screens would come back
  as soon as anything moved the mouse. DDC/CI standby and gamma happen in the monitor or the graphics card, so input
  doesn't undo them. The self-check's dimming test nudges the mouse with simulated input and checks the gamma table
  stays.
- **Twinkle Tray** (installed on your PC) also controls brightness over DDC/CI. PocketPC doesn't need it. If Twinkle
  Tray re-applies brightness on its own (on monitor changes or its schedule) while privacy mode is on, PocketPC's
  30 s check dims the monitor again; to avoid the flash, turn off Twinkle Tray's automatic brightness changes while
  you use privacy mode.

- **Exact restore:** before changing anything, the values are saved to `%LOCALAPPDATA%\PocketPC\privacy.json` in each
  monitor's own scale. Turning privacy mode off puts them back exactly. A monitor that was already off stays off.
- **Survives restarts:** if the PC or PocketPC restarts while it's on, it stays on (you're probably away), and turning
  it off later still restores the values from before.
- **Stays hidden:** Windows is asked to keep the signal on (no blanking, screensaver, lock screen or sleep). Every 30 s
  the companion checks the DDC/CI monitors and hides any that woke up or brightened by themselves. Plugging in or
  rearranging monitors re-applies it, new monitors included.
- **Simulated input doesn't bring the screens back:** standby and dimming happen inside the monitor, and gamma in the
  graphics card, so Windows has nothing to wake. The black window (if you chose it) lets every click through to the
  apps underneath and never takes focus.
- **Verified, not assumed:** each monitor shows **Checked** (the monitor reported the new values, or the driver
  reported the gamma table back), **Sent, not confirmed** with the reason (e.g. a monitor in standby doesn't answer),
  or **Didn't work** with the reason.
- **At the PC:** press **Ctrl+Alt+Shift+P**, the [emergency hotkey](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out): it ends privacy mode (and lets go of
  everything a phone held). The tray menu has **Privacy mode** and **Test privacy mode (15 s)**, which hides the
  screens for 15 seconds and then restores them. **Quit PocketPC** turns it off first.
- **If the phone disconnects while the screens are dark,** they come back by themselves after 60 minutes (you can
  change it, or choose Never).
- **Command log:** turning it on or off from the phone, the tray, the hotkey or the test is logged.
- **What the black window can't hide:** the Start menu, notifications, admin (UAC) prompts and full-screen games can
  appear on top of it. It goes back on top whenever another window comes to the front.
- **Sound:** the outputs the room hears are muted and kept muted (one unmuted at the PC is muted again at once, and
  headphones plugged in meanwhile are muted too). Streams, OBS and recordings still get the sound. Turning privacy
  mode off unmutes only what wasn't muted before. Switch **Mute the room sound too** off to leave the sound alone.
- **RGB lighting (optional, off by default):** switch on **Switch the RGB lighting off too** and privacy mode also
  turns your SteelSeries and Logitech lighting black. PocketPC asks SteelSeries GG and Logitech G HUB to show black, the
  way a game asks them to light up, and lets go when privacy mode ends: each app then shows your own lighting again
  (SteelSeries within 15 seconds). Nothing in GG or G HUB is changed. The phone shows each app's state: **off
  (confirmed)**, **off command sent, not confirmed** (Logitech's SDK can't report what the lights show), **needs
  setup** with the one step, or **didn't work** with the reason. SteelSeries is only offered when a SteelSeries device
  is connected (none is on your PC: your headset has no lights, so GG isn't offered). See [Logitech G HUB](#logitech-g-hub) for setup. To
  try it at the PC, use **Self-check → Test lights…**, which asks you whether the lights really went off.

#### Logitech G HUB
PocketPC switches your G502 HERO (and other G HUB lighting) off through G HUB's own LED SDK, the way a game does.
1. In G HUB: **Settings (gear) → Allow games & applications to control illumination**: on.
2. **Restart G HUB** after changing it: G HUB only reads that setting when it starts. PocketPC detects a G HUB that
   was started before the setting was switched on (it compares G HUB's start time with the setting) and says
   "needs setup: restart G HUB". **Self-check → Restart G HUB** does a clean restart the way Windows starts it
   (it closes G HUB's tray, agent and window and starts it again; your G HUB settings aren't touched), after asking you.
3. **Only one app gets the lights.** G HUB keeps a queue of the apps using its lighting SDK and shows only the first
   one's lighting. The others get "OK" for every command and are ignored. On your PC, **Opera GX's "GX Lights"** was
   first and kept the lights. PocketPC's "off" stayed queued behind it, so nothing changed, even with PocketPC's window
   in front (measured 2026-12-05). To free the lights, open Opera GX's **Settings → GX Lights**
   (`opera://settings/gx_lights_settings`) and turn off Logitech, or close Opera GX. Games and other apps using
   Logitech lighting work the same way.
   PocketPC checks this instead of guessing: after sending "off", it asks G HUB which app has the lights. It asks
   read-only, the same question G HUB's own window asks its local service (`ws://127.0.0.1:9010`,
   `GET /api/v1/integrations/active/top`). It never sends G HUB anything else there. Another app on top is "needs
   setup", naming the app and the step above; the self-check asks before sending anything. If G HUB can't be asked,
   the result stays "sent, not confirmed" and says so.
4. **Self-check → Test lights…** switches the lights off and asks you whether they're off. Logitech's SDK can't report
   what the lights show, so even with PocketPC first in G HUB's queue, only your eyes can confirm it. On your PC,
   with Opera GX closed, G HUB gave PocketPC the lights, and the G502 went dark and came back afterwards (checked by
   you, 2026-12-05).

What PocketPC can't do through G HUB, and says so:
- **Windows Dynamic Lighting:** your G502 also appears in Windows' **Settings → Personalization → Dynamic Lighting**.
  When Dynamic Lighting is in charge of a device, it can override G HUB. PocketPC only mentions it when Dynamic
  Lighting is on and not switched off for every device. On your PC it's off for the G502, so it isn't the cause.
- **G413 TKL SE keyboard:** G HUB lists it but can't control its lighting (it has no software lighting control), so
  PocketPC can't switch it off. Use the keyboard's own brightness key.
- PocketPC gives the lighting back to G HUB when privacy mode ends, so your own profile comes back exactly.

### Sound
- **Volume:** the main slider is the output you actually hear. With Sonar running, that's the real device Sonar plays
  on (your MAG 242F or headphones), not "Sonar - Gaming", whose Windows volume only scales the game channel.
- **Plays on:** pick the output. With Sonar running, Sonar's output moves (Sonar's mixes and your stream keep
  working); **Change Windows' default output instead…** is there too. Without Sonar, Windows' default changes.
- **Volume cap:** **Cap the room's volume** + **Never louder than X %** (default 40 %). It applies to the outputs the
  room hears, after every mixer, so the volume keys, an app, a game or Sonar can't get past it. Off until you turn it on.
- **Sonar:** every channel (Master, Game, Chat, Media, Aux, Microphone) with **you hear** volume and mute and, in
  Streamer mode, the **stream** volume. Read every 2 s, only while the Remote screen is open.
- **Apps:** each app's volume and mute, playing apps first. An app is one entry even when it plays on several outputs
  or from several processes (Discord on Sonar's Chat channel and on VB-Cable, a browser's tabs), and the phone shows
  where it plays ("Discord (on SteelSeries Sonar - Chat, CABLE Input)"). One slider moves it everywhere; if Windows
  only takes part of the change, the phone says so. The list updates from Windows' own session events (an app
  starting or stopping sound), nothing is polled. Before this fix the list was empty on your PC: a wrong interface id
  made every app's volume control fail silently.
- **Outputs:** every output with volume, mute and **The room hears this**. PocketPC guesses it from the driver: real
  devices (HD Audio, HDMI, S/PDIF, USB, Bluetooth) yes, virtual ones (Sonar, Voicemeeter, VB-Cable) no.
- **Media:** what's playing (app, title, artist) with previous, play/pause and next, through Windows' media sessions.
- To see what the PC finds, run `PocketPC.exe --test-sound` and open `%TEMP%\pocketpc-sound.json`. It changes nothing.

### Power
- **Keep the PC awake:** for 30 minutes, 1, 2 or 4 hours, or until you switch it off. The PC won't sleep; the screens
  can still turn off (or stay hidden by privacy mode). It carries on after PocketPC or Windows restarts, unless its
  time ran out meanwhile. **Verified without admin:** the phone shows "Windows confirmed" only when Windows accepted
  PocketPC's own power request; if Windows refuses it, the phone shows the error instead of "on". (`powercfg
  /requests` needs an administrator prompt, so it's only an optional extra in the self-check.)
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
- **Every number is real or explained:** a reading PocketPC can't get shows **unavailable** with the reason, or
  **needs setup** with the one step that makes it work. Nothing is left blank or shown as 0 by guess.
- **GPU load and video memory** come from the graphics card's own interface: **AMD ADL** (your RX 580) or **NVIDIA
  NVML**, and the phone shows which card and which interface. Windows' GPU counters are only the fallback. See
  [GPU usage](#gpu-usage-vendor-interfaces-and-windows-counters).
- **Temperatures:** the GPU's comes from its driver through Windows (when the driver reports it, like Task Manager).
  Windows doesn't report the CPU's: see [LibreHardwareMonitor](#librehardwaremonitor-cpu-temperature). HWiNFO (with
  *Shared Memory Support* on) works too.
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

#### LibreHardwareMonitor (CPU temperature)
Windows has no CPU temperature for normal programs, so PocketPC reads it from LibreHardwareMonitor's built-in web
server on this PC only (`http://127.0.0.1:8085/data.json`, nothing leaves the PC, nothing is sent to it).
1. Start **LibreHardwareMonitor as administrator** (right-click → *Run as administrator*): without admin rights it
   can't read the CPU's sensors.
2. In LibreHardwareMonitor: **Options → Remote Web Server → Run**. Leave the port at 8085 (if you change it,
   PocketPC reads the new port from LibreHardwareMonitor's settings file next to its exe).
3. Optional: **Options → Run On Windows Startup** and **Start Minimized**, so it's always there.

Until it works, the phone shows **CPU temperature needs setup** and the exact step that's missing: LibreHardwareMonitor
not running, running but its web server off, the web server asking for a password (turn *Authentication* off), or no
CPU sensors (not running as administrator). PocketPC checks again every 15 s while a phone watches, so the
temperature appears without restarting anything. Older setups that use LibreHardwareMonitor's WMI or HWiNFO still work.

#### GPU usage: vendor interfaces and Windows counters
Task Manager's GPU numbers come from Windows' "GPU Engine" performance counters. On your PC those counters answer
with no data (`PDH_NO_DATA`), which is why GPU load and video memory were blank. PocketPC now asks the card's own
driver first:
- **AMD (your RX 580):** AMD's ADL library, installed with the Radeon driver: load (OverdriveN activity) and video
  memory used and total. ADL also lists your Intel UHD 630, so only AMD's own adapters are used.
- **NVIDIA:** NVML (`nvml.dll`, installed with the GeForce driver): load and memory.
- **Others, or when the driver's library is missing:** Windows' counters. If those have no data either, the phone
  shows "GPU load unavailable" with the reason.

Can the broken counters be repaired? Possibly, but it isn't needed for PocketPC. Two standard repairs exist, both need
an administrator prompt, and PocketPC never runs them (ask, or run them yourself): `lodctr /R` (rebuilds Windows'
performance counter list from its backup) and `winmgmt /resyncperf` (re-registers them with WMI). The GPU counters
themselves come from the graphics driver, so if those don't help, reinstalling the AMD driver is the other fix.

#### Self-check
PocketPC window → **Self-check…** (or `PocketPC.exe --self-check`, result in `%TEMP%\pocketpc-self-check.json`; `--test-gamma` runs the dimming test
alone into `%TEMP%\pocketpc-gamma.json`)
re-runs every check and shows **Pass**, **Fail**, **Needs setup** or **Unavailable** with what PocketPC saw and the
fix (hover a line). It changes nothing you'd notice: sound volumes are written back unchanged, keep-awake is switched
on and back off. The checks that change what you see or need your eyes are separate buttons:
- **Test dimming (screen goes dark ~2 s):** for each monitor, how dark Windows lets gamma go, whether screen capture
  still sees the normal desktop meanwhile, whether simulated input undoes it, and whether the exact original table
  comes back.
- **Test lights…:** switches the lights off and asks you whether they really are, then hands them back.
- **Restart G HUB:** asks first, then restarts G HUB cleanly (see [Logitech G HUB](#logitech-g-hub)).
- **Copy report:** the results as text.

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
  Task Manager's **Memory** column shows about that much or less (only what's in RAM right now). The working set
  also counts shared system libraries and the mapped program file.
- **Your PC's 214 MB working set** came mostly from the compressed single-file exe: every start unpacked the whole
  program into private memory. `PocketPC.exe` is no longer compressed (170 MB on disk instead of 70 MB). Measured on
  your PC with a phone connecting every 22 s (`--measure-cycles`):

  | Build | Working set, idle | Private, idle | Private, phone connecting |
  |---|---|---|---|
  | Compressed (before) | 222 MB | 88 MB | ~101 MB |
  | Not compressed (now) | 106 MB | 29 MB | ~38 MB |

  The managed heap after a full collection was 1.8 → 2.6 MB. The extra ~9 MB when a phone first watches are the
  status readers (ADL, counters, TLS), opened once and kept while PocketPC runs. (In these 4-minute runs the test
  phone still ran inside PocketPC's process, so its own TLS memory is included.)
- **Connect/disconnect test:** `PocketPC.exe --measure-cycles [minutes] [file]` runs the whole companion with a
  throw-away data folder. A test phone opens the live Remote feed over TLS, watches 20 s, disconnects and comes back
  2 s later, for the whole run. The phone runs as a separate process (`--cycle-phone`), so its memory isn't counted
  as PocketPC's. Memory is recorded every minute. Every 5 minutes the test first forces a full, compacting garbage
  collection, then reads private memory and the memory .NET has committed: only those points are comparable, since
  the others go up and down with garbage that hasn't been collected yet. "Flat" means: after a 5-minute warm-up,
  private memory at those points grows less than 3 MB (end to end and as a trend; the trend is also given in MB per
  hour), the managed heap after a full collection less than 3 MB, and handles fewer than 200. Result in
  `%TEMP%\pocketpc-cycles.json`.
  The first 30-minute run on your PC used the old version of this test (phone in the same process, private memory
  read without a collection first). It came out "not flat" (+9.9 MB), but about 5 MB of that was uncollected
  garbage, so the test itself was changed. With the fixed test (30 minutes, 82 connections, none failed), it is
  **flat**: private memory after a full collection stayed between 39 and 44 MB (trend +1.4 MB an hour), handles
  +11, threads +1.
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
| `PocketPC.exe --test-safety` (PocketPC must be closed: it owns the hotkey) | the emergency hotkey fires; the phone's simulated input isn't taken for yours; held buttons and Shift are let go of | `pocketpc-safety.json` |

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
8. The controller lockout, safely ([ways out](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out)):
   - Stream the desktop with the on-screen controller on. Within 15 s, press **Keep**.
   - Move the PC's real mouse while touching the phone: the phone pauses and the PC's mouse is yours.
   - Press **Ctrl+Alt+Shift+P**: the stream ends and the tray says phone input is off. Turn it on again in tray ›
     **Phone control**, and press **Keep**.
   - On the phone, **✕ Exit › Disconnect** in the middle of a drag: nothing stays held on the PC.

**Hardware check (on the PC).** It's read-only, except for two short monitor tests that ask first and undo themselves.
You ran version 1; please run it once more (version 2 reports why your monitor doesn't answer DDC/CI):
```powershell
irm https://raw.githubusercontent.com/alt000007/PC-emulator/claude/pcremote-phone-control-wjuluo/scripts/check-remote-hardware.ps1 -OutFile check.ps1
powershell -ExecutionPolicy Bypass -File .\check.ps1
```
The result is saved to your Desktop as `PocketPC-hardware-check.txt` and copied to the clipboard.

## If the phone takes over your PC's mouse: safety and ways out

### What happened (the controller lockout)
Turning on the phone's **on-screen controller** (Moonlight's touch gamepad) made the PC's mouse unusable until
PocketPC was killed. The cause was on the **phone side**, and the PC had nothing to stop it:
- **No hook, cursor clipping or topmost window was involved.** Nothing on the PC captured your mouse. The phone kept
  sending input, and Sunshine played it on the PC as simulated input, which fought your real mouse.
- **A held mouse button with no release:** tapping the controller's ⚙ switched it into layout editing, which swallowed
  the finger's "up". A touch that had just started a drag (held for 650 ms) left the PC's **left mouse button held
  down**, so every move of your real mouse became a drag.
- **Resting thumbs became mouse movement**, and the controller added a virtual Xbox pad on the PC.
- **It survived restarts:** the on-screen controller setting was saved on the phone and came back with every stream.
  Sunshine only lets go of held input when the streaming session ends.

### What's different now
- **Your own mouse and keyboard always win.** While a phone streams, PocketPC watches the PC's real mouse and keyboard
  through Raw Input. That's a passive copy Windows sends: no hook, no cursor clipping, nothing blocked or delayed.
  The moment you move the real mouse or press a key:
  - the PC lets go of every button and modifier key the phone held;
  - the phone pauses its input and shows why;
  - the phone takes over again 3 s after you stop.
  Simulated input (what the phone sends) is told apart from yours by Windows itself: it has no device behind it.
- **Nothing stays held:**
  - The phone lets go of every key, button, touch and the controller's sticks and triggers when it pauses for any
    reason: the app leaves the screen, the phone sleeps, the stream ends, you edit the layout, or the PC says so.
  - It also lets go when you haven't touched the phone for 5 s.
  - The PC does the same on its side: when a streaming phone disconnects, and when held input has had nothing sent
    for 7 s.
  - The emergency stop also ends the stream, and Sunshine then removes the virtual gamepad.
- **The on-screen controller is less invasive:**
  - It only appears while you stream, and only if the PC allows it.
  - Editing its layout needs a **long press** on ⚙, and touches never reach the PC while you edit.
  - When you turn it on, it must be **kept within 15 seconds** in the stream, or it switches itself off.
  - If the last stream with it didn't end normally (the app was killed or crashed), it starts **off**.
- **An always-visible ✕ Exit button** on the stream screen offers:
  - **Disconnect**
  - **Turn off the on-screen controller**
  - **Finish editing the layout**
  - **Let go of all keys and buttons**

### Emergency hotkey: Ctrl+Alt+Shift+P
Press **Ctrl+Alt+Shift+P** on the PC at any time. Within a second or two it:
1. lets go of every mouse button and Windows key that reads as held;
2. undoes any change still waiting for "Keep these settings?";
3. switches **phone input and the on-screen controller off** (they stay off until you turn them on again);
4. ends every stream (Sunshine lets go of everything the phone held and removes the virtual gamepad);
5. brings back the screens (privacy mode off, monitors on), the sound (room unmuted, volume cap off) and normal power
   (keep-awake off, a shutdown/sleep/lock countdown cancelled).

It's logged in the command log as `emergency.stop`, and a notice says what was done.

- **It works when the PocketPC window is broken or hung.** The hotkey runs on its own thread, not in the tray app. It's
  not a keyboard hook: Windows only tells PocketPC about this one combination.
- **The tray menu has the same thing** at the top: **Emergency stop (Ctrl+Alt+Shift+P)**.
- **If another program already uses the combination,** the tray item says so, the self-check shows it as failed, and
  PocketPC tries to take it again every 30 seconds.
- **If PocketPC isn't running,** it can't hold anything on the PC. Ending the stream on the phone (✕ Exit ›
  Disconnect) or Ctrl+Alt+Del still works.
- **To turn phone input on again:** tray › **Phone control**, or the phone's Remote tab › **Phone control & safety**.

### "Keep these settings?"
After a change that makes the phone more powerful or the screens less likely to come back, a dialog counts down from
15 seconds: the tray shows it on the PC, the phone shows it when the phone made the change. If nobody presses
**Keep**, the PC changes it back by itself, even if the phone has gone away or the dialog was closed. This applies to:
- phone input on
- the on-screen controller allowed
- "my own mouse and keyboard pause the phone" switched off
- a longer wait before dark screens come back, or "never"

Changes in the safe direction (switching something off) apply without asking. Quitting PocketPC with a change still
waiting undoes it.

### Safe mode
Hold **Shift** while you start PocketPC (Start menu or shortcut), or start it with `PocketPC.exe --safe-mode`. If it
already started with Windows and something is wrong, press Ctrl+Alt+Shift+P, or quit it (tray › **Quit PocketPC**, or
Task Manager) and start it again while holding Shift.

In safe mode:
- phone input and the on-screen controller are off;
- privacy mode isn't brought back (the screens come back if they were dark);
- keep-awake starts off;
- presets' schedules don't run.

Nothing is changed in your saved settings. The tray icon says **PocketPC (safe mode)**. Tray › **Restart normally**
leaves safe mode, and tray › **Restart in safe mode** enters it.

### If PocketPC crashed or was killed
PocketPC keeps a small marker file while it runs (`session.json`). If it finds the marker at the next start, the
last run didn't end normally:
- **If a phone was streaming with the on-screen controller,** the on-screen controller is switched **off**. A notice on
  the PC and on the phone explains why.
- **In any case,** privacy mode brings the screens back instead of hiding them again, and keep-awake starts off. A
  notice says so.
- **A clean Windows restart or sign-out isn't a crash:** privacy mode then stays on as before.

### Reset settings
Reset from the tray (**Reset settings…**) or from the phone (Remote tab › **Phone control & safety** ›
**Reset settings…**). There are two choices:

| Choice | What it resets |
|---|---|
| **Input and controller settings only** | **On the PC:** phone input on, on-screen controller allowed, your mouse and keyboard pause the phone (3 s), held input let go after 5 s, dark screens back after 60 min. This applies at once. **On the phone:** the on-screen controller off and its layout back to the default. |
| **Everything** | The above, plus privacy mode, sound, power, presets and status settings on the PC (PocketPC restarts), and the phone app's stream settings. |

- **Pairing is kept** unless you also tick **forget pairing**. Then every phone must pair again.
- **The PC backs up its settings first.**
- **When the PC can't be reached,** the phone still resets its own settings, and says that only the phone was reset.

### Settings backups
PocketPC keeps the **last 5 versions** of its settings in `%LOCALAPPDATA%\PocketPC\backups\`. It takes one when it
starts with changed settings, and before every reset and restore.

- **To restore:** tray › **Restore a settings backup…**, or the phone's **Restore a backup…**. PocketPC restarts with
  those settings.
- **Running states are never brought back:** privacy mode, a muted room and keep-awake stay off.
- **Pairing and passwords are never in a backup.**

### Where the settings are (to delete them by hand)
Quit PocketPC first (tray › **Quit PocketPC**, or end `PocketPC.exe` in Task Manager). Then open
`%LOCALAPPDATA%\PocketPC\` (tray › **Open settings folder**). A file you delete comes back with its defaults.

| File | What's in it |
|---|---|
| `safety.json` | phone input, on-screen controller, real-input pause, dark screens' auto-restore (**delete this one to undo a lockout by hand**) |
| `settings.json` | the PC's id and port, start with Windows |
| `privacy.json`, `sound.json`, `power.json`, `presets.json`, `status.json` | each feature's settings (privacy mode's saved brightness values are in `privacy.json`) |
| `devices.json`, `server-identity.bin`, `sunshine-login.bin` | pairing (deleting them unpairs every phone) |
| `session.json` | the "is PocketPC running" marker for crash detection |
| `backups\` | the last 5 settings backups |
| `commands.log`, `companion.log` | the logs |

On the phone, **Settings › Clear saved on-screen controls layout** resets the controller layout too.

### Dark screens come back by themselves
Privacy mode or a monitor switched off from the phone could leave you in front of dark screens if the phone
disconnects or its battery dies. If the **last phone goes away while the screens are dark**, PocketPC turns them back
on after **60 minutes**:
- privacy mode ends, which also brings back the room's sound and lights;
- monitors switched off are switched on.

A phone coming back cancels it. You can choose 15 minutes to 24 hours, or **Never**, in tray › **Phone control** or
on the phone. It's only armed when a phone leaves while the screens are dark, so dark screens from a schedule or
auto-Away (no phone connected) are left alone. The emergency hotkey brings them back at any time.

### Softlock audit
Every way PocketPC could leave you unable to control or see your PC, how it's prevented now, and the way out. ✅ =
fixed and covered by an automated test; 🖐 = checked by hand or in CI on Windows.

| Area | What could go wrong | How it's prevented now | Way out | Status |
|---|---|---|---|---|
| Input: on-screen controller | Phone input fights your real mouse (the lockout) | Your real input pauses the phone and lets go of what it held; long-press to edit the layout; must be kept within 15 s; off after a crash | Move your mouse, Ctrl+Alt+Shift+P, ✕ Exit | ✅ |
| Input: held keys/buttons | A button or key held down after a disconnect, sleep, crash or layout edit | The phone lets go on every pause and after 5 s idle; the PC lets go when a streaming phone disconnects and after 7 s with nothing sent; Sunshine lets go at session end | Ctrl+Alt+Shift+P, ✕ Exit › Let go of all keys and buttons | ✅ |
| Input: cursor clipping | The cursor locked to an area | PocketPC never clips or locks the cursor | Ctrl+Alt+Shift+P (also lets go of buttons) | ✅ (none used) |
| Input: hooks | A global hook swallowing input | None: Raw Input (passive copy, only while a phone streams) and RegisterHotKey (one combination) | Not needed; quitting PocketPC removes both | ✅ CI checks simulated input isn't read as yours |
| Input: virtual devices | A virtual gamepad left plugged in | It belongs to the Sunshine session; it's centred on every pause; the emergency stop ends the session | Ctrl+Alt+Shift+P, ✕ Exit › Disconnect | ✅ |
| Input: focus stealing | A PocketPC window taking the keyboard from a game | The power countdown and privacy cover never take the focus; "Keep these settings?" only appears for a change you just made in the tray | Not needed | 🖐 (CI checks the cover is never focused) |
| Display: privacy mode, dimming, monitor off | Screens left dark when the phone disconnects | Dark screens come back 60 min after the last phone leaves; after a crash or in safe mode the screens come back | Ctrl+Alt+Shift+P, tray › Privacy mode, wait for the auto-restore | ✅ |
| Audio | Room muted or volume capped after a disconnect | The mute belongs to privacy mode and ends with it (also by the auto-restore); the emergency stop lifts the cap | Ctrl+Alt+Shift+P, phone or tray | ✅ |
| Power: keep-awake | Stuck on | Off in safe mode and after a crash; the emergency stop switches it off | Ctrl+Alt+Shift+P, phone | ✅ |
| Power: shutdown/sleep/lock countdown | A countdown that can't be cancelled | Cancel on the phone and in the PC's countdown window; the emergency stop cancels it | Ctrl+Alt+Shift+P, Cancel | ✅ |
| Power: lock screen loops | Locking again and again | Lock only runs once, from a confirmed phone command; presets and schedules never run a power action; schedules don't run in safe mode | Safe mode | ✅ |
| Lighting | RGB left off | The lights belong to privacy mode and are handed back with it (emergency stop, auto-restore, tray, phone) | Ctrl+Alt+Shift+P | ✅ |
| Startup | Starting with Windows into a broken state | Crash detection; safe mode (Shift or `--safe-mode`); settings backups; a damaged `safety.json` gives the safe defaults (a copy is kept as `safety.json.bad`) | Ctrl+Alt+Shift+P; quit and start again holding Shift; delete `safety.json` | ✅ |
| Settings | A change that makes things worse | "Keep these settings?" with automatic undo; reset (input only or everything); restore a backup | Wait 15 s; tray or phone › Reset settings / Restore a backup | ✅ |
| Phone: stuck in a fullscreen controller | No visible way out of the stream | The ✕ Exit button is always on top of the stream and the controller, also while editing the layout | ✕ Exit › Disconnect | 🖐 |
| Phone: PC unreachable | Can't reset the phone's own settings | Reset works without the PC (phone only) | Remote tab › Reset settings | 🖐 |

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
2. On the PC, click **Pair new phone…**. On the phone, open **PocketPC**, tap **+** → **Scan QR code** (allow the
   camera when asked). If scanning doesn't work, use **Read QR from a photo or screenshot**, or type the address and code.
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
23. **Ctrl+Alt+Shift+P ends privacy mode at the PC.** Since step 11 it's the emergency hotkey, registered for as long
    as PocketPC runs (it used to be registered only while privacy mode was on). A way out that only exists sometimes
    isn't a way out.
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

Hardware-test fixes ("verify, never assume"):

69. **Lighting is "sent, not confirmed" unless something read it back.** Logitech's LED SDK has no way to read the
    lights, so a Logitech success is never shown as "off (confirmed)"; the self-check asks you instead.
70. **G HUB is restarted only when you press the button and confirm.** The restart closes `lghub_system_tray`,
    `lghub_agent`, `lghub_gl` and the G HUB window, then starts G HUB the way Windows' startup entry does. The
    `lghub_updater` service is left alone. There's no phone command for it yet: restarting another app from the phone
    felt too surprising for a default.
71. **G HUB's setting is read from its own database, read-only.** `%LOCALAPPDATA%\LGHUB\settings.db` (and its WAL
    file) is opened shared, so G HUB keeps working; nothing is written. If a G HUB update changes the layout, PocketPC
    says it can't tell instead of guessing.
72. **SteelSeries GG is offered when any SteelSeries USB device (vendor id 1038) is connected**, not only lit ones:
    Windows can't tell PocketPC which devices have lights. Your PC has none, so GG isn't offered.
73. **The black cover window is only a manual fallback**, never automatic (your rule), and it's labelled on the phone
    as blocking the view for a hardware capture card but not for software capture.
74. **Gamma: the darkest level Windows accepts, not a fixed one.** PocketPC tries from black upwards and keeps the
    first level the driver reports back exactly. It doesn't change Windows' gamma limit (that needs admin).
75. **AMD's Overdrive 8 sensor interface (PMLog) isn't used:** it answers "not supported" on your RX 580, and
    OverdriveN gives the load there. NVML (NVIDIA) is written from NVIDIA's documented interface but couldn't be tried
    here (no NVIDIA card); it falls back to Windows' counters if it fails.
76. **LibreHardwareMonitor's web server is read only on 127.0.0.1**, with a 1.5 s timeout, only while a phone watches.
    PocketPC never changes LibreHardwareMonitor's settings: switching the web server on is one click for you, and
    changing another app's config file felt too intrusive.
77. **Keep-awake is verified from PocketPC's own power request.** Windows answering "OK" to it is the proof;
    `powercfg /requests` needs admin, so it's only an optional extra line in the self-check.
78. **Single-file compression is off:** 100 MB more on disk for about 60 MB less private memory and half the working
    set (measured on your PC). Concurrent garbage collection and `GCConserveMemory` were measured too and saved only
    about 3 MB, so they stay at .NET's defaults.
79. **A missing reading without a reason from the sampler is shown as "No reading yet."** (e.g. the first sample after
    a phone opens the screen, when CPU load needs two readings), so the phone never shows an unexplained blank.
80. **App volume: "partly applied" is an error.** When an app has several sound sessions and Windows refuses some,
    the phone shows how many, instead of OK.
81. **QR from a photo asks before pairing**, like a pairing link: a picture can come from anywhere. A QR scanned with
    the camera from your own PC screen pairs at once, as before.
82. **PocketPC asks G HUB's local service which app has the lights.** This is G HUB's own, undocumented interface; it's
    used read-only, one question, with a 2 s limit. It's the only way to tell "G HUB ignored us because Opera GX has
    the lights" from "sent". If a G HUB update changes it, PocketPC says it couldn't check and falls back to "sent,
    not confirmed". PocketPC never pushes itself to the top of G HUB's queue: that would fight the other app, so you
    choose which app keeps the lights.
83. **Another app holding G HUB's lights is "needs setup", not "failed"**: your step (Opera GX → GX Lights → Logitech
    off) fixes it. PocketPC stays in G HUB's queue while privacy mode is on and checks every 5 s, so the phone's state
    changes by itself once the other app lets go. When privacy mode ends, PocketPC leaves the queue, so its "off" can't
    take effect later.
84. **"Flat" memory is judged after a full collection, with a 3 MB limit over 25 minutes.** Raw private memory swings
    by 10–20 MB with garbage not collected yet, so comparing two raw readings says little. 3 MB in 25 minutes would
    be about 7 MB an hour, small next to the swings but clearly visible in the trend, which is reported too.
85. **Your own mouse and keyboard win by default, and the phone takes over again 3 s after you stop.** Held input is
    let go of after 5 s without a touch on the phone, and on the PC after 7 s with nothing sent (5 s plus 2 s for a
    slow network, so the phone's own release normally comes first). Both times can be changed through the Remote API
    (`localPauseSeconds` 1–30, `idleReleaseSeconds` 1–60); the tray and the phone offer the on/off switch only.
86. **"Real" input means input from a device.** Windows marks simulated input (Sunshine playing the phone's input)
    with no device, and only input with a device pauses the phone. A touchscreen on the PC and input through Remote
    Desktop are seen as simulated too, so they don't pause the phone. Raw Input is only registered while a phone
    streams.
87. **The emergency stop leaves phone input and the on-screen controller off** until you turn them on again. Turning
    them on must be kept within 15 s. It lets go of mouse buttons and the Windows keys. Ctrl, Alt and Shift are the
    keys you're holding for the hotkey, and letting go of them clears them.
88. **Ending a stream:** Sunshine has no "end this session" command, so PocketPC disables each streaming phone in
    Sunshine for half a second and enables it again. If PocketPC stops in between, the next start enables them
    again. Sunshine versions without that command get the running app closed instead.
89. **Dark screens come back after 60 minutes by default** (choices: 15 min to 24 h, or never; the API takes 5–1440).
    It's only armed when the last phone leaves while the screens are dark, so a schedule or auto-Away that darkens
    them with no phone connected isn't undone.
90. **After a crash, and in safe mode, privacy mode brings the screens back instead of hiding them again.** After a
    clean Windows restart it stays on as before. A crash with the on-screen controller in use switches the controller
    off; any crash also starts keep-awake off.
91. **"Keep these settings?" is asked only for riskier changes:** phone input on, the controller allowed, real input
    no longer pausing the phone, a shorter pause, a longer idle release, and a longer (or no) screens' auto-restore.
    Safer changes apply at once.
92. **Reset everything keeps the PC's id, port and "start with Windows"**, so phones stay paired, unless you choose
    to forget pairing (then the PC gets a new id). A reset or restore happens at a fresh start: PocketPC saves what to
    do, restarts, and applies it before anything is loaded. It then runs normally, also if it was in safe mode, since
    the risky settings were just reset.
93. **Backups keep the last 5 versions** of `settings.json`, `safety.json`, `privacy.json`, `sound.json`, `power.json`,
    `presets.json` and `status.json`: never pairing, keys or passwords. A new one is only made when something changed.
    Restoring never brings back a running state (privacy mode, a muted room, keep-awake) and keeps the PC's id and port.
94. **The phone's "Reset everything"** also sets the app's stream settings back to their defaults. It keeps the PC
    list and pairing, and auto-Away stays as it is.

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
| Hardware-test fixes (verify, never assume) | Automated (C#): lights are never "off" unless read back; an app needing setup gets nothing sent and the phone gets the reason and fix; G HUB is asked one read-only question (against a fake G HUB agent answering like the real one) and another app on top (Opera GX) is "needs setup" naming it, with an error, a silent agent or no agent reported instead of assumed, and PocketPC still let go when privacy mode ends; an app that throws or hangs is a failure; GG not offered without a SteelSeries device; gamma goes as dark as Windows allows, restores the exact table, is re-applied when reset, survives a restart, and a refusal everywhere leaves the table untouched; "Automatic" never picks the black window; a monitor change is "confirmed" only when the monitor reports it back, and a silent monitor is asked again a few times then left alone; keep-awake refused by Windows is an error with the reason; status notes (needs setup with the fix, unavailable, "No reading yet"), GPU source and card; LibreHardwareMonitor values with a decimal comma and the CPU sensor picked over GPU and disks; one app on several outputs and processes is one entry with its outputs, and a partly applied change is reported. **Java:** a pairing QR is read from a screenshot, also inverted; no QR gives nothing. **On your PC:** **Self-check…** (pass/fail per area), **Test dimming**, **Test lights…**, and `--measure-cycles 30` for the 30-minute connect/disconnect memory test. |
| Controller lockout: your own input wins | Automated (C#, a stand-in for the PC's real mouse and keyboard): real input pauses phone input at once and lets go of what the phone held; the phone takes over again 3 s after it stops; nothing is watched while no phone streams; switching it off must be kept. **Java:** the phone's input gate drops presses and movement while paused but never a release. **CI on Windows:** `--test-safety` checks that simulated input is never taken for the real mouse and keyboard, and that a held mouse button and Shift are let go of. |
| Nothing stays held | Automated: a streaming phone that disconnects, sleeps or is killed has everything let go of at once on the PC; held input with nothing sent is let go of after 7 s. **Java:** pausing for any reason, the idle time, the app leaving the screen, layout editing and disconnecting let go of every key, button, touch and the controller's sticks and triggers. |
| Emergency hotkey | Automated, through the real controllers: lets go of held buttons, switches phone input and the controller off (kept after a restart), undoes a change waiting to be kept, ends the stream in Sunshine (also an older Sunshine, and a stop interrupted halfway is repaired at the next start), brings back the screens (privacy mode, a monitor switched off from the phone), the sound (unmuted, cap off), power (keep-awake off, countdown cancelled) and the lighting; works in every state (each step on its own: a failing or hanging one doesn't stop the others). **CI on Windows:** the hotkey registers and fires. |
| Keep these settings? | Automated (C# with a fake clock, and Java ↔ C# interop against the real companion in real time): a riskier change goes back by itself after 15 s; **Keep** keeps it; **Undo now** undoes it at once; safer changes need no answer; tray changes too; quitting with a change waiting undoes it; a reset undoes a change nobody kept. |
| Crash, safe mode, startup | Automated: killed with the on-screen controller in use, the next start has it off and says why; a crash without it still starts safely and says so; a normal exit isn't a crash; a damaged marker or safety file; privacy mode brings the screens back after a crash; safe mode starts with phone input, the controller and keep-awake off and schedules not armed, and refuses to turn phone input on. **Java:** the phone's controller stays off after a stream that didn't end normally. |
| Reset and backups | Automated (C#, and Java ↔ C# interop): input-only reset from the phone applies at once; everything from the tray restarts and keeps pairing; from the phone it can also forget pairing; in place without a restart; backups keep 5, skip duplicates and never bring back a running state; restoring from the phone; unknown and invalid backup ids are refused. **Manual:** the phone's reset dialog, and resetting the phone alone with the PC off. |
| Dark screens come back | Automated: armed when the last phone leaves while the screens are dark, and fires after the set time; a phone coming back, or "never", cancels it; screens darkened with no phone connected are left alone; the lighting comes back with them. |
| Phone: exit button and layout editing | **Manual** (Android screen): ✕ Exit is visible over the controller, also while editing the layout; ⚙ needs a long press; the banner says why input is paused. |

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
