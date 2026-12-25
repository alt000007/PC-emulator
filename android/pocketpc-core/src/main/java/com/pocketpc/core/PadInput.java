package com.pocketpc.core;

/**
 * Splits the touchpad: a strip along the right edge scrolls up and down, one along the bottom scrolls sideways (left
 * and right swap for left-handed use), and everything else is {@link TouchpadGestures}. A finger belongs to where it
 * touched first until it lifts, so scrolling can run past the strip's edge.
 */
public final class PadInput {
    /** How wide the strips are. */
    public static final float STRIP_DP = 40;
    static final float DEAD_ZONE_DP = 3;

    public static final class Settings {
        /** Show and use the scroll strips. */
        public boolean strips = true;
        /** The vertical strip is on the left. */
        public boolean leftHanded;
    }

    private final TouchpadGestures gestures;
    private final ScrollEngine strip;
    private final Settings settings;
    private final float density;
    private float width = 1;
    private float height = 1;
    private int stripFinger = -1;
    private float lastX;
    private float lastY;

    public PadInput(TouchpadGestures gestures, ScrollEngine strip, Settings settings, float density) {
        this.gestures = gestures;
        this.strip = strip;
        this.settings = settings;
        this.density = density > 0 ? density : 1;
    }

    public void setSize(float widthPx, float heightPx) {
        width = Math.max(1, widthPx);
        height = Math.max(1, heightPx);
        gestures.setSize(widthPx, heightPx);
    }

    /** The strip's width in pixels; 0 when the strips are off or the pad is too small for them. */
    public float stripSize() {
        float size = STRIP_DP * density;
        return settings.strips && width > 4 * size && height > 3 * size ? size : 0;
    }

    /** Which strip this point is on, or null: the pad itself. The corner belongs to the vertical one. */
    public ScrollEngine.Axis stripAt(float x, float y) {
        float size = stripSize();
        if (size == 0) {
            return null;
        }
        if (settings.leftHanded ? x < size : x >= width - size) {
            return ScrollEngine.Axis.VERTICAL;
        }
        return y >= height - size ? ScrollEngine.Axis.HORIZONTAL : null;
    }

    /** Whether a finger scrolls on a strip now, or its flick still rolls. */
    public boolean isStripScrolling() {
        return stripFinger >= 0 || strip.isCoasting();
    }

    public void down(long time, int id, float x, float y) {
        boolean rolling = strip.stop(); // any touch stops a flick
        ScrollEngine.Axis axis = stripFinger < 0 && !gestures.isTouching() ? stripAt(x, y) : null;
        if (axis != null) {
            gestures.stopScroll();
            stripFinger = id;
            lastX = x;
            lastY = y;
            strip.begin(time, axis, DEAD_ZONE_DP);
            return;
        }
        gestures.down(time, id, x, y);
        if (rolling) {
            gestures.ignoreTap(); // the touch only stopped the scrolling
        }
    }

    public void move(long time, int id, float x, float y) {
        if (id == stripFinger) {
            strip.drag(time, (x - lastX) / density, (y - lastY) / density);
            lastX = x;
            lastY = y;
        } else {
            gestures.move(time, id, x, y);
        }
    }

    public void up(long time, int id) {
        if (id == stripFinger) {
            stripFinger = -1;
            strip.end(time);
        } else {
            gestures.up(time, id);
        }
    }

    public void cancel() {
        stripFinger = -1;
        strip.stop();
        gestures.cancel();
    }

    public void tick(long time) {
        strip.tick(time);
        gestures.tick(time);
    }

    public long nextDeadline() {
        long a = strip.nextDeadline();
        long b = gestures.nextDeadline();
        return a < 0 ? b : b < 0 ? a : Math.min(a, b);
    }

    public void reset() {
        stripFinger = -1;
        strip.stop();
        gestures.reset();
    }
}
