package com.pocketpc.core;

/**
 * The scroll buttons (▲ ▼): a tap scrolls a little; held, they keep scrolling and get faster the longer they are held.
 * In step-by-step mode they send whole wheel notches at the same average speed.
 */
public final class ScrollHold {
    /** Held longer than this, it keeps scrolling. */
    public static final long HOLD_MS = 350;
    /** Wheel units per second when it starts, and once it is at full speed. */
    static final double START_RATE = 480;
    static final double FULL_RATE = 4200;
    /** Time to full speed. */
    static final double RAMP_MS = 3000;
    static final long FRAME_MS = 16;

    private final ScrollEngine.Output output;
    private final ScrollEngine.Settings settings;
    private int directionV;
    private int directionH;
    private long since;
    private long lastTick;
    private long nextTick = -1;
    private double rest;

    public ScrollHold(ScrollEngine.Output output, ScrollEngine.Settings settings) {
        this.output = output;
        this.settings = settings;
    }

    /** A button went down. Up and right are 1, down and left -1. The button's arrow is what happens: "reverse" doesn't apply. */
    public void press(long time, int vertical, int horizontal) {
        directionV = Integer.signum(vertical);
        directionH = Integer.signum(horizontal);
        since = time;
        lastTick = time + HOLD_MS;
        nextTick = time + HOLD_MS;
        rest = 0;
        output.scroll(directionV * ScrollEngine.NOTCH, directionH * ScrollEngine.NOTCH);
    }

    /** It was let go of, or the screen goes away. */
    public void release() {
        nextTick = -1;
        rest = 0;
    }

    public boolean isHeld() {
        return nextTick >= 0;
    }

    public void tick(long time) {
        if (nextTick < 0 || time < nextTick) {
            return;
        }
        rest += rate(time - since - HOLD_MS) * Math.max(0, Math.min(100, time - lastTick)) / 1000.0;
        lastTick = time;
        int unit = settings.stepByStep ? ScrollEngine.NOTCH : ScrollEngine.MIN_STEP;
        int amount = (int) (rest / unit) * unit;
        if (amount > 0) {
            rest -= amount;
            output.scroll(directionV * amount, directionH * amount);
        }
        nextTick = time + FRAME_MS;
    }

    public long nextDeadline() {
        return nextTick;
    }

    /** Units per second after being held this long. */
    double rate(long heldMs) {
        double ramp = Math.max(0, Math.min(1, heldMs / RAMP_MS));
        double speed = Math.max(0.25, Math.min(4, settings.speed));
        return (START_RATE + (FULL_RATE - START_RATE) * ramp * ramp) * speed;
    }
}
