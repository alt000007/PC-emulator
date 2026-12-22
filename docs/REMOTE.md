# The Remote tab

Both PocketPC apps have a **Remote** tab. It controls screen brightness and monitor power, sound (including Sonar),
keep-awake and power actions, presets and a status panel, at home and through Tailscale.
Its key feature is **privacy mode**: it darkens your screens through the monitors' own hardware controls (DDC/CI)
or the graphics card's gamma table (a black window only if you pick it as a fallback), and mutes the room (and, if you like, switches the RGB lighting
off). The PC keeps working and stays unlocked, and screen capture still sees the desktop.

## Overview
- **Phone:** a **Remote** button (sliders icon) next to Settings and Help opens the Remote screen. It shows:
  - which PC it controls, with **Change** if you paired more than one
  - whether it's connected on your home network or through Tailscale
  - **Test connection**, which shows how fast the PC answers
  - **Privacy mode:** **Hide the screens** hides every monitor from the room and mutes the room; **tap to restore**
    puts back brightness, contrast, power and sound exactly as they were. Each monitor shows how it's hidden, with
    **Change** to pick another way. **Mute the room sound too** can be switched off, and **Switch the RGB lighting off
    too** switched on (SteelSeries GG and Logitech G HUB).
  - **Presets:** see [Presets and schedules](#presets-and-schedules) below
  - **Screens:** a brightness slider for every real monitor, contrast and an on/off switch for each monitor that
    supports hardware control (DDC/CI), plus an **All screens** brightness slider when there are two or more. Under
    each brightness slider a line says how it works (the screen's own control, or Windows dimming) with **Change**
    to pick the other. If a monitor ignores its own brightness control, the slider switches to Windows dimming by
    itself and says so: see [When the brightness slider doesn't change the screen](#when-the-brightness-slider-doesnt-change-the-screen).
    A monitor without DDC/CI says so and tells you where to switch it on. **Find screens again** rescans after you
    plug in a monitor or change its menu.
  - **Sound:** see [Sound](#sound) below
  - **Power:** see [Power](#power) below
  - **Status:** see [Status](#status) below
  - **Away from home:** see [Away from home (Tailscale)](AWAY-FROM-HOME.md#set-up-tailscale)
  - **Phone control & safety:** whether the phone may use the PC's mouse and keyboard, the on-screen controller,
    the emergency hotkey, **Reset settings…** and **Restore a backup…**: see [ways out](SAFETY.md).
    Also: the passkey for risky actions, **Run PocketPC as administrator**, and whether the PC has the virtual
    gamepad driver
- **Touchpad** button: the phone as the PC's mouse and keyboard, see [Touchpad](CONTROLS.md#touchpad-the-phone-as-the-pcs-mouse-and-keyboard).
  **Lock now** locks the app at once (see [Passkey lock](SECURITY-DESIGN.md#passkey-lock)).
- **The top line** says which network the phone uses (home network, or Tailscale over mobile data or another Wi-Fi),
  how long the PC takes to answer, and the mobile data used
- **Live connection:** while the screen is open, the PC pushes every change to the phone. Nothing is polled.
  Leaving the screen closes the connection, and the phone reconnects by itself if it drops.
- **PC:** the PocketPC window has a **Remote** column and an **Allow Remote control / Turn off Remote control** button
  for each phone. Turning it off blocks only the Remote screen: streaming keeps working. The phone's open Remote
  screen is disconnected right away.
- **Command log:** every command from a paired phone is written to `%LOCALAPPDATA%\PocketPC\commands.log`.
  Open it from the tray menu or the window (**Command log…**).
- **Refused requests** (an unpaired or revoked device, no session, too many connections) go to a separate
  `refused.log` (tray › **Refused requests log…**), at most one line per address and reason every 10 seconds (then a
  count) and 20 lines per 10 seconds in all. A device that floods the PC can't push real commands out of the command
  log.
- **Screens on the PC:** the companion finds your monitors when it starts and again whenever Windows reports a display
  change, so the phone's list stays current. Monitor "off" is the monitor's own standby (DDC/CI): Windows stays
  unlocked and awake, and your programs keep running.
- **A monitor without DDC/CI** (Windows gives PocketPC no handle to talk to it, `no_handle`) can't have its
  backlight set from the PC. Its brightness slider uses **Windows dimming** instead, which follows Windows
  HDR: see [Windows dimming in SDR and HDR](#windows-dimming-in-sdr-and-hdr). A monitor
  that doesn't answer DDC/CI is still asked again after 5 s, 15 s, 1 min and 5 min (the phone shows "asking it
  again…"), in case it was only waking up. To see what the PC finds, run `PocketPC.exe --list-monitors` and open
  `%TEMP%\pocketpc-monitors.json` (it also lists each screen's colour mode and Windows' dimming limit).
- **Windows HDR:** with HDR on, Windows ignores colour tables but still reads back the table that was written. So
  PocketPC detects HDR, uses a way that really dims in HDR, and asks you once whether the screen got darker.

## When the brightness slider doesn't change the screen
DDC/CI can be flaky: commands get lost on the cable, and some monitors **accept a brightness command and ignore it**
in some picture modes. So:
1. **Every change is tried up to 3 times**, then the monitor is asked for its brightness 250 ms later. A value it
   didn't take is written once more and checked again.
2. **If it still refuses, the phone says why**: Windows' own reason in words (e.g. "the graphics driver couldn't
   send it to the monitor"), not just "check DDC/CI".
3. **If the monitor ignores brightness twice in a row, the slider switches to Windows dimming by itself** and the
   phone says so. Windows dimming darkens the picture on the graphics card (a darker colour table for that screen),
   so it works on any monitor. It can only go **darker** than the monitor's own brightness, and Windows refuses
   tables that are too dark: **the lowest is often about 50 %**, and the phone shows it ("lowest 50 %"). For darker,
   set the monitor's own brightness low once in its menu and use the slider from there.
4. **Change** (under the slider) lets you pick: **Automatic** (the default: the screen's own control, Windows dimming
   if the screen ignores it), **The screen's own control (DDC/CI)** or **Windows dimming**. The choice is kept per
   monitor. **Find screens again** gives the screen's own control another try after you changed the monitor's menu.

**To make a monitor's own brightness control work** (it's better: it really dims the backlight), open the monitor's
menu. The names differ between brands and models:
- **Motion blur reduction (often "MPRT" or "Anti Motion Blur"): Off.** It locks the brightness on some monitors.
  If the monitor's own **Image › Brightness** is greyed out, this (or the next point) is why.
- **Night Vision: Off**, and **HDR: Off** if the menu has it.
- **Picture mode: User** (or Custom). Modes like **sRGB**, **Eco** or **Anti-Blue** can
  lock the brightness.
- **DDC/CI: On**, if the menu has the setting.

Then on the PC: **Self-check… › Test brightness (screen changes)…** changes the brightness by 40 % for a moment,
asks whether you saw it, puts it back, and if the screen didn't change, offers to switch that monitor to Windows
dimming. Or run `PocketPC.exe --test-brightness` (PocketPC closed) and open `%TEMP%\pocketpc-brightness.json`: per
monitor, whether each write was accepted, what the monitor read back, and Windows' error if any.

Windows dimming is **never left behind**: it's put back to normal when PocketPC closes (and applied again when it
starts), reset after a crash or in safe mode, and undone by the emergency hotkey and by "dark screens come back".
If Night light or a colour tool (f.lux, the AMD software's colour settings) changes the picture, PocketPC leaves it
alone instead of fighting it. Privacy mode keeps working as before and puts the dimmed level back when it ends.

## Windows dimming in SDR and HDR
PocketPC can't change the backlight of a monitor without DDC/CI. It dims the picture the PC sends instead, and the
way depends on whether Windows HDR is on for that screen (the phone says which, under the slider):

| Windows HDR | How the slider dims | How far | The stream and screen capture |
|---|---|---|---|
| **Off** (SDR) | The screen's **colour table** on the graphics card (gamma ramp) | About **50 %** with Windows' default limit; further with **Allow darker dimming** (below) | Keep the **normal picture**: the table is applied after capture, on the way to the cable |
| **On** (HDR) | Windows' **SDR content brightness** (Settings › System › Display › HDR) | From your own setting down to Windows' lowest, **80 nits**. HDR videos and games keep their own brightness | Get darker too (capture sees what Windows composes). **Clean SDR** (on by default) switches HDR off while the phone streams, so the colour table is used and the stream stays normal |

- **Every change is checked** by reading it back from Windows; a value Windows didn't take is never reported as done,
  and the phone says why (e.g. "Windows wouldn't change this screen's SDR content brightness"). Because a read-back
  can't see the screen, the first time each way is used the phone asks **"Did the PC's screen get darker?"**. **No**
  is remembered for that screen and shows what usually blocks it: with an AMD card, **Radeon Software › Display ›
  Custom Color** (and Color Temperature Control) must be off, and Night light or a colour tool can hold the picture.
- **Switching HDR on or off while dimmed** moves the same level to the other way within 3 seconds.
- **The exact original is always put back**: the original colour table and the original SDR content brightness (to
  the nit) when you move the slider back to full, when PocketPC closes, **60 seconds after the last phone
  disconnected**, after a crash (at the next start), in safe mode, with the emergency hotkey (Ctrl+Alt+Shift+P) and
  with "dark screens come back". If HDR was switched off in between, the SDR content brightness is put back the next
  time HDR is on.
- **Allow darker dimming** (colour table only): Windows normally refuses colour tables darker than about half. One
  registry setting, `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM\GdiIcmGammaRange` = **256** (the
  value colour-calibration tools use), lifts that. PocketPC sets it only when you ask: the phone's **Allow darker
  dimming** button (shown when the colour table is stuck at its limit) or the tray menu's **Allow darker Windows
  dimming…**. Windows asks for administrator permission on the PC, and it counts **after a restart**. To undo it, run
  `PocketPC.exe --default-dimming-limit` (Windows asks for permission again) and restart.
- **Check it on the PC:** **Self-check… › Test dimming** dims each screen for about 2 seconds with the way that fits
  its current mode, reads it back, says whether screen capture still saw the normal picture, and puts the exact value
  back. The colour mode and the dimming way also appear in the self-check's **Monitors** lines.

## Privacy mode
Hides the screens from the room while the PC keeps working. Windows stays unlocked and awake, and screen capture
(OBS, screenshots, automation tools) still sees the real desktop. Each monitor gets the best method it supports,
and the phone shows the method in use for each monitor and whether the PC could check it worked:

| Monitor | Method ("Automatic") | What the room sees |
|---|---|---|
| DDC/CI with "off", on HDMI/DVI/VGA | **Screen off**: the monitor's own standby | Black, backlight off |
| DDC/CI on DisplayPort, or one that disconnected in standby before | **Dimmed + darkened by Windows**: brightness and contrast 0 over DDC/CI, plus the graphics card's gamma table | Very dark |
| No DDC/CI | **Darkened by Windows** (gamma) | Dark, as dark as Windows allows (see below) |
| Nothing of the above works | **Nothing automatic.** The phone says so and why; you can pick the black window yourself | Unchanged |

**The black window is never picked automatically.** It's offered under **Change** as a labelled fallback: it blocks
the view in the room, but Windows hides it from software capture (OBS, Sunshine, screenshots keep seeing the
desktop), while a **hardware capture card or a mirrored output would see black**. Use it only when nothing else
works for a monitor.

### How each method was chosen (monitor research)
- **HDMI vs DisplayPort:** a DisplayPort monitor in standby usually drops its "hot plug" signal, so Windows thinks it
  was unplugged: it moves your windows to another screen, and capture loses that screen. HDMI monitors usually stay
  connected in standby. So "Automatic" uses standby only on HDMI/DVI/VGA, and if a monitor still disconnects within
  90 s of standby, PocketPC remembers it and dims it instead from then on (the phone says so).
- **Gamma ("darkened by Windows")** changes the graphics card's colour table after Windows has drawn the desktop, so
  OBS, Sunshine and screenshots still see the normal picture, automation keeps working, and no window is on top.
  Windows refuses tables that are too dark (often around half brightness; it depends on the driver), so PocketPC tries
  the darkest level first, keeps the darkest one Windows actually applies (read back from the driver), and the phone
  shows the level reached. Something else resetting it (a game, HDR switching, a colour tool) is undone within 5 s.
  Turning privacy mode off writes back the exact original table, also after a PocketPC or Windows restart.
  An administrator can lift Windows' limit with the registry value `GdiIcmGammaRange` = 256 (DWORD) under
  `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM`; PocketPC only changes it when you
  choose **Allow darker dimming**. **Self-check → Test dimming**
  measures how dark each of your monitors can go. In a test with an AMD card, Windows
  accepted 50 % and refused anything darker. Capture still showed the normal picture, a simulated mouse move left
  the dimming in place, and the original table read back unchanged. So gamma alone may only halve the brightness:
  it's the last resort, not the main method.
- **Windows' own "turn off the display" message (`SC_MONITORPOWER`) isn't used:** Windows turns the screens back on
  at the next input, and simulated input (automation, remote mouse) counts as input, so the screens would come back
  as soon as anything moved the mouse. DDC/CI standby and gamma happen in the monitor or the graphics card, so input
  doesn't undo them. The self-check's dimming test nudges the mouse with simulated input and checks the gamma table
  stays.
- **Twinkle Tray** also controls brightness over DDC/CI. PocketPC doesn't need it. If Twinkle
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
- **At the PC:** press **Ctrl+Alt+Shift+P**, the [emergency hotkey](SAFETY.md): it ends privacy mode (and lets go of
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
  is connected. See [Logitech G HUB](#logitech-g-hub) for setup. To
  try it at the PC, use **Self-check → Test lights…**, which asks you whether the lights really went off.

### Logitech G HUB
PocketPC switches Logitech G HUB lighting off through G HUB's own LED SDK, the way a game does.
1. In G HUB: **Settings (gear) → Allow games & applications to control illumination**: on.
2. **Restart G HUB** after changing it: G HUB only reads that setting when it starts. PocketPC detects a G HUB that
   was started before the setting was switched on (it compares G HUB's start time with the setting) and says
   "needs setup: restart G HUB". **Self-check → Restart G HUB** does a clean restart the way Windows starts it
   (it closes G HUB's tray, agent and window and starts it again; your G HUB settings aren't touched), after asking you.
3. **Only one app gets the lights.** G HUB keeps a queue of the apps using its lighting SDK and shows only the first
   one's lighting. The others get "OK" for every command and are ignored. For example, **Opera GX's "GX Lights"**
   can be first and keep the lights: PocketPC's "off" then waits behind it and nothing changes, even with PocketPC's
   window in front. To free the lights, open Opera GX's **Settings → GX Lights**
   (`opera://settings/gx_lights_settings`) and turn off Logitech, or close Opera GX. Games and other apps using
   Logitech lighting work the same way.
   PocketPC checks this instead of guessing: after sending "off", it asks G HUB which app has the lights. It asks
   read-only, the same question G HUB's own window asks its local service (`ws://127.0.0.1:9010`,
   `GET /api/v1/integrations/active/top`). It never sends G HUB anything else there. Another app on top is "needs
   setup", naming the app and the step above; the self-check asks before sending anything. If G HUB can't be asked,
   the result stays "sent, not confirmed" and says so.
4. **Self-check → Test lights…** switches the lights off and asks you whether they're off. Logitech's SDK can't report
   what the lights show, so even with PocketPC first in G HUB's queue, only your eyes can confirm it.

What PocketPC can't do through G HUB, and says so:
- **Windows Dynamic Lighting:** some Logitech devices also appear in Windows' **Settings → Personalization → Dynamic Lighting**.
  When Dynamic Lighting is in charge of a device, it can override G HUB. PocketPC only mentions it when Dynamic
  Lighting is on and not switched off for every device.
- **Keyboards without software lighting control:** G HUB lists them but can't control their lighting, so PocketPC
  can't switch it off. Use the keyboard's own brightness key.
- PocketPC gives the lighting back to G HUB when privacy mode ends, so your own profile comes back exactly.

## Sound
- **Volume:** the main slider is the output you actually hear. With Sonar running, that's the real device Sonar plays
  on (your headphones or speakers), not "Sonar - Gaming", whose Windows volume only scales the game channel.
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
  starting or stopping sound), nothing is polled.
- **Outputs:** every output with volume, mute and **The room hears this**. PocketPC guesses it from the driver: real
  devices (HD Audio, HDMI, S/PDIF, USB, Bluetooth) yes, virtual ones (Sonar, Voicemeeter, VB-Cable) no.
- **Media:** what's playing (app, title, artist) with previous, play/pause and next, through Windows' media sessions.
- To see what the PC finds, run `PocketPC.exe --test-sound` and open `%TEMP%\pocketpc-sound.json`. It changes nothing.

## Power
- **Keep the PC awake:** for 30 minutes, 1, 2 or 4 hours, or until you switch it off. The PC won't sleep; the screens
  can still turn off (or stay hidden by privacy mode). It carries on after PocketPC or Windows restarts, unless its
  time ran out meanwhile. **Verified without admin:** the phone shows "Windows confirmed" only when Windows accepted
  PocketPC's own power request; if Windows refuses it, the phone shows the error instead of "on". (`powercfg
  /requests` needs an administrator prompt, so it's only an optional extra in the self-check.)
- **Lock, Sleep, Restart, Shut down:** the phone asks first ("Shut down the PC?", with what it means), then the PC shows
  **Shutting down in 10 s (asked by your phone) – Cancel** on top of everything. **Cancel** works on the phone and at the
  PC (closing the notice or pressing Esc cancels too). One action at a time. If Windows refuses, the phone says so.
- **One-tap Lock (🔒)** beside **⌨ Keyboard**, on the stream and the touchpad: locks at once, no question and no
  countdown (see [Lock and brightness beside ⌨ Keyboard](CONTROLS.md#lock-and-brightness-beside--keyboard)). The phone says
  "locked" only after Windows reports the session locked.
- **Night light** and **Do Not Disturb** (Windows' notifications off: no banners, no notification sounds). A switch is
  hidden when this Windows doesn't offer it.
- Everything is in the command log, including the countdown's end: `PC (countdown) | - | power.shutdown | done (asked by Pixel)`.
- To see what the PC finds, run `PocketPC.exe --test-power` and open `%TEMP%\pocketpc-power.json`. It changes nothing.

## Presets and schedules
- **Away, Night, Normal:** one tap each on the phone, or from the tray menu (**Presets**). Out of the box:
  - **Away:** privacy mode on, volume cap 20 %, keep the PC awake.
  - **Night:** brightness 30 % (screens with hardware control), volume cap 30 %, night light on.
  - **Normal:** privacy mode off, no cap, keep awake off, night light off. **Save current as Normal** makes it your
    usual values instead: each screen's brightness, the volume, the cap, keep awake, night light and Do Not Disturb.
- **Edit** shows what a preset changes; each setting can be **Leave as it is**. **Reset to default** brings back the
  values above. Presets are kept on the PC, so they're the same on every paired phone.
- If something can't be applied, the rest still is, and the phone says what was skipped and why (for example
  "brightness (privacy mode is on)" or "brightness (no hardware control)").
- **Schedules** run on the PC, so they work with the phone off. Two come switched off: **Night at 23:00** and **Normal at
  08:00**, every day. Switch them on, change the preset, time or days, or add your own (up to 20). If the PC is asleep
  when one is due, that run is skipped rather than done when it wakes.
- **Auto-Away** (off by default, a setting of this phone): when the phone can no longer reach the PC on your home
  network but still can through Tailscale, it applies **Away** 5 minutes later. It's checked only when Android reports
  a network change: no location, no polling. Coming home doesn't turn privacy mode off; one tap does. On phones with strict
  battery saving (such as Xiaomi's HyperOS),
  set PocketPC's battery saver to **No restrictions** and allow **Autostart**, or Android may not run the check.
- Everything is in the command log: `Pixel | … | presets.apply {"preset":"away"} | ok`, and for schedules
  `PC (schedule) | - | presets.apply night | ok: skipped brightness: no_ddc`.

## Status
- **CPU, memory and GPU:** load in percent (GPU like Task Manager: its busiest engine), memory used of total, video
  memory used, and temperatures. Updated every 2 seconds while the Remote screen is open. When no phone has it open,
  the PC measures nothing at all.
- **Every number is real or explained:** a reading PocketPC can't get shows **unavailable** with the reason, or
  **needs setup** with the one step that makes it work. Nothing is left blank or shown as 0 by guess.
- **GPU load and video memory** come from the graphics card's own interface: **AMD ADL** or **NVIDIA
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

### LibreHardwareMonitor (CPU temperature)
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

### GPU usage: vendor interfaces and Windows counters
Task Manager's GPU numbers come from Windows' "GPU Engine" performance counters. On some PCs those counters answer
with no data (`PDH_NO_DATA`), so PocketPC asks the card's own driver first:
- **AMD:** AMD's ADL library, installed with the Radeon driver: load (OverdriveN activity) and video
  memory used and total. ADL can also list other brands' adapters, so only AMD's own are used.
- **NVIDIA:** NVML (`nvml.dll`, installed with the GeForce driver): load and memory.
- **Others, or when the driver's library is missing:** Windows' counters. If those have no data either, the phone
  shows "GPU load unavailable" with the reason.

PocketPC doesn't need the counters, but broken ones can sometimes be repaired. Two standard repairs exist, both need
an administrator prompt, and PocketPC never runs them: `lodctr /R` (rebuilds Windows'
performance counter list from its backup) and `winmgmt /resyncperf` (re-registers them with WMI). The GPU counters
themselves come from the graphics driver, so if those don't help, reinstalling that driver is the other fix.

### Self-check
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

## How much CPU and memory PocketPC uses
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
- **`PocketPC.exe` isn't compressed** (170 MB on disk instead of 70 MB): a compressed single-file exe unpacks the whole
  program into private memory at every start. Measured on a Windows 11 PC with a phone connecting every 22 s
  (`--measure-cycles`):

  | Build | Working set, idle | Private, idle | Private, phone connecting |
  |---|---|---|---|
  | Compressed | 222 MB | 88 MB | ~101 MB |
  | Not compressed (used) | 106 MB | 29 MB | ~38 MB |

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
  In a 30-minute run on a Windows 11 PC (82 connections, none failed) it was **flat**: private memory after a full collection stayed between 39 and 44 MB (trend +1.4 MB an hour), handles
  +11, threads +1.
- Run `PocketPC.exe --measure` on your own PC to compare (about 5 minutes; close PocketPC first).
