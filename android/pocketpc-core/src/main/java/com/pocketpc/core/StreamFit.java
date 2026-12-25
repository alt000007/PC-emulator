package com.pocketpc.core;

import java.util.Locale;

/**
 * Where the stream picture goes on the phone's screen (see README, "Orientation button"):
 * <ul>
 * <li><b>Fit</b> (the default): the whole picture, as big as fits, never stretched; the rest is black (letterbox).
 * In portrait the picture sits at the top, just below the quick buttons, so the rest of the screen is free for the
 * touchpad, the game controls and the keyboard.</li>
 * <li><b>Zoom 1.5×</b>, <b>Zoom 2×</b>: bigger than Fit; <b>Fill</b>: the whole screen is picture (the edges that
 * don't fit are cut). The part shown can be moved (panned).</li>
 * <li><b>Pinch</b> ({@link #zoomBy}): any size from Fit to {@link #MAX_FACTOR}×, around the point between the
 * fingers.</li>
 * </ul>
 * It keeps the zoom and where it is panned to (as fractions, so they survive turning the phone); {@link #place} works
 * out the picture's rectangle on the screen. Every touch maps back to the PC through that rectangle, so a tap lands on
 * the point of the picture under the finger whatever the zoom and the orientation.
 */
public final class StreamFit {

    /** How big the picture is. */
    public enum Zoom {
        FIT(1),
        ZOOM_150(1.5),
        ZOOM_200(2),
        /** As big as needed to cover the whole screen. */
        FILL(0);

        /** Times the Fit size (0: cover the screen). */
        public final double factor;

        Zoom(double factor) {
            this.factor = factor;
        }

        public String value() {
            return name().toLowerCase(Locale.ROOT);
        }

        /** A stored value; anything unknown is Fit. */
        public static Zoom parse(String value) {
            if (value != null) {
                for (Zoom z : values()) {
                    if (z.value().equals(value.trim().toLowerCase(Locale.ROOT))) {
                        return z;
                    }
                }
            }
            return FIT;
        }
    }

    /** The picture's rectangle on the screen, in pixels. Bigger than the screen when zoomed (then x, y ≤ 0). */
    public static final class Placement {
        public final int x;
        public final int y;
        public final int width;
        public final int height;
        public final int screenWidth;
        public final int screenHeight;

        Placement(int x, int y, int width, int height, int screenWidth, int screenHeight) {
            this.x = x;
            this.y = y;
            this.width = width;
            this.height = height;
            this.screenWidth = screenWidth;
            this.screenHeight = screenHeight;
        }

        /** Whether part of the picture is off the screen (so it can be panned). */
        public boolean canPan() {
            return width > screenWidth || height > screenHeight;
        }

        /** The point of the picture under this point of the screen, 0..1 on each axis (outside: on the black bars). */
        public double pictureX(double screenX) {
            return (screenX - x) / width;
        }

        public double pictureY(double screenY) {
            return (screenY - y) / height;
        }

        /** The point of the screen showing this point of the picture (0..1 on each axis). */
        public double screenX(double pictureX) {
            return x + pictureX * width;
        }

        public double screenY(double pictureY) {
            return y + pictureY * height;
        }

        @Override
        public String toString() {
            return width + "x" + height + "@" + x + "," + y + " on " + screenWidth + "x" + screenHeight;
        }
    }

    /** The most a pinch zooms in. */
    public static final double MAX_FACTOR = 4;
    /** Pinched to less than this: back to Fit. */
    static final double SNAP_TO_FIT = 1.06;

    private Zoom zoom = Zoom.FIT;
    /** Times the Fit size, from a pinch; 0 when {@link #zoom} says. */
    private double pinched;
    /** Which part shows when the picture is bigger than the screen: 0 = left (top) edge, 0.5 = middle, 1 = right. */
    private double panX = 0.5;
    private double panY = 0.5;
    private Placement last;

    public Zoom zoom() {
        return zoom;
    }

    /** A new zoom; the picture is centred again. */
    public void setZoom(Zoom value) {
        zoom = value == null ? Zoom.FIT : value;
        pinched = 0;
        panX = 0.5;
        panY = 0.5;
    }

    /** Whether the whole picture shows (neither a zoom from the menu nor a pinch). */
    public boolean isFit() {
        return zoom == Zoom.FIT && pinched == 0;
    }

    /** Times the Fit size now. */
    public double factor() {
        if (pinched > 0) {
            return pinched;
        }
        if (zoom.factor > 0 || last == null) {
            return zoom.factor > 0 ? zoom.factor : 1;
        }
        double aspect = (double) last.width / last.height;
        double fitWidth = (double) last.screenWidth / last.screenHeight < aspect ? last.screenWidth : last.screenHeight * aspect;
        return last.width / fitWidth;
    }

