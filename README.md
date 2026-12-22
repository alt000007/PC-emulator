# PocketPC

Use your Windows PC and play PC games on your Android phone:

1. **Stream from your PC** (main mode), built on Sunshine + Moonlight.
2. **Run Windows programs locally on the phone**, built on Wine + Box64/FEX (Winlator-based). *(Coming in a later step.)*

**New here? Follow the [setup guide](docs/SETUP.md):** every step on the PC and the phone, and what to do when something
goes wrong.

## Status

| Step | State |
|---|---|
| 0. Research report | ✅ [docs/RESEARCH.md](docs/RESEARCH.md) (includes decisions for your phone and Roblox) |
| 1. PC companion + pairing | ✅ this version |
| 2. Streaming with auto quality | next |
| 3. Touch controls + editor | – |
| 4. Game launcher + profiles | – |
| 5. Wake-on-LAN + remote access | Remote access ✅ (Tailscale, streams too). Wake-on-LAN needs a device at home ([why](#wake-on-lan-away-from-home-honest-answer)) |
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
- **Pairing links and photos are checked.** The phone shows the PC's addresses before pairing, refuses addresses
  outside your home network and Tailscale, and never replaces a PC you already paired with: remove it first (PC list
  › **Change** › **Remove**).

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
| 11. Controller lockout fix: your own input always wins, emergency hotkey, safe mode, reset and backups ([ways out](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out)) | ✅ |
| 12. Controller fix, touchpad with mouse gestures, passkey lock, remote access checks ([details](#controller-touchpad-passkey-lock-and-remote-access)) | ✅ this version |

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
  - **Away from home:** see [Away from home (Tailscale)](#away-from-home-tailscale) below
  - **Phone control & safety:** whether the phone may use the PC's mouse and keyboard, the on-screen controller,
    the emergency hotkey, **Reset settings…** and **Restore a backup…**: see [ways out](#if-the-phone-takes-over-your-pcs-mouse-safety-and-ways-out) below.
    Also: the passkey for risky actions, **Run PocketPC as administrator**, and whether the PC has the virtual
    gamepad driver
- **Touchpad** button: the phone as the PC's mouse and keyboard, see [Touchpad](#touchpad-the-phone-as-the-pcs-mouse-and-keyboard).
  **Lock now** locks the app at once (see [Passkey lock](#passkey-lock)).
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
- **Your MSI MAG 242F has no DDC/CI** (Windows gives PocketPC no handle to talk to it, `no_handle`), so its
  backlight can't be set from the PC. Its brightness slider uses **Windows dimming** instead, which follows Windows
  HDR: see [Brightness on your MSI MAG 242F (SDR and HDR)](#brightness-on-your-msi-mag-242f-sdr-and-hdr). A monitor
  that doesn't answer DDC/CI is still asked again after 5 s, 15 s, 1 min and 5 min (the phone shows "asking it
  again…"), in case it was only waking up. To see what the PC finds, run `PocketPC.exe --list-monitors` and open
  `%TEMP%\pocketpc-monitors.json` (it now also lists each screen's colour mode and Windows' dimming limit).
- **Why the slider "worked" but nothing changed:** with Windows HDR on, Windows ignores colour tables but still reads
  back the table that was written, so the old check passed while the screen stayed the same. Now HDR is detected and
  a way that really dims in HDR is used, and you're asked once whether the screen got darker.

### When the brightness slider doesn't change the screen
The slider used to send one DDC/CI command and hope. On your PC (MSI MAG 242F, HDMI, Radeon RX 580) DDC/CI is
flaky: commands get lost on the cable, and MSI monitors also **accept a brightness command and ignore it** in some
picture modes. Now:
1. **Every change is tried up to 3 times**, then the monitor is asked for its brightness 250 ms later. A value it
   didn't take is written once more and checked again.
2. **If it still refuses, the phone says why**: Windows' own reason in words (e.g. "the graphics driver couldn't
   send it to the monitor"), not just "check DDC/CI".
3. **If the monitor ignores brightness twice in a row, the slider switches to Windows dimming by itself** and the
   phone says so. Windows dimming darkens the picture on the graphics card (a darker colour table for that screen),
   so it works on any monitor. It can only go **darker** than the monitor's own brightness, and Windows refuses
   tables that are too dark: **on your PC the lowest is about 50 %**, and the phone shows "lowest 50 %". For darker,
   set the monitor's own brightness low once in its menu and use the slider from there.
4. **Change** (under the slider) lets you pick: **Automatic** (the default: the screen's own control, Windows dimming
   if the screen ignores it), **The screen's own control (DDC/CI)** or **Windows dimming**. The choice is kept per
   monitor. **Find screens again** gives the screen's own control another try after you changed the monitor's menu.

**To make the MAG 242F's own brightness control work** (it's better: it really dims the backlight), open the
monitor's menu with the joystick at the back. Menu names differ a little between firmware versions:
- **MPRT (Anti Motion Blur): Off**, in the **Gaming** menu. MPRT locks the brightness on MSI monitors; it's the most
  common cause. If the monitor's own **Image › Brightness** is greyed out, this (or the next point) is why.
- **Night Vision: Off**, and **HDR: Off** if the menu has it.
- **Picture mode: User** (in **Gaming** or **Professional**). Modes like **sRGB**, **Eco** or **Anti-Blue** can
  lock the brightness.
- **DDC/CI: On**, if the menu has the setting (the scan already finds yours, so it's probably on).

Then on the PC: **Self-check… › Test brightness (screen changes)…** changes the brightness by 40 % for a moment,
asks whether you saw it, puts it back, and if the screen didn't change, offers to switch that monitor to Windows
dimming. Or run `PocketPC.exe --test-brightness` (PocketPC closed) and open `%TEMP%\pocketpc-brightness.json`: per
monitor, whether each write was accepted, what the monitor read back, and Windows' error if any.

Windows dimming is **never left behind**: it's put back to normal when PocketPC closes (and applied again when it
starts), reset after a crash or in safe mode, and undone by the emergency hotkey and by "dark screens come back".
If Night light or a colour tool (f.lux, the AMD software's colour settings) changes the picture, PocketPC leaves it
alone instead of fighting it. Privacy mode keeps working as before and puts the dimmed level back when it ends.

### Brightness on your MSI MAG 242F (SDR and HDR)
The MAG 242F has no DDC/CI, so PocketPC can't change its backlight. It dims the picture the PC sends instead, and the
way depends on whether Windows HDR is on for that screen (the phone says which, under the slider):

| Windows HDR | How the slider dims | How far | The stream and screen capture |
|---|---|---|---|
| **Off** (SDR) | The screen's **colour table** on the graphics card (gamma ramp) | About **50 %** with Windows' default limit; further with **Allow darker dimming** (below) | Keep the **normal picture**: the table is applied after capture, on the way to the cable |
| **On** (HDR) | Windows' **SDR content brightness** (Settings › System › Display › HDR) | From your own setting down to Windows' lowest, **80 nits**. HDR videos and games keep their own brightness | Get darker too (capture sees what Windows composes). **Clean SDR** (on by default) switches HDR off while the phone streams, so the colour table is used and the stream stays normal |

- **Every change is checked** by reading it back from Windows; a value Windows didn't take is never reported as done,
  and the phone says why (e.g. "Windows wouldn't change this screen's SDR content brightness"). Because a read-back
  can't see the screen, the first time each way is used the phone asks **"Did the PC's screen get darker?"**. **No**
  is remembered for that screen and shows what usually blocks it: on your RX 580, **Radeon Software › Display ›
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
- **One-tap Lock (🔒)** beside **⌨ Keyboard**, on the stream and the touchpad: locks at once, no question and no
  countdown (see [Lock and brightness beside ⌨ Keyboard](#lock-and-brightness-beside--keyboard)). The phone says
  "locked" only after Windows reports the session locked.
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
opened on your router, and the free Personal plan is enough. (Why Tailscale and not Radmin VPN:
[which private network](#away-from-home-which-private-network).) Setup, once:
1. **Install Tailscale on the PC** ([tailscale.com/download](https://tailscale.com/download)) and sign in. It starts
   with Windows.
2. **Install Tailscale on the phone** (Play Store) and sign in to the **same account**. Leave it connected (on
   HyperOS, also allow it **Autostart** and set its battery saver to **No restrictions**).
3. In the **Tailscale admin console** (login.tailscale.com → Machines), open the PC → **⋯** → **Disable key expiry**.
   Otherwise the PC drops off every few months until you sign in again at it.
4. **Open the Remote screen once at home.** The phone learns the PC's Tailscale address from the PC (no need to pair
   again), and the **Away from home** section shows **Ready** after you tap **Test through Tailscale**.
5. **Go back to the PC list once.** The phone hands the Tailscale address to the streaming part, so **Desktop** and your
   games stream through Tailscale too when you're away. At home the stream still goes straight over your home network.
6. **Try it away:** switch the phone's Wi-Fi off. The Remote tab's top line says **Tailscale over mobile data** with
   the time the PC takes to answer; the touchpad and streaming work the same way. Then check that
   [nothing is open to the internet](#verify-nothing-is-open-to-the-internet) (**Check from outside**).

Away from home, everything still needs the pairing, your passkey and a session: Tailscale only carries the connection.
On mobile data the app saves data by itself (see [Mobile data](#mobile-data)).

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

## Controller, touchpad, passkey lock and remote access

### Why the on-screen controller did nothing (the cause)
I followed each step: phone touch → event sent → received → injected → result. The PocketPC companion wasn't in
that path at all.
- **The path:** the on-screen controller is Moonlight's touch gamepad. Your touches become **Xbox gamepad input**,
  which goes to **Sunshine** (not to the PocketPC companion). Sunshine plays it on the PC through a **virtual Xbox pad**.
- **Break 1: the desktop ignores a gamepad.** Windows' desktop, File Explorer, browsers and most programs don't react to
  an Xbox pad. Only games and Steam Big Picture do. So on the desktop the controller did nothing, even with every step
  working: it sent gamepad input to something that expects a mouse and keyboard. Moonlight has a "gamepad as a mouse"
  mode, but only a real controller's Start button could switch it on, never the on-screen one.
- **Break 2: no virtual gamepad driver.** Sunshine needs **ViGEmBus** to create the virtual pad. PocketPC's installer
  never installed or checked for it. Without it, Sunshine drops all gamepad input, even in games (its log says
  "ViGEmBus is not installed or running").
- **Break 3: a bug from the last update.** The rule "let go of everything after 5 s without touching" counted a finger
  resting still on the screen as idle. A stick or button you were holding still was let go while you held it.
- **Ruled out:**
  - **Administrator windows:** Sunshine runs as a Windows service (SYSTEM), so its input reaches them too.
  - **"Your own input wins" pausing the phone by mistake:** it only reacts to input from a real device, and Sunshine's
    input has none (CI checks this on Windows).
  - **Wrong message format or coordinates:** that's Moonlight's and Sunshine's protocol, unchanged upstream code.
  - **The secure desktop** (administrator prompt, lock screen): it blocks input only while one is showing.

### What's fixed
- **Game controls instead of a fixed controller:** the **🎮** button at the top of a stream shows your own on-screen
  controls: a joystick for W A S D, a mouse-look area, and buttons for any key, mouse button or combo, with ready-made
  layouts (FPS / 3D, Roblox, Platformer, Mouse only) and an editor. They need nothing on the PC. The Xbox-style
  controller is still there as the **Gamepad** layout (needs ViGEmBus on the PC). See
  [Game controls (🎮)](#game-controls-).
- **A missing driver is reported:** the PC checks for ViGEmBus. When it's missing, picking the Gamepad layout explains
  how to install it and offers a layout that needs no driver, and the Remote tab → **Phone control & safety** shows it.
  The installer offers to install it. See [On-screen controller does nothing](#on-screen-controller-does-nothing).
- **The idle rule counts fingers:** a finger on the screen is never idle. Everything is still let go 5 s after the last
  finger lifts.
- **A real touchpad for the desktop:** Remote tab → **Touchpad** (below). It goes through the PocketPC companion,
  which tells the phone at every moment whether input reaches the PC, and if not, why.

### On-screen controller does nothing
1. **On the desktop:** a gamepad does nothing there. Use the **Touchpad** (Remote tab), or hold **🎮** → **Switch
   layout** → **Mouse only**.
2. **In a game:** hold **🎮** → **Switch layout** → **FPS / 3D** or **Roblox**: they press real keys and the mouse, so
   they work in any PC game that takes W A S D, with nothing to install. To use the **Gamepad** layout (an Xbox
   controller) instead, the PC needs the virtual gamepad driver **ViGEmBus**. The Remote tab → **Phone control &
   safety** says whether it's installed. To install it:
   - run `install-pc.ps1` again and answer **Y** at "Install ViGEmBus now?", or
   - open Sunshine's web page on the PC (`https://localhost:47990`) → **Troubleshooting** → install ViGEmBus.

   Restart the PC afterwards.
3. **Still nothing in a game:** check that the game accepts an Xbox controller, and look for "ViGEmBus" in Sunshine's
   log (web page → **Troubleshooting** → **Logs**).

### Roblox: the character didn't walk (the cause)
From your screen recording (Roblox, on-screen controller on):
- **The controller was in mouse mode.** In that mode the stick only moves the pointer, A and B click and the D-pad
  scrolls. Scrolling is what zoomed Roblox's camera in and out. Nothing in mouse mode presses a key, so the character
  couldn't walk.
- **Gamepad mode needs ViGEmBus on the PC**, and the stream couldn't warn you about it: the banner said **PocketPC is
  locked**, and until you unlock, the PC can't tell the phone anything (including "no gamepad driver here").
- **Fix:** the **Roblox** layout of the game controls presses real keys and the mouse, so Roblox gets exactly what a
  keyboard and mouse would send, with no driver on the PC. Tap the banner to unlock, then hold **🎮** → **Switch
  layout** → **Roblox**.

### Game controls (🎮)
On-screen controls to play the games on your PC from the phone, made of pieces you place where you like. They send
real keys and mouse input over the stream, so they need nothing on the PC (except the Gamepad layout).

**The 🎮 button** sits at the top of every stream, right of **⌨ Keyboard** (with 🔒 and ☀ when the PC is paired with
PocketPC). It looks lit while controls show.
- **Tap:** the controls appear or disappear at once.
- **Hold:** a small menu: **Show/Hide controls**, **Switch layout**, **Edit layout**, **Opacity**, **Manage layouts**.
- **Per game:** whether the controls were on, and which layout, is remembered for each game. Start that game again
  (or switch back to it on the PC) and they come back by themselves; switch to a program where you had them off and
  they go away. A program you never used them with leaves them as they are. The stream's app (Desktop, Steam, a game
  you added to Sunshine) is remembered, and so is the program in front on the PC when it's paired with PocketPC (it
  says which one, while you stream; see [How the phone knows which game](#how-the-phone-knows-which-game)).
- **Settings → On-screen Controls Settings → Show game controls** is the same switch as the button (it shows what the
  button did). Changing it there applies to every game: what was remembered per game is forgotten. Turned on there,
  the controls ask "Keep the game controls?" in the next stream (15 s, or they switch themselves off), like before.

**The pieces**
| Piece | What it does |
|---|---|
| Joystick | Holds **W A S D** (or the **arrow keys**). Diagonals press two keys. The middle (the **dead zone**, adjustable) presses nothing; a key presses when the stick points within about 67° of it and lets go beyond about 72°, so a resting thumb doesn't flicker. An optional **sprint ring** near the edge also holds **Shift** (or any key you pick) |
| Mouse-look area | Drag a finger on it to move the mouse (the camera). **Sensitivity** slider, **invert up and down**. It can **hold a mouse button while you drag** (Roblox turns its camera with the right button held) and make a **quick tap a click** |
| Button | Presses any key, mouse button, wheel notch, or a **combo of up to 4** (Ctrl + C: Shift, Ctrl, Alt and Win go first). Space, E, R, F, Q, 1–9, Esc, Tab, Ctrl, letters, F-keys, left/right/middle click, wheel up/down… **Tap** (a short press), **Hold** (pressed while your finger is down), **Toggle** (one touch holds it, the next lets go: a dot shows it) or **Repeat** (rapid fire, 2–20 a second). A button can also open your phone's keyboard (a chat button) |

Several fingers work at once: walk with the joystick, look around and press buttons together. Where there's no
control, touches go to the stream as before.

**Ready-made layouts** (hold 🎮 → **Switch layout**):
| Layout | What's on it |
|---|---|
| **FPS / 3D** | Joystick (W A S D, sprint ring = Shift), mouse-look area, 🔫 Fire (left button, hold), Aim (right button), Jump (Space), Crouch (Ctrl, toggle), Reload (R), Use (E), 1 2 3, Esc, Tab |
| **Roblox** | Joystick (W A S D), camera drag (holds the right button while you drag; a tap clicks), Jump, 🔒 Shift lock (Shift), E, + / − zoom (mouse wheel), 1 2 3, 💬 Chat (/ and your keyboard), Esc |
| **Platformer** | Arrow-key joystick, Jump (Space), Run (Shift), Z, X, Esc, Enter |
| **Mouse only** | For strategy games and clickers: L and R (mouse buttons), ✋ Drag (holds the left button: toggle), ▲ ▼ scroll, Shift, Ctrl, Space, Esc. Moving the pointer is the stream's own touch, as without controls |
| **Gamepad** | Moonlight's Xbox-style controller, for games that only take a controller. Needs **ViGEmBus** on the PC; when the PC says it's missing, picking it explains how to install it instead (see [On-screen controller does nothing](#on-screen-controller-does-nothing)) |

**Editing** (hold 🎮 → **Edit layout**): input to the PC pauses and the banner says so.
- **Drag** a control to move it, **pinch** it to resize it (a mouse-look area follows your fingers' spread sideways and
  up-down), **tap** it to change it: label or icon (text or an emoji), what it presses (a key picker with groups:
  common keys, mouse, letters, numbers, Shift/Ctrl/Alt/Win, arrows, F-keys, other), behaviour and speed, size,
  its own opacity, and for a joystick the keys, dead zone and sprint ring, for a mouse-look area the sensitivity,
  invert, drag button and tap click. **Make a copy of this control** and **Delete** are there too.
- The bar at the bottom: **＋ Add** (button, joystick or mouse-look area), **◐ Opacity** (the whole layout),
  **Cancel** (asks before throwing changes away), **✓ Done** (saves). ✕ Exit → **Finish editing the controls**, or
  tapping 🎮, saves too.
- **Manage layouts** (hold 🎮): **New** (empty or starting from another layout), **Duplicate**, **Rename** and
  **Delete** (your own layouts), **Reset to the original** (a ready-made layout you changed, or your copy of one),
  **Copy as text** and **Import**: a layout is a short text you can paste into a message or a note, and copy on
  another phone to import it. (Sharing through other apps would end the stream, so it goes through the clipboard.)
  Your changes to a ready-made layout are kept under its name, marked "(changed)".

**Safety: nothing changes from the earlier updates.** The controls' keys and clicks go through the same gate as
everything else:
- the PC's own mouse and keyboard win (phone input pauses while someone uses them), the emergency hotkey and safe
  mode switch phone input and the controls off, and the PC can forbid on-screen controls;
- everything is let go 5 s after your last finger lifts, when the stream leaves the screen (another app, a dialog,
  the notification shade), when the controls are hidden, edited or switched, and when the stream ends or drops;
  letting go always reaches the PC, even while paused;
- a key let go during a pause is pressed again only if your finger is still on that control; a toggled button turns
  itself off instead;
- if a stream with controls didn't end normally (the app was killed or crashed), the next stream starts without them
  and no game brings them back by itself until you tap 🎮;
- ✕ Exit stays on top of everything, with **Hide the game controls** and **Let go of all keys and buttons**; the
  banner says why input is paused.

#### How the phone knows which game
While a phone streams, PocketPC on the PC looks every 0.7 s at which program's window is in front and tells the phone
its process name and its own description (like `robloxplayerbeta`, "Roblox"), never a window title or anything in
it. A program has to stay in front for two looks before it counts, so a quick Alt+Tab doesn't flip the controls, and
the Start menu, search, the touch keyboard, Task Manager and PocketPC itself never count. When no phone streams it
doesn't look at all. A PC that isn't paired with PocketPC can't say, so only the stream's app is remembered there.

### Typing during a stream (your phone's keyboard)
- **⌨ Keyboard** (top of the stream, next to ✕ Exit) opens and closes your phone's keyboard. What you type is typed
  on the PC. A three-finger tap on the stream does the same.
- **It opens by itself** when you click into a Windows text box: a browser's address bar or a page's text field,
  the Start menu search, Notepad. It closes again when the focus leaves it (only if it opened by itself).
  Switch this off with ✕ Exit → **Open my keyboard when a PC text box is selected**.
- **Games draw their own text boxes** (Roblox's chat, in-game prompts), and Windows can't see inside them, so the
  PC can't tell the phone. Tap **⌨ Keyboard** there, or **💬 Chat** in the Roblox layout (it opens the chat and the
  keyboard together).
- **How the PC knows:** while a phone streams, the PC asks Windows' accessibility interface (UI Automation, the one
  screen readers use) 3 times a second whether the control with the keyboard focus takes text. Only "yes" or "no"
  goes to the phone, never which window or what's in it. When no phone streams, it doesn't look at all.
- It doesn't pop up while someone types at the PC itself.

### Lock and brightness beside ⌨ Keyboard
Two small buttons sit right next to **⌨ Keyboard**: at the top of a stream (as **🔒** and **☀**, after **🎮**) and in
the touchpad's button row (as **🔒 Lock** and **☀**). They need the PC to be paired with PocketPC, so they don't appear
in a stream of a PC that isn't (🎮 always does).
- **🔒 Lock** locks the PC at once: Windows' lock screen, like Win+L. Nothing closes, games and downloads keep
  running, and you unlock it at the PC with your Windows PIN or password. There's no question and no countdown,
  because locking loses nothing and only protects the PC (sleep, restart and shut down still ask and count down, in
  Remote → Power). **Verified:** the phone says "🔒 *PC* is locked." only after the PC has read Windows' own lock flag
  for its session (it waits up to 3 s for it). If Windows refuses, or accepts but doesn't lock, the phone says that
  instead. A lock that was already counting down from Remote → Power is replaced by this one; a shutdown counting down
  carries on.
- **☀** opens **Screen brightness**: one slider with **−** and **+** (5 % steps) for every screen that takes
  brightness, like Remote → Screens → All screens: through the screen's own control (DDC/CI), or Windows dimming for
  a screen that ignores it (see [When the brightness slider doesn't change the screen](#when-the-brightness-slider-doesnt-change-the-screen)).
  Screens that can't (a virtual screen) are listed with the reason. While privacy mode is on, brightness waits
  (privacy mode puts the screens back exactly when it ends). **Verified:** 2 s after a change the phone asks the PC
  whether the screen reported the new value back, and shows **✓ The screen reports 60 % back.** (or **✓ Windows
  dimmed the screen to 60 %.**), or what the screen really reports and why. If the screen ignored the change, it
  says PocketPC switches it to Windows dimming if it happens again; the next change then really dims the screen.
- They use the stream's or the touchpad's own connection to PocketPC, so they work at home and through Tailscale. If
  the phone's PocketPC session has run out, tapping one asks for the passkey (in place during a stream).
- **Where they sit in a stream:** right of ⌨ Keyboard, unless the Gamepad layout's top-right buttons (its default
  layout) or the screen's edge are in the way; then they move to the left of ✕ Exit. They're always above the game
  controls, and the ready-made layouts keep that strip free.

### Orientation button
At the top of every stream, left of **✕ Exit**, the first small button shows how the screen is turned. It's drawn as a
phone: with a turning arrow around it for **Auto**, lying down for **Landscape**, standing up for **Portrait**. A
locked mode also looks lit (blue).
- **Tap** to go round: **Auto** (as before: the app turns the phone to fit the picture, landscape on your phone) →
  **Landscape (locked)** → **Portrait (locked)** → Auto again. A short note says which one, and that it's remembered.
- **Locked means locked:** in Landscape or Portrait the phone's rotation sensor and the app's own turning are both
  ignored, also when you turn the phone over (no 180° flip either). Auto behaves exactly like before.
- **Hold** for a small menu: the three modes directly, the picture's size (**Fit: the whole picture**, **Zoom 1.5×**,
  **Zoom 2×**, **Fill the screen (edges cut off)**), **✋ Move the picture** and **Centre the picture**.
- **Remembered per game and for the desktop:** the mode you pick is kept for the program in front on the PC (when the
  PC is paired with PocketPC; otherwise for the stream's app), and once for the desktop on every PC (Explorer in
  front, or the Desktop app before the PC says anything). Start that game again, or switch to it on the PC, and the
  phone turns the way you left it. A program you never chose for keeps whatever is in use; a stream with nothing
  remembered starts on Auto.

**Upright (Portrait) is made to be used:**
- **The picture** fits the width without stretching (black space under it, no distortion), at the top just below the
  buttons. On your phone that's the full 1080 px width, about a quarter of the height.
- **Zoom and Fill:** hold the button and pick **Zoom 1.5×**, **Zoom 2×** or **Fill** (as tall as the screen, sides
  cut off). While the picture is bigger than the screen, **✋** appears next to the button: tap it and one finger moves
  the picture (nothing reaches the PC) until you tap ✋ again. The picture never leaves a gap at an edge. **Centre the
  picture** in the hold menu puts it back. Zoom works sideways too.
- **Taps land under your finger** in every size and position: the touch is mapped through where the picture really
  is on the screen (checked to the pixel in the tests). In "touchscreen as a trackpad" mode the pointer moves the same
  amount however the phone is turned.
- **The buttons along the top** become one smaller row in the middle (⌨ Keyboard shows just **⌨**): Orientation,
  Right-click, ✕ Exit, ⌨, 🎮, 🔒, ☀. If they don't fit, a second row appears and the picture moves down under it.
- **The phone's keyboard** opens over the empty space below the picture, so the picture stays visible while you type.
- **Game controls (🎮)** have an upright version of each layout. Until you make one, the sideways layout is fitted into
  the space under the picture (smaller, the same arrangement, nothing off the screen). **Edit layout** while upright
  saves the upright version only; the sideways one stays as it was. **Reset to the original** clears both.
- **The Xbox-style controller (Gamepad layout)** sits in a 16:9 box at the bottom, with its own upright layout (edit it
  upright like sideways). Its ⚙ button is just above the box.
- **Turning lets go of everything:** any held mouse button, the game controls' keys and the controller's sticks and
  buttons, before the screen changes shape. Nothing can stay pressed across a turn.

### Right-click button
Next to the Orientation button (and on the Touchpad screen, beside **Hold**) is **🖱**. A normal tap is a left click;
this makes a right click easy.
- **Tap 🖱** and it turns into a bold **R** on amber: your **next** tap on the picture is a right click, then it goes
  back to 🖱 and left clicks by itself (**one-shot**, the default).
- **Sticky** (Settings → **Right-click button**, or hold the button): tap it once and **every** tap is a right click
  until you tap **R** again. Sticky R has a thick white ring, so you can tell it from one-shot at a glance.
- **Hold** for a small menu: **Right click**, **Middle click** (shows **M**), **Left click (off)**, and **One-shot** or
  **Sticky** (the same setting as in Settings).
- It goes back to left click by itself when the game controls close, when the app goes to the background (home,
  another app, the screen off) and when the connection ends or drops. A menu or the notification shade doesn't reset
  it.
- The armed button also works for a drag in direct mode (press, move, lift: a right-button drag), and on the touchpad
  an armed tap clicks at once (no wait for a double tap).
- **No stuck buttons:** the button that was really pressed is what gets let go, so switching R on or off in the middle
  of a drag, turning the phone, or the connection dropping always lets go of the right button (tested with hundreds of
  random switches).

**The gestures work too, as other ways to right-click:**
| On the stream | Trackpad mode (Moonlight's default, "touchscreen as a trackpad") | Direct mode (touch = click there) |
|---|---|---|
| Tap | Left click (or the R/M button's click) | Left click where you tap (or R/M) |
| Two-finger tap (both lift within 0.4 s, no movement) | Right click | Right click where the first finger is |
| Long press (0.65 s, still; the phone buzzes) | Lift: right click. Move after the buzz: drag (left button, or the R/M button's) | Right button held until you lift (right-drag) |
| Two fingers moving | Scroll | Scroll |
| Three-finger tap | Opens the phone's keyboard | Opens the phone's keyboard |

**Why the gestures didn't right-click before (the cause):** the touchpad screen was fine, but the stream used
Moonlight's own touch handling, and there:
- in trackpad mode (on by default) a two-finger tap only right-clicked when the second finger lifted first; lift the
  first finger first (what most people do) and nothing happened. A long press wasn't a right click at all: after
  0.65 s it started a left-button drag;
- in direct mode a two-finger tap did nothing: the second finger started a scroll and the first finger's click was
  cancelled.

Now one touch engine handles the stream in both modes: a two-finger tap is a right click whichever finger lifts
first, and a long press is a right click (trackpad mode) or a held right button (direct mode, as before). The tests
check both lift orders and both modes.

### Touchpad: the phone as the PC's mouse and keyboard
Remote tab → **Touchpad**. It works at home and away (through Tailscale), with or without a stream.

| On the pad | On the PC |
|---|---|
| Move one finger | Move the pointer |
| Tap | Left click (sent after 0.28 s, in case a second tap follows; the **Left** button clicks at once). With **R** on, a right click at once (see [Right-click button](#right-click-button)) |
| Tap twice | Double click |
| Tap, then touch again and move | Drag (select text, move windows and files); lifting the finger drops |
| Two-finger tap | Right click |
| Long press (0.55 s, one finger still) | Right click (can be switched off) |
| Three-finger tap | Middle click |
| Two fingers moving | Scroll up/down and sideways |

- **Buttons under the pad:** **Left**, **Middle**, **Right** (held as long as your finger is on them, so you can drag
  with them too) and **Hold (drag)**, which keeps the left button down until you switch it off or tap the pad.
- **🖱 / R** beside Hold: the next tap on the pad is a right click (or every tap, when sticky); hold it for middle
  click. See [Right-click button](#right-click-button). It goes back to left click when you leave the screen or the
  connection drops.
- **Sideways:** turn the phone and the pad moves to the left with nearly the whole height, and the buttons go to the
  right (Left, Middle and Right grow to fill the space, with Hold, R, ⌨, 🔒, ☀ and the shortcuts under them). Upright
  stays as before. Turning doesn't reconnect; anything held (a drag, Hold) is let go first. In absolute mode the wider
  pad is also closer to the shape of the PC's screen.
- **⌨ Keyboard** opens the phone's keyboard; what you type is typed on the PC (Backspace, Enter, arrows included).
- **🔒 Lock** and **☀** (brightness), beside it: see [Lock and brightness beside ⌨ Keyboard](#lock-and-brightness-beside--keyboard).
- **Shortcuts:** Esc, Enter, Tab, Alt+Tab, Win, Ctrl+C, Ctrl+V, Ctrl+X, Ctrl+Z, Ctrl+A, Backspace, Delete, the
  arrows, Win+D, Alt+F4 and Ctrl+Shift+Esc (Task Manager).
- **Ctrl+Alt+Del isn't possible from any app.** Windows reserves it for the person at the PC: that's how it makes sure
  the sign-in and security screens are real. The button explains this and offers Task Manager instead.
- **⚙ Settings:** pointer speed (0.2× to 5×), acceleration (fast swipes go further, 0 to 3), **Absolute mode** (the pad
  is the PC's main screen: touch where the pointer should go), long press = right click, reverse scrolling, and the
  debug trace.

**The status line** at the top always says what's happening:

| It says | What it means and what to do |
|---|---|
| **Connected · input reaching the PC** (green) | Everything works. |
| **Blocked: the window in front (…) runs as administrator** | Windows doesn't let a normal program click or type into administrator windows (Task Manager, installers, some settings). Click another window at the PC, or see [Run as administrator](#run-pocketpc-as-administrator-off-by-default). |
| **Blocked: the PC shows a Windows security screen** | An administrator prompt, the lock screen or the Ctrl+Alt+Del screen. No app can click there; answer it at the PC. |
| **Paused: someone is using the PC's own mouse or keyboard** | Your own input always wins. The touchpad works again a few seconds after it stops. |
| **Off: phone input is switched off on the PC** | Switched off in Safety, or by the emergency hotkey. Switch it on in Remote tab → **Phone control & safety**. |
| **Off: PocketPC on the PC started in safe mode** | Start it normally from the tray menu. |
| **Unlock with your passkey…** / **Confirm with passkey** | See [Passkey lock](#passkey-lock). |
| **Connection to … lost: reconnecting… (every button was let go)** | The phone reconnects by itself. |

Below the status line: which network the phone uses (**Home network**, **Tailscale over mobile data** or **Tailscale
over another Wi-Fi**), how long the PC takes to answer, and the mobile data used.

**Nothing stays held:**
- the PC lets go of every button and key the phone held when the connection drops, when it hears nothing from the phone
  for 2 s (the phone sends a ping every 0.5 s while connected), when the PC's own mouse or keyboard is used, on the
  emergency hotkey, and when the session ends;
- the phone lets go before it disconnects, when the screen goes away, when input is blocked, and when the Hold toggle
  goes off;
- every press is followed by its release, also when the connection is cut mid-drag: CI checks on Windows that the left
  button isn't held after the connection drops in the middle of a drag.

**Debug trace** (⚙ → **Debug trace**, off by default): the pad shows the last lines, and every line also goes to the
phone's log. For each event: the touch (time), "sent", when the PC got it, how long the PC took, the result
(`injected`, or the reason it was blocked), the round trip and the window in front. That's the whole path from your
finger to Windows, with timestamps.

#### Run PocketPC as administrator (off by default)
Windows doesn't let a normal program send mouse and keyboard input into windows that run as administrator. When one is
in front, the touchpad says so and offers **Run PocketPC as administrator…** (also in Remote tab → **Phone control &
safety** and the tray menu → **Phone control**).
- **What it does:** PocketPC restarts as administrator. Windows shows its administrator prompt on the PC, and nothing
  changes until someone at the PC clicks **Yes**.
- **The trade-off:** PocketPC then has full control of the PC, so a bug, or someone with your unlocked phone, could do
  more damage. That's why it's off by default and needs the passkey again.
- **What it still can't do:** nothing can click Windows' security screens (administrator prompts, lock screen,
  Ctrl+Alt+Del screen), not even as administrator.
- **Turning it off** takes effect the next time PocketPC starts.
- **Only from a safe folder.** PocketPC refuses to run as administrator while `PocketPC.exe`, its folder or a folder
  above it can be changed by a normal user (for example an old install in `%LOCALAPPDATA%\Programs\PocketPC`): any
  program you run could replace it and get administrator rights at the next start. The phone, the tray and
  **Self-check…** say so; run `install-pc.ps1` again to move PocketPC to `C:\Program Files\PocketPC`.

### Passkey lock
PocketPC's passkey is your phone's own **fingerprint, face or screen lock** (PIN, pattern or password). PocketPC is a
native app, so it uses Android's biometric prompt with a key stored in the phone's secure hardware (Android Keystore),
not a browser (WebAuthn) passkey. The key can only be used right after you unlock with it, and it never leaves the
phone.

**Setting it up (once per PC):** right after pairing, the phone asks you to set up the passkey: one touch. A phone
paired before this update asks the next time you open the Remote tab. Your phone needs a screen lock; if it has none,
the app tells you where to set one.

**When it asks:**
- when the app starts;
- when you come back after the app was in the background longer than **Lock the app after** (PocketPC's settings,
  under **PocketPC** in the app's Settings: right away, 1, **5** (default), 15 or 30 minutes);
- when you tap **Lock now** on the Remote tab;
- before a **risky action**: shut down, restart, sleep, **Peek**, taking over the mouse and keyboard (the
  **Touchpad**, switching phone input on, allowing the on-screen controller), **Run as administrator**, and switching
  off a protection ("your own input wins", or this question itself). It doesn't ask again within 2 minutes of the last
  unlock. The ways out never ask: emergency stop, resets, privacy mode off, letting go of buttons. This can be switched
  off in Remote tab → **Phone control & safety**, or the tray menu → **Phone control** → **Ask for the phone's passkey
  again for risky actions**.

**The PC checks too, not just the app.** Unlocking signs a one-time challenge from the PC with the phone's key. The PC
checks the signature against the key it saved when you set the passkey up, and gives the phone a short-lived
**session**. Every command, the live connection and the touchpad need a valid session:
- a session ends after **10 minutes** without use, and after **12 hours** at most;
- locking the app (or the "Lock the app after" time running out) ends the phone's sessions right away and tells the
  PC, so a stolen phone with the app open in the background still has to unlock;
- a request with a missing or expired session is refused (`401`), and nothing is done;
- a cancelled or failed unlock leaves the phone without a session: the PC takes no commands from it.

Setting up streaming needs a session too. The stream itself then goes through Sunshine, which has its own pairing
and knows nothing about sessions, so for streams it's the app lock that protects you: it covers the stream screen too.

**If the passkey is lost** (new phone lock, app data cleared, phone reset): only the PC can reset it, never the phone
alone. On the PC, right-click the PocketPC tray icon → **Phone control** → **Reset a phone's passkey** → the phone (or
the **Reset passkey** button in the PocketPC window). The phone stays paired, is locked out at once, and asks to set up
a new passkey the next time the app opens.

### HTTPS: there's no certificate to install
The phone and the companion already talk only over **HTTPS with mutual TLS** (TLS 1.2 or 1.3):
- the PC's certificate is **pinned**: the pairing QR code carries its fingerprint, and the phone refuses any other
  certificate, so no certificate authority (and no "trust this certificate" step) is involved;
- the phone has its own certificate, created at pairing and kept in the Android Keystore; the PC refuses phones it
  didn't pair.

WebAuthn passkeys are a browser feature that needs a trusted HTTPS site. PocketPC is a native app, so it uses Android's
biometric API instead (as the task allowed for a native app), and needs no extra certificate, Tailscale HTTPS or local
certificate authority. Tailscale's own HTTPS certificates (`tailscale cert`) would put your PC's name in public
certificate logs, which is another reason not to use them here.

**The QR scanner** is part of the app: it uses the camera directly and doesn't need HTTPS, so HTTPS wasn't why it
failed. If scanning doesn't work, check the camera permission (Settings → Apps → PocketPC → Permissions), or use **Read
QR from a photo or screenshot** or type the address and code. Pairing itself always runs over the pinned HTTPS
connection, whichever way you enter the code; the interop tests pair over it in CI.

### Away from home: which private network
| Option | Phone app | Ports on your router | Verdict |
|---|---|---|---|
| **Tailscale** (chosen) | Android, iOS, Windows, Mac, Linux | none | **Recommended.** Free for personal use, works over mobile data and through carrier-grade NAT, encrypted end to end (WireGuard), only your own devices can join. |
| Radmin VPN | **Windows only** | none | **Can't be used:** it has no Android app, so the phone can't join it. Uninstall it if nothing else needs it. |
| ZeroTier | Android, Windows | none | Works similarly, but Tailscale is simpler to set up and PocketPC already supports it. |
| Opening ports (port forwarding, UPnP) | – | opens ports | **Never.** It puts PocketPC and Sunshine on the internet. |

Setup is in [Away from home (Tailscale)](#away-from-home-tailscale). Away from home, everything still needs the
pairing, the passkey and a session: Tailscale only carries the encrypted connection.

### Wake-on-LAN away from home: honest answer
It **can't work through Tailscale alone** on your setup. Wake-on-LAN is a "magic packet" sent on the home network's
own level (a broadcast). A sleeping or switched-off PC isn't running Tailscale, so nothing on the Tailscale network can
reach it, and Tailscale doesn't carry broadcasts.

What would be needed (one of these):
- **A small always-on device at home running Tailscale** (a Raspberry Pi, an old Android phone, a NAS) that sends the
  magic packet for you. This is the usual solution. PocketPC doesn't do it yet (step 5 in the status table).
- **A router with Wake-on-LAN in its own app** (some FRITZ!Box, ASUS and TP-Link models): wake the PC from the
  router's app.
- **Instead of waking it:** don't let it sleep. Keep-awake (Remote tab → Power) keeps the PC on while you're away, and
  privacy mode keeps its screens dark.

The PC must also allow Wake-on-LAN: in its BIOS/UEFI, and in Device Manager → network adapter → Power Management.
Wake from shut down usually needs a wired connection.

### Mobile data
**Save mobile data** (app Settings → **PocketPC**, on by default) applies only on mobile data:
- streams are limited to **4 Mbps and 30 FPS** (instead of your normal stream settings);
- the touchpad sends pointer updates every 24 ms instead of every 8 ms, and pings every second instead of every half
  second.

The Remote tab and the touchpad show the data used, and a stream says how much mobile data it used when it ends. The
counts come from Android's own per-app traffic numbers. A 30-minute stream at 4 Mbps uses about 0.9 GB.

### Verify nothing is open to the internet
PocketPC never asks your router to open anything. To check that nothing else did:
1. **On the PC:** Remote tab → **Away from home** shows **Router: no ports open to this PC ✓**, or the ports your router
   forwards to this PC. The PC asks the router through UPnP, read-only (it lists the router's forwarding rules and
   changes nothing), and only on the home network. It also checks Sunshine's own UPnP setting, which would ask the router
   to open the streaming ports. `PocketPC.exe --test-exposure` writes the same to `%TEMP%\pocketpc-exposure.json`.
2. **From outside, with the phone:** switch Wi-Fi off and tap **Check from outside (mobile data)**. The phone tries to
   connect to PocketPC's and Sunshine's ports at your home's internet address, like a stranger would. Every port must
   be closed. This needs the router to have told the PC its internet address; if your provider shares one address
   between many homes (carrier-grade NAT), nothing from the internet can reach you at all, and the phone says so.
3. **By hand:** open your router's page (usually `http://192.168.1.1` or `http://192.168.0.1`) → port forwarding /
   virtual servers / UPnP list. Nothing should point at your PC. While you're there, switching UPnP off on the router is
   a good idea.

If anything is open: in Sunshine's web page → **Configuration** → **Network** → **UPnP: Disabled**, delete the rules on
the router, and restart the PC.

## HDR streaming
**On your setup the stream is SDR, with correct colours.** Your PC can do HDR, but the phone can't show it:

| Part | HDR? |
|---|---|
| MSI MAG 242F + Windows HDR | ✅ HDR is on (it's an "HDR Ready" 1080p screen, about 300 nits) |
| Radeon RX 580 encoder (VCE 3.4) | ❌ HEVC 8-bit only, no 10-bit and no AV1 |
| Intel UHD 630 encoder (Quick Sync) | ⚠️ can encode HEVC Main10, but Sunshine captures and encodes on the graphics chip the screen is plugged into, and most motherboards' HDMI output can't do HDR |
| Redmi Note 14 4G screen | ❌ doesn't report HDR10 to Android (that's also why Moonlight showed no HDR option) |
| Redmi Note 14 4G decoder (Helio G99) | Checked when the stream starts |

So **Auto streams SDR** on your phone, and says why. A phone with an HDR10 screen gets HDR10 when the PC sends it.

**The washed-out picture, and the fix (Clean SDR).** With Windows HDR on, an SDR stream gets the HDR desktop
converted to SDR, which looks washed out (grey blacks, pale colours) or too bright. The phone can't repair that: the
detail is gone before the video leaves the PC. So with **Clean SDR** (on by default), when the stream is SDR the
phone asks PocketPC to **switch Windows HDR off while you stream**: Windows then draws a real SDR picture, with no
conversion at all. HDR comes back on **10 seconds after the stream ends** (a quick reconnect doesn't switch it twice).
PocketPC never switches on HDR that was off, and if it crashes while HDR is off, HDR comes back at its next start, in
safe mode, and with the emergency hotkey. The Remote tab shows "Windows HDR is off while the phone streams" meanwhile.

**Stream settings › HDR** (new, replaces Moonlight's HDR checkbox):
- **Auto** (default): HDR when this phone's screen shows HDR10, its decoder plays 10-bit video and the PC sends 10-bit
  HDR; SDR otherwise.
- **On**: asks for HDR even when the screen doesn't report HDR10 (some phones under-report it). It still needs a
  10-bit decoder, and on a screen without HDR the picture looks wrong.
- **Off**: always SDR.
- **Clean SDR** (checkbox under it, on): switch Windows HDR off on the PC while an SDR stream runs.

**What the stream is, on the phone:** a short note when the stream starts (e.g. `SDR · HEVC Main · 8-bit` and the
reason), the same line as the first item of the ✕ Exit menu (tap it for an explanation), and under Moonlight's
performance overlay when that's on (Settings › Show performance stats). With HDR it reads `HDR10 · HEVC Main10 · 10-bit`.

**How to get real HDR** (needs a phone with an HDR10 screen):
1. Windows: Settings › System › Display › **Use HDR** on for the streamed screen.
2. A 10-bit encoder on the graphics card the screen is plugged into: on your PC that means a newer card (AMD RX 5000
   or later, NVIDIA GTX 10 series or later, Intel Arc). Sunshine's **Adapter Name** setting stays empty.
3. Phone: Stream settings › HDR **Auto**; the stream's mode line says `HDR10`.

**If colours look washed out:** check the stream's mode line. If it says SDR, make sure **Clean SDR** is on (Stream
settings) and that the Remote tab says "Windows HDR is off while the phone streams". If Windows refused to switch HDR
off, the Remote tab says so: lower Windows' **SDR content brightness** on the PC (around 30–40 %), or switch HDR off
there yourself. If it says HDR10 but looks flat, the phone's screen probably isn't really HDR: set HDR to **Auto**.

**Performance.** Clean SDR costs nothing while you stream: it's the same 8-bit SDR encode as before, plus a black
flash of about 1–2 seconds on the PC's screen when HDR switches off at the start and back on afterwards (Sunshine
restarts its capture once). The colour-mode check is one Windows query every 3 seconds. Real 10-bit HDR couldn't be
measured here (none of your phone/encoder pairs can do it). From the encoders' specifications and Moonlight/Sunshine
users' reports: expect a 10-bit HEVC encode to use roughly 10–30 % more encoder time, the stream to need about
10–20 % more bitrate for the same quality, and latency to stay within about 1 ms of SDR on encoders that support it.
Compare it yourself with the performance overlay (decode and network latency) on an HDR phone.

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
  - It also lets go 5 s after your last finger left the screen (a finger resting on the screen, even still, counts
    as touching).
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

- **Pairing is kept** unless you also tick **forget pairing**. Then every phone must pair again, so from the phone it
  asks for your passkey again (a fresh unlock). A reset that keeps pairing never asks.
- **The PC backs up its settings first.**
- **When the PC can't be reached,** the phone still resets its own settings, and says that only the phone was reset.

### Settings backups
PocketPC keeps the **last 5 versions** of its settings in `%LOCALAPPDATA%\PocketPC\backups\`. It takes one when it
starts with changed settings, and before every reset and restore.

- **To restore:** tray › **Restore a settings backup…**, or the phone's **Restore a backup…** (asks for your passkey
  again). PocketPC restarts with those settings.
- **A restore from the phone never weakens a protection.** If the backup had the passkey check for risky actions off,
  run as administrator on, your own mouse and keyboard not winning, or Peek allowed, those keep today's safer value and
  PocketPC says so when it starts. The tray's restore, at the PC, restores everything.
- **Running states are never brought back:** privacy mode, a muted room and keep-awake stay off.
- **Pairing and passwords are never in a backup.**

### Where the settings are (to delete them by hand)
Quit PocketPC first (tray › **Quit PocketPC**, or end `PocketPC.exe` in Task Manager). Then open
`%LOCALAPPDATA%\PocketPC\` (tray › **Open settings folder**). A file you delete comes back with its defaults.

| File | What's in it |
|---|---|
| `safety.json` | phone input, on-screen controller, real-input pause, dark screens' auto-restore (**delete this one to undo a lockout by hand**) |
| `settings.json` | the PC's id and port, start with Windows |
| `privacy.json`, `display.json`, `sound.json`, `power.json`, `presets.json`, `status.json` | each feature's settings (privacy mode's saved brightness values are in `privacy.json`; each monitor's brightness method and Windows dimming level are in `display.json`) |
| `devices.json`, `server-identity.bin`, `sunshine-login.bin` | pairing (deleting them unpairs every phone) |
| `session.json` | the "is PocketPC running" marker for crash detection |
| `backups\` | the last 5 settings backups |
| `commands.log`, `refused.log`, `companion.log` | the logs (commands from paired phones; refused requests; the app's own log) |
| `sunshine-certificate.txt` | Sunshine's certificate fingerprint, so the Sunshine login is only sent to that certificate |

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
The short version. The [setup guide](docs/SETUP.md) explains every step.

### On the PC (once)
1. From **Releases**, download `PocketPC.exe`, `install-pc.ps1` and `SHA256SUMS.txt` into your **Downloads** folder.
2. Open **Windows PowerShell** from the Start menu, run this line and approve the admin prompt:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\install-pc.ps1"
   ```
   (Right-click → **Run with PowerShell** doesn't work: Windows blocks downloaded scripts started that way.) It:
   - installs **Sunshine** (with `winget`), or updates it when it's older than **2026.906.222525** (older versions
     have known security holes; if it can't update, it says so in red and the PocketPC window warns too)
   - offers the virtual gamepad driver **ViGEmBus** (needed for the on-screen controller in games; answer **Y**)
   - checks `PocketPC.exe` against `SHA256SUMS.txt` and installs it to `C:\Program Files\PocketPC` (only
     administrators can change files there) with a Start-menu shortcut
   - moves an older install from your user folder: removes the old copy and points the shortcut, **Start with
     Windows** and the firewall rule to the new one (your settings stay in `%LOCALAPPDATA%\PocketPC`)
   - allows PocketPC through the firewall on **private (home) networks only**
3. The PocketPC window opens:
   - At **Sunshine: first-time setup needed**, click **Set up automatically…** → **Create a login for me**.
   - If you already use Sunshine, enter its login instead.

### On the phone
1. Download `PocketPC.apk` from **Releases**, then open it on the phone to install it. Allow "install unknown apps"
   when asked.
   - **Had PocketPC before this version?** Earlier builds were signed with a public key, so this one can't install
     over them: uninstall the old app once, install this one, and pair again (on the PC, **Revoke** the old entry).
   - **PocketPC-Android-debug** is for testing only (signed with the public debug key); don't use it day to day.
2. On the PC, click **Pair new phone…**. On the phone, open **PocketPC**, tap **+** → **Scan QR code** (allow the
   camera when asked). If scanning doesn't work, use **Read QR from a photo or screenshot**, or type the address and code.
3. When asked, **set up your passkey**: one touch of your fingerprint, face or screen lock. From now on the app asks
   for it when it opens ([Passkey lock](#passkey-lock)).
4. Wait for "Paired with …". Then tap **Desktop** (or a game) to stream, or open the Remote tab → **Touchpad** to use
   the PC's desktop with the phone as its mouse.
5. For use away from home, set up Tailscale once: [Away from home (Tailscale)](#away-from-home-tailscale).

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
  - The PC checks the router (read-only) for ports forwarded to it and for Sunshine's UPnP setting, and the phone can
    check from outside over mobile data: [Verify nothing is open](#verify-nothing-is-open-to-the-internet).
- **A passkey and a short-lived session for every command.** The phone's fingerprint, face or screen lock unlocks a
  key in its secure hardware; the PC checks its signature and gives a session that ends after 10 minutes without use
  (12 hours at most) or when the app locks. No session, no command. Only the PC can reset a lost passkey.
  Risky actions (power, Peek, taking over the mouse and keyboard, run as administrator, switching a protection off)
  ask for the passkey again. See [Passkey lock](#passkey-lock).
- **No passwords are stored in plain text.** The Sunshine login and the PC's key are encrypted with Windows DPAPI for your user. You sign in to Steam and other game launchers yourself; PocketPC never sees those passwords.
- **Pairing links can't trick the phone.** It shows the addresses, accepts only home-network and Tailscale addresses,
  and never replaces a saved PC or its passkey with one whose certificate differs.
- **Restoring a backup or forgetting every phone asks for the passkey again,** and a phone's restore can't switch a
  protection off (passkey check, administrator mode, your own input wins, Peek).
- **An unpaired device can't crowd out your phone or the log:** connections are limited per address (more for paired
  phones), unpaired connections are closed after 10 s, and refused requests go to a separate, rate-limited
  `refused.log` ([details](docs/PAIRING.md)).
- **PocketPC runs from `C:\Program Files\PocketPC`,** and refuses to run as administrator from a folder normal
  programs can change.
- **Sunshine 2026.906.222525 or newer** is required (CVE-2026-32253 and CVE-2026-111044 are fixed there): the installer
  updates it, and the PocketPC window, tray and self-check warn while it's older. The Sunshine login is only sent to
  Sunshine's own certificate, also when its certificate file can't be read (the first one seen is remembered).
- **The phone's keys stay on the phone.** The PocketPC key is in the Android Keystore; Moonlight's `client.key` and
  `client.crt` are left out of Android backups and phone-to-phone transfers. Release builds aren't debuggable, so USB
  debugging can't read them either.
- **Releases are signed and checkable:** the APK with a private key (see [Release signing key](#release-signing-key)),
  every file listed in `SHA256SUMS.txt` with a GitHub build attestation (`gh attestation verify PocketPC.apk --repo
  alt000007/pc-emulator`). CI pins every action to a commit hash, and Gradle checks every dependency's checksum.
- **Found a security problem?** Please report it privately: [SECURITY.md](SECURITY.md).
- Protocol details: [docs/PAIRING.md](docs/PAIRING.md).

### Release signing key
Android only installs an update signed with the same key as the installed app, so the release key is the app's
identity: whoever has it can ship an update that replaces PocketPC on your phone. So the key is kept in a protected
GitHub **environment** called `release`, not in the repository's normal secrets (which every workflow on every branch
can read):
- only the `android-release` job uses it, and that job runs only for a tag starting with `v`;
- the environment allows only `v*` tags, and each run waits until you approve it (Actions › the run › **Review
  deployments** › **Approve and deploy**);
- every other build (pushes, pull requests, other branches) checks the release build with a throwaway key made for
  that run, and never publishes it.

`android/app/debug-shared.keystore` (password `android`, public) signs only debug builds. A release build without the
key fails (`checkReleaseSigning`), and so does a tag's release when the environment is missing a secret or variable.

**Create the key once, on your own computer.** Any JDK has `keytool`: Android Studio has one in `jbr\bin`
(`& "C:\Program Files\Android\Android Studio\jbr\bin\keytool.exe"` in PowerShell), or install one with
`winget install EclipseAdoptium.Temurin.21.JDK` and open a new PowerShell window. Work in a folder that isn't synced
to a cloud drive (for example `mkdir $HOME\pocketpc-key; cd $HOME\pocketpc-key`), then run this as one line:
```
keytool -genkeypair -keystore pocketpc-release.jks -storetype PKCS12 -alias pocketpc -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=PocketPC"
```
It asks for a password twice; use a long random one (a password manager can make it). With PKCS12 the key password is
the same as the store password.

**Set up the `release` environment** (repository › **Settings** › **Environments**). If it isn't there yet, click
**New environment** and name it `release`. Then check or set:
1. **Required reviewers:** on, with yourself. Leave **Prevent self-review** off (you approve your own releases) and
   **Allow administrators to bypass** off.
2. **Deployment branches and tags:** **Selected branches and tags** › **Add deployment branch or tag rule** ›
   **Ref type: Tag**, **Name pattern** `v*`. No branch rules.
3. **Environment secrets** (on the same page, not under Settings › Secrets and variables › Actions):

| Name | Where | Value |
|---|---|---|
| `POCKETPC_RELEASE_KEYSTORE_BASE64` | environment secret | the keystore as base64: `base64 -w0 pocketpc-release.jks` (Linux), `base64 -i pocketpc-release.jks` (macOS), `[Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path .\pocketpc-release.jks).Path)) \| Set-Clipboard` (PowerShell: copies it without showing it; paste with Ctrl+V, then copy something else so it doesn't stay on the clipboard) |
| `POCKETPC_RELEASE_STORE_PASSWORD` | environment secret | the password |
| `POCKETPC_RELEASE_KEY_ALIAS` | environment secret | `pocketpc` |
| `POCKETPC_RELEASE_KEY_PASSWORD` | environment secret | the same password |
| `POCKETPC_RELEASE_CERT_SHA256` | environment variable (not secret) | the certificate's SHA-256, from `keytool -list -v -keystore pocketpc-release.jks` (the `SHA256:` line, colons are fine). Required: the release fails without it, and refuses an APK signed with anything else. |

Paste the base64 text straight into GitHub's form; don't save it in a file in the repository, a chat or an issue.
**Don't add these as repository secrets** (Settings › Secrets and variables › Actions): those reach every workflow on
every branch. If you added them there earlier, delete them there.

**Make a release:**
1. **Test first** with a pre-release tag, for example `git tag v0.2.0-rc1` then `git push origin v0.2.0-rc1`, on an
   up-to-date `main`. Don't make the tag on GitHub's **Draft a new release** page: the workflow creates the release
   itself, and fails if one already exists for that tag. A tag with a hyphen is published as a **pre-release**:
   public, but marked as a test build and never shown as the latest.
2. Open the run under **Actions**: the `Phone app release` job waits at **Review deployments**. Approve it. A run you
   didn't start (a tag you didn't push) should never be approved.
3. When the run is green, the release has the APK, PocketPC.exe, the installer, `SHA256SUMS.txt` and attestations.
   Install and test it; if it's good, push the real tag (`v0.2.0`) the same way.

**Back it up, then keep it out of reach:**
- Keep **two offline copies** of `pocketpc-release.jks` and its password, in different places (for example an
  encrypted USB stick at home and a password manager's file attachment). If the key is lost, no update can be
  installed over PocketPC again: everyone has to uninstall, install and pair again.
- Never commit it: `*.jks` and `*.keystore` are in `.gitignore`, except the public debug key. CI decodes it to a private
  temporary file and deletes it after the build; the logs show only the certificate's public SHA-256.
- If it ever leaks, make a new key, replace the environment's secrets and variable, and tell users to uninstall and
  reinstall.
- **The old public key stays in git history.** Anyone can sign an APK with it, so a phone that has an old build
  installed should uninstall it once and install the release (then pair again).

## Judgment calls (sensible defaults, change any time)
1. **Phone app = fork of Moonlight for Android v12.2 (GPL-3.0).** This reuses its proven streaming engine, which makes the phone app GPL-3.0 as well. New phone code is Java, to match Moonlight's code. See [android/UPSTREAM.md](android/UPSTREAM.md).
2. **Sunshine isn't forked; the companion controls it** through Sunshine's local admin API. On a fresh Sunshine install, the companion creates a strong random admin login and keeps it encrypted.
3. **Companion port: TCP 47880.** Home network and Tailscale addresses only.
4. **Pairing code:** 12 characters (60 bits), shown as `XXXX-XXXX-XXXX`. Valid for 5 minutes and up to 5 wrong attempts.
5. **One-tap streaming pairing** finds the phone's Sunshine request by the phone's IP address. If something fails halfway, pairing again replaces the old entry.
6. **Revoking on Sunshine versions older than 2026.9** can't end just one phone's stream. In that case it closes the running game for everyone.
7. **App id `com.pocketpc.app`, minimum Android 7.0** (the QR scanner needs it).
8. **Only debug APKs use the committed, public key** (`android/app/debug-shared.keystore`), so each test build installs over the previous one as "PocketPC (Debug)". Release APKs are signed with the private key from the protected `release` environment (only `v*` tags, after your approval), and the build fails without it ([Release signing key](#release-signing-key)).
9. **PC app:** .NET 10 (LTS) WinForms, published as a single self-contained `PocketPC.exe` (about 64 MB), so you don't need to install .NET. The program is in `C:\Program Files\PocketPC`; settings and logs are in `%LOCALAPPDATA%\PocketPC`.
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
    A backup restored from the phone can't switch it on either.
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
95. **Passkey = Android's biometric prompt with a Keystore key, not WebAuthn.** PocketPC is a native app; WebAuthn is
    for browsers and would need a trusted HTTPS site. The key (ECDSA P-256) stays in the phone's secure hardware, can
    only be used for 30 s after you unlock, and there's one per PC. The fingerprint or face never leaves the phone.
96. **No HTTPS certificate to install.** The companion was already HTTPS-only with the PC's certificate pinned by the
    QR code and mutual TLS, which is stronger than trusting a certificate authority. Tailscale's HTTPS certificates
    aren't used: they'd publish your PC's name in public certificate logs.
97. **The app locks after 5 minutes in the background** (choices: right away, 1, 5, 15, 30 minutes) and always when it
    starts. A phone without a screen lock can't have a passkey: it gets **Continue without remote control** (streaming
    still works, the Remote tab and the touchpad don't).
98. **Skipping the passkey at pairing** leaves the phone paired but without commands and without streaming set up,
    until you set the passkey up on the Remote tab and pair again for streaming.
99. **Sessions last 10 minutes without use and 12 hours at most.** While the app is on screen it keeps them alive
    every 4 minutes. Locking ends them at once on the phone and on the PC.
100. **Risky actions ask for the passkey again, on by default**, and an unlock counts for 2 minutes. Risky: shut down,
     restart, sleep, Peek, anything that takes over the mouse and keyboard (the touchpad, phone input on, the on-screen
     controller allowed), run as administrator, switching a protection off, restoring a settings backup, and a reset
     that forgets every phone. Lock, screens, sound and presets aren't risky, and the ways out (including resets that
     keep pairing) never ask.
101. **A tap clicks after 0.28 s**, so a second tap can still make a double click or a drag. The **Left** button clicks
     at once. Long press = right click (0.55 s) is on by default.
102. **Scrolling follows your fingers** (like scrolling on the phone). **Reverse scrolling** gives mouse-wheel direction.
103. **Absolute mode maps the pad to the PC's main display** (Windows' Settings → Display → "Make this my main
     display"). Other screens are reached in normal mode.
104. **Typed text is logged by length only** (`input.text (12 characters)`), never the text, since it may be a
     password. The touchpad's log line when it closes counts moves, clicks, keys and characters.
105. **Debug trace is off by default:** it adds a little traffic per event. The PC only reports steps for a phone that
     asked for it.
106. **Run as administrator is off by default** and needs someone at the PC to click Yes on Windows' prompt. Switching
     it off takes effect when PocketPC next starts (a running program can't drop administrator rights).
107. **Ctrl+Alt+Del is refused with an explanation** (no app can send it); Ctrl+Shift+Esc opens Task Manager instead.
108. **Save mobile data is on by default** and applies only on mobile data: streams at most 4 Mbps and 30 FPS, the
     touchpad sends every 24 ms and pings every second (2 s without a ping still lets go of held buttons).
109. **Streams use the PC's Tailscale IPv4 address** in Moonlight's "manual address" slot, tried after the home address.
     A PC reached through Tailscale reports its Tailscale address as "local"; PocketPC keeps the home address there,
     so at home the stream stays on the home network.
110. **Tailscale, not Radmin VPN:** Radmin VPN has no Android app. Tailscale was already supported and needs nothing
     opened on the router.
111. **No Wake-on-LAN away from home yet:** it can't cross Tailscale, and a home relay device (step 5) isn't built yet.
112. **The router check only reads**, through UPnP, on the home network only, and never changes the router. The
     check from outside only opens and closes TCP connections, needs mobile data (from home Wi-Fi it would test the
     router from the inside) and uses the internet address the router reported, so nothing is looked up. Sunshine's
     UDP ports can't be tested this way (UDP doesn't answer), so the router's list and Sunshine's UPnP setting cover
     them.
113. **During a stream, a lapsed session doesn't end the stream.** A banner offers to unlock in place with fingerprint
     or face. A phone that can only use its screen lock is sent to the Remote tab, because the screen-lock screen
     would end the stream.
114. **The installer offers ViGEmBus, default yes.** It's the driver Sunshine needs for the virtual gamepad. Its
     project is archived upstream, but it's still what Sunshine uses on Windows; answering **n** skips it.
115. *(Replaced by the game controls, 133 and on.)* **The on-screen controller's mouse mode was Moonlight's own mouse emulation** (left stick = pointer, A = left
     click, B = right click, D-pad = scroll). The ✕ Exit menu switches it; switching lets go of held buttons.
116. *(Replaced: the Roblox layout.)* **Keyboard keys mode used a common PC-game layout** (W A S D, Space, Shift, E, F, Q, R, 1 to 4, Esc, Tab, / for
     the chat, triggers = mouse buttons) chosen for Roblox first. It isn't remappable yet.
117. *(Replaced: the mouse-look area's drag button.)* **The right stick held the right mouse button while it moved, on by default**, because that's what turns
     Roblox's camera. It can be switched off for games where the right button aims.
118. *(Replaced: the mouse-look area follows the finger.)* **Mouse look: 12 % dead zone, speed grows with the square of the tilt, 1,200 pixels a second at full tilt**,
     sent every 16 ms. The game's own sensitivity setting is the place to tune it.
119. *(Replaced: 137.)* **Stick keys pressed at 40 % and let go at 30 %** of the way, so a thumb near the edge doesn't make W flicker.
120. *(Replaced: 134 and 135.)* **The controller's mode was remembered** between streams; it started as **Gamepad** the first time. Remote tab →
     **Reset settings** forgets it, along with the two settings below.
121. **The phone's keyboard opens by itself for Windows text boxes, on by default.** It closes only if it opened by
     itself, never on (re)connecting, and not while someone types at the PC.
122. **Text boxes are recognised through UI Automation, only while a phone streams, 3 times a second**, and only the
     yes/no is sent. An edit field counts unless it's read-only; a document counts only if it says it can be written
     (a web page doesn't). If UI Automation isn't available, a blinking text cursor counts.
123. *(Replaced: the Roblox layout's 💬 Chat button.)* **Guide was the chat key (/)** in keyboard-keys mode and opens the phone's keyboard with it. It's sent as the US
     key position, like every key Moonlight sends.
124. **The one-tap Lock acts at once (you chose this).** It's a new command, `power.lockNow`, so the countdown rule
     for Remote → Power stays as it was. It isn't a risky action (no fresh passkey): locking only protects the PC.
     "Locked" comes from Windows' session lock flag (`WTSQuerySessionInformation`, no administrator needed), checked
     every 0.1 s for up to 3 s; a PC that can't tell answers "can't confirm" rather than "locked".
125. **One brightness slider for all screens**, with − and + in 5 % steps, rather than one per screen: it's a quick
     control. The slider starts at the average of the screens; a screen can still be set on its own in Remote →
     Screens. It sends at most one change every 0.15 s while dragged, and the final value on release.
126. **The brightness check waits 2 s** after the last change, then asks the PC once. A screen's earlier "confirmed"
     no longer counts for a new value: the PC clears it as soon as a new value is queued (this also makes
     Remote → Screens more exact).
127. **In a stream, 🔒 and ☀ are icons only** (the description is read out by TalkBack) so they fit beside ⌨ Keyboard on
     a 20:9 phone in landscape without covering the on-screen controller's top-right buttons. If you moved those
     buttons in the layout editor, the quick buttons don't know; drag the controller's buttons elsewhere if they meet.
128. **Brightness is "Automatic" for every monitor**: the screen's own control (DDC/CI) first, Windows dimming after
     the screen ignored or refused brightness **twice in a row**. One miss could be the cable; two is the monitor.
     A monitor that doesn't answer at all (asleep, unplugged) doesn't count.
129. **Each DDC/CI write is tried 3 times** (50 ms, then 100 ms apart), and checked **250 ms** later, with **one**
     rewrite if the value didn't stick. More tries would make a dragged slider lag on a flaky cable.
130. **Windows dimming stops at 20 %** even if Windows would accept darker, so a mistaken drag can't make the screen
     unreadable. Windows' own limit on your PC is higher (about 50 %), and the phone shows it.
131. **Windows dimming is put back when PocketPC closes and applied again when it starts**, so a crash, uninstall or
     another user never inherits a dimmed screen; after a crash or in safe mode it starts at normal brightness.
132. **When another program changes the colour table, PocketPC leaves it alone** (no fight with Night light or
     f.lux); move the slider again to dim from what that program set.
133. **The keyboard and mouse modes are retired; the game controls replace them.** A mode chosen before becomes the
     layout that does the same: keyboard keys → **Roblox**, mouse → **Mouse only**, gamepad → **Gamepad**. A new
     install starts with **FPS / 3D**. The ✕ Exit menu keeps **Controls layout** and **Hide the game controls**.
134. **The Settings checkbox stays, as a mirror of 🎮** (Settings → On-screen Controls Settings → **Show game
     controls**), because it's where people looked before. Changing it there forgets what was remembered per game, so
     the new setting really applies everywhere. It has its own setting name now: Moonlight adds a virtual gamepad to
     every stream while its own checkbox is on, so that one is kept off and the gamepad only joins the stream for the
     Gamepad layout (as gamepad 1, also when you switch to it mid-stream).
135. **Per game, both keys are remembered:** the stream's app on that PC, and the program in front (by process name).
     A toggle writes both. Starting a stream uses the stream's app; the program in front, when the PC says it, takes
     over. A program with nothing remembered leaves the controls as they are. Up to 200 games are kept, the least
     recently used dropped first.
136. **Tapping 🎮 is keeping them:** no 15-second question after a tap (you're clearly there). The question stays for
     controls that come back by themselves while "kept" hasn't been answered since a Settings change, and controls
     that weren't kept are remembered as off for that game. After a stream with controls didn't end normally, every
     game is set to off (layouts kept): only a tap brings them back.
137. **Joystick:** a direction presses within about 67° of it and lets go beyond about 72° (diagonals press two keys),
     and once pressed a key stays until the stick is back inside 80 % of the dead zone, so nothing flickers at either
     edge. Default dead zone 25 % (the ready-made layouts 20 %), sprint ring at 90 % with a 5 % margin before Shift
     lets go.
138. **Taps hold their key for 60 ms** (games miss shorter presses); a second tap within that time lets go and presses
     again. **Repeat** is 10 a second by default (2–20), with a press and a release every time. Wheel buttons can't
     be held: **Hold** on a wheel button repeats, **Toggle** taps.
139. **Mouse look: 2 mouse counts per dp of finger movement at sensitivity 1** (0.1–6), fractions carried over so slow
     drags still move. With a drag button, the first 6 dp only count once you really drag (so a tap can click): then
     the button goes down first and the movement follows. A tap is under 250 ms without dragging.
140. **Limits:** up to 40 controls per layout and 4 keys per combo; labels up to 16 characters; sizes 6–80 % of the
     screen's height (look areas 10–100 % of the screen's width and height). A shared layout with odd values is fixed, not refused;
     controls this version can't use are dropped; text that isn't a layout is refused.
141. **The editor pauses input to the PC** (like the Gamepad layout's editor) and lets go of everything first. Controls
     can't be dragged off the screen. While editing, every control shows at least half visible, so a faint one can be
     found.
142. **Layouts live in the app's private storage** on the phone (not on the PC), and **Reset settings** on the Remote
     tab forgets every game, puts the ready-made layouts back and picks the default layout, but keeps the layouts you
     made.
143. **The program in front is looked at every 0.7 s and reported after two looks** (about 1–1.5 s), only while a phone
     streams; Windows pop-ups (Start, search, the touch keyboard, Task Manager) and PocketPC don't count. A Store app
     is named by its own process, not by the frame Windows draws around it.
144. **The 🎮 button is always there, also for a PC that isn't paired with PocketPC**: the controls' keys go over the
     stream itself. Only the per-program memory needs PocketPC on the PC.
145. **With Windows HDR on, brightness uses Windows' SDR content brightness**, because Windows ignores colour tables in
     HDR (they only read back as written). 100 % is your own setting; lower percents scale it down to Windows'
     lowest, 80 nits, so the slider stops there and says so.
146. **The colour mode is checked every 3 seconds**; when HDR is switched on or off, the dimming moves to the other
     way at the same level, and each way's original is put back exactly when it's no longer used.
147. **Windows dimming is put back 60 seconds after the last phone disconnected**, not at once, so a short Wi-Fi or
     mobile-data drop doesn't flash the screen; the next change from a phone dims it again.
148. **"Did the PC's screen get darker?" is asked once per screen and way** (colour table, SDR content brightness) and
     the answer is kept in `display.json`. A "No" shows the usual causes; **Find screens again** and **Allow darker
     dimming** ask again.
149. **GdiIcmGammaRange = 256 is never set by itself**: only from the phone's button or the tray item, after a
     confirmation and Windows' own permission prompt on the PC (2 minutes to answer). 256 is the value calibration
     tools use; the default limit comes back with `--default-dimming-limit`.
150. **HDR setting default Auto**; Moonlight's old HDR checkbox is replaced (it also needed an HDR10 screen, which is
     what Auto does), so everyone starts on Auto.
151. **Clean SDR is on by default** and works by switching Windows HDR off during SDR streams rather than tone mapping
     on the phone: the phone only gets the already converted 8-bit picture, so only the PC can avoid the washed-out
     look. HDR comes back 10 s after the stream ends; HDR that was off is never switched on; the hold is saved to
     disk so a crash can't leave HDR off.
152. **HDR "On" still needs a 10-bit decoder** (it only skips the screen check), and says why when the stream ends up
     SDR. Auto says it in the stream's mode line instead of a warning.
153. **The stream's mode line** is a short note at the start, the first item of the ✕ Exit menu and a line under the
     performance overlay; it isn't drawn over the picture all the time.
154. **Locked orientation is fixed, not "sensor landscape":** Landscape and Portrait don't flip 180° when the phone is
     turned over, because "locked" should mean the screen never moves.
155. **Upright, the picture sits at the top**, just under the buttons, not in the middle: the space for the controls
     and the phone's keyboard is then one block under it. Sideways at Fit keeps Moonlight's own sizing (and its
     "stretch" setting) exactly as before; only the zooms use the new sizing there.
156. **Zoom steps are Fit, 1.5×, 2× and Fill**, chosen from the hold menu rather than pinch (two fingers already scroll
     and right-click). The zoom is for this stream only (not remembered) and starts centred.
157. **Moving the zoomed picture needs ✋ on**, so one finger never does two things; with ✋ on nothing reaches the PC.
     ✋ goes off by itself when the picture fits again or the app leaves the screen.
158. **What "per game" means for the orientation:** the program in front on the PC when it's paired with PocketPC,
     otherwise the stream's app; the desktop (Explorer, or the Desktop app) has one setting for every PC. A program
     with nothing remembered keeps the current mode instead of jumping back to Auto; a new stream with nothing
     remembered starts on Auto. 200 games are kept; the desktop is never dropped.
159. **The Right-click button's default is one-shot**, and it resets to left click whenever the controls close, the app
     goes to the background or the connection ends, but not for a menu, a dialog or the notification shade (those
     still let go of anything held).
160. **R also covers the gestures:** a two-finger tap or a long press uses up a one-shot R too (you wanted one right
     click and got it). Middle click is in the hold menu; with M on, a long press is still a right click.
161. **Trackpad long press:** holding still for 0.65 s and lifting is a right click; moving after the buzz is a drag
     with the left button (or the armed R/M), starting where you held (Moonlight's drag, kept). In direct mode the right button stays down until you lift,
     as in Moonlight, so you can right-drag.
162. **A two-finger tap** must lift within 0.4 s without moving (either finger first); slower or moving is a scroll.
163. **Upright layouts:** without an upright version, a sideways layout is fitted into a box under the picture (at most
     half the screen's height), shrunk to 80 % and kept on the screen. Editing upright saves only the upright version;
     **Reset to the original** clears both. The Xbox-style controller gets a 16:9 box at the bottom and its own saved
     upright layout.
164. **Turning the phone lets go of everything** held (mouse button, game controls, controller) rather than trying to
     carry a held drag across the turn.
165. **On the touchpad screen, Hold wins over R:** a tap with Hold on lets go of the drag first, like before; the armed
     R waits for the next tap.
166. **The touchpad screen sideways** splits the width about 55 % pad, 45 % buttons (on a phone the button side is as
     wide as the upright screen, so every button keeps its size), and rearranges the same screen instead of loading a
     second layout, so turning never drops the connection.
167. **Connection limits: 8 per address, 16 for an address a paired phone used in the last day, 32 not yet known,
     128 in all**; the TLS handshake gets 5 s and an unpaired connection 10 s. A phone opens at most a few connections
     (state, live updates, touchpad), so 8 leaves room; 32 unknown leaves room for several phones pairing at once
     while 96 stay for paired ones. A paired phone that changed address is recognised by its certificate once TLS ends.
168. **Refused requests: one line per (address, device, reason) every 10 s, then "+N more", and at most 20 lines per
     10 s in all**, in `refused.log` (1 MB × 5, like the command log). 4096 senders are tracked at once; past that the
     oldest are forgotten, which can only make the log say more, never hide a new sender.
169. **"A folder normal users can change" means** an owner that isn't Administrators, SYSTEM or TrustedInstaller, or an
     allow rule for a non-admin user or group that can write, delete, change permissions or take ownership of
     `PocketPC.exe` or its folder; for the folders above, that can delete or rename what's in them, change permissions
     or take ownership (making new folders doesn't count: every user may do that in `C:\`). Deny rules aren't counted,
     so an unusual set-up is refused rather than trusted. If the check itself fails, administrator mode is refused.
170. **A phone's restore keeps four settings at the safer value** (passkey check on, administrator mode off, your own
     input wins, Peek off) instead of refusing the whole restore, so the rest of the backup still helps; the start
     notice lists what was kept.
171. **Pairing accepts the same addresses the PC does** (home network ranges, link-local, Tailscale `100.64/10`, IPv6
     ULA, loopback). A link with some public and some local addresses keeps the local ones; one with none is refused.
     A different PC with the same name is still allowed: only a saved PC's id, or the certificate it presents, counts.
172. **Sunshine's certificate is remembered on first use** when its file can't be read, rather than asking you to
     compare fingerprints you can't see. Only the person at the PC can trust a new one (the PocketPC window), never a
     phone.
173. **Sunshine minimum 2026.906.222525.** When its version can't be read (Sunshine not running, no login yet) it's
     "unknown" (orange), not "too old" (red); the installer then tries to update anyway.
174. **The installer moves an old install instead of leaving it**: a copy in `%LOCALAPPDATA%\Programs\PocketPC` would
     still start with Windows and keep a firewall rule for a file anyone can replace. Settings stay where they are.
175. **OpenSSL 4.0.4 is built from source with the NDK** (the same options as before), and its shared header now picks
     the right word size for 32-bit and 64-bit phones (the old one said 64-bit for all; only the RSA/bignum types
     depend on it).
176. **The signed release build gets no Gradle cache** (it downloads everything, a few minutes slower), so nothing a
     run on another branch saved can reach the build that uses the private key. Every download is still checked
     against the verification metadata.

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
| Screens: brightness that really changes | Automated (C#, a simulated flaky monitor and Windows colour tables): a write the cable drops is retried; a refused write gives Windows' reason after 3 tries; a value the monitor dropped is written again; a monitor ignoring brightness twice switches to Windows dimming and **Find screens again** switches back; Windows' dimming limit is found and shown (50 % like on your PC) and the exact table comes back at 100 %; choosing a method, its errors, and privacy mode pausing it; put back on exit and applied again at the next start; reset after a crash or in safe mode; a table Windows reset is dimmed again but another program's table is left alone; the emergency restore undoes it; `display.json` survives a restart and a broken file is set aside. **CI on Windows:** `--test-brightness` must run and report every monitor. **Manual:** **Self-check… › Test brightness (screen changes)…** on your PC, then move the slider on the phone and watch the screen. |
| Hardware-test fixes (verify, never assume) | Automated (C#): lights are never "off" unless read back; an app needing setup gets nothing sent and the phone gets the reason and fix; G HUB is asked one read-only question (against a fake G HUB agent answering like the real one) and another app on top (Opera GX) is "needs setup" naming it, with an error, a silent agent or no agent reported instead of assumed, and PocketPC still let go when privacy mode ends; an app that throws or hangs is a failure; GG not offered without a SteelSeries device; gamma goes as dark as Windows allows, restores the exact table, is re-applied when reset, survives a restart, and a refusal everywhere leaves the table untouched; "Automatic" never picks the black window; a monitor change is "confirmed" only when the monitor reports it back, and a silent monitor is asked again a few times then left alone; keep-awake refused by Windows is an error with the reason; status notes (needs setup with the fix, unavailable, "No reading yet"), GPU source and card; LibreHardwareMonitor values with a decimal comma and the CPU sensor picked over GPU and disks; one app on several outputs and processes is one entry with its outputs, and a partly applied change is reported. **Java:** a pairing QR is read from a screenshot, also inverted; no QR gives nothing. **On your PC:** **Self-check…** (pass/fail per area), **Test dimming**, **Test lights…**, and `--measure-cycles 30` for the 30-minute connect/disconnect memory test. |
| Controller lockout: your own input wins | Automated (C#, a stand-in for the PC's real mouse and keyboard): real input pauses phone input at once and lets go of what the phone held; the phone takes over again 3 s after it stops; nothing is watched while no phone streams; switching it off must be kept. **Java:** the phone's input gate drops presses and movement while paused but never a release. **CI on Windows:** `--test-safety` checks that simulated input is never taken for the real mouse and keyboard, and that a held mouse button and Shift are let go of. |
| Nothing stays held | Automated: a streaming phone that disconnects, sleeps or is killed has everything let go of at once on the PC; held input with nothing sent is let go of after 7 s. **Java:** pausing for any reason, the idle time, the app leaving the screen, layout editing and disconnecting let go of every key, button, touch and the controller's sticks and triggers. |
| Emergency hotkey | Automated, through the real controllers: lets go of held buttons, switches phone input and the controller off (kept after a restart), undoes a change waiting to be kept, ends the stream in Sunshine (also an older Sunshine, and a stop interrupted halfway is repaired at the next start), brings back the screens (privacy mode, a monitor switched off from the phone), the sound (unmuted, cap off), power (keep-awake off, countdown cancelled) and the lighting; works in every state (each step on its own: a failing or hanging one doesn't stop the others). **CI on Windows:** the hotkey registers and fires. |
| Keep these settings? | Automated (C# with a fake clock, and Java ↔ C# interop against the real companion in real time): a riskier change goes back by itself after 15 s; **Keep** keeps it; **Undo now** undoes it at once; safer changes need no answer; tray changes too; quitting with a change waiting undoes it; a reset undoes a change nobody kept. |
| Crash, safe mode, startup | Automated: killed with the on-screen controller in use, the next start has it off and says why; a crash without it still starts safely and says so; a normal exit isn't a crash; a damaged marker or safety file; privacy mode brings the screens back after a crash; safe mode starts with phone input, the controller and keep-awake off and schedules not armed, and refuses to turn phone input on. **Java:** the phone's controller stays off after a stream that didn't end normally. |
| Reset and backups | Automated (C#, and Java ↔ C# interop): input-only reset from the phone applies at once; everything from the tray restarts and keeps pairing; from the phone it can also forget pairing; in place without a restart; backups keep 5, skip duplicates and never bring back a running state; restoring from the phone; unknown and invalid backup ids are refused. **Manual:** the phone's reset dialog, and resetting the phone alone with the PC off. |
| Security fixes (Dec 2026 audit) | **C# (`SecurityFixesTests`):** restore and forget-pairing need a fresh unlock (an old one gets `403` with what it was for); a phone's restore keeps the passkey check, administrator mode, your own input wins and Peek at the safer value, the tray's restores all; a flood of refused requests writes a few lines to `refused.log` and nothing to `commands.log`; connection limits per address, unknown and in all, paired addresses get more, an unpaired connection is closed and a paired phone's stays; Sunshine versions (too old, minimum, newer, unknown); a router answer with a DTD is refused; administrator mode allowed from Program Files and refused from `%LOCALAPPDATA%`, a user-made folder, or rights on the file, folder or a folder above (modelled on real Windows access lists); Sunshine's certificate remembered on first use and a different one refused until trusted (`SunshineApiClientTests`). **Java (`PairingSafetyTest`):** local and public addresses (IPv4, IPv6, mapped), names resolved, a saved PC with another certificate. **CI:** `install-pc.ps1 -SelfTest` on PowerShell 5.1 and 7 (version compare, checksums, old-install paths); the release APK is not debuggable and not signed with the public key (`scripts/check-release-apk.sh`); Gradle dependency verification. **Manual:** install on your PC over an old install (shortcut, Start with Windows, firewall rule), and install the release APK after uninstalling the old one. |
| Dark screens come back | Automated: armed when the last phone leaves while the screens are dark, and fires after the set time; a phone coming back, or "never", cancels it; screens darkened with no phone connected are left alone; the lighting comes back with them. |
| Phone: exit button and layout editing | **Manual** (Android screen): ✕ Exit is visible over the controller, also while editing the layout; ⚙ needs a long press; the banner says why input is paused. |
| Touchpad moves the PC's pointer and clicks in a normal window; the status explains a block | **CI on Windows** (`--test-touchpad`, real Windows input into a test window): absolute and relative moves land where expected; 3 left clicks, a right, a middle and a double click reach the window; the drag holds the button; scrolling and typing arrive; PocketPC's own window never reads as blocked; a normal-user copy facing an **administrator window** reports `admin_window` and the phone is told. **C#:** the hello and status messages, moves, clicks, scrolls and keys reaching the PC, administrator window and secure desktop reported with nothing sent, bad messages answered with an error. **Java ↔ C# interop:** `thePcExplainsWhenInputIsBlocked`. **Manual:** open Task Manager at the PC and watch the touchpad say why it's blocked. |
| On-screen controller on the desktop and in games | **Java:** a finger held still on the on-screen controller isn't idle; a lost finger lift is still let go. **Manual** (needs the phone and Sunshine): hold 🎮 → **Switch layout** → **Mouse only**, then click and scroll on the desktop; switch to **Gamepad** and try a game with ViGEmBus installed; with ViGEmBus missing, picking Gamepad explains how to install it. |
| Game controls (🎮): joystick, mouse look, buttons, layouts | **Java (`GameControlsTest`):** the joystick holds W A S D and diagonals, doesn't flicker at the dead zone's edge, uses arrows when set, and its sprint ring holds Shift; mouse look follows sensitivity and invert and keeps fractions; Roblox's camera drag holds the right button only once you really drag, and a tap clicks; hold, tap (and a quick second tap), toggle, repeat (about 10 a second), wheel buttons, combos in the right order, and the chat button; joystick, look and buttons at once (FPS); nothing new while paused and pressed again after; a toggle the gate let go of turns off; letting go of everything, also with fingers still down; switching layouts lets go. **Java (`GameLayoutTest`):** every ready-made layout survives saving and loading, fits the screen and keeps the top strip (✕ Exit, ⌨, 🎮, 🔒, ☀) free; a shared layout with bad values is fixed; too many controls are cut; text that isn't a layout is refused; key names; the per-game memory (keys, least recently used dropped, "all off", a deleted layout forgotten). **Manual** (needs the phone and the PC): tap 🎮, walk and look around in a 3D game, switch layouts, edit one (move, pinch, change a key, add, delete, cancel, done), copy it as text and import it; quit and start the same game: the controls come back. |
| Which game is in front (for per-game controls) | **C# (`ForegroundAppTests`):** nothing is looked at or sent unless a phone streams; the program in front at the start is said at once; a switch is said once it has settled, a quick Alt+Tab isn't; Windows pop-ups and PocketPC don't count; the stream ending stops it and removes the section; a failing look says nothing and keeps trying; names are cleaned up and cut. |
| Game controls and the safety gate | **Java (`InputGuardTest`):** a key let go during a pause (real input at the PC) is pressed again afterwards only while that control is still held, and nothing new is pressed while paused; letting go always goes through. **Manual:** move the PC's real mouse while walking with the joystick: the character stops, and walks on when you stop. |
| The phone's keyboard opens for PC text boxes | **C# (`TextFocusTests`):** nothing is looked at unless a phone streams; a text box getting and losing the focus is told; the stream ending stops it and says "no"; only `{"editable":…}` leaves the PC; a failing check reads as "no". **CI on Windows:** a real focused text box reads as a text box and the click target next to it doesn't. **Manual:** during a stream, click a browser's address bar: the phone's keyboard opens. |
| Left, right, middle, double click, drag, scroll; no stuck button after a forced disconnect mid-drag | **Java (gestures):** tap, double tap, two- and three-finger taps, long press, tap-and-drag, Hold, two-finger scrolling both ways, small shakes, fast swipes, absolute mode, and going away mid-drag lets go. **C#:** drag holds until let go; nothing stays held when the connection ends mid-drag; a phone that goes quiet is let go after 2 s; flooding drops movement but never buttons. **Java ↔ C# interop:** `movesClicksDragsScrollsAndTypes`, `noStuckButtonWhenThePhoneDropsOffMidDrag`. **CI on Windows:** the left button isn't held after the connection drops mid-drag. |
| Passkey on open and after the timeout; a wrong or cancelled unlock = no commands | **Java ↔ C# interop:** a new phone registers its passkey once before it can control the PC; a wrong, reused or cancelled unlock gets no session; locking ends the live connection and the touchpad. **C#:** unlock needs the registered passkey and a fresh challenge; only the PC resets a passkey; Sunshine pairing needs a session too. **Manual** (Android screen): open the app (it asks), leave it in the background past **Lock the app after** (it asks again), cancel the prompt (the Remote tab shows "Unlock with your passkey…" and the command log shows the refusals). |
| Expired or missing session token rejected | **C#:** a paired phone without a session can do nothing (`401`); sessions expire when idle and when too old; risky actions ask for a fresh unlock. **Java ↔ C# interop:** a missing, made-up or old token is refused. |
| QR pairing over HTTPS | Automated (the Pairing row): pairing always runs over the pinned, mutual-TLS HTTPS connection, with the QR link and with the typed code. **Java:** a pairing QR is read from a screenshot. **Manual:** scan the QR on the PC with the app. |
| Works over mobile data through Tailscale, no ports open on the router | **C#:** the router check (SSDP and UPnP answers from a fake router: a forward to this PC found, others counted, only read-only actions used, no UPnP = nothing open, Sunshine's UPnP setting = open, an address outside the home network never contacted). **Java:** the check from outside tells open from closed and only takes an address. **CI on Windows:** `--test-exposure` asks the runner's network. **Manual:** with Tailscale set up, switch Wi-Fi off: the top line says **Tailscale over mobile data** with the delay; use the touchpad and stream Desktop; tap **Check from outside (mobile data)**: all ports closed. |
| Emergency hotkey and "real input wins" while controlling remotely | **C#:** the real mouse on the PC wins and lets go of the phone's drag; the emergency stop blocks the touchpad. **Java ↔ C# interop:** `realInputAndTheEmergencyHotkeyStillWinDuringRemoteControl`, also with the data saver on (`onMobileDataTheSaverStillMovesClicksAndKeepsTheConnectionAlive`). **Manual:** use the touchpad over Tailscale, move the PC's mouse, then press Ctrl+Alt+Shift+P. |
| Debug trace | **C#:** each step is reported with timestamps (received, done, result, window). **Java ↔ C# interop:** each traced event comes back with its result and round trip. |
| One-tap Lock and quick brightness | **C# (`PowerTests`):** `power.lockNow` locks at once with no countdown and answers "locked" only when the session reports locked; Windows refusing is `device_error`; accepted but never locked is `not_applied` with the reason; a PC that can't tell says so (also in the command log); it replaces a lock countdown but leaves a shutdown counting; it isn't a risky action. **C# (`DisplayTests`):** a new brightness value isn't "confirmed" by the previous value's read-back. **On this PC:** Windows' session lock flag read as "unlocked" (session 1, Console) before any lock. **Manual** (phone and PC): during a stream and on the touchpad, tap 🔒 (the PC locks, the phone says it's locked); tap ☀, move the slider and − / +, and watch the monitor change and the ✓ line appear. |
| Brightness slider changes the physical screen, in SDR and HDR | **C# (`HdrTests`, simulated Windows colour mode):** with HDR on, the slider lowers the SDR content brightness and reads it back; the 80-nit floor is shown, not passed off as darker; a refused SDR white is never claimed; with HDR off, the colour table is used with its 50 % limit; switching HDR on or off while dimmed moves the same level to the other way; "Did it get darker?" is kept per screen and way; **Allow darker dimming** declined (`not_allowed`) and allowed (full range, restart needed). **CI on Windows:** the colour-mode structures match Windows' sizes (`--list-monitors`). **Manual (your PC):** **Self-check… › Test dimming** with HDR on and again with HDR off; then move the phone's slider and answer the question. |
| The stream and screen capture show the normal picture while dimmed | **Self-check › Test dimming** reports what capture saw in both modes (colour table: must be unchanged; SDR content brightness: reported, usually darker). **C#:** an SDR stream with Clean SDR switches HDR off, so the colour table is used during the stream. **Manual:** dim from the phone, then stream: the phone shows normal brightness while the PC's screen is darker. |
| Brightness restored after off, disconnect, crash and the emergency hotkey | **C# (`HdrTests`):** the exact SDR content brightness and colour table come back at 100 %, 60 s after the last phone disconnects (150 ms in the test), after a crash at the next start, on exit and re-applied at start, and with the emergency stop (which also reports "HDR back on"); a restore while HDR is off waits for HDR. |
| HDR stream: the phone shows HDR when it can, with the mode in the overlay | **Java (`StreamColorTest`):** Auto is HDR only with an HDR10 screen and a 10-bit decoder; your phone (no HDR10) gets SDR with the reason; On and Off; the PC's 8-bit video or SDR desktop turn it into SDR; the mode line (`HDR10 · HEVC Main10 · 10-bit`, `SDR · HEVC Main · 8-bit`). **Manual:** on your phone the note and the ✕ Exit menu say `SDR · HEVC Main · 8-bit — this phone's screen doesn't show HDR10`. Real HDR needs an HDR10 phone and a 10-bit encoder (see [HDR streaming](#hdr-streaming)): play an HDR test video full screen on the PC and check the mode line says HDR10. |
| SDR fallback isn't washed out | **C#:** a stream with `sdr=1` holds Windows HDR off and lets it go 10 s after it ends (exactly two switches); HDR that was off is never switched on; a stream without Clean SDR leaves HDR alone; privacy mode and the stream share the hold; a crash while held switches HDR back on at the next start. **Manual:** with Windows HDR on, start a stream: the PC's screen blinks once, the Remote tab says HDR is off while you stream, and the desktop on the phone has black blacks and normal colours; 10 s after you disconnect, HDR is back on. |
| Switching HDR on/off doesn't break the stream or lose settings | **C#:** switching HDR on or off while dimmed keeps the level and moves it to the other way; an HDR hold saved before a crash is let go at the next start. **Java (`StreamColorTest`):** unknown or missing settings read as Auto. (Reset streaming settings removes both settings, so they're back to Auto and on.) **Manual:** change Stream settings › HDR between Auto, On and Off and stream each time; toggle Windows HDR during a stream (it reconnects the picture within a second or two and keeps going). |
| Orientation button: Auto → Landscape → Portrait, locked modes stay locked | **Java (`StreamOrientationTest`):** `theButtonCyclesAutoLandscapePortrait`; `lockedModesStayLockedWhateverTheSensorOrTheAppWants` (a locked mode asks Android for fixed landscape or portrait whatever the app or the sensor would pick; Auto passes the app's own choice through); choices are remembered per game and once for the desktop on every PC; the oldest games are forgotten but never the desktop. **Manual:** lock Portrait and turn the phone round: the screen doesn't move; stop and start the same game: it comes back upright. |
| Picture, touch, controls and keyboard in portrait and landscape; taps land exactly | **Java (`StreamFitTest`):** upright the picture is 1080 × 608 at the top under the buttons on your phone, sideways it's centred with bars, never stretched; Zoom and Fill pan without gaps at the edges; `tapsLandOnTheRightPcPixelInPortraitAndLandscape` (corners and points of the picture, every zoom and pan, both orientations, to within one screen pixel); the middle of the screen is the middle of the PC when zoomed and centred. **`GameLayoutTest`:** every ready-made layout fits upright under the picture; the fallback keeps the arrangement; sideways is unchanged; the upright version is saved separately; old layouts still load. **`TouchpadGesturesTest`:** absolute mode on an upright pad maps the whole PC screen. **Manual:** stream the desktop upright, tap a desktop icon and a window's ✕ at Fit, Zoom 2× (moved with ✋) and Fill; open ⌨; show 🎮 and the Gamepad layout upright and sideways; open Remote → Touchpad and turn the phone (the pad on the left, the buttons on the right, still connected). |
| Right-click button: one-shot and sticky | **Java (`StreamTouchTest`, `TouchpadGesturesTest`):** `oneShotGivesExactlyOneRightClickThenLeftAgain`; `stickyMakesEveryTapARightClickUntilSwitchedOff`; middle click from the menu; the app resetting it to left; the touchpad's armed tap clicks at once and Hold is let go first. **Manual:** tap 🖱 (R) and right-click a desktop icon: the menu opens, the next tap is a left click; switch to sticky and right-click three times. |
| Two-finger tap and long press right-click on the stream | **Java (`StreamTouchTest`):** `twoFingerTapIsARightClickWhicheverFingerLiftsFirst` (both lift orders, trackpad and direct mode); `slowTwoFingerTouchIsNoClick`; `trackpadLongPressThenLiftIsARightClick`; `trackpadHoldThenMoveDragsWithTheLeftButton`; `directLongPressHoldsTheRightButtonUntilLift`; both use up a one-shot R. **Manual:** two-finger tap and long press on a desktop icon, with "touchscreen as a trackpad" on and off. |
| No stuck mouse button after switching modes mid-drag or disconnecting | **Java (`StreamTouchTest`):** `switchingTheModeMidDragLetsGoOfTheButtonThatWasPressed`, `resetMidDragLetsGoOfEverything`, `resetSendsAWaitingButtonUpAtOnce`, `directLongPressThenResetLetsGoOfTheRightButton`, `switchingTrackpadAndDirectMidDragLetsGo`, three fingers and cancelled touches, and `manySwitchesAndTapsNeverLeaveAButtonDown` (400 random taps, drags, mode switches and resets: every press has exactly one release and nothing is down at the end). The stream screen calls the same reset when it's turned, goes to the background or the stream ends; the PC side's own let-go on disconnect is unchanged (rows above). |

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
scripts/install-pc.ps1       PC installer (Program Files, Sunshine minimum version, checksums, moving old installs; -SelfTest)
scripts/check-release-apk.sh CI check: the release APK isn't debuggable and isn't signed with the public debug key
scripts/check-remote-hardware.ps1  hardware check for the Remote tab (monitors/DDC/CI, sound, Sonar, Tailscale, OBS)
docs/                        research reports (streaming, Remote tab), pairing and Remote protocols
```

## License and credits
GPL-3.0 (see [LICENSE](LICENSE)). Built on:
- [Moonlight for Android](https://github.com/moonlight-stream/moonlight-android) (GPL-3.0)
- [Sunshine](https://github.com/LizardByte/Sunshine) (GPL-3.0, installed separately, unmodified)
- [QRCoder](https://github.com/codebude/QRCoder) (MIT)
- [zxing-android-embedded](https://github.com/journeyapps/zxing-android-embedded) (Apache-2.0)
