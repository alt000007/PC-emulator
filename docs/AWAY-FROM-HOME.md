# Using PocketPC away from home

## Set up Tailscale
Away from home, the phone reaches the PC through **Tailscale**: a private network between your own devices. Nothing is
opened on your router, and the free Personal plan is enough. ([Why Tailscale](#why-tailscale).)
Setup, once:
1. **Install Tailscale on the PC** ([tailscale.com/download](https://tailscale.com/download)) and sign in. It starts
   with Windows.
2. **Install Tailscale on the phone** (Play Store) and sign in to the **same account**. Leave it connected (on
   Xiaomi's HyperOS, also allow it **Autostart** and set its battery saver to **No restrictions**).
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

## Mobile data
**Save mobile data** (app Settings → **PocketPC**, on by default) applies only on mobile data:
- streams are limited to **4 Mbps and 30 FPS** (instead of your normal stream settings);
- the touchpad sends pointer updates every 24 ms instead of every 8 ms, and pings every second instead of every half
  second.

The Remote tab and the touchpad show the data used, and a stream says how much mobile data it used when it ends. The
counts come from Android's own per-app traffic numbers. A 30-minute stream at 4 Mbps uses about 0.9 GB.

## Verify nothing is open to the internet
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

## Why Tailscale
| Option | Phone app | Ports on your router | Verdict |
|---|---|---|---|
| **Tailscale** (chosen) | Android, iOS, Windows, Mac, Linux | none | **Recommended.** Free for personal use, works over mobile data and through carrier-grade NAT, encrypted end to end (WireGuard), only your own devices can join. |
| Radmin VPN | **Windows only** | none | **Can't be used:** it has no Android app, so the phone can't join it. |
| ZeroTier | Android, Windows | none | Works similarly, but Tailscale is simpler to set up and PocketPC already supports it. |
| Opening ports (port forwarding, UPnP) | – | opens ports | **Never.** It puts PocketPC and Sunshine on the internet. |

Setup is in [Set up Tailscale](#set-up-tailscale). Away from home, everything still needs the
pairing, the passkey and a session: Tailscale only carries the encrypted connection.

## Waking the PC from outside
It **can't work through Tailscale alone**. Wake-on-LAN is a "magic packet" sent on the home network's
own level (a broadcast). A sleeping or switched-off PC isn't running Tailscale, so nothing on the Tailscale network can
reach it, and Tailscale doesn't carry broadcasts.

What would be needed (one of these):
- **A small always-on device at home running Tailscale** (a Raspberry Pi, an old Android phone, a NAS) that sends the
  magic packet for you. This is the usual solution. PocketPC doesn't do it yet.
- **A router with Wake-on-LAN in its own app** (some FRITZ!Box, ASUS and TP-Link models): wake the PC from the
  router's app.
- **Instead of waking it:** don't let it sleep. Keep-awake (Remote tab → Power) keeps the PC on while you're away, and
  privacy mode keeps its screens dark.

The PC must also allow Wake-on-LAN: in its BIOS/UEFI, and in Device Manager → network adapter → Power Management.
Wake from shut down usually needs a wired connection.
