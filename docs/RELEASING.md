# Releasing PocketPC

For the maintainer: the release signing key, and how to publish a version.

## Release signing key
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

**Make a release:** first set the new version in `android/app/build.gradle` (`versionName`, and `versionCode` one higher
than the last release) and `pc/Directory.Build.props` (`Version`), through a pull request into `main`. Then:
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
