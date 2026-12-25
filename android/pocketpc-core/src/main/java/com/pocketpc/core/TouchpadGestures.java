package com.pocketpc.core;

import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Turns fingers on the phone's touchpad into mouse actions for the PC (no Android classes, so it is unit tested):
 * <ul>
 * <li><b>Tap</b> = left click. It is sent after {@link #DOUBLE_TAP_MS} so that a second touch can still turn it into a
 * double click or a drag.</li>
 * <li><b>Double tap</b> = double click. <b>Tap, then touch again and move</b> = drag (left button held until the finger
 * lifts): selecting text, moving windows and files.</li>
 * <li><b>Two-finger tap</b> = right click; <b>three-finger tap</b> = middle click.</li>
 * <li><b>Long press</b> (one finger, still, {@link #LONG_PRESS_MS}) = right click, if switched on.</li>
 * <li><b>Two fingers moving</b> = scroll, up/down and sideways. Content follows the fingers, like on the phone,
 * unless {@link Settings#reverseScroll}.</li>
 * <li><b>One finger moving</b> = pointer, scaled by {@link Settings#speed} and, for fast swipes,
 * {@link Settings#acceleration}. In {@link Settings#absolute} mode the touchpad is the PC's screen instead: the
 * pointer goes where the finger is.</li>
 * <li><b>Hold</b> ({@link #setHold}) keeps the left button down until switched off or the next tap.</li>
 * <li><b>Scroll mode</b> ({@link #setScrollMode}): one finger moving scrolls instead of moving the pointer; taps still
 * click. Both ways to scroll go through a {@link ScrollEngine} once one is set ({@link #setScroller}): smoother, with a
 * dead zone and momentum.</li>
 * <li><b>Precision mode</b> ({@link Settings#precision}): a quarter of the speed and no acceleration, for small
 * targets.</li>
 * <li>The <b>Right-click button</b> ({@link #setClickMode}): while it has a right (or middle) click armed, a tap clicks
 * that button at once (no waiting for a double tap). Any click uses up a one-shot right click.</li>
 * </ul>
 * Feed it touch events with the time in milliseconds, call {@link #tick} at {@link #nextDeadline()}, and call
 * {@link #reset} when the touchpad goes away: a held button is always let go.
 */
public final class TouchpadGestures {
    /** A touch shorter than this, that didn't move, is a tap. */
    public static final long TAP_MAX_MS = 280;
    /** Lifting two or three fingers takes a little longer. */
    public static final long MULTI_TAP_MAX_MS = 400;
    /** Time after a tap in which a second touch makes it a double click or a drag. */
    public static final long DOUBLE_TAP_MS = 280;
    public static final long LONG_PRESS_MS = 550;
    /** A finger that moved less than this (dp) didn't move: taps survive a little shake. */
    public static final float SLOP_DP = 9f;
    /** Two taps further apart than this (dp, absolute mode) are two single clicks. */
    public static final float DOUBLE_TAP_SLOP_DP = 40f;
    /** PC pixels per dp of finger movement at speed 1, before acceleration. */
    public static final double BASE_GAIN = 1.6;
    /** Wheel units (120 = one notch) per dp of two-finger movement. */
    public static final double SCROLL_UNITS_PER_DP = 3.0;
    /** Precision mode: this much of the normal speed. */
    public static final double PRECISION = 0.25;
    /** Two fingers must move this far (dp) before the page does. */
    static final float SCROLL_DEAD_ZONE_DP = 8;

    /** Scrolling is sent in steps of at least this many wheel units (fewer, larger messages). */
    public static final int SCROLL_STEP = 10;

    /** What the touchpad does on the PC. */
    public interface Output {
        void move(int dx, int dy);

        /** Absolute mode: 0..1 on each axis of the PC's screen. */
        void moveTo(double x, double y);

        void click(TouchpadConnection.Button button, int count);

        void button(TouchpadConnection.Button button, boolean down);

        /** Wheel units: positive {@code vertical} scrolls up, positive {@code horizontal} right. */
        void scroll(int vertical, int horizontal);

        /** A long press or a drag started: the phone gives a short vibration. */
        default void feedback() {
        }

        /** The Hold toggle went off by itself (a tap let go). */
        default void holdChanged(boolean held) {
        }
    }

    /** The person's touchpad settings. */
    public static final class Settings {
        /** Pointer speed, 0.2 to 5. */
        public double speed = 1.0;
        /** Extra speed for fast swipes, 0 (none) to 3. */
        public double acceleration = 1.0;
        /** The touchpad is the PC's screen: the pointer goes where the finger is. */
        public boolean absolute;
        public boolean longPressRightClick = true;
        public boolean reverseScroll;
        /** Two fingers moving scroll. */
        public boolean twoFingerScroll = true;
        /** Slow and steady, for small targets. In absolute mode the pad moves the pointer from where it is meanwhile. */
        public boolean precision;
    }

    private enum Mode { NONE, POINTER, SCROLL, DRAG, IGNORE }

    private static final class Finger {
        final float startX;
        final float startY;
        float lastX;
        float lastY;
        long lastTime;

        Finger(float x, float y, long time) {
            startX = x;
            startY = y;
            lastX = x;
            lastY = y;
            lastTime = time;
        }
    }

    private final Output output;
    private final Settings settings;
    private final float density;
    private final Map<Integer, Finger> fingers = new LinkedHashMap<>();
    private float width = 1;
    private float height = 1;

    private Mode mode = Mode.NONE;
    private int maxFingers;
    private long gestureStart;
    private boolean moved;
    private boolean longPressDone;
    private long longPressAt;
    /** A tap whose click waits for a possible second touch. */
    private long pendingClickAt;
    private float lastTapX;
    private float lastTapY;
    /** This touch came right after a tap: moving makes it a drag, lifting a double click. */
    private boolean secondTouch;
    private boolean hold;
    private double restX;
    private double restY;
    private double scrollRestV;
    private double scrollRestH;
    private ClickMode clickMode;
    private ScrollEngine scroller;
    private boolean scrollMode;
    /** This touch only stopped a rolling page: lifting clicks nothing. */
    private boolean swallowTap;

    /** @param density pixels per dp of the phone's screen (Android: DisplayMetrics.density) */
    public TouchpadGestures(Output output, Settings settings, float density) {
        this.output = output;
        this.settings = settings;
        this.density = density > 0 ? density : 1;
    }

    /** The touchpad's size in pixels (absolute mode maps it onto the PC's screen). */
    public void setSize(float widthPx, float heightPx) {
        width = Math.max(1, widthPx);
        height = Math.max(1, heightPx);
    }

    /** The Right-click button's state: which button a tap presses (null: always left). */
    public void setClickMode(ClickMode value) {
        clickMode = value;
    }

    /** Scrolling goes through this from now on (null: as it always did, without smoothing). */
    public void setScroller(ScrollEngine value) {
        scroller = value;
    }

    /** One finger scrolls instead of moving the pointer. */
    public void setScrollMode(boolean on) {
        if (on != scrollMode) {
            stopScroll();
            scrollMode = on;
        }
    }

    public boolean isScrollMode() {
        return scrollMode;
    }

    /** Whether any finger is on the pad. */
    public boolean isTouching() {
        return !fingers.isEmpty();
    }

    /** Stops scrolling at once, a flick's roll included. */
    public void stopScroll() {
        if (scroller != null) {
            scroller.stop();
        }
    }

    /** The current touch clicks nothing when it lifts (it stopped a rolling page). */
    public void ignoreTap() {
        swallowTap = true;
        longPressAt = 0;
    }

    public boolean isHolding() {
        return hold;
    }

    /** The Hold toggle: keeps the left button down (drag and select with single-finger moves) until switched off. */
    public void setHold(boolean on) {
        if (on == hold) {
            return;
        }
        flushPendingClick();
        hold = on;
        output.button(TouchpadConnection.Button.LEFT, on);
    }

    /** A finger touched the touchpad (the first or another one). */
    public void down(long time, int pointerId, float x, float y) {
        if (fingers.isEmpty()) {
            startGesture(time, x, y);
        } else if (mode != Mode.DRAG) {
            // A second or third finger: this is a scroll or a multi-finger tap; an earlier tap is just a click.
            flushPendingClick();
            secondTouch = false;
            longPressAt = 0;
            if (mode == Mode.POINTER || (mode == Mode.SCROLL && fingers.size() == 1)) {
                stopScroll();
                mode = Mode.IGNORE; // a finger added mid-move: don't guess, wait for all to lift
            }
        }
        fingers.put(pointerId, new Finger(x, y, time));
        maxFingers = Math.max(maxFingers, fingers.size());
    }

    /** A finger moved. */
    public void move(long time, int pointerId, float x, float y) {
        Finger finger = fingers.get(pointerId);
        if (finger == null) {
            return;
        }
        if (!moved && distanceDp(x - finger.startX, y - finger.startY) > SLOP_DP) {
            moved = true;
            longPressAt = 0;
        }

        if (maxFingers == 1 && fingers.size() == 1) {
            if (!moved || longPressDone || mode == Mode.IGNORE) {
                return; // not yet past the slop: a tap may still come (the movement so far is sent once past it)
            }
            if (mode == Mode.NONE && scrollMode && scroller != null && !secondTouch && !hold) {
                mode = Mode.SCROLL;
                scroller.begin(time, ScrollEngine.axisOf(x - finger.startX, y - finger.startY), 0); // the slop was the dead zone
                finger.lastX = x;
                finger.lastY = y;
                return;
            }
            if (mode == Mode.SCROLL) {
                engineScroll(finger, time, x, y, 1);
                return;
            }
            if (mode == Mode.NONE) {
                if (secondTouch) {
                    mode = Mode.DRAG;
                    secondTouch = false;
                    output.button(TouchpadConnection.Button.LEFT, true);
                    output.feedback();
                } else {
                    mode = Mode.POINTER;
                }
            }
            pointer(finger, time, x, y);
        } else if (maxFingers == 2 && fingers.size() == 2 && scroller != null && mode != Mode.DRAG) {
            // From the first movement on: the engine has its own dead zone, measured between the fingers, so one finger
            // that only rests doesn't scroll.
            if (settings.twoFingerScroll && mode != Mode.IGNORE) {
                if (mode != Mode.SCROLL) {
                    mode = Mode.SCROLL;
                    scroller.begin(time, ScrollEngine.Axis.AUTO, SCROLL_DEAD_ZONE_DP);
                }
                engineScroll(finger, time, x, y, 0.5);
            }
        } else if (maxFingers == 2 && fingers.size() == 2 && moved && mode != Mode.DRAG) {
            mode = Mode.SCROLL;
            scroll(finger, x, y);
        } else if (mode == Mode.DRAG && pointerId == fingers.keySet().iterator().next()) {
            pointer(finger, time, x, y); // extra fingers during a drag are ignored; the first one keeps dragging
        } else {
            finger.lastX = x;
            finger.lastY = y;
            finger.lastTime = time;
        }
    }

    /** A finger lifted. */
    public void up(long time, int pointerId) {
        Finger lifted = fingers.remove(pointerId);
        if (lifted != null && mode == Mode.SCROLL && scroller != null) {
            scroller.end(time); // the first finger to lift ends it, so the other one can't pull the page back
        }
        if (lifted == null || !fingers.isEmpty()) {
            return;
        }

        long duration = time - gestureStart;
        if (mode == Mode.DRAG) {
            output.button(TouchpadConnection.Button.LEFT, false);
        } else if (!longPressDone && !moved && mode != Mode.IGNORE && !swallowTap) {
            if (maxFingers == 1) {
                if (secondTouch) {
                    output.click(TouchpadConnection.Button.LEFT, 2);
                } else if (duration <= TAP_MAX_MS) {
                    if (hold) {
                        hold = false;
                        output.button(TouchpadConnection.Button.LEFT, false);
                        output.holdChanged(false);
                    } else if (clickMode != null && clickMode.isActive()) {
                        // The Right-click button armed another button: click it now (no double tap with it).
                        output.click(wire(clickMode.take()), 1);
                    } else {
                        pendingClickAt = time + DOUBLE_TAP_MS;
                        lastTapX = lifted.startX;
                        lastTapY = lifted.startY;
                    }
                }
            } else if (duration <= MULTI_TAP_MAX_MS) {
                output.click(maxFingers == 2 ? TouchpadConnection.Button.RIGHT : TouchpadConnection.Button.MIDDLE, 1);
                usedClickMode();
            }
        }
        endGesture();
    }

    /** The system took the touches away (a system gesture, a dialog): this touch clicks nothing, a drag is let go. */
    public void cancel() {
        if (mode == Mode.DRAG) {
            output.button(TouchpadConnection.Button.LEFT, false);
        }
        stopScroll();
        fingers.clear();
        endGesture();
    }

    /** Fires what is due: the delayed single click, the long press. */
    public void tick(long time) {
        if (scroller != null) {
            scroller.tick(time);
        }
        if (pendingClickAt != 0 && time >= pendingClickAt && fingers.isEmpty()) {
            pendingClickAt = 0;
            output.click(TouchpadConnection.Button.LEFT, 1);
        }
        if (longPressAt != 0 && time >= longPressAt && fingers.size() == 1 && maxFingers == 1 && !moved) {
            longPressAt = 0;
            longPressDone = true;
            output.click(TouchpadConnection.Button.RIGHT, 1);
            usedClickMode();
            output.feedback();
        }
    }

    /** When {@link #tick} should be called next, or -1 when nothing is waiting. */
    public long nextDeadline() {
        long next = -1;
        if (pendingClickAt != 0) {
            next = pendingClickAt;
        }
        if (longPressAt != 0 && (next < 0 || longPressAt < next)) {
            next = longPressAt;
        }
        long scroll = scroller == null ? -1 : scroller.nextDeadline();
        if (scroll >= 0 && (next < 0 || scroll < next)) {
            next = scroll;
        }
        return next;
    }

    /** The touchpad goes away (screen left, connection lost): a waiting click is sent, held buttons let go. */
    public void reset() {
        if (mode == Mode.DRAG) {
            output.button(TouchpadConnection.Button.LEFT, false);
        }
        stopScroll();
        fingers.clear();
        flushPendingClick();
        endGesture();
        if (hold) {
            hold = false;
            output.button(TouchpadConnection.Button.LEFT, false);
            output.holdChanged(false);
        }
    }

    // ---- Internals ----

    private void startGesture(long time, float x, float y) {
        swallowTap = scroller != null && scroller.stop();
        boolean afterTap = pendingClickAt != 0 && time < pendingClickAt;
        if (afterTap && settings.absolute && distanceDp(x - lastTapX, y - lastTapY) > DOUBLE_TAP_SLOP_DP) {
            flushPendingClick(); // somewhere else on the screen: the earlier tap was a single click there
            afterTap = false;
        }
        if (afterTap) {
            pendingClickAt = 0; // the second touch decides: double click or drag
        } else {
            flushPendingClick();
        }
        secondTouch = afterTap;
        gestureStart = time;
        maxFingers = 0;
        moved = false;
        longPressDone = false;
        mode = Mode.NONE;
        restX = 0;
        restY = 0;
        scrollRestV = 0;
        scrollRestH = 0;
        longPressAt = settings.longPressRightClick && !afterTap && !hold && !swallowTap ? time + LONG_PRESS_MS : 0;
        if (absolute()) {
            output.moveTo(clamp(x / width), clamp(y / height));
        }
    }

    private boolean absolute() {
        return settings.absolute && !settings.precision;
    }

    private void endGesture() {
        swallowTap = false;
        mode = Mode.NONE;
        maxFingers = 0;
        moved = false;
        longPressAt = 0;
        longPressDone = false;
        secondTouch = false;
    }

    /** A two- or three-finger tap or a long press clicked: an armed one-shot button counts as used. */
    private void usedClickMode() {
        if (clickMode != null) {
            clickMode.clicked();
        }
    }

    private static TouchpadConnection.Button wire(ClickMode.Button button) {
        switch (button) {
            case RIGHT:
                return TouchpadConnection.Button.RIGHT;
            case MIDDLE:
                return TouchpadConnection.Button.MIDDLE;
            default:
                return TouchpadConnection.Button.LEFT;
        }
    }

    private void flushPendingClick() {
        if (pendingClickAt != 0) {
            pendingClickAt = 0;
            output.click(TouchpadConnection.Button.LEFT, 1);
        }
    }

    private void pointer(Finger finger, long time, float x, float y) {
        if (absolute()) {
            finger.lastX = x;
            finger.lastY = y;
            finger.lastTime = time;
            output.moveTo(clamp(x / width), clamp(y / height));
            return;
        }
        float dxPx = x - finger.lastX;
        float dyPx = y - finger.lastY;
        long dt = Math.max(1, time - finger.lastTime);
        finger.lastX = x;
        finger.lastY = y;
        finger.lastTime = time;

        double gain = gain(distanceDp(dxPx, dyPx) / dt);
        restX += dxPx / density * gain;
        restY += dyPx / density * gain;
        int dx = (int) restX;
        int dy = (int) restY;
        restX -= dx;
        restY -= dy;
        if (dx != 0 || dy != 0) {
            output.move(dx, dy);
        }
    }

    /** PC pixels per dp: speed, plus up to {@link Settings#acceleration} times more for fast swipes. */
    double gain(double dpPerMs) {
        double speed = Math.max(0.2, Math.min(5, settings.speed));
        if (settings.precision) {
            return BASE_GAIN * PRECISION * speed;
        }
        double accel = Math.max(0, Math.min(3, settings.acceleration));
        double boost = Math.max(0, Math.min(2.5, dpPerMs - 0.3));
        return BASE_GAIN * speed * (1 + accel * boost);
    }

    private void engineScroll(Finger finger, long time, float x, float y, double share) {
        float dx = x - finger.lastX;
        float dy = y - finger.lastY;
        finger.lastX = x;
        finger.lastY = y;
        finger.lastTime = time;
        scroller.drag(time, dx / density * share, dy / density * share);
    }

    private void scroll(Finger finger, float x, float y) {
        float dx = x - finger.lastX;
        float dy = y - finger.lastY;
        finger.lastX = x;
        finger.lastY = y;
        // Each finger's movement counts for its share: two fingers moving together move the middle point by that much.
        double share = 1.0 / fingers.size();
        double direction = settings.reverseScroll ? -1 : 1;
        // Natural: fingers up (dy < 0) move the content up = scroll down (negative wheel); fingers left scroll right.
        scrollRestV += dy / density * share * SCROLL_UNITS_PER_DP * direction;
        scrollRestH += -dx / density * share * SCROLL_UNITS_PER_DP * direction;
        int v = (int) scrollRestV;
        int h = (int) scrollRestH;
        if (Math.abs(v) < SCROLL_STEP) {
            v = 0;
        }
        if (Math.abs(h) < SCROLL_STEP) {
            h = 0;
        }
        if (v != 0 || h != 0) {
            scrollRestV -= v;
            scrollRestH -= h;
            output.scroll(v, h);
        }
    }

    private float distanceDp(float dxPx, float dyPx) {
        return (float) Math.sqrt(dxPx * dxPx + dyPx * dyPx) / density;
    }

    private static double clamp(double value) {
        return Math.max(0, Math.min(1, value));
    }
}
