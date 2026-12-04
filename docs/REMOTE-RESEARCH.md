# PocketPC Remote: Step 0 research report (Dec 2026)

PCRemote lets you control your PC's main settings from your phone, at home and away. The most important
part is **privacy mode**: the screens go dark and the sound goes down, while everything on the PC keeps
running (Claude using the computer, GameMind, downloads, renders).

> **Status:** approved (Dec 2026), building. Your hardware check results are in
> [section 1](#your-results-dec-2026). Step 1 (Remote API and the phone's Remote screen) is done; see the
> [README](../README.md#remote-tab-pcremote-control-your-pcs-settings-from-the-phone).

## Summary

| Question | Answer |
|---|---|
| Separate app, or inside PocketPC? | **A "Remote" tab inside PocketPC.** Both apps already exist: the PC tray companion (`pc/`) and the Android app (`android/`), with QR pairing, revoke and encrypted connections. Remote reuses all of that. |
| Phone side: PWA or native? | **Native**, as a tab in the existing Android app. A PWA can't use the phone's existing secure key. It also can't do background things like auto-Away or a quick toggle tile. See [section 7](#7-phone-side-native-tab-not-a-pwa). |
| How does privacy mode hide the screens? | **With the monitor's own hardware controls over DDC/CI.** Best option: turn the screen off. Next: brightness and contrast 0. Windows keeps running and still "sees" its monitors, so screenshots keep working and simulated input can't wake anything. |
| Monitors without DDC/CI | Fallback: a black window that Windows hides from screen capture. Screenshots still show the real desktop. Trade-offs are in [section 3](#3-privacy-mode). |
| Sound | Windows' audio API for volume, mute, per-app volume and the volume cap. Sonar's local API for Sonar channels and output devices. |
| Access from outside home | **Tailscale.** No router ports are opened. The companion already accepts Tailscale addresses only, plus your home network. |

## 1. Your hardware: run the check once

The script is [`scripts/check-remote-hardware.ps1`](../scripts/check-remote-hardware.ps1). It's also in the
**PocketPC-Windows** download. Open PowerShell on the PC and run:

```powershell
irm https://raw.githubusercontent.com/alt000007/PC-emulator/claude/pcremote-phone-control-wjuluo/scripts/check-remote-hardware.ps1 -OutFile check.ps1
powershell -ExecutionPolicy Bypass -File .\check.ps1
```

- **What it reads** (no admin needed):
  - your monitors and whether each answers DDC/CI, with its brightness, contrast and power options
  - sound outputs, and the apps that have sound open
  - Sonar's mode, channels and output routing
  - Tailscale, and whether each network is Private or Public
  - OBS/obs-websocket and StreamPilot
  - sensor tools and RGB apps
- **What it changes:** only two monitor tests, and only if you answer **y**. Each value is put back afterwards.
  1. **Dimming:** brightness 0, then contrast 0 too, while it asks you how dark the screen looks.
  2. **Screen off:** the screen turns off over DDC/CI for about 10 seconds. Meanwhile the script moves the mouse,
     taps Shift and takes a screenshot, like an automation tool would. This is the core privacy-mode test.
- **The result** is saved to your Desktop and copied to the clipboard. It has no serial numbers, IP addresses,
  Wi-Fi names or passwords.

| Monitor | Cable | DDC/CI | Screen off works without moving windows? | Brightness 0 dark enough? | Privacy method |
|---|---|---|---|---|---|
| MSI MAG 242F (your only monitor) | HDMI, on the Radeon RX 580 | **No**: Windows gave no DDC/CI handle | can't test yet | can't test yet | **Capture-hidden black window** for now. It switches to screen off by itself if DDC/CI starts working. |

### Your results (Dec 2026)

| Area | What the check found | What it means |
|---|---|---|
| Monitor | One MSI MAG 242F over HDMI on the Radeon RX 580. Windows sees it but gives no DDC/CI handle, so the two monitor tests couldn't run. | Privacy mode uses the capture-hidden black window (section 3): screenshots, OBS and Claude still see the desktop, and the room sees black. The backlight stays on, and simulated input can't remove the window. To get real hardware dimming, first find out why DDC/CI isn't answering (see section 14). |
| Sound | Sonar in **Streamer** mode. Voicemeeter's virtual devices and VB-Cable are installed. Real outputs: HUAWEI FreeBuds 5i (Bluetooth), the monitor's HDMI audio, S/PDIF. | Volume and the cap go on the **real** output you listen through (Sonar's virtual devices just pass the sound on). Sonar channels use the `streamer` routes (streaming and monitoring mixes). Voicemeeter is installed but not used, so PocketPC leaves it out (its devices count as virtual, never the room). |
| Network | Your Wi-Fi is set to **Public**. PocketPC isn't installed yet. No Tailscale. | The installer asks to switch your home Wi-Fi to Private: the companion's firewall rule only opens on Private networks. Tailscale gets a short guide in step 8. |
| OBS | OBS 33 with obs-websocket on port 4455, password set | "Live" status works. The password is read from OBS's own settings file when needed, kept in memory only, and never sent to the phone. |
| Sensors | AMD GPU (no NVIDIA tools) | GPU load and temperature come from the AMD driver. CPU temperature needs LibreHardwareMonitor or HWiNFO running. |
| Lighting | SteelSeries GG (GameSense) and Logitech G HUB | "RGB off" can cover both: GameSense for SteelSeries, the Logitech LED SDK for Logitech. |
| Night light | Windows setting found | Night light on/off works (undocumented setting, see section 12). |

## 2. Displays and DDC/CI

**DDC/CI** is a standard (VESA MCCS) that lets the PC change the monitor's own settings over the video cable.
Windows supports it with a documented API (`dxva2` "monitor configuration"). It's the same method used by PowerToys
PowerDisplay, Twinkle Tray and Monitorian.

| Code | Setting | Used for |
|---|---|---|
| `10` | Brightness (backlight) | slider, privacy mode |
| `12` | Contrast | slider, privacy mode (makes "brightness 0" darker) |
| `D6` | Power mode: `01` on, `04` standby/off, `05` off | monitor on/off, privacy mode |
| `60` | Input source | not planned (could be added) |

What to know:
- **DDC/CI must be turned on in the monitor's menu.** It's usually under System, Setup or Others, and some monitors ship with it off.
  If the check says "no answer", look there first.
- **Some connections block it**: docks, KVM switches, some USB-C hubs, DisplayLink (USB) adapters and DisplayPort MST hubs.
  A direct HDMI or DisplayPort cable usually works.
- **Monitors don't always do what they claim.** Their feature lists can be wrong, so the companion tests each feature on
  your monitor and only shows what actually works.
- **Writes are slow** (around 50–100 ms each) and are stored in the monitor's memory. The slider sends the value once you
  stop dragging, rather than dozens of writes per second.
- **Built-in picture modes can fight back.** An "eco", "auto brightness" or "dynamic contrast" mode may override brightness
  changes. The check shows whether that happens on your monitors.

## 3. Privacy mode

**Goal:** people in the room can't see the screens. The Windows session keeps running, unlocked and awake.
Screen capture still sees the real desktop, and simulated mouse/keyboard input doesn't bring the screens back.

### How each monitor is hidden (best first)

| Method | How dark | Screen capture | Simulated input wakes it? | Catches |
|---|---|---|---|---|
| **1. Screen off over DDC/CI** (`D6`) | Black, backlight off | ✅ real desktop. Windows doesn't know the screen is off. | ✅ no. There's nothing in Windows to wake. | Some DisplayPort monitors drop the connection when they turn off. Windows then removes the monitor and moves your windows, which is bad for automation that clicks by position. A few monitors wake up again by themselves, or need their power button. **The check tests all of this.** |
| **2. Brightness 0 + contrast 0 over DDC/CI** | Very dim. On many LCDs text is still readable up close in a dark room. | ✅ | ✅ no | Never disconnects and always comes back. Used when method 1 misbehaves, or on top of it. |
| **3. No DDC/CI: black window hidden from capture** | Black, but the backlight stays on (faint glow) | ✅ real desktop. Windows' "exclude from capture" flag (Windows 10 2004+) hides the window from screenshots, OBS and other capture tools. | ✅ no. The window ignores clicks, so they pass through to the apps underneath. | Start menu, notifications, admin (UAC) prompts and some full-screen games can appear on top of it. Uses power. I'll verify that every capture method Claude/OBS use honors the flag. |
| ✗ Plain black overlay | Black | ❌ screenshots show black, which breaks automation | — | **Not used.** |
| ✗ Windows "turn off display" | Black | ✅ | ❌ any input, simulated too, turns it back on | **Not used.** |
| ✗ Gamma (color table) set to black | Black, backlight on | ✅ | ✅ | Windows refuses fully black tables unless an admin registry change is made. It resets on display changes and doesn't work in HDR, and Microsoft advises against it. **Not used.** |

### What else privacy mode does
- **Keeps the video signal steady.** It holds a Windows "display required" power request, so Windows never blanks the
  screens or starts the screensaver or lock screen. That matters because a monitor in DDC standby can wake up when the
  signal comes back. It also prevents sleep. Privacy mode **never** locks, sleeps or logs off.
- **Watches for surprises.** On every display change, which Windows reports as an event, the companion re-applies
  privacy mode. While privacy mode is on, and only then, it also reads each monitor's power state every 30 seconds.
  Monitors don't tell Windows when they wake up by themselves, so there is no event for that.
- **Sound (optional, on by default):** mutes the room output, or caps it at a low level. That means the real speakers or
  headphones, not individual apps or Sonar channels, so what OBS sends to your stream is not changed. *(To confirm on
  your setup in the audio step.)*
- **RGB off (optional, off by default):** through SteelSeries GG's lighting API (GameSense) for SteelSeries gear, and
  through the LED SDK that Logitech G HUB installs for Logitech gear. PocketPC asks each app to show black (as a game
  would) and lets go afterwards, so each app shows your own lighting again: nothing in their settings changes. Other
  brands' apps mostly have no "off" API. The check lists which lighting apps you run. *(Built in step 9; OpenRGB isn't
  supported yet.)*
- **Exact restore.** Before changing anything, the companion saves the state of everything it touches to disk:
  brightness, contrast and power state per monitor, volume and mute per output, Sonar channel volumes and RGB.
  - **Turning privacy mode off** puts all of it back exactly.
  - **If the PC or companion restarts while privacy mode is on**, privacy mode stays on (you're probably away), and
    the saved values are restored when you turn it off.
- **If you're live on OBS**, the stream still shows your desktop. Privacy mode hides the room, not the stream. The Remote tab
  warns you when OBS is live.

## 4. Sound

| Control | How | Official API? |
|---|---|---|
| Master volume, mute | Windows Core Audio endpoint volume, with change notifications (no polling) | ✅ documented |
| Per-app volume and mute, "playing now" | Core Audio sessions on every output, including Sonar's virtual ones | ✅ documented |
| Default output device (without Sonar) | `IPolicyConfig`, the method SoundSwitch, EarTrumpet and NirSoft have used for years | ⚠️ undocumented, but stable since Windows 7 |
| Play/pause, next, previous (+ track title) | Windows media sessions (the same ones the volume flyout shows) | ✅ documented |
| Sonar channel volumes/mute, mode, chat mix, output device per channel | Sonar's local web API | ⚠️ unofficial (reverse-engineered by the community) |

### How Sonar changes things
- Sonar adds **virtual outputs**: Gaming, Chat, Media and Aux, plus a virtual Mic.
  - Windows' default output becomes "Sonar – Gaming".
  - Sonar mixes everything into your real headphones or speakers.
- **Switching headphones/speakers while Sonar runs** means telling Sonar which real device to use
  (`classicRedirections` / `streamRedirections`). Changing Windows' default output would bypass Sonar's mixing and EQ.
  When Sonar isn't running, the companion changes Windows' default output instead.
- **Channel volumes:** Game, Chat, Media, Aux and master, in Classic mode. In Streamer mode there are separate
  "monitoring" (what you hear) and "streaming" mixes. The per-app list shows which Sonar channel each app plays on.
- **The API is unofficial.** It changes port every time GG starts, so the companion looks it up each time. Routes can change
  with GG updates (a 2026 update moved chat mix to `/v1/chatMix`). All routes live in one small file, and if a route
  stops working the app shows "Sonar: needs an update" instead of failing.

### Volume cap ("never loud")
- **Where the cap applies:** on your **real output devices** and on Windows' default device. Everything (apps, Sonar,
  games) ends up there, so the final loudness can't go above the cap.
- **How it's enforced:** Windows tells the companion right away when any volume changes, and the companion sets it back
  under the cap within milliseconds. This is event-driven, with no polling.
- **Gaps that no software can fully close:**
  1. **Apps in "exclusive mode"** skip Windows' mixer. Few apps do this (some music players and pro audio tools). The PC
     setup script will turn off *"Allow applications to take exclusive control"* on your real outputs. That needs admin
     once, and the companion warns if it's on again.
  2. **Hardware knobs** on speakers, or a headset wheel that doesn't go through Windows.
  3. **Sonar's EQ** can add a few dB before the final volume. The cap is checked against the real output, so this stays small.

## 5. Power and system

| Control | How | Notes |
|---|---|---|
| Keep awake (+ timer) | Windows power request (documented); shows in `powercfg /requests` as "PocketPC" | Prevents sleep. Doesn't force the screens on. |
| Lock, sleep, restart, shut down | Standard Windows calls, after a **countdown on the PC** (default 10 s) | You confirm on the phone. The PC shows a "Shutting down in 10 s – Cancel" notice, and you can cancel from the phone or the PC. These stop background work, so they're manual only and never part of a preset. Waking a sleeping PC remotely comes with PocketPC's Wake-on-LAN step. |
| Night light on/off | No public API. Windows stores it in an undocumented registry value. | Works with the layout the community knows. A Windows update could change it. The companion checks the result and shows "not available" if it didn't apply. |
| Do Not Disturb / notifications off | No public on/off API. Windows' "Focus" API needs a special unlock from Microsoft. | I'll use the undocumented Do Not Disturb switch if it verifies on your Windows build. Otherwise I'll use the notifications master switch from Settings. Either way the app shows what actually changed. |

## 6. Status panel

- **PC on, privacy state, brightness, volume:** pushed by the companion when something changes.
- **CPU, RAM and GPU load:** Windows performance counters. GPU load uses the same counters as Task Manager, so it works
  for any GPU brand.
- **Temperatures:**
  - **GPU:** the same source Task Manager uses (dedicated GPUs), or `nvidia-smi` on NVIDIA. *Built:* the driver's
    report through Windows only, as Task Manager does; `nvidia-smi` would mean starting a program every 2 s.
  - **CPU:** needs a kernel driver, and PocketPC won't install one. CPU temperature shows up if LibreHardwareMonitor or
    HWiNFO is running; otherwise it shows "n/a".
- **OBS live / recording:** obs-websocket, which has been built into OBS since version 28. The companion gets events,
  not polls, and it can connect alongside StreamPilot. The obs-websocket password is read from OBS's own settings when
  needed and never stored by PocketPC. StreamPilot shows as running / not running.
- **Peek (off by default):** a tap sends one small, low-resolution screenshot. Each Peek is logged, and you can turn Peek off
  completely on the PC. It works in privacy mode too, because capture sees the real desktop.
- **Updates only while you're looking:** when the Remote tab is open, the phone keeps a live connection over the same
  encrypted link. The companion measures CPU/GPU every 2 s only while at least one phone is watching, and stops when you
  leave the tab.

## 7. Phone side: native tab, not a PWA

You asked for a PWA unless there's a strong reason not to. Here there are three:

1. **The app already exists.** You asked for a Remote tab inside PocketPC if it has a phone app, and it does.
2. **Security is already built in, and a PWA can't use it.**
   - The phone's key lives in the Android Keystore and can't be copied. Every request uses mutual TLS with the PC's pinned
     certificate, and revoke works instantly.
   - A PWA in Chrome can't use that key.
   - Chrome also won't install a PWA, or run it offline, from a PC with a self-signed certificate. We'd need real
     certificates and a weaker login token stored in the browser.
3. **Background features need a native app.**
   - Auto-Away when you leave home.
   - A Quick Settings tile or home-screen widget for one-tap privacy mode.
   - A notification for a power-action countdown.

   Without a cloud push server, which we don't want, a PWA can't do any of these.

**Trade-offs:** it's Android-only (your phone is Android), and updates arrive as a new APK from CI, as they do now.

**Layout:** a **Remote** button in the top bar of the PC list (you can also long-press a PC). The Remote screen has a big
**Privacy mode** switch and preset buttons at the top. Below them are four tabs: **Status**, **Display**, **Sound** and
**Power**, with big buttons and sliders.

## 8. Remote access: Tailscale

- **Already chosen for PocketPC.** Tailscale is a private WireGuard network between your own devices. Nothing opens on
  your router, and the free Personal plan is enough.
- **Setup:** install Tailscale on the PC and on the phone, and sign in to the same account on both.
- **What the companion already does:**
  - accepts Tailscale addresses (`100.64.0.0/10`) and drops public addresses before encryption even starts
  - puts the PC's Tailscale address in the pairing QR code
- **Firewall:** PocketPC's rule allows only *Private* networks, and Tailscale sets its own network to Private. The check
  confirms this on your PC.
- **One setting to change:** turn off **key expiry** for the PC in the Tailscale admin page, so it stays reachable.
- **Not used:**
  - router port forwarding / UPnP: exposes the PC to the internet
  - Cloudflare Tunnel / ngrok: routes through a third party and creates a public URL
  - your own WireGuard server: needs a port forward

## 9. Security

Already in PocketPC: pairing by QR or code, mutual TLS, revoke (blocks the very next request), and home/Tailscale
addresses only.

New for Remote:
- **Revoke also cuts the live connection** a phone holds open for status.
- **Command log:** every command is appended to `%LOCALAPPDATA%\PocketPC\commands.log`, with time, phone, action and
  result. The log rotates (5 × 1 MB), and you can open it from the tray (**Command log…**).
- **"Allow Remote control" switch per paired phone** on the PC. It's on for paired phones, and the PC can turn it off
  without unpairing.
- **Power actions** always use the PC-side countdown, are rate-limited and logged.
- **No new passwords stored:**
  - the OBS password is read from OBS's file when needed and kept only in memory
  - Sonar has no password
  - Tailscale handles its own sign-in

## 10. Companion CPU and RAM

- **Everything is event-driven:** audio change notifications, Windows display-change and power messages, Sonar and OBS
  events, and timers for schedules. Nothing polls in a loop.
- **Status sampling** runs only while a phone is watching. The only exception is the 30-second monitor check while privacy
  mode is on.
- **Target:** about 0% CPU when idle, and RAM close to today's companion. I'll measure both before and after and put the
  numbers in the README.

## 11. Presets and schedules

- **Presets live on the PC**, so they work even when the phone is off. Settings save automatically, and you edit presets
  from the phone.
  - **Away:** privacy mode, volume capped low (20%), keep awake.
  - **Night:** brightness 30%, volume cap 30%, night light on.
  - **Normal:** your usual values (**Save current as Normal**).
- **Schedules** (for example Night at 23:00) run on PC timers. They're off by default.
- **Auto-Away (off by default):**
  - **How it decides you've left:** the phone counts as "home" while it can reach the PC's home address directly. When
    Android reports a network change and the PC is only reachable over Tailscale, the phone sends **Away** after 5 minutes.
  - **Cost:** no GPS, no location permission and no polling.
  - **On Xiaomi/HyperOS** you'll need to set PocketPC's battery setting to "No restrictions".
  - **Coming home** does *not* turn privacy mode off automatically. One tap does that.

## 12. What your hardware might not be able to do

These are general limits. On your PC, from the check:
- **Your monitor doesn't answer DDC/CI yet**, so privacy mode uses the capture-hidden black window, and the brightness
  and contrast sliders say "not available" for it until DDC/CI works.

In general:

- **A monitor without DDC/CI**, or one behind a dock or KVM, gets the capture-hidden black window instead (section 3).
- **A DisplayPort monitor that disconnects when turned off** gets "brightness 0 + contrast 0" instead of screen off.
- **An LCD that's still readable at brightness 0** gets dimming plus the capture-hidden black window on top.
- **Hardware volume knobs** can't be capped.
- **CPU temperature** needs LibreHardwareMonitor or HWiNFO running.
- **Night light and Do Not Disturb** use undocumented Windows internals, so a Windows update could break them.
- **RGB off** only works for SteelSeries gear (GameSense, GG must be running) and Logitech gear (G HUB, with "Allow
  games & applications to control illumination" on). SteelSeries can take up to 15 s to show your lighting again.
- **Sonar control** uses an unofficial API, so a GG update can break it until PocketPC is updated.
- **A PC that's asleep or shut down** can't be woken from the phone until the Wake-on-LAN step. Waking it from outside
  home also needs another always-on device at home, such as the router, a Raspberry Pi or a NAS.

## 13. Build plan (each step leaves everything working)

| Step | What | How it's tested |
|---|---|---|
| ✅ 0 | This report + hardware check | CI runs the check on Windows PowerShell 5.1 and 7 |
| ✅ 1 | **Remote API** on the existing companion: `/v1/remote/*` endpoints, live status connection, command log, per-phone "Allow Remote control". **Remote tab** skeleton on the phone. | Automated: an unpaired phone is refused, a revoked phone is blocked on the next request and its live connection closes, every command is logged |
| ✅ 2 | **Brightness, contrast, monitor on/off** (DDC/CI): find monitors, test their features, debounced sliders, "all monitors" | Automated with simulated monitors. Manual on your PC. |
| ✅ 3 | **Privacy mode**: per-monitor method, saved snapshot and exact restore, steady signal, watchdog, capture-hidden fallback window. A "Test privacy mode" item in the tray. | Automated on CI Windows: the fallback window is invisible to screenshots, and restore logic is checked with simulated monitors. Manual: screens go dark, screenshots show the desktop, simulated input doesn't wake them, and turning it off restores everything. |
| ✅ 4 | **Sound**: master volume, mute, cap, per-app volume, output switching, media keys, Sonar channels | Automated: cap logic against a fake device that "something" keeps turning up; Sonar against a fake Sonar server. Manual on your PC with Sonar running (CI has no sound hardware). |
| ✅ 5 | **Power and system**: keep awake + timer; lock/sleep/restart/shutdown with countdown and cancel; night light; notifications off | Automated: countdown, cancel and confirmation (fake power backend). CI on Windows: keep awake shows in `powercfg /requests`. Real actions manual. |
| ✅ 6 | **Presets and schedules**, auto-Away | Automated: preset apply/restore, schedule timing (days, missed while asleep, clock and daylight saving changes). Auto-Away manual (needs a phone leaving home). |
| ✅ 7 | **Status panel**: CPU/RAM/GPU/temperatures, OBS live, StreamPilot, Peek | Automated: sampling stops when no phone watches, Peek off by default and only switched on at the PC, every Peek logged; OBS against a fake obs-websocket server. CI on Windows: real CPU/RAM/GPU counters and a test Peek. Temperatures and OBS manual on your PC. |
| ✅ 8 | **Remote access**: Tailscale guide, "reachable away from home" indicator, the phone learns the PC's Tailscale address, home addresses first at home | Automated: Tailscale's answer, when it's asked, address learning and order (C# and Java). CI on Windows: `--test-access`. Manual: phone on mobile data. |
| ✅ 9 | **Polish**: measured idle CPU/RAM (`--measure`, CI), RGB off in privacy mode (SteelSeries GG, Logitech G HUB), no polling while the main window is closed, README checklist for your PC | CI on Windows: `--measure` (idle 0.07 % of one core, 87 MB private) and `--test-lights`. Automated: RGB off (C#, a fake GameSense server). Manual: `--test-lights` on your PC. |

## 14. What I need from you

**Approved** (Dec 2026):
- native Remote tab instead of a PWA
- privacy mode by hardware (screen off, then dimming), with the capture-hidden black window only for monitors that have
  no DDC/CI
- privacy mode **mutes** the room sound by default (instead of capping it)
- coming home does **not** turn privacy mode off automatically

**Still useful, whenever you're at the PC** (nothing is blocked meanwhile):
1. **Run the check again** (same two commands as in section 1; it's version 2 now). It reports Windows' error code
   for the monitor, which tells whether DDC/CI is off in the monitor, blocked by the driver, or unsupported. It also
   fixes the Sonar timeouts from the first run.
2. **Look in the monitor's on-screen menu** for a **DDC/CI** option (often under Settings or System). If it's there,
   turn it on.
3. **Sound:** which output do you actually listen through (FreeBuds, monitor speakers, S/PDIF speakers)?
   *(Voicemeeter: installed but not used, so PocketPC ignores it; answered Dec 2026.)*

## Sources

- Windows monitor configuration (DDC/CI): [Using the low-level monitor configuration functions](https://learn.microsoft.com/en-us/windows/win32/monitor/using-the-low-level-monitor-configuration-functions)
- PowerToys PowerDisplay (DDC/CI in practice, buggy monitor implementations): [design document](https://microsoft.github.io/PowerToys/modules/powerdisplay/design/), [docs](https://learn.microsoft.com/windows/powertoys/power-display)
- DDC/CI power command ignored by some monitors: [Dell community thread](https://www.dell.com/community/Monitors/1908FP-DDC-CI-Power-Control-Not-Working/td-p/5645487)
- Windows moving windows when a DisplayPort monitor reconnects: [DirectX blog, "Avoid unexpected app rearrangement"](https://devblogs.microsoft.com/directx/avoid-unexpected-app-rearrangement/)
- Hiding a window from capture: [SetWindowDisplayAffinity](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity), [New ways to do screen capture](https://blogs.windows.com/windowsdeveloper/2019/09/16/new-ways-to-do-screen-capture/)
- Gamma ramps (why not): [SetDeviceGammaRamp](https://learn.microsoft.com/en-us/windows/desktop/api/wingdi/nf-wingdi-setdevicegammaramp), [Using gamma correction](https://learn.microsoft.com/en-ie/Windows/Win32/direct3ddxgi/using-gamma-correction)
- Sonar's local API (unofficial): [wex/sonar-rev](https://github.com/wex/sonar-rev), [steelseries-sonar-py](https://github.com/mark7888/steelseries-sonar-py), [SteelSeries-NET-API](https://github.com/DataNext27/SteelSeries-NET-API) (routes as of Aug 2026)
- Sonar virtual devices: [Why do I have so many virtual devices](https://support.steelseries.com/hc/en-us/articles/16955010049933-Why-do-I-have-so-many-Virtual-devices-in-Windows)
- Focus/Do Not Disturb API is restricted: [FocusSessionManager.TryStartFocusSession](https://learn.microsoft.com/en-us/uwp/api/windows.ui.shell.focussessionmanager.trystartfocussession?view=winrt-26100)
- Night light has no API: [Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/5599912/night-light-api-im-building-wpf-application-and-wa)
- Tailscale sets its network to Private on Windows: [Tailscale docs](https://tailscale.com/docs/reference/messages/client/set-network-category-failed)