    /**
     * A pinch: zooms by {@code multiply} so that the point of the picture under (x, y) on the screen stays there, and
     * moves the picture by (dx, dy). Needs {@link #place} to have run; call it again for the new rectangle. Returns
     * whether anything changed.
     */
    public boolean zoomBy(double multiply, double x, double y, double dx, double dy, double aspect, int topInset) {
        if (last == null || Double.isNaN(multiply) || multiply <= 0) {
            return false;
        }
        double px = last.pictureX(x - dx);
        double py = last.pictureY(y - dy);
        double before = factor();
        double next = Math.max(1, Math.min(MAX_FACTOR, before * multiply));
        if (next == before && dx == 0 && dy == 0) {
            return false;
        }
        zoom = Zoom.FIT;
        pinched = next <= 1 ? 0 : next;
        Placement sized = place(last.screenWidth, last.screenHeight, aspect, factor(), panX, panY, topInset);
        int extraW = sized.width - sized.screenWidth;
        int extraH = sized.height - sized.screenHeight;
        panX = extraW > 0 ? clamp01((px * sized.width - x) / extraW) : 0.5;
        panY = extraH > 0 ? clamp01((py * sized.height - y) / extraH) : 0.5;
        return true;
    }

    /** The pinch ended: a hair above Fit is meant to be Fit. Returns whether that changed anything. */
    public boolean settle() {
        if (pinched > 0 && pinched < SNAP_TO_FIT) {
            setZoom(Zoom.FIT);
            return true;
        }
        return false;
    }

    public double panX() {
        return panX;
    }

    public double panY() {
        return panY;
    }

    /** The rectangle from the last {@link #place}, or null before. */
    public Placement last() {
        return last;
    }

    /** Whether the picture as placed last is bigger than the screen (so the pan button makes sense). */
    public boolean canPan() {
        return last != null && last.canPan();
    }

    /**
     * Works out where the picture goes (and remembers it for {@link #panBy}).
     *
     * @param screenWidth  the stream screen's width in pixels
     * @param screenHeight the stream screen's height
     * @param aspect       the picture's width divided by its height (the stream's resolution, e.g. 16/9)
     * @param topInset     on a tall screen, the picture starts this far down when there is room (the quick buttons)
     */
    public Placement place(int screenWidth, int screenHeight, double aspect, int topInset) {
        last = place(screenWidth, screenHeight, aspect, pinched > 0 ? pinched : zoom.factor, panX, panY, topInset);
        return last;
    }

    /** {@link #place} without remembering anything. */
    public static Placement place(int screenWidth, int screenHeight, double aspect, Zoom zoom, double panX, double panY,
                                  int topInset) {
        return place(screenWidth, screenHeight, aspect, zoom == null ? 1 : zoom.factor, panX, panY, topInset);
    }

    /** @param times the Fit size times this; 0 or less covers the whole screen */
    private static Placement place(int screenWidth, int screenHeight, double aspect, double times, double panX, double panY,
                                   int topInset) {
        int sw = Math.max(1, screenWidth);
        int sh = Math.max(1, screenHeight);
        double a = aspect > 0 && !Double.isNaN(aspect) && !Double.isInfinite(aspect) ? aspect : 16.0 / 9.0;

        // Fit: the whole picture, as big as fits.
        double fitW;
        double fitH;
        if ((double) sw / sh < a) {
            fitW = sw;
            fitH = sw / a;
        } else {
            fitH = sh;
            fitW = sh * a;
        }
        double factor = times;
        if (factor <= 0) {
            factor = Math.max(sw / fitW, sh / fitH); // Fill: cover the whole screen
        }
        int w = (int) Math.round(fitW * factor);
        int h = (int) Math.round(fitH * factor);

        int x;
        if (w <= sw) {
            x = (sw - w) / 2;
        } else {
            x = (int) -Math.round((w - sw) * clamp01(panX));
        }
        int y;
        if (h <= sh) {
            boolean tall = sh > sw;
            // A tall screen: at the top, below the quick buttons; a wide one: in the middle.
            y = tall ? Math.max(0, Math.min(topInset, sh - h)) : (sh - h) / 2;
        } else {
            y = (int) -Math.round((h - sh) * clamp01(panY));
        }
        return new Placement(x, y, w, h, sw, sh);
    }

    /**
     * A finger in pan mode moved by {@code dx}, {@code dy} pixels: the picture follows the finger, never leaving a gap
     * at an edge. Returns whether anything moved ({@link #place} again to get the new rectangle).
     */
    public boolean panBy(double dx, double dy) {
        if (last == null) {
            return false;
        }
        double oldX = panX;
        double oldY = panY;
        int extraW = last.width - last.screenWidth;
        int extraH = last.height - last.screenHeight;
        if (extraW > 0) {
            panX = clamp01(panX - dx / extraW);
        }
        if (extraH > 0) {
            panY = clamp01(panY - dy / extraH);
        }
        return panX != oldX || panY != oldY;
    }

    /** Back to the middle. */
    public void centre() {
        panX = 0.5;
        panY = 0.5;
    }

    private static double clamp01(double v) {
        if (Double.isNaN(v)) {
            return 0.5;
        }
        return Math.max(0, Math.min(1, v));
    }
}
