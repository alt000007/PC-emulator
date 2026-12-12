package com.pocketpc.core;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * Turns touches on a {@link GameLayout}'s controls into keys, mouse buttons, mouse movement and wheel notches on the
 * PC. Every control works at the same time (a joystick, a look area and buttons under different fingers).
 * <p>
 * It works out what should be held from every control and makes the PC hold exactly that: it lets go first, then
 * presses what's missing. Nothing new is pressed while {@link Output#mayPress()} says no (input paused, the phone
 * idle, someone using the PC's own mouse or keyboard); whatever the input gate let go of during a pause is pressed
 * again once input flows and the finger is still there, except a toggled button, which turns off instead (no
 * surprise presses). {@link #releaseAll()} lets go of everything and forgets every finger.
 * <p>
 * Not thread-safe: call it from one thread (the UI thread), including {@link #tick} about every 16 ms.
 */
public final class GameControls {

    /** Where the input goes (the stream, through its input gate). */
    public interface Output {
        /** Whether new presses and movement may be sent now (the input gate's answer). */
        boolean mayPress();

        /** Whether the PC holds this key now, as far as the stream knows (the gate may have let go of it). */
        boolean isKeyHeld(int vk);

        boolean isMouseHeld(int button);

        /** @param modifiers Moonlight's modifier bits held with it ({@link GameKeys#MOD_SHIFT}...) */
        void keyDown(int vk, int modifiers);

        void keyUp(int vk, int modifiers);

        void mouseDown(int button);

        void mouseUp(int button);

        /** Relative movement, positive x right, positive y down. */
        void mouseMove(int dx, int dy);

        /** Wheel notches, positive up. */
        void scroll(int notches);

        /** A chat button: open the phone's keyboard. */
        void openKeyboard();
    }

    /** How long a tap holds its keys (games miss shorter presses). */
    static final long TAP_MILLIS = 60;
    /** Mouse movement per dp of finger movement at sensitivity 1. */
    static final float LOOK_COUNTS_PER_DP = 2.0f;
    /** A look finger has to move this far (dp) before it counts as a drag (and holds the drag button). */
    static final float LOOK_SLOP_DP = 6f;
    /** A look touch shorter than this that didn't drag is a tap (a click, when the area clicks). */
    static final long LOOK_TAP_MILLIS = 250;
    /** A direction is pressed when the stick points within ~67° of it, and let go beyond ~72°. */
    static final float DIRECTION_PRESS = 0.38f;
    static final float DIRECTION_RELEASE = 0.30f;
    /** Once pressed, a direction stays until the stick is back inside 80 % of the dead zone (no flicker). */
    static final float DEAD_ZONE_RELEASE = 0.8f;
    /** Sprint is let go this much inside the ring. */
    static final float SPRINT_RELEASE_MARGIN = 0.05f;

    private final Output out;
    private GameLayout layout = new GameLayout();
    private final Map<String, State> states = new HashMap<>();
    /** Keys and mouse buttons this engine pressed on the PC, in the order pressed. */
    private final LinkedHashSet<Integer> sentKeys = new LinkedHashSet<>();
    private final LinkedHashSet<Integer> sentButtons = new LinkedHashSet<>();
    /** Short presses in progress (taps, and look-area clicks). */
    private final List<Tap> taps = new ArrayList<>();
    /** Keys and buttons to let go of before pressing them again (a second tap while the first still holds). */
    private final Set<Integer> retapKeys = new HashSet<>();
    private final Set<Integer> retapButtons = new HashSet<>();
    private int pendingScroll;

    private static final class Tap {
        final String owner;
        final List<GameKeys.Key> keys;
        final long until;

        Tap(String owner, List<GameKeys.Key> keys, long until) {
            this.owner = owner;
            this.keys = keys;
            this.until = until;
        }
    }

    private static final class State {
        final GameLayout.Control control;
        /** A finger is on it. */
        boolean down;
        long downAt;
        // Buttons
        boolean toggled;
        /** The toggle's keys were all held on the PC (so their disappearing means the gate let go). */
        boolean toggleHeld;
        boolean repeatDown;
        long nextFlip;
        // Joysticks
        float sx;
        float sy;
        boolean up;
        boolean dn;
        boolean left;
        boolean right;
        boolean sprint;
        // Look areas
        float travelled;
        boolean dragging;
        float heldX;
        float heldY;
        float carryX;
        float carryY;

        State(GameLayout.Control control) {
            this.control = control;
        }
    }

    public GameControls(Output out) {
        this.out = out;
    }

    /** Uses another layout: everything the old one held is let go first. */
    public void setLayout(GameLayout newLayout) {
        releaseAll();
        layout = newLayout;
        states.clear();
        for (GameLayout.Control c : newLayout.controls) {
            states.put(c.id, new State(c));
        }
    }

    public GameLayout layout() {
        return layout;
    }

    // ---- Buttons ----

    /** A finger went down on a button. */
    public void buttonDown(String id, long now) {
        State s = state(id, GameLayout.Type.BUTTON);
        if (s == null || s.down) {
            return;
        }
        s.down = true;
        s.downAt = now;
        GameLayout.Control c = s.control;
        if (c.phoneKeyboard) {
            out.openKeyboard();
        }
        List<GameKeys.Key> held = heldKeys(c);
        switch (effectiveBehavior(c)) {
            case TAP:
                scrollFor(c);
                if (!held.isEmpty()) {
                    startTap(id, held, now);
                }
                break;
            case TOGGLE:
                // Turning on while input is paused would press it later by surprise: it stays off then.
                if (s.toggled || out.mayPress()) {
                    s.toggled = !s.toggled;
                    s.toggleHeld = false;
                    if (s.toggled) {
                        scrollFor(c);
                    }
                }
                break;
            case REPEAT:
                scrollFor(c);
                s.repeatDown = true;
                s.nextFlip = now + halfPeriod(c);
                break;
            case HOLD:
            default:
                scrollFor(c);
                break;
        }
        apply();
    }

    /** The finger left a button (or the touch was cancelled). */
    public void buttonUp(String id, long now) {
        State s = state(id, GameLayout.Type.BUTTON);
        if (s == null || !s.down) {
            return;
        }
        s.down = false;
        s.repeatDown = false;
        apply();
    }

    // ---- Joysticks ----

    /**
     * Where the finger holds a joystick: x and y from -1 to 1 of its radius (y positive downwards). The first call
     * puts the finger on it.
     */
    public void stick(String id, float x, float y, long now) {
        State s = state(id, GameLayout.Type.JOYSTICK);
        if (s == null) {
            return;
        }
        if (!s.down) {
            s.down = true;
            s.downAt = now;
        }
        float m = (float) Math.hypot(x, y);
        if (m > 1f) {
            x /= m;
            y /= m;
            m = 1f;
        }
        s.sx = x;
        s.sy = y;
        GameLayout.Control c = s.control;
        boolean anyHeld = s.up || s.dn || s.left || s.right;
        boolean active = anyHeld ? m > c.deadZone * DEAD_ZONE_RELEASE : m > c.deadZone;
        if (!active) {
            s.up = s.dn = s.left = s.right = false;
        } else {
            float nx = x / m;
            float ny = y / m;
            s.up = ny < -(s.up ? DIRECTION_RELEASE : DIRECTION_PRESS);
            s.dn = ny > (s.dn ? DIRECTION_RELEASE : DIRECTION_PRESS);
            s.left = nx < -(s.left ? DIRECTION_RELEASE : DIRECTION_PRESS);
            s.right = nx > (s.right ? DIRECTION_RELEASE : DIRECTION_PRESS);
        }
        s.sprint = c.sprint && active && (s.sprint ? m >= c.sprintAt - SPRINT_RELEASE_MARGIN : m >= c.sprintAt);
        apply();
    }

    /** The finger left the joystick: it springs back to the middle. */
    public void stickUp(String id, long now) {
        State s = state(id, GameLayout.Type.JOYSTICK);
        if (s == null || !s.down) {
            return;
        }
        s.down = false;
        s.sx = s.sy = 0;
        s.up = s.dn = s.left = s.right = s.sprint = false;
        apply();
    }

    // ---- Look areas ----

    public void lookDown(String id, long now) {
        State s = state(id, GameLayout.Type.LOOK);
        if (s == null || s.down) {
            return;
        }
        s.down = true;
        s.downAt = now;
        s.travelled = 0;
        s.dragging = false;
        s.heldX = s.heldY = 0;
        s.carryX = s.carryY = 0;
    }

    /** The look finger moved by this many dp (positive x right, positive y down). */
    public void lookMove(String id, float dxDp, float dyDp, long now) {
        State s = state(id, GameLayout.Type.LOOK);
        if (s == null || !s.down) {
            return;
        }
        GameLayout.Control c = s.control;
        s.travelled += (float) Math.hypot(dxDp, dyDp);
        if (!s.dragging) {
            if (s.travelled < LOOK_SLOP_DP) {
                if (c.dragButton != null) {
                    // Hold back the first few dp until the drag button is down, so the camera turns instead of the
                    // pointer moving.
                    s.heldX += dxDp;
                    s.heldY += dyDp;
                    return;
                }
            } else {
                s.dragging = true;
                if (c.dragButton != null) {
                    apply(); // press the drag button first
                    dxDp += s.heldX;
                    dyDp += s.heldY;
                    s.heldX = s.heldY = 0;
                }
            }
        }
        if (!out.mayPress()) {
            s.carryX = s.carryY = 0;
            return;
        }
        float scale = c.sensitivity * LOOK_COUNTS_PER_DP;
        float mx = dxDp * scale + s.carryX;
        float my = (c.invertY ? -dyDp : dyDp) * scale + s.carryY;
        int ix = (int) mx; // toward zero; the rest carries over so slow movement isn't lost
        int iy = (int) my;
        s.carryX = mx - ix;
        s.carryY = my - iy;
        if (ix != 0 || iy != 0) {
            out.mouseMove(ix, iy);
        }
    }

    public void lookUp(String id, long now) {
        State s = state(id, GameLayout.Type.LOOK);
        if (s == null || !s.down) {
            return;
        }
        boolean tap = !s.dragging && now - s.downAt <= LOOK_TAP_MILLIS;
        s.down = false;
        s.dragging = false;
        if (tap && s.control.tapClick) {
            List<GameKeys.Key> click = new ArrayList<>();
            click.add(GameKeys.byName("MouseLeft"));
            startTap(id, click, now);
        }
        apply();
    }

    // ---- Time, release, state ----

    /** Ends taps and steps rapid fire; call about every 16 ms while the controls are shown. */
    public void tick(long now) {
        for (int i = taps.size() - 1; i >= 0; i--) {
            if (now >= taps.get(i).until) {
                taps.remove(i);
            }
        }
        for (State s : states.values()) {
            if (s.down && s.control.type == GameLayout.Type.BUTTON && effectiveBehavior(s.control) == GameLayout.Behavior.REPEAT
                    && now >= s.nextFlip) {
                s.repeatDown = !s.repeatDown; // one step per tick, so every press gets a release
                long next = s.nextFlip + halfPeriod(s.control); // keeps the rate even between 16 ms ticks
                s.nextFlip = next < now ? now + halfPeriod(s.control) : next;
                if (s.repeatDown) {
                    scrollFor(s.control);
                }
            }
        }
        apply();
    }

    /**
     * Lets go of everything on the PC and forgets every finger and toggle (the controls were hidden or edited, the
     * layout changed, the stream ended). A finger still on the glass does nothing until it touches down again.
     */
    public void releaseAll() {
        for (State s : states.values()) {
            s.down = false;
            s.toggled = false;
            s.toggleHeld = false;
            s.repeatDown = false;
            s.sx = s.sy = 0;
            s.up = s.dn = s.left = s.right = s.sprint = false;
            s.dragging = false;
        }
        taps.clear();
        retapKeys.clear();
        retapButtons.clear();
        pendingScroll = 0;
        apply();
        // Whatever is still marked as ours (the gate already let go of it) is forgotten too.
        sentKeys.clear();
        sentButtons.clear();
    }

    /** Whether a control looks pressed (finger on it, toggled on, or a tap in progress). */
    public boolean isLit(String id) {
        State s = states.get(id);
        if (s == null) {
            return false;
        }
        if (s.down || s.toggled) {
            return true;
        }
        for (Tap t : taps) {
            if (t.owner.equals(id)) {
                return true;
            }
        }
        return false;
    }

    /** Whether a button is toggled on. */
    public boolean isToggled(String id) {
        State s = states.get(id);
        return s != null && s.toggled;
    }

    /** Where a joystick's knob is (x, y from -1 to 1), for drawing. */
    public float[] knob(String id) {
        State s = states.get(id);
        return s == null ? new float[]{0, 0} : new float[]{s.sx, s.sy};
    }

    /** Whether a joystick holds its sprint key now. */
    public boolean isSprinting(String id) {
        State s = states.get(id);
        return s != null && s.sprint;
    }

    /** Whether anything is held on the PC because of these controls. */
    public boolean isHolding() {
        return !sentKeys.isEmpty() || !sentButtons.isEmpty();
    }

    // ---- Making the PC hold what the controls ask for ----

    private void apply() {
        LinkedHashSet<Integer> wantKeys = new LinkedHashSet<>();
        LinkedHashSet<Integer> wantButtons = new LinkedHashSet<>();

        // A toggled button whose keys the input gate let go of (a pause, the phone idle) turns off: it isn't pressed
        // again by itself later.
        for (State s : states.values()) {
            if (s.toggled && s.toggleHeld) {
                for (GameKeys.Key k : heldKeys(s.control)) {
                    if (!isHeld(k)) {
                        s.toggled = false;
                        s.toggleHeld = false;
                        break;
                    }
                }
            }
        }

        for (State s : states.values()) {
            GameLayout.Control c = s.control;
            switch (c.type) {
                case BUTTON: {
                    boolean want;
                    switch (effectiveBehavior(c)) {
                        case HOLD:
                            want = s.down;
                            break;
                        case TOGGLE:
                            want = s.toggled;
                            break;
                        case REPEAT:
                            want = s.down && s.repeatDown;
                            break;
                        default:
                            want = false; // taps are below
                            break;
                    }
                    if (want) {
                        addKeys(heldKeys(c), wantKeys, wantButtons);
                    }
                    break;
                }
                case JOYSTICK: {
                    boolean wasd = c.directions == GameLayout.Directions.WASD;
                    if (s.up) {
                        wantKeys.add(wasd ? (int) 'W' : GameKeys.VK_UP);
                    }
                    if (s.left) {
                        wantKeys.add(wasd ? (int) 'A' : GameKeys.VK_LEFT);
                    }
                    if (s.dn) {
                        wantKeys.add(wasd ? (int) 'S' : GameKeys.VK_DOWN);
                    }
                    if (s.right) {
                        wantKeys.add(wasd ? (int) 'D' : GameKeys.VK_RIGHT);
                    }
                    if (s.sprint && c.sprintKey != null) {
                        List<GameKeys.Key> sprint = new ArrayList<>();
                        sprint.add(c.sprintKey);
                        addKeys(sprint, wantKeys, wantButtons);
                    }
                    break;
                }
                case LOOK:
                    if (s.down && s.dragging && c.dragButton != null) {
                        wantButtons.add(c.dragButton.code);
                    }
                    break;
                default:
                    break;
            }
        }
        for (Tap t : taps) {
            addKeys(t.keys, wantKeys, wantButtons);
        }

        // Let go first: keys before modifiers, so a combo ends cleanly.
        List<Integer> keyOrder = new ArrayList<>(sentKeys);
        java.util.Collections.reverse(keyOrder);
        releaseKeys(keyOrder, wantKeys, false);
        releaseKeys(keyOrder, wantKeys, true);
        for (Integer b : new ArrayList<>(sentButtons)) {
            if (!wantButtons.contains(b) || retapButtons.contains(b)) {
                if (out.isMouseHeld(b)) {
                    out.mouseUp(b);
                }
                sentButtons.remove(b);
            }
        }
        retapKeys.clear();
        retapButtons.clear();

        // Then press what's wanted and not held: modifiers first.
        if (out.mayPress()) {
            pressKeys(wantKeys, true);
            pressKeys(wantKeys, false);
            for (Integer b : wantButtons) {
                if (!out.isMouseHeld(b)) {
                    out.mouseDown(b);
                }
                if (out.isMouseHeld(b)) {
                    sentButtons.add(b);
                }
            }
            if (pendingScroll != 0) {
                out.scroll(pendingScroll);
            }
        }
        pendingScroll = 0;

        // Remember which toggles are really held now.
        for (State s : states.values()) {
            if (s.toggled && !s.toggleHeld) {
                boolean all = true;
                for (GameKeys.Key k : heldKeys(s.control)) {
                    all &= isHeld(k);
                }
                s.toggleHeld = all && !heldKeys(s.control).isEmpty();
            }
        }
    }

    private void releaseKeys(List<Integer> order, Set<Integer> wanted, boolean modifiers) {
        for (Integer k : order) {
            if (GameKeys.isModifier(k) != modifiers || !sentKeys.contains(k)) {
                continue;
            }
            if (!wanted.contains(k) || retapKeys.contains(k)) {
                sentKeys.remove(k);
                if (out.isKeyHeld(k)) {
                    out.keyUp(k, modifiersHeld());
                }
            }
        }
    }

    private void pressKeys(Set<Integer> wanted, boolean modifiers) {
        for (Integer k : wanted) {
            if (GameKeys.isModifier(k) != modifiers) {
                continue;
            }
            if (!out.isKeyHeld(k)) {
                out.keyDown(k, modifiersHeld() | GameKeys.modifierBit(k));
            }
            if (out.isKeyHeld(k)) {
                sentKeys.add(k);
            }
        }
    }

    /** The modifier bits of the keys this engine holds now. */
    private int modifiersHeld() {
        int m = 0;
        for (Integer k : sentKeys) {
            m |= GameKeys.modifierBit(k);
        }
        return m;
    }

    private void startTap(String owner, List<GameKeys.Key> keys, long now) {
        for (int i = taps.size() - 1; i >= 0; i--) {
            if (taps.get(i).owner.equals(owner)) {
                taps.remove(i);
                // Still held from the last tap: let go and press again, or the second tap would be lost.
                for (GameKeys.Key k : keys) {
                    if (k.kind == GameKeys.Kind.KEY) {
                        retapKeys.add(k.code);
                    } else if (k.kind == GameKeys.Kind.MOUSE) {
                        retapButtons.add(k.code);
                    }
                }
            }
        }
        taps.add(new Tap(owner, keys, now + TAP_MILLIS));
    }

    private void scrollFor(GameLayout.Control c) {
        for (GameKeys.Key k : c.keys) {
            if (k.kind == GameKeys.Kind.WHEEL) {
                pendingScroll += k.code;
            }
        }
    }

    /** A button's keys and mouse buttons (not the wheel, which is a notch per press). */
    private static List<GameKeys.Key> heldKeys(GameLayout.Control c) {
        List<GameKeys.Key> keys = new ArrayList<>();
        for (GameKeys.Key k : c.keys) {
            if (k.kind != GameKeys.Kind.WHEEL) {
                keys.add(k);
            }
        }
        return keys;
    }

    private static void addKeys(List<GameKeys.Key> keys, Set<Integer> wantKeys, Set<Integer> wantButtons) {
        for (GameKeys.Key k : keys) {
            if (k.kind == GameKeys.Kind.KEY) {
                wantKeys.add(k.code);
            } else if (k.kind == GameKeys.Kind.MOUSE) {
                wantButtons.add(k.code);
            }
        }
    }

    private boolean isHeld(GameKeys.Key k) {
        return k.kind == GameKeys.Kind.KEY ? out.isKeyHeld(k.code) : k.kind == GameKeys.Kind.MOUSE && out.isMouseHeld(k.code);
    }

    /**
     * The wheel can't be held: a wheel-only button held down scrolls repeatedly, and toggling it is a single notch.
     */
    static GameLayout.Behavior effectiveBehavior(GameLayout.Control c) {
        if (heldKeys(c).isEmpty()) {
            if (c.behavior == GameLayout.Behavior.HOLD) {
                return GameLayout.Behavior.REPEAT;
            }
            if (c.behavior == GameLayout.Behavior.TOGGLE) {
                return GameLayout.Behavior.TAP;
            }
        }
        return c.behavior;
    }

    private static long halfPeriod(GameLayout.Control c) {
        int rate = Math.max(GameLayout.MIN_REPEAT, Math.min(GameLayout.MAX_REPEAT, c.repeatPerSecond));
        return Math.max(1, 500 / rate);
    }

    private State state(String id, GameLayout.Type type) {
        State s = states.get(id);
        return s != null && s.control.type == type ? s : null;
    }
}
