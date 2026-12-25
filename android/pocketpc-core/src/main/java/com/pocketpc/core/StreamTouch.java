package com.pocketpc.core;

import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Fingers on the stream picture as the PC's mouse (see README, "Right-click button"). Two ways, as Moonlight's setting
 * "Use the touchscreen as a trackpad" says:
 * <ul>
 * <li><b>Trackpad</b> (the default): moving a finger moves the pointer; a tap clicks where the pointer is. Two fingers
 * moving scroll. Hold a finger still ({@link #DRAG_TIME_MS}), then move it to drag.</li>
 * <li><b>Direct</b>: the pointer goes where the finger touches, and a touch clicks there; a second finger scrolls.</li>
 * </ul>
 * In both: <b>two-finger tap = right click</b>, whichever finger lifts first, and <b>long press = right click</b>
 * (trackpad: hold still, then lift; direct: the right button goes down after the hold and stays down until the finger
 * lifts, so you can right-drag). The button a tap presses comes from the {@link ClickMode} (the Right-click button);
 * any click uses up a one-shot right click. A button that was pressed is always let go of as the same button, even if
 * the mode changed meanwhile, so no button can stay stuck.
 * <p>
 * <b>Scroll mode</b> ({@link #setScrollMode}): one finger moving scrolls instead; taps and long presses stay clicks. With
 * a {@link ScrollEngine} set, two fingers scroll through it too (smoother, both ways). <b>Precision mode</b>
 * ({@link #setPrecision}): the trackpad moves the pointer at a quarter of the speed.
 * <p>
 * The thresholds are Moonlight's (pixels of the stream view), so taps, drags and scrolling feel as before. Feed it
 * touches with times in milliseconds, call {@link #tick} at {@link #nextDeadline()}, and {@link #reset} when the stream
 * screen goes away or the connection drops: whatever is held is let go of.
 */
public final class StreamTouch {

    /** What the touches do on the PC. */
    public interface Output {
        /** Direct: the pointer to this point of the picture ({@code width} × {@code height} = the picture as shown). */
        void moveTo(int x, int y, int width, int height);

        /** Trackpad: move the pointer by this much (scaled to a {@link #REFERENCE_WIDTH}-wide picture, as Moonlight). */
        void move(int dx, int dy);

        void button(ClickMode.Button button, boolean down);

        /** Wheel units (120 = one notch); positive scrolls up. */
        void scroll(int amount);

        /** A long press was recognised: the phone gives a short vibration. */
        default void feedback() {
        }
    }

    /** The trackpad's movement is scaled as if the picture were this many pixels wide (Moonlight's). */
    public static final int REFERENCE_WIDTH = 1280;
    public static final int REFERENCE_HEIGHT = 720;

    // Trackpad (Moonlight's values, in view pixels)
    /** A finger that left a box this far around where it touched has moved (no tap). */
    public static final int TAP_MOVEMENT_PX = 20;
    /** ... or that travelled this far in all. */
    public static final int TAP_DISTANCE_PX = 25;
    /** A one-finger touch shorter than this is a tap. */
    public static final long TAP_TIME_MS = 250;
    /** Hold a finger still this long: lifting right-clicks, moving drags. */
    public static final long DRAG_TIME_MS = 650;
    static final int TRACKPAD_SCROLL_FACTOR = 5;

    // Direct (Moonlight's values)
    /** Hold a finger still this long: the right button goes down. */
    public static final long LONG_PRESS_MS = 650;
    static final int LONG_PRESS_PX = 30;
    /** A tap this soon after another one, this close, stays on the first one's spot (so a double click works). */
    static final long DOUBLE_TAP_MS = 250;
    static final int DOUBLE_TAP_PX = 60;
    /** For this long after touching, small movements don't move the pointer (steadier clicks). */
    public static final long DEAD_ZONE_MS = 100;
    static final int DEAD_ZONE_PX = 20;
    static final int DIRECT_SCROLL_FACTOR = 3;

    // Both
    /** A tap's button goes up this much later (games that poll the mouse would miss a shorter click). */
    public static final long CLICK_RELEASE_MS = 100;
    /** Both fingers of a two-finger tap must have lifted this soon after the first one touched. */
    public static final long TWO_FINGER_TAP_MS = 400;

    private static final class Finger {
        final int startX;
        final int startY;
        /** Where the pointer movement is measured from (lags while the scaled movement rounds to nothing). */
        int lastX;
        int lastY;
        /** Where the finger was last reported. */
        int rawX;
        int rawY;
        double travelled;
        boolean moved;

        Finger(int x, int y) {
            startX = x;
            startY = y;
            lastX = x;
            lastY = y;
            rawX = x;
            rawY = y;
        }
    }

    /** Two fingers must move this far (dp) together before the page does. */
    static final float SCROLL_DEAD_ZONE_DP = 8;

    private final Output output;
    private final ClickMode clickMode;
    private ScrollEngine scroller;
    private float density = 1;
    private boolean scrollMode;
    private boolean precision;
    /** This gesture scrolls through the engine. */
    private boolean scrolling;
    /** This touch only stopped a rolling page: lifting clicks nothing. */
    private boolean swallowTap;
    private boolean trackpad;
    private int viewWidth = REFERENCE_WIDTH;
    private int viewHeight = REFERENCE_HEIGHT;

    private final Map<Integer, Finger> fingers = new LinkedHashMap<>();
    private long now;
    /** The finger that touched first in this gesture. */
    private int firstId = -1;
    /** The finger that moves the pointer (the first one, or the one left after it lifted). */
    private int primary = -1;
    private int maxFingers;
    private long gestureStart;
    /** Some finger of this gesture moved: it is no tap. */
    private boolean gestureMoved;
    /** Three fingers (the keyboard gesture) or pan mode: nothing more from this touch until all fingers lift. */
    private boolean ignoring;
    /** Direct: a second finger came down; the first one no longer clicks or moves. */
    private boolean multi;

    // Trackpad
    private long dragAt;
    private boolean holdReady;
    private boolean dragging;

    // Direct
    private long tapDownAt;
    private long longPressAt;
    private boolean longPressDone;
    private int lastDownX;
    private int lastDownY;
    private long lastDownTime;
    private int lastUpX;
    private int lastUpY;
    private long lastUpTime = Long.MIN_VALUE / 4;

    /** The button held on the PC right now (it is let go of as this button), or null. */
    private ClickMode.Button held;
    /** A tap's button waiting to go up, and when. */
    private ClickMode.Button pendingUp;
    private long pendingUpAt;

    public StreamTouch(Output output, ClickMode clickMode, boolean trackpad) {
        this.output = output;
        this.clickMode = clickMode;
        this.trackpad = trackpad;
    }

    /** The picture's size on the phone, in pixels (direct mode maps onto it; trackpad movement is scaled by it). */
    public void setViewSize(int width, int height) {
        viewWidth = Math.max(1, width);
        viewHeight = Math.max(1, height);
    }

    /** Scrolling goes through this from now on. @param density pixels per dp */
    public void setScroller(ScrollEngine value, float density) {
        scroller = value;
        this.density = density > 0 ? density : 1;
    }

    /** One finger scrolls instead of moving the pointer (needs {@link #setScroller}). */
    public void setScrollMode(boolean on) {
        if (on != scrollMode) {
            reset();
            scrollMode = on;
        }
    }

    public boolean isScrollMode() {
        return scrollMode;
    }

    /** The trackpad moves the pointer slowly, for small targets. */
    public void setPrecision(boolean on) {
        precision = on;
    }

    public boolean isTrackpad() {
        return trackpad;
    }

    /** Switches between trackpad and direct; lets go of everything first. */
    public void setTrackpad(boolean value) {
        if (value != trackpad) {
            reset();
            trackpad = value;
        }
    }

    /** The button held down on the PC right now, or null (no button, or only a tap's that goes up by itself). */
    public ClickMode.Button heldButton() {
        return held;
    }

    /** Whether any finger is on the picture. */
    public boolean isTouching() {
        return !fingers.isEmpty();
    }

    // ---- Touches ----

    /** A finger touched. {@code x}, {@code y}: pixels in the picture (direct mode: from its top-left corner). */
    public void down(long time, int pointerId, int x, int y) {
        now = time;
        if (fingers.containsKey(pointerId)) {
            return;
        }
        if (fingers.isEmpty()) {
            startGesture(time, pointerId, x, y);
            return;
        }
        fingers.put(pointerId, new Finger(x, y));
        maxFingers = Math.max(maxFingers, fingers.size());
        if (ignoring) {
            return;
        }
        if (fingers.size() >= 3) {
            // Three fingers: Moonlight's keyboard gesture. This touch does nothing on the PC.
            ignore();
            return;
        }
        if (scrolling) {
            endScroll(time); // one finger was scrolling: another one doesn't change what it means
            ignore();
            return;
        }
        if (trackpad) {
            dragAt = 0;
            holdReady = false;
        } else {
            // Moonlight: a second finger ends what the first one did, and scrolls.
            multi = true;
            tapDownAt = 0;
            longPressAt = 0;
            releaseHeld();
        }
    }

    /** A finger moved. */
    public void move(long time, int pointerId, int x, int y) {
        now = time;
        Finger finger = fingers.get(pointerId);
        if (finger == null) {
            return;
        }
        if (ignoring) {
            finger.rawX = finger.lastX = x;
            finger.rawY = finger.lastY = y;
            return;
        }
        if (scroller != null && scrollThrough(finger, x, y)) {
            return;
        }
        if (trackpad) {
            trackpadMove(finger, pointerId, x, y);
        } else {
            directMove(finger, pointerId, x, y);
        }
    }

    /** A finger lifted at this point. */
    public void up(long time, int pointerId, int x, int y) {
        now = time;
        Finger lifted = fingers.remove(pointerId);
        if (lifted == null) {
            return;
        }
        endScroll(time); // the first finger to lift ends it
        if (!fingers.isEmpty()) {
            if (pointerId == primary) {
                // The finger left goes on moving the pointer, from where it is now.
                primary = fingers.keySet().iterator().next();
            }
            return;
        }
        if (!ignoring && !swallowTap) {
            if (trackpad) {
                trackpadUp(lifted);
            } else {
                directUp(x, y);
            }
        }
        endGesture();
    }

    /** The system took the touches away (a system gesture, a dialog): nothing is clicked, a held button is let go. */
    public void cancel() {
        stopScroll();
        releaseHeld();
        fingers.clear();
        endGesture();
    }

    /**
     * Ignores the rest of this touch (three fingers for the keyboard, pan mode): what it held is let go of, and lifting
     * the fingers clicks nothing.
     */
    public void ignore() {
        stopScroll();
        ignoring = true;
        dragAt = 0;
        holdReady = false;
        tapDownAt = 0;
        longPressAt = 0;
        releaseHeld();
    }

    /** Fires what is due: a tap's button going up, the direct mode's press and long press, the trackpad's hold. */
    public void tick(long time) {
        now = time;
        if (scroller != null) {
            scroller.tick(time);
        }
        if (pendingUp != null && time >= pendingUpAt) {
            flushPendingUp();
        }
        if (ignoring) {
            return;
        }
        if (trackpad) {
            if (dragAt != 0 && time >= dragAt) {
                dragAt = 0;
                Finger finger = fingers.get(primary);
                if (finger != null && !finger.moved && fingers.size() == 1 && maxFingers == 1) {
                    // Held still: lifting now is a right click, moving drags.
                    holdReady = true;
                    output.feedback();
                }
            }
        } else {
            if (tapDownAt != 0 && time >= tapDownAt) {
                tapDownAt = 0;
                if (!multi && fingers.size() == 1) {
                    tapConfirmed();
                }
            }
            if (longPressAt != 0 && time >= longPressAt) {
                longPressAt = 0;
                if (!multi && fingers.size() == 1) {
                    // Moonlight: after a long press the touch is the right button, held until the finger lifts.
                    longPressDone = true;
                    if (held != ClickMode.Button.RIGHT) {
                        releaseHeld();
                        flushPendingUp();
                        press(ClickMode.Button.RIGHT);
                    }
                    clickMode.clicked();
                    output.feedback();
                }
            }
        }
    }

    /** When {@link #tick} should be called next, or -1 when nothing is waiting. */
    public long nextDeadline() {
        long next = -1;
        if (pendingUp != null) {
            next = earliest(next, pendingUpAt);
        }
        if (!ignoring) {
            next = earliest(next, dragAt);
            next = earliest(next, tapDownAt);
            next = earliest(next, longPressAt);
        }
        if (scroller != null && scroller.nextDeadline() >= 0) {
            next = earliest(next, scroller.nextDeadline());
        }
        return next;
    }

    /**
     * The stream screen goes away, the connection drops or the overlay closes: a waiting button-up is sent now, whatever
     * is held is let go of, and every finger is forgotten.
     */
    public void reset() {
        stopScroll();
        flushPendingUp();
        releaseHeld();
        fingers.clear();
        endGesture();
    }

    // ---- Scrolling through the engine ----

    /** Whether this movement is scrolling (and was sent as such). */
    private boolean scrollThrough(Finger finger, int x, int y) {
        boolean two = fingers.size() == 2 && maxFingers == 2 && !dragging;
        boolean one = scrollMode && fingers.size() == 1 && maxFingers == 1 && !dragging && !holdReady && held == null;
        if (!two && !one) {
            return false;
        }
        if (!finger.moved) {
            finger.travelled += distance(x - finger.rawX, y - finger.rawY);
            if (Math.abs(x - finger.startX) > TAP_MOVEMENT_PX || Math.abs(y - finger.startY) > TAP_MOVEMENT_PX
                    || finger.travelled >= TAP_DISTANCE_PX) {
                finger.moved = true;
                gestureMoved = true;
            }
        }
        if (one && !finger.moved) {
            finger.rawX = x;
            finger.rawY = y;
            return true; // may still be a tap or a long press
        }
        if (!scrolling) {
            scrolling = true;
            dragAt = 0;
            tapDownAt = 0;
            longPressAt = 0;
            if (one) {
                swallowTap = true; // lifting after a scroll clicks nothing
                if (!trackpad) {
                    moveTo(lastDownX, lastDownY); // what is under the finger scrolls
                }
                scroller.begin(now, ScrollEngine.axisOf(x - finger.startX, y - finger.startY), 0);
            } else {
                scroller.begin(now, ScrollEngine.Axis.AUTO, SCROLL_DEAD_ZONE_DP);
            }
        }
        double share = two ? 0.5 : 1;
        scroller.drag(now, (x - finger.rawX) / density * share, (y - finger.rawY) / density * share);
        finger.rawX = finger.lastX = x;
        finger.rawY = finger.lastY = y;
        return true;
    }

    private void endScroll(long time) {
        if (scrolling) {
            scrolling = false;
            scroller.end(time);
        }
    }

    private void stopScroll() {
        scrolling = false;
        if (scroller != null) {
            scroller.stop();
        }
    }

    // ---- Trackpad ----

    private void trackpadMove(Finger finger, int pointerId, int x, int y) {
        if (x == finger.rawX && y == finger.rawY) {
            return;
        }
        if (!finger.moved) {
            finger.travelled += distance(x - finger.rawX, y - finger.rawY);
            if (Math.abs(x - finger.startX) > TAP_MOVEMENT_PX || Math.abs(y - finger.startY) > TAP_MOVEMENT_PX
                    || finger.travelled >= TAP_DISTANCE_PX) {
                finger.moved = true;
                gestureMoved = true;
                if (pointerId == primary) {
                    dragAt = 0;
                }
            }
        }
        finger.rawX = x;
        finger.rawY = y;
        if (pointerId != primary) {
            finger.lastX = x;
            finger.lastY = y;
            return;
        }
        if (holdReady && !dragging) {
            if (!finger.moved) {
                // After the hold the pointer stays put, so a right click lands where it was held.
                finger.lastX = x;
                finger.lastY = y;
                return;
            }
            // Held still, then moved: a drag, from where the pointer was held, with the button a tap would press.
            holdReady = false;
            dragging = true;
            flushPendingUp();
            press(clickMode.take());
        }

        double speed = precision ? TouchpadGestures.PRECISION : 1;
        int dx = scaled(x - finger.lastX, speed * REFERENCE_WIDTH / viewWidth);
        int dy = scaled(y - finger.lastY, speed * REFERENCE_HEIGHT / viewHeight);
        if (fingers.size() == 2) {
            // Two fingers: the first one's movement scrolls, once it left the tap box (Moonlight).
            if (finger.moved && !dragging && dy != 0) {
                output.scroll(dy * TRACKPAD_SCROLL_FACTOR);
            }
        } else if (fingers.size() == 1 && (dx != 0 || dy != 0)) {
            output.move(dx, dy);
        }
        // Moonlight: movements that round to nothing add up until they don't.
        if (dx != 0) {
            finger.lastX = x;
        }
        if (dy != 0) {
            finger.lastY = y;
        }
    }

    private void trackpadUp(Finger lifted) {
        long duration = now - gestureStart;
        if (dragging) {
            releaseHeld();
        } else if (holdReady && maxFingers == 1 && !gestureMoved) {
            // Long press: held still, then lifted.
            click(ClickMode.Button.RIGHT);
            clickMode.clicked();
        } else if (!gestureMoved && !lifted.moved) {
            if (maxFingers == 1 && duration <= TAP_TIME_MS) {
                click(clickMode.take());
            } else if (maxFingers == 2 && duration <= TWO_FINGER_TAP_MS) {
                click(ClickMode.Button.RIGHT);
                clickMode.clicked();
            }
        }
    }

    // ---- Direct ----

    private void directMove(Finger finger, int pointerId, int x, int y) {
        if (multi) {
            if (!finger.moved && distance(x - finger.startX, y - finger.startY) > DEAD_ZONE_PX) {
                finger.moved = true;
                gestureMoved = true;
            }
            // Moonlight: the second finger scrolls; the first one does nothing any more.
            if (pointerId != firstId && y != finger.rawY) {
                output.scroll((y - finger.rawY) * DIRECT_SCROLL_FACTOR);
            }
            finger.rawX = finger.lastX = x;
            finger.rawY = finger.lastY = y;
            return;
        }
        double fromDown = distance(x - lastDownX, y - lastDownY);
        if (fromDown > LONG_PRESS_PX) {
            longPressAt = 0;
        }
        if (fromDown > DEAD_ZONE_PX && !finger.moved) {
            finger.moved = true;
            gestureMoved = true;
        }
        // Movement inside the dead zone right after touching is ignored.
        if (held != null || finger.moved) {
            tapConfirmed();
            moveTo(x, y);
        }
        finger.rawX = finger.lastX = x;
        finger.rawY = finger.lastY = y;
    }

    private void directUp(int x, int y) {
        tapDownAt = 0;
        longPressAt = 0;
        if (multi) {
            if (maxFingers == 2 && now - gestureStart <= TWO_FINGER_TAP_MS && !gestureMoved) {
                // Two-finger tap: a right click where the first finger touched.
                moveTo(lastDownX, lastDownY);
                click(ClickMode.Button.RIGHT);
                clickMode.clicked();
            }
            return;
        }
        if (held != null) {
            releaseHeld();
        } else if (!longPressDone) {
            // Lifted inside the dead zone: press now, where it touched, and let go a moment later.
            tapConfirmed();
            if (held != null) {
                pendingUp = held;
                pendingUpAt = now + CLICK_RELEASE_MS;
                held = null;
            }
        }
        lastUpX = x;
        lastUpY = y;
        lastUpTime = now;
    }

    /** Direct: the touch is a click (or the start of a drag): the pointer goes there and the button goes down. */
    private void tapConfirmed() {
        if (held != null || longPressDone || multi) {
            return;
        }
        tapDownAt = 0;
        if (lastDownTime - lastUpTime > DOUBLE_TAP_MS
                || distance(lastDownX - lastUpX, lastDownY - lastUpY) > DOUBLE_TAP_PX) {
            // Not right after a tap nearby: go there. (A double click stays on the first tap's spot.)
            moveTo(lastDownX, lastDownY);
        }
        flushPendingUp();
        press(clickMode.take());
    }

    private void moveTo(int x, int y) {
        int cx = Math.max(0, Math.min(viewWidth, x));
        int cy = Math.max(0, Math.min(viewHeight, y));
        output.moveTo(cx, cy, viewWidth, viewHeight);
    }

    // ---- Shared ----

    private void startGesture(long time, int pointerId, int x, int y) {
        swallowTap = scroller != null && scroller.stop();
        fingers.put(pointerId, new Finger(x, y));
        firstId = pointerId;
        primary = pointerId;
        maxFingers = 1;
        gestureStart = time;
        gestureMoved = false;
        ignoring = false;
        multi = false;
        holdReady = false;
        dragging = false;
        longPressDone = false;
        if (trackpad) {
            dragAt = swallowTap ? 0 : time + DRAG_TIME_MS;
        } else {
            lastDownX = x;
            lastDownY = y;
            lastDownTime = time;
            // In Scroll mode the touch only becomes a click once it lifts.
            tapDownAt = scrollMode && scroller != null ? 0 : time + DEAD_ZONE_MS;
            longPressAt = time + LONG_PRESS_MS;
        }
    }

    private void endGesture() {
        swallowTap = false;
        firstId = -1;
        primary = -1;
        maxFingers = 0;
        gestureMoved = false;
        ignoring = false;
        multi = false;
        dragAt = 0;
        holdReady = false;
        dragging = false;
        tapDownAt = 0;
        longPressAt = 0;
        longPressDone = false;
    }

    /** A click: the button goes down now and up {@link #CLICK_RELEASE_MS} later. */
    private void click(ClickMode.Button button) {
        flushPendingUp();
        output.button(button, true);
        pendingUp = button;
        pendingUpAt = now + CLICK_RELEASE_MS;
    }

    private void press(ClickMode.Button button) {
        held = button;
        output.button(button, true);
    }

    private void releaseHeld() {
        dragging = false;
        if (held != null) {
            ClickMode.Button button = held;
            held = null;
            output.button(button, false);
        }
    }

    private void flushPendingUp() {
        if (pendingUp != null) {
            ClickMode.Button button = pendingUp;
            pendingUp = null;
            output.button(button, false);
        }
    }

    private static int scaled(int delta, double factor) {
        int value = (int) Math.round(Math.abs(delta) * factor);
        return delta < 0 ? -value : value;
    }

    private static double distance(int dx, int dy) {
        return Math.sqrt((double) dx * dx + (double) dy * dy);
    }

    private static long earliest(long current, long candidate) {
        if (candidate == 0) {
            return current;
        }
        return current < 0 || candidate < current ? candidate : current;
    }
}
