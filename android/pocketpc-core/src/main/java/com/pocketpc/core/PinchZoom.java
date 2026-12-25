package com.pocketpc.core;

import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Tells two fingers pinching (zoom the picture) from two fingers scrolling, on the stream: it is a pinch once the
 * distance between them changed clearly, and by more than they travelled together. From then on they zoom around the
 * point between them and drag the picture along until both lift, and nothing of it reaches the PC. Coordinates are
 * pixels of the screen, not of the picture, which moves under the fingers.
 */
public final class PinchZoom {

    public interface Output {
        /** A pinch began: whatever the fingers had started on the PC is dropped. */
        void pinchStarted();

        /** Zoom by this factor around the point (x, y), and move the picture by (dx, dy). */
        void pinch(double factor, double x, double y, double dx, double dy);
    }

    /** The distance between the fingers must change by this much (dp) before it is a pinch. */
    public static final float START_DP = 26;
    /** ... and by this many times what they moved together. */
    static final double START_RATIO = 1.4;

    private final Output output;
    private final float density;
    private final Map<Integer, float[]> fingers = new LinkedHashMap<>();
    private boolean active;
    private boolean ruledOut;
    private double startDistance;
    private double startX;
    private double startY;
    private double lastDistance;
    private double lastX;
    private double lastY;

    public PinchZoom(Output output, float density) {
        this.output = output;
        this.density = density > 0 ? density : 1;
    }

    /** Whether the fingers are zooming now (the touches belong to it until they lift). */
    public boolean isActive() {
        return active;
    }

    public void down(int id, float x, float y) {
        fingers.put(id, new float[] {x, y});
        if (fingers.size() == 2) {
            measure();
            startDistance = lastDistance;
            startX = lastX;
            startY = lastY;
        } else if (fingers.size() > 2) {
            ruledOut = true; // three fingers: the keyboard gesture
        }
    }

    /** All fingers' new positions, then {@link #moved}. */
    public void move(int id, float x, float y) {
        float[] finger = fingers.get(id);
        if (finger != null) {
            finger[0] = x;
            finger[1] = y;
        }
    }

    /** After every finger of one touch event was given to {@link #move}. */
    public void moved() {
        if (fingers.size() != 2 || (ruledOut && !active)) {
            return;
        }
        double oldDistance = lastDistance;
        double oldX = lastX;
        double oldY = lastY;
        measure();
        if (!active) {
            double spread = Math.abs(lastDistance - startDistance);
            if (spread < START_DP * density || spread < START_RATIO * Math.hypot(lastX - startX, lastY - startY)) {
                return;
            }
            active = true;
            output.pinchStarted();
            return; // from here on: no jump by what it took to notice
        }
        output.pinch(lastDistance / oldDistance, lastX, lastY, lastX - oldX, lastY - oldY);
    }

    public void up(int id) {
        fingers.remove(id);
        if (fingers.isEmpty()) {
            cancel();
        } else if (fingers.size() == 2) {
            measure();
        }
    }

    public void cancel() {
        fingers.clear();
        active = false;
        ruledOut = false;
    }

    private void measure() {
        float[][] two = fingers.values().toArray(new float[0][]);
        lastDistance = Math.max(density, Math.hypot(two[0][0] - two[1][0], two[0][1] - two[1][1]));
        lastX = (two[0][0] + two[1][0]) / 2.0;
        lastY = (two[0][1] + two[1][1]) / 2.0;
    }
}
