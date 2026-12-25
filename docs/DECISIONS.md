# Design decisions

Why PocketPC works the way it does. Most are defaults that can be changed.

1. **Phone app = fork of Moonlight for Android v12.2 (GPL-3.0).** This reuses its proven streaming engine, which makes the phone app GPL-3.0 as well. New phone code is Java, to match Moonlight's code. See [android/UPSTREAM.md](../android/UPSTREAM.md).
2. **Sunshine isn't forked; the companion controls it** through Sunshine's local admin API. On a fresh Sunshine install, the companion creates a strong random admin login and keeps it encrypted.
3. **Companion port: TCP 47880.** Home network and Tailscale addresses only.
4. **Pairing code:** 12 characters (60 bits), shown as `XXXX-XXXX-XXXX`. Valid for 5 minutes and up to 5 wrong attempts.
5. **One-tap streaming pairing** finds the phone's Sunshine request by the phone's IP address. If something fails halfway, pairing again replaces the old entry.
6. **Revoking on Sunshine versions older than 2026.9** can't end just one phone's stream. In that case it closes the running game for everyone.
7. **App id `com.pocketpc.app`, minimum Android 7.0** (the QR scanner needs it).
8. **Only debug APKs use the committed, public key** (`android/app/debug-shared.keystore`), so each test build installs over the previous one as "PocketPC (Debug)". Release APKs are signed with the private key from the protected `release` environment (only `v*` tags, after the maintainer's approval), and the build fails without it ([Release signing key](RELEASING.md#release-signing-key)).
9. **PC app:** .NET 10 (LTS) WinForms, published as a single self-contained `PocketPC.exe` (about 170 MB), so you don't need to install .NET. The program is in `C:\Program Files\PocketPC`; settings and logs are in `%LOCALAPPDATA%\PocketPC`.
10. **Remote access uses Tailscale** (see 57 and 110).
11. **Remote's live connection uses Server-Sent Events**, not WebSockets. Updates only flow from the PC to the phone
    (commands are normal requests), so plain HTTPS is enough. It runs on the same mutual-TLS connection and needs no
    extra library on the phone.
12. **"Allow Remote control" starts on** for every paired phone, including phones paired with older versions. You can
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
    as long as the monitor stays on the same port, so presets can refer to "the left screen".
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
23. **Ctrl+Alt+Shift+P ends privacy mode at the PC.** It's the emergency hotkey, registered for as long
    as PocketPC runs. A way out that only exists sometimes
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
    exclusive mode, or Voicemeeter using its "KS" driver path, bypasses Windows' volume. PocketPC has
    no Voicemeeter support: its devices are listed as virtual outputs and never treated as the room.
29. **The cap is off until you turn it on; 40 % when you do**, minimum 5 %. It's enforced on Windows' own change
    notifications (no polling): the volume is put back at once when anything turns a room output up past the cap.
30. **Privacy mode mutes the room by default.** The mute states are saved to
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
    switch disappears instead of writing something wrong.
41. **Do Not Disturb = Windows' notifications switch** (Settings → System → Notifications), not Windows 11's own
    "Do not disturb" button: that one is undocumented and can't be checked, so this switch is used instead.
    It applies to notifications that arrive afterwards. The notification center's button may not show it, but
    notifications stay silent either way.
42. **`PocketPC.exe --test-power [file]`** writes night light, Do Not Disturb and whether keep awake shows up in
    Windows' power requests (switched on for a moment, then off) to `%TEMP%\pocketpc-power.json`.
43. **Presets run the same commands the phone sends**, so every rule still holds (brightness waits while privacy mode
    is on, the cap limits the volume…). Privacy mode is turned off first and on last, so it saves and later restores
    the values the preset just set. Presets never lock, sleep, restart or shut down.
44. **Three fixed presets** (Away, Night, Normal), editable, rather than custom ones: it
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
48. **The Remote screen starts with privacy mode and presets**, then screens, sound, power and status.
49. **CPU temperature only from LibreHardwareMonitor or HWiNFO.** Windows has no dependable CPU temperature (its ACPI
    "thermal zone" is the motherboard's guess, often fixed or missing), and reading the sensors directly needs a kernel
    driver, which PocketPC won't install. PocketPC looks for either tool every 30 s while a phone watches.
50. **GPU numbers come from Windows**: load and video memory from the same counters as Task Manager, temperature from
    the graphics driver through Windows. No vendor tools are needed; a value the driver doesn't report shows as n/a.
51. **OBS's password is read from OBS's own settings each time PocketPC connects** (`%APPDATA%\obs-studio\user.ini`
    on OBS 31 and later; `global.ini` or obs-websocket's older `config.json` before), used for the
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
63. **RGB off is off by default.** Run `PocketPC.exe --test-lights` once, then switch it on in privacy mode on the phone.
64. **RGB off hands the lighting back instead of saving colours.** PocketPC never touches your GG or G HUB profiles;
    letting go makes each app show your own lighting again, which is the exact restore for lighting. If PocketPC
    crashes, both apps take the lighting back by themselves (Logitech at once, SteelSeries within 15 s), and PocketPC
    switches it off again when it restarts with privacy mode still on.
65. **While the lighting is held off, PocketPC tells the apps again every 5 s.** SteelSeries gives the lighting back
    after 15 s without hearing from a program, so this is the one timer RGB off adds, and it only exists while privacy
    mode keeps the lighting off. It also picks up GG if it starts after privacy mode did.
66. **Logitech goes through G HUB's own LED SDK**, found through the registry entry G HUB creates for games, so nothing
    of Logitech's is shipped with PocketPC. It's only loaded when the lighting is switched off. Other brands (Corsair
    iCUE, Razer, ASUS Aura, OpenRGB) aren't supported yet.
67. **The main window no longer polls while closed.** It refreshed Sunshine's state every 10 s even while closed to
    the tray; now it does only while it's on screen, and once right away when you open it.
68. **`PocketPC.exe --measure [seconds] [file]`** runs the whole companion (tray icon, server and every Remote feature)
    with a throw-away data folder and a free port, and measures its CPU and memory idle, while a simulated phone watches,
    during OBS's 30 s grace period, and idle again (default 60 s each; close PocketPC first). CI runs it on Windows for
    every change. The result is in `%TEMP%\pocketpc-measure.json`.

Checks on real hardware ("verify, never assume"):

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
    Windows can't tell PocketPC which devices have lights. With none connected, GG isn't offered.
73. **The black cover window is only a manual fallback**, never automatic, and it's labelled on the phone
    as blocking the view for a hardware capture card but not for software capture.
74. **Gamma: the darkest level Windows accepts, not a fixed one.** PocketPC tries from black upwards and keeps the
    first level the driver reports back exactly. It doesn't change Windows' gamma limit (that needs admin).
75. **AMD's Overdrive 8 sensor interface (PMLog) isn't used:** older cards answer "not supported", and
    OverdriveN gives the load there. NVML (NVIDIA) is written from NVIDIA's documented interface but hasn't been
    tried on a real NVIDIA card yet; it falls back to Windows' counters if it fails.
76. **LibreHardwareMonitor's web server is read only on 127.0.0.1**, with a 1.5 s timeout, only while a phone watches.
    PocketPC never changes LibreHardwareMonitor's settings: switching the web server on is one click for you, and
    changing another app's config file felt too intrusive.
77. **Keep-awake is verified from PocketPC's own power request.** Windows answering "OK" to it is the proof;
    `powercfg /requests` needs admin, so it's only an optional extra line in the self-check.
78. **Single-file compression is off:** 100 MB more on disk for about 60 MB less private memory and half the working
    set (measured). Concurrent garbage collection and `GCConserveMemory` were measured too and saved only
    about 3 MB, so they stay at .NET's defaults.
79. **A missing reading without a reason from the sampler is shown as "No reading yet."** (e.g. the first sample after
    a phone opens the screen, when CPU load needs two readings), so the phone never shows an unexplained blank.
80. **App volume: "partly applied" is an error.** When an app has several sound sessions and Windows refuses some,
    the phone shows how many, instead of OK.
81. **QR from a photo asks before pairing**, like a pairing link: a picture can come from anywhere. A QR scanned with
    the camera from your own PC screen pairs at once, as before.
82. **PocketPC asks G HUB's local service which app has the lights.** This is G HUB's own, undocumented interface; it's
    used read-only, one question, with a 2 s limit. It's the only way to tell "G HUB ignored us because another app has
    the lights" from "sent". If a G HUB update changes it, PocketPC says it couldn't check and falls back to "sent,
    not confirmed". PocketPC never pushes itself to the top of G HUB's queue: that would fight the other app, so you
    choose which app keeps the lights.
83. **Another app holding G HUB's lights is "needs setup", not "failed"**: one step in that app (for example
    Opera GX → GX Lights → Logitech off) fixes it. PocketPC stays in G HUB's queue while privacy mode is on and checks every 5 s, so the phone's state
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
111. **No Wake-on-LAN away from home yet:** it can't cross Tailscale, and a home relay device isn't built yet.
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
124. **The one-tap Lock acts at once.** It's a new command, `power.lockNow`, so the countdown rule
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
     unreadable. Windows' own limit is often higher (about 50 %), and the phone shows it.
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

## Scrolling, shortcuts and modifiers
177. **Ctrl, Shift, Alt and Win are never held while nothing happens.** The phone only remembers them; the PC (or the stream)
     presses them around each key, click, drag or scroll. A locked one stays down 1.2 s longer, enough for Alt+Tab, Tab, Tab.
     A lost phone can then never leave Ctrl down, and the existing safety rules needed no exception.
178. **Scrolling keeps a one-time modifier.** One flick is dozens of events, so using it up on the first would make
     Ctrl+scroll useless. The next key or click uses it.
179. **Closing the panel switches every modifier off**, locked ones too, so there's never one on that you can't see.
180. **Scroll strips are on for the touchpad and off over the stream**, where they'd cover the picture and take taps meant for
     it. Scroll mode is there instead.
181. **Dialogs pause the stream's input as before.** What you choose in one (yes to Alt+F4) is sent once the stream is back in
     front, not before.
182. **Alt+F4 always asks**, also when pinned. It closes whatever is in front, and a slip can lose work.
183. **The clipboard is never copied by itself.** It often holds passwords. Text marked as private by the program that copied it
     isn't sent at all, and the log only has its length.
184. **Reading the clipboard, window titles and adding to the launcher ask for a fresh passkey**, except while that phone has the
     touchpad open: it can already see and do more than that.
185. **The phone can pin only Start menu apps and websites.** Files are pinned at the PC, so a phone can't be used to browse the
     PC's folders or to run any file.
186. **No ready-made recording buttons for OBS:** it ships without those hotkeys, and a button that does nothing is worse than
     none. F13 to F24 are offered for your own.
187. **Left, Middle and Right don't swap when left-handed.** Swapping what the buttons do is Windows' own setting, and
     would make every written instruction wrong. Only the layout is mirrored.
188. **Pinch to zoom changes only the phone's picture.** Zooming the page on the PC is Ctrl and scroll.
189. **Buttons over the stream can be 30 % visible at least**, so ✕ Exit can always be found.
