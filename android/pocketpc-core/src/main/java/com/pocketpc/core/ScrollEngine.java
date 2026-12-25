package com.pocketpc.core;

import java.util.ArrayDeque;

/**
 * Turns a finger's movement into scrolling on the PC (see docs/CONTROLS.md, "Scrolling"), the same way for the scroll
 * strips, Scroll mode and two fingers:
 * <ul>
 * <li>A small dead zone first, so a resting finger doesn't scroll; the movement after it counts from there (no jump).</li>
 * <li><b>Smooth</b> (the default): the movement is spread over a few hundredths of a second, so a shaky finger or a late
 * touch event doesn't show as a jump. Nothing is lost: what the finger moved is what the PC scrolls.</li>
 * <li><b>Step by step</b>: whole notches, like a mouse wheel.</li>
 * <li><b>Momentum</b>: after a flick it rolls on and slows down; the next touch stops it.</li>
 * <li>A clearly vertical (or sideways) movement stays on that axis until the finger lifts.</li>
 * </ul>
 * Wheel units: 120 is one notch; positive vertical scrolls up, positive horizontal right. Feed it movement in dp with
 * times in milliseconds, call {@link #tick} at {@link #nextDeadline()} and {@link #stop} when the screen goes away.
 */
public final class ScrollEngine {

    /** Where the scrolling goes. */
    public interface Output {
        void scroll(int vertical, int horizontal);
    }

    /** The person's scroll settings, shared by every way to scroll. */
    public static final class Settings {
        /** 0.25 to 4. */
        public double speed = 1.0;
        /** Whole wheel notches instead of smooth scrolling. */
        public boolean stepByStep;
        /** The page moves against the finger (like dragging a scroll bar) instead of with it. */
        public boolean reverse;
        /** Roll on after a flick. Never in step-by-step. */
        public boolean momentum = true;
    }

    /** Which way a gesture may scroll. */
    public enum Axis { VERTICAL, HORIZONTAL, AUTO }

    /** Wheel units per dp of finger movement at speed 1. */
    public static final double UNITS_PER_DP = 3.0;
    public static final int NOTCH = 120;
    /** Smooth scrolling is sent in steps of at least this many units. */
    static final int MIN_STEP = 10;
    /** How long the movement is spread out. */
    static final double SMOOTH_MS = 35;
    static final long FRAME_MS = 16;
    /** Momentum: how fast it slows down, and when it starts and ends (units per ms). */
    static final double COAST_MS = 330;
    static final double COAST_START = 0.9;
    static final double COAST_END = 0.06;
    static final double COAST_MAX = 12;
    /** The finger's speed is measured over this long before it lifted. */
    static final long SPEED_WINDOW_MS = 90;
    /** One axis moved this many times more than the other: stay on it. */
    static final double AXIS_RATIO = 1.7;

    private static final class Sample {
        final long time;
        final double v;
        final double h;

        Sample(long time, double v, double h) {
            this.time = time;
            this.v = v;
            this.h = h;
        }
    }

    private final Output output;
    private final Settings settings;
    private final ArrayDeque<Sample> samples = new ArrayDeque<>();

    private boolean dragging;
    private boolean started;
    private Axis axis = Axis.AUTO;
    private double deadZoneDp;
    private double beforeX;
    private double beforeY;
    /** Moved by the finger, not sent yet. */
    private double restV;
    private double restH;
    private double coastV;
    private double coastH;
    private long lastPump;
    private long nextTick = -1;

    public ScrollEngine(Output output, Settings settings) {
        this.output = output;
        this.settings = settings;
    }

    /** A finger (or two) may start scrolling. @param deadZoneDp how far it must move first */
    public void begin(long time, Axis axis, double deadZoneDp) {
        stop();
        dragging = true;
        this.axis = axis;
        this.deadZoneDp = Math.max(0, deadZoneDp);
        lastPump = time;
    }

    /** The axis a movement clearly follows, or AUTO (both) for a diagonal one. */
    public static Axis axisOf(double dx, double dy) {
        if (Math.abs(dy) >= Math.abs(dx) * AXIS_RATIO) {
            return Axis.VERTICAL;
        }
        return Math.abs(dx) >= Math.abs(dy) * AXIS_RATIO ? Axis.HORIZONTAL : Axis.AUTO;
    }

    /** Whether the movement has left the dead zone. */
    public boolean isScrolling() {
        return started;
    }

    /** Whether it rolls on after a flick now. */
    public boolean isCoasting() {
        return coastV != 0 || coastH != 0;
    }

