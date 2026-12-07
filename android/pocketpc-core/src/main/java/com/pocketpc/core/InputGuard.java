package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;

/**
 * The one gate every bit of input the phone sends to the PC while streaming passes through (mouse, keyboard, the
 * on-screen controller, touch). It remembers what is held down on the PC because of the phone, so it can always let
 * go of it:
 * <ul>
 * <li><b>Real local input wins.</b> When the PC says someone is using its own mouse or keyboard
 * ({@link #PAUSE_LOCAL_INPUT}), everything the phone holds is released and new presses and movement are dropped until
 * the PC is quiet again.</li>
 * <li><b>Nothing stays held.</b> Pausing for any reason (the app leaves the screen, the stream ends, the controller
 * layout is being edited, the PC switched phone input off) releases every held mouse button, key, touch and the
 * on-screen controller's sticks, triggers and buttons.</li>
 * <li><b>Idle release.</b> When the person hasn't touched the phone for {@link #getIdleReleaseMillis()} (5 s by
 * default) anything still held is released, and generated movement (a stuck stick moving the mouse) is dropped until
 * they touch it again. A finger resting on the screen ({@link #setFingersOnScreen}), holding a stick or a button of
 * the on-screen controller perfectly still, is someone using the phone: it is never idle.</li>
 * <li>Letting go is always allowed: a release (button up, key up, neutral controller, touch up) is never dropped.</li>
 * </ul>
 * Thread-safe. The {@link Sink} is called outside the lock with the raw "let go" packets.
 */
public final class InputGuard {

    /** Sends a release straight to the PC (bypassing the guard). */
    public interface Sink {
        void mouseButtonUp(byte button);

        void keyUp(short keyCode, byte modifiers, byte flags);

        /** All sticks centred, triggers and buttons released; the controller stays plugged in. */
        void controllerNeutral(short controllerNumber, short activeGamepadMask);

        /** Lifts every touch and pen contact. */
        void touchCancelAll();
    }

    /** Milliseconds on a monotonic clock. */
    public interface Clock {
        long millis();
    }

    /** Someone used the PC's own mouse or keyboard (the PC tells the phone). */
    public static final String PAUSE_LOCAL_INPUT = "local_input";
    /** Phone input is switched off on the PC (emergency hotkey, safe mode, or by hand). */
    public static final String PAUSE_BLOCKED = "blocked_by_pc";
    /** The stream isn't on the phone's screen (another app, the screen went off, the stream is ending). */
    public static final String PAUSE_BACKGROUND = "background";
    /** The on-screen controller's layout is being edited: touches don't go to the PC. */
    public static final String PAUSE_LAYOUT = "editing_layout";
    /** Waiting for the person to confirm a just-enabled on-screen controller. */
    public static final String PAUSE_CONFIRM = "confirm";

    public static final long DEFAULT_IDLE_RELEASE_MS = 5000;
    public static final long MIN_IDLE_RELEASE_MS = 1000;
    public static final long MAX_IDLE_RELEASE_MS = 60000;

    private static final class Key {
        final byte modifiers;
        final byte flags;

        Key(byte modifiers, byte flags) {
            this.modifiers = modifiers;
            this.flags = flags;
        }
    }

    private static final class Release {
        final List<Byte> buttons = new ArrayList<>();
        final Map<Short, Key> keys = new LinkedHashMap<>();
        final Map<Short, Short> controllers = new LinkedHashMap<>();
        boolean touches;

        boolean isEmpty() {
            return buttons.isEmpty() && keys.isEmpty() && controllers.isEmpty() && !touches;
        }
    }

    private final Sink sink;
    private final Clock clock;
    private final Object lock = new Object();

    private final Set<Byte> buttons = new TreeSet<>();
    private final Map<Short, Key> keys = new LinkedHashMap<>();
    private final Map<Short, Short> controllers = new LinkedHashMap<>();
    private final Set<Integer> touches = new TreeSet<>();
    private final Set<String> pauseReasons = new LinkedHashSet<>();

    private long lastActivity;
    private int fingersOnScreen;
    private long idleReleaseMs = DEFAULT_IDLE_RELEASE_MS;
    private boolean idleReleaseControllers;
    private int releaseCount;
    private String lastReleaseReason;

    public InputGuard(Sink sink, Clock clock) {
        this.sink = sink;
        this.clock = clock;
        this.lastActivity = clock.millis();
    }

