# HDR streaming

HDR needs every part of the chain to support it. If one doesn't, the stream is **SDR with correct colours**, and the
phone says why.

| Part | What it needs |
|---|---|
| PC screen | Windows HDR switched on for the streamed screen |
| Graphics card | A 10-bit encoder on the card the screen is plugged into |
| Phone screen | HDR10, reported to Android |
| Phone decoder | 10-bit video (checked when the stream starts) |

**The washed-out picture, and the fix (Clean SDR).** With Windows HDR on, an SDR stream gets the HDR desktop
converted to SDR, which looks washed out (grey blacks, pale colours) or too bright. The phone can't repair that: the
detail is gone before the video leaves the PC. So with **Clean SDR** (on by default), when the stream is SDR the
phone asks PocketPC to **switch Windows HDR off while you stream**: Windows then draws a real SDR picture, with no
conversion at all. HDR comes back on **10 seconds after the stream ends** (a quick reconnect doesn't switch it twice).
PocketPC never switches on HDR that was off, and if it crashes while HDR is off, HDR comes back at its next start, in
safe mode, and with the emergency hotkey. The Remote tab shows "Windows HDR is off while the phone streams" meanwhile.

**Stream settings › HDR** (replaces Moonlight's HDR checkbox):
- **Auto** (default): HDR when this phone's screen shows HDR10, its decoder plays 10-bit video and the PC sends 10-bit
  HDR; SDR otherwise.
- **On**: asks for HDR even when the screen doesn't report HDR10 (some phones under-report it). It still needs a
  10-bit decoder, and on a screen without HDR the picture looks wrong.
- **Off**: always SDR.
- **Clean SDR** (checkbox under it, on): switch Windows HDR off on the PC while an SDR stream runs.

**What the stream is, on the phone:** a short note when the stream starts (e.g. `SDR · HEVC Main · 8-bit` and the
reason), the same line as the first item of the ✕ Exit menu (tap it for an explanation), and under Moonlight's
performance overlay when that's on (Settings › Show performance stats). With HDR it reads `HDR10 · HEVC Main10 · 10-bit`.

**How to get real HDR** (needs a phone with an HDR10 screen):
1. Windows: Settings › System › Display › **Use HDR** on for the streamed screen.
2. A 10-bit encoder on the graphics card the screen is plugged into: for example an AMD RX 5000
   or later, an NVIDIA GTX 10 series or later, or an Intel Arc. Sunshine's **Adapter Name** setting stays empty.
3. Phone: Stream settings › HDR **Auto**; the stream's mode line says `HDR10`.

**If colours look washed out:** check the stream's mode line. If it says SDR, make sure **Clean SDR** is on (Stream
settings) and that the Remote tab says "Windows HDR is off while the phone streams". If Windows refused to switch HDR
off, the Remote tab says so: lower Windows' **SDR content brightness** on the PC (around 30–40 %), or switch HDR off
there yourself. If it says HDR10 but looks flat, the phone's screen probably isn't really HDR: set HDR to **Auto**.

**Performance.** Clean SDR costs nothing while you stream: it's a normal 8-bit SDR encode, plus a black
flash of about 1–2 seconds on the PC's screen when HDR switches off at the start and back on afterwards (Sunshine
restarts its capture once). The colour-mode check is one Windows query every 3 seconds. Real 10-bit HDR hasn't been
measured yet. From the encoders' specifications and Moonlight/Sunshine
users' reports: expect a 10-bit HEVC encode to use roughly 10–30 % more encoder time, the stream to need about
10–20 % more bitrate for the same quality, and latency to stay within about 1 ms of SDR on encoders that support it.
Compare it yourself with the performance overlay (decode and network latency) on an HDR phone.
