# Security policy

PocketPC lets a phone control a Windows PC, so security problems matter. Thank you for reporting them privately.

## Reporting a vulnerability

**Please don't open a public issue for a security problem.** Report it privately instead:

1. Open the repository's **Security** tab › **Report a vulnerability** (GitHub's private vulnerability reporting).
2. Describe what an attacker can do, what they need first (on the same network? a paired phone? an unlocked phone?
   a program running on the PC?), and the steps to reproduce it. A proof of concept helps but isn't required.
3. Say which version you tested: the release tag, or the commit shown in the CI run you downloaded from.

You'll get an answer within 7 days. Fixes are released as soon as they're ready, with a GitHub security advisory that
credits you unless you'd rather stay anonymous. Please give us 90 days, or until a fix is out, before going public.

## Supported versions

Only the **latest release** and the latest commit of the default branch get security fixes. To update, install the
new release (PC: run its `install-pc.ps1`; phone: install its `PocketPC.apk` over the old one). There are no
long-term branches.

## What counts

In scope (examples):
- controlling the PC, streaming it, or reading its screen without pairing, without the passkey, or after the phone was
  revoked;
- getting around the pairing window, the one-time code, the lockout, a risky action's fresh unlock, or the
  "a phone can't weaken a protection" rule;
- reaching the companion from the internet, or making it trust a public address;
- an unpaired device on the network filling the logs, using up connections or slowing the PC down a lot;
- a normal program on the PC getting administrator rights through PocketPC, or reading the Sunshine login;
- getting the phone's keys (the PocketPC identity or Moonlight's `client.key`) off the phone;
- a release file that isn't the one CI built (signatures, `SHA256SUMS.txt`, attestations).

Out of scope:
- someone who already has the unlocked phone **and** its passkey (that's the owner);
- someone with administrator rights on the PC, or physical access to an unlocked PC;
- problems in Sunshine, Moonlight, Tailscale or Windows themselves: please report those to their projects (we'll
  update our minimum version when they fix it, as we did for Sunshine 2026.906.222525);
- missing hardening with no attack, and reports from automated scanners without a way to use them.

## How PocketPC protects you

The design is described in the README's [Security](README.md#security) section and in
[docs/PAIRING.md](docs/PAIRING.md). In short: a pairing code or QR code before any phone can do anything, mutual TLS,
a passkey and short sessions for every command, no ports open to the internet (Tailscale away from home), no
passwords stored in plain text, and a log of every command.

## Checking what you downloaded

Every release has `SHA256SUMS.txt` and a build attestation for each file:

```
sha256sum -c SHA256SUMS.txt
gh attestation verify PocketPC.apk --repo alt000007/pc-emulator
gh attestation verify PocketPC.exe --repo alt000007/pc-emulator
```

The release APK is signed with a private key held only in the repository's protected `release` environment: only a
`v*` tag's release job can use it, and only after the owner approves that run. Its certificate's SHA-256 is in the
release notes; Android refuses an update signed with any other key.