    /** The person did something on the phone (touch, key, controller). Every input event the app receives counts. */
    public void noteUserActivity() {
        synchronized (lock) {
            lastActivity = clock.millis();
        }
    }

    /**
     * How many fingers are on the stream screen right now (from every touch event the screen gets, before the stream
     * or the on-screen controller handles it). A finger held still sends no events, but it is not idle.
     */
    public void setFingersOnScreen(int count) {
        synchronized (lock) {
            fingersOnScreen = Math.max(0, count);
            lastActivity = clock.millis();
        }
    }

    /** Movement, scrolling, text: sent unless paused or nobody has touched the phone for the idle time. */
    public boolean allowMotion() {
        synchronized (lock) {
            return pauseReasons.isEmpty() && !idleLocked();
        }
    }

    /** A mouse button press: sent unless paused. */
    public boolean mouseButtonDown(byte button) {
        synchronized (lock) {
            if (!pauseReasons.isEmpty()) {
                return false;
            }
            buttons.add(button);
            return true;
        }
    }

    /** A mouse button release: always sent. */
    public void mouseButtonUp(byte button) {
        synchronized (lock) {
            buttons.remove(button);
        }
    }

    /** A key press: sent unless paused. */
    public boolean keyDown(short keyCode, byte modifiers, byte flags) {
        synchronized (lock) {
            if (!pauseReasons.isEmpty()) {
                return false;
            }
            keys.put(keyCode, new Key(modifiers, flags));
            return true;
        }
    }

    /** A key release: always sent. */
    public void keyUp(short keyCode) {
        synchronized (lock) {
            keys.remove(keyCode);
        }
    }

    /**
     * A controller state. A neutral state (nothing pressed, sticks centred) is always sent; anything else is dropped
     * while paused, and for the on-screen controller also while idle.
     */
    public boolean controller(short controllerNumber, short activeGamepadMask, boolean neutral) {
        synchronized (lock) {
            if (neutral) {
                controllers.remove(controllerNumber);
                return true;
            }
            if (!pauseReasons.isEmpty() || (idleReleaseControllers && idleLocked())) {
                return false;
            }
            controllers.put(controllerNumber, activeGamepadMask);
            return true;
        }
    }

    /** A touch or pen contact going down or moving (true) or lifting (false). Lifting is always sent. */
    public boolean touchContact(int pointerId, boolean inContact) {
        synchronized (lock) {
            if (!inContact) {
                touches.remove(pointerId);
                return true;
            }
            if (!pauseReasons.isEmpty()) {
                return false;
            }
            touches.add(pointerId);
            return true;
        }
    }

    /** All touch contacts were cancelled by the phone itself. */
    public void touchesCleared() {
        synchronized (lock) {
            touches.clear();
        }
    }

    /**
     * Whether the on-screen controller is shown, so the controller state comes from fingers on glass: then it is also
     * released when the person stops touching the phone. A real gamepad held perfectly still is left alone.
     */
    public void setIdleReleaseControllers(boolean onScreen) {
        synchronized (lock) {
            idleReleaseControllers = onScreen;
        }
    }

    /** How long without touching the phone before held input is let go (clamped to 1–60 s). */
    public void setIdleReleaseMillis(long millis) {
        synchronized (lock) {
            idleReleaseMs = Math.max(MIN_IDLE_RELEASE_MS, Math.min(MAX_IDLE_RELEASE_MS, millis));
        }
    }

    public long getIdleReleaseMillis() {
        synchronized (lock) {
            return idleReleaseMs;
        }
    }

    /**
     * Pauses (or resumes) input for one reason. Input flows only when no reason is left. Pausing lets go of
     * everything held right away.
     *
     * @return whether input is paused now
     */
    public boolean setPaused(String reason, boolean paused) {
        boolean release;
        synchronized (lock) {
            if (paused) {
                release = pauseReasons.add(reason);
            } else {
                pauseReasons.remove(reason);
                release = false;
                // Coming back: the idle clock starts again, so the first touch isn't treated as stale.
                lastActivity = clock.millis();
            }
        }
        if (release) {
            releaseAll(reason);
        }
        return isPaused();
    }

    public boolean isPaused() {
        synchronized (lock) {
            return !pauseReasons.isEmpty();
        }
    }

    public boolean isPausedFor(String reason) {
        synchronized (lock) {
            return pauseReasons.contains(reason);
        }
    }

