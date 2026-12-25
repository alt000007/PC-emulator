# Remote API (phone ↔ PC companion)

The phone's **Remote** tab talks to the PocketPC companion on the PC over the same connection as pairing
(see [PAIRING.md](PAIRING.md)):
- HTTPS on TCP 47880, mutual TLS
- the PC is pinned by its certificate fingerprint
- the phone presents its Keystore certificate
- only home-network and Tailscale addresses are allowed

Every request below needs a **paired** phone whose **Allow Remote control** switch is on (in the PocketPC window on
the PC), and a **session token** from a recent passkey unlock in the `X-PocketPC-Session` header (see
[Passkey and sessions](#passkey-and-sessions)). JSON is camelCase.

## Endpoints

| Request | Answer |
|---|---|
| `GET /v1/remote/state` | `{"remoteApi":1,"sections":{…}}`: every section the PC offers right now |
| `POST /v1/remote/command` with `{"action":"…","args":{…}}` | `{"ok":true,"result":{…}}`, or an error (below) |
| `GET /v1/remote/live` | A live connection (Server-Sent Events, `text/event-stream`), below. `?stream=1` while the phone streams, `&overlay=1` when its on-screen controller is shown, `&sdr=1` when the stream is SDR and the phone wants Windows HDR off meanwhile (Clean SDR) |
| `GET /v1/remote/input` | The touchpad: a WebSocket of mouse and keyboard events ([Touchpad](#touchpad)) |
| `GET /v1/auth/status`, `POST /v1/auth/challenge`, `/register`, `/unlock`, `/lock` | The passkey lock ([Passkey and sessions](#passkey-and-sessions)); these need pairing but no session |

### Sections

Each feature publishes one section. A feature the PC doesn't offer (yet) has **no** section, so the phone can say
"coming in a later update" or "update PocketPC on the PC".

| Section | Added in step | Content |
|---|---|---|
| `display` | 2 | Monitors, DDC/CI support, brightness, contrast, power |
| `privacy` | 3 | Privacy mode on/off, method used per monitor |
| `sound` | 4 | Volume, mute, cap, apps, outputs, Sonar channels, media |
| `power` | 5 | Keep awake, pending power action (countdown), night light, notifications |
| `presets` | 6 | Away / Night / Normal and schedules |
| `status` | 7 | CPU, RAM, GPU, temperatures, OBS live / recording, StreamPilot, whether Peek is allowed. Only measured while a phone has the Remote tab open. |
| `access` | 8 | Away from home: Tailscale on the PC (connected or why not), its Tailscale address and key expiry, every address phones can use |
| `input` | 11 | Phone control and the ways out: whether phones may send input, the on-screen controller, "your own input wins", the screens' auto-restore, safe mode, the emergency hotkey, changes waiting to be kept |
| `textFocus` | 13 | `{"editable": bool}`: whether a text box has the keyboard focus on the PC, so a streaming phone can open its keyboard. Only looked at while a phone streams (about 3 times a second, UI Automation); `false` otherwise. Nothing else leaves the PC: not the window, the field or what's in it |
| `foregroundApp` | 15 | `{"app": "robloxplayerbeta", "name": "Roblox"}`: the program in front on the PC (its process name in lower case without `.exe`, and its own file description), so a streaming phone can bring its game controls back for a game they were used with. Only looked at while a phone streams (about every 0.7 s); a new program is reported once it has stayed in front for two looks, and the Start menu, search, the touch keyboard, Task Manager and PocketPC itself never count. The section is gone while no phone streams. Never a window title, a document name or anything inside the program |

### Commands

Actions are dotted lowerCamel names (`display.setBrightness`). Arguments are a JSON object. Each step adds its
actions; this document lists them as they arrive.

| Action | Args | Result | Since |
|---|---|---|---|
| `ping` | none | `{"pong":true}` | step 1 |
| `display.setBrightness` | `{"monitor":"m1a2b3c4d5e" \| "all","value":0-100}` | none | step 2 |
| `display.setContrast` | `{"monitor":"…" \| "all","value":0-100}` | none | step 2 |
| `display.setPower` | `{"monitor":"…" \| "all","on":true \| false}` | none | step 2 |
| `display.setBrightnessMethod` | `{"monitor":"…","method":"auto" \| "monitor" \| "windows"}` | none (how that monitor's brightness slider works; kept in `display.json`) | brightness fix |
| `display.refresh` | none | none (finds the monitors again, and gives the monitor's own brightness another try where "auto" had switched to Windows dimming; the new list arrives as a `display` update) | step 2 |
| `display.confirmDimming` | `{"monitor":"…","worked":true \| false}` | none (the answer to "Did the PC's screen get darker?" for that monitor's current way of Windows dimming, `dimmingWay`; kept in `display.json`) | HDR brightness |
| `display.allowDarkerDimming` | none | `{"restartNeeded":true \| false}` (sets `GdiIcmGammaRange` = 256 so the colour table can dim further; Windows asks for permission on the PC, and it counts after a restart) | HDR brightness |
| `privacy.set` | `{"on":true \| false}` | none | step 3 |
| `privacy.setMethod` | `{"monitor":"…","method":"auto" \| "off" \| "dim" \| "cover" \| "dimCover"}` | none | step 3 |
| `privacy.setOptions` | `{"muteSound":true \| false, "lightsOff":true \| false}` (either or both) | none (applies at once while privacy mode is on); `lightsOff:true` is `409 not_supported` on a PC without lighting support | step 4, `lightsOff` step 9 |
| `sound.setVolume` | `{"output":"<id>" \| "main","value":0-100}` | `{"volume":40,"capped":true}`: what was set (room outputs stop at the cap) | step 4 |
| `sound.setMute` | `{"output":"<id>" \| "main","muted":true \| false}` | none | step 4 |
| `sound.setOutput` | `{"output":"<id>","via"?:"sonar" \| "windows"}` | `{"via":"sonar" \| "windows"}`: what was changed | step 4 |
| `sound.setCap` | `{"enabled":true \| false,"max"?:5-100}` | none | step 4 |
| `sound.setRoom` | `{"output":"<id>","room":true \| false \| null}` | none (`null`: back to the automatic guess) | step 4 |
| `sound.setAppVolume` | `{"app":"p1234" \| "system","value":0-100}` | none (every session of that app) | step 4 |
| `sound.setAppMute` | `{"app":"…","muted":true \| false}` | none | step 4 |
| `sound.sonar.setVolume` | `{"channel":"master" \| "game" \| "chatRender" \| "media" \| "aux" \| "chatCapture","value":0-100,"mix"?:"monitoring" \| "streaming"}` | none | step 4 |
| `sound.sonar.setMute` | `{"channel":"…","muted":true \| false,"mix"?:"monitoring" \| "streaming"}` | none | step 4 |
| `sound.media` | `{"action":"playPause" \| "next" \| "previous"}` | none | step 4 |
| `power.keepAwake` | `{"on":true \| false,"minutes"?:1-1440}` | none (without `minutes`: until switched off) | step 5 |
| `power.action` | `{"action":"lock" \| "sleep" \| "restart" \| "shutdown","confirm":true,"seconds"?:5-120}` | `{"seconds":10}`: the countdown | step 5 |
| `power.cancel` | none | none | step 5 |
| `power.lockNow` | none | `{"locked":true}` once Windows says the session is locked; `{"locked":null}` when this PC can't tell | quick controls |
| `power.nightLight` | `{"on":true \| false}` | none | step 5 |
| `power.doNotDisturb` | `{"on":true \| false}` | none | step 5 |
| `presets.apply` | `{"preset":"away" \| "night" \| "normal","auto"?:true}` | `{"skipped":["brightness: privacy_on"]}`: what couldn't be applied | step 6 |
| `presets.update` | `{"preset":"…","settings":{…}}` | none (replaces what the preset changes; see below) | step 6 |
| `presets.reset` | `{"preset":"…"}` | none (back to the built-in values) | step 6 |
| `presets.saveNormal` | none | none (Normal becomes the PC's current settings) | step 6 |
| `presets.setSchedule` | `{"id"?:"…","preset":"…","time":"HH:mm","days":[0-6, …],"enabled":true \| false}` | `{"id":"…"}` (without `id`: a new schedule) | step 6 |
| `presets.deleteSchedule` | `{"id":"…"}` | none | step 6 |
| `access.check` | none | `{"tailscale":"running"}`: asks Tailscale on the PC again; the new `access` section follows | step 8 |
| `status.peek` | `{"maxWidth"?:160-1280}` | `{"image":"<base64 JPEG>","width":640,"height":360,"at":"…"}`: one screenshot of all the screens (default 640 wide) | step 7 |
| `input.set` | any of `{"phoneInput":bool,"overlayAllowed":bool,"localInputWins":bool,"localPauseSeconds":1-30,"idleReleaseSeconds":1-60,"displayAutoRestoreMinutes":0 \| 5-1440}` | `{}`, or for a riskier change `{"confirmId":"…","seconds":15,"what":"phone input on"}`: keep it within 15 s or it goes back | step 11 |
| `confirm.keep` | `{"id":"…"}` | none (the change stays) | step 11 |
| `confirm.revert` | `{"id":"…"}` | none (the change goes back now) | step 11 |
| `clipboard.set` | `{"text":"…"}` (≤ 15,000 characters) | `{"characters":12}`: the text is on the PC's clipboard. Logged by length only | shortcuts |
| `clipboard.get` | none | `{"text":"…","cut":false}` (`cut`: it was longer than 100,000 characters). Logged by length only. Risky action | shortcuts |
| `windows.list` | none | `{"windows":[{"id":"…","title":"…","app":"chrome","appName":"Google Chrome","minimized":false,"inFront":true}]}` (60 at most; titles are never logged). Risky action | shortcuts |
| `windows.activate` | `{"id":"…"}` (from the list) | `{"inFront":true}` | shortcuts |
| `launcher.list` | none | `{"items":[{"id":"…","kind":"app" \| "website" \| "file","name":"…","target":"…"}]}` | shortcuts |
| `launcher.apps` | none | `{"apps":[{"id":"…","name":"…"}]}`: the Start menu's apps | shortcuts |
| `launcher.add` | `{"kind":"app" \| "website" \| "file","target":"…","name"?:"…"}` | `{"item":{…}}`. Risky action | shortcuts |
| `launcher.remove` / `launcher.open` | `{"id":"…"}` | none / `{"opened":"…"}` | shortcuts |
| `pointer.size` | `{"size":1-15}` (Windows' own pointer slider; 1 = the person's own size) | `{"size":4}` | shortcuts |
| `settings.reset` | `{"scope":"input" \| "everything","forgetPairing"?:bool}` | `{"restart":true \| false}`: whether PocketPC restarts for it | step 11 |
| `settings.backups` | none | `{"folder":"C:\\Users\\…\\PocketPC","backupsFolder":"…","backups":[{"id":"20261206-142233-123","createdAt":"…","reason":"before input reset","files":["safety.json"]}]}` (newest first) | step 11 |
| `settings.restore` | `{"id":"20261206-142233-123"}` | `{"restart":true \| false}` | step 11 |

`"all"` changes every monitor that can do it and skips the others; it fails only if none can.
`display.*` errors: `unknown_monitor` (404), `no_ddc` (409, the monitor doesn't answer DDC/CI), `not_supported`
(409, it answers but doesn't offer that setting) and `privacy_on` (409, privacy mode is on: screen settings wait
until it's off, so it can restore them exactly).
`display.setBrightness` works on any monitor whose `brightnessVia` isn't `null`, DDC/CI or not.
`display.setBrightnessMethod` errors: `unknown_monitor` (404), `no_ddc` (409, `"monitor"` on a monitor without
DDC/CI brightness), `not_supported` (409, `"windows"` where Windows can't dim that screen, e.g. a virtual one),
`invalid_args` (unknown method) and `privacy_on` (409).
`display.confirmDimming` errors: `unknown_monitor` (404) and `not_supported` (409, the monitor isn't on Windows
dimming). `display.allowDarkerDimming` errors: `not_allowed` (409, Windows' permission prompt on the PC was declined
or not answered within 2 minutes) and `not_supported` (409, not a Windows PC).
`privacy.setMethod` errors: `unknown_monitor` (404), `not_supported` (409, the method isn't in the monitor's
`available` list) and `invalid_args` (unknown method name). While privacy mode is on, the monitor switches to the new
method at once.
`sound.*` errors:
- `unknown_output` (404), `unknown_app` (404)
- `privacy_on` (409): unmuting a room output while privacy mode keeps the room muted
- `no_sonar` (409): Sonar isn't running
- `needs_update` (502): Sonar answered but a route is gone (a SteelSeries GG update changed it)
- `no_media` (409): nothing is playing
- `not_supported` (409): e.g. sending Sonar's output to one of Sonar's own devices
- `device_error` (502): Windows refused the change

`power.*` errors:
- `confirm_required` (400): `power.action` without `"confirm":true` (the phone asks "Shut down the PC?" first)
- `already_pending` (409): another action is counting down; cancel it first
- `nothing_pending` (409): `power.cancel` with nothing counting down
- `not_supported` (409): this Windows has no night light, or stores it in a layout PocketPC doesn't know
- `not_applied` (502): the setting was written but Windows didn't take it; for `power.lockNow`, Windows accepted the
  lock but the session still wasn't locked 3 s later (`detail` says so)
- `device_error` (502): `power.lockNow` and Windows refused to lock

`power.lockNow` is the phone's one-tap Lock (🔒 beside ⌨ Keyboard): it locks at once, without `confirm` or a countdown,
because locking loses nothing and only protects the PC. It isn't a risky action. A lock counting down from
`power.action` is replaced by it; any other action counting down carries on.

`power.action` never acts at once: the PC shows "Shutting down in 10 s (asked by Pixel) – Cancel" on top of everything,
and the `power` section carries the countdown, so it can be cancelled from the phone or at the PC. When it ends, the
command log gets a line `PC (countdown) | - | power.shutdown | done (asked by Pixel)`.

`presets.*` errors:
- `privacy_on` (409): `presets.saveNormal` while privacy mode hides the screens and sound
- `unknown_schedule` (404), `too_many_schedules` (409, 20 at most)
- `invalid_args`: an unknown preset, a time that isn't `HH:mm`, a day outside 0–6 (0 = Sunday), a value out of range

`clipboard.*`, `windows.*`, `launcher.*` and `pointer.*` errors:
- `clipboard_empty`, `clipboard_not_text`, `clipboard_busy` (409), and `clipboard_private` (409): the program that copied it
  marked it as private, as password managers do
- `window_gone` (404), `not_applied` (409): Windows didn't bring it to the front, or didn't take the pointer size
- `not_a_website`, `not_a_local_path` (400): only `http`/`https`, and only full paths on the PC's own drives
- `not_found` (404), `launcher_full` (409, 60 at most), `not_opened` (409, `detail` says why)
- `not_controlling` (409): a bigger pointer while no phone streams or has the touchpad open
- the touchpad's reasons (`phone_input_off`, `safe_mode`; for opening and bringing to the front also `local_input`)

`input.*`, `confirm.*` and `settings.*` errors:
- `safe_mode` (409): turning phone input or the controller on while PocketPC runs in safe mode
- `not_pending` (404): `confirm.keep`/`confirm.revert` for a change already kept, undone, or gone back by itself
- `unknown_backup` (404): no backup with that id
- `not_supported` (501): `settings.reset` of everything on a PC that can't reset its files
- `invalid_args`: an unknown scope, a backup id that isn't `yyyyMMdd-HHmmss-fff`, a value out of range

`presets.apply` runs the same commands the phone would, in this order: privacy mode off (if the preset turns it off),
cap, volume, keep awake, night light, Do Not Disturb, brightness of all screens, brightness per screen, privacy mode
on (if the preset turns it on). Each refusal (e.g. brightness while privacy mode is on) is listed in `skipped` and the
rest is still applied. `auto: true` is the phone's auto-Away; the PC only names it so. Presets never lock, sleep,
restart or shut down.

Preset `settings` (every field optional; a missing one is left as it is):

| Field | Value |
|---|---|
| `privacy` | `true` / `false` |
| `brightness` | 0–100, every screen that can |
| `monitors` | `{"m1a2b3c4d5e": 65, …}`: brightness per screen (what **Save current as Normal** stores) |
| `volume` | 0–100, the output you hear (`main`); the cap still applies |
| `cap`, `capMax` | volume cap on/off, and its level (5–100) |
| `keepAwake` | `true` (until switched off) / `false` |
| `nightLight`, `doNotDisturb` | `true` / `false` |

`status.peek` errors:
- `peek_off` (403): Peek is off. Only the PC can switch it on (tray icon › **Allow Peek**); there is no command for it.
- `rate_limited` (429): one Peek per second at most
- `capture_failed` (502): Windows didn't give a screenshot (a UAC prompt or the lock screen is showing)

Every Peek is logged with its size (`ok: screenshot sent (640×360)`); the picture itself is never logged or kept on
the PC. It shows the real desktop, also in privacy mode, like screen capture does.

`sound.setOutput` without `via`: with Sonar running, Sonar's output (what you hear) moves to that device and Windows'
default stays on Sonar; without Sonar, or for one of Sonar's own devices, Windows' default output changes (all three
roles: console, multimedia, communications).

#### The `display` section

```json
{
  "scanning": false,
  "gammaRange": "default",
  "gammaRangeRestart": false,
  "monitors": [
    {
      "id": "m1a2b3c4d5e",
      "name": "Example Monitor",
      "primary": true,
      "connection": "HDMI",
      "ddc": true,
      "noDdcReason": null,
      "ddcRetrying": false,
      "brightness": 50,
      "brightnessVia": "windows",
      "brightnessMethod": "auto",
      "brightnessMethods": ["auto", "monitor", "windows"],
      "brightnessIgnored": true,
      "windowsFloor": 50,
      "windowsError": null,
      "colorMode": "hdr",
      "hdrSupported": true,
      "sdrWhiteNits": 200,
      "bitsPerColor": 10,
      "dimmingWay": "sdrWhite",
      "dimmingConfirmed": null,
      "hdrHeldBy": null,
      "hdrError": null,
      "contrast": 70,
      "canTurnOff": true,
      "on": true,
      "error": null,
      "errorDetail": null,
      "verified": "not_confirmed",
      "verifyDetail": "brightness reads 80, not 30."
    }
  ]
}
```

- Monitors are listed main screen first, then left to right.
- `id` stays the same for a monitor on the same port across restarts (a hash of Windows' device path).
- `brightness` and `contrast` are percent (0–100), whatever scale the monitor uses; `null` when the monitor doesn't
  offer the setting.
- `noDdcReason` (only when `ddc` is false) starts with `built_in`, `virtual`, `no_handle` or `no_reply`.
- `on` is `null` when the monitor doesn't report its power state.
- `error` is `"no_reply"` while the last change was refused by the monitor (after 3 tries); the next accepted change
  clears it. `errorDetail` is Windows' reason in words when it gave one, e.g.
  `"Windows error 0xC0262582: the graphics driver couldn't send it to the monitor"`.
- Changes are shown at once and written to the monitor in the background, one at a time with 50 ms between writes.
  While a slider is dragged, only the latest value is written next. A write the monitor refuses is tried 3 times;
  250 ms later the monitor is asked for the value, and a value it didn't take is written once more and checked again.
- `verified` is `"confirmed"` once the monitor reported the last written values back, `"not_confirmed"` (with
  `verifyDetail`) when it didn't, and `null` before any change and while a new change waits to be read back (an
  earlier `"confirmed"` says nothing about a new value). After `"not_confirmed"`, `brightness`/`contrast` are what the
  monitor reports, not what was asked. Windows dimming isn't read back from the monitor: a brightness change through
  it sets `verified` to `null`.
- **Brightness has two ways of working** (`brightnessVia`):
  - `"monitor"`: the monitor's own brightness over DDC/CI. `brightness` is what the monitor reports.
  - `"windows"`: Windows dimming, a darker colour table on the graphics card for that screen. It works on any real
    screen, but only darkens (100 % = the screen's own brightness), and Windows refuses tables that are too dark:
    `windowsFloor` is the lowest percent this PC's Windows accepted for that screen (`null` until a limit was
    found). `brightness` is the dimming level. `windowsError` is `"gamma_unreadable"` or `"gamma_refused"` when
    dimming failed, else `null`.
  - **Windows dimming follows Windows HDR** (`dimmingWay`): `"colorTable"` while HDR is off (the colour table
    above), `"sdrWhite"` while HDR is on, because Windows ignores colour tables in HDR. Then it lowers Windows' "SDR
    content brightness" (Settings › Display › HDR): 100 % is the value you had set (`sdrWhiteNits` while not dimmed),
    lower percents scale it down to Windows' lowest, 80 nits (`windowsFloor` shows where that is). Every change is
    read back; `windowsError` is `"sdr_white_refused"` (Windows didn't take it), `"sdr_white_lowest"` (asked for
    darker than 80 nits) or `"sdr_white_unreadable"` (Windows didn't report it back), and also `"gamma_unavailable"`
    when a screen has no colour table. The colour mode is checked every 3 s: when HDR is switched on or off, the same
    level moves to the other way, and the original SDR content brightness is put back exactly when dimming ends (also
    if HDR was off by then: it's put back the next time HDR is on).
  - `dimmingConfirmed`: what you answered to "Did the PC's screen get darker?" for this screen and way (`true`,
    `false`, or `null` before any answer). The PC reads every change back from Windows, but only you can see the
    screen; `display.confirmDimming` records it.
  - `colorMode` is `"sdr"`, `"wcg"` (wide colour without HDR) or `"hdr"`; `hdrSupported` whether the screen can do
    HDR; `bitsPerColor` the bit depth Windows sends to it. All `null` when Windows doesn't say.
  - `hdrHeldBy` lists who switched Windows HDR off on this screen: `"stream"` (a phone streams with `sdr=1`) and/or
    `"privacy"`; `null` when nobody did. It comes back on when the last one lets go (a stream: 10 s after it ended),
    at the next start after a crash, and with the emergency hotkey. HDR that was already off is never switched on.
    `hdrError` is `"hdr_off_refused"`, `"hdr_on_refused"` or `"hdr_on_waiting"` (retried every 3 s), else `null`.
- `gammaRange` is Windows' limit on colour-table dimming: `"default"` (about half way down at most), `"full"`
  (`GdiIcmGammaRange` = 256) or `null` (not a Windows PC). `gammaRangeRestart` is `true` when it was changed since
  Windows started (it counts after a restart).
- Windows dimming is put back after **60 s without any phone connected** (a short drop doesn't flash the screen).
  - `null`: no brightness control (e.g. a virtual screen).
- `brightnessMethod` is the choice for that monitor, `brightnessMethods` the choices it offers (`"auto"` always,
  `"monitor"` with DDC/CI brightness, `"windows"` where Windows can dim it). `"auto"` uses the monitor's own control
  and switches to Windows dimming after the monitor ignored or refused brightness twice in a row; then
  `brightnessIgnored` is `true`. `display.refresh` gives the monitor's own control another try.
- Windows dimming is put back to normal when PocketPC closes, and applied again when it starts. After a crash or in
  safe mode it's reset instead, and the emergency hotkey and "dark screens come back" also undo it. When Windows or
  a driver resets the colour table (e.g. after a display change), the dimming is applied again; when another program
  (Night light, f.lux, a colour tool) sets its own table, PocketPC leaves it alone.
- `locked` is `"privacy"` while privacy mode is on (phone changes are refused with `privacy_on`), else `null`.

#### The `privacy` section

```json
{
  "on": true,
  "since": "2026-12-03T23:10:04+01:00",
  "startedBy": "Pixel",
  "coverSupported": true,
  "exitHotkey": "Ctrl+Alt+Shift+P",
  "monitors": [
    {
      "id": "m1a2b3c4d5e",
      "name": "Example Monitor",
      "choice": "auto",
      "method": "cover",
      "available": ["auto", "cover"],
      "dropsWhenOff": false,
      "problem": null
    }
  ],
  "notRestored": []
}
```

- `method` is what privacy mode uses (while on) or would use (while off) on that monitor:
  - `off`: the monitor's own standby over DDC/CI
  - `dim`: brightness and contrast 0 over DDC/CI
  - `cover`: a black window that screen capture doesn't see
  - `dimCover`: both
  - `none`: nothing can hide it
- `choice` is what you picked (`auto` unless changed). `auto` picks:
  - `off` for monitors that can do it, except DisplayPort ones and ones known to disconnect in standby
  - otherwise `dimCover`, `dim`, `cover` or `none`, the first one the monitor supports
- `problem`:
  - `dropped_when_off`: it disconnected right after standby, so it's dimmed and covered from now on
  - `cover_failed`
  - `cannot_hide`
  - `gone`: privacy mode changed it, and it's not connected now
- `notRestored` lists monitors that were changed over DDC/CI, and sound outputs that were muted, but weren't
  connected when privacy mode was turned off.
- Sound (step 4): `soundAvailable` (the PC can mute the room), `muteSound` (privacy mode mutes the room; default
  `true`), `soundHeld` (it's doing so now), `soundProblem` (`"sound_failed"` when muting failed, else `null`).
- RGB lighting (step 9):
  - `lightsApps`: the lighting apps installed on the PC that PocketPC can switch off (`"SteelSeries GG"`,
    `"Logitech G HUB"`); empty when none
  - `lightsOff`: privacy mode switches the lighting off too (default `false`)
  - `lightsHeld`: it's doing so now
  - `lightsFailed`: while held, the apps that didn't switch off at the last try (GG not running, G HUB not allowing
    apps to control the lighting); empty otherwise. Tried again every 5 s, and the section is republished when this
    changes.

#### The `sound` section

```json
{
  "main": "{0.0.0.00000000}.{aaaa…}",
  "outputs": [
    {
      "id": "{0.0.0.00000000}.{aaaa…}",
      "name": "4 - Example Monitor (AMD High Definition Audio Device)",
      "kind": "physical",
      "room": true,
      "roomAuto": true,
      "isDefault": false,
      "volume": 40,
      "muted": false
    },
    { "id": "…", "name": "SteelSeries Sonar - Gaming", "kind": "sonar", "room": false, "roomAuto": true, "isDefault": true, "volume": 100, "muted": false }
  ],
  "playOn": { "via": "sonar", "output": "{0.0.0.00000000}.{aaaa…}" },
  "apps": [ { "id": "p4242", "name": "Spotify", "volume": 80, "muted": false, "playing": true } ],
  "cap": { "enabled": true, "max": 40, "min": 5 },
  "held": false,
  "sonar": {
    "mode": "streamer",
    "output": "{0.0.0.00000000}.{aaaa…}",
    "channels": [ { "id": "game", "volume": 50, "muted": false, "streamVolume": 70, "streamMuted": true } ]
  },
  "sonarProblem": null,
  "media": { "app": "Spotify", "title": "…", "artist": "…", "playing": true, "canPrevious": true, "canNext": true }
}
```

- `kind`: `physical` (a real device: speakers, headphones, the monitor's HDMI audio, S/PDIF, Bluetooth), `virtual`
  (Voicemeeter, VB-Cable…) or `sonar` (one of Sonar's devices).
- `room`: whether the room hears it (`roomAuto`: that's the automatic guess, physical = room). The cap and privacy
  mode's mute apply to room outputs.
- `main`: the output whose volume you hear: the real device Sonar plays on when Sonar runs, else Windows' default.
  `"main"` works as an output id in commands.
- `playOn`: where the sound goes: Sonar's output (`via: "sonar"`) or Windows' default (`via: "windows"`).
- `apps`: one entry per program (all its sessions on every output), `system` for Windows' system sounds; playing first.
- `held`: privacy mode keeps the room muted.
- `sonar` is `null` when Sonar isn't running, or before it's read: it's read every 2 s, only while a phone has the
  Remote tab open. `streamVolume`/`streamMuted` (the stream mix) only exist in Streamer mode.
- `sonarProblem`: `"needs_update"` when Sonar answered but a route is gone (a GG update changed it).
- `media` is `null` when nothing is playing or paused.

#### The `power` section

```json
{
  "keepAwake": { "on": true, "until": "2026-12-03T23:30:00+01:00" },
  "pending": { "action": "shutdown", "at": "2026-12-03T22:10:08.12+01:00", "seconds": 10, "secondsLeft": 8, "by": "Pixel" },
  "lastError": null,
  "countdownSeconds": 10,
  "nightLight": false,
  "doNotDisturb": false
}
```

- `keepAwake.until`: when keep awake switches itself off (PC time, with its UTC offset); `null` means until switched
  off. Keep awake survives PocketPC restarts; a timer that ran out while PocketPC was closed isn't resumed.
- `pending` is `null` when nothing counts down. `secondsLeft` is as of the moment the section was sent: count down
  locally from it (the section isn't re-sent every second).
- `lastError`: the action Windows refused last (`"sleep"`…), cleared by the next action.
- `countdownSeconds`: the countdown used when `power.action` has no `seconds`.
- `nightLight` / `doNotDisturb`: `null` when this Windows doesn't have it (or stores it in an unknown layout). Read
  again whenever a phone opens the Remote tab, since both can be changed at the PC.

#### The `presets` section

```json
{
  "presets": [
    { "id": "away", "settings": { "privacy": true, "cap": true, "capMax": 20, "keepAwake": true }, "isDefault": true },
    { "id": "night", "settings": { "brightness": 30, "cap": true, "capMax": 30, "nightLight": true }, "isDefault": true },
    { "id": "normal", "settings": { "privacy": false, "cap": false, "keepAwake": false, "nightLight": false }, "isDefault": true }
  ],
  "schedules": [
    { "id": "night", "preset": "night", "time": "23:00", "days": [0, 1, 2, 3, 4, 5, 6], "enabled": true, "next": "2026-12-03T23:00:00+01:00" },
    { "id": "morning", "preset": "normal", "time": "08:00", "days": [0, 1, 2, 3, 4, 5, 6], "enabled": false, "next": null }
  ],
  "last": { "preset": "night", "at": "2026-12-02T23:00:00.4+01:00", "by": "schedule 23:00, Night preset", "skipped": ["brightness: no_ddc"] },
  "applying": null,
  "maxSchedules": 20
}
```

- `time` and `days` are in the PC's time zone; `days`: 0 = Sunday … 6 = Saturday. `next` is when it runs next
  (`null` while switched off or with no days).
- A schedule that comes due while the PC is asleep is skipped (and logged), not run when the PC wakes. Schedules are
  planned again when Windows' clock or time zone changes, and when the PC wakes up.
- `last.by` is who applied it: `"Pixel, Away preset"`, `"Pixel, auto-Away"`, `"schedule 23:00, Night preset"` or
  `"PC (tray), Normal preset"`. Privacy mode shows the same name as who turned it on.
- `applying` is the preset being applied right now, else `null`.

#### The `status` section

```json
{
  "watching": true,
  "cpu": 12.3,
  "ramUsedMb": 8192,
  "ramTotalMb": 32768,
  "gpu": 45.7,
  "gpuMemoryUsedMb": 2048,
  "gpuTemp": 61.0,
  "cpuTemp": 55.5,
  "cpuTempSource": "LibreHardwareMonitor",
  "obs": { "state": "connected", "streaming": true, "recording": false },
  "streamPilot": true,
  "peekAllowed": false,
  "sampleSeconds": 2
}
```

- Measured every `sampleSeconds` while at least one phone has the live connection open (`watching`). With none, the
  PC measures nothing and every number is `null`. The first reading after a phone arrives may lack `cpu` and `gpu`
  (they need two readings).
- Any number can be `null` when this PC can't tell: `gpu`, `gpuMemoryUsedMb` and `gpuTemp` come from Windows and the
  graphics driver; `cpuTemp` only from LibreHardwareMonitor or HWiNFO (shared memory) running on the PC, named in
  `cpuTempSource`.
- `obs` is `null` on a PC without OBS support. `state`: `connected`, `connecting`, `not_running`, `disabled` (OBS's
  WebSocket server is off), `no_password` (OBS asks for a password that isn't in its settings), `auth_failed` (the
  saved password was refused) or `stopped` (no phone watching). OBS stays connected for 30 s after the last phone
  leaves, in case it comes right back.
- `streamPilot`: whether StreamPilot is running (found by its process name, `StreamPilot.exe`).

#### The `access` section

```json
{
  "tailscale": "running",
  "address": "100.101.102.103",
  "name": "gaming-pc.tail1234.ts.net",
  "keyExpiry": "2027-05-30T10:00:00+00:00",
  "keyExpiryDays": 177,
  "addresses": ["192.168.1.20", "100.101.102.103"],
  "port": 47880,
  "checkedAt": "2026-12-03T21:00:00+01:00",
  "exposure": {
    "verdict": "closed",
    "router": "upnp",
    "routerError": null,
    "publicAddress": "203.0.113.7",
    "sharedPublicAddress": false,
    "mappings": [],
    "otherMappings": 1,
    "sunshineUpnp": false,
    "checkPorts": [47880, 47984, 47989, 47990, 48010],
    "checkedAt": "2026-12-03T21:00:03+01:00"
  }
}
```

- `tailscale`: `null` until the PC first asked, then `running`, `starting`, `stopped` (switched off in Tailscale's
  menu), `needs_login` (signed out, or the key expired), `needs_approval` (waiting in the Tailscale admin console),
  `other_user` (another Windows user's Tailscale), `not_running` (installed, but its service doesn't answer),
  `not_installed` or `unknown`.
- `address` / `name`: the PC's Tailscale IPv4 address and MagicDNS name. `keyExpiry` / `keyExpiryDays`: `null` when
  key expiry is off for the PC.
- `addresses`: every address phones can use, home network first. The phone adds the ones it doesn't know (home-network
  and Tailscale IPv4 only) to its saved list, so installing Tailscale later or a new home address needs no new pairing.
- The PC asks Tailscale (its command-line tool) when PocketPC starts, when a phone opens the Remote tab, on
  `access.check`, and 3 s after the PC's addresses change while a phone watches. Nothing is polled. Only the PC's own
  state, address, name and key expiry are taken from Tailscale's answer: never the account name or other devices.
- `exposure`: whether anything at home is open to the internet for this PC. Right after Tailscale, the PC asks the
  home router over UPnP (an SSDP search on the home network, then the router's `WANIPConnection` service; read-only,
  nothing outside the home network is contacted) which ports it forwards, and reads Sunshine's `upnp` setting.
  - `verdict`: `closed` (nothing forwarded to this PC and Sunshine's UPnP off), `open` (a forwarded port reaches this
    PC, or Sunshine's UPnP is on), `unknown` (couldn't ask), `checking` (not asked yet).
  - `router`: `upnp` (it answered and listed its forwards), `none` (no router takes UPnP: no program can open a port
    by itself), `error` (`routerError` says why).
  - `mappings`: forwards that reach this PC (`protocol`, `externalPort`, `internalPort`, `description`, `enabled`).
    Other devices' forwards are only counted (`otherMappings`).
  - `publicAddress`: the router's internet address, if it says; `sharedPublicAddress` is true when that's itself a
    private or carrier-grade NAT address (then nothing from the internet reaches home at all).
  - `checkPorts`: the TCP ports the phone tries at `publicAddress` in its **check from outside** (on mobile data):
    PocketPC's, then Sunshine's HTTPS, HTTP, web UI and RTSP ports. The phone only connects and closes; every port
    must be refused or unanswered.
  - `PocketPC.exe --test-exposure [file]` writes the same check to `%TEMP%\pocketpc-exposure.json`.

#### The `input` section

```json
{
  "phoneInput": true,
  "overlayAllowed": true,
  "localInputWins": true,
  "localActive": false,
  "localPauseSeconds": 3,
  "idleReleaseSeconds": 5,
  "displayAutoRestoreMinutes": 60,
  "autoRestoreAt": null,
  "safeMode": false,
  "safeModeReason": null,
  "notice": null,
  "noticeId": null,
  "emergencyHotkey": "Ctrl+Alt+Shift+P",
  "hotkeyRegistered": true,
  "settingsFolder": "C:\\Users\\you\\AppData\\Local\\PocketPC",
  "resetSupported": true,
  "streaming": 1,
  "overlayInUse": 0,
  "touchpadOpen": 0,
  "touchpadSupported": true,
  "riskyNeedsPasskey": true,
  "elevated": false,
  "adminMode": false,
  "adminModeSupported": true,
  "gamepadDriver": "installed",
  "pending": [{"id": "a1b2c3d4", "what": "phone input on", "by": "Pixel", "seconds": 12}]
}
```

- `phoneInput`: whether phones may send mouse, keyboard, touch and controller input while streaming. `false` after
  the emergency stop, in safe mode, or when switched off. The phone pauses its input while it's `false`.
- `overlayAllowed`: whether the phone may show its on-screen controller. `false` after a crash while it was in use.
- `localActive`: someone is using the PC's own mouse or keyboard right now (`localInputWins` on). The phone pauses
  its input and lets go of everything it holds until this is `false` again (`localPauseSeconds` after the last real
  input).
- `idleReleaseSeconds`: the phone lets go of held input after this long without a touch. The PC does the same 2 s
  later if nothing more arrives.
- `displayAutoRestoreMinutes`: dark screens come back this long after the last phone left (0 = never).
  `autoRestoreAt` is when that will happen, while it's armed.
- `notice` / `noticeId`: why something is off (an emergency stop, a crash, safe mode, a change not kept). The phone
  shows each `noticeId` once. Any change made with `input.set` clears it.
- `streaming` / `overlayInUse`: how many phones stream right now, and how many of them show the on-screen controller
  (from the live connection's `stream`/`overlay` query). A streaming phone that disconnects makes the PC let go of
  what it held.
- `pending`: changes waiting to be kept, with the seconds left when the section was sent. The PC counts; the phone
  only shows it.
- `touchpadOpen` / `touchpadSupported`: how many touchpads are connected ([Touchpad](#touchpad)), and whether this PC
  offers one.
- `riskyNeedsPasskey`: risky actions ask for a fresh passkey unlock (on by default). Switching it off with `input.set`
  is itself risky.
- `elevated`: PocketPC runs as administrator right now. `adminMode`: it's set to run as administrator (off by default).
  `adminModeBlocked`: why it can't be switched on (PocketPC.exe is in a folder normal programs can change), else `null`.
  Windows doesn't let a normal program send input into a window that runs as administrator, so without it the
  touchpad reports `admin_window` for those.
- `gamepadDriver`: `installed`, `missing` or `unknown`: the virtual gamepad driver (ViGEmBus) Sunshine needs for the
  phone's on-screen controller to act as a gamepad. Without it, the phone offers the on-screen controller's mouse mode.

Commands for this section:

| Action | Args | Notes |
|---|---|---|
| `input.set` | any of `phoneInput`, `overlayAllowed`, `localInputWins`, `riskyNeedsPasskey` (bool), `displayAutoRestoreMinutes` (int) | Riskier changes return `{"confirmId","what","seconds"}`: "Keep these settings?" |
| `input.adminMode` | `{"enabled": bool}` | On: `{"restart":true,"pcMustApprove":true}`: PocketPC restarts as administrator once someone at the PC says yes to Windows' prompt. Off: takes effect at the next start. Turning it on asks for a fresh unlock, and is refused with `409 admin_mode_unsafe_location` (and `detail`) while PocketPC.exe is in a folder normal programs can change |

The emergency stop (Ctrl+Alt+Shift+P, or the tray) has no command: it can only be done at the PC. It's logged as
`PC (hotkey) | - | emergency.stop | 1 stream ended; privacy mode off; …`.

### Live connection

`GET /v1/remote/live` stays open while the Remote tab is on screen. The phone closes it when the tab leaves the screen.

| Event | Data |
|---|---|
| `snapshot` (always first) | `{"remoteApi":1,"sections":{…}}` |
| `state` (one per change) | `{"section":"sound","value":{…}}`. `value` is `null` when the section went away. |
| `bye` (just before the PC closes it) | `{"reason":"revoked" \| "remote_not_allowed" \| "shutting_down" \| "session_expired" \| "locked"}` |

The stream screen opens its own live connection with `?stream=1` (and `&overlay=1` when the on-screen controller is
shown, `&sdr=1` when the stream is SDR and Clean SDR is on), only to follow the `input`, `textFocus` and
`foregroundApp` sections. With `sdr=1` the PC switches Windows HDR off on every screen that has it on (see `hdrHeldBy`)
while the connection is open, and back on 10 s after the last such connection ends. It opens the phone's keyboard when
`textFocus.editable` changes to `true` (not from the snapshot, so reconnecting doesn't pop it up), and closes it again
on `false` only if it opened it that way. When `foregroundApp.app` changes (the snapshot counts: the game may already
be running), the game controls follow what was remembered for that program on the phone; a program with nothing
remembered leaves them as they are. That's how the PC knows a phone streams, and lets go of what it held when
the connection ends. It's logged as `remote.live (streaming)`, `remote.live (streaming, on-screen controller)`, with `, SDR` added for
`sdr=1`.

- If nothing changed for 20 s, the PC sends a keep-alive comment line (`: ping`). The phone gives up after 65 s of
  silence and reconnects.
- If a section changes many times while the connection is busy (a slider being dragged), only the latest value is
  sent.
- Sections are pushed when they change; the phone never asks again. (On the PC, `status` is measured only while a
  phone has the Remote tab open, and `textFocus` and `foregroundApp` only while one streams.)

## Passkey and sessions

The phone's passkey is a P-256 key in its Android Keystore, one per PC, usable only for 30 s after the person unlocks
with their fingerprint, face or screen lock. The PC keeps the public key; nothing secret is stored on the PC.

| Request | Body | Answer |
|---|---|---|
| `GET /v1/auth/status` | | `{"registered":bool,"sessionValid":bool,"riskyNeedsPasskey":bool,"idleTimeoutSeconds":600}` (not logged: the phone uses it to keep its session alive and to measure the delay) |
| `POST /v1/auth/challenge` | | `{"challenge":"…","expiresInSeconds":120}`: one use, this phone only |
| `POST /v1/auth/register` | `{"publicKey":"<SPKI, base64>","challenge":"…","signature":"<base64>"}` | `{"token":"…","expiresAt":"…","idleTimeoutSeconds":600}`. Once per phone: `409 passkey_already_registered` after that |
| `POST /v1/auth/unlock` | `{"challenge":"…","signature":"<base64>"}` | The same session answer. `409 passkey_not_registered` before registering |
| `POST /v1/auth/lock` | | `204`: the app locked; every session of this phone ends and its live connections and touchpad close (`bye: locked`) |

- The phone signs the UTF-8 text `pocketpc-session-v1\n{purpose}\n{deviceId}\n{challenge}` (`purpose` is `register`
  or `unlock`, `deviceId` the id the PC gave at pairing) with SHA256withECDSA (DER, or raw `r|s`).
- A session ends after **10 minutes without a request**, after **12 hours** in any case, when the app locks, when
  the phone is revoked, and when its passkey is reset on the PC (tray → **Phone control → Reset a phone's passkey**:
  the only way to reset it; the phone alone can't).
- Every `/v1/remote/*` request and `/v1/sunshine/pair` need `X-PocketPC-Session: <token>`. Without one: `401
  session_required`; an ended one: `401 session_expired`; no passkey yet: `401 passkey_not_registered`. Refusals are in
  the command log.
- **Risky actions** (when `riskyNeedsPasskey` is on): `power.action` shutdown/restart/sleep, `status.peek`, the
  touchpad, `input.set` switching phone input or the on-screen controller on or a protection off,
  `input.adminMode` on, `settings.restore`, and `settings.reset` with `forgetPairing`. They need an unlock in the last
  **2 minutes**, else `403 fresh_unlock_required` with `detail` saying what ("shut down the PC", "restoring a settings
  backup"); the phone asks for the passkey and sends the request again. The ways out (emergency stop, resets that keep
  pairing, privacy off) never ask.
- **A phone's restore never weakens a protection.** `riskyNeedsPasskey`, `runAsAdmin`, `localInputWins` and
  `peekAllowed` keep their current value when the backup has a weaker one (passkey off, administrator on, your own
  input no longer winning, Peek on); the rest of the backup is restored, and the PC's start notice lists what was kept.
  The tray's restore, at the PC, restores everything.
- **Refused requests** (not paired, revoked, no session, too many connections) are written to `refused.log`, not the
  command log, at most one line per address, device and reason every 10 s (then a count) and 20 lines per 10 s in all,
  so a flood can't push real commands out of `commands.log`.

## Touchpad

`GET /v1/remote/input` with the session header opens a WebSocket. It's a risky action (fresh unlock). Messages are JSON
text frames, `t` is the type. Coordinates are the PC's pixels; wheel units are 120 per notch.

Phone → PC:

| `t` | Fields | Meaning |
|---|---|---|
| `hello` | `debug` (bool) | Optional, first: ask for a `trace` of each event |
| `move` | `dx`, `dy` | Move the pointer (merged on the phone, at most every 8 ms; 24 ms on mobile data) |
| `abs` | `x`, `y` (0..1) | Absolute mode: put the pointer there on the main screen |
| `click` | `b` (`left`/`right`/`middle`), `n` (1–3) | Press and let go `n` times (2 = double click) |
| `button` | `b`, `down` | Hold or let go (drag, the Hold toggle, the Left/Right buttons) |
| `scroll` | `v`, `h` | Positive `v` scrolls up, positive `h` right |
| `nudge` | `dx`, `dy` (±50) | Exactly that many pixels, whatever Windows' pointer speed |
| `char` | `c` (one character) | The key for it on the PC's keyboard layout, for a letter typed with a modifier on. Logged without the letter |
| `key` | `k`: `enter`, `esc`, `tab`, `alt+tab`, `win`, `ctrl+c`, `ctrl+shift+esc`, `f5`, … | A key or shortcut. `ctrl+alt+del` is refused (`error: ctrl_alt_del`): Windows only takes it from the real keyboard |
| `text` | `s` (≤ 400 characters) | Types text (Unicode, whatever the PC's keyboard layout). Logged by length only |
| `release` | | Let go of everything |
| `ping` | `i` | Every 500 ms (1 s on mobile data); answered with `pong` |

`scroll`, `click`, `button`, `key` and `char` may carry `m` (a list: `ctrl`, `shift`, `alt`, `win`): held on the PC just around
that event, or for the whole drag. With `keep: true` they stay down 1.2 s longer for the next event (a locked modifier).

Each message may carry `i` (a number) in debug mode, echoed in its `trace`.

PC → phone:

| `t` | Fields | Meaning |
|---|---|---|
| `hello` | `v`, `screen {w,h}`, `elevated`, `features` | First message. `features` lists what this PC knows beyond the first version (`modifiers`, `char`, `nudge`, `app`) |
| `app` | `app`, `name` | The program in front: its process name and its own name, or both null. Never a window title |
| `status` | `state` (`ok`/`blocked`), `reason`, `window`, `elevated`, `injected` | Sent at the start and whenever it changes |
| `pong` | `i`, `state`, `reason`, `injected` | Answer to `ping` |
| `trace` | `i`, `type`, `rx`, `done` (PC clock, ms), `result`, `window` | Debug mode only |
| `error` | `error`, `detail` | One message refused (`ctrl_alt_del`, `unknown_key`, `unknown_type`, `invalid`) |
| `released` | `what`, `why` (`quiet`, `asked`) | The PC let go of held buttons/keys by itself |
| `bye` | `reason` (`session_expired`) | Just before the PC closes (the app locked, the session ran out, the passkey was reset) |

`reason` when blocked: `admin_window` (the window under the pointer or in front runs as administrator; `window` names
it), `secure_desktop` (UAC prompt, lock screen, Ctrl+Alt+Del screen: no program can send input there),
`local_input` (someone uses the PC's own mouse or keyboard, which always wins), `phone_input_off` (emergency stop or
switched off), `safe_mode`.

Nothing stays pressed: the PC lets go of everything this connection holds when it ends (even a dropped one), after
2 s without a message while something is held, when input becomes blocked, and on the emergency stop. Opening and
closing are logged (`input.touchpad opened` / `closed (why): 12 clicks, 3 keys, 40 characters…`).

## Errors

Errors are `{"error":"code"}`, sometimes with `"detail"`.

| HTTP | `error` | Meaning |
|---|---|---|
| 403 | `not_paired` | The phone isn't paired (or was revoked). Pair again. |
| 403 | `remote_not_allowed` | Paired, but **Allow Remote control** is off for this phone on the PC. Streaming still works. |
| 404 | `unknown_action` | This PC doesn't have that command (older PocketPC on the PC). |
| 404 | none (empty body) | The PC's PocketPC has no Remote API at all: update it. |
| 400 | `invalid_action` | The action name isn't valid. |
| 400 | `invalid_args` | An argument is missing or out of range. `detail` names it. |
| 429 | `rate_limited` | More than 40 commands at once or 20 per second, sustained (Peek: more than one per second). |
| 500 | `internal_error` | The command failed on the PC. Details go to `companion.log`, never to the phone. |
| 401 | `session_required` | No `X-PocketPC-Session` header: unlock with the passkey first. |
| 401 | `session_expired` | The session ended (idle 10 min, 12 h, app locked, passkey reset). Unlock again. |
| 401 | `passkey_not_registered` | This phone has no passkey on this PC yet (or it was reset): register one. |
| 401 | `bad_signature` / `invalid_challenge` / `invalid_key` | The unlock or registration didn't verify (or the challenge was used, expired, or another phone's). |
| 403 | `fresh_unlock_required` | A risky action: unlock with the passkey again (within 2 min). `detail` says what the action is. |
| 409 | `passkey_already_registered` | Register called when this phone already has a passkey here. Reset it on the PC first. |
| 409 | `passkey_not_registered` | Unlock called before registering. |
| 501 | `not_supported` | This PC has no touchpad. |

## Security rules

- **Revoking** a phone on the PC:
  - blocks its very next request (`403 not_paired`)
  - closes its live connection at once (`bye: revoked`)
- **Allow Remote control** off:
  - blocks the Remote API only (`403 remote_not_allowed`), not streaming
  - closes the live connection (`bye: remote_not_allowed`)
- **Command log:** every command, plus every refused Remote request, is written to
  `%LOCALAPPDATA%\PocketPC\commands.log`:
  ```
  2026-12-03 14:02:11 +01:00 | Pixel [3f9a1c2b] | 192.168.1.20 | sound.setVolume {"value":30} | ok | 12 ms
  2026-12-03 14:05:40 +01:00 | unpaired phone | 192.168.1.77 | POST /v1/remote/command | refused: not_paired
  ```
  - The log rotates at 1 MB and keeps 5 files.
  - Open it from the tray (**Command log…**) or from the PocketPC window.
  - Arguments are logged; phones never send secrets.
  - A flood of rate-limited commands is logged once per 10 s.
  - Opening and closing the live connection is logged too (`remote.live`).
- Phones never send or receive passwords. The OBS password (step 7) is read from OBS's own file on the PC when
  needed and never leaves the PC.
