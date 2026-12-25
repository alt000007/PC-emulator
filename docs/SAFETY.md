# Safety and ways out

A phone that controls a PC must never lock you out of it. This page describes what PocketPC does to prevent that, and
how to get control back. **The quickest way out is [Ctrl+Alt+Shift+P](#emergency-hotkey-ctrlaltshiftp) on the PC.**

## Your own input always wins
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
  - Ctrl, Shift, Alt and Win from the [shortcuts panel](CONTROLS.md#ctrl-shift-alt-and-win) aren't held on the PC while nothing
    happens. They go off when the panel closes, when the app leaves the front, and when the connection drops.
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

## Emergency hotkey: Ctrl+Alt+Shift+P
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

## "Keep these settings?"
After a change that makes the phone more powerful or the screens less likely to come back, a dialog counts down from
15 seconds: the tray shows it on the PC, the phone shows it when the phone made the change. If nobody presses
**Keep**, the PC changes it back by itself, even if the phone has gone away or the dialog was closed. This applies to:
- phone input on
- the on-screen controller allowed
- "my own mouse and keyboard pause the phone" switched off
- a longer wait before dark screens come back, or "never"

Changes in the safe direction (switching something off) apply without asking. Quitting PocketPC with a change still
waiting undoes it.

## Safe mode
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

## If PocketPC crashed or was killed
PocketPC keeps a small marker file while it runs (`session.json`). If it finds the marker at the next start, the
last run didn't end normally:
- **If a phone was streaming with the on-screen controller,** the on-screen controller is switched **off**. A notice on
  the PC and on the phone explains why.
- **In any case,** privacy mode brings the screens back instead of hiding them again, and keep-awake starts off. A
  notice says so.
- **A clean Windows restart or sign-out isn't a crash:** privacy mode then stays on as before.

## Reset settings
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

## Settings backups
PocketPC keeps the **last 5 versions** of its settings in `%LOCALAPPDATA%\PocketPC\backups\`. It takes one when it
starts with changed settings, and before every reset and restore.

- **To restore:** tray › **Restore a settings backup…**, or the phone's **Restore a backup…** (asks for your passkey
  again). PocketPC restarts with those settings.
- **A restore from the phone never weakens a protection.** If the backup had the passkey check for risky actions off,
  run as administrator on, your own mouse and keyboard not winning, or Peek allowed, those keep today's safer value and
  PocketPC says so when it starts. The tray's restore, at the PC, restores everything.
- **Running states are never brought back:** privacy mode, a muted room and keep-awake stay off.
- **Pairing and passwords are never in a backup.**

## Where the settings are (to delete them by hand)
Quit PocketPC first (tray › **Quit PocketPC**, or end `PocketPC.exe` in Task Manager). Then open
`%LOCALAPPDATA%\PocketPC\` (tray › **Open settings folder**). A file you delete comes back with its defaults.

| File | What's in it |
|---|---|
| `safety.json` | phone input, on-screen controller, real-input pause, dark screens' auto-restore (**delete this one to undo a lockout by hand**) |
| `settings.json` | the PC's id and port, start with Windows |
| `privacy.json`, `display.json`, `sound.json`, `power.json`, `presets.json`, `status.json` | each feature's settings (privacy mode's saved brightness values are in `privacy.json`; each monitor's brightness method and Windows dimming level are in `display.json`) |
| `launcher.json` | the phone's quick launcher |
| `pointer-size.txt` | your own mouse pointer size, only while a phone made it bigger |
| `devices.json`, `server-identity.bin`, `sunshine-login.bin` | pairing (deleting them unpairs every phone) |
| `session.json` | the "is PocketPC running" marker for crash detection |
| `backups\` | the last 5 settings backups |
| `commands.log`, `refused.log`, `companion.log` | the logs (commands from paired phones; refused requests; the app's own log) |
| `sunshine-certificate.txt` | Sunshine's certificate fingerprint, so the Sunshine login is only sent to that certificate |

On the phone, **Settings › Clear saved on-screen controls layout** resets the controller layout too.

## Dark screens come back by themselves
Privacy mode or a monitor switched off from the phone could leave you in front of dark screens if the phone
disconnects or its battery dies. If the **last phone goes away while the screens are dark**, PocketPC turns them back
on after **60 minutes**:
- privacy mode ends, which also brings back the room's sound and lights;
- monitors switched off are switched on.

A phone coming back cancels it. You can choose 15 minutes to 24 hours, or **Never**, in tray › **Phone control** or
on the phone. It's only armed when a phone leaves while the screens are dark, so dark screens from a schedule or
auto-Away (no phone connected) are left alone. The emergency hotkey brings them back at any time.

## Softlock audit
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