    public Set<String> pauseReasons() {
        synchronized (lock) {
            return Collections.unmodifiableSet(new LinkedHashSet<>(pauseReasons));
        }
    }

    /** Call every few hundred ms: lets go of held input once the person stopped touching the phone. */
    public void tick() {
        boolean release;
        boolean controllersToo;
        synchronized (lock) {
            controllersToo = idleReleaseControllers;
            release = idleLocked() && holdingLocked(controllersToo);
        }
        if (release) {
            release("idle", controllersToo);
        }
    }

    /** Lets go of everything the phone holds on the PC. Safe to call any time, from any thread. */
    public void releaseAll(String reason) {
        release(reason, true);
    }

    private void release(String reason, boolean includeControllers) {
        Release release = new Release();
        synchronized (lock) {
            release.buttons.addAll(buttons);
            // Ordinary keys first, modifiers (Shift, Ctrl, Alt, Win) last, like a person letting go.
            List<Short> modifiers = new ArrayList<>();
            for (Map.Entry<Short, Key> key : keys.entrySet()) {
                if (isModifierKey(key.getKey())) {
                    modifiers.add(key.getKey());
                } else {
                    release.keys.put(key.getKey(), key.getValue());
                }
            }
            for (Short modifier : modifiers) {
                release.keys.put(modifier, keys.get(modifier));
            }
            if (includeControllers) {
                release.controllers.putAll(controllers);
                controllers.clear();
            }
            release.touches = !touches.isEmpty();
            buttons.clear();
            keys.clear();
            touches.clear();
            if (!release.isEmpty()) {
                releaseCount++;
                lastReleaseReason = reason;
            }
        }

        for (Byte button : release.buttons) {
            safely(() -> sink.mouseButtonUp(button));
        }
        for (Map.Entry<Short, Key> key : release.keys.entrySet()) {
            safely(() -> sink.keyUp(key.getKey(), (byte) 0, key.getValue().flags));
        }
        for (Map.Entry<Short, Short> controller : release.controllers.entrySet()) {
            safely(() -> sink.controllerNeutral(controller.getKey(), controller.getValue()));
        }
        if (release.touches) {
            safely(sink::touchCancelAll);
        }
    }

    /**
     * Whether this key is held on the PC because of the phone. The on-screen controller's keys mode asks before each
     * press: after a pause let go of it, the key is pressed again while the stick or button is still held.
     */
    public boolean isKeyHeld(short keyCode) {
        synchronized (lock) {
            return keys.containsKey(keyCode);
        }
    }

    /** Whether this mouse button is held on the PC because of the phone. */
    public boolean isMouseButtonHeld(byte button) {
        synchronized (lock) {
            return buttons.contains(button);
        }
    }

    /** Whether anything (button, key, controller, touch) is held on the PC because of the phone. */
    public boolean isHolding() {
        synchronized (lock) {
            return holdingLocked(true);
        }
    }

    /** "buttons=[1] keys=[] controllers=[0] touches=0" (logs and tests). */
    public String describeHeld() {
        synchronized (lock) {
            return "buttons=" + buttons + " keys=" + keys.keySet() + " controllers=" + controllers.keySet()
                    + " touches=" + touches.size();
        }
    }

    /** How many times something held was let go (tests and diagnostics). */
    public int releaseCount() {
        synchronized (lock) {
            return releaseCount;
        }
    }

    public String lastReleaseReason() {
        synchronized (lock) {
            return lastReleaseReason;
        }
    }

    /** Windows virtual-key codes of Shift, Ctrl, Alt and the Windows keys (left, right and generic). */
    static boolean isModifierKey(short keyCode) {
        int vk = keyCode & 0xFF;
        return vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C
                || (vk >= 0xA0 && vk <= 0xA5);
    }

    private boolean idleLocked() {
        return fingersOnScreen == 0 && clock.millis() - lastActivity >= idleReleaseMs;
    }

    private boolean holdingLocked(boolean includeControllers) {
        return !buttons.isEmpty() || !keys.isEmpty() || !touches.isEmpty()
                || (includeControllers && !controllers.isEmpty());
    }

    private static void safely(Runnable action) {
        try {
            action.run();
        } catch (RuntimeException ignored) {
            // A failed send (connection already gone) must not stop the other releases; the PC lets go by itself
            // when the stream ends.
        }
    }
}
