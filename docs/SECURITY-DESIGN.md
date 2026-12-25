# Security design

To report a security problem, see [SECURITY.md](../SECURITY.md). Please don't open a public issue for it.

## Overview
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
    check from outside over mobile data: [Verify nothing is open](AWAY-FROM-HOME.md#verify-nothing-is-open-to-the-internet).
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
  `refused.log` ([details](PAIRING.md)).
- **PocketPC runs from `C:\Program Files\PocketPC`,** and refuses to run as administrator from a folder normal
  programs can change.
- **Sunshine 2026.906.222525 or newer** is required (CVE-2026-32253 and CVE-2026-111044 are fixed there): the installer
  updates it, and the PocketPC window, tray and self-check warn while it's older. The Sunshine login is only sent to
  Sunshine's own certificate, also when its certificate file can't be read (the first one seen is remembered).
- **The phone's keys stay on the phone.** The PocketPC key is in the Android Keystore; Moonlight's `client.key` and
  `client.crt` are left out of Android backups and phone-to-phone transfers. Release builds aren't debuggable, so USB
  debugging can't read them either.
- **Releases are signed and checkable:** the APK with a private key (see [Release signing key](RELEASING.md#release-signing-key)),
  every file listed in `SHA256SUMS.txt` with a GitHub build attestation (`gh attestation verify PocketPC.apk --repo
  alt000007/PocketPC`). CI pins every action to a commit hash, and Gradle checks every dependency's checksum.

## Passkey lock
PocketPC's passkey is your phone's own **fingerprint, face or screen lock** (PIN, pattern or password). PocketPC is a
native app, so it uses Android's biometric prompt with a key stored in the phone's secure hardware (Android Keystore),
not a browser (WebAuthn) passkey. The key can only be used right after you unlock with it, and it never leaves the
phone.

**Setting it up (once per PC):** right after pairing, the phone asks you to set up the passkey: one touch. A phone
paired with an older version asks the next time you open the Remote tab. Your phone needs a screen lock; if it has none,
the app tells you where to set one.

**When it asks:**
- when the app starts;
- when you come back after the app was in the background longer than **Lock the app after** (PocketPC's settings,
  under **PocketPC** in the app's Settings: right away, 1, **5** (default), 15 or 30 minutes);
- when you tap **Lock now** on the Remote tab;
- before a **risky action**: shut down, restart, sleep, **Peek**, taking over the mouse and keyboard (the
  **Touchpad**, switching phone input on, allowing the on-screen controller), **Run as administrator**, and switching
  off a protection ("your own input wins", or this question itself), reading the PC's clipboard, listing its windows and
  pinning to the quick launcher (not while that phone has the touchpad open, which asked already). It doesn't ask again within 2 minutes of the last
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

## HTTPS: there's no certificate to install
The phone and the companion already talk only over **HTTPS with mutual TLS** (TLS 1.2 or 1.3):
- the PC's certificate is **pinned**: the pairing QR code carries its fingerprint, and the phone refuses any other
  certificate, so no certificate authority (and no "trust this certificate" step) is involved;
- the phone has its own certificate, created at pairing and kept in the Android Keystore; the PC refuses phones it
  didn't pair.

WebAuthn passkeys are a browser feature that needs a trusted HTTPS site. PocketPC is a native app, so it uses Android's
biometric API instead, and needs no extra certificate, Tailscale HTTPS or local
certificate authority. Tailscale's own HTTPS certificates (`tailscale cert`) would put your PC's name in public
certificate logs, which is another reason not to use them here.

**The QR scanner** is part of the app: it uses the camera directly and doesn't need HTTPS.
If scanning doesn't work, check the camera permission (Settings → Apps → PocketPC → Permissions), or use **Read
QR from a photo or screenshot** or type the address and code. Pairing itself always runs over the pinned HTTPS
connection, whichever way you enter the code; the interop tests pair over it in CI.

## Run PocketPC as administrator (off by default)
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
