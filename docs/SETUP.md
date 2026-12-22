# Setting up PocketPC

This guide takes you from nothing to your PC's screen on your phone. You do it once. You need to be at the PC, with
your phone in your hand.

1. [Check what you need](#1-check-what-you-need)
2. [Install PocketPC on the PC](#2-install-pocketpc-on-the-pc)
3. [Get Sunshine ready](#3-get-sunshine-ready)
4. [Install the app on the phone](#4-install-the-app-on-the-phone)
5. [Pair the phone with the PC](#5-pair-the-phone-with-the-pc)
6. [Start your first stream](#6-start-your-first-stream)
7. [Use it away from home (optional)](#7-use-it-away-from-home-optional)

Stuck? Go to [If something goes wrong](#if-something-goes-wrong).

**Two names you'll see:** *PocketPC* is this project: a program on the PC and an app on the phone. *Sunshine* is a free,
separate program that sends the PC's picture and sound. PocketPC's installer adds it for you.

## 1. Check what you need

- **A PC with Windows 11**, and an account that can approve administrator prompts.
- **A graphics card that can encode video.** Most from the last 8 years or so can: NVIDIA GTX 10-series or newer, AMD
  Radeon, or the graphics built into Intel's 6th-generation processors or newer.
- **An Android phone** with Android 7 or newer, and a **screen lock** (PIN, pattern, password, fingerprint or face).
  PocketPC uses it to make sure it's you.
- **The same home network:** the phone on your Wi-Fi, and the PC on the same router by Wi-Fi or cable. Guest Wi-Fi
  usually doesn't work, because it keeps devices apart.

## 2. Install PocketPC on the PC

### Download three files
1. On the PC, open the [Releases page](https://github.com/alt000007/PC-emulator/releases). Use the newest release that
   **isn't** marked **Pre-release** (those are test builds).
2. Under **Assets**, download these three files into your **Downloads** folder:
   - `PocketPC.exe`
   - `install-pc.ps1`
   - `SHA256SUMS.txt`

If you downloaded an older version before, delete its files first. Otherwise the browser adds a number to the new ones,
like `install-pc (1).ps1`, and the installer won't find them.

Your browser may say a file "isn't commonly downloaded". If you got it from the page above, choose **Keep**.

### Run the installer
1. Open the **Start** menu, type `powershell` and open **Windows PowerShell**.
2. Copy this line, paste it into the window (Ctrl+V) and press Enter:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\install-pc.ps1"
   ```

3. Windows asks whether **Windows PowerShell** may make changes. Click **Yes**. A second window opens and does the work.

**Don't right-click the file and choose "Run with PowerShell".** Windows blocks downloaded scripts started that way, and
the window closes before you can read why. The line above allows this one script to run, this one time, and changes no
settings.

### Answer its questions
The installer asks only what applies to your PC:

| It asks | Answer |
|---|---|
| `Install ViGEmBus now? (Y/n)` | **Y**. It lets the phone's on-screen controller work in games. |
| `Is '…' your own home network? Set it to Private? (y/N)` | **Y** only if the name is your own home Wi-Fi or cable network. **N** for a VPN (such as Radmin VPN), or a work, school, hotel or café network. |

Installing Sunshine can take a few minutes. When it's finished you should see:
- a green line: `PocketPC.exe matches SHA256SUMS.txt.`
- **no red text**
- `Press Enter to close`

Press Enter. If there is red text, read it before closing the window: it says what to do.

### If you see "Windows protected your PC"
Windows can show this blue screen when PocketPC starts, because the program isn't signed by a company Windows knows. The
installer has just checked that the file is the one from the release. Click **More info**, then **Run anyway**.

## 3. Get Sunshine ready

The PocketPC window opens by itself. If you don't see it, open **PocketPC** from the Start menu.

Look at the line that starts with **Sunshine:**

| It says | Do this |
|---|---|
| `✔ ready for streaming` | Nothing. Go on to the next step. |
| `first-time setup needed` | Click **Set up automatically…**, then **Create a login for me**. |
| `PocketPC needs your Sunshine login` | You already used Sunshine before. Click **Enter Sunshine login…**, type that username and password, and click **Save and test**. |
| `installed but not running` | Restart the PC and open PocketPC again. |

**Create a login for me** shows a username and password and copies them. PocketPC remembers them, so you only need them to
change Sunshine's own settings. Save them in your password manager if you want to keep them.

Also tick **Start PocketPC with Windows**, so your phone can still connect after the PC restarts. Closing the window
doesn't stop PocketPC: it keeps running as an icon near the clock.

## 4. Install the app on the phone

1. **On the phone**, open the same [Releases page](https://github.com/alt000007/PC-emulator/releases) and download
   `PocketPC.apk` from the **same release** you used on the PC.
2. Open the downloaded file. The first time, Android says your browser isn't allowed to install apps: tap **Settings**,
   turn on **Allow from this source**, and go back.
3. Tap **Install**. If Google Play Protect offers to scan the app, let it.

**Had an older PocketPC on this phone?** If Android says the app wasn't installed or conflicts with another one,
uninstall the old PocketPC first and try again. You'll need to pair again.

**In some countries Android asks for one more step.** Since 30 September 2026, Android in Brazil, Indonesia, Singapore
and Thailand limits apps from developers who aren't registered with Google; other countries follow in 2027. If your phone
says the developer is unverified, follow Google's one-time
[advanced flow](https://developer.android.com/developer-verification/guides/faq) to allow it.

## 5. Pair the phone with the PC

1. **On the PC:** click **Pair new phone…**. A QR code appears. It works once and expires after 5 minutes; **New code**
   makes another.
2. **On the phone:** open **PocketPC**, tap **+** (top right), then **Scan QR code**. Allow the camera, and point it at
   the PC's screen.
3. The phone asks **Pair with …?** Check that the address matches the one in the PC's window, then tap **Pair**.
4. The phone asks you to **set up your passkey**. Use your fingerprint, face or screen lock. From now on PocketPC asks
   for it when you open the app.
5. Wait for **Paired with …**. Setting up streaming takes a few seconds. Then the list with your PC's **Desktop** and
   games opens.

**The camera doesn't work?** Tap **Read QR from a photo or screenshot**, or type the PC's address and the code, which are
both shown in the PC's window.

**Check that it worked:** in the PC's window, your phone is in the list under **Paired phones**, with **✔ paired**,
**✔ allowed** and **✔ set**.

## 6. Start your first stream

1. On the phone, tap **Desktop**. After a few seconds you see your PC's screen. (Next time, open PocketPC and tap your PC
   first.)
2. To stop, tap **✕ Exit**, then **Disconnect from the PC**.

**To use the phone as a mouse and keyboard** without streaming, open the **Remote** screen (its button is at the top of
the PC list), then **Touchpad**. The Remote screen also has sound, brightness, privacy mode and power.

**Your own mouse and keyboard always win:** when someone uses them, the phone pauses for a few seconds. If anything ever
feels stuck, press **Ctrl+Alt+Shift+P** on the PC. It stops everything the phone is doing.

## 7. Use it away from home (optional)

Away from home, the phone reaches the PC through **Tailscale**, a free app that makes a private network between your own
devices. **Never open ports on your router for PocketPC:** that would put your PC on the internet.

1. **On the PC:** install Tailscale from [tailscale.com/download](https://tailscale.com/download) and sign in.
2. **On the phone:** install Tailscale from the Play Store, sign in to the **same account** and turn it on.
3. **In a browser:** open [login.tailscale.com](https://login.tailscale.com/admin/machines), find your PC, and choose
   **⋯** → **Disable key expiry**. Otherwise the PC is signed out every few months.
4. **Still at home, on the phone:** open **Remote** → **Away from home** and tap **Test through Tailscale**. It should say
   **Worked**.
5. Go back to the PC list once. The phone now knows the PC's Tailscale address for streaming too.
6. **Try it:** turn the phone's Wi-Fi off and open PocketPC.

The PC has to be on and awake: PocketPC can't wake a sleeping PC from outside. Streaming on mobile data uses about 0.9 GB
for 30 minutes.

## If something goes wrong

### On the PC
| What you see | What to do |
|---|---|
| The installer window flashes and closes | You used "Run with PowerShell". Use [the line in step 2](#run-the-installer) instead. |
| `install-pc.ps1` "does not exist" | The file isn't in your Downloads folder, or has a number in its name. Delete the old copies and download it again. |
| `PocketPC.exe not found` | Put all three files in the same folder and run the line again. |
| `PocketPC.exe does NOT match SHA256SUMS.txt` | The download is damaged, or the files come from different versions. Delete all three and download them again from one release. |
| `winget is missing` | Install **App Installer** from the Microsoft Store, then run the line again. |
| Red text about Sunshine being too old | Install the newest Sunshine from [its releases page](https://github.com/LizardByte/Sunshine/releases), then run the line again. |

### On the phone
| What you see | What to do |
|---|---|
| **Couldn't reach the PC** | 1. Check that PocketPC is running on the PC.<br>2. Check that the phone is on the same Wi-Fi, not on mobile data or guest Wi-Fi.<br>3. On the PC, open **Settings** → **Network & internet** → your network, and make sure it's **Private**. PocketPC is blocked on Public networks. |
| **That code isn't right**, or the code expired | Click **New code** on the PC and scan again. |
| **The PC isn't accepting new phones right now** | Click **Pair new phone…** on the PC first, and keep that window open. |
| **Paired, but Sunshine didn't answer** or **needs your Sunshine login** | Finish [step 3](#3-get-sunshine-ready), then pair again. |
| **Your phone has no screen lock** | Set a PIN, pattern or password in the phone's settings, then try again. |
| **Remote control is switched off for this phone** | On the PC, select the phone in the list and click **Allow Remote control**. |
| The touchpad says **Blocked** | The PC shows an administrator window or a security prompt. Windows lets no normal app click there: answer it at the PC. |
| The passkey is lost, for example after resetting the phone's lock | On the PC, select the phone and click **Reset passkey**. The phone asks for a new one. |

### Still stuck?
On the PC, click **Self-check…** in the PocketPC window. Any line that says **FAIL** also says how to fix it. If that
doesn't help, [open an issue](https://github.com/alt000007/PC-emulator/issues) and describe the step you're on and the
exact message. Issues are public: leave out your IP addresses, codes and passwords. For a security problem, use
[SECURITY.md](../SECURITY.md) instead.

## Updating

Do [step 2](#2-install-pocketpc-on-the-pc) again with the new release, then install the new `PocketPC.apk` on the phone
over the old one. Your settings and paired phones stay.

## Removing a phone, or PocketPC

**A phone you lost or sold:** in the PocketPC window on the PC, select it and click **Revoke selected phone**. It's
disconnected right away and can't come back without pairing again.

**PocketPC itself:**
1. In the PocketPC window, untick **Start PocketPC with Windows**. Then right-click its icon near the clock and choose
   **Quit PocketPC**.
2. Delete the folder `C:\Program Files\PocketPC` and the shortcut
   `C:\ProgramData\Microsoft\Windows\Start Menu\Programs\PocketPC.lnk`.
3. To delete its settings and paired phones too, delete `%LOCALAPPDATA%\PocketPC`.
4. Uninstall **Sunshine** and **ViGEmBus** in **Settings** → **Apps**, unless something else uses them.
5. Uninstall the app on the phone.