    /** The finger moved by this much (dp; down and right are positive). */
    public void drag(long time, double dxDp, double dyDp) {
        if (!dragging) {
            return;
        }
        double dx = dxDp;
        double dy = dyDp;
        if (!started) {
            beforeX += axis == Axis.VERTICAL ? 0 : dx;
            beforeY += axis == Axis.HORIZONTAL ? 0 : dy;
            double distance = Math.hypot(beforeX, beforeY);
            if (distance <= deadZoneDp) {
                return;
            }
            started = true;
            lastPump = time;
            // Only what lies beyond the dead zone: the page starts moving without a jump.
            double beyond = (distance - deadZoneDp) / distance;
            dx = beforeX * beyond;
            dy = beforeY * beyond;
            if (axis == Axis.AUTO) {
                axis = axisOf(beforeX, beforeY);
            }
        }
        // The page follows the finger: finger up (dy < 0) scrolls down (negative wheel), finger left scrolls right.
        double gain = UNITS_PER_DP * speed() * (settings.reverse ? -1 : 1);
        double v = axis == Axis.HORIZONTAL ? 0 : dy * gain;
        double h = axis == Axis.VERTICAL ? 0 : -dx * gain;
        restV += v;
        restH += h;
        samples.addLast(new Sample(time, v, h));
        while (!samples.isEmpty() && time - samples.peekFirst().time > SPEED_WINDOW_MS) {
            samples.removeFirst();
        }
        pump(time);
    }

    /** The finger lifted: the rest is sent, and a flick rolls on. */
    public void end(long time) {
        if (!dragging) {
            return;
        }
        dragging = false;
        if (!started) {
            stop();
            return;
        }
        started = false;
        if (settings.stepByStep) {
            stop();
            return;
        }
        double v = 0;
        double h = 0;
        long first = time;
        for (Sample s : samples) {
            if (time - s.time <= SPEED_WINDOW_MS) {
                v += s.v;
                h += s.h;
                first = Math.min(first, s.time);
            }
        }
        samples.clear();
        double span = Math.max(FRAME_MS, time - first);
        if (settings.momentum && Math.hypot(v, h) / span >= COAST_START) {
            coastV = limit(v / span);
            coastH = limit(h / span);
        }
        nextTick = time + FRAME_MS;
        lastPump = time;
    }

    /** Stops at once, momentum included; nothing more is sent. Returns whether it was still rolling. */
    public boolean stop() {
        boolean rolling = isCoasting();
        dragging = false;
        started = false;
        samples.clear();
        beforeX = 0;
        beforeY = 0;
        restV = 0;
        restH = 0;
        coastV = 0;
        coastH = 0;
        nextTick = -1;
        return rolling;
    }

    public void tick(long time) {
        if (nextTick < 0 || time < nextTick) {
            return;
        }
        if (isCoasting()) {
            double dt = Math.max(1, Math.min(100, time - lastPump));
            // The exact distance while slowing down, so the length of the roll doesn't depend on how often this runs.
            double left = Math.exp(-dt / COAST_MS);
            restV += coastV * COAST_MS * (1 - left);
            restH += coastH * COAST_MS * (1 - left);
            coastV *= left;
            coastH *= left;
            if (Math.hypot(coastV, coastH) < COAST_END) {
                coastV = 0;
                coastH = 0;
            }
        }
        pump(time);
    }

    /** When {@link #tick} should be called next, or -1. */
    public long nextDeadline() {
        return nextTick;
    }

    /** Sends a part of what the finger moved; the rest follows within a few frames. */
    private void pump(long time) {
        int v;
        int h;
        if (settings.stepByStep) {
            v = (int) (restV / NOTCH) * NOTCH;
            h = (int) (restH / NOTCH) * NOTCH;
            nextTick = -1;
        } else {
            double share = 1 - Math.exp(-Math.max(1, time - lastPump) / SMOOTH_MS);
            boolean last = !dragging && !isCoasting();
            v = part(restV, share, last);
            h = part(restH, share, last);
        }
        lastPump = time;
        restV -= v;
        restH -= h;
        if (v != 0 || h != 0) {
            output.scroll(v, h);
        }
        if (!settings.stepByStep) {
            boolean more = isCoasting() || Math.abs(restV) >= (dragging ? MIN_STEP : 1) || Math.abs(restH) >= (dragging ? MIN_STEP : 1);
            nextTick = more ? time + FRAME_MS : -1;
        }
    }

    private static int part(double rest, double share, boolean last) {
        if (Math.abs(rest) < MIN_STEP) {
            return last ? (int) rest : 0;
        }
        int part = (int) Math.round(rest * share);
        if (Math.abs(part) < MIN_STEP) {
            part = rest > 0 ? MIN_STEP : -MIN_STEP;
        }
        return part;
    }

    private double speed() {
        return Math.max(0.25, Math.min(4, settings.speed));
    }

    private static double limit(double speed) {
        return Math.max(-COAST_MAX, Math.min(COAST_MAX, speed));
    }
}
