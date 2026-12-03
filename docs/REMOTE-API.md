# Remote API (phone ↔ PC companion)

The phone's **Remote** tab talks to the PocketPC companion on the PC over the same connection as pairing
(see [PAIRING.md](PAIRING.md)):
- HTTPS on TCP 47880, mutual TLS
- the PC is pinned by its certificate fingerprint
- the phone presents its Keystore certificate
- only home-network and Tailscale addresses are allowed

Every request below needs a **paired** phone whose **Allow Remote control** switch is on (in the PocketPC window on
the PC). JSON is camelCase.

## Endpoints

| Request | Answer |
|---|---|
| `GET /v1/remote/state` | `{"remoteApi":1,"sections":{…}}`: every section the PC offers right now |
| `POST /v1/remote/command` with `{"action":"…","args":{…}}` | `{"ok":true,"result":{…}}`, or an error (below) |
| `GET /v1/remote/live` | A live connection (Server-Sent Events, `text/event-stream`), below |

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
| `status` | 7 | CPU, RAM, GPU, temperatures, OBS live. Only gathered while a phone has the Remote tab open. |

### Commands

Actions are dotted lowerCamel names (`display.setBrightness`). Arguments are a JSON object. Each step adds its
actions; this document lists them as they arrive.

| Action | Args | Result | Since |
|---|---|---|---|
| `ping` | none | `{"pong":true}` | step 1 |
| `display.setBrightness` | `{"monitor":"m1a2b3c4d5e" \| "all","value":0-100}` | none | step 2 |
| `display.setContrast` | `{"monitor":"…" \| "all","value":0-100}` | none | step 2 |
| `display.setPower` | `{"monitor":"…" \| "all","on":true \| false}` | none | step 2 |
| `display.refresh` | none | none (finds the monitors again; the new list arrives as a `display` update) | step 2 |

| `privacy.set` | `{"on":true \| false}` | none | step 3 |
| `privacy.setMethod` | `{"monitor":"…","method":"auto" \| "off" \| "dim" \| "cover" \| "dimCover"}` | none | step 3 |

`"all"` changes every monitor that can do it and skips the others; it fails only if none can.
`display.*` errors: `unknown_monitor` (404), `no_ddc` (409, the monitor doesn't answer DDC/CI), `not_supported`
(409, it answers but doesn't offer that setting) and `privacy_on` (409, privacy mode is on: screen settings wait
until it's off, so it can restore them exactly).
`privacy.setMethod` errors: `unknown_monitor` (404), `not_supported` (409, the method isn't in the monitor's
`available` list) and `invalid_args` (unknown method name). While privacy mode is on, the monitor switches to the new
method at once.

#### The `display` section

```json
{
  "scanning": false,
  "monitors": [
    {
      "id": "m1a2b3c4d5e",
      "name": "MSI MAG 242F",
      "primary": true,
      "connection": "HDMI",
      "ddc": false,
      "noDdcReason": "no_handle (Windows error 0xC0262582)",
      "brightness": null,
      "contrast": null,
      "canTurnOff": false,
      "on": null,
      "error": null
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
- `error` is `"no_reply"` while the last change was refused by the monitor; the next accepted change clears it.
- Changes are shown at once and written to the monitor in the background, one at a time with 50 ms between writes.
  While a slider is dragged, only the latest value is written next.
- `locked` is `"privacy"` while privacy mode is on (phone changes are refused with `privacy_on`), else `null`.

#### The `privacy` section

```json
{
  "on": true,
  "since": "2026-12-03T23:10:04+01:00",
  "startedBy": "Redmi Note 14",
  "coverSupported": true,
  "exitHotkey": "Ctrl+Alt+Shift+P",
  "monitors": [
    {
      "id": "m1a2b3c4d5e",
      "name": "MSI MAG 242F",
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
- `notRestored` lists monitors that were changed over DDC/CI but weren't connected when privacy mode was turned off.

### Live connection

`GET /v1/remote/live` stays open while the Remote tab is on screen. The phone closes it when the tab leaves the screen.

| Event | Data |
|---|---|
| `snapshot` (always first) | `{"remoteApi":1,"sections":{…}}` |
| `state` (one per change) | `{"section":"sound","value":{…}}`. `value` is `null` when the section went away. |
| `bye` (just before the PC closes it) | `{"reason":"revoked" \| "remote_not_allowed" \| "shutting_down"}` |

- If nothing changed for 20 s, the PC sends a keep-alive comment line (`: ping`). The phone gives up after 65 s of
  silence and reconnects.
- If a section changes many times while the connection is busy (a slider being dragged), only the latest value is
  sent.
- Sections are pushed when they change. Nothing is polled.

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
| 429 | `rate_limited` | More than 40 commands at once or 20 per second, sustained. |
| 500 | `internal_error` | The command failed on the PC. Details go to `companion.log`, never to the phone. |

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
  2026-12-03 14:02:11 +01:00 | Redmi Note 14 [3f9a1c2b] | 192.168.1.20 | sound.setVolume {"value":30} | ok | 12 ms
  2026-12-03 14:05:40 +01:00 | unpaired phone | 192.168.1.77 | POST /v1/remote/command | refused: not_paired
  ```
  - The log rotates at 1 MB and keeps 5 files.
  - Open it from the tray (**Command log…**) or from the PocketPC window.
  - Arguments are logged; phones never send secrets.
  - A flood of rate-limited commands is logged once per 10 s.
  - Opening and closing the live connection is logged too (`remote.live`).
- Phones never send or receive passwords. The OBS password (step 7) is read from OBS's own file on the PC when
  needed and never leaves the PC.
