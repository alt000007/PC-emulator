# Controls: touchpad, game controls and keyboard

Everything the phone can use as input for the PC, during a stream and without one.

## Game controls (🎮)
On-screen controls to play the games on your PC from the phone, made of pieces you place where you like. They send
real keys and mouse input over the stream, so they need nothing on the PC (except the Gamepad layout).

**The 🎮 button** sits at the top of every stream, right of **⌨ Keyboard** (with 🔒 and ☀ when the PC is paired with
PocketPC). It looks lit while controls show.
- **Tap:** the controls appear or disappear at once.
- **Hold:** a small menu: **Show/Hide controls**, **Switch layout**, **Edit layout**, **Opacity**, **Manage layouts**.
- **Per game:** whether the controls were on, and which layout, is remembered for each game. Start that game again
  (or switch back to it on the PC) and they come back by themselves; switch to a program where you had them off and
  they go away. A program you never used them with leaves them as they are. The stream's app (Desktop, Steam, a game
  you added to Sunshine) is remembered, and so is the program in front on the PC when it's paired with PocketPC (it
  says which one, while you stream; see [How the phone knows which game](#how-the-phone-knows-which-game)).
- **Settings → On-screen Controls Settings → Show game controls** is the same switch as the button (it shows what the
  button did). Changing it there applies to every game: what was remembered per game is forgotten. Turned on there,
  the controls ask "Keep the game controls?" in the next stream (15 s, or they switch themselves off), like before.

**The pieces**
| Piece | What it does |
|---|---|
| Joystick | Holds **W A S D** (or the **arrow keys**). Diagonals press two keys. The middle (the **dead zone**, adjustable) presses nothing; a key presses when the stick points within about 67° of it and lets go beyond about 72°, so a resting thumb doesn't flicker. An optional **sprint ring** near the edge also holds **Shift** (or any key you pick) |
| Mouse-look area | Drag a finger on it to move the mouse (the camera). **Sensitivity** slider, **invert up and down**. It can **hold a mouse button while you drag** (Roblox turns its camera with the right button held) and make a **quick tap a click** |
| Button | Presses any key, mouse button, wheel notch, or a **combo of up to 4** (Ctrl + C: Shift, Ctrl, Alt and Win go first). Space, E, R, F, Q, 1–9, Esc, Tab, Ctrl, letters, F-keys, left/right/middle click, wheel up/down… **Tap** (a short press), **Hold** (pressed while your finger is down), **Toggle** (one touch holds it, the next lets go: a dot shows it) or **Repeat** (rapid fire, 2–20 a second). A button can also open your phone's keyboard (a chat button) |

Several fingers work at once: walk with the joystick, look around and press buttons together. Where there's no
control, touches go to the stream as before.

**Ready-made layouts** (hold 🎮 → **Switch layout**):
| Layout | What's on it |
|---|---|
| **FPS / 3D** | Joystick (W A S D, sprint ring = Shift), mouse-look area, 🔫 Fire (left button, hold), Aim (right button), Jump (Space), Crouch (Ctrl, toggle), Reload (R), Use (E), 1 2 3, Esc, Tab |
| **Roblox** | Joystick (W A S D), camera drag (holds the right button while you drag; a tap clicks), Jump, 🔒 Shift lock (Shift), E, + / − zoom (mouse wheel), 1 2 3, 💬 Chat (/ and your keyboard), Esc |
| **Platformer** | Arrow-key joystick, Jump (Space), Run (Shift), Z, X, Esc, Enter |
| **Mouse only** | For strategy games and clickers: L and R (mouse buttons), ✋ Drag (holds the left button: toggle), ▲ ▼ scroll, Shift, Ctrl, Space, Esc. Moving the pointer is the stream's own touch, as without controls |
| **Gamepad** | Moonlight's Xbox-style controller, for games that only take a controller. Needs **ViGEmBus** on the PC; when the PC says it's missing, picking it explains how to install it instead (see [On-screen controller does nothing](#on-screen-controller-does-nothing)) |

**Editing** (hold 🎮 → **Edit layout**): input to the PC pauses and the banner says so.
- **Drag** a control to move it, **pinch** it to resize it (a mouse-look area follows your fingers' spread sideways and
  up-down), **tap** it to change it: label or icon (text or an emoji), what it presses (a key picker with groups:
  common keys, mouse, letters, numbers, Shift/Ctrl/Alt/Win, arrows, F-keys, other), behaviour and speed, size,
  its own opacity, and for a joystick the keys, dead zone and sprint ring, for a mouse-look area the sensitivity,
  invert, drag button and tap click. **Make a copy of this control** and **Delete** are there too.
- The bar at the bottom: **＋ Add** (button, joystick or mouse-look area), **◐ Opacity** (the whole layout),
  **Cancel** (asks before throwing changes away), **✓ Done** (saves). ✕ Exit → **Finish editing the controls**, or
  tapping 🎮, saves too.
- **Manage layouts** (hold 🎮): **New** (empty or starting from another layout), **Duplicate**, **Rename** and
  **Delete** (your own layouts), **Reset to the original** (a ready-made layout you changed, or your copy of one),
  **Copy as text** and **Import**: a layout is a short text you can paste into a message or a note, and copy on
  another phone to import it. (Sharing through other apps would end the stream, so it goes through the clipboard.)
  Your changes to a ready-made layout are kept under its name, marked "(changed)".

**Safety.** The controls' keys and clicks go through the same gate as
everything else:
- the PC's own mouse and keyboard win (phone input pauses while someone uses them), the emergency hotkey and safe
  mode switch phone input and the controls off, and the PC can forbid on-screen controls;
- everything is let go 5 s after your last finger lifts, when the stream leaves the screen (another app, a dialog,
  the notification shade), when the controls are hidden, edited or switched, and when the stream ends or drops;
  letting go always reaches the PC, even while paused;
- a key let go during a pause is pressed again only if your finger is still on that control; a toggled button turns
  itself off instead;
- if a stream with controls didn't end normally (the app was killed or crashed), the next stream starts without them
  and no game brings them back by itself until you tap 🎮;
- ✕ Exit stays on top of everything, with **Hide the game controls** and **Let go of all keys and buttons**; the
  banner says why input is paused.

### How the phone knows which game
While a phone streams, PocketPC on the PC looks every 0.7 s at which program's window is in front and tells the phone
its process name and its own description (like `robloxplayerbeta`, "Roblox"), never a window title or anything in
it. A program has to stay in front for two looks before it counts, so a quick Alt+Tab doesn't flip the controls, and
the Start menu, search, the touch keyboard, Task Manager and PocketPC itself never count. When no phone streams it
doesn't look at all. A PC that isn't paired with PocketPC can't say, so only the stream's app is remembered there.

## Typing during a stream (your phone's keyboard)
- **⌨ Keyboard** (top of the stream, next to ✕ Exit) opens and closes your phone's keyboard. What you type is typed
  on the PC. A three-finger tap on the stream does the same.
- **It opens by itself** when you click into a Windows text box: a browser's address bar or a page's text field,
  the Start menu search, Notepad. It closes again when the focus leaves it (only if it opened by itself).
  Switch this off with ✕ Exit → **Open my keyboard when a PC text box is selected**.
- **Games draw their own text boxes** (Roblox's chat, in-game prompts), and Windows can't see inside them, so the
  PC can't tell the phone. Tap **⌨ Keyboard** there, or **💬 Chat** in the Roblox layout (it opens the chat and the
  keyboard together).
- **How the PC knows:** while a phone streams, the PC asks Windows' accessibility interface (UI Automation, the one
  screen readers use) 3 times a second whether the control with the keyboard focus takes text. Only "yes" or "no"
  goes to the phone, never which window or what's in it. When no phone streams, it doesn't look at all.
- It doesn't pop up while someone types at the PC itself.

## Lock and brightness beside ⌨ Keyboard
Two small buttons sit right next to **⌨ Keyboard**: at the top of a stream (as **🔒** and **☀**, after **🎮**) and in
the touchpad's button row (as **🔒 Lock** and **☀**). They need the PC to be paired with PocketPC, so they don't appear
in a stream of a PC that isn't (🎮 always does).
- **🔒 Lock** locks the PC at once: Windows' lock screen, like Win+L. Nothing closes, games and downloads keep
  running, and you unlock it at the PC with your Windows PIN or password. There's no question and no countdown,
  because locking loses nothing and only protects the PC (sleep, restart and shut down still ask and count down, in
  Remote → Power). **Verified:** the phone says "🔒 *PC* is locked." only after the PC has read Windows' own lock flag
  for its session (it waits up to 3 s for it). If Windows refuses, or accepts but doesn't lock, the phone says that
  instead. A lock that was already counting down from Remote → Power is replaced by this one; a shutdown counting down
  carries on.
- **☀** opens **Screen brightness**: one slider with **−** and **+** (5 % steps) for every screen that takes
  brightness, like Remote → Screens → All screens: through the screen's own control (DDC/CI), or Windows dimming for
  a screen that ignores it (see [When the brightness slider doesn't change the screen](REMOTE.md#when-the-brightness-slider-doesnt-change-the-screen)).
  Screens that can't (a virtual screen) are listed with the reason. While privacy mode is on, brightness waits
  (privacy mode puts the screens back exactly when it ends). **Verified:** 2 s after a change the phone asks the PC
  whether the screen reported the new value back, and shows **✓ The screen reports 60 % back.** (or **✓ Windows
  dimmed the screen to 60 %.**), or what the screen really reports and why. If the screen ignored the change, it
  says PocketPC switches it to Windows dimming if it happens again; the next change then really dims the screen.
- They use the stream's or the touchpad's own connection to PocketPC, so they work at home and through Tailscale. If
  the phone's PocketPC session has run out, tapping one asks for the passkey (in place during a stream).
- **Where they sit in a stream:** right of ⌨ Keyboard, unless the Gamepad layout's top-right buttons (its default
  layout) or the screen's edge are in the way; then they move to the left of ✕ Exit. They're always above the game
  controls, and the ready-made layouts keep that strip free.

## Orientation button
At the top of every stream, left of **✕ Exit**, the first small button shows how the screen is turned. It's drawn as a
phone: with a turning arrow around it for **Auto**, lying down for **Landscape**, standing up for **Portrait**. A
locked mode also looks lit (blue).
- **Tap** to go round: **Auto** (the app turns the phone to fit the picture) →
  **Landscape (locked)** → **Portrait (locked)** → Auto again. A short note says which one, and that it's remembered.
- **Locked means locked:** in Landscape or Portrait the phone's rotation sensor and the app's own turning are both
  ignored, also when you turn the phone over (no 180° flip either).
- **Hold** for a small menu: the three modes directly, the picture's size (**Fit: the whole picture**, **Zoom 1.5×**,
  **Zoom 2×**, **Fill the screen (edges cut off)**), **✋ Move the picture** and **Centre the picture**.
- **Remembered per game and for the desktop:** the mode you pick is kept for the program in front on the PC (when the
  PC is paired with PocketPC; otherwise for the stream's app), and once for the desktop on every PC (Explorer in
  front, or the Desktop app before the PC says anything). Start that game again, or switch to it on the PC, and the
  phone turns the way you left it. A program you never chose for keeps whatever is in use; a stream with nothing
  remembered starts on Auto.

**Upright (Portrait) is made to be used:**
- **The picture** fits the width without stretching (black space under it, no distortion), at the top just below the
  buttons. On a 1080 × 2400 phone that's about a quarter of the height.
- **Zoom and Fill:** hold the button and pick **Zoom 1.5×**, **Zoom 2×** or **Fill** (as tall as the screen, sides
  cut off). While the picture is bigger than the screen, **✋** appears next to the button: tap it and one finger moves
  the picture (nothing reaches the PC) until you tap ✋ again. The picture never leaves a gap at an edge. **Centre the
  picture** in the hold menu puts it back. Zoom works sideways too.
- **Pinch:** spread two fingers on the picture to zoom in, up to 4×, and move them together to move it while you pinch.
  Pinch back in to fit. Once zoomed, two fingers moving side by side scroll as usual, and **✋** moves the picture.
  Nothing of a pinch reaches the PC. Switch it off in the [stream's settings](#settings-for-scrolling-and-buttons).
- **Taps land under your finger** in every size and position: the touch is mapped through where the picture really
  is on the screen (checked to the pixel in the tests). In "touchscreen as a trackpad" mode the pointer moves the same
  amount however the phone is turned.
- **The buttons along the top** become one smaller row in the middle (⌨ Keyboard shows just **⌨**): Orientation,
  Right-click, ✕ Exit, ⌨, 🎮, 🔒, ☀. If they don't fit, a second row appears and the picture moves down under it.
- **The phone's keyboard** opens over the empty space below the picture, so the picture stays visible while you type.
- **Game controls (🎮)** have an upright version of each layout. Until you make one, the sideways layout is fitted into
  the space under the picture (smaller, the same arrangement, nothing off the screen). **Edit layout** while upright
  saves the upright version only; the sideways one stays as it was. **Reset to the original** clears both.
- **The Xbox-style controller (Gamepad layout)** sits in a 16:9 box at the bottom, with its own upright layout (edit it
  upright like sideways). Its ⚙ button is just above the box.
- **Turning lets go of everything:** any held mouse button, the game controls' keys and the controller's sticks and
  buttons, before the screen changes shape. Nothing can stay pressed across a turn.

## Right-click button
Next to the Orientation button (and on the Touchpad screen, beside **Hold**) is **🖱**. A normal tap is a left click;
this makes a right click easy.
- **Tap 🖱** and it turns into a bold **R** on amber: your **next** tap on the picture is a right click, then it goes
  back to 🖱 and left clicks by itself (**one-shot**, the default).
- **Sticky** (Settings → **Right-click button**, or hold the button): tap it once and **every** tap is a right click
  until you tap **R** again. Sticky R has a thick white ring, so you can tell it from one-shot at a glance.
- **Hold** for a small menu: **Right click**, **Middle click** (shows **M**), **Left click (off)**, and **One-shot** or
  **Sticky** (the same setting as in Settings).
- It goes back to left click by itself when the game controls close, when the app goes to the background (home,
  another app, the screen off) and when the connection ends or drops. A menu or the notification shade doesn't reset
  it.
- The armed button also works for a drag in direct mode (press, move, lift: a right-button drag), and on the touchpad
  an armed tap clicks at once (no wait for a double tap).
- **No stuck buttons:** the button that was really pressed is what gets let go, so switching R on or off in the middle
  of a drag, turning the phone, or the connection dropping always lets go of the right button (tested with hundreds of
  random switches).

**The gestures work too, as other ways to right-click:**
| On the stream | Trackpad mode (Moonlight's default, "touchscreen as a trackpad") | Direct mode (touch = click there) |
|---|---|---|
| Tap | Left click (or the R/M button's click) | Left click where you tap (or R/M) |
| Two-finger tap (both lift within 0.4 s, no movement) | Right click | Right click where the first finger is |
| Long press (0.65 s, still; the phone buzzes) | Lift: right click. Move after the buzz: drag (left button, or the R/M button's) | Right button held until you lift (right-drag) |
| Two fingers moving together | Scroll | Scroll |
| Two fingers spreading or closing | Zoom the picture | Zoom the picture |
| Three-finger tap | Opens the phone's keyboard | Opens the phone's keyboard |

One touch engine handles the stream in both modes: a two-finger tap is a right click whichever finger lifts
first, and a long press is a right click (trackpad mode) or a held right button (direct mode). The tests
check both lift orders and both modes.

## Touchpad: the phone as the PC's mouse and keyboard
Remote tab → **Touchpad**. It works at home and away (through Tailscale), with or without a stream.

| On the pad | On the PC |
|---|---|
| Move one finger | Move the pointer |
| Tap | Left click (sent after 0.28 s, in case a second tap follows; the **Left** button clicks at once). With **R** on, a right click at once (see [Right-click button](#right-click-button)) |
| Tap twice | Double click |
| Tap, then touch again and move | Drag (select text, move windows and files); lifting the finger drops |
| Two-finger tap | Right click |
| Long press (0.55 s, one finger still) | Right click (can be switched off) |
| Three-finger tap | Middle click |
| One finger along the right edge | Scroll up/down |
| One finger along the bottom edge | Scroll sideways |
| Two fingers moving | Scroll up/down and sideways (can be switched off) |

- **Buttons under the pad:** **Left**, **Middle**, **Right** (held as long as your finger is on them, so you can drag
  with them too) and **Hold (drag)**, which keeps the left button down until you switch it off or tap the pad.
- **🖱 / R** beside Hold: the next tap on the pad is a right click (or every tap, when sticky); hold it for middle
  click. See [Right-click button](#right-click-button). It goes back to left click when you leave the screen or the
  connection drops.
- **Sideways:** turn the phone and the pad moves to the left with nearly the whole height, and the buttons go to the
  right (Left, Middle and Right grow to fill the space, with Hold, R, ⌨, 🔒, ☀ and the shortcuts under them). Upright
  stays as before. Turning doesn't reconnect; anything held (a drag, Hold) is let go first. In absolute mode the wider
  pad is also closer to the shape of the PC's screen.
- **⌨ Keyboard** opens the phone's keyboard; what you type is typed on the PC (Backspace, Enter, arrows included).
- **🔒 Lock** and **☀** (brightness), beside it: see [Lock and brightness beside ⌨ Keyboard](#lock-and-brightness-beside--keyboard).
- **Shortcuts**, **Scroll**, **Precise** and **✎ Text:** see [Shortcuts](#shortcuts), [Scrolling](#scrolling),
  [Precise and Nudge](#precise-and-nudge) and [Text, clipboard, windows and launcher](#text-clipboard-windows-and-launcher).
- **The bottom row** holds your pinned shortcuts. At first that's Esc, Enter, Tab, Alt+Tab, Start, copy, paste, cut, undo,
  select all, Backspace, Delete, the arrows, the desktop, Alt+F4 and Task Manager.
- **Ctrl+Alt+Del isn't possible from any app.** Windows reserves it for the person at the PC: that's how it makes sure
  the sign-in and security screens are real. The button explains this and offers Task Manager instead.
- **⚙ Settings:** pointer speed (0.2× to 5×), acceleration (fast swipes go further, 0 to 3), **Absolute mode** (the pad
  is the PC's main screen: touch where the pointer should go), long press = right click, the
  [settings for scrolling and buttons](#settings-for-scrolling-and-buttons), and the debug trace.

**The status line** at the top always says what's happening:

| It says | What it means and what to do |
|---|---|
| **Connected · input reaching the PC** (green) | Everything works. |
| **Blocked: the window in front (…) runs as administrator** | Windows doesn't let a normal program click or type into administrator windows (Task Manager, installers, some settings). Click another window at the PC, or see [Run as administrator](SECURITY-DESIGN.md#run-pocketpc-as-administrator-off-by-default). |
| **Blocked: the PC shows a Windows security screen** | An administrator prompt, the lock screen or the Ctrl+Alt+Del screen. No app can click there; answer it at the PC. |
| **Paused: someone is using the PC's own mouse or keyboard** | Your own input always wins. The touchpad works again a few seconds after it stops. |
| **Off: phone input is switched off on the PC** | Switched off in Safety, or by the emergency hotkey. Switch it on in Remote tab → **Phone control & safety**. |
| **Off: PocketPC on the PC started in safe mode** | Start it normally from the tray menu. |
| **Unlock with your passkey…** / **Confirm with passkey** | See [Passkey lock](SECURITY-DESIGN.md#passkey-lock). |
| **Connection to … lost: reconnecting… (every button was let go)** | The phone reconnects by itself. |

Below the status line: which network the phone uses (**Home network**, **Tailscale over mobile data** or **Tailscale
over another Wi-Fi**), how long the PC takes to answer, and the mobile data used.

**Nothing stays held:**
- the PC lets go of every button and key the phone held when the connection drops, when it hears nothing from the phone
  for 2 s (the phone sends a ping every 0.5 s while connected), when the PC's own mouse or keyboard is used, on the
  emergency hotkey, and when the session ends;
- the phone lets go before it disconnects, when the screen goes away, when input is blocked, and when the Hold toggle
  goes off;
- every press is followed by its release, also when the connection is cut mid-drag: CI checks on Windows that the left
  button isn't held after the connection drops in the middle of a drag.

**Debug trace** (⚙ → **Debug trace**, off by default): the pad shows the last lines, and every line also goes to the
phone's log. For each event: the touch (time), "sent", when the PC got it, how long the PC took, the result
(`injected`, or the reason it was blocked), the round trip and the window in front. That's the whole path from your
finger to Windows, with timestamps.

## Scrolling
You don't need two fingers. All of these scroll the same way, on the touchpad and over the stream:

| Way | How | Where |
|---|---|---|
| **Scroll strips** | Slide a finger along the right edge of the pad (left edge when left-handed); the bottom edge scrolls sideways. A tap on a strip does nothing | On for the touchpad. Over the stream there's one strip for up and down, off until you switch it on |
| **Scroll mode** | **Scroll** on the touchpad, **⇅** at the top of the stream. One finger scrolls anywhere, taps still click. Tap again to go back | Both |
| **▲ ▼ buttons** | Tap for one step. Hold to keep going, faster and faster for 3 seconds | Off until you switch them on |
| **Two fingers** | As before, but calmer: a small dead zone first, then smoothed movement | Both. It can be switched off on the touchpad |

- **Smooth** is the default. **Step by step** sends whole notches like a mouse wheel, for programs that need them.
- **Keep rolling after a flick:** the page rolls on and slows down. The next touch stops it, and that touch doesn't click.
- A scroll that is clearly vertical (or sideways) stays that way until you lift your finger.
- With Ctrl on, scrolling zooms in most programs. With Shift on, many scroll sideways.

## Shortcuts
Open them with **Shortcuts** on the touchpad, or **Ctrl** at the top of a stream. They open beside the pad or the picture, so you
can keep working next to them. From top to bottom:

1. **Ctrl, Shift, Alt, Win** and ✕ to close.
2. **Tools**, in a row that slides sideways: keyboard, text box, clipboard, windows, launcher, Precise, Nudge, settings.
3. **The program in front** on the PC, when PocketPC knows it: browsers, OBS Studio, DaVinci Resolve, Discord and File Explorer.
   The set changes by itself when you switch programs.
4. **Common:** Copy, Paste, Cut, Undo, Redo (Ctrl+Y), Select all, Save, Find, New, Close and Reopen tab, Alt+Tab, Alt+F4,
   Desktop (Win+D), Snip screen (Win+Shift+S), Task Manager (Ctrl+Shift+Esc), Start, Esc, Enter, Tab, Backspace, Delete and the
   arrows. **Alt+F4 asks first**, because it closes the window in front.
5. **Yours**, with **+ New**.

**Your own shortcuts.** **+ New** makes one from Ctrl, Shift, Alt, Win and any key, or from up to 8 keys in a row (**Add to
sequence**). You can give it a name, pin it, show it only for the program in front, and have it ask before sending. Hold any button to
pin or unpin it; hold one of yours to edit or delete it. Pins are the row at the bottom of the touchpad. Over the stream that row is off
until you switch it on.

**OBS** has no standard keys for recording, streaming or scenes. In OBS → **Settings** → **Hotkeys**, give them keys no keyboard
has, such as F13 to F24. Then make a shortcut for each here, only for OBS Studio.

### Ctrl, Shift, Alt and Win
| Tap | It looks | It does |
|---|---|---|
| Once | Blue, with a dot | On for the next key, shortcut or click, then off |
| Twice, quickly | Amber, with 🔒 | On until you tap it again |

- They also work with your phone's keyboard: lock Ctrl and type **z** to undo. During a stream this works for letters,
  digits, space and - + = , . and anything else is typed as it is.
- They work with clicks and drags (Ctrl+click, Shift+click, Ctrl+drag) and with scrolling. Scrolling leaves a one-time modifier on;
  the next key or click uses it up.
- **They're never held on the PC while nothing happens.** The key goes down just before what you do and up right after. A locked one
  stays down 1.2 s longer, so Alt locked and Tab, Tab, Tab walks through the windows.
- **They go off by themselves**, on the phone and on the PC, when you close the panel, when the app leaves the front and when the
  connection drops. The PC also lets go on its own ([Nothing stays held](#touchpad-the-phone-as-the-pcs-mouse-and-keyboard)).

## Text, clipboard, windows and launcher
- **✎ Text** opens a box to write or dictate a sentence, then **Send** types it on the PC, accents and emoji included. **⏎** sends
  Enter. With **Type along live**, each letter goes to the PC as you write, and corrections are corrected there too.
- **📋 Phone → PC** puts the phone's copied text on the PC's clipboard, up to 15,000 characters. Paste it there yourself.
- **📋 PC → phone** does the opposite, up to 100,000 characters. Nothing is copied by itself, in either direction. Only text is
  copied. What a password manager marks as private stays on the PC, and the phone says so.
- **Windows** lists the open windows. Tap one to bring it to the front, also when it's minimized.
- **Launcher** opens apps, websites and files you pinned. Add an app (from the PC's Start menu) or a website on the phone. For a file
  or folder, right-click the PocketPC icon near the clock on the PC → **Pin a file to the phone's quick launcher…**. Hold an
  entry to remove it.

These need the PC to be paired with PocketPC. During a stream, reading the PC's clipboard, listing its windows and adding to the
launcher ask for your passkey if you haven't used it in the last 2 minutes. With the touchpad open they don't: you already confirmed there.

## Precise and Nudge
- **Precise** moves the pointer at a quarter of your speed, without acceleration, until you switch it off.
- **Nudge** shows four arrows. Each tap moves the pointer one pixel; hold one to keep going. On the touchpad that's exactly one
  pixel. During a stream Windows' own pointer speed applies, so it can be more.

## Settings for scrolling and buttons
⚙ on the touchpad, or **Ctrl** → **⚙ Settings** during a stream. Most are shared by both.

| Setting | Choices |
|---|---|
| Scrolling | Speed (0.25× to 4×), step by step, reverse, keep rolling after a flick, two fingers (touchpad), strips, ▲ ▼ buttons, pinch to zoom (stream) |
| Button size | Normal, Large, Largest |
| Left-handed | The scroll strip, the ▲ ▼ buttons and the panel move to the left; on a sideways touchpad the pad and the buttons change sides. Left, Middle and Right keep their order |
| Where the buttons are | Touchpad held upright: above the pad. Stream: at the bottom of the screen |
| Visibility (stream) | 30 % to 100 %. **✕ Exit** can't be hidden |
| Pinned shortcuts over the stream | Off or on |
| Vibrate on clicks and shortcuts | On or off |
| Show what was sent | A short note such as "Ctrl+Z", on or off |
| Mouse pointer on the PC | Normal, or bigger while the phone controls the PC. Your own size comes back 8 s after the last phone leaves, on the emergency hotkey, when PocketPC closes, and after a crash at the next start |

Resetting the input settings on the phone also resets these, but keeps your own shortcuts.

## On-screen controller does nothing
1. **On the desktop:** a gamepad does nothing there. Use the **Touchpad** (Remote tab), or hold **🎮** → **Switch
   layout** → **Mouse only**.
2. **In a game:** hold **🎮** → **Switch layout** → **FPS / 3D** or **Roblox**: they press real keys and the mouse, so
   they work in any PC game that takes W A S D, with nothing to install. To use the **Gamepad** layout (an Xbox
   controller) instead, the PC needs the virtual gamepad driver **ViGEmBus**. The Remote tab → **Phone control &
   safety** says whether it's installed. To install it:
   - run `install-pc.ps1` again and answer **Y** at "Install ViGEmBus now?", or
   - open Sunshine's web page on the PC (`https://localhost:47990`) → **Troubleshooting** → install ViGEmBus.

   Restart the PC afterwards.
3. **Still nothing in a game:** check that the game accepts an Xbox controller, and look for "ViGEmBus" in Sunshine's
   log (web page → **Troubleshooting** → **Logs**).
